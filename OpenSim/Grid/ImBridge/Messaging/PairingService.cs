using System;
using System.Globalization;
using System.Security.Cryptography;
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
    /// The service avatar's commands and the activation of a pending link (brief 41 stage 1 item 6, decisions 6 to 8 and 11, docs/in-world-messaging.md section 7).
    /// <para>
    /// <b>Identity.</b> A command is an IM to the service avatar; the region stamps who sent it, so the avatar that asks for a phone link is the avatar that is logged in. The bridge
    /// chooses the phone account's name (decision 7: nothing the resident or the phone can influence), makes the invite for exactly that name, and answers in-world with the link. The
    /// link becomes <i>active</i> only for the first stanza the XMPP server delivers from that exact bare address: the row is found by that account and by nothing in the stanza, so a
    /// stanza from any other account (another avatar's phone, an address on another domain, a resource that looks like an address) never reaches it. The account was made by the
    /// one single-use invite, so whoever holds that invite holds the account: the exposure of ADR messaging/0001's consequences (a watcher of the viewer's UDP circuit could redeem it
    /// first) is the documented one, and the in-world notice of activation tells the real resident.
    /// </para>
    /// <para>
    /// <b>One row per avatar</b> (the primary key) makes the commands safe across copies: two <c>phone</c> commands at once make one row and one invite, because the insert is the claim
    /// (<see cref="ImStore.TryCreatePendingAsync"/>) and the invite is made only by the copy that won it. A command is handled behind the same avatar's earlier ones on this copy; nothing
    /// is held across a call to the grid, the database or the invite API except that order. Replies never hold a name or the phone account; the link is in the reply to <c>phone</c> and only there.
    /// </para>
    /// </summary>
    internal sealed class PairingService
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(PairingService));

        /// <summary>Names the invite API may be asked for before a <c>phone</c> command gives up (decision 7: three tries).</summary>
        private const int NameTries = 3;

        /// <summary>Commands from one avatar that may wait behind the one being handled; one more drops the oldest (<see cref="SerialQueue"/>).</summary>
        private const int MaxQueuedCommands = 50;

        private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";

        private readonly ImBridgeSettings m_settings;
        private readonly ImStore m_store;
        private readonly GridClient m_grid;
        private readonly InviteClient m_invites;
        private readonly RateLimits m_rates;
        private readonly AccountStateCache m_accounts;
        private readonly Func<XElement, Task<bool>> m_send;
        private readonly TimeProvider m_time;
        private readonly Func<string> m_names;
        private readonly Guid m_serviceId;
        private readonly string m_componentDomain;
        private readonly string m_phoneDomain;
        private readonly SerialQueue m_queue = new SerialQueue("[IM BRIDGE] A command to the service avatar could not be handled", MaxQueuedCommands);
        private string m_serviceName;

        public PairingService(ImBridgeSettings settings, ImStore store, GridClient grid, InviteClient invites, RateLimits rates, AccountStateCache accounts, Func<XElement, Task<bool>> send,
            TimeProvider time, Func<string> nameGenerator)
        {
            m_settings = settings;
            m_store = store;
            m_grid = grid;
            m_invites = invites;
            m_rates = rates;
            m_accounts = accounts;
            m_send = send;
            m_time = time;
            m_names = nameGenerator ?? RandomAccountName;
            m_serviceId = Guid.TryParse(settings.ServiceAvatarId, out Guid id) ? id : Guid.Empty;
            m_componentDomain = settings.EffectiveComponentDomain;
            m_phoneDomain = settings.XmppDomain.Trim().ToLowerInvariant();
        }

        /// <summary>The local part a phone writes to to finish a link (the service avatar's contact, by id: the bridge resolves an avatar id as a contact).</summary>
        public string ServiceContactLocal { get { return m_serviceId.ToString("D"); } }

        /// <summary>A phone account name: <c>a-</c> and eight characters of lower-case base32 from the system's random generator, with no relation to the avatar's name (decision 7).</summary>
        internal static string RandomAccountName()
        {
            Span<byte> bytes = stackalloc byte[8];
            RandomNumberGenerator.Fill(bytes);
            char[] name = new char[10];
            name[0] = 'a';
            name[1] = '-';
            for (int i = 0; i < 8; i++)
                name[2 + i] = Alphabet[bytes[i] & 31];
            return new string(name);
        }

        /// <summary>Whether this IM is a command to the service avatar (an IM to it of dialog <c>MessageFromAgent</c>, not from a group).</summary>
        public bool IsCommand(SavedIm im)
        {
            return m_serviceId != Guid.Empty && im.ToAgentId == m_serviceId && im.Dialog == BridgeMessenger.DialogMessageFromAgent && !im.FromGroup;
        }

        /// <summary>Takes a command: it is handled behind the sender's earlier ones and the reply goes out as an IM from the service avatar. Returns at once.</summary>
        public void Accept(SavedIm im, string source)
        {
            Guid avatar = im.FromAgentId;
            string text = im.Message ?? String.Empty;
            m_queue.Enqueue("c-" + avatar.ToString("D"), () => HandleAsync(avatar, text, source), "Commands of avatar " + avatar.ToString("D"));
        }

        public Task WhenIdleAsync()
        {
            return m_queue.WhenIdleAsync();
        }

        private long Now { get { return m_time.GetUtcNow().ToUnixTimeSeconds(); } }

        private async Task HandleAsync(Guid avatar, string text, string source)
        {
            using (CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            {
                CancellationToken token = limit.Token;
                try
                {
                    // Every word to the service avatar costs a reply, so every one is counted, and the ones over the limit get none (a reply would be the amplifier).
                    if (!await m_rates.TryCommandAsync(avatar, token).ConfigureAwait(false))
                        return;

                    switch (text.Trim().ToLowerInvariant())
                    {
                        case "phone":
                            await PhoneAsync(avatar, source, token).ConfigureAwait(false);
                            break;
                        case "unlink":
                            await UnlinkAsync(avatar, token).ConfigureAwait(false);
                            break;
                        case "status":
                            await StatusAsync(avatar, token).ConfigureAwait(false);
                            break;
                        default:
                            await ReplyAsync(avatar, HelpText, token).ConfigureAwait(false);
                            break;
                    }
                }
                catch (Exception e)
                {
                    // A database failure: the resident is told once and the log has the type. Whatever row a command had made is dealt with where it was made.
                    Log.Warn("[IM BRIDGE] A command from avatar " + avatar + " could not be handled (" + e.GetType().Name + ").");
                    await ReplyAsync(avatar, "I could not do that just now. Please try again in a few minutes.", CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        private const string HelpText = "Commands: phone makes a link to put your IMs on your phone, unlink removes it, status says where it stands, help shows this. Send the one word as an IM to me.";

        // ---- phone -------------------------------------------------------------------------------------------------------------------------------

        private async Task PhoneAsync(Guid avatar, string source, CancellationToken token)
        {
            if (!m_invites.IsConfigured)
            {
                await ReplyAsync(avatar, "Phone messaging is not set up on this grid.", token).ConfigureAwait(false);
                return;
            }

            AccountInfo account = await m_accounts.GetAsync(avatar, id => m_store.GetAccountAsync(id, token)).ConfigureAwait(false);
            if (account == null || account.Blocked)
            {
                Log.Info("[IM BRIDGE] A phone link was refused for avatar " + avatar + ": its account is blocked or gone.");
                await ReplyAsync(avatar, "This account cannot use phone messaging.", token).ConfigureAwait(false);
                return;
            }

            if (!await m_rates.TryPhoneCommandAsync(avatar, token).ConfigureAwait(false))
            {
                await ReplyAsync(avatar, "You have asked for too many phone links this hour. Please try again later.", token).ConfigureAwait(false);
                return;
            }

            string row = null;   // the account name of the pending row this command made, once it has made one
            try
            {
                for (int tries = 0; tries < NameTries; tries++)
                {
                    string candidate = m_names();
                    if (!InviteClient.IsAllowedName(candidate))
                        continue;   // never sent anywhere; counts as a try

                    if (row == null)
                    {
                        PendingResult made = await m_store.TryCreatePendingAsync(avatar, candidate, m_settings.InviteTtlSeconds, token).ConfigureAwait(false);
                        if (made.Outcome == PendingOutcome.AvatarHasLink)
                        {
                            await ReplyAsync(avatar, ExistingLinkText(made.Existing), token).ConfigureAwait(false);
                            return;
                        }

                        if (made.Outcome == PendingOutcome.AccountTaken)
                            continue;

                        row = candidate;

                        // The ceiling on invites from one source address: counted only once the row is this command's, so a command that makes no invite costs nothing.
                        if (!await m_rates.TryPairingFloodAsync(source, token).ConfigureAwait(false))
                        {
                            await DropPendingAsync(avatar, row).ConfigureAwait(false);
                            row = null;
                            await ReplyAsync(avatar, "Too many phone links were asked for just now. Please try again later.", token).ConfigureAwait(false);
                            return;
                        }
                    }
                    else
                    {
                        if (!await m_store.ReplacePendingAccountAsync(avatar, row, candidate, token).ConfigureAwait(false))
                            continue;
                        row = candidate;
                    }

                    InviteResult invite = await m_invites.CreateAsync(row, token).ConfigureAwait(false);
                    if (invite.Outcome == InviteOutcome.Created)
                    {
                        Log.Info("[IM BRIDGE] A phone link was made for avatar " + avatar + ".");
                        DeliveryResult sent = await ReplyAsync(avatar, LinkText(invite.Link), token).ConfigureAwait(false);
                        if (sent != DeliveryResult.Delivered)
                        {
                            // The resident never saw the link: a row nobody can use would block them for the length of the invite.
                            await DropPendingAsync(avatar, row).ConfigureAwait(false);
                        }

                        row = null;
                        return;
                    }

                    if (invite.Outcome == InviteOutcome.Failed)
                    {
                        await DropPendingAsync(avatar, row).ConfigureAwait(false);
                        row = null;
                        await ReplyAsync(avatar, "The phone link could not be made just now. Please try again in a few minutes.", token).ConfigureAwait(false);
                        return;
                    }

                    // NameUnavailable: the server has that name (reserved or taken); the next try draws another.
                }

                if (row != null)
                {
                    await DropPendingAsync(avatar, row).ConfigureAwait(false);
                    row = null;
                }

                await ReplyAsync(avatar, "The phone link could not be made just now. Please try again in a few minutes.", token).ConfigureAwait(false);
            }
            catch
            {
                if (row != null)
                    await DropPendingAsync(avatar, row).ConfigureAwait(false);
                throw;
            }
        }

        private async Task DropPendingAsync(Guid avatar, string account)
        {
            try
            {
                await m_store.DeletePendingAsync(avatar, account, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // The sweep removes it after the invite and two minutes.
                Log.Warn("[IM BRIDGE] A pending link of avatar " + avatar + " could not be removed (" + e.GetType().Name + "); the sweep will.");
            }
        }

        private string ExistingLinkText(ImLink link)
        {
            switch (link.State)
            {
                case LinkState.Active:
                    return "You are already linked to a phone. IM unlink first if you want to link another.";
                case LinkState.Pending:
                    return "A link was sent less than " + Minutes(m_settings.InviteTtlSeconds) + " ago. Use it, or wait until it runs out and ask again.";
                default:
                    return "Phone messaging was turned off for this avatar by a grid operator. Ask them if that is a mistake.";
            }
        }

        private string LinkText(string link)
        {
            return "Open this on your phone to make the account: " + link + "\nIt works once, for " + Minutes(m_settings.InviteTtlSeconds) + ". When the account exists, send any message from the app to "
                + ServiceContactLocal + "@" + m_componentDomain + " to finish. IM unlink to remove the link at any time.";
        }

        private static string Minutes(int seconds)
        {
            int minutes = Math.Max(1, (seconds + 59) / 60);
            return minutes == 10 ? "ten minutes" : minutes == 1 ? "one minute" : minutes.ToString(CultureInfo.InvariantCulture) + " minutes";
        }

        // ---- unlink and status -------------------------------------------------------------------------------------------------------------------

        private async Task UnlinkAsync(Guid avatar, CancellationToken token)
        {
            ImLink link = await m_store.GetLinkByAvatarAsync(avatar, token).ConfigureAwait(false);
            if (link == null)
            {
                await ReplyAsync(avatar, "You are not linked to a phone.", token).ConfigureAwait(false);
                return;
            }

            if (link.State == LinkState.Revoked)
            {
                await ReplyAsync(avatar, "Your phone link was turned off by a grid operator, so there is nothing to unlink.", token).ConfigureAwait(false);
                return;
            }

            if (!await m_store.UnlinkAsync(avatar, link.Account, token).ConfigureAwait(false))
            {
                await ReplyAsync(avatar, "You are not linked to a phone.", token).ConfigureAwait(false);
                return;
            }

            Log.Info("[IM BRIDGE] The link of avatar " + avatar + " was removed by the avatar.");
            if (link.State == LinkState.Active)
            {
                // The phone is told, from the service contact, in the chat it can see. The account itself stays on the XMPP server; it can do nothing without a link.
                await m_send(Stanzas.Message(ServiceContactLocal + "@" + m_componentDomain, link.Account + "@" + m_phoneDomain, "This chat is no longer linked to an avatar. Messages sent here will not be delivered."))
                    .ConfigureAwait(false);
                await ReplyAsync(avatar, "Your phone is unlinked.", token).ConfigureAwait(false);
            }
            else
            {
                await ReplyAsync(avatar, "The phone link that was waiting was cancelled.", token).ConfigureAwait(false);
            }
        }

        private async Task StatusAsync(Guid avatar, CancellationToken token)
        {
            ImLink link = await m_store.GetLinkByAvatarAsync(avatar, token).ConfigureAwait(false);
            string text;
            if (link == null)
                text = "You are not linked to a phone. IM phone to start.";
            else if (link.State == LinkState.Revoked)
                text = "Your phone link was turned off by a grid operator.";
            else if (link.State == LinkState.Active)
                text = "Your avatar is linked to a phone" + (link.ActivatedAt == null ? "." : " since " + DateTimeOffset.FromUnixTimeSeconds(link.ActivatedAt.Value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".");
            else
            {
                long left = link.InviteExpiresAt - Now;
                text = left > 0
                    ? "A phone link is waiting for you: open the link I sent, make the account, and send a message from the app. It runs out in about " + Math.Max(1, (left + 59) / 60) + " minutes."
                    : "The phone link I sent has run out. IM phone for a new one.";
            }

            await ReplyAsync(avatar, text, token).ConfigureAwait(false);
        }

        // ---- activation --------------------------------------------------------------------------------------------------------------------------

        /// <summary>
        /// A stanza from exactly this pending account: makes the link active (once, whichever copy sees it first: one conditional <c>UPDATE</c>), tells the avatar in-world and the phone in its chat.
        /// An avatar whose account is blocked is not activated. Returns the link as it is afterwards (null when it was removed meanwhile).
        /// </summary>
        public async Task<ImLink> ActivateAsync(ImLink pending, CancellationToken cancellationToken)
        {
            AccountInfo account = await m_accounts.GetAsync(pending.AvatarId, id => m_store.GetAccountAsync(id, cancellationToken)).ConfigureAwait(false);
            if (account == null || account.Blocked)
                return pending;

            if (await m_store.ActivateAsync(pending.Account, cancellationToken).ConfigureAwait(false))
            {
                Log.Info("[IM BRIDGE] The phone link of avatar " + pending.AvatarId + " is active.");
                await ReplyAsync(pending.AvatarId, "Your phone is linked. IM unlink to remove it.", cancellationToken).ConfigureAwait(false);
                await m_send(Stanzas.Message(ServiceContactLocal + "@" + m_componentDomain, pending.Account + "@" + m_phoneDomain,
                    "You are linked to your avatar. Instant messages sent to it while you are not logged in arrive here; write to an avatar's contact to answer.")).ConfigureAwait(false);
            }

            return await m_store.GetLinkByAccountAsync(pending.Account, cancellationToken).ConfigureAwait(false);
        }

        // ---- replies -------------------------------------------------------------------------------------------------------------------------------

        /// <summary>An IM from the service avatar to an avatar who is online (the one who just wrote to it). The name is the service avatar's own, read once and kept.</summary>
        private async Task<DeliveryResult> ReplyAsync(Guid avatar, string text, CancellationToken token)
        {
            try
            {
                string name = await ServiceNameAsync(token).ConfigureAwait(false);
                return await m_grid.DeliverAsync(new GridIm(m_serviceId, name, avatar, text, (uint)Now), token).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                Log.Warn("[IM BRIDGE] A reply to avatar " + avatar + " could not be sent (" + e.GetType().Name + ").");
                return DeliveryResult.Failed;
            }
        }

        private async Task<string> ServiceNameAsync(CancellationToken token)
        {
            string name = m_serviceName;
            if (name != null)
                return name;

            try
            {
                AvatarName service = await m_grid.GetUserByIdAsync(m_serviceId, token).ConfigureAwait(false);
                if (service != null)
                    return m_serviceName = Stanzas.Clean(service.Full);
            }
            catch (GridCallException)
            {
            }

            return "Phone Relay";
        }
    }
}
