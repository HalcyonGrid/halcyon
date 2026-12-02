using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.AdminApi.Operations;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// Review fix 7 of brief 43 stage 1: the memory idempotency store has a cap, and a full store neither throws an unhandled exception nor drops a request being served: it evicts the
    /// oldest answered record, and with only requests in progress left it refuses (<c>503</c>, nothing done).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class MemoryIdempotencyCapTests
    {
        [Test]
        public async Task AFullStoreEvictsTheOldestAnsweredRecordAndNeverOneInProgress()
        {
            ManualClock clock = new ManualClock(DateTimeOffset.UnixEpoch);
            using MemoryIdempotencyStore store = new MemoryIdempotencyStore(clock, maxEntries: 3);

            await store.TryReserveAsync("a", "h");
            await store.CompleteAsync("a", "h", 200, "{}", null);
            clock.Advance(TimeSpan.FromSeconds(1));
            await store.TryReserveAsync("b", "h");
            await store.CompleteAsync("b", "h", 200, "{}", null);
            clock.Advance(TimeSpan.FromSeconds(1));
            await store.TryReserveAsync("c", "h"); // in progress, the newest

            Assert.That(await store.TryReserveAsync("d", "h"), Is.Null, "a new request is admitted: the oldest answered record (a) made room");
            Assert.That(await store.TryReserveAsync("a", "h"), Is.Null, "a was evicted: it reserves afresh (and evicts b, the oldest answered one left)");
            Assert.That((await store.TryReserveAsync("c", "h"))?.Done, Is.False, "the record of a request in progress was never evicted");
        }

        [Test]
        public async Task AStoreHoldingOnlyRequestsInProgressRefusesANewOneWithItsOwnException()
        {
            using MemoryIdempotencyStore store = new MemoryIdempotencyStore(maxEntries: 2);
            await store.TryReserveAsync("a", "h");
            await store.TryReserveAsync("b", "h");

            await Assert.ThrowsAsync<IdempotencyStoreFullException>(() => store.TryReserveAsync("c", "h"));
            Assert.That((await store.TryReserveAsync("a", "h"))?.Done, Is.False, "what is in progress is untouched, and a key already there is still answered");
        }

        [Test]
        public async Task AnExpiredRecordMakesRoomBeforeAnythingIsEvicted()
        {
            ManualClock clock = new ManualClock(DateTimeOffset.UnixEpoch);
            using MemoryIdempotencyStore store = new MemoryIdempotencyStore(clock, maxEntries: 2);
            await store.TryReserveAsync("a", "h");
            await store.CompleteAsync("a", "h", 200, "{}", null);
            await store.TryReserveAsync("b", "h");
            await store.CompleteAsync("b", "h", 200, "{}", null);
            clock.Advance(IIdempotencyStore.Lifetime + TimeSpan.FromSeconds(1));

            Assert.That(await store.TryReserveAsync("c", "h"), Is.Null);
            Assert.That(await store.TryReserveAsync("d", "h"), Is.Null);
        }

        [Test]
        public async Task AFullStoreOverHttpIsA503ThatSaysNothingWasDone()
        {
            MemoryIdempotencyStore store = new MemoryIdempotencyStore(maxEntries: 1);
            await store.TryReserveAsync("someone-else-in-progress", "h");
            using ProcessFixture f = new ProcessFixture(idempotencyStore: store);
            string token = await f.ServiceToken("process:control");

            (HttpStatusCode status, System.Text.Json.JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName }, "restart-key-0001");

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable), "not an unhandled exception and a 500");
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("unavailable"));
            await Task.Delay(200);
            Assert.That(f.StopCount, Is.EqualTo(0));

            // Without a key nothing is recorded, so nothing is full.
            (HttpStatusCode withoutKey, _, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName });
            Assert.That(withoutKey, Is.EqualTo(HttpStatusCode.OK));
        }
    }
}
