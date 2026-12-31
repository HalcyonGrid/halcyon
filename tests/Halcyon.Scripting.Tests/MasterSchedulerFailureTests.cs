using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using EventInfo = Halcyon.Phlox.VM.EventInfo;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// An exception that reaches the master scheduler's loop ends the engine of the region. The engine's thread must then end, the region must still be able to stop, the states that can
    /// be saved are saved, and the engine says that it has failed. Every wait here has a time limit, and the engine thread is made a background thread so that a wait that does not end
    /// leaves no process behind.
    /// </summary>
    [TestFixture]
    public class MasterSchedulerFailureTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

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

        /// <summary>A loader whose work, once let go, throws into the scheduler's loop.</summary>
        private sealed class ThrowingLoader : ScriptLoader
        {
            public readonly ManualResetEventSlim Go = new ManualResetEventSlim();
            public Action BeforeThrowing = () => { };

            public ThrowingLoader(string cacheRoot) : base(null, null, () => { }, null, cacheRoot) { }

            public override WorkStatus DoWork()
            {
                Go.Wait(Limit);
                BeforeThrowing();
                throw new InvalidOperationException("thrown by hand");
            }
        }

        /// <summary>A state manager that notes, as it is started, whether the engine's thread is already going.</summary>
        private sealed class WatchedStates : StateManager
        {
            public Func<bool> EngineStarted;
            public bool? EngineRanFirst;

            public WatchedStates(ExecutionScheduler scheduler, string directory) : base(scheduler, directory) { }

            public override void Start()
            {
                EngineRanFirst = EngineStarted();
                base.Start();
            }
        }

        private string _stateDirectory;
        private ExecutionScheduler _scheduler;
        private StateManager _states;
        private ThrowingLoader _loader;
        private MasterScheduler _master;

        [SetUp]
        public void SetUp()
        {
            _stateDirectory = TestTemp.NewDirectory("script-states");
            _scheduler = new ExecutionScheduler(() => { }, null, new NoComms());
            _states = new StateManager(_scheduler, _stateDirectory);
            _scheduler.StateManager = _states;
            _loader = new ThrowingLoader(TestTemp.NewDirectory("script-cache"));
            _master = new MasterScheduler(_scheduler, _loader, _states);
        }

        private Interpreter Script()
        {
            var compiled = new CompiledScript { ByteCode = new byte[16], ConstPool = new object[0], StateEvents = new[] { new EventInfo[0] }, NumGlobals = 0, AssetId = UUID.Random() };
            var script = new Interpreter(compiled, new Shim()) { ItemId = UUID.Random() };
            script.ScriptState.RunState = RuntimeState.Status.Waiting;
            _scheduler.AddLoadedScript(script);
            return script;
        }

        /// <summary>Starts the engine, lets the exception be thrown, and says whether the engine's thread ended.</summary>
        private bool Fail()
        {
            _master.Start();
            var thread = (Thread)typeof(MasterScheduler).GetField("_executionThread", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(_master);
            thread.IsBackground = true;
            _loader.Go.Set();
            return thread.Join(Limit);
        }

        [Test]
        public void TheEngineThreadEndsAndTheEngineSaysItHasFailed()
        {
            var engine = new EngineInterface { _masterScheduler = _master };
            Assert.That(((IScriptModule)engine).HasFailed, Is.False);

            Assert.That(Fail(), Is.True, "the engine's thread does not wait for itself");

            Assert.That(_master.IsRunning, Is.False);
            Assert.That(((IScriptModule)engine).HasFailed, Is.True);
        }

        [Test]
        public void TheRegionCanStillStop()
        {
            var engine = new EngineInterface { _masterScheduler = _master };
            Fail();

            Assert.That(Task.Run(() => engine.RemoveRegion(null)).Wait(Limit), Is.True);
        }

        [Test]
        public void TheStatesThatWereNotYetSavedAreSaved()
        {
            Interpreter script = Script();
            _loader.BeforeThrowing = () => _states.ScriptChanged(script);

            Assert.That(Fail(), Is.True);
            Assert.That(Task.Run(() => _master.Stop()).Wait(Limit), Is.True);

            var restarted = new StateManager(_scheduler, _stateDirectory);
            Assert.That(restarted.LoadStateFromDisk(script.ItemId), Is.Not.Null);
            restarted.Stop();
        }

        [Test]
        public void OneStateThatCannotBeSavedDoesNotCostTheOthersTheirs()
        {
            Interpreter first = Script(), broken = Script(), last = Script();
            broken.ScriptState.Globals = new object[] { new object() };
            _loader.BeforeThrowing = () =>
            {
                _states.ScriptChanged(first);
                _states.ScriptChanged(broken);
                _states.ScriptChanged(last);
            };

            Assert.That(Fail(), Is.True);

            var restarted = new StateManager(_scheduler, _stateDirectory);
            Assert.That(restarted.LoadStateFromDisk(first.ItemId), Is.Not.Null);
            Assert.That(restarted.LoadStateFromDisk(last.ItemId), Is.Not.Null);
            restarted.Stop();
        }

        [Test]
        public void TheStateManagerIsStartedBeforeTheEnginesThread()
        {
            // Stopping a state manager whose thread is made and not yet started throws, and an engine can fail at once.
            var states = new WatchedStates(_scheduler, TestTemp.NewDirectory("script-states"));
            _scheduler.StateManager = states;
            var master = new MasterScheduler(_scheduler, _loader, states);
            FieldInfo field = typeof(MasterScheduler).GetField("_executionThread", BindingFlags.NonPublic | BindingFlags.Instance);
            states.EngineStarted = () => field.GetValue(master) is Thread thread && (thread.ThreadState & System.Threading.ThreadState.Unstarted) == 0;

            master.Start();
            var engine = (Thread)field.GetValue(master);
            engine.IsBackground = true;
            _loader.Go.Set();

            Assert.That(engine.Join(Limit), Is.True);
            Assert.That(states.EngineRanFirst, Is.False);
        }

        [Test]
        public void AnOrderlyStopIsNoFailure()
        {
            var master = new MasterScheduler(_scheduler, new ScriptLoader(null, _scheduler, () => { }, null, TestTemp.NewDirectory("script-cache")), _states);
            var engine = new EngineInterface { _masterScheduler = master };
            master.Start();

            Assert.That(Task.Run(() => master.Stop()).Wait(Limit), Is.True);
            master.Stop();

            Assert.That(((IScriptModule)engine).HasFailed, Is.False);
        }
    }
}
