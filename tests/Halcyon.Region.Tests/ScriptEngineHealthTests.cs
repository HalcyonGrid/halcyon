using System.Collections.Generic;
using Halcyon.Framework.Health;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A region whose script engine has ended is not ready and stays live (ADR 0028): it still serves its avatars, building and chat, and taking the region offline and bringing it online
    /// again, or a restart, makes a new engine.
    /// </summary>
    [TestFixture]
    public class ScriptEngineHealthTests
    {
        private HealthState _health;
        private RecordingScriptModule _first;
        private RecordingScriptModule _second;
        private List<IScriptModule> _engines;

        [SetUp]
        public void SetUp()
        {
            _health = new HealthState();
            _first = new RecordingScriptModule();
            _second = new RecordingScriptModule();
            // A region with the engine switched off answers with a null entry.
            _engines = new List<IScriptModule> { _first, null, _second };
            ScriptEngineHealth.Register(_health, () => _engines);
        }

        [Test]
        public void RunningEnginesAreLiveAndReady()
        {
            Assert.That(_health.Evaluate(HealthCheckKind.Live), Is.True);
            Assert.That(_health.Evaluate(HealthCheckKind.Ready), Is.True);
        }

        [Test]
        public void OneEndedEngineTurnsReadinessUnhealthyAndLeavesLivenessHealthy()
        {
            _second.Failed = true;

            Assert.That(_health.Evaluate(HealthCheckKind.Ready), Is.False);
            Assert.That(_health.Evaluate(HealthCheckKind.Live), Is.True, "a probe must not restart a process for this");
            Assert.That(_health.Evaluate(HealthCheckKind.Startup), Is.True, "start-up does not wait for scripts");
        }

        [Test]
        public void TheProcessIsReadyAgainOnceTheRegionWithTheEndedEngineIsGone()
        {
            _second.Failed = true;
            Assert.That(_health.Evaluate(HealthCheckKind.Ready), Is.False);

            _engines.Remove(_second);

            Assert.That(_health.Evaluate(HealthCheckKind.Ready), Is.True);
        }
    }
}
