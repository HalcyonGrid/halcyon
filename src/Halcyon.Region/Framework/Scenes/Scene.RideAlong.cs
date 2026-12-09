using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Halcyon.Region.Framework.AvatarTransit;
using Halcyon.Framework;
using Halcyon.Physics;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>The departure side of a standing rider (ADR 0050 points 6, 7 and 8, handoff brief 63d-c stage C5).</summary>
    public partial class Scene
    {
        private RideAlongRefusals m_rideRefusals;

        /// <summary>What this region remembers of the riders a neighbour refused at its gate.</summary>
        public RideAlongRefusals RideRefusals
        {
            get { return m_rideRefusals ?? System.Threading.Interlocked.CompareExchange(ref m_rideRefusals, new RideAlongRefusals(m_accessCopies), null) ?? m_rideRefusals; }
        }

        /// <summary>
        /// The standing riders that go with the ride into the neighbour (ADR 0050 point 6 item 2): each avatar that rides the link set, is within the reach of the line, is allowed where it is and, by the copy of the region
        /// entered, at the edge cell it would come in at, and can leave now. Nothing is changed by asking: the records are made before anything is suspended (<see cref="SceneObjectGroup.StartTransit(IReadOnlyList{StandingRider})"/>).
        /// </summary>
        public List<StandingRider> CollectStandingRiders(SceneObjectGroup grp, SimpleRegionInfo destination)
        {
            List<StandingRider> riders = new List<StandingRider>();
            if (grp == null || destination == null || grp.IsAttachment || grp.IsDeleted || grp.RootPart == null)
                return riders;
            JoltPrim body = grp.RootPart.PhysActor;
            if (body == null || !body.IsPhysical)
                return riders;

            int dx = (int)destination.RegionLocX - (int)RegionInfo.RegionLocX;
            int dy = (int)destination.RegionLocY - (int)RegionInfo.RegionLocY;
            foreach (ScenePresence presence in GetAvatars())
            {
                if (presence.TryRecordRide(grp, destination, dx, dy, out StandingRider rider))
                    riders.Add(rider);
            }
            return riders;
        }

        /// <summary>
        /// The characters of the avatars that stand on this ride now, whether or not they would cross with it: what a ride put back inside the region takes with it (ADR 0050 point 7). The riders of a crossing that has begun
        /// are the ones recorded.
        /// </summary>
        internal List<JoltCharacter> RidersToMoveWith(SceneObjectGroup grp)
        {
            List<JoltCharacter> characters = new List<JoltCharacter>();
            IReadOnlyList<StandingRider> recorded = grp.RidersAlong;
            if (recorded.Count > 0)
            {
                foreach (StandingRider rider in recorded)
                    if (rider.Character != null)
                        characters.Add(rider.Character);
                return characters;
            }

            UUID root = grp.RootPart.UUID;
            foreach (ScenePresence presence in GetAvatars())
            {
                JoltCharacter character = presence.PhysicsActor;
                if (character != null && !presence.IsBot && (presence.RidingGroupId == root || character.RideRootUuid == root))
                    characters.Add(character);
            }
            return characters;
        }

        /// <summary>
        /// Begins the avatar transit of each standing rider that goes along with the ride (ADR 0050 point 6 item 4): a transit of its own that waits for the object's result, as a sitter's does, and then sends the avatar,
        /// an ordinary avatar crossing with the ride's fields. The returned task ends when every one of them has. An avatar that has meanwhile started a transit of its own (the first wins) is let go: put back as a rider that was
        /// left behind, and resumed.
        /// </summary>
        internal Task BeginCrossStandingRiders(SceneObjectGroup grp, ulong newRegionHandle)
        {
            IReadOnlyList<StandingRider> riders = grp.RidersAlong;
            if (riders.Count == 0)
                return Task.CompletedTask;

            SimpleRegionInfo neighbour = _surroundingRegions.GetKnownNeighborByHandle(newRegionHandle);
            int dx = neighbour == null ? 0 : (int)neighbour.RegionLocX - (int)RegionInfo.RegionLocX;
            int dy = neighbour == null ? 0 : (int)neighbour.RegionLocY - (int)RegionInfo.RegionLocY;
            List<Task> transits = new List<Task>(riders.Count);
            foreach (StandingRider rider in riders)
            {
                if (neighbour == null || m_transitController == null || AvatarIsInTransit(rider.Presence.UUID))
                {
                    LetGoOfRider(rider);
                    continue;
                }

                TransitArguments args = new TransitArguments
                {
                    DestinationRegion = neighbour,
                    LocationInDestination = rider.Position - new Vector3(dx * (float)Constants.RegionSize, dy * (float)Constants.RegionSize, 0f),
                    RideOnGroup = grp,
                    RideOnPart = null,
                    RideAlongGroup = grp,
                    RideAlongSuspendedAt = rider.SuspendedAt,
                    TeleportFlags = 0,
                    Type = TransitType.OutboundCrossing,
                    UserId = rider.Presence.UUID,
                };
                transits.Add(RideAlongTransit(rider, args));
            }
            return transits.Count == 0 ? Task.CompletedTask : Task.WhenAll(transits);
        }

        private async Task RideAlongTransit(StandingRider rider, TransitArguments args)
        {
            try
            {
                await m_transitController.TryBeginTransit(args);
            }
            finally
            {
                rider.Presence.EndRideAlong(rider);   // its part of the ride's crossing is over, however it ended
            }
        }

        /// <summary>A rider whose transit could not begin is put back where it was (ADR 0050 point 7) and resumed: the crossing goes on without it.</summary>
        private void LetGoOfRider(StandingRider rider)
        {
            rider.Presence.LeaveBehind(rider);
            rider.Character?.Resume(false, null);
            rider.Presence.EndRideAlong(rider);
        }

        /// <summary>The ride's crossing has been decided by the region entered: each rider waiting for it is told, so that it sends its message or gives up.</summary>
        internal void DeliverObjectResultToRiders(SceneObjectGroup grp, bool success)
        {
            foreach (StandingRider rider in grp.RidersAlong)
            {
                if (!success)
                    rider.GroupResumes = true;   // the ride's own end resumes it with the ride, in one command
                m_transitController?.HandleObjectSendResult(rider.Presence.UUID, success);
            }
        }
    }
}
