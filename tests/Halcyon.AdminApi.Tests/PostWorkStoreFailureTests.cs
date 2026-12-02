using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.AdminApi.Operations;
using Halcyon.SharedStore;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// Review fix 5 of brief 43 stage 1: when the operation has run and only the record of its answer cannot be stored (the shared store went away after the work), the answer is the
    /// operation's own, with a header that says the record was not kept. It is not a 503 "nothing was done": the process was stopped.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class PostWorkStoreFailureTests
    {
        /// <summary>A store that reserves, and then cannot record or free anything: the shared store that goes away while the work runs.</summary>
        private sealed class VanishesAfterTheReservation : IIdempotencyStore
        {
            private readonly MemoryIdempotencyStore m_inner = new MemoryIdempotencyStore();

            public Task<IdempotencyRecord> TryReserveAsync(string key, string bodyHash) => m_inner.TryReserveAsync(key, bodyHash);

            public Task CompleteAsync(string key, string bodyHash, int status, string body, string location) => throw new SharedStoreUnavailableException();

            public Task ReleaseAsync(string key) => throw new SharedStoreUnavailableException();

            public void Dispose() => m_inner.Dispose();
        }

        private sealed class DownFromTheStart : IIdempotencyStore
        {
            public Task<IdempotencyRecord> TryReserveAsync(string key, string bodyHash) => throw new SharedStoreUnavailableException();
            public Task CompleteAsync(string key, string bodyHash, int status, string body, string location) => throw new SharedStoreUnavailableException();
            public Task ReleaseAsync(string key) => throw new SharedStoreUnavailableException();
            public void Dispose() { }
        }

        [Test]
        public async Task ARecordThatCannotBeStoredAfterTheWorkIsAnsweredHonestlyAndTheWorkStillHappened()
        {
            using LogCapture log = new LogCapture();
            using ProcessFixture f = new ProcessFixture(idempotencyStore: new VanishesAfterTheReservation());
            string token = await f.ServiceToken("process:control");

            (HttpStatusCode status, System.Text.Json.JsonElement body, HttpResponseMessage response) = await f.Call(HttpMethod.Post, "/v1/process/restart", token,
                new { confirm = ProcessFixture.ProcessName }, "restart-key-0001");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "the process was told to restart: not a 503 that says nothing was done");
            Assert.That(body.GetProperty("exitCode").GetInt32(), Is.EqualTo(63));
            Assert.That(response.Headers.GetValues("Idempotency-Record"), Is.EqualTo(new[] { "not-stored" }));
            Assert.That(await f.Stopped.WaitAsync(TimeSpan.FromSeconds(5)), Is.True, "and it did restart");
            Assert.That(log.Lines.Any(l => l.StartsWith("[ADMIN-API] user") && l.Contains("op process.restart") && l.Contains("outcome ok")), Is.True, "audited as done");
        }

        [Test]
        public async Task AJobThatWasStartedIsAnsweredAsStartedWhenItsRecordCannotBeStored()
        {
            using ProcessFixture f = new ProcessFixture(countdownWaits: true, idempotencyStore: new VanishesAfterTheReservation());
            string token = await f.ServiceToken("process:control");

            (HttpStatusCode status, System.Text.Json.JsonElement body, HttpResponseMessage response) = await f.Call(HttpMethod.Post, "/v1/process/shutdown", token,
                new { confirm = ProcessFixture.ProcessName, delaySeconds = 60 }, "shutdown-key-0001");

            Assert.That(status, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(body.GetProperty("jobId").GetString(), Is.Not.Empty, "the caller can still follow, or cancel, what was started");
            Assert.That(response.Headers.GetValues("Idempotency-Record"), Is.EqualTo(new[] { "not-stored" }));
            Assert.That(response.Headers.Location, Is.Not.Null);
        }

        [Test]
        public async Task ARefusalIsStillARefusalWhenTheReservationCannotBeFreed()
        {
            using ProcessFixture f = new ProcessFixture(idempotencyStore: new VanishesAfterTheReservation());
            string token = await f.ServiceToken("process:control");

            // A stale run is refused inside the operation, after the reservation: freeing it fails, and the caller still gets the 409, not a 503.
            (HttpStatusCode status, System.Text.Json.JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token,
                new { confirm = ProcessFixture.ProcessName, runId = "deadbeef" }, "restart-key-0002");

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("stale_run"));
        }

        [Test]
        public async Task AStoreThatIsDownBeforeAnythingRunsIsStillA503ThatSaysNothingWasDone()
        {
            using ProcessFixture f = new ProcessFixture(idempotencyStore: new DownFromTheStart());
            string token = await f.ServiceToken("process:control");

            (HttpStatusCode status, _, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName }, "restart-key-0003");

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            await Task.Delay(200);
            Assert.That(f.StopCount, Is.EqualTo(0));
        }
    }
}
