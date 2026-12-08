using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Region.Tests.CoreModules.MapNotices
{
    /// <summary>
    /// A map service in memory behind a real local HTTP listener (handoff brief 123 item M1): it records every request (method, path, the
    /// <c>Authorization</c> header exactly as it came, the body and the time), answers <c>GET /maprules[/id]</c> with rules a test sets, and
    /// answers <c>POST /updateregion/{id}</c> with whatever a test's function says: 204 by default, any status, a <c>Retry-After</c>, an
    /// aborted connection, or no answer at all.
    /// </summary>
    public sealed class MapServiceStandIn : IDisposable
    {
        public const string Key = "map-key-0123456789-abcdef";

        public sealed class Seen
        {
            public string Method;
            public string Path;
            public string Authorization;
            public string ContentType;
            public string Body;
            public long At;   // Stopwatch timestamp when the request arrived

            /// <summary>The names in the body's <c>changes</c> array, or an empty list for a body that is not that.</summary>
            public string[] Changes
            {
                get
                {
                    try
                    {
                        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(Body);
                        return document.RootElement.GetProperty("changes").EnumerateArray().Select(e => e.GetString()).ToArray();
                    }
                    catch (Exception)
                    {
                        return Array.Empty<string>();
                    }
                }
            }

            public string RegionId { get { return Path.Substring(Path.LastIndexOf('/') + 1); } }
        }

        public sealed class Answer
        {
            public int Status = 204;
            public string RetryAfter;
            public bool Abort;
            public bool Hang;
            public string Body = "";
        }

        public static readonly string AllEvents = "[\"ValidatedPrimDBUpdate\",\"TerrainUpdate\",\"EnvironmentUpdate\"]";

        private readonly HttpListener m_listener = new HttpListener();
        private readonly CancellationTokenSource m_stop = new CancellationTokenSource();
        private readonly ConcurrentQueue<Seen> m_all = new ConcurrentQueue<Seen>();
        private readonly Task m_loop;

        /// <summary>What the next update is answered with; the default is 204.</summary>
        public Func<Seen, Answer> OnUpdate = _ => new Answer();

        /// <summary>The <c>pushNotifyEvents</c> and the other rules the service publishes (a JSON text of the whole rules document). Null: answer 500.</summary>
        public Func<string> Rules = () => RulesJson(AllEvents, "null");

        public MapServiceStandIn()
        {
            Port = FreePort();
            m_listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
            m_listener.Start();
            m_loop = Task.Run(Loop);
        }

        public int Port { get; }

        public string BaseUrl { get { return "http://127.0.0.1:" + Port; } }

        public static string RulesJson(string events, string pcodes)
        {
            return "{\"info\":{\"pushNotifyUri\":\"http://localhost/\",\"pushNotifyEvents\":" + events + "},\"objectFlagMask\":null,\"partMinScale\":null,\"partMaxScale\":null,\"offRegionPrims\":\"All\","
                + "\"partMinAltitude\":null,\"partMaxAltitude\":null,\"partAltitudeReference\":null,\"pCodesToIgnore\":" + pcodes + "}";
        }

        public Seen[] Requests { get { return m_all.ToArray(); } }

        public Seen[] Updates { get { return m_all.Where(r => r.Method == "POST").ToArray(); } }

        public Seen[] Updates_(Guid region) { return Updates.Where(r => r.RegionId == region.ToString("D")).ToArray(); }

        public Seen[] RulesRequests { get { return m_all.Where(r => r.Method == "GET").ToArray(); } }

        /// <summary>Waits until at least <paramref name="count"/> updates have arrived (for the region, when one is given), and returns them; the ones that arrived when the time ran out if not.</summary>
        public async Task<Seen[]> WaitForUpdates(int count, Guid? region = null, int millisecondsTimeout = 5000)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < millisecondsTimeout)
            {
                Seen[] now = region.HasValue ? Updates_(region.Value) : Updates;
                if (now.Length >= count)
                    return now;
                await Task.Delay(10);
            }
            return region.HasValue ? Updates_(region.Value) : Updates;
        }

        private async Task Loop()
        {
            while (!m_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await m_listener.GetContextAsync();
                }
                catch (Exception)
                {
                    return;
                }
                _ = Task.Run(() => Serve(context));
            }
        }

        private async Task Serve(HttpListenerContext context)
        {
            try
            {
                string body;
                using (StreamReader reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                    body = await reader.ReadToEndAsync();
                Seen seen = new Seen
                {
                    Method = context.Request.HttpMethod,
                    Path = context.Request.Url.AbsolutePath,
                    Authorization = context.Request.Headers["Authorization"],
                    ContentType = context.Request.ContentType,
                    Body = body,
                    At = Stopwatch.GetTimestamp(),
                };
                m_all.Enqueue(seen);

                if (seen.Method == "GET")
                {
                    string rules = Rules?.Invoke();
                    if (rules == null)
                    {
                        context.Response.StatusCode = 500;
                    }
                    else
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(rules);
                        context.Response.StatusCode = 200;
                        context.Response.ContentType = "application/json";
                        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    }
                    context.Response.Close();
                    return;
                }

                Answer answer = OnUpdate(seen);
                if (answer.Hang)
                {
                    await Task.Delay(Timeout.Infinite, m_stop.Token);
                    return;
                }
                if (answer.Abort)
                {
                    context.Response.Abort();
                    return;
                }
                context.Response.StatusCode = answer.Status;
                if (answer.RetryAfter != null)
                    context.Response.Headers["Retry-After"] = answer.RetryAfter;
                if (answer.Body.Length > 0)
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(answer.Body);
                    context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                }
                context.Response.Close();
            }
            catch (Exception)
            {
                // A client that hung up.
            }
        }

        private static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        public void Dispose()
        {
            m_stop.Cancel();
            try { m_listener.Close(); } catch (Exception) { }
            try { m_loop.Wait(1000); } catch (Exception) { }
        }
    }
}
