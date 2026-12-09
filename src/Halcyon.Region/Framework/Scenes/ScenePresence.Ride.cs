using System;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Framework.Geom;
using Halcyon.Physics;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// A standing rider (ADR 0050 points 2, 5, 6 and 10, handoff brief 63d-c stage C4): an avatar that stands on a physical link set rides it, and a ride that carries an avatar over a region line takes it along. This
    /// is the presence's side of it: which link set the avatar rides (the physics says; a jump on deck keeps it for <see cref="RideAlong.AirGrace"/>), where on it the avatar stands, the placing of an arrival on its
    /// ride, and whether the avatar may be where its ride has taken it, up to <see cref="RideAlong.Reach"/> outside the region (the neighbour's copy of its access data answers: <see cref="Scene.DecideOccupy(AccessAvatar, Vector3d, bool)"/>).
    /// The ride itself, its crossing and its departure are not here (stage C5), and the model of a rider (momentum, the ride rule) is physics's (brief 79d).
    /// </summary>
    public partial class ScenePresence
    {
        /// <summary>What the presence knows of its ride: the link set by the id of its root, and when the avatar last stood on it (<see cref="RideClock"/>, milliseconds).</summary>
        private sealed class RideState
        {
            public readonly UUID Group;
            private long m_lastOn;

            public RideState(UUID group, long at)
            {
                Group = group;
                m_lastOn = at;
            }

            public long LastOn
            {
                get { return Volatile.Read(ref m_lastOn); }
                set { Volatile.Write(ref m_lastOn, value); }
            }
        }

        private volatile RideState m_ride;

        /// <summary>The ride an arriving avatar named and the place it stood at on it, from the update that brought it (<see cref="CopyFrom"/>), until the provisional root has been put on it.</summary>
        private UUID m_arrivalRide;
        private Vector3 m_arrivalPlace;

        private AccessAvatar m_accessAvatar;
        private int m_crossingsStartedByPosition;
        private volatile bool m_rideAlongEnded;

        /// <summary>The clock the air grace is measured on, milliseconds; a test drives it.</summary>
        internal Func<long> RideClock = () => Environment.TickCount64;

        /// <summary>The link set the avatar rides now, by the id of its root; nobody (zero) when it rides nothing.</summary>
        internal UUID RidingGroupId
        {
            get { RideState ride = m_ride; return ride == null ? UUID.Zero : ride.Group; }
        }

        /// <summary>
        /// True when the avatar rode along to a place its ride-along could not stay at: outside the region, riding, and refused there (a ban over the neighbour's parcel, no copy of the neighbour, beyond the reach). It is
        /// the last answer of <see cref="MayStayOutside"/> for a rider outside, and clears when the avatar is allowed again, is inside, or rides something else.
        /// </summary>
        internal bool RideAlongEnded
        {
            get { return m_rideAlongEnded; }
        }

        /// <summary>The number of crossings this avatar's own position started (<see cref="CheckForBorderCrossing"/>): the ride's own crossing is not counted.</summary>
        internal int CrossingsStartedByPosition
        {
            get { return Volatile.Read(ref m_crossingsStartedByPosition); }
        }

        /// <summary>The position stored when the avatar logs out: where it is, clamped into the region that holds it (a login outside 0 to 256 would find no region or parcel).</summary>
        internal Vector3 LogoutPosition
        {
            get
            {
                Vector3 position = AbsolutePosition;
                if (!Util.IsValidRegionXY(position))
                    Util.ForceValidRegionXY(ref position);
                return position;
            }
        }

        /// <summary>The avatar rides this link set from now (an arrival put on its ride): the ride is kept while the physics agrees, or the avatar is in the air within the grace.</summary>
        internal void StartRiding(UUID group)
        {
            if (group == UUID.Zero)
            {
                EndRide();
                return;
            }
            RideState ride = m_ride;
            if (ride == null || ride.Group != group)
            {
                m_ride = new RideState(group, RideClock());
                m_rideAlongEnded = false;
            }
            else
                ride.LastOn = RideClock();
        }

        private void EndRide()
        {
            m_ride = null;
            m_rideAlongEnded = false;
        }

        /// <summary>
        /// Brings the ride up to what the physics says now (ADR 0050 point 2): the avatar rides the link set its character stands on, a prim that carries it; in the air it keeps the ride for the grace, while it is over the
        /// ride's bounding box and has touched nothing else; flying, seated, on anything else, a bot, a ride that is gone: it rides nothing.
        /// </summary>
        internal void UpdateRide()
        {
            RideState ride = m_ride;
            JoltCharacter pa = PhysicsActor;
            if (pa == null || IsBot || pa.Flying || IsSeatedOrHeld())
            {
                if (ride != null) EndRide();
                return;
            }

            long now = RideClock();
            UUID standing = pa.RideRootUuid;
            if (standing != UUID.Zero && DeckOf(standing) != null)
            {
                if (ride == null || ride.Group != standing)
                {
                    m_ride = new RideState(standing, now);
                    m_rideAlongEnded = false;
                }
                else
                    ride.LastOn = now;
                return;
            }

            if (ride == null)
                return;

            if (!pa.CollidingGround && now - ride.LastOn <= (long)RideAlong.AirGrace.TotalMilliseconds && OverTheRide(ride.Group, pa.Position))
                return;

            EndRide();
        }

        private bool IsSeatedOrHeld()
        {
            lock (m_posInfo)
                return m_posInfo.Parent != null || m_held != null;
        }

        private SceneObjectGroup DeckOf(UUID group)
        {
            SceneObjectPart part = m_scene.GetSceneObjectPart(group);
            SceneObjectGroup deck = part == null ? null : part.ParentGroup;
            return deck != null && deck.RootPart != null && deck.RootPart.UUID == group ? deck : null;
        }

        /// <summary>The place of a world position in the frame of the ride's root, by the pose the physics has for it: where on the deck an avatar stands. False when the ride has no body.</summary>
        private bool TryPlaceOn(UUID group, Vector3 world, out Vector3 place, out SceneObjectGroup deck)
        {
            place = Vector3.Zero;
            deck = DeckOf(group);
            JoltPrim body = deck == null ? null : deck.RootPart.PhysActor;
            if (body == null || !body.IsPhysical)
                return false;
            place = (world - body.Position) * Quaternion.Inverse(body.Rotation);
            return true;
        }

        private bool OverTheRide(UUID group, Vector3 world)
        {
            if (!TryPlaceOn(group, world, out Vector3 place, out SceneObjectGroup deck))
                return false;
            Box box = deck.RelativeBoundingBox(false);
            Vector3 half = box.Size / 2f;
            return Math.Abs(place.X - box.Center.X) <= half.X && Math.Abs(place.Y - box.Center.Y) <= half.Y;
        }

        /// <summary>
        /// For the update an avatar's message is made from (<see cref="CopyToForRootAgent"/>): the ride it names and its place in the frame of the ride's root, as the physics has both now. Nothing for an avatar that
        /// rides nothing.
        /// </summary>
        private void FillRide(AgentData cAgent)
        {
            UpdateRide();
            RideState ride = m_ride;
            JoltCharacter pa = PhysicsActor;
            if (ride == null || pa == null)
                return;
            if (!TryPlaceOn(ride.Group, pa.Position, out Vector3 place, out SceneObjectGroup _))
                return;
            cAgent.StandingOnGroup = ride.Group;
            cAgent.StandingOffset = place;
        }

        // ---- the receiving side

        /// <summary>
        /// Where an arrival that names a ride stands: the pose the ride has now times the place it stood at (ADR 0050 point 6). False, and the arrival is a walker's, when there is no ride (not in the scene, no body, not
        /// physical), or the place is not a number, or it is outside the ride's bounding box grown by <see cref="RideAlong.PlaceMargin"/>.
        /// </summary>
        internal static bool TryPlaceOnRide(Scene scene, UUID group, Vector3 place, out Vector3 world, out UUID root)
        {
            world = Vector3.Zero;
            root = UUID.Zero;
            if (group == UUID.Zero || !IsFinite(place))
                return false;

            SceneObjectPart part = scene.GetSceneObjectPart(group);
            SceneObjectGroup deck = part == null ? null : part.ParentGroup;
            if (deck == null || deck.RootPart == null || deck.RootPart.UUID != group)
                return false;
            JoltPrim body = deck.RootPart.PhysActor;
            if (body == null || !body.IsPhysical)
                return false;

            Box box = deck.RelativeBoundingBox(false);
            if (box.Size.X < 0f || box.Size.Y < 0f || box.Size.Z < 0f)
                return false;
            Vector3 reach = box.Size / 2f + new Vector3(RideAlong.PlaceMargin, RideAlong.PlaceMargin, RideAlong.PlaceMargin);
            if (Math.Abs(place.X - box.Center.X) > reach.X || Math.Abs(place.Y - box.Center.Y) > reach.Y || Math.Abs(place.Z - box.Center.Z) > reach.Z)
                return false;

            Vector3 at = body.Position + place * body.Rotation;
            if (!IsFinite(at))
                return false;
            world = at;
            root = group;
            return true;
        }

        private static bool IsFinite(Vector3 v)
        {
            return !float.IsNaN(v.X) && !float.IsInfinity(v.X) && !float.IsNaN(v.Y) && !float.IsInfinity(v.Y) && !float.IsNaN(v.Z) && !float.IsInfinity(v.Z);
        }

        // ---- outside the region

        /// <summary>
        /// Whether a riding avatar may be at this position although it is outside 0 to 256 (ADR 0050 points 5 and 10): it rides, is not a bot, is within <see cref="RideAlong.Reach"/> of the region on each axis, is not
        /// a number, and the neighbour's copy of its access data lets it be there (<see cref="Scene.DecideOccupy(AccessAvatar, Vector3d, bool)"/> at the real position: no copy, a copy of another side, a ban or
        /// a restriction over the parcel there, all refuse). A position inside is not outside: true. The answer is recorded in <see cref="RideAlongEnded"/> for a rider outside.
        /// </summary>
        internal bool MayStayOutside(Vector3 position)
        {
            if (IsBot || m_ride == null)
                return false;
            if (float.IsNaN(position.X) || float.IsNaN(position.Y) || float.IsNaN(position.Z))
                return false;

            bool insideX = position.X >= Constants.OUTSIDE_REGION_NEGATIVE_EDGE && position.X < Constants.OUTSIDE_REGION;
            bool insideY = position.Y >= Constants.OUTSIDE_REGION_NEGATIVE_EDGE && position.Y < Constants.OUTSIDE_REGION;
            if (insideX && insideY)
            {
                m_rideAlongEnded = false;
                return true;
            }

            bool allowed = WithinReach(position) && AllowedOutside(position);
            m_rideAlongEnded = !allowed;
            return allowed;
        }

        private static bool WithinReach(Vector3 position)
        {
            float reach = RideAlong.Reach;
            return position.X >= Constants.OUTSIDE_REGION_NEGATIVE_EDGE - reach && position.X < Constants.OUTSIDE_REGION + reach
                && position.Y >= Constants.OUTSIDE_REGION_NEGATIVE_EDGE - reach && position.Y < Constants.OUTSIDE_REGION + reach;
        }

        private bool AllowedOutside(Vector3 position)
        {
            AccessAvatar avatar = m_accessAvatar;
            if (avatar == null)
                m_accessAvatar = avatar = m_scene.AccessAvatarFor(UUID);
            double size = Constants.RegionSize;
            Vector3d global = new Vector3d(m_scene.RegionInfo.RegionLocX * size + position.X, m_scene.RegionInfo.RegionLocY * size + position.Y, position.Z);
            return m_scene.DecideOccupy(avatar, global) == AccessDecision.Allowed;
        }

        /// <summary>
        /// Brings a position into the region as today's clamps do, except for a rider that may stay outside it (<see cref="MayStayOutside"/>): its place is kept in x and y, and only z is kept valid. Returns whether the
        /// position was changed. A position that is valid (a number inside, or not a number: today's tests take it as it is) is not touched.
        /// </summary>
        internal bool KeepInside(ref Vector3 position)
        {
            if (Util.IsValidRegionXYZ(position))
                return false;

            if (!Util.IsValidRegionXY(position) && MayStayOutside(position))
            {
                float z = Utils.Clamp(position.Z, Constants.REGION_MINIMUM_Z, Constants.REGION_MAXIMUM_Z);
                if (z == position.Z)
                    return false;
                position = position.WithZ(z);   // only the height was out of range
                return true;
            }

            Util.ForceValidRegionXYZ(ref position);
            return true;
        }

        /// <summary>
        /// Whether a position is one the avatar may be at as it is: inside the region, or outside it and kept there by its ride (<see cref="MayStayOutside"/>) at a valid height. Where today's code takes a position that is not
        /// valid for an illegal one (the takeover's emergency position).
        /// </summary>
        internal bool IsPlaceableAt(Vector3 position)
        {
            if (Util.IsValidRegionXYZ(position))
                return true;
            return !Util.IsValidRegionXY(position) && position.Z >= Constants.REGION_MINIMUM_Z && position.Z <= Constants.REGION_MAXIMUM_Z && MayStayOutside(position);
        }
    }
}
