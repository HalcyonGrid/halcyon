using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using LibreMetaverse;

namespace Halcyon.Framework.Communications.Messages
{
    /// <summary>
    /// A held rider as the regions handle it (ADR 0048 point 3): what the region left builds from the held avatar and the region entered takes, and what <see cref="HeldRiderMessage"/> carries between processes. The
    /// state is a crossing's agent update (<see cref="AgentData"/>), whose <c>AuthorityEpoch</c> and <c>AuthorityChain</c> are the sender's next epoch of the rider's chain and whose <c>RegionHandle</c> is the sender.
    /// </summary>
    public sealed class HeldRiderEntry
    {
        public UUID AgentId;
        public UUID SessionId;
        /// <summary>The part of the vehicle the rider sits on.</summary>
        public UUID SeatPart;
        public AgentData State;
        public AgentCircuitData Circuit;
        /// <summary>What is left of the 30 s from the first acceptance (a duration: no clock has to agree).</summary>
        public TimeSpan TimeLeft;
        public List<GridInstantMessage> Messages = new List<GridInstantMessage>();

        /// <summary>The region the rider's viewer was last live in before the ride was first held (<see cref="HeldRiderMessage.FirstRegion"/>); 0 when not known.</summary>
        public ulong FirstRegion;

        /// <summary>When <see cref="TimeLeft"/> was true (<see cref="Stopwatch.GetTimestamp"/>: the sender's measure of it, or the moment a region read the entry from the wire).</summary>
        public long MeasuredAt = Stopwatch.GetTimestamp();

        /// <summary>
        /// What is left of the 30 s now: <see cref="TimeLeft"/> less the time since it was measured, never below zero. The time an entry spends on its way (its serialization, the object's own crossing, what the region entered does
        /// before it takes the entry) is no longer left, so that the wait across several regions stays within 30 s (ADR 0048 point 6). A duration, not a clock: no two regions have to agree on the time.
        /// </summary>
        public TimeSpan Remaining()
        {
            TimeSpan left = TimeLeft - Stopwatch.GetElapsedTime(MeasuredAt);
            return left < TimeSpan.Zero ? TimeSpan.Zero : left;
        }

        public HeldRiderMessage ToMessage()
        {
            return new HeldRiderMessage
            {
                AgentId = AgentId.Guid,
                SessionId = SessionId.Guid,
                SeatPart = SeatPart.Guid,
                State = AgentPutMessage.FromAgentData(State),
                Circuit = new HeldRiderCircuit
                {
                    CircuitCode = Circuit.CircuitCode, SecureSessionId = Circuit.SecureSessionID.Guid, CapsPath = Circuit.CapsPath,
                    FirstName = Circuit.FirstName, LastName = Circuit.LastName, ClientVersion = Circuit.ClientVersion,
                },
                TimeLeftMilliseconds = Remaining().TotalMilliseconds,
                Messages = Messages.Select(HeldRiderInstantMessage.From).ToList(),
                FirstRegion = FirstRegion,
            };
        }

        /// <summary>
        /// The entry a region reads from the wire, or null when the message is not one (no state, no circuit, no agent, and no seat unless <paramref name="standing"/>: the entry of an avatar on foot that crosses alone
        /// by <c>POST /agent2/.../held</c>, ADR 0048 point 12, has no seat).
        /// </summary>
        /// <summary>The longest an entry's time left is read as: the 30 s of a held avatar, whatever the sender says (ADR 0048 point 6).</summary>
        public static readonly TimeSpan LongestTimeLeft = TimeSpan.FromSeconds(30);

        public static HeldRiderEntry FromMessage(HeldRiderMessage message, bool standing = false)
        {
            if (message == null || message.State == null || message.Circuit == null || message.AgentId == Guid.Empty || (message.SeatPart == Guid.Empty && !standing))
                return null;

            UUID agent = new UUID(message.AgentId);
            return new HeldRiderEntry
            {
                AgentId = agent,
                SessionId = new UUID(message.SessionId),
                SeatPart = new UUID(message.SeatPart),
                State = message.State.ToAgentData(),
                Circuit = new AgentCircuitData
                {
                    AgentID = agent, SessionID = new UUID(message.SessionId), SecureSessionID = new UUID(message.Circuit.SecureSessionId), CircuitCode = message.Circuit.CircuitCode,
                    CapsPath = message.Circuit.CapsPath ?? String.Empty, FirstName = message.Circuit.FirstName, LastName = message.Circuit.LastName,
                    ClientVersion = message.Circuit.ClientVersion ?? "Unknown", child = false,
                },
                TimeLeft = TimeSpan.FromMilliseconds(Math.Min(Math.Max(0.0, double.IsNaN(message.TimeLeftMilliseconds) ? 0.0 : message.TimeLeftMilliseconds), LongestTimeLeft.TotalMilliseconds)),
                Messages = (message.Messages ?? new List<HeldRiderInstantMessage>()).Select(m => m.ToGridInstantMessage()).ToList(),
                FirstRegion = message.FirstRegion,
            };
        }
    }

    /// <summary>What the region an avatar on foot was sent to answered to <c>POST /agent2/&lt;agent id&gt;/&lt;region handle&gt;/held</c> (ADR 0048 point 12).</summary>
    public sealed class HeldAvatarReply
    {
        /// <summary>The HTTP status, 0 for no answer (a closed connection, a time-out).</summary>
        public int Status;

        /// <summary>The region said it took the avatar: <c>200</c> and the agent's id in <see cref="HeldRiderWire.ConfirmationHeader"/>. Anything else is a "no" and leaves the avatar where it is.</summary>
        public bool Taken;

        /// <summary>For an avatar that was taken: the capability path the region registered for the viewer's circuit when it is not the one in the entry (<see cref="HeldRiderWire.PathsHeader"/>); null otherwise.</summary>
        public string CapsPath;

        /// <summary>
        /// The entry never went out (the region could not be reached, or it did not answer the probe as the route does): the avatar is certainly not held beyond. Unset for no answer after the entry went out,
        /// which is an unknown outcome: the region beyond may have taken the avatar and its answer been lost.
        /// </summary>
        public bool NothingSent;

        /// <summary>The region answered the probe as something that is not the route (a region of the previous minor, whatever it answers): it is not sent the entry and is left alone for a minute.</summary>
        public bool NoRoute;

        public static HeldAvatarReply NoAnswer
        {
            get { return new HeldAvatarReply(); }
        }

        /// <summary>The region has no such route (<c>404</c>, or <c>405</c> from a proxy that routes by method): it is of the previous minor, and is left alone for a while (ADR 0047).</summary>
        public bool HasNoRoute
        {
            get { return NoRoute || Status == 404 || Status == 405; }
        }

        /// <summary>
        /// Whether it is not known if the region beyond took the avatar: the entry went out and no answer came (the time-out, a reset connection) or the answer was a server error. The region may have taken the avatar
        /// and its answer been lost or late; the sender asks it to let go (<c>DELETE</c> of the crossing) before it treats the avatar as its own again. A refusal, a region with no route and an entry that never went out are not unknown.
        /// </summary>
        public bool OutcomeUnknown
        {
            get { return !Taken && !HasNoRoute && !NothingSent && (Status == 0 || Status >= 500); }
        }
    }

    /// <summary>
    /// The held riders that go with one object crossing, and the answer: the sender fills <see cref="Entries"/>, the comms layer sends them with the object and fills <see cref="Taken"/> with the ids the region entered
    /// said it took (<see cref="HeldRiderWire.ConfirmationHeader"/>; for a region of this process, what <c>Scene.IncomingCreateObject</c> took). A region of the previous minor takes none.
    /// </summary>
    public sealed class HeldRiderCarriage
    {
        public readonly List<HeldRiderEntry> Entries = new List<HeldRiderEntry>();
        public readonly HashSet<UUID> Taken = new HashSet<UUID>();
        /// <summary>
        /// For an entry that was taken: the capability path the region entered registered for the viewer's circuit (<see cref="HeldRiderWire.PathsHeader"/>), when it is not the one in the entry (a region that already had a child of
        /// the viewer keeps that child's path). Absent: the entry's.
        /// </summary>
        public readonly Dictionary<UUID, string> Paths = new Dictionary<UUID, string>();

        public bool Any
        {
            get { return Entries.Count > 0; }
        }
    }
}
