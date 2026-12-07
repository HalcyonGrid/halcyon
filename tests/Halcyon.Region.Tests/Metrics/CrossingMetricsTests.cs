using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Simulator.Tests.Metrics;
using LibreMetaverse;
using log4net.Appender;
using log4net.Config;
using log4net.Core;
using log4net.Repository.Hierarchy;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Metrics
{
    /// <summary>
    /// The crossing instruments (handoff brief 63 stage 63a, docs/crossings.md, docs/metrics.md): a histogram of each phase of a crossing and of the whole of it, and a
    /// counter of crossings by kind and outcome. <see cref="CrossingTimer"/> is what the crossing code holds: it marks the end of each phase and then completes or fails.
    /// </summary>
    [TestFixture]
    public class CrossingMetricsTests
    {
        /// <summary>A clock the test moves by hand, in the timer's own ticks (one tick is a microsecond).</summary>
        private sealed class Clock
        {
            public long Ticks;
            public long Now() { return Ticks; }
            public void Advance(double milliseconds) { Ticks += (long)(milliseconds * 1000); }
        }

        private static MetricCollector<T> Collect<T>(string instrument) where T : struct
        {
            return new MetricCollector<T>(null, RegionMetrics.MeterName, instrument);
        }

        private static IEnumerable<CollectedMeasurement<T>> Of<T>(MetricCollector<T> collector, UUID region) where T : struct
        {
            return collector.GetMeasurementSnapshot().Where(m => (string)m.Tags["halcyon.region.id"] == region.ToString());
        }

        private static string Tag<T>(CollectedMeasurement<T> measurement, string key) where T : struct
        {
            return measurement.Tags.TryGetValue(key, out object value) ? (string)value : null;
        }

        private static CrossingTimer Timer(RegionMeasurements region, Clock clock, CrossingKind kind = CrossingKind.Avatar)
        {
            return new CrossingTimer(region, kind, UUID.Random(), clock.Now, 1_000_000);
        }

        [Test]
        public void EachPhaseIsTheTimeSinceTheEndOfTheLastOneAndIsRecordedInSecondsWithItsKindAndName()
        {
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Phases");
            using MetricCollector<double> phases = Collect<double>("halcyon.region.crossing.phase.duration");
            Clock clock = new Clock();
            CrossingTimer timer = Timer(region, clock, CrossingKind.AvatarSeated);

            clock.Advance(12);
            timer.EndPhase(CrossingPhase.Prepare);
            clock.Advance(30);
            timer.EndPhase(CrossingPhase.ChildUpdate);
            clock.Advance(250);
            timer.EndPhase(CrossingPhase.Handoff);

            List<CollectedMeasurement<double>> recorded = Of(phases, id).ToList();
            Assert.That(recorded.Select(m => Tag(m, "halcyon.crossing.phase")), Is.EqualTo(new[] { "prepare", "child_update", "handoff" }));
            Assert.That(recorded.Select(m => m.Value), Is.EqualTo(new[] { 0.012, 0.030, 0.250 }).Within(1e-9));
            Assert.That(recorded.Select(m => Tag(m, "halcyon.crossing.kind")).Distinct(), Is.EqualTo(new[] { "avatar_seated" }));
            Assert.That(Tag(recorded[0], "halcyon.region.name"), Is.EqualTo("Phases"));
        }

        [Test]
        public void AnAvatarsPrepareIsRecordedInTwoHalvesAndAsTheirSum()
        {
            // Handoff brief 63c-0: the leaving region's `prepare` of an avatar is split into `suspend` (to the physics suspend) and `flush` (the awaited flush of the circuit);
            // ending the flush also records `prepare`, from the start, so that the metric every dashboard reads keeps its meaning.
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Split");
            using MetricCollector<double> phases = Collect<double>("halcyon.region.crossing.phase.duration");
            Clock clock = new Clock();
            CrossingTimer timer = Timer(region, clock);

            clock.Advance(4);
            timer.EndPhase(CrossingPhase.Suspend);
            clock.Advance(13);
            timer.EndPhase(CrossingPhase.Flush);
            clock.Advance(30);
            timer.EndPhase(CrossingPhase.ChildUpdate);

            List<CollectedMeasurement<double>> recorded = Of(phases, id).ToList();
            Assert.That(recorded.Select(m => Tag(m, "halcyon.crossing.phase")), Is.EqualTo(new[] { "suspend", "flush", "prepare", "child_update" }));
            Assert.That(recorded.Select(m => m.Value), Is.EqualTo(new[] { 0.004, 0.013, 0.017, 0.030 }).Within(1e-9));
        }

        [Test]
        public void ACompletedCrossingIsCountedAndItsTotalIsTheTimeFromTheStart()
        {
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Completed");
            using MetricCollector<long> crossings = Collect<long>("halcyon.region.crossings");
            using MetricCollector<double> duration = Collect<double>("halcyon.region.crossing.duration");
            Clock clock = new Clock();
            CrossingTimer timer = Timer(region, clock);

            clock.Advance(40);
            timer.EndPhase(CrossingPhase.Prepare);
            clock.Advance(160);
            timer.Complete();

            CollectedMeasurement<long> counted = Of(crossings, id).Single();
            Assert.That(counted.Value, Is.EqualTo(1));
            Assert.That(Tag(counted, "halcyon.crossing.kind"), Is.EqualTo("avatar"));
            Assert.That(Tag(counted, "halcyon.outcome"), Is.EqualTo("completed"));
            Assert.That(Tag(counted, "halcyon.crossing.reason"), Is.EqualTo("none"));

            CollectedMeasurement<double> total = Of(duration, id).Single();
            Assert.That(total.Value, Is.EqualTo(0.200).Within(1e-9));
            Assert.That(Tag(total, "halcyon.outcome"), Is.EqualTo("completed"));
        }

        [Test]
        public void AFailureIsCountedWithItsReasonClassAndIsRolledBackOnlyWhenTheSourceHadToUndoSomething()
        {
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Failed");
            using MetricCollector<long> crossings = Collect<long>("halcyon.region.crossings");
            Clock clock = new Clock();

            CrossingTimer refused = Timer(region, clock, CrossingKind.Object);
            refused.Fail(CrossingReason.Precheck, false);
            CrossingTimer undone = Timer(region, clock);
            undone.Fail(CrossingReason.Timeout, true);

            List<CollectedMeasurement<long>> recorded = Of(crossings, id).ToList();
            Assert.That(recorded, Has.Count.EqualTo(2));
            Assert.That(recorded.Select(m => (Tag(m, "halcyon.crossing.kind"), Tag(m, "halcyon.outcome"), Tag(m, "halcyon.crossing.reason"))),
                Is.EqualTo(new[] { ("object", "failed", "precheck"), ("avatar", "rolled_back", "timeout") }));
        }

        [Test]
        public void AnObjectReturnedHomeAfterTooManyFailuresIsCountedAsThat()
        {
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Home");
            using MetricCollector<long> crossings = Collect<long>("halcyon.region.crossings");

            region.RecordCrossing(CrossingKind.Object, CrossingOutcome.ReturnedHome, CrossingReason.ObjectFailed, TimeSpan.FromSeconds(0.5));

            CollectedMeasurement<long> counted = Of(crossings, id).Single();
            Assert.That(Tag(counted, "halcyon.outcome"), Is.EqualTo("returned_home"));
            Assert.That(Tag(counted, "halcyon.crossing.reason"), Is.EqualTo("object_failed"));
        }

        [Test]
        public void ACrossingThatHasEndedIsNotRecordedAgain()
        {
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Once");
            using MetricCollector<long> crossings = Collect<long>("halcyon.region.crossings");
            Clock clock = new Clock();
            CrossingTimer timer = Timer(region, clock);

            timer.Complete();
            timer.Complete();
            timer.Fail(CrossingReason.Error, true);

            Assert.That(Of(crossings, id).Count(), Is.EqualTo(1));
        }

        [Test]
        public void ATimerWithNoRegionRecordsNothingAndFailsNothing()
        {
            CrossingTimer timer = Timer(null, new Clock());

            Assert.DoesNotThrow(() =>
            {
                timer.EndPhase(CrossingPhase.Prepare);
                timer.Complete();
            });
        }

        [Test]
        public void EveryAttributeKeyTheCrossingInstrumentsRecordIsListedInTheCatalogAndEveryValueOfAnEnumHasAName()
        {
            List<CatalogRow> catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument());
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Keys");
            using MetricCollector<long> crossings = Collect<long>("halcyon.region.crossings");
            using MetricCollector<double> duration = Collect<double>("halcyon.region.crossing.duration");
            using MetricCollector<double> phases = Collect<double>("halcyon.region.crossing.phase.duration");

            foreach (CrossingKind kind in Enum.GetValues<CrossingKind>())
            {
                foreach (CrossingPhase phase in Enum.GetValues<CrossingPhase>())
                    region.RecordCrossingPhase(kind, phase, TimeSpan.FromMilliseconds(1));
                foreach (CrossingOutcome outcome in Enum.GetValues<CrossingOutcome>())
                    foreach (CrossingReason reason in Enum.GetValues<CrossingReason>())
                        region.RecordCrossing(kind, outcome, reason, TimeSpan.FromMilliseconds(1));
            }

            foreach ((string name, IEnumerable<string> keys) in new[]
            {
                ("halcyon.region.crossings", Of(crossings, id).SelectMany(m => m.Tags.Keys)),
                ("halcyon.region.crossing.duration", Of(duration, id).SelectMany(m => m.Tags.Keys)),
                ("halcyon.region.crossing.phase.duration", Of(phases, id).SelectMany(m => m.Tags.Keys)),
            })
            {
                Assert.That(keys, Is.Not.Empty, name);
                Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, name, keys), Is.Empty, name);
            }

            // Every value of every attribute is one of the fixed words the catalog lists: never an ID or free text.
            Dictionary<string, string[]> words = new Dictionary<string, string[]>
            {
                ["halcyon.crossing.kind"] = new[] { "avatar", "avatar_seated", "object" },
                ["halcyon.crossing.phase"] = new[] { "prepare", "child_presence", "child_update", "handoff", "finish", "receive", "viewer_arrival", "upgrade", "attachments", "complete_movement", "suspend", "flush", "provisional" },
                ["halcyon.outcome"] = new[] { "completed", "failed", "rolled_back", "returned_home" },
                ["halcyon.crossing.reason"] = new[] { "none", "precheck", "presence", "denied", "unavailable", "update_failed", "queue", "timeout", "object_failed", "unreachable", "error" },
            };
            foreach (CollectedMeasurement<double> m in Of(phases, id).Concat(Of(duration, id)))
            {
                foreach ((string key, string[] allowed) in words)
                {
                    string value = Tag(m, key);
                    if (value != null)
                        Assert.That(allowed, Does.Contain(value), key);
                }
            }
            Assert.That(Of(phases, id).Select(m => Tag(m, "halcyon.crossing.phase")).Distinct(), Is.EquivalentTo(words["halcyon.crossing.phase"]));
            Assert.That(Of(crossings, id).Select(m => Tag(m, "halcyon.crossing.reason")).Distinct(), Is.EquivalentTo(words["halcyon.crossing.reason"]));
        }

        [Test]
        public void ADebugLineIsWrittenForEachPhaseAndTheEndWithTheAgentIdAndNoName()
        {
            MemoryAppender appender = new MemoryAppender();
            BasicConfigurator.Configure(log4net.LogManager.GetRepository(typeof(CrossingMetricsTests).Assembly), appender);
            log4net.Repository.Hierarchy.Logger root = ((Hierarchy)log4net.LogManager.GetRepository(typeof(CrossingMetricsTests).Assembly)).Root;
            Level before = root.Level;
            root.Level = Level.Debug;
            try
            {
                UUID agent = UUID.Random();
                Clock clock = new Clock();
                CrossingTimer timer = new CrossingTimer(new RegionMeasurements(UUID.Random(), "A Region Name"), CrossingKind.Avatar, agent, clock.Now, 1_000_000);

                clock.Advance(15);
                timer.EndPhase(CrossingPhase.ChildUpdate);
                clock.Advance(100);
                timer.Complete();

                string[] lines = appender.GetEvents().Select(e => e.RenderedMessage).Where(m => m.Contains("[CROSSING]")).ToArray();
                Assert.That(lines, Has.Length.EqualTo(2));
                Assert.That(lines[0], Does.Contain(agent.ToString()).And.Contain("child_update").And.Contain("15"));
                Assert.That(lines[1], Does.Contain(agent.ToString()).And.Contain("completed").And.Contain("115"));
                Assert.That(string.Join("\n", lines), Does.Not.Contain("A Region Name"));
            }
            finally
            {
                root.Level = before;
                root.RemoveAppender(appender);
            }
        }
    }
}
