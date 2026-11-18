using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Jobs;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// Review fix 1 of brief 43 stage 1: a process's name is unique to its host (two pods on one port must not share it), and the idempotency record is per process, so
    /// pod 1's answer is never replayed to pod 2 through a shared store. <c>confirm</c> stays what ADR 0037 says it is: a guard against a slip, not a secret.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class ProcessNameTests
    {
        [Test]
        public void TheNameHasTheRoleTheHostAndThePort()
        {
            Assert.That(ProcessNames.For("simulator", "pod-1", 9000), Is.EqualTo("simulator-pod-1-9000"));
            Assert.That(ProcessNames.For("simulator", "pod-2", 9000), Is.Not.EqualTo(ProcessNames.For("simulator", "pod-1", 9000)), "two pods on one port");
            Assert.That(ProcessNames.For("userserver", "pod-1", 8002), Is.EqualTo("userserver-pod-1-8002"));
            Assert.That(ProcessNames.For("gridserver", "pod-1", 8001), Is.EqualTo("gridserver-pod-1-8001"));
        }

        [TestCase("Host With Spaces.example.org", "simulator-Host-With-Spaces.example.org-9000")]
        [TestCase("evil\nhost", "simulator-evil-host-9000")]
        [TestCase("", "simulator-host-9000")]
        [TestCase("été", "simulator--t--9000")]
        public void AHostNameIsMadeSafeForTheAuditLineAndAUrl(string host, string expected)
        {
            Assert.That(ProcessNames.For("simulator", host, 9000), Is.EqualTo(expected));
        }

        [Test]
        public void ALongHostIsCutSoTheNameStaysWithinTheAuditLinesLimit()
        {
            string name = ProcessNames.For("simulator", new string('h', 300), 9000);
            Assert.That(name.Length, Is.LessThanOrEqualTo(64));
            Assert.That(name, Does.StartWith("simulator-").And.EndWith("-9000"), "the role and the port are never the part that is cut");
        }

        private sealed class Process : IDisposable
        {
            public readonly ApiServerFixture Api;
            public readonly List<string> Stops = new List<string>();

            public Process(string name, ITokenStore tokens, IIdempotencyStore idempotency)
            {
                ProcessControl control = new ProcessControl
                {
                    Name = name,
                    Version = "test",
                    StartedAt = DateTimeOffset.UtcNow,
                    Shutdown = () => { lock (Stops) Stops.Add("shutdown"); },
                    Restart = () => { lock (Stops) Stops.Add("restart"); },
                    Delay = (time, cancel) => System.Threading.Tasks.Task.Delay(System.Threading.Timeout.Infinite, cancel),
                };
                Api = new ApiServerFixture(null, new[] { Halcyon.AdminApi.Operations.ProcessRoutes.Group(control), Halcyon.AdminApi.Jobs.JobRoutes.JobsGroup() }, tokenStore: tokens, idempotencyStore: idempotency);
            }

            public async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> Restart(string token, string confirm, string key)
            {
                using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/v1/process/restart") { Content = JsonContent.Create(new { confirm, delaySeconds = 300 }) };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.Add("Idempotency-Key", key);
                HttpResponseMessage response = await Api.Http.SendAsync(request);
                return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone(), response);
            }

            public void Dispose()
            {
                Api.Dispose();
            }
        }

        [Test]
        public async Task TwoProcessesOnOneStoreDoNotReplayEachOthersAnswersToTheSameKey()
        {
            MemoryTokenStore tokens = new MemoryTokenStore();
            MemoryIdempotencyStore records = new MemoryIdempotencyStore();
            using Process one = new Process("simulator-pod-1-9000", tokens, records);
            using Process two = new Process("simulator-pod-2-9000", tokens, records);
            IssuedToken issued = await tokens.CreateAsync(new NewPrincipal { Kind = PrincipalKind.Service, UserId = Guid.NewGuid(), UserName = "t", Scopes = new[] { "process:control" }, Label = "t", Origin = "t" });

            (HttpStatusCode first, JsonElement firstBody, _) = await one.Restart(issued.Token, "simulator-pod-1-9000", "restart-key-0001");
            // The same administrator, key, path and body arrive at the other process (a balancer, a script): it is its own request and its own job.
            (HttpStatusCode second, JsonElement secondBody, HttpResponseMessage secondResponse) = await two.Restart(issued.Token, "simulator-pod-2-9000", "restart-key-0001");

            Assert.That(first, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(second, Is.EqualTo(HttpStatusCode.Accepted), "not a 422 for another body, and not a replay of pod 1's answer: " + secondBody);
            Assert.That(secondResponse.Headers.Contains("Idempotent-Replay"), Is.False);
            Assert.That(secondBody.GetProperty("target").GetString(), Is.EqualTo("simulator-pod-2-9000"));
            Assert.That(secondBody.GetProperty("jobId").GetString(), Is.Not.Empty);

            // And on the same process the key still replays.
            (HttpStatusCode again, _, HttpResponseMessage replay) = await two.Restart(issued.Token, "simulator-pod-2-9000", "restart-key-0001");
            Assert.That(again, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(replay.Headers.GetValues("Idempotent-Replay"), Is.EqualTo(new[] { "true" }));
        }

        [Test]
        public async Task AConfirmationIsAGuardAgainstASlipNotASecretTheNameIsPublicToAnyoneWhoMayReadTheProcess()
        {
            // GET /v1/process (diagnostics:read) gives the name, and a refused stop says what it must be: so anyone allowed to stop the process can read what to confirm.
            using ProcessFixture f = new ProcessFixture();
            string reader = await f.ServiceToken("diagnostics:read");
            (_, JsonElement process, _) = await f.Call(HttpMethod.Get, "/v1/process", reader);
            Assert.That(process.GetProperty("name").GetString(), Is.EqualTo(ProcessFixture.ProcessName));

            string controller = await f.ServiceToken("process:control");
            (_, JsonElement refusal, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", controller, new { });
            Assert.That(refusal.GetProperty("expected").GetString(), Is.EqualTo(ProcessFixture.ProcessName));
        }
    }
}
