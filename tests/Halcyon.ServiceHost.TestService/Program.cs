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
    /// <item><c>hung-request</c>: <c>GET /test/hang</c> never answers (a request in flight when the process is told to stop).</item>
    /// <item><c>slow-stop</c>: a hosted service whose <c>StopAsync</c> ignores its token for ten seconds.</item>
    /// </list>
    /// </summary>
    public static class Program
    {
        public const string FaultVariable = "HALCYON_TESTSERVICE_FAULT";
        public const string Secret = "the-secret-in-the-exception-message";

        public static int Main(string[] args)
        {
            string fault = Environment.GetEnvironmentVariable(FaultVariable) ?? String.Empty;
            return ServiceProgram.Run(args, TestService.Definition(builder => Apply(builder, fault)));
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
                case "hung-request":
                    builder.MapRoutes(app => app.MapGet("/test/hang", async (HttpContext context) =>
                    {
                        await Task.Delay(TimeSpan.FromMinutes(5), context.RequestAborted);
                        return "late";
                    }));
                    break;
                case "slow-stop":
                    builder.ConfigureServices(services => services.AddHostedService(_ => new Faulty(null, () => Thread.Sleep(TimeSpan.FromSeconds(10)))));
                    break;
                case "":
                    break;
                default:
                    throw new ArgumentException("Unknown fault " + fault);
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
