using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Halcyon.Framework.Health;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// Collects what a service adds to the host, then builds it. A service's <see cref="ServiceDefinition{TSettings}.Configure"/> is
    /// handed one. What the host already does is not configurable: the health endpoints, the token guard on every other route (and on every path that matches none, unless the service declared that those are 404), the
    /// catch-all, no logging providers but log4net.
    /// </summary>
    public sealed class ServiceAppBuilder
    {
        /// <summary>The largest request body a route takes unless the service says otherwise: 1 MiB.</summary>
        public const long DefaultMaxRequestBodyBytes = 1024 * 1024;

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private readonly string m_logTag;
        private readonly List<Action<IServiceCollection>> m_services = new List<Action<IServiceCollection>>();
        private readonly List<Action<IEndpointRouteBuilder>> m_routes = new List<Action<IEndpointRouteBuilder>>();
        private readonly List<TokenExemptRoute> m_exempt = new List<TokenExemptRoute>();
        private Func<HttpContext, Task> m_unknownPath;
        private IEnumerable<AdminApiRouteGroup> m_adminGroups;
        private IConfigSource m_adminEnvironment;
        private bool m_adminApi;
        private bool m_built;

        public ServiceAppBuilder(ServiceSettings settings, string logTag)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_logTag = logTag ?? throw new ArgumentNullException(nameof(logTag));
        }

        public ServiceSettings Settings { get; }

        /// <summary>What <c>/health/live</c>, <c>/health/startup</c> and <c>/health/ready</c> report. Checks added to it look at this process only (AGENTS.md rule 10).</summary>
        public HealthState Health { get; } = new HealthState();

        /// <summary>The largest request body a route takes; a bigger one is answered 413 by the host, before the route sees it.</summary>
        public long MaxRequestBodyBytes { get; set; } = DefaultMaxRequestBodyBytes;

        /// <summary>
        /// A check that holds <c>/health/startup</c> and readiness back until the service has done what it must do before it serves (its own
        /// in-process set-up). Not a check of the database or another service: an outage must restart nothing (ADR 0028 point 2).
        /// </summary>
        public HealthFlag AddStartupCheck(string name)
        {
            return Health.AddFlag(name, HealthCheckKind.Startup);
        }

        /// <summary>
        /// The seam for everything the host does not provide: a service adds its own services to the container here. Where the shared
        /// store of ADR 0032 (brief 34) goes when it exists: <c>builder.ConfigureServices(services =&gt; services.AddSharedStore(...))</c>.
        /// The settings object is registered under its own type, and <see cref="HealthState"/> as itself.
        /// </summary>
        public ServiceAppBuilder ConfigureServices(Action<IServiceCollection> configure)
        {
            m_services.Add(configure ?? throw new ArgumentNullException(nameof(configure)));
            return this;
        }

        /// <summary>Maps the service's routes. Every one needs the region token (the host checks it first); only the health endpoints are open.</summary>
        public ServiceAppBuilder MapRoutes(Action<IEndpointRouteBuilder> map)
        {
            m_routes.Add(map ?? throw new ArgumentNullException(nameof(map)));
            return this;
        }

        /// <summary>
        /// Declares the routes that the token guard lets through without <c>Authorization: Bearer</c>: <b>none unless this is called</b>, and only from the service's
        /// own code (never configuration or a request). A <see cref="TokenExemptionMode.Public"/> route is a page anyone may fetch; a
        /// <see cref="TokenExemptionMode.SelfAuthenticated"/> one checks a credential of its own (the endpoint must answer a missing or wrong one with the host's
        /// <c>401</c> bytes, <see cref="ServiceResponses.Unauthorized"/>). Everything else the host does still applies to them: the limits, the timeouts, the connection
        /// limiter, the catch-all and the logging rules. The routes are mapped with <see cref="MapRoutes"/> as usual, and a request is let through only when one of them
        /// matches an endpoint. docs/service-host.md, "Routes that need no token", has the rules and what a public route must do for itself.
        /// </summary>
        /// <exception cref="ArgumentNullException">A route is null.</exception>
        public ServiceAppBuilder ExemptFromToken(params TokenExemptRoute[] routes)
        {
            if (routes == null || routes.Any(route => route == null))
                throw new ArgumentNullException(nameof(routes));
            m_exempt.AddRange(routes);
            return this;
        }

        /// <summary>
        /// Declares that a request which matches <b>no endpoint</b> is answered <c>404</c> by this service, with no token asked: for a service that is a public web face, whose browsers
        /// ask for pages and files that are not there (a favicon, a typo). <paramref name="answer"/> is given the request with the status already <c>404</c>, and writes the headers
        /// and the body (a plain page; it must say nothing of the request, and echo no part of its path unencoded). The host logs nothing and counts no refusal for such a request.
        /// <b>Off unless this is called</b>, and no private service calls it: theirs keep the <c>401</c> for every path that does not exist, so that a stranger cannot tell which routes there
        /// are. A path that matches an endpoint, in any spelling routing accepts (another case, a trailing <c>/</c>), is not an unknown path: it needs the token unless an exempt route describes it
        /// (<see cref="ExemptFromToken"/>). Only from the service's own code, never from configuration or a request. Declared once.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="answer"/> is null.</exception>
        /// <exception cref="InvalidOperationException">Already declared.</exception>
        public ServiceAppBuilder AnswerUnknownPaths(Func<HttpContext, Task> answer)
        {
            if (m_unknownPath != null)
                throw new InvalidOperationException("The answer to an unknown path is declared once.");
            m_unknownPath = answer ?? throw new ArgumentNullException(nameof(answer));
            return this;
        }

        /// <summary>
        /// Hosts the admin API of ADR 0019 beside the service, as the grid servers do: its <c>[AdminApi]</c> settings are read from the
        /// <b>environment only</b> (where one installation shares a file between processes, one process's section must not start a second
        /// listener on the same address), it is off unless <c>HALCYON__ADMINAPI__ENABLED=true</c>, it reports down while the host drains,
        /// starts with the host and stops with it.
        /// </summary>
        /// <param name="groups">The route groups this service serves (<see cref="AdminApiRouteGroup.Names"/>); none is fine.</param>
        /// <param name="environment">The environment as configuration; null is the process's. A test passes its own.</param>
        public ServiceAppBuilder AdminApi(IEnumerable<AdminApiRouteGroup> groups, IConfigSource environment = null)
        {
            m_adminApi = true;
            m_adminGroups = groups ?? Array.Empty<AdminApiRouteGroup>();
            m_adminEnvironment = environment;
            return this;
        }

        /// <exception cref="ConfigException">The admin API is enabled and cannot start.</exception>
        /// <exception cref="CannotListenException">The listen address is a name that does not resolve.</exception>
        public ServiceApp Build()
        {
            if (m_built)
                throw new InvalidOperationException("The builder builds once.");
            m_built = true;

            AdminApiServer admin = null;
            if (m_adminApi)
            {
                admin = AdminApiServer.FromConfig(m_adminEnvironment ?? new EnvironmentConfigSource(), m_adminGroups, () => !Health.IsShuttingDown);
            }

            try
            {
                WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
                {
                    ContentRootPath = AppContext.BaseDirectory,
                });

                // The service logs through log4net and only what it chooses to: the framework's logging could write a path or a header.
                builder.Logging.ClearProviders();

                // Resolved here and not in Kestrel's options callback, which runs lazily and would throw from the middle of the host.
                IPAddress address = ResolveListenAddress(Settings.ListenAddress);
                int port = Settings.Port;
                TokenExemptions.Validate(m_exempt);
                WarnIfPlainHttp(address, port);
                if (m_exempt.Count > 0)
                {
                    // What is public, by template: an operator reads this to see what answers without the token. Never a request's path.
                    m_log.InfoFormat("[{0}]: {1} route(s) are exempt from the token, by the service's own declaration: {2}. Every other route needs it.", m_logTag, m_exempt.Count,
                        TokenExemptions.Describe(m_exempt));
                }
                if (m_unknownPath != null)
                    m_log.InfoFormat("[{0}]: A path that matches no endpoint is answered 404 without the token, by the service's own declaration.", m_logTag);
                if (Settings.AllowTestToken)
                {
                    m_log.WarnFormat("[{0}]: allow_test_token is set: the token is accepted although it may be a published throwaway (a test grid's: shorter than {1} "
                        + "characters, or one character repeated), a test token that anyone who has read the repository knows. Never on a real grid.",
                        m_logTag, ServiceSettings.MinimumTokenLength);
                }

                if (!String.IsNullOrEmpty(Settings.PreviousToken))
                {
                    m_log.WarnFormat("[{0}]: A previous token is accepted beside the token: a rotation is open. Remove token_previous (and restart) once every "
                        + "region sends the new token.", m_logTag);
                }
                long maxBody = MaxRequestBodyBytes;
                ServiceSettings settings = Settings;
                ConnectionLimiter limiter = settings.MaxConcurrentConnections == 0 ? null : new ConnectionLimiter(settings.MaxConcurrentConnections);
                builder.WebHost.ConfigureKestrel(kestrel =>
                {
                    kestrel.AddServerHeader = false;
                    kestrel.Limits.MaxRequestBodySize = maxBody;
                    kestrel.Limits.MaxRequestHeadersTotalSize = settings.MaxRequestHeaderBytes;
                    kestrel.Limits.RequestHeadersTimeout = settings.RequestHeaderTimeout;
                    kestrel.Limits.KeepAliveTimeout = settings.KeepAliveTimeout;
                    // Kestrel's own cap would refuse whoever arrives over it, health probes included; the limiter closes the oldest connection that
                    // has not shown the token instead (ConnectionLimiter).
                    Action<ListenOptions> attach = limiter == null ? (Action<ListenOptions>)(_ => { }) : limiter.Attach;
                    if (address == null)
                        kestrel.ListenAnyIP(port, attach);
                    else
                        kestrel.Listen(address, port, attach);
                });

                if (Settings.RequestTimeout > TimeSpan.Zero)
                {
                    TimeSpan requestTimeout = Settings.RequestTimeout;
                    builder.Services.AddRequestTimeouts(options => options.DefaultPolicy = new RequestTimeoutPolicy { Timeout = requestTimeout });
                }

                // How long Stop() waits for requests in flight and hosted services: the host's default is 30 s, which is all of a Compose grace period.
                TimeSpan shutdownTimeout = Settings.ShutdownTimeout;
                builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = shutdownTimeout);

                builder.Services.AddSingleton(Health);
                builder.Services.AddSingleton(Settings.GetType(), Settings);
                if (limiter != null)
                    builder.Services.AddSingleton(limiter); // internal: the tests read how many connections the server has taken in
                int framework = builder.Services.Count;
                foreach (Action<IServiceCollection> configure in m_services)
                    configure(builder.Services);
                GuardHostedServices(builder.Services, framework, m_logTag, Settings.HostedServiceStopTimeout);

                WebApplication app = builder.Build();
                new HostPipeline(m_logTag, Settings.Token, Settings.PreviousToken, limiter, m_exempt, m_unknownPath).Use(app, Health, Settings.RequestTimeout > TimeSpan.Zero);
                foreach (Action<IEndpointRouteBuilder> map in m_routes)
                    map(app);

                return new ServiceApp(app, Health, Health.AddFlag("listening with its configuration loaded", HealthCheckKind.Startup), admin, m_exempt.ToArray());
            }
            catch
            {
                admin?.Dispose();
                throw;
            }
        }

        /// <summary>
        /// The host speaks plain HTTP and has no TLS option (Halcyon terminates no TLS: a proxy in front does, ADR 0030), so off loopback the
        /// region token and every message cross the network in the clear unless the network is private or a proxy terminates TLS. The admin API
        /// warns the same way. Said once at start-up. The operator who has a TLS-terminating proxy or a private network in front says so with
        /// <c>behind_tls_proxy = true</c>, which silences the warning and leaves one information line saying it was a decision.
        /// </summary>
        private void WarnIfPlainHttp(IPAddress address, int port)
        {
            if (address != null && IPAddress.IsLoopback(address))
                return;

            if (Settings.BehindTlsProxy)
            {
                m_log.InfoFormat("[{0}]: Listening on {1}:{2} without TLS, and behind_tls_proxy is set: a TLS-terminating proxy or a private network fronts this service.",
                    m_logTag, address == null ? "every address" : address.ToString(), port);
                return;
            }

            m_log.WarnFormat("[{0}]: Listening on {1}:{2} without TLS: the region token and every message cross the network in the clear. Halcyon does not "
                + "terminate TLS itself: run the service on a private network that only the regions and the grid can reach, or put a TLS-terminating "
                + "proxy in front of it (a load balancer, an ingress), or bind it to loopback with listen_address = \"127.0.0.1\". If one of those is already "
                + "true, say so with [{3}] behind_tls_proxy = true (or {4}=true) and this warning is not logged.",
                m_logTag, address == null ? "every address" : address.ToString(), port, Settings.Section, Settings.EnvironmentName("behind_tls_proxy"));
        }

        /// <summary>The address to listen on, or null for every address.</summary>
        /// <exception cref="CannotListenException">The name does not resolve.</exception>
        private static IPAddress ResolveListenAddress(string address)
        {
            if (String.IsNullOrWhiteSpace(address) || address == "*")
                return null;

            IPAddress ip;
            if (IPAddress.TryParse(address, out ip))
                return ip;

            try
            {
                return Dns.GetHostAddresses(address).FirstOrDefault()
                    ?? throw new CannotListenException("Cannot resolve the listen address '" + address + "': the name has no address.");
            }
            catch (SocketException)
            {
                throw new CannotListenException("Cannot resolve the listen address '" + address + "': the name is not known.");
            }
            catch (ArgumentException)
            {
                throw new CannotListenException("Cannot resolve the listen address '" + address + "': it is not a host name.");
            }
        }

        /// <summary>
        /// Wraps each hosted service the service added so that whatever it throws from <c>StartAsync</c> is a
        /// <see cref="HostedServiceStartException"/>: the process cannot otherwise tell a store that would not connect (any exception type,
        /// a message full of SQL or a host name) from Kestrel failing to listen, and the exit code differs.
        /// </summary>
        private static void GuardHostedServices(IServiceCollection services, int from, string logTag, TimeSpan stopBudget)
        {
            for (int i = from; i < services.Count; i++)
            {
                ServiceDescriptor descriptor = services[i];
                if (descriptor.ServiceType == typeof(IHostedService) && !descriptor.IsKeyedService)
                    services[i] = ServiceDescriptor.Singleton<IHostedService>(provider => new GuardedHostedService(provider, descriptor, logTag, stopBudget));
            }
        }
    }
}
