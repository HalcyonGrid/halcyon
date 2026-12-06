using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    [TestFixture]
    public class TimerResolutionTests
    {
        [Test]
        public void OnWindowsTheProcessSleepsToTheMillisecondAndElsewhereNothingIsAsked()
        {
            bool granted = TimerResolution.UseOneMillisecondTimer();
            if (!OperatingSystem.IsWindows())
            {
                Assert.That(granted, Is.False, "only Windows has a tick to ask past");
                return;
            }

            Assert.That(granted, Is.True, "timeBeginPeriod(1) granted");
            Assert.That(TimerResolution.UseOneMillisecondTimer(), Is.True, "a second call keeps the first's answer");

            // On the default 15.6 ms tick a 1 ms sleep takes about 15.6 ms; on a 1 ms timer, one or two. The median of twenty keeps a busy machine's stray slow sleep out of it.
            double[] sleeps = Enumerable.Range(0, 20).Select(_ =>
            {
                Stopwatch clock = Stopwatch.StartNew();
                Thread.Sleep(1);
                return clock.Elapsed.TotalMilliseconds;
            }).OrderBy(ms => ms).ToArray();
            Assert.That(sleeps[sleeps.Length / 2], Is.LessThan(8.0), "a 1 ms sleep, median of 20, in ms");
        }
    }
}
