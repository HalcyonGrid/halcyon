using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using JoltPhysicsSharp;
using log4net;

namespace Halcyon.Physics
{
    /// <summary>Why the probe of a climb said no (ADR physics/0009 section 3).</summary>
    internal enum ClimbRefusal
    {
        /// <summary>Not a refusal: there is a ledge and a way up.</summary>
        None,
        /// <summary>No face to climb: nothing within reach ahead, a wall too far or turned away, a slope the avatar walks, a curb below what it walks up (a jump).</summary>
        NoLedge,
        /// <summary>The top is above the reach (or the wall goes on above it).</summary>
        TooHigh,
        /// <summary>The top ray found nothing in the band: a post or a board seen edge-on, a drop behind the face.</summary>
        NoTop,
        /// <summary>The top is steeper than the controller walks.</summary>
        TooSteep,
        /// <summary>Not room to stand: a rail, a fence top, the edge of a narrow shelf, a pole.</summary>
        NoFootprint,
        /// <summary>The avatar would not fit upright on the top, or in the way up.</summary>
        NoHeadroom,
        /// <summary>A wall or a slot narrower than the body, or a thin wall, on the way.</summary>
        WayBlocked,
        /// <summary>Another avatar is the face, the top, or in the way.</summary>
        AvatarInTheWay,
        /// <summary>The face or the top moves relative to the floor the avatar stands on.</summary>
        MovingTop,
        /// <summary>A free body lighter than the avatar.</summary>
        LightTop,
    }

    /// <summary>What a climb came to (the label of <c>halcyon.physics.avatar.climbs</c>).</summary>
    internal enum ClimbOutcome
    {
        Climbed,
        Aborted,
        Refused,
    }

    /// <summary>The probe's answer: a destination or a refusal. It moves nothing.</summary>
    internal readonly struct ClimbProbe
    {
        public readonly ClimbRefusal Refusal;
        public readonly float TopHeight;
        public readonly float FaceDistance;
        public readonly float Over;
        public readonly LibreMetaverse.Vector3 Destination;

        public ClimbProbe(ClimbRefusal refusal, float topHeight, float faceDistance, float over, LibreMetaverse.Vector3 destination)
        {
            Refusal = refusal;
            TopHeight = topHeight;
            FaceDistance = faceDistance;
            Over = over;
            Destination = destination;
        }

        public bool Climbable { get { return Refusal == ClimbRefusal.None; } }
    }

    /// <summary>
    /// The climb of ADR physics/0009: a jump key pressed while facing a ledge takes the avatar up onto it. This file holds the PROBE, the query that says whether there is a ledge to climb, where
    /// the avatar would end and why not when it would not. It runs on the physics thread, moves nothing and changes no state of the character.
    /// </summary>
    public partial class JoltCharacter
    {
        /// <summary>The gap between the capsule and the face that the face rays still reach, m (ADR physics/0009 section 1: the face is within r of the capsule): the rays are r + this long.</summary>
        private const float CLIMB_FACE_REACH = 0.2f;

        /// <summary>How far the destination's capsule is set clear of the face's edge, m: the controller's padding and a gap of 0.05 m (section 3).</summary>
        private const float CLIMB_EDGE_CLEARANCE = 0.05f;

        /// <summary>How far the destination's feet are held over the top, m: the avatar settles it as a short drop.</summary>
        private const float CLIMB_TOP_CLEARANCE = 0.05f;

        /// <summary>The share of the face's normal that must face the avatar: a face turned more than 45 degrees off the heading is not faced.</summary>
        private static readonly float COS_CLIMB_FACE = (float)Math.Cos(45.0 * LibreMetaverse.Utils.DEG_TO_RAD);

        /// <summary>The footprint's rays sit this share of the radius from the destination's axis, along the heading and across it (a cross of 0.32 m inside the 0.4 m body).</summary>
        private const float CLIMB_FOOTPRINT_SHARE = 0.8f;

        /// <summary>The lowest face ray is this far above the least height of a top, m: a top just over that height is found (ADR physics/0009 asks 0.05 m, which leaves a band of 0.05 m above the walked edge that no ray sees).</summary>
        private const float CLIMB_LOWEST_FACE_RAY = 0.01f;

        /// <summary>A body moving this much or more, m/s, relative to the floor the avatar stands on is not a face or a top to climb (a guard: under it a body is resting or riding the same floor).</summary>
        private const float CLIMB_MOVING_SPEED = 0.1f;

        /// <summary>
        /// A swept capsule that already touches something (a hit at a fraction under <see cref="CLIMB_TOUCH_FRACTION"/> and a depth under <see cref="CLIMB_TOUCH_DEPTH"/>, m: the floor it stands on, the face it leans
        /// on) is blocked by it only when the move goes into it, by more than <see cref="CLIMB_TOUCH_INTO"/> of the move along the contact's axis.
        /// </summary>
        private const float CLIMB_TOUCH_FRACTION = 1e-3f, CLIMB_TOUCH_DEPTH = 0.03f, CLIMB_TOUCH_INTO = 0.1f;

        /// <summary>A ray hit at a fraction under this started inside the body: a wall that goes on above the reach.</summary>
        private const float CLIMB_INSIDE_FRACTION = 1e-4f;

        /// <summary>
        /// How the probe's rays and sweeps see a body: a surface (the same filter the controller's own collisions use: the terrain and every prim of the group Normal), another avatar, which blocks
        /// every query, or nothing (phantom prims, volume detect, physical phantoms, the avatar's own inner body).
        /// </summary>
        private enum ClimbSurface
        {
            Ignore,
            Surface,
            Avatar,
        }

        /// <summary>Rays that start inside a convex body hit it (a wall taller than the reach is a ray that starts in it), and back faces of triangles count, as in <see cref="JoltWorld.Overlap"/>.</summary>
        private static readonly RayCastSettings s_climbRay = new RayCastSettings
        {
            TreatConvexAsSolid = true,
            BackFaceModeTriangles = BackFaceMode.CollideWithBackFaces,
            BackFaceModeConvex = BackFaceMode.IgnoreBackFaces,
        };

        // Scratch space of the probe, which runs on the physics thread only
        private readonly List<RayHit> _climbRayHits = new List<RayHit>();
        private readonly List<ShapeCastResult> _climbCasts = new List<ShapeCastResult>();
        private Shape _climbCapsule;
        private float _climbCapsuleHalfHeight, _climbCapsuleRadius;

        private ClimbSurface ClassifyForClimb(BodyID body, out JoltPrim prim)
        {
            prim = null;

            if (body == _innerBody) return ClimbSurface.Ignore;
            if (_scene.World.IsTerrain(body)) return ClimbSurface.Surface;

            PhysicsActor actor = _scene.ActorForBody(body);
            prim = actor as JoltPrim;
            if (prim != null) return prim.ContactFilter.Group == CollisionGroupFlag.Normal ? ClimbSurface.Surface : ClimbSurface.Ignore;

            if (actor is JoltCharacter) return actor == this ? ClimbSurface.Ignore : ClimbSurface.Avatar;

            return ClimbSurface.Surface;
        }

        /// <summary>The nearest thing along a ray that blocks (a surface or another avatar), leaving out what the climb ignores.</summary>
        private bool FirstClimbHit(System.Numerics.Vector3 origin, System.Numerics.Vector3 direction, out RayHit hit, out ClimbSurface kind, out JoltPrim prim)
        {
            _climbRayHits.Clear();
            _scene.World.RayCastAll(origin, direction, _climbRayHits, s_climbRay);

            foreach (RayHit candidate in _climbRayHits)
            {
                kind = ClassifyForClimb(candidate.Body, out prim);
                if (kind == ClimbSurface.Ignore) continue;

                hit = candidate;
                return true;
            }

            hit = default(RayHit);
            kind = ClimbSurface.Ignore;
            prim = null;
            return false;
        }

        /// <summary>The first thing a swept capsule meets that blocks, if any: ClimbSurface.Surface or Avatar.</summary>
        private ClimbSurface FirstClimbSweepHit(System.Numerics.Vector3 from, System.Numerics.Vector3 displacement)
        {
            float halfHeight = this.CylinderHalfHeight;
            if (_climbCapsule == null || _climbCapsuleHalfHeight != halfHeight || _climbCapsuleRadius != _radius)
            {
                _climbCapsule?.Dispose();
                _climbCapsule = JoltWorld.CreateUprightCapsule(halfHeight, _radius);
                _climbCapsuleHalfHeight = halfHeight;
                _climbCapsuleRadius = _radius;
            }

            float moving = displacement.Length();
            _climbCasts.Clear();
            _scene.World.CastShape(_climbCapsule, from, System.Numerics.Quaternion.Identity, displacement, _climbCasts);

            foreach (ShapeCastResult cast in _climbCasts)
            {
                // What the capsule only touches as it starts, and moves along or away from (the floor it stands on, the face it leans on), is not in the way: the cast reports it at fraction 0
                if (cast.Fraction <= CLIMB_TOUCH_FRACTION && cast.PenetrationDepth < CLIMB_TOUCH_DEPTH && moving > 0f)
                {
                    float axis = cast.PenetrationAxis.Length();
                    if (axis > 0f && System.Numerics.Vector3.Dot(cast.PenetrationAxis, displacement) / (axis * moving) < CLIMB_TOUCH_INTO) continue;
                }

                JoltPrim prim;
                ClimbSurface kind = ClassifyForClimb(cast.BodyID2, out prim);
                if (kind != ClimbSurface.Ignore) return kind;
            }

            return ClimbSurface.Ignore;
        }

        private static ClimbProbe Refused(ClimbRefusal reason)
        {
            return new ClimbProbe(reason, 0f, 0f, 0f, LibreMetaverse.Vector3.Zero);
        }

        /// <summary>
        /// Whether a body moves, relative to the floor the avatar stands on, by <see cref="CLIMB_MOVING_SPEED"/> or more. The terrain is at rest.
        /// </summary>
        private bool MovesAgainstTheFloor(BodyID body, System.Numerics.Vector3 floor)
        {
            System.Numerics.Vector3 velocity = _scene.World.IsTerrain(body) ? System.Numerics.Vector3.Zero : _scene.World.Bodies.GetLinearVelocity(body);
            return (velocity - floor).Length() >= CLIMB_MOVING_SPEED;
        }

        /// <summary>
        /// The probe of ADR physics/0009 section 3, from where the avatar stands along a heading (a unit vector in the horizontal plane, the yaw of its body): three rays forward for the face, a ray
        /// down for the top and four more for the footprint, the capsule swept up and then over, and the filters (what is no surface, other avatars, tops that move or are lighter than the avatar).
        /// Physics thread only; it moves nothing.
        /// </summary>
        /// <returns>The destination (the capsule's centre at the end of the climb's move over, 0.05 m over the top) or the reason there is none.</returns>
        internal ClimbProbe ProbeClimb(LibreMetaverse.Vector3 heading)
        {
            if (_disposed || _character == null) return Refused(ClimbRefusal.NoLedge);

            float length = (float)Math.Sqrt(heading.X * heading.X + heading.Y * heading.Y);
            if (!(length > 1e-4f)) return Refused(ClimbRefusal.NoLedge);
            float dx = heading.X / length, dy = heading.Y / length;

            System.Numerics.Vector3 centre = _character.Position;
            float radius = _radius;
            float hMin = Halcyon.Framework.AvatarBody.ClimbMinimum(_hipHeight, radius);
            float hMax = Halcyon.Framework.AvatarBody.ClimbReach(_hipHeight);
            float feetZ = centre.Z - (this.CylinderHalfHeight + radius);
            System.Numerics.Vector3 floor = FloorVelocity(_scene.World.System);

            RayHit hit;
            ClimbSurface kind;
            JoltPrim prim;

            // The face: three rays forward from the axis, at the bottom, the middle and the top of the band. The nearest wall that faces the avatar is the face.
            float faceLength = radius + CLIMB_FACE_REACH;
            System.Numerics.Vector3 forward = new System.Numerics.Vector3(dx * faceLength, dy * faceLength, 0f);
            float faceDistance = float.MaxValue;
            BodyID faceBody = default(BodyID);
            float[] faceHeights = { hMin + CLIMB_LOWEST_FACE_RAY, 0.5f * (hMin + hMax), hMax - 0.05f };
            foreach (float rayHeight in faceHeights)
            {
                if (!FirstClimbHit(new System.Numerics.Vector3(centre.X, centre.Y, feetZ + rayHeight), forward, out hit, out kind, out prim)) continue;
                if (kind == ClimbSurface.Avatar) return Refused(ClimbRefusal.AvatarInTheWay);

                bool wall = hit.Normal.Z < COS_WALKABLE_SLOPE;
                bool faced = -(hit.Normal.X * dx + hit.Normal.Y * dy) >= COS_CLIMB_FACE;
                float distance = hit.Fraction * faceLength;
                if (wall && faced && distance < faceDistance)
                {
                    faceDistance = distance;
                    faceBody = hit.Body;
                }
            }

            if (faceDistance == float.MaxValue) return Refused(ClimbRefusal.NoLedge);
            if (MovesAgainstTheFloor(faceBody, floor)) return Refused(ClimbRefusal.MovingTop);

            // The top: a ray down at the destination's axis, the capsule wholly past the edge by 0.05 m
            float over = faceDistance + radius + CONTACT_OFFSET + CLIMB_EDGE_CLEARANCE;
            float topX = centre.X + dx * over, topY = centre.Y + dy * over;
            float startZ = feetZ + hMax + 0.05f;
            float rayLength = hMax + 0.05f - hMin;
            System.Numerics.Vector3 down = new System.Numerics.Vector3(0f, 0f, -rayLength);

            if (_scene.TerrainChannel != null && _scene.TerrainChannel.CalculateHeightAt(topX, topY) > startZ) return Refused(ClimbRefusal.TooHigh);

            if (!FirstClimbHit(new System.Numerics.Vector3(topX, topY, startZ), down, out hit, out kind, out prim)) return Refused(ClimbRefusal.NoTop);
            if (kind == ClimbSurface.Avatar) return Refused(ClimbRefusal.AvatarInTheWay);
            if (hit.Fraction <= CLIMB_INSIDE_FRACTION) return Refused(ClimbRefusal.TooHigh);

            float top = hMax + 0.05f - hit.Fraction * rayLength;
            if (top > hMax) return Refused(ClimbRefusal.TooHigh);
            if (top <= hMin) return Refused(ClimbRefusal.NoTop);
            if (hit.Normal.Z < COS_WALKABLE_SLOPE) return Refused(ClimbRefusal.TooSteep);
            if (MovesAgainstTheFloor(hit.Body, floor)) return Refused(ClimbRefusal.MovingTop);
            if (prim != null && prim.IsPhysical && prim.Mass < _mass) return Refused(ClimbRefusal.LightTop);

            // The footprint: four more rays down, a cross inside the body, each on something within the step-up of the top
            float arm = CLIMB_FOOTPRINT_SHARE * radius;
            float stepUp = StepUpHeight;
            for (int i = 0; i < 4; i++)
            {
                float along = i == 0 ? arm : i == 1 ? -arm : 0f;
                float across = i == 2 ? arm : i == 3 ? -arm : 0f;
                System.Numerics.Vector3 point = new System.Numerics.Vector3(topX + dx * along - dy * across, topY + dy * along + dx * across, startZ);

                if (!FirstClimbHit(point, down, out hit, out kind, out prim)) return Refused(ClimbRefusal.NoFootprint);
                if (kind == ClimbSurface.Avatar) return Refused(ClimbRefusal.AvatarInTheWay);
                if (hit.Fraction <= CLIMB_INSIDE_FRACTION) return Refused(ClimbRefusal.NoFootprint);

                float there = hMax + 0.05f - hit.Fraction * rayLength;
                if (Math.Abs(there - top) > stepUp) return Refused(ClimbRefusal.NoFootprint);
            }

            // The way up and the way over: the capsule itself swept, so a wall of any thickness is met
            float rise = top + CLIMB_TOP_CLEARANCE;
            System.Numerics.Vector3 up = new System.Numerics.Vector3(centre.X, centre.Y, centre.Z + rise);

            kind = FirstClimbSweepHit(centre, new System.Numerics.Vector3(0f, 0f, rise));
            if (kind == ClimbSurface.Avatar) return Refused(ClimbRefusal.AvatarInTheWay);
            if (kind == ClimbSurface.Surface) return Refused(ClimbRefusal.NoHeadroom);

            kind = FirstClimbSweepHit(up, new System.Numerics.Vector3(dx * over, dy * over, 0f));
            if (kind == ClimbSurface.Avatar) return Refused(ClimbRefusal.AvatarInTheWay);
            if (kind == ClimbSurface.Surface)
            {
                // Something over the top (a slab with less room than the avatar is tall) or beside the way (a slot, a thin wall)?
                float room = 2f * (this.CylinderHalfHeight + radius);
                bool ceiling = FirstClimbHit(new System.Numerics.Vector3(topX, topY, feetZ + top + 0.02f), new System.Numerics.Vector3(0f, 0f, room + CLIMB_TOP_CLEARANCE - 0.02f), out hit, out kind, out prim);
                return Refused(ceiling ? ClimbRefusal.NoHeadroom : ClimbRefusal.WayBlocked);
            }

            return new ClimbProbe(ClimbRefusal.None, top, faceDistance, over, new LibreMetaverse.Vector3(up.X + dx * over, up.Y + dy * over, up.Z));
        }

        // ---- the motion (ADR physics/0009 sections 1, 4 and 5) ----

        private static readonly ILog m_climbLog = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>No climb under way; the rise (straight up); the move over (along the heading); the settle (the 0.05 m drop onto the top, the ordinary move).</summary>
        private const int CLIMB_NONE = 0, CLIMB_RISE = 1, CLIMB_OVER = 2, CLIMB_SETTLE = 3;

        /// <summary>The wait after a climb ends before the next may start, ms (ADR physics/0009 section 5: a tunable guess): a staircase of thin prims then rises at most at the cooldown's rate.</summary>
        internal const ulong CLIMB_COOLDOWN = 1000;

        /// <summary>The fewest ms between two probes of one avatar (a guard): a key edge sooner is a jump with no probe.</summary>
        internal const ulong CLIMB_PROBE_INTERVAL = 250;

        /// <summary>Moves in a row that achieve less than half of what they asked, along the phase's direction, that abandon the climb (a solver guard: the moves' own cadence).</summary>
        private const int CLIMB_BLOCKED_MOVES = 2;

        /// <summary>A climb that has run 1.5 T + 0.1 s is let go (a guard).</summary>
        private const float CLIMB_RUN_LIMIT_FACTOR = 1.5f, CLIMB_RUN_LIMIT_EXTRA = 0.1f;

        /// <summary>An avatar whose own horizontal velocity is at or over this, m/s, is moving on a push or a slide and does not climb.</summary>
        private const float CLIMB_AT_REST_SPEED = 0.1f;

        /// <summary>At walking pace or slower: the key's speed is at most this share more than the walk (a run is twice it).</summary>
        private const float CLIMB_WALK_SHARE = 1.05f;

        /// <summary>The settle (the drop of 0.05 m onto the top) gets this long, ms, and no more than this far under the destination, m, before the top is taken to be gone.</summary>
        private const ulong CLIMB_SETTLE_TIME = 1000;
        private const float CLIMB_SETTLE_DROP = 0.5f;

        /// <summary>A position set within this far, m, of where the avatar is is the presence putting it where it already is, not a relocation: it does not end a climb.</summary>
        private const float CLIMB_POSITION_ECHO = 0.5f;

        /// <summary>More than this many climbs in this long, ms, is logged as a warning, at most once in the quiet time, ms (a detection threshold and not a limit: ADR physics/0009 section 5).</summary>
        private const int CLIMB_WARN_COUNT = 20;
        private const ulong CLIMB_WARN_WINDOW = 60000, CLIMB_WARN_QUIET = 600000;

        private int _climbPhase = CLIMB_NONE;
        private float _climbRiseLeft, _climbOverLeft, _climbSpeed, _climbRunLimit, _climbTop, _climbDestinationZ;
        private float _climbDx, _climbDy;
        private int _climbBlocked;
        private ulong _climbStartTicks, _climbSettleTicks, _climbCooldownUntil, _lastProbeTicks, _lastClimbWarn;
        private bool _hasProbed, _hasWarned;
        private LibreMetaverse.Vector3 _climbVelocity, _climbOwnVelocity;
        private int _climbArrived;
        private readonly Queue<ulong> _recentClimbs = new Queue<ulong>();

        private bool _jumpPending;
        private float _pendingTakeOff;
        private LibreMetaverse.Vector3 _pendingHeading;
        private bool _pendingHasPlace;
        private LibreMetaverse.Vector3 _pendingPlace;
        private ulong _pendingSince;

        /// <summary>
        /// How far, m, the avatar may be from where the scene presence tested a request (its land, its region's edge) when the request is resolved: a walker's move or a platform's carry since the key,
        /// not a relocation. Over it the request is the plain jump (ADR physics/0009: the presence's tests were made at the key's edge).
        /// </summary>
        internal const float CLIMB_REQUEST_DRIFT = 0.25f;

        /// <summary>How long, ms, a request may wait (for the step's probe budget) before it is given up as the plain jump: the probe guard's interval, a request is never older than the guard's own rate.</summary>
        internal const ulong CLIMB_REQUEST_LIFETIME = CLIMB_PROBE_INTERVAL;

        /// <summary>Whether a climb is under way: the rise, the move over, or the settle onto the top. The scene presence reads it to keep the jump's animation.</summary>
        public bool IsClimbing
        {
            get { return Volatile.Read(ref _climbPhase) != CLIMB_NONE; }
        }

        /// <summary>
        /// Whether the last climb arrived (the avatar stands on the top), once: the scene presence takes it to end the climb with its ending animation (ScenePresence.CLIMB_ENDING_ANIMATION). An abandoned climb sets nothing: the avatar lands
        /// as after any fall.
        /// </summary>
        public bool TakeClimbArrival()
        {
            return Interlocked.Exchange(ref _climbArrived, 0) != 0;
        }

        /// <summary>
        /// The jump key's edge (ADR physics/0009 sections 1 and 4): a climb when the avatar faces a ledge it can climb and every condition of the character holds, else the plain jump, exactly
        /// (<see cref="Jump"/>). <paramref name="heading"/> is the avatar's heading (the yaw of its body rotation: its horizontal part). <paramref name="allowClimb"/> false is the plain jump: the scene
        /// presence says it for a bot and for anything the presence's own conditions refuse (flight, a sit, a script that holds the avatar, land the avatar may not enter, a region's edge).
        /// The request is decided at the avatar's next move, where the probe's budget of a step is counted. <paramref name="testedAt"/> is where the presence made its tests: a request resolved
        /// more than <see cref="CLIMB_REQUEST_DRIFT"/> from it (a relocation since the key), or one that has waited <see cref="CLIMB_REQUEST_LIFETIME"/> ms for the budget, is the plain jump.
        /// </summary>
        public void JumpOrClimb(float takeOffSpeed, LibreMetaverse.Vector3 heading, bool allowClimb = true, LibreMetaverse.Vector3? testedAt = null)
        {
            if (!(takeOffSpeed > 0f)) return;
            _scene.QueueCommand(new Commands.GenericSyncCmd((JoltScene scene) =>
            {
                if (_disposed) return;
                if (!allowClimb)
                {
                    TakeOff(takeOffSpeed);
                    return;
                }

                _jumpPending = true;
                _pendingTakeOff = takeOffSpeed;
                _pendingHeading = heading;
                _pendingHasPlace = testedAt.HasValue;
                _pendingPlace = testedAt ?? LibreMetaverse.Vector3.Zero;
                _pendingSince = _scene.CharacterTicks();
            }));
        }

        /// <summary>The conditions of the character for a climb (ADR physics/0009 section 1), beyond those of the jump it falls back to.</summary>
        private bool MayClimb()
        {
            if (_flying || _groundSitHeld || _climbPhase != CLIMB_NONE) return false;
            // the jump's own conditions: a refused climb is that jump, and an avatar that could not jump could not climb
            if (!_collidingGround || _vForces.Z > 0.1f || _vGravity.Z < -0.5f) return false;
            // standing: the last move's ground state (not steep ground, not the grace of the ground contact)
            if (_character.GroundState != GroundState.OnGround) return false;
            // not being pushed: no velocity of its own, no impulse going on (the push memory), no force a script holds on it
            if (_vForces.WithZ(0f).Length() >= CLIMB_AT_REST_SPEED) return false;
            if (_pushGoingOn || (_pushedSinceLastMove && _movesSincePush <= PUSH_MEMORY)) return false;
            if (_cForces != LibreMetaverse.Vector3.Zero) return false;
            // at a walk or slower: a run is a jump
            float key = (float)Math.Sqrt(_vTarget.X * _vTarget.X + _vTarget.Y * _vTarget.Y) * (RunDoublesTheTarget ? 2f : 1f);
            return key <= CLIMB_WALK_SHARE * Halcyon.Framework.AvatarBody.ClimbSpeed(_hipHeight, Settings.Instance.Gravity);
        }

        /// <summary>At the start of a move: the key's edge asked since the last one becomes a climb or the jump.</summary>
        private void ResolveJumpRequest()
        {
            if (!_jumpPending) return;

            ulong now = _scene.CharacterTicks();
            bool stale = now - _pendingSince > CLIMB_REQUEST_LIFETIME
                || (_pendingHasPlace && LibreMetaverse.Vector3.Distance(PhysUtil.JoltVectorToOmv(_character.Position), _pendingPlace) > CLIMB_REQUEST_DRIFT);
            if (stale)
            {
                // The presence's tests were made at the key, somewhere else or a while ago: the key is the jump it always was
                _jumpPending = false;
                TakeOff(_pendingTakeOff);
                return;
            }

            if (MayClimb() && (!_hasProbed || now - _lastProbeTicks >= CLIMB_PROBE_INTERVAL))
            {
                if (now < _climbCooldownUntil)
                {
                    // counted at the probe guard's rate: a key held down through the cooldown is not a refusal a frame
                    _hasProbed = true;
                    _lastProbeTicks = now;
                    RefusedClimb("the cooldown");
                }
                else
                {
                    // over the step's budget: the request waits for the avatar's next move, and the jump or climb with it
                    if (!_scene.TryTakeClimbProbe()) return;

                    _hasProbed = true;
                    _lastProbeTicks = now;
                    ClimbProbe probe = ProbeClimb(_pendingHeading);
                    if (probe.Climbable)
                    {
                        _jumpPending = false;
                        BeginClimb(probe, _pendingHeading, now);
                        return;
                    }

                    if (probe.Refusal != ClimbRefusal.NoLedge) RefusedClimb(probe.Refusal.ToString());
                }
            }

            _jumpPending = false;
            TakeOff(_pendingTakeOff);
        }

        private void RefusedClimb(string reason)
        {
            _scene.NoteClimb(ClimbOutcome.Refused);
            if (m_climbLog.IsDebugEnabled) m_climbLog.DebugFormat("[CLIMB]: avatar {0} refused: {1}", LocalID, reason);
        }

        private void BeginClimb(ClimbProbe probe, LibreMetaverse.Vector3 heading, ulong now)
        {
            float length = (float)Math.Sqrt(heading.X * heading.X + heading.Y * heading.Y);
            _climbDx = heading.X / length;
            _climbDy = heading.Y / length;
            _climbTop = probe.TopHeight;
            _climbRiseLeft = probe.TopHeight + CLIMB_TOP_CLEARANCE;
            _climbOverLeft = probe.Over;
            _climbDestinationZ = probe.Destination.Z;
            _climbSpeed = Halcyon.Framework.AvatarBody.ClimbSpeed(_hipHeight, Settings.Instance.Gravity);
            _climbRunLimit = CLIMB_RUN_LIMIT_FACTOR * (_climbRiseLeft + _climbOverLeft) / _climbSpeed + CLIMB_RUN_LIMIT_EXTRA;
            _climbStartTicks = now;
            _climbBlocked = 0;
            _climbVelocity = LibreMetaverse.Vector3.Zero;
            _climbOwnVelocity = LibreMetaverse.Vector3.Zero;

            // The floor it stands on carries it (a platform, a ship's deck): found as a move finds it, kept for the climb
            _character.UpdateGroundVelocity();
            _rideBody = default(BodyID);
            _rideSpin = System.Numerics.Vector3.Zero;
            _rideVelocity = LibreMetaverse.Vector3.Zero;
            if (_character.GroundState == GroundState.OnGround && _rideOnBehavior.IsRideOnBody(new BodyID(_character.GroundBodyId)))
            {
                _rideVelocity = PhysUtil.JoltVectorToOmv(_character.GroundVelocity);
                _rideBody = new BodyID(_character.GroundBodyId);
                _rideSpin = _character.GroundVelocity - _scene.World.Bodies.GetLinearVelocity(_rideBody);
            }

            // No velocity of its own for the climb: gravity does not build up, the keys' command is kept and not applied
            _vForces = LibreMetaverse.Vector3.Zero;
            _vGravity = LibreMetaverse.Vector3.Zero;
            _foldedFloor = LibreMetaverse.Vector3.Zero;
            _slideSpeed = 0f;
            _wasFlying = _flying;
            _wasAirborne = true;

            // in the air for the climb, as for a jump
            _collidingGround = false;
            _colliding = false;
            _lastGroundContactTicks = 0;

            Volatile.Write(ref _climbPhase, CLIMB_RISE);
        }

        /// <summary>The velocity of the floor the climb started on, as the step has it now: zero when it was not riding anything or the body is gone.</summary>
        private System.Numerics.Vector3 ClimbFloorVelocity()
        {
            if (_rideBody.IsInvalid || !_scene.World.Bodies.IsAdded(_rideBody)) return System.Numerics.Vector3.Zero;
            return FloorVelocity(_scene.World.System);
        }

        private ExtendedUpdateSettings ClimbUpdateSettings(bool over)
        {
            // No stick to the floor (the climber is above what it climbs onto, and the pass would pull it down onto the edge); a small thing on the top is still stepped onto, as by any walker
            return new ExtendedUpdateSettings
            {
                WalkStairsStepUp = over ? new System.Numerics.Vector3(0f, 0f, StepUpHeight) : System.Numerics.Vector3.Zero,
            };
        }

        /// <summary>
        /// One move of the rise or the move over: an ordinary swept move of the controller at the climb's speed, with the carried floor's velocity added, never placed. Returns false when the climb was
        /// abandoned before the move (flight, a sit, a climb that ran long), and the ordinary move follows.
        /// </summary>
        private bool ClimbMove(float seconds, uint frameNum)
        {
            ulong now = _scene.CharacterTicks();
            if (_flying || _groundSitHeld || (now - _climbStartTicks) * 0.001f > _climbRunLimit)
            {
                AbandonClimb(_flying ? "flight" : _groundSitHeld ? "a sit" : "it ran long", true);
                return false;
            }

            bool rising = _climbPhase == CLIMB_RISE;
            float left = rising ? _climbRiseLeft : _climbOverLeft;
            float asked = Math.Min(_climbSpeed * seconds, left);
            System.Numerics.Vector3 direction = rising ? System.Numerics.Vector3.UnitZ : new System.Numerics.Vector3(_climbDx, _climbDy, 0f);
            System.Numerics.Vector3 floor = ClimbFloorVelocity();
            System.Numerics.Vector3 own = direction * (asked / seconds);
            System.Numerics.Vector3 before = _character.Position;

            _velocityAtMoveStart = _velocity;
            _airborneMove = true;
            _fallingMove = false;
            _hits.Clear();
            _character.LinearVelocity = own + floor;
            _character.ExtendedUpdate(seconds, ClimbUpdateSettings(!rising), JoltWorld.MovingLayer, _scene.World.System, _scene.World.TempAllocator);

            System.Numerics.Vector3 moved = _character.Position - before;
            AddAvatarsTouched(moved);
            PlaceInnerBody(false);

            LibreMetaverse.Vector3 lastPosition = _position;
            _position = PhysUtil.JoltVectorToOmv(_character.Position);
            _lastSync = _scene.CharacterTicks();

            // along the phase's direction, relative to the floor that carries it
            float achieved = System.Numerics.Vector3.Dot(moved - floor * seconds, direction);
            if (asked > 1e-5f) _climbBlocked = achieved < 0.5f * asked ? _climbBlocked + 1 : 0;
            left -= Math.Min(Math.Max(achieved, 0f), left);

            // in the air for the whole climb; what it touched is reported as a walker's touches are
            _colliding = false;
            _collidingGround = false;
            ProcessHits(PhysUtil.JoltVectorToOmv(moved), false, seconds);
            _rideOnBehavior.AvatarNotStandingOnPrim();

            _climbOwnVelocity = PhysUtil.JoltVectorToOmv(own);
            _climbVelocity = PhysUtil.JoltVectorToOmv(own + floor);
            SetVelocityAndRequestTerseUpdate(seconds, LibreMetaverse.Vector3.Zero, false);
            ReportCollisionsFromLastFrame(frameNum);
            if (!_position.ApproxEquals(lastPosition, POSITION_COMPARISON_TOLERANCE)) RequestPhysicsPositionUpdate();

            if (rising) _climbRiseLeft = left;
            else _climbOverLeft = left;

            if (_climbBlocked >= CLIMB_BLOCKED_MOVES)
            {
                AbandonClimb("blocked", true);
            }
            else if (left <= 1e-4f)
            {
                if (rising)
                {
                    Volatile.Write(ref _climbPhase, CLIMB_OVER);
                    _climbBlocked = 0;
                }
                else
                {
                    // Over: gravity resumes from zero and the avatar settles the 0.05 m onto the top as a short drop, landing as from any fall. What the key gave and the floor's velocity are the avatar's
                    // own as it would be leaving the ground (the next move folds them in, and the landing gives them back).
                    _vForces = LibreMetaverse.Vector3.Zero;
                    _vGravity = LibreMetaverse.Vector3.Zero;
                    _rideVelocity = PhysUtil.JoltVectorToOmv(floor);
                    _wasAirborne = false;
                    _climbSettleTicks = _scene.CharacterTicks();
                    Volatile.Write(ref _climbPhase, CLIMB_SETTLE);
                }
            }

            return true;
        }

        /// <summary>The end of an ordinary move in the settle: it lands, or the top is gone and the avatar is let go.</summary>
        private void CheckSettled()
        {
            ulong now = _scene.CharacterTicks();
            if (_flying || _groundSitHeld || now - _climbSettleTicks > CLIMB_SETTLE_TIME || _position.Z < _climbDestinationZ - CLIMB_SETTLE_DROP)
            {
                AbandonClimb(_flying ? "flight" : _groundSitHeld ? "a sit" : "the top was gone", true);
            }
            else if (_collidingGround)
            {
                EndClimb(true, "climbed");
            }
        }

        /// <summary>
        /// The avatar lets go (ADR physics/0009 section 4): its own velocity becomes the carried floor's and nothing else, and gravity acts. It falls from where it is; the controller never went
        /// through anything, so it ends inside nothing. Counted <c>aborted</c>; no arrival. Safe to call when no climb is under way.
        /// </summary>
        /// <param name="carryFloor">False for a position set (a teleport): no velocity goes with the avatar.</param>
        private void AbandonClimb(string reason, bool carryFloor)
        {
            if (_climbPhase == CLIMB_NONE) return;

            _vForces = LibreMetaverse.Vector3.Zero;
            _vGravity = LibreMetaverse.Vector3.Zero;
            _wasAirborne = false;
            if (carryFloor)
            {
                _rideVelocity = PhysUtil.JoltVectorToOmv(ClimbFloorVelocity());
            }
            else
            {
                _rideVelocity = LibreMetaverse.Vector3.Zero;
                _foldedFloor = LibreMetaverse.Vector3.Zero;
            }

            EndClimb(false, reason);
        }

        private void EndClimb(bool arrived, string reason)
        {
            ulong now = _scene.CharacterTicks();
            float seconds = (now - _climbStartTicks) * 0.001f;
            Volatile.Write(ref _climbPhase, CLIMB_NONE);
            _climbCooldownUntil = now + CLIMB_COOLDOWN;
            _climbBlocked = 0;

            if (!arrived)
            {
                _scene.NoteClimb(ClimbOutcome.Aborted);
                if (m_climbLog.IsDebugEnabled) m_climbLog.DebugFormat("[CLIMB]: avatar {0} aborted: {1}, top {2:F2} m, after {3:F2} s", LocalID, reason, _climbTop, seconds);
                return;
            }

            Interlocked.Exchange(ref _climbArrived, 1);
            _scene.NoteClimb(ClimbOutcome.Climbed);
            if (m_climbLog.IsDebugEnabled) m_climbLog.DebugFormat("[CLIMB]: avatar {0} climbed: top {1:F2} m, in {2:F2} s", LocalID, _climbTop, seconds);

            _recentClimbs.Enqueue(now);
            while (_recentClimbs.Count > 0 && now - _recentClimbs.Peek() > CLIMB_WARN_WINDOW) _recentClimbs.Dequeue();
            if (_recentClimbs.Count > CLIMB_WARN_COUNT && (!_hasWarned || now - _lastClimbWarn >= CLIMB_WARN_QUIET))
            {
                _hasWarned = true;
                _lastClimbWarn = now;
                m_climbLog.WarnFormat("[CLIMB]: avatar {0} made {1} climbs in 60 s", LocalID, _recentClimbs.Count);
            }
        }

        /// <summary>The abandon rules that act from outside the character's own move (an impulse, a force, a position set, a new controller, a suspend, removal).</summary>
        private void LetGoOfTheClimb(string reason, bool carryFloor)
        {
            AbandonClimb(reason, carryFloor);
        }
    }
}
