using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The order a stop runs in (docs/service-host.md, "Shutdown"), which the shared store of brief 34 relies on: the listeners stop first and
    /// the requests in flight finish, and only then do the hosted services a service added through <c>ConfigureServices</c> stop, in the reverse
    /// order they started. So a store connection is still open for a request that is being answered while the process stops, and is released
    /// after it.
    /// </summary>
    [TestFixture]
    public class StopOrderTests
    {
        private sealed class Recorder : IHostedService
        {
            private readonly string m_name;
            private readonly List<string> m_events;

            public Recorder(string name, List<string> events)
            {
                m_name = name;
                m_events = events;
            }

            public bool Open { get; private set; }

            public Task StartAsync(CancellationToken cancellationToken)
            {
                lock (m_events)
                    m_events.Add("start " + m_name);
                Open = true;
                return Task.CompletedTask;
            }

            public Task StopAsync(CancellationToken cancellationToken)
            {
                lock (m_events)
                    m_events.Add("stop " + m_name);
                Open = false;
                return Task.CompletedTask;
            }
        }

        [Test]
        public async Task ARequestInFlightWhenTheStopBeginsStillFindsTheHostedServiceOpenAndItIsClosedAfterwards()
        {
            List<string> events = new List<string>();
            Recorder store = new Recorder("store", events);
            string seenByTheRequest = null;

            using (ServiceApp app = TestService.Start(builder =>
            {
                builder.ConfigureServices(services => services.AddSingleton<IHostedService>(store));
                builder.MapRoutes(routes => routes.MapGet("/test/uses-store", async (HttpContext context) =>
                {
                    await Task.Delay(1500);
                    seenByTheRequest = store.Open ? "open" : "closed";
                    return seenByTheRequest;
                }));
            }))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(30) })
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestSettings.GoodToken);
                Task<string> call = client.GetStringAsync(TestService.BaseUrl(app) + "/test/uses-store");
                await Task.Delay(400);
                Assert.That(call.IsCompleted, Is.False, "the request is in flight");

                await Task.Run(() => app.Stop());

                Assert.That(await call, Is.EqualTo("open"), "the store was open for the request that was being answered");
                Assert.That(seenByTheRequest, Is.EqualTo("open"));
                Assert.That(store.Open, Is.False, "and is closed once the stop is over");
                lock (events)
                    Assert.That(events, Is.EqualTo(new[] { "start store", "stop store" }));
            }
        }

        [Test]
        public async Task HostedServicesStopInTheReverseOrderOfTheirStart()
        {
            List<string> events = new List<string>();

            using (ServiceApp app = TestService.Start(builder => builder.ConfigureServices(services =>
            {
                services.AddSingleton<IHostedService>(new Recorder("first", events));
                services.AddSingleton<IHostedService>(new Recorder("second", events));
            })))
            {
                await Task.Run(() => app.Stop());

                lock (events)
                    Assert.That(events, Is.EqualTo(new[] { "start first", "start second", "stop second", "stop first" }));
            }
        }
    }
}
