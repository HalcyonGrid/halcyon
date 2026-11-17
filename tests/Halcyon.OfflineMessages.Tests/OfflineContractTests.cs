using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.OfflineMessages.Tests
{
    /// <summary>
    /// The empty service's wire contract (brief 37 stage 1 item 3): the host's health and token contracts against the real service, and
    /// its one route, <c>GET /offline/v1/status</c>, pinned by a golden file. The service is built and listens in process on a free port;
    /// it opens no database yet, so the connection string below is never used.
    /// </summary>
    [TestFixture]
    public class OfflineContractTests
    {
        private const string Token = "offline-contract-test-token";

        private ServiceApp m_app;
        private string m_url;

        [SetUp]
        public void StartTheService()
        {
            OfflineSettings settings = new OfflineSettings
            {
                ListenAddress = "127.0.0.1",
                Port = 0,
                Token = Token,
                CoreConnectionString = "Server=never-opened;Database=none;",
            };
            Assert.That(settings.Problems(), Is.Empty);

            m_app = ServiceProgram.CreateApp(OfflineService.Definition, settings);
            m_app.Start();
            m_url = System.Linq.Enumerable.First(m_app.Addresses).Replace("[::]", "127.0.0.1");
        }

        [TearDown]
        public void StopTheService()
        {
            m_app.Dispose();
        }

        [Test]
        public async Task TheHealthEndpointsAreTheContractAndTheStatusRouteKeepsAnsweringWhileItDrains()
        {
            await HealthContract.Assert(m_url, m_app.Health.BeginShutdown, m_url + "/offline/v1/status", Token);
        }

        [Test]
        public async Task TheStatusRouteNeedsTheTokenAndRefusesEveryWrongOneIdentically()
        {
            await TokenContract.Assert(m_url + "/offline/v1/status", Token);
        }

        [Test]
        public async Task DuringARotationEitherTokenIsLetThroughAndAThirdGetsTheIdenticalRefusal()
        {
            const string previous = "offline-previous-test-token-01";
            OfflineSettings settings = new OfflineSettings
            {
                ListenAddress = "127.0.0.1",
                Port = 0,
                Token = Token,
                PreviousToken = previous,
                CoreConnectionString = "Server=never-opened;Database=none;",
            };

            using (ServiceApp rotating = ServiceProgram.CreateApp(OfflineService.Definition, settings))
            {
                rotating.Start();
                string url = System.Linq.Enumerable.First(rotating.Addresses).Replace("[::]", "127.0.0.1");

                await TokenContract.Assert(url + "/offline/v1/status", Token, previousToken: previous);
            }
        }

        [Test]
        public async Task NothingButTheHealthPathsIsOpenWhateverTheMethodAndHoweverThePathIsWritten()
        {
            await PathContract.AssertEverythingButTheHealthPathsIsRefusedIdentically(m_url, "/offline/v1/status");
        }

        [Test]
        public async Task TheStatusReplyIsTheGoldenShapeAndSaysItsServiceAndContract()
        {
            using (HttpClient client = new HttpClient())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, m_url + "/offline/v1/status"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
                using (HttpResponseMessage response = await client.SendAsync(request))
                {
                    Assert.That((int)response.StatusCode, Is.EqualTo(200));
                    Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));

                    string body = await response.Content.ReadAsStringAsync();
                    Assert.That(body, Is.EqualTo("{\"service\":\"offline-messages\",\"contract\":1}"));
                    GoldenJson.Assert(body, "status");
                }
            }
        }

        [Test]
        public async Task OnlyTheStatusRouteExistsSoFar()
        {
            using (HttpClient client = new HttpClient())
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);

                using (HttpResponseMessage claim = await client.PostAsync(m_url + "/offline/v1/claim", new StringContent("{}")))
                    Assert.That((int)claim.StatusCode, Is.EqualTo(404), "claim is stage 2");
                using (HttpResponseMessage wrongMethod = await client.PostAsync(m_url + "/offline/v1/status", new StringContent("{}")))
                    Assert.That((int)wrongMethod.StatusCode, Is.EqualTo(405));
            }
        }
    }
}
