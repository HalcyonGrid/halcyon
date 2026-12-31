using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Manager.Vehicle;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;
using LibreMetaverse.Packets;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Stored data: an object restored from any store behaves as it did when the same version stored it. Eight objects (a boat held by llSetBuoyancy(1.0), a block of a custom
    /// density, a sheet of a custom density, a vehicle, a prim whose friction, density and gravity were set from the viewer's panel, an object hovering by llSetForce, and, a sheet that does
    /// not feel the wind and a sheet whose six air and sea controls are all set) are stored and restored through every path
    /// (the database column's bytes, the object XML an archive, the assets in it and the inventory fallback write, the Thoosa snapshot of the inventory and of a crossing, a duplicate, a phantom toggle,
    /// physics turned off and on) and, ten seconds of simulated time later, each is where a copy that was never stored is. The last two stand in a gale of 12 m/s (the others are in still air), so that a
    /// control that did not come back would show: the opted-out sheet falls straight, a restored one that lost its flag would be blown away.
    /// </summary>
    [TestFixture]
    public class StoredPhysicsRoundTripTests : LslGapFixture
    {
        private static readonly string[] Kinds = { "boat", "block", "sheet", "vehicle", "panel", "hover", "optout", "tuned" };

        private static Vector3 Spot(int column, int kind)
        {
            // the two sheets of the air controls stand where the gale is (the field below blows from y 176 up), the others where the air is still
            // (and close together: the gale carries a sheet some 65 m downwind in the ten seconds, and the region ends at 256)
            return kind >= 6 ? new Vector3(20f + 6f * column, 190f + 15f * (kind - 6), 240f) : new Vector3(20f + 25f * column, 20f + 15f * kind, 240f);
        }

        private SceneObjectGroup MakeObject(string kind, Vector3 at)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = kind == "sheet" || kind == "optout" || kind == "tuned" ? new Vector3(1f, 1f, 0.01f) : new Vector3(1f, 1f, 1f);
            World.m_physicalPrim = true;
            SceneObjectPart root = new SceneObjectPart(Owner, shape, at, Quaternion.Identity, Vector3.Zero, false);
            root.Name = kind;
            root.OwnerID = Owner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            root.AddFlag(PrimFlags.Physics);
            World.AddNewSceneObject(group, false);
            Assert.That(SpinWait.SpinUntil(() => root.PhysActor != null && root.PhysActor.IsPhysical, 5000), Is.True, kind + ": a physical body");

            Halcyon.Physics.JoltPrim actor = root.PhysActor;
            switch (kind)
            {
                case "boat":
                    actor.Buoyancy = 1.0f;
                    Wait(() => root.PhysActor.Buoyancy == 1.0f, kind);
                    break;

                case "block":
                    actor.SetMaterial(Custom(5f, 1f), false, MaterialChanges.Density);
                    Wait(() => root.PhysActor.GetMaterial().Density == 5f, kind);
                    break;

                case "sheet":
                    actor.SetMaterial(Custom(20f, 1f), false, MaterialChanges.Density);
                    Wait(() => root.PhysActor.GetMaterial().Density == 20f, kind);
                    break;

                case "vehicle":
                    actor.SetVehicleType(VehicleType.Car);
                    actor.SetVehicleFloatParam(FloatParams.VehicleBuoyancy, 1.0f);
                    actor.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDirection, new Vector3(2f, 0f, 0f));
                    actor.SetVehicleVectorParam(VectorParams.VehicleLinearMotorTimescale, new Vector3(1f, 1f, 1f));
                    actor.SetVehicleVectorParam(VectorParams.VehicleLinearMotorDecayTimescale, new Vector3(1000f, 1000f, 1000f));
                    Wait(() => root.PhysActor.Buoyancy == 1.0f, kind);
                    DrainPhysics();
                    break;

                case "panel":
                    // what the viewer's physics edit sets: density, friction and gravity (decision 10)
                    root.UpdatePrimFlags(true, false, false, false, new[]
                    {
                        new ObjectFlagUpdatePacket.ExtraPhysicsBlock { PhysicsShapeType = (byte)PhysicsShapeType.Prim, Density = 100f, Friction = 0.9f, Restitution = 0.2f, GravityMultiplier = 0.5f },
                    });
                    Wait(() => root.PhysActor.GetMaterial().Density == 100f && root.PhysActor.GetMaterial().GravityMultiplier == 0.5f, kind);
                    break;

                case "hover":
                    actor.AddForce(new Vector3(0f, 0f, actor.Mass * 9.8f), ForceType.ConstantGlobalLinearForce);
                    DrainPhysics();
                    break;

                case "optout":
                    // a light sheet whose script switched the wind off (halSetFluidModel(HAL_FLUID_AIR_WIND, FALSE)): the air is still air for it, the gale does not blow it
                    actor.SetMaterial(Custom(20f, 1f), false, MaterialChanges.Density);
                    actor.SetFluidModel(FluidBits.AirWind, false);
                    Wait(() => !root.PhysActor.GetFluidModel(FluidBits.AirWind) && root.PhysActor.GetFluidModel(FluidBits.AirDrag) && root.PhysActor.GetMaterial().Density == 20f, kind);
                    break;

                case "tuned":
                    // the controls of the air and the sea
                    actor.AirPressureScale = 4f;
                    actor.AirSkinFrictionScale = 20f;
                    actor.SetFluidModel(FluidBits.AirMagnus | FluidBits.LiquidBuoyancy, false);
                    actor.LiquidDragScale = 2f;
                    actor.RollingResistanceOverride = 0.01f;
                    actor.SetFluidModel(FluidBits.AirWind, true);
                    Wait(() => root.PhysActor.AirPressureScale == 4f && root.PhysActor.AirSkinFrictionScale == 20f && !root.PhysActor.GetFluidModel(FluidBits.AirMagnus) && root.PhysActor.LiquidDragScale == 2f
                        && root.PhysActor.RollingResistanceOverride == 0.01f, kind);
                    break;
            }

            return group;
        }

        /// <summary>
        /// Simulates the given number of seconds as that many steps of the nominal size, run on the physics thread, one after another, with the scene not set simulating. The scene's own loop steps by the wall
        /// clock (the time since its last step, or a fixed longer step when it is late), so ten seconds of it was a different number of seconds of simulated time on a loaded machine, and a prim
        /// that hovers on a force a hair short of its weight drifted by the square of that time (0.4999 m at ten seconds, 0.5049 m at 10.05).
        /// </summary>
        private void StepPhysics(float seconds)
        {
            Halcyon.Physics.JoltScene scene = (Halcyon.Physics.JoltScene)World.PhysicsScene;
            int frames = (int)Math.Round(seconds / Halcyon.Physics.JoltScene.TIMESTEP_IN_SECONDS);
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                scene.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(s =>
                {
                    try
                    {
                        for (uint frame = 1; frame <= frames; frame++)
                            s.Simulate(Halcyon.Physics.JoltScene.TIMESTEP_IN_SECONDS, Halcyon.Physics.JoltScene.TIMESTEP, frame, false);
                    }
                    finally
                    {
                        done.Set();
                    }
                }));
                Assert.That(done.Wait(120000), Is.True, "the physics thread ran its steps");
            }
        }

        private static MaterialDesc Custom(float density, float gravity)
        {
            return new MaterialDesc { Density = density, StaticFriction = 0.5f, DynamicFriction = 0.4f, Restitution = 0.3f, GravityMultiplier = gravity, MaterialPreset = MaterialDesc.NO_PRESET };
        }

        private static void Wait(Func<bool> condition, string what)
        {
            Assert.That(SpinWait.SpinUntil(condition, 5000), Is.True, what + ": the setup took");
        }

        // ---- the paths ----

        private delegate SceneObjectGroup Path(SceneObjectGroup original);

        private SceneObjectGroup ThroughTheDatabase(SceneObjectGroup original)
        {
            // What MySQLRegionData writes and reads: the part's other columns, and the PhysicsData column's bytes, set on the loaded part before it joins the scene.
            Dictionary<UUID, byte[]> blobs = original.GetParts().ToDictionary(p => p.UUID, p => p.SerializedPhysicsData);
            string xml = Regex.Replace(SceneObjectSerializer.ToOriginalXmlFormat(original, false), "<SerializedPhysicsData>.*?</SerializedPhysicsData>", "", RegexOptions.Singleline);
            SceneObjectGroup loaded = SceneObjectSerializer.FromOriginalXmlFormat(xml);
            foreach (SceneObjectPart part in loaded.GetParts())
            {
                Assert.That(part.SerializedPhysicsData, Is.Null, "the setup: no blob in the other columns");
                part.SerializedPhysicsData = blobs[part.UUID];
            }

            return loaded;
        }

        private SceneObjectGroup ThroughTheObjectXml(SceneObjectGroup original)
        {
            // The object XML of an archive, of the assets inside one and of the inventory fallback (no Thoosa engine registered): SceneObjectSerializer.
            return SceneObjectSerializer.FromOriginalXmlFormat(SceneObjectSerializer.ToOriginalXmlFormat(original, false));
        }

        private SceneObjectGroup ThroughTheThoosaSnapshot(SceneObjectGroup original)
        {
            // Inventory (take and rez) and a crossing: the snapshot of the group, with the physics blob in its part snapshots.
            Halcyon.Region.Data.Thoosa.Engines.SceneObjectSerializer engine = new Halcyon.Region.Data.Thoosa.Engines.SceneObjectSerializer();
            return engine.DeserializeGroupFromBytes(engine.SerializeGroupToBytes(original, SerializationFlags.None));
        }

        private SceneObjectGroup AsADuplicate(SceneObjectGroup original)
        {
            return original.Copy(original.OwnerID, original.GroupID, false, true);
        }

        /// <summary>Stores and restores the eight objects through every path that makes a new object, runs all of them for ten seconds together with the same eight never stored, and compares.</summary>
        [Test]
        public void EveryObjectSurvivesEveryStoreAndEndsWhereTheNeverStoredCopyIs()
        {
            (string Name, Path Through, bool AsRestored)[] paths =
            {
                ("database column", ThroughTheDatabase, true),
                ("object XML (inventory fallback)", ThroughTheObjectXml, false),
                ("object XML (an archive's way: restored)", ThroughTheObjectXml, true),
                ("Thoosa snapshot (inventory take and rez, crossing)", ThroughTheThoosaSnapshot, false),
                ("duplicate", AsADuplicate, false),
            };

            // the never-stored copies in column 0, the paths' in the next columns, the in-place ones (phantom, physics off and on) after them
            Dictionary<string, SceneObjectGroup> all = new Dictionary<string, SceneObjectGroup>();
            Dictionary<string, Vector3> starts = new Dictionary<string, Vector3>();

            for (int k = 0; k < Kinds.Length; k++)
                all["control/" + Kinds[k]] = MakeObject(Kinds[k], Spot(0, k));

            for (int p = 0; p < paths.Length; p++)
            {
                for (int k = 0; k < Kinds.Length; k++)
                {
                    SceneObjectGroup original = MakeObject(Kinds[k], Spot(p + 1, k));
                    SceneObjectGroup restored = paths[p].Through(original);
                    // the original goes away: what is restored is all there is of it
                    World.DeleteSceneObject(original, false);
                    restored.AbsolutePosition = Spot(p + 1, k);
                    if (paths[p].AsRestored) World.AddRestoredSceneObject(restored, true, false);   // as the database load and an archive load do
                    else World.AddNewSceneObject(restored, false);
                    all[paths[p].Name + "/" + Kinds[k]] = restored;
                }
            }

            int column = paths.Length + 1;
            for (int k = 0; k < Kinds.Length; k++)
            {
                SceneObjectGroup phantom = MakeObject(Kinds[k], Spot(column, k));
                phantom.RootPart.UpdatePrimFlags(true, false, true, false, null);    // phantom
                DrainPhysics();
                phantom.RootPart.UpdatePrimFlags(true, false, false, false, null);   // solid again
                DrainPhysics();
                all["phantom toggle/" + Kinds[k]] = phantom;

                SceneObjectGroup toggled = MakeObject(Kinds[k], Spot(column + 1, k));
                toggled.RootPart.UpdatePrimFlags(false, false, false, false, null);  // physics off
                DrainPhysics();
                toggled.RootPart.UpdatePrimFlags(true, false, false, false, null);   // and on
                DrainPhysics();
                all["physics off and on/" + Kinds[k]] = toggled;
            }

            foreach (KeyValuePair<string, SceneObjectGroup> kv in all)
            {
                SceneObjectPart root = kv.Value.RootPart;
                // a body that is dynamic in the world, and not only one that was told it is physical: a phantom toggle or physics turned on again builds its shape on the meshing thread and its body a command
                // later, so on a loaded machine the stepping below would start before it exists, and it would fall for fewer steps than the copy that was never stored
                Assert.That(SpinWait.SpinUntil(() => root.PhysActor != null && root.PhysActor.IsPhysical && root.PhysActor.HasDynActor && !root.PhysActor.IsKinematic, 30000), Is.True, kv.Key + ": a physical body");
            }
            DrainPhysics();
            foreach (KeyValuePair<string, SceneObjectGroup> kv in all)
                starts[kv.Key] = kv.Value.AbsolutePosition;

            // a gale of 12 m/s from the east over the rows of the two sheets of the air controls (y 176 and up), still air elsewhere
            Vector2[] still = new Vector2[256], gale = new Vector2[256];
            for (int y = 11; y < 16; y++)
                for (int x = 0; x < 16; x++)
                    gale[y * 16 + x] = new Vector2(12f, 0f);
            World.PhysicsScene.SendPhysicsWindData(still, gale, gale, new float[256], new float[256]);

            // the air's forces are applied at every step here: the load cadence follows how long the frames take, and a body's phase in it (its body's number) would part the paths of two bodies that are
            // alike in everything the test stores
            World.PhysicsScene.PinAirInterval(1);
            StepPhysics(10f);

            foreach (string label in all.Keys.Where(l => l.EndsWith("/tuned")))
            {
                Halcyon.Physics.JoltPrim actor = all[label].RootPart.PhysActor;
                Assert.That((actor.GetFluidModel(FluidBits.AirWind), actor.AirPressureScale, actor.AirSkinFrictionScale, actor.GetFluidModel(FluidBits.AirMagnus), actor.GetFluidModel(FluidBits.LiquidBuoyancy),
                        actor.GetFluidModel(FluidBits.AirDrag | FluidBits.LiquidDrag), actor.LiquidDragScale, actor.RollingResistanceOverride),
                    Is.EqualTo((true, 4f, 20f, false, false, true, 2f, (float?)0.01f)), label);
            }

            foreach (string label in all.Keys.Where(l => !l.StartsWith("control/")))
            {
                string kind = label.Substring(label.IndexOf('/') + 1);
                Vector3 expected = all["control/" + kind].AbsolutePosition - starts["control/" + kind];
                Vector3 got = all[label].AbsolutePosition - starts[label];
                TestContext.Out.WriteLine(label + ": moved " + got + " (never stored: " + expected + ")");
                Assert.That((got - expected).Length(), Is.LessThan(0.5f), label + ": moved " + got + " where the copy that was never stored moved " + expected);
            }

            // the opted-out sheet fell straight in the gale, and a sheet that is in the air does not: the controls came back with the object, and so did the six values of the tuned sheet
            Assert.That(Math.Abs((all["control/optout"].AbsolutePosition - starts["control/optout"]).X), Is.LessThan(0.2f), "the opted-out sheet falls straight");
            foreach (string label in all.Keys.Where(l => l.EndsWith("/optout") && !l.StartsWith("control/")))
                Assert.That(Math.Abs((all[label].AbsolutePosition - starts[label]).X), Is.LessThan(0.5f), label + ": still out of the air");
            // the controls did what each object is for: the boat and the hovering object hung, the others moved
            Assert.That(Math.Abs((all["control/boat"].AbsolutePosition - starts["control/boat"]).Z), Is.LessThan(0.5f), "the boat hangs by llSetBuoyancy(1.0)");
            // gravity has it for one step before the force does, so it starts at 0.14 m/s down, and only the air's buoyancy (0.02 m/s2) stops it, some 0.55 m lower
            Assert.That(Math.Abs((all["control/hover"].AbsolutePosition - starts["control/hover"]).Z), Is.LessThan(1f), "the object hovers by llSetForce");
            Assert.That((all["control/vehicle"].AbsolutePosition - starts["control/vehicle"]).X, Is.GreaterThan(5f), "the vehicle's motor drives it");
            Assert.That((all["control/block"].AbsolutePosition - starts["control/block"]).Z, Is.LessThan(-20f), "the block falls");
        }

        // ---- phantom ----

        /// <summary>
        /// A prim that is not physical and goes phantom has no physics shape, so its body is removed; the properties it keeps for the day it is physical (a scripted buoyancy, a material of its own, a vehicle's
        /// parameters, a force) went with it and it came back with defaults. Each part keeps its blob when the body goes and the next body takes it.
        /// </summary>
        [Test]
        public void APrimThatGoesPhantomAndBackKeepsItsPhysicsProperties()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 1f, 1f);
            SceneObjectPart root = new SceneObjectPart(Owner, shape, Spot(0, 0), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "ghost";
            root.OwnerID = Owner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            World.AddNewSceneObject(group, false);
            Assert.That(SpinWait.SpinUntil(() => root.PhysActor != null, 5000), Is.True, "a body, not physical");

            root.PhysActor.Buoyancy = 0.75f;
            root.PhysActor.SetMaterial(Custom(333f, 2f), false, MaterialChanges.Density | MaterialChanges.GravityMultiplier);
            Wait(() => root.PhysActor.Buoyancy == 0.75f && root.PhysActor.GetMaterial().Density == 333f, "ghost");

            root.UpdatePrimFlags(false, false, true, false, null);    // phantom: no shape, no body
            Assert.That(SpinWait.SpinUntil(() => root.PhysActor == null, 5000), Is.True, "the body went");
            root.UpdatePrimFlags(false, false, false, false, null);   // solid again
            Assert.That(SpinWait.SpinUntil(() => root.PhysActor != null, 5000), Is.True, "and a new one came");

            Assert.That(SpinWait.SpinUntil(() => root.PhysActor.Buoyancy == 0.75f, 5000), Is.True, "the scripted buoyancy came back");
            Assert.That(root.PhysActor.GetMaterial().Density, Is.EqualTo(333f), "and the density");
            Assert.That(root.PhysActor.GetMaterial().GravityMultiplier, Is.EqualTo(2f), "and the gravity multiplier");
        }

        // ---- the element itself ----

        /// <summary>An object XML without the element, as every archive before this was, loads as it did: the prim gets the physics of its material and a body with defaults.</summary>
        [Test]
        public void AnArchiveWithoutTheElementLoadsAsItDid()
        {
            SceneObjectGroup original = MakeObject("boat", Spot(0, 0));
            string full = SceneObjectSerializer.ToOriginalXmlFormat(original, false);
            string xml = Regex.Replace(full, "<SerializedPhysicsData>.*?</SerializedPhysicsData>", "", RegexOptions.Singleline);
            Assert.That(xml, Does.Not.Contain("SerializedPhysicsData"));

            SceneObjectGroup loaded = SceneObjectSerializer.FromOriginalXmlFormat(xml);

            Assert.That(loaded, Is.Not.Null);
            Assert.That(loaded.RootPart.SerializedPhysicsData, Is.Null);
            loaded.AbsolutePosition = Spot(1, 0);
            World.AddNewSceneObject(loaded, false);
            Assert.That(SpinWait.SpinUntil(() => loaded.RootPart.PhysActor != null, 5000), Is.True);
            Assert.That(loaded.RootPart.PhysActor.Buoyancy, Is.EqualTo(0f), "defaults, as an archive without the element always gave");
        }

        /// <summary>The element is written for a part that has a body, and is the blob the body's properties serialize to.</summary>
        [Test]
        public void TheObjectXmlCarriesTheBlob()
        {
            SceneObjectGroup original = MakeObject("boat", Spot(0, 0));
            string xml = SceneObjectSerializer.ToOriginalXmlFormat(original, false);

            Assert.That(xml, Does.Contain("<SerializedPhysicsData>"));
            SceneObjectGroup loaded = SceneObjectSerializer.FromOriginalXmlFormat(xml);
            Assert.That(loaded.RootPart.SerializedPhysicsData, Is.EqualTo(original.RootPart.SerializedPhysicsData));
        }
    }
}
