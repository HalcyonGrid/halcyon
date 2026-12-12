using System;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>The hourly sweep of the invitation codes (ADR 0051 decision 16): old ended codes go, nothing that can be used does, and a store that is away is a warning and not a crash.</summary>
    [TestFixture]
    public class InviteSweeperTests
    {
        private const long Now = 1800000000;

        [Test]
        public void APassDeletesTheCodesThatEndedLongAgoAndNoOther()
        {
            MemoryInviteStore store = new MemoryInviteStore { Now = Now };
            Guid maker = Guid.NewGuid();
            InviteIssuing.Issue(store, maker, new InviteRequest { LifetimeHours = 1 }, Now - 200L * 86400);
            InviteIssuing.Issue(store, maker, new InviteRequest { LifetimeHours = 1 }, Now - 5L * 86400);
            InviteIssuing.Issue(store, maker, new InviteRequest { NoExpiry = true }, Now - 300L * 86400);

            new InviteSweeper(store, 90).RunOnce();

            Assert.That(store.Count, Is.EqualTo(2), "the one that ended 200 days ago went; the recent and the one that never ends stay");
        }

        [Test]
        public void APassDeletesTheResetCodesThatLapsedAndNoOther()
        {
            MemoryInviteStore invites = new MemoryInviteStore { Now = Now };
            MemoryPasswordResetStore resets = new MemoryPasswordResetStore { Now = Now };
            resets.Put(Guid.NewGuid(), "aa", Now - 100000, Now - 10, Guid.Empty);
            resets.Put(Guid.NewGuid(), "bb", Now - 100, Now + 3600, Guid.Empty);

            new InviteSweeper(invites, 90, passwordResets: resets).RunOnce();

            Assert.That(resets.Count, Is.EqualTo(1), "the lapsed code went; the one that can still be used stays");
        }

        [Test]
        public void AResetStoreThatIsAwayIsAWarningNotACrashAndTheCodesAreStillSwept()
        {
            MemoryInviteStore invites = new MemoryInviteStore { Now = Now };
            MemoryPasswordResetStore resets = new MemoryPasswordResetStore { Now = Now, Fails = new InvalidOperationException("typed-marker") };
            Guid maker = Guid.NewGuid();
            InviteIssuing.Issue(invites, maker, new InviteRequest { LifetimeHours = 1 }, Now - 200L * 86400);

            using (LogCapture log = new LogCapture())
            {
                Assert.DoesNotThrow(() => new InviteSweeper(invites, 90, passwordResets: resets).RunOnce());
                string all = String.Join("\n", log.Lines);
                Assert.That(all, Does.Not.Contain("typed-marker"));
                Assert.That(all, Does.Contain("reset"), "a warning that says which sweep failed");
            }
            Assert.That(invites.Count, Is.EqualTo(0));
        }

        [Test]
        public void AStoreThatIsAwayIsNotACrash()
        {
            MemoryInviteStore store = new MemoryInviteStore { Now = Now, Fails = new InvalidOperationException("typed-marker") };

            using (LogCapture log = new LogCapture())
            {
                Assert.DoesNotThrow(() => new InviteSweeper(store, 90).RunOnce());
                Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("typed-marker"));
            }
        }
    }
}
