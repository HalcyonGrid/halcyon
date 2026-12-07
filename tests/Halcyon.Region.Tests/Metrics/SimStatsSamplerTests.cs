using System;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Metrics
{
    /// <summary>
    /// The rates behind <c>llGetSimStats</c> (handoff brief 123 item B2): the region's metrics are totals, and a rate is the change over a window of at least two seconds, the first window being "since the region
    /// started"; the frame lengths are smoothed over about a second of frames. Nothing here reads a database or walks the scene.
    /// </summary>
    [TestFixture]
    public class SimStatsSamplerTests
    {
        private long m_ms;
        private RegionMeasurements m_region;

        [SetUp]
        public void SetUp()
        {
            m_ms = 1_000_000;
            m_region = new RegionMeasurements(UUID.Random(), "Sampled");
            m_region.Sampler.Clock = () => m_ms;
        }

        private void Packets(int received, int sent)
        {
            for (int i = 0; i < received; i++)
                m_region.PacketReceived();
            for (int i = 0; i < sent; i++)
                m_region.PacketSent();
        }

        [Test]
        public void TheFirstWindowIsTheTimeSinceTheRegionStartedSoAFreshRegionAnswersItsAverage()
        {
            Packets(500, 250);
            m_ms += 10_000;

            SimStatsSample sample = m_region.Sampler.Sample(0);

            Assert.That(sample.PacketsInPerSecond, Is.EqualTo(50).Within(0.001));
            Assert.That(sample.PacketsOutPerSecond, Is.EqualTo(25).Within(0.001));
        }

        [Test]
        public void ARateIsTheChangeSinceTheOlderOfTwoReadingsAndTheWindowRolls()
        {
            Packets(100, 0);
            m_ms += 1_000;
            m_region.Sampler.Sample(0);                       // 100 in the first second
            m_ms += 2_000;
            m_region.Sampler.Sample(0);                       // the window rolled: the reading 3 s ago is now the older
            Packets(600, 0);
            m_ms += 2_000;

            SimStatsSample sample = m_region.Sampler.Sample(0);

            Assert.That(sample.PacketsInPerSecond, Is.EqualTo(600 / 2.0).Within(60), "about the last two to four seconds, not the whole life of the region");
            Assert.That(sample.PacketsInPerSecond, Is.GreaterThan(100));
        }

        [Test]
        public void AskingAtTheSameInstantAnswersZeroNotADivisionByZero()
        {
            Packets(10, 10);

            SimStatsSample sample = m_region.Sampler.Sample(0);

            Assert.That(sample.PacketsInPerSecond, Is.EqualTo(0));
            Assert.That(sample.PacketsOutPerSecond, Is.EqualTo(0));
            Assert.That(sample.ScriptMsPerFrame, Is.EqualTo(0));
        }

        [Test]
        public void TheScriptTimeAFrameIsTheScriptSecondsOverTheFramesOfTheWindow()
        {
            for (int i = 0; i < 100; i++)
                m_region.RecordFrame(TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(10));
            m_ms += 10_000;

            SimStatsSample sample = m_region.Sampler.Sample(scriptSeconds: 0.5);   // half a second of scripts over 100 frames

            Assert.That(sample.ScriptMsPerFrame, Is.EqualTo(5).Within(0.001));
        }

        [Test]
        public void TheFramesLengthIsSmoothedAndTheFirstFrameIsTakenAsItIs()
        {
            m_region.RecordFrame(TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(8));
            Assert.That(m_region.Sampler.Sample(0).FrameMs, Is.EqualTo(40).Within(0.001));
            Assert.That(m_region.Sampler.Sample(0).OtherMs, Is.EqualTo(8).Within(0.001));

            for (int i = 0; i < 200; i++)
                m_region.RecordFrame(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(4));

            Assert.That(m_region.Sampler.Sample(0).FrameMs, Is.EqualTo(20).Within(0.01), "settled on the steady length");
            Assert.That(m_region.Sampler.Sample(0).OtherMs, Is.EqualTo(4).Within(0.01));
        }

        [Test]
        public void TheCountsAreTheRegionsOwnGauges()
        {
            m_region.SetRootAgents(7);
            m_region.SetChildAgents(3);
            m_region.SetActiveScripts(41);
            m_region.UnackedChanged(1500);

            SimStatsSample sample = m_region.Sampler.Sample(0);

            Assert.That(sample.RootAgents, Is.EqualTo(7));
            Assert.That(sample.ChildAgents, Is.EqualTo(3));
            Assert.That(sample.ActiveScripts, Is.EqualTo(41));
            Assert.That(sample.UnackedBytes, Is.EqualTo(1500));
        }

        [Test]
        public void AClockThatWentBackStartsAgainAndNothingIsNegative()
        {
            Packets(100, 100);
            m_ms += 5_000;
            m_region.Sampler.Sample(0);
            m_ms -= 60_000;

            SimStatsSample sample = m_region.Sampler.Sample(0);

            Assert.That(sample.PacketsInPerSecond, Is.GreaterThanOrEqualTo(0));
            Assert.That(sample.PacketsOutPerSecond, Is.GreaterThanOrEqualTo(0));
        }
    }
}
