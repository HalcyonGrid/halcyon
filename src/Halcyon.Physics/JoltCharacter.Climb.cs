using System;
using System.Collections.Generic;
using Halcyon.Physics.Manager;
using JoltPhysicsSharp;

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

        /// <summary>STUB (red commit): a jump.</summary>
        public void JumpOrClimb(float takeOffSpeed, LibreMetaverse.Vector3 heading, bool allowClimb = true)
        {
            Jump(takeOffSpeed);
        }

        public bool IsClimbing { get { return false; } }

        public bool TakeClimbArrival() { return false; }
    }
}
