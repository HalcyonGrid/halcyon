using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ServiceHost.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Halcyon.ServiceHost.TestProcess
{
    /// <summary>
    /// The host's test service as a process. <c>HALCYON_TESTSERVICE_FAULT</c> picks the way it fails; every fault's exception carries
    /// <see cref="Secret"/> in its message, which a service that logs the message (a database error carries SQL and values) would
    /// leak, so a test looks for it in the output.
    /// <list type="bullet">
    /// <item><c>start-throws</c>: a hosted service throws <see cref="InvalidOperationException"/> in <c>StartAsync</c> (the type the host
    /// once took for "cannot listen").</item>
    /// <item><c>start-throws-io</c>: the same with an <see cref="IOException"/>, which is not a listen failure either.</item>
    /// <item><c>stop-throws</c>: a hosted service throws in <c>StopAsync</c>.</item>
    /// <item><c>thread-crash</c>: a thread that is not serving a request throws after the service is up.</item>
    /// <item><c>background-throws</c>: a <see cref="BackgroundService"/> whose <c>ExecuteAsync</c> throws half a second after the service is up
    /// (a store's reconnect loop that dies): a faulted task, not a thread that throws.</item>
    /// <item><c>background-ok</c>: a <see cref="BackgroundService"/> that runs until it is told to stop and then ends by cancellation: no fault.</item>
    /// <item><c>read-throws</c>: reading the settings throws (a bad value in <c>new Uri(...)</c>): before anything is built.</item>
    /// <item><c>start-hangs</c>, <c>start-hangs-token</c>: a hosted service whose <c>StartAsync</c> never returns, ignoring or honouring its token.</item>
    /// <item><c>lifecycle</c>, <c>starting-throws</c>, <c>started-throws</c>: a service written to <c>IHostedLifecycleService</c>.</item>
    /// <item><c>store-after-hung-request</c>, <c>store-slow-stop</c>, <c>store-never-stops</c>: a store whose <c>StopAsync</c> says what token it got and how long it takes.</item>
    /// <item><c>hung-request</c>: <c>GET /test/hang</c> never answers (a request in flight when the process is told to stop).</item>
    /// <item><c>exempt</c>: the service declares the routes of <c>TestService.Exemptions</c> (public pages, a self-authenticated hook) as a service that needs no token for them would.</item>
    /// <item><c>exempt-health</c>, <c>exempt-admin</c>: it declares a route that collides with a health path, or with the admin API's namespace: the start-up is refused.</item>
    /// </list>
    /// </summary>
    public static class Program
    {
        public const string FaultVariable = "HALCYON_TESTSERVICE_FAULT";
        public const string Secret = "the-secret-in-the-exception-message";

        public static int Main(string[] args)
        {
            string fault = Environment.GetEnvironmentVariable(FaultVariable) ?? String.Empty;

            // Like a real service: nothing is set until the environment sets it (the in-process tests' settings start with a token).
            ServiceDefinition<TestSettings> definition = new ServiceDefinition<TestSettings>(TestSettings.SectionName, "TEST SERVICE", "testservice.toml",
                source =>
                {
                    if (fault == "read-throws")
                        throw new FormatException(Secret);
                    TestSettings settings = new TestSettings { Token = String.Empty };
                    settings.ReadFrom(source);
                    return settings;
                },
                (builder, settings) =>
                {
                    builder.MapRoutes(TestService.MapRoutes);
                    Apply(builder, fault);
                }) { CommandLineKeys = TestService.CommandLineKeys };

            return ServiceProgram.Run(args, definition);
        }

        private static void Apply(ServiceAppBuilder builder, string fault)
        {
            switch (fault)
            {
                case "start-throws":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Faulty(() => throw new InvalidOperationException(Secret), null)));
                    break;
                case "start-throws-io":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Faulty(() => throw new IOException(Secret), null)));
                    break;
                case "stop-throws":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Faulty(null, () => throw new InvalidOperationException(Secret))));
                    break;
                case "thread-crash":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Faulty(() =>
                    {
                        Thread thread = new Thread(() =>
                        {
                            Thread.Sleep(500);
                            throw new InvalidOperationException(Secret);
                        });
                        thread.Start();
                    }, null)));
                    break;
                case "background-throws":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new BackgroundThatThrows()));
                    break;
                case "background-ok":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new BackgroundThatWaits()));
                    break;
                case "lifecycle":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Lifecycle(null)));
                    break;
                case "starting-throws":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Lifecycle("StartingAsync")));
                    break;
                case "started-throws":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Lifecycle("StartedAsync")));
                    break;
                case "read-throws":
                    break;
                case "start-hangs":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Hung(false)));
                    break;
                case "start-hangs-token":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Hung(true)));
                    break;
                case "store-after-hung-request":
                    MapHang(builder);
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Stopper(TimeSpan.Zero, true)));
                    break;
                case "store-slow-stop":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Stopper(TimeSpan.FromSeconds(4), true)));
                    break;
                case "store-never-stops":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Stopper(Timeout.InfiniteTimeSpan, false)));
                    break;
                case "hung-request":
                    MapHang(builder);
                    break;
                case "exempt":
                    TestService.DeclareExemptions(builder);
                    break;
                case "exempt-health":
                    builder.ExemptFromToken(TokenExemptRoute.Exact("/health/live", TokenExemptionMode.Public, "GET"));
                    break;
                case "exempt-admin":
                    builder.ExemptFromToken(TokenExemptRoute.Prefix("/v1/", TokenExemptionMode.SelfAuthenticated, "POST"));
                    break;
                case "":
                    break;
                default:
                    throw new ArgumentException("Unknown fault " + fault);
            }
        }

        private static void MapHang(ServiceAppBuilder builder)
        {
            builder.MapRoutes(app => app.MapGet("/test/hang", async (HttpContext context) =>
            {
                await Task.Delay(TimeSpan.FromMinutes(5), context.RequestAborted);
                return "late";
            }));
        }

        /// <summary>A store that cannot connect and retries for ever in <c>StartAsync</c>, with or without looking at the token it was given.</summary>
        private sealed class Hung : IHostedService
        {
            private readonly bool m_honoursTheToken;

            public Hung(bool honoursTheToken)
            {
                m_honoursTheToken = honoursTheToken;
            }

            public async Task StartAsync(CancellationToken cancellationToken)
            {
                Console.Out.WriteLine("START-HUNG");
                Console.Out.Flush();
                await Task.Delay(Timeout.Infinite, m_honoursTheToken ? cancellationToken : CancellationToken.None);
            }

            public Task StopAsync(CancellationToken cancellationToken)
            {
                return Task.CompletedTask;
            }
        }

        /// <summary>
        /// A store that flushes and closes in <c>StopAsync</c>: it says whether the token it was given was already cancelled, waits for
        /// <paramref name="takes"/> (honouring the token or not) and says it finished.
        /// </summary>
        private sealed class Stopper : IHostedService
        {
            private readonly TimeSpan m_takes;
            private readonly bool m_honoursTheToken;

            public Stopper(TimeSpan takes, bool honoursTheToken)
            {
                m_takes = takes;
                m_honoursTheToken = honoursTheToken;
            }

            public Task StartAsync(CancellationToken cancellationToken)
            {
                return Task.CompletedTask;
            }

            public async Task StopAsync(CancellationToken cancellationToken)
            {
                Console.Out.WriteLine("STOPTOKEN cancelled=" + cancellationToken.IsCancellationRequested);
                Console.Out.Flush();
                await Task.Delay(m_takes, m_honoursTheToken ? cancellationToken : CancellationToken.None);
                Console.Out.WriteLine("STOPPED");
                Console.Out.Flush();
            }
        }

        /// <summary>A hosted service written to <see cref="IHostedLifecycleService"/> (the .NET 8 way to connect before anything listens): each hook prints a line.</summary>
        private sealed class Lifecycle : IHostedLifecycleService
        {
            private readonly string m_throwsIn;

            public Lifecycle(string throwsIn)
            {
                m_throwsIn = throwsIn;
            }

            private Task Step(string name)
            {
                Console.Out.WriteLine("LIFECYCLE " + name);
                Console.Out.Flush();
                if (name == m_throwsIn)
                    throw new InvalidOperationException(Secret);
                return Task.CompletedTask;
            }

            public Task StartingAsync(CancellationToken cancellationToken) { return Step("StartingAsync"); }

            public Task StartAsync(CancellationToken cancellationToken) { return Step("StartAsync"); }

            public Task StartedAsync(CancellationToken cancellationToken) { return Step("StartedAsync"); }

            public Task StoppingAsync(CancellationToken cancellationToken) { return Step("StoppingAsync"); }

            public Task StopAsync(CancellationToken cancellationToken) { return Step("StopAsync"); }

            public Task StoppedAsync(CancellationToken cancellationToken) { return Step("StoppedAsync"); }
        }

        private sealed class BackgroundThatThrows : BackgroundService
        {
            protected override async Task ExecuteAsync(CancellationToken stoppingToken)
            {
                await Task.Delay(500, stoppingToken);
                throw new InvalidOperationException(Secret);
            }
        }

        private sealed class BackgroundThatWaits : BackgroundService
        {
            protected override Task ExecuteAsync(CancellationToken stoppingToken)
            {
                return Task.Delay(Timeout.Infinite, stoppingToken);
            }
        }

        private sealed class Faulty : IHostedService
        {
            private readonly Action m_start;
            private readonly Action m_stop;

            public Faulty(Action start, Action stop)
            {
                m_start = start;
                m_stop = stop;
            }

            public Task StartAsync(CancellationToken cancellationToken)
            {
                m_start?.Invoke();
                return Task.CompletedTask;
            }

            public Task StopAsync(CancellationToken cancellationToken)
            {
                m_stop?.Invoke();
                return Task.CompletedTask;
            }
        }
    }
}
