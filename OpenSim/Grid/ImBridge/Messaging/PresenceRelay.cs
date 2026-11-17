using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;
using Halcyon.ImBridge.Xmpp;
using log4net;

namespace Halcyon.ImBridge.Messaging
{
    /// <summary>
    /// Presence for friends on a phone (brief 41 stage 2 item 2, docs/in-world-messaging.md section 10). The friendships and who is online come from the view <c>im_friend_presence</c> through
    /// <see cref="ImStore"/>: only a friendship both directions of which exist, and only an online friend who granted the resident the right to see them online (the view computes that, so this class
    /// cannot send what the viewer would not show).
    /// <para>
    /// <b>The phone asks</b> (<see cref="AnswerAsync"/>): a <c>subscribe</c> to the contact of a friend is answered <c>subscribed</c> and then the contact's <c>available</c> or <c>unavailable</c>; a
    /// <c>probe</c> (what a phone's server sends for each roster contact when the phone connects) is answered with the presence alone; a contact that is not a friend gets nothing, not even an error.
    /// </para>
    /// <para>
    /// <b>The poll</b> (<see cref="RunOnceAsync"/>, every <c>presence_poll_seconds</c> on every copy): the online friends of every linked resident are read, and what changed against <b>this copy's own
    /// last known state</b> is sent: <c>available</c> for a friend who is online and was not, <c>unavailable</c> for one who was and is not (a friend who logged out, hid their status or was
    /// unfriended, or a phone that was unlinked). Nothing is shared between copies and nothing is persisted, so it is idempotent: two copies send the same stanza twice, which a phone treats as one;
    /// a restarted copy sends the online friends once more. A read that fails sends nothing and forgets nothing (an outage must not mark everyone offline), a stanza that could not be sent is not
    /// recorded as sent, and a pass is bounded so a large grid cannot turn one poll into an unbounded burst.
    /// </para>
    /// Nothing here logs a name, an address or an id of a friend: counts and exception types.
    /// </summary>
    internal sealed class PresenceRelay
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(PresenceRelay));

        /// <summary>Rows read in one query; a pass reads at most <see cref="MaxPages"/> of them.</summary>
        private const int PageSize = 1000;
        private const int MaxPages = 100;

        /// <summary>The most stanzas one pass sends: the rest wait for the next pass (their state is not recorded until they are sent).</summary>
        private const int MaxSendsPerPass = 2000;

        private readonly ImStore m_store;
        private readonly Func<XElement, Task<bool>> m_send;
        private readonly string m_phoneDomain;
        private readonly string m_componentDomain;
        private readonly object m_lock = new object();

        // What this copy has told each phone: (the phone's bare address, the friend) -> the contact's address. Memory only.
        private readonly Dictionary<(string Phone, Guid Friend), string> m_told = new Dictionary<(string, Guid), string>();

        public PresenceRelay(ImBridgeSettings settings, ImStore store, Func<XElement, Task<bool>> send)
        {
            m_store = store;
            m_send = send;
            m_phoneDomain = settings.XmppDomain.Trim().ToLowerInvariant();
            m_componentDomain = settings.EffectiveComponentDomain;
        }

        // ---- the phone asks ------------------------------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Answers a phone's <c>subscribe</c> (<paramref name="subscribe"/>) or <c>probe</c> to the contact of <paramref name="friend"/>: nothing at all when <paramref name="owner"/> and the friend are
        /// not friends; otherwise (for a subscribe) <c>subscribed</c>, and then the friend's presence. What was told is recorded so the poll does not repeat it.
        /// </summary>
        public async Task AnswerAsync(string phone, string contactAddress, Guid owner, AvatarName friend, bool subscribe, CancellationToken cancellationToken)
        {
            FriendState state = await m_store.GetFriendAsync(owner, friend.Id, cancellationToken).ConfigureAwait(false);
            if (state == null)
                return;

            if (subscribe && !await m_send(Stanzas.Presence(contactAddress, phone, "subscribed")).ConfigureAwait(false))
                return;

            if (!await m_send(Stanzas.Presence(contactAddress, phone, state.Online ? null : "unavailable")).ConfigureAwait(false))
                return;

            lock (m_lock)
            {
                if (state.Online)
                    m_told[(phone, friend.Id)] = contactAddress;
                else
                    m_told.Remove((phone, friend.Id));
            }
        }

        // ---- the poll ------------------------------------------------------------------------------------------------------------------------------------

        /// <summary>One pass of the poll: read, compare with what this copy last told, send the difference. Never throws for a database or stream failure.</summary>
        public async Task RunOnceAsync(CancellationToken cancellationToken)
        {
            Dictionary<(string Phone, Guid Friend), string> online = new Dictionary<(string, Guid), string>();
            bool complete = true;
            try
            {
                Guid? afterAvatar = null, afterFriend = null;
                for (int page = 0; ; page++)
                {
                    if (page >= MaxPages)
                    {
                        complete = false;
                        Log.Warn("[IM BRIDGE] The online friends of linked residents are more than one pass reads (" + (MaxPages * PageSize) + "): only the first are announced as online, and none is announced as gone.");
                        break;
                    }

                    IReadOnlyList<OnlineFriend> rows = await m_store.GetOnlineFriendsOfLinkedAsync(afterAvatar, afterFriend, PageSize, cancellationToken).ConfigureAwait(false);
                    foreach (OnlineFriend row in rows)
                    {
                        string phone = row.Account + "@" + m_phoneDomain;
                        online[(phone, row.Friend)] = BridgeMessenger.ContactLocal(row.First + " " + row.Last, row.Friend) + "@" + m_componentDomain;
                    }

                    if (rows.Count < PageSize)
                        break;
                    afterAvatar = rows[rows.Count - 1].Avatar;
                    afterFriend = rows[rows.Count - 1].Friend;
                }
            }
            catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                // A failed read is not "everyone went offline": nothing is sent and nothing is forgotten.
                Log.Warn("[IM BRIDGE] The online friends of linked residents could not be read (" + e.GetType().Name + ").");
                return;
            }

            List<(string Phone, Guid Friend, string Contact, bool Available)> changes = new List<(string, Guid, string, bool)>();
            lock (m_lock)
            {
                foreach (KeyValuePair<(string Phone, Guid Friend), string> now in online)
                {
                    if (!m_told.TryGetValue(now.Key, out string told) || told != now.Value)
                        changes.Add((now.Key.Phone, now.Key.Friend, now.Value, true));
                }

                if (complete)
                {
                    foreach (KeyValuePair<(string Phone, Guid Friend), string> was in m_told)
                    {
                        if (!online.ContainsKey(was.Key))
                            changes.Add((was.Key.Phone, was.Key.Friend, was.Value, false));
                    }
                }
            }

            int sent = 0;
            foreach ((string phone, Guid friend, string contact, bool available) in changes)
            {
                if (sent >= MaxSendsPerPass)
                    break;
                if (!await m_send(Stanzas.Presence(contact, phone, available ? null : "unavailable")).ConfigureAwait(false))
                    break;   // the stream is down: the rest wait for the next pass, nothing is recorded as told
                sent++;
                lock (m_lock)
                {
                    if (available)
                        m_told[(phone, friend)] = contact;
                    else
                        m_told.Remove((phone, friend));
                }
            }
        }
    }
}
