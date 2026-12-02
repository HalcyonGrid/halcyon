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
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using log4net;
using Halcyon.Configuration;

using LibreMetaverse;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using Halcyon.Framework;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using System.IO;
using System.IO.Compression;

namespace Halcyon.Region.CoreModules.Capabilities
{
    public class EventQueueGetModule : IEventQueue, INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <value>
        /// Debug level.
        /// </value>
        public int DebugLevel { get; set; }

        protected Scene m_Scene;
        private const int m_timeout = 15 * 1000;            // 15 seconds

        private Dictionary<UUID, EventQueueGetRequestHandler> queues = 
            new Dictionary<UUID, EventQueueGetRequestHandler>();

        #region INonSharedRegionModule methods

        public virtual void Initialize(IConfigSource config)
        {
            MainConsole.Instance.Commands.AddCommand(
                "Comms",
                false,
                "debug eq",
                "debug eq [0|1]",
                "Turn on event queue debugging",
                "debug eq 1 will turn on event queue debugging.  This will log all outgoing event queue messages to clients.\n"
                    + "debug eq 0 will turn off event queue debugging.",
                HandleDebugEq);
        }

        public void PostInitialize()
        {
        }

        public virtual void Close()
        {
        }

        public void AddRegion(Scene scene)
        {
            m_Scene = scene;
        }

        public void RemoveRegion(Scene scene)
        {
            m_Scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            m_Scene.EventManager.OnDeregisterCaps -= OnDeregisterCaps;

            // The region is going: a poll that waits is answered with a 404 and nothing in flight is kept.
            List<EventQueueGetRequestHandler> all;
            lock (queues)
            {
                all = new List<EventQueueGetRequestHandler>(queues.Values);
                queues.Clear();
            }

            foreach (EventQueueGetRequestHandler queue in all)
                queue.DumpQueue();
        }

        public void RegionLoaded(Scene scene)
        {
            m_Scene.RegisterModuleInterface<IEventQueue>(this);

            m_Scene.EventManager.OnRegisterCaps += OnRegisterCaps;
            m_Scene.EventManager.OnDeregisterCaps += OnDeregisterCaps;
        }

        public virtual string Name
        {
            get { return "EventQueueGetModule"; }
        }

        public bool IsSharedModule
        {
            get { return false; }
        }

        public Type ReplaceableInterface
        {
            get { return null; }
        }

        #endregion

        protected void HandleDebugEq(string module, string[] args)
        {
            int debugLevel;

            if (!(args.Length == 3 && int.TryParse(args[2], out debugLevel)))
            {
                MainConsole.Instance.OutputFormat("Usage: debug eq [0|1]");
            }
            else
            {
                DebugLevel = debugLevel;
                MainConsole.Instance.OutputFormat(
                    "Set event queue debug level to {0} in {1}", DebugLevel, m_Scene.RegionInfo.RegionName);

                lock (queues)
                {
                    foreach (EventQueueGetRequestHandler handler in new List<EventQueueGetRequestHandler>(queues.Values))
                    {
                        handler.DebugLevel = debugLevel;
                    }
                }
            }
        }

        public void OnRegisterCaps(UUID agentID, Caps caps)
        {
            m_log.DebugFormat("[EVENTQUEUE]: Register caps for client {0} in region {1}", agentID, m_Scene.RegionInfo.RegionName);

            lock (queues)
            {
                EventQueueGetRequestHandler queue;
                if (queues.TryGetValue(agentID, out queue) == true)
                {
                    // shouldn't happen
                    m_log.ErrorFormat("[EVENTQUEUE]: OnRegisterCaps and an EQ already exists for client {0} in region {1}!", agentID, m_Scene.RegionInfo.RegionName);
                }
                else
                {
                    string capsUrl = "/CAPS/EQG/" + UUID.Random().ToString() + "/";
                    queue = new EventQueueGetRequestHandler("POST", capsUrl, agentID, caps, DebugLevel);
                    queues.Add(agentID, queue);
                }

                caps.RegisterHandler("EventQueueGet", queue);
            }
        }

        public void OnDeregisterCaps(UUID AgentID, Caps caps)
        {
            m_log.DebugFormat("[EVENTQUEUE]: Deregister caps for client {0} in region {1}", AgentID, m_Scene.RegionInfo.RegionName);

            lock (queues)
            {
                caps.DeregisterHandler("EventQueueGet"); 

                // If there is a posted request signal it.  We'll send a 404 in the handler
                EventQueueGetRequestHandler queue;
                if (queues.TryGetValue(AgentID, out queue) == true)
                {
                    queues.Remove(AgentID);
                    queue.DumpQueue();
                }
            }
        }

        #region IEventQueue Members

        public bool Enqueue(OSD ev, UUID avatarID)
        {
            return EnqueueWithPriority(ev, avatarID, false);
        }

        private bool EnqueueWithPriority(OSD ev, UUID avatarID, bool highPriority)
        {
            EventQueueGetRequestHandler queue = null;

            //m_log.DebugFormat("[EVENTQUEUE]: Enqueuing event for {0} in region {1}", avatarID, m_scene.RegionInfo.RegionName);
            lock (queues)
            {
                if (queues.TryGetValue(avatarID, out queue) != true)
                {
                    m_log.ErrorFormat("[EVENTQUEUE]: Could not enqueue request for {0}, queue for avatar not found", avatarID);
                    return (false);
                }
            }

            queue.Enqueue(ev, highPriority);
            return (true);
        }

        public void DisableSimulator(ulong handle, UUID avatarID)
        {
            OSD item = EventQueueHelper.DisableSimulator(handle);
            Enqueue(item, avatarID);
        }

        public virtual bool EnableSimulator(ulong handle, IPEndPoint endPoint, UUID avatarID)
        {
            OSD item = EventQueueHelper.EnableSimulator(handle, endPoint);
            return EnqueueWithPriority(item, avatarID, true);
        }

        public virtual bool EstablishAgentCommunication(UUID avatarID, IPEndPoint endPoint, string capsPath)
        {
            OSD item = EventQueueHelper.EstablishAgentCommunication(avatarID, endPoint.ToString(), capsPath);
            return EnqueueWithPriority(item, avatarID, true);
        }

        public virtual bool TeleportFinishEvent(ulong regionHandle, byte simAccess,
                                        IPEndPoint regionExternalEndPoint,
                                        uint locationID, uint flags, string capsURL,
                                        UUID avatarID)
        {
            OSD item = EventQueueHelper.TeleportFinishEvent(regionHandle, simAccess, regionExternalEndPoint,
                                                            locationID, flags, capsURL, avatarID);
            return EnqueueWithPriority(item, avatarID, true);
        }

        public virtual bool CrossRegion(ulong handle, Vector3 pos, Vector3 lookAt,
                                IPEndPoint newRegionExternalEndPoint,
                                string capsURL, UUID avatarID, UUID sessionID)
        {
            OSD item = EventQueueHelper.CrossRegion(handle, pos, lookAt, newRegionExternalEndPoint,
                                                    capsURL, avatarID, sessionID);
            return EnqueueWithPriority(item, avatarID, true);
        }

        public void ChatterboxInvitation(UUID sessionID, string sessionName,
                                         UUID fromAgent, string message, UUID toAgent, string fromName, byte dialog,
                                         uint timeStamp, bool offline, int parentEstateID, Vector3 position,
                                         uint ttl, UUID transactionID, bool fromGroup, byte[] binaryBucket)
        {
            OSD item = EventQueueHelper.ChatterboxInvitation(sessionID, sessionName, fromAgent, message, toAgent, fromName, dialog,
                                                             timeStamp, offline, parentEstateID, position, ttl, transactionID,
                                                             fromGroup, binaryBucket);
            Enqueue(item, toAgent);
            //m_log.InfoFormat("########### eq ChatterboxInvitation #############\n{0}", item);
        }

        public void ChatterBoxSessionAgentListUpdates(UUID sessionID, UUID fromAgent, UUID toAgent, bool canVoiceChat,
                                                      bool isModerator, bool textMute, byte dialog)
        {
            OSD item = EventQueueHelper.ChatterBoxSessionAgentListUpdates(sessionID, fromAgent, canVoiceChat,
                                                                          isModerator, textMute, dialog);
            Enqueue(item, toAgent);
            //m_log.InfoFormat("########### eq ChatterBoxSessionAgentListUpdates #############\n{0}", item);
        }

        public void ParcelProperties(ParcelPropertiesMessage parcelPropertiesMessage, UUID avatarID, int environmentVersion, bool allowEnvironmentOverride)
        {
            OSD item = EventQueueHelper.ParcelProperties(parcelPropertiesMessage, environmentVersion, allowEnvironmentOverride);
            Enqueue(item, avatarID);
        }

        public void GroupMembership(AgentGroupDataUpdatePacket groupUpdate, UUID avatarID)
        {
            OSD item = EventQueueHelper.GroupMembership(groupUpdate);
            Enqueue(item, avatarID);
        }

        public void ScriptRunning(UUID objectID, UUID itemID, bool running, bool mono, UUID avatarID)
        {
            OSD item = EventQueueHelper.ScriptRunningReplyEvent(objectID, itemID, running, mono);
            Enqueue(item, avatarID);
        }

        public void QueryReply(PlacesReplyPacket groupUpdate, UUID avatarID)
        {
            OSD item = EventQueueHelper.PlacesQuery(groupUpdate);
            Enqueue(item, avatarID);
        }

        public OSD BuildEvent(string eventName, OSD eventBody)
        {
            return EventQueueHelper.BuildEvent(eventName, eventBody);
        }

        public void PartPhysicsProperties(uint localID, byte physhapetype,
                        float density, float friction, float bounce, float gravmod, UUID avatarID)
        {
            OSD item = EventQueueHelper.PartPhysicsProperties(localID, physhapetype,
                        density, friction, bounce, gravmod);
            Enqueue(item, avatarID);
        }

        #endregion


        /// <summary>
        /// One agent's event-queue capability. The queue itself, with the last batch kept until the viewer's <c>ack</c> names its id, is <see cref="EventQueueBatches"/>; this
        /// class is the polls: it holds at most one waiting poll, answers it when an event comes or after 15 seconds with the 502 a viewer polls again on, and reads each
        /// poll's <c>ack</c> (ADR 0030 decision 10).
        /// </summary>
        protected class EventQueueGetRequestHandler : BaseRequestHandler, IAsyncRequestHandler
        {
            private object m_eqLock;
            private readonly UUID m_agentID;
            private readonly Caps m_Caps;
            private EventQueueBatches m_batches;
            private AsyncHttpRequest m_Request;
            private long m_loggedDrops;

            public EventQueueGetRequestHandler(string httpMethod, string path, UUID agentID, Caps caps, int debugLevel)
                : base(httpMethod, path, "EventQueueGetHandler", "AsyncRequest")
            {
                m_eqLock = new object();
                m_agentID = agentID;
                m_Caps = caps;
                // Where this queue's batch ids start (a viewer's ack of an id from a queue that is gone is told from one of this queue's by it): not a secret, but this module
                // mints capabilities and the guard keeps every pseudo-random source out of it.
                m_batches = new EventQueueBatches(System.Security.Cryptography.RandomNumberGenerator.GetInt32(30000000));
                DebugLevel = debugLevel;
            }

            /// <summary>The most bytes of a poll's body that are read: a real body is under 100 bytes and <see cref="ParseAck"/> reads none over 1 KiB, so no more is buffered than it would parse.</summary>
            internal const int MaxPollBytes = 1024;

            public int DebugLevel { get; set; }

            public bool isQueueValid
            {
                get { return (m_batches != null); }
            }

            /// <summary>The <c>ack</c> of a poll's body, <c>{ ack, done }</c> as LLSD XML; null when it has none or the body is not what a viewer sends. The body is never logged.</summary>
            internal static int? ParseAck(string body)
            {
                // A real body is under 100 bytes; anything large is not a viewer's poll and is not parsed.
                if (string.IsNullOrWhiteSpace(body) || body.Length > 1024)
                    return null;

                try
                {
                    OSDMap map = OSDParser.DeserializeLLSDXml(body) as OSDMap;
                    OSD ack;
                    if (map != null && map.TryGetValue("ack", out ack) && ack.Type == OSDType.Integer)
                        return ack.AsInteger();
                }
                catch (Exception)
                {
                    // not LLSD: a poll with no ack
                }

                return null;
            }

            private static Hashtable EmptyPollResponse()
            {
                /*
                ** The format of this response is important. If its not setup this way the client will
                ** stop polling for new events.  http://wiki.secondlife.com/wiki/EventQueueGet
                */
                Hashtable responsedata = new Hashtable();
                responsedata["int_response_code"] = 502;
                responsedata["content_type"] = "text/plain";
                responsedata["str_response_string"] = "Upstream error: ";
                responsedata["error_status_text"] = "Upstream error:";
                responsedata["http_protocol_version"] = "1.0";
                return responsedata;
            }

            private void TimeoutHandler(AsyncHttpRequest pRequest)
            {
                Hashtable eventsToSend = null;

                lock (m_eqLock)
                {
                    if (isQueueValid == false)
                        return;

                    if (m_Request == pRequest)
                    {
                        m_Request = null;
                        eventsToSend = GetEvents(pRequest);
                    }
                }

                if (eventsToSend != null)
                    pRequest.SendResponse(eventsToSend);
            }

            public void Handle(IHttpServer server, string path, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                AsyncHttpRequest replaced = null;
                AsyncHttpRequest eventQueueRequest =
                    new AsyncHttpRequest(server, httpRequest, httpResponse, m_agentID, TimeoutHandler, m_timeout, MaxPollBytes);
                int? ack = ParseAck(eventQueueRequest.RequestData["body"] as string);
                Hashtable responseToSend = null;

                lock (m_eqLock)
                {
                    if (!isQueueValid)
                    {
                        m_log.ErrorFormat("[EVENTQUEUE]: HandleRequest for {0} failed, isQueueValid == false", m_agentID);
                        m_Request = null;
                        return;
                    }

                    // The viewer says which batch it has: that one is done with, and anything older is sent again.
                    LogAck(m_batches.Acknowledge(ack));

                    // Only one poll waits. A viewer that polls again has lost the connection of the one before (its answer could not be read), so the older one is
                    // answered as a timeout instead of being left open.
                    replaced = m_Request;
                    m_Request = null;

                    if (m_batches.HasWork)
                        responseToSend = GetEvents(eventQueueRequest);
                    else
                        m_Request = eventQueueRequest;
                }

                if (replaced != null)
                    replaced.SendResponse(EmptyPollResponse());

                if (responseToSend != null)
                    eventQueueRequest.SendResponse(responseToSend);
            }

            /// <summary>What an ack changed, in the log: the agent, the region and counts, never an event, a capability URL or the poll's body.</summary>
            private void LogAck(EventQueueBatches.AckOutcome outcome)
            {
                if (outcome.BecameLegacy)
                {
                    m_log.WarnFormat(
                        "[EVENTQUEUE]: The viewer of {0} in region {1} has not acknowledged its first batch after {2} sends: it is taken for a client from before acks, so its batch goes out once more and no batch is kept for it until it acknowledges one",
                        m_agentID, m_Caps.RegionName, outcome.Sends);
                }
                else if (outcome.LegacyCleared)
                {
                    m_log.InfoFormat(
                        "[EVENTQUEUE]: The viewer of {0} in region {1} has acknowledged a batch: it is not from before acks, and batches are kept for it again",
                        m_agentID, m_Caps.RegionName);
                }

                if (outcome.AbandonedEvents > 0)
                {
                    m_log.WarnFormat(
                        "[EVENTQUEUE]: The region gave up on a batch of {2} event{3} for {0} in region {1} after {4} sends, none acknowledged: the viewer's polls are not being answered or acknowledged",
                        m_agentID, m_Caps.RegionName, outcome.AbandonedEvents, outcome.AbandonedEvents == 1 ? "" : "s", outcome.Sends);
                }
            }

            public void Enqueue(OSD ev, bool highPriority)
            {
                AsyncHttpRequest pendingRequest = null;
                Hashtable responseToSend = null;

                lock (m_eqLock)
                {
                    if (isQueueValid == false)
                    {
                        m_log.ErrorFormat("[EVENTQUEUE]: Unable to enqueue new event. isQueueValid == false");
                        return;
                    }

                    if (m_batches.Enqueue(ev, highPriority))
                    {
                        // A viewer that has stopped polling: say so once, then every thousand, never what was dropped.
                        if (m_loggedDrops == 0 || m_batches.DroppedPending - m_loggedDrops >= 1000)
                        {
                            m_loggedDrops = m_batches.DroppedPending;
                            m_log.WarnFormat(
                                "[EVENTQUEUE]: The queue for {0} in region {1} holds {2} events and the viewer is not taking them: the oldest are dropped ({3} so far)",
                                m_agentID, m_Caps.RegionName, m_batches.MaxPending, m_batches.DroppedPending);
                        }
                    }

                    if (m_Request != null)
                    {
                        pendingRequest = m_Request;
                        m_Request = null;
                        responseToSend = GetEvents(pendingRequest);
                    }
                }

                if (responseToSend != null)
                {
                    pendingRequest.SendResponse(responseToSend);
                }
            }

            public void DumpQueue()
            {
                AsyncHttpRequest pendingRequest = null;
                Hashtable responseToSend = null;

                lock (m_eqLock)
                {
                    if (isQueueValid == true)
                    {
                        m_batches.Clear();
                        m_batches = null;
                    }

                    // If a request is pending signal it.  The response handler will send a 404
                    if (m_Request != null)
                    {
                        pendingRequest = m_Request;
                        m_Request = null;
                        responseToSend = GetEvents(pendingRequest);
                    }
                }

                if (responseToSend != null)
                {
                    pendingRequest.SendResponse(responseToSend);
                }
            }

            public Hashtable GetEvents(AsyncHttpRequest pRequest)
            {
                Hashtable responsedata = new Hashtable();

                lock (m_eqLock) // should already be locked on entry to this function
                {
                    // If the queue is gone we're being cleaned up.  Send a 404
                    if (isQueueValid == false)
                    {
                        responsedata["int_response_code"] = 404;
                        responsedata["content_type"] = "text/plain";
                        responsedata["str_response_string"] = "Not Found";
                        responsedata["error_status_text"] = "Not Found";

                        return responsedata;
                    }

                    int id;
                    OSDArray array;
                    bool resent;
                    if (!m_batches.TryTake(out id, out array, out resent))
                    {
                        if (DebugLevel > 0)
                        {
                            m_log.DebugFormat(
                                "[EVENT QUEUE GET MODULE]: Eq TIMEOUT/502 to client {0} in region {1}",
                                m_agentID,
                                m_Caps.RegionName);
                        }

                        return EmptyPollResponse();
                    }

                    if (DebugLevel > 0)
                    {
                        foreach (OSD element in array)
                        {
                            OSDMap ev = element as OSDMap;
                            if (ev != null)
                            {
                                m_log.DebugFormat(
                                    "[EVENT QUEUE GET MODULE]: Eq {0} {1} to client {2} in region {3}",
                                    resent ? "OUT AGAIN" : "OUT", ev["message"], m_agentID, m_Caps.RegionName);
                            }
                        }
                    }

                    OSDMap events = new OSDMap();
                    events.Add("events", array);
                    events.Add("id", new OSDInteger(id));

                    responsedata["int_response_code"] = 200;
                    responsedata["content_type"] = "application/xml";
                    var eventData = OSDParser.SerializeLLSDXmlString(events);
                    responsedata["str_response_string"] = eventData;

                    //warn at 512kB of uncompressed data
                    const int WARN_THRESHOLD = 524288;
                    if (eventData.Length > WARN_THRESHOLD)
                    {
                        m_log.WarnFormat("[EVENTQUEUE]: Very large message being enqueued. Size: {0}, Items{1}. Contents: ",
                            eventData.Length, array.Count);

                        foreach (var e in array)
                        {
                            OSDMap evt = (OSDMap)e;
                            m_log.WarnFormat("[EVENTQUEUE]: {0}", evt["message"]);
                        }
                    }

                    return responsedata;
                }
            }
        }
    }
}
