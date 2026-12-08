using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// The client a held avatar has while its viewer is late (ADR 0048 point 2): the region's own <see cref="SilentClient"/>, made from the rider's circuit data (agent, session, secure session, circuit code), so
    /// that every send to "the avatar's client" goes nowhere and nothing comes from it. It is the resident's own avatar in its own session, not a bot. What it keeps, so that the scene reads the avatar as it read it
    /// with its viewer: the viewer's group table and active group, its throttles, its neighbour range and crossing debug flag; and the instant messages sent to the avatar, at most <see cref="MaxQueuedMessages"/>, which
    /// the viewer is given when it takes the avatar over. A teleport offer, a lure and a typing notice are dropped, as is chat, a dialog and a permission request: a held avatar cannot hear.
    /// <para>
    /// A kick (<see cref="Kick"/>: a log-off from the grid, an estate or god kick) ends the held avatar's session at once through <see cref="SessionEnding"/>, with its message for the viewer's parked circuit; a
    /// close (<see cref="Close"/>: a local close) ends it with no message. Once the viewer has taken the avatar over (or a cancel gave the viewer back), a message, a kick, a close or a freeze that still reaches the
    /// stand-in is passed on to the viewer, the avatar's client when it is sent.
    /// </para>
    /// </summary>
    public sealed class HeldClient : SilentClient
    {
        /// <summary>The most instant messages a held avatar keeps for its viewer; past it the oldest is handed to <see cref="MessageNotKept"/>.</summary>
        public const int MaxQueuedMessages = 50;

        private readonly object m_lock = new object();
        private readonly List<GridInstantMessage> m_queued = new List<GridInstantMessage>();
        private readonly Dictionary<UUID, AgentGroupData> m_groups = new Dictionary<UUID, AgentGroupData>();
        private UUID m_activeGroupId = UUID.Zero;
        private string m_activeGroupName = String.Empty;
        private ulong m_activeGroupPowers;
        private byte[] m_throttles = new byte[0];
        private bool m_debugCrossings;
        private uint m_neighborsRange = 2U;
        private string m_kickMessage;
        private bool m_retired;
        private IClientAPI m_takenOverBy;
        private bool m_frozen;
        private UUID m_frozenBy;
        private string m_frozenByName;

        /// <summary>Called once when the client is closed and was not retired by a takeover: the presence ends the held avatar's session, with the message of the last kick (null when none was given).</summary>
        public Action<string> SessionEnding;

        /// <summary>
        /// A message the stand-in does not keep for the viewer (the oldest, when the queue is full). The seam the end of a session at the user server uses to store it offline (ADR 0048 point 2; A8 stage 4):
        /// until then such a message is logged and dropped.
        /// </summary>
        public Action<GridInstantMessage> MessageNotKept;

        public HeldClient(AgentCircuitData circuit, string firstName, string lastName, Scene scene, Vector3 startPos)
            : base(circuit.AgentID, circuit.SessionID, circuit.SecureSessionID, circuit.CircuitCode, firstName, lastName, scene, startPos)
        {
        }

        /// <summary>
        /// The stand-in for the viewer's client <paramref name="viewer"/>: its identity from the circuit data the region holds for the agent (the viewer's own ids where the region holds none), and what the scene reads
        /// of a client (groups, throttles, neighbour range) copied from the viewer's client, so that a script's <c>llSameGroup</c> or a permission check sees the avatar as it was.
        /// </summary>
        public static HeldClient StandingInFor(IClientAPI viewer, AgentCircuitData circuit, Scene scene, string firstName, string lastName, Vector3 startPos)
        {
            AgentCircuitData ids = new AgentCircuitData
            {
                AgentID = viewer.AgentId,
                SessionID = circuit != null && circuit.SessionID != UUID.Zero ? circuit.SessionID : viewer.SessionId,
                SecureSessionID = circuit != null && circuit.SecureSessionID != UUID.Zero ? circuit.SecureSessionID : viewer.SecureSessionId,
                CircuitCode = circuit != null && circuit.CircuitCode != 0 ? circuit.CircuitCode : viewer.CircuitCode,
            };
            HeldClient standIn = new HeldClient(ids, firstName, lastName, scene, startPos);
            standIn.SetGroupPowers(viewer.GetAllGroupPowers() ?? new List<AgentGroupData>());
            standIn.m_activeGroupId = viewer.ActiveGroupId;
            standIn.m_activeGroupName = viewer.ActiveGroupName ?? String.Empty;
            standIn.m_activeGroupPowers = viewer.ActiveGroupPowers;
            standIn.m_throttles = viewer.GetThrottlesPacked(1.0f) ?? new byte[0];
            standIn.m_debugCrossings = viewer.DebugCrossings;
            standIn.m_neighborsRange = viewer.NeighborsRange;
            return standIn;
        }

        protected override string ClientVersion
        {
            get { return "Held"; }
        }

        #region What the scene reads of a client

        public override UUID ActiveGroupId
        {
            get { lock (m_lock) return m_activeGroupId; }
        }

        public override string ActiveGroupName
        {
            get { lock (m_lock) return m_activeGroupName; }
        }

        public override ulong ActiveGroupPowers
        {
            get { lock (m_lock) return m_activeGroupPowers; }
        }

        public override ulong GetGroupPowers(UUID groupID)
        {
            return GetGroupPowersOrNull(groupID) ?? 0;
        }

        public override ulong? GetGroupPowersOrNull(UUID groupID)
        {
            lock (m_lock)
                return m_groups.TryGetValue(groupID, out AgentGroupData data) ? data.GroupPowers : (ulong?)null;
        }

        public override bool IsGroupMember(UUID groupID)
        {
            lock (m_lock)
                return m_groups.ContainsKey(groupID);
        }

        public override List<AgentGroupData> GetAllGroupPowers()
        {
            lock (m_lock)
                return m_groups.Values.Select(g => new AgentGroupData(g.GroupID, g.GroupPowers, g.AcceptNotices)).ToList();
        }

        public override void SetGroupPowers(IEnumerable<AgentGroupData> groupPowers)
        {
            lock (m_lock)
            {
                m_groups.Clear();
                foreach (AgentGroupData g in groupPowers)
                {
                    if (g != null)
                        m_groups[g.GroupID] = new AgentGroupData(g.GroupID, g.GroupPowers, g.AcceptNotices);
                }
            }
        }

        public override void SetActiveGroupInfo(AgentGroupData activeGroup)
        {
            if (activeGroup == null)
                return;
            lock (m_lock)
            {
                m_activeGroupId = activeGroup.GroupID;
                m_activeGroupPowers = activeGroup.GroupPowers;
            }
        }

        public override byte[] GetThrottlesPacked(float multiplier)
        {
            lock (m_lock)
                return (byte[])m_throttles.Clone();
        }

        /// <summary>
        /// The groups the region's own groups service has the avatar in, as a viewer's client reads them at its connection: a stand-in made for a held rider that came with a vehicle has no viewer to have read them,
        /// and what the sender wrote of the avatar's groups is never applied (the same rule as for an update).
        /// </summary>
        public override void RefreshGroupMembership()
        {
            IGroupsModule groups = m_scene.RequestModuleInterface<IGroupsModule>();
            if (groups == null)
                return;
            GroupMembershipData[] membership = groups.GetMembershipData(m_UUID);
            if (membership == null)
                return;
            lock (m_lock)
            {
                m_groups.Clear();
                foreach (GroupMembershipData g in membership)
                    m_groups[g.GroupID] = new AgentGroupData(g.GroupID, g.GroupPowers, false);
            }
        }

        public override void SetChildAgentThrottle(byte[] throttle)
        {
            if (throttle == null)
                return;
            lock (m_lock)
                m_throttles = (byte[])throttle.Clone();
        }

        public override bool DebugCrossings
        {
            get { return m_debugCrossings; }
            set { m_debugCrossings = value; }
        }

        public override uint NeighborsRange
        {
            get { return m_neighborsRange; }
            set { m_neighborsRange = value; }
        }

        #endregion

        #region Instant messages

        /// <summary>Whether an instant message of this kind is kept for the viewer: a teleport offer, a lure and a typing notice are not (they mean nothing later), everything else is.</summary>
        internal static bool IsKept(GridInstantMessage im)
        {
            switch ((InstantMessageDialog)im.dialog)
            {
                case InstantMessageDialog.RequestTeleport:
                case InstantMessageDialog.GodLikeRequestTeleport:
                case InstantMessageDialog.RequestLure:
                case InstantMessageDialog.StartTyping:
                case InstantMessageDialog.StopTyping:
                    return false;
                default:
                    return true;
            }
        }

        public override void SendInstantMessage(GridInstantMessage im)
        {
            if (im == null || !IsKept(im))
                return;

            GridInstantMessage notKept = null;
            IClientAPI viewer;
            lock (m_lock)
            {
                viewer = m_takenOverBy;
                if (viewer == null)
                    m_queued.Add(im);
                if (m_queued.Count > MaxQueuedMessages)
                {
                    notKept = m_queued[0];
                    m_queued.RemoveAt(0);
                }
            }

            if (viewer != null)
                viewer.SendInstantMessage(im);   // sent to the stand-in by a caller that read the avatar's client just before the takeover
            else if (notKept != null)
                HandOverNotKept(notKept);
        }

        /// <summary>A message the stand-in does not keep for the viewer: given to <see cref="MessageNotKept"/>, or logged and dropped when nothing takes it.</summary>
        internal void HandOverNotKept(GridInstantMessage im)
        {
            Action<GridInstantMessage> notKept = MessageNotKept;
            if (notKept != null)
                notKept(im);
            else
                m_log.InfoFormat("[HELD]: An instant message to the held avatar {0} was not kept: the queue holds {1}", m_UUID, MaxQueuedMessages);
        }

        /// <summary>The instant messages kept for the viewer, oldest first, and the queue left as it is: what goes on with a vehicle is copied, and taken out only when the region entered has taken it.</summary>
        internal List<GridInstantMessage> PeekQueuedMessages()
        {
            lock (m_lock)
                return new List<GridInstantMessage>(m_queued);
        }

        /// <summary>The instant messages kept for the viewer, oldest first, and the queue emptied.</summary>
        public List<GridInstantMessage> TakeQueuedMessages()
        {
            lock (m_lock)
            {
                List<GridInstantMessage> taken = new List<GridInstantMessage>(m_queued);
                m_queued.Clear();
                return taken;
            }
        }

        /// <summary>How many instant messages are kept (tests).</summary>
        public int QueuedMessageCount
        {
            get { lock (m_lock) return m_queued.Count; }
        }

        #endregion

        #region The end

        /// <summary>
        /// A kick of a held avatar ends its session at once (<see cref="SessionEnding"/>), and the viewer's parked circuit is told <paramref name="message"/>: a takeover cannot come between the kick and a close sent
        /// after it (a log-off from the grid waits a second between the two). A stand-in the viewer has taken over passes the kick on to the viewer, the avatar's client when it is sent.
        /// </summary>
        public override void Kick(string message)
        {
            IClientAPI viewer;
            lock (m_lock)
            {
                viewer = m_takenOverBy;
                if (viewer == null)
                {
                    if (m_closing)
                        return;
                    m_closing = true;
                    m_kickMessage = message;
                }
            }

            if (viewer != null)
            {
                viewer.Kick(message);
                return;
            }
            SessionEnding?.Invoke(message);
            RaiseConnectionClosed();
        }

        public override void KickEvenIfChild(string message)
        {
            IClientAPI viewer;
            lock (m_lock)
                viewer = m_takenOverBy;
            if (viewer != null)
                viewer.KickEvenIfChild(message);
            else
                Kick(message);
        }

        /// <summary>
        /// Closing the stand-in ends the held avatar's session (<see cref="SessionEnding"/>), once. A stand-in the viewer has taken over (or that a cancel gave back) passes the close on to the viewer, the avatar's
        /// client when it is sent; one retired with no viewer ends nothing.
        /// </summary>
        public override void Close()
        {
            IClientAPI viewer;
            string message = null;
            lock (m_lock)
            {
                viewer = m_takenOverBy;
                if (viewer == null)
                {
                    if (m_closing)
                        return;
                    m_closing = true;
                    message = m_kickMessage;
                }
            }

            if (viewer != null)
            {
                viewer.Close();
                return;
            }
            SessionEnding?.Invoke(message);
            RaiseConnectionClosed();
        }

        /// <summary>A freeze of the parcel tools (<c>flags</c> bit 0 clear) or an unfreeze (set): kept for the takeover, or passed on to the viewer that has taken the avatar over.</summary>
        public override void FreezeMe(uint flags, UUID whoKey, string whoName)
        {
            IClientAPI viewer;
            lock (m_lock)
            {
                viewer = m_takenOverBy;
                if (viewer == null)
                {
                    m_frozen = (flags & 1) == 0;
                    m_frozenBy = whoKey;
                    m_frozenByName = whoName;
                }
            }
            if (viewer != null)
                viewer.FreezeMe(flags, whoKey, whoName);
        }

        /// <summary>Whether the avatar was frozen while it was held (and still is), and by whom: the takeover freezes the viewer.</summary>
        public bool TakeFreeze(out UUID frozenBy, out string frozenByName)
        {
            lock (m_lock)
            {
                frozenBy = m_frozenBy;
                frozenByName = m_frozenByName;
                bool frozen = m_frozen;
                m_frozen = false;
                return frozen;
            }
        }

        /// <summary>
        /// The viewer's client <paramref name="viewer"/> is the avatar's again (the takeover, or the held state undone by a cancel): the stand-in is no longer the avatar's client, nothing it is told from now on ends anything, and an instant message that still
        /// reaches it goes on to the viewer. Returns the messages kept for the viewer, oldest first (the queue is emptied in the same step, so none is lost between the two).
        /// </summary>
        public List<GridInstantMessage> Retire(IClientAPI viewer)
        {
            lock (m_lock)
            {
                m_retired = true;
                m_closing = true;
                m_takenOverBy = viewer;
                List<GridInstantMessage> taken = new List<GridInstantMessage>(m_queued);
                m_queued.Clear();
                return taken;
            }
        }


        #endregion

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);
    }
}
