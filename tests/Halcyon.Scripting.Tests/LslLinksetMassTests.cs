using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Replays tests/Fixtures/sl-linkset-mass.txt: Second Life's answers for the mass of a linkset (brief 75: probe linkset-mass-probe, one script in the root prim of a three-cube linkset, run on
    /// the beta grid, 2026-11-24): llGetMass from the root is the whole linkset, llGetObjectMass of the root's key is the whole object and of a child's key that child's own mass, an unknown key
    /// is 0, a density set from the root script is the root's alone, a material changes no mass. Every expectation is a ratio to Second Life's own number (Halcyon's llGetMass is kilograms, a
    /// hundred times Second Life's, a decision that is the owner's: ADR physics/0005, Amendment 2026-11-24 (units)) or Second Life's llGetMassMKS, which Halcyon's llGetMassMKS answers too,
    /// so none of these tests changes with the unit. A child script's own mass is Documented, not Measured (the tool cannot put a script in a child prim).
    /// </summary>
    [TestFixture]
    public class LslLinksetMassTests : LslGapFixture
    {
        private const string Fixture = "sl-linkset-mass.txt";

        /// <summary>The kit's prims: a root and two children at the offsets the probe read (Second Life's three-cube kit of 0.5 m boxes).</summary>
        private static readonly Vector3[] ChildOffsets = { new Vector3(0f, 0f, 1.296f), new Vector3(-0.676f, 0f, 1.296f) };

        private static readonly Vector3 Start = new Vector3(100f, 100f, 40f);

        private static readonly Vector3 CubeSize = new Vector3(0.5f, 0.5f, 0.5f);

        /// <summary>The three prims of the kit, root first. A physical object is made physical before it is put in the world, as one stored physical is loaded, and its children are added after.</summary>
        private SceneObjectPart[] Kit(bool physical)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = CubeSize;
            World.m_physicalPrim = true;   // the test scene is made with physical prims off
            SceneObjectPart root = new SceneObjectPart(Owner, shape, Start, Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Root";
            root.OwnerID = Owner;
            SceneObjectGroup group = new SceneObjectGroup(root);
            if (physical) root.AddFlag(PrimFlags.Physics);
            World.AddNewSceneObject(group, false);

            List<SceneObjectPart> parts = new List<SceneObjectPart> { root };
            foreach (Vector3 offset in ChildOffsets)
            {
                PrimitiveBaseShape childShape = PrimitiveBaseShape.CreateBox();
                childShape.Scale = CubeSize;
                SceneObjectPart child = new SceneObjectPart(Owner, childShape, Start + offset, Quaternion.Identity, Vector3.Zero, false);
                child.Name = "Child" + parts.Count;
                child.OwnerID = Owner;
                SceneObjectGroup childGroup = new SceneObjectGroup(child);
                World.AddNewSceneObject(childGroup, false);
                group.LinkOtherGroupPrimsToThisGroup(childGroup);   // as a viewer's Link does: the child's body joins the root's
                parts.Add(child);
            }

            if (physical)
            {
                Assert.That(root.PhysActor, Is.Not.Null, "the setup: the object has a physics body");
                Assert.That(root.PhysActor.IsPhysical, Is.True, "the setup: and it is physical");
            }
            return parts.ToArray();
        }

        /// <summary>The root's own mass is read from the physics thread: it takes a moment after a link or a density.</summary>
        private static void WaitForMassKg(SceneObjectPart root, float kilograms)
        {
            Assert.That(SpinWait.SpinUntil(() => Math.Abs(root.GetMass() - kilograms) <= kilograms * 0.001f, 5000), Is.True,
                "the object's mass should be " + kilograms + " kg, it is " + root.GetMass());
        }

        private static string Float(float f) { return f.ToString("R", CultureInfo.InvariantCulture); }

        private static float[] Parse(string joined)
        {
            return joined.Split('|').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        }

        private static float[] Slashed(string joined)
        {
            return joined.Split('/').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        }

        /// <summary>What the probe did before it read: a density of 5000 from the root script, metal on the root alone, or metal on every child alone.</summary>
        private static string SetScript(string set)
        {
            switch (set)
            {
                case "none": return "";
                case "density5000": return "llSetPhysicsMaterial(DENSITY, 0.0, 0.0, 0.0, 5000.0);";
                case "root-metal": return "llSetLinkPrimitiveParamsFast(LINK_ROOT, [PRIM_MATERIAL, PRIM_MATERIAL_METAL]);";
                case "kids-metal": return "llSetLinkPrimitiveParamsFast(LINK_ALL_CHILDREN, [PRIM_MATERIAL, PRIM_MATERIAL_METAL]);";
                default: throw new ArgumentException(set);
            }
        }

        /// <summary>The functions of the probe, in its order: llGetMass, llGetMassMKS, llGetObjectMass of the root's key, of each link's key, of NULL_KEY and of a fresh key.</summary>
        private const string ReadScript =
            "string r; default { state_entry() { r = llDumpList2String([llGetMass(), llGetMassMKS(), llGetObjectMass(llGetKey()), " +
            "llGetObjectMass(llGetLinkKey(1)), llGetObjectMass(llGetLinkKey(2)), llGetObjectMass(llGetLinkKey(3)), " +
            "llGetObjectMass(NULL_KEY), llGetObjectMass(llGenerateKey())], \"|\"); } }";

        private static IEnumerable<TestCaseData> SnapCases()
        {
            foreach (SecondLifeResultLine line in SecondLifeResultLines.WithPrefix(Fixture, "k-").Where(l => l.Text("call") == "snap"))
                yield return new TestCaseData(line).SetName(line.Id);
        }

        /// <summary>
        /// The eight cases of the probe, not physical and physical, each replayed on a three-box linkset and read by a script in the root. Second Life: llGetMass is the sum of the prims, llGetMassMKS
        /// is 100 times it, llGetObjectMass of the root's key is the same number (the whole object), of a child's key the child's own (the children kept density 1000 when the root's was set to
        /// 5000: the linkset's mass is 8.75 and not 18.75), of NULL_KEY and a random key 0, and no material, on the root or on the children, changes a mass. Second Life's first case answered 0.01
        /// for the two child keys (a freshly rezzed, never changed linkset, read at 0.5 and at 1.5 s; every later case 1.25): Halcyon answers the child's own mass there too, as its test marks.
        /// </summary>
        [TestCaseSource(nameof(SnapCases))]
        public void TheMassOfALinksetIsTheSumAndAChildKeyAnswersTheChildsOwn(SecondLifeResultLine c)
        {
            Assert.That(c.Int("ok"), Is.EqualTo(1), "the measurement was valid");
            Assert.That(c.Int("ph"), Is.EqualTo(c.Int("ph0")), "the physics state held for the whole case");
            bool physical = c.Int("ph") == 1;
            SceneObjectPart[] kit = Kit(physical);

            float sumMks = c.Float("mks");
            Run(kit[0], "default { state_entry() { " + SetScript(c.Text("set")) + " } }");
            WaitForMassKg(kit[0], sumMks);

            Interpreter i = Run(kit[0], ReadScript);
            float[] a = Parse((string)i.ScriptState.Globals[0]);
            float mass = a[0], mks = a[1], rootKey = a[2];
            float[] linkKeys = { a[3], a[4], a[5] };

            Assert.That(mks, Is.EqualTo(sumMks).Within(sumMks * 0.001f), c.Id + ": llGetMassMKS as Second Life's (the sum of the three prims)");
            Assert.That(rootKey, Is.EqualTo(mass).Within(mass * 0.0001f), "llGetObjectMass of the root's own key is llGetMass: the whole object");

            // every number in llGetMass's own unit, whichever it is: Second Life's, scaled by what Halcyon's llGetMass makes of the same sum
            float unit = mass / c.Float("m");
            float[] ol = Slashed(c.Text("ol"));
            float[] exl = Slashed(c.Text("exl"));
            float[] expected = new float[ol.Length];
            for (int n = 0; n < ol.Length; n++)
            {
                bool secondLifeFirstReading = c.Id == "k-np-base" && n > 0;
                expected[n] = unit * (secondLifeFirstReading ? exl[n] : ol[n]);
            }
            for (int n = 0; n < ol.Length; n++)
                Assert.That(linkKeys[n], Is.EqualTo(expected[n]).Within(expected[n] * 0.001f), c.Id + ": llGetObjectMass(llGetLinkKey(" + (n + 1) + ")), Second Life: " + ol[n]);

            Assert.That(a[6], Is.EqualTo(0f), "NULL_KEY");
            Assert.That(a[7], Is.EqualTo(0f), "a key of nothing");
            Assert.That(Say.Debug, Is.Empty);
        }

        private const string ChildReadScript =
            "string r; default { state_entry() { r = llDumpList2String([llGetMass(), llGetMassMKS(), llGetObjectMass(llGetKey()), llGetObjectMass(llGetLinkKey(1))], \"|\"); } }";

        /// <summary>
        /// A script in a child prim: llGetMass is that prim's own mass, not the linkset's (Second Life's own text for llGetMass: "the total linkset mass if called from the root, or the individual prim's mass if
        /// called from a child prim"). Documented, not Measured: the check's tool cannot put a script in a child. Halcyon answered infinity for a child (the part is not a body), and 0 when it had no body.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public void ALlGetMassInAChildPrimIsThatPrimsOwnMass(bool physical)
        {
            SecondLifeResultLine c = SecondLifeResultLines.Read(Fixture).Single(l => l.Id == (physical ? "k-ph-base" : "k-np-mat-root-metal"));
            SceneObjectPart[] kit = Kit(physical);
            WaitForMassKg(kit[0], c.Float("mks"));

            foreach (SceneObjectPart child in new[] { kit[1], kit[2] })
            {
                Interpreter i = Run(child, ChildReadScript);
                float[] a = Parse((string)i.ScriptState.Globals[0]);
                float mass = a[0], mks = a[1], ownKey = a[2], rootKey = a[3];

                Assert.That(float.IsFinite(mass) && mass > 0f, Is.True, child.Name + ": a number, " + mass);
                Assert.That(mks, Is.EqualTo(c.Float("mks") / 3f).Within(c.Float("mks") / 3f * 0.001f), child.Name + ": llGetMassMKS is one box's, 125 kg (Second Life's 1.25 x 100)");
                Assert.That(ownKey, Is.EqualTo(mass).Within(mass * 0.0001f), "llGetObjectMass of its own key is the same number");
                Assert.That(rootKey, Is.EqualTo(3f * mass).Within(mass * 0.001f), "the root's key is still the whole object: three boxes");
            }
        }

        /// <summary>
        /// A density set from a child's script is that child's: llSetPhysicsMaterial acts on the prim that holds the script (Documented; the check's density case was the root's script). The root's mass, the
        /// linkset's, then has that child at 5000 and the other prims as they were.
        /// </summary>
        [Test]
        public void ADensityFromAChildScriptIsTheChildsAlone()
        {
            SceneObjectPart[] kit = Kit(true);
            WaitForMassKg(kit[0], 375f);

            Run(kit[1], "default { state_entry() { llSetPhysicsMaterial(DENSITY, 0.0, 0.0, 0.0, 5000.0); } }");
            WaitForMassKg(kit[0], 125f + 125f + 625f);

            Interpreter i = Run(kit[0], ReadScript);
            float[] a = Parse((string)i.ScriptState.Globals[0]);
            float unit = a[0] / a[1];   // llGetMass over llGetMassMKS, whichever unit llGetMass is in
            Assert.That(a[3], Is.EqualTo(875f * unit).Within(0.9f * unit), "the root's key: the whole object, the root's box at its own density of 1000 and the two children");
            float[] kids = { a[4], a[5] };
            Array.Sort(kids);   // which link number the child has depends on the order the links were made
            Assert.That(kids[0], Is.EqualTo(125f * unit).Within(0.2f * unit), "the other child's did not change");
            Assert.That(kids[1], Is.EqualTo(625f * unit).Within(0.7f * unit), "the child's own is 5000");
        }

        /// <summary>
        /// A script's llSetPhysicsMaterial from the root: a density only; the children's friction and restitution (a metal child's) stay as they are, as the density of 5000 was not asked of them.
        /// </summary>
        [Test]
        public void ADensityFromTheRootScriptLeavesTheChildrensMaterialAlone()
        {
            SceneObjectPart[] kit = Kit(true);
            Run(kit[0], "default { state_entry() { llSetLinkPrimitiveParamsFast(LINK_ALL_CHILDREN, [PRIM_MATERIAL, PRIM_MATERIAL_METAL]); } }");
            Assert.That(SpinWait.SpinUntil(() => kit[1].PhysActor.GetMaterial().Restitution == Halcyon.Physics.Material.METAL.Restitution, 5000), Is.True, "the setup: a metal child");
            float friction = kit[1].PhysActor.GetMaterial().DynamicFriction;

            Run(kit[0], "default { state_entry() { llSetPhysicsMaterial(DENSITY, 0.0, 0.0, 0.0, 5000.0); } }");
            WaitForMassKg(kit[0], 875f);

            Assert.That(kit[1].PhysActor.GetMaterial().Restitution, Is.EqualTo(Halcyon.Physics.Material.METAL.Restitution));
            Assert.That(kit[1].PhysActor.GetMaterial().DynamicFriction, Is.EqualTo(friction));
        }
    }
}
