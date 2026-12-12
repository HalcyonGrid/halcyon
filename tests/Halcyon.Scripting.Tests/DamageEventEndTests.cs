using System;
using System.Linq;
using System.Threading;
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
    /// The report back to the region (handoff brief 123 item B6 stage 3, ADR scripting/0010 point 7): the scheduler calls a posted <c>on_damage</c> event's end callback once for each script when the handler finished, the event
    /// was dropped (the script is off, has no such handler in its state, is not loaded, has a full queue, or the event came sooner than its <c>llMinEventDelay</c>), or the script stopped (killed, reset or unloaded). The report only
    /// lets the region settle a batch sooner than its deadline, so a path that is missed costs a quarter of a second and nothing else.
    /// </summary>
    [TestFixture]
    public class DamageEventEndTests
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

        private sealed class Quiet : ILSLListener
        {
            public void Info(string message) { }
            public void Error(string message) { }
            public bool HasErrors() { return false; }
            public void CompilationFinished() { }
        }

        private ExecutionScheduler m_scheduler;
        private StateManager m_states;
        private Interpreter m_script;
        private int m_ended;

        [SetUp]
        public void SetUp()
        {
            m_scheduler = new ExecutionScheduler(() => { }, null, new NoComms());
            m_states = new StateManager(m_scheduler, TestTemp.NewDirectory("script-states"));
            m_scheduler.StateManager = m_states;
            m_ended = 0;
            m_script = Load("default { state_entry() { } on_damage(integer n) { } final_damage(integer n) { } }");
        }

        [TearDown]
        public void TearDown() { m_states.Stop(); }

        private Interpreter Load(string source)
        {
            CompiledScript compiled = new Halcyon.Phlox.Glue.CompilerFrontend(new Quiet()).Compile(source);
            Assert.That(compiled, Is.Not.Null);
            Interpreter script = new Interpreter(compiled, new Shim()) { ItemId = UUID.Random() };
            script.ScriptState.RunState = RuntimeState.Status.Waiting;
            m_scheduler.AddLoadedScript(script);
            return script;
        }

        private PostedEvent Damage(SupportedEventList.Events type = SupportedEventList.Events.ON_DAMAGE)
        {
            return new PostedEvent
            {
                EventType = type, Args = new object[] { 1 },
                DetectVars = new[] { new DetectVariables { DamageAmount = 5f, DamageOriginal = 5f } },
                Ended = () => Interlocked.Increment(ref m_ended),
            };
        }

        private void Work(int rounds = 20)
        {
            for (int i = 0; i < rounds; i++)
                m_scheduler.DoWork();
        }

        [Test]
        public void AHandlerThatFinishesEndsTheEventOnce()
        {
            m_scheduler.PostEvent(m_script.ItemId, Damage(), noDefer: true);
            Assert.That(m_ended, Is.EqualTo(0), "nothing has run");

            Work();

            Assert.That(m_ended, Is.EqualTo(1), "the handler ran to its end: one report");
        }

        [Test]
        public void TheEventIsNotReportedWhileItsHandlerIsStillTheRunningEvent()
        {
            PostedEvent evt = Damage();
            m_script.ScriptState.RunState = RuntimeState.Status.Running;   // busy with another event: this one waits in the queue
            m_script.ScriptState.RunningEvent = new PostedEvent { EventType = SupportedEventList.Events.TIMER, Args = new object[0] };
            m_scheduler.PostEvent(m_script.ItemId, evt, noDefer: true);

            m_scheduler.DoWork();

            Assert.That(m_script.ScriptState.EventQueue, Does.Contain(evt), "the setup: it waits");
            Assert.That(m_ended, Is.EqualTo(0), "queued is not ended");
        }

        [Test]
        public void ATwoEventsRunInOrderAndEachIsReportedOnce()
        {
            m_scheduler.PostEvent(m_script.ItemId, Damage(), noDefer: true);
            m_scheduler.PostEvent(m_script.ItemId, Damage(SupportedEventList.Events.FINAL_DAMAGE), noDefer: true);

            Work();

            Assert.That(m_ended, Is.EqualTo(2));
        }

        [Test]
        public void AScriptThatIsOffEndsTheEventAtOnce()
        {
            m_script.ScriptState.GeneralEnable = false;

            m_scheduler.PostEvent(m_script.ItemId, Damage(), noDefer: true);
            m_scheduler.DoWork();

            Assert.That(m_ended, Is.EqualTo(1));
        }

        [Test]
        public void AScriptWithNoHandlerInItsStateEndsTheEventAtOnce()
        {
            Interpreter other = Load("default { touch_start(integer n) { } }");

            m_scheduler.PostEvent(other.ItemId, Damage(), noDefer: true);
            m_scheduler.DoWork();

            Assert.That(m_ended, Is.EqualTo(1), "the event is dropped for want of a handler");
        }

        [Test]
        public void AScriptThatIsNotLoadedEndsTheEventAtOnceAndKeepsNothingForALaterLoad()
        {
            m_scheduler.PostEvent(UUID.Random(), Damage(), noDefer: true);
            m_scheduler.DoWork();

            Assert.That(m_ended, Is.EqualTo(1));
        }

        [Test]
        public void AFullQueueEndsTheEventAtOnce()
        {
            m_script.ScriptState.RunState = RuntimeState.Status.Running;
            for (int i = 0; i < RuntimeState.MAX_EVENT_QUEUE_SIZE; i++)
                m_script.ScriptState.QueueEvent(new PostedEvent { EventType = SupportedEventList.Events.TOUCH_START, Args = new object[] { 1 } });

            m_scheduler.PostEvent(m_script.ItemId, Damage(), noDefer: true);
            m_scheduler.DoWork();

            Assert.That(m_script.ScriptState.EventQueue.Count, Is.EqualTo(RuntimeState.MAX_EVENT_QUEUE_SIZE), "the setup: nothing was added");
            Assert.That(m_ended, Is.EqualTo(1), "the event was dropped");
        }

        [Test]
        public void AnEventSoonerThanTheScriptsMinEventDelayEndsAtOnce()
        {
            m_scheduler.SetMinEventDelay(m_script.ItemId, 60.0);
            m_scheduler.PostEvent(m_script.ItemId, Damage(), noDefer: true);
            Work();
            Assert.That(m_ended, Is.EqualTo(1), "the setup: the first is handled");

            m_scheduler.PostEvent(m_script.ItemId, Damage(), noDefer: true);
            Work();

            Assert.That(m_ended, Is.EqualTo(2), "the second was dropped by the floor, and reported");
        }

        [Test]
        public void UnloadingAScriptEndsTheRunningEventAndTheQueuedOnes()
        {
            m_script.ScriptState.RunState = RuntimeState.Status.Running;
            m_script.ScriptState.RunningEvent = Damage();
            m_script.ScriptState.QueueEvent(Damage());
            m_script.ScriptState.QueueEvent(Damage(SupportedEventList.Events.FINAL_DAMAGE));

            m_scheduler.DoUnload(m_script.ItemId, null);

            Assert.That(m_ended, Is.EqualTo(3));
        }

        [Test]
        public void ResettingAScriptEndsTheEventsItHadQueued()
        {
            m_script.ScriptState.RunState = RuntimeState.Status.Running;
            m_script.ScriptState.QueueEvent(Damage());

            m_scheduler.ResetNow(m_script.ItemId);

            Assert.That(m_ended, Is.EqualTo(1));
        }

        [Test]
        public void AnEventWithNoCallbackIsNotTheSchedulersTrouble()
        {
            m_scheduler.PostEvent(m_script.ItemId, new PostedEvent { EventType = SupportedEventList.Events.ON_DAMAGE, Args = new object[] { 1 }, DetectVars = new DetectVariables[0] }, noDefer: true);

            Assert.DoesNotThrow(() => Work());
            Assert.That(m_ended, Is.EqualTo(0));
        }

        [Test]
        public void ACallbackThatThrowsDoesNotStopTheSchedulerOrTheScript()
        {
            PostedEvent evt = Damage();
            evt.Ended = () => throw new InvalidOperationException("the region's");
            m_scheduler.PostEvent(m_script.ItemId, evt, noDefer: true);
            m_scheduler.PostEvent(m_script.ItemId, Damage(), noDefer: true);

            Assert.DoesNotThrow(() => Work());
            Assert.That(m_ended, Is.EqualTo(1), "the next event still ran and was reported");
        }
    }
}
