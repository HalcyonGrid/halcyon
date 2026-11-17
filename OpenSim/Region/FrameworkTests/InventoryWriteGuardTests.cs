using System;
using System.Linq;
using InWorldz.Testing;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework;

namespace OpenSim.Region.FrameworkTests
{
    /// <summary>What a viewer-facing handler does with a failed inventory write (handoff brief 36).</summary>
    [TestFixture]
    public class InventoryWriteGuardTests
    {
        private static readonly string s_failure = FailingWritesInventoryStorage.FailureMessage;

        private static string[] Logged(Action action)
        {
            Hierarchy hierarchy = (Hierarchy)log4net.LogManager.GetRepository(typeof(InventoryWriteGuard).Assembly);
            MemoryAppender appender = new MemoryAppender();
            Level before = hierarchy.Root.Level;
            log4net.Config.BasicConfigurator.Configure(hierarchy, appender);
            hierarchy.Root.Level = Level.All;
            try
            {
                action();
            }
            finally
            {
                hierarchy.Root.RemoveAppender(appender);
                hierarchy.Root.Level = before;
            }
            return appender.GetEvents().Select(e => e.RenderedMessage + (e.ExceptionObject != null ? " " + e.ExceptionObject : "")).ToArray();
        }

        [Test]
        public void OnlyThePlainExceptionIsAFailure()
        {
            Assert.That(InventoryWriteGuard.IsFailure(new InventoryStorageException(s_failure)), Is.True);
            Assert.That(InventoryWriteGuard.IsFailure(new InventoryWriteFailedException()), Is.True);

            Assert.That(InventoryWriteGuard.IsFailure(new InventoryObjectMissingException("gone")), Is.False);
            Assert.That(InventoryWriteGuard.IsFailure(new InventorySecurityException("not yours")), Is.False);
            Assert.That(InventoryWriteGuard.IsFailure(new InventoryRuleException("RootRemoval", "refused")), Is.False);
            Assert.That(InventoryWriteGuard.IsFailure(new NullReferenceException()), Is.False, "a bug is not a storage failure");
        }

        [Test]
        public void AFailedWriteIsLoggedOnceWithTheIdsAndTheViewerIsToldOnce()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random() };
            UUID folder = UUID.Random();
            int runs = 0;
            bool ok = true;

            string[] lines = Logged(() =>
                Assert.That(() => ok = InventoryWriteGuard.Run(client, "Moving folder " + folder, () => { runs++; throw new InventoryStorageException(s_failure); }), Throws.Nothing));

            Assert.That(ok, Is.False);
            Assert.That(runs, Is.EqualTo(1));
            Assert.That(client.Alerts, Is.EqualTo(new[] { InventoryWriteGuard.AlertText }));
            string[] ours = lines.Where(l => l.Contains(folder.ToString())).ToArray();
            Assert.That(ours.Length, Is.EqualTo(1), string.Join("\n", lines));
            Assert.That(ours[0], Does.Contain(client.AgentId.ToString()));
            Assert.That(ours[0], Does.Not.Contain("InventoryStorageException"), "the exception is not printed");
            Assert.That(ours[0], Does.Not.Contain(s_failure));
        }

        [Test]
        public void ARefusalPropagatesAndTheViewerIsNotTold()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random() };

            Assert.That(() => InventoryWriteGuard.Run(client, "x", () => { throw new InventoryRuleException("RootRemoval", "refused"); }), Throws.TypeOf<InventoryRuleException>());
            Assert.That(() => InventoryWriteGuard.Run(client, "x", () => { throw new InventorySecurityException("not yours"); }), Throws.TypeOf<InventorySecurityException>());
            Assert.That(() => InventoryWriteGuard.Run(client, "x", () => { throw new InventoryObjectMissingException("gone"); }), Throws.TypeOf<InventoryObjectMissingException>());
            Assert.That(client.Alerts, Is.Empty);
        }

        [Test]
        public void ABugPropagates()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random() };
            Assert.That(() => InventoryWriteGuard.Run(client, "x", () => { throw new InvalidOperationException("bug"); }), Throws.TypeOf<InvalidOperationException>());
            Assert.That(client.Alerts, Is.Empty);
        }

        [Test]
        public void AWriteThatWorksSaysSoAndSendsNothing()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random() };
            bool ran = false;

            Assert.That(InventoryWriteGuard.Run(client, "x", () => ran = true), Is.True);
            Assert.That(ran, Is.True);
            Assert.That(client.Alerts, Is.Empty);
        }

        [Test]
        public void AWriteWithNoViewerFailsQuietlyToo()
        {
            bool ok = true;
            Assert.That(() => ok = InventoryWriteGuard.Run(null, "Adding item " + UUID.Random(), () => { throw new InventoryStorageException(s_failure); }), Throws.Nothing);
            Assert.That(ok, Is.False);
        }

        [Test]
        public void SeveralFailedWritesOfOneRequestAreLoggedEachAndAlertedOnce()
        {
            // Review of brief 36, A8: Empty Trash, multi-delete and multi-move are one request with many writes.
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random() };
            MockClientAPI other = new MockClientAPI { AgentId = UUID.Random() };
            UUID[] folders = { UUID.Random(), UUID.Random(), UUID.Random() };

            string[] lines = Logged(() =>
            {
                using (InventoryWriteGuard.OneAlertPerRequest(client))
                {
                    foreach (UUID folder in folders)
                        InventoryWriteGuard.Run(client, "Moving folder " + folder, () => { throw new InventoryWriteFailedException(); });
                    InventoryWriteGuard.Run(other, "Moving folder " + UUID.Random(), () => { throw new InventoryWriteFailedException(); });
                    Assert.That(client.Alerts, Is.Empty, "nothing is sent until the request ends");
                }
            });

            Assert.That(client.Alerts, Is.EqualTo(new[] { InventoryWriteGuard.AlertText }));
            Assert.That(other.Alerts, Is.EqualTo(new[] { InventoryWriteGuard.AlertText }), "another viewer is not held back");
            foreach (UUID folder in folders)
                Assert.That(lines.Count(l => l.Contains(folder.ToString())), Is.EqualTo(1));
        }

        [Test]
        public void ARequestWhoseWritesAllWorkSendsNoAlert()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random() };

            using (InventoryWriteGuard.OneAlertPerRequest(client))
            {
                InventoryWriteGuard.Run(client, "x", () => { });
            }

            Assert.That(client.Alerts, Is.Empty);
        }
    }
}
