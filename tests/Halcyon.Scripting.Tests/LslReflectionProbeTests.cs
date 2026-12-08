using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>PRIM_REFLECTION_PROBE</c> and its three flags (handoff brief 123 item B5, parity batch S1-8): <c>[PRIM_REFLECTION_PROBE, integer enable, float ambiance, float clip_distance, integer flags]</c> sets the
    /// viewer's reflection probe parameter of a prim, and a get answers the same four. Through the real compiler and VM on the three-prim kit; what is stored is <c>ReflectionProbeStorageTests</c>'s.
    /// </summary>
    [TestFixture]
    public class LslReflectionProbeTests : LslLinksetFixture
    {
        private SceneObjectPart[] kit;
        private SceneObjectPart root => kit[0];

        [SetUp]
        public void SetUpKit()
        {
            SceneObjectPart[] made = Kit(false);
            kit = new[] { made[0], made[0].ParentGroup.GetLinkNumPart(2), made[0].ParentGroup.GetLinkNumPart(3) };
        }

        private object[] Globals(SceneObjectPart host, string declarations, string body)
        {
            return Run(host, declarations + " default { state_entry() { " + body + " } }").ScriptState.Globals;
        }

        private object[] Probe(SceneObjectPart host, string set, string get = "llGetPrimitiveParams([PRIM_REFLECTION_PROBE])")
        {
            object[] g = Globals(host, "list r;", set + " r = " + get + ";");
            return ((LSLList)g[0]).Data;
        }

        [Test]
        public void TheConstantsHaveSecondLifesValues()
        {
            string[] names = { "PRIM_REFLECTION_PROBE", "PRIM_REFLECTION_PROBE_BOX", "PRIM_REFLECTION_PROBE_DYNAMIC", "PRIM_REFLECTION_PROBE_MIRROR" };
            string globals = string.Join(" ", names.Select((n, i) => "integer g" + i + ";"));
            string body = string.Join(" ", names.Select((n, i) => "g" + i + " = " + n + ";"));

            Assert.That(Run(globals + " default { state_entry() { " + body + " } }").ScriptState.Globals, Is.EqualTo(new object[] { 44, 1, 2, 4 }));
        }

        [Test]
        public void APrimThatIsNoProbeAnswersOffAndZeros()
        {
            Assert.That(Probe(root, ""), Is.EqualTo(new object[] { 0, 0f, 0f, 0 }));
        }

        [Test]
        public void AProbeReadsBackWhatItWasSet()
        {
            object[] read = Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 0.5, 10.0, PRIM_REFLECTION_PROBE_BOX | PRIM_REFLECTION_PROBE_MIRROR]);");

            Assert.That(read, Is.EqualTo(new object[] { 1, 0.5f, 10f, 5 }));
            Assert.That((root.Shape.ReflectionProbeEntry, root.Shape.ReflectionProbeAmbiance, root.Shape.ReflectionProbeClipDistance, root.Shape.ReflectionProbeFlags), Is.EqualTo((true, 0.5f, 10f, (byte)5)));
            Assert.That(root.Shape.ExtraParams[0], Is.EqualTo(1), "it is in the extra parameters a viewer is sent");
        }

        [Test]
        public void TheThreeFlagsAreEachTheirOwnBit()
        {
            Assert.That(Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 0.0, 0.0, PRIM_REFLECTION_PROBE_DYNAMIC]);"), Is.EqualTo(new object[] { 1, 0f, 0f, 2 }));
            Assert.That(Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 0.0, 0.0, PRIM_REFLECTION_PROBE_BOX | PRIM_REFLECTION_PROBE_DYNAMIC | PRIM_REFLECTION_PROBE_MIRROR]);"), Is.EqualTo(new object[] { 1, 0f, 0f, 7 }));
            Assert.That(Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 0.0, 0.0, 0]);"), Is.EqualTo(new object[] { 1, 0f, 0f, 0 }), "a probe with no flag is a sphere that images no avatar and is no mirror");
        }

        [Test]
        public void TurningItOffTakesItOffAndKeepsNothing()
        {
            Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 5.0, 6.0, 7]);");

            object[] read = Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, FALSE, 5.0, 6.0, 7]);");

            Assert.That(read, Is.EqualTo(new object[] { 0, 0f, 0f, 0 }));
            Assert.That(root.Shape.ReflectionProbeEntry, Is.False);
            Assert.That(root.Shape.ExtraParams, Is.EqualTo(new byte[] { 0 }), "and the viewers are sent no parameter");
        }

        [Test]
        public void AnyNonZeroEnableTurnsItOn()
        {
            Assert.That(Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, 2, 1.0, 1.0, 0]);"), Is.EqualTo(new object[] { 1, 1f, 1f, 0 }));
        }

        [Test]
        public void ValuesOutOfRangeAreBroughtIntoRange()
        {
            Assert.That(Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 500.0, -3.0, 255]);"), Is.EqualTo(new object[] { 1, 100f, 0f, 7 }));
            Assert.That(Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, -1.0, 99999.0, -1]);"), Is.EqualTo(new object[] { 1, 0f, 1024f, 7 }));
        }

        [Test]
        public void ARuleThatEndsEarlySetsNothingAndTheCallIsNotAnError()
        {
            object[] read = Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 3.0, 4.0]);");

            Assert.That(read, Is.EqualTo(new object[] { 0, 0f, 0f, 0 }));
            Assert.That(Say.Debug, Is.Empty, "the other rules of Halcyon's setter end quietly when they run out");
        }

        [Test]
        public void TheRulesAfterOneAreStillApplied()
        {
            object[] g = Globals(root, "list r; string d;", "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 1.0, 2.0, 1, PRIM_DESC, \"after\"]); r = llGetPrimitiveParams([PRIM_REFLECTION_PROBE]); d = llGetObjectDesc();");

            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 1, 1f, 2f, 1 }));
            Assert.That(g[1].ToString(), Is.EqualTo("after"));
        }

        [Test]
        public void ALinkSetCallSetsEveryPrimAndAGetReadsOne()
        {
            Globals(root, "", "llSetLinkPrimitiveParamsFast(LINK_SET, [PRIM_REFLECTION_PROBE, TRUE, 2.0, 30.0, PRIM_REFLECTION_PROBE_BOX]);");
            Assert.That(kit.Select(p => (p.Shape.ReflectionProbeEntry, p.Shape.ReflectionProbeAmbiance, p.Shape.ReflectionProbeClipDistance, p.Shape.ReflectionProbeFlags)),
                Is.All.EqualTo((true, 2f, 30f, (byte)1)));

            Globals(root, "", "llSetLinkPrimitiveParamsFast(2, [PRIM_REFLECTION_PROBE, FALSE, 0.0, 0.0, 0]);");
            Assert.That(kit.Select(p => p.Shape.ReflectionProbeEntry), Is.EqualTo(new[] { true, false, true }));

            object[] g = Globals(root, "list r;", "r = llGetLinkPrimitiveParams(3, [PRIM_REFLECTION_PROBE]);");
            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 1, 2f, 30f, 1 }));
        }

        [Test]
        public void SettingItMarksTheObjectChangedSoItIsStored()
        {
            root.ParentGroup.HasGroupChanged = false;

            Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 1.0, 2.0, 3]);");

            Assert.That(root.ParentGroup.HasGroupChanged, Is.True, "so it is stored with the object");
        }

        [Test]
        public void AViewersEditIsWhatAScriptReads()
        {
            byte[] data = System.BitConverter.GetBytes(0.75f).Concat(System.BitConverter.GetBytes(20f)).Concat(new byte[] { 2 }).ToArray();
            root.UpdateExtraParam(PrimitiveBaseShape.ReflectionProbeParamType, true, data);

            Assert.That(Probe(root, ""), Is.EqualTo(new object[] { 1, 0.75f, 20f, 2 }));

            root.UpdateExtraParam(PrimitiveBaseShape.ReflectionProbeParamType, false, new byte[0]);
            Assert.That(Probe(root, ""), Is.EqualTo(new object[] { 0, 0f, 0f, 0 }));
        }

        [Test]
        public void TheViewersAreSentWhatTheScriptSet()
        {
            Probe(root, "llSetPrimitiveParams([PRIM_REFLECTION_PROBE, TRUE, 5.0, 6.0, 4]);");

            byte[] sent = root.Shape.ExtraParams;

            Assert.That(System.Convert.ToHexString(sent), Is.EqualTo("01" + "9000" + "09000000" + "0000A040" + "0000C040" + "04"));
        }
    }
}
