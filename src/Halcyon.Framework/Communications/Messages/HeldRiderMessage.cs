using System;
using System.Collections.Generic;
using ProtoBuf;
using LibreMetaverse;

namespace Halcyon.Framework.Communications.Messages
{
    /// <summary>
    /// A held rider as it travels inside its vehicle's crossing message (<see cref="ObjectPostMessage.HeldRiders"/>, ADR 0048 point 3): the avatar of a rider whose viewer has not yet taken it over, seated, shown to the
    /// other viewers and driven by nobody, which crosses on with the vehicle. The state is written as a crossing's agent update (<see cref="AgentPutMessage"/>: appearance, animations, the seat, the attachments with
    /// their scripts stopped, the scripts' controls, the viewer's child agents), whose authority epoch is the next one of the rider's chain (the sender sends one more than it holds, as for any crossing). Fields are
    /// added at new numbers, never renumbered; a region of the previous minor ignores the whole field of its object message and sends no <see cref="HeldRiderWire.ConfirmationHeader"/>.
    /// </summary>
    [ProtoContract]
    public class HeldRiderMessage
    {
        [ProtoMember(1)]
        public Guid AgentId;

        [ProtoMember(2)]
        public Guid SessionId;

        /// <summary>The seat: the part of the vehicle the rider sits on.</summary>
        [ProtoMember(3)]
        public Guid SeatPart;

        /// <summary>The held avatar's state as a crossing's agent update; its epoch and chain are the ones the region entered takes (<see cref="AgentPutMessage.AuthorityEpoch"/>).</summary>
        [ProtoMember(4)]
        public AgentPutMessage State;

        /// <summary>The circuit the region entered expects: a new capability path for it, chosen by the sender as a root chooses one for a new neighbour.</summary>
        [ProtoMember(5)]
        public HeldRiderCircuit Circuit;

        /// <summary>What is left of the 30 s from the first acceptance, as a duration (no clock has to agree: ADR 0045's rule). An entry with none is refused.</summary>
        [ProtoMember(6)]
        public double TimeLeftMilliseconds;

        /// <summary>The instant messages kept for the viewer, at most 50, oldest first.</summary>
        [ProtoMember(7)]
        public List<HeldRiderInstantMessage> Messages;

        /// <summary>
        /// The region (by handle) the rider's viewer was last live in before the ride was first held, carried unchanged at every hop (ADR 0048 point 6, the owner's answer of 2026-12-08): the holder asks it, with the
        /// rider query, whether the rider is there when the 30 s end. Optional (a varint, field 8): 0 is absent, which a region of the previous minor never sends and a reader that does not know the field skips; an entry
        /// without it keeps the first-hop rule (the holder asks the region it was sent by).
        /// </summary>
        [ProtoMember(8)]
        public ulong FirstRegion;

        static HeldRiderMessage()
        {
            ProtoBuf.Serializer.PrepareSerializer<HeldRiderMessage>();
        }
    }

    /// <summary>The circuit data of a held rider that its holder registers as expected (<c>AgentCircuitData</c>, the members a holder needs).</summary>
    [ProtoContract]
    public class HeldRiderCircuit
    {
        [ProtoMember(1)]
        public uint CircuitCode;

        [ProtoMember(2)]
        public Guid SecureSessionId;

        [ProtoMember(3)]
        public string CapsPath;

        [ProtoMember(4)]
        public string FirstName;

        [ProtoMember(5)]
        public string LastName;

        [ProtoMember(6)]
        public string ClientVersion;
    }

    /// <summary>An instant message kept for a held rider, as <c>GridInstantMessage</c> carries it.</summary>
    [ProtoContract]
    public class HeldRiderInstantMessage
    {
        [ProtoMember(1)]
        public Guid FromAgentId;

        [ProtoMember(2)]
        public string FromAgentName;

        [ProtoMember(3)]
        public Guid ToAgentId;

        [ProtoMember(4)]
        public uint Dialog;

        [ProtoMember(5)]
        public bool FromGroup;

        [ProtoMember(6)]
        public string Message;

        [ProtoMember(7)]
        public Guid ImSessionId;

        [ProtoMember(8)]
        public uint Offline;

        [ProtoMember(9)]
        public Vector3 Position;

        [ProtoMember(10)]
        public byte[] BinaryBucket;

        [ProtoMember(11)]
        public uint ParentEstateId;

        [ProtoMember(12)]
        public Guid RegionId;

        [ProtoMember(13)]
        public uint Timestamp;

        public static HeldRiderInstantMessage From(GridInstantMessage im)
        {
            return new HeldRiderInstantMessage
            {
                FromAgentId = im.fromAgentID, FromAgentName = im.fromAgentName, ToAgentId = im.toAgentID, Dialog = im.dialog, FromGroup = im.fromGroup, Message = im.message,
                ImSessionId = im.imSessionID, Offline = im.offline, Position = im.Position, BinaryBucket = im.binaryBucket, ParentEstateId = im.ParentEstateID, RegionId = im.RegionID, Timestamp = im.timestamp,
            };
        }

        public GridInstantMessage ToGridInstantMessage()
        {
            return new GridInstantMessage
            {
                fromAgentID = FromAgentId, fromAgentName = FromAgentName, toAgentID = ToAgentId, dialog = (byte)Dialog, fromGroup = FromGroup, message = Message,
                imSessionID = ImSessionId, offline = (byte)Offline, Position = Position, binaryBucket = BinaryBucket ?? new byte[0], ParentEstateID = ParentEstateId, RegionID = RegionId, timestamp = Timestamp,
            };
        }
    }

    /// <summary>The names two regions agree on for a held rider that travels with its vehicle (ADR 0048 point 3, ADR 0047 point 3).</summary>
    public static class HeldRiderWire
    {
        /// <summary>
        /// The response header of the <c>/object2/</c> answer in which the region entered lists the agent ids (comma-separated, in the 36-character form) of the held rider entries it took. A region of the previous minor
        /// never sends it, so its absence means "no entry was taken": the holder stays where it is, standing (ADR 0048 point 8).
        /// </summary>
        public const string ConfirmationHeader = "X-Halcyon-Held-Riders";

        /// <summary>
        /// A second, optional response header of the same answer: <c>&lt;agent id&gt;=&lt;capability path&gt;</c>, comma-separated, for the entries taken whose circuit the region entered registered under a path of its own (it had a child of the viewer
        /// already, a neighbour of the viewer's region). The sender's forward pointer carries that path, so that a late viewer is sent to a capability the holder has. Absent, the path of the entry is the one.
        /// A region that does not send it, or a sender that does not read it, changes nothing else.
        /// </summary>
        public const string PathsHeader = "X-Halcyon-Held-Rider-Paths";

        /// <summary>
        /// Set on every answer of <c>POST /agent2/&lt;agent id&gt;/&lt;region handle&gt;/held</c> (ADR 0048 point 12): the one thing only a region of this minor sends from that route, so a sender knows the region has the route
        /// before it sends an entry. A region of the previous minor has no such route, and what it answers to a POST there is not always a 404 or a 405.
        /// </summary>
        public const string RouteHeader = "X-Halcyon-Held-Route";

        /// <summary>Whether <paramref name="path"/> is made of what a capability path has (letters, digits, underscore and hyphen, 1 to 128): what is read from another region is checked before it reaches a viewer.</summary>
        public static bool IsCapabilityPath(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length > 128)
                return false;
            foreach (char c in path)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
                    return false;
            }
            return true;
        }

        /// <summary>The longest an object message may be (<c>InterregionBounds.Object2Bytes</c>): a sender whose message with its held riders would be longer leaves them out and sends the object alone.</summary>
        public const long BodyLimitBytes = 32L * 1024 * 1024;
    }
}
