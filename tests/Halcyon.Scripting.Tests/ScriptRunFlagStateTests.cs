using System;
using System.Linq;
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
        private string _stateDirectory;
        private readonly System.Collections.Generic.List<StateManager> _opened = new System.Collections.Generic.List<StateManager>();

        private static CompiledScript Compiled()
        {
            return new CompiledScript { ByteCode = new byte[16], ConstPool = new object[0], StateEvents = new[] { new EventInfo[0] }, NumGlobals = 0, AssetId = UUID.Random() };
        }

        /// <summary>A scheduler and its state manager over the state file of this test's own directory: the same directory again is a restart of the region.</summary>
        private ExecutionScheduler Start(out StateManager states)
        {
            ExecutionScheduler scheduler = new ExecutionScheduler(() => { }, null, new NoComms());
            states = new StateManager(scheduler, _stateDirectory);
            scheduler.StateManager = states;
            _opened.Add(states);
            return scheduler;
        }

        [SetUp]
        public void SetUp()
        {
            _stateDirectory = TestTemp.NewDirectory("script-states");
            _scheduler = Start(out _states);
            _script = new Interpreter(Compiled(), new Shim()) { ItemId = UUID.Random() };
            _script.ScriptState.RunState = RuntimeState.Status.Waiting;
            _scheduler.AddLoadedScript(_script);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (StateManager states in _opened)
                states.Stop();   // writes what is pending and closes the state file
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

        [Test]
        public void AStoppedScriptIsStillStoppedAfterARestart()
        {
            Change(EnableDisableFlag.GeneralDisable);
            _states.Start();
            _states.Stop();

            Start(out StateManager restarted);
            RuntimeState loaded = restarted.LoadStateFromDisk(_script.ItemId);

            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded.GeneralEnable, Is.False, "the script came back running before the box was stored");
        }

        /// <summary>What a Shift-copy of a stopped script goes through: loaded with no state of its own and with the box off.</summary>
        private Interpreter ShiftCopyOfAStoppedScript()
        {
            Interpreter copy = new Interpreter(Compiled(), new Shim()) { ItemId = UUID.Random() };
            copy.ScriptState.RunState = RuntimeState.Status.Running;
            _scheduler.PostStateEntryOnLoad(copy, true);
            _scheduler.AddLoadedScript(copy);
            _scheduler.DisableOnLoad(copy);
            while (_scheduler.DoNextStateRequest()) { }
            return copy;
        }

        [Test]
        public void TheShiftCopyOfAStoppedScriptIsSavedWithTheBoxOff()
        {
            Interpreter copy = ShiftCopyOfAStoppedScript();

            SerializedRuntimeState saved = _states.PendingSave(copy.ItemId);
            Assert.That(saved, Is.Not.Null, "a copy that never executes marks nothing as changed; the load asks for its state");
            Assert.That(saved.Enabled, Is.False);
        }

        [Test]
        public void TheShiftCopyOfAStoppedScriptIsStillStoppedAfterARestartAndHasItsStateEntryWaiting()
        {
            Interpreter copy = ShiftCopyOfAStoppedScript();
            _states.Start();
            _states.Stop();

            Start(out StateManager restarted);
            RuntimeState loaded = restarted.LoadStateFromDisk(copy.ItemId);

            Assert.That(loaded, Is.Not.Null, "without a row the copy starts as a new script and runs");
            Assert.That(loaded.GeneralEnable, Is.False);
            Assert.That(loaded.EventQueue.Select(e => e.EventType), Is.EqualTo(new[] { SupportedEventList.Events.STATE_ENTRY }),
                "its state_entry is in the saved state, so it runs when the script is started");
        }

        [Test]
        public void AScriptThatStartsRunningPostsItsStateEntryToTheEventLoopAsBefore()
        {
            Interpreter fresh = new Interpreter(Compiled(), new Shim()) { ItemId = UUID.Random() };

            _scheduler.PostStateEntryOnLoad(fresh, false);

            Assert.That(fresh.ScriptState.EventQueue, Is.Empty, "the event loop delivers it");
        }

        [Test]
        public void ChangingTheBoxToWhatItAlreadyIsAsksForNoState()
        {
            Change(EnableDisableFlag.GeneralEnable);

            Assert.That(_states.PendingSave(_script.ItemId), Is.Null, "the script was running and still is: nothing changed");
        }

        [Test]
        public void ChangingTheBoxTwiceBeforeTheStateIsTakenAsksOnce()
        {
            _scheduler.ChangeEnabledStatus(_script.ItemId, EnableDisableFlag.GeneralDisable);
            Assert.That(_scheduler.DoEnableDisable(), Is.True);
            _scheduler.ChangeEnabledStatus(_script.ItemId, EnableDisableFlag.GeneralEnable);
            Assert.That(_scheduler.DoEnableDisable(), Is.True);

            Assert.That(_scheduler.PendingStateRequestCount, Is.EqualTo(1), "one capture holds the box as it is when the capture is taken");
            while (_scheduler.DoNextStateRequest()) { }
            Assert.That(_states.PendingSave(_script.ItemId).Enabled, Is.True, "and the box as it is then");
        }

        [Test]
        public void AChangeAfterTheStateWasTakenAsksAgain()
        {
            Change(EnableDisableFlag.GeneralDisable);
            Change(EnableDisableFlag.GeneralEnable);

            Assert.That(_states.PendingSave(_script.ItemId).Enabled, Is.True);
        }

        // ---------------------------------------------------------------- a script stopped for a derez that did not go through (the review of brief 123 item B3)

        private void Queue(Interpreter script)
        {
            script.ScriptState.RunState = RuntimeState.Status.Running;
            _scheduler.ChangeEnabledStatus(script.ItemId, EnableDisableFlag.GeneralDisable);
            Assert.That(_scheduler.DoEnableDisable(), Is.True);
            _scheduler.ChangeEnabledStatus(script.ItemId, EnableDisableFlag.GeneralEnable);
            Assert.That(_scheduler.DoEnableDisable(), Is.True);
            Assert.That(_scheduler.IsQueuedToRun(script.ItemId), Is.True, "the setup: the script runs");
        }

        private void StopForDerez(Interpreter script)
        {
            StateDataRequest request = new StateDataRequest(script.ItemId, true) { DisableScriptReason = StopScriptReason.Derez };
            _scheduler.RequestStateData(request);
            while (_scheduler.DoNextStateRequest()) { }
            Assert.That(_scheduler.IsQueuedToRun(script.ItemId), Is.False, "the setup: the state snapshot of a derez stopped the script");
        }

        [Test]
        public void AScriptStoppedForADerezRunsAgainWhenTheDerezIsUndone()
        {
            Queue(_script);
            StopForDerez(_script);

            _scheduler.ChangeEnabledStatus(_script.ItemId, EnableDisableFlag.DerezEnable);
            Assert.That(_scheduler.DoEnableDisable(), Is.True);

            Assert.That(_scheduler.IsQueuedToRun(_script.ItemId), Is.True);
            Assert.That(_script.ScriptState.Enabled, Is.True);
        }

        [Test]
        public void ARunningScriptThatWasNeverStoppedIsLeftAloneByTheRestart()
        {
            Queue(_script);

            _scheduler.ChangeEnabledStatus(_script.ItemId, EnableDisableFlag.DerezEnable);
            Assert.That(() => _scheduler.DoEnableDisable(), Throws.Nothing, "it is in the run queue once already");

            Assert.That(_scheduler.IsQueuedToRun(_script.ItemId), Is.True);
        }

        [Test]
        public void ARestartIsNoStartForAScriptTheOwnerSwitchedOff()
        {
            Queue(_script);
            StopForDerez(_script);
            Change(EnableDisableFlag.GeneralDisable);

            _scheduler.ChangeEnabledStatus(_script.ItemId, EnableDisableFlag.DerezEnable);
            _scheduler.DoEnableDisable();

            Assert.That(_scheduler.IsQueuedToRun(_script.ItemId), Is.False, "a script that is not running is not made to run by the undoing of a derez");
        }

        [Test]
        public void TheRestartIsOnceOnlyForOneStop()
        {
            Queue(_script);
            StopForDerez(_script);
            _scheduler.ChangeEnabledStatus(_script.ItemId, EnableDisableFlag.DerezEnable);
            _scheduler.DoEnableDisable();

            _scheduler.ChangeEnabledStatus(_script.ItemId, EnableDisableFlag.DerezEnable);
            Assert.That(() => _scheduler.DoEnableDisable(), Throws.Nothing);
            Assert.That(_scheduler.IsQueuedToRun(_script.ItemId), Is.True);
        }
    }
}
