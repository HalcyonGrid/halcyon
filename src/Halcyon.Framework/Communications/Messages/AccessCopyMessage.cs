using System;
using System.Collections.Generic;
using ProtoBuf;

namespace Halcyon.Framework.Communications.Messages
{
    /// <summary>
    /// The body of <c>PUT /region2/access</c> and of the answer to <c>GET /region2/access/&lt;holder&gt;/&lt;started&gt;/&lt;sequence&gt;</c> (ADR 0050 point 4, handoff brief 63d-c stage C3): one region's snapshot of the access data of the
    /// strip of land that faces a neighbour, as that neighbour keeps it in memory to answer "may this avatar stand there". Never stored and never logged (the lists name people). A push is always the whole snapshot,
    /// never a difference. Fields are added at new numbers and never renumbered; every field is optional on the wire, and a reader that does not know one skips it.
    /// <para>
    /// Safe by default: a field a reader finds absent is its zero, and for every flag the zero is the refusing side (<see cref="AccessRegionRulesMessage.StrictAccessControlOff"/> is the one that
    /// reads "off"), so a message with a field missing is never more permissive than the sender meant.
    /// </para>
    /// </summary>
    [ProtoContract]
    public class AccessCopyMessage
    {
        /// <summary>The region this is a snapshot of: the one that sends it.</summary>
        [ProtoMember(1)]
        public ulong RegionHandle;

        /// <summary>The moment the sender started, in UTC ticks: a snapshot of a later start replaces one of an earlier.</summary>
        [ProtoMember(2)]
        public long StartedUtcTicks;

        /// <summary>A number that only rises within one start of the sender.</summary>
        [ProtoMember(3)]
        public long Sequence;

        /// <summary>The direction from the sender to the neighbour it is for, -1, 0 or 1 on each axis, not both 0.</summary>
        [ProtoMember(4, DataFormat = DataFormat.ZigZag)]
        public int FacingX;

        [ProtoMember(5, DataFormat = DataFormat.ZigZag)]
        public int FacingY;

        /// <summary>The first land cell of the band (0 to 63 on each axis) and its size in cells.</summary>
        [ProtoMember(6)]
        public int BandX;

        [ProtoMember(7)]
        public int BandY;

        [ProtoMember(8)]
        public int BandWidth;

        [ProtoMember(9)]
        public int BandHeight;

        [ProtoMember(10)]
        public AccessRegionRulesMessage Region;

        /// <summary>The parcels that own a cell of the band, and no others.</summary>
        [ProtoMember(11)]
        public List<AccessParcelMessage> Parcels;

        /// <summary>The index in <see cref="Parcels"/> of the parcel that owns each band cell, row by row from the band's first cell (X fastest), or -1 for a cell with no parcel.</summary>
        [ProtoMember(12, DataFormat = DataFormat.ZigZag, IsPacked = true)]
        public int[] CellParcel;

        /// <summary>The highest ground in each band cell, in the same order.</summary>
        [ProtoMember(13, IsPacked = true)]
        public float[] CellGround;

        static AccessCopyMessage()
        {
            ProtoBuf.Serializer.PrepareSerializer<AccessCopyMessage>();
        }
    }

    /// <summary>
    /// The rules of the region as a whole that decide entry (<see cref="AccessCopyMessage.Region"/>). Each list of ids is the ids one after the other, 16 bytes each, as a UUID's bytes in order: a list of a thousand
    /// is 16 KB, where a message of ids as <c>Guid</c>s is 20 bytes each.
    /// </summary>
    [ProtoContract]
    public class AccessRegionRulesMessage
    {
        /// <summary>The region's <c>StrictAccessControl</c> is off: every region check passes. Absent (the zero) is the strict side.</summary>
        [ProtoMember(1)]
        public bool StrictAccessControlOff;

        /// <summary>The permission module's bypass is on.</summary>
        [ProtoMember(2)]
        public bool BypassPermissions;

        /// <summary>The region's product access (<c>ProductAccessUse</c>): 0 anyone, 1 Plus accounts only.</summary>
        [ProtoMember(3)]
        public int ProductAccess;

        /// <summary>The estate is open to the public. Absent is private.</summary>
        [ProtoMember(4)]
        public bool PublicAccess;

        [ProtoMember(5)]
        public Guid EstateOwner;

        [ProtoMember(6)]
        public Guid MasterAvatar;

        [ProtoMember(7)]
        public Guid EstateOwnerPartner;

        [ProtoMember(8)]
        public byte[] EstateManagers;

        [ProtoMember(9)]
        public byte[] EstateAccess;

        [ProtoMember(10)]
        public byte[] EstateGroups;

        [ProtoMember(11)]
        public byte[] EstateBans;

        [ProtoMember(12)]
        public byte[] Blacklist;
    }

    /// <summary>One parcel that owns a cell of the band (<see cref="AccessCopyMessage.Parcels"/>): what the owner's two checks read of it.</summary>
    [ProtoContract]
    public class AccessParcelMessage
    {
        [ProtoMember(1)]
        public Guid Owner;

        [ProtoMember(2)]
        public Guid Group;

        [ProtoMember(3)]
        public bool IsGroupOwned;

        [ProtoMember(4)]
        public bool UseAccessList;

        [ProtoMember(5)]
        public bool UseAccessGroup;

        /// <summary>The agents of the pass list's entries that had not run out, 16 bytes each, and, in the same order, the moment each stops counting in UTC ticks (0: for good).</summary>
        [ProtoMember(6)]
        public byte[] AccessAgents;

        [ProtoMember(7, IsPacked = true)]
        public long[] AccessExpires;

        /// <summary>The same for the ban list.</summary>
        [ProtoMember(8)]
        public byte[] BanAgents;

        [ProtoMember(9, IsPacked = true)]
        public long[] BanExpires;
    }
}
