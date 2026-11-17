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

        /// <summary>What this copy told one phone about one friend: the contact's address and whether it said online.</summary>
        private sealed record Told(string Contact, bool Online);

        // What this copy has told each phone: (the phone's bare address, the friend) -> what it said. Memory only. An offline entry exists only during the first full pass.
        private readonly Dictionary<(string Phone, Guid Friend), Told> m_told = new Dictionary<(string, Guid), Told>();

        // False until a full pass (every friend of every linked resident, online or not) has sent what it planned: the first pass after a start says what is true for every friend, so a phone
        // never keeps a state an earlier process told it (a friend who logged out while the bridge was down, a contact that was renamed).
        private bool m_synced;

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
                    m_told[(phone, friend.Id)] = new Told(contactAddress, true);
                else
                    m_told.Remove((phone, friend.Id));
            }
        }

        // ---- the poll ------------------------------------------------------------------------------------------------------------------------------------

        /// <summary>
        /// One pass of the poll: read, compare with what this copy last told, send the difference. The <b>first</b> pass after a start (and every pass until one has sent everything it planned)
        /// reads every friend, online or not, and says <c>available</c> or <c>unavailable</c> for each; later passes read the online friends only. A friend whose contact address changed (a
        /// rename) is told <c>unavailable</c> at the old contact before <c>available</c> at the new one. Never throws for a database or stream failure.
        /// </summary>
        public async Task RunOnceAsync(CancellationToken cancellationToken)
        {
            bool full;
            lock (m_lock)
                full = !m_synced;

            Dictionary<(string Phone, Guid Friend), (string Contact, bool Online)> now = new Dictionary<(string, Guid), (string, bool)>();
            bool complete = true;
            try
            {
                Guid? afterAvatar = null, afterFriend = null;
                for (int page = 0; ; page++)
                {
                    if (page >= MaxPages)
                    {
                        complete = false;
                        Log.Warn("[IM BRIDGE] The friends of linked residents are more than one pass reads (" + (MaxPages * PageSize) + "): only the first are announced, and none is announced as gone.");
                        break;
                    }

                    IReadOnlyList<OnlineFriend> rows = await m_store.GetOnlineFriendsOfLinkedAsync(afterAvatar, afterFriend, PageSize, cancellationToken, onlineOnly: !full).ConfigureAwait(false);
                    foreach (OnlineFriend row in rows)
                    {
                        string phone = row.Account + "@" + m_phoneDomain;
                        now[(phone, row.Friend)] = (BridgeMessenger.ContactLocal(row.First + " " + row.Last, row.Friend) + "@" + m_componentDomain, row.Online);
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
                Log.Warn("[IM BRIDGE] The friends of linked residents could not be read (" + e.GetType().Name + ").");
                return;
            }

            // Each change: the phone, the friend, the contact to send from, whether to say online, and what to record afterwards (null: nothing is held for it).
            List<(string Phone, Guid Friend, string Contact, bool Available, Told Record)> changes = new List<(string, Guid, string, bool, Told)>();
            lock (m_lock)
            {
                foreach (KeyValuePair<(string Phone, Guid Friend), (string Contact, bool Online)> entry in now)
                {
                    m_told.TryGetValue(entry.Key, out Told told);
                    if (entry.Value.Online)
                    {
                        if (told != null && told.Online && told.Contact == entry.Value.Contact)
                            continue;
                        if (told != null && told.Online)
                            changes.Add((entry.Key.Phone, entry.Key.Friend, told.Contact, false, null));   // renamed: the old contact does not stay online on the phone
                        changes.Add((entry.Key.Phone, entry.Key.Friend, entry.Value.Contact, true, new Told(entry.Value.Contact, true)));
                    }
                    else if (told == null || told.Online)
                    {
                        // Only a full pass sees offline friends: say so, once, and remember it so a pass that is cut short does not say it again.
                        changes.Add((entry.Key.Phone, entry.Key.Friend, told != null ? told.Contact : entry.Value.Contact, false, new Told(entry.Value.Contact, false)));
                    }
                }

                if (complete)
                {
                    foreach (KeyValuePair<(string Phone, Guid Friend), Told> was in m_told)
                    {
                        if (was.Value.Online && !now.ContainsKey(was.Key))
                            changes.Add((was.Key.Phone, was.Key.Friend, was.Value.Contact, false, null));
                    }
                }
            }

            int sent = 0;
            bool all = true;
            foreach ((string phone, Guid friend, string contact, bool available, Told record) in changes)
            {
                if (sent >= MaxSendsPerPass)
                {
                    all = false;
                    break;
                }

                if (!await m_send(Stanzas.Presence(contact, phone, available ? null : "unavailable")).ConfigureAwait(false))
                {
                    all = false;
                    break;   // the stream is down: the rest wait for the next pass, nothing is recorded as told
                }

                sent++;
                lock (m_lock)
                {
                    if (record != null)
                        m_told[(phone, friend)] = record;
                    else
                        m_told.Remove((phone, friend));
                }
            }

            if (full && all)
            {
                lock (m_lock)
                {
                    m_synced = true;
                    foreach ((string Phone, Guid Friend) key in new List<(string, Guid)>(System.Linq.Enumerable.Select(System.Linq.Enumerable.Where(m_told, t => !t.Value.Online), t => t.Key)))
                        m_told.Remove(key);   // an offline friend is simply absent from now on
                }
            }
        }
    }
}
