using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using OpenSim.Region.ClientStack.LindenUDP;
using InWorldz.Testing;
using LibreMetaverse;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;
using Halcyon.Simulator.Tests.Metrics;
using OpenSim.Region.Framework.Scenes;

namespace OpenSim.Region.FrameworkTests.Metrics
{
    /// <summary>
    /// The region's instruments (ADR 0038, docs/metrics.md, brief 45 stage B): the value and the attributes for a known input, per
    /// scene, and what happens when a scene closes or is replaced.
    /// </summary>
    [TestFixture]
    public class RegionMetricsTests
    {
        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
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

        [Test]
        public void AFrameIsRecordedInSecondsWithTheRegionAndThePhase()
        {
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Alpha");
            using MetricCollector<double> frame = Collect<double>("halcyon.region.frame.duration");
            using MetricCollector<double> phase = Collect<double>("halcyon.region.frame.phase.duration");

            region.RecordFrame(TimeSpan.FromMilliseconds(12), TimeSpan.FromMilliseconds(3));

            CollectedMeasurement<double> f = Of(frame, id).Single();
            Assert.That(f.Value, Is.EqualTo(0.012).Within(1e-9));
            Assert.That(Tag(f, "halcyon.region.name"), Is.EqualTo("Alpha"));
            Assert.That(f.Tags.Keys, Is.EquivalentTo(new[] { "halcyon.region.id", "halcyon.region.name" }));

            CollectedMeasurement<double> p = Of(phase, id).Single();
            Assert.That(p.Value, Is.EqualTo(0.003).Within(1e-9));
            Assert.That(Tag(p, "halcyon.frame.phase"), Is.EqualTo("other"));
            Assert.That(Tag(p, "halcyon.region.id"), Is.EqualTo(id.ToString()));
        }

        [Test]
        public void EachRegionReportsItsOwnCountsWithTheirAttributesAndAClosedRegionReportsNothing()
        {
            UUID a = UUID.Random(), b = UUID.Random();
            RegionMeasurements one = new RegionMeasurements(a, "One");
            RegionMeasurements two = new RegionMeasurements(b, "Two");
            one.Register();
            two.Register();
            try
            {
                one.RecordFrame(TimeSpan.FromMilliseconds(5), TimeSpan.Zero);
                one.RecordFrame(TimeSpan.FromMilliseconds(5), TimeSpan.Zero);
                one.SetRootAgents(3);
                one.SetChildAgents(5);
                one.SetObjects(100);
                one.SetActiveObjects(7);
                one.SetActiveScripts(40);
                one.SetTimeDilation(0.75f);
                for (int i = 0; i < 10; i++)
                    one.PacketReceived();
                for (int i = 0; i < 4; i++)
                    one.PacketSent();
                one.UnackedChanged(1500);
                one.UnackedChanged(-500);
                two.SetRootAgents(1);

                using MetricCollector<long> frames = Collect<long>("halcyon.region.frames");
                using MetricCollector<double> dilation = Collect<double>("halcyon.region.time_dilation");
                using MetricCollector<int> agents = Collect<int>("halcyon.region.agents");
                using MetricCollector<int> objects = Collect<int>("halcyon.region.objects");
                using MetricCollector<int> scripts = Collect<int>("halcyon.region.scripts.active");
                using MetricCollector<long> packets = Collect<long>("halcyon.region.udp.packets");
                using MetricCollector<long> unacked = Collect<long>("halcyon.region.udp.unacked");
                frames.RecordObservableInstruments();
                dilation.RecordObservableInstruments();
                agents.RecordObservableInstruments();
                objects.RecordObservableInstruments();
                scripts.RecordObservableInstruments();
                packets.RecordObservableInstruments();
                unacked.RecordObservableInstruments();

                Assert.That(Of(frames, a).Single().Value, Is.EqualTo(2));
                Assert.That(Of(frames, b).Single().Value, Is.EqualTo(0));
                Assert.That(Of(dilation, a).Single().Value, Is.EqualTo(0.75).Within(1e-6));

                Dictionary<string, int> agentsOfOne = Of(agents, a).ToDictionary(m => Tag(m, "halcyon.agent.presence"), m => m.Value);
                Assert.That(agentsOfOne, Is.EquivalentTo(new Dictionary<string, int> { ["root"] = 3, ["child"] = 5 }));
                Assert.That(Of(agents, b).Single(m => Tag(m, "halcyon.agent.presence") == "root").Value, Is.EqualTo(1));

                Dictionary<string, int> objectsOfOne = Of(objects, a).ToDictionary(m => Tag(m, "halcyon.object.state"), m => m.Value);
                Assert.That(objectsOfOne, Is.EquivalentTo(new Dictionary<string, int> { ["all"] = 100, ["active"] = 7 }));
                Assert.That(Of(scripts, a).Single().Value, Is.EqualTo(40));

                Dictionary<string, long> packetsOfOne = Of(packets, a).ToDictionary(m => Tag(m, "network.io.direction"), m => m.Value);
                Assert.That(packetsOfOne, Is.EquivalentTo(new Dictionary<string, long> { ["receive"] = 10, ["transmit"] = 4 }));
                Assert.That(Of(unacked, a).Single().Value, Is.EqualTo(1000));

                // A region that closes stops reporting.
                one.Unregister();
                agents.Clear();
                agents.RecordObservableInstruments();
                Assert.That(Of(agents, a), Is.Empty);
                Assert.That(Of(agents, b), Is.Not.Empty);
            }
            finally
            {
                one.Unregister();
                two.Unregister();
            }
        }

        [Test]
        public void EveryAttributeKeyARegionInstrumentRecordsIsListedInTheCatalog()
        {
            List<CatalogRow> catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument());
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Keys");
            region.Register();
            string[] names =
            {
                "halcyon.region.frame.duration", "halcyon.region.frame.phase.duration", "halcyon.region.frames", "halcyon.region.time_dilation",
                "halcyon.region.agents", "halcyon.region.objects", "halcyon.region.scripts.active", "halcyon.region.udp.packets",
                "halcyon.region.udp.unacked",
            };
            List<IDisposable> collectors = new List<IDisposable>();
            try
            {
                Dictionary<string, Func<IEnumerable<string>>> keys = new Dictionary<string, Func<IEnumerable<string>>>();
                foreach (string name in names)
                {
                    string instrumentName = name;
                    Instrument instrument = RegionMetricsInstrument(name);
                    if (instrument is Histogram<double>)
                    {
                        MetricCollector<double> c = Collect<double>(name);
                        collectors.Add(c);
                        keys[name] = () => Of(c, id).SelectMany(m => m.Tags.Keys);
                    }
                    else if (instrument is ObservableCounter<long> || instrument is ObservableGauge<long>)
                    {
                        MetricCollector<long> c = Collect<long>(name);
                        collectors.Add(c);
                        keys[name] = () => { c.RecordObservableInstruments(); return Of(c, id).SelectMany(m => m.Tags.Keys); };
                    }
                    else if (instrument is ObservableGauge<double>)
                    {
                        MetricCollector<double> c = Collect<double>(name);
                        collectors.Add(c);
                        keys[name] = () => { c.RecordObservableInstruments(); return Of(c, id).SelectMany(m => m.Tags.Keys); };
                    }
                    else
                    {
                        MetricCollector<int> c = Collect<int>(name);
                        collectors.Add(c);
                        keys[name] = () => { c.RecordObservableInstruments(); return Of(c, id).SelectMany(m => m.Tags.Keys); };
                    }
                }

                region.RecordFrame(TimeSpan.FromMilliseconds(4), TimeSpan.FromMilliseconds(1));
                foreach (string name in names)
                {
                    List<string> recorded = keys[name]().ToList();
                    Assert.That(recorded, Is.Not.Empty, name + " recorded nothing");
                    Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, name, recorded), Is.Empty, name);
                }
            }
            finally
            {
                region.Unregister();
                foreach (IDisposable c in collectors)
                    c.Dispose();
            }
        }

        private static Instrument RegionMetricsInstrument(string name)
        {
            return typeof(RegionMetrics).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                .Select(f => f.GetValue(null)).OfType<Instrument>().Single(i => i.Name == name);
        }

        [Test]
        public void ABlockedMissingTextureRequestIsCountedForItsRegionOnly()
        {
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Blocked");
            using MetricCollector<long> blocked = Collect<long>("halcyon.region.texture.blocked_requests");

            region.TextureRequestBlocked();
            region.TextureRequestBlocked();

            var recorded = Of(blocked, id).ToList();
            Assert.That(recorded.Sum(m => m.Value), Is.EqualTo(2));
            Assert.That(recorded.SelectMany(m => m.Tags.Keys).Distinct(), Is.EquivalentTo(new[] { "halcyon.region.id", "halcyon.region.name" }));
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument()),
                "halcyon.region.texture.blocked_requests", recorded.SelectMany(m => m.Tags.Keys)), Is.Empty);
        }

        [Test]
        public void ARegionRestartedUnderTheSameIdIsNotRemovedByTheOldOnesClose()
        {
            UUID id = UUID.Random();
            RegionMeasurements old = new RegionMeasurements(id, "Old");
            RegionMeasurements restarted = new RegionMeasurements(id, "Restarted");
            int before = RegionMetrics.LiveRegionCount;
            old.Register();
            restarted.Register();
            try
            {
                Assert.That(RegionMetrics.LiveRegionCount, Is.EqualTo(before + 1), "one entry per region ID: the restart replaced the old one");

                old.Unregister();
                Assert.That(RegionMetrics.LiveRegionCount, Is.EqualTo(before + 1), "the old scene's close must not remove the new scene's entry");

                using MetricCollector<int> scripts = Collect<int>("halcyon.region.scripts.active");
                scripts.RecordObservableInstruments();
                Assert.That(Tag(Of(scripts, id).Single(), "halcyon.region.name"), Is.EqualTo("Restarted"));

                restarted.Unregister();
                Assert.That(RegionMetrics.LiveRegionCount, Is.EqualTo(before), "closing the live one leaves nothing behind");
            }
            finally
            {
                old.Unregister();
                restarted.Unregister();
            }
        }

        [Test]
        public void AnUnackedTotalIsTakenBackWhenAClientLeavesAndLateAcknowledgementsDoNotDriftIt()
        {
            // Two clients, as the UDP client's own accounting calls these two methods (LLUDPClient.AddUnackedBytes and Shutdown).
            RegionMeasurements region = new RegionMeasurements(UUID.Random(), "Unacked");
            int leaving = 0, staying = 0;

            RegionMeasurements.AddUnacked(region, ref leaving, 1400);
            RegionMeasurements.AddUnacked(region, ref leaving, 1400);
            RegionMeasurements.AddUnacked(region, ref leaving, -1400);
            RegionMeasurements.AddUnacked(region, ref staying, 600);
            Assert.That(region.UnackedBytes, Is.EqualTo(1400 + 600));

            RegionMeasurements.CloseUnacked(region, ref leaving);
            Assert.That(region.UnackedBytes, Is.EqualTo(600), "what the client still owed leaves the total with it");

            RegionMeasurements.AddUnacked(region, ref leaving, -1400); // an acknowledgement that arrives after the client closed
            RegionMeasurements.AddUnacked(region, ref leaving, 1400); // and a send that races the close
            RegionMeasurements.CloseUnacked(region, ref leaving); // closing twice
            Assert.That(region.UnackedBytes, Is.EqualTo(600), "nothing is added to a closed client's count or the region's");

            RegionMeasurements.AddUnacked(null, ref staying, 100); // a client of a test with no scene
            Assert.That(staying, Is.EqualTo(700));
        }

        private static OutgoingPacket Packet(int size)
        {
            return new OutgoingPacket(null, new byte[4000], 0, size, new IPEndPoint(IPAddress.Loopback, 9000), false, LibreMetaverse.Packets.PacketType.ChatFromSimulator);
        }

        [Test]
        public void AResentPacketThatGainedAppendedAcksStillTakesExactlyWhatWasAddedOffTheTotalWhenItIsAcknowledged()
        {
            // SendPacketFinal appends pending acknowledgements to a packet it is about to send, resends included, and sets DataSize to the
            // new length: so the size at the acknowledgement is not the size that was counted when the packet first went out.
            RegionMeasurements region = new RegionMeasurements(UUID.Random(), "Resend");
            int client = 0;
            OutgoingPacket packet = Packet(100);

            UnackedAccounting.Sent(region, ref client, packet, true, false);   // first send, no appended acks
            Assert.That(region.UnackedBytes, Is.EqualTo(100));

            packet.DataSize = 100 + 3 * 4 + 1;                                  // the resend appended three acknowledgements
            UnackedAccounting.Sent(region, ref client, packet, true, true);
            Assert.That(region.UnackedBytes, Is.EqualTo(100), "a resend adds nothing");

            UnackedAccounting.Acked(region, ref client, packet);

            Assert.That(region.UnackedBytes, Is.EqualTo(0), "the total drifted by the appended bytes");
            Assert.That(client, Is.EqualTo(0));
        }

        [Test]
        public void AnUnreliablePacketAndAnUncountedOneAreNeverCountedOrTakenOff()
        {
            RegionMeasurements region = new RegionMeasurements(UUID.Random(), "Unreliable");
            int client = 0;
            OutgoingPacket packet = Packet(200);

            UnackedAccounting.Sent(region, ref client, packet, false, false);

            Assert.That(region.UnackedBytes, Is.EqualTo(0));
            Assert.That(packet.UnackedCounted, Is.EqualTo(0));
        }

        [Test]
        public void ManyThreadsAddingAcknowledgingAndClosingNetToExactlyZero()
        {
            RegionMeasurements region = new RegionMeasurements(UUID.Random(), "Threads");
            const int clients = 16;
            int[] bytes = new int[clients];
            List<Task> tasks = new List<Task>();

            for (int c = 0; c < clients; c++)
            {
                int index = c;
                tasks.Add(Task.Run(() =>
                {
                    Random random = new Random(index);
                    for (int i = 0; i < 20000; i++)
                    {
                        OutgoingPacket packet = Packet(50 + random.Next(1400));
                        UnackedAccounting.Sent(region, ref bytes[index], packet, true, false);
                        if (random.Next(4) != 0)
                        {
                            packet.DataSize += random.Next(30);   // appended acknowledgements on a resend
                            UnackedAccounting.Sent(region, ref bytes[index], packet, true, true);
                            UnackedAccounting.Acked(region, ref bytes[index], packet);
                        }
                    }
                }));

                // The client leaves at some moment of its own while the traffic goes on.
                tasks.Add(Task.Run(() =>
                {
                    Thread.Sleep(index % 5);
                    RegionMeasurements.CloseUnacked(region, ref bytes[index]);
                }));
            }

            Task.WaitAll(tasks.ToArray());
            for (int c = 0; c < clients; c++)
                RegionMeasurements.CloseUnacked(region, ref bytes[c]);

            Assert.That(region.UnackedBytes, Is.EqualTo(0));
        }

        [Test]
        public void AClientThatIsShuttingDownDoesNotReportItsClosedMarkerAsUnackedBytesToTheStatsInterval()
        {
            // PopulateStats' callback adds the value to the viewer statistics interval: int.MinValue there would wipe it.
            LLUDPClient client = (LLUDPClient)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(LLUDPClient));
            int reported = -1;
            client.OnPacketStats += (received, sent, unacked) => reported = unacked;
            int closing = 0;
            RegionMeasurements.AddUnacked(null, ref closing, 700);
            RegionMeasurements.CloseUnacked(null, ref closing);
            client.UnackedBytes = closing;

            client.SendPacketStats();

            Assert.That(reported, Is.EqualTo(0));
        }

        [Test]
        public void AnUnackedTotalThatCameToBeNegativeIsReportedAsZero()
        {
            UUID id = UUID.Random();
            RegionMeasurements region = new RegionMeasurements(id, "Negative");
            region.Register();
            try
            {
                region.UnackedChanged(-5);
                using MetricCollector<long> unacked = Collect<long>("halcyon.region.udp.unacked");
                unacked.RecordObservableInstruments();

                Assert.That(Of(unacked, id).Single().Value, Is.EqualTo(0), "a negative level is reported as 0 (and logged once), not as itself");
            }
            finally
            {
                region.Unregister();
            }
        }

        [Test]
        public void AFaultyMetricsListenerCannotReachTheFrameLoopOrTheTextureRequest()
        {
            using MeterListener listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == RegionMetrics.MeterName)
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<double>((instrument, value, tags, state) => throw new InvalidOperationException("a faulty listener"));
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => throw new InvalidOperationException("a faulty listener"));
            listener.Start();

            RegionMeasurements region = new RegionMeasurements(UUID.Random(), "Faulty");

            Assert.DoesNotThrow(() => region.RecordFrame(TimeSpan.FromMilliseconds(3), TimeSpan.FromMilliseconds(1)));
            Assert.DoesNotThrow(() => region.TextureRequestBlocked());
            Assert.That(region.Frames, Is.EqualTo(1), "the frame was still counted");
        }

        [Test]
        public void AReaderThatThrowsReportsNothingAndIsLoggedOnce()
        {
            IEnumerable<Measurement<int>> first = RegionMetrics.Safe<int>("halcyon.test.throwing", () => throw new InvalidOperationException("fault"));
            IEnumerable<Measurement<int>> second = RegionMetrics.Safe<int>("halcyon.test.throwing", () => throw new InvalidOperationException("fault"));

            Assert.That(first, Is.Empty);
            Assert.That(second, Is.Empty);
        }

        [Test]
        public void TheHotPathsAllocateNothingWithTheMetersListenedTo()
        {
            // A listener that takes every measurement and keeps none, as the exporter's does: the cost of the metrics is what is left.
            using MeterListener listener = new MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == RegionMetrics.MeterName)
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<double>(static (instrument, value, tags, state) => { });
            listener.SetMeasurementEventCallback<long>(static (instrument, value, tags, state) => { });
            listener.SetMeasurementEventCallback<int>(static (instrument, value, tags, state) => { });
            listener.Start();

            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                RegionMeasurements region = scene.StatsReporter.Measurements;
                TimeSpan frame = TimeSpan.FromMilliseconds(8);
                TimeSpan other = TimeSpan.FromMilliseconds(2);

                // Warm up: the first call of anything allocates (JIT, static data).
                for (int i = 0; i < 100; i++)
                {
                    scene.StatsReporter.AddPacketsStats(1, 1, 0);
                    region.PacketReceived();
                    region.PacketSent();
                    region.UnackedChanged(1);
                    region.RecordFrame(frame, other);
                }

                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 5000; i++)
                {
                    scene.StatsReporter.AddPacketsStats(1, 1, 0);
                    region.PacketReceived();
                    region.PacketSent();
                    region.UnackedChanged(1);
                    region.UnackedChanged(-1);
                }
                long packets = GC.GetAllocatedBytesForCurrentThread() - before;

                before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 2000; i++)
                    region.RecordFrame(frame, other);
                long frames = GC.GetAllocatedBytesForCurrentThread() - before;

                Assert.That(packets, Is.EqualTo(0), "five thousand packets in and out allocated");
                Assert.That(frames, Is.EqualTo(0), "recording two thousand frames allocated");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void ARunningSceneRecordsFramesForItsRegionAndStopsWhenItCloses()
        {
            UUID id = UUID.Random();
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000, id, "Metrics Test Region");
            using MetricCollector<double> frame = Collect<double>("halcyon.region.frame.duration");
            using MetricCollector<double> phase = Collect<double>("halcyon.region.frame.phase.duration");
            using MetricCollector<long> frames = Collect<long>("halcyon.region.frames");
            using MetricCollector<double> dilation = Collect<double>("halcyon.region.time_dilation");

            try
            {
                scene.Start();

                Stopwatch wait = Stopwatch.StartNew();
                while (Of(frame, id).Count() < 3 && wait.Elapsed < TimeSpan.FromSeconds(20))
                    Thread.Sleep(20);

                List<CollectedMeasurement<double>> recorded = Of(frame, id).ToList();
                Assert.That(recorded.Count, Is.GreaterThanOrEqualTo(3), "the heartbeat recorded no frames");
                Assert.That(recorded.All(m => m.Value >= 0 && m.Value < 5), Is.True, "a frame's duration is in seconds");
                Assert.That(recorded.All(m => Tag(m, "halcyon.region.name") == "Metrics Test Region"));
                Assert.That(Of(phase, id).All(m => Tag(m, "halcyon.frame.phase") == "other"), Is.True);

                frames.RecordObservableInstruments();
                Assert.That(Of(frames, id).Single().Value, Is.GreaterThanOrEqualTo(3));
                dilation.RecordObservableInstruments();
                Assert.That(Of(dilation, id).Single().Value, Is.InRange(0.0, 1.0));
            }
            finally
            {
                scene.Close();
                SceneHelper.TearDownScene(scene);
            }

            frames.Clear();
            frames.RecordObservableInstruments();
            Assert.That(Of(frames, id), Is.Empty, "a closed region's series stop");
        }

        [Test]
        public void ASceneWhoseCloseThrowsPartWayStillLeavesTheRegistry()
        {
            UUID id = UUID.Random();
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000, id, "Throwing close");
            int before = RegionMetrics.LiveRegionCount;
            try
            {
                scene.Start();
                Assert.That(RegionMetrics.LiveRegionCount, Is.EqualTo(before + 1));
                scene.Close();
                Assert.That(RegionMetrics.LiveRegionCount, Is.EqualTo(before));

                // A second close throws at its first line (the attachment timer is gone), before anything else of it runs. Scene.Close's
                // other steps can throw too, and the kick loops swallow their own errors, so this is the way to make it throw in a test.
                scene.StatsReporter.Measurements.Register();
                Assert.Throws<NullReferenceException>(() => scene.Close());

                Assert.That(RegionMetrics.LiveRegionCount, Is.EqualTo(before), "the closed region's registry entry leaked");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }

        [Test]
        public void TwoScenesInOneProcessAreTwoSeries()
        {
            UUID a = UUID.Random(), b = UUID.Random();
            Scene first = SceneHelper.CreateFullScene(FreePort(), 1000, 1000, a, "First");
            Scene second = SceneHelper.CreateFullScene(FreePort(), 1001, 1000, b, "Second");
            using MetricCollector<long> frames = Collect<long>("halcyon.region.frames");
            try
            {
                first.Start();
                second.Start();
                Thread.Sleep(300);

                frames.RecordObservableInstruments();
                Assert.That(Of(frames, a).Count(), Is.EqualTo(1));
                Assert.That(Of(frames, b).Count(), Is.EqualTo(1));
                Assert.That(Tag(Of(frames, a).Single(), "halcyon.region.name"), Is.EqualTo("First"));
                Assert.That(Tag(Of(frames, b).Single(), "halcyon.region.name"), Is.EqualTo("Second"));
            }
            finally
            {
                first.Close();
                second.Close();
                SceneHelper.TearDownScene(first);
                SceneHelper.TearDownScene(second);
            }
        }
    }
}
