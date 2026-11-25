using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.Compiler;
using Halcyon.Physics;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Brief 79c stage 4 (ADR physics/0007 item 6, phlox ADR 0010 amendment): the <c>hal</c> functions that are a script's fine tuning of the air and the sea, each a setter and a getter with no <c>iw</c> original
    /// and no alias, and the constant <c>HAL_DEFAULT</c>. Through the real compiler and VM, on a physical object in a scene.
    /// </summary>
    [TestFixture]
    public class LslAirControlsTests : LslGapFixture
    {
        private static readonly string[] Functions =
        {
            "halSetFluidModel", "halGetFluidModel", "halSetAirPressureCoefficient", "halGetAirPressureCoefficient", "halSetAirSkinFriction", "halGetAirSkinFriction",
            "halSetLiquidDrag", "halGetLiquidDrag", "halSetStaticFriction", "halGetStaticFriction", "halSetRollingResistance", "halGetRollingResistance",
        };

        private static readonly (string Name, int Value)[] FluidConstants =
        {
            ("HAL_FLUID_AIR_WIND", FluidBits.AirWind), ("HAL_FLUID_AIR_DRAG", FluidBits.AirDrag), ("HAL_FLUID_AIR_BUOYANCY", FluidBits.AirBuoyancy), ("HAL_FLUID_AIR_MAGNUS", FluidBits.AirMagnus),
            ("HAL_FLUID_LIQUID_CURRENT", FluidBits.LiquidCurrent), ("HAL_FLUID_LIQUID_DRAG", FluidBits.LiquidDrag), ("HAL_FLUID_LIQUID_BUOYANCY", FluidBits.LiquidBuoyancy),
        };

        private SceneObjectPart PhysicalCube()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 1f, 1f);
            World.m_physicalPrim = true;
            SceneObjectPart part = new SceneObjectPart(Owner, shape, new Vector3(100f, 100f, 200f), Quaternion.Identity, Vector3.Zero, false);
            part.Name = "Cube";
            part.OwnerID = Owner;
            SceneObjectGroup group = new SceneObjectGroup(part);
            part.AddFlag(PrimFlags.Physics);
            World.AddNewSceneObject(group, false);
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor != null && part.PhysActor.IsPhysical, 5000), Is.True, "the setup: a physical body");
            return part;
        }

        private static object[] Globals(Halcyon.Phlox.VM.Interpreter run)
        {
            return run.ScriptState.Globals;
        }

        [Test]
        public void EveryFunctionIsDefinedUnderItsHalNameAlone()
        {
            foreach (string name in Functions)
            {
                Assert.That(Defaults.SystemMethods.ContainsKey(name), Is.True, name);
                Assert.That(name, Does.Match("^hal[A-Z]"), name + " starts hal and a capital letter");
                Assert.That(Defaults.SystemMethods.ContainsKey("iw" + name.Substring(3)), Is.False, "no iw original: " + name);
            }
        }

        [Test]
        public void HalDefaultIsAFloatConstantOfMinusOne()
        {
            Assert.That(DefaultConstants.Constants.ContainsKey("HAL_DEFAULT"), Is.True);
            Assert.That(float.Parse(DefaultConstants.Constants["HAL_DEFAULT"].ConstValue, CultureInfo.InvariantCulture), Is.EqualTo(-1.0f));
            Assert.That(DefaultConstants.Constants["HAL_DEFAULT"].Type, Is.EqualTo(Halcyon.Phlox.Compiler.SymbolTable.FLOAT));
            Assert.That(DefaultConstants.Constants.ContainsKey("IW_DEFAULT"), Is.False);
        }

        /// <summary>The script constants are the engine's bits, each one bit; there is no all and no none (a bit added later would be off in an old script that set them).</summary>
        [Test]
        public void TheFluidConstantsAreTheEnginesBitsAndEachIsOneBit()
        {
            int[] expected = { 1, 2, 4, 8, 16, 32, 64 };
            for (int i = 0; i < FluidConstants.Length; i++)
            {
                Assert.That(DefaultConstants.Constants.ContainsKey(FluidConstants[i].Name), Is.True, FluidConstants[i].Name);
                Assert.That(int.Parse(DefaultConstants.Constants[FluidConstants[i].Name].ConstValue, CultureInfo.InvariantCulture), Is.EqualTo(FluidConstants[i].Value), FluidConstants[i].Name);
                Assert.That(FluidConstants[i].Value, Is.EqualTo(expected[i]));
                Assert.That(DefaultConstants.Constants[FluidConstants[i].Name].Type, Is.EqualTo(Halcyon.Phlox.Compiler.SymbolTable.INT));
            }

            Assert.That(DefaultConstants.Constants.Keys.Count(k => k.StartsWith("HAL_FLUID_")), Is.EqualTo(7), "no HAL_FLUID_ALL, no HAL_FLUID_NONE");
            Assert.That(FluidBits.Defined, Is.EqualTo(127));
        }

        [Test]
        public void TheDefaultsAreWhatNoScriptSet()
        {
            SceneObjectPart part = PhysicalCube();
            object[] g = Globals(Run(part, @"
integer wind; float cp; float cf; integer every; float water; float crr; float sf;
default { state_entry() {
  wind = halGetFluidModel(HAL_FLUID_AIR_WIND); cp = halGetAirPressureCoefficient(); cf = halGetAirSkinFriction();
  every = halGetFluidModel(HAL_FLUID_AIR_WIND | HAL_FLUID_AIR_DRAG | HAL_FLUID_AIR_BUOYANCY | HAL_FLUID_AIR_MAGNUS | HAL_FLUID_LIQUID_CURRENT | HAL_FLUID_LIQUID_DRAG | HAL_FLUID_LIQUID_BUOYANCY);
  water = halGetLiquidDrag(); crr = halGetRollingResistance(); sf = halGetStaticFriction();
} }"));

            Assert.That(g[0], Is.EqualTo(1), "the wind is on");
            Assert.That(g[1], Is.EqualTo(1.0f));
            Assert.That(g[2], Is.EqualTo(1.0f));
            Assert.That(g[3], Is.EqualTo(1), "every bit is on");
            Assert.That(g[4], Is.EqualTo(1.0f));
            Assert.That((float)g[5], Is.EqualTo(-1.0f), "no rolling resistance of its own: HAL_DEFAULT");
            Assert.That((float)g[6], Is.EqualTo(part.PhysActor.GetMaterial().StaticFriction).Within(1e-5f), "the material's own static friction");
        }

        [Test]
        public void TheSettersSetAndTheGettersRead()
        {
            SceneObjectPart part = PhysicalCube();
            Run(part, @"default { state_entry() {
  halSetFluidModel(HAL_FLUID_AIR_WIND, FALSE); halSetAirPressureCoefficient(2.5); halSetAirSkinFriction(3.0); halSetFluidModel(HAL_FLUID_AIR_MAGNUS, FALSE); halSetLiquidDrag(4.0); halSetRollingResistance(0.01);
} }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.LiquidDragScale == 4.0f && part.PhysActor.RollingResistanceOverride == 0.01f && !part.PhysActor.GetFluidModel(FluidBits.AirWind)
                && !part.PhysActor.GetFluidModel(FluidBits.AirMagnus), 5000), Is.True, "the physics thread took them");

            object[] g = Globals(Run(part, @"
integer wind; float cp; float cf; integer magnus; float water; float crr; integer drag;
default { state_entry() {
  wind = halGetFluidModel(HAL_FLUID_AIR_WIND); cp = halGetAirPressureCoefficient(); cf = halGetAirSkinFriction(); magnus = halGetFluidModel(HAL_FLUID_AIR_MAGNUS);
  water = halGetLiquidDrag(); crr = halGetRollingResistance(); drag = halGetFluidModel(HAL_FLUID_AIR_DRAG);
} }"));

            Assert.That(g[0], Is.EqualTo(0));
            Assert.That(g[1], Is.EqualTo(2.5f));
            Assert.That(g[2], Is.EqualTo(3.0f));
            Assert.That(g[3], Is.EqualTo(0));
            Assert.That(g[4], Is.EqualTo(4.0f));
            Assert.That((float)g[5], Is.EqualTo(0.01f).Within(1e-6f));
            Assert.That(g[6], Is.EqualTo(1), "the bits that were not named are as they were");
        }

        /// <summary>
        /// halSetFluidModel(flags, on) changes only the bits it names (as llSetStatus does); halGetFluidModel(flags) is TRUE only when every named bit is on; no bit named, or a bit that is not defined, reads FALSE
        /// and is ignored on a set.
        /// </summary>
        [Test]
        public void ASetChangesOnlyTheNamedBitsAndAGetWantsEveryNamedBitOn()
        {
            SceneObjectPart part = PhysicalCube();
            Run(part, @"default { state_entry() {
  halSetFluidModel(HAL_FLUID_AIR_DRAG | HAL_FLUID_LIQUID_DRAG, FALSE);
  halSetFluidModel(HAL_FLUID_LIQUID_DRAG, TRUE);
  halSetFluidModel(128, FALSE);
  halSetFluidModel(0, FALSE);
} }");
            Assert.That(SpinWait.SpinUntil(() => !part.PhysActor.GetFluidModel(FluidBits.AirDrag) && part.PhysActor.GetFluidModel(FluidBits.LiquidDrag), 5000), Is.True);

            object[] g = Globals(Run(part, @"
integer drag; integer liquid; integer both; integer none; integer undefined; integer mixed;
default { state_entry() {
  drag = halGetFluidModel(HAL_FLUID_AIR_DRAG);
  liquid = halGetFluidModel(HAL_FLUID_LIQUID_DRAG);
  both = halGetFluidModel(HAL_FLUID_AIR_DRAG | HAL_FLUID_LIQUID_DRAG);
  none = halGetFluidModel(0);
  undefined = halGetFluidModel(128);
  mixed = halGetFluidModel(HAL_FLUID_LIQUID_DRAG | 128);
} }"));

            Assert.That(g[0], Is.EqualTo(0), "air drag stayed off");
            Assert.That(g[1], Is.EqualTo(1), "liquid drag was switched back on");
            Assert.That(g[2], Is.EqualTo(0), "every named bit must be on");
            Assert.That(g[3], Is.EqualTo(0), "no bit named");
            Assert.That(g[4], Is.EqualTo(0), "a bit that is not defined is never on");
            Assert.That(g[5], Is.EqualTo(0), "nor is a get that names one");
            Assert.That(part.PhysActor.GetFluidModel(FluidBits.AirWind | FluidBits.AirBuoyancy | FluidBits.AirMagnus | FluidBits.LiquidCurrent | FluidBits.LiquidBuoyancy), Is.True, "and nothing else changed");
        }

        [Test]
        public void HalDefaultGivesAnOverrideUp()
        {
            SceneObjectPart part = PhysicalCube();
            Run(part, @"default { state_entry() { halSetAirPressureCoefficient(7.0); halSetLiquidDrag(7.0); halSetRollingResistance(0.5); } }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.RollingResistanceOverride == 0.5f && part.PhysActor.AirPressureScale == 7f, 5000), Is.True);

            Run(part, @"default { state_entry() { halSetAirPressureCoefficient(HAL_DEFAULT); halSetLiquidDrag(HAL_DEFAULT); halSetRollingResistance(HAL_DEFAULT); } }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.RollingResistanceOverride == null && part.PhysActor.AirPressureScale == 1f, 5000), Is.True);
            Assert.That(part.PhysActor.LiquidDragScale, Is.EqualTo(1f));
        }

        /// <summary>The static friction is set apart from the dynamic one, which stays; the material becomes a custom one (a preset resolves to the code's table at every load).</summary>
        [Test]
        public void TheStaticFrictionIsSetApartFromTheDynamicOne()
        {
            SceneObjectPart part = PhysicalCube();
            float dynamicBefore = part.PhysActor.GetMaterial().DynamicFriction;
            float densityBefore = part.PhysActor.GetMaterial().Density;

            Run(part, @"default { state_entry() { halSetStaticFriction(0.9); } }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.GetMaterial().StaticFriction == 0.9f, 5000), Is.True);

            Assert.That(part.PhysActor.GetMaterial().DynamicFriction, Is.EqualTo(dynamicBefore), "the dynamic one is where it was");
            Assert.That(part.PhysActor.GetMaterial().Density, Is.EqualTo(densityBefore), "and so is everything else");
            Assert.That(part.PhysActor.GetMaterial().MaterialPreset, Is.EqualTo(Halcyon.Physics.Manager.MaterialDesc.NO_PRESET), "a custom material now");
            object[] g = Globals(Run(part, @"float f; default { state_entry() { f = halGetStaticFriction(); } }"));
            Assert.That(g[0], Is.EqualTo(0.9f));
        }

        /// <summary>Brief 82 item 3 (review finding F15): HAL_DEFAULT gives the static friction's override up, as it does for the other controls: the static value follows the dynamic one again. It was clamped to 0.</summary>
        [Test]
        public void TheDefaultGivesTheStaticFrictionOverrideUp()
        {
            SceneObjectPart part = PhysicalCube();
            float dynamicBefore = part.PhysActor.GetMaterial().DynamicFriction;

            Run(part, @"default { state_entry() { halSetStaticFriction(0.9); halSetStaticFriction(HAL_DEFAULT); } }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.GetMaterial().StaticFriction == dynamicBefore, 5000), Is.True, "static is the dynamic value again, not 0 and not 0.9 (it is " + part.PhysActor.GetMaterial().StaticFriction + ")");

            Assert.That(part.PhysActor.GetMaterial().DynamicFriction, Is.EqualTo(dynamicBefore), "the dynamic one is where it was");

            Run(part, @"default { state_entry() { halSetStaticFriction(0.9); halSetStaticFriction(-3.0); } }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.GetMaterial().StaticFriction == dynamicBefore, 5000), Is.True, "any negative number is the default, as for the other controls");
        }

        /// <summary>
        /// Brief 82 item 3 (review finding F19): a control set on a prim that is not physical is kept (as llSetBuoyancy's is) and asks for the object to be saved, so that a region restart before anything
        /// else saves the group does not lose it; it takes effect when the prim becomes physical, with no script restart.
        /// </summary>
        [Test]
        public void AControlSetOnAPrimThatIsNotPhysicalIsSavedAndTakesEffectWhenItBecomesPhysical()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 1f, 1f);
            World.m_physicalPrim = true;
            SceneObjectPart part = new SceneObjectPart(Owner, shape, new Vector3(110f, 100f, 200f), Quaternion.Identity, Vector3.Zero, false);
            part.Name = "Still cube";
            part.OwnerID = Owner;
            SceneObjectGroup group = new SceneObjectGroup(part);
            World.AddNewSceneObject(group, false);
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor != null, 5000), Is.True, "the setup: a body");
            Assert.That(part.PhysActor.IsPhysical, Is.False, "the setup: not physical");

            group.HasGroupChanged = false;
            byte[] before = part.SerializedPhysicsData;

            Run(part, @"default { state_entry() { halSetAirPressureCoefficient(3.0); halSetFluidModel(HAL_FLUID_AIR_WIND, FALSE); } }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.AirPressureScale == 3f, 5000), Is.True, "kept on the body that is not physical");

            Assert.That(SpinWait.SpinUntil(() => group.HasGroupChanged, 5000), Is.True, "and the object is marked to be saved");
            Assert.That(part.SerializedPhysicsData, Is.Not.EqualTo(before), "with the blob that carries it");

            part.UpdatePrimFlags(true, false, false, false, null);   // physical now, with no script restart
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor != null && part.PhysActor.IsPhysical, 5000), Is.True, "the setup: physical now");
            Assert.That(part.PhysActor.AirPressureScale, Is.EqualTo(3f), "in effect");
            Assert.That(part.PhysActor.GetFluidModel(FluidBits.AirWind), Is.False, "and so is the fluid model");
        }

        [Test]
        public void ARangeIsHeldTo()
        {
            SceneObjectPart part = PhysicalCube();
            Run(part, @"default { state_entry() { halSetAirSkinFriction(5000.0); halSetRollingResistance(9.0); } }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.RollingResistanceOverride == 1f, 5000), Is.True);
            Assert.That(part.PhysActor.AirSkinFrictionScale, Is.EqualTo(100f));
        }

        /// <summary>A call from any prim of a linkset sets the object's body, as llSetBuoyancy does.</summary>
        [Test]
        public void ACallFromAChildSetsTheObjectsBody()
        {
            SceneObjectPart root = PhysicalCube();
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            SceneObjectPart child = new SceneObjectPart(Owner, shape, new Vector3(101f, 100f, 200f), Quaternion.Identity, Vector3.Zero, false);
            child.Name = "Child";
            child.OwnerID = Owner;
            root.ParentGroup.AddPart(child);
            child.LinkNum = 2;

            Run(child, @"default { state_entry() { halSetLiquidDrag(3.0); } }");

            Assert.That(SpinWait.SpinUntil(() => root.PhysActor.LiquidDragScale == 3f, 5000), Is.True);
        }

        /// <summary>No iw name has been added, and the compiler's own tables hold the functions in step (the table check of the Phlox tests).</summary>
        [Test]
        public void TheScriptCompilesAgainstTheNewNames()
        {
            Assert.That(Compiles(@"default { state_entry() { halSetFluidModel(HAL_FLUID_AIR_WIND, TRUE); integer b = halGetFluidModel(HAL_FLUID_LIQUID_CURRENT); float f = halGetLiquidDrag() + HAL_DEFAULT; } }"), Is.True);
            Assert.That(Compiles(@"default { state_entry() { iwSetFluidModel(1, TRUE); } }"), Is.False, "no iw name");
        }
    }
}
