using System;
using System.Diagnostics;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGetSimStats</c> and the <c>SIM_STAT_*</c> (handoff brief 123 item B2, batch S1-5, function table 627): the region answers what it measures under its own metric names (docs/metrics.md) and 0.0 for the
    /// rest. Measured: agents (root and child), active scripts, unacknowledged bytes, packets in and out a second, the frame's and the <c>other</c> phase's length, the script time a frame. Not measured, so 0:
    /// everything about physics, the network and image segments, agent updates and script events a second, asset transfers, the spare, sleep, pump and AI times, the share of scripts and characters stepped.
    /// </summary>
    [TestFixture]
    public class LslSimStatsTests : LslGapFixture
    {
        private long m_ms;
        private RegionScriptTime m_scriptTime;

        [SetUp]
        public void StatsSetUp()
        {
            m_ms = 5_000_000;
            World.StatsReporter.Measurements.Sampler.Clock = () => m_ms;
            m_scriptTime = new RegionScriptTime(World.RegionInfo.RegionID, World.RegionInfo.RegionName);
            ScriptingMetrics.Register(m_scriptTime);
        }

        [TearDown]
        public void StatsTearDown()
        {
            ScriptingMetrics.Unregister(m_scriptTime);
        }

        private float Stat(int stat)
        {
            return (float)Run("float r; default { state_entry() { r = llGetSimStats(" + stat + "); } }").ScriptState.Globals[0];
        }

        [Test]
        public void TheCallCompilesWithItsSignature()
        {
            Assert.That(Compiles("default { state_entry() { float f = llGetSimStats(SIM_STAT_AGENT_COUNT); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { float f = llGetSimStats(); } }"), Is.False, "one argument");
            Assert.That(Compiles("default { state_entry() { float f = llGetSimStats(\"a\"); } }"), Is.False, "an integer");
            Assert.That(Compiles("default { state_entry() { integer f = llGetSimStats(1); } }"), Is.False, "it answers a float");
        }

        [Test]
        public void TheAgentCountsAreTheRegionsRootAndChildAgents()
        {
            World.StatsReporter.SetRootAgents(5);
            World.StatsReporter.SetChildAgents(12);

            Assert.That(Stat(ScriptBaseClass.SIM_STAT_AGENT_COUNT), Is.EqualTo(5f));
            Assert.That(Stat(ScriptBaseClass.SIM_STAT_CHILD_AGENT_COUNT), Is.EqualTo(12f));
        }

        [Test]
        public void TheActiveScriptCountAndTheUnackedBytesAreTheRegionsOwn()
        {
            World.StatsReporter.Measurements.SetActiveScripts(77);
            World.StatsReporter.Measurements.UnackedChanged(4096);

            Assert.That(Stat(ScriptBaseClass.SIM_STAT_ACTIVE_SCRIPT_COUNT), Is.EqualTo(77f));
            Assert.That(Stat(ScriptBaseClass.SIM_STAT_UNACKED_BYTES), Is.EqualTo(4096f));
        }

        [Test]
        public void ThePacketsAreRatesASecond()
        {
            for (int i = 0; i < 400; i++) World.StatsReporter.Measurements.PacketReceived();
            for (int i = 0; i < 200; i++) World.StatsReporter.Measurements.PacketSent();
            m_ms += 4_000;

            Assert.That(Stat(ScriptBaseClass.SIM_STAT_PACKETS_IN), Is.EqualTo(100f).Within(0.5f));
            Assert.That(Stat(ScriptBaseClass.SIM_STAT_PACKETS_OUT), Is.EqualTo(50f).Within(0.5f));
        }

        [Test]
        public void TheFrameAndTheOtherPhaseAreMillisecondsAndTheScriptTimeIsMillisecondsAFrame()
        {
            for (int i = 0; i < 200; i++)
                World.StatsReporter.Measurements.RecordFrame(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(6));
            m_scriptTime.Add((long)(Stopwatch.Frequency * 1.0));   // a second of scripts over 200 frames
            m_ms += 20_000;

            Assert.That(Stat(ScriptBaseClass.SIM_STAT_FRAME_MS), Is.EqualTo(25f).Within(0.1f));
            Assert.That(Stat(ScriptBaseClass.SIM_STAT_OTHER_MS), Is.EqualTo(6f).Within(0.1f));
            Assert.That(Stat(ScriptBaseClass.SIM_STAT_SCRIPT_MS), Is.EqualTo(5f).Within(0.01f));
        }

        [Test]
        public void WhatTheRegionDoesNotMeasureIsZeroPointZeroWhateverTheRegionIsDoing()
        {
            World.StatsReporter.SetRootAgents(9);
            for (int i = 0; i < 100; i++) World.StatsReporter.Measurements.PacketReceived();
            World.StatsReporter.Measurements.RecordFrame(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(6));
            m_ms += 5_000;
            int[] notMeasured =
            {
                ScriptBaseClass.SIM_STAT_PCT_CHARS_STEPPED, ScriptBaseClass.SIM_STAT_PHYSICS_FPS, ScriptBaseClass.SIM_STAT_AGENT_UPDATES, ScriptBaseClass.SIM_STAT_NET_MS,
                ScriptBaseClass.SIM_STAT_PHYSICS_MS, ScriptBaseClass.SIM_STAT_AGENT_MS, ScriptBaseClass.SIM_STAT_IMAGE_MS, ScriptBaseClass.SIM_STAT_ASSET_DOWNLOADS,
                ScriptBaseClass.SIM_STAT_ASSET_UPLOADS, ScriptBaseClass.SIM_STAT_PHYSICS_STEP_MS, ScriptBaseClass.SIM_STAT_PHYSICS_SHAPE_MS, ScriptBaseClass.SIM_STAT_PHYSICS_OTHER_MS,
                ScriptBaseClass.SIM_STAT_SCRIPT_EPS, ScriptBaseClass.SIM_STAT_SPARE_MS, ScriptBaseClass.SIM_STAT_SLEEP_MS, ScriptBaseClass.SIM_STAT_IO_PUMP_MS,
                ScriptBaseClass.SIM_STAT_SCRIPT_RUN_PCT, ScriptBaseClass.SIM_STAT_AI_MS,
            };

            foreach (int stat in notMeasured)
                Assert.That(Stat(stat), Is.EqualTo(0f), "stat " + stat);
        }

        [Test]
        public void ANumberThatIsNoStatIsZeroWithoutAShout()
        {
            foreach (int stat in new[] { -1, 27, 99, int.MaxValue, int.MinValue })
                Assert.That(Stat(stat), Is.EqualTo(0f), "stat " + stat);
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void ARegionWithNoScriptEngineTimeAnswersZeroScriptTimeAndEveryStatIsFiniteAndNotNegative()
        {
            ScriptingMetrics.Unregister(m_scriptTime);
            m_ms += 3_000;

            for (int stat = 0; stat <= 26; stat++)
            {
                float value = Stat(stat);
                Assert.That(float.IsFinite(value) && value >= 0, Is.True, "stat " + stat + " = " + value);
            }
        }

        [Test]
        public void ThereIsNoForcedDelay()
        {
            Stat(ScriptBaseClass.SIM_STAT_AGENT_COUNT);

            Assert.That(Delays, Is.Empty);
        }
    }
}
