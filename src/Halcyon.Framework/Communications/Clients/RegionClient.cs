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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;

using LibreMetaverse;
using LibreMetaverse.StructuredData;

using log4net;

using Halcyon.Framework.Communications.Messages;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Framework.Communications.Clients
{
    public class RegionClient
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const int CREATE_OBJECT_TIMEOUT = 15000; // how long the sending region waits for an object create
        public const int REZ_OBJECT_TIMEOUT = 10000;    // max time the receiving region can take to rez the object
        public const int AGENT_UPDATE_TIMEOUT = 10000;  // how long the sending region waits for an agent create

        string _gridSendKey;

        public RegionClient(string gridSendKey)
        {
            _gridSendKey = gridSendKey;
        }

        /// <summary>
        /// Whether a call failed before a single byte of it reached a region: the connection was refused, or the host or the network could not be reached, or the name did not resolve. That is what a region that moved
        /// to another process or port looks like from a neighbour that still has its old address, and it is the only failure that says "nothing is at this address" (a timeout, an error status or an answer of
        /// "false" might be any number of things, and an answer of "no" from a region at that address is an answer). A call that failed this way delivered nothing, so repeating it cannot do anything twice.
        /// </summary>
        public static bool IsRegionNotAtAddress(Exception ex)
        {
            for (int depth = 0; ex != null && depth < 8; depth++, ex = ex.InnerException)
            {
                if (ex is System.Net.Sockets.SocketException socket)
                {
                    return socket.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused
                        || socket.SocketErrorCode == System.Net.Sockets.SocketError.HostUnreachable
                        || socket.SocketErrorCode == System.Net.Sockets.SocketError.NetworkUnreachable
                        || socket.SocketErrorCode == System.Net.Sockets.SocketError.HostNotFound;
                }
            }
            return false;
        }

        public bool DoCreateChildAgentCall(RegionInfo region, AgentCircuitData aCircuit, string authKey, out string reason)
        {
            return DoCreateChildAgentCall(region, aCircuit, authKey, out reason, out _);
        }

        /// <param name="refused">The call failed before anything reached a region (<see cref="IsRegionNotAtAddress"/>).</param>
        public bool DoCreateChildAgentCall(RegionInfo region, AgentCircuitData aCircuit, string authKey, out string reason, out bool refused)
        {
            refused = false;
            // Eventually, we want to use a caps url instead of the agentID
            string uri = "http://" + region.ExternalHostName + ":" + region.HttpPort + "/agent/" + aCircuit.AgentID + "/";
            //Console.WriteLine("   >>> DoCreateChildAgentCall <<< " + uri);

            PooledRequest AgentCreateRequest = GridKeyRequest.Create(uri, _gridSendKey);
            AgentCreateRequest.Method = "POST";
            AgentCreateRequest.ContentType = "application/json";
            AgentCreateRequest.Timeout = 10000;
            //AgentCreateRequest.KeepAlive = false;


            reason = String.Empty;

            // Fill it in
            OSDMap args = null;
            try
            {
                args = aCircuit.PackAgentCircuitData();
            }
            catch (Exception e)
            {
                m_log.Debug("[REST COMMS]: PackAgentCircuitData failed with exception: " + e.Message);
                reason = "PackAgentCircuitData exception";
                return false;
            }

            // Add the regionhandle of the destination region
            ulong regionHandle = GetRegionHandle(region.RegionHandle);
            args["destination_handle"] = OSD.FromString(regionHandle.ToString());

            string strBuffer = String.Empty;
            byte[] buffer = new byte[1];
            try
            {
                strBuffer = OSDParser.SerializeJsonString(args);
                UTF8Encoding str = new UTF8Encoding();
                buffer = str.GetBytes(strBuffer);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[REST COMMS]: Exception thrown on serialization of ChildCreate: {0}", e.Message);
                // ignore. buffer will be empty, caller should check.
            }

            Stream os = null;
            try
            { // send the Post
                AgentCreateRequest.ContentLength = buffer.Length;   //Count bytes to send
                os = AgentCreateRequest.GetRequestStream();
                os.Write(buffer, 0, buffer.Length);         //Send it
                os.Close();
                //m_log.InfoFormat("[REST COMMS]: Posted CreateChildAgent request to remote sim {0}", uri);
            }
            catch (Exception ex)
            {
                //m_log.InfoFormat("[REST COMMS]: Bad send on ChildAgentUpdate {0}", ex.Message);
                refused = IsRegionNotAtAddress(ex);
                reason = "cannot contact remote region";
                return false;
            }
            // Let's wait for the response
            //m_log.Info("[REST COMMS]: Waiting for a reply after DoCreateChildAgentCall");

            try
            {
                WebResponse webResponse = AgentCreateRequest.GetResponse();
                if (webResponse == null)
                {
                    m_log.Info("[REST COMMS]: Null reply on DoCreateChildAgentCall post");
                    reason = "response is null";
                    return false;
                }

                StreamReader sr = new StreamReader(webResponse.GetResponseStream());
                string response = sr.ReadToEnd().Trim();
                sr.Close();
                m_log.InfoFormat("[REST COMMS]: DoCreateChildAgentCall reply was {0} ", response);
                if (String.IsNullOrEmpty(response))
                {
                    reason = "response is empty";
                    return false;
                }

                try
                {
                    // we assume we got an OSDMap back
                    OSDMap r = GetOSDMap(response);
                    bool success = r["success"].AsBoolean();
                    reason = r["reason"].AsString();
                    return success;
                }
                catch (NullReferenceException e)
                {
                    m_log.InfoFormat("[REST COMMS]: exception on reply of DoCreateChildAgentCall {0}", e.Message);

                    // check for old style response
                    if (response.ToLowerInvariant().StartsWith("true", StringComparison.Ordinal))
                        return true;

                    reason = "null reference exception";
                    return false;
                }
            }
            catch (WebException ex)
            {
                // the connection is made when the request is sent, so a refused one surfaces here
                refused = IsRegionNotAtAddress(ex);
                m_log.InfoFormat("[REST COMMS]: exception on reply of DoCreateChildAgentCall {0}", ex.Message);
                reason = "web exception";
                return false;
            }
        }

        public async Task<Tuple<bool, string>> DoCreateChildAgentCallAsync(SimpleRegionInfo regionInfo, AgentCircuitData aCircuit)
        {
            string uri = regionInfo.InsecurePublicHTTPServerURI + "/agent/" + aCircuit.AgentID + "/";

            PooledRequest agentCreateRequest = GridKeyRequest.Create(uri, _gridSendKey);
            agentCreateRequest.Method = "POST";
            agentCreateRequest.ContentType = "application/json";
            agentCreateRequest.Timeout = AGENT_UPDATE_TIMEOUT;
            agentCreateRequest.ReadWriteTimeout = AGENT_UPDATE_TIMEOUT;

            OSDMap args = null;
            try
            {
                args = aCircuit.PackAgentCircuitData();
            }
            catch (Exception e)
            {
                m_log.Debug("[REST COMMS]: PackAgentCircuitData failed with exception: " + e.Message);
                return Tuple.Create(false, "PackAgentCircuitData exception");
            }

            // Add the regionhandle of the destination region
            ulong regionHandle = GetRegionHandle(regionInfo.RegionHandle);
            args["destination_handle"] = OSD.FromString(regionHandle.ToString());

            string strBuffer = String.Empty;
            byte[] buffer = new byte[1];
            try
            {
                strBuffer = OSDParser.SerializeJsonString(args);
                UTF8Encoding str = new UTF8Encoding();
                buffer = str.GetBytes(strBuffer);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[REST COMMS]: Exception thrown on serialization of ChildCreate: {0}", e.Message);
                return Tuple.Create(false, "Exception thrown on serialization of ChildCreate");
            }

            
            try
            { // send the Post
                agentCreateRequest.ContentLength = buffer.Length;   //Count bytes to send
                Stream os = await agentCreateRequest.GetRequestStreamAsync();

                await os.WriteAsync(buffer, 0, buffer.Length);         //Send it
                await os.FlushAsync();

                os.Close();
                //m_log.InfoFormat("[REST COMMS]: Posted CreateChildAgent request to remote sim {0}", uri);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[REST COMMS]: Unable to contact remote region {0}: {1}", regionInfo.RegionHandle, e.Message);
                return Tuple.Create(false, "cannot contact remote region");
            }
            // Let's wait for the response
            //m_log.Info("[REST COMMS]: Waiting for a reply after DoCreateChildAgentCall");

            try
            {
                WebResponse webResponse = await agentCreateRequest.GetResponseAsync(AGENT_UPDATE_TIMEOUT);
                if (webResponse == null)
                {
                    m_log.Warn("[REST COMMS]: Null reply on DoCreateChildAgentCall post");
                    return Tuple.Create(false, "response from remote region was null");
                }

                StreamReader sr = new StreamReader(webResponse.GetResponseStream());
                string response = await sr.ReadToEndAsync();
                response.Trim();
                sr.Close();

                //m_log.InfoFormat("[REST COMMS]: DoCreateChildAgentCall reply was {0} ", response);
                if (String.IsNullOrEmpty(response))
                {
                    m_log.Info("[REST COMMS]: Empty response on DoCreateChildAgentCall post");
                    return Tuple.Create(false, "response from remote region was empty");
                }

                try
                {
                    // we assume we got an OSDMap back
                    OSDMap r = GetOSDMap(response);
                    bool success = r["success"].AsBoolean();
                    string reason = r["reason"].AsString();

                    return Tuple.Create(success, reason);
                }
                catch (NullReferenceException e)
                {
                    m_log.WarnFormat("[REST COMMS]: exception on reply of DoCreateChildAgentCall {0}", e.Message);

                    // check for old style response
                    if (response.ToLowerInvariant().StartsWith("true", StringComparison.Ordinal))
                        return Tuple.Create(true, String.Empty);

                    return Tuple.Create(false, "exception on reply of DoCreateChildAgentCall");
                }
            }
            catch (WebException ex)
            {
                m_log.WarnFormat("[REST COMMS]: exception on reply of DoCreateChildAgentCall {0}", ex);
                return Tuple.Create(false, "web exception");
            }
            catch (Exception ex)
            {
                m_log.WarnFormat("[REST COMMS]: exception on reply of DoCreateChildAgentCall {0}", ex);
                return Tuple.Create(false, "web exception");
            }
        }

        public bool DoChildAgentUpdateCall(RegionInfo region, IAgentData cAgentData)
        {
            return DoChildAgentUpdateCall(region, cAgentData, out _);
        }

        /// <param name="refused">The call failed before anything reached a region (<see cref="IsRegionNotAtAddress"/>).</param>
        public bool DoChildAgentUpdateCall(RegionInfo region, IAgentData cAgentData, out bool refused)
        {
            refused = false;
            // Eventually, we want to use a caps url instead of the agentID
            string uri = "http://" + region.ExternalHostName + ":" + region.HttpPort + "/agent/" + cAgentData.AgentID + "/";
            //Console.WriteLine("   >>> DoChildAgentUpdateCall <<< " + uri);

            PooledRequest ChildUpdateRequest = GridKeyRequest.Create(uri, _gridSendKey);
            ChildUpdateRequest.Method = "PUT";
            ChildUpdateRequest.ContentType = "application/json";
            ChildUpdateRequest.Timeout = AGENT_UPDATE_TIMEOUT;
            //ChildUpdateRequest.KeepAlive = false;

            // Fill it in
            OSDMap args = null;
            try
            {
                args = cAgentData.Pack();
            }
            catch (Exception e)
            {
                m_log.Error("[REST COMMS]: PackUpdateMessage failed with exception: " + e.Message);
                return false;
            }

            // Add the regionhandle of the destination region
            ulong regionHandle = GetRegionHandle(region.RegionHandle);
            args["destination_handle"] = OSD.FromString(regionHandle.ToString());

            string strBuffer = String.Empty;
            byte[] buffer = new byte[1];
            try
            {
                strBuffer = OSDParser.SerializeJsonString(args);
                UTF8Encoding str = new UTF8Encoding();
                buffer = str.GetBytes(strBuffer);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[REST COMMS]: Exception thrown on serialization of ChildUpdate: {0}", e.Message);
                // ignore. buffer will be empty, caller should check.
            }

            Stream os = null;
            try
            { // send the Post
                ChildUpdateRequest.ContentLength = buffer.Length;   //Count bytes to send
                os = ChildUpdateRequest.GetRequestStream();
                os.Write(buffer, 0, buffer.Length);         //Send it
                os.Close();
                //m_log.InfoFormat("[REST COMMS]: Posted ChildAgentUpdate request to remote sim {0}", uri);
            }
            catch (WebException ex)
            {
                // Normal case of network error connecting to a region (e.g. a down one)
                refused = IsRegionNotAtAddress(ex);
                return false;
            }
            catch (Exception ex)
            {
                m_log.ErrorFormat("[REST COMMS]: Bad send on ChildAgentUpdate {0}", ex.Message);
                return false;
            }

            // Let's wait for the response
//            m_log.Info("[REST COMMS]: Waiting for a reply after ChildAgentUpdate");
            try
            {
                WebResponse webResponse = ChildUpdateRequest.GetResponse();
                if (webResponse != null)
                {
                    StreamReader sr = new StreamReader(webResponse.GetResponseStream());
                    string reply = sr.ReadToEnd().Trim();
                    sr.Close();
                    //m_log.InfoFormat("[REST COMMS]: ChildAgentUpdate reply was {0} ", reply);
                    bool rc = false;
                    if (!bool.TryParse(reply, out rc))
                        rc = false;
                    return rc;
                }
                m_log.Info("[REST COMMS]: Null reply on ChildAgentUpdate post");
            }
            catch (Exception ex)
            {
                // the connection is made when the request is sent, so a refused one surfaces here
                refused = IsRegionNotAtAddress(ex);
                m_log.InfoFormat("[REST COMMS]: exception on reply of ChildAgentUpdate {0}", ex.Message);
            }
            return false;
        }

        public enum AgentUpdate2Ret
        {
            Ok,
            Error,
            NotFound,
            AccessDenied
        }

        /// <summary>Whether an answer's acknowledgement header says the region entered took exactly the epoch that was sent (never for an update that carried none).</summary>
        public static bool IsAcknowledged(string headerValue, uint sentEpoch)
        {
            return sentEpoch != 0 && uint.TryParse(headerValue, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint taken) && taken == sentEpoch;
        }

        public AgentUpdate2Ret DoChildAgentUpdateCall2(SimpleRegionInfo regInfo, AgentData data)
        {
            data.AuthorityEpochTaken = false;

            ulong regionHandle = GetRegionHandle(regInfo.RegionHandle);
            string uri = "http://" + regInfo.ExternalHostName + ":" + regInfo.HttpPort + "/agent2/" + data.AgentID + "/" + regionHandle + "/";

            PooledRequest agentPutRequest = GridKeyRequest.Create(uri, _gridSendKey);
            agentPutRequest.Method = "PUT";
            agentPutRequest.ContentType = "application/octet-stream";
            agentPutRequest.Timeout = AGENT_UPDATE_TIMEOUT;


            AgentPutMessage message = AgentPutMessage.FromAgentData(data);

            try
            {
                // send the Post
                Stream os = agentPutRequest.GetRequestStream();
                ProtoBuf.Serializer.Serialize(os, message);

                os.Flush();
                os.Close();

                m_log.InfoFormat("[REST COMMS]: PUT DoChildAgentUpdateCall2 request to remote sim {0}", uri);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[REST COMMS]: DoChildAgentUpdateCall2 call failed {0}", e);
                return AgentUpdate2Ret.Error;
            }

            // Let's wait for the response
            //m_log.Info("[REST COMMS]: Waiting for a reply after DoCreateChildAgentCall");
            try
            {
                PooledResponse webResponse = agentPutRequest.GetResponse();
                if (webResponse == null)
                {
                    m_log.Error("[REST COMMS]: Null reply on DoChildAgentUpdateCall2 put");
                    return AgentUpdate2Ret.Error;
                }

                StreamReader sr = new StreamReader(webResponse.GetResponseStream());
                string reply = sr.ReadToEnd().Trim();
                sr.Close();

                //this will happen during the initial rollout and tells us we need to fall back to the 
                //old method
                if (webResponse.StatusCode == HttpStatusCode.NotFound)
                {
                    m_log.InfoFormat("[REST COMMS]: NotFound on reply of DoChildAgentUpdateCall2");
                    return AgentUpdate2Ret.NotFound;
                }
                else if (webResponse.StatusCode == HttpStatusCode.OK)
                {
                    // The region entered says it took the epoch in a header; a region of the previous minor never does, and the update is then a crossing of today's kind (ADR 0047 point 7).
                    data.AuthorityEpochTaken = IsAcknowledged(webResponse.Headers[AuthorityEpoch.AcknowledgementHeader], data.AuthorityEpoch);
                    return AgentUpdate2Ret.Ok;
                }
                else
                {
                    m_log.ErrorFormat("[REST COMMS]: Error on reply of DoChildAgentUpdateCall2 {0}", reply);
                    return AgentUpdate2Ret.Error;
                }
            }
            catch (WebException ex)
            {
                PooledResponse webResponse = ex.Response as PooledResponse;
                if (webResponse != null)
                {
                    //this will happen during the initial rollout and tells us we need to fall back to the 
                    //old method
                    if (webResponse.StatusCode == HttpStatusCode.NotFound)
                    {
                        m_log.InfoFormat("[REST COMMS]: NotFound on reply of DoChildAgentUpdateCall2");
                        return AgentUpdate2Ret.NotFound;
                    }
                    if (webResponse.StatusCode == HttpStatusCode.Forbidden)
                    {
                        m_log.InfoFormat("[REST COMMS]: Forbidden returned on reply of DoChildAgentUpdateCall2");
                        return AgentUpdate2Ret.AccessDenied;
                    }
                }

                m_log.ErrorFormat("[REST COMMS]: exception on reply of DoChildAgentUpdateCall2 {0} Sz {1}", ex, agentPutRequest.ContentLength);
            }

            return AgentUpdate2Ret.Error;
        }

        /// <summary>How long a forwarded control is waited for: a few seconds is the whole window it is useful in (ADR 0045 point 3).</summary>
        public const int CONTROLS_TIMEOUT = 2000;

        /// <summary>
        /// <c>PUT /agent2/&lt;agent id&gt;/&lt;region handle&gt;/controls</c> to the region an avatar crossed into (ADR 0045 point 3, handoff brief 63c-2): the viewer's controls, a few hundred bytes, on the grid-key channel.
        /// Never blocks a caller's thread. Returns the HTTP status and the first word of the body, or 0 for no answer (a closed connection, a time-out). A region of the previous minor answers <c>400</c> (it reads the body as an agent update), a proxy or a region that routes by path <c>404</c>.
        /// Sent through <see cref="GridKeyRequest.Pooled"/>, so the messages of a window (up to 40 a second for 5 s) share a connection and no call opens a new one
        /// (<c>ControlsFollowTheAvatarTests.SeveralForwardedMessagesToOneRegionShareOneConnection</c> counts them, with a global certificate callback set as a region has one).
        /// </summary>
        public async Task<(int Status, string Word)> DoControlsForwardAsync(SimpleRegionInfo regInfo, UUID agentId, ControlsForwardMessage message)
        {
            ulong regionHandle = GetRegionHandle(regInfo.RegionHandle);
            string uri = "http://" + regInfo.ExternalHostName + ":" + regInfo.HttpPort + "/agent2/" + agentId + "/" + regionHandle + "/" + AuthorityEpoch.ControlsAction;

            byte[] body;
            using (MemoryStream buffer = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(buffer, message);
                body = buffer.ToArray();
            }

            try
            {
                using (CancellationTokenSource cancel = new CancellationTokenSource(CONTROLS_TIMEOUT))
                using (HttpRequestMessage request = GridKeyRequest.CreateMessage(HttpMethod.Put, uri, _gridSendKey))
                {
                    request.Content = new ByteArrayContent(body);
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");

                    // A status that is not a success is an answer like any other: the caller reads the status and the first word of the body.
                    using (HttpResponseMessage response = await GridKeyRequest.Pooled.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).ConfigureAwait(false))
                        return ((int)response.StatusCode, await ReadWord(response, cancel.Token).ConfigureAwait(false));
                }
            }
            catch (Exception)
            {
                return (0, null);
            }
        }

        /// <summary>How long a forwarded batch of a crossed script's events is waited for (handoff brief 109): a few events of a few KiB, on a connection the region already holds.</summary>
        public const int SCRIPT_EVENTS_TIMEOUT = 5000;

        /// <summary>
        /// <c>PUT /object2/&lt;object id&gt;/&lt;region handle&gt;/scriptevents</c> to the region an object crossed into (handoff brief 109 Part 2): the events that reached one of its scripts in the region left after its state
        /// was captured, on the grid-key channel, through <see cref="GridKeyRequest.Pooled"/>. Never blocks a caller's thread. Returns the HTTP status and the first word of the body, or 0 for no answer (a closed
        /// connection, a time-out). Only sent to a region that acknowledged the crossing in its answer (<see cref="ScriptForwarding.AcknowledgementHeader"/>): a region of the previous minor has no <c>PUT</c> route
        /// there and answers <c>404</c> (or <c>400</c> from a proxy that routes by path).
        /// </summary>
        public async Task<(int Status, string Word)> DoScriptEventsForwardAsync(SimpleRegionInfo regInfo, UUID objectId, ScriptEventsForwardMessage message)
        {
            ulong regionHandle = GetRegionHandle(regInfo.RegionHandle);
            string uri = "http://" + regInfo.ExternalHostName + ":" + regInfo.HttpPort + "/object2/" + objectId + "/" + regionHandle + "/" + ScriptForwarding.ScriptEventsAction;

            byte[] body;
            using (MemoryStream buffer = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(buffer, message);
                body = buffer.ToArray();
            }

            try
            {
                using (CancellationTokenSource cancel = new CancellationTokenSource(SCRIPT_EVENTS_TIMEOUT))
                using (HttpRequestMessage request = GridKeyRequest.CreateMessage(HttpMethod.Put, uri, _gridSendKey))
                {
                    request.Content = new ByteArrayContent(body);
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");

                    // A status that is not a success is an answer like any other: the caller reads the status and the first word of the body.
                    using (HttpResponseMessage response = await GridKeyRequest.Pooled.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).ConfigureAwait(false))
                        return ((int)response.StatusCode, await ReadWord(response, cancel.Token).ConfigureAwait(false));
                }
            }
            catch (Exception)
            {
                return (0, null);
            }
        }

        /// <summary>
        /// <c>DELETE</c> (the cancel) or <c>GET</c> (the query) <c>/agent2/&lt;agent id&gt;/&lt;region handle&gt;/crossing/&lt;sender handle&gt;/&lt;chain&gt;/&lt;epoch&gt;</c> to the region an avatar crossed into (ADR 0045 points 6 and 7,
        /// handoff brief 63c-3), on the grid-key channel, through <see cref="GridKeyRequest.Pooled"/>. Returns the HTTP status and the first word of the body, or 0 for no answer. Only sent to a region that took the crossing's
        /// epoch: a region of the previous minor reads <c>GET /agent2/</c> as a wait for a presence and answers <c>400</c> to a <c>DELETE</c> it has no route for.
        /// </summary>
        public async Task<(int Status, string Word)> DoCrossingCallAsync(HttpMethod method, SimpleRegionInfo regInfo, UUID agentId, ulong senderHandle, ulong chain, uint epoch)
        {
            ulong regionHandle = GetRegionHandle(regInfo.RegionHandle);
            string uri = "http://" + regInfo.ExternalHostName + ":" + regInfo.HttpPort + "/agent2/" + agentId + "/" + regionHandle + "/" + AuthorityEpoch.CrossingAction + "/" + senderHandle + "/" + chain + "/" + epoch;

            try
            {
                using (CancellationTokenSource cancel = new CancellationTokenSource(CONTROLS_TIMEOUT))
                using (HttpRequestMessage request = GridKeyRequest.CreateMessage(method, uri, _gridSendKey))
                using (HttpResponseMessage response = await GridKeyRequest.Pooled.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).ConfigureAwait(false))
                    return ((int)response.StatusCode, await ReadWord(response, cancel.Token).ConfigureAwait(false));
            }
            catch (Exception)
            {
                return (0, null);
            }
        }

        /// <summary>How long the neighbour is waited for to take an avatar on foot that crosses alone (<see cref="DoHeldAvatarAsync"/>): the entry carries the avatar's attachments, and the avatar is kept inside meanwhile.</summary>
        public const int HELD_AVATAR_TIMEOUT = 10000;

        /// <summary>How long a region that has answered the probe as the route is taken to have it (a region does not lose the route without a restart, which comes with an upgrade or a downgrade).</summary>
        private const long HELD_ROUTE_SEEN_MILLISECONDS = 10 * 60 * 1000;

        /// <summary>How long the empty probe is waited for.</summary>
        private const int HELD_AVATAR_PROBE_TIMEOUT = 5000;

        /// <summary>The regions (<c>host:port</c>) that answered the probe as the route does, and until when (<see cref="Environment.TickCount64"/>).</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> s_heldRouteSeen = new System.Collections.Concurrent.ConcurrentDictionary<string, long>();

        /// <summary>
        /// <c>POST /agent2/&lt;agent id&gt;/&lt;region handle&gt;/held</c> (ADR 0048 point 12): sends the entry of an avatar on foot whose viewer is late to the region it has reached the border of, on the grid-key channel, through
        /// <see cref="GridKeyRequest.Pooled"/>. A region that has not answered as the route does is first sent an <b>empty probe</b> of the same route: a region of the previous minor has no such route and what it answers is not always
        /// a 404 or a 405 (the request falls through to its XML-RPC handler, which has a 1 MiB bound), and its listener says <c>100 Continue</c> before any handler looks, so <c>Expect</c> cannot hold the entry back. Only a
        /// region that sets <see cref="HeldRiderWire.RouteHeader"/> on its answer is sent the entry, and is remembered as having the route for ten minutes; any other answer is <see cref="HeldAvatarReply.NoRoute"/>, and the
        /// entry was never sent. <c>Taken</c> is true only for a <c>200</c> whose <see cref="HeldRiderWire.ConfirmationHeader"/> lists the agent; a connection that failed before anything went out is
        /// <see cref="HeldAvatarReply.NothingSent"/>; no answer after the entry went out, or a server error, is an unknown outcome (<see cref="HeldAvatarReply.OutcomeUnknown"/>).
        /// </summary>
        public async Task<HeldAvatarReply> DoHeldAvatarAsync(SimpleRegionInfo regInfo, HeldRiderEntry entry)
        {
            ulong regionHandle = GetRegionHandle(regInfo.RegionHandle);
            string uri = "http://" + regInfo.ExternalHostName + ":" + regInfo.HttpPort + "/agent2/" + entry.AgentId + "/" + regionHandle + "/" + AuthorityEpoch.HeldAction;
            string seenKey = regInfo.ExternalHostName + ":" + regInfo.HttpPort;

            if (!(s_heldRouteSeen.TryGetValue(seenKey, out long seenUntil) && Environment.TickCount64 < seenUntil))
            {
                HeldAvatarReply probed = await ProbeHeldAvatarRouteAsync(uri).ConfigureAwait(false);
                if (probed != null)
                    return probed;
                s_heldRouteSeen[seenKey] = Environment.TickCount64 + HELD_ROUTE_SEEN_MILLISECONDS;
            }

            byte[] body;
            using (MemoryStream buffer = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(buffer, entry.ToMessage());
                body = buffer.ToArray();
            }

            try
            {
                using (CancellationTokenSource cancel = new CancellationTokenSource(HELD_AVATAR_TIMEOUT))
                using (HttpRequestMessage request = GridKeyRequest.CreateMessage(HttpMethod.Post, uri, _gridSendKey))
                {
                    request.Content = new ByteArrayContent(body);
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                    using (HttpResponseMessage response = await GridKeyRequest.Pooled.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).ConfigureAwait(false))
                    {
                        HeldAvatarReply reply = new HeldAvatarReply { Status = (int)response.StatusCode };
                        if (response.StatusCode == HttpStatusCode.OK && response.Headers.TryGetValues(HeldRiderWire.ConfirmationHeader, out IEnumerable<string> taken)
                            && taken.SelectMany(v => v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)).Any(v => UUID.TryParse(v.Trim(), out UUID id) && id == entry.AgentId))
                        {
                            reply.Taken = true;
                            if (response.Headers.TryGetValues(HeldRiderWire.PathsHeader, out IEnumerable<string> paths))
                            {
                                foreach (string part in paths.SelectMany(v => v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)))
                                {
                                    int equals = part.IndexOf('=');
                                    if (equals > 0 && UUID.TryParse(part.Substring(0, equals).Trim(), out UUID id) && id == entry.AgentId && HeldRiderWire.IsCapabilityPath(part.Substring(equals + 1).Trim()))
                                        reply.CapsPath = part.Substring(equals + 1).Trim();
                                }
                            }
                        }
                        return reply;
                    }
                }
            }
            catch (Exception e)
            {
                return IsAConnectionThatNeverOpened(e) ? new HeldAvatarReply { NothingSent = true } : HeldAvatarReply.NoAnswer;
            }
        }

        /// <summary>The empty probe of the held avatar route: null when the region answered as the route does (it set <see cref="HeldRiderWire.RouteHeader"/>), otherwise the reply to give, with nothing sent.</summary>
        private async Task<HeldAvatarReply> ProbeHeldAvatarRouteAsync(string uri)
        {
            try
            {
                using (CancellationTokenSource cancel = new CancellationTokenSource(HELD_AVATAR_PROBE_TIMEOUT))
                using (HttpRequestMessage request = GridKeyRequest.CreateMessage(HttpMethod.Post, uri, _gridSendKey))
                {
                    request.Content = new ByteArrayContent(new byte[0]);
                    request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
                    using (HttpResponseMessage response = await GridKeyRequest.Pooled.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).ConfigureAwait(false))
                    {
                        if (response.Headers.Contains(HeldRiderWire.RouteHeader))
                            return null;
                        return new HeldAvatarReply { Status = (int)response.StatusCode, NoRoute = true, NothingSent = true };
                    }
                }
            }
            catch (Exception)
            {
                return new HeldAvatarReply { NothingSent = true };   // the probe has no body: nothing of the avatar went out
            }
        }

        private static bool IsAConnectionThatNeverOpened(Exception e)
        {
            for (Exception inner = e; inner != null; inner = inner.InnerException)
            {
                if (inner is HttpRequestException http && http.HttpRequestError == HttpRequestError.ConnectionError)
                    return true;
                if (inner is System.Net.Sockets.SocketException socket && (socket.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused
                    || socket.SocketErrorCode == System.Net.Sockets.SocketError.HostUnreachable || socket.SocketErrorCode == System.Net.Sockets.SocketError.NetworkUnreachable
                    || socket.SocketErrorCode == System.Net.Sockets.SocketError.HostNotFound))
                    return true;
            }
            return false;
        }

        /// <summary>The longest line of the rider query's answer that is read: <c>passed &lt;handle&gt; &lt;capability path&gt;</c>.</summary>
        private const int RiderAnswerChars = 256;

        /// <summary>
        /// <c>GET /agent2/&lt;agent id&gt;/&lt;region handle&gt;/rider/&lt;session id&gt;</c> (ADR 0048 point 4): asks a region where a rider is, on the grid-key channel, through <see cref="GridKeyRequest.Pooled"/>, with the count of
        /// regions the question has passed through in <see cref="AuthorityEpoch.RiderHopsHeader"/>. Returns the HTTP status and the body (one short line), or 0 for no answer. Only sent to a region that took a held rider entry
        /// (a region of this minor): a region of the previous minor reads <c>GET /agent2/</c> as a wait for a presence.
        /// </summary>
        public async Task<(int Status, string Body)> DoRiderQueryAsync(SimpleRegionInfo regInfo, UUID agentId, UUID sessionId, int hops, TimeSpan bound)
        {
            ulong regionHandle = GetRegionHandle(regInfo.RegionHandle);
            string uri = "http://" + regInfo.ExternalHostName + ":" + regInfo.HttpPort + "/agent2/" + agentId + "/" + regionHandle + "/" + AuthorityEpoch.RiderAction + "/" + sessionId;

            try
            {
                using (CancellationTokenSource cancel = new CancellationTokenSource(bound))
                using (HttpRequestMessage request = GridKeyRequest.CreateMessage(HttpMethod.Get, uri, _gridSendKey))
                {
                    request.Headers.TryAddWithoutValidation(AuthorityEpoch.RiderHopsHeader, hops.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    using (HttpResponseMessage response = await GridKeyRequest.Pooled.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token).ConfigureAwait(false))
                    using (Stream stream = await response.Content.ReadAsStreamAsync(cancel.Token).ConfigureAwait(false))
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        // To the end of the line's room or of the body: a single read may return a part of what was sent.
                        char[] line = new char[RiderAnswerChars];
                        int read = await reader.ReadBlockAsync(line.AsMemory(), cancel.Token).ConfigureAwait(false);
                        return ((int)response.StatusCode, new string(line, 0, read).Trim());
                    }
                }
            }
            catch (Exception)
            {
                return (0, null);
            }
        }

        private static async Task<string> ReadWord(HttpResponseMessage response, CancellationToken cancel)
        {
            try
            {
                using (Stream stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
                {
                    char[] word = new char[32];
                    int read = await reader.ReadAsync(word.AsMemory(), cancel).ConfigureAwait(false);
                    return new string(word, 0, read).Trim();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        public bool DoReleaseAgentCall(ulong regionHandle, UUID id, string uri)
        {
            //m_log.Debug("   >>> DoReleaseAgentCall <<< " + uri);

            PooledRequest request = GridKeyRequest.Create(uri, _gridSendKey);
            request.Method = "DELETE";
            request.Timeout = 10000;

            try
            {
                WebResponse webResponse = request.GetResponse();
                if (webResponse == null)
                {
                    m_log.Info("[REST COMMS]: Null reply on agent delete ");
                    return false;
                }

                StreamReader sr = new StreamReader(webResponse.GetResponseStream());
                //reply = sr.ReadToEnd().Trim();
                sr.ReadToEnd().Trim();
                sr.Close();
                //m_log.InfoFormat("[REST COMMS]: ChildAgentUpdate reply was {0} ", reply);
            }
            catch (WebException ex)
            {
                m_log.InfoFormat("[REST COMMS]: exception on reply of agent delete {0}", ex.Message);
            }
            return false;
        }

        public bool DoCloseAgentCall(RegionInfo region, UUID id)
        {
            return DoCloseAgentCall(region, id, out _);
        }

        /// <param name="refused">The call failed before anything reached a region (<see cref="IsRegionNotAtAddress"/>).</param>
        public bool DoCloseAgentCall(RegionInfo region, UUID id, out bool refused)
        {
            refused = false;
            string uri = region.InsecurePublicHTTPServerURI + "/agent/" + id + "/" + region.RegionHandle.ToString() + "/";

            PooledRequest request = GridKeyRequest.Create(uri, _gridSendKey);
            request.Method = "DELETE";
            request.Timeout = 10000;

            try
            {
                WebResponse webResponse = request.GetResponse();
                if (webResponse == null)
                {
                    m_log.Info("[REST COMMS]: Null reply on agent delete ");
                    return false;
                }

                StreamReader sr = new StreamReader(webResponse.GetResponseStream());
                //reply = sr.ReadToEnd().Trim();
                sr.ReadToEnd().Trim();
                sr.Close();
                //m_log.InfoFormat("[REST COMMS]: ChildAgentUpdate reply was {0} ", reply);
                return true;
            }
            catch (WebException ex)
            {
                refused = IsRegionNotAtAddress(ex);
                m_log.InfoFormat("[REST COMMS]: exception on reply of agent delete {0}", ex.Message);
            }

            return false;
        }

        public async Task<bool> DoCloseAgentCallAsync(SimpleRegionInfo region, UUID id)
        {
            string uri = region.InsecurePublicHTTPServerURI + "/agent/" + id + "/" + region.RegionHandle.ToString() + "/";

            PooledRequest request = GridKeyRequest.Create(uri, _gridSendKey);
            request.Method = "DELETE";
            request.Timeout = AGENT_UPDATE_TIMEOUT;
            request.ReadWriteTimeout = AGENT_UPDATE_TIMEOUT;
            

            try
            {
                WebResponse webResponse = await request.GetResponseAsync(AGENT_UPDATE_TIMEOUT);
                if (webResponse == null)
                {
                    m_log.Info("[REST COMMS]: Null reply on agent delete ");
                    return false;
                }

                StreamReader sr = new StreamReader(webResponse.GetResponseStream());
                string response = await sr.ReadToEndAsync();
                response.Trim();
                sr.Close();

                return true;
            }
            catch (WebException ex)
            {
                m_log.InfoFormat("[REST COMMS]: exception on reply of agent delete {0}", ex);
            }
            catch (Exception ex)
            {
                m_log.InfoFormat("[REST COMMS]: exception on reply of agent delete {0}", ex);
            }

            return false;
        }

        /// <summary>Whether the answer to a crossing's post carries the acknowledgement of script forwarding for exactly this crossing (a header that is missing, or names another crossing, is "no").</summary>
        private static bool AcknowledgesForwarding(WebResponse response, long nonceID)
        {
            string value = response.Headers[ScriptForwarding.AcknowledgementHeader];
            return nonceID != 0 && long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long acknowledged) && acknowledged == nonceID;
        }

        /// <summary>
        /// The held riders the region entered says it took: the agent ids of <see cref="HeldRiderWire.ConfirmationHeader"/>, and only those that were sent. A header that is missing (a region of the previous minor) or
        /// names an agent that was not sent takes none.
        /// </summary>
        private static void ReadTakenHeldRiders(WebResponse response, HeldRiderCarriage heldRiders)
        {
            if (heldRiders == null || !heldRiders.Any)
                return;
            string value = response.Headers[HeldRiderWire.ConfirmationHeader];
            if (String.IsNullOrEmpty(value))
                return;
            foreach (string part in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (UUID.TryParse(part.Trim(), out UUID id) && heldRiders.Entries.Any(e => e.AgentId == id))
                    heldRiders.Taken.Add(id);
            }

            // The capability path the region entered registered for a rider, where it is not the entry's (optional: no header, the entry's path).
            string paths = response.Headers[HeldRiderWire.PathsHeader];
            if (String.IsNullOrEmpty(paths))
                return;
            foreach (string part in paths.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = part.IndexOf('=');
                if (equals > 0 && UUID.TryParse(part.Substring(0, equals).Trim(), out UUID id) && heldRiders.Taken.Contains(id) && HeldRiderWire.IsCapabilityPath(part.Substring(equals + 1).Trim()))
                    heldRiders.Paths[id] = part.Substring(equals + 1).Trim();
            }
        }

        public enum CreateObject2Ret
        {
            Ok,
            Error,
            NotFound,
            AccessDenied
        }

        public CreateObject2Ret DoCreateObject2Call(RegionInfo region, UUID sogId, byte[] sogBytes, bool allowScriptCrossing,
            Vector3 pos, bool isAttachment, long nonceID, List<UUID> avatars, double? suspendedMilliseconds = null)
        {
            return DoCreateObject2Call(region, sogId, sogBytes, allowScriptCrossing, pos, isAttachment, nonceID, avatars, out _, suspendedMilliseconds);
        }

        /// <param name="refused">The call failed before anything reached a region (<see cref="IsRegionNotAtAddress"/>).</param>
        public CreateObject2Ret DoCreateObject2Call(RegionInfo region, UUID sogId, byte[] sogBytes, bool allowScriptCrossing,
            Vector3 pos, bool isAttachment, long nonceID, List<UUID> avatars, out bool refused, double? suspendedMilliseconds = null)
        {
            return DoCreateObject2Call(region, sogId, sogBytes, allowScriptCrossing, pos, isAttachment, nonceID, avatars, out refused, out _, suspendedMilliseconds);
        }

        /// <param name="refused">The call failed before anything reached a region (<see cref="IsRegionNotAtAddress"/>).</param>
        /// <param name="forwardingAcknowledged">The region entered took the crossing and said it will take the events forwarded for the object's scripts (<see cref="ScriptForwarding.AcknowledgementHeader"/> carrying this crossing's nonce). A region of the previous minor sends no such header.</param>
        /// <param name="heldRiders">Optional (ADR 0048 point 3): the vehicle's held riders, sent in the message's field 6; the ids the region entered says it took (<see cref="HeldRiderWire.ConfirmationHeader"/>) are put in <see cref="HeldRiderCarriage.Taken"/>. They are left out when the message would be longer than <see cref="HeldRiderWire.BodyLimitBytes"/>.</param>
        public CreateObject2Ret DoCreateObject2Call(RegionInfo region, UUID sogId, byte[] sogBytes, bool allowScriptCrossing,
            Vector3 pos, bool isAttachment, long nonceID, List<UUID> avatars, out bool refused, out bool forwardingAcknowledged, double? suspendedMilliseconds = null, HeldRiderCarriage heldRiders = null)
        {
            refused = false;
            forwardingAcknowledged = false;
            ulong regionHandle = GetRegionHandle(region.RegionHandle);
            string uri = "http://" + region.ExternalHostName + ":" + region.HttpPort + "/object2/" + sogId + "/" + regionHandle.ToString() + "/";

            PooledRequest objectCreateRequest = GridKeyRequest.Create(uri, _gridSendKey);
            objectCreateRequest.Method = "POST";
            objectCreateRequest.ContentType = "application/octet-stream";
            objectCreateRequest.Timeout = CREATE_OBJECT_TIMEOUT;

            objectCreateRequest.Headers["x-nonce-id"] = nonceID.ToString();

            Guid[] avatarsArray;
            if (avatars == null)
                avatarsArray = null;
            else
            {
                int count = 0;
                avatarsArray = new Guid[avatars.Count];
                foreach (UUID id in avatars)
                    avatarsArray[count++] = id.Guid;
            }

            ObjectPostMessage message = new ObjectPostMessage { NumAvatars = avatarsArray.Length, Pos = pos, Sog = sogBytes, Avatars = avatarsArray, SuspendedMilliseconds = suspendedMilliseconds };
            byte[] withHeldRiders = null;
            if (heldRiders != null && heldRiders.Any)
            {
                // The held riders go in the same message, and the message must stay within what a region reads (the previous minor's bound is the same): over it they are left out, and stay where they are.
                message.HeldRiders = heldRiders.Entries.Select(e => e.ToMessage()).ToList();
                using (MemoryStream body = new MemoryStream())
                {
                    ProtoBuf.Serializer.Serialize(body, message);
                    if (body.Length <= HeldRiderWire.BodyLimitBytes)
                        withHeldRiders = body.ToArray();
                    else
                    {
                        m_log.WarnFormat("[REST COMMS]: the held riders of {0} are left out of its crossing: the message would be {1} bytes", sogId, body.Length);
                        message.HeldRiders = null;
                    }
                }
            }

            try
            { 
                // send the Post
                Stream os = objectCreateRequest.GetRequestStream();
                if (withHeldRiders != null)
                    os.Write(withHeldRiders, 0, withHeldRiders.Length);
                else
                    ProtoBuf.Serializer.Serialize(os, message);

                os.Flush();
                os.Close();

                m_log.InfoFormat("[REST COMMS]: Posted DoCreateObject2 request to remote sim {0}", uri);
            }
            catch (Exception e)
            {
                refused = IsRegionNotAtAddress(e);
                m_log.InfoFormat("[REST COMMS]: DoCreateObject2 call failed {0}", e);
                return CreateObject2Ret.Error;
            }

            // Let's wait for the response
            //m_log.Info("[REST COMMS]: Waiting for a reply after DoCreateChildAgentCall");
            try
            {
                PooledResponse webResponse = objectCreateRequest.GetResponse();
                if (webResponse == null)
                {
                    m_log.Info("[REST COMMS]: Null reply on DoCreateObject2 post");
                    return CreateObject2Ret.Error;
                }

                StreamReader sr = new StreamReader(webResponse.GetResponseStream());
                string reply = sr.ReadToEnd().Trim();
                sr.Close();

                //this will happen during the initial rollout and tells us we need to fall back to the 
                //old method
                if (webResponse.StatusCode == HttpStatusCode.Forbidden)
                {
                    m_log.InfoFormat("[REST COMMS]: Entry denied on reply of DoCreateObject2");
                    return CreateObject2Ret.AccessDenied;
                }
                else if (webResponse.StatusCode == HttpStatusCode.NotFound)
                {
                    m_log.InfoFormat("[REST COMMS]: NotFound on reply of DoCreateObject2");
                    return CreateObject2Ret.NotFound;
                }
                else if (webResponse.StatusCode == HttpStatusCode.OK)
                {
                    forwardingAcknowledged = AcknowledgesForwarding(webResponse, nonceID);
                    ReadTakenHeldRiders(webResponse, heldRiders);
                    return CreateObject2Ret.Ok;
                }
                else
                {
                    m_log.WarnFormat("[REST COMMS]: Error on reply of DoCreateObject2 {0}", reply);
                    return CreateObject2Ret.Error;
                }
            }
            catch (WebException ex)
            {
                refused = IsRegionNotAtAddress(ex);   // the connection is made when the request is sent, so a refused one surfaces here
                m_log.InfoFormat("[REST COMMS]: exception on reply of DoCreateObject2 {0} Sz {1}", ex, objectCreateRequest.ContentLength);
                PooledResponse response = (PooledResponse)ex.Response;
                if (response != null)
                {
                    if (response.StatusCode == HttpStatusCode.Forbidden)
                    {
                        m_log.InfoFormat("[REST COMMS]: Entry denied on reply of DoCreateObject2");
                        return CreateObject2Ret.AccessDenied;
                    }
                    else if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        m_log.InfoFormat("[REST COMMS]: NotFound on reply of DoCreateObject2");
                        return CreateObject2Ret.NotFound;
                    }
                    else if (response.StatusCode == HttpStatusCode.OK)
                    {
                        forwardingAcknowledged = AcknowledgesForwarding(response, nonceID);
                        ReadTakenHeldRiders(response, heldRiders);
                        return CreateObject2Ret.Ok;
                    }
                    else
                    {
                        m_log.Error("[REST COMMS]: Error on reply of DoCreateObject2: " + ex.Message);
                        return CreateObject2Ret.Error;
                    }
                }
            }

            return CreateObject2Ret.Error;
        }

        public bool DoDeleteObject2Call(RegionInfo region, UUID sogId, long nonceID)
        {
            ulong regionHandle = GetRegionHandle(region.RegionHandle);
            string uri = "http://" + region.ExternalHostName + ":" + region.HttpPort + "/object2/" + sogId + "/" + regionHandle.ToString() + "/";

            PooledRequest request = GridKeyRequest.Create(uri, _gridSendKey);
            request.Method = "DELETE";
            request.Timeout = CREATE_OBJECT_TIMEOUT;
            request.ReadWriteTimeout = CREATE_OBJECT_TIMEOUT;

            request.Headers["x-nonce-id"] = nonceID.ToString();

            try
            {
                WebResponse webResponse = request.GetResponse();
                if (webResponse == null)
                {
                    m_log.Info("[REST COMMS]: Null reply on remote object delete ");
                    return false;
                }

                StreamReader sr = new StreamReader(webResponse.GetResponseStream());
                //reply = sr.ReadToEnd().Trim();
                sr.ReadToEnd().Trim();
                sr.Close();
                //m_log.InfoFormat("[REST COMMS]: DoDeleteObject2Call reply was {0} ", reply);
                return true;
            }
            catch (WebException ex)
            {
                m_log.InfoFormat("[REST COMMS]: exception on reply of remote object delete {0}", ex.Message);
            }

            return false;
        }

        public bool SendUpdateEstateInfo(RegionInfo region)
        {
            string uri = "http://" + region.ExternalHostName + ":" + region.HttpPort + "/region/" + region.RegionID + "/" + region.RegionHandle + "/UpdateEstateInfo/";
            //m_log.Debug("   >>> DoSendUpdateEstateInfoCall <<< " + uri);

            PooledRequest sendUpdateEstateInfoRequest = GridKeyRequest.Create(uri, _gridSendKey);
            sendUpdateEstateInfoRequest.Method = "POST";
            sendUpdateEstateInfoRequest.ContentType = "application/json";
            sendUpdateEstateInfoRequest.Timeout = 10000;


            // Fill it in
            OSDMap args = new OSDMap();
            string strBuffer = String.Empty;
            byte[] buffer = new byte[1];
            try
            {
                strBuffer = OSDParser.SerializeJsonString(args);
                UTF8Encoding str = new UTF8Encoding();
                buffer = str.GetBytes(strBuffer);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[REST COMMS]: Exception thrown on serialization of DoSendUpdateEstateInfoCall: {0}", e.Message);
                // ignore. buffer will be empty, caller should check.
            }

            Stream os = null;
            try
            { // send the Post
                sendUpdateEstateInfoRequest.ContentLength = buffer.Length;   //Count bytes to send
                os = sendUpdateEstateInfoRequest.GetRequestStream();
                os.Write(buffer, 0, buffer.Length);         //Send it
                os.Close();
                //m_log.InfoFormat("[REST COMMS]: Posted DoSendUpdateEstateInfoCall request to remote sim {0}", uri);
            }
            //catch (WebException ex)
            catch
            {
                //m_log.InfoFormat("[REST COMMS]: Bad send on DoSendUpdateEstateInfoCall {0}", ex.Message);
                return false;
            }

            // Let's wait for the response
            //m_log.Info("[REST COMMS]: Waiting for a reply after DoSendUpdateEstateInfoCall");
            try
            {
                WebResponse webResponse = sendUpdateEstateInfoRequest.GetResponse();
                if (webResponse == null)
                {
                    m_log.Info("[REST COMMS]: Null reply on DoSendUpdateEstateInfoCall post");
                    return false;
                }

                StreamReader sr = new StreamReader(webResponse.GetResponseStream());
                //reply = sr.ReadToEnd().Trim();
                sr.ReadToEnd().Trim();
                sr.Close();
                //m_log.InfoFormat("[REST COMMS]: DoSendUpdateEstateInfoCall reply was {0} ", reply);
                return true;
            }
            catch (WebException ex)
            {
                m_log.InfoFormat("[REST COMMS]: exception on reply of DoSendUpdateEstateInfoCall {0}", ex.Message);
            }

            return false;
        }

        #region Hyperlinks

        public virtual ulong GetRegionHandle(ulong handle)
        {
            return handle;
        }

        public virtual bool IsHyperlink(ulong handle)
        {
            return false;
        }

        #endregion /* Hyperlinks */

        public static OSDMap GetOSDMap(string data)
        {
            OSDMap args = null;
            try
            {
                OSD buffer;
                // We should pay attention to the content-type, but let's assume we know it's Json
                buffer = OSDParser.DeserializeJson(data);
                if (buffer.Type == OSDType.Map)
                {
                    args = (OSDMap)buffer;
                    return args;
                }
                else
                {
                    // uh?
                    System.Console.WriteLine("[REST COMMS]: Got OSD of type " + buffer.Type.ToString());
                    return null;
                }
            }
            catch (Exception ex)
            {
                System.Console.WriteLine("[REST COMMS]: exception on parse of REST message " + ex.Message);
                return null;
            }
        }


    }
}
