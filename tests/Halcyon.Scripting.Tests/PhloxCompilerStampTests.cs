using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The Phlox compiler stamp (ADR 0047 point 3, question 2): the compile cache is keyed by the compiler-output version and every saved script state carries it. A state captured under another
    /// version is not used (the script starts as a new one: its state entry runs, its globals are the script's initial values); a state with no version (0, saved before the stamp) counts as
    /// version 1. <see cref="PhloxCompilerOutputGoldenTests"/> is what makes the constant impossible to forget.
    /// </summary>
    [TestFixture]
    public class PhloxCompilerStampTests
    {
        private const string Counter = "integer n; default { state_entry() { n = n + 10; } }";

        /// <summary>Halcyon.Framework registers its protobuf surrogates when it loads and cannot once a serializer exists: load it (through the constants that read its data directory) before any state is serialised.</summary>
        [OneTimeSetUp]
        public void LoadTheFrameworkFirst()
        {
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(PhloxConstants).TypeHandle);
        }

        private sealed class Listener : ILSLListener
        {
            private int _errors;
            public void Info(string message) { }
            public void Error(string message) { _errors++; }
            public bool HasErrors() { return _errors > 0; }
            public void CompilationFinished() { }
        }

        private static CompiledScript Compile(string text)
        {
            CompiledScript script = new Halcyon.Phlox.Glue.CompilerFrontend(new Listener(), true).Compile(text);
            Assert.That(script, Is.Not.Null, "the test script compiles");
            script.AssetId = UUID.Random();
            return script;
        }

        /// <summary>A new script as <c>ExecutionScheduler.FinishedLoading</c> starts one that has no state: running, with its state entry about to run.</summary>
        private static Interpreter StartFresh(CompiledScript script)
        {
            Interpreter interpreter = new Interpreter(script, null);
            interpreter.ScriptState.RunState = RuntimeState.Status.Running;
            RunToIdle(interpreter); // the global initialisers, from instruction 0
            EventInfo entry = script.StateEvents[0].Single(e => e.EventType == (int)SupportedEventList.Events.STATE_ENTRY);
            interpreter.ScriptState.DoEvent(entry, new PostedEvent { EventType = SupportedEventList.Events.STATE_ENTRY, Args = new object[0] }, new object[0]);
            return interpreter;
        }

        private static void RunToIdle(Interpreter interpreter)
        {
            for (int ticks = 0; interpreter.ScriptState.RunState == RuntimeState.Status.Running && ticks < 100000; ticks++)
                interpreter.Tick();
        }

        /// <summary>The state the script saved after it ran its state entry once, with its counter set to 99 (so a restore and a fresh start can be told apart). <paramref name="stamp"/> null is the call that does not stamp.</summary>
        private static SerializedRuntimeState Serialized(CompiledScript script, int? stamp)
        {
            Interpreter first = StartFresh(script);
            RunToIdle(first);
            first.ScriptState.Globals[0] = 99;

            return stamp.HasValue
                ? SerializedRuntimeState.FromRuntimeState(first.ScriptState, stamp.Value)
                : SerializedRuntimeState.FromRuntimeState(first.ScriptState);
        }

        private static byte[] Bytes(SerializedRuntimeState serialized)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, serialized);
                return stream.ToArray();
            }
        }

        private static byte[] SavedBytes(CompiledScript script, int? stamp)
        {
            return Bytes(Serialized(script, stamp));
        }

        private static RuntimeState Read(byte[] bytes)
        {
            return ProtoBuf.Serializer.Deserialize<SerializedRuntimeState>(new MemoryStream(bytes)).ToRuntimeState();
        }

        private static RuntimeState SavedState(CompiledScript script, int? stamp)
        {
            return Read(SavedBytes(script, stamp));
        }

        /// <summary>What the script's counter is after the loader's decision and a run of whatever the script has to do.</summary>
        private static int CounterAfterLoad(CompiledScript script, RuntimeState saved, int currentVersion)
        {
            RuntimeState accepted = ScriptLoader.AcceptState(script, saved, UUID.Random(), currentVersion);
            // As ExecutionScheduler.FinishedLoading builds it: no accepted state is a new interpreter.
            Interpreter interpreter = accepted == null ? StartFresh(script) : new Interpreter(script, accepted, null);
            RunToIdle(interpreter);
            return (int)interpreter.ScriptState.Globals[0];
        }

        // ---- a state of the current version, and of no version, is restored ------------------------------------------------------------

        [Test]
        public void AStateOfTheCurrentVersionIsRestoredAndTheScriptDoesNotStartOver()
        {
            CompiledScript script = Compile(Counter);
            RuntimeState saved = SavedState(script, PhloxConstants.CompilerOutputVersion);

            Assert.That(saved.CompilerOutputVersion, Is.EqualTo(PhloxConstants.CompilerOutputVersion), "the stamp survives the protobuf round trip");
            Assert.That(ScriptLoader.AcceptState(script, saved, UUID.Random()), Is.SameAs(saved));
            Assert.That(CounterAfterLoad(script, saved, PhloxConstants.CompilerOutputVersion), Is.EqualTo(99), "restored: the saved counter, and no new state entry");
        }

        [Test]
        public void AStateWithNoVersionWasSavedBeforeTheStampAndIsRestoredAsVersionOne()
        {
            // An unstamped state (version 0) writes no field 22 at all: these are the bytes a build before the stamp wrote. A stamped one is three bytes longer (the tag B0 01 and the value).
            CompiledScript script = Compile(Counter);
            // Both layouts are written from one capture: a capture carries the script's running time and the clock, and a second capture of the same script can be a few bytes longer for those alone (a millisecond passing makes the running time non-zero, and a non-zero one is six bytes longer).
            SerializedRuntimeState capture = Serialized(script, 0);
            byte[] oldLayout = Bytes(capture);
            capture.CompilerOutputVersion = 1;
            Assert.That(Bytes(capture).Length, Is.EqualTo(oldLayout.Length + 3), "the stamp is an additive optional field that is absent when 0");

            RuntimeState saved = Read(oldLayout);

            Assert.That(saved.CompilerOutputVersion, Is.EqualTo(0));
            Assert.That(ScriptLoader.AcceptState(script, saved, UUID.Random(), 1), Is.SameAs(saved), "version 0 is compatible with version 1");
            Assert.That(CounterAfterLoad(script, Read(oldLayout), 1), Is.EqualTo(99), "restored, not started over");
            Assert.That(PhloxConstants.CompilerOutputVersion, Is.GreaterThan(1), "the stamp has been bumped since: the next tests say what happens to version 0 now");
        }

        // ---- a state of another version starts the script fresh ----------------------------------------------------------------------

        [Test]
        public void AStateOfAnotherVersionIsDroppedAndTheScriptStartsFreshAndRuns()
        {
            CompiledScript script = Compile(Counter);
            RuntimeState savedByANewerCompiler = SavedState(script, PhloxConstants.CompilerOutputVersion + 1);
            RuntimeState savedByAnOlderOne = SavedState(script, PhloxConstants.CompilerOutputVersion + 40);

            Assert.That(ScriptLoader.AcceptState(script, savedByANewerCompiler, UUID.Random()), Is.Null);
            Assert.That(ScriptLoader.AcceptState(script, savedByAnOlderOne, UUID.Random()), Is.Null);
            Assert.That(CounterAfterLoad(script, savedByANewerCompiler, PhloxConstants.CompilerOutputVersion), Is.EqualTo(10),
                "fresh: the globals are the script's own and the state entry ran once, not the saved 99");
        }

        [Test]
        public void ABumpedStampDropsTheStatesOfEveryEarlierVersionIncludingNoVersion()
        {
            CompiledScript script = Compile(Counter);

            Assert.That(ScriptLoader.AcceptState(script, SavedState(script, null), UUID.Random(), 2), Is.Null, "no version is version 1");
            Assert.That(ScriptLoader.AcceptState(script, SavedState(script, 1), UUID.Random(), 2), Is.Null);
            Assert.That(ScriptLoader.AcceptState(script, SavedState(script, 2), UUID.Random(), 2), Is.Not.Null);
            Assert.That(ScriptLoader.AcceptState(script, SavedState(script, 3), UUID.Random(), 2), Is.Null, "a state of a newer compiler (a rolled-back region) is dropped as well");
        }

        [Test]
        public void ADroppedStateIsOneDebugLineForTheScriptAndNoException()
        {
            CompiledScript script = Compile(Counter);
            RuntimeState saved = SavedState(script, 7);
            UUID item = UUID.Random();
            Hierarchy repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(ScriptLoader).Assembly);
            MemoryAppender appender = new MemoryAppender();
            Level previous = repository.Root.Level;
            appender.ActivateOptions();
            repository.Root.AddAppender(appender);
            repository.Root.Level = Level.All;
            repository.Configured = true;
            try
            {
                RuntimeState result = null;
                Assert.DoesNotThrow(() => result = ScriptLoader.AcceptState(script, saved, item));
                Assert.That(result, Is.Null);

                LoggingEvent[] events = appender.GetEvents().Where(e => e.RenderedMessage.Contains(item.ToString())).ToArray();
                Assert.That(events, Has.Length.EqualTo(1));
                Assert.That(events[0].Level, Is.EqualTo(Level.Debug));
                Assert.That(events[0].RenderedMessage, Does.Contain("compiler").And.Contain("7").And.Contain("starts as a new one"));
            }
            finally
            {
                repository.Root.RemoveAppender(appender);
                repository.Root.Level = previous;
            }
        }

        [Test]
        public void AStateOfAnotherVersionIsDroppedBeforeAnyOtherCheckSoNothingInItIsTrusted()
        {
            // A state that would also fail the bounds check is dropped for its version, and a null state is still no state.
            CompiledScript script = Compile(Counter);
            RuntimeState outsideTheCode = new RuntimeState(1) { IP = 1_000_000, CompilerOutputVersion = 9 };

            Assert.That(ScriptLoader.AcceptState(script, outsideTheCode, UUID.Random()), Is.Null);
            Assert.That(ScriptLoader.AcceptState(script, null, UUID.Random()), Is.Null);
        }

        // ---- the version is in the cache's key ---------------------------------------------------------------------------------------------

        [Test]
        public void TheCompileCacheDirectoryDiffersPerVersionAndTheLoaderUsesTheCurrentOne()
        {
            string root = Path.Combine("data", "cache");

            Assert.That(PhloxConstants.CompileCacheDirFor(root, 1), Is.Not.EqualTo(PhloxConstants.CompileCacheDirFor(root, 2)));
            Assert.That(PhloxConstants.CompileCacheDirFor(root, 1), Is.EqualTo(PhloxConstants.CompileCacheDirFor(root, 1)));
            Assert.That(PhloxConstants.CompileCacheDirFor(root, 2), Does.StartWith(root));
            Assert.That(PhloxConstants.COMPILE_CACHE_DIR, Does.EndWith(Path.Combine("ScriptEngines", "Phlox", "cache", "v" + PhloxConstants.CompilerOutputVersion)),
                "an entry made by another compiler is in another directory and is never found");
        }

        // ---- every save stamps the state -------------------------------------------------------------------------------------------------

        [Test]
        public void EverySaveOfAStateInTheEngineCarriesTheStamp()
        {
            // The places that turn a running script's state into a saved one (the scheduler's request, the shutdown save). A call that forgot the stamp would write version 0, which a later
            // bump would drop for a script that is in fact current: so every call in this assembly passes the constant.
            string sourceRoot = Path.GetFullPath(Path.Combine(SourceDirectory(), "..", "..", "src", "Halcyon.Scripting"));
            List<string> calls = new List<string>();
            foreach (string file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
            {
                string text = File.ReadAllText(file);
                foreach (Match call in Regex.Matches(text, @"SerializedRuntimeState\.FromRuntimeState\([^;]*;"))
                    calls.Add(Path.GetFileName(file) + ": " + call.Value);
            }

            Assert.That(calls, Is.Not.Empty);
            Assert.That(calls.Where(c => !c.Contains("PhloxConstants.CompilerOutputVersion")), Is.Empty, "a save of a script state that does not carry the compiler-output version");
        }

        private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path);
    }
}
