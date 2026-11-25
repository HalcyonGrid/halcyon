using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using NUnit.Framework;
using Halcyon.Framework.Metrics;

namespace Halcyon.Simulator.Tests.Metrics
{
    /// <summary>
    /// The guard on the metrics catalog (ADR 0038 point 4; brief 45 stage A item 3). docs/metrics.md is a contract with operators, whose
    /// dashboards and alerts are written against the names, kinds, units and attributes in it. This fails when an instrument in a
    /// metrics class is not in the catalog, when the catalog names one that does not exist, when a name, kind or unit differs, and when
    /// <c>MetricsExport</c> listens to a meter no class owns or a class's meter is not listened to.
    /// <para>
    /// A new metrics class is added to <see cref="MetricsClasses"/> in the same commit as its catalog rows. The list is explicit
    /// (AGENTS.md rule 1: nothing is found by scanning). The attribute keys of an instrument are checked by the test that records a
    /// sample through it, with <see cref="MetricsCatalog.UnlistedAttributeKeys"/>.
    /// </para>
    /// </summary>
    [TestFixture]
    public class MetricsGuardTests
    {
        /// <summary>Every class that holds a meter's instruments, except Aperture's (<see cref="MetersGuardedElsewhere"/>).</summary>
        public static readonly Type[] MetricsClasses = new Type[]
        {
            typeof(Halcyon.Region.Framework.Scenes.RegionMetrics),
            typeof(Halcyon.Framework.Servers.HttpServer.HttpMetrics),
            typeof(Halcyon.Framework.Communications.Services.LoginMetrics),
            typeof(Halcyon.Scripting.ScriptingMetrics),
            typeof(Halcyon.Physics.PhysicsMetrics),
            typeof(Chattel.ChattelMetrics),
        };

        /// <summary>
        /// Meters of processes whose metrics class this assembly cannot see: Aperture's (it does not reference Halcyon.Framework, so its
        /// own guard, <c>ApertureMetricsTests</c> in <c>Halcyon.Aperture.Tests</c>, checks its class against the catalog).
        /// </summary>
        public static readonly string[] MetersGuardedElsewhere = { "Halcyon.Aperture" };

        private static List<InstrumentInfo> AllInstruments()
        {
            return MetricsClasses.SelectMany(MetricsCatalog.InstrumentsOf).ToList();
        }

        [Test]
        public void TheCatalogInTheDocumentParses()
        {
            List<CatalogRow> catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument());

            Assert.That(catalog.Select(r => r.Instrument), Is.Unique);
            foreach (CatalogRow row in catalog)
            {
                Assert.That(row.Meter, Is.Not.Empty, row.ToString());
                Assert.That(MetricsCatalog.Kinds, Does.Contain(row.Kind), row.ToString());
            }
        }

        [Test]
        public void EveryInstrumentOfTheMetricsClassesIsInTheCatalogWithTheSameMeterKindAndUnitAndNothingElseIs()
        {
            // The rows of a meter guarded elsewhere are not this assembly's to compare.
            List<CatalogRow> rows = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument()).Where(r => !MetersGuardedElsewhere.Contains(r.Meter)).ToList();
            List<string> differences = MetricsCatalog.Differences(AllInstruments(), rows);

            Assert.That(differences, Is.Empty, String.Join("\n", differences));
        }

        [Test]
        public void EveryMetricsClassNamesItsMeterAndItsInstrumentsAreInThatMeter()
        {
            foreach (Type metricsClass in MetricsClasses)
            {
                string meterName = MetricsCatalog.MeterNameOf(metricsClass);
                foreach (InstrumentInfo instrument in MetricsCatalog.InstrumentsOf(metricsClass))
                    Assert.That(instrument.Meter, Is.EqualTo(meterName), instrument.Instrument + " is not in " + metricsClass.Name + "'s meter");
            }
        }

        [Test]
        public void TheExportListensToEveryMeterOfTheMetricsClassesAndToNoOtherOfHalcyons()
        {
            string[] named = MetricsClasses.Select(MetricsCatalog.MeterNameOf).Concat(MetersGuardedElsewhere).ToArray();

            Assert.That(named, Is.Unique, "one class per meter");
            Assert.That(MetricsExport.HalcyonMeterNames, Is.EquivalentTo(named),
                "MetricsExport.HalcyonMeterNames and the metrics classes in MetricsGuardTests.MetricsClasses are the same list");
        }

        [Test]
        public void EveryMeterOfTheCatalogIsListenedTo()
        {
            foreach (CatalogRow row in MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument()))
                Assert.That(MetricsExport.HalcyonMeterNames, Does.Contain(row.Meter), row + " is in a meter the export does not listen to");
        }

        [Test]
        public void TheBuiltInMetersOfTheDocumentAreTheOnesTheExportListensTo()
        {
            Assert.That(MetricsCatalog.ParseBuiltInMeters(MetricsCatalog.ReadDocument()), Is.EquivalentTo(MetricsExport.BuiltInMeterNames));
        }

        // The guard's own machinery, on a class of its own.

        private static class FakeMetrics
        {
            public const string MeterName = "Halcyon.Fake";

            private static readonly Meter Meter = new Meter(MeterName);

            public static readonly Counter<long> Things = Meter.CreateCounter<long>("halcyon.fake.things", "{thing}");
            public static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("halcyon.fake.duration", "s");
            public static readonly ObservableGauge<int> Level = Meter.CreateObservableGauge("halcyon.fake.level", () => 1, "1");
            public static readonly ObservableCounter<long> Total = Meter.CreateObservableCounter("halcyon.fake.total", () => 1L, "{packet}");
        }

        private const string FakeCatalog = @"
<!-- metrics-catalog -->
| Meter | Instrument | Kind | Unit | Attributes | Emitted by | Meaning |
| --- | --- | --- | --- | --- | --- | --- |
| `Halcyon.Fake` | `halcyon.fake.things` | counter | `{thing}` | `halcyon.outcome`: `success`, `failure` | region | Things. |
| `Halcyon.Fake` | `halcyon.fake.duration` | histogram | `s` | - | region | How long. |
| `Halcyon.Fake` | `halcyon.fake.level` | observable gauge | `1` | `halcyon.a`: `x`; `halcyon.b`: `y` | region | A level. |
| `Halcyon.Fake` | `halcyon.fake.total` | observable counter | `{packet}` | `network.io.direction`: `receive` \| `transmit` | region | A total. |
<!-- /metrics-catalog -->
<!-- builtin-meters -->
| Meter | Meaning |
| --- | --- |
| `System.Runtime` | The runtime. |
<!-- /builtin-meters -->
";

        private static List<string> FakeDifferences(string catalogText)
        {
            return MetricsCatalog.Differences(MetricsCatalog.InstrumentsOf(typeof(FakeMetrics)), MetricsCatalog.ParseCatalog(catalogText));
        }

        [Test]
        public void ACatalogThatMatchesTheClassHasNoDifferences()
        {
            Assert.That(FakeDifferences(FakeCatalog), Is.Empty);
        }

        [Test]
        public void TheCatalogIsParsedIntoRowsKindsUnitsAndAttributeKeys()
        {
            List<CatalogRow> catalog = MetricsCatalog.ParseCatalog(FakeCatalog);

            Assert.That(catalog, Has.Count.EqualTo(4));
            Assert.That(catalog[0].Meter, Is.EqualTo("Halcyon.Fake"));
            Assert.That(catalog[0].Kind, Is.EqualTo("counter"));
            Assert.That(catalog[0].Unit, Is.EqualTo("{thing}"));
            Assert.That(catalog[0].AttributeKeys, Is.EquivalentTo(new[] { "halcyon.outcome" }));
            Assert.That(catalog[1].AttributeKeys, Is.Empty);
            Assert.That(catalog[2].AttributeKeys, Is.EquivalentTo(new[] { "halcyon.a", "halcyon.b" }));
            Assert.That(catalog[3].AttributeKeys, Is.EquivalentTo(new[] { "network.io.direction" }));
            Assert.That(MetricsCatalog.ParseBuiltInMeters(FakeCatalog), Is.EqualTo(new[] { "System.Runtime" }));
        }

        [Test]
        public void ARenamedInstrumentIsDetectedBothWays()
        {
            List<string> differences = FakeDifferences(FakeCatalog.Replace("halcyon.fake.things", "halcyon.fake.stuff"));

            Assert.That(differences, Has.Some.Contain("halcyon.fake.things").And.Some.Contain("does not list"));
            Assert.That(differences, Has.Some.Contain("halcyon.fake.stuff").And.Some.Contain("no metrics class"));
        }

        [Test]
        public void AChangedKindIsDetected()
        {
            Assert.That(FakeDifferences(FakeCatalog.Replace("| counter |", "| updowncounter |")), Has.Some.Contain("halcyon.fake.things").And.Some.Contain("counter"));
            Assert.That(FakeDifferences(FakeCatalog.Replace("| observable gauge |", "| gauge |")), Has.Some.Contain("halcyon.fake.level"));
        }

        [Test]
        public void AChangedUnitIsDetected()
        {
            Assert.That(FakeDifferences(FakeCatalog.Replace("| `s` |", "| `ms` |")), Has.Some.Contain("halcyon.fake.duration").And.Some.Contain("unit"));
        }

        [Test]
        public void AnInstrumentTheCatalogLacksIsDetected()
        {
            string withoutTheGauge = String.Join("\n", FakeCatalog.Split('\n').Where(line => !line.Contains("halcyon.fake.level")));

            Assert.That(FakeDifferences(withoutTheGauge), Has.Some.Contain("halcyon.fake.level").And.Some.Contain("does not list"));
        }

        [Test]
        public void ACatalogRowWithNoInstrumentIsDetected()
        {
            string withAnExtraRow = FakeCatalog.Replace("<!-- /metrics-catalog -->", "| `Halcyon.Fake` | `halcyon.fake.ghost` | counter | `1` | - | region | Nothing. |\n<!-- /metrics-catalog -->");

            Assert.That(FakeDifferences(withAnExtraRow), Has.Some.Contain("halcyon.fake.ghost").And.Some.Contain("no metrics class"));
        }

        [Test]
        public void AMeterThatDiffersIsDetected()
        {
            Assert.That(FakeDifferences(FakeCatalog.Replace("| `Halcyon.Fake` | `halcyon.fake.things`", "| `Halcyon.Other` | `halcyon.fake.things`")),
                Has.Some.Contain("halcyon.fake.things").And.Some.Contain("meter"));
        }

        [Test]
        public void AnAttributeKeyTheCatalogDoesNotListIsDetected()
        {
            List<CatalogRow> catalog = MetricsCatalog.ParseCatalog(FakeCatalog);

            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.fake.things", new[] { "halcyon.outcome", "halcyon.outcome" }), Is.Empty);
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.fake.things", new[] { "halcyon.outcome", "agent.id" }), Is.EqualTo(new[] { "agent.id" }));
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.fake.duration", new[] { "anything" }), Is.EqualTo(new[] { "anything" }));
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.fake.unknown", new[] { "x" }), Has.Count.EqualTo(1));
        }

        [Test]
        public void TheKindOfEveryInstrumentTypeIsNamed()
        {
            using (Meter meter = new Meter("Halcyon.Fake.Kinds"))
            {
                Assert.That(MetricsCatalog.KindOf(meter.CreateCounter<long>("a")), Is.EqualTo("counter"));
                Assert.That(MetricsCatalog.KindOf(meter.CreateHistogram<double>("b")), Is.EqualTo("histogram"));
                Assert.That(MetricsCatalog.KindOf(meter.CreateUpDownCounter<long>("c")), Is.EqualTo("updowncounter"));
                Assert.That(MetricsCatalog.KindOf(meter.CreateGauge<double>("d")), Is.EqualTo("gauge"));
                Assert.That(MetricsCatalog.KindOf(meter.CreateObservableCounter("e", () => 1L)), Is.EqualTo("observable counter"));
                Assert.That(MetricsCatalog.KindOf(meter.CreateObservableGauge("f", () => 1)), Is.EqualTo("observable gauge"));
                Assert.That(MetricsCatalog.KindOf(meter.CreateObservableUpDownCounter("g", () => 1L)), Is.EqualTo("observable updowncounter"));
            }
        }
    }
}
