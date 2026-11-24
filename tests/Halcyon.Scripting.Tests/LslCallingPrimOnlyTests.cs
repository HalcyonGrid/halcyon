using System;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The audit of brief 77 (the owner's rule of 2026-11-24: a function that takes no link number acts on the prim that holds the script; one that takes a link number does as the LSL wiki documents).
    /// The per-prim physics and material setters and the per-prim appearance setters of the same shape, called from the root's script and from a child's on the three-box linkset: the prim that
    /// holds the script changes and the other two do not. Pins, not fixes: these held before brief 77 (the one that did not, llSetPhysicsMaterial, is LslPhysicsMaterialCallingPrimTests).
    /// </summary>
    [TestFixture]
    public class LslCallingPrimOnlyTests : LslLinksetFixture
    {
        /// <summary>The script, the prim it runs in (0 root, 1 and 2 children), what to read of a prim, how it reads the home value and the changed one.</summary>
        private static void CallingPrimOnly(LslCallingPrimOnlyTests t, string script, int caller, Func<SceneObjectPart, object> read, object home, object changed)
        {
            SceneObjectPart[] kit = t.Kit(true);
            foreach (SceneObjectPart p in kit)
                Assert.That(read(p), Is.EqualTo(home), p.Name + ": the setup, the home value");

            t.Run(kit[caller], "default { state_entry() { " + script + " } }");
            Assert.That(SpinWait.SpinUntil(() => Equals(read(kit[caller]), changed), 5000), Is.True, "the calling prim takes the change");
            Thread.Sleep(300);   // so that a wrong write to the others has landed

            for (int n = 0; n < 3; n++)
                Assert.That(read(kit[n]), Is.EqualTo(n == caller ? changed : home), kit[n].Name + (n == caller ? ": the calling prim" : ": not the calling prim"));
        }

        [TestCase(0)]
        [TestCase(1)]
        public void PrimMaterialOfLlSetPrimitiveParamsIsTheCallingPrims(int caller)
        {
            CallingPrimOnly(this, "llSetPrimitiveParams([PRIM_MATERIAL, PRIM_MATERIAL_METAL]);", caller, p => p.PhysActor.GetMaterial().Restitution,
                Halcyon.Physics.Material.WOOD.Restitution, Halcyon.Physics.Material.METAL.Restitution);
        }

        [TestCase(0)]
        [TestCase(1)]
        public void PrimPhysicsShapeTypeOfLlSetPrimitiveParamsIsTheCallingPrims(int caller)
        {
            CallingPrimOnly(this, "llSetPrimitiveParams([PRIM_PHYSICS_SHAPE_TYPE, PRIM_PHYSICS_SHAPE_CONVEX]);", caller, p => p.Shape.PreferredPhysicsShape,
                PhysicsShapeType.Prim, PhysicsShapeType.ConvexHull);
        }

        [TestCase(0)]
        [TestCase(2)]
        public void LlSetColorAndLlSetAlphaAreTheCallingPrims(int caller)
        {
            CallingPrimOnly(this, "llSetColor(<0.0, 1.0, 0.0>, ALL_SIDES); llSetAlpha(0.25, ALL_SIDES);", caller, p => Math.Round(p.Shape.Textures.GetFace(0).RGBA.G * 100) + "/" + Math.Round(p.Shape.Textures.GetFace(0).RGBA.A * 100),
                "100/100", "100/25");
        }

        [TestCase(0)]
        [TestCase(1)]
        public void LlSetClickActionAndPrimNameAreTheCallingPrims(int caller)
        {
            CallingPrimOnly(this, "llSetClickAction(CLICK_ACTION_SIT); llSetObjectName(\"Renamed\");", caller, p => p.ClickAction + "/" + (p.Name == "Renamed"),
                "0/False", "1/True");
        }
    }
}
