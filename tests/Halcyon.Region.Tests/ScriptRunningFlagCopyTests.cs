using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Issue #69: the Running box of a script was not kept. Shift-copying an object (Shift-drag) started every script of the copy running, whatever the original's boxes
    /// were. (The restart half is in the script engine's tests, <c>ScriptRunFlagStateTests</c>.)
    /// </summary>
    [TestFixture]
    public class ScriptRunningFlagCopyTests
    {
        private sealed class Engine : IScriptModule
        {
            public Dictionary<UUID, bool> Enabled = new Dictionary<UUID, bool>();
            public bool Answers = true;

            public string ScriptEngineName { get { return "fake"; } }
            public string Name { get { return "FakeEngine"; } }
            public Type ReplaceableInterface { get { return null; } }
            public IDictionary<UUID, bool> GetScriptsEnabled(IEnumerable<UUID> itemIds) { return Answers ? Enabled : null; }
            public bool PostScriptEvent(UUID itemID, string name, object[] args) { return true; }
            public bool PostForwardedScriptEvent(UUID itemID, byte[] serializedEvent) { return true; }
            public string GetAssemblyName(UUID itemID) { throw new NotImplementedException(); }
            public string GetXMLState(UUID itemID, StopScriptReason stopScriptReason) { throw new NotImplementedException(); }
            public ScriptRuntimeInformation GetScriptInformation(UUID itemId) { throw new NotImplementedException(); }
            public IDictionary<UUID, bool> GetScriptsRunning(IEnumerable<UUID> itemIds) { throw new NotImplementedException(); }
            public bool PostObjectEvent(uint localId, string name, object[] args) { throw new NotImplementedException(); }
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
        private Engine _engine;
        private SceneObjectGroup _original;
        private TaskInventoryItem _running, _stopped;
        private readonly Dictionary<UUID, ScriptStartFlags> _started = new Dictionary<UUID, ScriptStartFlags>();

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _engine = new Engine();
            _scene.RegisterModuleInterface<IScriptModule>(_engine);
            _scene.EventManager.OnRezScript += (localId, item, script, startParam, flags, engine, stateSource, listener) => _started[item.ItemID] = flags;

            UUID owner = UUID.Random();
            SceneObjectPart part = new SceneObjectPart(owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "scripted" };
            _original = new SceneObjectGroup(part);
            _scene.AddNewSceneObject(_original, false);
            _running = Script(part, owner, "running one");
            _stopped = Script(part, owner, "stopped one");
            _engine.Enabled[_running.ItemID] = true;
            _engine.Enabled[_stopped.ItemID] = false;
            _started.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private static TaskInventoryItem Script(SceneObjectPart part, UUID owner, string name)
        {
            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(), AssetID = UUID.Random(), Name = name, Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL,
                OwnerID = owner, CreatorID = owner, CurrentPermissions = 0x7fffffff, BasePermissions = 0x7fffffff, NextPermissions = 0x7fffffff,
            };
            part.Inventory.AddInventoryItem(item, false, false);
            return item;
        }

        private SceneObjectGroup ShiftCopy()
        {
            return _scene.SceneContents.DuplicateObject(_original.RootPart.LocalId, new Vector3(2f, 0f, 0f), 0, _original.OwnerID, UUID.Zero, Quaternion.Identity);
        }

        [Test]
        public void AShiftCopyStartsAScriptWhoseBoxWasOffWithItOff()
        {
            SceneObjectGroup copy = ShiftCopy();

            Assert.That(copy, Is.Not.Null);
            TaskInventoryItem copyOfStopped = copy.RootPart.Inventory.GetScripts().Single(s => s.Name == "stopped one");
            TaskInventoryItem copyOfRunning = copy.RootPart.Inventory.GetScripts().Single(s => s.Name == "running one");
            Assert.That(copyOfStopped.OldItemID, Is.EqualTo(_stopped.ItemID), "the copy's item names the original's (the setup of this test)");

            Assert.That(_started[copyOfStopped.ItemID] & ScriptStartFlags.StartGloballyDisabled, Is.EqualTo(ScriptStartFlags.StartGloballyDisabled), "its Running box is off, as the original's");
            Assert.That(_started[copyOfRunning.ItemID] & ScriptStartFlags.StartGloballyDisabled, Is.EqualTo(ScriptStartFlags.None), "a script that ran, runs");
        }

        [Test]
        public void AnEngineThatDoesNotAnswerLeavesEveryScriptRunningAsBefore()
        {
            _engine.Answers = false;

            SceneObjectGroup copy = ShiftCopy();

            foreach (TaskInventoryItem script in copy.RootPart.Inventory.GetScripts())
                Assert.That(_started[script.ItemID] & ScriptStartFlags.StartGloballyDisabled, Is.EqualTo(ScriptStartFlags.None));
        }

        [Test]
        public void AnObjectWithNoScriptsAsksTheEngineNothing()
        {
            SceneObjectPart plain = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(120f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "plain" };
            SceneObjectGroup group = new SceneObjectGroup(plain);
            _engine.Answers = false;

            Assert.That(group.StoppedScriptItems(), Is.Empty);
        }
    }
}
