using System.Collections.Generic;
using System.Text;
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
    /// Brief 96 (check 23-failed-compile, 2026-11-26): Second Life starts a script that is saved with its Running box off compiled but not running. A script whose save failed to compile is stopped (its box
    /// is off in the viewer), and the viewer sends that box with the next save, so the fixed save compiles and does not run until the box is ticked. Halcyon passes the box the viewer sent to the engine as
    /// <see cref="ScriptStartFlags.StartGloballyDisabled"/>; these tests pin that handover (what the loader does with a failed compile is in <c>ScriptLoaderFailedCompileTests</c>).
    /// </summary>
    [TestFixture]
    public class ScriptSaveRunningBoxTests
    {
        private Scene _scene;
        private SceneObjectPart _part;
        private TaskInventoryItem _script;
        private UUID _owner;
        private readonly List<ScriptStartFlags> _started = new List<ScriptStartFlags>();

        [SetUp]
        public void SetUp()
        {
            _started.Clear();
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _scene.EventManager.OnReloadScript += (localId, itemId, script, startParam, flags, engine, stateSource, listener) =>
            {
                _started.Add(flags);
                listener?.CompilationFinished();
            };

            _owner = UUID.Random();
            _part = new SceneObjectPart(_owner, PrimitiveBaseShape.CreateBox(), new Vector3(10, 10, 10), Quaternion.Identity, Vector3.Zero, false) { Name = "box" };
            _scene.AddNewSceneObject(new SceneObjectGroup(_part), false);
            _script = new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL,
                OwnerID = _owner, CreatorID = _owner, AssetID = UUID.Random(),
                BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
            };
            _part.Inventory.AddInventoryItem(_script, false, false);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private void Save(bool runningBoxTicked)
        {
            _scene.CapsUpdateTaskInventoryScriptAsset(new MockClientAPI { AgentId = _owner }, _script.ItemID, _part.UUID, runningBoxTicked, Encoding.UTF8.GetBytes("default { state_entry() { } }"));
        }

        [Test]
        public void ASaveWithTheRunningBoxOffStartsTheNewVersionDisabled()
        {
            Save(runningBoxTicked: false);

            Assert.That(_started, Has.Count.EqualTo(1));
            Assert.That(_started[0] & ScriptStartFlags.StartGloballyDisabled, Is.EqualTo(ScriptStartFlags.StartGloballyDisabled), "compiled, not running, as in Second Life after a fixed typo");
        }

        [Test]
        public void ASaveWithTheRunningBoxTickedStartsTheNewVersionRunning()
        {
            Save(runningBoxTicked: true);

            Assert.That(_started, Has.Count.EqualTo(1));
            Assert.That(_started[0] & ScriptStartFlags.StartGloballyDisabled, Is.EqualTo(ScriptStartFlags.None));
        }
    }
}
