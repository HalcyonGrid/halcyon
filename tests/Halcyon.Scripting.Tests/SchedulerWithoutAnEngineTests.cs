using System;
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
    /// A scheduler that has no engine (as the unit tests of the scheduler make it) has no region, and so nothing that forwards: a script that waits for a crossing that did not happen is enabled again all the same.
    /// </summary>
    [TestFixture]
    public class SchedulerWithoutAnEngineTests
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

        [Test]
        public void AScriptThatWaitedForACrossingThatDidNotHappenIsEnabledAgain()
        {
            string directory = TestTemp.NewDirectory("script-states");
            ExecutionScheduler scheduler = new ExecutionScheduler(() => { }, null, new NoComms());
            StateManager states = new StateManager(scheduler, directory);
            scheduler.StateManager = states;
            try
            {
                Interpreter script = new Interpreter(new CompiledScript { ByteCode = new byte[16], ConstPool = new object[0], StateEvents = new[] { new EventInfo[0] }, NumGlobals = 0, AssetId = UUID.Random() }, new Shim()) { ItemId = UUID.Random() };
                script.ScriptState.RunState = RuntimeState.Status.Waiting;
                scheduler.AddLoadedScript(script);

                scheduler.ChangeEnabledStatus(script.ItemId, EnableDisableFlag.CrossingWaitDisable);
                Assert.That(scheduler.DoEnableDisable(), Is.True);
                Assert.That(script.ScriptState.LocalDisable & RuntimeState.LocalDisableFlag.CrossingWait, Is.Not.EqualTo((RuntimeState.LocalDisableFlag)0), "the setup: the script waits");

                scheduler.ChangeEnabledStatus(script.ItemId, EnableDisableFlag.CrossingWaitEnable);
                Assert.DoesNotThrow(() => scheduler.DoEnableDisable(), "there is no region to forward for");

                Assert.That(script.ScriptState.LocalDisable & RuntimeState.LocalDisableFlag.CrossingWait, Is.EqualTo((RuntimeState.LocalDisableFlag)0));
            }
            finally
            {
                states.Stop();
            }
        }
    }
}
