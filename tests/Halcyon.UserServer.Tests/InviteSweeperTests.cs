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
