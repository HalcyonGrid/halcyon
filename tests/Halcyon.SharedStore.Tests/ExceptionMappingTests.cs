using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using StackExchange.Redis;

namespace Halcyon.SharedStore.Tests
{
    /// <summary>
    /// One exception type (ADR 0034 point 5, review L1): whatever the client library throws, a wrapped operation throws
    /// <see cref="SharedStoreUnavailableException"/>, with a fixed message, no inner exception, and nothing the library said in a log.
    /// No server needed.
    /// </summary>
    [TestFixture]
    public sealed class ExceptionMappingTests
    {
        private const string Canary = "canary-key-halcyon:token:deadbeef";

        /// <summary>An <see cref="IDatabase"/> whose every method fails: by throwing, or (an async method) by returning a faulted task.</summary>
        public class FailingDatabase : DispatchProxy
        {
            public Exception Failure { get; set; }

            public bool Faulted { get; set; }

            protected override object Invoke(MethodInfo targetMethod, object[] args)
            {
                if (!Faulted)
                    throw Failure;

                Type returned = targetMethod.ReturnType;
                if (returned == typeof(Task))
                    return Task.FromException(Failure);
                if (returned.IsGenericType && returned.GetGenericTypeDefinition() == typeof(Task<>))
                {
                    MethodInfo fromException = typeof(Task).GetMethod(nameof(Task.FromException), 1, new[] { typeof(Exception) });
                    return fromException.MakeGenericMethod(returned.GetGenericArguments()).Invoke(null, new object[] { Failure });
                }
                throw Failure;
            }
        }

        private static SharedStoreConnection ConnectionThatFails(Exception failure, bool faulted)
        {
            IDatabase database = DispatchProxy.Create<IDatabase, FailingDatabase>();
            ((FailingDatabase)(object)database).Failure = failure;
            ((FailingDatabase)(object)database).Faulted = faulted;
            return SharedStoreConnection.ForTesting(database);
        }

        private static IEnumerable<TestCaseData> Failures()
        {
            Exception[] failures =
            {
                new IndexOutOfRangeException(Canary),
                new NullReferenceException(Canary),
                new InvalidCastException(Canary),
                new ArgumentOutOfRangeException("value", Canary),
                new ArgumentException(Canary),
                new OperationCanceledException(Canary),
                new RedisConnectionException(ConnectionFailureType.SocketFailure, Canary),
                new RedisTimeoutException(Canary, CommandStatus.Unknown),
                new RedisServerException(Canary),
                new TimeoutException(Canary),
                new ObjectDisposedException(Canary),
                new FormatException(Canary),
                new InvalidOperationException(Canary),
                new AggregateException(new TimeoutException(Canary), new FormatException(Canary)),
            };
            foreach (Exception failure in failures)
            {
                yield return new TestCaseData(failure, false).SetName("{m}(" + failure.GetType().Name + ", thrown)");
                yield return new TestCaseData(failure, true).SetName("{m}(" + failure.GetType().Name + ", faulted task)");
            }
        }

        private static IEnumerable<(string Name, Func<SharedStoreConnection, Task> Call)> Operations()
        {
            RedisKey key = SharedKeys.Registration.Key(Guid.NewGuid());
            yield return ("ServerNowAsync", c => c.ServerNowAsync());
            yield return ("GetAsync", c => c.GetAsync(key));
            yield return ("GetWithTtlAsync", c => c.GetWithTtlAsync(key));
            yield return ("SetAsync", c => c.SetAsync(key, "v", TimeSpan.FromSeconds(5)));
            yield return ("SetAsync XX", c => c.SetAsync(key, "v", TimeSpan.FromSeconds(5), when: When.Exists));
            yield return ("DeleteAsync", c => c.DeleteAsync(key));
            yield return ("ExpireAtAsync", c => c.ExpireAtAsync(key, DateTimeOffset.UtcNow.AddMinutes(1)));
            yield return ("IncrementAsync", c => c.IncrementAsync(key, TimeSpan.FromSeconds(5)));
            yield return ("Guard of a raw call", c => c.Guard(() => c.Database.StringGetAsync(key)));
        }

        [TestCaseSource(nameof(Failures))]
        public async Task EveryOperationThrowsTheOneExceptionForAnyFailureOfTheLibrary(Exception failure, bool faulted)
        {
            using LogCapture log = new LogCapture();
            using SharedStoreConnection connection = ConnectionThatFails(failure, faulted);

            foreach ((string name, Func<SharedStoreConnection, Task> call) in Operations())
            {
                SharedStoreUnavailableException e = await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => call(connection), name);
                Assert.That(e.InnerException, Is.Null, name);
                Assert.That(e.ToString(), Does.Not.Contain(Canary), name);
                Assert.That(e.Message, Is.EqualTo(new SharedStoreUnavailableException().Message), name + ": a fixed message");
            }

            Assert.That(log.All, Does.Not.Contain(Canary), "a log line carries the exception's type and never its message");
            Assert.That(log.All, Does.Not.Contain("halcyon:token"), "nor a key");
        }

        [Test]
        public async Task TheTypeNameIsWhatTheLogGets()
        {
            using LogCapture log = new LogCapture();
            using SharedStoreConnection connection = ConnectionThatFails(new IndexOutOfRangeException(Canary), faulted: true);

            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => connection.GetAsync(SharedKeys.Registration.Key(Guid.NewGuid())));

            Assert.That(log.All, Does.Contain(nameof(IndexOutOfRangeException)));
        }

        [Test]
        public async Task ACancellationWhoseTokenIsTheCallersPassesThroughAsItself()
        {
            using CancellationTokenSource caller = new CancellationTokenSource();
            caller.Cancel();
            using SharedStoreConnection connection = ConnectionThatFails(new OperationCanceledException(caller.Token), faulted: true);

            OperationCanceledException e = await Assert.ThrowsAsync<OperationCanceledException>(
                () => connection.GetAsync(SharedKeys.Registration.Key(Guid.NewGuid()), caller.Token));

            Assert.That(e, Is.Not.InstanceOf<SharedStoreUnavailableException>());
            Assert.That(e.CancellationToken, Is.EqualTo(caller.Token));
        }

        [Test]
        public async Task ACancellationOfAnotherTokenIsTheStoreFailing()
        {
            using CancellationTokenSource library = new CancellationTokenSource();
            using CancellationTokenSource caller = new CancellationTokenSource();
            library.Cancel();
            using SharedStoreConnection connection = ConnectionThatFails(new OperationCanceledException(library.Token), faulted: true);

            await Assert.ThrowsAsync<SharedStoreUnavailableException>(
                () => connection.GetAsync(SharedKeys.Registration.Key(Guid.NewGuid()), caller.Token));
        }

        [Test]
        public async Task ASuccessIsPassedThrough()
        {
            Assert.That(await SharedStoreConnection.Run(() => Task.FromResult(42)), Is.EqualTo(42));
        }

        [Test]
        public void ArgumentsAreCheckedBeforeTheStoreIsAsked()
        {
            // A value over its limit or a lifetime out of range is the caller's mistake: an ArgumentException, not "unavailable",
            // and the database (which would throw something else) is never reached.
            using SharedStoreConnection connection = ConnectionThatFails(new InvalidOperationException(Canary), faulted: false);
            RedisKey key = SharedKeys.Registration.Key(Guid.NewGuid());

            Assert.Catch<ArgumentException>(() => connection.SetAsync(key, new string('v', 300), TimeSpan.FromSeconds(5), 256));
            Assert.Catch<ArgumentException>(() => connection.SetAsync(key, "v", TimeSpan.Zero));
            Assert.Catch<ArgumentException>(() => connection.SetAsync(key, "v", TimeSpan.FromDays(500)));
            Assert.Catch<ArgumentException>(() => connection.IncrementAsync(key, TimeSpan.Zero));
        }

        /// <summary>A database whose clock (<c>TIME</c>) is a fixed time of the test's choosing, and whose expiry call records what it was given.</summary>
        public class SkewedClockDatabase : DispatchProxy
        {
            public DateTimeOffset ServerTime { get; set; }

            public DateTime? ExpiredAt { get; set; }

            protected override object Invoke(MethodInfo targetMethod, object[] args)
            {
                if (targetMethod.Name == nameof(IDatabase.ExecuteAsync))
                {
                    long seconds = ServerTime.ToUnixTimeSeconds();
                    return Task.FromResult(RedisResult.Create(new[] { RedisResult.Create((RedisValue)seconds), RedisResult.Create((RedisValue)0L) }));
                }
                if (targetMethod.Name == nameof(IDatabase.KeyExpireAsync))
                {
                    ExpiredAt = args.OfType<DateTime>().FirstOrDefault();
                    return Task.FromResult(true);
                }
                throw new NotSupportedException(targetMethod.Name);
            }
        }

        private static (SharedStoreConnection Connection, SkewedClockDatabase Database) ConnectionWithServerClock(DateTimeOffset serverTime)
        {
            IDatabase proxy = DispatchProxy.Create<IDatabase, SkewedClockDatabase>();
            SkewedClockDatabase database = (SkewedClockDatabase)(object)proxy;
            database.ServerTime = serverTime;
            return (SharedStoreConnection.ForTesting(proxy), database);
        }

        [Test]
        public async Task AnAbsoluteExpiryIsRangeCheckedAgainstTheStoresClockNotThisHosts()
        {
            // The host's clock is not the store's: here the store is 500 days ahead. A time a day after the store's now is fine
            // whatever this host thinks, and one 500 days after the store's now is refused.
            DateTimeOffset serverNow = DateTimeOffset.UtcNow.AddDays(500);
            (SharedStoreConnection connection, SkewedClockDatabase database) = ConnectionWithServerClock(serverNow);
            using (connection)
            {
                RedisKey key = SharedKeys.Registration.Key(Guid.NewGuid());

                Assert.That(await connection.ExpireAtAsync(key, serverNow.AddDays(1)), Is.True);
                Assert.That(database.ExpiredAt, Is.Not.Null);

                // Refused as the caller's mistake (an ArgumentException), not as "the store is unavailable".
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => connection.ExpireAtAsync(key, serverNow.AddDays(500)));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => connection.ExpireAtAsync(key, serverNow.AddDays(-30)));
            }
        }

        [Test]
        public async Task AHostWhoseClockIsFarFromTheStoresStillCanExpireAtAStoreTime()
        {
            DateTimeOffset serverNow = DateTimeOffset.UtcNow.AddDays(-500);
            (SharedStoreConnection connection, _) = ConnectionWithServerClock(serverNow);
            using (connection)
                Assert.That(await connection.ExpireAtAsync(SharedKeys.Registration.Key(Guid.NewGuid()), serverNow.AddMinutes(1)), Is.True);
        }
    }
}
