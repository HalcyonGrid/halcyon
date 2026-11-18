using System;
using System.Linq;
using log4net.Core;
using NUnit.Framework;
using Halcyon.Framework.Health;

namespace Halcyon.Framework.Tests.Health
{
    [TestFixture]
    public class HealthStateTests
    {
        [Test]
        public void ANewStateIsLiveAndReadyOnlyOnceStartupHasPassed()
        {
            HealthState state = new HealthState();
            HealthFlag started = state.AddFlag("started", HealthCheckKind.Startup);

            Assert.That(state.Evaluate(HealthCheckKind.Live), Is.True);
            Assert.That(state.Evaluate(HealthCheckKind.Startup), Is.False);
            Assert.That(state.Evaluate(HealthCheckKind.Ready), Is.False);

            started.Set();

            Assert.That(state.Evaluate(HealthCheckKind.Startup), Is.True);
            Assert.That(state.Evaluate(HealthCheckKind.Ready), Is.True);
        }

        [Test]
        public void StartupLatchesForTheLifeOfTheProcess()
        {
            HealthState state = new HealthState();
            HealthFlag started = state.AddFlag("started", HealthCheckKind.Startup);

            started.Set();
            Assert.That(state.Evaluate(HealthCheckKind.Startup), Is.True);

            started.Clear();

            Assert.That(state.Evaluate(HealthCheckKind.Startup), Is.True, "startup stays healthy once it has been");
            Assert.That(state.Evaluate(HealthCheckKind.Ready), Is.True);
        }

        [Test]
        public void ReadinessIsUnhealthyDuringShutdownWhileLivenessIsNot()
        {
            HealthState state = new HealthState();
            state.AddFlag("started", HealthCheckKind.Startup, true);

            Assert.That(state.Evaluate(HealthCheckKind.Ready), Is.True);

            state.BeginShutdown();

            Assert.That(state.IsShuttingDown, Is.True);
            Assert.That(state.Evaluate(HealthCheckKind.Ready), Is.False);
            Assert.That(state.Evaluate(HealthCheckKind.Live), Is.True);
            Assert.That(state.Evaluate(HealthCheckKind.Startup), Is.True, "startup is a latch, shutdown does not undo it");
        }

        [Test]
        public void ALiveCheckFailingMakesTheProcessUnhealthy()
        {
            HealthState state = new HealthState();
            bool ticking = true;
            state.AddCheck("heartbeat", HealthCheckKind.Live, () => ticking);

            Assert.That(state.Evaluate(HealthCheckKind.Live), Is.True);

            ticking = false;

            Assert.That(state.Evaluate(HealthCheckKind.Live), Is.False);
        }

        [Test]
        public void ACheckThatThrowsCountsAsFailing()
        {
            HealthState state = new HealthState();
            state.AddCheck("broken", HealthCheckKind.Live, () => { throw new InvalidOperationException("boom"); });

            Assert.That(state.Evaluate(HealthCheckKind.Live), Is.False);
        }

        [Test]
        public void AFailingCheckIsLoggedOnceUntilItChanges()
        {
            using (LogCapture log = new LogCapture(Level.Warn))
            {
                HealthState state = new HealthState();
                bool value = false;
                state.AddCheck("the thing", HealthCheckKind.Live, () => value);

                for (int i = 0; i < 5; i++)
                    state.Evaluate(HealthCheckKind.Live);

                Assert.That(log.Events.Count(e => e.Level == Level.Warn), Is.EqualTo(1), "one warning however many probes");
                Assert.That(log.Events.Single().RenderedMessage, Does.Contain("the thing"));

                value = true;
                state.Evaluate(HealthCheckKind.Live);
                value = false;
                state.Evaluate(HealthCheckKind.Live);
                state.Evaluate(HealthCheckKind.Live);

                Assert.That(log.Events.Count(e => e.Level == Level.Warn), Is.EqualTo(2), "a second warning when it fails again");
            }
        }

        [Test]
        public void ARecoveryIsLoggedAtInfoNotAsAWarning()
        {
            using (LogCapture log = new LogCapture(Level.Info))
            {
                HealthState state = new HealthState();
                bool value = false;
                state.AddCheck("recovering", HealthCheckKind.Live, () => value);

                state.Evaluate(HealthCheckKind.Live);
                value = true;
                state.Evaluate(HealthCheckKind.Live);

                Assert.That(log.Events.Select(e => e.Level), Is.EqualTo(new[] { Level.Warn, Level.Info }));
            }
        }

        [Test]
        public void BeginShutdownIsLoggedOnce()
        {
            using (LogCapture log = new LogCapture(Level.Info))
            {
                HealthState state = new HealthState();
                state.BeginShutdown();
                state.BeginShutdown();

                Assert.That(log.Events.Count, Is.EqualTo(1));
            }
        }
    }
}
