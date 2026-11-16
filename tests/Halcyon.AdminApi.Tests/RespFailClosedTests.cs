using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using NUnit.Framework;
using StackExchange.Redis;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>Review L1: whatever goes wrong inside a RESP operation comes out as the one exception the contract promises. No server needed.</summary>
    [TestFixture]
    public class RespFailClosedTests
    {
        private static IEnumerable<Exception> Failures()
        {
            yield return new IndexOutOfRangeException("a short reply");
            yield return new NullReferenceException("a null TIME reply");
            yield return new InvalidCastException("a reply of another type");
            yield return new OperationCanceledException("the library gave up");
            yield return new ArgumentOutOfRangeException("value", "a number out of range");
            yield return new RedisConnectionException(ConnectionFailureType.SocketFailure, "gone halcyon:token:abc");
            yield return new AggregateException(new TimeoutException("slow"), new FormatException("odd"));
        }

        [TestCaseSource(nameof(Failures))]
        public async Task AnyFailureIsTheStoreBeingUnavailable(Exception failure)
        {
            using LogCapture log = new LogCapture();

            TokenStoreUnavailableException e = await Assert.ThrowsAsync<TokenStoreUnavailableException>(
                () => RespTokenStore.FailClosed<int>(() => throw failure));

            Assert.That(e.InnerException, Is.Null);
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain(failure.Message), "the type only, never the text");
        }

        [Test]
        public async Task ASuccessIsPassedThrough()
        {
            Assert.That(await RespTokenStore.FailClosed(() => Task.FromResult(42)), Is.EqualTo(42));
        }
    }
}
