using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.Compiler;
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
            "halSetFeelsWind", "halGetFeelsWind", "halSetAirPressureCoefficient", "halGetAirPressureCoefficient", "halSetAirSkinFriction", "halGetAirSkinFriction",
            "halSetMagnus", "halGetMagnus", "halSetWaterDrag", "halGetWaterDrag", "halSetStaticFriction", "halGetStaticFriction", "halSetRollingResistance", "halGetRollingResistance",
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

        [Test]
        public void TheDefaultsAreWhatNoScriptSet()
        {
            SceneObjectPart part = PhysicalCube();
            object[] g = Globals(Run(part, @"
integer feels; float cp; float cf; integer magnus; float water; float crr; float sf;
default { state_entry() {
  feels = halGetFeelsWind(); cp = halGetAirPressureCoefficient(); cf = halGetAirSkinFriction(); magnus = halGetMagnus();
  water = halGetWaterDrag(); crr = halGetRollingResistance(); sf = halGetStaticFriction();
} }"));

            Assert.That(g[0], Is.EqualTo(1), "feels the wind");
            Assert.That(g[1], Is.EqualTo(1.0f));
            Assert.That(g[2], Is.EqualTo(1.0f));
            Assert.That(g[3], Is.EqualTo(1), "Magnus on");
            Assert.That(g[4], Is.EqualTo(1.0f));
            Assert.That((float)g[5], Is.EqualTo(-1.0f), "no rolling resistance of its own: HAL_DEFAULT");
            Assert.That((float)g[6], Is.EqualTo(part.PhysActor.GetMaterial().StaticFriction).Within(1e-5f), "the material's own static friction");
        }

        [Test]
        public void TheSettersSetAndTheGettersRead()
        {
            SceneObjectPart part = PhysicalCube();
            Run(part, @"default { state_entry() {
  halSetFeelsWind(FALSE); halSetAirPressureCoefficient(2.5); halSetAirSkinFriction(3.0); halSetMagnus(FALSE); halSetWaterDrag(4.0); halSetRollingResistance(0.01);
} }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.WaterDragScale == 4.0f && part.PhysActor.RollingResistanceOverride == 0.01f && !part.PhysActor.FeelsWind, 5000), Is.True, "the physics thread took them");

            object[] g = Globals(Run(part, @"
integer feels; float cp; float cf; integer magnus; float water; float crr;
default { state_entry() {
  feels = halGetFeelsWind(); cp = halGetAirPressureCoefficient(); cf = halGetAirSkinFriction(); magnus = halGetMagnus(); water = halGetWaterDrag(); crr = halGetRollingResistance();
} }"));

            Assert.That(g[0], Is.EqualTo(0));
            Assert.That(g[1], Is.EqualTo(2.5f));
            Assert.That(g[2], Is.EqualTo(3.0f));
            Assert.That(g[3], Is.EqualTo(0));
            Assert.That(g[4], Is.EqualTo(4.0f));
            Assert.That((float)g[5], Is.EqualTo(0.01f).Within(1e-6f));
        }

        [Test]
        public void HalDefaultGivesAnOverrideUp()
        {
            SceneObjectPart part = PhysicalCube();
            Run(part, @"default { state_entry() { halSetAirPressureCoefficient(7.0); halSetWaterDrag(7.0); halSetRollingResistance(0.5); } }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.RollingResistanceOverride == 0.5f && part.PhysActor.AirPressureScale == 7f, 5000), Is.True);

            Run(part, @"default { state_entry() { halSetAirPressureCoefficient(HAL_DEFAULT); halSetWaterDrag(HAL_DEFAULT); halSetRollingResistance(HAL_DEFAULT); } }");
            Assert.That(SpinWait.SpinUntil(() => part.PhysActor.RollingResistanceOverride == null && part.PhysActor.AirPressureScale == 1f, 5000), Is.True);
            Assert.That(part.PhysActor.WaterDragScale, Is.EqualTo(1f));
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

            Run(child, @"default { state_entry() { halSetWaterDrag(3.0); } }");

            Assert.That(SpinWait.SpinUntil(() => root.PhysActor.WaterDragScale == 3f, 5000), Is.True);
        }

        /// <summary>No iw name has been added, and the compiler's own tables hold the functions in step (the table check of the Phlox tests).</summary>
        [Test]
        public void TheScriptCompilesAgainstTheNewNames()
        {
            Assert.That(Compiles(@"default { state_entry() { halSetFeelsWind(TRUE); float f = halGetWaterDrag() + HAL_DEFAULT; } }"), Is.True);
            Assert.That(Compiles(@"default { state_entry() { iwSetFeelsWind(TRUE); } }"), Is.False, "no iw name");
        }
    }
}
