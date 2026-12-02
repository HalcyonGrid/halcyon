using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Region.CoreModules.Capabilities;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The region's side of Aperture's control protocol for several instances: every verb goes to every instance, one
    /// instance answering is enough to offer a capability, nothing blocks a caller but the registration at login (and that
    /// for about two seconds at most), and the re-sync brings an instance that lost its state up to date without ever
    /// bringing back a capability that REMCAP took away.
    /// </summary>
    [TestFixture]
    public class ApertureControlTests
    {
        private const string A = "10.0.0.1:8000";
        private const string B = "10.0.0.2:8000";
        private const string UrlA = "http://" + A;
        private const string UrlB = "http://" + B;

        private FakeCluster m_cluster;
        private ApertureControl m_control;

        private static ApertureTiming FastTiming()
        {
            return new ApertureTiming
            {
                CallTimeout = TimeSpan.FromMilliseconds(500),
                RegisterAttemptTimeout = TimeSpan.FromMilliseconds(150),
                RegisterBudget = TimeSpan.FromMilliseconds(900),
                RegisterRetryDelay = TimeSpan.FromMilliseconds(40),
                InstanceBackoff = TimeSpan.FromMilliseconds(200),
                LogInterval = TimeSpan.FromMilliseconds(400),
                ResyncConcurrency = 4,
            };
        }

        [SetUp]
        public void SetUp()
        {
            m_cluster = new FakeCluster(A, B);
            m_control = new ApertureControl(FakeCluster.Token, FastTiming(), m_cluster);
        }

        [TearDown]
        public void TearDown()
        {
            m_control.Dispose();
        }

        private void Idle()
        {
            Assert.That(m_control.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True, "the queued control calls did not finish");
        }

        #region Fan-out

        [Test]
        public void EveryVerbGoesToEveryInstance()
        {
            UUID cap = UUID.Random();

            Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);
            m_control.SetLimit(cap, 100000);
            m_control.Pause(cap);
            Idle();

            foreach (FakeCluster.Instance instance in m_cluster.Instances.Values)
            {
                Assert.That(instance.Has(cap), Is.True, instance.Authority);
                Assert.That(instance.Get(cap).Limit, Is.EqualTo(100000), instance.Authority);
                Assert.That(instance.Get(cap).Paused, Is.True, instance.Authority);
            }

            m_control.Resume(cap);
            Idle();
            Assert.That(m_cluster[A].Get(cap).Paused, Is.False);
            Assert.That(m_cluster[B].Get(cap).Paused, Is.False);

            m_control.Remove(cap);
            Idle();
            Assert.That(m_cluster[A].Has(cap), Is.False);
            Assert.That(m_cluster[B].Has(cap), Is.False);
            Assert.That(m_control.Count, Is.EqualTo(0));
        }

        [Test]
        public void OneInstanceAnsweringIsEnoughToOfferTheCapability()
        {
            m_cluster[B].Up = false;
            UUID cap = UUID.Random();

            Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);
            Assert.That(m_cluster[A].Has(cap), Is.True);
            Assert.That(m_control.Count, Is.EqualTo(1));
        }

        [Test]
        public void WhenNoInstanceAnswersNothingIsRegisteredAndTheCallerIsNotKeptLong()
        {
            m_cluster[A].Up = false;
            m_cluster[B].Up = false;
            UUID cap = UUID.Random();

            Stopwatch watch = Stopwatch.StartNew();
            bool registered = m_control.Register(cap, new[] { UrlA, UrlB });
            watch.Stop();

            Assert.That(registered, Is.False);
            Assert.That(m_control.Count, Is.EqualTo(0));
            Assert.That(m_cluster[A].Attempts, Is.GreaterThan(1), "a couple of tries");
            Assert.That(watch.Elapsed, Is.LessThan(FastTiming().RegisterBudget + TimeSpan.FromMilliseconds(400)));
        }

        [Test]
        public void TheDefaultRegistrationBudgetIsAboutTwoSeconds()
        {
            ApertureTiming defaults = new ApertureTiming();
            FakeCluster dead = new FakeCluster(A);
            dead[A].Up = false;
            using (ApertureControl control = new ApertureControl(FakeCluster.Token, defaults, dead))
            {
                Stopwatch watch = Stopwatch.StartNew();
                Assert.That(control.Register(UUID.Random(), new[] { UrlA }), Is.False);
                watch.Stop();

                Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(2400)));
                Assert.That(dead[A].Attempts, Is.AtLeast(2));
            }
        }

        [Test]
        public void ARegistrationThatSecondTryWorksIsOffered()
        {
            m_cluster[A].Up = false;
            m_cluster[B].Up = false;
            UUID cap = UUID.Random();
            Task.Delay(60).ContinueWith(_ => m_cluster[A].Up = true);

            Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);
            Assert.That(m_cluster[A].Has(cap), Is.True);
        }

        [Test]
        public void AHungInstanceCostsTheRegistrationOnlyItsAttemptTimeoutAndStillOffers()
        {
            m_cluster[B].Hung = true;
            UUID cap = UUID.Random();

            Stopwatch watch = Stopwatch.StartNew();
            Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);
            watch.Stop();

            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(900)));
            Assert.That(m_cluster[A].Has(cap), Is.True);
        }

        [Test]
        public void AWrongTokenIsNotAnAcknowledgement()
        {
            using (ApertureControl wrong = new ApertureControl("not-the-token", FastTiming(), m_cluster))
                Assert.That(wrong.Register(UUID.Random(), new[] { UrlA }), Is.False);
        }

        #endregion

        #region Not blocking, in order

        [Test]
        public void TheVerbsAfterTheRegistrationNeverBlockTheirCaller()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);
            m_cluster[A].Hung = true;
            m_cluster[B].Hung = true;

            Stopwatch watch = Stopwatch.StartNew();
            m_control.Pause(cap);
            m_control.SetLimit(cap, 5000);
            m_control.Resume(cap);
            m_control.Remove(cap);
            watch.Stop();

            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromMilliseconds(100)));
        }

        [Test]
        public void TheRequestsForOneCapabilityArriveInTheOrderTheyWereMade()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA }), Is.True);
            m_cluster.Delay = TimeSpan.FromMilliseconds(3);

            for (int i = 0; i < 10; i++)
            {
                m_control.Pause(cap);
                m_control.Resume(cap);
            }
            m_control.Pause(cap);
            Idle();

            string[] seen = m_cluster[A].Requests.Where(r => r.StartsWith("PAUSE") || r.StartsWith("RESUME")).Select(r => r.Split(' ')[0]).ToArray();
            Assert.That(seen, Is.EqualTo(Enumerable.Repeat(new[] { "PAUSE", "RESUME" }, 10).SelectMany(x => x).Concat(new[] { "PAUSE" })));
            Assert.That(m_cluster[A].Get(cap).Paused, Is.True);
        }

        [Test]
        public void AQueueOfSliderMovesSendsTheLastLimit()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA }), Is.True);
            m_cluster.Delay = TimeSpan.FromMilliseconds(5);

            for (int limit = 1000; limit <= 20000; limit += 1000)
                m_control.SetLimit(cap, limit);
            Idle();

            Assert.That(m_cluster[A].Get(cap).Limit, Is.EqualTo(20000));
        }

        /// <summary>A clock that moves only when the test moves it, so that a backoff window cannot end while a loaded machine is still inside the test.</summary>
        private sealed class HandClock : TimeProvider
        {
            private long m_now = 1000;
            public override long TimestampFrequency { get { return 1000; }  }   // ticks are milliseconds
            public override long GetTimestamp() { return Interlocked.Read(ref m_now); }
            public void Advance(TimeSpan by) { Interlocked.Add(ref m_now, (long)by.TotalMilliseconds); }
        }

        private (ApertureControl Control, HandClock Clock) ControlOnAHandClock()
        {
            HandClock clock = new HandClock();
            ApertureTiming timing = FastTiming();
            timing.Clock = clock;
            timing.InstanceBackoff = TimeSpan.FromSeconds(15);
            return (new ApertureControl(FakeCluster.Token, timing, m_cluster), clock);
        }

        [Test]
        public void ADeadInstanceIsNotAskedAgainForEveryAvatarWithinItsBackoff()
        {
            (ApertureControl control, _) = ControlOnAHandClock();
            using (control)
            {
                UUID[] caps = Enumerable.Range(0, 30).Select(_ => UUID.Random()).ToArray();
                foreach (UUID cap in caps)
                    Assert.That(control.Register(cap, new[] { UrlA, UrlB }), Is.True);

                // The first request to the dead instance fails and starts its backoff. (Requests already on their way when the first fails are each asked, which is why it is one request
                // first: the rest then all start after the failure, whatever the thread pool is doing.)
                m_cluster[B].Up = false;
                control.Pause(caps[0]);
                Assert.That(control.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True, "the queued control calls did not finish");
                int before = m_cluster[B].Attempts;

                foreach (UUID cap in caps.Skip(1))
                    control.Pause(cap);
                Assert.That(control.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True, "the queued control calls did not finish");

                Assert.That(m_cluster[B].Attempts - before, Is.EqualTo(0), "the dead instance was asked within its backoff");
                Assert.That(caps.All(c => m_cluster[A].Get(c).Paused), Is.True, "the live instance was asked for every avatar");
            }
        }

        [Test]
        public void ADeadInstanceIsAskedAgainWhenItsBackoffHasPassed()
        {
            (ApertureControl control, HandClock clock) = ControlOnAHandClock();
            using (control)
            {
                UUID cap = UUID.Random();
                Assert.That(control.Register(cap, new[] { UrlA, UrlB }), Is.True);
                m_cluster[B].Up = false;
                control.Pause(cap);
                Assert.That(control.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);

                int before = m_cluster[B].Attempts;
                control.Resume(cap);
                Assert.That(control.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
                Assert.That(m_cluster[B].Attempts, Is.EqualTo(before), "still inside the backoff");

                clock.Advance(TimeSpan.FromSeconds(14));
                control.Pause(cap);
                Assert.That(control.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
                Assert.That(m_cluster[B].Attempts, Is.EqualTo(before), "one second of it is left");

                clock.Advance(TimeSpan.FromSeconds(2));
                control.Resume(cap);
                Assert.That(control.WaitUntilIdle(TimeSpan.FromSeconds(10)), Is.True);
                Assert.That(m_cluster[B].Attempts, Is.EqualTo(before + 1), "the backoff has passed: the instance is asked again");
            }
        }

        #endregion

        #region The re-sync

        [Test]
        public async Task TheResyncBringsARestartedInstanceUpToDate()
        {
            UUID plain = UUID.Random(), limited = UUID.Random(), paused = UUID.Random(), both = UUID.Random();
            string[] both2 = { UrlA, UrlB };
            foreach (UUID cap in new[] { plain, limited, paused, both })
                Assert.That(m_control.Register(cap, both2), Is.True);
            m_control.SetLimit(limited, 120000);
            m_control.Pause(paused);
            m_control.SetLimit(both, 319000);
            m_control.Pause(both);
            Idle();

            m_cluster[B].Restart();
            Assert.That(m_cluster[B].Caps, Is.Empty, "the restarted instance has forgotten everything");

            await m_control.ResyncAsync();

            FakeCluster.Instance b = m_cluster[B];
            Assert.That(b.Has(plain), Is.True);
            Assert.That(b.Get(plain).Limit, Is.EqualTo(0));
            Assert.That(b.Get(plain).Paused, Is.False);
            Assert.That(b.Get(limited).Limit, Is.EqualTo(120000));
            Assert.That(b.Get(paused).Paused, Is.True);
            Assert.That(b.Get(both).Limit, Is.EqualTo(319000));
            Assert.That(b.Get(both).Paused, Is.True);
            Assert.That(b.Requests.Any(r => r.StartsWith("LIMIT " + both.Guid)), Is.True,
                "the limit goes with LIMIT, which Aperture raises the slider's maximum for; ADDCAP's does not");
        }

        [Test]
        public async Task TheResyncLeavesAHealthyInstanceAsItWas()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA }), Is.True);
            m_control.SetLimit(cap, 50000);
            m_control.Pause(cap);
            Idle();

            await m_control.ResyncAsync();
            await m_control.ResyncAsync();

            Assert.That(m_cluster[A].Get(cap).Limit, Is.EqualTo(50000));
            Assert.That(m_cluster[A].Get(cap).Paused, Is.True);
            Assert.That(m_cluster[A].Caps.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task TheResyncLiftsALimitAnInstanceMissedLiftingAndRepeatsAResumeItMissed()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);
            m_control.SetLimit(cap, 50000);
            m_control.Pause(cap);
            Idle();

            m_cluster[B].Up = false;
            m_control.SetLimit(cap, 0);
            m_control.Resume(cap);
            Idle();
            m_cluster[B].Up = true;
            await Task.Delay(300);   // the instance's backoff

            Assert.That(m_cluster[B].Get(cap).Limit, Is.EqualTo(50000));
            Assert.That(m_cluster[B].Get(cap).Paused, Is.True);

            await m_control.ResyncAsync();

            Assert.That(m_cluster[B].Get(cap).Limit, Is.EqualTo(0));
            Assert.That(m_cluster[B].Get(cap).Paused, Is.False);
        }

        [Test]
        public async Task AnInstanceThatWasDownIsReachedByTheFirstResyncAfterItsBackoff()
        {
            // The instance is down when the capability is registered, restarts, and answers again after its backoff.
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);
            m_cluster[B].Up = false;
            m_cluster[B].Restart();
            m_cluster[B].Up = false;
            await Task.Delay(300);
            m_cluster[B].Up = true;

            await m_control.ResyncAsync();

            Assert.That(m_cluster[B].Has(cap), Is.True);
        }

        [Test]
        public async Task ARemovedCapabilityIsNotBroughtBackByAResyncThatIsUnderWay()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA }), Is.True);

            // The re-sync's ADDCAP is held at Aperture while the capability is removed.
            using (ManualResetEventSlim arrived = new ManualResetEventSlim())
            {
                TaskCompletionSource<bool> release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                m_cluster[A].Before = verb =>
                {
                    if (verb != "ADDCAP")
                        return Task.CompletedTask;
                    arrived.Set();
                    return release.Task;
                };

                Task resync = m_control.ResyncAsync();
                Assert.That(arrived.Wait(TimeSpan.FromSeconds(5)), Is.True, "the re-sync's ADDCAP did not reach Aperture");

                m_control.Remove(cap);
                release.SetResult(true);
                await resync;
                Idle();
            }

            Assert.That(m_cluster[A].Has(cap), Is.False, "REMCAP must be the last word");
            string[] sent = m_cluster[A].Requests.Select(r => r.Split(' ')[0]).ToArray();
            Assert.That(sent.Last(), Is.EqualTo("REMCAP"));
        }

        [Test]
        public async Task ACapabilityRemovedBeforeItsResyncRunsIsSkipped()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA }), Is.True);

            // A PAUSE held at Aperture keeps the capability's queue busy: the re-sync waits behind it, the REMCAP behind that.
            using (ManualResetEventSlim arrived = new ManualResetEventSlim())
            {
                TaskCompletionSource<bool> release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                m_cluster[A].Before = verb =>
                {
                    if (verb != "PAUSE")
                        return Task.CompletedTask;
                    arrived.Set();
                    return release.Task;
                };

                m_control.Pause(cap);
                Assert.That(arrived.Wait(TimeSpan.FromSeconds(5)), Is.True);
                Task resync = m_control.ResyncAsync();
                await Task.Delay(50);
                m_control.Remove(cap);
                release.SetResult(true);
                await resync;
                Idle();
            }

            Assert.That(m_cluster[A].Has(cap), Is.False);
            Assert.That(m_cluster[A].Verbs("ADDCAP").Length, Is.EqualTo(1), "only the registration's ADDCAP: the re-sync saw the capability removed");
        }

        [Test]
        public async Task AResyncAfterARemovalDoesNothingForTheRemovedCapability()
        {
            UUID gone = UUID.Random(), kept = UUID.Random();
            Assert.That(m_control.Register(gone, new[] { UrlA, UrlB }), Is.True);
            Assert.That(m_control.Register(kept, new[] { UrlA, UrlB }), Is.True);
            m_control.Remove(gone);
            Idle();
            m_cluster[B].Restart();

            await m_control.ResyncAsync();

            Assert.That(m_cluster[B].Has(kept), Is.True);
            Assert.That(m_cluster[B].Has(gone), Is.False);
            Assert.That(m_cluster[A].Has(gone), Is.False);
        }

        [Test]
        public async Task AResyncWalksManyAvatarsWithBoundedConcurrency()
        {
            FakeCluster one = new FakeCluster(A);
            ApertureTiming timing = FastTiming();
            timing.ResyncConcurrency = 3;
            using (ApertureControl control = new ApertureControl(FakeCluster.Token, timing, one))
            {
                for (int i = 0; i < 40; i++)
                    Assert.That(control.Register(UUID.Random(), new[] { UrlA }), Is.True);
                one.Delay = TimeSpan.FromMilliseconds(4);

                await control.ResyncAsync();

                Assert.That(one.PeakInFlight, Is.LessThanOrEqualTo(3), "one instance, three avatars at a time");
                Assert.That(one.PeakInFlight, Is.GreaterThan(1), "and they do overlap");
            }
        }

        [Test]
        public async Task APassStartedWhileAnotherRunsReturnsAtOnce()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA }), Is.True);
            TaskCompletionSource<bool> release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            m_cluster[A].Before = verb => verb == "ADDCAP" ? release.Task : Task.CompletedTask;
            int addcapsBefore = m_cluster[A].Verbs("ADDCAP").Length;

            Task first = m_control.ResyncAsync();
            await Task.Delay(50);
            Task second = m_control.ResyncAsync();
            Assert.That(await Task.WhenAny(second, Task.Delay(1000)), Is.SameAs(second), "the second pass should not wait");

            release.SetResult(true);
            await first;
            Assert.That(m_cluster[A].Verbs("ADDCAP").Length - addcapsBefore, Is.EqualTo(1));
        }

        [Test]
        public void TheTimerResyncsOnItsOwn()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);
            m_cluster[B].Restart();

            m_control.StartResync(TimeSpan.FromMilliseconds(100));

            Assert.That(SpinWait.SpinUntil(() => m_cluster[B].Has(cap), TimeSpan.FromSeconds(5)), Is.True);
        }

        [Test]
        public async Task ZeroIntervalStartsNoTimer()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);
            m_cluster[B].Restart();

            m_control.StartResync(TimeSpan.Zero);
            await Task.Delay(400);

            Assert.That(m_cluster[B].Has(cap), Is.False);
        }

        #endregion

        #region What is logged

        [Test]
        public void AFailingInstanceIsLoggedOncePerIntervalWithoutTheToken()
        {
            UUID[] caps = Enumerable.Range(0, 20).Select(_ => UUID.Random()).ToArray();
            foreach (UUID cap in caps)
                Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                m_cluster[B].Up = false;
                foreach (UUID cap in caps)
                {
                    m_control.Pause(cap);
                    m_control.Resume(cap);
                }
                Idle();

                string[] lines = log.Messages.Where(m => m.Contains(B)).ToArray();
                Assert.That(lines.Length, Is.InRange(1, 2), "one line per interval for the instance, not one per avatar: " + string.Join("\n", lines));
                Assert.That(log.Messages.Any(m => m.Contains(FakeCluster.Token)), Is.False, "the URL carries the token and is never logged");
                Assert.That(lines[0], Does.Contain("PAUSE").Or.Contain("RESUME"));
            }
        }

        [Test]
        public async Task AnInstanceThatIsBackIsSaidToBe()
        {
            UUID cap = UUID.Random();
            Assert.That(m_control.Register(cap, new[] { UrlA, UrlB }), Is.True);
            m_cluster[B].Up = false;
            m_control.Pause(cap);
            Idle();

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Info))
            {
                m_cluster[B].Up = true;
                await Task.Delay(300);
                await m_control.ResyncAsync();

                Assert.That(log.Messages.Any(m => m.Contains(B) && m.Contains("answering again")), Is.True, string.Join("\n", log.Messages));
            }
        }

        #endregion
    }
}
