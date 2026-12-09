using System;
using System.Collections.Generic;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// One entry of a parcel's pass list or ban list as the copy holds it (ADR 0050 point 4): the agent and the moment the entry stops counting, in UTC ticks, 0 for an entry that does not. Entries are found by the
    /// agent only: the list an entry is on is the array it is in, and its time is read as <see cref="LandData.IsExpired"/> reads it.
    /// </summary>
    public readonly struct AccessCopyEntry
    {
        public AccessCopyEntry(UUID agent, long expiresTicks)
        {
            Agent = agent;
            ExpiresTicks = expiresTicks;
        }

        public UUID Agent { get; }

        /// <summary>The UTC moment the entry stops counting, in ticks, or 0 for an entry with no time.</summary>
        public long ExpiresTicks { get; }

        /// <summary>Whether the entry counts at <paramref name="nowUtc"/>: no time, or a time that has not been reached. The same rule as <see cref="LandData.IsExpired"/>.</summary>
        public bool Counts(DateTime nowUtc)
        {
            return ExpiresTicks == 0 || ExpiresTicks > nowUtc.Ticks;
        }
    }

    /// <summary>One parcel that owns a cell of the band: what <c>isBannedFromLand</c> and <c>isRestrictedFromLand</c> read of it, and nothing else.</summary>
    public sealed class AccessParcel
    {
        public UUID Owner { get; init; }

        public UUID Group { get; init; }

        public bool IsGroupOwned { get; init; }

        /// <summary>The flag <c>UseAccessList</c>. The flags <c>UseBanList</c>, <c>UsePassList</c>, <c>DenyAnonymous</c> and <c>DenyAgeUnverified</c> are never read by the owner's checks and are not copied.</summary>
        public bool UseAccessList { get; init; }

        public bool UseAccessGroup { get; init; }

        /// <summary>The pass list's entries that had not expired when the snapshot was made.</summary>
        public AccessCopyEntry[] Access { get; init; } = Array.Empty<AccessCopyEntry>();

        /// <summary>The ban list's entries that had not expired when the snapshot was made.</summary>
        public AccessCopyEntry[] Bans { get; init; } = Array.Empty<AccessCopyEntry>();

        /// <summary>Whether the agent has an entry on the list that counts at <paramref name="nowUtc"/>.</summary>
        public static bool IsOnList(AccessCopyEntry[] entries, UUID agent, DateTime nowUtc)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                if (entries[i].Agent == agent && entries[i].Counts(nowUtc))
                    return true;
            }
            return false;
        }
    }

    /// <summary>The rows of the ADR's table of inputs that are marked "Copied" for the region as a whole (ADR 0050 point 4).</summary>
    public sealed class AccessRegionRules
    {
        /// <summary><c>[Startup] StrictAccessControl</c>. Off: every region check passes.</summary>
        public bool StrictAccessControl { get; init; } = true;

        /// <summary>The permission module's bypass. On, every parcel check passes and (the module then calls every account a god) so does the region's.</summary>
        public bool BypassPermissions { get; init; }

        public ProductAccessUse ProductAccess { get; init; }

        public bool PublicAccess { get; init; } = true;

        public UUID EstateOwner { get; init; }

        public UUID MasterAvatar { get; init; }

        /// <summary>The estate owner's partner (the master avatar's when the estate has no owner), read from the owner's profile when the snapshot is made; zero when the profile is not known.</summary>
        public UUID EstateOwnerPartner { get; init; }

        public UUID[] EstateManagers { get; init; } = Array.Empty<UUID>();

        public UUID[] EstateAccess { get; init; } = Array.Empty<UUID>();

        public UUID[] EstateGroups { get; init; } = Array.Empty<UUID>();

        public UUID[] EstateBans { get; init; } = Array.Empty<UUID>();

        public UUID[] Blacklist { get; init; } = Array.Empty<UUID>();

        /// <summary>Whether another set of rules reads the same on every field.</summary>
        internal bool SameAs(AccessRegionRules other)
        {
            return other != null && StrictAccessControl == other.StrictAccessControl && BypassPermissions == other.BypassPermissions && ProductAccess == other.ProductAccess
                && PublicAccess == other.PublicAccess && EstateOwner == other.EstateOwner && MasterAvatar == other.MasterAvatar && EstateOwnerPartner == other.EstateOwnerPartner
                && SameIds(EstateManagers, other.EstateManagers) && SameIds(EstateAccess, other.EstateAccess) && SameIds(EstateGroups, other.EstateGroups)
                && SameIds(EstateBans, other.EstateBans) && SameIds(Blacklist, other.Blacklist);
        }

        private static bool SameIds(UUID[] a, UUID[] b)
        {
            if (a.Length != b.Length)
                return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                    return false;
            }
            return true;
        }

        internal static bool Contains(UUID[] list, UUID agent)
        {
            for (int i = 0; i < list.Length; i++)
            {
                if (list[i] == agent)
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// The copy of a neighbour's access data (ADR 0050 point 4): what a region holds of the land it shares an edge or a corner with, to answer "may this avatar stand here" without asking. It is the band of land cells
    /// that faces one neighbour, as deep as the reach: each cell's parcel and highest ground, the parcels that own those cells, and the region's rules. Immutable once made; never stored, never logged.
    /// </summary>
    public sealed partial class AccessSnapshot
    {
        /// <summary>The region this is a snapshot of: the one that made it.</summary>
        public ulong RegionHandle { get; init; }

        /// <summary>The moment the region started, in UTC ticks: a snapshot of a later start replaces one of an earlier (stage C3).</summary>
        public long StartedUtcTicks { get; init; }

        /// <summary>A number that only rises within one start of the region (stage C3).</summary>
        public long Sequence { get; init; }

        /// <summary>The direction from the region that made this to the neighbour it is for, -1, 0 or 1 on each axis, not both 0: the band faces that way.</summary>
        public int FacingX { get; init; }

        public int FacingY { get; init; }

        /// <summary>The first land cell of the band (0 to 63 on each axis) and its size in cells.</summary>
        public int BandX { get; init; }

        public int BandY { get; init; }

        public int BandWidth { get; init; }

        public int BandHeight { get; init; }

        public AccessRegionRules Region { get; init; } = new AccessRegionRules();

        public AccessParcel[] Parcels { get; init; } = Array.Empty<AccessParcel>();

        /// <summary>The index in <see cref="Parcels"/> of the parcel that owns each band cell, row by row from the band's first cell (X fastest), or -1 for a cell with no parcel.</summary>
        public short[] CellParcel { get; init; } = Array.Empty<short>();

        /// <summary>The highest ground in each band cell, in the same order: the highest of the heightmap's vertices from the cell's own to the one past its far edge, so that no position in the cell is higher.</summary>
        public float[] CellGround { get; init; } = Array.Empty<float>();

        /// <summary>The parcel and ground of a land cell (0 to 63 on each axis of the region that made this), or false when the cell is not in the band or has no parcel.</summary>
        public bool TryGetCell(int cellX, int cellY, out AccessParcel parcel, out float ground)
        {
            parcel = null;
            ground = 0f;
            int x = cellX - BandX, y = cellY - BandY;
            if (x < 0 || y < 0 || x >= BandWidth || y >= BandHeight)
                return false;

            int index = y * BandWidth + x;
            if (index >= CellParcel.Length || index >= CellGround.Length)
                return false;
            int which = CellParcel[index];
            if (which < 0 || which >= Parcels.Length)
                return false;

            parcel = Parcels[which];
            ground = CellGround[index];
            return true;
        }

        /// <summary>The first cell and the size of the band that faces a neighbour in a direction, at a depth in cells (ADR 0050 point 4: a strip for a side neighbour, a block for a diagonal one).</summary>
        public static void BandFor(int facingX, int facingY, int depth, out int bandX, out int bandY, out int width, out int height)
        {
            if (facingX < -1 || facingX > 1 || facingY < -1 || facingY > 1 || (facingX == 0 && facingY == 0))
                throw new ArgumentOutOfRangeException(nameof(facingX), "a neighbour is one of the eight regions round this one");

            depth = Math.Min(Math.Max(depth, 1), RideAlong.CellsPerSide);
            Axis(facingX, depth, out bandX, out width);
            Axis(facingY, depth, out bandY, out height);
        }

        private static void Axis(int facing, int depth, out int first, out int size)
        {
            if (facing == 0)
            {
                first = 0;
                size = RideAlong.CellsPerSide;
            }
            else if (facing < 0)
            {
                first = 0;
                size = depth;
            }
            else
            {
                first = RideAlong.CellsPerSide - depth;
                size = depth;
            }
        }
    }
}
