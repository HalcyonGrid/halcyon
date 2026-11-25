using System;
using System.Linq;
using Halcyon.Physics.Manager;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The mass of a linkset in the physics layer (brief 75; tests/Fixtures/sl-linkset-mass.txt, ADR physics/0005, Amendment 2026-11-24 (linkset mass)): the root's mass is the whole object's, every part has
    /// its own share (<see cref="JoltPrim.OwnMass"/>, what a script reads of a child prim), and a density set on one prim is that prim's, as a script's llSetPhysicsMaterial in Second Life. The scripting layer's
    /// side (the functions and Second Life's replayed answers) is tests/Halcyon.Scripting.Tests/LslLinksetMassTests.cs.
    /// </summary>
    public partial class JoltPrimTests
    {
        private const string LinksetMassFixture = "sl-linkset-mass.txt";

        private static MaterialDesc MaterialAsked(float density, float friction, float restitution)
        {
            return new MaterialDesc { Density = density, StaticFriction = friction, DynamicFriction = friction / 1.75f, Restitution = restitution, GravityMultiplier = 1f, MaterialPreset = MaterialDesc.NO_PRESET };
        }

        /// <summary>The density of Second Life's check (every prim material was 1000 kg/m^3 there, measured): the kit's boxes have it so that the fixture's masses are the expected ones.</summary>
        private static readonly Material SecondLifeDensity = new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, Material.WOOD.Restitution, 1000f);

        /// <summary>The kit of Second Life's linkset check: three 0.5 m boxes, a root and two children.</summary>
        private JoltPrim[] LinkedKit(bool physical)
        {
            Vector3 size = new Vector3(0.5f, 0.5f, 0.5f);
            Vector3 at = new Vector3(60f, 60f, Ground + 5f);
            JoltScene.AddPrimShapeFlags flags = physical ? JoltScene.AddPrimShapeFlags.Physical : JoltScene.AddPrimShapeFlags.None;
            JoltPrim root = AddBox(at, size, flags, SecondLifeDensity);
            JoltPrim[] kit = { root, AddBox(at + new Vector3(0f, 0f, 1.296f), size, flags, SecondLifeDensity), AddBox(at + new Vector3(-0.676f, 0f, 1.296f), size, flags, SecondLifeDensity) };
            kit[1].LinkToNewParent(root, new Vector3(0f, 0f, 1.296f), Quaternion.Identity);
            WaitForLink(root, kit[1]);
            kit[2].LinkToNewParent(root, new Vector3(-0.676f, 0f, 1.296f), Quaternion.Identity);
            WaitForLink(root, kit[2]);
            WaitFor(kit);
            return kit;
        }

        /// <summary>
        /// Second Life's linkset (3.75 for llGetMass, 375 for llGetMassMKS, 1.25 for each child's key): the root's mass is the sum of the three boxes, each part's own mass is its box's, in kilograms the
        /// fixture's llGetMassMKS. Physical and not physical alike.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void TheRootsMassIsTheWholeObjectsAndEveryPartHasItsOwn(bool physical)
        {
            SecondLifeResultLine c = SecondLifeResultLines.Read(LinksetMassFixture).Single(l => l.Id == (physical ? "k-ph-base" : "k-np-mat-root-metal"));
            JoltPrim[] kit = LinkedKit(physical);
            Seconds(0.2f);

            Assert.That(kit[0].Mass, Is.EqualTo(c.Float("mks")).Within(c.Float("mks") * 0.001f), "the whole object, as llGetMassMKS in Second Life");
            float own = c.Float("mks") / 3f;   // the three boxes are alike (Second Life: 1.25 each, 100 times that in kilograms)
            foreach (JoltPrim part in kit)
                Assert.That(part.OwnMass, Is.EqualTo(own).Within(own * 0.001f), "the part's own mass");
            Assert.That(kit[0].OwnMass + kit[1].OwnMass + kit[2].OwnMass, Is.EqualTo(kit[0].Mass).Within(kit[0].Mass * 0.001f), "the parts add up to the object");
        }

        /// <summary>
        /// A density set on the root, as llSetPhysicsMaterial(DENSITY, ..., 5000.0) in the root's script, is the root's alone: the box is 625 kg, the children stay 125 kg each, the linkset is 875 kg (Second Life:
        /// 8.75 in its unit, k-np-dens5000), whether it is physical or not.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void ADensityAskedForTheRootIsTheRootsAlone(bool physical)
        {
            SecondLifeResultLine c = SecondLifeResultLines.Read(LinksetMassFixture).Single(l => l.Id == (physical ? "k-ph-dens5000" : "k-np-dens5000"));
            JoltPrim[] kit = LinkedKit(physical);

            kit[0].SetMaterial(MaterialAsked(5000f, 0.6f, 0.5f), true, MaterialChanges.Density);
            WaitFor(kit);
            Seconds(0.2f);

            float[] ol = c.Text("ol").Split('/').Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            float kilogramsPerSecondLifeUnit = c.Float("mks") / c.Float("m");   // 100: the fixture's two units
            Assert.That(kit[0].Mass, Is.EqualTo(c.Float("mks")).Within(c.Float("mks") * 0.001f), "the linkset: 875 kg, not 1875");
            Assert.That(kit[0].OwnMass, Is.EqualTo(5000f * 0.125f).Within(0.5f), "the root's box");
            Assert.That(kit[1].OwnMass, Is.EqualTo(ol[1] * kilogramsPerSecondLifeUnit).Within(0.2f), "a child's box kept its density");
            Assert.That(kit[2].OwnMass, Is.EqualTo(ol[2] * kilogramsPerSecondLifeUnit).Within(0.2f));
            Assert.That(kit[1].GetMaterial().Density, Is.EqualTo(SecondLifeDensity.Density));
        }

        /// <summary>A density asked for from a child prim is that child's: the root and the other child keep theirs.</summary>
        [Test]
        public void ADensityAskedForAChildIsTheChildsAlone()
        {
            JoltPrim[] kit = LinkedKit(true);

            kit[1].SetMaterial(MaterialAsked(5000f, 0.6f, 0.5f), true, MaterialChanges.Density);
            WaitFor(kit);
            Seconds(0.2f);

            Assert.That(kit[1].OwnMass, Is.EqualTo(625f).Within(0.5f));
            Assert.That(kit[0].OwnMass, Is.EqualTo(125f).Within(0.2f));
            Assert.That(kit[2].OwnMass, Is.EqualTo(125f).Within(0.2f));
            Assert.That(kit[0].Mass, Is.EqualTo(875f).Within(0.9f));
        }

        /// <summary>
        /// What was not asked for is left as each prim has it: a density from the root's script does not give the children the root's friction and restitution (the call carried the root's own, as every
        /// llSetPhysicsMaterial carries the prim's current values for the ones it does not change), and a restitution asked for the object reaches every prim and nothing else of theirs changes.
        /// </summary>
        [Test]
        public void OnlyTheValuesAskedForReachTheOtherPartsOfTheObject()
        {
            JoltPrim[] kit = LinkedKit(true);
            kit[1].SetMaterial(MaterialAsked(SecondLifeDensity.Density, 2.0f, 0.1f), false, MaterialChanges.All);   // a child with a friction and a restitution of its own
            WaitFor(kit);
            float childFriction = kit[1].GetMaterial().DynamicFriction, childRestitution = kit[1].GetMaterial().Restitution;
            Assert.That(childRestitution, Is.EqualTo(0.1f), "the setup");

            kit[0].SetMaterial(MaterialAsked(5000f, 0.6f, 0.5f), true, MaterialChanges.Density);
            WaitFor(kit);

            Assert.That(kit[1].GetMaterial().DynamicFriction, Is.EqualTo(childFriction), "the child's friction is its own");
            Assert.That(kit[1].GetMaterial().Restitution, Is.EqualTo(childRestitution), "and its restitution");

            kit[0].SetMaterial(MaterialAsked(1000f, 0.6f, 0.9f), true, MaterialChanges.Restitution);
            WaitFor(kit);

            Assert.That(kit[1].GetMaterial().Restitution, Is.EqualTo(0.9f), "an asked-for value reaches the whole object");
            Assert.That(kit[2].GetMaterial().Restitution, Is.EqualTo(0.9f));
            Assert.That(kit[1].GetMaterial().DynamicFriction, Is.EqualTo(childFriction), "and nothing else of the child's changes");
            Assert.That(kit[0].GetMaterial().Density, Is.EqualTo(5000f), "nor does the root's density");
        }

        /// <summary>
        /// A material set for one prim only (what llSetPhysicsMaterial asks, brief 77: it takes no link number, so it is the calling prim's) takes the masked values of the target and leaves the
        /// target's others and every other prim's as they are, from the root and from a child.
        /// </summary>
        [TestCase(0)]
        [TestCase(1)]
        public void AMaterialForOnePrimChangesThatPrimsMaskedValuesAlone(int target)
        {
            JoltPrim[] kit = LinkedKit(true);
            JoltPrim hit = kit[target];
            float[] before = kit.Select(p => p.GetMaterial().DynamicFriction).ToArray();

            hit.SetMaterial(
                new MaterialDesc { Density = 2000f, StaticFriction = 1.5f, DynamicFriction = 1.5f / 1.75f, Restitution = 0.9f, GravityMultiplier = 2.5f, MaterialPreset = MaterialDesc.NO_PRESET },
                false, MaterialChanges.Restitution | MaterialChanges.GravityMultiplier);
            WaitFor(kit);
            System.Threading.SpinWait.SpinUntil(() => hit.GetMaterial().Restitution == 0.9f, 5000);

            Assert.That(hit.GetMaterial().Restitution, Is.EqualTo(0.9f));
            Assert.That(hit.GetMaterial().GravityMultiplier, Is.EqualTo(2.5f));
            Assert.That(hit.GetMaterial().DynamicFriction, Is.EqualTo(before[target]), "what was not asked for is the prim's own");
            Assert.That(hit.GetMaterial().Density, Is.EqualTo(SecondLifeDensity.Density));
            foreach (JoltPrim other in kit.Where(p => p != hit))
            {
                Assert.That(other.GetMaterial().Restitution, Is.EqualTo(Material.WOOD.Restitution), "the other prims keep their own");
                Assert.That(other.GetMaterial().GravityMultiplier, Is.EqualTo(1f));
            }
        }

        /// <summary>A prim with no body of its own has an infinite <see cref="JoltPrim.Mass"/> (it is a part of its root's body): a script reads <see cref="JoltPrim.OwnMass"/> of it, which is finite.</summary>
        [Test]
        public void AChildHasNoBodyButHasAFiniteOwnMass()
        {
            JoltPrim[] kit = LinkedKit(true);

            Assert.That(float.IsInfinity(kit[1].Mass), Is.True, "the part is not a body");
            Assert.That(float.IsFinite(kit[1].OwnMass) && kit[1].OwnMass > 0f, Is.True);
        }
    }
}
