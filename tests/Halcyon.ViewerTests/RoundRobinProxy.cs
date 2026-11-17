/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A load balancer for the viewer tests: an HTTP proxy that sends each request, not each connection, to the next of
    /// several backends in turn, so a viewer's consecutive requests land on different copies of a service whatever
    /// connections it keeps open. No affinity, no health checks, no buffering beyond one request and one answer. The
    /// real thing is HAProxy in deploy/compose/compose.inventory-scale.yaml; this is what lets the whole headless-viewer
    /// suite run through "a balancer" without Docker.
    /// </summary>
    public sealed class RoundRobinProxy : IDisposable
    {
        private static readonly HashSet<string> s_notForwarded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Host", "Connection", "Keep-Alive", "Transfer-Encoding", "Expect", "Proxy-Connection", "Content-Length", "Upgrade",
        };

        private readonly HttpListener m_listener = new HttpListener();
        private readonly string[] m_backends;
        private readonly HttpClient m_client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(190) };
        private readonly int[] m_served;
        private readonly CancellationTokenSource m_stop = new CancellationTokenSource();
        private int m_next = -1;

        /// <summary>The address viewers are given.</summary>
        public string Url { get; }

        /// <summary>
        /// A fault to inject: given the request's path, a status to answer at once without forwarding (a test's "the network ate the acknowledgement"), or null to forward.
        /// Changed while the proxy runs: the fault can be turned on and off.
        /// </summary>
        public Func<string, int?> Refuse { get; set; }

        /// <param name="port">The port to listen on, on 127.0.0.1.</param>
        /// <param name="backends">The base address of each copy, for example http://127.0.0.1:8004.</param>
        public RoundRobinProxy(int port, params string[] backends)
        {
            m_backends = backends.Select(b => b.TrimEnd('/')).ToArray();
            m_served = new int[m_backends.Length];
            Url = "http://127.0.0.1:" + port;
            m_listener.Prefixes.Add(Url + "/");
            m_listener.Start();
            Task.Run(AcceptLoop);
        }

        /// <summary>Every request the proxy has received (path and body, a fault's refusals included), in the order they arrived: a test's way to see what a region really sent.</summary>
        public (string Path, string Body)[] Requests { get { lock (m_requests) return m_requests.ToArray(); } }

        private readonly List<(string Path, string Body)> m_requests = new List<(string, string)>();

        /// <summary>How many requests each backend has answered, in the order the backends were given.</summary>
        public int[] Served { get { return (int[])m_served.Clone(); } }

        private async Task AcceptLoop()
        {
            while (!m_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await m_listener.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException)
                {
                    return;
                }

                _ = Task.Run(() => Forward(context));
            }
        }

        private async Task Forward(HttpListenerContext context)
        {
            try
            {
                byte[] body = null;
                if (context.Request.HasEntityBody)
                {
                    using (System.IO.MemoryStream copy = new System.IO.MemoryStream())
                    {
                        await context.Request.InputStream.CopyToAsync(copy);
                        body = copy.ToArray();
                    }
                }
                lock (m_requests)
                    m_requests.Add((context.Request.Url.AbsolutePath, body == null ? null : System.Text.Encoding.UTF8.GetString(body)));

                int? refused = Refuse?.Invoke(context.Request.Url.AbsolutePath);
                if (refused.HasValue)
                {
                    context.Response.StatusCode = refused.Value;
                    context.Response.Close();
                    return;
                }

                // The next copy; if that one refuses the connection, the one after it (as a balancer's redispatch does).
                int first = (int)((uint)Interlocked.Increment(ref m_next) % (uint)m_backends.Length);
                HttpResponseMessage response = null;
                for (int attempt = 0; attempt < m_backends.Length && response == null; attempt++)
                {
                    int index = (first + attempt) % m_backends.Length;
                    try
                    {
                        using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(context.Request.HttpMethod), m_backends[index] + context.Request.RawUrl))
                        {
                            if (body != null)
                            {
                                request.Content = new ByteArrayContent(body);
                                if (context.Request.ContentType != null)
                                    request.Content.Headers.TryAddWithoutValidation("Content-Type", context.Request.ContentType);
                            }
                            foreach (string name in context.Request.Headers.AllKeys)
                            {
                                if (!s_notForwarded.Contains(name) && !name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                                    request.Headers.TryAddWithoutValidation(name, context.Request.Headers[name]);
                            }

                            response = await m_client.SendAsync(request, HttpCompletionOption.ResponseContentRead);
                            Interlocked.Increment(ref m_served[index]);
                        }
                    }
                    catch (HttpRequestException)
                    {
                        response = null;
                    }
                }

                if (response == null)
                {
                    context.Response.StatusCode = 502;
                    context.Response.Close();
                    return;
                }

                using (response)
                {
                    byte[] answer = await response.Content.ReadAsByteArrayAsync();
                    context.Response.StatusCode = (int)response.StatusCode;
                    if (response.Content.Headers.ContentType != null)
                        context.Response.ContentType = response.Content.Headers.ContentType.ToString();
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers)
                    {
                        if (!s_notForwarded.Contains(header.Key))
                            context.Response.Headers[header.Key] = String.Join(",", header.Value);
                    }
                    context.Response.ContentLength64 = answer.Length;
                    if (answer.Length > 0 && context.Request.HttpMethod != "HEAD")
                        await context.Response.OutputStream.WriteAsync(answer, 0, answer.Length);
                    context.Response.Close();
                }
            }
            catch (Exception)
            {
                try { context.Response.Abort(); } catch (Exception) { }
            }
        }

        public void Dispose()
        {
            m_stop.Cancel();
            m_listener.Close();
            m_client.Dispose();
        }
    }
}
