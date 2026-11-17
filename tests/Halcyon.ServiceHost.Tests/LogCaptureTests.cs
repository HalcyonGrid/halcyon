using System;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ServiceHost.Tests.Contract;
using log4net;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// <c>LogCapture</c> used to attach one appender to the global log4net root, so everything any test in the process logged, in parallel or
    /// from a service a previous test left running, ended up in every capture alive at the time (and a "exactly one Error line" assertion failed
    /// for a line that was not the test's). A capture now sees only what is logged in its own flow of execution.
    /// </summary>
    [TestFixture]
    public class LogCaptureTests
    {
        private static readonly ILog m_log = LogManager.GetLogger(typeof(LogCaptureTests));

        [Test]
        public async Task TwoCapturesRunningAtTheSameTimeEachSeeOnlyWhatTheirOwnTestLogged()
        {
            using (Barrier bothAreCapturing = new Barrier(2))
            {
                Task<string> first = Task.Run(() => LogInACapture("first", bothAreCapturing));
                Task<string> second = Task.Run(() => LogInACapture("second", bothAreCapturing));

                string[] seen = await Task.WhenAll(first, second);

                Assert.That(seen[0], Does.Contain("first line").And.Not.Contain("second line"));
                Assert.That(seen[1], Does.Contain("second line").And.Not.Contain("first line"));
            }
        }

        private static string LogInACapture(string name, Barrier bothAreCapturing)
        {
            using (LogCapture log = new LogCapture())
            {
                bothAreCapturing.SignalAndWait(TimeSpan.FromSeconds(30));
                for (int i = 0; i < 50; i++)
                    m_log.Error(name + " line " + i);
                bothAreCapturing.SignalAndWait(TimeSpan.FromSeconds(30));
                return log.Text();
            }
        }

        [Test]
        public async Task ACaptureSeesWhatIsLoggedOnAThreadPoolContinuationOfItsOwnTest()
        {
            using (LogCapture log = new LogCapture())
            {
                await Task.Delay(10);
                await Task.Run(() => m_log.Warn("from the pool"));
                Thread thread = new Thread(() => m_log.Warn("from a new thread"));
                thread.Start();
                thread.Join();

                Assert.That(log.Lines(Level.Warn), Is.EquivalentTo(new[] { "from the pool", "from a new thread" }));
            }
        }

        [Test]
        public void TheRepositoryIsLeftAsItWasFoundOnceTheLastCaptureIsDisposed()
        {
            log4net.Repository.Hierarchy.Hierarchy hierarchy = (log4net.Repository.Hierarchy.Hierarchy)LogManager.GetRepository(typeof(TokenGuard).Assembly);
            Level level = hierarchy.Root.Level;
            bool configured = hierarchy.Configured;
            int appenders = hierarchy.Root.Appenders.Count;

            using (new LogCapture())
            using (new LogCapture())
            {
                Assert.That(hierarchy.Root.Level, Is.EqualTo(Level.All), "while it is capturing, everything is logged");
            }

            Assert.That(hierarchy.Root.Level, Is.EqualTo(level));
            Assert.That(hierarchy.Configured, Is.EqualTo(configured));
            Assert.That(hierarchy.Root.Appenders.Count, Is.EqualTo(appenders), "the shared appender is detached with the last capture");
        }

        [Test]
        public void ALineFromAThreadThatInheritedNoCaptureGoesToTheOnlyCaptureAliveAndToNoneWhenThereAreSeveral()
        {
            using (LogCapture only = new LogCapture())
            {
                // Queued without the execution context, as Kestrel's request threads are.
                ThreadPool.UnsafeQueueUserWorkItem(_ => m_log.Error("a request thread, one capture"), null);
                WaitFor(() => only.Text().Contains("one capture"));
                Assert.That(only.Text(), Does.Contain("a request thread, one capture"), "the only capture is the owner of an unmarked line");

                using (LogCapture other = new LogCapture())
                {
                    ThreadPool.UnsafeQueueUserWorkItem(_ => m_log.Error("a request thread, two captures"), null);
                    Thread.Sleep(500);
                    Assert.That(only.Text(), Does.Not.Contain("two captures"));
                    Assert.That(other.Text(), Does.Not.Contain("two captures"), "with two alive nothing says whose it is, so it is nobody's");
                }
            }
        }

        private static void WaitFor(Func<bool> condition)
        {
            for (int i = 0; i < 100 && !condition(); i++)
                Thread.Sleep(50);
        }

        [Test]
        public void CapturesNestAndEachDisposeLeavesTheOthersWorking()
        {
            using (LogCapture outer = new LogCapture())
            {
                m_log.Info("one");
                using (LogCapture inner = new LogCapture())
                {
                    m_log.Info("two");
                    Assert.That(inner.Text(), Does.Contain("two").And.Not.Contain("one"));
                }

                m_log.Info("three");
                Assert.That(outer.Text(), Does.Contain("three").And.Not.Contain("two"));
            }
        }
    }
}
