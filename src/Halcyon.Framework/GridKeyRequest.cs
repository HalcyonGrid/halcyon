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
        /// The one pooled client for a key-carrying call that is made often (the forwarded controls: up to 40 a second for 5 s), so that its messages share connections. An <see cref="HttpWebRequest"/> made while a global
        /// <c>ServicePointManager.ServerCertificateValidationCallback</c> is set (a region process always has one: the script HTTP module adds it) is not sent through the runtime's shared client but through one of its
        /// own, and so opens a connection for each. Never follows a redirect, takes no system proxy (a call between two regions of a grid), has no time-out of its own (the caller cancels), and re-resolves a name every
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

        /// <param name="uri">The address of the other region.</param>
        /// <param name="gridKey">The sender's <c>grid_send_key</c>.</param>
        public static HttpWebRequest Create(string uri, string gridKey)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
            request.AllowAutoRedirect = false;
            request.Headers[HttpRequestHeader.Authorization] = Util.GenerateHttpAuthorization(gridKey);
            return request;
        }
    }
}
