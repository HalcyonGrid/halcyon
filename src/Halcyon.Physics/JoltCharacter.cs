/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 *
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 *
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using JoltPhysicsSharp;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics
{
    /// <summary>
    /// An avatar.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The PhysX engine moved a capsule character controller by the displacement it computed each
    /// avatar frame, and learned what the capsule hit from the controller's hit reports. Here the
    /// controller is a Jolt <see cref="CharacterVirtual"/>, moved by the same displacement (as a
    /// velocity over the same time), and the hits are the contacts it reports during that move.
    /// Everything this class computes itself (gravity, decaying and constant forces, the walk
    /// ramp, air brakes, kicks, riding, collision reporting) is the PhysX engine's, unchanged.
    /// </para>
    /// <para>
    /// A <see cref="CharacterVirtual"/> is not a body. The PhysX controller had a kinematic actor
    /// that ray casts, volume-detect prims and physical prims saw; this one has the same, an inner
    /// body (kinematic, in <see cref="JoltWorld.MovingLayer"/>, user data <see cref="BodyOwnerId"/>),
    /// moved to the controller's position during the step after each move as PhysX moved its
    /// actor. It is this class's own body rather than the one <see cref="CharacterVirtualSettings"/>
    /// can make, which JoltPhysicsSharp 2.23 leaves in the world when the controller is disposed.
    /// Contacts of the inner body come through the scene's contact callbacks
    /// (<see cref="OnContactChangeSync"/>); contacts of the controller's own moves come from
    /// <see cref="CharacterVirtual"/>'s callbacks, which run on the simulation thread inside
    /// <see cref="CharacterVirtual.ExtendedUpdate"/>.
    /// </para>
    /// </remarks>
    public partial class JoltCharacter : PhysicsActor, IDisposable
    {
        //private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private const float MAX_WALKABLE_SLOPE = 65.0f;
        private const float CONTACT_OFFSET = 0.015f;

        /// <summary>
        /// The mass the engine's controller is given. Jolt adds a controller's weight to the body it
        /// stands on, whatever its strength, and a prim beside the foot counts as stood on (a ball, or
        /// the edge of a crate the avatar is stepping onto): the ball is then pushed down and spun at
        /// the 28 rad/s cap. The avatar's weight is applied by <see cref="KickOrRideOnPrim"/>, as the
        /// PhysX engine applied it, so the controller is given a token mass.
        /// </summary>
        private const float CONTROLLER_MASS = 0.001f;
        /// <summary>How far down the controller sticks to the floor (a step down), m: unchanged. The step up is the hip height's third (<see cref="StepUpHeight"/>).</summary>
        private const float STEP_DOWN = 0.45f;
        private const float ACCELERATION_COMPARISON_TOLERANCE = 0.006f;

        /// <summary>
        /// What the avatar achieves less (or more) than it was commanded, per second, that is
        /// ignored as the noise of a float position (a position of 100 m has a resolution of
        /// 8 micrometres: over a frame that is 0.0005 m/s), and the change in it that is not worth
        /// reporting again. Both are about ten times the velocity's resolution on the wire (0.004 m/s).
        /// </summary>
        private const float ACHIEVED_VELOCITY_NOISE = 0.05f;

        /// <summary>
        /// A change in the reported velocity in one step at or above this is sent at once whatever
        /// else is true: the avatar has hit something or been let go of it. A viewer predicts on the
        /// last velocity it was told, so a hit it does not hear of soon is an overrun it must undo.
        /// </summary>
        private const float SHARP_VELOCITY_CHANGE = 1.0f;

        /// <summary>
        /// How far the avatar may be from where a viewer that walked it on the last reported position
        /// and velocity would have it before another update is sent (dead reckoning), and the fewest
        /// milliseconds between two such updates. A slope's climb, a ride on a moving prim or a push
        /// are movement the velocity does not say, and nothing else would ever correct the viewer.
        /// </summary>
        private const float DEAD_RECKONING_TOLERANCE = 0.1f;
        private const ulong DEAD_RECKONING_MIN_INTERVAL = 100;

        /// <summary>How long (ms) after the controller last stood on something it still reports standing when a move finds no ground, and how far up or down (m) a move may go for that.</summary>
        private const ulong GROUND_CONTACT_GRACE = 90;
        private const float GROUND_CONTACT_GRACE_MAX_RISE = 0.05f;
        private const float MIN_RIDEON_HALF_EXTENTS = 0.625f;
        private const float POSITION_COMPARISON_TOLERANCE = 0.1f;
        private const float GRAVITY_PUSHBACK_DIFF_TOLERANCE = 0.001f;
        private const int VELOCITY_RAMPUP_TIME = 600;

        /// <summary>
        /// Maximum amount of time that is allowed to be passed to the velocity
        /// and other computations. If more time than this has passed, the
        /// movements of the avatar will be dilated to prevent explosions
        /// </summary>
        private const float MAX_TIMESTEP = 0.5f;
        /// <summary>
        /// The minimum tick count on windows
        /// </summary>
        private const float MIN_TIMESTEP = 0.0156f;

        /// <summary>
        /// The avatar's own row of the pair table (ADR physics/0007 item 2, "avatar (shoes)": static 0.7, dynamic 0.6, restitution 0.15): where a prim's contact with the avatar's inner
        /// body combines friction and restitution, and the foot's grip of the shove and of the slowing of a pushed avatar.
        /// </summary>
        internal static readonly Material MATERIAL = Material.AVATAR_SHOES;

        /// <summary>
        /// How much more than a sliding block a grounded avatar with no movement key down brakes (ADR physics/0008, amendment of brief 111): its deceleration is k times mu g, mu the friction of the shoes
        /// with what it stands on. A person stops with planted steps, not with the sole sliding: the peak ground reaction of a braking step is two to three body weights, so the friction the foot can give is
        /// that much more than the weight's (mu m g). **An estimate, 2.5, the middle of that range**, to be tuned by the owner's walk (card 37 of the owner's run book); change it here and rebuild. It
        /// applies only to the avatar's own velocity on the ground with no key down (after a landing, a hit or a shove): never to a key held, the air, a sit, a ride, a slope the shoes cannot hold, the
        /// push of an avatar or a prim that goes on pushing.
        /// </summary>
        internal const float BRAKING_FACTOR = 2.5f;

        /// <summary>
        /// How fast a grounded avatar's own walk can change, as a multiple of mu g (ADR physics/0008, amendment of brief 116): its acceleration is limited by traction, a_max = k mu g, mu the sliding
        /// friction of the shoes with what it stands on (the pair of brief 111). **A tunable guess, 1.6**, chosen so that the terrain (mu 0.548, mu g = 5.4 m/s^2, a_max 8.6) does not change: the walk's
        /// ramp asks 2.6 m/s^2 of a walk and 5.2 of a run at the middle sliders, 3.1 and 6.2 at the tallest legs (0.6 s from rest to the speed), so every dry surface still gets what it got, and
        /// only a slippery one bites. Change it here and rebuild; brief 108 (the avatar as a dynamic body) replaces the rule.
        /// </summary>
        internal const float TRACTION_FACTOR = 1.6f;

        /// <summary>The least acceleration a floor gives, m/s^2: a floor of no friction at all still lets the avatar get going, slowly (a_max is never below it).</summary>
        internal const float MIN_TRACTION_ACCELERATION = 0.2f;

        /// <summary>
        /// A turn, a reversal or a slowing with the key held pivots on the planted foot, which grips far better than the push-off of a start: its limit is this many times a_max on a surface as
        /// grippy as the terrain, so that a turn on the terrain takes a frame or two as it always did (the brief's rule: dry ground is not slowed), and fades away as the surface gets slippery
        /// (the share of the terrain's a_max, squared), so that a turn on ice skids wide. A rough number, 8, for brief 108 to replace.
        /// </summary>
        internal const float TRACTION_TURN_BOOST = 8f;

        /// <summary>
        /// The key that stands for the terrain in the sets of what the avatar touched, where the
        /// PhysX engine kept the terrain's shape.
        /// </summary>
        private static readonly object TerrainKey = new object();

        private JoltScene _scene;

        /// <summary>The hip joint's height above the sole, m (ADR physics/0007 item 8): the step-up is a third of it and a jump rises half of it. The middle sliders' until told.</summary>
        private float _hipHeight;

        /// <summary>The step-up the stair walking is asked for: 0.33 L (ADR physics/0007 item 8). The capsule's rounded foot climbs a sharp edge by itself a little more (r (1 - cos 65 degrees) = 0.115 m, measured: the highest step climbed is about 0.33 L + 0.12).</summary>
        private float StepUpHeight { get { return Halcyon.Framework.AvatarBody.StepUp(_hipHeight); } }

        /// <summary>
        /// Jolt's stair walking and floor sticking are the controller's up and down passes; the binding's defaults are along Y, which is not up here. The step up is the avatar's own (0.33 L), the step
        /// down the old 0.45 m.
        /// </summary>
        private ExtendedUpdateSettings UpdateSettings
        {
            get
            {
                return new ExtendedUpdateSettings
                {
                    StickToFloorStepDown = new System.Numerics.Vector3(0f, 0f, -STEP_DOWN),
                    WalkStairsStepUp = new System.Numerics.Vector3(0f, 0f, StepUpHeight),
                };
            }
        }
        private CharacterVirtual _character;
        private BodyID _innerBody;

        /// <summary>The user data of the inner body: the key the scene maps back to this avatar.</summary>
        internal readonly uint BodyOwnerId = JoltScene.NewBodyOwnerId();

        private LibreMetaverse.Vector3 _position;
        private LibreMetaverse.Quaternion _rotation;
        private Halcyon.Framework.Geom.Box _OBBobject;

        private float _height;
        private float _radius;

        private volatile bool _flying;

        private float _mass;

        /// <summary>
        /// The total resultant velocity from all the applied forces
        /// </summary>
        private LibreMetaverse.Vector3 _velocity;

        /// <summary>
        /// How far the last move fell short of (or went beyond) the commanded velocity, as a
        /// velocity: what a wall, a heavy prim or another avatar took off it. Held while it changes
        /// by less than the noise, so the reported velocity does not twitch.
        /// </summary>
        private LibreMetaverse.Vector3 _achievedShortfall;

        // What the last terse update said, for the dead reckoning check.
        private LibreMetaverse.Vector3 _lastSentPosition;
        private LibreMetaverse.Vector3 _lastSentVelocity;
        private ulong _lastSentTicks;

        private ulong _lastGroundContactTicks;

        /// <summary>
        /// Target velocity set by the user (walking, flying, etc)
        /// </summary>
        private LibreMetaverse.Vector3 _vTarget;

        /// <summary>
        /// The current velocity due to gravity clamped at terminal
        /// </summary>
        private LibreMetaverse.Vector3 _vGravity;

        /// <summary>
        /// Current self-decaying forces acting on an avatar
        /// </summary>
        private LibreMetaverse.Vector3 _vForces;

        /// <summary>
        /// Current constant forces acting on an avatar
        /// </summary>
        // TODO - these two variables have to be serialized.
        // [...]
        private bool _cForcesAreLocal = false;
        private LibreMetaverse.Vector3 _cForces;

        /// <summary>
        /// Our current acceleration
        /// </summary>
        private LibreMetaverse.Vector3 _acceleration;

        /// <summary>
        /// Whether the avatar was flying, and whether it was in the air (not flying and not on the ground), at the start of its last move: the moves in which it turns flight off, leaves the ground or
        /// lands are where its whole velocity becomes its own, or the key's walk is taken off it again (ADR physics/0008 item 3).
        /// </summary>
        private bool _wasFlying;
        private bool _wasAirborne;

        /// <summary>Whether the move being made is one of an avatar not on the ground (falling, jumping or flying): its shove is bounded by its momentum, not by a grip it does not have (item 4).</summary>
        private bool _airborneMove;

        /// <summary>The move being made started in the air and not in flight: falling or in a jump.</summary>
        private bool _fallingMove;

        /// <summary>The velocity the last move reported, as the current move starts: how fast the avatar was going into what it now touches.</summary>
        private LibreMetaverse.Vector3 _velocityAtMoveStart;

        private volatile bool _colliding = false;
        private volatile bool _collidingGround = false;

        /// <summary>
        /// Whether or not this character is frozen in place with its state intact.
        /// Used when moving a character between regions.
        /// </summary>
        private bool _suspended = false;

        ulong _lastSync;

        /// <summary>
        /// What the controller hit during the current move (the PhysX controller's hit reports).
        /// Filled by <see cref="CharacterVirtual"/>'s callbacks, read after the move.
        /// </summary>
        private readonly List<CharacterContact> _hits = new List<CharacterContact>();

        /// <summary>
        /// What we touched in each of the last two frames: a prim part (where PhysX kept the
        /// part's shape), another <see cref="JoltCharacter"/>, or <see cref="TerrainKey"/>.
        /// </summary>
        private HashSet<object> _collisionsTwoFramesAgo = new HashSet<object>();
        private HashSet<object> _collisionsLastFrame = new HashSet<object>();
        private Dictionary<JoltPrim, int> _collidingPrims = new Dictionary<JoltPrim, int>();

        private class ExternalReport
        {
            public bool RemoveAfterReport;
            public bool Reported;
        }

        /// <summary>
        /// This keeps tract of part collisions reported by the physics step directly that aren't the
        /// result of character controller moves, by the part touched
        /// </summary>
        private Dictionary<JoltPrim, ExternalReport> _externalCollisionReports = new Dictionary<JoltPrim, ExternalReport>();

        /// <summary>
        /// This keeps tract of the root prims of parts we have collided with in case they are deleted
        /// so that we can remove tracked parts in the event that the prim gets deleted
        /// </summary>
        private Dictionary<JoltPrim, HashSet<JoltPrim>> _externalCollisionPrims = new Dictionary<JoltPrim, HashSet<JoltPrim>>();


        private uint _localId;

        private bool _brakes;
        private bool _running;

        private bool _disposed = false;

        private CharacterRideOnBehavior _rideOnBehavior;

        private LibreMetaverse.Vector4 _collisionPlane = new LibreMetaverse.Vector4(0f, 0f, 0f, 1f);

        private ulong _lastVelocityNonZero = 0;

        public override bool Disposed
        {
            get
            {
                return _disposed;
            }
        }

        /// <summary>The inner body: what ray casts, volume-detect prims and physical prims meet.</summary>
        internal BodyID InnerBody
        {
            get
            {
                return _innerBody;
            }
        }

        public JoltCharacter(JoltScene scene, float height, float radius,
            LibreMetaverse.Vector3 position, LibreMetaverse.Quaternion rotation,
            bool flying, LibreMetaverse.Vector3 initialVelocity, float massKg = 0f, float hipHeight = 0f,
            LibreMetaverse.Vector3 ownVelocity = default, LibreMetaverse.Vector3 floorVelocity = default, JoltPrim rideOn = null)
        {
            _scene = scene;
            _hipHeight = hipHeight > 0f ? hipHeight : Halcyon.Framework.AvatarBody.HipHeight(null);
            _rideOnBehavior = new CharacterRideOnBehavior(scene);

            _radius = Math.Max(radius, 0.2f);

            /*
             * The capsule is defined as a position, a vertical height, and a radius. The height is the distance between the
             * two sphere centers at the end of the capsule. In other words:
             *
             *   p = pos (returned by controller)
             *   h = height
             *   r = radius
             *
             *   p = center of capsule
             *   top sphere center = p.y + h*0.5
             *   bottom sphere center = p.y - h*0.5
             *   top capsule point = p.y + h*0.5 + r
             *   bottom capsule point = p.y - h*0.5 - r
             */
            _height = height;

            _flying = flying;

            // The mass is the avatar's, from its sliders (ADR physics/0007 item 7); one that was not given is the default appearance's.
            _mass = massKg > 0f ? massKg : Halcyon.Framework.AvatarBody.DefaultMass;

            _position = position;
            _rotation = rotation;

            CreateController();

            // An avatar put on its ride (ADR 0050 point 6) is made in contact with it: lifted by the least that clears an overlap of a hair, and not by the fixed first push of the coarse search (0.1 m, which left a rider
            // falling onto a deck that was moving off), and made standing on the ride that carries it from its first move (PrimeTheRide).
            if (rideOn != null && !rideOn.Disposed)
            {
                DoZDepenetration(true);
                PrimeTheRide(rideOn);
            }
            else
            {
                DoZDepenetration();
            }

            _lastSync = _scene.CharacterTicks();

            _vTarget = initialVelocity;
            _velocity = initialVelocity;
            if (_vTarget != LibreMetaverse.Vector3.Zero)
            {
                //hack to continue at velocity until the controller picks up
                _lastVelocityNonZero = _scene.CharacterTicks() - VELOCITY_RAMPUP_TIME;
                _command = initialVelocity;
            }

            // An avatar that arrives with its own velocity (ADR 0050 point 9): the horizontal and upward part is its carried velocity, the downward part its fall, and the model goes on from there as it does for any push, jump or
            // fall. The floor's share is remembered as taken from a floor, so that landing on a floor that rides (the deck adds its speed each step) does not count it twice: the first move is made in the air (no ground has
            // been found yet) and records it (CarryMomentumIntoTheAir). With neither given the seed is what it always was: the whole velocity is the command.
            if (ownVelocity != LibreMetaverse.Vector3.Zero)
            {
                _vForces = new LibreMetaverse.Vector3(ownVelocity.X, ownVelocity.Y, Math.Max(ownVelocity.Z, 0f));
                _vGravity = new LibreMetaverse.Vector3(0f, 0f, Math.Min(ownVelocity.Z, 0f));
                _velocity = initialVelocity + ownVelocity;
                _seededFloor = floorVelocity.WithZ(0f);
                _arrivedWithOwnVelocity = true;
            }
        }

        // ---- WORKAROUND, ONE PLACE, TO BE REMOVED WHOLE: carry a rider by the deck's displacement (brief 123 item A5; owner, 2026-12-10: "Violating 79d for this situation is a workaround. But one that might be needed for it.").
        // It DEPARTS FROM ADR physics/0008's riding rule, which carries a rider by the ground's velocity as of its move ("The floor's velocity stays the controller's ground velocity, added to the move"). At a region
        // border the ride's script is held about 0.1 s and the deck stops and sets off again at full speed; a character moves every second step, so the deck's velocity at the move is the velocity of one step in
        // the two the move covers, and the rider ended 0.5 to 0.7 m off its place at 10 m/s and fell off at 20. Here the point of the deck under the rider's feet, fixed in the deck's frame, is followed from one
        // move to the next, and the move ends where that point has gone (the deck's turn included): the displacement of the deck, not its velocity at the move.
        // Narrow on purpose: a character on a ride, only the deck's motion, and only along the ground (x and y: the deck's rise and fall stay the ground velocity's and the controller's, because a floating deck's
        // displacement has the load it carries in it and an avatar that followed that down would press it further: measured on the raft test). The move itself is made as it was (the ground's velocity added, so that what moves with the deck is met as brief 79d's contact
        // rules have it, and the controller's own rules decide what a wall or a ledge does); what is added is a shift before it by the difference between the deck's displacement and the ground's velocity times the
        // time. Unchanged: what counts as riding (the ride-on behaviour), the ground velocity the avatar's own momentum reads (_rideVelocity: what a step off the deck, or a deck stopped under it, leaves it with), the
        // reports and the 1.5 s of air grace (the crossing's). An avatar made on its ride has the point recorded when it is made, so that its first move is carried by the displacement since: that replaces the
        // velocity match the arrival used to be given (a measure for the kinematic avatar); with no record the match is still the fallback.
        // Between its moves (a character moves every second step, the deck every step) the rider is carried by the deck's step too (CarryBetweenMoves, called by JoltScene.Simulate on the steps without a move), so that it is
        // at its place at any step a viewer's update reads it at: it was a step of the deck behind between moves, 0.3 m at 20 m/s, which is as much as the acceptance's 0.5 m allows.
        // To revisit when the avatar becomes a dynamic body (brief 108, held): there the contact with the deck carries it, and this block goes. To remove it: delete this block (its fields, all but _primedRide, which is declared in it but is the arrival's seed and stays: RideRootUuid and Move read it; RecordTheDeckPoint,
        // ForgetTheDeckPoint, PutWhereTheDeckHasCarriedIt, CarryBetweenMoves, and TryGetPlaceOnDeck with its record, which the region reads a rider's place from), its calls (two in Move, one in PrimeTheRide, one in CarryThePrimedRide: the call of PutWhereTheDeckHasCarriedIt there, so that
        // `if (!PutWhere...) velocity += floor;` becomes `velocity += floor;`, the else branch of JoltScene.Simulate's avatar step, the lastPosition adjustment in SyncWithPhysics) and the tests of JoltPrimTests.AvatarCarriedByTheDeck; the ground's velocity then carries the rider as
        // ADR physics/0008 says, and what CarryThePrimedRide does without the displacement is the arrival's velocity match.

        /// <summary>What <see cref="PutWhereTheDeckHasCarriedIt"/> shifted the character by in the move being made: the move's velocity read leaves it out.</summary>
        private LibreMetaverse.Vector3 _shiftOfThisMove;

        /// <summary>The ride an avatar that arrived on it was made on, until its first move has used it (<see cref="PrimeTheRide"/>).</summary>
        private volatile JoltPrim _primedRide;

        /// <summary>The deck body whose point is followed, or invalid when none is.</summary>
        private BodyID _deckBody;

        /// <summary>The followed point in the deck body's frame, the body's pose when it was recorded, and when (character clock, ms).</summary>
        private System.Numerics.Vector3 _deckPointLocal;
        private System.Numerics.Vector3 _deckPositionThen;
        private System.Numerics.Quaternion _deckRotationThen;
        private ulong _deckPointTicks;

        /// <summary>A record older than this (ms) is not used: the character was not moved by the ride's move in between (a climb, a hold), and the deck may have gone anywhere.</summary>
        private const ulong DECK_POINT_MAX_AGE_MS = 500;

        /// <summary>
        /// Where the character stands on the deck it follows, as of the step it was last carried at: its centre in the deck body's frame, with the body and the time. Published whole with each record so that a reader on
        /// another thread, or in the middle of a step (the crossing of a ride begins in the step's sync of the ride's body, before the sync of the characters), takes the character and the deck at one step and not the deck's
        /// step and the character's step before it.
        /// </summary>
        private sealed class DeckPlace
        {
            public readonly BodyID Body;
            public readonly System.Numerics.Vector3 Centre;
            public readonly ulong Ticks;

            public DeckPlace(BodyID body, System.Numerics.Vector3 centre, ulong ticks)
            {
                Body = body;
                Centre = centre;
                Ticks = ticks;
            }
        }

        private volatile DeckPlace _deckPlace;

        /// <summary>
        /// Where the character stands on <paramref name="deck"/>, in the frame of the deck's body (the deck's own position and rotation as the place is read back against), from the point it follows on it (read only: the carry
        /// is as it was). False when it follows no point of that deck, or one it has not renewed within the age the carry trusts: the caller then works the place out from the poses it has.
        /// </summary>
        public bool TryGetPlaceOnDeck(JoltPrim deck, out LibreMetaverse.Vector3 place)
        {
            place = default(LibreMetaverse.Vector3);
            DeckPlace record = _deckPlace;
            if (record == null || deck == null || record.Body.IsInvalid || !record.Body.Equals(deck.Body)) return false;
            if (_scene.CharacterTicks() - record.Ticks > DECK_POINT_MAX_AGE_MS) return false;
            place = PhysUtil.JoltVectorToOmv(record.Centre);
            return true;
        }

        /// <summary>
        /// What the deck's displacement may exceed the ground velocity's share of it by (m, along the ground). A deck that stops dead or sets off at 20 m/s differs by the speed change times the time between two moves, about
        /// 0.6 m (60 m/s: 1.8 m); more than this is a deck that was placed (set to a position, put somewhere), not driven, and the rider is carried by the ground velocity as before.
        /// </summary>
        private const float DECK_CARRY_MAX_SHIFT = 2f;

        /// <summary>Follows the point of the deck at the character's feet: called at the end of a move that rode the deck, and when an avatar is made on its ride.</summary>
        private void RecordTheDeckPoint(BodyID deck)
        {
            if (deck.IsInvalid)
            {
                ForgetTheDeckPoint();
                return;
            }

            BodyInterface bodies = _scene.World.Bodies;
            System.Numerics.Vector3 position = bodies.GetPosition(deck);
            System.Numerics.Quaternion rotation = bodies.GetRotation(deck);
            _deckBody = deck;
            _deckPositionThen = position;
            _deckRotationThen = rotation;
            _deckPointLocal = System.Numerics.Vector3.Transform(UnderFoot() - position, System.Numerics.Quaternion.Inverse(rotation));
            _deckPointTicks = _scene.CharacterTicks();
            PublishTheDeckPlace(deck, position, rotation);
        }

        private void PublishTheDeckPlace(BodyID deck, System.Numerics.Vector3 deckPosition, System.Numerics.Quaternion deckRotation)
        {
            _deckPlace = new DeckPlace(deck, System.Numerics.Vector3.Transform(_character.Position - deckPosition, System.Numerics.Quaternion.Inverse(deckRotation)), _deckPointTicks);
        }

        /// <summary>The point under the character's feet: the bottom of its capsule, upright whatever the deck does, where the deck's surface carries it (the capsule's centre would swing with a deck that tilts).</summary>
        private System.Numerics.Vector3 UnderFoot()
        {
            return _character.Position - new System.Numerics.Vector3(0f, 0f, CylinderHalfHeight + _radius);
        }

        private void ForgetTheDeckPoint()
        {
            _deckBody = default(BodyID);
            _deckPlace = null;
        }

        /// <summary>
        /// Puts the character where the deck's point has gone since it was last recorded (along the ground), less what the ground's velocity carries it by in the move that follows (<paramref name="groundVelocity"/> for <paramref name="seconds"/>),
        /// and returns true; or false, and nothing moves, when it has no record of this deck that it can trust (a first touch of the deck, or a record too old): the ground's velocity carries it then, as it always did.
        /// The move itself is made as it was made before, with the ground's velocity: what moves with the deck (a wall, a rail, cargo) is met at the relative speed of the controller's own contact rules, which are brief 79d's,
        /// and the move ends where the deck's displacement puts it. The shift is not tested against what is in the way: it is the deck's own displacement, and what rides the deck has moved by it too.
        /// </summary>
        private bool PutWhereTheDeckHasCarriedIt(BodyID deck, float seconds, System.Numerics.Vector3 groundVelocity)
        {
            if (_deckBody.IsInvalid || deck.IsInvalid || !_deckBody.Equals(deck) || seconds <= 0f) return false;
            if (_scene.CharacterTicks() - _deckPointTicks > DECK_POINT_MAX_AGE_MS) return false;

            BodyInterface bodies = _scene.World.Bodies;
            System.Numerics.Vector3 position = bodies.GetPosition(deck);
            System.Numerics.Quaternion rotation = bodies.GetRotation(deck);
            System.Numerics.Vector3 then = System.Numerics.Vector3.Transform(_deckPointLocal, _deckRotationThen) + _deckPositionThen;
            System.Numerics.Vector3 now = System.Numerics.Vector3.Transform(_deckPointLocal, rotation) + position;
            System.Numerics.Vector3 displacement = now - then;
            if (!DeckPointWentOnlyAsFarAsADeckDrives(deck, displacement)) return false;

            // Only along the ground: the deck's rise and fall are the ground velocity's and the controller's own, as before (a floating raft's displacement has the weight it is carrying in it, and an avatar that followed that
            // down would press it further).
            System.Numerics.Vector3 shift = displacement - groundVelocity * seconds;
            shift.Z = 0f;
            if (!(shift.Length() <= DECK_CARRY_MAX_SHIFT)) return false;
            _character.Position += shift;
            _shiftOfThisMove += PhysUtil.JoltVectorToOmv(shift);
            return true;
        }

        /// <summary>
        /// Whether the deck's point has gone no further than a deck driven could take it in the time: the speed of the deck there (its velocity and its turn's share) for the window, and a metre over (a deck that stops
        /// dead or sets off, in the two steps of a move, has gone by the one that it had at the other end). A deck whose pose was set, or that a physics fault threw, has gone further and is not followed.
        /// </summary>
        private bool DeckPointWentOnlyAsFarAsADeckDrives(BodyID deck, System.Numerics.Vector3 displacement)
        {
            BodyInterface bodies = _scene.World.Bodies;
            float speed = bodies.GetLinearVelocity(deck).Length() + bodies.GetAngularVelocity(deck).Length() * _deckPointLocal.Length();
            float window = Math.Max(_scene.CharacterTicks() - _deckPointTicks, 1UL) * 0.001f;
            return displacement.Length() <= speed * window + DECK_CARRY_SLACK;
        }

        /// <summary>The distance over what a driven deck's speed gives, within which its displacement is a driven deck's (m).</summary>
        private const float DECK_CARRY_SLACK = 1f;

        /// <summary>
        /// The steps between a character's moves (it moves every second step, the deck every step): the character is carried by the deck's displacement of the step, along the ground, so that it is at its place on the
        /// deck at any step a viewer's update reads it at and not a step of the deck behind it, which is 0.3 m at 20 m/s. A character that does not follow a deck's point (no record, or one too old) is not touched.
        /// The move that follows takes the displacement since this one, and the shift of <see cref="PutWhereTheDeckHasCarriedIt"/> makes the two add to the deck's displacement over both steps.
        /// </summary>
        internal void CarryBetweenMoves()
        {
            if (_deckBody.IsInvalid || _scene.CharacterTicks() - _deckPointTicks > DECK_POINT_MAX_AGE_MS) return;

            BodyInterface bodies = _scene.World.Bodies;
            System.Numerics.Vector3 position = bodies.GetPosition(_deckBody);
            System.Numerics.Quaternion rotation = bodies.GetRotation(_deckBody);
            System.Numerics.Vector3 then = System.Numerics.Vector3.Transform(_deckPointLocal, _deckRotationThen) + _deckPositionThen;
            System.Numerics.Vector3 now = System.Numerics.Vector3.Transform(_deckPointLocal, rotation) + position;
            System.Numerics.Vector3 shift = now - then;
            if (!DeckPointWentOnlyAsFarAsADeckDrives(_deckBody, shift)) return;
            shift.Z = 0f;
            if (!(shift.Length() <= DECK_CARRY_MAX_SHIFT)) return;

            _character.Position += shift;
            _position = PhysUtil.JoltVectorToOmv(_character.Position);   // what is read of the character is this, and was set by the move
            _deckPositionThen = position;
            _deckRotationThen = rotation;
            _deckPointLocal = System.Numerics.Vector3.Transform(UnderFoot() - position, System.Numerics.Quaternion.Inverse(rotation));
            PublishTheDeckPlace(_deckBody, position, rotation);   // with the move's time, as the record is
            // the record's time is left as the move's: a record is as old as the last time the character's own move used it
        }

        // ---- end of the workaround

        /// <summary>Whether a prim carries an avatar that stands on it: the size rule of the ride-on behaviour (<see cref="MIN_RIDEON_HALF_EXTENTS"/>), the same one the first downward touch applies.</summary>
        private static bool CarriesAnAvatar(JoltPrim prim)
        {
            LibreMetaverse.Vector3 extents = prim.WorldExtents;
            return extents.X > MIN_RIDEON_HALF_EXTENTS || extents.Y > MIN_RIDEON_HALF_EXTENTS || extents.Z > MIN_RIDEON_HALF_EXTENTS;
        }

        /// <summary>
        /// An avatar made on its ride (ADR 0050 point 6, brief 123 item A5) stands on it from the start: the ride-on behaviour knows the prim (as a first downward touch would tell it, under the same size rule: a prim that
        /// cannot carry an avatar is not given), the character is on the ground as one that has made its first move on it is, and its first move is carried by the ride (the deck's point is followed from now: see the
        /// workaround above). It changes nothing in the rules of what counts as riding: the first move that finds no ground under it (the ride was not there after all) ends the ride and the ground flag as any move
        /// does, within the same ground-contact grace.
        /// </summary>
        private void PrimeTheRide(JoltPrim ride)
        {
            if (!CarriesAnAvatar(ride)) return;
            _rideOnBehavior.AvatarStandingOn(ride);
            _primedRide = ride;
            _colliding = true;
            _collidingGround = true;
            _lastGroundContactTicks = _scene.CharacterTicks();
            RecordTheDeckPoint(ride.Body);
        }

        /// <summary>
        /// The first move of an avatar made on its ride: the controller has found no ground yet, so it cannot say what it rides, but the ride is known. What the ride gives the rider is reported as a ground
        /// velocity would be (the ride's velocity at its feet: the linear velocity and the spin's share there), and the move is carried by the deck's displacement since the avatar was made.
        /// Used by each move until a move starts on the ground (the branch of <see cref="Move"/> that knows the ground drops the seed), and no longer than the ground-contact grace the first move's ground flag holds: the
        /// first move of an avatar put on its ride may well find no ground yet (the controller has had no step with the deck under it), and the move after it starts with that, so it would carry nothing and report no ride
        /// while the ground flag is held (the rider was then seen to ride nothing, and a rider put outside the region edge was brought inside by that). A character with no primed ride is not touched.
        /// </summary>
        private void CarryThePrimedRide(ref System.Numerics.Vector3 velocity, float seconds)
        {
            JoltPrim ride = _primedRide;
            if (ride == null) return;
            if (ride.Disposed || !_collidingGround)
            {
                _primedRide = null;   // the ground flag's grace is over and no move found the ground: the ride was not there after all
                return;
            }

            System.Numerics.Vector3 linear = _scene.World.Bodies.GetLinearVelocity(ride.Body);
            System.Numerics.Vector3 spin = _scene.World.Bodies.GetAngularVelocity(ride.Body);
            System.Numerics.Vector3 floor = linear;
            if (spin != System.Numerics.Vector3.Zero)
                floor += System.Numerics.Vector3.Cross(spin, PhysUtil.OmvVectorToJolt(_position) - _scene.World.Bodies.GetCenterOfMassPosition(ride.Body));

            // carried by the deck's displacement since it was made (the whole of it: no velocity is matched); with no record to go by, the old seed: the ride's velocity at its feet, added to the move
            if (!PutWhereTheDeckHasCarriedIt(ride.Body, seconds, System.Numerics.Vector3.Zero)) velocity += floor;
            _rideVelocity = PhysUtil.JoltVectorToOmv(floor);
            _rideBody = ride.Body;
            _ridePrim = ride;
            _rideSpin = floor - linear;
        }

        /// <summary>The floor's share of the own velocity an arriving avatar was made with (ADR 0050 point 9), until the first move has recorded it as <see cref="_foldedFloor"/>.</summary>
        private LibreMetaverse.Vector3 _seededFloor;

        /// <summary>The character was made with an own velocity and has not made its first move yet.</summary>
        private bool _arrivedWithOwnVelocity;

        /// <summary>
        /// Half the length of the capsule's cylinder. Jolt needs a capsule with a cylinder; an
        /// avatar shorter than its own width (which PhysX would not have handled either) gets a
        /// nearly spherical one.
        /// </summary>
        private float CylinderHalfHeight
        {
            get
            {
                return Math.Max(this.CapsuleHeight / 2.0f, 0.01f);
            }
        }

        /// <summary>
        /// Creates the controller for the current size at <see cref="_position"/>. Its supporting
        /// volume is the bottom hemisphere: what touches the capsule there is what the PhysX
        /// controller's downward pass found, and anything else is a side or the head.
        /// </summary>
        private void CreateController()
        {
            float halfHeight = this.CylinderHalfHeight;
            Shape capsule = JoltWorld.CreateUprightCapsule(halfHeight, _radius);

            CharacterVirtualSettings settings = new CharacterVirtualSettings
            {
                Up = System.Numerics.Vector3.UnitZ,
                // The plane z = -halfHeight, in the capsule's frame
                SupportingVolume = new System.Numerics.Plane(System.Numerics.Vector3.UnitZ, halfHeight),
                MaxSlopeAngle = MAX_WALKABLE_SLOPE * LibreMetaverse.Utils.DEG_TO_RAD,
                Shape = capsule,
                CharacterPadding = CONTACT_OFFSET,
                Mass = CONTROLLER_MASS,
                // The PhysX controller pushed nothing by itself; KickOrRideOnPrim does.
                MaxStrength = 0.0f,
            };

            _character = new CharacterVirtual(settings, PhysUtil.OmvVectorToJolt(_position), System.Numerics.Quaternion.Identity, BodyOwnerId, _scene.World.System);
            _character.OnContactValidate += OnContactValidate;
            _character.OnContactAdded += OnControllerContact;
            _character.OnContactPersisted += OnControllerContact;

            BodyCreationSettings inner = new BodyCreationSettings(capsule, PhysUtil.OmvVectorToJolt(_position), System.Numerics.Quaternion.Identity, MotionType.Kinematic, JoltWorld.MovingLayer);
            inner.UserData = BodyOwnerId;
            // A sleeping body would lose its contacts with volume-detect prims while the avatar stands in them.
            inner.AllowSleeping = false;
            _innerBody = _scene.World.Bodies.CreateAndAddBody(inner, Activation.Activate);

            _scene.RegisterBody(this);
        }

        /// <summary>
        /// Puts the inner body where the controller is: before the next step after a move, at once
        /// after a teleport. (PhysX moved the controller's actor to a kinematic target, which pushed
        /// what it met; the avatar's shove is KickOrRideOnPrim's now, and bounded.)
        /// </summary>
        private void PlaceInnerBody(bool teleport)
        {
            System.Numerics.Vector3 position = _character.Position;

            if (teleport)
            {
                _scene.World.Bodies.SetPosition(_innerBody, position, Activation.DontActivate);
            }

            _scene.SetKinematicTarget(this, position);
        }

        private void DestroyController()
        {
            _scene.ForgetContactsOf(this);

            _character.OnContactValidate -= OnContactValidate;
            _character.OnContactAdded -= OnControllerContact;
            _character.OnContactPersisted -= OnControllerContact;

            _scene.World.Bodies.RemoveAndDestroyBody(_innerBody);
            _character.Dispose();
            _character = null;
        }

        private void DoZDepenetration(bool inContact = false)
        {
            Shape capsule = JoltWorld.CreateUprightCapsule(this.CylinderHalfHeight, _radius);
            float zdepen = inContact ? CalculateContactZOffset(_position, capsule) : CalculateDepenetrationZOffset(_position, capsule);

            if (zdepen > 0.0f)
            {
                _position = _position.WithZ(_position.Z + zdepen);
                _character.Position = PhysUtil.OmvVectorToJolt(_position);
            }

            PlaceInnerBody(true);
        }

        /// <summary>
        /// The least lift that clears what the capsule overlaps at the position: each pass lifts by the deepest penetration found and a hair (<see cref="CONTACT_LIFT_MARGIN"/>), so that a character placed where a
        /// standing one rests (which a rounded float can put a millimetre inside the floor) is put in contact with it, and not 0.1 m above it. What a few passes do not clear (a place deep in something, or a side
        /// overlap) is left to the coarse search.
        /// </summary>
        private float CalculateContactZOffset(LibreMetaverse.Vector3 pos, Shape avaGeom)
        {
            const int MAX_PASSES = 4;
            float lift = 0f;
            List<CollideShapeResult> overlap = new List<CollideShapeResult>();

            for (int i = 0; i < MAX_PASSES; i++)
            {
                overlap.Clear();
                _scene.World.Overlap(avaGeom, PhysUtil.OmvVectorToJolt(pos + new LibreMetaverse.Vector3(0f, 0f, lift)), System.Numerics.Quaternion.Identity, overlap);

                float deepest = 0f;
                bool found = false;
                foreach (CollideShapeResult hit in overlap)
                {
                    if (hit.BodyID2 == _innerBody || BodyIsVolumeDetect(hit.BodyID2)) continue;
                    found = true;
                    deepest = Math.Max(deepest, hit.PenetrationDepth);
                }

                if (!found) return lift;
                lift += deepest + CONTACT_LIFT_MARGIN;
            }

            return CalculateDepenetrationZOffset(pos, avaGeom);
        }

        /// <summary>The hair a contact placing lifts beyond the penetration it found, metres: enough that the next query finds none, far under the controller's own padding.</summary>
        private const float CONTACT_LIFT_MARGIN = 0.0005f;

        private float CalculateDepenetrationZOffset(LibreMetaverse.Vector3 pos, Shape avaGeom)
        {
            const int MAX_ITERATIONS = 8;
            const float PUSH_MULTIPLIER = 1.5F;
            float pushFactor = 0.1f;

            LibreMetaverse.Vector3 offset = LibreMetaverse.Vector3.Zero;

            bool foundOverlap = false;

            List<CollideShapeResult> overlap = new List<CollideShapeResult>();

            for (int i = 0; i < MAX_ITERATIONS; i++)
            {
                foundOverlap = false;
                LibreMetaverse.Vector3 translatedPose = pos + offset;

                // The capsule is upright already (PhysX's needed a rotation to stand it up).
                overlap.Clear();
                _scene.World.Overlap(avaGeom, PhysUtil.OmvVectorToJolt(translatedPose), System.Numerics.Quaternion.Identity, overlap);

                foreach (CollideShapeResult hit in overlap)
                {
                    if (hit.BodyID2 != _innerBody && !BodyIsVolumeDetect(hit.BodyID2))
                    {
                        foundOverlap = true;
                        break;
                    }
                }

                if (foundOverlap && i + 1 < MAX_ITERATIONS)
                {
                    offset += new LibreMetaverse.Vector3(0f, 0f, pushFactor);
                    pushFactor *= PUSH_MULTIPLIER;
                }
                else
                {
                    break;
                }
            }

            if (foundOverlap == false && offset != LibreMetaverse.Vector3.Zero)
            {
                return offset.Z;
            }

            return 0.0f;
        }

        private bool BodyIsVolumeDetect(BodyID body)
        {
            JoltPrim prim = _scene.ActorForBody(body) as JoltPrim;
            return prim != null && prim.IsVolumeDetect;
        }

        private float CapsuleHeight
        {
            get
            {
                return _height - (_radius * 2.0f);
            }
        }

        public LibreMetaverse.Vector3 Size
        {
            get
            {
                return new LibreMetaverse.Vector3(_radius*2.0f, _radius*2.0f, _height);
            }
            set
            {
                _scene.QueueCommand(new Commands.GenericSyncCmd(
                    (JoltScene scene) =>
                        {
                            if (_disposed) return;

                            if (_height != value.Z)
                            {
                                LetGoOfTheClimb("a size change", true);
                                _height = value.Z;

                                // PhysX changed the controller's height in place. A Jolt
                                // controller's supporting volume is fixed when it is made, and
                                // it depends on the height, so the controller is made again.
                                DestroyController();
                                CreateController();
                                DoZDepenetration();
                            }
                        }
                ));
            }
        }

        public override uint LocalID
        {
            set { _localId = value; }
            get { return _localId; }
        }

        public override LibreMetaverse.UUID Uuid
        {
            get
            {
                return LibreMetaverse.UUID.Zero;
            }
            set
            {

            }
        }

        /// <summary>
        /// A position set further than this from where the avatar is (a teleport, a sit's move, a relocation by fiat) is not a correction: the momentum the avatar carried is not carried to the new place.
        /// Corrections of a flying avatar's stale position are a few metres at most.
        /// </summary>
        private const float RELOCATION_DISTANCE = 8f;

        /// <summary>
        /// The avatar's own velocity (a push, carried flight, a fall, a slide) is dropped: it has been put somewhere by fiat (a teleport within the region, ADR physics/0008 item 3 and review of brief 79d) and
        /// the momentum it had does not go with it. The command (the keys) is the caller's.
        /// </summary>
        public void ClearCarriedVelocity()
        {
            _scene.QueueCommand(new Commands.GenericSyncCmd((JoltScene scene) => { if (!_disposed) DropCarriedVelocity(); }));
        }

        private void DropCarriedVelocity()
        {
            _vForces = LibreMetaverse.Vector3.Zero;
            _vGravity = LibreMetaverse.Vector3.Zero;
            _slideSpeed = 0f;
            _movesSincePush = PUSH_MEMORY + 1;
            _pushGoingOn = false;
            _pushedSinceLastMove = false;
            _foldedFloor = LibreMetaverse.Vector3.Zero;
            _wasAirborne = false;
            // what the avatar was reported at is its momentum too: a flight that ends right after (a teleport and then the Fly button) would take it back as the velocity it had
            _velocity = LibreMetaverse.Vector3.Zero;
            _wasFlying = _flying;
        }

        public override LibreMetaverse.Vector3 Position
        {
            get
            {
                return _position;
            }
            set
            {
                bool relocated = LibreMetaverse.Vector3.Distance(_position, value) > RELOCATION_DISTANCE;
                _position = value;

                _scene.QueueCommand(
                    new Commands.GenericSyncCmd((JoltScene scene) =>
                        {
                            if (_disposed) return;

                            // A position set that puts the avatar somewhere else ends a climb, and nothing goes with it; one that puts it where it is does not
                            if (_climbPhase != CLIMB_NONE && LibreMetaverse.Vector3.Distance(PhysUtil.JoltVectorToOmv(_character.Position), value) > CLIMB_POSITION_ECHO) LetGoOfTheClimb("a position set", false);
                            // A jump or climb asked for before the avatar was put somewhere else was tested where it stood: it is the plain jump, here
                            bool dropRequest = _jumpPending && LibreMetaverse.Vector3.Distance(PhysUtil.JoltVectorToOmv(_character.Position), value) > CLIMB_POSITION_ECHO;
                            if (relocated) DropCarriedVelocity();
                            _position = value;
                            _character.Position = PhysUtil.OmvVectorToJolt(value);
                            DoZDepenetration();     // places the inner body too
                            RequestPhysicsTerseUpdate();
                            if (dropRequest)
                            {
                                _jumpPending = false;
                                TakeOff(_pendingTakeOff);
                            }
                        }
                ));
            }
        }

        /// <summary>
        /// The avatar's mass in kilograms: the one its sliders give (ADR physics/0007 item 7), which the weight on a prim, the push and a scripted push all use. A shape changed in a
        /// session sets it again; it takes effect at the next physics step.
        /// </summary>
        public float Mass
        {
            get
            {
                return _mass;
            }
            set
            {
                if (!(value > 0f) || float.IsInfinity(value)) return;
                _mass = value;     // a float write is atomic; the physics thread reads it where it needs it
            }
        }

        /// <summary>The magnitude of the region's gravity, m/s^2: what the gait and the jump of an avatar are computed with (ADR physics/0007 item 8).</summary>
        public static float GravityMagnitude
        {
            get { return Math.Abs(Settings.Instance.Gravity); }
        }

        /// <summary>The hip joint's height above the sole in metres (ADR physics/0007 item 8): the step-up is a third of it, a jump rises half of it. A shape changed in a session sets it again.</summary>
        public float HipHeight
        {
            get { return _hipHeight; }
            set
            {
                if (!(value > 0f) || float.IsInfinity(value)) return;
                _hipHeight = value;
            }
        }

        /// <summary>
        /// A jump: the avatar leaves the ground at the given speed (sqrt(2 g x 0.5 L) for a jump of half the hip height, <see cref="Halcyon.Framework.AvatarBody.JumpSpeed"/>) and is then the
        /// air's and gravity's: an impulse, not a target held for as long as a viewer repeats the key. It does nothing for an avatar that is not on the ground, or flying, or already rising.
        /// </summary>
        public void Jump(float takeOffSpeed)
        {
            if (!(takeOffSpeed > 0f)) return;
            _scene.QueueCommand(new Commands.GenericSyncCmd((JoltScene scene) => TakeOff(takeOffSpeed)));
        }

        /// <summary>The jump itself, on the physics thread: what <see cref="Jump"/> asks and what a climb that is refused falls back to (<see cref="JumpOrClimb"/>).</summary>
        private void TakeOff(float takeOffSpeed)
        {
            if (_disposed || _flying || !_collidingGround || _vForces.Z > 0.1f || _vGravity.Z < -0.5f) return;
            // The move that follows takes a step of gravity off the speed before the avatar moves: it is given back, so that the jump leaves the ground at the speed asked for.
            _vForces = _vForces.WithZ(takeOffSpeed + Math.Abs(Settings.Instance.Gravity) * MIN_TIMESTEP);
            _collidingGround = false;
            _colliding = false;
            _lastGroundContactTicks = 0;
        }

        public LibreMetaverse.Vector3 Force
        {
            get
            {
                return _velocity * _mass;
            }
        }

        public LibreMetaverse.Vector3 ConstantForce
        {
            get
            {
                return _cForces;
            }
        }

        public bool ConstantForceIsLocal
        {
            get
            {
                return _cForcesAreLocal;
            }
        }

        public Halcyon.Framework.Geom.Box OBBobject
        {
            get
            {
                return _OBBobject;
            }
            set
            {
                _OBBobject = value;
            }
        }

        public override LibreMetaverse.Vector3 Velocity
        {
            get
            {
                return _velocity;
            }
            set
            {
                if (_vTarget == LibreMetaverse.Vector3.Zero && value != LibreMetaverse.Vector3.Zero)
                {
                    _lastVelocityNonZero = _scene.CharacterTicks() - 30; //dont begin stopped
                }

                _vTarget = value;
            }
        }

        public LibreMetaverse.Vector3 Acceleration
        {
            get { return _acceleration; }
        }

        public override LibreMetaverse.Quaternion Rotation
        {
            get
            {
                return _rotation;
            }
            set
            {
                _rotation = value;
                //m_log.DebugFormat("[JoltCharacter] new rot={0}", value);
            }
        }

        public override ActorType PhysicsActorType
        {
            get
            {
                return ActorType.Agent;
            }
        }

        public override bool IsPhysical
        {
            get
            {
                return true;
            }
        }

        public bool Flying
        {
            get
            {
                return _flying;
            }
            set
            {
                _flying = value;
            }
        }

        /// <summary>
        /// The avatar is sitting on the ground (<c>SIT_GROUND_CONSTRAINED</c>) and is held (ADR physics/0008 item 6): it does not slide on any slope and nothing moves it, not another avatar, not a prim's
        /// hit and not <c>llPushObject</c> (the owner's decision of 2026-11-28). A sit on a prim is not this: the avatar moves with the prim.
        /// </summary>
        public bool GroundSitHeld
        {
            get { return _groundSitHeld; }
            set
            {
                bool sat = value && !_groundSitHeld;
                _groundSitHeld = value;

                // An avatar that sits while it slides stops where it is: the hold is against anything that would move it, the velocity it had included.
                if (sat) ClearCarriedVelocity();
            }
        }

        private volatile bool _groundSitHeld;

        public bool SetAirBrakes
        {
            get
            {
                return _brakes;
            }
            set
            {
                _brakes = value;
            }
        }

        public bool SetAlwaysRun
        {
            get
            {
                return _running;
            }
            set
            {
                _running = value;
            }
        }

        public bool IsColliding
        {
            get
            {
                return _colliding;
            }
            set
            {

            }
        }

        public bool CollidingGround
        {
            get
            {
                return _collidingGround;
            }
            set
            {

            }
        }

        /// <summary>
        /// What holds the avatar up that it cannot stand on properly, as of the last move (Second Life's Striding: "when the avatar is stuck on the edge of an object or on top of another avatar"; the
        /// rule is Halcyon's reading of that sentence, <see cref="ClassifyPerch"/>). None when the avatar is not on the ground.
        /// </summary>
        public Perch Perched
        {
            get { return _collidingGround ? (Perch)_perch : Perch.None; }
        }

        /// <summary>The last move's <see cref="Perched"/> (read by the region's thread, written by the physics thread).</summary>
        private volatile int _perch;

        /// <summary>
        /// Whether what the avatar rests on, as the move that has just been made left it, is another avatar (always: the rounded head of a capsule holds no one still) or the rim of an object: a prim's edge
        /// that the capsule's foot rests on with its axis past it (a contact tilted by <see cref="PERCH_MIN_TILT_COS"/> or more, or a face too steep to stand on) and nothing of that prim under the axis. A flat
        /// floor, a slope (a tilted face of the prim has the axis over it), the terrain at any angle (a hill is not the edge of an object) and the air are not. The avatar may be held there at rest (friction) or
        /// slide off at once: how long it stays is the physics', the state is the contact's.
        /// </summary>
        private Perch ClassifyPerch(GroundState state)
        {
            if (_flying || (state != GroundState.OnGround && state != GroundState.OnSteepGround)) return Perch.None;

            BodyID ground = new BodyID(_character.GroundBodyId);
            if (_scene.World.IsTerrain(ground)) return Perch.None;

            PhysicsActor actor = _scene.ActorForBody(ground);
            JoltCharacter other = actor as JoltCharacter;
            if (other != null) return ReferenceEquals(other, this) ? Perch.None : Perch.OnAvatar;
            if (!(actor is JoltPrim)) return Perch.None;

            float cos = _character.GroundNormal.Z;
            if (cos >= PERCH_MIN_TILT_COS) return Perch.None;

            // Tilted contact: a slope of the prim (its face is under the capsule's axis) or its rim (the axis is past it). A ray from the foot sphere's centre straight down, as far as a plane of the contact's
            // tilt is under it, tells which: a hit on the prim under the axis is a slope.
            System.Numerics.Vector3 centre = _character.Position;
            System.Numerics.Vector3 foot = new System.Numerics.Vector3(centre.X, centre.Y, centre.Z - this.CylinderHalfHeight);
            float reach = _radius / Math.Max(cos, PERCH_MIN_COS) + PERCH_RAY_MARGIN;
            RayHit hit;
            ClimbSurface kind;
            JoltPrim prim;
            if (FirstClimbHit(foot, new System.Numerics.Vector3(0f, 0f, -reach), out hit, out kind, out prim) && hit.Body == ground) return Perch.None;

            return Perch.OnRim;
        }

        /// <summary>The cosine of the tilt of a contact under which the capsule's foot is taken to rest on a face and not on a rim (10 degrees: an avatar's axis 0.04 m past an edge): a hold against flicker at the edge of every step.</summary>
        private static readonly float PERCH_MIN_TILT_COS = (float)Math.Cos(10.0 * Math.PI / 180.0);

        /// <summary>The smallest cosine of a contact's tilt the rim probe reaches for (a face steeper than this is a wall: the ray reaches as far as for 80 degrees).</summary>
        private const float PERCH_MIN_COS = 0.17f;

        /// <summary>How far past the distance of a plane of the contact's tilt the rim probe's ray reaches, in metres: the padding and the stick-to-floor's slack.</summary>
        private const float PERCH_RAY_MARGIN = 0.05f;

        public bool CollidingObj
        {
            get
            {
                return _colliding && !_collidingGround;
            }
            set
            {

            }
        }

        /// <summary>
        /// The walk the key gives, as the avatar has it now: the ramped target (<see cref="RampedTarget"/>) with its change limited by traction (<see cref="UpdateCommandVelocity"/>, brief 116). It is
        /// worked out once at the start of each move and is the same for every reader in that move.
        /// </summary>
        private LibreMetaverse.Vector3 VTargetWithRunAndRamp
        {
            get { return _command; }
        }

        /// <summary>The walk the key gives as the avatar has it after the last move (its change a move is limited by traction: brief 116).</summary>
        private LibreMetaverse.Vector3 _command;

        /// <summary>A turn, reversal or slowing with the key held is under way: it has the pivot's limit until the walk reaches its target (<see cref="UpdateCommandVelocity"/>).</summary>
        private bool _pivoting;

        /// <summary>What the key asks for, ramped from a standstill over <see cref="VELOCITY_RAMPUP_TIME"/> (the upper bound of what a person manages: the traction limit only bites below it).</summary>
        private LibreMetaverse.Vector3 RampedTarget
        {
            get
            {
                if (_vTarget == LibreMetaverse.Vector3.Zero)
                    return LibreMetaverse.Vector3.Zero;

                LibreMetaverse.Vector3 baseTarget = _vTarget;

                if (_running && !_flying)
                {
                    baseTarget *= 2.0f;
                }

                return ComputeVelocityRamp(baseTarget);
            }
        }

        /// <summary>
        /// Called once at the start of every move (brief 116): the walk the key gives moves toward the ramped target by no more than traction allows. Where the rule does not apply (see
        /// <see cref="TractionAcceleration"/>) the walk is the ramped target, as it always was; a key let go is zero at once, as it always was.
        /// </summary>
        private void UpdateCommandVelocity(float seconds)
        {
            LibreMetaverse.Vector3 target = RampedTarget;
            float aMax;
            if (target == LibreMetaverse.Vector3.Zero || !(seconds > 0f) || !TractionAcceleration(out aMax))
            {
                _command = target;
                _pivoting = false;
                return;
            }

            float cx = _command.X, cy = _command.Y;
            float dx = target.X - cx, dy = target.Y - cy;
            float speed = (float)Math.Sqrt(cx * cx + cy * cy);
            float length = (float)Math.Sqrt(dx * dx + dy * dy);

            // A start, or more speed in about the direction it has: the push-off, a_max. A turn, a reversal or a slowing with the key held: the planted foot pivots and brakes, which grips far better
            // (TRACTION_TURN_BOOST times a_max on a surface as grippy as the terrain: a turn there takes a frame or two as it always did; the share of the terrain's a_max, squared, on a slipperier one).
            float pivotShare = 0f;
            if (speed >= 1e-3f)
            {
                float tspeed = (float)Math.Sqrt(target.X * target.X + target.Y * target.Y);
                float cos = tspeed > 1e-3f ? (cx * target.X + cy * target.Y) / (speed * tspeed) : -1f;
                pivotShare = (dx * cx + dy * cy) < 0f ? 1f : Math.Min(1f, Math.Max(0f, 1f - cos));
            }

            // A turn goes on until the walk has arrived at its target: a reversal passes through a standstill and the second half of it is still the turn, not a start.
            if (_pivoting) pivotShare = 1f;
            else if (pivotShare > 0f) _pivoting = true;

            float grip = Math.Min(1f, aMax / TractionLimit(Material.GROUND));
            float allowed = aMax * seconds * (1f + (TRACTION_TURN_BOOST - 1f) * grip * grip * pivotShare);
            if (length > allowed)
            {
                dx *= allowed / length;
                dy *= allowed / length;
            }
            else
            {
                _pivoting = false;
            }

            _command = new LibreMetaverse.Vector3(cx + dx, cy + dy, target.Z);
        }

        /// <summary>a_max, m/s^2, of a surface: k mu g of the shoes' pair with it, never below <see cref="MIN_TRACTION_ACCELERATION"/>; a friction that is not a number or is negative is the shoes' own row's.</summary>
        private static float TractionLimit(Material surface)
        {
            float g = Math.Abs(Settings.Instance.Gravity);
            float mu = Material.CombineDynamicFriction(MATERIAL, surface);
            if (!float.IsFinite(mu) || mu < 0f) mu = MATERIAL.DynamicFriction;
            float limit = TRACTION_FACTOR * mu * g;
            if (!float.IsFinite(limit)) limit = TRACTION_FACTOR * MATERIAL.DynamicFriction * g;
            return Math.Max(limit, MIN_TRACTION_ACCELERATION);
        }

        /// <summary>
        /// Whether the traction limit applies to the avatar's own walk in this move, and its a_max (brief 116). It applies on the ground the controller reports standing on (<c>OnGround</c>), with the pair of
        /// brief 111. Not in flight, in the air (a jump or a fall keeps its momentum), on a ground sit, on a slope the shoes cannot hold, while a push goes on; a sit on a prim has no character. A ride is not
        /// exempt: the walk is the avatar's own on the floor, the floor's velocity is added to it and is not the avatar's to limit.
        /// </summary>
        private bool TractionAcceleration(out float aMax)
        {
            aMax = 0f;
            Material pair;
            if (_flying || _groundSitHeld || _pushGoingOn || !_collidingGround || !ShoesHoldTheGround(out pair)) return false;

            aMax = TractionLimit(pair);
            return true;
        }

        private LibreMetaverse.Vector3 ComputeVelocityRamp(LibreMetaverse.Vector3 baseTarget)
        {
            ulong accelerationTime = _scene.CharacterTicks() - _lastVelocityNonZero;
            if (accelerationTime >= VELOCITY_RAMPUP_TIME) return baseTarget; //fully accelerated

            /*
            float x = (float)Math.Pow(2.0, Math.Log(Math.Abs(baseTarget.X) * (((double)accelerationTime / VELOCITY_RAMPUP_TIME)))) * Math.Sign(baseTarget.X);
            float y = (float)Math.Pow(2.0, Math.Log(Math.Abs(baseTarget.Y) * (((double)accelerationTime / VELOCITY_RAMPUP_TIME)))) * Math.Sign(baseTarget.Y);
            float z = (float)Math.Pow(2.0, Math.Log(Math.Abs(baseTarget.Z) * (((double)accelerationTime / VELOCITY_RAMPUP_TIME)))) * Math.Sign(baseTarget.Z);
            */

            //linear ramp
            LibreMetaverse.Vector3 result = baseTarget * ((float)accelerationTime / VELOCITY_RAMPUP_TIME);

            //m_log.DebugFormat("[CHAR]: {0}", result);

            return result;
        }

        public static readonly LibreMetaverse.Vector4 NoCollPlane = new LibreMetaverse.Vector4(0f, 0f, 0f, 1f);
        public LibreMetaverse.Vector4 CollisionPlane
        {
            get
            {
                if (CollidingGround)
                {
                    return _collisionPlane;
                }
                else
                {
                    return NoCollPlane;
                }
            }
        }

        public void AddForce(LibreMetaverse.Vector3 force, ForceType ftype)
        {
            _scene.QueueCommand(new Commands.AddForceCmd(this, force, LibreMetaverse.Vector3.Zero, ftype));
        }

        public void AddAngularForce(LibreMetaverse.Vector3 force, ForceType ftype)
        {

        }

        public void SubscribeCollisionEvents(int ms)
        {

        }

        public void UnSubscribeEvents()
        {

        }

        public void SyncWithPhysics(float timeStep, uint ticksSinceLastSimulate, uint frameNum)
        {
            if (_suspended)
            {
                // character is in the middle of a crossing. we do not simulate
                _lastSync = _scene.CharacterTicks();
                return;
            }

            float secondsSinceLastSync = Math.Min((_scene.CharacterTicks() - _lastSync) * 0.001f, MAX_TIMESTEP);
            //m_log.DebugFormat("[CHAR]: secondsSinceLastSync: {0}", secondsSinceLastSync);

            //sometimes a single quantum doesnt show up here, and the calculation returns a zero
            if (secondsSinceLastSync < MIN_TIMESTEP)
            {
                secondsSinceLastSync = MIN_TIMESTEP;
            }

            UpdateCommandVelocity(secondsSinceLastSync);
            ResolveJumpRequest();
            if ((_climbPhase == CLIMB_RISE || _climbPhase == CLIMB_OVER) && ClimbMove(secondsSinceLastSync, frameNum)) return;

            _velocityAtMoveStart = _velocity;
            CarryMomentumIntoTheAir();
            _fallingMove = IsInTheAir;
            _airborneMove = _flying || !_collidingGround;

            AccumulateGravity(secondsSinceLastSync);
            ApplyFallingDrag(secondsSinceLastSync);
            DecayForces(secondsSinceLastSync);
            HoldOrSlideOnSlope(secondsSinceLastSync);

            LibreMetaverse.Vector3 cforces = _cForcesAreLocal ? _cForces * _rotation : _cForces;
            cforces = _groundSitHeld ? LibreMetaverse.Vector3.Zero : cforces.WithZ(0);

            LibreMetaverse.Vector3 vCombined = LimitSpeed(ApplyAirBrakes(_vGravity + _vForces + cforces + this.CommandVelocity)) * secondsSinceLastSync;
            //m_log.DebugFormat("[CHAR]: vGrav: {0}, vForces: {1}, cForces: {2}, vTarget {3}", _vGravity, _vForces, cforces, this.VTargetWithRunAndRamp);

            // A move with nothing commanded is still made on a floor that rides and moves: the move adds the floor's velocity. A still avatar on a tilted moving floor (the slope's hold takes gravity's step
            // away, a ground sit takes the rest) was left behind by it (owner card 37, finding 65).
            // An avatar held up by another avatar or an object's rim makes its move too (a zero one, which keeps the controller's contacts and so the perch current): what holds it up may be moved or removed.
            if (vCombined == LibreMetaverse.Vector3.Zero && !OnAMovingFloor() && Perched == Perch.None)
            {
                // An idle move (hovering, with nothing commanded) is a move that took the time since the last one: the clock is read again here, or the next move after a stretch of idleness, a flight turned
                // off in the air, integrated up to the cap of 0.5 s at once (the first step of a fall from a hover dropped 2.43 m at 4.85 m/s, whatever the height: brief 114).
                _lastSync = _scene.CharacterTicks();
                _achievedShortfall = LibreMetaverse.Vector3.Zero;
                SetVelocityAndRequestTerseUpdate(secondsSinceLastSync, LibreMetaverse.Vector3.Zero, false);
                ReportCollisionsFromLastFrame(frameNum);
                if (_climbPhase == CLIMB_SETTLE) CheckSettled();
                return;
            }

            LibreMetaverse.Vector3 lastPosition = _position;
            _shiftOfThisMove = LibreMetaverse.Vector3.Zero;
            Move(vCombined, secondsSinceLastSync);
            _position = PhysUtil.JoltVectorToOmv(_character.Position);
            _lastSync = _scene.CharacterTicks();

            //take into account any movement not accounted for by the other calculations
            //this is due to collision
            // What the ride's displacement shifted the character by (the workaround) is not what the controller failed to do of what was asked: the velocity reported is what the ground's velocity says, as it was, and not the shift over the time
            // (a deck that was moved by 2 m would have been reported as the avatar's own 60 m/s).
            LibreMetaverse.Vector3 vColl = (_position - lastPosition) - vCombined - _shiftOfThisMove;
            //m_log.InfoFormat("vColl {0} {1} PosDiff: {2} Expected: {3}", vColl, flags, _position - lastPosition, vCombined);
            //m_log.DebugFormat("[CHAR]: vColl: {0}", vColl);

            // The PhysX controller's collision flags: down (it stands on something, walkable or
            // not), or any collision at all.
            GroundState groundState = _character.GroundState;
            // Steep ground counts as standing on something, unless the avatar is rising: a jump that touches the side of a prim with the foot's hemisphere (a prim that hit the avatar in mid-jump) is not
            // standing on it, and was cut short at the touch, the rise zeroed and the stick-to-floor pass pulling the avatar down (brief 79d: a hit cut a jump from 0.50 to 0.44 m).
            bool collidingDown = groundState == GroundState.OnGround || (groundState == GroundState.OnSteepGround && _vForces.Z <= 0f);
            bool collided = _hits.Count > 0 || groundState != GroundState.InAir;
            _perch = (int)ClassifyPerch(groundState);

            _hitNormals.Clear();
            foreach (CharacterContact hit in _hits) _hitNormals.Add(PhysUtil.JoltVectorToOmv(hit.ContactNormal));

            ProcessHits(vCombined, collidingDown, secondsSinceLastSync);

            if (!collidingDown) _rideOnBehavior.AvatarNotStandingOnPrim();

            //negative z in vcoll while colliding down is due to gravity/ground collision, dont report it
            float gravityPushback = Math.Abs(_vGravity.Z) * secondsSinceLastSync;
            if (collidingDown && vColl.Z > 0 && Math.Abs(vColl.Z - gravityPushback) < GRAVITY_PUSHBACK_DIFF_TOLERANCE) vColl = vColl.WithZ(0);
            //m_log.DebugFormat("[CHAR]: vColl: {0} gravityPushback {1} collidingDown:{2}", vColl, gravityPushback, collidingDown);

            if (collided)
            {
                _colliding = true;
                if (collidingDown)
                {
                    _collidingGround = true;
                    _lastGroundContactTicks = _scene.CharacterTicks();

                    // Flying does not end on a touch (ADR physics/0008 item 8): flight is the viewer's fly control alone, which the region applies at each agent update, and a viewer lands by its own
                    // rule (the down control held, its feet within 0.25 m of what is under it, under 4 m/s across). Brushing the ground or a prim while moving level keeps the avatar flying.
                    _vGravity = LibreMetaverse.Vector3.Zero;
                    _vForces = _vForces.WithZ(0.0f);
                    if (!_flying) _vTarget = _vTarget.WithZ(0.0f);

                    // Landing with a key still down: the walk the key gave in the air is the key's again, not carried as well (the avatar would double its speed at every curb).
                    if (_fallingMove)
                    {
                        TakeTheKeysWalkOffTheCarriedVelocity();
                        // Landing on a floor that rides: its velocity is added to the avatar's by the next move, so what the avatar carries from it is not carried twice.
                        if (_foldedFloor != LibreMetaverse.Vector3.Zero && FloorRides())
                        {
                            _vForces = _vForces.WithX(_vForces.X - _foldedFloor.X).WithY(_vForces.Y - _foldedFloor.Y);
                        }

                        _foldedFloor = LibreMetaverse.Vector3.Zero;
                    }
                }
                else
                {
                    _collidingGround = false;
                    // A touch of anything but the ground takes off the own velocity only what ran into the touched thing (ADR physics/0008 item 3): it used to zero all of it, so that a hit
                    // in the air cut a jump short and a push by a prim was undone by the next touch.
                    LoseVelocityIntoTouched();
                }
            }
            else
            {
                // A controller crossing from the flat onto a slope (or over the seam between two
                // triangles) can lose the ground for a move without having left it. That is not
                // falling: hold the flags, which the scene presence reads for its animations and
                // its jump, for a few moves, unless the avatar is plainly going up or down.
                bool onTheGroundStill = _collidingGround && !_flying
                    && _scene.CharacterTicks() - _lastGroundContactTicks <= GROUND_CONTACT_GRACE
                    && Math.Abs(_position.Z - lastPosition.Z) < GROUND_CONTACT_GRACE_MAX_RISE;
                if (!onTheGroundStill)
                {
                    bool leftTheGround = _collidingGround && !_flying;
                    _colliding = false;
                    _collidingGround = false;

                    if (leftTheGround)
                    {
                        // Off a ledge: what the key gives is the avatar's own from the move it left in, so that letting the key go at the edge keeps it.
                        LibreMetaverse.Vector3 walk = this.VTargetWithRunAndRamp + _rideVelocity;
                        _vForces = _vForces.WithX(_vForces.X + walk.X).WithY(_vForces.Y + walk.Y);
                        _foldedFloor = _rideVelocity.WithZ(0f);
                        _wasAirborne = true;
                    }
                }
            }

            if (frameNum % 3 == 0)
            {
                CheckAvatarNotBelowGround();
            }

            SetVelocityAndRequestTerseUpdate(secondsSinceLastSync, AchievedShortfall(vColl, secondsSinceLastSync, collidingDown), groundState == GroundState.OnGround);
            ReportCollisionsFromLastFrame(frameNum);

            if (!_position.ApproxEquals(lastPosition, POSITION_COMPARISON_TOLERANCE))
            {
                RequestPhysicsPositionUpdate();
            }

            if (_climbPhase == CLIMB_SETTLE) CheckSettled();
        }

        /// <summary>
        /// The PhysX controller's Move: displaces the capsule, sliding along what it hits, climbing
        /// steps and walkable slopes, and carried by a prim it rides on. What it hits is left in
        /// <see cref="_hits"/>.
        /// </summary>
        private void Move(LibreMetaverse.Vector3 displacement, float seconds)
        {
            System.Numerics.Vector3 velocity = PhysUtil.OmvVectorToJolt(displacement) / seconds;

            // PhysX carried a controller with what it stood on when the behaviour callback said
            // so (CharacterRideOnBehavior). Jolt carries nothing by itself; the velocity of the
            // ground under us is added instead. It is read again here because the step has
            // moved things since the last move.
            _character.UpdateGroundVelocity();
            _rideBody = default(BodyID);
            _ridePrim = null;
            _rideSpin = System.Numerics.Vector3.Zero;
            _rideVelocity = LibreMetaverse.Vector3.Zero;
            if (_character.GroundState == GroundState.OnGround)
            {
                _primedRide = null;   // the controller knows the ground now: the seed is not needed
                if (_rideOnBehavior.IsRideOnBody(new BodyID(_character.GroundBodyId)))
                {
                    velocity += _character.GroundVelocity;
                    PutWhereTheDeckHasCarriedIt(new BodyID(_character.GroundBodyId), seconds, _character.GroundVelocity);   // the workaround above: the move ends where the deck's displacement puts it
                    _rideVelocity = PhysUtil.JoltVectorToOmv(_character.GroundVelocity);
                    _rideBody = new BodyID(_character.GroundBodyId);
                    _ridePrim = _scene.ActorForBody(_rideBody) as JoltPrim;
                    // what the floor's own spin adds at the avatar's feet to the body's linear velocity (the hit rule reads the body's velocity as it is during the step, not as the move left it)
                    _rideSpin = _character.GroundVelocity - _scene.World.Bodies.GetLinearVelocity(_rideBody);
                }

                velocity = KeepSpeedUpWalkableSlope(velocity);
            }
            else
            {
                CarryThePrimedRide(ref velocity, seconds);   // an avatar made on its ride (see PrimeTheRide)
            }

            _hits.Clear();
            _character.LinearVelocity = velocity;
            _character.ExtendedUpdate(seconds, UpdateSettings, JoltWorld.MovingLayer, _scene.World.System, _scene.World.TempAllocator);
            RecordTheDeckPoint(_rideBody);   // follow the deck's point from this move to the next (the workaround above); nothing when it rides nothing

            AddAvatarsTouched(PhysUtil.OmvVectorToJolt(displacement));
            PlaceInnerBody(false);
        }

        /// <summary>
        /// The vertical speed of moving along the ground's plane at the given horizontal velocity:
        /// positive uphill, negative downhill, zero on the flat or on ground too steep to walk.
        /// </summary>
        private float WalkableSlopeRise(float vx, float vy)
        {
            System.Numerics.Vector3 normal = _character.GroundNormal;
            if (normal.Z <= 0f || normal.Z >= 0.9999f || _character.IsSlopeTooSteep(normal))
            {
                return 0f;
            }

            return -(normal.X * vx + normal.Y * vy) / normal.Z;
        }

        /// <summary>
        /// PHYSX DIFFERENCE: none, deliberately. PhysX's controller lifted itself by its step
        /// offset, moved sideways, and came down again, so it climbed a walkable slope at its
        /// full horizontal speed. A Jolt controller slides along the slope instead, which keeps
        /// only cos(angle) of the speed (half at 45 degrees). Moving along the ground's plane at
        /// the same horizontal speed restores it.
        /// </summary>
        private System.Numerics.Vector3 KeepSpeedUpWalkableSlope(System.Numerics.Vector3 velocity)
        {
            System.Numerics.Vector3 normal = _character.GroundNormal;
            if (normal.Z <= 0f || normal.Z >= 0.9999f || _character.IsSlopeTooSteep(normal))
            {
                return velocity;
            }

            float rise = WalkableSlopeRise(velocity.X, velocity.Y);
            if (rise > 0f)
            {
                velocity.Z += rise;
            }

            return velocity;
        }

        /// <summary>
        /// Another avatar that the controller ended a move against, without running into it
        /// during the move, still counts as hit while walking. PhysX's controller stopped short
        /// of others by its contact offset and reported them each move; a Jolt controller ends
        /// at its padding from an avatar that was pushed away by our last move, and reports
        /// nothing, so the touch would end and begin every other frame.
        /// </summary>
        private void AddAvatarsTouched(System.Numerics.Vector3 displacement)
        {
            if (displacement.X == 0f && displacement.Y == 0f) return;

            foreach (CharacterContact contact in _character.GetActiveContacts())
            {
                if (contact.WasDiscarded) continue;

                // The contact's own distance is not reliably the one at the end of the move, so
                // the gap between the two upright capsules is measured.
                // Not this avatar's own inner body: it is where the controller is, and a contact with it that the move did not discard
                // (Jolt picks the direction of such a deep contact arbitrarily; towards -x it was kept) would count as another avatar
                // walked into, and ProcessHits would push this avatar by its own move again: twice the speed, towards -x only.
                JoltCharacter other = _scene.ActorForBody(contact.BodyB) as JoltCharacter;
                if (other == null || ReferenceEquals(other, this) || other.Disposed || GapTo(other) > CONTACT_OFFSET + 0.005f) continue;

                bool reported = false;
                foreach (CharacterContact hit in _hits)
                {
                    if (hit.BodyB == contact.BodyB)
                    {
                        reported = true;
                        break;
                    }
                }

                if (!reported) _hits.Add(contact);
            }
        }

        /// <summary>
        /// The distance between this avatar's capsule and another's.
        /// </summary>
        private float GapTo(JoltCharacter other)
        {
            System.Numerics.Vector3 ours = _character.Position;
            System.Numerics.Vector3 theirs = other._character.Position;

            float horizontal = new System.Numerics.Vector2(ours.X - theirs.X, ours.Y - theirs.Y).Length();
            float vertical = Math.Max(Math.Abs(ours.Z - theirs.Z) - (this.CylinderHalfHeight + other.CylinderHalfHeight), 0f);

            return (float)Math.Sqrt(horizontal * horizontal + vertical * vertical) - _radius - other._radius;
        }

        /// <summary>
        /// PhysX's controller filter: it collided with the groups Character, Ground and Normal
        /// only, so not with phantom or volume-detect prims. Called during a move.
        /// </summary>
        private bool OnContactValidate(CharacterVirtual character, in CharacterContact contact)
        {
            if (contact.IsSensorB || contact.BodyB == _innerBody) return false;

            JoltPrim prim = _scene.ActorForBody(contact.BodyB) as JoltPrim;
            if (prim != null)
            {
                CollisionGroupFlag group = prim.ContactFilter.Group;
                return group == CollisionGroupFlag.Normal;
            }

            return true;
        }

        /// <summary>
        /// The PhysX controller's hit reports. Called during a move, on the simulation thread.
        /// </summary>
        private void OnControllerContact(CharacterVirtual character, in CharacterContact contact, ref CharacterContactSettings settings)
        {
            // The PhysX controller was moved only by its own moves (and riding): a physical prim
            // running into it did not push it. It pushed nothing either; KickOrRideOnPrim does.
            settings.CanReceiveImpulses = false;
            if (contact.MotionTypeB == MotionType.Dynamic)
            {
                settings.CanPushCharacter = false;
            }

            _hits.Add(contact);
        }

        /// <summary>
        /// What the PhysX engine did for each hit report: records what was touched, kicks physical
        /// prims, notes what we stand on, and pushes avatars we walk into.
        /// </summary>
        /// <param name="displacement">The move's displacement before collisions</param>
        /// <param name="seconds">The time the move covered</param>
        private void ProcessHits(LibreMetaverse.Vector3 displacement, bool collidingDown, float seconds)
        {
            if (collidingDown)
            {
                UpdateCollisionPlane();
            }

            // PhysX split a move into an upward, a sideways and a downward sweep and reported
            // each sweep's direction and length with its hits. A Jolt contact is vertical when its
            // normal is (what we stand on or bump our head on); anything else was hit sideways.
            LibreMetaverse.Vector3 side = displacement.WithZ(0);
            float sideLength = side.Length();
            LibreMetaverse.Vector3 sideDirection = sideLength > 0 ? side / sideLength : LibreMetaverse.Vector3.Zero;
            float cosSlope = (float)Math.Cos(MAX_WALKABLE_SLOPE * LibreMetaverse.Utils.DEG_TO_RAD);

            // One report per thing hit and per sweep direction, as PhysX's sweeps reported each
            // shape once; Jolt may report a body more than once during a move (stairs, sticking).
            HashSet<(object, int)> seen = new HashSet<(object, int)>();

            foreach (CharacterContact hit in _hits)
            {
                LibreMetaverse.Vector3 normal = PhysUtil.JoltVectorToOmv(hit.ContactNormal);
                int verticalDirection = normal.Z >= cosSlope ? -1 : (normal.Z <= -cosSlope ? 1 : 0);

                if (_scene.World.IsTerrain(hit.BodyB))
                {
                    //ground
                    _collisionsLastFrame.Add(TerrainKey);
                    _rideOnBehavior.AvatarNotStandingOnPrim();
                    continue;
                }

                PhysicsActor otherActor = _scene.ActorForBody(hit.BodyB);

                JoltPrim otherPrim = otherActor as JoltPrim;
                if (otherPrim != null)
                {
                    JoltPrim part = otherPrim.PartForSubShape(hit.SubShapeIDB.Value);
                    _collisionsLastFrame.Add(part);

                    if (!seen.Add((otherPrim, verticalDirection))) continue;

                    if (otherPrim.IsPhysical &&
                        otherPrim.PhysicsActorType == ActorType.Prim &&
                        otherPrim.CollisionGrp != CollisionGroupFlag.PhysicalPhantom)
                    {
                        if (verticalDirection != 0)
                        {
                            KickOrRideOnPrim(otherPrim, PhysUtil.JoltVectorToOmv(hit.Position), new LibreMetaverse.Vector3(0f, 0f, verticalDirection), 0f, seconds);
                        }
                        else
                        {
                            KickOrRideOnPrim(otherPrim, PhysUtil.JoltVectorToOmv(hit.Position), sideDirection, sideLength, seconds);
                        }
                    }
                    else if (verticalDirection != 0)
                    {
                        _rideOnBehavior.AvatarNotStandingOnPrim();
                    }

                    continue;
                }

                JoltCharacter otherChar = otherActor as JoltCharacter;
                if (otherChar != null && seen.Add((otherChar, verticalDirection)))
                {
                    // Standing on another avatar's head or under its feet pushes nothing sideways: the capsules are rounded and slide apart.
                    OnControllerHit(otherChar, verticalDirection != 0 ? LibreMetaverse.Vector3.Zero : side, seconds);
                }
            }

            _hits.Clear();
        }

        private void CheckAvatarNotBelowGround()
        {
            float groundHeight = _scene.TerrainChannel.CalculateHeightAt(_position.X, _position.Y);
            if (_position.Z < groundHeight)
            {
                _vForces = LibreMetaverse.Vector3.Zero;
                _vGravity = LibreMetaverse.Vector3.Zero;
                _vTarget = LibreMetaverse.Vector3.Zero;

                //place the avatar a decimeter above the ground
                _position = _position.WithZ(groundHeight + (_height / 2.0f) + 0.1f);
                _character.Position = PhysUtil.OmvVectorToJolt(_position);
                PlaceInnerBody(true);
            }
        }

        private static JoltPrim RootOf(JoltPrim part)
        {
            return part.IsChild && part.Parent != null ? part.Parent : part;
        }

        private void ReportCollisionsFromLastFrame(uint frameNum)
        {
            IList<JoltPrim> partsThatNeedDelete = DumpContinuingExternalCollisionsToLastFrame();

            //try to optimize the common case where the collision set hasnt changed
            if (_collisionsLastFrame.Count == _collisionsTwoFramesAgo.Count &&
                _collisionsLastFrame.SetEquals(_collisionsTwoFramesAgo) &&
               ( partsThatNeedDelete == null || partsThatNeedDelete.Count == 0))
            {
                ReportContinuingCollisionList(frameNum, _collisionsLastFrame);
                _collisionsLastFrame.Clear();
                return;
            }

            IEnumerable<object> continuingCollisions = _collisionsLastFrame.Intersect(_collisionsTwoFramesAgo);
            IEnumerable<object> newCollisions = _collisionsLastFrame.Except(_collisionsTwoFramesAgo);
            IEnumerable<object> endedCollisions = _collisionsTwoFramesAgo.Except(_collisionsLastFrame);

            ReportNewCollisions(newCollisions);
            ReportNewCollisions(partsThatNeedDelete);

            ReportEndedCollisions(endedCollisions);
            ReportEndedCollisions(partsThatNeedDelete);

            if (partsThatNeedDelete != null)
            {
                foreach (JoltPrim part in partsThatNeedDelete)
                {
                    RemoveExternalCollidingPrimShape(part, RootOf(part));
                }
            }

            ReportContinuingCollisionList(frameNum, continuingCollisions);

            SendCollisionUpdate(new CollisionEventUpdate { Type = CollisionEventUpdateType.CharacterCollisionsChanged });

            HashSet<object> oldTwoFramesAgo = _collisionsTwoFramesAgo;
            oldTwoFramesAgo.Clear();

            _collisionsTwoFramesAgo = _collisionsLastFrame;
            _collisionsLastFrame = oldTwoFramesAgo;
        }

        private void ReportEndedCollisions(IEnumerable<object> endedCollisions)
        {
            if (endedCollisions == null) return;

            foreach (object touched in endedCollisions)
            {
                JoltPrim part = touched as JoltPrim;
                if (part != null)
                {
                    JoltPrim primActor = RootOf(part);

                    if (!primActor.Disposed &&
                        (primActor.JoltProperties.WantsCollisionNotification || primActor.JoltProperties.ChildrenWantCollisionNotification))
                    {
                        primActor.OnCharacterContactChangeSync(part, this, CollisionEventUpdateType.CollisionEnded);
                    }

                    //send the collision update to the scene presence
                    SendCollisionUpdate(new CollisionEventUpdate
                    {
                        Type = CollisionEventUpdateType.CollisionEnded,
                        OtherColliderLocalId = primActor.LocalID,
                        OtherColliderUUID = primActor.Uuid
                    });

                    int count;
                    if (_collidingPrims.TryGetValue(primActor, out count))
                    {
                        --count;
                        if (count == 0)
                        {
                            _collidingPrims.Remove(primActor);
                        }
                        else
                        {
                            _collidingPrims[primActor] = count;
                        }
                    }
                }
                else
                {
                    //terrain?
                    if (touched == TerrainKey)
                    {
                        //send the collision update to the scene presence
                        SendCollisionUpdate(new CollisionEventUpdate
                        {
                            Type = CollisionEventUpdateType.LandCollisionEnded,
                            CollisionLocation = _position
                        });
                    }
                    else
                    {
                        //character?
                        JoltCharacter otherChar = touched as JoltCharacter;
                        if (otherChar != null)
                        {
                            //send the collision update to the scene presence
                            SendCollisionUpdate(new CollisionEventUpdate
                            {
                                Type = CollisionEventUpdateType.CharacterCollisionEnded,
                                OtherColliderLocalId = otherChar.LocalID
                            });
                        }
                    }
                }
            }
        }

        private void ReportNewCollisions(IEnumerable<object> newCollisions)
        {
            if (newCollisions == null) return;

            foreach (object touched in newCollisions)
            {
                JoltPrim part = touched as JoltPrim;
                if (part != null)
                {
                    JoltPrim primActor = RootOf(part);

                    if (!primActor.Disposed &&
                        (primActor.JoltProperties.WantsCollisionNotification || primActor.JoltProperties.ChildrenWantCollisionNotification))
                    {
                        primActor.OnCharacterContactChangeSync(part, this, CollisionEventUpdateType.CollisionBegan);
                    }

                    //send the collision update to the scene presence
                    SendCollisionUpdate(new CollisionEventUpdate
                    {
                        Type = CollisionEventUpdateType.CollisionBegan,
                        OtherColliderLocalId = primActor.LocalID,
                        OtherColliderUUID = primActor.Uuid
                    });

                    int count;
                    if (_collidingPrims.TryGetValue(primActor, out count))
                    {
                        _collidingPrims[primActor] = ++count;
                    }
                    else
                    {
                        _collidingPrims.Add(primActor, 1);
                    }
                }
                else
                {
                    if (touched == TerrainKey)
                    {
                        //send the collision update to the scene presence
                        SendCollisionUpdate(new CollisionEventUpdate
                        {
                            Type = CollisionEventUpdateType.LandCollisionBegan,
                            CollisionLocation = _position
                        });
                    }
                    else
                    {
                        //character?
                        JoltCharacter otherChar = touched as JoltCharacter;
                        if (otherChar != null)
                        {
                            //send the collision update to the scene presence
                            SendCollisionUpdate(new CollisionEventUpdate
                            {
                                Type = CollisionEventUpdateType.CharacterCollisionBegan,
                                OtherColliderLocalId = otherChar.LocalID
                            });
                        }
                    }

                }
            }
        }

        private void ReportContinuingCollisionList(uint frameNum, IEnumerable<object> continuingCollisions)
        {
            if (frameNum % 3 == 0 || frameNum % 4 == 0)
            {
                foreach (object touched in continuingCollisions)
                {
                    JoltPrim part = touched as JoltPrim;
                    if (part != null)
                    {
                        JoltPrim primActor = RootOf(part);

                        //send the collision update to the scene presence
                        SendCollisionUpdate(new CollisionEventUpdate
                        {
                            Type = CollisionEventUpdateType.CollisionContinues,
                            OtherColliderLocalId = primActor.LocalID,
                            OtherColliderUUID = primActor.Uuid
                        });
                    }
                    else
                    {
                        if (touched == TerrainKey)
                        {
                            //send the ground collision update to the scene presence
                            SendCollisionUpdate(new CollisionEventUpdate
                            {
                                Type = CollisionEventUpdateType.LandCollisionContinues,
                                CollisionLocation = _position
                            });
                        }
                        else
                        {
                            JoltCharacter otherChar = touched as JoltCharacter;
                            if (otherChar != null)
                            {
                                //send the ground collision update to the scene presence
                                SendCollisionUpdate(new CollisionEventUpdate
                                {
                                    Type = CollisionEventUpdateType.CharacterCollisionContinues,
                                    OtherColliderLocalId = otherChar.LocalID
                                });
                            }
                        }
                    }

                }
            }
        }

        private IList<JoltPrim> DumpContinuingExternalCollisionsToLastFrame()
        {
            Lazy<List<JoltPrim>> needsDeleteParts = new Lazy<List<JoltPrim>>();
            foreach (var partReportKVP in _externalCollisionReports)
            {
                partReportKVP.Value.Reported = true;

                if (partReportKVP.Value.RemoveAfterReport)
                {
                    needsDeleteParts.Value.Add(partReportKVP.Key);
                }
                else
                {
                    _collisionsLastFrame.Add(partReportKVP.Key);
                }
            }

            if (needsDeleteParts.IsValueCreated)
            {
                return needsDeleteParts.Value;
            }
            else
            {
                return null;
            }
        }

        /// <summary>
        /// The velocity the avatar lacks of (or has beyond) what it was commanded, from the
        /// displacement of the move that is not accounted for by the commanded one.
        /// <para>
        /// A viewer walks an avatar on the last velocity it was told until the next update, and its
        /// own avatar on the keys, correcting when the region's position disagrees. The region must
        /// therefore say the velocity the avatar has, not the one it was asked for: reporting the
        /// commanded velocity of an avatar standing against a wall told the viewer to carry on
        /// through it (the rubber-band of an avatar pushing into something). The shortfall was
        /// also a displacement in metres added to a velocity in metres per second, so it did
        /// next to nothing.
        /// </para>
        /// <para>
        /// On the ground the vertical part is left out: the controller's steps up and down over
        /// a frame's unevenness are not a velocity a viewer should walk on (it follows the ground
        /// by itself), and reporting them made a slide along a wall twitch.
        /// </para>
        /// </summary>
        private LibreMetaverse.Vector3 AchievedShortfall(LibreMetaverse.Vector3 displacementNotCommanded, float seconds, bool collidingDown)
        {
            LibreMetaverse.Vector3 shortfall = displacementNotCommanded / seconds;
            if (collidingDown) shortfall = shortfall.WithZ(0f);

            // Noise: below it, nothing was lost.
            if (shortfall.Length() < ACHIEVED_VELOCITY_NOISE) shortfall = LibreMetaverse.Vector3.Zero;

            // Hysteresis: a slide along a wall differs by a float's last digits from one move to the next.
            if ((shortfall - _achievedShortfall).Length() < ACHIEVED_VELOCITY_NOISE) return _achievedShortfall;

            _achievedShortfall = shortfall;
            return shortfall;
        }

        private void SetVelocityAndRequestTerseUpdate(float secondsSinceLastSync, LibreMetaverse.Vector3 achievedShortfall, bool onGround)
        {
            LibreMetaverse.Vector3 cforces = _cForcesAreLocal ? _cForces * _rotation : _cForces;
            cforces = _groundSitHeld ? LibreMetaverse.Vector3.Zero : cforces.WithZ(0);

            LibreMetaverse.Vector3 oldVelocity = _velocity;
            // A climb's moves are the climb's own velocity, never what the keys ask: that is what a viewer follows
            _velocity = _climbPhase == CLIMB_RISE || _climbPhase == CLIMB_OVER
                ? _climbVelocity
                : LimitSpeed(ApplyAirBrakes(_vGravity + _vForces + cforces + this.CommandVelocity)) + achievedShortfall;

            if (onGround && _velocity.Z == 0f && (_velocity.X != 0f || _velocity.Y != 0f))
            {
                // Climbing or descending a slope at the ground's pace: the velocity a viewer must walk on
                // to follow it. Without it the viewer walks level while the avatar rises.
                _velocity = _velocity.WithZ(WalkableSlopeRise(_velocity.X, _velocity.Y));
            }

            LibreMetaverse.Vector3 velDiff = _velocity - oldVelocity;

            if (_velocity == LibreMetaverse.Vector3.Zero && oldVelocity != LibreMetaverse.Vector3.Zero)
            {
                _acceleration = LibreMetaverse.Vector3.Zero;
                RequestTerseUpdate();
            }
            else
            {
                LibreMetaverse.Vector3 accel = velDiff / secondsSinceLastSync;

                if (velDiff.Length() >= SHARP_VELOCITY_CHANGE)
                {
                    // A hit (or a release): do not wait on the acceleration having changed.
                    _acceleration = accel;
                    RequestTerseUpdate();
                }
                else if (!accel.ApproxEquals(_acceleration, ACCELERATION_COMPARISON_TOLERANCE))
                {
                    _acceleration = accel;
                    RequestTerseUpdate();
                }
            }

            CheckDeadReckoning();
        }

        /// <summary>Asks for a terse update, noting what it will say.</summary>
        private void RequestTerseUpdate()
        {
            _lastSentPosition = _position;
            _lastSentVelocity = _velocity;
            _lastSentTicks = _scene.CharacterTicks();
            RequestPhysicsTerseUpdate();
        }

        /// <summary>
        /// A viewer walks an avatar on the last position and velocity it was told. If that has drifted
        /// from the avatar's own by more than a little (movement the velocity does not carry: a ride, a
        /// push, the slope's curvature), tell it again, at most ten times a second.
        /// </summary>
        private void CheckDeadReckoning()
        {
            ulong now = _scene.CharacterTicks();
            ulong sinceSent = now - _lastSentTicks;
            if (sinceSent < DEAD_RECKONING_MIN_INTERVAL) return;

            LibreMetaverse.Vector3 predicted = _lastSentPosition + _lastSentVelocity * (sinceSent * 0.001f);
            if (LibreMetaverse.Vector3.Distance(predicted, _position) > DEAD_RECKONING_TOLERANCE)
            {
                RequestTerseUpdate();
            }
        }

        /// <summary>The sliding speed along the slope's fall line of a still avatar that cannot stand on it (ADR physics/0008 item 5), m/s.</summary>
        private float _slideSpeed;

        /// <summary>The material of what the avatar stands on: the terrain's, the prim's, or the shoes' own for another avatar.</summary>
        private Material GroundMaterial()
        {
            BodyID ground = new BodyID(_character.GroundBodyId);
            if (_scene.World.IsTerrain(ground)) return Material.GROUND;

            PhysicsActor actor = _scene.ActorForBody(ground);
            JoltPrim prim = actor as JoltPrim;
            if (prim != null) return prim.JoltProperties.MaterialImpl ?? Material.WOOD;

            return MATERIAL;
        }

        /// <summary>
        /// Friction holds a standing avatar on a slope (ADR physics/0008 item 5). A still avatar (no key down) on ground or a prim tilted less than the friction angle of its pair, atan(mu_s) with the
        /// shoes' row against what it stands on, does not move: the step of gravity it would be moved by along the slope is not applied. Above that angle it slides along the fall line at
        /// g (sin theta - mu_k cos theta), as its own velocity. Walking is as ever (to the walkable slope, 65 degrees): an avatar walks up a slope it slides down once it stops. A ground-sitter is held at
        /// any angle.
        /// </summary>
        private void HoldOrSlideOnSlope(float seconds)
        {
            bool still = _vTarget.X == 0f && _vTarget.Y == 0f;
            if (_flying || !_collidingGround || !still)
            {
                _slideSpeed = 0f;
                return;
            }

            GroundState state = _character.GroundState;
            if (state != GroundState.OnGround && state != GroundState.OnSteepGround)
            {
                _slideSpeed = 0f;
                return;
            }

            System.Numerics.Vector3 normal = _character.GroundNormal;
            float cos = normal.Z;
            if (cos >= 0.9999f || cos <= 0f)
            {
                _slideSpeed = 0f;
                return;
            }

            float sin = (float)Math.Sqrt(Math.Max(0f, 1f - cos * cos));
            Material pair = GroundMaterial();
            float muS = Material.CombineStaticFriction(MATERIAL, pair);
            float muK = Material.CombineDynamicFriction(MATERIAL, pair);

            // gravity's step is what would move it along the slope
            _vGravity = LibreMetaverse.Vector3.Zero;

            if (_groundSitHeld)
            {
                _slideSpeed = 0f;
                _vForces = _vForces.WithX(0f).WithY(0f);
                return;
            }

            if (sin <= muS * cos)
            {
                _slideSpeed = 0f;
                return;
            }

            _slideSpeed += Math.Abs(Settings.Instance.Gravity) * (sin - muK * cos) * seconds;
            float horizontal = (float)Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y);
            if (horizontal < 1e-4f) return;

            float dx = normal.X / horizontal, dy = normal.Y / horizontal;
            float want = _slideSpeed * cos;
            float along = _vForces.X * dx + _vForces.Y * dy;
            if (along < want)
            {
                _vForces = _vForces.WithX(_vForces.X + dx * (want - along)).WithY(_vForces.Y + dy * (want - along));
            }
        }

        /// <summary>Not flying and not on the ground: falling, or in a jump.</summary>
        private bool IsInTheAir
        {
            get { return !_flying && !_collidingGround; }
        }

        /// <summary>
        /// What the command adds to the velocity of a move. On the ground and in flight it is the key's, as ever. In the air the key's walk has been folded into the avatar's own velocity
        /// (<see cref="CarryMomentumIntoTheAir"/>), so that it is kept when the key is let go, and the command adds nothing sideways.
        /// </summary>
        private LibreMetaverse.Vector3 CommandVelocity
        {
            get
            {
                LibreMetaverse.Vector3 command = this.VTargetWithRunAndRamp;
                return IsInTheAir ? command.WithX(0f).WithY(0f) : command;
            }
        }

        /// <summary>
        /// The avatar keeps its momentum in the air (ADR physics/0008 item 3). Every way into falling keeps the whole velocity: flight turned off takes the velocity it was reported at into its own
        /// (the upward and sideways part into <c>_vForces</c>, the downward part into <c>_vGravity</c>); leaving the ground (walking or running off a ledge, a jump's take-off) takes the key's walk into
        /// it. Then only gravity and the air act on it. A key held in the air moves the avatar at the larger of its own speed and the walk along the key's direction and never adds to what it carries; a
        /// key pressed from a standstill in mid-air gives the walk, which is kept when the key is let go.
        /// </summary>
        private void CarryMomentumIntoTheAir()
        {
            bool flightEnded = _wasFlying && !_flying;
            bool inTheAir = IsInTheAir;

            if (flightEnded)
            {
                // The velocity the avatar was reported at, command included, is its own now.
                LibreMetaverse.Vector3 v = _velocity;
                _vForces = new LibreMetaverse.Vector3(v.X, v.Y, Math.Max(v.Z, 0f));
                _vGravity = new LibreMetaverse.Vector3(0f, 0f, Math.Min(v.Z, 0f));
            }
            else if (inTheAir && !_wasAirborne)
            {
                // Off a ledge or into a jump: what the key gave on the ground is the avatar's own from here.
                // The floor's own velocity goes with the avatar too (a jump from a moving platform keeps the platform's speed).
                if (_arrivedWithOwnVelocity)
                {
                    // An avatar that arrived with its own velocity (ADR 0050 point 9) was made with what its keys gave in the region it left already in it: a key it holds now is the key held in the air, not a take-off.
                    HoldAKeyInTheAir();
                }
                else
                {
                    LibreMetaverse.Vector3 walk = this.VTargetWithRunAndRamp + _rideVelocity;
                    _vForces = _vForces.WithX(_vForces.X + walk.X).WithY(_vForces.Y + walk.Y);
                }
                _foldedFloor = _rideVelocity.WithZ(0f) + _seededFloor;
                _seededFloor = LibreMetaverse.Vector3.Zero;
            }
            else if (inTheAir)
            {
                HoldAKeyInTheAir();
            }

            _arrivedWithOwnVelocity = false;
            _wasFlying = _flying;
            _wasAirborne = inTheAir || (flightEnded && !_collidingGround);
        }

        /// <summary>A key held in the air: the larger of the avatar's own speed and the walk along the key's direction (it never adds to what the avatar carries).</summary>
        private void HoldAKeyInTheAir()
        {
            LibreMetaverse.Vector3 walk = this.VTargetWithRunAndRamp;
            float speed = (float)Math.Sqrt(walk.X * walk.X + walk.Y * walk.Y);
            if (speed > 1e-4f)
            {
                float dx = walk.X / speed, dy = walk.Y / speed;
                float along = _vForces.X * dx + _vForces.Y * dy;
                if (along < speed) _vForces = _vForces.WithX(_vForces.X + dx * (speed - along)).WithY(_vForces.Y + dy * (speed - along));
            }
        }

        private bool FloorRides()
        {
            _character.UpdateGroundVelocity();
            return _character.GroundState == GroundState.OnGround && _rideOnBehavior.IsRideOnBody(new BodyID(_character.GroundBodyId));
        }

        /// <summary>The avatar stands (or sits) on a floor that rides and that moves: its move carries the avatar even when nothing else moves it. A floor at rest is not one (the hold on a slope stays an idle move).</summary>
        private bool OnAMovingFloor()
        {
            return FloorRides() && _character.GroundVelocity != System.Numerics.Vector3.Zero;
        }

        /// <summary>The floor's velocity that went into the avatar's own at take-off: given back when it lands on a floor that rides (the next move adds that floor's).</summary>
        private LibreMetaverse.Vector3 _foldedFloor;

        /// <summary>On landing with a key down: the part of the carried velocity along the key's direction that is the walk the key gave in the air goes back to the key.</summary>
        private void TakeTheKeysWalkOffTheCarriedVelocity()
        {
            LibreMetaverse.Vector3 walk = this.VTargetWithRunAndRamp;
            float speed = (float)Math.Sqrt(walk.X * walk.X + walk.Y * walk.Y);
            if (speed <= 1e-4f) return;

            float dx = walk.X / speed, dy = walk.Y / speed;
            float along = _vForces.X * dx + _vForces.Y * dy;
            float take = Math.Min(Math.Max(along, 0f), speed);
            _vForces = _vForces.WithX(_vForces.X - dx * take).WithY(_vForces.Y - dy * take);
        }

        private void DecayForces(float secondsSinceLastSync)
        {
            NotePushing();

            if (_vForces == LibreMetaverse.Vector3.Zero) return;

            if (_flying)
            {
                // Flight is driven by the keys: a key takes over from anything pushed.
                if (_vTarget != LibreMetaverse.Vector3.Zero) _vForces = LibreMetaverse.Vector3.Zero;
            }
            else if (_collidingGround)
            {
                // The foot slows the avatar's own velocity on the ground **whether or not a key is held** (ADR physics/0007 item 9, ADR physics/0008 item 1): a held key adds the walk to it and no
                // longer cancels it. The rate is steady (mu_k g, or k mu g for an avatar braking with no key down: brief 111), never a share of the speed, which would never stop it, and no zeroing of a
                // slow velocity is needed (it kept a slow push from ever building up): the step stops a slow avatar by itself. In the air nothing slows it here: the drag of a falling avatar is the
                // air model's.
                float slow = OwnVelocityDeceleration() * secondsSinceLastSync;
                LibreMetaverse.Vector3 along = _vForces.WithZ(0f);
                float speed = along.Length();
                if (speed <= slow)
                {
                    _vForces = LibreMetaverse.Vector3.Zero.WithZ(_vForces.Z);
                }
                else
                {
                    _vForces -= along * (slow / speed);
                }
            }
        }

        /// <summary>Set when an impulse reached this avatar since its last move: another avatar's shove, a prim's exchange, a script's <c>llPushObject</c> or an attachment's <c>llApplyImpulse</c> (<see cref="AddForceSync"/> sets it; <see cref="NotePushing"/> reads and clears it).</summary>
        private bool _pushedSinceLastMove;

        /// <summary>The moves since the last impulse (held at <see cref="PUSH_MEMORY"/> + 1), and whether the push goes on.</summary>
        private int _movesSincePush = PUSH_MEMORY + 1;
        private bool _pushGoingOn;

        /// <summary>
        /// An impulse within this many moves of the one before it is a push that goes on (a script's force pressing a prim into the avatar, another avatar walking into it, a script that pushes it
        /// again and again), not a hit (one exchange, over in a step or two): and a push that goes on goes on until this many moves pass without an impulse. A solver guard, 2: an avatar and a prim
        /// are moved every other step, so an impulse every step, every other step or every third step is one push, and a prim that falls behind the avatar and catches up is not a new one.
        /// </summary>
        private const int PUSH_MEMORY = 2;

        /// <summary>Called once at the start of every move: tells a push that goes on from a single hit.</summary>
        private void NotePushing()
        {
            if (_pushedSinceLastMove)
            {
                if (_movesSincePush <= PUSH_MEMORY) _pushGoingOn = true;
                _movesSincePush = 0;
            }
            else if (_movesSincePush <= PUSH_MEMORY)
            {
                _movesSincePush++;
                if (_movesSincePush > PUSH_MEMORY) _pushGoingOn = false;
            }

            _pushedSinceLastMove = false;
        }

        /// <summary>
        /// The controller reports the avatar standing on ground (<c>OnGround</c>) that the shoes can hold: flat, or tilted less than the friction angle of the pair (tan theta at most mu_s). The
        /// material of what it stands on is the pair's other half. Brief 111's braking and brief 116's traction limit both stand on it.
        /// </summary>
        private bool ShoesHoldTheGround(out Material pair)
        {
            pair = null;
            if (_character.GroundState != GroundState.OnGround) return false;

            pair = GroundMaterial();
            float cos = _character.GroundNormal.Z;
            if (cos < 0.9999f)
            {
                float sin = (float)Math.Sqrt(Math.Max(0f, 1f - cos * cos));
                if (cos <= 0f || sin > Material.CombineStaticFriction(MATERIAL, pair) * cos) return false;
            }

            return true;
        }

        /// <summary>
        /// How fast the avatar's own horizontal velocity on the ground is slowed, m/s^2. **An avatar standing with no key down brakes like a person (brief 111): k mu g**, <see cref="BRAKING_FACTOR"/>
        /// times the sliding friction mu of the shoes with what it stands on (the terrain, a prim's own material, another avatar's shoes), so that a hit or a landing is stopped in a few steps and a
        /// slippery surface still skids. Otherwise the foot's sliding friction as ADR physics/0008 item 1 made it, mu_k g with the shoes' own row, a block's: with a key down (the walk adds to it), on a
        /// slope the shoes cannot hold (tan theta over mu_s of the pair: no planted step grips either, and <see cref="HoldOrSlideOnSlope"/> keeps the real slide), and while a push goes on (an avatar or a
        /// prim that keeps pushing: the avatar resists with its sliding grip, which keeps check 18 and the presses of ADR physics/0008 item 2 as they were). Not here at all: the air and flight, a ground
        /// sit, a ride (the floor's velocity is the controller's, not the avatar's own, which brakes against the floor), a sit on a prim (no character).
        /// </summary>
        private float OwnVelocityDeceleration()
        {
            float g = Math.Abs(Settings.Instance.Gravity);
            float block = Material.AVATAR_SHOES.DynamicFriction * g;

            bool still = _vTarget.X == 0f && _vTarget.Y == 0f;
            Material pair;
            if (!still || _flying || _groundSitHeld || _pushGoingOn || !ShoesHoldTheGround(out pair)) return block;

            // A friction that is not a number or is negative never reaches the avatar's velocity (a NaN there would stay for good: `speed <= NaN` is false): the block's rate then. A material holds
            // only finite values already (Material's setters), so this is the second lock.
            float mu = Material.CombineDynamicFriction(MATERIAL, pair);
            float braking = BRAKING_FACTOR * mu * g;
            return float.IsFinite(braking) && mu >= 0f ? braking : block;
        }

        /// <summary>Where the controller's contacts of the move were, as normals pointing out of the touched thing, for <see cref="LoseVelocityIntoTouched"/> (<see cref="ProcessHits"/> empties <see cref="_hits"/>).</summary>
        private readonly List<LibreMetaverse.Vector3> _hitNormals = new List<LibreMetaverse.Vector3>();

        /// <summary>An avatar in the air that touched something loses the part of its own velocity that went into it, and nothing else.</summary>
        private void LoseVelocityIntoTouched()
        {
            foreach (LibreMetaverse.Vector3 normal in _hitNormals)
            {
                float into = LibreMetaverse.Vector3.Dot(_vForces, normal);
                if (into < 0f) _vForces -= normal * into;
            }
        }

        private void AccumulateGravity(float secondsSinceLastSync)
        {
            if (_flying)
            {
                _vGravity = _vGravity.WithZ(0.0f);
            }
            else
            {
                LibreMetaverse.Vector3 cforces = _cForcesAreLocal ? _cForces * _rotation : _cForces;

                //if we have an upward force, we need to start removing the energy from that before
                //adding negative force to vGravity
                if (_vForces.Z > 0.0f)
                {
                    _vForces = _vForces.WithZ(_vForces.Z + (Settings.Instance.Gravity + cforces.Z) * secondsSinceLastSync);
                    if (_vForces.Z < 0.0f) _vForces = _vForces.WithZ(0.0f);
                }
                else
                {
                    _vGravity = _vGravity.WithZ(_vGravity.Z + (Settings.Instance.Gravity + cforces.Z) * secondsSinceLastSync);
                }
            }
        }

        /// <summary>The avatar's body for the air: a box of <c>llGetAgentSize</c>'s width and depth, upright (the physics character does not turn but about the vertical).</summary>
        private const float AGENT_HALF_WIDTH = 0.45f / 2f, AGENT_HALF_DEPTH = 0.6f / 2f;

        /// <summary>
        /// The air's drag on an avatar that is falling (ADR physics/0007 item 3, decision 12): in the air and not flying, a jump's airborne phase included; standing, walking, running and flying are the
        /// person's alone. The faces are the avatar's bounding box with the air model's plate (Cp 1.17, Cf 0.005, density by height, the air's own velocity from the scene: still until the wind brief), and
        /// the force slows the speed the avatar has by gravity and by a push: its terminal speed comes from the drag (58 m/s at 70 kg) where a clamp of 55 m/s was. The solver guard of the air model: in one move the
        /// drag never removes more than the speed relative to the air.
        /// </summary>
        private void ApplyFallingDrag(float seconds)
        {
            if (_flying || _collidingGround || !(_mass > 0f)) return;

            System.Numerics.Vector3 position = PhysUtil.OmvVectorToJolt(_position);
            System.Numerics.Vector3 air = _scene.AirVelocityAt(position);
            System.Numerics.Vector3 velocity = PhysUtil.OmvVectorToJolt(_vGravity + _vForces);
            System.Numerics.Vector3 u = velocity - air;
            float relativeSpeed = u.Length();
            if (relativeSpeed < 1e-3f) return;

            float height = Math.Max(_height, 0.1f);
            float rho = Atmosphere.AirDensity(_position.Z - (_scene.RegionSettings != null ? (float)_scene.RegionSettings.WaterHeight : 0f));
            System.Numerics.Quaternion yaw = PhysUtil.OmvRotationToJolt(_rotation);
            System.Numerics.Vector3 force = System.Numerics.Vector3.Zero;
            foreach (AirFace f in AirFaceBuilder.BoxFaces(new System.Numerics.Vector3(AGENT_HALF_WIDTH, AGENT_HALF_DEPTH, height / 2f)))
            {
                System.Numerics.Vector3 n = System.Numerics.Vector3.Transform(f.Normal, yaw);
                float un = System.Numerics.Vector3.Dot(u, n);
                if (un > 0f) force -= 0.5f * rho * JoltPrim.AIR_CP * f.Area * un * un * n;
                System.Numerics.Vector3 ut = u - un * n;
                force -= 0.5f * rho * JoltPrim.AIR_CF * f.Area * ut.Length() * ut;
            }

            System.Numerics.Vector3 dv = force * (seconds / _mass);
            float dvLength = dv.Length();
            if (dvLength > relativeSpeed && dvLength > 0f) dv *= relativeSpeed / dvLength;

            LibreMetaverse.Vector3 change = PhysUtil.JoltVectorToOmv(dv);
            // The vertical part goes to the speed that holds the vertical motion: a jump's rise, else the fall.
            if (_vForces.Z > 0f)
            {
                _vForces = _vForces.WithZ(Math.Max(_vForces.Z + change.Z, 0f));
            }
            else
            {
                _vGravity = _vGravity.WithZ(Math.Min(_vGravity.Z + change.Z, 0f));
            }

            _vForces = _vForces.WithX(_vForces.X + change.X).WithY(_vForces.Y + change.Y);
        }

        private LibreMetaverse.Vector3 ApplyAirBrakes(LibreMetaverse.Vector3 velocity)
        {
            if (_brakes)
            {
                // The user has said to stop.

                if (_flying || !_colliding || _vTarget == LibreMetaverse.Vector3.Zero) // We are either flying or falling straight down. (Or standing still...)
                {
                    // Possible BUG: Could not be handling the case of falling down a steeply inclined surface - whether ground or prim. Cannot test because in IW you cannot fall down a steeply inclined plane!
                    // Dead stop. HACK: In SL a little bit of gravity sneaks in anyway. The constant comes from measuring that value.
                    _vForces = LibreMetaverse.Vector3.Zero;
                    _vGravity = LibreMetaverse.Vector3.Zero;
                    velocity = new LibreMetaverse.Vector3(0.0f, 0.0f, -0.217762f);
                }
                else // We are walking or running.
                {
                    // Slow down.
                    velocity *= 0.25f; // SL seems to just about quarter walk/run speeds according to tests run on 20151217.
                }
            }

            return velocity;
        }

        /// <summary>
        /// The fastest an avatar moves, m/s: Jolt's own limit for a body, kept for the avatar as a solver guard (ADR physics/0007 item 9; brief 82, review finding F4). The avatar's controller has
        /// no speed limit of Jolt's, and since <c>llApplyImpulse</c> lost its cap of 20000 an attachment's impulse of 1e9 N s put its wearer 428 km up after one step.
        /// </summary>
        internal const float MAX_SPEED = 500f;

        /// <summary>The velocity held to <see cref="MAX_SPEED"/> (its direction kept). A value that is not finite is zero.</summary>
        private static LibreMetaverse.Vector3 LimitSpeed(LibreMetaverse.Vector3 velocity)
        {
            if (!float.IsFinite(velocity.X) || !float.IsFinite(velocity.Y) || !float.IsFinite(velocity.Z)) return LibreMetaverse.Vector3.Zero;

            // a length that would overflow is far past the limit: take the direction first
            float peak = Math.Max(Math.Max(Math.Abs(velocity.X), Math.Abs(velocity.Y)), Math.Abs(velocity.Z));
            if (peak > 1e18f)
            {
                velocity /= peak;
                return velocity * (MAX_SPEED / velocity.Length());
            }

            float lengthSquared = velocity.LengthSquared();
            if (lengthSquared <= MAX_SPEED * MAX_SPEED) return velocity;

            return velocity * (MAX_SPEED / (float)Math.Sqrt(lengthSquared));
        }

        public override void AddForceSync(LibreMetaverse.Vector3 Force, LibreMetaverse.Vector3 forceOffset, ForceType type)
        {
            // every way a force or an impulse reaches the avatar comes through here: held to the speed limit, as what it adds up to is (the moves below)
            Force = LimitSpeed(Force / _mass);

            // A ground-sitter is held against everything (the owner's decision of 2026-11-28): no impulse moves it, whoever sends it, a prim's hit, `llPushObject`, another avatar or the sitter's own
            // attachment (`llApplyImpulse`). A constant force (`llSetForce`) is still recorded, so that a force set or cleared during the sit is the one it has when it stands, but it does not act while it
            // sits (the moves leave it out).
            if (_groundSitHeld && (type == ForceType.GlobalLinearImpulse || type == ForceType.LocalLinearImpulse)) return;

            // An impulse that moves the avatar is a push (brief 111): see PUSH_MEMORY. A force that is set (llSetForce) is not an impulse, and an impulse of nothing is no push.
            bool impulse = type == ForceType.GlobalLinearImpulse || type == ForceType.LocalLinearImpulse;
            if (impulse && Force != LibreMetaverse.Vector3.Zero) _pushedSinceLastMove = true;

            // Anything from outside that would move the avatar knocks a climber off: the climb is let go, and the impulse or force acts on it from then on
            if ((_climbPhase == CLIMB_RISE || _climbPhase == CLIMB_OVER) && Force != LibreMetaverse.Vector3.Zero) LetGoOfTheClimb(impulse ? "an impulse" : "a force", true);

            switch (type)
            {
                case ForceType.ConstantLocalLinearForce:
                    _cForcesAreLocal = true;
                    _cForces = Force;
                    break;

                case ForceType.ConstantGlobalLinearForce:
                    _cForcesAreLocal = false;
                    _cForces = Force;
                    break;

                case ForceType.GlobalLinearImpulse:
                    _vForces = LimitSpeed(_vForces + Force);
                    break;

                case ForceType.LocalLinearImpulse:
                    _vForces = LimitSpeed(_vForces + Force * _rotation);
                    break;
            }
        }

        /// <summary>
        /// The velocity the avatar moves at on its own account: its own (pushed or carried) velocity, its fall and its command (a run doubles it; the walk's ramp is left out). The impulses given since
        /// its last move are already in it (<see cref="AddForceSync"/> adds them to the own velocity). Not <see cref="Velocity"/>, the reported one: that carries what a move achieved beyond its command,
        /// and a prim pressed into the controller is pushed out of it by Jolt's penetration recovery, which reads as speed the avatar already has.
        /// </summary>
        internal LibreMetaverse.Vector3 OwnVelocity
        {
            get
            {
                // A climber moves at the climb's speed (its keys are kept and not applied): a floor it rises from is moving away from it, not into it
                if (_climbPhase == CLIMB_RISE || _climbPhase == CLIMB_OVER) return _climbOwnVelocity;

                LibreMetaverse.Vector3 target = _vTarget;
                if (_running && !_flying) target *= 2f;
                return _vForces + _vGravity + target;
            }
        }

        /// <summary>
        /// The velocity of the floor the avatar rides (the ground velocity its move adds to its own), as the step has it now: the linear velocity of the floor's body and the spin's share at the avatar's
        /// feet as the last move left it. Added to <see cref="OwnVelocity"/> it is the speed the exchange of
        /// <see cref="ReceivePrimHit"/> uses. A thing that moves with the platform (a rail, a wall, cargo) is at rest relative to the avatar, and a wall that moves into it relative to the deck pushes it
        /// (ADR physics/0008, amendment of 2026-11-28).
        /// </summary>
        internal System.Numerics.Vector3 FloorVelocity(PhysicsSystem system)
        {
            if (_rideBody.IsInvalid) return System.Numerics.Vector3.Zero;
            return system.BodyInterfaceNoLock.GetLinearVelocity(_rideBody) + _rideSpin;
        }

        private BodyID _rideBody;

        /// <summary>The prim whose body the last move rode (the link set's root, whose body a child's shape is part of), or null. Read by <see cref="RideRootUuid"/> from other threads.</summary>
        private volatile JoltPrim _ridePrim;

        /// <summary>The ground velocity the last move added to the avatar's own: what a jump or a step off a moving platform takes with it.</summary>
        private LibreMetaverse.Vector3 _rideVelocity;
        private System.Numerics.Vector3 _rideSpin;

        /// <summary>
        /// The avatar's own velocity as a crossing carries it (ADR 0050 point 9): everything its controls do not give it, in the world frame: the push, the fall, the jump's rise, the carried run or flight, and the speed of
        /// the floor it stands on, which that floor gives it each step and which the avatar would keep if the floor were not there. The velocity the avatar reports (<see cref="Velocity"/>) is this plus the command: it has
        /// the floor's speed in it too (the move the floor carries it by is not the move the controls asked for, and the report adds the difference).
        /// </summary>
        public LibreMetaverse.Vector3 CrossingOwnVelocity
        {
            get { return _vGravity + _vForces - KeysWalkInTheAir() + FloorUnderFootVelocity; }
        }

        /// <summary>
        /// What the avatar rides, for a crossing (ADR 0050 point 2): the id of the root of the link set whose physical prim carries it now, or <see cref="LibreMetaverse.UUID.Zero"/> when it rides nothing: in the air, on the
        /// ground, or on something too light or too small for the ride rule (<see cref="CharacterRideOnBehavior"/>) to carry it. Report only: the rule is brief 79d's and is not changed here. A jump or a fall reports nothing at
        /// once; the crossing's own grace for a short hop is not the character's.
        /// </summary>
        public LibreMetaverse.UUID RideRootUuid
        {
            get
            {
                // An avatar put on its ride (PrimeTheRide) rides it from the start, before its first move has found the ground: the seed is what it rides until a move reports the ground.
                JoltPrim prim = _ridePrim ?? _primedRide;
                return prim != null && _collidingGround ? prim.Uuid : LibreMetaverse.UUID.Zero;
            }
        }

        /// <summary>
        /// The floor's share of <see cref="CrossingOwnVelocity"/>, horizontal, in the world frame: the speed of the floor that rides under the avatar's feet, or, in the air, what it took from such a floor at its take-off
        /// (<c>_foldedFloor</c>, which is part of its carried velocity).
        /// </summary>
        public LibreMetaverse.Vector3 CrossingFloorVelocity
        {
            get { return _collidingGround ? _rideVelocity.WithZ(0f) : _foldedFloor; }
        }

        /// <summary>
        /// In the air with a key held and no more carried along the key than its walk: the carried velocity along the key is the walk the key gave at the take-off, which goes back to the key at a landing, so it is the key's,
        /// not the avatar's own (a crossing sends it as the whole velocity the region entered starts the key with, and a landing there with the key's controls not yet arrived does not give the walk twice). A push that is
        /// more than the walk is all its own, and so is anything carried with no key held.
        /// </summary>
        private LibreMetaverse.Vector3 KeysWalkInTheAir()
        {
            if (!IsInTheAir) return LibreMetaverse.Vector3.Zero;
            LibreMetaverse.Vector3 walk = this.VTargetWithRunAndRamp;
            float speed = (float)Math.Sqrt(walk.X * walk.X + walk.Y * walk.Y);
            if (speed <= 1e-4f) return LibreMetaverse.Vector3.Zero;

            float dx = walk.X / speed, dy = walk.Y / speed;
            float along = _vForces.X * dx + _vForces.Y * dy;
            if (along <= 0f || along > speed + 0.05f) return LibreMetaverse.Vector3.Zero;
            return new LibreMetaverse.Vector3(dx * along, dy * along, 0f);
        }

        /// <summary>The horizontal speed of the floor that rides under the avatar's feet: zero in the air and on a floor that does not ride (the last move found none).</summary>
        private LibreMetaverse.Vector3 FloorUnderFootVelocity
        {
            get { return _collidingGround ? _rideVelocity.WithZ(0f) : LibreMetaverse.Vector3.Zero; }
        }

        /// <summary>The own velocity apart from the fall and the command: a push, a jump's rise, a carried run or flight, a slide (<c>_vForces</c>).</summary>
        internal LibreMetaverse.Vector3 CarriedVelocity
        {
            get { return _vForces; }
        }

        private static readonly float COS_WALKABLE_SLOPE = (float)Math.Cos(MAX_WALKABLE_SLOPE * LibreMetaverse.Utils.DEG_TO_RAD);

        /// <summary>The own horizontal velocity under which an avatar on the ground is at rest for the hold of <see cref="ReceivePrimHit"/>: a solver guard, 0.05 m/s.</summary>
        private const float AT_REST_SPEED = 0.05f;

        /// <summary>Jolt's own <c>MinVelocityForRestitution</c> (1 m/s, which Halcyon does not change): a hit slower than this has no restitution, here as in the solver.</summary>
        private const float RESTITUTION_MIN_SPEED = 1f;

        /// <summary>
        /// A prim that hit this avatar's inner body in the step moves it (ADR physics/0008 items 1 and 2). Called by the scene after the step, once for each prim that touched.
        /// </summary>
        /// <param name="n">The contact normal, from the prim into the avatar</param>
        /// <param name="primSpeed">The prim's speed along n before the step (less the step's gravity)</param>
        /// <param name="avatarSpeed">This avatar's own speed along n</param>
        /// <remarks>
        /// <para>
        /// No feedback: the closing speed is the prim's less the avatar's speed into the prim, so an avatar that walked into a prim takes no reaction from it (its shove is <see cref="KickOrRideOnPrim"/>'s and
        /// its reaction is the foot's grip). A press (a closing speed under the restitution threshold) of a prim resting on the terrain is reduced by that prim's own friction on it (the callback sees the
        /// step's forces in the prim's speed, not the friction the solver applies afterwards). A touch from above or below an avatar on the ground goes into what it stands on. An avatar on the ground and at rest
        /// holds while the impulse it would take along the ground is within its grip over the step, mu_s m g dt (a solver guard in its use of the step's length). Otherwise the two-body impulse
        /// J = (1 + e) m_p m_a delta / (m_p + m_a) goes to the avatar along n (its horizontal part on the ground) through <see cref="AddForceSync"/>, and the prim's speed along n is corrected, additively
        /// (the solver met an inner body standing still and gave the prim (1 + e) u back), to the finite-mass result, and never faster into the avatar than the avatar now moves away: the inner body does not
        /// move between the avatar's moves, so a prim given more would overlap it and be pushed out sideways.
        /// </para>
        /// </remarks>
        internal void ReceivePrimHit(JoltScene scene, JoltPrim prim, System.Numerics.Vector3 n, float primSpeed, float avatarSpeed)
        {
            if (_disposed || _suspended || _groundSitHeld) return;

            float mp = prim.Mass, ma = _mass;
            if (!(mp > 0f) || float.IsInfinity(mp) || !(ma > 0f)) return;

            float delta = primSpeed - Math.Max(avatarSpeed, 0f);
            bool onGround = _collidingGround && !_flying;

            // from above or below: into the ground. A climber is held to the same: the floor it rises from and the top it passes over are not hits (its velocity is the climb's own), a prim from the side is
            bool climbing = _climbPhase == CLIMB_RISE || _climbPhase == CLIMB_OVER;
            if ((onGround || climbing) && Math.Abs(n.Z) >= COS_WALKABLE_SLOPE) return;

            float g = Math.Abs(Settings.Instance.Gravity);
            Material primMaterial = prim.JoltProperties.MaterialImpl ?? Material.WOOD;

            Material support = delta > 0f && delta < RESTITUTION_MIN_SPEED ? SupportOf(scene, prim) : null;
            if (support != null)
            {
                bool still = _vForces.WithZ(0f).Length() < AT_REST_SPEED;
                float mu = still ? Material.CombineStaticFriction(primMaterial, support) : Material.CombineDynamicFriction(primMaterial, support);
                delta = Math.Max(delta - mu * g * scene.StepSeconds, 0f);
            }

            float restitution = delta >= RESTITUTION_MIN_SPEED ? Material.CombineRestitution(primMaterial, MATERIAL) : 0f;
            float j = delta > 0f ? (1f + restitution) * mp * ma * delta / (mp + ma) : 0f;

            System.Numerics.Vector3 dir = onGround ? new System.Numerics.Vector3(n.X, n.Y, 0f) : n;
            float along = dir.Length();

            if (onGround)
            {
                float anchored = (1f + restitution) * mp * Math.Max(delta, 0f) * along;
                if (_vForces.WithZ(0f).Length() < AT_REST_SPEED && anchored <= MATERIAL.StaticFriction * ma * g * scene.StepSeconds)
                {
                    return;     // held: the prim keeps the solver's result
                }
            }

            if (j > 0f)
            {
                AddForceSync(PhysUtil.JoltVectorToOmv(dir * j), LibreMetaverse.Vector3.Zero, ForceType.GlobalLinearImpulse);
            }

            System.Numerics.Vector3 v = scene.World.Bodies.GetLinearVelocity(prim.Body);
            float avatarAfter = avatarSpeed + (j / ma) * System.Numerics.Vector3.Dot(dir, n);
            float now = System.Numerics.Vector3.Dot(v, n);
            float up = Math.Max(primSpeed, 0f);
            float wall = (1f + (up >= RESTITUTION_MIN_SPEED ? Material.CombineRestitution(primMaterial, MATERIAL) : 0f)) * up;
            float wanted = Math.Min(now + wall - j / mp, Math.Max(avatarAfter, 0f));
            if (wanted > now)
            {
                scene.World.Bodies.SetLinearVelocity(prim.Body, v + (wanted - now) * n);
            }
        }

        /// <summary>
        /// The material of what a prim rests on, for the friction a press on the avatar is reduced by (the callback sees the step's forces in the prim's speed, not the friction the solver applies
        /// afterwards): the terrain, or a prim under it that is static or at least as heavy as the prim (a lighter free prim under it is carried along and gives it no hold). Found by a ray down from the
        /// prim's centre to just under its bottom; the support's own part's material is used where the ray names the part, the pressing prim's is its root's. Null when nothing is under it.
        /// </summary>
        private Material SupportOf(JoltScene scene, JoltPrim prim)
        {
            LibreMetaverse.Vector3 at = prim.Position;
            List<RayHit> hits = new List<RayHit>();
            scene.World.RayCastAll(PhysUtil.OmvVectorToJolt(at), new System.Numerics.Vector3(0f, 0f, -(prim.WorldExtents.Z + 0.06f)), hits);

            foreach (RayHit hit in hits)
            {
                if (hit.Body == prim.Body) continue;
                if (scene.World.IsTerrain(hit.Body)) return Material.GROUND;

                JoltPrim under = scene.ActorForBody(hit.Body) as JoltPrim;
                if (under == null || under.ContactFilter.Group != CollisionGroupFlag.Normal) continue;
                if (under.IsPhysical && !(under.Mass >= prim.Mass)) return null;

                JoltPrim part = under.PartForSubShape(hit.SubShape.Value) ?? under;
                return part.JoltProperties.MaterialImpl ?? under.JoltProperties.MaterialImpl ?? Material.WOOD;
            }

            return null;
        }


        public void Dispose()
        {
            if (!_disposed)
            {
                LetGoOfTheClimb("removed", false);
                InformCollidersOfRemoval();
                _scene.RemoveCharacterSync(this);
                DestroyController();
                _scene.UnregisterBody(this);

                _disposed = true;
            }
        }

        private void InformCollidersOfRemoval()
        {
            foreach (var colliderKvp in _collidingPrims.ToArray())
            {
                colliderKvp.Key.ContactedCharacterDeleted(this);
            }
        }

        /// <summary>
        /// PhysX's controller-on-controller hit: the other avatar is shoved by the part of our move that ran into it, and both record the touch.
        /// </summary>
        private void OnControllerHit(JoltCharacter other, LibreMetaverse.Vector3 push, float seconds)
        {
            _collisionsLastFrame.Add(other);
            other.ShovedBy(this, push, seconds);

            //let the other controller know we collided with them
            other.HitByOtherCharacter(this);
        }

        /// <summary>
        /// An avatar that walks into this one shoves it by mass (ADR physics/0008 item 7): the walker brings this avatar up to the walker's speed along the push and no faster, by at most the
        /// walker's grip, mu_s m_w g over its move, and the shove goes into this avatar's own velocity. A stander with a key down is braced and holds while the shove is within its static grip,
        /// mu_s m g; one with no key down resists with its sliding grip, mu_k m g (grip against grip would let no avatar push one of its own mass; check 18 needs two avatars of the middle sliders to
        /// push one along). A ground-sitter is held (<see cref="AddForceSync"/> ignores impulses while it is). A heavier avatar moves a lighter one more easily, a lighter cannot move a heavier.
        /// </summary>
        private void ShovedBy(JoltCharacter walker, LibreMetaverse.Vector3 push, float seconds)
        {
            if (_groundSitHeld || !(seconds > 0f)) return;

            LibreMetaverse.Vector3 side = push.WithZ(0f);
            float length = side.Length();
            if (length < 1e-6f) return;

            LibreMetaverse.Vector3 direction = side / length;
            float g = Math.Abs(Settings.Instance.Gravity);
            float wanted = _mass * Math.Max(length / seconds - LibreMetaverse.Vector3.Dot(_vForces, direction), 0f);
            float shove = Math.Min(wanted, MATERIAL.StaticFriction * walker._mass * g * seconds);

            bool braced = _vTarget.X != 0f || _vTarget.Y != 0f;
            float resist = (braced ? MATERIAL.StaticFriction : MATERIAL.DynamicFriction) * _mass * g * seconds;
            if (_vForces.WithZ(0f).Length() < AT_REST_SPEED && shove <= resist) return;

            AddForceSync(direction * shove, LibreMetaverse.Vector3.Zero, ForceType.GlobalLinearImpulse);
        }

        /// <summary>
        /// Called by another JoltCharacter when it collides with this one
        /// </summary>
        private void HitByOtherCharacter(JoltCharacter other)
        {
            _collisionsLastFrame.Add(other);
        }


        /// <summary>
        /// The most our weight, standing on or pressing down on a prim, changes the prim's vertical speed by in one move, m/s: a solver guard (ADR physics/0007 item 9), 0.5. It sits
        /// below Jolt's minimum approach speed for restitution (1 m/s, the default <c>MinVelocityForRestitution</c>, which Halcyon leaves alone): a weight impulse that reaches 1 m/s
        /// against the ground makes the contact bounce, and a light thin prim (a 2 kg board) under a 70 kg avatar was then pumped through the terrain, at 0.9 m/s for a restitution of 0.5
        /// and at 1 m/s for 0.1 (brief 79b: 0.5 holds for every restitution tried). Prims of more than a few kilograms feel the whole weight (70 kg times 9.8 times 15 ms is 10 N s: a
        /// prim of 21 kg or more takes it all); lighter ones are not driven into what they lie on.
        /// </summary>
        private const float WEIGHT_MAX_SPEED_CHANGE = 0.5f;

        /// <summary>How much of the sideways distance from a prim's centre of mass to where we touched it a shove acts at.</summary>
        private const float PUSH_LEVER_SCALE = 0.25f;

        /// <param name="hitPosition">Where the controller touched the prim, in world coordinates</param>
        /// <param name="direction">The direction of the sweep that hit: up, down or sideways</param>
        /// <param name="length">The length of that sweep (sideways only)</param>
        /// <param name="seconds">The time the move took</param>
        private void KickOrRideOnPrim(JoltPrim otherPrimActor, LibreMetaverse.Vector3 hitPosition, LibreMetaverse.Vector3 direction, float length, float seconds)
        {
            //m_log.InfoFormat("dir: {0} {1} {2}", hit.Direction, hit.WorldNormal, hit.WorldPosition);

            float impulse;
            if (direction.Z != 0)
            {
                if (CarriesAnAvatar(otherPrimActor))
                {
                    _rideOnBehavior.AvatarStandingOn(otherPrimActor);
                }
                else
                {
                    _rideOnBehavior.AvatarNotStandingOnPrim();
                }

                // Our weight, for the time of the move, but never more than changes the prim's
                // speed by WEIGHT_MAX_SPEED_CHANGE: an impulse of the weight is the same whatever the
                // prim, and gave a gram ball 1300 m/s into the ground, from where it was thrown at 38.
                float weight = _mass * Math.Abs(Settings.Instance.Gravity) * MIN_TIMESTEP;
                impulse = Math.Min(weight, otherPrimActor.Mass * WEIGHT_MAX_SPEED_CHANGE);
            }
            else if (_rideOnBehavior.IsRideOnPrim(otherPrimActor) || seconds <= 0f)
            {
                //dont kick the thing we're riding on
                impulse = 0f;
            }
            else
            {
                // A shove: the prim is brought up to the speed we walk into it at, no faster, by a
                // force an avatar can give.
                float speed = length / seconds;
                float alreadyMoving = LibreMetaverse.Vector3.Dot(otherPrimActor.BodyLinearVelocity, direction);
                float wanted = otherPrimActor.Mass * Math.Max(speed - alreadyMoving, 0f);
                // The most force the foot can give is its grip on the ground, mu_s m g (ADR physics/0007 item 9): the avatar's own static friction (the shoes' row, 0.7: the ADR's 465 N at 67.8 kg
                // uses it, not the pair with the terrain) times its weight. Whatever the speed: a heavy crate whose own friction holds it is not moved.
                float grip = Material.AVATAR_SHOES.StaticFriction * _mass * Math.Abs(Settings.Instance.Gravity);
                float most = grip * seconds;
                if (_airborneMove)
                {
                    // An avatar that is not on the ground (falling, jumping, flying) has no grip to push against: what it can give is its momentum into the prim, m_a times the speed it had into it before
                    // the move (ADR physics/0008 item 4). A press it holds afterwards gives little: it is stopped by what it touched, and its speed into the prim is then the speed it achieved.
                    most = _mass * Math.Max(LibreMetaverse.Vector3.Dot(_velocityAtMoveStart, direction), 0f);
                }

                impulse = Math.Min(wanted, most);
            }

            if (impulse > 0.0f && !float.IsInfinity(otherPrimActor.Mass))
            {
                // At its centre of mass's height and a quarter of the sideways way from there to
                // where we touched it: a hit off to one side turns it a little. At the touched
                // point itself an instant shove to walking speed would turn a crate at 20 rad/s,
                // and a ball would be spun far faster than it rolls.
                otherPrimActor.Shove(direction * impulse, hitPosition, PUSH_LEVER_SCALE);
            }
        }

        /// <summary>
        /// The plane of what we stand on, as the PhysX engine took it from the downward sweep's hit.
        /// </summary>
        private void UpdateCollisionPlane()
        {
            LibreMetaverse.Vector3 omvNorm = PhysUtil.JoltVectorToOmv(_character.GroundNormal);

            //we're colliding down, the collision normal should never have a negative Z
            if (omvNorm.Z < 0)
            {
                omvNorm = LibreMetaverse.Vector3.UnitZ;
            }

            LibreMetaverse.Vector4 collPlane = new LibreMetaverse.Vector4(omvNorm,
                LibreMetaverse.Vector3.Dot(PhysUtil.JoltVectorToOmv(_character.GroundPosition), omvNorm)
            );

            //m_log.InfoFormat("ColPlane: WorldNormal: {0}, WorldPosition: {1}", hit.WorldNormal, hit.WorldPosition);

            _collisionPlane = collPlane;
        }

        public void GatherTerseUpdate(out LibreMetaverse.Vector3 position, out LibreMetaverse.Quaternion rotation, out LibreMetaverse.Vector3 velocity,
            out LibreMetaverse.Vector3 acceleration, out LibreMetaverse.Vector3 angularVelocity)
        {
            position = _position;
            rotation = _rotation;
            velocity = _velocity;
            acceleration = _acceleration;
            angularVelocity = LibreMetaverse.Vector3.Zero;
        }

        /// <summary>
        /// Called by the scene when a part of a prim began (change &gt; 0) or ended touching our
        /// inner body in the physics step, rather than by the controller's moves (which keep it
        /// apart from what it touches). That is a prim hitting the avatar, not the other way round.
        /// The PhysX engine's OnContactChangeSync, for one part.
        /// </summary>
        internal void OnContactChangeSync(int change, JoltPrim part, JoltPrim root)
        {
            if (change > 0)
            {
                AddExternalCollidingPrimShape(part, root);
            }
            else
            {
                SetToRemoveAfterReport(part, root);
            }
        }

        private void SetToRemoveAfterReport(JoltPrim part, JoltPrim colPrim)
        {
            ExternalReport report;
            if (_externalCollisionReports.TryGetValue(part, out report))
            {
                if (report.Reported)
                {
                    //this collision was reported already. remove it
                    RemoveExternalCollidingPrimShape(part, colPrim);
                }
                else
                {
                    //this collision hasn't been reported yet. make sure the
                    //collision processor knows to remove it after it is reported
                    report.RemoveAfterReport = true;
                }
            }
        }

        private void RemoveExternalCollidingPrimShape(JoltPrim part, JoltPrim colPrim)
        {
            _externalCollisionReports.Remove(part);

            HashSet<JoltPrim> primParts;
            if (_externalCollisionPrims.TryGetValue(colPrim, out primParts))
            {
                primParts.Remove(part);
                if (primParts.Count == 0)
                {
                    _externalCollisionPrims.Remove(colPrim);
                    colPrim.OnDeleted -= colPrim_OnDeleted;
                }
            }
        }

        private void AddExternalCollidingPrimShape(JoltPrim part, JoltPrim colPrim)
        {
            _externalCollisionReports[part] = new ExternalReport { RemoveAfterReport = false, Reported = false };

            HashSet<JoltPrim> primParts;
            if (!_externalCollisionPrims.TryGetValue(colPrim, out primParts))
            {
                primParts = new HashSet<JoltPrim>();
                _externalCollisionPrims.Add(colPrim, primParts);
                colPrim.OnDeleted += colPrim_OnDeleted;
            }

            primParts.Add(part);
        }

        /// <summary>
        /// Called when one of the prims we're doing external tracking on is deleted or makes
        /// a shape/state change and our collision data becomes invalid
        /// </summary>
        /// <param name="obj"></param>
        void colPrim_OnDeleted(JoltPrim obj)
        {
            HashSet<JoltPrim> parts;
            if (_externalCollisionPrims.TryGetValue(obj, out parts))
            {
                foreach (var part in parts)
                {
                    _externalCollisionReports.Remove(part);
                }

                _externalCollisionPrims.Remove(obj);
                obj.OnDeleted -= colPrim_OnDeleted;
            }
        }

        /// <summary>Whether the character is frozen for a crossing (suspended and not yet resumed).</summary>
        public bool IsSuspended
        {
            get { return _suspended; }
        }

        public void Suspend()
        {
            _scene.QueueCommand(new Commands.GenericSyncCmd(
                (JoltScene scene) =>
                {
                    SuspendSync();
                }
            ));
        }

        /// <summary>The freeze of <see cref="Suspend"/>, run on the physics thread (a ride's command calls it for each rider, so that ride and riders freeze in one command).</summary>
        internal void SuspendSync()
        {
            if (_disposed) return;
            // A crossing begins: the climb is gone before anything is sent, and the avatar crosses as a falling one with the floor's velocity
            _jumpPending = false;
            LetGoOfTheClimb("suspended", true);
            _suspended = true;
        }

        public void Resume(bool interpolate, AfterResumeCallback callback)
        {
            _scene.QueueCommand(new Commands.GenericSyncCmd(
                (JoltScene scene) =>
                {
                    ResumeSync();
                    if (callback != null) callback();
                }
            ));
        }

        /// <summary>The thaw of <see cref="Resume"/>, run on the physics thread.</summary>
        internal void ResumeSync()
        {
            _suspended = false;
        }

        /// <summary>Moves the character by a displacement and drops what it carried, run on the physics thread: a ride put back inside the region takes its riders with it (ADR 0050 point 7).</summary>
        internal void DisplaceSync(LibreMetaverse.Vector3 displacement)
        {
            if (_disposed) return;
            LibreMetaverse.Vector3 value = PhysUtil.JoltVectorToOmv(_character.Position) + displacement;
            LetGoOfTheClimb("a displacement", false);
            DropCarriedVelocity();
            _position = value;
            _character.Position = PhysUtil.OmvVectorToJolt(value);
            DoZDepenetration();
            RequestPhysicsTerseUpdate();
        }
    }

    /// <summary>What holds an avatar up that it cannot stand on properly (<see cref="JoltCharacter.Perched"/>).</summary>
    public enum Perch
    {
        /// <summary>The avatar is not held up so: it is free, in the air, or stands on ground it can stand on.</summary>
        None = 0,

        /// <summary>It rests on another avatar.</summary>
        OnAvatar = 1,

        /// <summary>It rests on the rim of an object, or on a face of one too steep to stand on.</summary>
        OnRim = 2,
    }
}
