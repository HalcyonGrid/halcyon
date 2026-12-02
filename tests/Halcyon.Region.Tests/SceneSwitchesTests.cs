using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.Framework;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The three live switches of a scene (scripts, script collision events, physics): the one code the local console's <c>debug scene</c>, the estate's region-debug tab and
    /// <c>PUT /v1/running-regions/{id}/debug</c> all use (ADR 0037 "Console leftovers, 2026-11-18"). They are state of the running scene: not stored, so a region that starts again
    /// reads its settings again.
    /// </summary>
    [TestFixture]
    public sealed class SceneSwitchesTests
    {
        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        [Test]
        public void AFreshSceneRunsEverything()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                Assert.That((scene.ScriptsEnabled, scene.CollisionEventsEnabled, scene.PhysicsEnabled), Is.EqualTo((true, true, true)));
            }
            finally
            {
                scene.Close();
            }
        }

        [Test]
        public void EachSwitchChangesItsOwnStateAndNothingElse()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                scene.PhysicsScene.Simulating = true; // a scene starts simulating when its objects are loaded
                scene.SetSceneSwitches(scriptsOn: false, collisionsOn: true, physicsOn: true);
                Assert.That((scene.ScriptsEnabled, scene.CollisionEventsEnabled, scene.PhysicsEnabled), Is.EqualTo((false, true, true)));

                scene.SetSceneSwitches(scriptsOn: false, collisionsOn: false, physicsOn: true);
                Assert.That((scene.ScriptsEnabled, scene.CollisionEventsEnabled, scene.PhysicsEnabled), Is.EqualTo((false, false, true)));
                Assert.That(scene.PhysicsScene.Simulating, Is.True, "physics was not touched");

                scene.SetSceneSwitches(scriptsOn: false, collisionsOn: false, physicsOn: false);
                Assert.That((scene.ScriptsEnabled, scene.CollisionEventsEnabled, scene.PhysicsEnabled), Is.EqualTo((false, false, false)));
                Assert.That(scene.PhysicsScene.Simulating, Is.False, "the physics scene stopped stepping");

                scene.SetSceneSwitches(scriptsOn: true, collisionsOn: true, physicsOn: true);
                Assert.That((scene.ScriptsEnabled, scene.CollisionEventsEnabled, scene.PhysicsEnabled), Is.EqualTo((true, true, true)));
                Assert.That(scene.PhysicsScene.Simulating, Is.True);
            }
            finally
            {
                scene.Close();
            }
        }

        [Test]
        public void TheSwitchesAreNotStoredWithTheRegionSettings()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                scene.SetSceneSwitches(scriptsOn: false, collisionsOn: false, physicsOn: false);

                Assert.That((scene.RegionInfo.RegionSettings.DisableScripts, scene.RegionInfo.RegionSettings.DisableCollisions, scene.RegionInfo.RegionSettings.DisablePhysics), Is.EqualTo((false, false, false)),
                    "a region that starts again runs everything: only the estate's debug tab stores the three");
            }
            finally
            {
                scene.Close();
            }
        }

        [Test]
        public void TheEstateDebugTabsFlagsStillMeanDisable()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                scene.SetSceneCoreDebug(true, false, true);
                Assert.That((scene.ScriptsEnabled, scene.CollisionEventsEnabled, scene.PhysicsEnabled), Is.EqualTo((false, true, false)));

                scene.SetSceneCoreDebug(false, true, false);
                Assert.That((scene.ScriptsEnabled, scene.CollisionEventsEnabled, scene.PhysicsEnabled), Is.EqualTo((true, false, true)));
            }
            finally
            {
                scene.Close();
            }
        }

        [Test]
        public void SettingTheStateItAlreadyHasChangesNothing()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                scene.SetSceneSwitches(scriptsOn: false, collisionsOn: false, physicsOn: false);
                scene.SetSceneSwitches(scriptsOn: false, collisionsOn: false, physicsOn: false);

                Assert.That((scene.ScriptsEnabled, scene.CollisionEventsEnabled, scene.PhysicsEnabled), Is.EqualTo((false, false, false)));
            }
            finally
            {
                scene.Close();
            }
        }

        [Test]
        public void WithScriptsOffNoScriptIsStartedAndWithThemOnAScriptStartsAgain()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                int rezzed = 0;
                scene.EventManager.OnRezScript += (localID, item, script, startParam, startFlags, engine, stateSource, listener) => rezzed++;
                SceneObjectPart part = SceneUtil.RandomSOP("scripted", 7001);
                SceneObjectGroup group = new SceneObjectGroup(part);
                scene.AddNewSceneObject(group, false);
                TaskInventoryItem script = new TaskInventoryItem
                {
                    ItemID = UUID.Random(), Name = "a script", OwnerID = part.OwnerID, Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL,
                    BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
                };

                scene.SetSceneSwitches(scriptsOn: false, collisionsOn: true, physicsOn: true);
                part.Inventory.CreateScriptInstance(script, 0, ScriptStartFlags.None, "Phlox", 0, null);
                group.CreateScriptInstances(0, ScriptStartFlags.None, "Phlox", 0, null);
                Assert.That(rezzed, Is.EqualTo(0), "a script rezzed while scripts are off does not start");

                scene.SetSceneSwitches(scriptsOn: true, collisionsOn: true, physicsOn: true);
                part.Inventory.CreateScriptInstance(script, 0, ScriptStartFlags.None, "Phlox", 0, null);
                Assert.That(rezzed, Is.EqualTo(1), "with scripts on again a script starts");
            }
            finally
            {
                scene.Close();
            }
        }

        [Test]
        public void WithCollisionEventsOffNoScriptHearsACollisionAndWithThemOnItDoes()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                int start = 0, continuing = 0, end = 0, land = 0, landContinuing = 0, landEnd = 0;
                scene.EventManager.OnScriptColliderStart += (id, c) => start++;
                scene.EventManager.OnScriptColliding += (id, c) => continuing++;
                scene.EventManager.OnScriptCollidingEnd += (id, c) => end++;
                scene.EventManager.OnScriptLandCollidingStart += (id, p) => land++;
                scene.EventManager.OnScriptLandColliding += (id, p) => landContinuing++;
                scene.EventManager.OnScriptLandCollidingEnd += (id, p) => landEnd++;

                void Fire()
                {
                    scene.EventManager.TriggerScriptCollidingStart(1, null);
                    scene.EventManager.TriggerScriptColliding(1, null);
                    scene.EventManager.TriggerScriptCollidingEnd(1, null);
                    scene.EventManager.TriggerScriptLandCollidingStart(1, Vector3.Zero);
                    scene.EventManager.TriggerScriptLandColliding(1, Vector3.Zero);
                    scene.EventManager.TriggerScriptLandCollidingEnd(1, Vector3.Zero);
                }

                scene.SetSceneSwitches(scriptsOn: true, collisionsOn: false, physicsOn: true);
                Fire();
                Assert.That(new[] { start, continuing, end, land, landContinuing, landEnd }, Is.All.EqualTo(0));

                scene.SetSceneSwitches(scriptsOn: true, collisionsOn: true, physicsOn: true);
                Fire();
                Assert.That(new[] { start, continuing, end, land, landContinuing, landEnd }, Is.All.EqualTo(1));
            }
            finally
            {
                scene.Close();
            }
        }

        [Test]
        public void StoppingScriptsTouchesNoObject()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                scene.AddNewSceneObject(new SceneObjectGroup(SceneUtil.RandomSOP("one", 7101)), false);
                scene.AddNewSceneObject(new SceneObjectGroup(SceneUtil.RandomSOP("two", 7102)), false);

                scene.SetSceneSwitches(scriptsOn: false, collisionsOn: false, physicsOn: false);
                scene.SetSceneSwitches(scriptsOn: true, collisionsOn: true, physicsOn: true);

                Assert.That(scene.GetEntities().OfType<SceneObjectGroup>().Select(g => g.Name), Is.EquivalentTo(new[] { "one", "two" }));
            }
            finally
            {
                scene.Close();
            }
        }
    }
}
