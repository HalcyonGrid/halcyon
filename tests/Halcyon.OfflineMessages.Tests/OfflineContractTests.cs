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
    /// The empty service's wire contract (brief 37 stage 1 item 3). The host's health, token (with a rotation) and path contracts against the real
    /// service are inherited from <see cref="ServiceContractTests{TSettings}"/>: the service says how its settings are made and which route needs
    /// the token, and runs none of them by hand. What is here is the service's own: its one route, <c>GET /offline/v1/status</c>, pinned by a golden
    /// file, and that nothing else exists yet. The service is built and listens in process on a free port; it opens no database yet, so the
    /// connection string below is never used.
    /// </summary>
    [TestFixture]
    public class OfflineContractTests : ServiceContractTests<OfflineSettings>
    {
        protected override ServiceDefinition<OfflineSettings> Definition { get { return OfflineService.Definition; } }

        protected override string ServiceRoute { get { return "/offline/v1/status"; } }

        protected override OfflineSettings ValidSettings()
        {
            return new OfflineSettings
            {
                Token = "offline-contract-test-token",
                CoreConnectionString = "Server=never-opened;Database=none;",
            };
        }

        [Test]
        public async Task TheStatusReplyIsTheGoldenShapeAndSaysItsServiceAndContract()
        {
            using (HttpClient client = new HttpClient())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + "/offline/v1/status"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ServiceToken);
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
        public async Task TheStatusRouteTouchesNoDatabaseSoTheContractRunsWithoutOneAndTheCallsOfStageTwoExist()
        {
            // The calls themselves are tested in the integration tests, over a real MySQL. Here: a claim with an empty body is refused as malformed before
            // anything opens a connection, a wrong method is a 405 and an unknown path a 404.
            using (HttpClient client = new HttpClient())
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ServiceToken);

                using (HttpResponseMessage claim = await client.PostAsync(BaseUrl + "/offline/v1/claim", new StringContent("{}")))
                {
                    Assert.That((int)claim.StatusCode, Is.EqualTo(400), await claim.Content.ReadAsStringAsync());
                    Assert.That(await claim.Content.ReadAsStringAsync(), Is.EqualTo("{\"error\":\"bad_request\"}"));
                }
                using (HttpResponseMessage wrongMethod = await client.PostAsync(BaseUrl + "/offline/v1/status", new StringContent("{}")))
                    Assert.That((int)wrongMethod.StatusCode, Is.EqualTo(405));
                using (HttpResponseMessage nothing = await client.GetAsync(BaseUrl + "/offline/v1/nothing"))
                    Assert.That((int)nothing.StatusCode, Is.EqualTo(404));
            }
        }
    }
}
