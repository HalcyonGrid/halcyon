using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;
using Halcyon.ImBridge.Offline;
using Halcyon.ImBridge.Xmpp;
using log4net;

namespace Halcyon.ImBridge.Messaging
{
    /// <summary>
    /// How a text IM crosses the bridge, both ways (brief 41 stage 1 item 4, decisions 9 to 12; docs/in-world-messaging.md sections 6 and 9).
    /// <para>
    /// <b>To the phone</b> (<see cref="AvatarToPhoneAsync"/>, called for an IM that reached <c>SaveMessage</c>, so the avatar is not logged in: "the viewer wins"): only a plain text
    /// IM (dialog <c>MessageFromAgent</c>, not from a group) for an avatar with an <i>active</i> link whose account is not blocked; it becomes a <c>chat</c> message from the sender's
    /// lowercase contact address (<c>first.last@avatars.&lt;domain&gt;</c>), after a presence <c>available</c> from that contact the first time this copy sees it, so a phone shows the
    /// contact. It returns whether the stanza went to the XMPP server; anything else (and a stream that is down) is false and the region's existing offline behaviour applies.
    /// </para>
    /// <para>
    /// <b>From the phone</b> (<see cref="HandleStanzaAsync"/>): the sender is the link, found by the account in the <c>from</c> attribute (bare, lowercase; the resource and the case of
    /// what the phone sent do not matter, and an address on another domain is no one's), never anything in the stanza body. After the link, the account state (60-second cache), the
    /// rate, the recipient (the contact's local part is a name, tried at each of up to three splits at a dot, or an avatar id), the recipient's mute list and where the avatar is, it
    /// is delivered as a <c>grid_instant_message</c> from the linked avatar with the avatar's own name. Not online: the phone is told, and nothing is stored (stage 2 stores it
    /// through the offline upstream). A stanza of <c>type='error'</c> is never answered (two of them would loop); every <c>iq get</c> or <c>set</c> is; a presence is accepted
    /// without answer or error. A phone's messages are handled one after another per account, so they arrive in the order sent.
    /// </para>
    /// <para>
    /// Nothing here logs a body, a name, a phone handle or an address: ids and exception types only (decision 12, <c>BridgeMessengerTests</c> scans a full flow). Nothing is held
    /// across a call to the grid, the database or the stream, except the per-account order, which waits on the previous message of the same account and nothing else.
    /// </para>
    /// </summary>
    internal sealed class BridgeMessenger
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(BridgeMessenger));

        /// <summary>The dialog of a plain instant message between two avatars (<c>InstantMessageDialog.MessageFromAgent</c>).</summary>
        public const byte DialogMessageFromAgent = 0;

        /// <summary>At most this many bytes of UTF-8 in one IM to a viewer (the viewer's own limit is 1023).</summary>
        public const int MaxPartBytes = 1000;

        /// <summary>A longer phone message is split into at most this many IMs and the rest is dropped with a notice.</summary>
        public const int MaxParts = 4;

        private readonly ImBridgeSettings m_settings;
        private readonly ImStore m_store;
        private readonly GridClient m_grid;
        private readonly Func<XElement, Task<bool>> m_send;
        private readonly TimeProvider m_time;
        private readonly string m_componentDomain;
        private readonly string m_phoneDomain;
        private readonly AccountStateCache m_accounts;
        private readonly RateLimits m_rates;
        private readonly SerialQueue m_queue = new SerialQueue("[IM BRIDGE] A message from a phone could not be handled");
        private readonly PairingService m_pairing;
        private readonly ConcurrentDictionary<string, bool> m_introduced = new ConcurrentDictionary<string, bool>();

        /// <param name="counters">The rate counters: the shared store's when the grid has one, otherwise this copy's memory (null).</param>
        /// <param name="invites">The XMPP server's invite API; null is one that is not set up (a <c>phone</c> command is then answered with a notice).</param>
        /// <param name="nameGenerator">Makes a phone account name; null is the random one of decision 7. A test passes its own.</param>
        public BridgeMessenger(ImBridgeSettings settings, ImStore store, GridClient grid, Func<XElement, Task<bool>> send, TimeProvider time, IRateCounters counters = null,
            InviteClient invites = null, Func<string> nameGenerator = null)
        {
            m_settings = settings;
            m_store = store;
            m_grid = grid;
            m_send = send;
            m_time = time;
            m_componentDomain = settings.EffectiveComponentDomain;
            m_phoneDomain = settings.XmppDomain.Trim().ToLowerInvariant();
            m_accounts = new AccountStateCache(TimeSpan.FromSeconds(settings.AccountStateCacheSeconds), time);
            m_rates = new RateLimits(settings, counters ?? new MemoryRateCounters(time));
            m_pairing = new PairingService(settings, store, grid, invites ?? new InviteClient(new ImBridgeSettings()), m_rates, m_accounts, send, time, nameGenerator);
        }

        /// <summary>The account-state cache (60 seconds, ADR messaging/0001 point 7), shared with the pairing commands.</summary>
        internal AccountStateCache Accounts { get { return m_accounts; } }

        /// <summary>
        /// Takes a region's offline IM when it is a command to the service avatar (<c>phone</c>, <c>unlink</c>, <c>status</c>, <c>help</c>, anything else): the command is handled in the
        /// background and its reply goes to the sender as an IM from the service avatar. True when the IM was a command and so is consumed (never stored, never relayed).
        /// </summary>
        public bool TryAcceptCommand(SavedIm im, string source)
        {
            if (!m_pairing.IsCommand(im))
                return false;
            m_pairing.Accept(im, source);
            return true;
        }

        // ---- an avatar's IM to a phone -------------------------------------------------------------------------------------------------------------

        /// <summary>Whether the IM was taken: sent to the phone's account through the XMPP server. False for everything the phone does not get.</summary>
        public async Task<bool> AvatarToPhoneAsync(SavedIm im, CancellationToken cancellationToken)
        {
            if (im.Dialog != DialogMessageFromAgent || im.FromGroup)
                return false;

            try
            {
                ImLink link = await m_store.GetLinkByAvatarAsync(im.ToAgentId, cancellationToken).ConfigureAwait(false);
                if (link == null || link.State != LinkState.Active)
                    return false;

                AccountInfo account = await m_accounts.GetAsync(im.ToAgentId, id => m_store.GetAccountAsync(id, cancellationToken)).ConfigureAwait(false);
                if (account == null || account.Blocked)
                    return false;

                // The region does not send an IM the recipient muted; if one arrives anyway it is not passed on, and the sender learns nothing (the same answer as for an avatar with no phone).
                if (await m_store.IsMutedAsync(im.ToAgentId, im.FromAgentId, cancellationToken).ConfigureAwait(false))
                    return false;

                string text = Stanzas.Clean(im.Message);
                if (String.IsNullOrEmpty(text))
                    return false;

                string contact = ContactAddress(im.FromAgentName, im.FromAgentId);
                string phone = link.Account + "@" + m_phoneDomain;

                // The first message from a contact (to this phone, from this copy) is preceded by its presence, so a phone shows the contact; a second copy may repeat it, which is harmless.
                if (m_introduced.TryAdd(phone + "|" + contact, true))
                {
                    if (m_introduced.Count > 20000)
                        m_introduced.Clear();
                    if (!await m_send(Stanzas.Presence(contact, phone)).ConfigureAwait(false))
                    {
                        m_introduced.TryRemove(phone + "|" + contact, out _);
                        return false;
                    }
                }

                if (!await m_send(Stanzas.Message(contact, phone, text)).ConfigureAwait(false))
                    return false;

                await TouchAsync(im.ToAgentId, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                Log.Warn("[IM BRIDGE] An instant message for a linked avatar could not be passed on (" + e.GetType().Name + ").");
                return false;
            }
        }

        /// <summary>The contact address of an avatar: <c>first.last</c>, lowercase, with only the characters a local part allows here; the avatar's id when nothing usable is left.</summary>
        internal string ContactAddress(string name, Guid id)
        {
            StringBuilder local = new StringBuilder();
            foreach (char c in (name ?? String.Empty).Trim().ToLowerInvariant())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_')
                    local.Append(c);
                else if (c == ' ' || c == '.')
                    local.Append('.');
            }

            string text = local.ToString().Trim('.');
            return (text.Length == 0 ? id.ToString("D") : text) + "@" + m_componentDomain;
        }

        private async Task TouchAsync(Guid avatar, CancellationToken cancellationToken)
        {
            try
            {
                await m_store.TouchLastUsedAsync(avatar, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                // A timestamp that could not be written is not a reason to fail a message.
                Log.Warn("[IM BRIDGE] The last-used time of a link could not be written (" + e.GetType().Name + ").");
            }
        }

        // ---- what the XMPP server sends --------------------------------------------------------------------------------------------------------------

        /// <summary>Handles one stanza from the stream. Returns quickly: a message is queued behind the account's earlier ones, an iq is answered on the spot.</summary>
        public async Task HandleStanzaAsync(XElement stanza)
        {
            switch (stanza.Name.LocalName)
            {
                case "message":
                    HandleMessage(stanza);
                    break;
                case "iq":
                    await HandleIqAsync(stanza).ConfigureAwait(false);
                    break;
                case "presence":
                    HandlePresence(stanza);
                    break;
            }
        }

        /// <summary>Completes when every message and command accepted so far has been handled (a clean stop waits on it; so do the tests).</summary>
        public async Task WhenIdleAsync()
        {
            await m_queue.WhenIdleAsync().ConfigureAwait(false);
            await m_pairing.WhenIdleAsync().ConfigureAwait(false);
        }

        private async Task HandleIqAsync(XElement iq)
        {
            string type = Stanzas.TypeOf(iq);
            if (type != "get" && type != "set")
                return;   // a result or an error answers something we sent (or nothing): never answered

            bool ping = iq.Elements().Any(child => child.Name == Stanzas.PingNamespace + "ping");
            XElement answer = ping ? Stanzas.IqResult(iq) : Stanzas.IqServiceUnavailable(iq);
            await m_send(answer).ConfigureAwait(false);
        }

        private void HandleMessage(XElement message)
        {
            string type = Stanzas.TypeOf(message);
            if (type == "error")
                return;   // a bounce: never answered, so two of them cannot loop
            if (type.Length != 0 && type != "chat" && type != "normal")
                return;

            string from = (string)message.Attribute("from");
            string to = (string)message.Attribute("to");
            if (String.IsNullOrEmpty(from) || String.IsNullOrEmpty(to))
                return;

            // The sender is the account in the bare, lowercased address; the stanza says nothing else about who is sending.
            if (Stanzas.DomainOf(from) != m_phoneDomain)
                return;
            if (Stanzas.DomainOf(to) != m_componentDomain)
                return;
            string account = Stanzas.LocalOf(from);
            string contactLocal = Stanzas.LocalOf(to);
            if (account.Length == 0 || contactLocal.Length == 0)
                return;

            bool hasFile = message.Elements().Any(child => child.Name == Stanzas.OutOfBand + "x");
            string body = Stanzas.BodyOf(message);
            if (!hasFile && String.IsNullOrWhiteSpace(body))
                return;   // a chat state or a receipt

            string phone = Stanzas.Bare(from);
            string contact = Stanzas.Bare(to);
            m_queue.Enqueue(account, () => ProcessPhoneMessageAsync(account, phone, contact, contactLocal, hasFile ? null : Stanzas.Clean(body)));
        }

        /// <summary>
        /// A presence from the phone to the component (a subscribe to a contact, a directed presence) is an answer to nothing and gets none; it is also a stanza from the exact account, so a
        /// pending link for that account is finished by it, like a message. Presence of any other kind is ignored.
        /// </summary>
        private void HandlePresence(XElement presence)
        {
            string type = Stanzas.TypeOf(presence);
            if (type.Length != 0 && type != "subscribe")
                return;

            string from = (string)presence.Attribute("from");
            string to = (string)presence.Attribute("to");
            if (String.IsNullOrEmpty(from) || String.IsNullOrEmpty(to) || Stanzas.DomainOf(from) != m_phoneDomain || Stanzas.DomainOf(to) != m_componentDomain)
                return;

            string account = Stanzas.LocalOf(from);
            if (account.Length == 0)
                return;
            m_queue.Enqueue(account, () => FinishPendingLinkAsync(account));
        }

        private async Task FinishPendingLinkAsync(string account)
        {
            using (CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                ImLink link = await m_store.GetLinkByAccountAsync(account, limit.Token).ConfigureAwait(false);
                if (link != null && link.State == LinkState.Pending)
                    await m_pairing.ActivateAsync(link, limit.Token).ConfigureAwait(false);
            }
        }

        private async Task ProcessPhoneMessageAsync(string account, string phone, string contact, string contactLocal, string text)
        {
            using (CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                CancellationToken token = limit.Token;
                try
                {
                    await DeliverPhoneMessageAsync(account, phone, contact, contactLocal, text, token).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // A database or grid failure: the phone is told once, from the contact it wrote to. Nothing of the failure goes to the phone or the log but its type.
                    Log.Warn("[IM BRIDGE] A phone's message could not be delivered (" + e.GetType().Name + ").");
                    await Notice(phone, contact, "Not delivered.").ConfigureAwait(false);
                }
            }
        }

        private async Task DeliverPhoneMessageAsync(string account, string phone, string contact, string contactLocal, string text, CancellationToken token)
        {
            ImLink link = await m_store.GetLinkByAccountAsync(account, token).ConfigureAwait(false);
            if (link != null && link.State == LinkState.Pending)
            {
                // The first stanza from the exact account the bridge invited finishes the link (docs/in-world-messaging.md section 7). It is the account in the server's own from
                // address that counts: no other account's stanza reaches this row, because the row is found by that account and no other.
                link = await m_pairing.ActivateAsync(link, token).ConfigureAwait(false);
                if (link != null && link.State == LinkState.Active && contactLocal == m_pairing.ServiceContactLocal)
                    return;   // the message that finished the link was to the service contact: the welcome notice was its answer
            }

            if (link == null || link.State != LinkState.Active)
            {
                Log.Debug("[IM BRIDGE] A message from an account with no active link was ignored.");
                return;
            }

            if (contactLocal == m_pairing.ServiceContactLocal)
            {
                await Notice(phone, contact, "This chat is the link itself. To message an avatar, write to that avatar's contact.").ConfigureAwait(false);
                return;
            }

            if (text == null)
            {
                await Notice(phone, contact, "Only text can be sent to an avatar.").ConfigureAwait(false);
                return;
            }

            AccountInfo sender = await m_accounts.GetAsync(link.AvatarId, id => m_store.GetAccountAsync(id, token)).ConfigureAwait(false);
            if (sender == null || sender.Blocked)
            {
                Log.Info("[IM BRIDGE] A message from the linked avatar " + link.AvatarId + " was refused: its account is blocked or gone.");
                await Notice(phone, contact, "This account cannot send messages.").ConfigureAwait(false);
                return;
            }

            if (!await m_rates.TryMessageAsync(account, token).ConfigureAwait(false))
            {
                await Notice(phone, contact, "You are sending too many messages. Try again in a minute.").ConfigureAwait(false);
                return;
            }

            Resolution resolution = await ResolveAsync(contactLocal, token).ConfigureAwait(false);
            if (resolution.Avatar == null)
            {
                await Notice(phone, contact, resolution.Ambiguous ? "That name matches more than one avatar, so nothing was sent." : "There is no avatar with that name.").ConfigureAwait(false);
                return;
            }

            AvatarName recipient = resolution.Avatar;
            if (recipient.Id == link.AvatarId)
            {
                await Notice(phone, contact, "You cannot send a message to yourself.").ConfigureAwait(false);
                return;
            }

            if (!await m_rates.TryRecipientAsync(account, recipient.Id, token).ConfigureAwait(false))
            {
                await Notice(phone, contact, "You are sending too many messages. Try again in a minute.").ConfigureAwait(false);
                return;
            }

            // The recipient's mute list, read the way the region reads it. The phone learns nothing beyond "not delivered".
            if (await m_store.IsMutedAsync(recipient.Id, link.AvatarId, token).ConfigureAwait(false))
            {
                await Notice(phone, contact, "Not delivered.").ConfigureAwait(false);
                return;
            }

            (IReadOnlyList<string> parts, bool truncated) = Split(text);
            uint now = (uint)m_time.GetUtcNow().ToUnixTimeSeconds();
            string senderName = Stanzas.Clean(sender.First + " " + sender.Last);
            foreach (string part in parts)
            {
                DeliveryResult result = await m_grid.DeliverAsync(new GridIm(link.AvatarId, senderName, recipient.Id, part, now), token).ConfigureAwait(false);
                if (result == DeliveryResult.NotOnline)
                {
                    await Notice(phone, contact, Stanzas.Clean(recipient.Full) + " is not online.").ConfigureAwait(false);
                    return;
                }

                if (result == DeliveryResult.Failed)
                {
                    await Notice(phone, contact, "Not delivered.").ConfigureAwait(false);
                    return;
                }
            }

            await TouchAsync(link.AvatarId, token).ConfigureAwait(false);
            if (truncated)
                await Notice(phone, contact, "Your message was too long: only the first four parts were sent.").ConfigureAwait(false);
        }

        /// <summary>A short line to the phone, from the contact it was talking to, so it appears in that conversation. Never to a stanza that was itself an error.</summary>
        private async Task Notice(string phone, string contact, string text)
        {
            await m_send(Stanzas.Message(contact, phone, text)).ConfigureAwait(false);
        }

        // ---- the recipient --------------------------------------------------------------------------------------------------------------------------

        private sealed record Resolution(AvatarName Avatar, bool Ambiguous);

        /// <summary>
        /// The avatar a contact's local part names: an avatar id, or <c>first.last</c> (H9: a name that holds a dot makes the split ambiguous, so each split at a dot is tried, at
        /// most three, and when two different accounts match the bridge refuses rather than guess).
        /// </summary>
        private async Task<Resolution> ResolveAsync(string local, CancellationToken token)
        {
            if (Guid.TryParseExact(local, "D", out Guid id))
                return new Resolution(await m_grid.GetUserByIdAsync(id, token).ConfigureAwait(false), false);

            List<AvatarName> found = new List<AvatarName>();
            int tried = 0;
            for (int dot = local.IndexOf('.'); dot > 0 && dot < local.Length - 1 && tried < 3; dot = local.IndexOf('.', dot + 1))
            {
                tried++;
                AvatarName match = await m_grid.GetUserByNameAsync(local.Substring(0, dot), local.Substring(dot + 1), token).ConfigureAwait(false);
                if (match != null && found.All(f => f.Id != match.Id))
                    found.Add(match);
            }

            return found.Count == 1 ? new Resolution(found[0], false) : new Resolution(null, found.Count > 1);
        }

        // ---- splitting -------------------------------------------------------------------------------------------------------------------------------

        /// <summary>
        /// The text as at most <see cref="MaxParts"/> parts of at most <see cref="MaxPartBytes"/> bytes of UTF-8, cut at the last space in reach (never inside a word when a word
        /// boundary exists, never inside a character); <c>truncated</c> when there was more.
        /// </summary>
        internal static (IReadOnlyList<string> Parts, bool Truncated) Split(string text)
        {
            List<string> parts = new List<string>();
            int position = 0;
            while (position < text.Length && parts.Count < MaxParts)
            {
                // The longest run that fits the byte limit, on a character boundary.
                int length = 0, bytes = 0;
                while (position + length < text.Length)
                {
                    int step = Char.IsHighSurrogate(text[position + length]) && position + length + 1 < text.Length ? 2 : 1;
                    int stepBytes = Encoding.UTF8.GetByteCount(text.AsSpan(position + length, step));
                    if (bytes + stepBytes > MaxPartBytes)
                        break;
                    bytes += stepBytes;
                    length += step;
                }

                int end = position + length;
                int next = end;
                if (end < text.Length)
                {
                    int space = text.LastIndexOf(' ', end - 1, length);
                    if (space > position)
                    {
                        end = space;
                        next = space + 1;
                    }
                }

                parts.Add(text.Substring(position, end - position));
                position = next;
            }

            while (position < text.Length && Char.IsWhiteSpace(text[position]))
                position++;
            return (parts, position < text.Length);
        }
    }
}
