using System;
using System.Collections.Generic;
using System.IO;
using Halcyon.Framework;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// A saved state that travels in the object (an attachment, a rez from inventory, a crossing: <see cref="ScriptStateSource.PrimData"/>) leaves the prim only when the script it belongs to has
    /// started. The loader reads the state early (its version says which compiled program to start on), so a script that never starts (its asset is missing or is not a script, it does not
    /// compile, the scheduler hand-off throws) must leave the state on the prim, to be written out with the object. The real loader and the real state manager are driven; only the asset
    /// service and the scheduler are stood in for.
    /// </summary>
    [TestFixture]
    public class ScriptLoaderPrimStateTests
    {
        private const string Good = "default { state_entry() { } }";
        private const string Broken = "default { state_entry( { } }";

        private sealed class Loader : ScriptLoader
        {
            public readonly Dictionary<UUID, UUID> AssetOf = new Dictionary<UUID, UUID>();
            public readonly List<Started> StartedScripts = new List<Started>();
            public bool FinishThrows;

            public Loader(string cacheRoot) : base(null, null, () => { }, null, cacheRoot) { }

            internal override UUID FindAssetId(LoadUnloadRequest lrq) { return AssetOf[lrq.ItemId]; }

            internal override void FinishLoading(LoadUnloadRequest lrq, CompiledScript script, RuntimeState state)
            {
                if (FinishThrows) throw new InvalidOperationException("the scheduler is gone");
                StartedScripts.Add(new Started { Item = lrq.ItemId, Script = script, State = state });
            }

            internal override bool SubmitAssetLoadRequest(LoadUnloadRequest lrq)
            {
                AddAssetWait(AssetOf[lrq.ItemId], lrq);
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
        private StateManager _states;

        [OneTimeSetUp]
        public void LoadTheFrameworkFirst()
        {
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(PhloxConstants).TypeHandle);
        }

        [SetUp]
        public void SetUp()
        {
            _root = TestTemp.NewDirectory("script-cache");
            _loader = new Loader(_root);
            _states = new StateManager(null, TestTemp.NewDirectory("script-states"));
            _loader.StateManager = _states;
        }

        [TearDown]
        public void TearDown()
        {
            _states.Stop();
        }

        private static string Fixture(string folder, string file) => Path.Combine(AppContext.BaseDirectory, "CompiledV1", folder, file);

        private static CompiledScript V1Program(string name)
        {
            using (FileStream stream = File.OpenRead(Fixture("programs", name + ".plx")))
                return ProtoBuf.Serializer.Deserialize<SerializedScript>(stream).ToCompiledScript();
        }

        /// <summary>The bytes of the state as a prim carries it (what <c>SetSavedScriptStates</c> holds); stamped with another version when one is given.</summary>
        private static byte[] V1StateBytes(int? version = null)
        {
            byte[] bytes = File.ReadAllBytes(Fixture("states", "timer-counter.at4.state"));
            if (version == null)
                return bytes;
            SerializedRuntimeState state = ProtoBuf.Serializer.Deserialize<SerializedRuntimeState>(new MemoryStream(bytes));
            using (MemoryStream stream = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize(stream, SerializedRuntimeState.FromRuntimeState(state.ToRuntimeState(), version.Value));
                return stream.ToArray();
            }
        }

        private static CompiledScript CurrentProgram(UUID asset)
        {
            CompiledScript script = new CompilerFrontend(new Listener()).Compile(File.ReadAllText(Fixture("lsl", "timer-counter.lsl")));
            Assert.That(script, Is.Not.Null);
            script.AssetId = asset;
            script.CompilerOutputVersion = PhloxConstants.CompilerOutputVersion;
            return script;
        }

        private sealed class Listener : ILSLListener
        {
            public void Info(string message) { }
            public void Error(string message) { }
            public bool HasErrors() { return false; }
            public void CompilationFinished() { }
        }

        private string Cache(CompiledScript program, int version)
        {
            string directory = Path.Combine(_root, "v" + version, program.AssetId.ToString().Substring(0, 3));
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, program.AssetId + ".plx");
            using (FileStream stream = File.Create(path))
                ProtoBuf.Serializer.Serialize(stream, SerializedScript.FromCompiledScript(program));
            return path;
        }

        private LoadUnloadRequest Request(UUID item, UUID asset, byte[] stateOnPrim, out SceneObjectPart part)
        {
            part = SceneUtil.RandomSOP("Root", 1);
            new SceneObjectGroup(part);
            _loader.AssetOf[item] = asset;
            part.SetSavedScriptStates(new Dictionary<UUID, byte[]> { { item, stateOnPrim } });

            return new LoadUnloadRequest
            {
                RequestType = LoadUnloadRequest.LUType.Load,
                StateSource = ScriptStateSource.PrimData,
                OldItemId = item,
                CallbackParams = new LoadUnloadRequest.UnloadCallbackParams { Prim = part, ItemId = item },
            };
        }

        private static void AssertStillOnThePrim(SceneObjectPart part, UUID item, byte[] original)
        {
            Assert.That(part.HasSavedScriptStates, Is.True, "the state is still on the prim");
            Assert.That(part.TryExtractSavedScriptState(item, out byte[] kept), Is.True);
            Assert.That(kept, Is.EqualTo(original));
        }

        private void Run(LoadUnloadRequest request)
        {
            _loader.PostLoadUnloadRequest(request);
            _loader.DoWork();
        }

        /// <summary>The hand-off to the scheduler throws, and the exception reaches the caller of the loader's work as it always has.</summary>
        private void RunThrowing(LoadUnloadRequest request)
        {
            _loader.FinishThrows = true;
            Assert.Throws<InvalidOperationException>(() => Run(request));
        }

        private static AssetBase Script(string text)
        {
            return new AssetBase { Type = (sbyte)AssetType.LSLText, Data = System.Text.Encoding.UTF8.GetBytes(text) };
        }

        // ---- no-start exits keep the state on the prim ---------------------------------------------------------------------------------------

        [TestCase(1)]
        [TestCase(null)]
        public void WhenTheAssetIsMissingTheStateStaysOnThePrim(int? version)
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            byte[] state = V1StateBytes(version);
            Run(Request(item, asset, state, out SceneObjectPart part));

            _loader.AssetReceived(0, item, asset, null);
            _loader.DoWork();

            Assert.That(_loader.StartedScripts, Is.Empty);
            AssertStillOnThePrim(part, item, state);
        }

        [TestCase(1)]
        [TestCase(null)]
        public void WhenTheAssetIsNotAScriptTheStateStaysOnThePrim(int? version)
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            byte[] state = V1StateBytes(version);
            Run(Request(item, asset, state, out SceneObjectPart part));

            _loader.AssetReceived(0, item, asset, new AssetBase { Type = (sbyte)AssetType.Notecard, Data = new byte[] { 1 } });
            _loader.DoWork();

            Assert.That(_loader.StartedScripts, Is.Empty);
            AssertStillOnThePrim(part, item, state);
        }

        [TestCase(1)]
        [TestCase(null)]
        public void WhenTheScriptDoesNotCompileTheStateStaysOnThePrim(int? version)
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            byte[] state = V1StateBytes(version);
            Run(Request(item, asset, state, out SceneObjectPart part));

            _loader.AssetReceived(0, item, asset, Script(Broken));
            _loader.DoWork();

            Assert.That(_loader.StartedScripts, Is.Empty);
            AssertStillOnThePrim(part, item, state);
        }

        [Test]
        public void WhenTheSchedulerHandOffThrowsOnTheOlderProgramTheStateStaysOnThePrim()
        {
            CompiledScript program = V1Program("timer-counter");
            Cache(program, 1);
            byte[] state = V1StateBytes();
            UUID item = UUID.Random();

            RunThrowing(Request(item, program.AssetId, state, out SceneObjectPart part));

            AssertStillOnThePrim(part, item, state);
        }

        [Test]
        public void WhenTheSchedulerHandOffThrowsOnTheCurrentProgramTheStateStaysOnThePrim()
        {
            UUID asset = UUID.Random();
            Cache(CurrentProgram(asset), PhloxConstants.CompilerOutputVersion);
            byte[] state = V1StateBytes(PhloxConstants.CompilerOutputVersion);
            UUID item = UUID.Random();

            RunThrowing(Request(item, asset, state, out SceneObjectPart part));

            AssertStillOnThePrim(part, item, state);
        }

        [Test]
        public void AStateHeldByTheGroupTheOldWayStaysToo()
        {
            UUID item = UUID.Random(), asset = UUID.Random();
            byte[] state = V1StateBytes();
            LoadUnloadRequest request = Request(item, asset, state, out SceneObjectPart part);
            part.SetSavedScriptStates(null);
            part.ParentGroup.m_savedScriptState = new Dictionary<UUID, string> { { item, Convert.ToBase64String(state) } };
            Run(request);

            _loader.AssetReceived(0, item, asset, null);
            _loader.DoWork();

            Assert.That(part.ParentGroup.m_savedScriptState.ContainsKey(item), Is.True);
        }

        // ---- a start that succeeds uses the state once and only then takes it off the prim ---------------------------------------------------

        [Test]
        public void ASuccessfulStartOnTheOlderProgramRestoresTheStateAndRemovesItFromThePrim()
        {
            CompiledScript program = V1Program("timer-counter");
            Cache(program, 1);
            UUID item = UUID.Random();

            Run(Request(item, program.AssetId, V1StateBytes(), out SceneObjectPart part));

            Assert.That(_loader.StartedScripts, Has.Count.EqualTo(1));
            Assert.That(_loader.StartedScripts[0].State, Is.Not.Null, "restored");
            Assert.That(_loader.StartedScripts[0].Script.CompilerOutputVersion, Is.EqualTo(1));
            Assert.That(part.HasSavedScriptStates, Is.False, "taken off the prim once the script started");
        }

        [Test]
        public void ASuccessfulStartOnTheCurrentProgramRemovesTheStateFromThePrim()
        {
            UUID asset = UUID.Random();
            Cache(CurrentProgram(asset), PhloxConstants.CompilerOutputVersion);
            UUID item = UUID.Random();

            Run(Request(item, asset, V1StateBytes(PhloxConstants.CompilerOutputVersion), out SceneObjectPart part));

            Assert.That(_loader.StartedScripts, Has.Count.EqualTo(1));
            Assert.That(_loader.StartedScripts[0].Script.CompilerOutputVersion, Is.EqualTo(PhloxConstants.CompilerOutputVersion));
            Assert.That(part.HasSavedScriptStates, Is.False);
        }

        [Test]
        public void ADroppedStateStaysUntilTheScriptStartsNewAndIsThenRemoved()
        {
            // The older program is not there: the state is not used and the asset is fetched, the state still on the prim while it waits.
            UUID item = UUID.Random(), asset = UUID.Random();
            Run(Request(item, asset, V1StateBytes(), out SceneObjectPart part));
            Assert.That(part.HasSavedScriptStates, Is.True, "waiting for the asset");

            _loader.AssetReceived(0, item, asset, Script(Good));
            _loader.DoWork();

            Assert.That(_loader.StartedScripts, Has.Count.EqualTo(1));
            Assert.That(_loader.StartedScripts[0].State, Is.Null, "the script starts new");
            Assert.That(part.HasSavedScriptStates, Is.False);
        }

        // ---- the registration of an older program ----------------------------------------------------------------------------------------

        [Test]
        public void AnOlderProgramWhoseSchedulerHandOffThrowsIsNotLeftRegistered()
        {
            CompiledScript program = V1Program("timer-counter");
            Cache(program, 1);

            RunThrowing(Request(UUID.Random(), program.AssetId, V1StateBytes(), out SceneObjectPart part));

            Assert.That(_loader.ReferenceCount(program.AssetId, 1), Is.EqualTo(0), "no entry for a script that never started");
        }

        [Test]
        public void ASharedOlderProgramKeepsItsCountWhenTheHandOffOfAnotherInstanceThrows()
        {
            CompiledScript program = V1Program("timer-counter");
            Cache(program, 1);
            Run(Request(UUID.Random(), program.AssetId, V1StateBytes(), out SceneObjectPart first));
            Assert.That(_loader.ReferenceCount(program.AssetId, 1), Is.EqualTo(1));

            RunThrowing(Request(UUID.Random(), program.AssetId, V1StateBytes(), out SceneObjectPart second));

            Assert.That(_loader.ReferenceCount(program.AssetId, 1), Is.EqualTo(1), "the instance that never started holds no count");
        }

        [Test]
        public void AnOlderProgramThatStartsIsRegisteredOnce()
        {
            CompiledScript program = V1Program("timer-counter");
            Cache(program, 1);

            Run(Request(UUID.Random(), program.AssetId, V1StateBytes(), out SceneObjectPart part));

            Assert.That(_loader.ReferenceCount(program.AssetId, 1), Is.EqualTo(1));
        }
    }
}
