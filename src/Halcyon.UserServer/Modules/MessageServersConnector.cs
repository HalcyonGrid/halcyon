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
using System.Threading;
using log4net;
using XmlRpcCore;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.Framework;

namespace Halcyon.Grid.UserServer.Modules
{
    public enum NotificationRequest : int
    {
        Login = 0,
        Logout = 1,
        Shutdown = 2
    }

    public struct PresenceNotification
    {
        public NotificationRequest request;
        public UUID agentID;
        public UUID sessionID;
        public UUID RegionID;
        public ulong regionhandle;
        public float positionX;
        public float positionY;
        public float positionZ;
        public string firstname;
        public string lastname;
    }

    /// <summary>An agent_location: <paramref name="sessionID"/> is the session the sending region named, or <see cref="UUID.Zero"/> when it named none (a 10.0.x region).</summary>
    public delegate void AgentLocationDelegate(UUID agentID, UUID regionID, ulong regionHandle, UUID sessionID);
    public delegate void AgentLeavingDelegate(UUID agentID, UUID regionID, ulong regionHandle);
    public delegate void RegionStartupDelegate(UUID regionID);
    public delegate void RegionShutdownDelegate(UUID regionID);


    public class MessageServersConnector
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The messaging servers that registered, in the grid's shared store or in this process (handoff brief 35 stage 3).</summary>
        private readonly MessageServerRegistry m_registry;

        private BaseHttpServer m_httpServer;

        /// <summary>The most notices that wait for the notice thread; beyond it the oldest are dropped (presence is best effort and a message server that does not keep up must not grow this without bound).</summary>
        public const int MaxPendingNotices = 1000;

        private readonly NoticeQueue m_NotifyQueue = new NoticeQueue(MaxPendingNotices);

        private sealed class NoticeQueue
        {
            private readonly Queue<PresenceNotification> m_queue = new Queue<PresenceNotification>();
            private readonly object m_sync = new object();
            private readonly int m_max;
            private long m_lastDropLogged = long.MinValue;
            private long m_dropped;

            public NoticeQueue(int max)
            {
                m_max = max;
            }

            public int Count
            {
                get { lock (m_sync) return m_queue.Count; }
            }

            public void Enqueue(PresenceNotification notice)
            {
                long toLog = 0;
                lock (m_sync)
                {
                    while (m_queue.Count >= m_max)
                    {
                        m_queue.Dequeue();
                        m_dropped++;
                    }
                    m_queue.Enqueue(notice);
                    Monitor.Pulse(m_sync);

                    long now = Environment.TickCount64;
                    if (m_dropped > 0 && (m_lastDropLogged == long.MinValue || now - m_lastDropLogged >= 60000))
                    {
                        m_lastDropLogged = now;
                        toLog = m_dropped;
                        m_dropped = 0;
                    }
                }

                if (toLog > 0)
                    m_log.WarnFormat("[MSGCONNECTOR]: More than {0} presence notices are waiting for the message servers, which are not keeping up: {1} of the oldest were dropped. Logged once a minute.", m_max, toLog);
            }

            public PresenceNotification Dequeue()
            {
                lock (m_sync)
                {
                    while (m_queue.Count == 0)
                        Monitor.Wait(m_sync);
                    return m_queue.Dequeue();
                }
            }
        }

        Thread m_NotifyThread;

        private IGridServiceCore m_core;

        public event AgentLocationDelegate OnAgentLocation;
        public event AgentLeavingDelegate OnAgentLeaving;
        public event RegionStartupDelegate OnRegionStartup;
        public event RegionShutdownDelegate OnRegionShutdown;

        public MessageServersConnector(MessageServerRegistry registry)
        {
            m_registry = registry ?? throw new ArgumentNullException(nameof(registry));
        }

        public void Initialize(IGridServiceCore core)
        {
            m_core = core;
            m_core.RegisterInterface<MessageServersConnector>(this);
            m_NotifyThread = new Thread(new ThreadStart(NotifyQueueRunner));
            // The process ends with Environment.Exit; a thread that is not a background one would also keep a test host alive.
            m_NotifyThread.IsBackground = true;
            m_NotifyThread.Start();
        }

        public void PostInitialize()
        {
        }

        public void RegisterHandlers(BaseHttpServer httpServer)
        {
            m_httpServer = httpServer;

            m_httpServer.AddXmlRPCHandler("region_startup", RegionStartup);
            m_httpServer.AddXmlRPCHandler("region_shutdown", RegionShutdown);    
            m_httpServer.AddXmlRPCHandler("agent_location", AgentLocation);
            m_httpServer.AddXmlRPCHandler("agent_leaving", AgentLeaving);

            // New Style
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("region_startup"), RegionStartup));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("region_shutdown"), RegionShutdown));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("agent_location"), AgentLocation));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("agent_leaving"), AgentLeaving));

            // Message Server ---> User Server
            m_httpServer.AddXmlRPCHandler("register_messageserver", XmlRPCRegisterMessageServer);
            m_httpServer.AddXmlRPCHandler("agent_change_region", XmlRPCUserMovedtoRegion);
            m_httpServer.AddXmlRPCHandler("deregister_messageserver", XmlRPCDeRegisterMessageServer);

            // New Style
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("register_messageserver"), XmlRPCRegisterMessageServer));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("agent_change_region"), XmlRPCUserMovedtoRegion));
            m_httpServer.AddStreamHandler(new XmlRpcStreamHandler("POST", Util.XmlRpcRequestPrefix("deregister_messageserver"), XmlRPCDeRegisterMessageServer));
        }

        public XmlRpcResponse XmlRPCRegisterMessageServer(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];
            Hashtable responseData = new Hashtable();

            if (requestData.Contains("uri"))
            {
                // What a caller sent is data, not a promise of the types: a value that is not text is a registration that is not acceptable.
                MessageServerInfo m = new MessageServerInfo();
                m.URI = requestData["uri"] as string;
                m.sendkey = requestData["sendkey"] as string;
                m.recvkey = requestData["recvkey"] as string;

                if (String.IsNullOrEmpty(m.sendkey) || String.IsNullOrEmpty(m.recvkey))
                {
                    // user_recv_key is the one setting that supplies both keys: say which one is empty (an empty XML-RPC string arrives as null).
                    m_log.Warn("[MSGCONNECTOR]: A message server registered with an empty key and was refused.");
                    responseData["error"] = "The message server's user_recv_key is empty; set it in MessagingServer_Config.xml to the key the user server and it share.";
                    response.Value = responseData;
                    return response;
                }

                // No "responsestring" unless the registration is in the registry: the messaging server counts that as a failure and
                // registers again at its next renewal (every minute).
                switch (m_registry.Register(m))
                {
                    case RegistryOutcome.Done:
                        responseData["responsestring"] = "TRUE";
                        break;
                    case RegistryOutcome.Invalid:
                        responseData["error"] = "The registration is not acceptable.";
                        break;
                    default:
                        responseData["error"] = "The registry of message servers is unavailable.";
                        break;
                }
                response.Value = responseData;
            }
            return response;
        }
        public XmlRpcResponse XmlRPCDeRegisterMessageServer(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];
            Hashtable responseData = new Hashtable();

            if (requestData.Contains("uri"))
            {
                switch (m_registry.Deregister(requestData["uri"] as string))
                {
                    case RegistryOutcome.Done:
                        responseData["responsestring"] = "TRUE";
                        break;
                    case RegistryOutcome.Invalid:
                        responseData["error"] = "The deregistration is not acceptable.";
                        break;
                    default:
                        // The lease ends the registration within the lease time.
                        responseData["error"] = "The registry of message servers is unavailable.";
                        break;
                }
                response.Value = responseData;
            }
            return response;
        }
        public XmlRpcResponse XmlRPCUserMovedtoRegion(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            XmlRpcResponse response = new XmlRpcResponse();
            Hashtable requestData = (Hashtable)request.Params[0];
            Hashtable responseData = new Hashtable();

            if (requestData.Contains("fromuri"))
            {
                // string sURI = (string)requestData["fromuri"];
                // string sagentID = (string)requestData["agentid"];
                // string ssessionID = (string)requestData["sessionid"];
                // string scurrentRegionID = (string)requestData["regionid"];
                // string sregionhandle = (string)requestData["regionhandle"];
                // string scurrentpos = (string)requestData["currentpos"];
                //Vector3.TryParse((string)reader["currentPos"], out retval.currentPos);
                // TODO: Okay now raise event so the user server can pass this data to the Usermanager

                responseData["responsestring"] = "TRUE";
                response.Value = responseData;
            }
            return response;
        }

        public void TellMessageServersAboutUser(UUID agentID, UUID sessionID, UUID RegionID,
                                                ulong regionhandle, float positionX, float positionY,
                                                float positionZ, string firstname, string lastname)
        {
            PresenceNotification notification = new PresenceNotification();

            notification.request = NotificationRequest.Login;
            notification.agentID = agentID;
            notification.sessionID = sessionID;
            notification.RegionID = RegionID;
            notification.regionhandle = regionhandle;
            notification.positionX = positionX;
            notification.positionY = positionY;
            notification.positionZ = positionZ;
            notification.firstname = firstname;
            notification.lastname = lastname;

            m_NotifyQueue.Enqueue(notification);
        }

        private void TellMessageServersAboutUserInternal(UUID agentID, UUID sessionID, UUID RegionID,
                                                ulong regionhandle, float positionX, float positionY,
                                                float positionZ, string firstname, string lastname)
        {
            // The list is the registry's, so a login handled by any copy reaches every registered messaging server (docs/scaling.md); no address is logged.
            IReadOnlyList<MessageServerInfo> servers = m_registry.Current();
            int told = 0;
            foreach (MessageServerInfo serv in servers)
            {
                if (NotifyMessageServerAboutUser(serv, agentID, sessionID, RegionID,
                                                regionhandle, positionX, positionY, positionZ,
                                                firstname, lastname))
                    told++;
            }
            if (servers.Count > 0)
                m_log.InfoFormat("[MSGCONNECTOR]: Login notice sent to {0} of {1} registered message servers", told, servers.Count);
        }

        private void TellMessageServersAboutUserLogoffInternal(UUID agentID)
        {
            IReadOnlyList<MessageServerInfo> servers = m_registry.Current();
            int told = 0;
            foreach (MessageServerInfo serv in servers)
            {
                if (NotifyMessageServerAboutUserLogoff(serv, agentID))
                    told++;
            }
            if (servers.Count > 0)
                m_log.InfoFormat("[MSGCONNECTOR]: Logoff notice sent to {0} of {1} registered message servers", told, servers.Count);
        }

        private void TellMessageServersAboutRegionShutdownInternal(UUID regionID)
        {
            IReadOnlyList<MessageServerInfo> servers = m_registry.Current();
            int told = 0;
            foreach (MessageServerInfo serv in servers)
            {
                if (NotifyMessageServerAboutRegionShutdown(serv, regionID))
                    told++;
            }
            if (servers.Count > 0)
                m_log.InfoFormat("[MSGCONNECTOR]: Region-down notice sent to {0} of {1} registered message servers", told, servers.Count);
        }

        public void TellMessageServersAboutUserLogoff(UUID agentID)
        {
            PresenceNotification notification = new PresenceNotification();

            notification.request = NotificationRequest.Logout;
            notification.agentID = agentID;

            m_NotifyQueue.Enqueue(notification);
        }

        public void TellMessageServersAboutRegionShutdown(UUID regionID)
        {
            PresenceNotification notification = new PresenceNotification();

            notification.request = NotificationRequest.Shutdown;
            notification.RegionID = regionID;

            m_NotifyQueue.Enqueue(notification);
        }

        private bool NotifyMessageServerAboutUserLogoff(MessageServerInfo serv, UUID agentID)
        {
            Hashtable reqparams = new Hashtable();
            reqparams["sendkey"] = serv.sendkey;
            reqparams["agentid"] = agentID.ToString();
            List<object> SendParams = new List<object>();
            SendParams.Add(reqparams);

            string methodName = "logout_of_simulator";
            XmlRpcRequest GridReq = new XmlRpcRequest(methodName, SendParams);
            try
            {
                GridReq.Send(MessageServerRules.CallUri(serv.URI, methodName), 6000);
                return true;
            }
            catch (WebException)
            {
                m_log.Warn("[MSGCONNECTOR]: Unable to notify Message Server about log out.  Other users might still think this user is online");
                return false;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                WarnOddFailure(e);
                return false;
            }
        }

        private bool NotifyMessageServerAboutRegionShutdown(MessageServerInfo serv, UUID regionID)
        {
            Hashtable reqparams = new Hashtable();
            reqparams["sendkey"] = serv.sendkey;
            reqparams["regionid"] = regionID.ToString();
            List<object> SendParams = new List<object>();
            SendParams.Add(reqparams);

            string methodName = "process_region_shutdown";
            XmlRpcRequest GridReq = new XmlRpcRequest(methodName, SendParams);

            try
            {
                GridReq.Send(MessageServerRules.CallUri(serv.URI, methodName), 6000);
                return true;
            }
            catch (WebException)
            {
                m_log.Warn("[MSGCONNECTOR]: Unable to notify Message Server about region shutdown.");
                return false;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                WarnOddFailure(e);
                return false;
            }
        }

        private bool NotifyMessageServerAboutUser(MessageServerInfo serv,
                                                    UUID agentID, UUID sessionID, UUID RegionID,
                                                    ulong regionhandle, float positionX, float positionY, float positionZ,
                                                    string firstname, string lastname)
        {
            Hashtable reqparams = new Hashtable();
            reqparams["sendkey"] = serv.sendkey;
            reqparams["agentid"] = agentID.ToString();
            reqparams["sessionid"] = sessionID.ToString();
            reqparams["regionid"] = RegionID.ToString();
            reqparams["regionhandle"] = regionhandle.ToString();
            reqparams["positionx"] = positionX.ToString();
            reqparams["positiony"] = positionY.ToString();
            reqparams["positionz"] = positionZ.ToString();
            reqparams["firstname"] = firstname;
            reqparams["lastname"] = lastname;

            //reqparams["position"] = Position.ToString();

            List<object> SendParams = new List<object>();
            SendParams.Add(reqparams);

            string methodName = "login_to_simulator";
            XmlRpcRequest GridReq = new XmlRpcRequest(methodName, SendParams);

            try
            {
                GridReq.Send(MessageServerRules.CallUri(serv.URI, methodName), 6000);
                return true;
            }
            catch (WebException)
            {
                m_log.Warn("[MSGCONNECTOR]: Unable to notify Message Server about login.  Presence might be borked for this user");
                return false;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                WarnOddFailure(e);
                return false;
            }
        }

        /// <summary>Notices waiting to be sent.</summary>
        internal int PendingNotices
        {
            get { return m_NotifyQueue.Count; }
        }

        private long m_lastOddFailureLogged = long.MinValue;

        /// <summary>
        /// A send failed in a way a messaging server's own mistake or a bad registration can cause and that is not a connection failure (a reply that is not XML, an address
        /// that cannot be called). One warning a minute, the exception's type and never its message, which can quote the address; never the address or a key.
        /// </summary>
        private void WarnOddFailure(Exception e)
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref m_lastOddFailureLogged);
            if (last != long.MinValue && now - last < 60000)
                return;
            Interlocked.Exchange(ref m_lastOddFailureLogged, now);
            m_log.WarnFormat("[MSGCONNECTOR]: A notice to a registered message server failed ({0}); the other message servers were told. This is logged once a minute.", e.GetType().Name);
        }

        private void NotifyQueueRunner()
        {
            while (true)
            {
                PresenceNotification presence = m_NotifyQueue.Dequeue();

                try
                {
                    Deliver(presence);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    // Nothing a notice does may end this thread: it is a foreground thread, and one that dies takes the process with it.
                    WarnOddFailure(e);
                }
            }
        }

        private void Deliver(PresenceNotification presence)
        {
            if (presence.request == NotificationRequest.Shutdown)
            {
                TellMessageServersAboutRegionShutdownInternal(presence.RegionID);
            }

            if (presence.request == NotificationRequest.Login)
            {
                TellMessageServersAboutUserInternal(presence.agentID,
                        presence.sessionID, presence.RegionID,
                        presence.regionhandle, presence.positionX,
                        presence.positionY, presence.positionZ,
                        presence.firstname, presence.lastname);
            }

            if (presence.request == NotificationRequest.Logout)
            {
                TellMessageServersAboutUserLogoffInternal(presence.agentID);
            }
        }

        public XmlRpcResponse RegionStartup(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            Hashtable requestData = (Hashtable)request.Params[0];
            Hashtable result = new Hashtable();

            UUID regionID;
            if (UUID.TryParse((string)requestData["RegionUUID"], out regionID))
            {
                if (OnRegionStartup != null)
                    OnRegionStartup(regionID);

                result["responsestring"] = "TRUE";
            }

            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = result;
            return response;
        }

        public XmlRpcResponse RegionShutdown(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            Hashtable requestData = (Hashtable)request.Params[0];
            Hashtable result = new Hashtable();

            UUID regionID;
            if (UUID.TryParse((string)requestData["RegionUUID"], out regionID))
            {
                if (OnRegionShutdown != null)
                    OnRegionShutdown(regionID);

                result["responsestring"] = "TRUE";
            }

            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = result;
            return response;
        }

        public XmlRpcResponse AgentLocation(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            Hashtable requestData = (Hashtable)request.Params[0];
            Hashtable result = new Hashtable();

            UUID agentID;
            UUID regionID;
            ulong regionHandle;
            if (UUID.TryParse((string)requestData["AgentID"], out agentID) && UUID.TryParse((string)requestData["RegionUUID"], out regionID) && ulong.TryParse((string)requestData["RegionHandle"], out regionHandle))
            {
                // SessionID is optional (a 10.1 region sends it, a 10.0.x region does not): the session whose location it is, or none and then the one the user server reads. A SessionID that is no id is no session
                // either, and then nothing is written: taking it for "none" would write whatever session the row has now, which is what naming a session is there to prevent.
                UUID session = UUID.Zero;
                if (requestData.Contains("SessionID") && !UUID.TryParse(Convert.ToString(requestData["SessionID"]), out session))
                {
                    m_log.WarnFormat("[AGENT LOCATION]: the location of {0} named a session that is not an id: nothing was written", agentID);
                }
                else
                {
                    if (OnAgentLocation != null)
                        OnAgentLocation(agentID, regionID, regionHandle, session);

                    result["responsestring"] = "TRUE";
                }
            }

            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = result;
            return response;
        }

        public XmlRpcResponse AgentLeaving(XmlRpcRequest request, IPEndPoint remoteClient)
        {
            // Check IP Endpoint Access
            if (!TrustManager.Instance.IsTrustedPeer(remoteClient))
                return (Util.CreateTrustManagerAccessDeniedResponse()); 
            
            Hashtable requestData = (Hashtable)request.Params[0];
            Hashtable result = new Hashtable();

            UUID agentID;
            UUID regionID;
            ulong regionHandle;
            if (UUID.TryParse((string)requestData["AgentID"], out agentID) && UUID.TryParse((string)requestData["RegionUUID"], out regionID) && ulong.TryParse((string)requestData["RegionHandle"], out regionHandle))
            {
                if (OnAgentLeaving != null)
                    OnAgentLeaving(agentID, regionID, regionHandle);

                result["responsestring"] = "TRUE";
            }

            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = result;
            return response;
        }
    }
}
