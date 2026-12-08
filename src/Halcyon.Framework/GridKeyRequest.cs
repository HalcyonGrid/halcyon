using System;
using System.Net;
using System.Net.Http;
using System.Threading;

namespace Halcyon.Framework
{
    /// <summary>
    /// The one way a region makes an HTTP request that carries the grid key (handoff brief 64 follow-up): the request has <c>Authorization: Basic base64(key:key)</c> and <b>never follows a redirect</b>.
    /// <see cref="HttpWebRequest"/> follows up to 50 redirects by default, so a peer (or a proxy or a compromised host in front of one) that answers 302 could make the sender call any address
    /// the answer names (measured on this runtime: it drops <c>Authorization</c> when the redirect leaves the host and port, and keeps it for a redirect to another path of the same one; the other headers of a
    /// call, such as the nonce, go on either way). A 3xx answer is returned to the caller as the answer it is (an empty reply to a call that expects a body), as for <see cref="XmlRpcWire"/>.
    /// <c>InterregionSendersGuardTests</c> fails the build when a key-carrying request in src/ is made any other way.
    /// </summary>
    public static class GridKeyRequest
    {
        /// <summary>
        /// The one pooled client for every call between regions and to the grid services (the forwarded controls, the crossing calls, and, through <see cref="PooledRequest"/>, the rest of <c>RegionClient</c>, the chat relay, the
        /// neighbour messages and the XML-RPC senders), so that calls to one peer share connections whatever their time-outs. An <see cref="HttpWebRequest"/> did not (handoff brief 123 item G5): the runtime shares one client
        /// between them only while every request has the same redirect, time-out and proxy settings, and a global <c>ServicePointManager.ServerCertificateValidationCallback</c> (the script HTTP module used to add one) ends
        /// sharing altogether, so each call opened a connection. Never follows a redirect, takes no system proxy (a call between two regions of a grid), has no time-out of its own (the caller cancels), and re-resolves a name every
        /// two minutes. <c>AllowAutoRedirect = false</c> is what <c>InterregionSendersGuardTests</c> looks for in a file that builds a request with the key.
        /// </summary>
        public static readonly HttpClient Pooled = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };

        /// <summary>A request for <see cref="Pooled"/> with the key in the <c>Authorization</c> header.</summary>
        /// <param name="uri">The address of the other region.</param>
        /// <param name="gridKey">The sender's <c>grid_send_key</c>.</param>
        public static HttpRequestMessage CreateMessage(HttpMethod method, string uri, string gridKey)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, uri);
            request.Headers.TryAddWithoutValidation("Authorization", Util.GenerateHttpAuthorization(gridKey));
            return request;
        }

        /// <summary>
        /// A key-carrying call sent through <see cref="Pooled"/> with the shape of an <see cref="HttpWebRequest"/> (<see cref="PooledRequest"/>): the call shares its connection with the others to the same region and
        /// never follows a redirect.
        /// </summary>
        /// <param name="uri">The address of the other region.</param>
        /// <param name="gridKey">The sender's <c>grid_send_key</c>.</param>
        public static PooledRequest Create(string uri, string gridKey)
        {
            PooledRequest request = new PooledRequest(uri);
            request.Headers[HttpRequestHeader.Authorization] = Util.GenerateHttpAuthorization(gridKey);
            return request;
        }
    }
}
