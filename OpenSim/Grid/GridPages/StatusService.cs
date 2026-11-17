using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using log4net;

namespace Halcyon.GridPages
{
    /// <summary>The two numbers read from the core database: how many regions are registered, how many agents are marked online.</summary>
    public sealed record CoreCounts(long RegisteredRegions, long OnlineAgents);

    /// <summary>One service of the status: its configured name and <c>up</c> or <c>down</c>. Nothing else: no address, no error text, no version.</summary>
    public sealed record ServiceStatus(string Name, string Status);

    public sealed record RegionCount(long Registered);

    public sealed record AgentCount(long Online);

    /// <summary>
    /// The status answer, as <c>GET /gridpages/v1/status</c> writes it (a contract from its first release: <c>docs/grid-pages.md</c>). <c>regions</c> and <c>agents</c>
    /// are left out when the grid does not show counts or the database could not be read.
    /// </summary>
    public sealed record StatusReply(
        int Version,
        string Status,
        string Message,
        IReadOnlyList<ServiceStatus> Services,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RegionCount Regions,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentCount Agents,
        string CheckedAt);

    /// <summary>
    /// The grid status (brief 39 decision 5): the configured services' own <c>/health/ready</c>, one GET each with a 2 second timeout, all at once, then
    /// <c>up</c> (all answered 2xx), <c>down</c> (none did) or <c>degraded</c>. The answer is worked out once and held for <c>status_cache_seconds</c> per copy,
    /// whoever asks and however often, so the page cannot be used to flood the services; concurrent requests share the one poll, and a request that is cancelled
    /// does not cancel it. No lock is held across a call (ADR 0029 point 5). The process's own health never depends on this (AGENTS.md rule 10).
    /// </summary>
    public sealed class StatusService : IDisposable
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(StatusService));

        /// <summary>How long one service may take to answer before it counts as down.</summary>
        public static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(2);

        private readonly GridPagesSettings m_settings;
        private readonly PageStore m_pages;
        private readonly TimeProvider m_time;
        private readonly Func<CancellationToken, Task<CoreCounts>> m_counts;
        private readonly HttpClient m_http;
        private readonly object m_gate = new object();
        private Task<StatusReply> m_current;
        private DateTimeOffset m_expires;

        /// <param name="counts">Reads the two counts; <c>null</c> when the grid has no database set. Ignored when <c>show_counts</c> is off.</param>
        public StatusService(GridPagesSettings settings, PageStore pages, TimeProvider time, Func<CancellationToken, Task<CoreCounts>> counts)
        {
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_pages = pages ?? throw new ArgumentNullException(nameof(pages));
            m_time = time ?? throw new ArgumentNullException(nameof(time));
            m_counts = counts;

            // No redirect is followed and no proxy is used: a health address is the service itself, and the answer is its own status code.
            m_http = new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false,
                ConnectTimeout = PollTimeout,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            })
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
        }

        /// <summary>The status, from this copy's last poll if it is younger than the bound, else from a new one.</summary>
        public Task<StatusReply> GetAsync(CancellationToken cancellation)
        {
            Task<StatusReply> poll;
            lock (m_gate)
            {
                DateTimeOffset now = m_time.GetUtcNow();
                if (m_current == null || now >= m_expires)
                {
                    // The poll runs on its own, not on this request: the lock covers only choosing it, never a call.
                    m_current = Task.Run(() => PollAsync(now));
                    m_expires = now + TimeSpan.FromSeconds(m_settings.StatusCacheSeconds);
                }

                poll = m_current;
            }

            return poll.WaitAsync(cancellation);
        }

        private async Task<StatusReply> PollAsync(DateTimeOffset now)
        {
            List<StatusServiceEntry> services = m_settings.StatusServices.ToList();
            Task<bool>[] checks = services.Select(CheckAsync).ToArray();
            Task<CoreCounts> counts = m_settings.ShowCounts && m_counts != null ? CountsAsync() : Task.FromResult<CoreCounts>(null);
            Task<string> message = MessageAsync();

            await Task.WhenAll(checks.Cast<Task>().Concat(new Task[] { counts, message }));

            List<ServiceStatus> results = new List<ServiceStatus>();
            for (int i = 0; i < services.Count; i++)
                results.Add(new ServiceStatus(services[i].Name, checks[i].Result ? "up" : "down"));

            int up = results.Count(r => r.Status == "up");
            string status = results.Count == 0 || up == results.Count ? "up" : up == 0 ? "down" : "degraded";
            CoreCounts numbers = counts.Result;

            return new StatusReply(
                1,
                status,
                message.Result,
                results,
                numbers == null ? null : new RegionCount(numbers.RegisteredRegions),
                numbers == null ? null : new AgentCount(numbers.OnlineAgents),
                now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        }

        /// <summary>One GET of a service's ready address: up on a 2xx within the timeout, down on anything else. Never throws, and says nothing of why.</summary>
        private async Task<bool> CheckAsync(StatusServiceEntry service)
        {
            try
            {
                using (CancellationTokenSource timeout = new CancellationTokenSource(PollTimeout))
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, service.HealthUrl))
                using (HttpResponseMessage response = await m_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token))
                    return (int)response.StatusCode >= 200 && (int)response.StatusCode < 300;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private async Task<CoreCounts> CountsAsync()
        {
            try
            {
                using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                    return await m_counts(timeout.Token);
            }
            catch (Exception e)
            {
                Log.Warn(GridPagesService.LogTag + " The counts were left out of the status (" + e.GetType().Name + ").");
                return null;
            }
        }

        private async Task<string> MessageAsync()
        {
            try
            {
                PageContent page = await m_pages.GetAsync(PageNames.StatusMessage, CancellationToken.None);
                return page?.Body ?? String.Empty;
            }
            catch (Exception)
            {
                return String.Empty;
            }
        }

        public void Dispose()
        {
            m_http.Dispose();
        }
    }
}
