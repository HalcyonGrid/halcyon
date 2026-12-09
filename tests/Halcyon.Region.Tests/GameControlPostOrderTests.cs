using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.GameControl;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The order of the module's posts (brief 123 item B8 review, finding S3): a state is read under the module's lock and delivered outside it, so a post that another thread overtakes in between must not leave the script
    /// with the older state. The scripts' last event is always the newest state the region took, whichever thread got to the engine first.
    /// </summary>
    [TestFixture]
    public class GameControlPostOrderTests
    {
        private const int GameControl = 0x100000;

        /// <summary>Records posts; runs <see cref="BeforeNextPost"/> once, on the posting thread, before it records: what another thread (the UDP inbox) does between the module's read and its delivery.</summary>
        private sealed class InterleavingEngine : IScriptModule
        {
            public readonly List<GameControlPost> Posts = new List<GameControlPost>();
            public Action BeforeNextPost;

            public string ScriptEngineName { get { return "interleaving"; } }
            public string Name { get { return "InterleavingEngine"; } }
            public Type ReplaceableInterface { get { return null; } }
            public string GetAssemblyName(UUID itemID) { throw new NotImplementedException(); }
            public string GetXMLState(UUID itemID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
            public ScriptRuntimeInformation GetScriptInformation(UUID itemId) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public bool PostScriptEvent(UUID itemID, string name, object[] args) { return true; }

            public bool PostGameControl(UUID itemID, GameControlPost post)
            {
                Action hook = BeforeNextPost;
                BeforeNextPost = null;
                hook?.Invoke();
                Posts.Add(post);
                return true;
            }

            public bool PostForwardedScriptEvent(UUID itemID, byte[] serializedEvent) { return true; }
            public bool PostObjectEvent(uint localId, string name, object[] args) { return true; }
            public void DisableScriptTraces() { }
            public byte[] GetBinaryStateSnapshot(UUID uUID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
            public Dictionary<UUID, byte[]> GetBytecodeForAssets(IEnumerable<UUID> assetIds) { throw new NotImplementedException(); }
            public void ResumeAfterDerezStop(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public void Initialize(IConfigSource source) { }
            public void AddRegion(Scene scene) { }
            public void RegionLoaded(Scene scene) { }
            public void RemoveRegion(Scene scene) { }
            public void PostInitialize() { }
            public void Close() { }
        }

        private Scene _scene;
        private GameControlModule _module;
        private InterleavingEngine _engine;
        private int _localId = 97000;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000, UUID.Random(), "gamecontrol-review");
            _engine = new InterleavingEngine();
            _scene.RegisterModuleInterface<IScriptModule>(_engine);
            _scene.RegisterModuleInterface<ISimulatorFeaturesModule>(new SimulatorFeaturesModule());
            _module = new GameControlModule { Clock = () => 1_000_000 };
            _module.Initialize(TomlConfigSource.Parse("[Startup]\n", "test"));
            _module.AddRegion(_scene);
            _module.RegionLoaded(_scene);
        }

        [TearDown]
        public void TearDown()
        {
            _module.RemoveRegion(_scene);
            SceneHelper.TearDownScene(_scene);
        }

        private MockClientAPI Avatar()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            ControlsTestKit.Present(_scene, client, false);
            _scene.EventManager.TriggerOnNewClient(client);
            return client;
        }

        private (SceneObjectPart Part, UUID Item) Holder(UUID granter)
        {
            SceneObjectPart host = SceneUtil.RandomSOP("Root", (uint)_localId++);
            host.OwnerID = UUID.Random();
            _scene.AddNewSceneObject(new SceneObjectGroup(host), false);
            UUID item = UUID.Random();
            host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), PermsGranter = granter, PermsMask = GameControl,
            }, false, false);
            _module.NoteGrant(granter, host.UUID, item);
            return (host, item);
        }

        private static GameControlState State(byte packet, short lx)
        {
            return new GameControlState(packet, 0, new short[] { lx }, 0, new short[0], 0);
        }

        [Test]
        public void TheLoadTimePostNeverDeliversAStateOlderThanOneAlreadyDelivered()
        {
            MockClientAPI a = Avatar();
            var (part, item) = Holder(a.AgentId);
            a.RaiseGameControlData(State(1, 100));
            _engine.Posts.Clear();

            // The script loads (a crossing, a restart) while the viewer's next change is being taken on the UDP thread.
            _engine.BeforeNextPost = () => a.RaiseGameControlData(State(2, 200));
            _module.NoteScriptLoaded(part.UUID, item);

            Assert.That(_engine.Posts.Last().Axes[0], Is.EqualTo(200 / 32767f).Within(1e-6), "the last event the script is given is the newest state the region took");
        }

        [Test]
        public void AResumeAfterTransitNeverDeliversAStateOlderThanOneAlreadyDelivered()
        {
            MockClientAPI a = Avatar();
            Holder(a.AgentId);
            a.RaiseGameControlData(State(1, 100));
            _module.Keep(a.AgentId, State(2, 150));   // kept while the avatar was in transit
            _engine.Posts.Clear();

            // The crossing is taken back (MakeRootAgent on the transit's thread) while the viewer's next change is taken on the UDP thread.
            _engine.BeforeNextPost = () => a.RaiseGameControlData(State(3, 300));
            _module.ResumeAfterTransit(a.AgentId);

            Assert.That(_engine.Posts.Last().Axes[0], Is.EqualTo(300 / 32767f).Within(1e-6), "the last event the script is given is the newest state the region took");

            // and the viewer's resend of the newest state, which is not news to the region, leaves the script with it
            a.RaiseGameControlData(State(4, 300));
            Assert.That(_engine.Posts.Last().Axes[0], Is.EqualTo(300 / 32767f).Within(1e-6));
        }
    }
}
