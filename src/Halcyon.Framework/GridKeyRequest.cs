using System.Net;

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
