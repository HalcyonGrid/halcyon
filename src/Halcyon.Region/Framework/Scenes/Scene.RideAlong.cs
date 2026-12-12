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
            // The presences that are not roots are looked at too: a provisional root stands on the ride with no viewer here yet (ADR 0050 point 12); the record says which can go
            foreach (ScenePresence presence in GetScenePresences())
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
            foreach (ScenePresence presence in GetScenePresences())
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
                if (rider.Late)
                {
                    // A rider whose viewer is late has no avatar transit: once the object is there it goes on as an avatar on foot passes on, or stays (ADR 0050 point 12)
                    if (neighbour == null || AvatarIsInTransit(rider.Presence.UUID))
                    {
                        LetGoOfRider(rider);
                        continue;
                    }
                    Vector3 entering = rider.Position - new Vector3(dx * (float)Constants.RegionSize, dy * (float)Constants.RegionSize, 0f);
                    transits.Add(LateRiderTransit(rider, neighbour, entering));
                    continue;
                }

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

        /// <summary>
        /// A rider whose viewer is late (ADR 0050 point 12) waits for the object's result: when the object is there, it is passed on to the region entered as an avatar on foot is (ADR 0048 point 12), with the ride's fields in its
        /// state; when it is not taken (a region of the previous minor, a refusal, the cap on held avatars), or a provisional root's crossing is not committed, the rider is put back where it stood, resumed, and kept inside. A ride
        /// that is not taken resumes its riders with it (<see cref="StandingRider.GroupResumes"/>).
        /// </summary>
        private async Task LateRiderTransit(StandingRider rider, SimpleRegionInfo neighbour, Vector3 entering)
        {
            bool objectIsThere = false;
            bool gone = false;
            try
            {
                objectIsThere = await rider.ObjectResult.Task.ConfigureAwait(false);
                if (objectIsThere)
                    gone = await rider.Presence.PassOnWithRideAsync(rider, neighbour, entering).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[CROSSING]: {0} could not go on with its ride from {1}: {2}", rider.Presence.UUID, RegionInfo.RegionName, e.Message);
            }
            finally
            {
                if (objectIsThere && !gone)
                    LetGoOfRider(rider);   // the ride is gone and the rider stays, as a held avatar that was not taken stays (ADR 0048 point 12)
                else
                    rider.Presence.EndRideAlong(rider);
            }
        }

        /// <summary>
        /// A rider whose transit could not begin is put back where it was (ADR 0050 point 7) and resumed: the crossing goes on without it. Once: the ride's end does not resume it again (<see cref="SceneObjectGroup.EndTransit"/>
        /// leaves a rider that was let go be). A rider that is in a transit of its own (a teleport that began after it was recorded) is that transit's: the character is not resumed nor put back, and that transit's end does
        /// it (review of A5, L5).
        /// </summary>
        private void LetGoOfRider(StandingRider rider)
        {
            if (!rider.TryLetGo())
                return;
            if (!AvatarIsInTransit(rider.Presence.UUID))
            {
                rider.Presence.LeaveBehind(rider);
                rider.Character?.Resume(false, null);
            }
            rider.Presence.EndRideAlong(rider);
        }

        /// <summary>The ride's crossing has been decided by the region entered: each rider waiting for it is told, so that it sends its message or gives up.</summary>
        internal void DeliverObjectResultToRiders(SceneObjectGroup grp, bool success)
        {
            foreach (StandingRider rider in grp.RidersAlong)
            {
                if (rider.IsLetGo)
                    continue;   // it has no transit of the ride's to tell: it was let go
                if (!success)
                    rider.GroupResumes = true;   // the ride's own end resumes it with the ride, in one command
                if (rider.Late)
                    rider.ObjectResult.TrySetResult(success);
                else
                    m_transitController?.HandleObjectSendResult(rider.Presence.UUID, success);
            }
        }
    }
}
