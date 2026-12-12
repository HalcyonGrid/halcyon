using System;
using System.Collections.Generic;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The access rules as data (ADR 0050 points 3 and 4, handoff brief 63d-c stage C2): the snapshot of this region's entry rules and edge parcels that a neighbour holds, the avatar's own facts, and the one question
    /// "may avatar X occupy global position P". Nothing here is sent anywhere yet.
    /// </summary>
    public partial class Scene
    {
        private readonly AccessCopies m_accessCopies = new AccessCopies();
        private readonly long m_accessStartedUtcTicks = DateTime.UtcNow.Ticks;
        private AccessCopyService m_accessCopyService;

        /// <summary>The copies of the neighbours' access data this region holds (ADR 0050 point 4). In memory only.</summary>
        public AccessCopies AccessCopies
        {
            get { return m_accessCopies; }
        }

        /// <summary>The moment this region started, in UTC ticks: the first half of the version of every snapshot it sends (a snapshot of a later start replaces any of an earlier one).</summary>
        public long AccessStartedUtcTicks
        {
            get { return m_accessStartedUtcTicks; }
        }

        /// <summary>How the copy of this region's access data reaches its neighbours, and theirs reaches this region (ADR 0050 point 4, handoff brief 63d-c stage C3).</summary>
        public AccessCopyService AccessCopyService
        {
            get
            {
                if (m_accessCopyService == null)
                    Interlocked.CompareExchange(ref m_accessCopyService, new AccessCopyService(this), null);
                return m_accessCopyService;
            }
        }

        /// <summary>
        /// Something an access snapshot holds may have changed (a parcel's lists or flags, its owner or group, the land, the ground of the band, an estate list, the blacklist, the entry flags). Costs a flag:
        /// the next step of <see cref="AccessCopyService"/> builds the snapshots again and sends those that differ. Safe under any lock.
        /// </summary>
        public void AccessDataChanged()
        {
            m_accessCopyService?.Changed();
        }

        /// <summary>
        /// The snapshot of this region for the neighbour in the direction (<paramref name="facingX"/>, <paramref name="facingY"/>) from it (each -1, 0 or 1, not both 0): the region's entry rules, the band of land cells that faces that
        /// neighbour, <paramref name="reach"/> metres deep (in whole cells), each cell's parcel and highest ground, and each parcel that owns a cell of the band with its owner, group, two flags and the entries of its
        /// lists that have not expired. A parcel that touches no band cell is not in it. <paramref name="startedUtcTicks"/> is the moment this region started (0: when this scene was made); <paramref name="nowUtc"/> the moment entries are counted at (default: now).
        /// </summary>
        public AccessSnapshot BuildAccessSnapshot(int facingX, int facingY, long sequence = 1, float reach = RideAlong.Reach, long startedUtcTicks = 0, DateTime nowUtc = default)
        {
            AccessSnapshot.BandFor(facingX, facingY, RideAlong.BandDepth(reach), out int bandX, out int bandY, out int width, out int height);
            DateTime now = nowUtc == default ? DateTime.UtcNow : nowUtc;

            List<AccessParcel> parcels = new List<AccessParcel>();
            Dictionary<int, short> parcelIndex = new Dictionary<int, short>();
            short[] cellParcel = new short[width * height];
            float[] cellGround = new float[width * height];

            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int cellX = bandX + x, cellY = bandY + y, at = y * width + x;
                    cellGround[at] = HighestGroundOfCell(cellX, cellY);

                    // the middle of the cell: a parcel's bitmap is by whole cells, so any point in it names the parcel
                    ILandObject land = LandChannel.GetLandObject(cellX * RideAlong.CellSize + RideAlong.CellSize / 2f, cellY * RideAlong.CellSize + RideAlong.CellSize / 2f);
                    if (land == null)
                    {
                        cellParcel[at] = -1;
                        continue;
                    }

                    LandData data = land.landData;
                    if (!parcelIndex.TryGetValue(data.LocalID, out short index))
                    {
                        index = (short)parcels.Count;
                        parcelIndex[data.LocalID] = index;
                        parcels.Add(CopyOfParcel(data, now));
                    }
                    cellParcel[at] = index;
                }
            }

            return new AccessSnapshot
            {
                RegionHandle = RegionInfo.RegionHandle,
                StartedUtcTicks = startedUtcTicks != 0 ? startedUtcTicks : m_accessStartedUtcTicks,
                Sequence = sequence,
                FacingX = facingX,
                FacingY = facingY,
                BandX = bandX,
                BandY = bandY,
                BandWidth = width,
                BandHeight = height,
                Region = CopyOfRegionRules(),
                Parcels = parcels.ToArray(),
                CellParcel = cellParcel,
                CellGround = cellGround,
            };
        }

        /// <summary>The highest vertex of the heightmap that a position in the land cell is interpolated from: the cell's own vertices and the one past its far edge (the last row and column of the map for the last cell).</summary>
        private float HighestGroundOfCell(int cellX, int cellY)
        {
            int last = (int)Constants.RegionSize - 1;
            int x0 = cellX * (int)RideAlong.CellSize, y0 = cellY * (int)RideAlong.CellSize;
            int x1 = Math.Min(x0 + (int)RideAlong.CellSize, last), y1 = Math.Min(y0 + (int)RideAlong.CellSize, last);
            float highest = float.NegativeInfinity;
            for (int vx = x0; vx <= x1; vx++)
            {
                for (int vy = y0; vy <= y1; vy++)
                    highest = Math.Max(highest, Heightmap.GetRawHeightAt(vx, vy));
            }
            return highest;
        }

        private static AccessParcel CopyOfParcel(LandData data, DateTime nowUtc)
        {
            return new AccessParcel
            {
                Owner = data.OwnerID,
                Group = data.GroupID,
                IsGroupOwned = data.IsGroupOwned,
                UseAccessList = (data.Flags & (uint)ParcelFlags.UseAccessList) != 0,
                UseAccessGroup = (data.Flags & (uint)ParcelFlags.UseAccessGroup) != 0,
                Access = CopyOfEntries(data, AccessList.Access, nowUtc),
                Bans = CopyOfEntries(data, AccessList.Ban, nowUtc),
            };
        }

        /// <summary>The entries of the list that have not expired, by agent and the moment they stop counting. An entry that has run out is absent, as <see cref="LandData.IsOnAccessList(UUID, AccessList)"/> reads it.</summary>
        private static AccessCopyEntry[] CopyOfEntries(LandData data, AccessList list, DateTime nowUtc)
        {
            List<ParcelAccessEntry> live = data.LiveAccessEntries(list, nowUtc);
            AccessCopyEntry[] entries = new AccessCopyEntry[live.Count];
            for (int i = 0; i < entries.Length; i++)
                entries[i] = new AccessCopyEntry(live[i].AgentID, LandData.AccessExpiryUtc(live[i]).Ticks);
            return entries;
        }

        private AccessRegionRules CopyOfRegionRules()
        {
            EstateSettings estate = RegionInfo.EstateSettings;
            EstateBan[] bans = estate.EstateBans;
            UUID[] banned = new UUID[bans.Length];
            for (int i = 0; i < bans.Length; i++)
                banned[i] = bans[i].BannedUserID;

            UUID[] blacklist;
            lock (_blacklistLock)
                blacklist = _BlacklistedUsers.ToArray();

            return new AccessRegionRules
            {
                StrictAccessControl = m_strictAccessControl,
                BypassPermissions = Permissions.BypassPermissions(),
                ProductAccess = RegionInfo.ProductAccess,
                PublicAccess = estate.PublicAccess,
                EstateOwner = estate.EstateOwner,
                MasterAvatar = RegionInfo.MasterAvatarAssignedUUID,
                EstateOwnerPartner = PartnerOfTheEstateOwner(),
                EstateManagers = estate.EstateManagers,
                EstateAccess = estate.EstateAccess,
                EstateGroups = estate.EstateGroups,
                EstateBans = banned,
                Blacklist = blacklist,
            };
        }

        /// <summary>The partner of the estate owner (of the master avatar when the estate has no owner), as <see cref="IsEstateOwnerPartner"/> reads it; nobody when the profile is not known.</summary>
        private UUID PartnerOfTheEstateOwner()
        {
            UUID owner = RegionInfo.EstateSettings.EstateOwner;
            if (owner == UUID.Zero)
                owner = RegionInfo.MasterAvatarAssignedUUID;
            try
            {
                UserProfileData profile = CommsManager.UserService.GetUserProfile(owner);
                return profile == null ? UUID.Zero : profile.Partner;
            }
            catch (UserProfileException)
            {
                return UUID.Zero;
            }
        }

        /// <summary>
        /// What the evaluation needs to know of an avatar that no snapshot has (ADR 0050 point 4): whether it is a bot and whose, and, when the answer needs it, whether its account is a Plus one and which groups it is in,
        /// read from this region's own user service and groups service.
        /// </summary>
        public AccessAvatar AccessAvatarFor(UUID avatarId)
        {
            ScenePresence presence = GetScenePresence(avatarId);
            bool isBot = presence != null && presence.IsBot;
            UUID botOwner = isBot ? presence.OwnerID : UUID.Zero;
            return new AccessAvatar(avatarId, isBot, botOwner,
                () =>
                {
                    UserProfileData profile = CommsManager.UserService.GetUserProfile(avatarId);
                    return profile != null && profile.CustomType != null && RegionInfo.IsPlusUser(profile.CustomType);
                },
                (agent, group) => FastConfirmGroupMember(agent, group));
        }

        /// <summary>
        /// The facts of an avatar a ride-along asks about on the physics thread, which must never wait on a service (ADR 0050 point 6 item 1, the note of 2026-12-11): the account class as <paramref name="isPlusAccount"/> says it
        /// (null: not known, and then "not a Plus account", the refusing answer), and group membership from what the region already holds (the avatar's client, or the cache of its groups) without a call to the groups service: a membership that
        /// is not held is "not a member". A fact that is not known never lets anyone in.
        /// </summary>
        public AccessAvatar AccessAvatarFromHeldFacts(UUID avatarId, bool? isPlusAccount)
        {
            ScenePresence presence = GetScenePresence(avatarId);
            bool isBot = presence != null && presence.IsBot;
            UUID botOwner = isBot ? presence.OwnerID : UUID.Zero;
            return new AccessAvatar(avatarId, isBot, botOwner, () => isPlusAccount == true, (agent, group) => IsHeldGroupMember(agent, group));
        }

        /// <summary><see cref="AccessAvatarFromHeldFacts"/> with the account class read now, from the user service: for the scene thread, which may wait on it.</summary>
        public AccessAvatar AccessAvatarWithAccountClass(UUID avatarId)
        {
            bool? plus = null;
            try
            {
                UserProfileData profile = CommsManager.UserService.GetUserProfile(avatarId);
                plus = profile != null && profile.CustomType != null && RegionInfo.IsPlusUser(profile.CustomType);
            }
            catch (UserProfileException)
            {
                // not known: the refusing answer
            }
            return AccessAvatarFromHeldFacts(avatarId, plus);
        }

        /// <summary>Whether the agent is in the group by what this region holds already: its client's list, or the cache of the groups service's answer. Never calls the groups service, and never waits for a lock another thread holds across such a call.</summary>
        private bool IsHeldGroupMember(UUID agentId, UUID groupId)
        {
            ScenePresence presence = GetScenePresence(agentId);
            IClientAPI client = presence == null ? null : presence.ControllingClient;
            if (client != null)
                return client.IsGroupMember(groupId);

            if (!Monitor.TryEnter(_UserGroups))
                return false;
            try
            {
                return _UserGroups.TryGetValue(agentId, out UserMembershipInfo membership) && membership.Memberships != null && membership.Memberships.Contains(groupId);
            }
            finally
            {
                Monitor.Exit(_UserGroups);
            }
        }

        /// <summary>May the avatar occupy the global position? See <see cref="DecideOccupy"/>.</summary>
        public bool MayOccupy(UUID avatarId, Vector3d globalPosition, bool entering = false)
        {
            return DecideOccupy(avatarId, globalPosition, entering) == AccessDecision.Allowed;
        }

        /// <summary>
        /// The one question every access decision of a ride-along asks (ADR 0050 point 3): may avatar X occupy global position P? In this region, today's checks: the parcel's rules and the ban height at P (and, for an avatar
        /// that <paramref name="entering"/>, the region's rules). In a neighbour this region holds a current copy of, the same rules evaluated on the copy; the answer is advisory, the region entered stays the gate.
        /// Anything else is refused: no region there, no copy, a copy of another side, a position deeper into the neighbour than the copy's band.
        /// </summary>
        public AccessDecision DecideOccupy(UUID avatarId, Vector3d globalPosition, bool entering = false)
        {
            return DecideOccupy(avatarId, null, globalPosition, entering);
        }

        /// <summary>
        /// <see cref="DecideOccupy(UUID, Vector3d, bool)"/> for an asker that keeps the avatar's facts (a rider's presence, which asks on every move: <see cref="AccessAvatarFor"/> makes closures each time it is called).
        /// </summary>
        public AccessDecision DecideOccupy(AccessAvatar avatar, Vector3d globalPosition, bool entering = false)
        {
            return DecideOccupy(avatar.Id, avatar, globalPosition, entering);
        }

        private AccessDecision DecideOccupy(UUID avatarId, AccessAvatar known, Vector3d globalPosition, bool entering)
        {
            double size = Constants.RegionSize;
            if (!IsUsableCoordinate(globalPosition.X) || !IsUsableCoordinate(globalPosition.Y) || double.IsNaN(globalPosition.Z) || double.IsInfinity(globalPosition.Z))
                return AccessDecision.NoRegion;

            long regionX = (long)Math.Floor(globalPosition.X / size), regionY = (long)Math.Floor(globalPosition.Y / size);
            long dx = regionX - RegionInfo.RegionLocX, dy = regionY - RegionInfo.RegionLocY;
            float localX = (float)(globalPosition.X - regionX * size), localY = (float)(globalPosition.Y - regionY * size), z = (float)globalPosition.Z;

            if (dx == 0 && dy == 0)
                return DecideOccupyHere(avatarId, localX, localY, z, entering);

            if (dx < -1 || dx > 1 || dy < -1 || dy > 1 || regionX < 0 || regionY < 0)
                return AccessDecision.NoRegion;

            ulong handle = Util.RegionHandleFromLocation((uint)regionX, (uint)regionY);
            if (!m_accessCopies.TryGet(handle, out AccessSnapshot copy) || copy.RegionHandle != handle || copy.FacingX != -dx || copy.FacingY != -dy)
                return AccessDecision.NoCopy;

            return AccessRules.Evaluate(copy, known ?? AccessAvatarFor(avatarId), localX, localY, z, DateTime.UtcNow);
        }

        private static bool IsUsableCoordinate(double value)
        {
            return !double.IsNaN(value) && Math.Abs(value) < 1e12;
        }

        /// <summary>
        /// A position in this region: <see cref="TestBelowHeightLimit"/> over the parcel there, which is what <see cref="AuthorizeUserInParcel"/> asks (without its log line: this is asked of every move of a rider), and no
        /// parcel is allowed, as there. An avatar that is entering is asked the region's rules first.
        /// </summary>
        private AccessDecision DecideOccupyHere(UUID avatarId, float localX, float localY, float z, bool entering)
        {
            if (entering && !AuthorizeUserInRegion(avatarId, null, null, null, out string _))
                return AccessDecision.RegionRefused;

            ILandObject land = LandChannel.GetLandObject(localX, localY);
            if (land == null)
                return AccessDecision.Allowed;

            if (TestBelowHeightLimit(avatarId, new Vector3(localX, localY, z), land, out float _, out ParcelPropertiesStatus reason))
                return reason == ParcelPropertiesStatus.CollisionBanned ? AccessDecision.ParcelBanned : AccessDecision.ParcelNotOnList;

            return AccessDecision.Allowed;
        }
    }
}
