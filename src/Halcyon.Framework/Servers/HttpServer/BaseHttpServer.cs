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
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Xml;
using log4net;
using XmlRpcCore;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using System.IO.Compression;

namespace Halcyon.Framework.Servers.HttpServer
{
    public class BaseHttpServer : IHttpServer
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// Gets or sets the debug level.
        /// </summary>
        /// <value>
        /// See MainServer.DebugLevel.
        /// </value>
        public int DebugLevel { get; set; }

        private volatile uint RequestNumber = 0;

        protected HttpListener m_httpListener;
        protected Dictionary<string, XmlRpcMethod> m_rpcHandlers = new Dictionary<string, XmlRpcMethod>();
        protected Dictionary<string, bool> m_rpcHandlersKeepAlive = new Dictionary<string, bool>();
        protected Dictionary<string, LLSDMethod> m_llsdHandlers = new Dictionary<string, LLSDMethod>();
        protected Dictionary<string, IRequestHandler> m_streamHandlers = new Dictionary<string, IRequestHandler>();
        protected Dictionary<string, GenericHTTPMethod> m_HTTPHandlers = new Dictionary<string, GenericHTTPMethod>();
        // The checks made before a generic HTTP handler's body is read, by the same key as the handler (handoff brief 64 stage a).
        protected Dictionary<string, HttpHandlerGuard> m_HTTPHandlerGuards = new Dictionary<string, HttpHandlerGuard>();

        /// <summary>
        /// The most bytes of body the body-dispatched XML-RPC entry (a POST to any path with no stream handler of its own: the method is named inside the body) reads, <see cref="DefaultBodyBytes"/> unless set; 0 reads whatever
        /// arrives. A request that declares more, or sends more without declaring it, is answered <c>413</c> without being read to the end. The region sets it (it hosts the interregion calls and
        /// <c>llRemoteData</c> on a port the whole network can reach).
        /// </summary>
        public long MaxXmlRpcRequestBytes { get; set; } = DefaultBodyBytes;

        /// <summary>
        /// The most bytes of body an LLSD handler's request (a POST with an LLSD content type to a path an LLSD handler is registered for) reads: the same rules and the same default as
        /// <see cref="MaxXmlRpcRequestBytes"/>. The region sets it from <c>InterregionBounds.LlsdBytes</c>.
        /// </summary>
        public long MaxLlsdRequestBytes { get; set; } = DefaultBodyBytes;

        /// <summary>
        /// What a server nobody configured reads at most for a body-dispatched request: 1 MiB, which holds the largest message the grid, user and messaging servers' own senders make
        /// (the greatest is a grid or user server XML-RPC call carrying one avatar's or region's record: a few KiB; the region's <c>expect_user</c> with a full appearance is the biggest, at
        /// <c>InterregionBounds.XmlRpcControlBytes</c>, which is the same 1 MiB). Setting a property to 0 reads whatever arrives, as before.
        /// </summary>
        public const long DefaultBodyBytes = 1024 * 1024;

        // The Main Thread Pool
        protected const int c_ThreadIdleTimeout = 1000;
        protected const int c_ThreadPoolMaxSize = 64;
        protected const int c_ThreadPoolMinSize = 2;
        // Made by Start and shut down by Stop: a pool starts its c_ThreadPoolMinSize threads at once, and a server that was
        // built (or stopped) and dropped must not leave them running (a full test run left 2 per scene and ran out of memory).
        protected volatile WorkPool m_Threads;

        protected uint m_port;
        protected string m_hostName;

        protected IPAddress m_listenIPAddress = IPAddress.Any;

        private TrustedProxies m_trustedProxies = TrustedProxies.None;
        private long m_lastNoForwardedWarning = long.MinValue;

        /// <summary>
        /// The proxies whose <c>X-Forwarded-For</c> this server believes (the user server's <c>[UserServer] trusted_proxies</c>, brief 35 stage 2).
        /// None by default: the header is then never read and every handler sees the TCP peer, as it always did.
        /// </summary>
        public TrustedProxies TrustedProxies
        {
            get { return m_trustedProxies; }
            set { m_trustedProxies = value ?? TrustedProxies.None; }
        }

        /// <summary>One warning a minute, however many calls: a trusted proxy that sends no usable header makes every trust-guarded call refuse.</summary>
        private void WarnNoForwardedAddress()
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref m_lastNoForwardedWarning);
            if (last != long.MinValue && now - last < 60000)
                return;
            if (Interlocked.CompareExchange(ref m_lastNoForwardedWarning, now, last) != last)
                return;

            m_log.WarnFormat("[BASE HTTP SERVER]: A trusted proxy sent no usable {0} header (missing, malformed in its rightmost 16 entries or 1,024 characters, or only proxies): "
                + "its calls are treated as from an unknown address, which the trusted-network checks refuse. Check the proxy's configuration (docs/security.md). "
                + "This warning is given once a minute.", ForwardedAddress.HeaderName);
        }

        public uint Port
        {
            get { return m_port; }
        }

        public IPAddress ListenIPAddress
        {
            get { return m_listenIPAddress; }
            set { m_listenIPAddress = value; }
        }

        public string HostName
        {
            get { return m_hostName; }
            set { m_hostName = value; }
        }

        public string FullHostName
        {
            get { return "http://" + m_hostName; }
        }

        /// <summary>
        /// A well-formed URI for the host region server (namely "http://ExternalHostName:Port): this process's own address, which other Halcyon
        /// processes and <c>llRequestURL</c> use. What a viewer is handed is <see cref="PublicServerURI"/>.
        /// </summary>
        public string ServerURI
        {
            get { return "http://" + m_hostName + ":" + m_port.ToString(); }
        }

        private string m_publicUrl;

        /// <summary>
        /// <c>[Network] public_url</c> (ADR 0030): the address viewers reach this listener at when a proxy terminates TLS in front of it,
        /// <c>scheme://host[:port]</c> with no trailing slash, already validated (<see cref="Halcyon.Framework.PublicUrlSetting"/>); null or empty when none.
        /// It changes only <see cref="PublicServerURI"/>.
        /// </summary>
        public string PublicUrl
        {
            get { return m_publicUrl; }
            set { m_publicUrl = String.IsNullOrEmpty(value) ? null : value; }
        }

        /// <summary>
        /// The address a <b>viewer</b> is handed for what this listener serves: the seed response's capabilities and the upload URLs. It is
        /// <see cref="PublicUrl"/> when one is set and <see cref="ServerURI"/> when not, so with nothing configured it is what it always was.
        /// Everything one Halcyon process calls on another, and <c>llRequestURL</c>, stay on <see cref="ServerURI"/> (ADR 0030 points 3 and 6).
        /// </summary>
        public string PublicServerURI
        {
            get { return m_publicUrl ?? ServerURI; }
        }

        public bool IsRunning
        {
            get { return m_httpListener.IsListening; }
        }

        public BaseHttpServer(uint port, IPAddress ipaddr)
        {
            m_port = port;

            if (ipaddr == null)
                m_listenIPAddress = IPAddress.Any;
            else
                m_listenIPAddress = ipaddr;
        }

        /// <summary>
        /// Add a stream handler to the http server.  If the handler already exists, then nothing happens.
        /// </summary>
        /// <param name="handler"></param>
        public void AddStreamHandler(IRequestHandler handler)
        {
            string httpMethod = handler.HttpMethod;
            string path = handler.Path;
            string handlerKey = GetHandlerKey(httpMethod, path);

            lock (m_streamHandlers)
            {
                if (!m_streamHandlers.ContainsKey(handlerKey))
                {
                    // m_log.DebugFormat("[BASE HTTP SERVER]: Adding handler key {0}", handlerKey);
                    m_streamHandlers.Add(handlerKey, handler);
                }
            }
        }

        public List<string> GetStreamHandlerKeys()
        {
            lock (m_streamHandlers)
                return new List<string>(m_streamHandlers.Keys);
        }

        private static string GetHandlerKey(string httpMethod, string path)
        {
            return httpMethod + ":" + path;
        }

        public bool AddXmlRPCHandler(string method, XmlRpcMethod handler)
        {
            return AddXmlRPCHandler(method, handler, true);
        }

        public bool AddXmlRPCHandler(string method, XmlRpcMethod handler, bool keepAlive)
        {
            lock (m_rpcHandlers)
            {
                m_rpcHandlers[method] = handler;
                m_rpcHandlersKeepAlive[method] = keepAlive; // default
            }

            return true;
        }

        public XmlRpcMethod GetXmlRPCHandler(string method)
        {
            lock (m_rpcHandlers)
            {
                if (m_rpcHandlers.ContainsKey(method))
                {
                    return m_rpcHandlers[method];
                }
                else
                {
                    return null;
                }
            }
        }

        public List<string> GetXmlRpcHandlerKeys()
        {
            lock (m_rpcHandlers)
                return new List<string>(m_rpcHandlers.Keys);
        }

        public bool AddHTTPHandler(string methodName, GenericHTTPMethod handler)
        {
            return AddHTTPHandler(methodName, handler, null);
        }

        /// <summary>
        /// As <see cref="AddHTTPHandler(string, GenericHTTPMethod)"/>, with the checks made from the headers before the body is read (<see cref="HttpHandlerGuard"/>): used by the interregion
        /// handlers, whose callers hold the grid key and nobody else may make the region read anything.
        /// </summary>
        public bool AddHTTPHandler(string methodName, GenericHTTPMethod handler, HttpHandlerGuard guard)
        {
            //m_log.DebugFormat("[BASE HTTP SERVER]: Registering {0}", methodName);

            lock (m_HTTPHandlers)
            {
                if (!m_HTTPHandlers.ContainsKey(methodName))
                {
                    m_HTTPHandlers.Add(methodName, handler);
                    if (guard != null)
                        m_HTTPHandlerGuards[methodName] = guard;
                    return true;
                }
            }

            //must already have a handler for that path so return false
            return false;
        }

        public List<string> GetHTTPHandlerKeys()
        {
            lock (m_HTTPHandlers)
                return new List<string>(m_HTTPHandlers.Keys);
        }
        public bool AddLLSDHandler(string path, LLSDMethod handler)
        {
            lock (m_llsdHandlers)
            {
                if (!m_llsdHandlers.ContainsKey(path))
                {
                    m_llsdHandlers.Add(path, handler);
                    return true;
                }
            }
            return false;
        }

        public List<string> GetLLSDHandlerKeys()
        {
            lock (m_llsdHandlers)
                return new List<string>(m_llsdHandlers.Keys);
        }

        private void OnRequest(IAsyncResult result)
        {
            if (m_httpListener == null)
                return;

            try
            {
                HttpListenerContext context = m_httpListener.EndGetContext(result);

                // *** Immediately set up the next context
                if (m_httpListener.IsListening)
                    m_httpListener.BeginGetContext(new AsyncCallback(OnRequest), m_httpListener);

                WorkPool threads = m_Threads;
                if (threads == null)
                    return; // stopped while the request was being accepted
                threads.Queue(() => HandleRequest(context));
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[BASE HTTP SERVER]: OnRequest() failed with {0}{1}", e.Message, e.StackTrace);
            }
        }

        /// <summary>
        /// This methods is the start of incoming HTTP request handling.
        /// </summary>
        /// <param name="request"></param>
        /// <param name="response"></param>
        public void HandleRequest(HttpListenerContext context)
        {
            OSHttpRequest request = new OSHttpRequest(context.Request);
            OSHttpResponse response = new OSHttpResponse(context.Response);

            // The caller's address, decided once for every handler (and the ban check, and the address stored with a session): the TCP peer,
            // or the client a trusted proxy names. A server with no trusted proxies (every one but the user server) does nothing here.
            // (A balancer's own health probe carries no header and needs none, so it does not earn the warning.)
            if (m_trustedProxies.Count > 0 && request.ResolveClient(m_trustedProxies) == ForwardedOutcome.NoUsableHeader
                && !request.RawUrl.StartsWith("/health/", StringComparison.Ordinal))
                WarnNoForwardedAddress();

            request.SeqNo = RequestNumber++;
            request.StartTime = Environment.TickCount;
            request.MetricsStartTimestamp = HttpMetrics.Begin();

            string requestMethod = request.HttpMethod;
            string uriString = request.RawUrl;

            IRequestHandler requestHandler = null;
            Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US", true);

            // If they ask for it we'll use it.
            response.KeepAlive = request.KeepAlive;
            response.SendChunked = false;

            string path = request.RawUrl;
            string handlerKey = GetHandlerKey(request.HttpMethod, path);
            byte[] buffer = null;

            try
            {

                if (String.IsNullOrEmpty(request.HttpMethod)) // Can't handle empty requests, not wasting a thread
                {
                    buffer = SendHTML500(response);
                }
                else if (TryGetStreamHandler(handlerKey, out requestHandler))
                {
                    if (DebugLevel >= 3)
                        LogIncomingToStreamHandler(request, requestHandler);

                    request.MetricsRoute = HttpMetrics.RouteOf(requestHandler);
                    response.ContentType = requestHandler.ContentType; // Lets do this defaulting before in case handler has varying content type.

                    if (requestHandler is IAsyncRequestHandler)
                    {
                        //  Call the request handler. The Response is sent Async from the handler
                        IAsyncRequestHandler asyncHandler = requestHandler as IAsyncRequestHandler;
                        asyncHandler.Handle(this, path, request, response);
                        return;
                    }
                    else if (requestHandler is IStreamedRequestHandler)
                    {
                        IStreamedRequestHandler streamedRequestHandler = requestHandler as IStreamedRequestHandler;

                        buffer = streamedRequestHandler.Handle(path, request.InputStream, request, response);
                    }
                    else if (requestHandler is IGenericHTTPHandler)
                    {
                        IGenericHTTPHandler HTTPRequestHandler = requestHandler as IGenericHTTPHandler;
                        Stream requestStream = request.InputStream;

                        string requestBody = null;
                        bool refused = false;
                        long maxBody = (HTTPRequestHandler as BaseHTTPHandler)?.MaxRequestBytes ?? 0;
                        if (maxBody > 0)
                        {
                            if (!RestStreamHandler.TryReadBounded(requestStream, request.ContentLength, maxBody, out requestBody))
                            {
                                refused = true;
                                response.StatusCode = 413;
                                response.ContentType = "text/plain";
                                buffer = new byte[0];
                            }
                        }
                        else
                        {
                            Encoding encoding = Encoding.UTF8;
                            StreamReader reader = new StreamReader(requestStream, encoding);

                            requestBody = reader.ReadToEnd();

                            reader.Close();
                        }
                        //requestStream.Close();

                        if (!refused)
                        {
                        Hashtable keysvals = new Hashtable();
                        Hashtable headervals = new Hashtable();
                        //string host = String.Empty;

                        foreach (string queryname in request.QueryString.AllKeys)
                            keysvals.Add(queryname, request.QueryString[queryname]);

                        foreach (string headername in request.Headers.AllKeys)
                            headervals[headername] = request.Headers[headername];

                        headervals["remote_addr"] = request.RemoteIPEndPoint.ToString();

                        keysvals.Add("requestbody", requestBody);
                        keysvals.Add("headers", headervals);

                        if (keysvals.Contains("method"))
                        {
                            //m_log.Warn("[HTTP]: Contains Method");
                            //string method = (string)keysvals["method"];
                            //m_log.Warn("[HTTP]: " + requestBody);

                        }

                        buffer = DoHTTPGruntWork(HTTPRequestHandler.Handle(path, keysvals), request, response);
                        }
                    }
                    else
                    {
                        IStreamHandler streamHandler = (IStreamHandler)requestHandler;

                        using (MemoryStream memoryStream = new MemoryStream())
                        {
                            streamHandler.Handle(path, request.InputStream, memoryStream, request, response);
                            memoryStream.Flush();
                            buffer = memoryStream.ToArray();
                        }
                    }
                }
                else
                {
                    switch (request.ContentType)
                    {
                        case null:
                        case "text/html":

                            if (DebugLevel >= 3)
                                m_log.DebugFormat(
                                    "[BASE HTTP SERVER]: HTTP IN {0} :{1} {2} content type handler {3} {4} from {5}",
                                    request.SeqNo, Port, request.ContentType, request.HttpMethod, LoggablePath(request.Url.PathAndQuery), request.RemoteIPEndPoint);

                            buffer = HandleHTTPRequest(request, response);
                            break;

                        // An LLSD content type goes to the LLSD route only where an LLSD handler is registered for the path (below): any other path is a body that no handler wants, and it meets the
                        // HTTP handlers' guards (a guarded /agent/ is answered 401 from the headers) or the bounded XML-RPC entry, not a read of its whole body (review of brief 64a).
                        case "application/llsd+xml":
                        case "application/xml+llsd":
                        case "application/llsd+json":
                        case "text/xml":
                        case "application/xml":
                        case "application/json":
                        default:
                            if (DoWeHaveALLSDHandler(request.RawUrl))
                            {
                                if (DebugLevel >= 3)
                                    LogIncomingToContentTypeHandler(request);

                                buffer = HandleLLSDRequests(request, response);
                            }
                            else if (DoWeHaveAHTTPHandler(request.RawUrl))
                            {
                                if (DebugLevel >= 3)
                                    LogIncomingToContentTypeHandler(request);

                                buffer = HandleHTTPRequest(request, response);
                            }
                            else
                            {
                                if (DebugLevel >= 3)
                                    LogIncomingToXmlRpcHandler(request);

                                // generic login request.
                                buffer = HandleXmlRpcRequests(request, response);
                            }

                            break;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[BASE HTTP SERVER] Caught exception while handling request: {0} {1}", path, e);
                buffer = SendHTML500(response);
            }

            SendResponse(request, response, requestHandler, buffer);
        }

        public void SendResponse(OSHttpRequest request, OSHttpResponse response, IRequestHandler requestHandler, byte[] buffer)
        {
            // The request metric: the time to answer, before the reply is sent (HttpMetrics).
            HttpMetrics.Record(request.MetricsStartTimestamp, request.HttpMethod, response.StatusCode, request.MetricsRoute);

            try
            {
                request.InputStream.Close();

                // Do not include the time taken to actually send the response to the caller in the measurement
                // time.  This is to avoid logging when it's the client that is slow to process rather than the
                // server
                request.EndTime = Environment.TickCount;
                // Every month or so this will wrap and give bad numbers, not really a problem
                // since its just for reporting
                int tickdiff = request.EndTime - request.StartTime;

                // Dont log EQG messages.  They always run long due to the way the queue works
                if ((tickdiff > 3000) && (request.Url.AbsolutePath.StartsWith("/CAPS/EQG", StringComparison.Ordinal) == false))
                {
                    m_log.InfoFormat(
                        "[BASE HTTP SERVER]: Slow handling of {0} {1} {2} {3} {4} from {5} took {6}ms",
                        request.SeqNo,
                        request.HttpMethod,
                        LoggablePath(request.Url.AbsolutePath),
                        requestHandler != null ? requestHandler.Name : String.Empty,
                        requestHandler != null ? requestHandler.Description : String.Empty,
                        request.RemoteIPEndPoint,
                        tickdiff);
                }
                else if (DebugLevel >= 4)
                {
                    m_log.DebugFormat(
                        "[BASE HTTP SERVER]: HTTP IN {0} :{1} took {2}ms",
                        request.SeqNo,
                        Port,
                        tickdiff);
                }

                if (buffer != null)
                {          
                    //find the accept encoding key
                    string acceptEncodingKey = null;
                    foreach (string key in request.Headers.AllKeys)
                    {
                        if (key.ToLowerInvariant() == "accept-encoding")
                        {
                            acceptEncodingKey = request.Headers[key];
                        }
                    }

                    // GZip compress the response if the client says they can handle that
                    if (acceptEncodingKey != null &&
                        request.Headers["accept-encoding"].Contains("gzip"))
                    {
                        using (MemoryStream ms = new MemoryStream())
                        {
                            using (GZipStream gs = new GZipStream(ms, CompressionMode.Compress))
                            {
                                gs.Write(buffer, 0, buffer.Length);
                            }

                            buffer = ms.ToArray();
                        }

                        response.AddHeader("Content-Encoding", "gzip");
                    }

                    // Some answers have no body, and HttpListener on Windows throws when one is written ("Bytes to be written exceed the Content-Length") and then never
                    // answers the request; on Linux the bytes are quietly dropped. HEAD has the headers a GET would have, with that Content-Length, and no body; a 1xx, 204 or 304
                    // has neither a body nor a length. Such an answer is closed without a write, the same on both.
                    int status = response.StatusCode;
                    bool isHead = string.Equals(request.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase);
                    bool bodyless = status < 200 || status == 204 || status == 304;

                    if (!response.SendChunked && !(bodyless && !isHead))
                        response.ContentLength64 = buffer.LongLength;

                    if (isHead || bodyless)
                    {
                        response.OutputStream.Close();
                        response.NotifyCompleted(true, m_log);
                    }
                    else
                    {
                        response.OutputStream.BeginWrite(buffer, 0, buffer.Length, ResponseWriteFinished, Tuple.Create(request, response, requestHandler));
                    }
                }
                else
                {
                    response.NotifyCompleted(false, m_log);   // nothing is written
                }
            }
            catch (Exception e)
            {
                response.NotifyCompleted(false, m_log);
                // An answer that could not be written is not left open: the client would wait for it until its own timeout.
                try { response.Response?.Abort(); } catch (Exception) { }
                //fill out request end time to get an actual count in case the exception is thrown in response.Write
                request.EndTime = Environment.TickCount;
                int tickdiff = request.EndTime - request.StartTime;

                m_log.ErrorFormat(
                    "[BASE HTTP SERVER]: HandleRequest() threw {0} while processing {1} {2} {3} {4} {5} took {6}ms",
                    e,
                    request.SeqNo,
                    request.HttpMethod,
                    LoggablePath(request.Url.AbsolutePath),
                    requestHandler != null ? requestHandler.Name : String.Empty,
                    requestHandler != null ? requestHandler.Description : String.Empty,
                    tickdiff);
                // note that request.RemoteIPEndPoint is often disposed when we reach here (e.g. remote end has crashed)
            }
        }

        private void ResponseWriteFinished(IAsyncResult ar)
        {
            var parms = (Tuple<OSHttpRequest, OSHttpResponse, IRequestHandler>)ar.AsyncState;
            OSHttpRequest request = parms.Item1;
            OSHttpResponse response = parms.Item2;
            IRequestHandler requestHandler = parms.Item3;

            try
            {
                response.OutputStream.EndWrite(ar);
                parms.Item2.OutputStream.Flush(); //should be a NOP
                parms.Item2.OutputStream.Close();
                response.NotifyCompleted(true, m_log);
            }
            catch (Exception e)
            {
                response.NotifyCompleted(false, m_log);
                m_log.ErrorFormat(
                    "[BASE HTTP SERVER]: ResponseWriteFinished() threw {0} while processing {1} {2} {3} {4} {5}",
                    e,
                    request.SeqNo,
                    request.HttpMethod,
                    LoggablePath(request.Url.AbsolutePath),
                    requestHandler != null ? requestHandler.Name : String.Empty,
                    requestHandler != null ? requestHandler.Description : String.Empty);

                try
                {
                    parms.Item2.Response.Abort();
                }
                catch 
                { }
            }
        }

        private void LogIncomingToStreamHandler(OSHttpRequest request, IRequestHandler requestHandler)
        {
            m_log.DebugFormat(
                "[BASE HTTP SERVER]: HTTP IN {0} :{1} stream handler {2} {3} {4} {5} from {6}",
                request.SeqNo,
                Port,
                request.HttpMethod,
                LoggablePath(request.Url.PathAndQuery),
                requestHandler.Name,
                requestHandler.Description,
                request.RemoteIPEndPoint);

            if (DebugLevel >= 5)
                LogIncomingInDetail(request, requestHandler is IGuardedStreamHandler || (requestHandler is XmlRpcStreamHandler xmlRpcHandler && xmlRpcHandler.Authorize != null));
        }

        private void LogIncomingToContentTypeHandler(OSHttpRequest request)
        {
            m_log.DebugFormat(
                "[BASE HTTP SERVER]: HTTP IN {0} :{1} {2} content type handler {3} {4} from {5}",
                request.SeqNo,
                Port,
                request.ContentType,
                request.HttpMethod,
                LoggablePath(request.Url.PathAndQuery),
                request.RemoteIPEndPoint);

            if (DebugLevel >= 5)
                LogIncomingInDetail(request, HasHTTPHandlerGuard(request.RawUrl));
        }

        private void LogIncomingToXmlRpcHandler(OSHttpRequest request)
        {
            m_log.DebugFormat(
                "[BASE HTTP SERVER]: HTTP IN {0} :{1} assumed generic XMLRPC request {2} {3} from {4}",
                request.SeqNo,
                Port,
                request.HttpMethod,
                LoggablePath(request.Url.PathAndQuery),
                request.RemoteIPEndPoint);

            if (DebugLevel >= 5)
                LogIncomingInDetail(request, false);
        }

        /// <summary>The most bytes of body the debug dump will read ahead and log.</summary>
        private const long MaxLoggedBodyBytes = 64 * 1024;

        /// <summary>
        /// Logs the start of a request's body at debug level 5 and above. Never for a guarded handler (its body can carry the grid key: <c>expect_user</c>, a circuit code, an agent's data, and the guard has
        /// not looked at the headers yet), never more than <see cref="MaxLoggedBodyBytes"/>, and never from a stream that cannot be read twice: the dump must leave the body for the handler (it used to
        /// throw on every request, so a debug level of 5 answered 500 to everything).
        /// </summary>
        private void LogIncomingInDetail(OSHttpRequest request, bool guarded)
        {
            m_log.DebugFormat("[BASE HTTP SERVER]: {0}", BodyDumpText(request.InputStream, request.ContentLength, guarded, DebugLevel));
        }

        /// <summary>What the debug dump says about a body: its start (level 5) or all of it (above), or why it is not logged.</summary>
        internal static string BodyDumpText(Stream input, long length, bool guarded, int debugLevel)
        {
            if (guarded)
                return "(body not logged: guarded handler)";

            if (!input.CanSeek || length < 0 || length > MaxLoggedBodyBytes)
                return String.Format("(body not logged: {0} bytes, {1})", length, input.CanSeek ? "too long to dump" : "the stream cannot be read twice");

            using (StreamReader reader = new StreamReader(Util.Copy(input), Encoding.UTF8))
            {
                // The whole body (it is at most MaxLoggedBodyBytes) is read and redacted before any of it is cut, so that a secret that starts inside the sample is not left half shown.
                string output = RedactLoginSecrets(reader.ReadToEnd());

                if (debugLevel == 5)
                {
                    const int sampleLength = 80;
                    if (output.Length > sampleLength)
                        output = Halcyon.Framework.TextLimits.TruncateCodePoints(output, sampleLength);
                }

                return output.Replace("\n", @"\n") + "...";
            }
        }

        // The credentials a login carries (the viewer's login_to_simulator: the password hash, the second-factor code, a remembered computer's value and a web login key), as an XML-RPC member, a JSON member or a form
        // field. The part before the value is kept in the group "pre" (the same name in each alternative), the value is replaced.
        private static readonly System.Text.RegularExpressions.Regex s_loginSecrets = new System.Text.RegularExpressions.Regex(
            @"(?<pre><name>\s*(?:passwd|token|mfa_hash|web_login_key)\s*</name>\s*<value>\s*(?:<string>)?)[^<]*"
            + @"|(?<pre>""(?:passwd|token|mfa_hash|web_login_key)""\s*:\s*"")(?:[^""\\]|\\.)*"
            + @"|(?<pre>(?<![A-Za-z0-9_])(?:passwd|token|mfa_hash|web_login_key)=)[^&\s]*",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled,
            TimeSpan.FromMilliseconds(200));

        /// <summary>
        /// A body with the values of <c>passwd</c>, <c>token</c>, <c>mfa_hash</c> and <c>web_login_key</c> replaced (L7 of the C5 security review): the debug dump of an unguarded handler must not write a login's credentials
        /// into the file log. Whatever else the body says is kept.
        /// </summary>
        internal static string RedactLoginSecrets(string body)
        {
            try
            {
                return s_loginSecrets.Replace(body, "${pre}(redacted)");
            }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                return "(body not logged: it could not be checked for credentials)";
            }
        }

        /// <summary>A request path as it may be logged: a capability URL (<c>/CAPS/...</c>, the seed, an uploader) is a bearer secret and is never written to a log, so only its first segment is.</summary>
        internal static string LoggablePath(string path)
        {
            return path != null && path.StartsWith("/CAPS/", StringComparison.Ordinal) ? "/CAPS/(redacted)" : path;
        }

        /// <summary>The handler a request with this method and path would be given, as the server finds it (the longest registered path the request's path starts with); false when the server would answer 404.</summary>
        public bool TryFindStreamHandler(string httpMethod, string path, out IRequestHandler streamHandler)
        {
            return TryGetStreamHandler(GetHandlerKey(httpMethod, path), out streamHandler);
        }

        private bool TryGetStreamHandler(string handlerKey, out IRequestHandler streamHandler)
        {
            string bestMatch = null;

            lock (m_streamHandlers)
            {
                foreach (string pattern in m_streamHandlers.Keys)
                {
                    if (handlerKey.StartsWith(pattern, StringComparison.Ordinal))
                    {
                        if (String.IsNullOrEmpty(bestMatch) || pattern.Length > bestMatch.Length)
                        {
                            bestMatch = pattern;
                        }
                    }
                }

                if (String.IsNullOrEmpty(bestMatch))
                {
                    streamHandler = null;
                    return false;
                }
                else
                {
                    streamHandler = m_streamHandlers[bestMatch];
                    return true;
                }
            }
        }


        private bool TryGetHTTPHandler(string handlerKey, out GenericHTTPMethod HTTPHandler, out string registeredPattern)
        {
            registeredPattern = null;
//            m_log.DebugFormat("[BASE HTTP HANDLER]: Looking for HTTP handler for {0}", handlerKey);

            string bestMatch = null;

            lock (m_HTTPHandlers)
            {
                foreach (string pattern in m_HTTPHandlers.Keys)
                {
                    if (handlerKey.StartsWith(pattern, StringComparison.Ordinal))
                    {
                        if (String.IsNullOrEmpty(bestMatch) || pattern.Length > bestMatch.Length)
                        {
                            bestMatch = pattern;
                        }
                    }
                }

                if (String.IsNullOrEmpty(bestMatch))
                {
                    HTTPHandler = null;
                    return false;
                }
                else
                {
                    HTTPHandler = m_HTTPHandlers[bestMatch];
                    registeredPattern = bestMatch;
                    return true;
                }
            }
        }

        /// <summary>
        /// Try all the registered xmlrpc handlers when an xmlrpc request is received.
        /// Sends back an XMLRPC unknown request response if no handler is registered for the requested method.
        /// </summary>
        /// <param name="request"></param>
        /// <param name="response"></param>
        private byte[] HandleXmlRpcRequests(OSHttpRequest request, OSHttpResponse response)
        {
            Stream requestStream = request.InputStream;

            string requestBody;
            if (MaxXmlRpcRequestBytes > 0)
            {
                // The method is named inside the body, so the body has to be read to know whom it is for: but never more than the bound.
                if (!RestStreamHandler.TryReadBounded(requestStream, request.ContentLength, MaxXmlRpcRequestBytes, out requestBody))
                {
                    m_log.WarnFormat("[BASE HTTP SERVER]: XML-RPC request from {0} over {1} bytes, refused unread", request.RemoteIPEndPoint, MaxXmlRpcRequestBytes);
                    response.StatusCode = 413;
                    response.ContentType = "text/plain";
                    response.KeepAlive = false;
                    return new byte[0];
                }
            }
            else
            {
                Encoding encoding = Encoding.UTF8;
                StreamReader reader = new StreamReader(requestStream, encoding);

                requestBody = reader.ReadToEnd();
                reader.Close();
            }
            requestStream.Close();
            byte[] buffer = null;
            string responseString = String.Empty;
            XmlRpcRequest xmlRprcRequest = null;
            string methodName = null;

            try
            {
                xmlRprcRequest = XmlRpcWire.DeserializeRequest(requestBody);
                methodName = xmlRprcRequest.MethodName;
            }
            catch (XmlException e)
            {
                if (DebugLevel >= 2)
                {
                    m_log.Warn(
                        string.Format(
                            "[BASE HTTP SERVER]: Got XMLRPC request with invalid XML from {0}.  XML was '{1}'.  Sending 404 response.  Exception ",
                            request.RemoteIPEndPoint, requestBody),
                        e);
                }
                else if (DebugLevel >= 1)
                {
                    m_log.WarnFormat(
                        "[BASE HTTP SERVER]: Got XMLRPC request with invalid XML from {0}, length {1}.  Sending 404 response.",
                        request.RemoteIPEndPoint, requestBody.Length);
                }
            }

            if ((xmlRprcRequest == null) || (methodName == null))
            {
                //HandleLLSDRequests(request, response);
                responseString = SetNotFoundResponse(response);

                if (DebugLevel >= 1)
                {
                    m_log.WarnFormat(
                        "[BASE HTTP SERVER]: Handler not found for http request {0} {1}",
                        request.HttpMethod, LoggablePath(request.Url.PathAndQuery));
                }
            }
            else
            {
                xmlRprcRequest.AddParam(request.RemoteIPEndPoint); // Param[1]
                XmlRpcResponse xmlRpcResponse;

                XmlRpcMethod method;
                bool methodWasFound;
                bool keepAlive = false;
                lock (m_rpcHandlers)
                {
                    methodWasFound = m_rpcHandlers.TryGetValue(methodName, out method);
                    if (methodWasFound)
                        keepAlive = m_rpcHandlersKeepAlive[methodName];
                }

                if (methodWasFound)
                {
                    // Only a method that is registered names the request: a client can send any method name.
                    request.MetricsRoute = methodName;
                    xmlRprcRequest.AddParam(request.Url); // Param[2]

                    string xff = "X-Forwarded-For";
                    string xfflower = xff.ToLowerInvariant();
                    foreach (string s in request.Headers.AllKeys)
                    {
                        if (s != null && s.Equals(xfflower))
                        {
                            xff = xfflower;
                            break;
                        }
                    }
                    xmlRprcRequest.AddParam(request.Headers.Get(xff)); // Param[3]

                    try
                    {
                        xmlRpcResponse = method(xmlRprcRequest, request.RemoteIPEndPoint);
                    }
                    catch(Exception e)
                    {
                        // The exception, with the caller's address, goes to the log; the caller gets a fixed message and never an exception's text or stack (handoff brief 64 stage a).
                        m_log.ErrorFormat("[BASE HTTP SERVER]: Requested method [{0}] from {1} threw exception: {2}", methodName, request.RemoteIPEndPoint.Address, e);

                        // if the registered XmlRpc method threw an exception, we pass a fault-code along
                        xmlRpcResponse = new XmlRpcResponse();

                        // Code probably set in accordance with http://xmlrpc-epi.sourceforge.net/specs/rfc.fault_codes.php
                        xmlRpcResponse.SetFault(-32603, XmlRpcStreamHandler.InternalErrorFaultString);
                    }

                    // if the method wasn't found, we can't determine KeepAlive state anyway, so lets do it only here
                    response.KeepAlive = keepAlive;
                }
                else
                {
                    xmlRpcResponse = new XmlRpcResponse();

                    // Code set in accordance with http://xmlrpc-epi.sourceforge.net/specs/rfc.fault_codes.php
                    xmlRpcResponse.SetFault(
                        XmlRpcErrorCodes.SERVER_ERROR_METHOD,
                        String.Format("Requested method [{0}] not found", methodName));
                }

                response.ContentType = "text/xml";
                buffer = XmlRpcWire.SerializeToUtf8(xmlRpcResponse);
            }

            buffer ??= Encoding.UTF8.GetBytes(responseString);

            response.ContentLength64 = buffer.LongLength;
            response.ContentEncoding = Encoding.UTF8;
            response.SendChunked = false;

            return buffer;
        }

        private byte[] HandleLLSDRequests(OSHttpRequest request, OSHttpResponse response)
        {
            //m_log.Warn("[BASE HTTP SERVER]: We've figured out it's a LLSD Request");
            Stream requestStream = request.InputStream;

            string requestBody;
            if (MaxLlsdRequestBytes > 0)
            {
                if (!RestStreamHandler.TryReadBounded(requestStream, request.ContentLength, MaxLlsdRequestBytes, out requestBody))
                {
                    m_log.WarnFormat("[BASE HTTP SERVER]: LLSD request from {0} over {1} bytes, refused unread", request.RemoteIPEndPoint, MaxLlsdRequestBytes);
                    response.StatusCode = 413;
                    response.ContentType = "text/plain";
                    response.KeepAlive = false;
                    return new byte[0];
                }
            }
            else
            {
                Encoding encoding = Encoding.UTF8;
                StreamReader reader = new StreamReader(requestStream, encoding);

                requestBody = reader.ReadToEnd();
                reader.Close();
            }
            requestStream.Close();

            //m_log.DebugFormat("[OGP]: {0}:{1}", request.RawUrl, requestBody);
            // If they ask for it we'll use it.
            response.KeepAlive = request.KeepAlive;

            OSD llsdRequest = null;
            OSD llsdResponse = null;

            bool LegacyLLSDLoginLibOMV = (requestBody.Contains("passwd") && requestBody.Contains("mac") && requestBody.Contains("viewer_digest"));

            if (String.IsNullOrEmpty(requestBody))
            // Get Request
            {
                requestBody = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><llsd><map><key>request</key><string>get</string></map></llsd>";
            }
            try
            {
                llsdRequest = OSDParser.Deserialize(requestBody);
            }
            catch (Exception ex)
            {
                m_log.Warn("[BASE HTTP SERVER]: Error - " + ex.Message);
            }

            if (llsdRequest != null)// && m_defaultLlsdHandler != null)
            {
                LLSDMethod llsdhandler = null;

                if (TryGetLLSDHandler(request.RawUrl, out llsdhandler, out string llsdPattern) && !LegacyLLSDLoginLibOMV)
                {
                    request.MetricsRoute = HttpMetrics.RouteOfPattern(llsdPattern);
                    // we found a registered llsd handler to service this request
                    llsdResponse = llsdhandler(request.RawUrl, llsdRequest, request.RemoteIPEndPoint);
                }
                else
                {
                    // we didn't find a registered llsd handler to service this request
                    // Oops, no handler for this..   give em the failed message
                    llsdResponse = GenerateNoLLSDHandlerResponse();
                }
            }
            else
            {
                llsdResponse = GenerateNoLLSDHandlerResponse();
            }

            byte[] buffer = new byte[0];

            if (llsdResponse.ToString() == "shutdown404!")
            {
                response.ContentType = "text/plain";
                response.StatusCode = 404;
                response.StatusDescription = "Not Found";
                response.ProtocolVersion = new System.Version("1.0");
                buffer = Encoding.UTF8.GetBytes("Not found");
            }
            else
            {
                // Select an appropriate response format
                buffer = BuildLLSDResponse(request, response, llsdResponse);
            }

            response.SendChunked = false;
            response.ContentLength64 = buffer.Length;
            response.ContentEncoding = Encoding.UTF8;

            return buffer;
        }

        private byte[] BuildLLSDResponse(OSHttpRequest request, OSHttpResponse response, OSD llsdResponse)
        {
            if (request.AcceptTypes != null && request.AcceptTypes.Length > 0)
            {
                foreach (string strAccept in request.AcceptTypes)
                {
                    switch (strAccept)
                    {
                        case "application/llsd+xml":
                        case "application/xml":
                        case "text/xml":
                            response.ContentType = strAccept;
                            return OSDParser.SerializeLLSDXmlBytes(llsdResponse);
                        case "application/llsd+json":
                        case "application/json":
                            response.ContentType = strAccept;
                            return Encoding.UTF8.GetBytes(OSDParser.SerializeJsonString(llsdResponse));
                    }
                }
            }

            if (!String.IsNullOrEmpty(request.ContentType))
            {
                switch (request.ContentType)
                {
                    case "application/llsd+xml":
                    case "application/xml":
                    case "text/xml":
                        response.ContentType = request.ContentType;
                        return OSDParser.SerializeLLSDXmlBytes(llsdResponse);
                    case "application/llsd+json":
                    case "application/json":
                        response.ContentType = request.ContentType;
                        return Encoding.UTF8.GetBytes(OSDParser.SerializeJsonString(llsdResponse));
                }
            }

            // response.ContentType = "application/llsd+json";
            // return Util.UTF8.GetBytes(OSDParser.SerializeJsonString(llsdResponse));
            response.ContentType = "application/llsd+xml";
            return OSDParser.SerializeLLSDXmlBytes(llsdResponse);
        }

        /// <summary>
        /// Checks if we have an Exact path in the LLSD handlers for the path provided
        /// </summary>
        /// <param name="path">URI of the request</param>
        /// <returns>true if we have one, false if not</returns>
        private bool DoWeHaveALLSDHandler(string path)
        {
            string[] pathbase = path.Split('/');
            string searchquery = "/";

            if (pathbase.Length < 1)
                return false;

            for (int i = 1; i < pathbase.Length; i++)
            {
                searchquery += pathbase[i];
                if (pathbase.Length - 1 != i)
                    searchquery += "/";
            }

            string bestMatch = null;

            lock (m_llsdHandlers)
            {
                foreach (string pattern in m_llsdHandlers.Keys)
                {
                    if (searchquery.StartsWith(pattern, StringComparison.Ordinal) && searchquery.Length >= pattern.Length)
                        bestMatch = pattern;
                }
            }

            // extra kicker to remove the default XMLRPC login case..  just in case..
            if (path != "/" && bestMatch == "/" && searchquery != "/")
                return false;

            if (path == "/")
                return false;

            if (String.IsNullOrEmpty(bestMatch))
            {
                return false;
            }
            else
            {
                return true;
            }
        }

        /// <summary>
        /// Checks if we have an Exact path in the HTTP handlers for the path provided
        /// </summary>
        /// <param name="path">URI of the request</param>
        /// <returns>true if we have one, false if not</returns>
        private bool HasHTTPHandlerGuard(string path)
        {
            if (!TryGetHTTPHandlerPathBased(path, out _, out string pattern))
                return false;
            lock (m_HTTPHandlers)
                return m_HTTPHandlerGuards.TryGetValue(pattern, out HttpHandlerGuard guard) && guard.Authorize != null;
        }

        private bool DoWeHaveAHTTPHandler(string path)
        {
            string[] pathbase = path.Split('/');
            string searchquery = "/";

            if (pathbase.Length < 1)
                return false;

            for (int i = 1; i < pathbase.Length; i++)
            {
                searchquery += pathbase[i];
                if (pathbase.Length - 1 != i)
                    searchquery += "/";
            }

            string bestMatch = null;

            //m_log.DebugFormat("[BASE HTTP HANDLER]: Checking if we have an HTTP handler for {0}", searchquery);

            lock (m_HTTPHandlers)
            {
                foreach (string pattern in m_HTTPHandlers.Keys)
                {
                    if (searchquery.StartsWith(pattern, StringComparison.Ordinal) && searchquery.Length >= pattern.Length)
                    {
                        bestMatch = pattern;
                    }
                }

                // extra kicker to remove the default XMLRPC login case..  just in case..
                if (path == "/")
                    return false;

                if (String.IsNullOrEmpty(bestMatch))
                {
                    return false;
                }
                else
                {
                    return true;
                }
            }
        }

        private bool TryGetLLSDHandler(string path, out LLSDMethod llsdHandler, out string registeredPattern)
        {
            llsdHandler = null;
            registeredPattern = null;
            // Pull out the first part of the path
            // splitting the path by '/' means we'll get the following return..
            // {0}/{1}/{2}
            // where {0} isn't something we really control 100%

            string[] pathbase = path.Split('/');
            string searchquery = "/";

            if (pathbase.Length < 1)
                return false;

            for (int i = 1; i < pathbase.Length; i++)
            {
                searchquery += pathbase[i];
                if (pathbase.Length - 1 != i)
                    searchquery += "/";
            }

            // while the matching algorithm below doesn't require it, we're expecting a query in the form
            //
            //   [] = optional
            //   /resource/UUID/action[/action]
            //
            // now try to get the closest match to the reigstered path
            // at least for OGP, registered path would probably only consist of the /resource/

            string bestMatch = null;

            lock (m_llsdHandlers)
            {
                foreach (string pattern in m_llsdHandlers.Keys)
                {
                    if (searchquery.ToLowerInvariant().StartsWith(pattern.ToLowerInvariant(), StringComparison.Ordinal))
                    {
                        if (String.IsNullOrEmpty(bestMatch) || searchquery.Length > bestMatch.Length)
                        {
                            // You have to specifically register for '/' and to get it, you must specificaly request it
                            //
                            if (pattern == "/" && searchquery == "/" || pattern != "/")
                                bestMatch = pattern;
                        }
                    }
                }
    
                if (String.IsNullOrEmpty(bestMatch))
                {
                    llsdHandler = null;
                    return false;
                }
                else
                {
                    llsdHandler = m_llsdHandlers[bestMatch];
                    registeredPattern = bestMatch;
                    return true;
                }
            }
        }

        private OSDMap GenerateNoLLSDHandlerResponse()
        {
            OSDMap map = new OSDMap();
            map["reason"] = OSD.FromString("LLSDRequest");
            map["message"] = OSD.FromString("No handler registered for LLSD Requests");
            map["login"] = OSD.FromString("false");
            return map;
        }

        public byte[] HandleHTTPRequest(OSHttpRequest request, OSHttpResponse response)
        {
//            m_log.DebugFormat(
//                "[BASE HTTP SERVER]: HandleHTTPRequest for request to {0}, method {1}",
//                request.RawUrl, request.HttpMethod);

            switch (request.HttpMethod)
            {
                case "OPTIONS":
                    response.StatusCode = (int)OSHttpStatusCode.SuccessOk;
                    return null;

                default:
                    return HandleContentVerbs(request, response);
            }
        }

        private byte[] HandleContentVerbs(OSHttpRequest request, OSHttpResponse response)
        {
//            m_log.DebugFormat("[BASE HTTP SERVER]: HandleContentVerbs for request to {0}", request.RawUrl);

            // This is a test.  There's a workable alternative..  as this way sucks.
            // We'd like to put this into a text file parhaps that's easily editable.
            //
            // For this test to work, I used the following secondlife.exe parameters
            // "C:\Program Files\SecondLifeWindLight\SecondLifeWindLight.exe" -settings settings_windlight.xml -channel "Second Life WindLight"  -set SystemLanguage en-us -loginpage http://10.1.1.2:8002/?show_login_form=TRUE -loginuri http://10.1.1.2:8002 -user 10.1.1.2
            //
            // Even after all that, there's still an error, but it's a start.
            //
            // I depend on show_login_form being in the secondlife.exe parameters to figure out
            // to display the form, or process it.
            // a better way would be nifty.

            byte[] buffer;

            // The body is read after the handler is found and its guard (if it has one) has passed: a request for a handler that checks the grid key and has no key costs no body read.
            string requestBody = null;

            Hashtable keysvals = new Hashtable();
            Hashtable headervals = new Hashtable();

            Hashtable requestVars = new Hashtable();

            string host = String.Empty;

            string[] querystringkeys = request.QueryString.AllKeys;
            string[] rHeaders = request.Headers.AllKeys;

            keysvals.Add("body", requestBody);
            keysvals.Add("uri", request.RawUrl);
            keysvals.Add("content-type", request.ContentType);
            keysvals.Add("http-method", request.HttpMethod);

            foreach (string queryname in querystringkeys)
            {
//                m_log.DebugFormat(
//                    "[BASE HTTP SERVER]: Got query paremeter {0}={1}", queryname, request.QueryString[queryname]);

                // HttpRequest.QueryString.AllKeys returns a one-item array, with a null only,
                // if passed something without an '=' in the query, such as URL/?abc or URL/?abc+def
                if (queryname != null)
                {
                    keysvals.Add(queryname, request.QueryString[queryname]);
                    requestVars.Add(queryname, keysvals[queryname]);
                }
            }

            foreach (string headername in rHeaders)
            {
//                m_log.Debug("[BASE HTTP SERVER]: " + headername + "=" + request.Headers[headername]);
                headervals[headername] = request.Headers[headername];
            }

            if (headervals.Contains("Host"))
            {
                host = (string)headervals["Host"];
            }

            headervals["remote_addr"] = request.RemoteIPEndPoint.ToString();

            keysvals.Add("headers", headervals);
            keysvals.Add("querystringkeys", querystringkeys);
            keysvals.Add("requestvars", requestVars);
//            keysvals.Add("form", request.Form);

            if (keysvals.Contains("method"))
            {
//                m_log.Debug("[BASE HTTP SERVER]: Contains Method");
                string method = (string) keysvals["method"];
//                m_log.Debug("[BASE HTTP SERVER]: " + requestBody);
                GenericHTTPMethod requestprocessor;
                bool foundHandler = TryGetHTTPHandler(method, out requestprocessor, out string httpPattern);
                if (foundHandler)
                {
                    buffer = RunHTTPHandler(requestprocessor, httpPattern, keysvals, request, response);

                    //SendHTML500(response);
                }
                else
                {
//                    m_log.Warn("[BASE HTTP SERVER]: Handler Not Found");
                    buffer = SendHTML404(response);
                }
            }
            else
            {
                GenericHTTPMethod requestprocessor;
                bool foundHandler = TryGetHTTPHandlerPathBased(request.RawUrl, out requestprocessor, out string httpPattern);
                if (foundHandler)
                {
                    buffer = RunHTTPHandler(requestprocessor, httpPattern, keysvals, request, response);

                    //SendHTML500(response);
                }
                else
                {
//                    m_log.Warn("[BASE HTTP SERVER]: Handler Not Found2");
                    buffer = SendHTML404(response);
                }
            }

            return buffer;
        }

        /// <summary>
        /// Runs a generic HTTP handler: its guard first (<c>401</c> from the headers alone when <see cref="HttpHandlerGuard.Authorize"/> refuses; <c>413</c> when the body is over
        /// <see cref="HttpHandlerGuard.MaxRequestBytes"/>, unread), then the body is read and the handler called. A handler with no guard reads whatever arrives, as it always did.
        /// </summary>
        private byte[] RunHTTPHandler(GenericHTTPMethod processor, string pattern, Hashtable keysvals, OSHttpRequest request, OSHttpResponse response)
        {
            request.MetricsRoute = HttpMetrics.RouteOfPattern(pattern);

            HttpHandlerGuard guard;
            lock (m_HTTPHandlers)
                m_HTTPHandlerGuards.TryGetValue(pattern, out guard);

            string requestBody;
            if (guard != null && guard.Authorize != null && !guard.Authorize(request.Headers))
            {
                m_log.WarnFormat("[BASE HTTP SERVER]: {0} {1} from untrusted peer {2}: refused before its body was read", request.HttpMethod, HttpMetrics.RouteOfPattern(pattern), request.RemoteIPEndPoint);
                return DoHTTPGruntWork(new Hashtable { { "int_response_code", 401 }, { "str_response_string", "false" }, { "content_type", "text/html" } }, request, response);
            }

            if (guard != null && guard.MaxRequestBytes > 0)
            {
                if (!RestStreamHandler.TryReadBounded(request.InputStream, request.ContentLength, guard.MaxRequestBytes, out requestBody))
                {
                    m_log.WarnFormat("[BASE HTTP SERVER]: {0} {1} from {2}: body over {3} bytes, refused unread", request.HttpMethod, HttpMetrics.RouteOfPattern(pattern), request.RemoteIPEndPoint, guard.MaxRequestBytes);
                    return DoHTTPGruntWork(new Hashtable { { "int_response_code", 413 }, { "str_response_string", "false" }, { "content_type", "text/html" } }, request, response);
                }
            }
            else
            {
                Stream requestStream = request.InputStream;
                StreamReader reader = new StreamReader(requestStream, Encoding.UTF8);
                requestBody = reader.ReadToEnd();
                reader.Close();
                requestStream.Close();
            }

            keysvals["body"] = requestBody;
            return DoHTTPGruntWork(processor(keysvals), request, response);
        }

        private bool TryGetHTTPHandlerPathBased(string path, out GenericHTTPMethod httpHandler, out string registeredPattern)
        {
            httpHandler = null;
            registeredPattern = null;
            // Pull out the first part of the path
            // splitting the path by '/' means we'll get the following return..
            // {0}/{1}/{2}
            // where {0} isn't something we really control 100%

            string[] pathbase = path.Split('/');
            string searchquery = "/";

            if (pathbase.Length < 1)
                return false;

            for (int i = 1; i < pathbase.Length; i++)
            {
                searchquery += pathbase[i];
                if (pathbase.Length - 1 != i)
                    searchquery += "/";
            }

            // while the matching algorithm below doesn't require it, we're expecting a query in the form
            //
            //   [] = optional
            //   /resource/UUID/action[/action]
            //
            // now try to get the closest match to the reigstered path
            // at least for OGP, registered path would probably only consist of the /resource/

            string bestMatch = null;

//            m_log.DebugFormat(
//                "[BASE HTTP HANDLER]: TryGetHTTPHandlerPathBased() looking for HTTP handler to match {0}", searchquery);

            lock (m_HTTPHandlers)
            {
                foreach (string pattern in m_HTTPHandlers.Keys)
                {
                    if (searchquery.ToLowerInvariant().StartsWith(pattern.ToLowerInvariant(), StringComparison.Ordinal))
                    {
                        if (String.IsNullOrEmpty(bestMatch) || searchquery.Length > bestMatch.Length)
                        {
                            // You have to specifically register for '/' and to get it, you must specifically request it
                            if (pattern == "/" && searchquery == "/" || pattern != "/")
                                bestMatch = pattern;
                        }
                    }
                }

                if (String.IsNullOrEmpty(bestMatch))
                {
                    httpHandler = null;
                    return false;
                }
                else
                {
                    if (bestMatch == "/" && searchquery != "/")
                        return false;

                    httpHandler =  m_HTTPHandlers[bestMatch];
                    registeredPattern = bestMatch;
                    return true;
                }
            }
        }

        public byte[] DoHTTPGruntWork(Hashtable responsedata, OSHttpRequest request, OSHttpResponse response)
        {
            //m_log.Info("[BASE HTTP SERVER]: Doing HTTP Grunt work with response");
            int responsecode = (int)responsedata["int_response_code"];
            string responseString = (string)responsedata["str_response_string"];
            string contentType = (string)responsedata["content_type"];
            byte[] responseBinary = responsedata.Contains("response_binary") ? (byte[])responsedata["response_binary"] : null;

            if (responsedata.ContainsKey("error_status_text"))
            {
                response.StatusDescription = (string)responsedata["error_status_text"];
            }
            if (responsedata.ContainsKey("http_protocol_version"))
            {
                response.ProtocolVersion = new System.Version((string)responsedata["http_protocol_version"]);
            }

            if (responsedata.ContainsKey("keepalive"))
            {
                bool keepalive = (bool)responsedata["keepalive"];
                response.KeepAlive = keepalive;
            }

            // Cross-Origin Resource Sharing with simple requests
            if (responsedata.ContainsKey("access_control_allow_origin"))
                response.AddHeader("Access-Control-Allow-Origin", (string)responsedata["access_control_allow_origin"]);

            // The client ignores anything but 200 here for web login, so ensure that this is 200 for that
            response.StatusCode = responsecode;
            if (responsecode == (int)OSHttpStatusCode.RedirectMovedPermanently)
            {
                response.RedirectLocation = (string)responsedata["str_redirect_location"];
                response.StatusCode = responsecode;
            }

            if (string.IsNullOrEmpty(contentType))
                contentType = "text/html";
            response.AddHeader("Content-Type", contentType);

            byte[] buffer;

            if (responseBinary != null)
            {
                buffer = responseBinary;
            }
            else
            {
                if (!(contentType.Contains("image")
                    || contentType.Contains("x-shockwave-flash")
                    || contentType.Contains("application/x-oar")))
                {
                    // Text
                    buffer = Encoding.UTF8.GetBytes(responseString);
                }
                else
                {
                    // Binary!
                    buffer = Convert.FromBase64String(responseString);
                }
            }

            response.SendChunked = false;
            response.ContentLength64 = buffer.LongLength;
            response.ContentEncoding = System.Text.Encoding.UTF8;

            return buffer;
        }

        /// <summary>
        /// Fills in the answer of a POST to a path nothing is registered for: <c>404</c>, <c>text/plain</c>, "Not found", HTTP/1.0 and the connection closed. A handler that must be indistinguishable from "no such path" (the account
        /// service's refusal of a call without its token, review L5) answers with this, so the two cannot drift apart. Returns the body.
        /// </summary>
        public static string SetNotFoundResponse(OSHttpResponse response)
        {
            response.ContentType = "text/plain";
            response.StatusCode = 404;
            response.StatusDescription = "Not Found";
            response.ProtocolVersion = new System.Version("1.0");
            response.KeepAlive = false;
            return "Not found";
        }

        /// <summary><see cref="SetNotFoundResponse"/> with its body as bytes, ready to return from a stream handler.</summary>
        public static byte[] SendPlainNotFound(OSHttpResponse response)
        {
            byte[] buffer = Encoding.UTF8.GetBytes(SetNotFoundResponse(response));
            response.ContentLength64 = buffer.LongLength;
            response.ContentEncoding = Encoding.UTF8;
            response.SendChunked = false;
            return buffer;
        }

        public byte[] SendHTML404(OSHttpResponse response)
        {
            response.StatusCode = 404;
            response.AddHeader("Content-type", "text/html");

            string responseString = GetHTTP404();
            byte[] buffer = Encoding.UTF8.GetBytes(responseString);

            response.SendChunked = false;
            response.ContentLength64 = buffer.Length;
            response.ContentEncoding = Encoding.UTF8;

            return buffer;
        }

        public byte[] SendHTML500(OSHttpResponse response)
        {
            response.StatusCode = (int)OSHttpStatusCode.ServerErrorInternalError;
            response.AddHeader("Content-type", "text/html");

            string responseString = GetHTTP500();
            byte[] buffer = Encoding.UTF8.GetBytes(responseString);

            response.SendChunked = false;
            response.ContentLength64 = buffer.Length;
            response.ContentEncoding = Encoding.UTF8;

            return buffer;
        }

        /// <summary>
        /// The <see cref="HttpListener"/> prefix for an address and a port. No address, or an address that means "any" (what every
        /// grid process and region passes), is <c>http://+:port/</c>: it answers whatever name the request was sent to, and Windows lets
        /// only an administrator, or an account with a URL reservation (<c>netsh http add urlacl</c>), listen on it. A specific address
        /// is bound as itself: <c>127.0.0.1</c> needs no permission on Windows, and the listener then answers only requests whose
        /// <c>Host</c> header is that address (a request for <c>localhost</c> or the machine's name is refused with a 400).
        /// </summary>
        internal static string ListenerPrefix(IPAddress address, uint port)
        {
            if (address == null || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
                return "http://+:" + port.ToString() + "/";

            string host = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                ? "[" + address.ToString().Split('%')[0] + "]"
                : address.ToString();
            return "http://" + host + ":" + port.ToString() + "/";
        }

        public void Start()
        {
            m_log.InfoFormat(
                "[BASE HTTP SERVER]: Starting HTTP server on port {0}", Port);

            // For unit tests execute the following lines, replacing YOUR_USER with your user's login name. Often that is Administrator
            // netsh http add urlacl url=http://+:9000/ user=YOUR_USER
            // netsh http add urlacl url=http://+:9021/ user=YOUR_USER
            // netsh http add urlacl url=http://+:9022/ user=YOUR_USER
            // netsh http add urlacl url=http://+:9023/ user=YOUR_USER
            // netsh http add urlacl url=http://+:9024/ user=YOUR_USER
            // netsh http add urlacl url=http://+:9025/ user=YOUR_USER
            // netsh http add urlacl url=http://+:9026/ user=YOUR_USER
            // netsh http add urlacl url=http://+:9027/ user=YOUR_USER
            // netsh http add urlacl url=http://+:9028/ user=YOUR_USER
            // netsh http add urlacl url=http://+:9029/ user=YOUR_USER

            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

                WorkPool previous = Interlocked.Exchange(ref m_Threads, new WorkPool("HttpServer", c_ThreadPoolMaxSize, c_ThreadIdleTimeout, c_ThreadPoolMinSize));
                if (previous != null)
                    previous.Shutdown();

                // Start Listening
                m_httpListener = StartListenerWithRetry();
                m_httpListener.BeginGetContext(new AsyncCallback(OnRequest), m_httpListener);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[BASE HTTP SERVER]: Error - {0}", e.Message);
                m_log.ErrorFormat("[BASE HTTP SERVER]: Tip: Do you have permission to listen on port {0} ?", m_port);
                m_log.ErrorFormat("[BASE HTTP SERVER]: Try:    netsh http add urlacl url={0} user={1}",
                    ListenerPrefix(m_listenIPAddress, Port), Environment.UserName);

                // We want this exception to halt the entire server since in current configurations we aren't too
                // useful without inbound HTTP.
                throw;
            }
        }

        /// <summary>How many times the listener is started before the server gives up (<see cref="StartListenerWithRetry"/>).</summary>
        protected const int ListenerStartAttempts = 5;

        /// <summary>The pause between two starts of the listener, in milliseconds.</summary>
        protected const int ListenerStartRetryMilliseconds = 100;

        /// <summary>
        /// Starts the runtime's <see cref="HttpListener"/>; a seam for tests. Nothing else calls <see cref="HttpListener.Start"/>.
        /// </summary>
        protected virtual void StartListener(HttpListener listener)
        {
            listener.Start();
        }

        /// <summary>
        /// Builds and starts the listener, and starts it again (up to <see cref="ListenerStartAttempts"/> times, a short pause between) when the runtime's
        /// own start-up race fires. The managed listener of .NET on Unix begins to accept connections inside the constructor of its endpoint listener,
        /// before it has made the set it keeps the accepted connections in, so a connection that is already waiting when the port opens (a load
        /// balancer's health check, a neighbouring region retrying) makes <c>Start</c> throw an <see cref="ArgumentNullException"/> from <c>Monitor.Enter</c>
        /// (dotnet/runtime <c>HttpEndPointListener.cs</c>). The failed attempt leaves its socket bound until it is collected, so the retry collects it
        /// first; and a start that fails the same way every time is thrown, as any other failure to listen is.
        /// </summary>
        private HttpListener StartListenerWithRetry()
        {
            bool raced = false;
            for (int attempt = 1; ; attempt++)
            {
                HttpListener listener = new HttpListener();
                listener.Prefixes.Add(ListenerPrefix(m_listenIPAddress, Port));
                try
                {
                    StartListener(listener);
                    if (raced)
                        m_log.InfoFormat("[BASE HTTP SERVER]: The HTTP listener on port {0} started at attempt {1}", Port, attempt);
                    return listener;
                }
                catch (Exception e) when (attempt < ListenerStartAttempts && (e is ArgumentNullException || (raced && e is HttpListenerException)))
                {
                    // An ArgumentNullException out of a Start that takes no argument is the runtime's race; the HttpListenerException after one is the
                    // earlier attempt's socket still holding the port.
                    raced = true;
                    m_log.WarnFormat("[BASE HTTP SERVER]: The HTTP listener on port {0} failed to start ({1}, most likely a connection arrived while the runtime was starting it); attempt {2} of {3}, trying again",
                        Port, e.GetType().Name, attempt, ListenerStartAttempts);
                    try { listener.Close(); } catch (Exception) { }
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    Thread.Sleep(ListenerStartRetryMilliseconds);
                }
            }
        }

        public void Stop()
        {
            if (m_httpListener != null)
            {
                m_httpListener.Close();
                m_httpListener = null;
            }

            // Requests being handled finish; the threads then exit, and none is left running for a server nobody uses.
            WorkPool threads = Interlocked.Exchange(ref m_Threads, null);
            if (threads != null)
                threads.Shutdown();
        }

        public void RemoveStreamHandler(string httpMethod, string path)
        {
            string handlerKey = GetHandlerKey(httpMethod, path);

            //m_log.DebugFormat("[BASE HTTP SERVER]: Removing handler key {0}", handlerKey);

            lock (m_streamHandlers)
                m_streamHandlers.Remove(handlerKey);
        }

        public void RemoveHTTPHandler(string httpMethod, string path)
        {
            lock (m_HTTPHandlers)
            {
                if (String.IsNullOrEmpty(httpMethod))
                {
                    m_HTTPHandlers.Remove(path);
                    m_HTTPHandlerGuards.Remove(path);
                    return;
                }

                m_HTTPHandlers.Remove(GetHandlerKey(httpMethod, path));
                m_HTTPHandlerGuards.Remove(GetHandlerKey(httpMethod, path));
            }
        }

        public void RemoveXmlRPCHandler(string method)
        {
            lock (m_rpcHandlers)
            {
                if (m_rpcHandlers.ContainsKey(method))
                {
                    m_rpcHandlers.Remove(method);
                }
            }
        }

        public bool RemoveLLSDHandler(string path, LLSDMethod handler)
        {
            lock (m_llsdHandlers)
            {
                LLSDMethod foundHandler;

                if (m_llsdHandlers.TryGetValue(path, out foundHandler) && foundHandler == handler)
                {
                    m_llsdHandlers.Remove(path);
                    return true;
                }
            }

            return false;
        }

        public string GetHTTP404()
        {
            string file = Path.Combine(".", "http_404.html");
            if (!File.Exists(file))
                return getDefaultHTTP404(FullHostName);

            StreamReader sr = File.OpenText(file);
            string result = sr.ReadToEnd();
            sr.Close();
            return result;
        }

        public string GetHTTP500()
        {
            string file = Path.Combine(".", "http_500.html");
            if (!File.Exists(file))
                return getDefaultHTTP500();

            StreamReader sr = File.OpenText(file);
            string result = sr.ReadToEnd();
            sr.Close();
            return result;
        }

        // Fallback HTTP responses in case the HTTP error response files don't exist
        private static string getDefaultHTTP404(string host)
        {
            return "<HTML><HEAD><TITLE>404 Page not found</TITLE><BODY><BR /><H1>Ooops!</H1><P>You have reached a Halcyon-based server.</P><P>To log in to this virtual world, you must connect with a viewer application or web-based viewer.</P></BODY></HTML>";
        }

        private static string getDefaultHTTP500()
        {
            return "<HTML><HEAD><TITLE>500 Internal Server Error</TITLE><BODY><BR /><H1>Ooops!</H1><P>The Halcyon-based server you requested does not support browser logins.</P></BODY></HTML>";
        }
    }

}
