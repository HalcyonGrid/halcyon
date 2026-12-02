using System;
using System.Collections;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using log4net;
using Halcyon.Framework;
using XmlRpcCore;

namespace Halcyon.ImBridge.Grid
{
    /// <summary>
    /// The bridge's side of how a region delivers an instant message (brief 41 stage 1 item 3; <c>MessageTransferModule.SendGridInstantMessageViaXMLRPCAsync</c> is the model):
    /// the user server's <c>get_user_by_name</c>, <c>get_user_by_uuid</c> and <c>get_agent_by_uuid</c> (the user server trusts this process's address, <c>trustednetworks.txt</c>
    /// there), the grid server's <c>simulator_data_request</c> for a region by handle, and <c>grid_instant_message</c> to the region's HTTP port, each as XML-RPC through the
    /// repository's <see cref="XmlRpcWire"/> over an <see cref="HttpClient"/>. Every call has a timeout and is asynchronous (docs/service-host.md: nothing blocks a
    /// request thread), no lock is held across a call, and a failure is a <see cref="GridCallException"/> that names a kind and never an address, a body or a name.
    /// <para>
    /// The retry rule is the region's, made stateless: look the agent up, look the region up, send; if the region says no (or does not answer within
    /// <c>regionTimeout</c>), look the agent up again and try once more <b>only if the answer is a different region</b>. The region keeps a per-process map of where agents were and
    /// retries up to five times; the bridge keeps none, so the second lookup is what the map was for, and the same region is never tried twice: the "fast failure for a region that
    /// just failed". Nothing is queued: an IM that cannot be delivered is the caller's to report (the phone is told).
    /// </para>
    /// </summary>
    internal sealed class GridClient : IDisposable
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(GridClient));

        private readonly HttpClient m_http;
        private readonly string m_userServerUrl;
        private readonly string m_gridServerUrl;
        private readonly TimeSpan m_callTimeout;
        private readonly TimeSpan m_regionTimeout;
        private readonly string m_gridKey;

        /// <param name="gridKey">The grid key the regions expect on a <c>grid_instant_message</c> call (<c>Authorization: Basic base64(key:key)</c>, checked before the region reads the body: handoff brief 64 stage a). Null or empty sends none, and a region refuses the call.</param>
        public GridClient(string userServerUrl, string gridServerUrl, TimeSpan callTimeout, TimeSpan regionTimeout, string gridKey = null)
        {
            m_userServerUrl = userServerUrl.TrimEnd('/');
            m_gridServerUrl = gridServerUrl.TrimEnd('/');
            m_callTimeout = callTimeout;
            m_regionTimeout = regionTimeout;
            m_gridKey = gridKey;

            // Inside the grid, never through a proxy and never following a redirect; each call carries its own timeout, so the client's is off.
            m_http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = Timeout.InfiniteTimeSpan,
                MaxResponseContentBufferSize = 1 << 20,
            };
        }

        public void Dispose()
        {
            m_http.Dispose();
        }

        // ---- the user server -----------------------------------------------------------------------------------------------------------

        /// <summary>The account named by two words, or null when there is none. <c>get_user_by_name</c> takes one string and splits it on a space.</summary>
        public async Task<AvatarName> GetUserByNameAsync(string first, string last, CancellationToken cancellationToken)
        {
            Hashtable reply = await CallAsync(m_userServerUrl, "get_user_by_name", new Hashtable { ["avatar_name"] = first + " " + last }, m_callTimeout, cancellationToken).ConfigureAwait(false);
            return ReadProfile(reply);
        }

        /// <summary>The account with this id, or null.</summary>
        public async Task<AvatarName> GetUserByIdAsync(Guid id, CancellationToken cancellationToken)
        {
            Hashtable reply = await CallAsync(m_userServerUrl, "get_user_by_uuid", new Hashtable { ["avatar_uuid"] = id.ToString() }, m_callTimeout, cancellationToken).ConfigureAwait(false);
            return ReadProfile(reply);
        }

        /// <summary>Where the agent is according to the user server (a fresh read, as the region's <c>GetUserAgent(id, true)</c>), or null when there is no such agent.</summary>
        public async Task<AgentState> GetAgentAsync(Guid id, CancellationToken cancellationToken)
        {
            Hashtable reply = await CallAsync(m_userServerUrl, "get_agent_by_uuid", new Hashtable { ["avatar_uuid"] = id.ToString() }, m_callTimeout, cancellationToken).ConfigureAwait(false);
            if (IsUnknownUser(reply))
                return null;

            if (reply["agent_online"] is not string online || reply["handle"] is not string handle || !ulong.TryParse(handle, out ulong value))
                throw new GridCallException("bad reply");
            return new AgentState(String.Equals(online, "TRUE", StringComparison.Ordinal), value);
        }

        private static bool IsUnknownUser(Hashtable reply)
        {
            if (!reply.ContainsKey("error_type"))
                return false;
            if (reply["error_type"] as string == "unknown_user")
                return true;
            // The trust manager's "access_denied" is not "no such avatar": the user server does not trust this process's address.
            throw new GridCallException(reply["error_type"] as string == "access_denied" ? "refused" : "bad reply");
        }

        private static AvatarName ReadProfile(Hashtable reply)
        {
            if (IsUnknownUser(reply))
                return null;

            if (reply["uuid"] is not string id || !Guid.TryParse(id, out Guid guid) || reply["firstname"] is not string first || reply["lastname"] is not string last)
                throw new GridCallException("bad reply");
            return new AvatarName(guid, first, last);
        }

        // ---- the grid server and the regions --------------------------------------------------------------------------------------------

        /// <summary>The region a handle names, or null when the grid server does not know it.</summary>
        public async Task<RegionAddress> GetRegionAsync(ulong handle, CancellationToken cancellationToken)
        {
            Hashtable reply = await CallAsync(m_gridServerUrl, "simulator_data_request", new Hashtable { ["region_handle"] = handle.ToString() }, m_callTimeout, cancellationToken).ConfigureAwait(false);
            if (reply.ContainsKey("error"))
                return null;

            if (reply["sim_ip"] is not string host || String.IsNullOrWhiteSpace(host) || reply["http_port"] is not string port || !int.TryParse(port, out int httpPort) || httpPort <= 0 || httpPort > 65535)
                throw new GridCallException("bad reply");
            return new RegionAddress(host, httpPort);
        }

        /// <summary>
        /// Delivers a plain text IM the way a region would. <see cref="DeliveryResult.NotOnline"/> when the user server says the agent is not logged in (or has no such account);
        /// <see cref="DeliveryResult.Failed"/> when it is online and no region took the message or a service did not answer. Never throws for a grid failure.
        /// </summary>
        public async Task<DeliveryResult> DeliverAsync(GridIm im, CancellationToken cancellationToken)
        {
            ulong tried = 0;
            bool triedAny = false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                AgentState agent;
                try
                {
                    agent = await GetAgentAsync(im.To, cancellationToken).ConfigureAwait(false);
                }
                catch (GridCallException e)
                {
                    Log.Warn("[IM BRIDGE] The user server did not answer an agent lookup (" + e.Message + ").");
                    return DeliveryResult.Failed;
                }

                if (agent == null || !agent.Online)
                    return DeliveryResult.NotOnline;

                // The same region that just refused is not tried again: it is the answer the region's own loop ends on.
                if (triedAny && agent.Handle == tried)
                    return DeliveryResult.Failed;

                RegionAddress region;
                try
                {
                    region = await GetRegionAsync(agent.Handle, cancellationToken).ConfigureAwait(false);
                }
                catch (GridCallException e)
                {
                    Log.Warn("[IM BRIDGE] The grid server did not answer a region lookup (" + e.Message + ").");
                    return DeliveryResult.Failed;
                }

                if (region == null)
                {
                    Log.Warn("[IM BRIDGE] The grid server does not know the region of an online agent.");
                    return DeliveryResult.Failed;
                }

                tried = agent.Handle;
                triedAny = true;
                if (await SendToRegionAsync(region, im, cancellationToken).ConfigureAwait(false))
                    return DeliveryResult.Delivered;
            }

            return DeliveryResult.Failed;
        }

        private async Task<bool> SendToRegionAsync(RegionAddress region, GridIm im, CancellationToken cancellationToken)
        {
            Hashtable data = new Hashtable
            {
                ["from_agent_id"] = im.From.ToString(),
                ["from_agent_session"] = Guid.Empty.ToString(),   // kept for compatibility, as the region sends it
                ["to_agent_id"] = im.To.ToString(),
                ["im_session_id"] = Xor(im.From, im.To).ToString(),
                ["timestamp"] = im.Timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["from_agent_name"] = Xmpp.Stanzas.Clean(im.FromName),
                ["message"] = Xmpp.Stanzas.Clean(im.Text),
                ["dialog"] = Convert.ToBase64String(new byte[] { 0 }),    // MessageFromAgent: nothing else is ever sent
                ["from_group"] = "FALSE",
                ["offline"] = Convert.ToBase64String(new byte[] { 0 }),
                ["parent_estate_id"] = "0",
                ["position_x"] = "0",
                ["position_y"] = "0",
                ["position_z"] = "0",
                ["region_id"] = Guid.Empty.ToString(),
                ["binary_bucket"] = String.Empty,
                ["region_handle"] = 0,   // not used any more by the region; the region still sends it
            };

            try
            {
                Hashtable reply = await CallAsync("http://" + region.Host + ":" + region.HttpPort, "grid_instant_message", data, m_regionTimeout, cancellationToken, m_gridKey).ConfigureAwait(false);
                return reply["success"] is string success && String.Equals(success, "TRUE", StringComparison.Ordinal);
            }
            catch (GridCallException e)
            {
                Log.Warn("[IM BRIDGE] A region did not take an instant message (" + e.Message + ").");
                return false;
            }
        }

        /// <summary>The two ids xor-ed: a one-to-one conversation's session id, which is how a viewer puts both sides in one tab.</summary>
        internal static Guid Xor(Guid a, Guid b)
        {
            byte[] left = a.ToByteArray(), right = b.ToByteArray();
            for (int i = 0; i < left.Length; i++)
                left[i] ^= right[i];
            return new Guid(left);
        }

        // ---- XML-RPC ---------------------------------------------------------------------------------------------------------------------

        /// <summary>
        /// One XML-RPC call: the request built and read with the repository's XML-RPC library (UTF-8, so an accent or an emoji in a message arrives whole), a timeout of its own,
        /// a reply that must be a struct. <see cref="GridCallException"/> names <c>timeout</c>, <c>unreachable</c> or <c>bad reply</c>; the user server's access-denied is
        /// told apart by the caller.
        /// </summary>
        private async Task<Hashtable> CallAsync(string baseUrl, string method, Hashtable data, TimeSpan timeout, CancellationToken cancellationToken, string gridKey = null)
        {
            byte[] body;
            try
            {
                body = Serialize(new XmlRpcRequest(method, new ArrayList { data }));
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException || e is XmlException)
            {
                throw new GridCallException("bad request");
            }

            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                limit.CancelAfter(timeout);
                string text;
                try
                {
                    using (ByteArrayContent content = new ByteArrayContent(body))
                    {
                        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/xml");
                        using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, baseUrl + Util.XmlRpcRequestPrefix(method)) { Content = content })
                        {
                            // A call to a region carries the grid key as the region's interregion calls do; the user and grid servers are called as they always were.
                            if (!String.IsNullOrEmpty(gridKey))
                                request.Headers.TryAddWithoutValidation("Authorization", Util.GenerateHttpAuthorization(gridKey));
                            using (HttpResponseMessage response = await m_http.SendAsync(request, limit.Token).ConfigureAwait(false))
                            {
                                if (!response.IsSuccessStatusCode)
                                    throw new GridCallException("bad reply");
                                text = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new GridCallException("timeout");
                }
                catch (HttpRequestException)
                {
                    throw new GridCallException("unreachable");
                }
                catch (IOException)
                {
                    throw new GridCallException("unreachable");
                }

                try
                {
                    XmlRpcResponse response = XmlRpcWire.DeserializeResponse(new StringReader(text));
                    if (response.IsFault || response.Value is not Hashtable reply)
                        throw new GridCallException("bad reply");
                    return reply;
                }
                catch (Exception e) when (e is XmlException || e is XmlRpcException || e is InvalidCastException || e is FormatException || e is InvalidOperationException)
                {
                    throw new GridCallException("bad reply");
                }
            }
        }

        private static byte[] Serialize(XmlRpcRequest request)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                // UTF-8 and declared as such: the legacy writer sent ASCII and turned every other character into a question mark.
                XmlTextWriter writer = new XmlTextWriter(stream, new UTF8Encoding(false));
                new XmlRpcRequestSerializer().Serialize(writer, request);
                writer.Flush();
                return stream.ToArray();
            }
        }
    }
}
