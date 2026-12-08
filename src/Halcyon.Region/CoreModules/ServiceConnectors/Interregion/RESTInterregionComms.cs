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
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using System.Threading.Tasks;

namespace Halcyon.Region.CoreModules.ServiceConnectors.Interregion
{
    public class RESTInterregionComms : IRegionModule, IInterregionCommsOut
    {
        private bool initialized = false;
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected bool m_enabled = false;
        protected Scene m_aScene;
        // RESTInterregionComms does not care about local regions; it delegates that to the Local module
        protected LocalInterregionComms m_localBackend;

        protected CommunicationsManager m_commsManager;

        protected RegionToRegionClient m_regionClient;

        protected IPAddress m_thisIP;

        private string _gridSendKey;

        #region IRegionModule

        public void Initialize_Unittest(Scene scene)
        {
            _gridSendKey = "key";
            InitOnce(scene);
            // The handlers act on the scenes the local backend holds (Initialize does this through InitEach).
            m_localBackend.Init(scene);
        }


        public virtual void Initialize(Scene scene, IConfigSource config)
        {
            if (!initialized)
            {
                initialized = true;

                IConfig netConfig = config.Configs["Network"];

                if (netConfig != null)
                {
                    _gridSendKey = netConfig.GetString("grid_send_key");
                }


                IConfig startupConfig = config.Configs["Communications"];
                if (startupConfig != null && startupConfig.GetString("InterregionComms", "RESTComms") == "RESTComms")
                {
                    m_log.Info("[REST COMMS]: Enabling InterregionComms RESTComms module");
                    m_enabled = true;

                    InitOnce(scene);
                }
            }

            if (!m_enabled)
                return;

            InitEach(scene);

        }

        public virtual void PostInitialize()
        {
            if (m_enabled)
                AddHTTPHandlers();
        }

        public virtual void Close()
        {
        }

        public virtual string Name
        {
            get { return "RESTInterregionCommsModule"; }
        }

        public virtual bool IsSharedModule
        {
            get { return true; }
        }

        protected virtual void InitEach(Scene scene)
        {
            m_localBackend.Init(scene);
            scene.RegisterModuleInterface<IInterregionCommsOut>(this);
        }

        protected virtual void InitOnce(Scene scene)
        {
            m_localBackend = new LocalInterregionComms();
            m_commsManager = scene.CommsManager;
            m_aScene = scene;
            m_regionClient = new RegionToRegionClient(m_aScene, _gridSendKey);
            m_thisIP = Util.GetHostFromDNS(scene.RegionInfo.ExternalHostName);
        }

        protected virtual void AddHTTPHandlers()
        {
            // The grid key and the body bound are checked by the server from the headers, before the body of a /agent/ call is read (handoff brief 64 stage a);
            // the handlers check the key again themselves (they are public, and tests call them directly).
            m_aScene.CommsManager.HttpServer.AddHTTPHandler("/agent/", AgentHandler, Guard(InterregionBounds.AgentBytes));
            // There is no /object/ any more (handoff brief 64 stage b): its XML object rez and its "rez this inventory item as an attachment" call had no sender in this repository, and with the grid
            // key they rezzed any object, owner, permissions and scripts of the caller's choosing. Every sender uses /object2/.

            //new handlers for the Thoosa/protobuf creation messages: each checks the key before it touches the body, and reads no more than its bound
            m_aScene.CommsManager.HttpServer.AddStreamHandler(new BinaryStreamHandler("POST", "/object2/", DoObject2Post));
            m_aScene.CommsManager.HttpServer.AddStreamHandler(new BinaryStreamHandler("DELETE", "/object2/", DoObject2Delete));
            m_aScene.CommsManager.HttpServer.AddStreamHandler(new BinaryStreamHandler("PUT", "/object2/", DoObject2Put));
            m_aScene.CommsManager.HttpServer.AddStreamHandler(new BinaryStreamHandler("POST", "/agent2/", DoAgent2Post));
            m_aScene.CommsManager.HttpServer.AddStreamHandler(new BinaryStreamHandler("PUT", "/agent2/", DoAgent2Put));
            m_aScene.CommsManager.HttpServer.AddStreamHandler(new BinaryStreamHandler("GET", "/agent2/", DoWaitScenePresence));
            m_aScene.CommsManager.HttpServer.AddStreamHandler(new BinaryStreamHandler("DELETE", "/agent2/", DoAgent2Delete));
        }

        /// <summary>
        /// A call to a neighbour's cached address was refused (nothing is listening there: the region moved to another process or port, or is down). If that address is still the one remembered, and the grid
        /// server gave it more than a few seconds ago, it is dropped. Whatever was dropped, the region's address is asked for again (an answer from the cache costs nothing: another call that was refused a
        /// moment before may have replaced the address already, and this call must still be repeated at the new one) and returned when it is a different one. Null when there is nothing to retry: the grid
        /// knows no such region, or still says the address that was refused.
        /// </summary>
        private RegionInfo AddressAfterRefusal(ulong regionHandle, RegionInfo refusedAt)
        {
            IGridServices grid = m_commsManager.GridService;
            grid.ForgetRefusedRegionAddress(regionHandle, refusedAt.ExternalHostName, refusedAt.HttpPort);

            RegionInfo fresh = grid.RequestNeighbourInfo(regionHandle);
            if (fresh == null || (fresh.ExternalHostName == refusedAt.ExternalHostName && fresh.HttpPort == refusedAt.HttpPort))
                return null;

            m_log.InfoFormat("[REST COMMS]: Region {0} is no longer at {1}:{2}: now at {3}:{4}", regionHandle, refusedAt.ExternalHostName, refusedAt.HttpPort, fresh.ExternalHostName, fresh.HttpPort);
            return fresh;
        }

        private HttpHandlerGuard Guard(long maxBytes)
        {
            return new HttpHandlerGuard { Authorize = headers => Util.CheckHttpAuthorization(_gridSendKey, headers), MaxRequestBytes = maxBytes };
        }

        /// <summary>For tests: registers the handlers on the scene's HTTP server without enabling the module (<c>Initialize</c> does that from the configuration).</summary>
        public void AddHTTPHandlers_Unittest()
        {
            AddHTTPHandlers();
        }

        #endregion /* IRegionModule */

        #region IInterregionComms

        /**
         * Agent-related communications 
         */

        public bool SendCreateChildAgent(ulong regionHandle, AgentCircuitData aCircuit, bool authorize, out string reason)
        {
            int createChildStart = Environment.TickCount;
            // authorize is always false from here.  Anyone calling the REST version (not local version) directly is doing it for a child agent.
            authorize = false;

            try
            {
                // Try local first
                if (m_localBackend.SendCreateChildAgent(regionHandle, aCircuit, authorize, out reason))
                    return true;

                // else do the remote thing
                if (!m_localBackend.IsLocalRegion(regionHandle))
                {
                    RegionInfo regInfo = m_commsManager.GridService.RequestNeighbourInfo(regionHandle);
                    if (regInfo != null)
                    {
                        bool created = m_regionClient.DoCreateChildAgentCall(regInfo, aCircuit, "None", out reason, out bool refused);
                        if (refused && (regInfo = AddressAfterRefusal(regionHandle, regInfo)) != null)
                            created = m_regionClient.DoCreateChildAgentCall(regInfo, aCircuit, "None", out reason);   // nothing reached the old address, so the create is made once, at the new one
                        return created;
                    }
                    else
                    {
                        reason = "Region not found";
                        m_log.Warn("[REST COMMS]: Region not found " + regionHandle.ToString());
                    }
                }
                return false;
            }
            finally
            {
                m_log.DebugFormat("[REST COMM] SendCreateChildAgent: {0} ms", Environment.TickCount - createChildStart);
            }
        }

        public async Task<Tuple<bool, string>> SendCreateRemoteChildAgentAsync(SimpleRegionInfo regionInfo, AgentCircuitData aCircuit)
        {
            if (regionInfo == null)
                throw new ArgumentNullException("regionInfo cannot be null");

            return await m_regionClient.DoCreateChildAgentCallAsync(regionInfo, aCircuit);
        }

        public bool SendChildAgentUpdate(ulong regionHandle, AgentData cAgentData)
        {
            int childAgentUpdateStart = Environment.TickCount;
            try
            {
                // Try local first
                if (m_localBackend.SendChildAgentUpdate(regionHandle, cAgentData))
                    return true;

                // else do the remote thing
                if (!m_localBackend.IsLocalRegion(regionHandle))
                {
                    RegionInfo regInfo = m_commsManager.GridService.RequestNeighbourInfo(regionHandle);
                    if (regInfo != null)
                    {
                        bool updated = m_regionClient.DoChildAgentUpdateCall(regInfo, cAgentData, out bool refused);
                        if (refused && (regInfo = AddressAfterRefusal(regionHandle, regInfo)) != null)
                            updated = m_regionClient.DoChildAgentUpdateCall(regInfo, cAgentData);   // an update repeats harmlessly, and nothing reached the old address
                        return updated;
                    }
                    //else
                    //    m_log.Warn("[REST COMMS]: Region not found " + regionHandle);
                }
                return false;
            }
            finally
            {
                m_log.DebugFormat("[REST COMM] SendCreateChildAgent: {0} ms", Environment.TickCount - childAgentUpdateStart);
            }
        }

        public bool SendChildAgentUpdate(ulong regionHandle, AgentPosition cAgentData)
        {
            // Try local first
            if (m_localBackend.SendChildAgentUpdate(regionHandle, cAgentData))
                return true;

            // else do the remote thing
            if (!m_localBackend.IsLocalRegion(regionHandle))
            {
                RegionInfo regInfo = m_commsManager.GridService.RequestNeighbourInfo(regionHandle);
                if (regInfo != null)
                {
                    bool updated = m_regionClient.DoChildAgentUpdateCall(regInfo, cAgentData, out bool refused);
                    if (refused && (regInfo = AddressAfterRefusal(regionHandle, regInfo)) != null)
                        updated = m_regionClient.DoChildAgentUpdateCall(regInfo, cAgentData);   // an update repeats harmlessly, and nothing reached the old address
                    return updated;
                }
                else
                    m_log.Warn("[REST COMMS]: Region not found " + regionHandle);
            }
            return false;

        }

        public bool SendReleaseAgent(ulong regionHandle, UUID id, string uri)
        {
            // Try local first
            if (m_localBackend.SendReleaseAgent(regionHandle, id, uri))
                return true;

            // else do the remote thing, at the address the scene resolved: none means the departing region is not one the grid registered
            if (String.IsNullOrEmpty(uri))
            {
                m_log.WarnFormat("[REST COMMS]: Not releasing agent {0}: region {1} is not one this region can resolve", id, regionHandle);
                return false;
            }
            return m_regionClient.DoReleaseAgentCall(regionHandle, id, uri);
        }


        public bool SendCloseAgent(ulong regionHandle, UUID id)
        {
            // Try local first
            if (m_localBackend.SendCloseAgent(regionHandle, id))
                return true;

            // else do the remote thing
            if (!m_localBackend.IsLocalRegion(regionHandle))
            {
                RegionInfo regInfo = m_commsManager.GridService.RequestNeighbourInfo(regionHandle);
                if (regInfo != null)
                {
                    bool closed = m_regionClient.DoCloseAgentCall(regInfo, id, out bool refused);
                    if (refused && (regInfo = AddressAfterRefusal(regionHandle, regInfo)) != null)
                        closed = m_regionClient.DoCloseAgentCall(regInfo, id);   // a close repeats harmlessly (a second one finds nothing), and nothing reached the old address
                    return closed;
                }
                //else
                //    m_log.Warn("[REST COMMS]: Region not found " + regionHandle);
            }
            return false;
        }

        /**
         * Object-related communications 
         */
        static long m_nonceID = 0;
        private long NextNonceID()
        {
            if (m_nonceID == 0)
            {
                var buffer = new byte[sizeof(Int64)];
                Util.RandomClass.NextBytes(buffer);
                m_nonceID = BitConverter.ToInt64(buffer, 0);
            }

            return System.Threading.Interlocked.Increment(ref m_nonceID);
        }

        public bool SendCreateObject(ulong regionHandle, SceneObjectGroup sog, List<UUID> avatars, bool isLocalCall, Vector3 posInOtherRegion,
            bool isAttachment, HeldRiderCarriage heldRiders = null)
        {
            int createObjectStart = Environment.TickCount;

            try
            {
                // Try local first
                if (m_localBackend.SendCreateObject(regionHandle, sog, avatars, true, posInOtherRegion, isAttachment, heldRiders))
                {
                    //m_log.Debug("[REST COMMS]: LocalBackEnd SendCreateObject succeeded");
                    return true;
                }

                // else do the remote thing
                if (!m_localBackend.IsLocalRegion(regionHandle))
                {
                    RegionInfo regInfo = m_commsManager.GridService.RequestNeighbourInfo(regionHandle);
                    if (regInfo != null)
                    {
                        var engine = ProviderRegistry.Instance.Get<ISerializationEngine>();
                        byte[] sogBytes = engine.SceneObjectSerializer.SerializeGroupToBytes(sog, SerializationFlags.SerializePhysicsShapes);   // no bytecode: the receiving region compiles the script from its asset (handoff brief 64 stage b, item 5)

                        long nonceID = NextNonceID();

                        RegionClient.CreateObject2Ret ret = m_regionClient.DoCreateObject2Call(regInfo, sog.UUID, sogBytes, true, posInOtherRegion, isAttachment, nonceID, avatars, out bool refused, out bool forwarding, sog.MillisecondsInTransit, heldRiders);

                        // A crossing is not repeated here: it has its own nonce, rollback and timing, and the caller owns what a failed one means. The old address is only forgotten,
                        // so that the next crossing (and the cancel below, which a refused address cannot receive) asks the grid server.
                        if (refused)
                            m_commsManager.GridService.ForgetRefusedRegionAddress(regionHandle, regInfo.ExternalHostName, regInfo.HttpPort);

                        if (ret == RegionClient.CreateObject2Ret.Ok)
                        {
                            // The region entered has the object. Its scripts are unloaded here when the object is deleted, and what they do with their requests and with what reaches them from then on
                            // depends on this: forwarded to a region that said it takes them, dropped and cancelled for a region that said nothing (a region of the previous minor), as before (handoff brief 109 Part 2).
                            sog.ScriptCrossing = forwarding ? new ScriptCrossing(regInfo, sog.UUID, nonceID) : ScriptCrossing.NotForwarded;
                            if (!forwarding && !isAttachment && m_log.IsDebugEnabled)
                                m_log.DebugFormat("[CROSSING]: {0} the region entered does not take forwarded script events (a region of the previous minor): what reaches the scripts here from now on is dropped", sog.UUID);
                            return true;
                        }

                        // create failed, make sure the other side didn't get it late and create one
                        // we could check for a soecific range of "ret" here, representing the timeout
                        if (ret != RegionClient.CreateObject2Ret.AccessDenied)
                            m_regionClient.DoDeleteObject2Call(regInfo, sog.UUID, nonceID);
                    }
                }
                return false;
            }
            finally
            {
                m_log.DebugFormat("[REST COMM] SendCreateObject: {0} ms", Environment.TickCount - createObjectStart);
            }
        }

        public bool SendUpdateEstateInfo(UUID regionID)
        {
            // Try local first
            if (m_localBackend.SendUpdateEstateInfo(regionID))
                return true;

            RegionInfo regInfo = m_commsManager.GridService.RequestNeighbourInfo(regionID);
            // else do the remote thing
            if (regInfo != null)
                return m_regionClient.SendUpdateEstateInfo(regInfo);
            return false;
        }

        #endregion /* IInterregionComms */

        #region Incoming calls from remote instances

        /**
         * Agent-related incoming calls
         */

        public Hashtable AgentHandler(Hashtable request)
        {
            Hashtable responsedata = new Hashtable();
            Hashtable headers = (Hashtable)request["headers"];

            if (!Util.CheckHttpAuthorization(_gridSendKey, headers))
            {
                m_log.WarnFormat("[REST COMMS]: /agent/ communication from untrusted peer {0}", headers["remote_addr"]);
                responsedata["int_response_code"] = 401;
                responsedata["str_response_string"] = "false";

                return responsedata;
            }

            // Skip reporting of PUTs, because moving avatars generate a constant stream.
            // If we later want these for other cases, we should check if the "uri" starts with "/agent/" and eliminate only those.
            string method = (string)request["http-method"];
            if (method != "PUT")
                m_log.DebugFormat("[REST COMMS]: {0} type={1} uri={2}", method, request["content-type"], request["uri"]);

            responsedata["content_type"] = "text/html";

            UUID agentID;
            string action;
            ulong regionHandle;
            if (!GetParams((string)request["uri"], out agentID, out regionHandle, out action))
            {
                m_log.InfoFormat("[REST COMMS]: Invalid parameters for agent message {0}", request["uri"]);
                responsedata["int_response_code"] = 404;
                responsedata["str_response_string"] = "false";

                return responsedata;
            }

            // Next, let's parse the verb
            if (method.Equals("PUT"))
            {
                DoAgentPut(request, responsedata);
                return responsedata;
            }
            else if (method.Equals("POST"))
            {
                DoAgentPost(request, responsedata, agentID);
                return responsedata;
            }
            else if (method.Equals("DELETE"))
            {
                DoAgentDelete(request, responsedata, agentID, action, regionHandle);
                return responsedata;
            }
            else
            {
                m_log.InfoFormat("[REST COMMS]: method {0} not supported in agent message", method);
                responsedata["int_response_code"] = 404;
                responsedata["str_response_string"] = "false";

                return responsedata;
            }

        }

        protected virtual void DoAgentPost(Hashtable request, Hashtable responsedata, UUID id)
        {
            OSDMap args = RegionClient.GetOSDMap((string)request["body"]);
            if (args == null)
            {
                responsedata["int_response_code"] = 400;
                responsedata["str_response_string"] = "false";
                return;
            }

            // retrieve the regionhandle
            ulong regionhandle = 0;
            bool authorize = false;
            if (args.ContainsKey("destination_handle"))
                UInt64.TryParse(args["destination_handle"].AsString(), out regionhandle);
            if (args.ContainsKey("authorize_user")) // not implemented on the sending side yet
                bool.TryParse(args["authorize_user"].AsString(), out authorize);

            AgentCircuitData aCircuit = new AgentCircuitData();
            try
            {
                aCircuit.UnpackAgentCircuitData(args);
            }
            catch (Exception ex)
            {
                m_log.InfoFormat("[REST COMMS]: exception on unpacking ChildCreate message {0}", ex.Message);
                return;
            }

            OSDMap resp = new OSDMap(2);
            string reason = String.Empty;

            // What the circuit says about groups is the sender's word, and the receiving region reads the avatar's groups from the groups service itself (handoff brief 64 stage b, item 2).
            aCircuit.GroupPowers = null;

            // The session must be the one the user server minted: asked of the user server before anything is registered (a cached confirmation costs nothing). A child agent carries the same session.
            bool result = false;
            Scene scene = m_localBackend.GetScene(regionhandle);
            if (scene != null && !scene.AuthenticateUser(aCircuit, out reason))
            {
                m_log.WarnFormat("[REST COMMS]: /agent/ arrival of {0} refused: the user server does not confirm the session", aCircuit.AgentID);
            }
            else
            {
                // This is the meaning of POST agent
                result = m_localBackend.SendCreateChildAgent(regionhandle, aCircuit, authorize, out reason);
            }

            resp["reason"] = OSD.FromString(reason);
            resp["success"] = OSD.FromBoolean(result);

            // TODO: add reason if not String.Empty?
            responsedata["int_response_code"] = 200;
            responsedata["str_response_string"] = OSDParser.SerializeJsonString(resp);
        }

        protected virtual void DoAgentPut(Hashtable request, Hashtable responsedata)
        {
            OSDMap args = RegionClient.GetOSDMap((string)request["body"]);
            if (args == null)
            {
                responsedata["int_response_code"] = 400;
                responsedata["str_response_string"] = "false";
                return;
            }

            // retrieve the regionhandle
            ulong regionhandle = 0;
            if (args.ContainsKey("destination_handle"))
                UInt64.TryParse(args["destination_handle"].AsString(), out regionhandle);

            string messageType;
            if (args.ContainsKey("message_type"))
                messageType = args["message_type"].AsString();
            else
            {
                m_log.Warn("[REST COMMS]: Agent Put Message Type not found. ");
                messageType = "AgentData";
            }

            bool result = true;
            if ("AgentData".Equals(messageType))
            {
                AgentData agent = new AgentData();
                try
                {
                    agent.Unpack(args);
                }
                catch (Exception ex)
                {
                    m_log.InfoFormat("[REST COMMS]: exception on unpacking ChildAgentUpdate message {0}", ex.Message);
                    return;
                }

                //agent.Dump();
                // This is one of the meanings of PUT agent
                result = m_localBackend.SendChildAgentUpdate(regionhandle, agent);

            }
            else if ("AgentPosition".Equals(messageType))
            {
                AgentPosition agent = new AgentPosition();
                try
                {
                    agent.Unpack(args);
                }
                catch (Exception ex)
                {
                    m_log.InfoFormat("[REST COMMS]: exception on unpacking ChildAgentUpdate message {0}", ex.Message);
                    return;
                }
                //agent.Dump();
                // This is one of the meanings of PUT agent
                result = m_localBackend.SendChildAgentUpdate(regionhandle, agent);

            }

            responsedata["int_response_code"] = 200;
            responsedata["str_response_string"] = result.ToString();
        }

        protected virtual void DoAgentDelete(Hashtable request, Hashtable responsedata, UUID id, string action, ulong regionHandle)
        {
            //m_log.Debug(" >>> DoDelete action:" + action + "; regionHandle:" + regionHandle);
            
            if (action.Equals("release"))
                m_localBackend.SendReleaseAgent(regionHandle, id, String.Empty);
            else if (m_localBackend.CloseAgentFromRemote(regionHandle, id) == Scene.RemoteCloseResult.Refused)
            {
                // A region closes a child agent it holds; it never closes a root agent because another region said so (a forged call was a kick).
                responsedata["int_response_code"] = 403;
                responsedata["str_response_string"] = "false";
                return;
            }

            responsedata["int_response_code"] = 200;
            responsedata["str_response_string"] = "Halcyon agent " + id.ToString();

            m_log.Debug("[REST COMMS]: Agent Deleted.");
        }

        private long GetNonceID(NameValueCollection headers)
        {
            try
            {
                string nonceStr = headers["x-nonce-id"];
                if (!String.IsNullOrEmpty(nonceStr))
                    return Convert.ToInt64(nonceStr);
            }
            catch(Exception)
            {
            }
            return 0;
        }

        private readonly PendingCrossingStore _pendingCrossings = new PendingCrossingStore();

        /// <summary>What this region remembers of object crossings so that a sender can cancel one (see <see cref="PendingCrossingStore"/>). Public for the tests.</summary>
        public PendingCrossingStore PendingCrossings
        {
            get { return _pendingCrossings; }
        }

        protected virtual string DoObject2Post(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (!Util.CheckHttpAuthorization(_gridSendKey, httpRequest.Headers))
            {
                m_log.WarnFormat("[REST COMMS]: /object2/ communication from untrusted peer {0}", httpRequest.RemoteIPEndPoint.Address.ToString());
                httpResponse.StatusCode = 401;
                return "Untrusted";
            }

            //m_log.Debug(" >> " + request["http-method"] + " " + request["content-type"] + " uri=" + request["uri"]);

            UUID objectID;
            string action;
            ulong regionHandle;
            if (!GetParams(path, out objectID, out regionHandle, out action))
            {
                m_log.InfoFormat("[REST COMMS]: Invalid parameters for object message {0}", path);
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            byte[] body;
            if (!InterregionBounds.TryRead(request, httpRequest, InterregionBounds.Object2Bytes, out body))
            {
                httpResponse.StatusCode = 413;
                return "Too large";
            }

            ObjectPostMessage message;
            try
            {
                message = ProtoBuf.Serializer.Deserialize<ObjectPostMessage>(new MemoryStream(body));
            }
            catch (Exception ex)
            {
                m_log.InfoFormat("[REST COMMS]: object message from {0} could not be read: {1}", httpRequest.RemoteIPEndPoint.Address, ex.Message);
                httpResponse.StatusCode = 400;
                return "Invalid Request";
            }

            if (message == null)
            {
                httpResponse.StatusCode = 400;
                return "Invalid Request";
            }

            // System.Threading.Thread.Sleep(16000);

            //used for interpolation
            ulong createTime = Util.GetLongTickCount();
            SceneObjectGroup sog = null;
            long nonceID = GetNonceID(httpRequest.Headers);
            try
            {
                var engine = ProviderRegistry.Instance.Get<ISerializationEngine>();
                // The number of parts is checked on the serialised form, before any part is built (handoff brief 64 stage b, item 5).
                sog = engine.SceneObjectSerializer.DeserializeGroupFromBytes(message.Sog, RemoteObjectRules.MaxParts);
                sog.TimeReceived = createTime;
                // How long the sender had the object's scripts stopped when it wrote the message; this region adds its own time from here to the scripts' load (handoff brief 109).
                sog.ScriptsStoppedByCrossing = Halcyon.Region.Framework.CrossingStop.From(message.SuspendedMilliseconds, System.Diagnostics.Stopwatch.GetTimestamp());
                sog.NonceID = nonceID;
            }
            catch (InvalidDataException ex)
            {
                m_log.WarnFormat("[REST COMMS]: object message from {0} refused: {1}", httpRequest.RemoteIPEndPoint.Address, ex.Message);
                httpResponse.StatusCode = 400;
                return "Invalid Request";
            }
            catch (Exception ex)
            {
                // The exception goes to the log; the caller is told only that the object could not be read (handoff brief 64 stage a).
                m_log.InfoFormat("[REST COMMS]: exception on deserializing scene object {0}", ex);
                httpResponse.StatusCode = 500;
                return "Error";
            }

            // The compiled scripts the sender attached are never run: the script is loaded from its asset and compiled here.
            RemoteObjectRules.DropWireBytecode(sog);
            string structureProblem = RemoteObjectRules.CheckStructure(sog);
            if (structureProblem != null)
            {
                m_log.WarnFormat("[REST COMMS]: object message from {0} refused: {1}", httpRequest.RemoteIPEndPoint.Address, structureProblem);
                httpResponse.StatusCode = 400;
                return "Invalid Request";
            }

            if (sog.IsAttachment)
            {
                // No region sends an attachment through this route (an avatar's attachments travel in its child agent update, where each is checked against the avatar); one here would be worn by
                // whoever owns it and written into that avatar's stored appearance. Refused before it is built into the scene or recorded for a later delete.
                m_log.WarnFormat("[REST COMMS]: /object2/ create from {0} refused: the object is an attachment", httpRequest.RemoteIPEndPoint.Address);
                httpResponse.StatusCode = 400;
                return "Invalid Request";
            }

            if (sog.UUID != objectID)
            {
                // The sender names the object it sends in the path as well: a body that is another object is not one the sender made.
                m_log.WarnFormat("[REST COMMS]: /object2/ create from {0}: the object in the body is not the one in the path", httpRequest.RemoteIPEndPoint.Address);
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            PendingCrossingStore.CreateDecision decision = _pendingCrossings.BeginCreate(regionHandle, nonceID, sog.UUID);
            if (decision == PendingCrossingStore.CreateDecision.Cancelled)
            {
                // The sender gave up on this create and said so before it got here.
                httpResponse.StatusCode = 204;
                return "No Content";
            }

            if (decision == PendingCrossingStore.CreateDecision.Refused)
            {
                // The store is full of creates under way: this one is turned away rather than pushing a crossing already under way out of the record.
                m_log.WarnFormat("[REST COMMS]: /object2/ create from {0} refused: {1} crossings are already being handled", httpRequest.RemoteIPEndPoint.Address, PendingCrossingStore.Capacity);
                httpResponse.StatusCode = 503;
                return "Busy";
            }

            if (message.Pos.HasValue)
            {
                sog.OriginalEnteringScenePosition = sog.AbsolutePosition;
                sog.AbsolutePosition = Util.GetValidRegionXYZ(message.Pos.Value);
            }

            List<UUID> avatarIDs = new List<UUID>();
            if (message.Avatars == null)
                sog.AvatarsToExpect = message.NumAvatars;
            else
            {
                sog.AvatarsToExpect = message.Avatars.Length;
                foreach (Guid id in message.Avatars)
                    avatarIDs.Add(new UUID(id));
            }

            // The held riders of the vehicle (ADR 0048 point 3): an entry that does not read is not taken; the ones the region takes are said in the answer's header.
            HeldRiderCarriage heldRiders = null;
            if (message.HeldRiders != null && message.HeldRiders.Count > 0)
            {
                heldRiders = new HeldRiderCarriage();
                foreach (HeldRiderMessage held in message.HeldRiders.Take(HeldRules.PerRegion))
                {
                    HeldRiderEntry entry = HeldRiderEntry.FromMessage(held);
                    if (entry != null)
                        heldRiders.Entries.Add(entry);
                }
            }

            // This is the meaning of POST object
            bool result = false;
            try
            {
                result = m_localBackend.SendCreateObject(regionHandle, sog, avatarIDs, false, message.Pos.HasValue ? message.Pos.Value : Vector3.Zero, message.Pos.HasValue, heldRiders);
            }
            finally
            {
                if (_pendingCrossings.CompleteCreate(regionHandle, nonceID, sog.UUID, result))
                {
                    // The sender cancelled while this was being rezzed.
                    m_localBackend.SendDeleteObject(regionHandle, sog.UUID, nonceID);
                    result = false;
                }
            }

            if (result && message.SuspendedMilliseconds.HasValue && !sog.IsAttachment && m_log.IsDebugEnabled)
            {
                // The object's transit time, measured without a clock between the regions (handoff brief 63c-0, docs/crossings.md): the sender's milliseconds from the suspend of its physics to this message,
                // and this region's from the receipt (createTime, the start of the interpolation) to the object being in the scene. The object's id and the numbers only.
                m_log.DebugFormat(System.Globalization.CultureInfo.InvariantCulture, "[CROSSING]: {0} object transit: {1:0.0} ms from the suspend to the send, {2:0.0} ms from the receipt to the add",
                    sog.UUID, message.SuspendedMilliseconds.Value, Util.GetLongTickCount() - createTime);
            }

            if (result)
            {
                httpResponse.StatusCode = 200;

                // The answer's status and body are as they always were; a region that will take the events that reach the object's scripts in the region left says so in a header that names this crossing, which a
                // region of the previous minor never sends (ADR 0047 point 7): without it the region left drops them, and cancels the scripts' requests, as it did. A window is opened for each script first, so that
                // the first message the sender makes after this answer is taken. No nonce, or no room for the windows, is no acknowledgement.
                Scene entered = m_localBackend.GetScene(regionHandle);
                if (entered != null && entered.OpenScriptForwardWindows(sog.UUID, nonceID, ScriptItemIds(sog)))
                    httpResponse.AddHeader(ScriptForwarding.AcknowledgementHeader, nonceID.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (heldRiders != null && heldRiders.Taken.Count > 0)
                    httpResponse.AddHeader(HeldRiderWire.ConfirmationHeader, String.Join(",", heldRiders.Taken.Select(id => id.ToString())));
                if (heldRiders != null && heldRiders.Paths.Count > 0)
                    httpResponse.AddHeader(HeldRiderWire.PathsHeader, String.Join(",", heldRiders.Paths.Select(p => p.Key + "=" + p.Value)));
            }
            else
            {
                httpResponse.StatusCode = 500;
            }
            
            return result.ToString();
        }

        /// <summary>The item ids of the scripts of an object (every part's inventory), whether or not they are loaded yet.</summary>
        internal static List<UUID> ScriptItemIds(SceneObjectGroup group)
        {
            List<UUID> items = new List<UUID>();
            group.ForEachPart(part =>
            {
                foreach (TaskInventoryItem script in part.Inventory.GetScripts())
                    items.Add(script.ItemID);
            });
            return items;
        }

        /// <summary>
        /// <c>PUT /object2/&lt;object id&gt;/&lt;region handle&gt;/scriptevents</c> (handoff brief 109 Part 2, ADR 0045 point 8): the events that reached one script of an object that crossed here, forwarded by the region the object left.
        /// Built as the forwarded controls' route is. The grid key is checked from the headers before anything is read (<c>401</c>, the body never read); the body is read only up to
        /// <see cref="InterregionBounds.ScriptEventsBytes"/> (<c>413</c> unread when more); the region must be one of this process (<c>421</c>) and the body a message (<c>400</c>). Everything else is checked in
        /// <see cref="Scene.IncomingForwardedScriptEvents"/>: the answer is its outcome's status and one fixed word, and never anything of the message. A region of the previous minor has no <c>PUT</c> route here and
        /// is never sent one: nothing is forwarded to a region that did not acknowledge the crossing.
        /// </summary>
        protected virtual string DoObject2Put(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (!Util.CheckHttpAuthorization(_gridSendKey, httpRequest.Headers))
            {
                m_log.WarnFormat("[REST COMMS]: /object2/ communication from untrusted peer {0}", httpRequest.RemoteIPEndPoint.Address.ToString());
                httpResponse.StatusCode = ScriptForwardOutcomes.StatusOf(ScriptForwardOutcome.BadKey);
                return ScriptForwardOutcomes.WordOf(ScriptForwardOutcome.BadKey);
            }

            if (!GetParams(path, out UUID objectId, out ulong regionHandle, out string action) || !string.Equals(action, ScriptForwarding.ScriptEventsAction, StringComparison.Ordinal))
            {
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            Scene scene = m_localBackend.GetScene(regionHandle);
            if (scene == null)
            {
                httpResponse.StatusCode = ScriptForwardOutcomes.StatusOf(ScriptForwardOutcome.NotHere);
                return ScriptForwardOutcomes.WordOf(ScriptForwardOutcome.NotHere);
            }

            ScriptForwardOutcome outcome;
            if (!InterregionBounds.TryRead(request, httpRequest, InterregionBounds.ScriptEventsBytes, out byte[] body))
            {
                outcome = ScriptForwardOutcome.TooLarge;
            }
            else
            {
                // Only a body that does not read is the sender's: 400. Anything this region throws in taking a message that read well is its own failure (500).
                ScriptEventsForwardMessage message;
                try
                {
                    message = ProtoBuf.Serializer.Deserialize<ScriptEventsForwardMessage>(new MemoryStream(body));
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    message = null;
                }

                if (message == null)
                {
                    outcome = ScriptForwardOutcome.Malformed;
                }
                else
                {
                    try
                    {
                        outcome = scene.IncomingForwardedScriptEvents(objectId, message);
                    }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        m_log.WarnFormat("[REST COMMS]: taking forwarded script events of object {0} failed ({1})", objectId, ex.GetType().Name);
                        outcome = ScriptForwardOutcome.Failed;
                    }
                }
            }

            httpResponse.StatusCode = ScriptForwardOutcomes.StatusOf(outcome);
            return ScriptForwardOutcomes.WordOf(outcome);
        }

        protected virtual string DoObject2Delete(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (!Util.CheckHttpAuthorization(_gridSendKey, httpRequest.Headers))
            {
                m_log.WarnFormat("[REST COMMS]: /object2/ communication from untrusted peer {0}", httpRequest.RemoteIPEndPoint.Address.ToString());
                httpResponse.StatusCode = 401;
                return "Untrusted";
            }

            //m_log.Debug(" >> " + request["http-method"] + " " + request["content-type"] + " uri=" + request["uri"]);

            UUID objectId;
            string action;
            ulong regionHandle;
            if (!GetParams(path, out objectId, out regionHandle, out action) || !m_localBackend.IsLocalRegion(regionHandle))
            {
                m_log.InfoFormat("[REST COMMS]: Invalid parameters for object message {0}", path);
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            // Only an object a crossing with this nonce brought in is deleted (or cancelled before it arrives): never another object of the region (handoff brief 64 stage b).
            long nonceID = GetNonceID(httpRequest.Headers);
            switch (_pendingCrossings.RequestDelete(regionHandle, nonceID, objectId, m_localBackend.HasObject(regionHandle, objectId)))
            {
                case PendingCrossingStore.DeleteDecision.DeleteObject:
                    // This is the meaning of DELETE object
                    bool result = m_localBackend.SendDeleteObject(regionHandle, objectId, nonceID);
                    httpResponse.StatusCode = result ? 200 : 404;
                    return result.ToString();

                case PendingCrossingStore.DeleteDecision.CancelInFlight:
                    httpResponse.StatusCode = 200;
                    return "True";

                case PendingCrossingStore.DeleteDecision.Recorded:
                    // The create has not arrived: its late arrival is refused (the sender's reply for this is 404, as it always was).
                    httpResponse.StatusCode = 404;
                    return "False";

                default:
                    m_log.WarnFormat("[REST COMMS]: /object2/ delete from {0} refused: no crossing of that object with that nonce is pending", httpRequest.RemoteIPEndPoint.Address);
                    httpResponse.StatusCode = 403;
                    return "Refused";
            }
        }

        private string DoAgent2Put(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (! Util.CheckHttpAuthorization(_gridSendKey, httpRequest.Headers))
            {
                m_log.WarnFormat("[REST COMMS]: /agent2/ communication from untrusted peer {0}", httpRequest.RemoteIPEndPoint.Address.ToString());
                if (IsControlsPath(path, out UUID _, out ulong untrustedHandle))
                    m_localBackend.GetScene(untrustedHandle)?.StatsReporter?.Measurements.ControlsCounted(ControlsDirection.Received, ControlsOutcome.BadKey);
                httpResponse.StatusCode = 401;
                return "Untrusted";
            }

            UUID agentId;
            ulong regionHandle;
            string action;
            
            if (!GetParams(path, out agentId, out regionHandle, out action))
            {
                m_log.InfoFormat("[REST COMMS]: Invalid parameters for agent message {0}", path);
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            if (string.Equals(action, AuthorityEpoch.ControlsAction, StringComparison.Ordinal))
                return DoAgent2Controls(request, agentId, regionHandle, httpRequest, httpResponse);

            ulong createdOn = Util.GetLongTickCount();
            byte[] body;
            if (!InterregionBounds.TryRead(request, httpRequest, InterregionBounds.Agent2Bytes, out body))
            {
                httpResponse.StatusCode = 413;
                return "Too large";
            }

            AgentPutMessage message;
            try
            {
                message = ProtoBuf.Serializer.Deserialize<AgentPutMessage>(new MemoryStream(body));
            }
            catch (Exception ex)
            {
                m_log.InfoFormat("[REST COMMS]: agent message from {0} could not be read: {1}", httpRequest.RemoteIPEndPoint.Address, ex.Message);
                httpResponse.StatusCode = 400;
                return "Invalid Request";
            }

            if (message == null)
            {
                httpResponse.StatusCode = 400;
                return "Invalid Request";
            }

            //CAU2 is the meaning of PUT 
            var agentData = message.ToAgentData();
            agentData.AgentDataCreatedOn = createdOn; //used to calculate interpolation values
            ChildAgentUpdate2Response status = m_localBackend.SendChildAgentUpdate2(m_localBackend.GetRegion(regionHandle), agentData);
            bool result = (status == ChildAgentUpdate2Response.Ok);
            switch (status) 
            {
                case ChildAgentUpdate2Response.Ok:
                    httpResponse.StatusCode = 200;
                    // The answer's status and body are as they always were; a region that took the epoch says so in a header a region of the previous minor ignores (ADR 0047 point 7).
                    if (agentData.AuthorityEpochTaken && agentData.AuthorityEpoch != 0)
                        httpResponse.AddHeader(AuthorityEpoch.AcknowledgementHeader, agentData.AuthorityEpoch.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case ChildAgentUpdate2Response.AccessDenied:
                    httpResponse.StatusCode = 403;
                    break;
                default:
                    httpResponse.StatusCode = 500;
                    break;
            }
            return result.ToString();
        }

        /// <summary>
        /// <c>POST /agent2/&lt;agent id&gt;/&lt;region handle&gt;/held</c> (ADR 0048 point 12): the entry of an avatar on foot whose viewer is late, held, which crosses on alone. What it checks, <b>in this order</b>: the grid key from
        /// the headers before anything else (<c>401</c>, the body never read); the path (<c>400</c>); the target is a region of this process (<c>421</c>); the body bound <see cref="InterregionBounds.HeldAvatarBytes"/> (<c>413</c>,
        /// refused unread); the body is an entry with no seat for the agent the path names (<c>400</c>); then <see cref="Scene.IncomingHeldAvatar"/>'s own checks. The answer is <c>200</c>, one word and, when the region
        /// took the avatar, the agent's id in <see cref="HeldRiderWire.ConfirmationHeader"/>; nothing of the avatar is said otherwise.
        /// </summary>
        private string DoAgent2Post(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            httpResponse.AddHeader(HeldRiderWire.RouteHeader, "1");   // on every answer, the key's refusal included: a sender that probes knows this region has the route (nothing of any agent is said)

            if (!Util.CheckHttpAuthorization(_gridSendKey, httpRequest.Headers))
            {
                m_log.WarnFormat("[REST COMMS]: /agent2/ communication from untrusted peer {0}", httpRequest.RemoteIPEndPoint.Address.ToString());
                httpResponse.StatusCode = 401;
                return "Untrusted";
            }

            if (!GetParams(path, out UUID agentId, out ulong regionHandle, out string action) || !string.Equals(action, AuthorityEpoch.HeldAction, StringComparison.Ordinal) || path.Trim('/').Split('/').Length != 4)
            {
                m_log.InfoFormat("[REST COMMS]: Invalid parameters for agent message {0}", path);
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            Scene scene = m_localBackend.GetScene(regionHandle);
            if (scene == null)
            {
                httpResponse.StatusCode = 421;
                return "Not here";
            }

            ulong createdOn = Util.GetLongTickCount();
            if (!InterregionBounds.TryRead(request, httpRequest, InterregionBounds.HeldAvatarBytes, out byte[] body))
            {
                httpResponse.StatusCode = 413;
                return "Too large";
            }

            HeldRiderEntry entry;
            try
            {
                entry = HeldRiderEntry.FromMessage(ProtoBuf.Serializer.Deserialize<HeldRiderMessage>(new MemoryStream(body)), standing: true);
            }
            catch (Exception ex)
            {
                m_log.InfoFormat("[REST COMMS]: a held avatar message from {0} could not be read: {1}", httpRequest.RemoteIPEndPoint.Address, ex.GetType().Name);
                entry = null;
            }
            if (entry == null || entry.AgentId != agentId)
            {
                httpResponse.StatusCode = 400;
                return "Invalid Request";
            }
            entry.State.AgentDataCreatedOn = createdOn;   // what the interpolation of the arrival counts from, as for an agent update

            try
            {
                bool taken = scene.IncomingHeldAvatar(entry, out string capsPath);
                httpResponse.StatusCode = 200;
                if (!taken)
                    return "refused";
                httpResponse.AddHeader(HeldRiderWire.ConfirmationHeader, entry.AgentId.ToString());
                if (!String.IsNullOrEmpty(capsPath))
                    httpResponse.AddHeader(HeldRiderWire.PathsHeader, entry.AgentId + "=" + capsPath);
                return "taken";
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                m_log.WarnFormat("[REST COMMS]: taking the held avatar {0} failed ({1})", agentId, ex.GetType().Name);
                httpResponse.StatusCode = 500;
                return "Failed";
            }
        }

        private static bool IsControlsPath(string path, out UUID agentId, out ulong regionHandle)
        {
            agentId = UUID.Zero;
            regionHandle = 0;
            return GetParams(path, out agentId, out regionHandle, out string action) && string.Equals(action, AuthorityEpoch.ControlsAction, StringComparison.Ordinal);
        }

        /// <summary>
        /// <c>PUT /agent2/&lt;agent id&gt;/&lt;region handle&gt;/controls</c> (ADR 0045 points 3, 4 and 8, handoff brief 63c-2): the viewer's controls, forwarded by the region the avatar crossed out of. The grid key has been checked from
        /// the headers; the body is read only up to <see cref="InterregionBounds.ControlsBytes"/> (<c>413</c> unread when more) and is a protobuf message with no position, velocity or force in it. Everything else
        /// the region entered checks is in <see cref="Scene.IncomingForwardedControls"/>; the answer is its outcome's status and one word, and never anything of the message.
        /// </summary>
        private string DoAgent2Controls(Stream request, UUID agentId, ulong regionHandle, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            Scene scene = m_localBackend.GetScene(regionHandle);
            if (scene == null)
            {
                httpResponse.StatusCode = 421;
                return "Not here";
            }

            byte[] body;
            if (!InterregionBounds.TryRead(request, httpRequest, InterregionBounds.ControlsBytes, out body))
            {
                scene.StatsReporter?.Measurements.ControlsCounted(ControlsDirection.Received, ControlsOutcome.TooLarge);
                httpResponse.StatusCode = 413;
                return "Too large";
            }

            // Only a body that does not read is the sender's: 400. Anything this region throws in taking a message that read well is its own failure (500, counted as its own outcome), never hidden as a bad body.
            ControlsForwardMessage message;
            try
            {
                message = ProtoBuf.Serializer.Deserialize<ControlsForwardMessage>(new MemoryStream(body));
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                message = null;
            }

            ControlsOutcome outcome;
            if (message == null)
            {
                outcome = ControlsOutcome.Malformed;
                scene.StatsReporter?.Measurements.ControlsCounted(ControlsDirection.Received, outcome);
            }
            else
            {
                try
                {
                    outcome = scene.IncomingForwardedControls(agentId, message);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    m_log.WarnFormat("[REST COMMS]: taking forwarded controls of {0} failed ({1})", agentId, ex.GetType().Name);
                    outcome = ControlsOutcome.Failed;
                    scene.StatsReporter?.Measurements.ControlsCounted(ControlsDirection.Received, outcome);
                }
            }

            httpResponse.StatusCode = ControlsOutcomes.StatusOf(outcome);
            return ControlsOutcomes.WordOf(outcome);
        }

        /// <summary>
        /// <c>DELETE /agent2/&lt;agent id&gt;/&lt;region handle&gt;/crossing/&lt;sender&gt;/&lt;chain&gt;/&lt;epoch&gt;</c> (ADR 0045 point 6, handoff brief 63c-3): the region an avatar left cancels the crossing. Like the controls route, this
        /// stream handler has no <c>HttpHandlerGuard</c>: it checks the key from the headers itself before anything else, bounds the body by <see cref="InterregionBounds.CrossingBytes"/>, and leaves the
        /// sender (a region the grid has registered, equal to the sender recorded for that epoch) to <see cref="Scene.IncomingCrossingCancel"/>. Nothing is recorded for a call that fails a check.
        /// </summary>
        private string DoAgent2Delete(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (!Util.CheckHttpAuthorization(_gridSendKey, httpRequest.Headers))
            {
                m_log.WarnFormat("[REST COMMS]: /agent2/ communication from untrusted peer {0}", httpRequest.RemoteIPEndPoint.Address.ToString());
                CountRefusedCrossingCall(CrossingMessageKind.Cancel, path);
                httpResponse.StatusCode = 401;
                return "Untrusted";
            }

            if (!GetParams(path, out UUID agentId, out ulong regionHandle, out string action) || !string.Equals(action, AuthorityEpoch.CrossingAction, StringComparison.Ordinal))
            {
                m_log.InfoFormat("[REST COMMS]: Invalid parameters for agent message {0}", path);
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            return DoAgent2Crossing(CrossingMessageKind.Cancel, request, path, agentId, regionHandle, httpRequest, httpResponse);
        }

        /// <summary>The cancel or the query of a crossing, once the key is checked: the bound, the path's shape, then the scene's own checks. The answer is its status and one word.</summary>
        private string DoAgent2Crossing(CrossingMessageKind kind, Stream request, string path, UUID agentId, ulong regionHandle, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            Scene scene = m_localBackend.GetScene(regionHandle);
            if (scene == null)
            {
                httpResponse.StatusCode = 421;
                return "Not here";
            }

            if (!InterregionBounds.TryRead(request, httpRequest, InterregionBounds.CrossingBytes, out byte[] _))
            {
                scene.StatsReporter?.Measurements.AuthorityMessageCounted(kind, ControlsDirection.Received, CrossingAnswer.Refused);
                httpResponse.StatusCode = 413;
                return "Too large";
            }

            if (!TryGetCrossingParams(path, out ulong sender, out ulong chain, out uint epoch))
            {
                scene.StatsReporter?.Measurements.AuthorityMessageCounted(kind, ControlsDirection.Received, CrossingAnswer.Refused);
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            CrossingAnswer answer;
            try
            {
                answer = kind == CrossingMessageKind.Cancel ? scene.IncomingCrossingCancel(agentId, sender, chain, epoch) : scene.IncomingCrossingQuery(agentId, sender, chain, epoch);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                m_log.WarnFormat("[REST COMMS]: taking a crossing {0} of {1} failed ({2})", CrossingAuthorityNames.Of(kind), agentId, ex.GetType().Name);
                httpResponse.StatusCode = 500;
                return "Failed";
            }

            httpResponse.StatusCode = CrossingAuthorityNames.StatusOf(answer);
            return CrossingAuthorityNames.WordOf(answer);
        }

        /// <summary>The three numbers after <c>crossing</c> in the path (sender, chain, epoch), and nothing else after them.</summary>
        private static bool TryGetCrossingParams(string path, out ulong sender, out ulong chain, out uint epoch)
        {
            sender = 0;
            chain = 0;
            epoch = 0;
            string[] parts = path.Trim('/').Split('/');
            return parts.Length == 7
                && ulong.TryParse(parts[4], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out sender)
                && ulong.TryParse(parts[5], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out chain)
                && uint.TryParse(parts[6], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out epoch);
        }

        private void CountRefusedCrossingCall(CrossingMessageKind kind, string path)
        {
            if (GetParams(path, out UUID _, out ulong handle, out string action) && string.Equals(action, AuthorityEpoch.CrossingAction, StringComparison.Ordinal))
                m_localBackend.GetScene(handle)?.StatsReporter?.Measurements.AuthorityMessageCounted(kind, ControlsDirection.Received, CrossingAnswer.Refused);
        }

        /// <summary>
        /// <c>GET /agent2/&lt;agent id&gt;/&lt;region handle&gt;/rider/&lt;session id&gt;</c> (ADR 0048 point 4): where is this rider, or does this region hold it. The grid key has been checked from the headers, before anything is read. The path
        /// names the session, which must be the one this region holds or points on for; the answer is <c>200</c> and one line (<see cref="RiderAnswer.ToBody"/>), never anything of the avatar. A body is bounded and ignored.
        /// </summary>
        private string DoAgent2Rider(Stream request, string path, UUID agentId, ulong regionHandle, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            Scene scene = m_localBackend.GetScene(regionHandle);
            if (scene == null)
            {
                httpResponse.StatusCode = 421;
                return "Not here";
            }

            if (!InterregionBounds.TryRead(request, httpRequest, InterregionBounds.CrossingBytes, out byte[] _))
            {
                httpResponse.StatusCode = 413;
                return "Too large";
            }

            string[] parts = path.Trim('/').Split('/');
            if (parts.Length != 5 || !UUID.TryParse(parts[4], out UUID sessionId) || sessionId == UUID.Zero)
            {
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            int hops = 0;
            string header = httpRequest.Headers[AuthorityEpoch.RiderHopsHeader];
            if (!string.IsNullOrEmpty(header) && (!int.TryParse(header, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out hops) || hops > 1000))
            {
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            try
            {
                RiderAnswer answer = scene.IncomingRiderQuery(agentId, sessionId, hops);
                httpResponse.StatusCode = 200;
                return answer.ToBody();
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                m_log.WarnFormat("[REST COMMS]: answering a rider query of {0} failed ({1})", agentId, ex.GetType().Name);
                httpResponse.StatusCode = 500;
                return "Failed";
            }
        }

        private string DoWaitScenePresence(Stream request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (!Util.CheckHttpAuthorization(_gridSendKey, httpRequest.Headers))
            {
                m_log.WarnFormat("[REST COMMS]: /agent2/ communication from untrusted peer {0}", httpRequest.RemoteIPEndPoint.Address.ToString());
                CountRefusedCrossingCall(CrossingMessageKind.Query, path);
                httpResponse.StatusCode = 401;
                return "Untrusted";
            }

            UUID agentId;
            ulong regionHandle;
            string action;

            if (!GetParams(path, out agentId, out regionHandle, out action))
            {
                m_log.InfoFormat("[REST COMMS]: Invalid parameters for agent message {0}", path);
                httpResponse.StatusCode = 400;
                return "Invalid Parameters";
            }

            if (string.Equals(action, AuthorityEpoch.CrossingAction, StringComparison.Ordinal))
                return DoAgent2Crossing(CrossingMessageKind.Query, request, path, agentId, regionHandle, httpRequest, httpResponse);

            if (string.Equals(action, AuthorityEpoch.RiderAction, StringComparison.Ordinal))
                return DoAgent2Rider(request, path, agentId, regionHandle, httpRequest, httpResponse);

            // This is the meaning of POST object
            const int MAX_SP_WAIT = 10000;
            bool result = m_localBackend.SendWaitScenePresence(regionHandle, agentId, MAX_SP_WAIT);

            if (result)
            {
                httpResponse.StatusCode = 200;
            }
            else
            {
                httpResponse.StatusCode = 500;
            }

            return result.ToString();
        }

        #endregion 

        #region Misc


        /// <summary>
        /// Extract the param from an uri.
        /// </summary>
        /// <param name="uri">Something like this: /agent/uuid/ or /agent/uuid/handle/release</param>
        /// <param name="uri">uuid on uuid field</param>
        /// <param name="action">optional action</param>
        public static bool GetParams(string uri, out UUID uuid, out ulong regionHandle, out string action)
        {
            uuid = UUID.Zero;
            action = String.Empty;
            regionHandle = 0;

            uri = uri.Trim(new char[] { '/' });
            string[] parts = uri.Split('/');
            if (parts.Length <= 1)
            {
                return false;
            }
            else
            {
                if (!UUID.TryParse(parts[1], out uuid))
                    return false;

                if (parts.Length >= 3)
                    UInt64.TryParse(parts[2], out regionHandle);
                if (parts.Length >= 4)
                    action = parts[3];
                
                return true;
            }
        }


        #endregion Misc 

        protected class RegionToRegionClient : RegionClient
        {
            public RegionToRegionClient(Scene s, string gridSendKey) : base(gridSendKey)
            {
            }

            public override ulong GetRegionHandle(ulong handle)
            {
                return handle;
            }

            public override bool IsHyperlink(ulong handle)
            {
                return false;
            }
        }



        public ChildAgentUpdate2Response SendChildAgentUpdate2(SimpleRegionInfo regionInfo, AgentData data)
        {
            int childAgentUpdateStart = Environment.TickCount;
            try
            {
                // Try local first
                if (m_localBackend.SendChildAgentUpdate2(regionInfo, data) == ChildAgentUpdate2Response.Ok)
                    return ChildAgentUpdate2Response.Ok;

                // else do the remote thing
                if (!m_localBackend.IsLocalRegion(regionInfo.RegionHandle))
                {
                    RegionClient.AgentUpdate2Ret ret = m_regionClient.DoChildAgentUpdateCall2(regionInfo, data);
                    switch (ret)
                    {
                        case RegionClient.AgentUpdate2Ret.Ok:
                            return ChildAgentUpdate2Response.Ok;
                        case RegionClient.AgentUpdate2Ret.Error:
                            return ChildAgentUpdate2Response.Error;
                        case RegionClient.AgentUpdate2Ret.NotFound:
                            return ChildAgentUpdate2Response.MethodNotAvailalble;
                        case RegionClient.AgentUpdate2Ret.AccessDenied:
                            return ChildAgentUpdate2Response.AccessDenied;
                    }
                }

                return ChildAgentUpdate2Response.Error;
            }
            finally
            {
                m_log.DebugFormat("[REST COMM] SendChildAgentUpdateCall2: {0} ms", Environment.TickCount - childAgentUpdateStart);
            }
        }


        public async Task<(int Status, string Word)> SendForwardedControls(SimpleRegionInfo regionInfo, UUID agentId, ControlsForwardMessage message)
        {
            // A region of this process answers for itself; any other is called over HTTP at the address the grid gave.
            if (m_localBackend.IsLocalRegion(regionInfo.RegionHandle))
                return await m_localBackend.SendForwardedControls(regionInfo, agentId, message);

            return await m_regionClient.DoControlsForwardAsync(regionInfo, agentId, message);
        }

        public async Task<(int Status, string Word)> SendForwardedScriptEvents(SimpleRegionInfo regionInfo, UUID objectId, ScriptEventsForwardMessage message)
        {
            // A region of this process answers for itself; any other is called over HTTP at the address the crossing's post used.
            if (m_localBackend.IsLocalRegion(regionInfo.RegionHandle))
                return await m_localBackend.SendForwardedScriptEvents(regionInfo, objectId, message);

            return await m_regionClient.DoScriptEventsForwardAsync(regionInfo, objectId, message);
        }

        public async Task<(int Status, string Word)> SendCrossingMessage(CrossingMessageKind kind, SimpleRegionInfo regionInfo, UUID agentId, ulong senderHandle, ulong chain, uint epoch)
        {
            if (m_localBackend.IsLocalRegion(regionInfo.RegionHandle))
                return await m_localBackend.SendCrossingMessage(kind, regionInfo, agentId, senderHandle, chain, epoch);

            return await m_regionClient.DoCrossingCallAsync(kind == CrossingMessageKind.Cancel ? HttpMethod.Delete : HttpMethod.Get, regionInfo, agentId, senderHandle, chain, epoch);
        }

        public async Task<(int Status, string Body)> SendRiderQuery(SimpleRegionInfo regionInfo, UUID agentId, UUID sessionId, int hops)
        {
            if (m_localBackend.IsLocalRegion(regionInfo.RegionHandle))
                return await m_localBackend.SendRiderQuery(regionInfo, agentId, sessionId, hops);

            return await m_regionClient.DoRiderQueryAsync(regionInfo, agentId, sessionId, hops, HeldRules.QueryBound);
        }

        public async Task<HeldAvatarReply> SendHeldAvatar(SimpleRegionInfo regionInfo, HeldRiderEntry entry)
        {
            if (m_localBackend.IsLocalRegion(regionInfo.RegionHandle))
                return await m_localBackend.SendHeldAvatar(regionInfo, entry);

            return await m_regionClient.DoHeldAvatarAsync(regionInfo, entry);
        }

        public async Task<bool> SendCloseAgentAsync(SimpleRegionInfo regionInfo, UUID id)
        {
            return await m_regionClient.DoCloseAgentCallAsync(regionInfo, id);
        }
    }
}
