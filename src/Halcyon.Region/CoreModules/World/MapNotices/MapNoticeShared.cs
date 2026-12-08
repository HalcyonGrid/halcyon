// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using log4net;

namespace Halcyon.Region.CoreModules.World.MapNotices
{
    /// <summary>
    /// What every region of a process shares in talking to a map service: the one pooled client (so that the regions' calls to one service share connections), the causes already logged (a cause is
    /// logged once for the process, not once for each region), and how the last stop went.
    /// <para>
    /// <b>The client.</b> A map service is a server outside the grid that the operator chose, so it is not <c>GridKeyRequest.Pooled</c> (the client for calls between Halcyon processes: it takes no proxy, and
    /// the grid key's guard tests are written round it) and not an <see cref="System.Net.HttpWebRequest"/> (the legacy path that shares the runtime's cached client only while every request has the same
    /// settings). It is one <see cref="HttpClient"/> of the module's own, built the same way as the pooled client: <see cref="SocketsHttpHandler"/>, <b>no redirect followed</b> (the key is in the
    /// request, and an address the service redirects to is never sent it), connections reused and re-resolved every two minutes, and a time-out for each call set by the caller. It keeps the
    /// default proxy, as the other outside fetches do. Its <b>certificate check is the runtime's own</b>, with no callback of ours: the same rule as <c>OutsideCertificateCheck</c>
    /// (<c>SslPolicyErrors.None</c>: a chain to an authority the system trusts, a matching name, in date; a self-signed certificate is refused and there is no exception), so no second validator exists.
    /// </para>
    /// </summary>
    public sealed class MapNoticeShared
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly ConcurrentDictionary<string, byte> m_logged = new ConcurrentDictionary<string, byte>();
        private int m_stopTimedOut;

        /// <summary>The shared instance of the simulator.</summary>
        public static MapNoticeShared Process { get; } = new MapNoticeShared();

        /// <summary>Waits before a retry. <see cref="Task.Delay(TimeSpan, CancellationToken)"/> unless a test says otherwise.</summary>
        public Func<TimeSpan, CancellationToken, Task> RetryDelay { get; set; } = (time, cancel) => Task.Delay(time, cancel);

        /// <summary>The handler under <see cref="Client"/>: no redirect followed, no certificate callback.</summary>
        internal SocketsHttpHandler Handler { get; } = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };

        /// <summary>The one client of the process. It has no time-out of its own: each call carries one.</summary>
        public HttpClient Client { get; }

        public MapNoticeShared()
        {
            Client = new HttpClient(Handler, false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        }

        /// <summary>
        /// An update request: the key goes in <c>Authorization</c> as it is. It is made here, beside the handler that follows no redirect, so that the one request that carries the key is never sent
        /// to an address the service redirects to.
        /// </summary>
        internal HttpRequestMessage CreateUpdateRequest(string url, string json, string key)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            request.Headers.TryAddWithoutValidation("Authorization", key);
            return request;
        }

        /// <summary>Whether a stop has run out of time in this process: the stops that follow it wait less, so that a service that does not answer does not make every region's close wait.</summary>
        public bool StopTimedOut
        {
            get { return Volatile.Read(ref m_stopTimedOut) != 0; }
            set { Volatile.Write(ref m_stopTimedOut, value ? 1 : 0); }
        }

        public enum Level
        {
            Debug,
            Warn,
            Error,
        }

        /// <summary>
        /// Logs a line the first time a cause is seen (after the last time the service answered well). A line names a cause and never quotes the key, an address or a header.
        /// </summary>
        public void LogOnce(string cause, Level level, string message)
        {
            if (!m_logged.TryAdd(cause, 0))
                return;
            Log(level, message);
        }

        public void Log(Level level, string message)
        {
            switch (level)
            {
                case Level.Error:
                    m_log.Error(message);
                    break;
                case Level.Warn:
                    m_log.Warn(message);
                    break;
                default:
                    m_log.Debug(message);
                    break;
            }
        }

        /// <summary>The service answered well: a cause that comes up again is news again.</summary>
        public void ClearCauses()
        {
            if (!m_logged.IsEmpty)
                m_logged.Clear();
        }
    }
}
