/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Client;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.CoreModules.Avatar.InstantMessage
{
    /// <summary>
    /// Keeps instant messages for agents who are not logged in and hands them over when they log in. Two ways to do it, chosen by <c>[Messaging]</c> (brief 37, ADR 0033 point 3):
    /// <list type="bullet">
    /// <item><c>OfflineMessageService</c> (with <c>OfflineMessageToken</c>): the built-in offline message service (<c>docs/offline-messages/api.md</c>): JSON <c>store</c>, then at login
    /// <c>claim</c>, hand the messages to the scene in order, <c>ack</c> what was handed over. A message is deleted only when this region says it delivered it.</item>
    /// <item><c>OfflineMessageURL</c>: the website toolkit's page, its XML protocol kept as it was (<c>SaveMessage</c>, <c>RetrieveMessages</c>), with a timeout and the wait for the root
    /// agent that the page's delete-everything behaviour needs.</item>
    /// </list>
    /// Both keys set is a conflict: the module does not run and says which two keys. Neither is off, with a warning. <b>Nothing is claimed or fetched before the agent is a root agent</b>
    /// (the old module fetched first, then gave up after twelve seconds and dropped what it had fetched, which the page had already deleted); no call blocks a thread or holds a lock;
    /// a failed call is one warning with the agent id and the exception's type, never the address or the token. A <c>store</c> is never retried.
    /// </summary>
    public class OfflineMessageModule : IRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private const string Tag = "[OFFLINE MESSAGING]";

        private enum Kind { Off, Service, Legacy }

        // The most claims one login makes, a bound on a mailbox that never empties (200 messages at 100 a claim is two).
        private const int MaxClaimsPerPass = 20;

        private Kind m_kind = Kind.Off;
        private bool enabled = true;
        private readonly List<Scene> m_SceneList = new List<Scene>();
        private OfflineMessageServiceClient m_service;
        private LegacyOfflineClient m_legacy;
        private bool m_ampersandAsEntity;
        private IMessageTransferModule m_transfer;
        private readonly ConcurrentDictionary<Task, byte> m_running = new ConcurrentDictionary<Task, byte>();
        private readonly ConcurrentDictionary<UUID, List<TaskCompletionSource<bool>>> m_rootWaiters = new ConcurrentDictionary<UUID, List<TaskCompletionSource<bool>>>();

        // Test seams (InternalsVisibleTo Halcyon.Region.Tests): the network, the clocks, and who is a root agent.
        internal HttpMessageHandler HttpHandler { get; set; }
        internal TimeSpan SecondClaimDelay { get; set; } = TimeSpan.FromSeconds(30);
        internal TimeSpan RootWait { get; set; } = TimeSpan.FromSeconds(60);
        internal TimeSpan ServiceTimeout { get; private set; } = TimeSpan.FromSeconds(5);
        internal TimeSpan LegacyTimeout { get; } = TimeSpan.FromSeconds(15);
        internal Func<UUID, Scene> RootSceneFinder { get; set; }
        internal Func<UUID, IClientAPI> RootClientFinder { get; set; }

        /// <summary><c>off</c>, <c>service</c> or <c>legacy</c>.</summary>
        internal string Mode { get { return m_kind.ToString().ToLowerInvariant(); } }

        public void Initialize(Scene scene, IConfigSource config)
        {
            if (!enabled)
                return;

            IConfig cnf = config.Configs["Messaging"];
            if (cnf == null || cnf.GetString("OfflineMessageModule", "None") != "OfflineMessageModule")
            {
                enabled = false;
                return;
            }

            lock (m_SceneList)
            {
                if (m_SceneList.Count == 0 && !Configure(cnf))
                {
                    enabled = false;
                    return;
                }

                if (!m_SceneList.Contains(scene))
                    m_SceneList.Add(scene);

                scene.EventManager.OnNewClient += OnNewClient;
                scene.EventManager.OnMakeRootAgent += OnMakeRootAgent;
            }
        }

        /// <summary>
        /// Reads the keys once, from the first scene, and decides the mode. Each way it can be off is one log line that names the keys (never a value, never the token).
        /// </summary>
        private bool Configure(IConfig cnf)
        {
            string service = cnf.GetString("OfflineMessageService", String.Empty);
            string url = cnf.GetString("OfflineMessageURL", String.Empty);
            string token = cnf.GetString("OfflineMessageToken", String.Empty);

            if (!String.IsNullOrWhiteSpace(service) && !String.IsNullOrWhiteSpace(url))
            {
                m_log.Error(Tag + " Both [Messaging] OfflineMessageService and OfflineMessageURL are set: they are two different offline message stores and only one may be used. "
                    + "Offline messages are disabled; remove one of them.");
                return false;
            }

            if (String.IsNullOrWhiteSpace(service) && String.IsNullOrWhiteSpace(url))
            {
                m_log.Warn(Tag + " The offline message module is enabled but neither [Messaging] OfflineMessageService (the built-in service) nor OfflineMessageURL "
                    + "(the website toolkit's page) is set: offline messages are disabled.");
                return false;
            }

            if (cnf.Contains("OfflineMessageTimeoutSeconds"))
                ServiceTimeout = TimeSpan.FromSeconds(Math.Max(1, cnf.GetInt("OfflineMessageTimeoutSeconds", 5)));
            if (cnf.Contains("OfflineMessageRootWaitSeconds"))
                RootWait = TimeSpan.FromSeconds(Math.Max(1, cnf.GetInt("OfflineMessageRootWaitSeconds", 60)));

            if (!String.IsNullOrWhiteSpace(service))
            {
                if (String.IsNullOrWhiteSpace(token))
                {
                    m_log.Error(Tag + " [Messaging] OfflineMessageService is set but OfflineMessageToken is not: the service refuses every call without its token. Offline messages are disabled.");
                    return false;
                }

                if (!IsHttpUrl(service))
                {
                    m_log.Error(Tag + " [Messaging] OfflineMessageService is not an http or https address. Offline messages are disabled.");
                    return false;
                }

                m_service = new OfflineMessageServiceClient(service.Trim(), token.Trim(), HttpHandler, ServiceTimeout);
                m_kind = Kind.Service;
                return true;
            }

            if (!IsHttpUrl(url))
            {
                m_log.Error(Tag + " [Messaging] OfflineMessageURL is not an http or https address. Offline messages are disabled.");
                return false;
            }

            m_ampersandAsEntity = String.Equals(cnf.GetString("OfflineMessageURLCompat", String.Empty).Trim(), "toolkit", StringComparison.OrdinalIgnoreCase);
            m_legacy = new LegacyOfflineClient(url.Trim(), HttpHandler, LegacyTimeout);
            m_kind = Kind.Legacy;
            return true;
        }

        private static bool IsHttpUrl(string text)
        {
            return Uri.TryCreate(text.Trim(), UriKind.Absolute, out Uri uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        public void PostInitialize()
        {
            if (!enabled)
                return;

            if (m_SceneList.Count == 0)
                return;

            IMessageTransferModule trans = m_SceneList[0].RequestModuleInterface<IMessageTransferModule>();
            if (trans == null)
            {
                enabled = false;
                m_kind = Kind.Off;

                lock (m_SceneList)
                {
                    foreach (Scene s in m_SceneList)
                        s.EventManager.OnNewClient -= OnNewClient;

                    m_SceneList.Clear();
                }

                m_log.Error(Tag + " No message transfer module is enabled. Disabling offline messages");
                return;
            }

            trans.OnUndeliveredMessage += UndeliveredMessage;
            m_transfer = trans;

            m_log.Debug(Tag + " Offline messages enabled (" + Mode + ")");
        }

        public string Name
        {
            get { return "OfflineMessageModule"; }
        }

        public bool IsSharedModule
        {
            get { return true; }
        }

        public void Close()
        {
            if (m_transfer != null)
                m_transfer.OnUndeliveredMessage -= UndeliveredMessage;
            m_transfer = null;

            lock (m_SceneList)
            {
                foreach (Scene s in m_SceneList)
                {
                    s.EventManager.OnNewClient -= OnNewClient;
                    s.EventManager.OnMakeRootAgent -= OnMakeRootAgent;
                }
            }

            m_service?.Dispose();
            m_legacy?.Dispose();
        }

        private void OnMakeRootAgent(ScenePresence presence)
        {
            RootAgentArrived(presence.UUID);
        }

        // ---- who is in the world ----

        private Scene FindScene(UUID agentID)
        {
            if (RootSceneFinder != null)
                return RootSceneFinder(agentID);

            foreach (Scene s in m_SceneList)
            {
                ScenePresence presence = s.GetScenePresence(agentID);
                if (presence != null && !presence.IsChildAgent)
                    return s;
            }
            return null;
        }

        private IClientAPI FindClient(UUID agentID)
        {
            if (RootClientFinder != null)
                return RootClientFinder(agentID);

            foreach (Scene s in m_SceneList)
            {
                ScenePresence presence = s.GetScenePresence(agentID);
                if (presence != null && !presence.IsChildAgent)
                    return presence.ControllingClient;
            }
            return null;
        }

        private void OnNewClient(IClientAPI client)
        {
            client.OnRetrieveInstantMessages += RetrieveInstantMessages;
        }

        /// <summary>An agent became a root agent in one of this module's scenes: whoever waits to claim for it may now.</summary>
        internal void RootAgentArrived(UUID agent)
        {
            if (m_rootWaiters.TryGetValue(agent, out List<TaskCompletionSource<bool>> waiters))
            {
                lock (waiters)
                {
                    foreach (TaskCompletionSource<bool> waiter in waiters)
                        waiter.TrySetResult(true);
                }
            }
        }

        private enum RootOutcome { Root, Closed, TimedOut }

        /// <summary>
        /// Waits, without holding a thread, until the agent is a root agent here, the client closes, or <see cref="RootWait"/> passes. The waiter is registered before the check, so an
        /// agent that becomes root in between is not missed.
        /// </summary>
        private async Task<(RootOutcome Outcome, Scene Scene)> WaitForRootAsync(IClientAPI client)
        {
            UUID agent = client.AgentId;
            TaskCompletionSource<bool> arrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<bool> closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<IClientAPI> onClosed = c => closed.TrySetResult(true);
            List<TaskCompletionSource<bool>> waiters = m_rootWaiters.GetOrAdd(agent, _ => new List<TaskCompletionSource<bool>>());
            lock (waiters)
                waiters.Add(arrived);
            client.OnConnectionClosed += onClosed;

            try
            {
                Scene scene = FindScene(agent);
                if (scene != null)
                    return (RootOutcome.Root, scene);

                using (CancellationTokenSource timeout = new CancellationTokenSource())
                {
                    Task wait = Task.Delay(RootWait, timeout.Token);
                    Task first = await Task.WhenAny(arrived.Task, closed.Task, wait).ConfigureAwait(false);
                    timeout.Cancel();

                    if (first == closed.Task)
                        return (RootOutcome.Closed, null);
                    if (first == arrived.Task)
                    {
                        scene = FindScene(agent);
                        return scene == null ? (RootOutcome.TimedOut, null) : (RootOutcome.Root, scene);
                    }
                    return (RootOutcome.TimedOut, null);
                }
            }
            finally
            {
                client.OnConnectionClosed -= onClosed;
                lock (waiters)
                    waiters.Remove(arrived);
                if (waiters.Count == 0)
                    m_rootWaiters.TryRemove(new KeyValuePair<UUID, List<TaskCompletionSource<bool>>>(agent, waiters));
            }
        }

        // ---- tracking what is running (for an orderly stop and for tests) ----

        private void Track(Task task)
        {
            m_running[task] = 0;
            task.ContinueWith(t => m_running.TryRemove(t, out _), TaskScheduler.Default);
        }

        /// <summary>Completes when every call and delivery this module has started has finished.</summary>
        internal async Task WhenIdle()
        {
            while (true)
            {
                Task[] running = m_running.Keys.ToArray();
                if (running.Length == 0)
                    return;
                try
                {
                    await Task.WhenAll(running).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Each task logs its own failure.
                }
            }
        }

        // ---- at login ----

        private void RetrieveInstantMessages(IClientAPI client)
        {
            m_log.DebugFormat("{0} Retrieving stored messages for {1}", Tag, client.AgentId);
            switch (m_kind)
            {
                case Kind.Service: Track(DeliverFromServiceAsync(client)); break;
                case Kind.Legacy: Track(DeliverFromLegacyAsync(client)); break;
            }
        }

        private static string Describe(Exception e)
        {
            // The type, and for an HTTP status the number: enough to act on, nothing of the address (a message names the host) or the token.
            return e is HttpRequestException http && http.StatusCode.HasValue ? e.GetType().Name + " " + (int)http.StatusCode.Value : e.GetType().Name;
        }

        private async Task<Scene> RootOrLogAsync(IClientAPI client)
        {
            (RootOutcome outcome, Scene scene) = await WaitForRootAsync(client).ConfigureAwait(false);
            switch (outcome)
            {
                case RootOutcome.Root:
                    return scene;
                case RootOutcome.Closed:
                    m_log.DebugFormat("{0} {1} left before arriving: nothing was fetched", Tag, client.AgentId);
                    return null;
                default:
                    // Nothing was claimed or fetched, so nothing is lost and no lease is left hanging: the next login asks again.
                    m_log.WarnFormat("{0} {1} did not become a root agent within {2} s: no offline messages were fetched", Tag, client.AgentId, (int)RootWait.TotalSeconds);
                    return null;
            }
        }

        private async Task DeliverFromServiceAsync(IClientAPI client)
        {
            UUID agent = client.AgentId;
            try
            {
                Scene scene = await RootOrLogAsync(client).ConfigureAwait(false);
                if (scene == null)
                    return;

                HashSet<long> handedOver = new HashSet<long>();
                for (int pass = 0; pass < 2; pass++)
                {
                    if (pass == 1)
                    {
                        // A message stored while the first pass ran (a sender who was told "saved" a moment after the claim): look once more.
                        await Task.Delay(SecondClaimDelay).ConfigureAwait(false);
                        scene = FindScene(agent);
                        if (scene == null)
                            return;
                    }

                    for (int round = 0; round < MaxClaimsPerPass; round++)
                    {
                        // No claim for an agent who has gone: the rows would be leased to nobody.
                        if (round > 0 && FindScene(agent) == null)
                            return;

                        ClaimAnswer claim;
                        try
                        {
                            claim = await m_service.ClaimAsync(agent, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception e)
                        {
                            m_log.WarnFormat("{0} Claiming offline messages for {1} failed: {2}", Tag, agent, Describe(e));
                            return;
                        }

                        if (claim.Messages.Count == 0)
                            break;

                        List<long> delivered = new List<long>();
                        List<long> failed = new List<long>();
                        bool anyNew = false;
                        foreach (ClaimedIm message in claim.Messages)
                        {
                            // One already handed over at this login and claimed again (its first attempt failed): released, not handed over twice.
                            if (message.Im == null || !handedOver.Add(message.Id))
                            {
                                failed.Add(message.Id);
                                continue;
                            }

                            anyNew = true;
                            try
                            {
                                // Through the scene's event manager so every module sees it first (stored group invitations need the state).
                                scene.EventManager.TriggerIncomingInstantMessage(message.Im);
                                delivered.Add(message.Id);
                            }
                            catch (Exception e)
                            {
                                m_log.ErrorFormat("{0} Exception sending offline IM {1} for {2}: {3}", Tag, message.Id, agent, e.GetType().Name);
                                failed.Add(message.Id);
                            }
                        }

                        try
                        {
                            await m_service.AckAsync(agent, claim.ClaimId, delivered, failed, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception e)
                        {
                            // The rows keep their lease and come back at the next login: the honest repeat. Nothing more is claimed for this agent now.
                            m_log.WarnFormat("{0} Acknowledging {1} offline message(s) for {2} failed: {3}; they are delivered again at the next login", Tag, delivered.Count, agent, Describe(e));
                            return;
                        }

                        if (!anyNew)
                            break;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("{0} Delivering offline messages to {1} failed: {2}", Tag, agent, e.GetType().Name);
            }
        }

        private async Task DeliverFromLegacyAsync(IClientAPI client)
        {
            UUID agent = client.AgentId;
            try
            {
                // The page deletes what it returns, whether or not anything is delivered, so it is asked only when this region can deliver.
                Scene scene = await RootOrLogAsync(client).ConfigureAwait(false);
                if (scene == null)
                    return;

                (List<GridInstantMessage> messages, bool unreadable) reply;
                try
                {
                    reply = await m_legacy.RetrieveAsync(agent, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("{0} Exception fetching offline IMs for {1}: {2}", Tag, agent, Describe(e));
                    return;
                }

                if (reply.unreadable)
                {
                    m_log.ErrorFormat("{0} The offline message reply for {1} could not be read as XML (a bare '&' in a message does that): the page may have deleted the agent's queue, "
                        + "and nothing could be delivered", Tag, agent);
                    return;
                }

                foreach (GridInstantMessage im in reply.messages ?? new List<GridInstantMessage>())
                {
                    try
                    {
                        scene.EventManager.TriggerIncomingInstantMessage(im);
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat("{0} Exception sending offline IM for {1}: {2} (a {3} from group {4})", Tag, agent, e.GetType().Name, ((InstantMessageDialog)im.dialog).ToString(), im.fromGroup);
                    }
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("{0} Delivering offline messages to {1} failed: {2}", Tag, agent, e.GetType().Name);
            }
        }

        // ---- when a message cannot be delivered ----

        private static bool IsDialog(GridInstantMessage im, InstantMessageDialog dialog)
        {
            return im.dialog == (byte)dialog;
        }

        /// <summary>
        /// What the built-in service keeps (decision 13), applied here first so the region does not call for nothing: ordinary messages, messages from objects, friendship, inventory
        /// and object inventory offers and their answers, and group invitations and notices. Never typing, teleport requests and lures, or group chat.
        /// </summary>
        internal static bool IsStoredByTheService(GridInstantMessage im)
        {
            if (im.fromGroup)
                return IsDialog(im, InstantMessageDialog.GroupInvitation) || IsDialog(im, InstantMessageDialog.GroupNotice);

            return IsDialog(im, InstantMessageDialog.MessageFromAgent) || IsDialog(im, InstantMessageDialog.MessageFromObject)
                || IsDialog(im, InstantMessageDialog.FriendshipOffered) || IsDialog(im, InstantMessageDialog.FriendshipAccepted) || IsDialog(im, InstantMessageDialog.FriendshipDeclined)
                || IsDialog(im, InstantMessageDialog.InventoryOffered) || IsDialog(im, InstantMessageDialog.InventoryAccepted) || IsDialog(im, InstantMessageDialog.InventoryDeclined)
                || IsDialog(im, InstantMessageDialog.TaskInventoryOffered)
                || IsDialog(im, InstantMessageDialog.GroupInvitation) || IsDialog(im, InstantMessageDialog.GroupNotice);
        }

        /// <summary>What the website toolkit's page was always sent: everything but typing and a teleport request, and from a group only an invitation or a notice (lures included, as before).</summary>
        private static bool IsStoredByThePage(GridInstantMessage im)
        {
            return (!im.fromGroup && !IsDialog(im, InstantMessageDialog.StartTyping) && !IsDialog(im, InstantMessageDialog.StopTyping) && !IsDialog(im, InstantMessageDialog.RequestTeleport))
                || (im.fromGroup && (IsDialog(im, InstantMessageDialog.GroupInvitation) || IsDialog(im, InstantMessageDialog.GroupNotice)));
        }

        private void UndeliveredMessage(GridInstantMessage im)
        {
            // The handler runs on the sender's thread (the message transfer module calls it synchronously): nothing here waits for the network.
            if (m_kind == Kind.Service && IsStoredByTheService(im))
                Track(StoreInServiceAsync(im));
            else if (m_kind == Kind.Legacy && IsStoredByThePage(im))
                Track(StoreInPageAsync(im));
        }

        private async Task StoreInServiceAsync(GridInstantMessage im)
        {
            string notice;
            try
            {
                using (CancellationTokenSource timeout = new CancellationTokenSource(ServiceTimeout))
                {
                    StoreAnswer answer = await m_service.StoreAsync(im, timeout.Token).ConfigureAwait(false);
                    notice = answer.Stored ? "Message saved." : answer.Reason == "mailbox_full" ? "Message not saved: their mailbox is full."
                        : answer.Reason == "rate_limited" ? "Message not saved: too many messages sent, try later." : "Message not saved";
                }
            }
            catch (Exception e)
            {
                m_log.WarnFormat("{0} Storing an offline message from {1} for {2} failed: {3}", Tag, im.fromAgentID, im.toAgentID, Describe(e));
                notice = "Message not saved";
            }

            TellTheSender(im, notice);
        }

        private async Task StoreInPageAsync(GridInstantMessage im)
        {
            bool success;
            try
            {
                using (CancellationTokenSource timeout = new CancellationTokenSource(LegacyTimeout))
                    success = await m_legacy.SaveAsync(im, m_ampersandAsEntity, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("{0} Storing an offline message from {1} for {2} failed: {3}", Tag, im.fromAgentID, im.toAgentID, Describe(e));
                success = false;
            }

            TellTheSender(im, success ? "Message saved." : "Message not saved");
        }

        /// <summary>An ordinary message is answered to its sender, as it always was; the other dialogs have nobody to tell.</summary>
        private void TellTheSender(GridInstantMessage im, string result)
        {
            if (im.dialog != (byte)InstantMessageDialog.MessageFromAgent)
                return;

            IClientAPI client = FindClient(new UUID(im.fromAgentID));
            if (client == null)
                return;

            client.SendInstantMessage(new GridInstantMessage(
                    null, new UUID(im.toAgentID),
                    "System", new UUID(im.fromAgentID),
                    (byte)InstantMessageDialog.MessageFromAgent,
                    "User is not logged in. " + result,
                    false, new Vector3()));
        }
    }
}
