using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// A permission change made while the token store is away must still revoke the account's tokens (review F4): the hook
    /// records the revocation with the time of the change, applies it once the store answers, and does so after a restart too.
    /// </summary>
    [TestFixture]
    public class PendingRevocationTests
    {
        private sealed class ThrowingPending : IPendingRevocations
        {
            public bool FailRecord { get; set; }

            public bool FailLoad { get; set; }

            public bool FailForget { get; set; }

            public MemoryPendingRevocations Inner { get; } = new MemoryPendingRevocations();

            public void Record(Guid userId, DateTimeOffset at)
            {
                if (FailRecord)
                    throw new InvalidOperationException("the database is away");
                Inner.Record(userId, at);
            }

            public IReadOnlyList<PendingRevocation> Load()
            {
                if (FailLoad)
                    throw new InvalidOperationException("the database is away");
                return Inner.Load();
            }

            public void Forget(Guid userId, DateTimeOffset at)
            {
                if (FailForget)
                    throw new InvalidOperationException("the database is away");
                Inner.Forget(userId, at);
            }
        }

        private static NewPrincipal LoginOf(Guid user)
        {
            return new NewPrincipal
            {
                Kind = PrincipalKind.User,
                UserId = user,
                Scopes = Scopes.Administrator,
                IdleTimeout = TimeSpan.FromHours(1),
                Lifetime = TimeSpan.FromHours(12),
            };
        }

        private static async Task<bool> IsRefused(ITokenStore store, string token)
        {
            return !(await store.ValidateAsync(token)).IsValid;
        }

        [Test]
        public async Task AHookWithTheStoreDownRecordsTheRevocationDurablyAndSaysSoWithoutAName()
        {
            using SteeredTokenStore store = new SteeredTokenStore(new MemoryTokenStore());
            MemoryPendingRevocations durable = new MemoryPendingRevocations();
            using TokenStorePrincipalInvalidator hook = new TokenStorePrincipalInvalidator(store, durable, retryInterval: Timeout.InfiniteTimeSpan);
            UUID user = UUID.Random();
            store.Down = true;
            using LogCapture log = new LogCapture();

            hook.InvalidateUser(user, "god level changed from 250 to 0");

            Assert.That(durable.Load().Select(p => p.UserId), Is.EqualTo(new[] { user.Guid }));
            Assert.That(hook.PendingCount, Is.EqualTo(1));
            Assert.That(log.Lines, Has.Some.Contains("cannot be reached").And.Contains("recorded in the core database").And.Contains(user.ToString()));
            Assert.That(log.Lines, Has.Some.Contains("No token can be validated while the store is down"));
            await Task.CompletedTask;
        }

        [Test]
        public async Task ARevocationRecordedByAnotherProcessOrTheServerSideToolIsCollectedByARunningOne()
        {
            // ADR 0036 point 7: hc-database has no token store, so after removing an account's scopes it records the revocation in the core database;
            // a running API process finds it by itself (a timer; here the collection is driven by hand) and writes the marker with the recorded time.
            using SteeredTokenStore store = new SteeredTokenStore(new MemoryTokenStore());
            MemoryPendingRevocations durable = new MemoryPendingRevocations();
            using TokenStorePrincipalInvalidator hook = new TokenStorePrincipalInvalidator(store, durable, retryInterval: Timeout.InfiniteTimeSpan);
            Guid user = Guid.NewGuid();
            Guid bystander = Guid.NewGuid();
            IssuedToken old = await store.CreateAsync(LoginOf(user));
            IssuedToken other = await store.CreateAsync(LoginOf(bystander));
            await Task.Delay(30);

            Assert.That(hook.CollectRecorded(), Is.EqualTo(0), "nothing recorded: nothing to do");
            Assert.That(await IsRefused(store, old.Token), Is.False);

            durable.Record(user, await store.NowAsync());   // what the tool does after removing a scope
            await Task.Delay(5);
            IssuedToken afterwards = await store.CreateAsync(LoginOf(user));

            Assert.That(hook.CollectRecorded(), Is.EqualTo(0));
            Assert.That(await IsRefused(store, old.Token), Is.True, "the token issued before the removal is refused");
            Assert.That(await IsRefused(store, afterwards.Token), Is.False, "a login made after it is not");
            Assert.That(await IsRefused(store, other.Token), Is.False, "another account's token is untouched");
            Assert.That(durable.Load(), Is.Empty, "forgotten once applied");
        }

        [Test]
        public async Task TheRetryWritesTheMarkerWithTheOriginalTimeSoALoginMadeAfterTheChangeSurvives()
        {
            using SteeredTokenStore store = new SteeredTokenStore(new MemoryTokenStore());
            MemoryPendingRevocations durable = new MemoryPendingRevocations();
            using TokenStorePrincipalInvalidator hook = new TokenStorePrincipalInvalidator(store, durable, retryInterval: Timeout.InfiniteTimeSpan);
            Guid user = Guid.NewGuid();

            IssuedToken withOldPermissions = await store.CreateAsync(LoginOf(user));
            IssuedToken serviceOfTheirs = await store.CreateAsync(new NewPrincipal { Kind = PrincipalKind.Service, UserId = user, Scopes = Scopes.Observer, Label = "site" });
            await Task.Delay(30);
            store.Down = true;
            hook.InvalidateUser(new UUID(user), "god level changed");   // the change, at this moment, by this process's clock
            await Task.Delay(30);
            store.Down = false;
            IssuedToken afterTheChange = await store.CreateAsync(LoginOf(user));   // a login that read the new permissions

            Assert.That(await IsRefused(store, withOldPermissions.Token), Is.False, "the gap: the store is back and the retry has not run");
            Assert.That(hook.ApplyPending(), Is.EqualTo(0));

            Assert.That(await IsRefused(store, withOldPermissions.Token), Is.True, "revoked by the retry");
            Assert.That(await IsRefused(store, serviceOfTheirs.Token), Is.True, "a service token they made too");
            Assert.That(await IsRefused(store, afterTheChange.Token), Is.False, "the original time, not the time of the retry");
            Assert.That(durable.Load(), Is.Empty, "forgotten once applied");
        }

        [Test]
        public async Task ARestartBetweenTheChangeAndTheStoreReturningDoesNotLoseIt()
        {
            using SteeredTokenStore store = new SteeredTokenStore(new MemoryTokenStore());
            MemoryPendingRevocations durable = new MemoryPendingRevocations();   // stands for the core database: it outlives the process
            Guid user = Guid.NewGuid();
            IssuedToken old = await store.CreateAsync(LoginOf(user));
            await Task.Delay(30);

            store.Down = true;
            using (TokenStorePrincipalInvalidator firstRun = new TokenStorePrincipalInvalidator(store, durable, retryInterval: Timeout.InfiniteTimeSpan))
                firstRun.InvalidateUser(new UUID(user), "password reset");
            // The process ends here. Its memory is gone; the record is not.

            await Task.Delay(30);
            store.Down = false;
            using TokenStorePrincipalInvalidator secondRun = new TokenStorePrincipalInvalidator(store, durable, retryInterval: TimeSpan.FromMilliseconds(50));
            Assert.That(secondRun.PendingCount, Is.EqualTo(0), "nothing in memory yet");
            secondRun.Start();

            Assert.That(() => IsRefused(store, old.Token).GetAwaiter().GetResult(), Is.True.After(5000, 25), "the start-up pass revokes it");
            Assert.That(() => durable.Load().Count, Is.EqualTo(0).After(5000, 25), "and forgets it");
        }

        [Test]
        public async Task TheRetryKeepsTryingWhileTheStoreIsDownThenApplies()
        {
            using SteeredTokenStore store = new SteeredTokenStore(new MemoryTokenStore());
            MemoryPendingRevocations durable = new MemoryPendingRevocations();
            using TokenStorePrincipalInvalidator hook = new TokenStorePrincipalInvalidator(store, durable, retryInterval: TimeSpan.FromMilliseconds(40));
            Guid user = Guid.NewGuid();
            IssuedToken old = await store.CreateAsync(LoginOf(user));
            await Task.Delay(30);

            store.Down = true;
            hook.InvalidateUser(new UUID(user), "estate manager removed");
            await Task.Delay(250);
            Assert.That(hook.PendingCount, Is.EqualTo(1), "still waiting while the store is away");

            store.Down = false;

            Assert.That(() => hook.PendingCount, Is.EqualTo(0).After(5000, 25), "applied by the timer");
            Assert.That(await IsRefused(store, old.Token), Is.True);
            Assert.That(durable.Load(), Is.Empty);
        }

        [Test]
        public async Task ALaterChangeRecordedForTheSameUserIsNotForgottenByTheEarlierOnesRetry()
        {
            MemoryPendingRevocations durable = new MemoryPendingRevocations();
            Guid user = Guid.NewGuid();
            DateTimeOffset first = DateTimeOffset.UtcNow;

            durable.Record(user, first + TimeSpan.FromSeconds(5));
            durable.Record(user, first);   // an earlier time never replaces a later one
            durable.Forget(user, first);   // applying the earlier one does not clear the later one

            Assert.That(durable.Load().Single().At, Is.EqualTo(first + TimeSpan.FromSeconds(5)));
            durable.Forget(user, first + TimeSpan.FromSeconds(5));
            Assert.That(durable.Load(), Is.Empty);
            await Task.CompletedTask;
        }

        [Test]
        public async Task AStoreThatDoesNotAnswerIsGivenUpOnAfterTheTimeoutAndTheRevocationIsRecorded()
        {
            // Review F12: the hook runs on the thread that changed the permission; a hung store must not hold it.
            using SteeredTokenStore store = new SteeredTokenStore(new MemoryTokenStore());
            MemoryPendingRevocations durable = new MemoryPendingRevocations();
            using TokenStorePrincipalInvalidator hook = new TokenStorePrincipalInvalidator(store, durable,
                storeTimeout: TimeSpan.FromMilliseconds(200), retryInterval: Timeout.InfiniteTimeSpan);
            store.HangRevocations = true;
            UUID user = UUID.Random();

            Stopwatch timer = Stopwatch.StartNew();
            hook.InvalidateUser(user, "god level changed");

            Assert.That(timer.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
            Assert.That(durable.Load().Select(p => p.UserId), Is.EqualTo(new[] { user.Guid }));
            store.ReleaseRevocations();
            await Task.CompletedTask;
        }

        [Test]
        public async Task ADurableStoreThatIsAwayStillKeepsTheRevocationInMemoryAndSaysItCouldNotRecordIt()
        {
            using SteeredTokenStore store = new SteeredTokenStore(new MemoryTokenStore());
            ThrowingPending durable = new ThrowingPending { FailRecord = true };
            using TokenStorePrincipalInvalidator hook = new TokenStorePrincipalInvalidator(store, durable, retryInterval: Timeout.InfiniteTimeSpan);
            Guid user = Guid.NewGuid();
            IssuedToken old = await store.CreateAsync(LoginOf(user));
            await Task.Delay(30);
            store.Down = true;
            using LogCapture log = new LogCapture();

            hook.InvalidateUser(new UUID(user), "password reset");

            Assert.That(log.Lines, Has.Some.Contains("Could not record the pending revocation").And.Contains(user.ToString()));
            Assert.That(log.Lines, Has.Some.Contains("kept in memory only"));
            Assert.That(log.Lines.Any(l => l.Contains("the database is away")), Is.False, "the exception's message is not logged, only its type");

            store.Down = false;
            Assert.That(hook.ApplyPending(), Is.EqualTo(0));
            Assert.That(await IsRefused(store, old.Token), Is.True);
        }

        [Test]
        public void ADurableStoreThatCannotBeReadAtStartIsLoggedNotFatal()
        {
            using SteeredTokenStore store = new SteeredTokenStore(new MemoryTokenStore());
            ThrowingPending durable = new ThrowingPending { FailLoad = true };
            using TokenStorePrincipalInvalidator hook = new TokenStorePrincipalInvalidator(store, durable, retryInterval: Timeout.InfiniteTimeSpan);
            using LogCapture log = new LogCapture();

            Assert.DoesNotThrow(() => hook.Start());

            Assert.That(log.Lines, Has.Some.Contains("Could not read the pending token revocations"));
        }

        [Test]
        public async Task ARecordFarAheadOfTheStoresClockIsRevokedUpToTheStoresTimeInstead()
        {
            // This process's clock was wrong when it recorded the change: a marker that far ahead would refuse tokens not yet
            // issued, so the retry falls back to the store's own time (which also revokes a login made in between: safe).
            using SteeredTokenStore store = new SteeredTokenStore(new MemoryTokenStore());
            MemoryPendingRevocations durable = new MemoryPendingRevocations();
            using TokenStorePrincipalInvalidator hook = new TokenStorePrincipalInvalidator(store, durable, retryInterval: Timeout.InfiniteTimeSpan);
            Guid user = Guid.NewGuid();
            IssuedToken old = await store.CreateAsync(LoginOf(user));
            await Task.Delay(30);
            durable.Record(user, DateTimeOffset.UtcNow + TimeSpan.FromHours(3));
            hook.Start();

            Assert.That(hook.ApplyPending(), Is.EqualTo(0));
            Assert.That(await IsRefused(store, old.Token), Is.True);
            await Task.Delay(30);
            IssuedToken later = await store.CreateAsync(LoginOf(user));
            Assert.That(await IsRefused(store, later.Token), Is.False, "the marker is the store's time, not three hours ahead");
        }

        [Test]
        public async Task WithTheStoreUpTheHookRevokesAtOnceAndRecordsNothing()
        {
            using SteeredTokenStore store = new SteeredTokenStore(new MemoryTokenStore());
            MemoryPendingRevocations durable = new MemoryPendingRevocations();
            using TokenStorePrincipalInvalidator hook = new TokenStorePrincipalInvalidator(store, durable, retryInterval: Timeout.InfiniteTimeSpan);
            Guid user = Guid.NewGuid();
            IssuedToken old = await store.CreateAsync(LoginOf(user));
            await Task.Delay(30);

            hook.InvalidateUser(new UUID(user), "god level changed");

            Assert.That(await IsRefused(store, old.Token), Is.True);
            Assert.That(durable.Load(), Is.Empty);
            Assert.That(hook.PendingCount, Is.EqualTo(0));
        }
    }
}
