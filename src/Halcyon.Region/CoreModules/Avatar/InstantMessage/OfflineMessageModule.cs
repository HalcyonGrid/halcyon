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
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Client;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse.StructuredData;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.CoreModules.Avatar.InstantMessage
{
    /// <summary>
    /// Keeps instant messages for agents who are not logged in and hands them over when they log in. Two ways to do it, chosen by <c>[Messaging]</c> (ADR 0033 point 3):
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

        /// <summary>The most claims one <c>ReadOfflineMsgs</c> makes (a claim is up to 100 messages and a mailbox holds 200 by default): the answer is bounded, and what is left is delivered the UDP way.</summary>
        internal const int MaxClaimsPerRead = 5;

        private Kind m_kind = Kind.Off;
        private readonly AgentRateLimiter m_readLimiter = new AgentRateLimiter();
        private readonly List<(Scene Scene, EventManager.RegisterCapsEvent Handler)> m_capsHooks = new List<(Scene, EventManager.RegisterCapsEvent)>();
        private bool enabled = true;
        private readonly List<Scene> m_SceneList = new List<Scene>();
        private OfflineMessageServiceClient m_service;
        private LegacyOfflineClient m_legacy;
        private bool m_ampersandAsEntity;
        private IMessageTransferModule m_transfer;
        private readonly ConcurrentDictionary<Task, bool> m_running = new ConcurrentDictionary<Task, bool>();   // true: it stores a message, which the module waits for when it closes
        private readonly RootWaiters m_rootWaiters = new RootWaiters();
        // One retrieval at a time for a client: a repeated packet while one is in flight does nothing. The value is the client, so a new login of the same agent (another client) is served.
        private readonly ConcurrentDictionary<UUID, IClientAPI> m_retrieving = new ConcurrentDictionary<UUID, IClientAPI>();
        // The last store of each (sender, recipient) pair that has one in flight: the next store of the pair starts when it has finished, so one sender's messages are stored in the order sent.
        private readonly Dictionary<(Guid From, Guid To), Task> m_storeChains = new Dictionary<(Guid, Guid), Task>();
        // The agent the calling thread is handing a message to, so the undelivered hook can tell "the scene found nobody" from a message for an agent who is not here.
        [ThreadStatic] private static Guid t_delivering;
        [ThreadStatic] private static bool t_undelivered;

        // Test seams (InternalsVisibleTo Halcyon.Region.Tests): the network, the clocks, and who is a root agent.
        internal HttpMessageHandler HttpHandler { get; set; }
        internal TimeSpan SecondClaimDelay { get; set; } = TimeSpan.FromSeconds(30);
        internal TimeSpan RootWait { get; set; } = TimeSpan.FromSeconds(60);
        internal TimeSpan ServiceTimeout { get; private set; } = TimeSpan.FromSeconds(5);
        /// <summary>How long a claim or an acknowledgement may take: longer than the service's statement timeout (10 s), so the answer to a claim the service did make is not thrown away.</summary>
        internal TimeSpan ClaimTimeout { get; set; } = TimeSpan.FromSeconds(20);
        /// <summary>
        /// The most time the claims of one <c>ReadOfflineMsgs</c> may take altogether (<c>[Messaging] OfflineMessageReadBudgetSeconds</c>, 2 to 30, 8). The viewer's own request times out after 30 s
        /// (<c>HTTP_REQUEST_TIMEOUT_DEFAULT</c>), so a read that took longer is answered to a connection nobody is listening to.
        /// </summary>
        internal TimeSpan ReadBudget { get; set; } = TimeSpan.FromSeconds(DefaultReadBudgetSeconds);
        internal const int DefaultReadBudgetSeconds = 8;
        /// <summary>How long after a lost claim the rows stay leased (the service's lease is 120 s): the one re-claim waits this long.</summary>
        internal TimeSpan LeaseWait { get; set; } = TimeSpan.FromSeconds(125);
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
                scene.EventManager.OnHeldAvatarMessageToStore += HeldMessageToStore;

                // ReadOfflineMsgs is the built-in service's: a grid on the website toolkit's page (OfflineMessageURL) or the IM bridge answers the old request, which the viewer falls back to when
                // a region does not offer the capability.
                if (OffersReadOfflineMessages)
                {
                    EventManager.RegisterCapsEvent hook = (agentId, caps) => RegisterReadCap(agentId, caps);
                    scene.EventManager.OnRegisterCaps += hook;
                    m_capsHooks.Add((scene, hook));
                }
            }
        }

        /// <summary>Whether <c>ReadOfflineMsgs</c> is offered: only with the built-in offline message service. With the website toolkit's page, the IM bridge or no offline store it is not.</summary>
        internal bool OffersReadOfflineMessages { get { return m_kind == Kind.Service; } }

        private void RegisterReadCap(UUID agentId, Caps caps)
        {
            caps.RegisterHandler("ReadOfflineMsgs", new ReadOfflineMessagesHandler(caps.CapsBase + "/" + UUID.Random(), agentId, this, m_readLimiter));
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
            if (cnf.Contains("OfflineMessageReadBudgetSeconds"))
                ReadBudget = TimeSpan.FromSeconds(Math.Clamp(cnf.GetInt("OfflineMessageReadBudgetSeconds", DefaultReadBudgetSeconds), 2, 30));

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

                m_service = new OfflineMessageServiceClient(service.Trim(), token.Trim(), HttpHandler);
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
                    s.EventManager.OnHeldAvatarMessageToStore -= HeldMessageToStore;
                }

                foreach ((Scene scene, EventManager.RegisterCapsEvent hook) in m_capsHooks)
                    scene.EventManager.OnRegisterCaps -= hook;
                m_capsHooks.Clear();
            }

            WaitForStores();
            m_service?.Dispose();
            m_legacy?.Dispose();
        }

        /// <summary>A region that stops sends its last messages just before this (the notices of returned objects), so what is being stored gets the time one call may take.</summary>
        private void WaitForStores()
        {
            Task[] stores = m_running.Where(r => r.Value).Select(r => r.Key).ToArray();
            try
            {
                if (!Task.WaitAll(stores, ServiceTimeout))
                    m_log.WarnFormat("{0} {1} offline messages were still being stored when the region stopped.", Tag, stores.Count(s => !s.IsCompleted));
            }
            catch (AggregateException)
            {
                // Each task logs its own failure.
            }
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
                if (presence != null && !presence.IsChildAgent && !presence.IsHeld)   // a held avatar's client is the region's stand-in: its stored messages wait for the viewer (ADR 0048 point 2)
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
                if (presence != null && !presence.IsChildAgent && !presence.IsHeld)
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
            m_rootWaiters.Arrive(agent);
        }

        /// <summary>
        /// The agents whose delivery waits for them to become root agents. One lock guards the table and the lists in it, so a login that registers while another for the same agent is leaving
        /// is never left with a list the table has dropped, and a wake-up never walks a list that is changing.
        /// </summary>
        internal sealed class RootWaiters
        {
            internal sealed class Registration : IDisposable
            {
                private readonly RootWaiters m_owner;
                private readonly UUID m_agent;
                private readonly TaskCompletionSource<bool> m_arrived;

                internal Registration(RootWaiters owner, UUID agent, TaskCompletionSource<bool> arrived)
                {
                    m_owner = owner;
                    m_agent = agent;
                    m_arrived = arrived;
                }

                /// <summary>Completes when the agent has become a root agent after this registration.</summary>
                public Task Arrived { get { return m_arrived.Task; } }

                public void Dispose()
                {
                    m_owner.Remove(m_agent, m_arrived);
                }
            }

            private readonly object m_lock = new object();
            private readonly Dictionary<UUID, List<TaskCompletionSource<bool>>> m_waiters = new Dictionary<UUID, List<TaskCompletionSource<bool>>>();

            /// <summary>How many agents have a waiter (for tests: none may be left behind).</summary>
            public int Count { get { lock (m_lock) return m_waiters.Count; } }

            public Registration Register(UUID agent)
            {
                TaskCompletionSource<bool> arrived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (m_lock)
                {
                    if (!m_waiters.TryGetValue(agent, out List<TaskCompletionSource<bool>> list))
                        m_waiters[agent] = list = new List<TaskCompletionSource<bool>>();
                    list.Add(arrived);
                }
                return new Registration(this, agent, arrived);
            }

            private void Remove(UUID agent, TaskCompletionSource<bool> arrived)
            {
                lock (m_lock)
                {
                    if (!m_waiters.TryGetValue(agent, out List<TaskCompletionSource<bool>> list))
                        return;
                    list.Remove(arrived);
                    if (list.Count == 0)
                        m_waiters.Remove(agent);
                }
            }

            public void Arrive(UUID agent)
            {
                TaskCompletionSource<bool>[] waiting;
                lock (m_lock)
                    waiting = m_waiters.TryGetValue(agent, out List<TaskCompletionSource<bool>> list) ? list.ToArray() : Array.Empty<TaskCompletionSource<bool>>();

                foreach (TaskCompletionSource<bool> waiter in waiting)
                    waiter.TrySetResult(true);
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
            TaskCompletionSource<bool> closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<IClientAPI> onClosed = c => closed.TrySetResult(true);
            using (RootWaiters.Registration arrived = m_rootWaiters.Register(agent))
            {
                client.OnConnectionClosed += onClosed;
                try
                {
                    Scene scene = FindScene(agent);
                    if (scene != null)
                        return (RootOutcome.Root, scene);

                    using (CancellationTokenSource timeout = new CancellationTokenSource())
                    {
                        Task wait = Task.Delay(RootWait, timeout.Token);
                        Task first = await Task.WhenAny(arrived.Arrived, closed.Task, wait).ConfigureAwait(false);
                        timeout.Cancel();

                        if (first == closed.Task)
                            return (RootOutcome.Closed, null);
                        if (first == arrived.Arrived)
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
                }
            }
        }

        // ---- tracking what is running (for an orderly stop and for tests) ----

        internal void Track(Task task, bool stores = false)
        {
            m_running[task] = stores;
            task.ContinueWith(t =>
            {
                // Nothing awaits a tracked task, so its failure is observed here: once, by the type of the exception, never its text. (Logged before it counts as finished.)
                if (t.IsFaulted)
                    m_log.WarnFormat("{0} A background offline message task failed: {1}", Tag, t.Exception.GetBaseException().GetType().Name);
                m_running.TryRemove(t, out _);
            }, TaskScheduler.Default);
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
            // A packet repeated by the same client while its retrieval is in flight does nothing (a viewer, or something pretending to be one, could otherwise start any number).
            if (m_kind == Kind.Off || !m_retrieving.TryAdd(client.AgentId, client))
                return;

            m_log.DebugFormat("{0} Retrieving stored messages for {1}", Tag, client.AgentId);
            Task work;
            switch (m_kind)
            {
                case Kind.Service: work = DeliverFromServiceAsync(client); break;
                default: work = DeliverFromLegacyAsync(client); break;
            }

            Track(work.ContinueWith(_ => m_retrieving.TryRemove(new KeyValuePair<UUID, IClientAPI>(client.AgentId, client)), TaskScheduler.Default));
            Track(work);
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

        /// <summary>What one login has done so far: the messages it handed over, the ones that failed, and the failures it has not yet released at the service.</summary>
        private sealed class Login
        {
            public UUID Agent;
            public readonly HashSet<long> Delivered = new HashSet<long>();
            public readonly HashSet<long> Failed = new HashSet<long>();
            public readonly List<(string ClaimId, List<long> Ids)> Unreleased = new List<(string, List<long>)>();
        }

        private enum PassEnd { Done, ClaimLost, AckLost, Gone }

        private async Task DeliverFromServiceAsync(IClientAPI client)
        {
            UUID agent = client.AgentId;
            Login login = new Login { Agent = agent };
            try
            {
                Scene scene = await RootOrLogAsync(client).ConfigureAwait(false);
                if (scene == null)
                    return;

                // A message that fails costs one attempt per login: its failure is kept and acknowledged as `failed` when the login ends, so it stays leased (and is not claimed again)
                // while the passes run. It is released at the end, in `finally`, whatever happened.
                PassEnd first = await ClaimPassAsync(login, scene).ConfigureAwait(false);
                if (first == PassEnd.Gone || first == PassEnd.AckLost)
                    return;   // an acknowledgement that cannot be made: the rows keep their lease and come back at the next login

                // A message stored while the first pass ran (a sender who was told "saved" a moment after the claim): look once more. After a claim whose answer was lost the rows stay
                // leased until the lease lapses, so the look is then the one re-claim, once the lease has lapsed.
                await Task.Delay(first == PassEnd.ClaimLost ? LeaseWait : SecondClaimDelay).ConfigureAwait(false);
                scene = FindScene(agent);
                if (scene == null)
                    return;

                PassEnd second = await ClaimPassAsync(login, scene).ConfigureAwait(false);
                if (second == PassEnd.ClaimLost && first == PassEnd.Done)
                {
                    await Task.Delay(LeaseWait).ConfigureAwait(false);
                    scene = FindScene(agent);
                    if (scene != null)
                        await ClaimPassAsync(login, scene).ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("{0} Delivering offline messages to {1} failed: {2}", Tag, agent, e.GetType().Name);
            }
            finally
            {
                await ReleaseFailedAsync(login).ConfigureAwait(false);
            }
        }

        /// <summary>Claims, hands over and acknowledges until a claim has nothing new (at most <see cref="MaxClaimsPerPass"/>).</summary>
        private async Task<PassEnd> ClaimPassAsync(Login login, Scene scene)
        {
            UUID agent = login.Agent;
            for (int round = 0; round < MaxClaimsPerPass; round++)
            {
                // No claim for an agent who has gone: the rows would be leased to nobody.
                if (round > 0 && FindScene(agent) == null)
                    return PassEnd.Gone;

                ClaimAnswer claim;
                try
                {
                    using (CancellationTokenSource timeout = new CancellationTokenSource(ClaimTimeout))
                        claim = await m_service.ClaimAsync(agent, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    // The service may have leased the rows and counted an attempt although the answer never came: nothing is claimed again until the lease has lapsed.
                    m_log.WarnFormat("{0} Claiming offline messages for {1} failed: {2}", Tag, agent, Describe(e));
                    return PassEnd.ClaimLost;
                }

                if (claim.IsBad)
                {
                    m_log.WarnFormat("{0} The reply to the claim for {1} was not what the service's contract says ({2}) and was dropped", Tag, agent, claim.BadReplyType);
                    return PassEnd.ClaimLost;
                }

                if (claim.Messages.Count == 0)
                    return PassEnd.Done;

                List<long> delivered = new List<long>();
                List<long> failed = new List<long>();
                bool anyNew = false;
                int notHandedOver = 0;
                bool gone = false;   // the agent is no longer here: the rest of the claim is released
                foreach (ClaimedIm message in claim.Messages)
                {
                    // Seen at this login and claimed again (a lease that lapsed): what was handed over is acknowledged, not handed over twice; what failed stays failed.
                    if (login.Delivered.Contains(message.Id))
                    {
                        delivered.Add(message.Id);
                        continue;
                    }
                    if (login.Failed.Contains(message.Id))
                    {
                        failed.Add(message.Id);
                        continue;
                    }

                    anyNew = true;

                    if (message.Im == null)
                    {
                        failed.Add(message.Id);
                        continue;
                    }

                    // What the service hands over is checked again here: the service is trusted with the token, not with what a toolkit's row may say. Anything it would never have been given to
                    // store, and anything for another agent, is reported delivered so the service deletes it (it would otherwise be claimed at every login), by its id and never its text.
                    if (!IsStoredByTheService(message.Im) || new UUID(message.Im.toAgentID) != agent)
                    {
                        m_log.WarnFormat("{0} A claimed offline message for {1} was rejected and is deleted, id {2} dialog {3}: it is not one the service stores or is not for this agent", Tag, agent, message.Id, message.Im.dialog);
                        delivered.Add(message.Id);
                        login.Delivered.Add(message.Id);
                        continue;
                    }

                    if (gone || (scene = FindScene(agent)) == null)
                    {
                        gone = true;
                        notHandedOver++;
                        failed.Add(message.Id);
                        continue;
                    }

                    switch (HandOver(scene, message))
                    {
                        case true: delivered.Add(message.Id); login.Delivered.Add(message.Id); break;
                        case false: failed.Add(message.Id); break;
                        default: notHandedOver++; failed.Add(message.Id); break;   // the scene found nobody to give it to
                    }
                }

                login.Failed.UnionWith(failed);
                if (failed.Count > 0)
                    login.Unreleased.Add((claim.ClaimId, failed));

                if (notHandedOver > 0)
                    m_log.InfoFormat("{0} {1} left while offline messages were being delivered: {2} message(s) were not handed over and are released (not stored again)", Tag, agent, notHandedOver);

                try
                {
                    if (delivered.Count > 0)
                    {
                        using (CancellationTokenSource timeout = new CancellationTokenSource(ClaimTimeout))
                            await m_service.AckAsync(agent, claim.ClaimId, delivered, Array.Empty<long>(), timeout.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception e)
                {
                    // The rows keep their lease and come back at the next login: the honest repeat. Nothing more is claimed for this agent now.
                    m_log.WarnFormat("{0} Acknowledging {1} offline message(s) for {2} failed: {3}; they are delivered again at the next login", Tag, delivered.Count, agent, Describe(e));
                    return PassEnd.AckLost;
                }

                if (gone)
                    return PassEnd.Gone;
                if (!anyNew)
                    return PassEnd.Done;
            }

            return PassEnd.Done;
        }

        /// <summary>
        /// Hands one message to the scene's event manager (so every module sees it first: stored group invitations need the state). True when the scene took it, false when its handler
        /// threw, null when the agent was not there to be given it: the message transfer module then offers the message to the undelivered hook, which would store it again as a
        /// duplicate, so the hook is told (on this thread, which it runs on) to leave it alone.
        /// </summary>
        private bool? HandOver(Scene scene, ClaimedIm message)
        {
            t_delivering = message.Im.toAgentID;
            t_undelivered = false;
            try
            {
                scene.EventManager.TriggerIncomingInstantMessage(message.Im);
                return t_undelivered ? (bool?)null : true;
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("{0} Exception sending offline IM {1} for {2}: {3}", Tag, message.Id, message.Im.toAgentID, e.GetType().Name);
                return false;
            }
            finally
            {
                t_delivering = Guid.Empty;
            }
        }

        /// <summary>
        /// Releases what failed at this login, one acknowledgement per claim, now that the login is over: each row loses its lease at once and keeps the one attempt its claim counted. A
        /// failure here is one warning; the rows' leases lapse by themselves.
        /// </summary>
        private async Task ReleaseFailedAsync(Login login)
        {
            foreach ((string claimId, List<long> ids) in login.Unreleased)
            {
                try
                {
                    using (CancellationTokenSource timeout = new CancellationTokenSource(ClaimTimeout))
                        await m_service.AckAsync(login.Agent, claimId, Array.Empty<long>(), ids, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    m_log.WarnFormat("{0} Releasing {1} offline message(s) for {2} failed: {3}; their leases lapse by themselves", Tag, ids.Count, login.Agent, Describe(e));
                }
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

        // ---- ReadOfflineMsgs (docs/offline-messages/viewer-capability.md) ----

        private static TimeSpan Min(TimeSpan a, TimeSpan b)
        {
            return a < b ? a : b;
        }

        /// <summary>
        /// The claim half of <c>ReadOfflineMsgs</c>: claims the agent's messages from the built-in service (up to <see cref="MaxClaimsPerRead"/> times, until a claim comes back empty), puts the ones the
        /// answer can carry into it, hands the others to the scene as the UDP path does and acknowledges those at once, and leaves the rest of the acknowledgement to <see cref="FinishReadAsync"/>, which runs
        /// once the answer has been written: <b>a message is deleted at the service only when it was delivered</b>. What fails to read is released, what the service should never have handed out (another agent's, a
        /// dialog off its list) is deleted without being shown to anyone, and a claim that is lost after something was gathered still answers with what was gathered. The agent must be a root agent here (nothing is
        /// leased to an agent who is not), and only one read for an agent is in flight at a time, the guard the UDP request uses too.
        /// The claims of one read share <see cref="ReadBudget"/>.
        /// </summary>
        internal async Task<OfflineRead> ReadAsync(UUID agent)
        {
            OfflineRead read = new OfflineRead { Agent = agent };
            Scene scene = m_kind == Kind.Service ? FindScene(agent) : null;
            IClientAPI client = scene == null ? null : FindClient(agent);
            if (client == null)
            {
                read.Status = 503;   // the viewer asks the old way, which waits for the agent to arrive
                return read;
            }

            if (!m_retrieving.TryAdd(agent, client))
            {
                read.Status = 429;
                return read;
            }

            read.Client = client;
            read.HoldsGuard = true;
            OSDArray messages = new OSDArray();
            long started = Stopwatch.GetTimestamp();
            try
            {
                bool lastWasEmpty = false;
                for (int round = 0; round < MaxClaimsPerRead; round++)
                {
                    if (round > 0 && FindScene(agent) == null)
                        break;   // the agent went away: nothing more is leased to nobody

                    // The viewer gives up after 30 s, so the claims of one read share a budget: no claim is started with less than a quarter of it left (a claim cut short leaves its rows leased for
                    // the service's lease), and no claim may run past it. What is left waiting is delivered the UDP way after the answer.
                    TimeSpan remaining = ReadBudget - Stopwatch.GetElapsedTime(started);
                    if (round > 0 && remaining < TimeSpan.FromTicks(ReadBudget.Ticks / 4))
                    {
                        read.Truncated = true;
                        break;
                    }

                    ClaimAnswer claim;
                    try
                    {
                        using (CancellationTokenSource timeout = new CancellationTokenSource(Min(ClaimTimeout, remaining)))
                            claim = await m_service.ClaimAsync(agent, timeout.Token).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        m_log.WarnFormat("{0} Claiming offline messages for {1} failed: {2}", Tag, agent, Describe(e));
                        claim = null;
                    }

                    if (claim == null || claim.IsBad)
                    {
                        if (claim != null)
                            m_log.WarnFormat("{0} The reply to the claim for {1} was not what the service's contract says ({2}) and was dropped", Tag, agent, claim.BadReplyType);
                        // The rows may be leased (an attempt was counted): they come back when the lease lapses. What was gathered before is still delivered.
                        if (read.Claims.Count == 0)
                            read.Status = 503;
                        lastWasEmpty = true;
                        break;
                    }

                    if (claim.Messages.Count == 0)
                    {
                        lastWasEmpty = true;
                        break;
                    }

                    ReadClaim readClaim = new ReadClaim { ClaimId = claim.ClaimId };
                    List<long> deliveredNow = new List<long>();
                    foreach (ClaimedIm message in claim.Messages)
                    {
                        if (message.Im == null)
                        {
                            readClaim.Failed.Add(message.Id);   // cannot be read: released, and the service spends it
                            continue;
                        }

                        // What the service hands over is checked again here, as the UDP path does: nothing for another agent and nothing it would never have stored is shown to anyone; it is
                        // deleted (it would be claimed at every login otherwise), by its id and never its text.
                        if (!IsStoredByTheService(message.Im) || new UUID(message.Im.toAgentID) != agent)
                        {
                            m_log.WarnFormat("{0} A claimed offline message for {1} was rejected and is deleted, id {2} dialog {3}: it is not one the service stores or is not for this agent", Tag, agent, message.Id, message.Im.dialog);
                            deliveredNow.Add(message.Id);
                            continue;
                        }

                        if (OfflineMessageLlsd.IsCarried(message.Im))
                        {
                            messages.Add(OfflineMessageLlsd.ToLlsd(message.Im));
                            readClaim.Carried.Add(message.Id);
                            continue;
                        }

                        Scene here = FindScene(agent);
                        bool? handedOver = here == null ? null : HandOver(here, message);
                        if (handedOver == true)
                            deliveredNow.Add(message.Id);
                        else
                            readClaim.Failed.Add(message.Id);
                    }

                    read.Claims.Add(readClaim);

                    if (deliveredNow.Count > 0)
                    {
                        try
                        {
                            // An acknowledgement may use what is left of the budget, and at least a second.
                            TimeSpan left = ReadBudget - Stopwatch.GetElapsedTime(started);
                            using (CancellationTokenSource timeout = new CancellationTokenSource(Min(ClaimTimeout, left > TimeSpan.FromSeconds(1) ? left : TimeSpan.FromSeconds(1))))
                                await m_service.AckAsync(agent, claim.ClaimId, deliveredNow, Array.Empty<long>(), timeout.Token).ConfigureAwait(false);
                        }
                        catch (Exception e)
                        {
                            // The rows keep their lease and come back at the next login: the honest repeat.
                            m_log.WarnFormat("{0} Acknowledging {1} offline message(s) for {2} failed: {3}; they are delivered again at the next login", Tag, deliveredNow.Count, agent, Describe(e));
                        }
                    }

                    if (round == MaxClaimsPerRead - 1)
                        read.Truncated = true;   // the bound was reached with a claim that was not empty: there may be more
                }

                if (lastWasEmpty)
                    read.Truncated = false;

                read.Body["messages"] = messages;
            }
            catch (Exception e)
            {
                // Nothing can be told to the viewer: what was claimed is released, and the viewer asks the old way.
                m_log.ErrorFormat("{0} Reading offline messages for {1} failed: {2}", Tag, agent, e.GetType().Name);
                read.Status = 503;
                read.Body = new OSDMap();
                foreach (ReadClaim claim in read.Claims)
                {
                    claim.Failed.AddRange(claim.Carried);
                    claim.Carried.Clear();
                }
            }

            return read;
        }

        /// <summary>
        /// The acknowledgement half, once the answer has been written (<paramref name="written"/> true) or could not be (false): what the answer carried is delivered in the first case and released in the
        /// second, what failed is released either way, each under its own claim id. A message the viewer may have read is never released, and one it never got is never deleted. Runs once: a second call
        /// does nothing. When the read stopped at its bound with more waiting and the answer went out, the rest is delivered the UDP way.
        /// </summary>
        internal async Task FinishReadAsync(OfflineRead read, bool written)
        {
            lock (read)
            {
                if (read.Finished)
                    return;
                read.Finished = true;
            }

            try
            {
                foreach (ReadClaim claim in read.Claims)
                {
                    List<long> delivered = written ? claim.Carried : new List<long>();
                    List<long> failed = new List<long>(claim.Failed);
                    if (!written)
                        failed.AddRange(claim.Carried);
                    if (delivered.Count == 0 && failed.Count == 0)
                        continue;

                    try
                    {
                        using (CancellationTokenSource timeout = new CancellationTokenSource(ClaimTimeout))
                            await m_service.AckAsync(read.Agent, claim.ClaimId, delivered, failed, timeout.Token).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        // What was carried keeps its lease and comes back at the next login (it may be shown twice, never lost); what was released lapses by itself.
                        m_log.WarnFormat("{0} Acknowledging {1} and releasing {2} offline message(s) for {3} failed: {4}; their leases lapse by themselves", Tag, delivered.Count, failed.Count, read.Agent, Describe(e));
                    }
                }
            }
            finally
            {
                if (read.HoldsGuard)
                    m_retrieving.TryRemove(new KeyValuePair<UUID, IClientAPI>(read.Agent, read.Client));
            }

            if (written && read.Truncated && FindScene(read.Agent) != null)
                RetrieveInstantMessages(read.Client);   // the rest, the UDP way (a viewer that falls back asks for it too)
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

        /// <summary>What the website toolkit's page was always sent: everything but typing and a teleport request, and from a group only an invitation or a notice (lures included).</summary>
        private static bool IsStoredByThePage(GridInstantMessage im)
        {
            return (!im.fromGroup && !IsDialog(im, InstantMessageDialog.StartTyping) && !IsDialog(im, InstantMessageDialog.StopTyping) && !IsDialog(im, InstantMessageDialog.RequestTeleport))
                || (im.fromGroup && (IsDialog(im, InstantMessageDialog.GroupInvitation) || IsDialog(im, InstantMessageDialog.GroupNotice)));
        }

        private void UndeliveredMessage(GridInstantMessage im)
        {
            // The handler runs on the sender's thread (the message transfer module calls it synchronously): nothing here waits for the network.
            if (t_delivering != Guid.Empty && im.toAgentID == t_delivering)
            {
                // The scene found nobody to give a claimed offline message to: it is released at the service, not stored again.
                t_undelivered = true;
                return;
            }

            if (m_kind == Kind.Service && IsStoredByTheService(im))
                Track(ChainStore(im), stores: true);
            else if (m_kind == Kind.Legacy && IsStoredByThePage(im))
                Track(StoreInPageAsync(im), stores: true);
        }

        /// <summary>
        /// A message a held avatar's session ended with, or that its queue had no room for (ADR 0048 point 2): stored as a message to an agent who is not logged in, by the same list and the same store, and the sender
        /// is told nothing: it was told when it sent the message that it was delivered.
        /// </summary>
        private void HeldMessageToStore(GridInstantMessage im)
        {
            if (m_kind == Kind.Service && IsStoredByTheService(im))
                Track(ChainStore(im, tellTheSender: false), stores: true);
            else if (m_kind == Kind.Legacy && IsStoredByThePage(im))
                Track(StoreInPageAsync(im, tellTheSender: false), stores: true);
        }

        /// <summary>
        /// Starts a store when the previous store of the same sender and recipient has finished, so that one sender's messages reach the service, and its ids, in the order they were sent (two
        /// stores that race, or two copies of the service behind a balancer, would otherwise store them out of order). Different pairs do not wait for each other.
        /// </summary>
        private Task ChainStore(GridInstantMessage im, bool tellTheSender = true)
        {
            (Guid, Guid) pair = (im.fromAgentID, im.toAgentID);
            Task chained;
            lock (m_storeChains)
            {
                m_storeChains.TryGetValue(pair, out Task previous);
                chained = previous == null ? Task.Run(() => StoreInServiceAsync(im, tellTheSender)) : previous.ContinueWith(_ => StoreInServiceAsync(im, tellTheSender), TaskScheduler.Default).Unwrap();
                m_storeChains[pair] = chained;
            }

            chained.ContinueWith(t =>
            {
                lock (m_storeChains)
                {
                    if (m_storeChains.TryGetValue(pair, out Task last) && ReferenceEquals(last, t))
                        m_storeChains.Remove(pair);
                }
            }, TaskScheduler.Default);
            return chained;
        }

        private async Task StoreInServiceAsync(GridInstantMessage im, bool tellTheSender = true)
        {
            string notice;
            try
            {
                using (CancellationTokenSource timeout = new CancellationTokenSource(ServiceTimeout))
                {
                    StoreAnswer answer = await m_service.StoreAsync(im, timeout.Token).ConfigureAwait(false);
                    if (!answer.Stored && (!tellTheSender || im.fromAgentID == Guid.Empty))   // nobody is told, so the log is
                        m_log.InfoFormat("{0} An offline message from {1} for {2} was not kept: {3}", Tag, im.fromAgentID, im.toAgentID, answer.Reason);
                    notice = answer.Stored ? "Message saved." : answer.Reason == "mailbox_full" ? "Message not saved: their mailbox is full."
                        : answer.Reason == "rate_limited" ? "Message not saved: too many messages sent, try later." : "Message not saved";
                }
            }
            catch (Exception e)
            {
                m_log.WarnFormat("{0} Storing an offline message from {1} for {2} failed: {3}", Tag, im.fromAgentID, im.toAgentID, Describe(e));
                // An answer from the service (a status) means it did not store the message. A timeout, a connection that broke, or a gateway that gave up has not said: the service may have
                // stored it, and the sender must not be told it was not (nor resend it, which would be a duplicate).
                notice = AnsweredNo(e) ? "Message not saved" : "Message may not have been saved";
            }

            if (tellTheSender)
                TellTheSender(im, notice);
        }

        /// <summary>
        /// The service itself refused (it answered with an error status of its own: 502 and 504 are a balancer's, who may have passed the message on before it gave up) or the
        /// connection was never made, so the message cannot have been stored.
        /// </summary>
        private static bool AnsweredNo(Exception e)
        {
            return e is HttpRequestException http
                && ((http.StatusCode.HasValue && http.StatusCode != System.Net.HttpStatusCode.BadGateway && http.StatusCode != System.Net.HttpStatusCode.GatewayTimeout)
                    || http.HttpRequestError == HttpRequestError.ConnectionError);
        }

        private async Task StoreInPageAsync(GridInstantMessage im, bool tellTheSender = true)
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

            if (tellTheSender)
                TellTheSender(im, success ? "Message saved." : "Message not saved");
        }

        /// <summary>An ordinary message is answered to its sender; the other dialogs have nobody to tell.</summary>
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

    /// <summary>One claim of a <c>ReadOfflineMsgs</c>: the messages whose fate depends on whether the answer was written (<see cref="Carried"/>) and the ones to release whatever happens.</summary>
    internal sealed class ReadClaim
    {
        public string ClaimId;
        public readonly List<long> Carried = new List<long>();
        public readonly List<long> Failed = new List<long>();
    }

    /// <summary>What a <c>ReadOfflineMsgs</c> has done so far: the answer to send, the claims to finish, and whether the read stopped at its bound with more waiting.</summary>
    internal sealed class OfflineRead
    {
        /// <summary>200 with <see cref="Body"/>; 429 when a read for the agent is already in flight; 503 when nothing can be offered now (the agent is not a root agent here, the service did not answer).</summary>
        public int Status = 200;
        public OSDMap Body = new OSDMap();
        public bool Truncated;
        internal UUID Agent;
        internal IClientAPI Client;
        internal bool HoldsGuard;
        internal bool Finished;
        internal readonly List<ReadClaim> Claims = new List<ReadClaim>();
    }
}
