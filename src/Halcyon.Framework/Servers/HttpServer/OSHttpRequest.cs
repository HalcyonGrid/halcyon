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
 *     * Neither the name of the OpenSimulator Project nor the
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
using System.Net;
using System.Reflection;
using System.Text;
using System.Web;
//using HttpServer;
using log4net;

namespace Halcyon.Framework.Servers.HttpServer
{
    public class OSHttpRequest
    {
        //private static readonly ILog _log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public HttpListenerRequest Request { get; set; }

        /// <summary>
        /// Used when logging packet messages.  A sequence number to identify the request.
        /// </summary>
        public uint SeqNo { get; set; }

        /// <summary>
        /// Start Time for the request
        /// </summary>
        public int StartTime { get; set; }

        /// <summary>
        /// End Time for the request. When we finished processing. Doesnt include transmission time.
        /// </summary>
        public int EndTime { get; set; }

        /// <summary>
        /// For the request metric (<see cref="HttpMetrics"/>): the clock reading when the server took the request, and the name of the
        /// handler that took it (never the path). Set by <see cref="BaseHttpServer"/>.
        /// </summary>
        public long MetricsStartTimestamp { get; set; }

        /// <summary>The <c>http.route</c> of the request: null until a handler takes it, which the metric reports as unmatched.</summary>
        public string MetricsRoute { get; set; }

        public string[] AcceptTypes 
        {
            get { return (Request.AcceptTypes); }
        }

        public Encoding ContentEncoding 
        {
            get { return (Request.ContentEncoding); }
        }

        public virtual long ContentLength
        {
            get { return (Request.ContentLength64); }
        }

        public string ContentType 
        { 
            get { return (Request.ContentType); }
        }

        public CookieCollection Cookies 
        {
            get { return (Request.Cookies); }
        }

        public bool HasEntityBody
        {
            get { return ContentLength != 0; }
        }

        public NameValueCollection Headers 
        {
            get { return (Request.Headers); }
        }

        public string HttpMethod 
        {
            get { return (Request.HttpMethod); }
        }

        public Stream InputStream
        {
            get { return (Request.InputStream); }
        }

        public bool KeepAlive 
        {
            get { return (Request.KeepAlive); }
        } 
        
        public NameValueCollection QueryString 
        {
            get { return (Request.QueryString); }
        }

        public Uri Url 
        {
            get { return (Request.Url); }
        }

        public string RawUrl
        {
            get { return Url.AbsolutePath; }
        }

        private IPEndPoint m_clientEndPoint;

        /// <summary>
        /// The address of the caller: the TCP peer, unless a server that lists trusted proxies (<see cref="ResolveClient"/>, brief 35 stage 2) found
        /// the real client behind one. Every handler that decides by address reads it here, and nothing else reads the peer or the header.
        /// </summary>
        public IPEndPoint RemoteIPEndPoint
        {
            get { return m_clientEndPoint ?? Request.RemoteEndPoint; }
        }

        /// <summary>
        /// Works out the client behind the trusted proxies of the server that took the request (<see cref="ForwardedAddress.Resolve"/>), once,
        /// before any handler runs. With no proxies this does nothing, and <see cref="RemoteIPEndPoint"/> is the peer as it always was.
        /// </summary>
        public ForwardedOutcome ResolveClient(TrustedProxies proxies)
        {
            if (proxies == null || proxies.Count == 0)
                return ForwardedOutcome.NotBehindProxy;

            try
            {
                // The values of the header that the listener gives, one string per line it kept. The managed HttpListener keeps only the LAST
                // X-Forwarded-For line of a request (verified, brief 35 review F2; a folded line is rejected), so on this server only the last line
                // is seen: right for a proxy that appends to the one line or puts its own line last; a chain that adds one line per proxy ends in
                // the last proxy's line (a listed proxy: unknown, refused). Kestrel, the admin API's listener, gives every line. Resolve ignores
                // the values unless the peer is a trusted proxy.
                ForwardedResult result = ForwardedAddress.Resolve(Request.RemoteEndPoint, Request.Headers.GetValues(ForwardedAddress.HeaderName), proxies);

                m_clientEndPoint = result.Endpoint;
                return result.Outcome;
            }
            catch (Exception)
            {
                // Whatever went wrong, nobody is trusted on the strength of it.
                m_clientEndPoint = new IPEndPoint(ForwardedAddress.Unknown, 0);
                return ForwardedOutcome.NoUsableHeader;
            }
        }

        public string UserAgent 
        {
            get { return (Request.UserAgent); }
        }

        public OSHttpRequest() {}

        public OSHttpRequest(HttpListenerRequest req)
        {
            Request = req;
        }

        public override string ToString()
        {
            StringBuilder me = new StringBuilder();
            me.Append(String.Format("OSHttpRequest: {0} {1}\n", HttpMethod, RawUrl));
            foreach (string k in Headers.AllKeys)
            {
                me.Append(String.Format("    {0}: {1}\n", k, Headers[k]));
            }
            if (null != RemoteIPEndPoint)
            {
                me.Append(String.Format("    IP: {0}\n", RemoteIPEndPoint));
            }

            return me.ToString();
        }
    }
}
