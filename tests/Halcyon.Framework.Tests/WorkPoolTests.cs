using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using log4net.Core;
using NUnit.Framework;
using Halcyon.Framework.Tests.Health;

namespace Halcyon.Framework.Tests
{
    [TestFixture]
    public class WorkPoolTests
    {
        private const int Patience = 10000;

        private static void Await(Func<bool> condition)
        {
            DateTime stop = DateTime.UtcNow.AddMilliseconds(Patience);
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(stop), "timed out waiting for the condition");
                Thread.Sleep(5);
            }
        }

        [Test]
        public void RunsEveryQueuedItem()
        {
            WorkPool pool = new WorkPool("test", 4, 1000);
            int count = 0;
            for (int i = 0; i < 100; i++)
                pool.Queue(() => Interlocked.Increment(ref count));

            Assert.That(pool.WaitForIdle(Patience), Is.True);
            Assert.That(count, Is.EqualTo(100));
            pool.Shutdown();
        }

        [Test]
        public void OneThreadRunsItemsInTheOrderQueued()
        {
            WorkPool pool = new WorkPool("test", 1, 1000);
            List<int> order = new List<int>();
            for (int i = 0; i < 50; i++)
            {
                int n = i;
                pool.Queue(() => { lock (order) order.Add(n); });
            }

            Assert.That(pool.WaitForIdle(Patience), Is.True);
            Assert.That(order, Is.EqualTo(Enumerable.Range(0, 50).ToList()));
            pool.Shutdown();
        }

        [Test]
        public void NeverRunsMoreThanTheCapAtOnce()
        {
            const int cap = 3;
            WorkPool pool = new WorkPool("test", cap, 1000);
            int running = 0, highWater = 0;
            for (int i = 0; i < 30; i++)
            {
                pool.Queue(() =>
                {
                    int now = Interlocked.Increment(ref running);
                    int seen;
                    while (now > (seen = Volatile.Read(ref highWater)) && Interlocked.CompareExchange(ref highWater, now, seen) != seen) { }
                    Thread.Sleep(5);
                    Interlocked.Decrement(ref running);
                });
            }

            Assert.That(pool.WaitForIdle(Patience), Is.True);
            Assert.That(highWater, Is.LessThanOrEqualTo(cap));
            Assert.That(highWater, Is.GreaterThan(1), "the items should have overlapped");
            Assert.That(pool.ThreadCount, Is.LessThanOrEqualTo(cap));
            pool.Shutdown();
        }

        [Test]
        public void ReportsQueueLengthAndActiveThreads()
        {
            WorkPool pool = new WorkPool("test", 2, 1000);
            ManualResetEventSlim release = new ManualResetEventSlim(false);
            CountdownEvent started = new CountdownEvent(2);
            for (int i = 0; i < 5; i++)
            {
                pool.Queue(() => { started.Signal(); release.Wait(Patience); });
            }

            Assert.That(started.Wait(Patience), Is.True);
            Assert.That(pool.ActiveThreads, Is.EqualTo(2));
            Assert.That(pool.QueueLength, Is.EqualTo(3));
            Assert.That(pool.MaxThreads, Is.EqualTo(2));

            release.Set();
            Assert.That(pool.WaitForIdle(Patience), Is.True);
            Assert.That(pool.ActiveThreads, Is.EqualTo(0));
            Assert.That(pool.QueueLength, Is.EqualTo(0));
            pool.Shutdown();
        }

        [Test]
        public void AnExceptionIsLoggedAndTheThreadKeepsWorking()
        {
            using (LogCapture log = new LogCapture(Level.Error))
            {
                WorkPool pool = new WorkPool("explodes", 1, 1000);
                WorkItem bad = pool.Queue(() => { throw new InvalidOperationException("boom"); });
                int ran = 0;
                pool.Queue(() => ran++);

                Assert.That(pool.WaitForIdle(Patience), Is.True);
                Assert.That(ran, Is.EqualTo(1));
                Assert.That(bad.Exception, Is.TypeOf<InvalidOperationException>());
                Assert.That(log.Events.Any(e => e.RenderedMessage.Contains("explodes") && e.RenderedMessage.Contains("boom")), Is.True);
                pool.Shutdown();
            }
        }

        [Test]
        public void ACallbackReceivesTheExceptionAndTheCallerOwnsReportingIt()
        {
            using (LogCapture log = new LogCapture(Level.Error))
            {
                WorkPool pool = new WorkPool("test", 1, 1000);
                Exception seen = null;
                pool.Queue(() => { throw new InvalidOperationException("boom"); }, item => seen = item.Exception);

                Assert.That(pool.WaitForIdle(Patience), Is.True);
                Assert.That(seen, Is.TypeOf<InvalidOperationException>());
                Assert.That(log.Events.Any(e => e.RenderedMessage.Contains("boom")), Is.False);
                pool.Shutdown();
            }
        }

        [Test]
        public void ACallbackThatThrowsIsLogged()
        {
            using (LogCapture log = new LogCapture(Level.Error))
            {
                WorkPool pool = new WorkPool("test", 1, 1000);
                pool.Queue(() => { }, item => { throw new InvalidOperationException("callback boom"); });

                Assert.That(pool.WaitForIdle(Patience), Is.True);
                Assert.That(log.Events.Any(e => e.RenderedMessage.Contains("callback boom")), Is.True);
                pool.Shutdown();
            }
        }

        [Test]
        public void WaitReturnsBeforeTheCallbackRuns()
        {
            // LLClientView waits for the current job while holding a lock that the job's callback also takes.
            WorkPool pool = new WorkPool("test", 2, 1000);
            object gate = new object();
            bool callbackRan = false;
            WorkItem item;

            lock (gate)
            {
                item = pool.Queue(() => { }, finished => { lock (gate) callbackRan = true; });
                item.Wait();   // would deadlock if completion followed the callback
                Assert.That(callbackRan, Is.False);
            }

            Await(() => { lock (gate) return callbackRan; });
            pool.Shutdown();
        }

        [Test]
        public void CancelBeforeStartSkipsTheWorkButStillRunsTheCallback()
        {
            WorkPool pool = new WorkPool("test", 1, 1000);
            ManualResetEventSlim release = new ManualResetEventSlim(false);
            ManualResetEventSlim blocked = new ManualResetEventSlim(false);
            pool.Queue(() => { blocked.Set(); release.Wait(Patience); });
            Assert.That(blocked.Wait(Patience), Is.True);

            bool ran = false;
            WorkItem canceledItem = null;
            WorkItem item = pool.Queue(() => ran = true, finished => canceledItem = finished);
            Assert.That(item.Cancel(), Is.True);
            release.Set();

            Assert.That(pool.WaitForIdle(Patience), Is.True);
            Assert.That(ran, Is.False);
            Assert.That(canceledItem, Is.SameAs(item));
            Assert.That(item.IsCanceled, Is.True);
            Assert.That(item.IsCompleted, Is.True);
            pool.Shutdown();
        }

        [Test]
        public void CancelWhileRunningDoesNotInterruptTheWork()
        {
            WorkPool pool = new WorkPool("test", 1, 1000);
            ManualResetEventSlim started = new ManualResetEventSlim(false);
            ManualResetEventSlim release = new ManualResetEventSlim(false);
            bool finishedNormally = false;
            WorkItem item = pool.Queue(() => { started.Set(); release.Wait(Patience); finishedNormally = true; });
            Assert.That(started.Wait(Patience), Is.True);

            Assert.That(item.Cancel(), Is.True);
            Assert.That(item.IsCompleted, Is.False);
            release.Set();
            item.Wait();

            Assert.That(finishedNormally, Is.True);
            Assert.That(item.Cancel(), Is.False, "already finished");
            pool.Shutdown();
        }

        [Test]
        public void WaitForIdleWaitsForCallbacksToo()
        {
            WorkPool pool = new WorkPool("test", 1, 1000);
            bool callbackDone = false;
            pool.Queue(() => { }, item => { Thread.Sleep(50); callbackDone = true; });

            Assert.That(pool.WaitForIdle(Patience), Is.True);
            Assert.That(callbackDone, Is.True);
            pool.Shutdown();
        }

        [Test]
        public void WaitForIdleTimesOut()
        {
            WorkPool pool = new WorkPool("test", 1, 1000);
            ManualResetEventSlim release = new ManualResetEventSlim(false);
            pool.Queue(() => release.Wait(Patience));

            Assert.That(pool.WaitForIdle(50), Is.False);
            release.Set();
            Assert.That(pool.WaitForIdle(Patience), Is.True);
            pool.Shutdown();
        }

        [Test]
        public void WaitForIdleFromItsOwnThreadIsRefused()
        {
            WorkPool pool = new WorkPool("test", 1, 1000);
            WorkItem item = pool.Queue(() => pool.WaitForIdle());
            item.Wait();

            Assert.That(item.Exception, Is.TypeOf<NotSupportedException>());
            pool.Shutdown();
        }

        [Test]
        public void MinimumThreadsStartAtOnceAndThePoolShrinksToThemWhenIdle()
        {
            WorkPool pool = new WorkPool("test", 6, 100, 2);
            Assert.That(pool.ThreadCount, Is.EqualTo(2));

            CountdownEvent started = new CountdownEvent(6);
            ManualResetEventSlim release = new ManualResetEventSlim(false);
            for (int i = 0; i < 6; i++)
                pool.Queue(() => { started.Signal(); release.Wait(Patience); });
            Assert.That(started.Wait(Patience), Is.True);
            Assert.That(pool.ThreadCount, Is.EqualTo(6));

            release.Set();
            Await(() => pool.ThreadCount == 2);
            Thread.Sleep(300);
            Assert.That(pool.ThreadCount, Is.EqualTo(2), "the minimum is kept");
            pool.Shutdown();
        }

        [Test]
        public void ThreadsAreBackgroundThreadsNamedForThePool()
        {
            WorkPool pool = new WorkPool("Named Pool", 1, 1000);
            Thread seen = null;
            pool.Queue(() => seen = Thread.CurrentThread).Wait();

            Assert.That(seen.IsBackground, Is.True);
            Assert.That(seen.Name, Does.StartWith("Named Pool"));
            pool.Shutdown();
        }

        [Test]
        public void ShutdownDiscardsQueuedWorkLetsRunningWorkFinishAndRefusesNewWork()
        {
            WorkPool pool = new WorkPool("test", 1, 1000);
            ManualResetEventSlim started = new ManualResetEventSlim(false);
            ManualResetEventSlim release = new ManualResetEventSlim(false);
            bool runningFinished = false, queuedRan = false, queuedCallback = false;

            WorkItem running = pool.Queue(() => { started.Set(); release.Wait(Patience); runningFinished = true; });
            Assert.That(started.Wait(Patience), Is.True);
            pool.Queue(() => queuedRan = true, item => queuedCallback = true);

            pool.Shutdown();   // does not wait

            Assert.Throws<ObjectDisposedException>(() => pool.Queue(() => { }));
            release.Set();
            running.Wait();
            Await(() => pool.ThreadCount == 0);

            Assert.That(runningFinished, Is.True);
            Assert.That(queuedRan, Is.False);
            Assert.That(queuedCallback, Is.False);
        }

        [Test]
        public void RejectsNonsenseSizes()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new WorkPool("test", 0, 1000));
            Assert.Throws<ArgumentOutOfRangeException>(() => new WorkPool("test", 1, 1000, -1));
            Assert.Throws<ArgumentNullException>(() => new WorkPool("test", 1, 1000).Queue(null));
        }
    }
}
