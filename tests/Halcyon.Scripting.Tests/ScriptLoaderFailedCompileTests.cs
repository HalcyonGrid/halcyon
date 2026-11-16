using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using Halcyon.Phlox.VM;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// A script whose new version fails to compile is not running (InWorldz/phlox#23, second half; brief 23 item 1). The loader
    /// is driven with a stand-in for the two things that need a scene (the unload and the start), so the tests see which
    /// requests it unloads and which it starts. The scheduler's own answer is covered by its code: once an instance has been
    /// unloaded it is gone from the scheduler, and a ScriptRunningRequest for an item the scheduler does not hold is answered
    /// "not running" (ExecutionScheduler.ProcessScriptInfoRequest).
    /// </summary>
    [TestFixture]
    public class ScriptLoaderFailedCompileTests
    {
        private const string Good = "default { state_entry() { } }";
        private const string Broken = "default { state_entry( { } }";

        private sealed class RecordingLoader : ScriptLoader
        {
            public readonly List<UUID> Unloaded = new List<UUID>();
            public readonly List<UUID> Started = new List<UUID>();
            public bool UnloadThrows;

            public RecordingLoader() : base(null, null, () => { }, null) { }

            internal override bool PerformUnloadRequest(LoadUnloadRequest unloadReq)
            {
                if (UnloadThrows) throw new System.InvalidOperationException("the scheduler is gone");
                Unloaded.Add(unloadReq.ItemId);
                return true;
            }

            internal override void BeginScriptRun(LoadUnloadRequest lrq, CompiledScript script)
            {
                // The real one unloads the old version of a reload first.
                if (lrq.RequestType == LoadUnloadRequest.LUType.Reload) Unloaded.Add(lrq.ItemId);
                Started.Add(lrq.ItemId);
            }
        }

        private sealed class Listener : ICompilationListener
        {
            public readonly List<string> Errors = new List<string>();
            public bool Finished;
            public void Error(string message) { Errors.Add(message); }
            public bool HasErrors() { return Errors.Count > 0; }
            public void Info(string message) { }
            public void CompilationFinished() { Finished = true; }
        }

        private static LoadUnloadRequest Request(LoadUnloadRequest.LUType type, UUID item, Listener listener)
        {
            return new LoadUnloadRequest
            {
                RequestType = type,
                Listener = listener,
                CallbackParams = new LoadUnloadRequest.UnloadCallbackParams { ItemId = item },
            };
        }

        private static AssetBase Script(string text)
        {
            return new AssetBase { Type = (sbyte)AssetType.LSLText, Data = System.Text.Encoding.UTF8.GetBytes(text) };
        }

        /// <summary>Queues the script text for compilation for the given requests, and lets the loader do its work once.</summary>
        private static void Compile(RecordingLoader loader, string text, params LoadUnloadRequest[] requests)
        {
            UUID assetId = UUID.Random();
            foreach (LoadUnloadRequest request in requests)
                loader.AddAssetWait(assetId, request);
            loader.AssetReceived(0, requests[0].ItemId, assetId, Script(text));
            loader.DoWork();
        }

        [Test]
        public void AReloadWhoseNewVersionDoesNotCompileUnloadsTheOldVersion()
        {
            var loader = new RecordingLoader();
            var listener = new Listener();
            UUID item = UUID.Random();

            Compile(loader, Broken, Request(LoadUnloadRequest.LUType.Reload, item, listener));

            Assert.That(listener.Errors, Is.Not.Empty, "the compile must have failed, or this test proves nothing");
            Assert.That(loader.Unloaded, Is.EqualTo(new[] { item }));
            Assert.That(loader.Started, Is.Empty);
            Assert.That(listener.Finished, Is.True);
        }

        [Test]
        public void AReloadThatCompilesUnloadsTheOldVersionOnceAndStartsTheNewOne()
        {
            var loader = new RecordingLoader();
            UUID item = UUID.Random();

            Compile(loader, Good, Request(LoadUnloadRequest.LUType.Reload, item, new Listener()));

            Assert.That(loader.Unloaded, Is.EqualTo(new[] { item }), "once, by BeginScriptRun, as before");
            Assert.That(loader.Started, Is.EqualTo(new[] { item }));
        }

        [Test]
        public void AFirstLoadThatDoesNotCompileUnloadsNothing()
        {
            var loader = new RecordingLoader();
            UUID item = UUID.Random();

            Compile(loader, Broken, Request(LoadUnloadRequest.LUType.Load, item, new Listener()));

            Assert.That(loader.Unloaded, Is.Empty);
            Assert.That(loader.Started, Is.Empty);
        }

        [Test]
        public void OnlyTheReloadsOfASharedFailedCompileAreUnloaded()
        {
            var loader = new RecordingLoader();
            UUID reloaded = UUID.Random(), added = UUID.Random(), reloadedToo = UUID.Random();

            Compile(loader, Broken,
                Request(LoadUnloadRequest.LUType.Reload, reloaded, new Listener()),
                Request(LoadUnloadRequest.LUType.Load, added, new Listener()),
                Request(LoadUnloadRequest.LUType.Reload, reloadedToo, new Listener()));

            Assert.That(loader.Unloaded, Is.EquivalentTo(new[] { reloaded, reloadedToo }));
            Assert.That(loader.Started, Is.Empty);
        }

        [Test]
        public void AnUnloadThatThrowsDoesNotStopTheOthersOrTheLoader()
        {
            var loader = new RecordingLoader { UnloadThrows = true };
            var listener = new Listener();

            Assert.DoesNotThrow(() => Compile(loader, Broken,
                Request(LoadUnloadRequest.LUType.Reload, UUID.Random(), listener),
                Request(LoadUnloadRequest.LUType.Reload, UUID.Random(), new Listener())));
            Assert.That(listener.Finished, Is.True);
        }

        [Test]
        public void AFixedSaveAfterAFailedOneStartsAgain()
        {
            var loader = new RecordingLoader();
            UUID item = UUID.Random();

            Compile(loader, Broken, Request(LoadUnloadRequest.LUType.Reload, item, new Listener()));
            Compile(loader, Good, Request(LoadUnloadRequest.LUType.Reload, item, new Listener()));

            Assert.That(loader.Started, Is.EqualTo(new[] { item }));
        }
    }
}
