using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.IntegrationTests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Halcyon.GridPages.Tests
{
    /// <summary>A clock a test moves by hand. Timers still use the system clock, so a timeout in the code under test keeps its real length.</summary>
    internal sealed class FakeTime : TimeProvider
    {
        private DateTimeOffset m_now = new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            return m_now;
        }

        public void Advance(TimeSpan by)
        {
            m_now += by;
        }
    }

    /// <summary>A directory a test owns, removed with it.</summary>
    internal sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halcyon-gridpages-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string name, string text)
        {
            string file = System.IO.Path.Combine(Path, name);
            File.WriteAllText(file, text);
            return file;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, true);
            }
            catch (IOException)
            {
            }
        }
    }

    internal enum FakeBehaviour
    {
        Healthy,
        Unavailable,
        Hangs,
    }

    /// <summary>
    /// Another service's <c>/health/ready</c>, in process on a free port, that answers 200, answers 503, or accepts the request and never replies,
    /// and counts how many requests it got. <see cref="NotListening"/> hands out an address nothing listens on.
    /// </summary>
    internal sealed class FakeService : IAsyncDisposable
    {
        private readonly WebApplication m_app;
        private int m_requests;

        public FakeService(FakeBehaviour behaviour)
        {
            Behaviour = behaviour;
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            m_app = builder.Build();
            m_app.MapGet("/health/ready", async (HttpContext context) =>
            {
                Interlocked.Increment(ref m_requests);
                switch (Behaviour)
                {
                    case FakeBehaviour.Hangs:
                        await Task.Delay(Timeout.Infinite, context.RequestAborted);
                        return Results.Empty;
                    case FakeBehaviour.Unavailable:
                        return Results.Json(new { status = "Unhealthy" }, statusCode: 503);
                    default:
                        return Results.Json(new { status = "Healthy" });
                }
            });
            m_app.StartAsync().GetAwaiter().GetResult();
            BaseUrl = System.Linq.Enumerable.First(m_app.Urls).TrimEnd('/');
        }

        public FakeBehaviour Behaviour { get; set; }

        public string BaseUrl { get; }

        public string HealthUrl { get { return BaseUrl + "/health/ready"; } }

        public int Requests { get { return Volatile.Read(ref m_requests); } }

        /// <summary>An address on which nothing listens (the port was free a moment ago).</summary>
        public static string NotListening()
        {
            return "http://127.0.0.1:" + ChildProcess.FreeTcpPort() + "/health/ready";
        }

        public async ValueTask DisposeAsync()
        {
            using (CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
            {
                try
                {
                    await m_app.StopAsync(limit.Token);
                }
                catch (OperationCanceledException)
                {
                }
            }

            await m_app.DisposeAsync();
        }
    }
}
