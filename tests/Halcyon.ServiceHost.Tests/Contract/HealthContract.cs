using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using NUnitAssert = NUnit.Framework.Assert;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>
    /// The health endpoints as ADR 0028 and AGENTS.md rule 10 fix them, asserted against a running service: the three paths, GET and
    /// HEAD, the status, the content type and the exact bytes of the body, readiness going to 503 once shutdown has begun while liveness
    /// stays up, start-up latched, and (so a drain is real) the service's own route still answering after readiness has gone.
    /// Every service's own test project calls this; none restates the contract.
    /// </summary>
    public static class HealthContract
    {
        public static readonly string[] Paths = { "/health/live", "/health/startup", "/health/ready" };

        public const string HealthyBody = "{\"status\":\"Healthy\"}";
        public const string UnhealthyBody = "{\"status\":\"Unhealthy\"}";

        /// <summary>
        /// The whole contract: healthy now, then <paramref name="beginShutdown"/> (what SIGTERM does first), then the shutting-down state.
        /// </summary>
        /// <param name="stillAnswersUrl">A route of the service that needs the token; it must answer 200 after shutdown has begun. Null skips it.</param>
        public static async Task Assert(string baseUrl, Action beginShutdown, string stillAnswersUrl = null, string token = null)
        {
            await AssertServing(baseUrl);
            beginShutdown();
            await AssertShuttingDown(baseUrl);

            if (stillAnswersUrl != null)
            {
                using (HttpClient client = NewClient())
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, stillAnswersUrl))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using (HttpResponseMessage response = await client.SendAsync(request))
                        NUnitAssert.That((int)response.StatusCode, Is.EqualTo(200), "a service route must keep answering while it drains");
                }
            }
        }

        /// <summary>All three endpoints healthy, on GET and on HEAD.</summary>
        public static async Task AssertServing(string baseUrl)
        {
            foreach (string path in Paths)
            {
                await AssertAnswer(baseUrl, path, HttpMethod.Get, 200, HealthyBody);
                await AssertAnswer(baseUrl, path, HttpMethod.Head, 200, HealthyBody);
            }
        }

        /// <summary>After shutdown began: liveness up, start-up still latched, readiness 503.</summary>
        public static async Task AssertShuttingDown(string baseUrl)
        {
            foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Head })
            {
                await AssertAnswer(baseUrl, "/health/live", method, 200, HealthyBody);
                await AssertAnswer(baseUrl, "/health/startup", method, 200, HealthyBody);
                await AssertAnswer(baseUrl, "/health/ready", method, 503, UnhealthyBody);
            }
        }

        /// <summary>A health endpoint that is not up (a start-up check still failing): the status and the exact body.</summary>
        public static Task AssertUnhealthy(string baseUrl, string path)
        {
            return AssertAnswer(baseUrl, path, HttpMethod.Get, 503, UnhealthyBody);
        }

        private static async Task AssertAnswer(string baseUrl, string path, HttpMethod method, int status, string body)
        {
            string what = method + " " + path;
            using (HttpClient client = NewClient())
            using (HttpRequestMessage request = new HttpRequestMessage(method, baseUrl + path))
            using (HttpResponseMessage response = await client.SendAsync(request))
            {
                NUnitAssert.That((int)response.StatusCode, Is.EqualTo(status), what);
                NUnitAssert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"), what + " content type");
                NUnitAssert.That(response.Content.Headers.ContentLength, Is.EqualTo(body.Length), what + " content length");

                string actual = await response.Content.ReadAsStringAsync();
                NUnitAssert.That(actual, Is.EqualTo(method == HttpMethod.Head ? String.Empty : body), what + " body");
            }
        }

        private static HttpClient NewClient()
        {
            return new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
        }
    }
}
