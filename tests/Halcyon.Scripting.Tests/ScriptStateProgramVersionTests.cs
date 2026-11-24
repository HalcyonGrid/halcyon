using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// A saved state carries the compiler-output version of the program the script runs, not of the compiler that is current (ADR 0047, amendment 2026-11-24): a script that restored on a
    /// version-1 program goes on saving version-1 states, so that the next restart finds the version-1 program again, and a script on the current program saves the current version.
    /// </summary>
    [TestFixture]
    public class ScriptStateProgramVersionTests
    {
        private sealed class Shim : ISyscallShim
        {
            public void Call(int funcid) { }
            public void SetScriptEventFlags() { }
            public void ShoutError(string errorText) { }
            public void OnScriptReset() { }
            public void OnStateChange() { }
            public void OnScriptUnloaded(ScriptUnloadReason reason, RuntimeState.LocalDisableFlag localFlag) { }
            public void AddExecutionTime(double ms) { }
            public float GetAverageScriptTime() { return 0f; }
            public void OnScriptInjected(bool fromCrossing) { }
            public void OnGroupCrossedAvatarReady(UUID avatarId) { }
        }

        private sealed class NoComms : IWorldComm
        {
            public void SetWorkArrivedDelegate(Halcyon.Region.Framework.Interfaces.WorkArrivedDelegate workArrived) { }
            public int Listen(uint LocalID, UUID itemID, UUID hostID, int channel, string name, UUID id, string msg) { return 0; }
            public void DeliverMessage(ChatTypeEnum type, int channel, string name, UUID id, string msg, UUID DestID) { }
            public bool HasMessages() { return false; }
            public IWorldCommListenerInfo GetNextMessage() { return null; }
            public void ListenControl(UUID itemID, int handle, int active) { }
            public void ListenRemove(UUID itemID, int handle) { }
            public void DeleteListener(UUID itemID) { }
            public object[] GetSerializationData(UUID itemID) { return new object[0]; }
            public void CreateFromData(uint localID, UUID itemID, UUID hostID, object[] data) { }
            public bool UUIDIsPrim(UUID id) { return false; }
        }

        private string _stateDirectory;
        private readonly List<StateManager> _opened = new List<StateManager>();

        [OneTimeSetUp]
        public void LoadTheFrameworkFirst()
        {
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(PhloxConstants).TypeHandle);
        }

        [SetUp]
        public void SetUp()
        {
            _stateDirectory = TestTemp.NewDirectory("script-states");
        }

        [TearDown]
        public void TearDown()
        {
            foreach (StateManager states in _opened)
                states.Stop();
        }

        private ExecutionScheduler Start(out StateManager states)
        {
            ExecutionScheduler scheduler = new ExecutionScheduler(() => { }, null, new NoComms());
            states = new StateManager(scheduler, _stateDirectory);
            scheduler.StateManager = states;
            _opened.Add(states);
            return scheduler;
        }

        /// <param name="programVersion">What the loader says of the program: 0 is a program it did not load (the current compiler's).</param>
        private static Interpreter Script(int programVersion)
        {
            CompiledScript program = new CompiledScript { ByteCode = new byte[16], ConstPool = new object[0], StateEvents = new[] { new EventInfo[0] }, NumGlobals = 0, AssetId = UUID.Random(), CompilerOutputVersion = programVersion };
            return new Interpreter(program, new Shim()) { ItemId = UUID.Random(), ScriptState = { RunState = RuntimeState.Status.Waiting } };
        }

        private static SerializedRuntimeState SavedBy(ExecutionScheduler scheduler, Interpreter script)
        {
            scheduler.AddLoadedScript(script);
            StateDataRequest request = new StateDataRequest { ItemId = script.ItemId };
            scheduler.RequestStateData(request);
            Assert.That(scheduler.DoNextStateRequest(), Is.True);
            return (SerializedRuntimeState)request.RawStateData;
        }

        [TestCase(1, 1)]
        [TestCase(2, 2)]
        [TestCase(0, PhloxConstants.CompilerOutputVersion)]
        public void AStateIsStampedWithTheVersionOfTheProgramTheScriptRuns(int programVersion, int stamped)
        {
            ExecutionScheduler scheduler = Start(out StateManager _);

            Assert.That(SavedBy(scheduler, Script(programVersion)).CompilerOutputVersion, Is.EqualTo(stamped));
        }

        [Test]
        public void ASerializedStateForATakeOrACrossingIsStampedTheSameWay()
        {
            ExecutionScheduler scheduler = Start(out StateManager _);
            Interpreter script = Script(1);
            scheduler.AddLoadedScript(script);
            StateDataRequest request = new StateDataRequest(script.ItemId, true);
            scheduler.RequestStateData(request);
            Assert.That(scheduler.DoNextStateRequest(), Is.True);

            SerializedRuntimeState read;
            using (var stream = new System.IO.MemoryStream(request.SerializedStateData))
                read = ProtoBuf.Serializer.Deserialize<SerializedRuntimeState>(stream);

            Assert.That(read.CompilerOutputVersion, Is.EqualTo(1));
        }

        [Test]
        public void ARestoredVersionOneScriptKeepsSavingVersionOneThroughARestart()
        {
            ExecutionScheduler scheduler = Start(out StateManager states);
            Interpreter script = Script(1);
            scheduler.AddLoadedScript(script);
            states.ScriptChanged(script);
            while (scheduler.DoNextStateRequest()) { }
            states.Start();
            states.Stop();

            Start(out StateManager restarted);
            RuntimeState loaded = restarted.LoadStateFromDisk(script.ItemId);

            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded.CompilerOutputVersion, Is.EqualTo(1), "what the next start looks for the program of");
        }

        [Test]
        public void TheSaveAtShutdownOfAScriptWhoseStateWasNotYetTakenIsStampedWithItsProgramsVersion()
        {
            ExecutionScheduler scheduler = Start(out StateManager states);
            Interpreter script = Script(1);
            scheduler.AddLoadedScript(script);
            states.ScriptChanged(script);   // asked for, not yet taken: Stop writes it from the script itself
            states.Stop();

            Start(out StateManager restarted);
            RuntimeState loaded = restarted.LoadStateFromDisk(script.ItemId);

            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded.CompilerOutputVersion, Is.EqualTo(1));
        }
    }
}
