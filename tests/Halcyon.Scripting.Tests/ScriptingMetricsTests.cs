using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using Halcyon.Simulator.Tests.Metrics;
using InWorldz.Testing;
using LibreMetaverse;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>The script engine's instruments (ADR 0038, docs/metrics.md, brief 45 stage B).</summary>
    [TestFixture]
    public class ScriptingMetricsTests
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

        // The chat module's listener side, which a bare test scene does not have: an error is said to the owner through it.
        private sealed class SilentWorldComm : IWorldComm
        {
            public void SetWorkArrivedDelegate(OpenSim.Region.Framework.Interfaces.WorkArrivedDelegate workArrived) { }
            public int Listen(uint LocalID, UUID itemID, UUID hostID, int channel, string name, UUID id, string msg) { return 0; }
            public void DeliverMessage(ChatTypeEnum type, int channel, string name, UUID id, string msg, UUID DestID) { }
            public bool HasMessages() { return false; }
            public IWorldCommListenerInfo GetNextMessage() { return null; }
            public void ListenControl(UUID itemID, int handle, int active) { }
            public void ListenRemove(UUID itemID, int handle) { }
            public void DeleteListener(UUID itemID) { }
            public object[] GetSerializationData(UUID itemID) { return null; }
            public void CreateFromData(uint localID, UUID itemID, UUID hostID, object[] data) { }
            public bool UUIDIsPrim(UUID id) { return false; }
        }

        private static Halcyon.Phlox.VM.CompiledScript Compile(string source)
        {
            return ScriptingMetrics.TimeCompile(() => new Halcyon.Phlox.Glue.CompilerFrontend(new Halcyon.Phlox.Types.NullListener()).Compile(source));
        }

        [Test]
        public void AScriptThatCompilesIsASuccessAndOneThatDoesNotIsAFailureWithTheTimeInSeconds()
        {
            using MetricCollector<double> durations = new MetricCollector<double>(null, ScriptingMetrics.MeterName, "halcyon.script.compile.duration");

            Assert.That(Compile("default { state_entry() { llSay(0, \"hello\"); } }"), Is.Not.Null);
            Assert.That(Compile("default { state_entry( { this is not LSL"), Is.Null);

            var recorded = durations.GetMeasurementSnapshot().ToList();
            Assert.That(recorded.Select(m => (string)m.Tags["halcyon.outcome"]), Is.EqualTo(new[] { "success", "failure" }));
            Assert.That(recorded.All(m => m.Value >= 0 && m.Value < 30), Is.True, "seconds");
            Assert.That(recorded.SelectMany(m => m.Tags.Keys).Distinct(), Is.EquivalentTo(new[] { "halcyon.outcome" }));
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument()),
                "halcyon.script.compile.duration", recorded.SelectMany(m => m.Tags.Keys)), Is.Empty);
        }

        [Test]
        public void AFaultyMetricsListenerNeitherReplacesACompilationsResultNorItsOwnException()
        {
            using System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == ScriptingMetrics.MeterName)
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<double>((instrument, value, tags, state) => throw new ApplicationException("a faulty listener"));
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => throw new ApplicationException("a faulty listener"));
            listener.Start();

            Assert.That(Compile("default { state_entry() { } }"), Is.Not.Null);
            Assert.Throws<InvalidOperationException>(() => ScriptingMetrics.TimeCompile(() => throw new InvalidOperationException("the compiler's own")));
            Assert.DoesNotThrow(() => ScriptingMetrics.RuntimeError());
        }

        [Test]
        public void ACompilationThatThrowsIsAFailureAndTheExceptionGoesOn()
        {
            using MetricCollector<double> durations = new MetricCollector<double>(null, ScriptingMetrics.MeterName, "halcyon.script.compile.duration");

            Assert.Throws<InvalidOperationException>(() => ScriptingMetrics.TimeCompile(() => throw new InvalidOperationException("boom")));

            Assert.That((string)durations.GetMeasurementSnapshot().Single().Tags["halcyon.outcome"], Is.EqualTo("failure"));
        }

        [Test]
        public void AnErrorTheApiOrTheEngineReportsToTheOwnerIsCountedWithNoAttributes()
        {
            Scene world = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            world.RegisterModuleInterface<IWorldComm>(new SilentWorldComm());
            try
            {
                ConfigSource config = new ConfigSource();
                config.AddConfig("InWorldz.Phlox");
                SceneObjectPart part = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
                world.AddNewSceneObject(new SceneObjectGroup(part), false);
                LSLSystemAPI api = new LSLSystemAPI(new MockScriptEngine(world, config), part, part.LocalId, UUID.Random());
                api.Script = new Halcyon.Phlox.VM.Interpreter(Compile("default { state_entry() { } }"), null);

                using MetricCollector<long> errors = new MetricCollector<long>(null, ScriptingMetrics.MeterName, "halcyon.script.runtime_errors");

                api.ScriptShoutError("an error in a script");
                api.ShoutError("the engine says so");
                api.LSLError("a function was misused");

                var recorded = errors.GetMeasurementSnapshot().ToList();
                Assert.That(recorded.Count, Is.EqualTo(3));
                Assert.That(recorded.Sum(m => m.Value), Is.EqualTo(3));
                Assert.That(recorded.All(m => m.Tags.Count == 0), Is.True, "no script, item or owner is an attribute");
            }
            finally
            {
                SceneHelper.TearDownScene(world);
            }
        }
    }
}
