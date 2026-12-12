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

        private volatile AccessAvatar m_accessAvatar;
        private long m_accessFactsAt = Never;   // RideClock: when the scene thread last read the facts the copy's evaluation needs (RideAlong.FactsRefresh)
        private StandingRider m_rideAlong;
        private int m_crossingsStartedByPosition;
        private volatile bool m_rideAlongEnded;

        /// <summary>Nothing recorded: the avatar is not outside, or its ride moves.</summary>
        private const long Never = long.MinValue;
        private long m_outsideSince = Never;   // RideClock: when the avatar was first outside the line on this ride (the bound in time: RideAlong.OutsideLimit)
        private long m_stoppedSince = Never;   // RideClock: since when the ride has been stopped with the avatar outside (RideAlong.StoppedFor)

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
                ForgetTimeOutside();
            }
            else
                ride.LastOn = RideClock();
        }

        private void EndRide()
        {
            m_ride = null;
            m_rideAlongEnded = false;
            ForgetTimeOutside();
        }

        private void ForgetTimeOutside()
        {
            Volatile.Write(ref m_outsideSince, Never);
            Volatile.Write(ref m_stoppedSince, Never);
        }

        /// <summary>
        /// Brings the ride up to what the physics says now (ADR 0050 point 2): the avatar rides the link set its character stands on, a prim that carries it; in the air it keeps the ride for the grace, while it is over the
        /// ride's bounding box and has touched nothing else; flying, seated, on anything else, a bot, a ride that is gone: it rides nothing.
        /// </summary>
        internal void UpdateRide()
        {
            if (RideAlongInProgress != null)
                return;   // the ride is being crossed (ADR 0050 point 8): it is out of the scene, and what the avatar rides is what the record says until the crossing is over

            RideState ride = m_ride;
            JoltCharacter pa = PhysicsActor;
            if (pa == null || IsBot || pa.Flying || IsSeated())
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
                    ForgetTimeOutside();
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

        /// <summary>Whether the avatar sits (a seated rider rides what it sits on: seated riders keep today's rules). A held avatar that stands rides as any other does (ADR 0050 point 12).</summary>
        private bool IsSeated()
        {
            lock (m_posInfo)
                return m_posInfo.Parent != null;
        }

        /// <summary>
        /// Whether this avatar's viewer is late and it stands (ADR 0050 point 12): a provisional root (ADR 0045), or a held avatar with no seat (ADR 0048 point 3). Such an avatar has no connection of its own that a
        /// crossing could use, and goes with its ride as an avatar on foot passes on (ADR 0048 point 12).
        /// </summary>
        internal bool IsLateOnFoot
        {
            get
            {
                lock (m_posInfo)
                    return (m_isChildAgent && m_provisional != null && m_posInfo.Parent == null) || (!m_isChildAgent && m_held != null && m_posInfo.Parent == null);
            }
        }

        /// <summary>Whether a late rider has the time left and the room for a pass-on (the held time left is at least <see cref="FootMinimumLeft"/>, and the region can keep a forward pointer): what the pass-on itself needs.</summary>
        private bool LateRiderCanBePassedOn()
        {
            long deadline;
            lock (m_posInfo)
            {
                ProvisionalState state = m_provisional;
                HeldRide held = m_held;
                if (m_isChildAgent && state != null)
                    deadline = state.DeadlineMilliseconds;
                else if (!m_isChildAgent && held != null && !held.PassingOn && !m_heldSessionEnding)
                    deadline = held.DeadlineMilliseconds;
                else
                    return false;
            }
            return deadline - ProvisionalClock() >= (long)FootMinimumLeft.TotalMilliseconds && m_scene.ForwardPointers.HasRoom;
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
        /// For the update an avatar's message is made from (<see cref="CopyToForRootAgent"/>): the ride it names and its place in the frame of the ride's root, the place its character follows on the deck. Nothing for an avatar that
        /// rides nothing, or that follows no point of its ride.
        /// </summary>
        private void FillRide(AgentData cAgent)
        {
            StandingRider along = RideAlongInProgress;
            if (along != null)
            {
                // The ride has gone with the object: the avatar names the ride and the place it stood at as they were recorded before anything was suspended (ADR 0050 point 6 item 3)
                cAgent.Velocity = along.Velocity;
                cAgent.OwnVelocity = along.OwnVelocity;
                cAgent.FloorVelocity = along.FloorVelocity;
                cAgent.StandingOnGroup = along.Group;
                cAgent.StandingOffset = along.Place;
                return;
            }

            UpdateRide();
            RideState ride = m_ride;
            JoltCharacter pa = PhysicsActor;
            if (ride == null || pa == null)
                return;

            // The place is the one the character follows on the deck (as of the step it was carried at, whatever the deck has done since: a suspended character is not carried). Without one (a jump keeps its ride for the air grace
            // and follows no point in the air) the two poses give it for a character that is moving as it was (the deck is synced before the characters: a step of the deck apart, 0.28 m at 20 m/s, well inside the margin a
            // place may be outside the box by). For a character that is suspended they are metres apart, and no place is sent that could be off by more than that margin: the rider names no ride and arrives as a
            // walker (review of A5, L1).
            SceneObjectGroup deck = DeckOf(ride.Group);
            JoltPrim body = deck == null ? null : deck.RootPart.PhysActor;
            if (body == null || !body.IsPhysical)
                return;
            if (!pa.TryGetPlaceOnDeck(body, out Vector3 place))
            {
                if (pa.IsSuspended || !TryPlaceOn(ride.Group, pa.Position, out place, out SceneObjectGroup _))
                    return;
            }
            cAgent.StandingOnGroup = ride.Group;
            cAgent.StandingOffset = place;
        }

        // ---- the departure side (ADR 0050 points 6, 7 and 8)

        /// <summary>The ride-along this avatar is in (from the ride's crossing beginning until the avatar's part of it is over), or null. While it exists the avatar's own border check returns, as for any transit.</summary>
        internal StandingRider RideAlongInProgress
        {
            get { return Volatile.Read(ref m_rideAlong); }
        }

        /// <summary>The ride-along starts: the avatar's own border check returns from now.</summary>
        internal void BeginRideAlong(StandingRider rider)
        {
            Volatile.Write(ref m_rideAlong, rider);
        }

        /// <summary>The avatar's part of the ride's crossing is over (it crossed, was left behind, or the ride was put back): its own position rule applies again. Only the record it was started with ends.</summary>
        internal void EndRideAlong(StandingRider rider)
        {
            Interlocked.CompareExchange(ref m_rideAlong, null, rider);
        }

        /// <summary>
        /// Whether this avatar goes along with the ride (<paramref name="grp"/>) into the neighbour (ADR 0050 point 6 item 2) and, if it does, its record: where it stands on the ride and its velocities, taken now, before anything
        /// is suspended. It goes along when it rides this link set (<see cref="UpdateRide"/>), is not a bot, can leave now (not in a transit, established, its connections made), is within <see cref="RideAlong.Reach"/> of the
        /// line the ride crosses, may be where it is (<see cref="MayStayOutside"/>), has not been refused by that neighbour's gate lately, and the copy of the neighbour allows it in over the edge cell it will come in at.
        /// </summary>
        /// <param name="dx">The direction of the neighbour in x: -1, 0 or 1.</param>
        /// <param name="dy">The direction of the neighbour in y.</param>
        internal bool TryRecordRide(SceneObjectGroup grp, SimpleRegionInfo destination, int dx, int dy, out StandingRider rider)
        {
            rider = null;
            bool late = IsLateOnFoot;   // a provisional root or a held standing avatar: its viewer is not here, it goes after the ride as an avatar on foot passes on (ADR 0050 point 12)
            if ((IsChildAgent && !late) || IsBot || RideAlongInProgress != null)
                return false;
            if (m_scene.AvatarIsInTransit(UUID) || IsInTransit)
                return false;
            JoltCharacter pa = PhysicsActor;
            if (pa == null)
                return false;
            if (late)
            {
                if (IsBeingPassedOnFoot || !LateRiderCanBePassedOn())
                    return false;
            }
            else
            {
                if (Connection == null || Connection.State != Halcyon.Framework.AvatarConnectionState.Established)
                    return false;
                if (!CanExitRegion || RemotePresences.HasConnectionsEstablishing())
                    return false;
            }

            UpdateRide();
            UUID root = grp.RootPart.UUID;
            if (m_ride == null || m_ride.Group != root)
                return false;

            Vector3 position = pa.Position;
            if (!NearTheLine(position.X, dx) || !NearTheLine(position.Y, dy))
                return false;
            if (!MayStayOutside(position))
                return false;
            if (m_scene.RideRefusals.IsRefused(UUID, destination.RegionHandle))
                return false;
            if (!AllowedAtTheEdgeOf(destination, position, dx, dy))
                return false;
            if (!TryRecordedPlaceOn(root, pa, position, out Vector3 place))
                return false;

            rider = new StandingRider
            {
                Presence = this,
                Character = pa,
                Group = root,
                Place = place,
                Position = position,
                Velocity = Velocity,
                OwnVelocity = pa.CrossingOwnVelocity,
                FloorVelocity = pa.CrossingFloorVelocity,
                Destination = destination.RegionHandle,
                Late = late,
                Provisional = late ? m_provisional : null,
            };
            return true;
        }

        /// <summary>
        /// The place the ride-along records for the rider (ADR 0050 point 6 item 3): the place the character follows on the deck, as of the step the physics carried it at, so that it is the place on the deck at any
        /// moment the crossing begins. A crossing begins in the step's sync of the ride's body (the physics thread), before that step's sync of the characters, so the character's position as the scene has read it
        /// is a step of the deck behind the deck's: 0.28 m at 20 m/s, the place the region entered then put the rider at. With no point followed (a character that follows none), the place is worked out from the two poses.
        /// </summary>
        private bool TryRecordedPlaceOn(UUID group, JoltCharacter character, Vector3 world, out Vector3 place)
        {
            SceneObjectGroup deck = DeckOf(group);
            JoltPrim body = deck == null ? null : deck.RootPart.PhysActor;
            if (body != null && body.IsPhysical && character.TryGetPlaceOnDeck(body, out place))
                return true;
            return TryPlaceOn(group, world, out place, out SceneObjectGroup _);
        }

        private static bool NearTheLine(float coordinate, int direction)
        {
            if (direction > 0)
                return coordinate >= Constants.OUTSIDE_REGION - RideAlong.Reach;
            if (direction < 0)
                return coordinate < Constants.OUTSIDE_REGION_NEGATIVE_EDGE + RideAlong.Reach;
            return true;
        }

        /// <summary>
        /// Reads, on the scene thread (the heartbeat), what the copy's evaluation needs of this avatar that only a service knows (its account class), for as long as it rides and again every <see cref="RideAlong.FactsRefresh"/>: the ride's
        /// crossing begins on the physics thread, where <see cref="AccessFacts"/> must never call one (ADR 0050 point 6 item 1, the note of 2026-12-11).
        /// </summary>
        internal void WarmAccessFacts()
        {
            if (m_ride == null)
                return;
            long now = RideClock();
            long at = Volatile.Read(ref m_accessFactsAt);
            if (at != Never && m_accessAvatar != null && now - at < (long)RideAlong.FactsRefresh.TotalMilliseconds)
                return;
            m_accessAvatar = m_scene.AccessAvatarWithAccountClass(UUID);
            Volatile.Write(ref m_accessFactsAt, now);
        }

        /// <summary>The facts the evaluation of the copy uses: those <see cref="WarmAccessFacts"/> read, or, before it has, what the region holds without a service call (an account class not known is not a Plus account). Safe on the physics thread.</summary>
        private AccessAvatar AccessFacts()
        {
            AccessAvatar avatar = m_accessAvatar;
            if (avatar == null)
                m_accessAvatar = avatar = m_scene.AccessAvatarFromHeldFacts(UUID, null);
            return avatar;
        }

        private bool AllowedAtTheEdgeOf(SimpleRegionInfo destination, Vector3 position, int dx, int dy)
        {
            AccessAvatar avatar = AccessFacts();
            double size = Constants.RegionSize;
            float x = Utils.Clamp(position.X - dx * Constants.RegionSize, 0f, Constants.OUTSIDE_REGION_POSITIVE_EDGE);
            float y = Utils.Clamp(position.Y - dy * Constants.RegionSize, 0f, Constants.OUTSIDE_REGION_POSITIVE_EDGE);
            Vector3d global = new Vector3d(destination.RegionLocX * size + x, destination.RegionLocY * size + y, position.Z);
            return m_scene.DecideOccupy(avatar, global) == AccessDecision.Allowed;
        }

        /// <summary>
        /// A rider the region entered refused, or that could not be sent, is put back in this region (ADR 0050 point 7): where it stood when it is inside (it keeps its own velocity, as a body does when the deck leaves from under
        /// it); inside the edge, at the point nearest to where it stood, with its own velocity dropped, when it stood outside (a move back is not a motion).
        /// </summary>
        internal void LeaveBehind(StandingRider rider)
        {
            JoltCharacter pa = PhysicsActor;
            if (pa == null)
                return;
            Vector3 at = rider.Position;
            if (!Util.IsValidRegionXY(at))
            {
                // A metre inside the edge, as the emergency position of a crossing that fails is, so that the avatar does not start the same crossing again at once
                at = new Vector3(Utils.Clamp(at.X, 1f, 255f), Utils.Clamp(at.Y, 1f, 255f), Utils.Clamp(at.Z, Constants.REGION_MINIMUM_Z, Constants.REGION_MAXIMUM_Z));
                AbsolutePosition = at;
                pa.ClearCarriedVelocity();
            }
        }

        /// <summary>
        /// The avatar's physics is resumed after its transit failed. Not for a rider whose ride was refused by the region entered: the ride's own end resumes the riders with it, in one command (ADR 0050 point 7).
        /// </summary>
        internal void ResumePhysicsAfterFailedTransit()
        {
            JoltCharacter pa = PhysicsActor;
            if (pa == null)
                return;
            StandingRider along = RideAlongInProgress;
            if (along != null && along.GroupResumes)
                return;
            pa.Resume(false, null);
        }

        /// <summary>Remembers that the region entered refused this avatar at its gate: no ride-along towards it for <see cref="AccessCopy.RefusalMemorySeconds"/>, or until the copy of it has a new version.</summary>
        internal void RememberRefusal(ulong neighbour)
        {
            m_scene.RideRefusals.Remember(UUID, neighbour);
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
                ForgetTimeOutside();
                return true;
            }

            bool allowed = WithinReach(position) && WithinTheTimeBound() && AllowedOutside(position);
            m_rideAlongEnded = !allowed;
            return allowed;
        }

        private static bool WithinReach(Vector3 position)
        {
            float reach = RideAlong.Reach;
            return position.X >= Constants.OUTSIDE_REGION_NEGATIVE_EDGE - reach && position.X < Constants.OUTSIDE_REGION + reach
                && position.Y >= Constants.OUTSIDE_REGION_NEGATIVE_EDGE - reach && position.Y < Constants.OUTSIDE_REGION + reach;
        }

        /// <summary>
        /// The bound in time on a rider's stay outside the line (ADR 0050 point 3, the note of 2026-12-11): at most <see cref="RideAlong.OutsideLimit"/> from the first time it is asked outside, and not past
        /// <see cref="RideAlong.StoppedFor"/> of a ride that has stopped. A ride that crosses is gone from the scene before either; for one that parks or only moves along the line, the rider is let go and meets the gate.
        /// </summary>
        private bool WithinTheTimeBound()
        {
            long now = RideClock();
            long since = Volatile.Read(ref m_outsideSince);
            if (since == Never)
            {
                Volatile.Write(ref m_outsideSince, now);
                since = now;
            }
            if (now - since > (long)RideAlong.OutsideLimit.TotalMilliseconds)
                return false;

            if (!RideHasStopped())
            {
                Volatile.Write(ref m_stoppedSince, Never);
                return true;
            }
            long stopped = Volatile.Read(ref m_stoppedSince);
            if (stopped == Never)
            {
                Volatile.Write(ref m_stoppedSince, now);
                return true;
            }
            return now - stopped < (long)RideAlong.StoppedFor.TotalMilliseconds;
        }

        /// <summary>Whether the ride this avatar rides is at rest, or has no body to carry it (<see cref="RideAlong.StoppedSpeed"/>).</summary>
        private bool RideHasStopped()
        {
            RideState ride = m_ride;
            SceneObjectGroup deck = ride == null ? null : DeckOf(ride.Group);
            JoltPrim body = deck == null ? null : deck.RootPart.PhysActor;
            if (body == null || !body.IsPhysical)
                return true;
            return body.Velocity.Length() < RideAlong.StoppedSpeed;
        }

        private bool AllowedOutside(Vector3 position)
        {
            AccessAvatar avatar = AccessFacts();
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
