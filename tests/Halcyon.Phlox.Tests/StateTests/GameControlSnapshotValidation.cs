using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using NUnit.Framework;
using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace CompilerTests.StateTests
{
    /// <summary>The snapshot of a queued <c>game_control</c> event is a saved state's word like the rest of it (ADR scripting/0009 point 11): a value the VM never wrote is refused with the state.</summary>
    [TestFixture]
    class GameControlSnapshotValidation
    {
        private const string Script = "default { state_entry() { } game_control(key id, integer b, list a) { } }";

        private static string Check(GameControlSnapshot snapshot)
        {
            CompiledScript script = new MCompilerFrontend(new TestListener()).Compile(Script);
            Assert.That(script, Is.Not.Null);
            RuntimeState state = InterpRunner.Run(script).ScriptState;
            state.QueueEvent(new PostedEvent { EventType = SupportedEventList.Events.GAME_CONTROL, Args = new object[] { "id", 0, new LSLList(new object[0]) }, DetectVars = new DetectVariables[0], GameControl = snapshot });
            return RuntimeStateValidator.Check(script, state);
        }

        [Test]
        public void ASnapshotTheVmWritesIsAccepted()
        {
            Assert.That(Check(new GameControlSnapshot { Mode = 4, ModeButtons = 0xFFFFFFFF, ModeAxes = new short[16] }), Is.Null);
            Assert.That(Check(new GameControlSnapshot { Mode = 255, ModeButtons = 0, ModeAxes = new short[0] }), Is.Null);
            Assert.That(Check(null), Is.Null);
        }

        [Test]
        public void AModeBeyondAByteOrMoreThanSixteenValuesOrNoListIsRefused()
        {
            Assert.That(Check(new GameControlSnapshot { Mode = 256, ModeAxes = new short[0] }), Does.Contain("snapshot"));
            Assert.That(Check(new GameControlSnapshot { Mode = -1, ModeAxes = new short[0] }), Does.Contain("snapshot"));
            Assert.That(Check(new GameControlSnapshot { Mode = 0, ModeAxes = new short[17] }), Does.Contain("snapshot"));
            Assert.That(Check(new GameControlSnapshot { Mode = 0, ModeAxes = null }), Does.Contain("snapshot"));
        }
    }
}
