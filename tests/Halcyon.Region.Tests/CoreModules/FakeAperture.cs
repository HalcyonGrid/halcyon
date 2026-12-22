using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Several Aperture instances in memory, behind one HTTP handler that picks the instance by the request's host and
    /// port. Each keeps what Aperture keeps for a capability (registered or not, paused or not), and any bandwidth it is sent
    /// with ADDCAP or LIMIT (Aperture ignores it; kept so that a test sees whether the region sent one), and answers the
    /// control routes the way docs/aperture/api.md says: 400 for a wrong token, ADDCAP idempotent, LIMIT 400 for an
    /// unregistered capability, the rest 200. An instance can be down (connection refused), hung (never answers), and
    /// restarted (up again with nothing registered).
    /// </summary>
    internal sealed class FakeCluster : HttpMessageHandler
    {
        public const string Token = "t0ken";

        public sealed class Instance
        {
            public readonly string Authority;
            public volatile bool Up = true;
            public volatile bool Hung;

            /// <summary>Awaited before a request is answered; null for none. Gets the verb.</summary>
            public Func<string, Task> Before;

            public readonly ConcurrentDictionary<Guid, Cap> Caps = new ConcurrentDictionary<Guid, Cap>();
            public readonly ConcurrentQueue<string> Requests = new ConcurrentQueue<string>();   // "VERB cap [bandwidth]"
            public int Attempts;

            public Instance(string authority)
            {
                Authority = authority;
            }

            public string BaseUrl { get { return "http://" + Authority; } }

            public bool Has(Guid cap) { return Caps.ContainsKey(cap); }

            public bool Has(LibreMetaverse.UUID cap) { return Caps.ContainsKey(cap.Guid); }

            public Cap Get(LibreMetaverse.UUID cap) { return Caps[cap.Guid]; }

            /// <summary>The process stops and a new one starts: it knows no capability.</summary>
            public void Restart()
            {
                Caps.Clear();
                Up = true;
                Hung = false;
            }

            public string[] Verbs(string verb) { return Requests.Where(r => r.StartsWith(verb + " ")).ToArray(); }
        }

        public sealed class Cap
        {
            public long Limit;
            public bool Paused;
        }

        public readonly Dictionary<string, Instance> Instances = new Dictionary<string, Instance>(StringComparer.OrdinalIgnoreCase);

        private int m_inFlight;
        private int m_peak;
        public TimeSpan Delay = TimeSpan.Zero;

        /// <summary>The most requests that were being answered at once.</summary>
        public int PeakInFlight { get { return Volatile.Read(ref m_peak); } }

        public FakeCluster(params string[] authorities)
        {
            foreach (string authority in authorities)
                Instances[authority] = new Instance(authority);
        }

        public Instance this[string authority] { get { return Instances[authority]; } }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Instance instance;
            if (!Instances.TryGetValue(request.RequestUri.Authority, out instance))
                throw new HttpRequestException("Connection refused (" + request.RequestUri.Authority + ")", new System.Net.Sockets.SocketException(111));

            Interlocked.Increment(ref instance.Attempts);
            if (!instance.Up)
                throw new HttpRequestException("Connection refused", new System.Net.Sockets.SocketException(111));

            int now = Interlocked.Increment(ref m_inFlight);
            int peak;
            while (now > (peak = Volatile.Read(ref m_peak)) && Interlocked.CompareExchange(ref m_peak, now, peak) != peak) { }
            try
            {
                // /CAPS/HTT/{verb}/{token}/{cap}[/{bandwidth}]
                string[] parts = request.RequestUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                string verb = parts[2];

                if (instance.Before != null)
                    await instance.Before(verb).ConfigureAwait(false);
                if (instance.Hung)
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                if (Delay > TimeSpan.Zero)
                    await Task.Delay(Delay, cancellationToken).ConfigureAwait(false);
                if (!instance.Up)
                    throw new HttpRequestException("Connection reset");

                Guid cap = Guid.Parse(parts[4]);
                instance.Requests.Enqueue(verb + " " + cap + (parts.Length > 5 ? " " + parts[5] : string.Empty));

                if (parts[3] != Token)
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);

                switch (verb)
                {
                    case "ADDCAP":
                    {
                        Cap registered = instance.Caps.GetOrAdd(cap, _ => new Cap());
                        if (parts.Length > 5)
                            registered.Limit = long.Parse(parts[5]);
                        break;
                    }
                    case "REMCAP":
                        instance.Caps.TryRemove(cap, out _);
                        break;
                    case "PAUSE":
                        if (instance.Caps.TryGetValue(cap, out Cap toPause)) toPause.Paused = true;
                        break;
                    case "RESUME":
                        if (instance.Caps.TryGetValue(cap, out Cap toResume)) toResume.Paused = false;
                        break;
                    case "LIMIT":
                        if (!instance.Caps.TryGetValue(cap, out Cap toLimit))
                            return new HttpResponseMessage(HttpStatusCode.BadRequest);
                        toLimit.Limit = long.Parse(parts[5]);
                        break;
                    default:
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            finally
            {
                Interlocked.Decrement(ref m_inFlight);
            }
        }
    }

    /// <summary>Collects what the region modules log at or above a level.</summary>
    internal sealed class RegionLogCapture : IDisposable
    {
        private readonly Hierarchy m_repository;
        private readonly MemoryAppender m_appender = new MemoryAppender();
        private readonly Level m_previousLevel;

        public RegionLogCapture(Level threshold)
        {
            m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(Halcyon.Region.CoreModules.Capabilities.ApertureControl).Assembly);
            m_previousLevel = m_repository.Root.Level;
            m_appender.Threshold = threshold;
            m_appender.ActivateOptions();
            m_repository.Root.AddAppender(m_appender);
            m_repository.Root.Level = Level.All;
            m_repository.Configured = true;
        }

        public IList<string> Messages
        {
            get { return m_appender.GetEvents().Select(e => e.RenderedMessage).ToList(); }
        }

        public void Dispose()
        {
            m_repository.Root.RemoveAppender(m_appender);
            m_repository.Root.Level = m_previousLevel;
        }
    }
}
