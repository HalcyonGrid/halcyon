using System;
using System.Collections.Specialized;

namespace Halcyon.Framework.Servers.HttpServer
{
    /// <summary>
    /// What the server checks about a request <b>before it reads the body</b> (handoff brief 64 stage a): a handler registered with a guard is called only for a request whose headers
    /// <see cref="Authorize"/> accepts and whose body is no longer than <see cref="MaxRequestBytes"/>. A refused request is answered <c>401</c> or <c>413</c> from the headers alone: the body is
    /// never read, so a caller without the grid key costs the region a header parse and no more.
    /// </summary>
    public sealed class HttpHandlerGuard
    {
        /// <summary>Decides from the request's headers alone; null accepts every request. Returning false answers <c>401</c>.</summary>
        public Func<NameValueCollection, bool> Authorize { get; set; }

        /// <summary>The most bytes of body the server reads for the handler; 0 reads whatever arrives. A request that declares more, or sends more without declaring it, is answered <c>413</c>.</summary>
        public long MaxRequestBytes { get; set; }
    }
}
