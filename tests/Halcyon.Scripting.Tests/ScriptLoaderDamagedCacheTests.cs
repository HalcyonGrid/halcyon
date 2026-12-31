using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Phlox.Glue;
using Halcyon.Phlox.Serialization;
using Halcyon.Phlox.Tests.Harness;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The compile cache holds what can be compiled again: a file of it that cannot be read (cut short, empty, held by another process) costs one compilation, and one script at
    /// the worst. The real script loader is driven over a cache in a directory of the test's own.
    /// </summary>
    [TestFixture]
    public class ScriptLoaderDamagedCacheTests
    {
        private const string Source = "integer n; default { state_entry() { n = 1; llSetTimerEvent(1.0); } timer() { n++; llOwnerSay((string)n); } }";

        private class Loader : ScriptLoader
        {
            public readonly Dictionary<UUID, UUID> AssetOf = new Dictionary<UUID, UUID>();
            public readonly List<UUID> Started = new List<UUID>();
            public readonly Dictionary<UUID, RuntimeState> States = new Dictionary<UUID, RuntimeState>();
            public readonly List<(CompiledScript Script, RuntimeState State)> Restored = new List<(CompiledScript, RuntimeState)>();
            public readonly List<UUID> AssetRequests = new List<UUID>();

            /// <summary>What the asset server holds as the text of every script.</summary>
            public string Text = Source;

            /// <summary>A write of the cache that is interrupted part of the way through.</summary>
            public bool InterruptWrites;

            public Loader(string cacheRoot) : base(null, null, () => { }, null, cacheRoot) { }

            internal override UUID FindAssetId(LoadUnloadRequest lrq) { return AssetOf[lrq.ItemId]; }

            internal override RuntimeState TryLoadState(LoadUnloadRequest loadRequest)
            {
                return States.TryGetValue(loadRequest.ItemId, out RuntimeState state) ? state : null;
            }

            internal override void FinishLoading(LoadUnloadRequest lrq, CompiledScript script, RuntimeState state)
            {
                Started.Add(lrq.ItemId);
                Restored.Add((script, state));
            }

            internal override bool SubmitAssetLoadRequest(LoadUnloadRequest lrq)
            {
                UUID asset = AssetOf[lrq.ItemId];
                AssetRequests.Add(asset);
                if (AddAssetWait(asset, lrq))
                    AssetReceived(0, lrq.ItemId, asset, new AssetBase { Type = (sbyte)AssetType.LSLText, Data = System.Text.Encoding.UTF8.GetBytes(Text) });
                return true;
            }

            internal override void WriteProgram(Stream file, SerializedScript script)
            {
                if (!InterruptWrites)
                {
                    base.WriteProgram(file, script);
                    return;
                }

                using (MemoryStream whole = new MemoryStream())
                {
                    base.WriteProgram(whole, script);
                    file.Write(whole.ToArray(), 0, (int)whole.Length / 2);
                }

                throw new IOException("there is not enough space on the disk");
            }

            public void Load(UUID item, UUID asset)
            {
                AssetOf[item] = asset;
                SceneObjectPart part = SceneUtil.RandomSOP("Root", 1);
                new SceneObjectGroup(part);
                PostLoadUnloadRequest(new LoadUnloadRequest
                {
                    RequestType = LoadUnloadRequest.LUType.Load,
                    StateSource = ScriptStateSource.RegionLocalDisk,
                    CallbackParams = new LoadUnloadRequest.UnloadCallbackParams { Prim = part, ItemId = item },
                });
                while (DoWork().WorkIsPending) { }
            }
        }

        private sealed class Listener : ILSLListener
        {
            public void Info(string message) { }
            public void Error(string message) { }
            public bool HasErrors() { return false; }
            public void CompilationFinished() { }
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

        private string PathOf(UUID asset, int version = PhloxConstants.CompilerOutputVersion)
        {
            return Path.Combine(_root, "v" + version, asset.ToString().Substring(0, 3), asset + ".plx");
        }

        /// <summary>Puts the sound compiled program of the asset in the cache and returns its bytes.</summary>
        private byte[] Cache(UUID asset)
        {
            CompiledScript script = new CompilerFrontend(new Listener()).Compile(Source);
            script.AssetId = asset;
            Directory.CreateDirectory(Path.GetDirectoryName(PathOf(asset)));
            using (FileStream stream = File.Create(PathOf(asset)))
                ProtoBuf.Serializer.Serialize(stream, SerializedScript.FromCompiledScript(script));
            return File.ReadAllBytes(PathOf(asset));
        }

        private static CompiledScript Read(string path)
        {
            using (FileStream stream = File.OpenRead(path))
                return ProtoBuf.Serializer.Deserialize<SerializedScript>(stream).ToCompiledScript();
        }

        /// <summary>A damaged script and a sound one: both start, and the damaged one's cache entry is sound again.</summary>
        private void BothStartAfter(Action<string> damage)
        {
            UUID damaged = UUID.Random(), sound = UUID.Random();
            Cache(damaged);
            Cache(sound);
            damage(PathOf(damaged));
            UUID first = UUID.Random(), second = UUID.Random();

            _loader.Load(first, damaged);
            _loader.Load(second, sound);

            Assert.That(_loader.Started, Is.EqualTo(new[] { first, second }));
            Assert.That(_loader.AssetRequests, Is.EqualTo(new[] { damaged }), "only the damaged one is compiled again");
            Assert.That(Read(PathOf(damaged)).AssetId, Is.EqualTo(damaged));
        }

        [Test]
        public void AFileCutToAHundredBytesIsCompiledAgain()
        {
            BothStartAfter(path => File.WriteAllBytes(path, File.ReadAllBytes(path).Take(100).ToArray()));
        }

        [Test]
        public void AnEmptyFileIsCompiledAgain()
        {
            BothStartAfter(path => File.WriteAllBytes(path, Array.Empty<byte>()));
        }

        [Test]
        public void AFileCutAtAnyByteIsNeverRunAsItIs()
        {
            UUID asset = UUID.Random();
            byte[] whole = Cache(asset);

            for (int length = 0; length < whole.Length; length++)
            {
                File.WriteAllBytes(PathOf(asset), whole.Take(length).ToArray());
                Loader loader = new Loader(_root);

                Assert.DoesNotThrow(() => loader.Load(UUID.Random(), asset), $"cut to {length} bytes");

                Assert.That(loader.AssetRequests, Is.EqualTo(new[] { asset }), $"cut to {length} of {whole.Length} bytes: compiled again");
                Assert.That(loader.Started, Has.Count.EqualTo(1), $"cut to {length} bytes");
            }
        }

        [Test]
        public void AFileHeldOpenByAnotherProcessIsCompiledAgainFromItsSource()
        {
            UUID held = UUID.Random(), sound = UUID.Random();
            Cache(held);
            Cache(sound);
            UUID first = UUID.Random(), second = UUID.Random();

            using (new FileStream(PathOf(held), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                _loader.Load(first, held);
                _loader.Load(second, sound);
            }

            Assert.That(_loader.Started, Is.EqualTo(new[] { first, second }));
            Assert.That(_loader.AssetRequests, Is.EqualTo(new[] { held }));
        }

        [Test]
        public void ADamagedFileUnderASavedStateIsCompiledOnceAndTheScriptGoesOnFromTheState()
        {
            UUID asset = UUID.Random(), item = UUID.Random();
            Cache(asset);
            ScriptRun before = ScriptRun.Start(Read(PathOf(asset)));
            while (!before.Log.Any(line => line.Contains("\"2\"")))
                Assert.That(before.Advance(), Is.True, "the setup: the timer counts");
            RuntimeState saved = before.Interpreter.ScriptState;
            saved.CompilerOutputVersion = PhloxConstants.CompilerOutputVersion;
            _loader.States[item] = saved;
            File.WriteAllBytes(PathOf(asset), Array.Empty<byte>());

            _loader.Load(item, asset);

            Assert.That(_loader.AssetRequests, Is.EqualTo(new[] { asset }), "compiled once");
            Assert.That(_loader.Restored, Has.Count.EqualTo(1));
            Assert.That(_loader.Restored[0].State, Is.SameAs(saved), "the state is restored, not dropped");
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(PathOf(asset))), Is.EqualTo(new[] { PathOf(asset) }));
            Assert.That(Read(PathOf(asset)).AssetId, Is.EqualTo(asset));

            ScriptRun after = ScriptRun.Restore(_loader.Restored[0].Script, _loader.Restored[0].State, before.BatteryPosition, before.Wakes);
            int lines = after.Log.Count;
            while (!after.Log.Skip(lines).Any(line => line.StartsWith("call llOwnerSay", StringComparison.Ordinal)))
                Assert.That(after.Advance(), Is.True);
            Assert.That(after.Log.Skip(lines).First(line => line.StartsWith("call llOwnerSay", StringComparison.Ordinal)), Does.Contain("\"3\""), "it counts on from where it was");
        }

        [Test]
        public void TheWarningNamesTheScriptAndTheFile()
        {
            UUID asset = UUID.Random(), item = UUID.Random();
            Cache(asset);
            File.WriteAllBytes(PathOf(asset), Array.Empty<byte>());
            var repository = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(ScriptLoader).Assembly);
            var appender = new log4net.Appender.MemoryAppender();
            log4net.Core.Level previous = repository.Root.Level;
            bool configured = repository.Configured;
            appender.ActivateOptions();
            repository.Root.AddAppender(appender);
            repository.Root.Level = log4net.Core.Level.All;
            repository.Configured = true;
            try
            {
                _loader.Load(item, asset);

                log4net.Core.LoggingEvent[] warnings = appender.GetEvents()
                    .Where(e => e.LoggerName == typeof(ScriptLoader).FullName && e.Level == log4net.Core.Level.Warn).ToArray();
                Assert.That(warnings, Has.Length.EqualTo(1));
                Assert.That(warnings[0].RenderedMessage, Does.Contain(asset.ToString()).And.Contain(item.ToString()).And.Contain(PathOf(asset)));
            }
            finally
            {
                repository.Root.RemoveAppender(appender);
                repository.Root.Level = previous;
                repository.Configured = configured;
            }
        }

        [Test]
        public void WhenTheSourceDoesNotCompileEitherOnlyThatScriptFails()
        {
            UUID damaged = UUID.Random(), sound = UUID.Random(), second = UUID.Random();
            Cache(damaged);
            File.WriteAllBytes(PathOf(damaged), Array.Empty<byte>());
            Cache(sound);
            _loader.Text = "default { state_entry() { nonsense } }";

            _loader.Load(UUID.Random(), damaged);
            _loader.Load(second, sound);

            Assert.That(_loader.Started, Is.EqualTo(new[] { second }));
        }

        [Test]
        public void TheEntriesOfOlderCompilersAreLeftAsTheyAre()
        {
            UUID asset = UUID.Random();
            Cache(asset);
            File.WriteAllBytes(PathOf(asset), Array.Empty<byte>());
            string keyed = PathOf(asset, 1);
            string flat = Path.Combine(_root, asset.ToString().Substring(0, 3), asset + ".plx");
            foreach (string path in new[] { keyed, flat })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
            }

            _loader.Load(UUID.Random(), asset);

            Assert.That(File.ReadAllBytes(keyed), Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(File.ReadAllBytes(flat), Is.EqualTo(new byte[] { 1, 2, 3 }));
        }

        [Test]
        public void AnInterruptedWriteLeavesNothingThatIsReadAsACompiledScript()
        {
            UUID asset = UUID.Random(), item = UUID.Random();
            _loader.InterruptWrites = true;

            _loader.Load(item, asset);

            Assert.That(File.Exists(PathOf(asset)), Is.False);
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(PathOf(asset))), Is.Empty, "the unfinished file is removed");
            Assert.That(_loader.Started, Is.EqualTo(new[] { item }), "the script was compiled, and runs");
        }

        [Test]
        public void ACompiledScriptThatCannotBeCachedRunsAllTheSame()
        {
            UUID asset = UUID.Random(), item = UUID.Random();
            Directory.CreateDirectory(PathOf(asset));

            _loader.Load(item, asset);

            Assert.That(_loader.Started, Is.EqualTo(new[] { item }));
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(PathOf(asset))), Is.Empty, "no unfinished file is left behind");
        }

        [Test]
        public void TwoWritersOfTheSameScriptAtOnceBothRunItAndLeaveOneSoundFile()
        {
            for (int round = 0; round < 25; round++)
            {
                UUID asset = UUID.Random();
                Loader[] loaders = { new Loader(_root), new Loader(_root) };

                Parallel.ForEach(loaders, loader => loader.Load(UUID.Random(), asset));

                Assert.That(loaders.Select(l => l.Started.Count), Is.All.EqualTo(1), $"round {round}");
                Assert.That(Directory.GetFiles(Path.GetDirectoryName(PathOf(asset)), asset + "*"), Is.EqualTo(new[] { PathOf(asset) }));
                Assert.That(Read(PathOf(asset)).AssetId, Is.EqualTo(asset));
            }
        }
    }
}
