using System;
using Halcyon.Framework;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Issue #69, the restart half: a script whose Running box is turned off never runs again, so nothing marked its state as changed and the
    /// state the store held (written while it ran, with the box on) was what a restart loaded: the script came back running. A change of the box
    /// now asks for the script's state at once, and the state asked for holds the box as it is.
    /// </summary>
    [TestFixture]
    public class ScriptRunFlagStateTests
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

        private ExecutionScheduler _scheduler;
        private StateManager _states;
        private Interpreter _script;

        [SetUp]
        public void SetUp()
        {
            _scheduler = new ExecutionScheduler(() => { }, null, new NoComms());
            _states = new StateManager(_scheduler);
            _scheduler.StateManager = _states;
            CompiledScript compiled = new CompiledScript { ByteCode = new byte[16], ConstPool = new object[0], StateEvents = new[] { new EventInfo[0] }, NumGlobals = 0, AssetId = UUID.Random() };
            _script = new Interpreter(compiled, new Shim()) { ItemId = UUID.Random() };
            _script.ScriptState.RunState = RuntimeState.Status.Waiting;
            _scheduler.AddLoadedScript(_script);
        }

        private void Change(EnableDisableFlag flag)
        {
            _scheduler.ChangeEnabledStatus(_script.ItemId, flag);
            Assert.That(_scheduler.DoEnableDisable(), Is.True);
            while (_scheduler.DoNextStateRequest()) { }
        }

        [Test]
        public void StoppingAScriptSavesItsStateWithTheBoxOff()
        {
            Assert.That(_states.PendingSave(_script.ItemId), Is.Null, "the setup: nothing is waiting to be saved");

            Change(EnableDisableFlag.GeneralDisable);

            SerializedRuntimeState saved = _states.PendingSave(_script.ItemId);
            Assert.That(saved, Is.Not.Null, "the state is asked for at once, not left for a save that will not come (a stopped script never runs again)");
            Assert.That(saved.Enabled, Is.False, "and says the script is not running");
        }

        [Test]
        public void StartingItAgainSavesItWithTheBoxOn()
        {
            Change(EnableDisableFlag.GeneralDisable);
            Change(EnableDisableFlag.GeneralEnable);

            Assert.That(_states.PendingSave(_script.ItemId).Enabled, Is.True);
        }

        [Test]
        public void ADisableByTheParcelIsNotASavedChangeOfTheBox()
        {
            Change(EnableDisableFlag.ParcelDisable);

            Assert.That(_states.PendingSave(_script.ItemId), Is.Null, "the box is as it was; the parcel's disable is not stored");
        }
    }
}
