using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Tests.Harness;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// A saved script state keeps running on the compiled program it was saved on (ADR 0047, amendment 2026-11-24). The real script loader is driven over a compile cache in a directory of the
    /// test's own; the programs and the saved states are the ones of the version-1 compiler and VM (<c>CompiledV1</c> in the Phlox tests): a state is restored onto its own version's program, found
    /// in <c>v1</c> or in the flat directory a 0.9.x install holds, and the script finishes what the version-1 build did. What the loader may not do is just as much a part of the rule: it never
    /// compiles to fit a state, never restores a state onto another version's program, and keeps an old-version instance and a current one of the same asset apart.
    /// </summary>
    [TestFixture]
    public class ScriptLoaderOlderProgramTests
    {
        private sealed class Loader : ScriptLoader
        {
            public readonly Dictionary<UUID, UUID> AssetOf = new Dictionary<UUID, UUID>();
            public readonly Dictionary<UUID, RuntimeState> States = new Dictionary<UUID, RuntimeState>();
            public readonly List<Started> StartedScripts = new List<Started>();
            public readonly List<UUID> AssetRequests = new List<UUID>();

            public Loader(string cacheRoot) : base(null, null, () => { }, null, cacheRoot) { }

            internal override UUID FindAssetId(LoadUnloadRequest lrq) { return AssetOf[lrq.ItemId]; }

            internal override RuntimeState TryLoadState(LoadUnloadRequest loadRequest)
            {
                return States.TryGetValue(loadRequest.ItemId, out RuntimeState state) ? state : null;
            }

            internal override void FinishLoading(LoadUnloadRequest lrq, CompiledScript script, RuntimeState state)
            {
                StartedScripts.Add(new Started { Item = lrq.ItemId, Script = script, State = state });
            }

            /// <summary>The scheduler is not there: a reload's unload of the old instance is only noted.</summary>
            internal override bool PerformUnloadRequest(LoadUnloadRequest unloadReq) { return true; }

            internal override bool SubmitAssetLoadRequest(LoadUnloadRequest lrq)
            {
                AssetRequests.Add(AssetOf[lrq.ItemId]);
                return true;
            }
        }

        private sealed class Started
        {
            public UUID Item;
            public CompiledScript Script;
            public RuntimeState State;
        }

        private string _root;
        private Loader _loader;

        [OneTimeSetUp]
        public void LoadTheFrameworkFirst()
        {
            // Halcyon.Framework registers its protobuf surrogates when it loads and cannot once a serializer exists.
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(PhloxConstants).TypeHandle);
        }

        [SetUp]
        public void SetUp()
        {
            _root = TestTemp.NewDirectory("script-cache");
            _loader = new Loader(_root);
        }

        private static string Fixture(string folder, string file) => Path.Combine(AppContext.BaseDirectory, "CompiledV1", folder, file);

        private static CompiledScript V1Program(string name)
        {
            using (FileStream stream = File.OpenRead(Fixture("programs", name + ".plx")))
                return ProtoBuf.Serializer.Deserialize<SerializedScript>(stream).ToCompiledScript();
        }

        private static RuntimeState V1State(string file)
        {
            using (FileStream stream = File.OpenRead(Fixture("states", file)))
                return ProtoBuf.Serializer.Deserialize<SerializedRuntimeState>(stream).ToRuntimeState();
        }

        /// <summary>A program of the current compiler (what a fresh compile would give), under the asset id the test names.</summary>
        private static CompiledScript CurrentProgram(UUID asset)
        {
            CompiledScript script = new CompilerFrontend(new Listener()).Compile(File.ReadAllText(Fixture("lsl", "timer-counter.lsl")));
            Assert.That(script, Is.Not.Null);
            script.AssetId = asset;
            return script;
        }

        private sealed class Listener : ILSLListener
        {
            public void Info(string message) { }
            public void Error(string message) { }
            public bool HasErrors() { return false; }
            public void CompilationFinished() { }
        }

        /// <summary>Writes the program where a compile cache holds it: <c>v&lt;version&gt;/&lt;prefix&gt;/&lt;asset&gt;.plx</c>, or the flat <c>&lt;prefix&gt;/&lt;asset&gt;.plx</c> of a build from before the cache was keyed.</summary>
        private string Cache(CompiledScript program, int version, bool flat = false)
        {
            string directory = flat ? _root : Path.Combine(_root, "v" + version);
            directory = Path.Combine(directory, program.AssetId.ToString().Substring(0, 3));
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, program.AssetId + ".plx");
            using (FileStream stream = File.Create(path))
                ProtoBuf.Serializer.Serialize(stream, SerializedScript.FromCompiledScript(program));
            return path;
        }

        private LoadUnloadRequest Request(UUID item, UUID asset, RuntimeState state, LoadUnloadRequest.LUType type = LoadUnloadRequest.LUType.Load)
        {
            SceneObjectPart part = SceneUtil.RandomSOP("Root", 1);
            new SceneObjectGroup(part);
            _loader.AssetOf[item] = asset;
            if (state != null)
                _loader.States[item] = state;

            return new LoadUnloadRequest
            {
                RequestType = type,
                StateSource = ScriptStateSource.RegionLocalDisk,
                CallbackParams = new LoadUnloadRequest.UnloadCallbackParams { Prim = part, ItemId = item },
            };
        }

        private Started Load(UUID item, UUID asset, RuntimeState state)
        {
            _loader.PostLoadUnloadRequest(Request(item, asset, state));
            Assert.That(_loader.DoWork().WorkWasDone, Is.True);
            return _loader.StartedScripts.LastOrDefault(s => s.Item == item);
        }

        // ---- every recorded state restores and finishes as the version-1 build did -----------------------------------------------------------

        public static IEnumerable<string> RecordedStates()
        {
            return Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "CompiledV1", "states"), "*.state").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        }

        [Test]
        public void AtLeastEightStatesAreRecorded()
        {
            Assert.That(RecordedStates().Count(), Is.GreaterThanOrEqualTo(8));
            Assert.That(RecordedStates().Select(s => s.Substring(0, s.IndexOf(".at", StringComparison.Ordinal))).Distinct().Count(), Is.GreaterThanOrEqualTo(8), "at least eight different programs");
        }

        [TestCaseSource(nameof(RecordedStates))]
        public void ASavedVersionOneStateRestoresOnItsProgramAndFinishesAsTheVersionOneBuildDid(string stateFile)
        {
            string name = stateFile.Substring(0, stateFile.IndexOf(".at", StringComparison.Ordinal));
            CompiledScript program = V1Program(name);
            // Half of them are found in v1, half in the flat directory of a 0.9.x install: the loader finds both.
            Cache(program, 1, flat: (stateFile.Length % 2) == 0);
            RuntimeState saved = V1State(stateFile);
            Assert.That(saved.CompilerOutputVersion, Is.EqualTo(1), "the fixture is a state of version 1");

            Started started = Load(UUID.Random(), program.AssetId, saved);

            Assert.That(started, Is.Not.Null, "the script was started");
            Assert.That(started.State, Is.SameAs(saved), "the state is restored, not dropped");
            Assert.That(started.Script.CompilerOutputVersion, Is.EqualTo(1), "on the program of version 1");
            Assert.That(started.Script.ByteCode, Is.EqualTo(program.ByteCode), "the very code it was saved on");

            string[] recorded = File.ReadAllText(Fixture("states", Path.ChangeExtension(stateFile, ".resume"))).Split('\n');
            string[] resume = recorded[0].Split(' ');
            int battery = int.Parse(resume[1].Substring("battery=".Length));
            int wakes = int.Parse(resume[2].Substring("wakes=".Length));
            Assert.That(started.State.RunState.ToString(), Is.EqualTo(resume[3].Substring("run=".Length)), "the script resumes where it was");

            ScriptRun run = ScriptRun.Restore(started.Script, started.State, battery, wakes);
            run.RunAll();

            Assert.That(string.Join("\n", run.Log) + "\n", Is.EqualTo(string.Join("\n", recorded.Skip(1))), "and does what the version-1 build did from there");
        }

        // ---- finding the program ---------------------------------------------------------------------------------------------------------------

        [Test]
        public void AStateIsRestoredOnTheProgramInTheVersionDirectory()
        {
            CompiledScript program = V1Program("timer-counter");
            Cache(program, 1);

            Started started = Load(UUID.Random(), program.AssetId, V1State("timer-counter.at4.state"));

            Assert.That(started.State, Is.Not.Null);
            Assert.That(started.Script.CompilerOutputVersion, Is.EqualTo(1));
            Assert.That(_loader.ReferenceCount(program.AssetId, 1), Is.EqualTo(1));
            Assert.That(_loader.AssetRequests, Is.Empty, "nothing was fetched or compiled");
        }

        [Test]
        public void AStateIsRestoredOnTheProgramInTheFlatDirectoryOfAVersionZeroPointNineInstall()
        {
            CompiledScript program = V1Program("timer-counter");
            string path = Cache(program, 1, flat: true);
            Assert.That(path, Does.Not.Contain(Path.DirectorySeparatorChar + "v1" + Path.DirectorySeparatorChar), "the setup: it is in the flat directory");

            Started started = Load(UUID.Random(), program.AssetId, V1State("timer-counter.at4.state"));

            Assert.That(started.State, Is.Not.Null);
            Assert.That(started.Script.CompilerOutputVersion, Is.EqualTo(1));
        }

        [Test]
        public void TheVersionDirectoryIsLookedInBeforeTheFlatOne()
        {
            CompiledScript keyed = V1Program("timer-counter");
            Cache(keyed, 1);
            CompiledScript flat = V1Program("timer-counter");
            flat.ByteCode = (byte[])flat.ByteCode.Clone();
            flat.ByteCode[flat.ByteCode.Length - 1] ^= 0xFF;
            Cache(flat, 1, flat: true);

            Started started = Load(UUID.Random(), keyed.AssetId, V1State("timer-counter.at4.state"));

            Assert.That(started.Script.ByteCode, Is.EqualTo(keyed.ByteCode));
        }

        [Test]
        public void AStateWithNoVersionWasSavedByAFlatCacheBuildAndIsVersionOne()
        {
            CompiledScript program = V1Program("timer-counter");
            Cache(program, 1, flat: true);
            RuntimeState unstamped = V1State("timer-counter.at4.state");
            unstamped.CompilerOutputVersion = 0;

            Started started = Load(UUID.Random(), program.AssetId, unstamped);

            Assert.That(started.State, Is.SameAs(unstamped));
            Assert.That(started.Script.CompilerOutputVersion, Is.EqualTo(1));
        }

        [Test]
        public void TheFlatDirectoryHoldsVersionOneAndNothingElse()
        {
            // A program in the flat directory is a version-1 program: a state of the current version never starts it.
            CompiledScript program = V1Program("timer-counter");
            Cache(program, 1, flat: true);
            RuntimeState current = V1State("timer-counter.at4.state");
            current.CompilerOutputVersion = PhloxConstants.CompilerOutputVersion;

            Started started = Load(UUID.Random(), program.AssetId, current);

            Assert.That(started, Is.Null.Or.Property("Script").Property("CompilerOutputVersion").EqualTo(PhloxConstants.CompilerOutputVersion));
            Assert.That(_loader.AssetRequests, Is.EqualTo(new[] { program.AssetId }), "the current program is not in the cache: the asset is fetched to be compiled");
        }

        // ---- what falls back to a restart --------------------------------------------------------------------------------------------------

        [Test]
        public void WithoutTheOldProgramTheStateIsDroppedAndTheScriptStartsNewOnTheCurrentCompilersProgramWithoutCompilingToFitTheState()
        {
            UUID asset = UUID.Random();
            CompiledScript current = CurrentProgram(asset);
            Cache(current, PhloxConstants.CompilerOutputVersion);

            Started started = Load(UUID.Random(), asset, V1State("timer-counter.at4.state"));

            Assert.That(started, Is.Not.Null);
            Assert.That(started.State, Is.Null, "the state was dropped: the script starts as a new one");
            Assert.That(started.Script.CompilerOutputVersion, Is.EqualTo(PhloxConstants.CompilerOutputVersion));
            Assert.That(_loader.ReferenceCount(asset, 1), Is.EqualTo(0));
        }

        [Test]
        public void WithoutTheOldProgramAndWithoutTheCurrentOneTheAssetIsFetchedToBeCompiledByTheCurrentCompilerAndTheStateIsNotKept()
        {
            UUID asset = UUID.Random();
            LoadUnloadRequest request = Request(UUID.Random(), asset, V1State("timer-counter.at4.state"));

            _loader.PostLoadUnloadRequest(request);
            _loader.DoWork();

            Assert.That(_loader.AssetRequests, Is.EqualTo(new[] { asset }));
            Assert.That(_loader.StartedScripts, Is.Empty, "nothing is started from the old state");
            Assert.That(request.LoadedState, Is.Null, "so that when the asset arrives and is compiled the script is a new one");
        }

        [Test]
        public void AStateThatDoesNotFitTheOldProgramIsDroppedAndTheOldProgramIsLeftUnloaded()
        {
            CompiledScript program = V1Program("timer-counter");
            Cache(program, 1);
            Cache(CurrentProgram(program.AssetId), PhloxConstants.CompilerOutputVersion);
            RuntimeState outsideTheCode = V1State("timer-counter.at4.state");
            outsideTheCode.IP = 1_000_000;

            Started started = Load(UUID.Random(), program.AssetId, outsideTheCode);

            Assert.That(started.State, Is.Null);
            Assert.That(started.Script.CompilerOutputVersion, Is.EqualTo(PhloxConstants.CompilerOutputVersion), "it starts new on the current program");
            Assert.That(_loader.ReferenceCount(program.AssetId, 1), Is.EqualTo(0), "the old program was not put in the tables for a state that was refused");
        }

        [Test]
        public void AStateOfANewerCompilerThanThisOneIsDroppedAsInADowngrade()
        {
            UUID asset = UUID.Random();
            Cache(CurrentProgram(asset), PhloxConstants.CompilerOutputVersion);
            RuntimeState newer = V1State("timer-counter.at4.state");
            newer.CompilerOutputVersion = PhloxConstants.CompilerOutputVersion + 1;

            Started started = Load(UUID.Random(), asset, newer);

            Assert.That(started.State, Is.Null);
            Assert.That(started.Script.CompilerOutputVersion, Is.EqualTo(PhloxConstants.CompilerOutputVersion));
        }

        [Test]
        public void AStateOlderThanTheOldestSupportedVersionIsDroppedEvenWhenItsProgramIsThere()
        {
            CompiledScript program = V1Program("timer-counter");
            Cache(program, 1);
            Cache(CurrentProgram(program.AssetId), PhloxConstants.CompilerOutputVersion);
            _loader.OldestSupportedVersion = 2;

            Started started = Load(UUID.Random(), program.AssetId, V1State("timer-counter.at4.state"));

            Assert.That(started.State, Is.Null);
            Assert.That(started.Script.CompilerOutputVersion, Is.EqualTo(PhloxConstants.CompilerOutputVersion));
            Assert.That(_loader.ReferenceCount(program.AssetId, 1), Is.EqualTo(0));
        }

        [Test]
        public void AnOldProgramThatDoesNotReadIsNoProgramAndNothingThrows()
        {
            CompiledScript program = V1Program("timer-counter");
            string path = Cache(program, 1);
            File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5 });
            Cache(CurrentProgram(program.AssetId), PhloxConstants.CompilerOutputVersion);

            Started started = null;
            Assert.DoesNotThrow(() => started = Load(UUID.Random(), program.AssetId, V1State("timer-counter.at4.state")));

            Assert.That(started.State, Is.Null);
            Assert.That(started.Script.CompilerOutputVersion, Is.EqualTo(PhloxConstants.CompilerOutputVersion));
        }

        [Test]
        public void ADroppedStateIsOneInfoLineWithTheItemTheVersionAndTheReason()
        {
            UUID asset = UUID.Random();
            Cache(CurrentProgram(asset), PhloxConstants.CompilerOutputVersion);
            UUID item = UUID.Random();
            log4net.Repository.Hierarchy.Hierarchy repository = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(ScriptLoader).Assembly);
            log4net.Appender.MemoryAppender appender = new log4net.Appender.MemoryAppender();
            log4net.Core.Level previous = repository.Root.Level;
            appender.ActivateOptions();
            repository.Root.AddAppender(appender);
            repository.Root.Level = log4net.Core.Level.All;
            repository.Configured = true;
            try
            {
                Load(item, asset, V1State("timer-counter.at4.state"));

                log4net.Core.LoggingEvent[] events = appender.GetEvents().Where(e => e.RenderedMessage.Contains(item.ToString()) && e.RenderedMessage.Contains("saved state")).ToArray();
                Assert.That(events, Has.Length.EqualTo(1));
                Assert.That(events[0].Level, Is.EqualTo(log4net.Core.Level.Info));
                Assert.That(events[0].RenderedMessage, Does.Contain("version 1").And.Contain("not in the cache").And.Contain("starts as a new one"));
            }
            finally
            {
                repository.Root.RemoveAppender(appender);
                repository.Root.Level = previous;
            }
        }

        // ---- the program is identified by its asset and its version -----------------------------------------------------------------------

        [Test]
        public void AnOldVersionInstanceAndACurrentVersionInstanceOfTheSameAssetRunAtOnce()
        {
            CompiledScript old = V1Program("timer-counter");
            Cache(old, 1);
            CompiledScript current = CurrentProgram(old.AssetId);
            Cache(current, PhloxConstants.CompilerOutputVersion);

            Started restored = Load(UUID.Random(), old.AssetId, V1State("timer-counter.at4.state"));
            Started fresh = Load(UUID.Random(), old.AssetId, null);

            Assert.That(restored.Script.CompilerOutputVersion, Is.EqualTo(1));
            Assert.That(fresh.Script.CompilerOutputVersion, Is.EqualTo(PhloxConstants.CompilerOutputVersion));
            Assert.That(fresh.Script, Is.Not.SameAs(restored.Script));
            Assert.That(restored.State, Is.Not.Null);
            Assert.That(fresh.State, Is.Null);
            Assert.That(_loader.ReferenceCount(old.AssetId, 1), Is.EqualTo(1));
            Assert.That(_loader.ReferenceCount(old.AssetId, PhloxConstants.CompilerOutputVersion), Is.EqualTo(1));

            // Releasing one leaves the other: the counts are per program.
            Assert.That(_loader.ReleaseProgram(restored.Script), Is.True);
            Assert.That(_loader.ReferenceCount(old.AssetId, 1), Is.EqualTo(0));
            Assert.That(_loader.ReferenceCount(old.AssetId, PhloxConstants.CompilerOutputVersion), Is.EqualTo(1));
        }

        [Test]
        public void TwoItemsOfTheSameAssetSavedOnVersionOneShareTheOneOldProgram()
        {
            CompiledScript old = V1Program("timer-counter");
            Cache(old, 1);

            Started first = Load(UUID.Random(), old.AssetId, V1State("timer-counter.at4.state"));
            Started second = Load(UUID.Random(), old.AssetId, V1State("timer-counter.at4.state"));

            Assert.That(second.Script, Is.SameAs(first.Script));
            Assert.That(_loader.ReferenceCount(old.AssetId, 1), Is.EqualTo(2));
            _loader.ReleaseProgram(first.Script);
            Assert.That(_loader.ReferenceCount(old.AssetId, 1), Is.EqualTo(1));
        }

        [Test]
        public void AnOldProgramThatWasUnloadedIsRecoveredForTheNextStateOfItsVersion()
        {
            CompiledScript old = V1Program("timer-counter");
            string path = Cache(old, 1);
            Started first = Load(UUID.Random(), old.AssetId, V1State("timer-counter.at4.state"));
            _loader.ReleaseProgram(first.Script);
            File.Delete(path);

            Started second = Load(UUID.Random(), old.AssetId, V1State("timer-counter.at4.state"));

            Assert.That(second.State, Is.Not.Null, "from memory, though the file is gone");
            Assert.That(second.Script, Is.SameAs(first.Script));
        }

        [Test]
        public void ANewScriptAndAReloadAreAlwaysTheCurrentCompilersProgramWhateverOldOnesAreCached()
        {
            CompiledScript old = V1Program("timer-counter");
            Cache(old, 1);
            Cache(old, 1, flat: true);
            Cache(CurrentProgram(old.AssetId), PhloxConstants.CompilerOutputVersion);

            Started fresh = Load(UUID.Random(), old.AssetId, null);

            Assert.That(fresh.Script.CompilerOutputVersion, Is.EqualTo(PhloxConstants.CompilerOutputVersion));
            Assert.That(fresh.State, Is.Null);

            // A reload (an edit of the script) has no saved state: it is the current program too. (It would unload the old instance first; the stand-in has none.)
            UUID item = UUID.Random();
            LoadUnloadRequest reload = Request(item, old.AssetId, null, LoadUnloadRequest.LUType.Reload);
            reload.StateSource = ScriptStateSource.None;
            _loader.PostLoadUnloadRequest(reload);
            _loader.DoWork();
            Started reloaded = _loader.StartedScripts.Last(s => s.Item == item);
            Assert.That(reloaded.Script.CompilerOutputVersion, Is.EqualTo(PhloxConstants.CompilerOutputVersion));
            Assert.That(reloaded.State, Is.Null);
        }

        [Test]
        public void ANewScriptWithNothingCachedIsFetchedToBeCompiledByTheCurrentCompiler()
        {
            UUID asset = UUID.Random();
            Cache(V1ProgramWithId("timer-counter", asset), 1);

            _loader.PostLoadUnloadRequest(Request(UUID.Random(), asset, null));
            _loader.DoWork();

            Assert.That(_loader.AssetRequests, Is.EqualTo(new[] { asset }), "an old program in the cache is never what a new script runs");
        }

        private static CompiledScript V1ProgramWithId(string name, UUID asset)
        {
            CompiledScript program = V1Program(name);
            program.AssetId = asset;
            return program;
        }
    }
}
