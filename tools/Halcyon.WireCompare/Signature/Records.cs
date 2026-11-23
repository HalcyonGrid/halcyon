using System.Collections.Generic;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>
    /// The closed schema of a signature (ADR 0041, "Security and privacy" point 2). Everything a signature can hold is a member of these types, and none of
    /// them has a place for a string that came out of a packet: names are LibreMetaverse's own message and field names, aliases are made here, and the one
    /// piece of text kept (a marker) is checked against its pattern first. <see cref="SignatureWriter"/> checks every string against the pattern of its slot as
    /// well, so a mistake in the reducer fails loudly instead of writing a secret.
    /// </summary>
    internal sealed class SignatureHeader
    {
        public const int CurrentSchema = 4;

        public int Schema { get; set; } = CurrentSchema;

        public string Scenario { get; set; }

        public string Grid { get; set; }

        public int Run { get; set; }

        public string Tool { get; set; }

        /// <summary>The viewer build the run used, or "unknown".</summary>
        public string Viewer { get; set; } = "unknown";

        /// <summary>The Halcyon commit of the grid a Halcyon run was taken against, or "none".</summary>
        public string HalcyonCommit { get; set; } = "none";

        /// <summary>The capture's start, as a date only (yyyy-MM-dd, UTC).</summary>
        public string Date { get; set; }

        /// <summary>True for a signature reduced with <c>--share-safe</c>: the sizes, lengths, object lists and avatar counts that fingerprint a region are not in it.</summary>
        public bool ShareSafe { get; set; }

        /// <summary>The resolution of every <c>t</c> in milliseconds, 0 for microseconds (<c>--time-resolution</c>).</summary>
        public int TimeResolutionMs { get; set; }

        public int Packets { get; set; }

        /// <summary>Records the reader skipped: corrupt, truncated, or not UDP.</summary>
        public int Skipped { get; set; }

        public int Fragments { get; set; }

        /// <summary>Packets whose body did not decode (written as name "?").</summary>
        public int DecodeFailures { get; set; }

        /// <summary>Circuits beyond the first: the neighbour regions the viewer talked to.</summary>
        public int OtherCircuits { get; set; }

        /// <summary>Datagrams that were neither from nor to the viewer's port.</summary>
        public int OtherTraffic { get; set; }

        /// <summary>Packets left out because the reducer's packet limit was reached.</summary>
        public int OverLimit { get; set; }

        /// <summary>
        /// Null for a complete run. A run the driver could not finish (a step failed or timed out, the owner stopped it, the viewer went away) says why, as a code of the closed set of
        /// <see cref="ViewerUpdateRecord"/>'s neighbour <c>DriverLog.IncompleteCodes</c>: the comparer warns that its differences may be the run's, not the grid's.
        /// </summary>
        public string Incomplete { get; set; }
    }

    internal abstract class SignatureRecord
    {
        /// <summary>Microseconds since the first packet of the capture.</summary>
        public long T { get; set; }
    }

    /// <summary>A marker line the owner (or the driver) sent on the marker channel: the only chat text a signature keeps.</summary>
    internal sealed class MarkerRecord : SignatureRecord
    {
        public string Name { get; set; }
    }

    /// <summary>
    /// A new origin for the own avatar's positions begins with the next packet: the owner's own position is written relative to the first own position of a stay on one circuit, so two positions are
    /// comparable only between two of these records. Written when the circuit that carries <c>own</c> changes and when a stay begins again on a circuit (a local teleport, a return).
    /// </summary>
    internal sealed class OwnOriginRecord : SignatureRecord
    {
        public int Circuit { get; set; }
    }

    /// <summary>
    /// What the viewer did with one update of the owner's own avatar (the patch's <c>record</c> events, brief 57; merged from the driver log): the one thing a capture cannot see. Positions are written
    /// **relative**, like <see cref="OwnUpdate"/>'s: to the first position of a stay, where a stay begins with the first record, with every change of <see cref="RegionSeq"/> (a teleport or a crossing: the
    /// positions are in another region's frame) and after a <see cref="Snap"/>. The first record of a stay carries no position at all (<see cref="StartsOrigin"/>), a snap carries none either (the jump itself is a
    /// distance, and a distance is where the owner went), and a stale update, which the viewer drops, carries none. No absolute position and no absolute time is ever written.
    /// </summary>
    internal sealed class ViewerUpdateRecord : SignatureRecord
    {
        /// <summary>The farthest the viewer's own position may be from the prediction, or from the previous applied position, before the update is a teleport or a change of frame (a snap) and not a correction. A walk's correction is metres at most; a seat or a local teleport is a frame change at any distance, so the bound is small.</summary>
        public const double SnapMetres = 5;

        /// <summary>The most circuit changes a run may hold (the viewer's counter, never more than the circuits one session meets).</summary>
        public const int MaxRegionSeq = 100_000;

        /// <summary>Circuit changes since the record was switched on (0 at first).</summary>
        public int RegionSeq { get; set; }

        /// <summary>The packet number, relative to the first packet number of the same <see cref="RegionSeq"/> (the numbers are per circuit and grow with the session's age).</summary>
        public long PacketId { get; set; }

        /// <summary>True for a full update (<c>ObjectUpdate</c>), false for the terse one.</summary>
        public bool Full { get; set; }

        /// <summary>The viewer found the update older than one it had already applied and dropped it.</summary>
        public bool Stale { get; set; }

        /// <summary>This record is the origin of a stay: its positions are the origin itself and are not written.</summary>
        public bool StartsOrigin { get; set; }

        /// <summary>The update landed more than <see cref="SnapMetres"/> from the prediction: a teleport, a seat, a change of frame. Not written with numbers; the next record begins a stay.</summary>
        public bool Snap { get; set; }

        /// <summary>The position the viewer was about to apply, minus the origin of the stay. Null when the record is a stale one, an origin or a snap.</summary>
        public float[] Position { get; set; }

        public float[] Velocity { get; set; }

        public float[] Acceleration { get; set; }

        public float[] Rotation { get; set; }

        /// <summary>The viewer's prediction (the position before the update), minus the same origin.</summary>
        public float[] Predicted { get; set; }

        /// <summary>The length of position minus prediction, in metres (the viewer's own correction). Null with <see cref="Position"/>.</summary>
        public double? Correction { get; set; }

        public double TimeDilation { get; set; }

        public bool HasNumbers => Position != null;

        /// <summary>A copy with another time: the merge places a record by the capture's clock and the record itself is not changed.</summary>
        public ViewerUpdateRecord WithTime(long t)
        {
            ViewerUpdateRecord copy = (ViewerUpdateRecord)MemberwiseClone();
            copy.T = t;
            return copy;
        }
    }

    internal sealed class PacketRecord : SignatureRecord
    {
        /// <summary>"in" (to the viewer) or "out".</summary>
        public string Dir { get; set; }

        public int Circuit { get; set; }

        /// <summary>
        /// The packet's sequence number relative to the first number seen on this circuit in this direction (a circuit's counters grow with the session's age, and a late-started capture would show it);
        /// it can be negative when an acknowledgement or a resend refers to a number before the first packet.
        /// </summary>
        public long Sequence { get; set; }

        public bool Reliable { get; set; }

        public bool Resent { get; set; }

        public bool Zerocoded { get; set; }

        /// <summary>The number of acknowledgements appended to the packet.</summary>
        public int Acks { get; set; }

        /// <summary>Wire bytes (the UDP payload); null in a share-safe signature for the messages whose size says what a region holds.</summary>
        public int? Size { get; set; }

        /// <summary>The message's name, or "?" when the body did not decode.</summary>
        public string Name { get; set; }

        /// <summary>The message number as framed (H12, M3, L45, F251), written only when the name is "?".</summary>
        public string Number { get; set; }

        /// <summary>The sequence numbers this packet acknowledges, appended or in a PacketAck, relative to the first number of the other direction on this circuit (as <see cref="Sequence"/>).</summary>
        public List<long> Acked { get; } = new List<long>();

        public List<BlockShape> Shape { get; } = new List<BlockShape>();

        /// <summary>The own avatar's decoded terse update, when the packet carries one.</summary>
        public OwnUpdate Own { get; set; }
    }

    internal sealed class BlockShape
    {
        public string Name { get; set; }

        public int Count { get; set; }

        /// <summary>True in a share-safe signature for a block whose count says how many avatars or objects there are: <c>n</c> is not written.</summary>
        public bool CountHidden { get; set; }

        public List<FieldShape> Fields { get; } = new List<FieldShape>();

        /// <summary>For the object messages: one entry per block, with only what a block that is not the own avatar's may show.</summary>
        public List<ObjectEntry> Objects { get; } = new List<ObjectEntry>();
    }

    internal enum FieldKind
    {
        /// <summary>A number whose value is written (<c>min</c> and <c>max</c>): only for a field on the reviewed allowlist.</summary>
        Number,

        /// <summary>A number whose value is never written: how many blocks have it non-zero (<c>set</c>) and how many different values it took (<c>d</c>), and nothing else.</summary>
        Count,

        /// <summary>An id, written as an alias (or the name of a public constant).</summary>
        Alias,

        /// <summary>Variable-length (or fixed-size) bytes: only the length.</summary>
        Bytes,

        /// <summary>A field whose value is never written, not even a count of its values (a vector, a number on the denylist): whether it is set, and nothing else.</summary>
        Opaque,
    }

    internal sealed class FieldShape
    {
        public string Name { get; set; }

        public FieldKind Kind { get; set; }

        /// <summary>The number of blocks in which the field is not at its default.</summary>
        public int Set { get; set; }

        /// <summary>For a number: true when the values are floating point (the integer members are used otherwise).</summary>
        public bool IsFloat { get; set; }

        /// <summary>For a floating-point number: true for a 32-bit float (it is written with a float's shortest form), false for a double.</summary>
        public bool IsSingle { get; set; }

        /// <summary>How many different values the field took across the blocks (numbers and aliases).</summary>
        public int Distinct { get; set; }

        public decimal? IntMin { get; set; }

        public decimal? IntMax { get; set; }

        public double? FloatMin { get; set; }

        public double? FloatMax { get; set; }

        /// <summary>For bytes: the shortest and longest length.</summary>
        public int LengthMin { get; set; }

        public int LengthMax { get; set; }

        /// <summary>For an alias: the distinct aliases, in order of first appearance, at most <see cref="Limits.AliasesPerField"/>.</summary>
        public List<AliasRef> Aliases { get; } = new List<AliasRef>();

        public bool IsConstant => Distinct == 1;
    }

    /// <summary>An alias in the making: the slot is fixed when the id is first seen and the name when the whole capture has been read, so a role learned late still names an id seen early.</summary>
    internal sealed class AliasRef
    {
        public int Slot { get; set; }

        /// <summary>self, session, secure-session, region-N, u&lt;n&gt;, o&lt;n&gt;, null, or the name of a public constant (anim:WALK, tex:plywood).</summary>
        public string Name { get; set; }
    }

    /// <summary>One block of an object message, reduced to what a block that is not the own avatar's may show: its alias, its kind, its flags and its size.</summary>
    internal sealed class ObjectEntry
    {
        public AliasRef Alias { get; set; }

        public int? Kind { get; set; }

        public uint? Flags { get; set; }

        public int? Size { get; set; }

        /// <summary>True for the owner's own avatar's entry. Never written; share-safe keeps this entry and drops the others.</summary>
        public bool IsSelf { get; set; }
    }

    /// <summary>
    /// The own avatar's terse block, decoded: the only place a position is written, and only for the owner's own avatar, and **relative to the owner's first own position of the stay on this circuit**
    /// (the header says so, and an <see cref="OwnOriginRecord"/> marks every new origin): no absolute position is ever written, and positions are comparable only within one circuit index and one origin.
    /// </summary>
    internal sealed class OwnUpdate
    {
        /// <summary>The position minus the first own position of the stay on this circuit, in metres.</summary>
        public float[] Position { get; set; }

        /// <summary>True for the first sample of a stay: the sample is the origin, and an <see cref="OwnOriginRecord"/> goes before its packet. Never written itself.</summary>
        public bool StartsOrigin { get; set; }

        public float[] Velocity { get; set; }

        public float[] Acceleration { get; set; }

        public float[] Rotation { get; set; }

        public float[] AngularVelocity { get; set; }

        /// <summary>The packet's time dilation, 0 to 1.</summary>
        public double TimeDilation { get; set; }
    }

    /// <summary>A whole signature: its header and its records, in time order.</summary>
    internal sealed class SignatureFile
    {
        public SignatureHeader Header { get; set; } = new SignatureHeader();

        /// <summary>
        /// The wall-clock time of the first packet, in microseconds since the Unix epoch: the origin of every <c>t</c>. It is <b>never written</b> (the signature keeps the date only). It is here so
        /// that records stamped on the same clock (the viewer patch's update records and the driver's samples, stage C) can be given a <c>t</c> relative to the first packet and the absolute time dropped.
        /// </summary>
        public long? StartMicros { get; set; }

        public List<SignatureRecord> Records { get; } = new List<SignatureRecord>();

        /// <summary>
        /// Set by the reader when the header names a schema other than <see cref="SignatureHeader.CurrentSchema"/>: the records are then not read at all (a file of another schema is refused, not
        /// half understood, so positions of one schema are never compared as another's).
        /// </summary>
        public int? UnsupportedSchema { get; set; }
    }

    /// <summary>The bounds that keep a crafted capture from growing a signature without limit.</summary>
    internal static class Limits
    {
        public const int AliasesPerField = 8;

        public const int MaxAliasSlots = 200_000;

        public const int MaxPackets = 500_000;
    }
}
