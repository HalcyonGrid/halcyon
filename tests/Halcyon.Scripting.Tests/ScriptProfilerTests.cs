using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using InWorldz.Testing;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.FrameworkTests;

using MCompilerFrontend = Halcyon.Phlox.Glue.CompilerFrontend;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// llScriptProfiler and llGetSPMaxMemory (HalcyonGrid/phlox#8, brief 23 item 3), run through the real VM, shim and
    /// LSLSystemAPI. The numbers are Phlox's own memory accounting (MemoryInfo), not Mono's; the tests check the rule (zero
    /// before profiling, a peak while it is on, kept after it stops, not changed by what happens after), never a size in bytes.
    /// </summary>
    [TestFixture]
    public class ScriptProfilerTests
    {
        private Scene world;
        private MockScriptEngine engine;

        [SetUp]
        public void Setup()
        {
            var configSource = new ConfigSource();
            configSource.AddConfig("InWorldz.Phlox");
            world = SceneHelper.CreateScene(9005, 1000, 1000);
            engine = new MockScriptEngine(world, configSource);
        }

        [TearDown]
        public void Teardown()
        {
            SceneHelper.TearDownScene(world);
        }

        private sealed class Errors : ILSLListener
        {
            public readonly List<string> Messages = new List<string>();
            public void Info(string message) { }
            public void Error(string message) { Messages.Add(message); }
            public bool HasErrors() { return Messages.Count > 0; }
            public void CompilationFinished() { }
        }

        private Interpreter Load(string source)
        {
            var errors = new Errors();
            CompiledScript script = new MCompilerFrontend(errors).Compile(source);
            Assert.That(script, Is.Not.Null, string.Join("; ", errors.Messages));

            var sop = SceneUtil.RandomSOP("Root", 1);
            new SceneObjectGroup(sop);
            var api = new LSLSystemAPI(engine, sop, 0, UUID.Zero);
            var shim = new SyscallShim(call => { });
            shim.SystemAPI = api;
            var interpreter = new Interpreter(script, shim);
            shim.Interpreter = interpreter;
            api.Script = interpreter;
            return interpreter;
        }

        // Runs state_entry to its end, with the globals left as the script set them.
        private static void RunStateEntry(Interpreter interpreter)
        {
            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running)
                interpreter.Tick();   // the global initialisers

            EventInfo entry = interpreter.Script.FindEvent(interpreter.ScriptState.LSLState, (int)SupportedEventList.Events.STATE_ENTRY);
            interpreter.ScriptState.DoEvent(entry, new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0] }, new object[0]);
            int guard = 0;
            while (interpreter.ScriptState.RunState == RuntimeState.Status.Running)
            {
                interpreter.Tick();
                Assert.That(++guard, Is.LessThan(100000), "the script did not finish");
            }
        }

        private const string Script = @"
integer gBefore; integer gAtStart; integer gAfterAlloc; integer gAfterStop; integer gAfterMore;
default
{
    state_entry()
    {
        gBefore = llGetSPMaxMemory();
        llScriptProfiler(PROFILE_SCRIPT_MEMORY);
        gAtStart = llGetSPMaxMemory();
        list a = [1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40];
        gAfterAlloc = llGetSPMaxMemory();
        llScriptProfiler(PROFILE_NONE);
        list b = [1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40,
                  1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40];
        gAfterStop = llGetSPMaxMemory();
    }
}";

        [Test]
        public void TheFunctionsCompileWithTheirSignaturesAndTheConstantsExist()
        {
            var errors = new Errors();
            Assert.That(new MCompilerFrontend(errors).Compile(
                "default { state_entry() { llScriptProfiler(PROFILE_NONE); llScriptProfiler(PROFILE_SCRIPT_MEMORY); integer peak = llGetSPMaxMemory(); } }"),
                Is.Not.Null, string.Join("; ", errors.Messages));
            Assert.That(new MCompilerFrontend(new Errors()).Compile("default { state_entry() { string s = llGetSPMaxMemory(); } }"), Is.Null);
        }

        [Test]
        public void ThePeakIsZeroBeforeProfilingStartsAtTheCurrentUseThenRisesAndIsKeptAfterItStops()
        {
            Interpreter interpreter = Load(Script);
            RunStateEntry(interpreter);
            object[] g = interpreter.ScriptState.Globals;

            Assert.That(g[0], Is.EqualTo(0), "before profiling");
            Assert.That((int)g[1], Is.GreaterThan(0), "profiling starts from what the script is using now");
            Assert.That((int)g[2], Is.GreaterThan((int)g[1]), "the allocation raised the peak");
            Assert.That(g[3], Is.EqualTo(g[2]), "PROFILE_NONE stopped recording: the later, larger allocation is not in it");
            Assert.That(interpreter.ScriptState.MemInfo.MemoryUsed, Is.GreaterThan(0));
        }

        [Test]
        public void ProfilingNeverChangesWhatTheScriptComputesOrUses()
        {
            Interpreter plain = Load("integer x; default { state_entry() { llScriptProfiler(PROFILE_NONE); list a = [1,2,3,4,5,6,7,8,9,10]; x = llGetListLength(a); } }");
            Interpreter profiled = Load("integer x; default { state_entry() { llScriptProfiler(PROFILE_SCRIPT_MEMORY); list a = [1,2,3,4,5,6,7,8,9,10]; x = llGetListLength(a); } }");
            RunStateEntry(plain);
            RunStateEntry(profiled);

            Assert.That(profiled.ScriptState.Globals[0], Is.EqualTo(plain.ScriptState.Globals[0]));
            Assert.That(profiled.ScriptState.MemInfo.MemoryUsed, Is.EqualTo(plain.ScriptState.MemInfo.MemoryUsed));
        }

        [Test]
        public void AResetClearsTheProfile()
        {
            Interpreter interpreter = Load(Script);
            RunStateEntry(interpreter);
            Assert.That(interpreter.ScriptState.MemInfo.PeakMemory, Is.GreaterThan(0));

            interpreter.ScriptState.Reset();   // what Interpreter.Reset does first (the API's own reset needs a scene)

            Assert.That(interpreter.ScriptState.MemInfo.Profiling, Is.False);
            Assert.That(interpreter.ScriptState.MemInfo.PeakMemory, Is.EqualTo(0));
        }

        [Test]
        public void TheProfileIsNotPartOfTheSavedState()
        {
            Interpreter interpreter = Load(Script);
            RunStateEntry(interpreter);
            interpreter.ScriptState.MemInfo.StartProfiling();

            using (var ms = new System.IO.MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(ms, interpreter.ScriptState.MemInfo);
                ms.Position = 0;
                MemoryInfo restored = ProtoBuf.Serializer.Deserialize<MemoryInfo>(ms);

                Assert.That(restored.MemoryUsed, Is.EqualTo(interpreter.ScriptState.MemInfo.MemoryUsed));
                Assert.That(restored.Profiling, Is.False);
                Assert.That(restored.PeakMemory, Is.EqualTo(0));
            }
        }

        [Test]
        public void AnyFlagWithoutTheMemoryBitStopsProfiling()
        {
            Interpreter interpreter = Load("default { state_entry() { llScriptProfiler(PROFILE_SCRIPT_MEMORY); llScriptProfiler(2); } }");
            RunStateEntry(interpreter);

            Assert.That(interpreter.ScriptState.MemInfo.Profiling, Is.False);
        }

        [Test]
        public void LlSetMemoryLimitCompilesAndDoesNoHarm()
        {
            Interpreter interpreter = Load("integer gOk; integer gLimit; default { state_entry() { gOk = llSetMemoryLimit(65536); gLimit = llGetMemoryLimit(); } }");
            RunStateEntry(interpreter);

            Assert.That(interpreter.ScriptState.Globals[1], Is.GreaterThan(0), "the limit is reported");
            Assert.That(interpreter.ScriptState.RunState, Is.Not.EqualTo(RuntimeState.Status.Running));
        }
    }
}
