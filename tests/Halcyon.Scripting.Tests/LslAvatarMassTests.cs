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
    /// What a script reads as the mass of an avatar (brief 79b stage 1, ADR physics/0007 item 7): the one mass the sliders give, body mass index times the height squared, for
    /// <c>llGetObjectMass</c>, <c>iwGetObjectMassMKS</c> and an attachment's <c>llGetMass</c> alike, the same as the physics character weighs. It supersedes the law of brief 76 (94.43 kg for
    /// each metre of height, Second Life's measured <c>llGetObjectMass</c>), whose measurements stay in tests/Fixtures/sl-avatar-mass.txt as the record: Second Life's answers are replayed below
    /// as the record they are (they fit a straight line through the origin in the height, and Halcyon's do not), and the heights are used to build the shapes Halcyon's table gives a mass for.
    /// </summary>
    [TestFixture]
    public class LslAvatarMassTests : LslLinksetFixture
    {
        private const string Fixture = "sl-avatar-mass.txt";

        private int nextLocalId = 9700;

        /// <summary>Second Life: llGetMassMKS (kilograms) is a hundred times llGetMass and llGetObjectMass, whatever the object (ADR physics/0005, Amendment 2026-11-24 (units)).</summary>
        private const float SecondLifeMksPerMassUnit = 100f;

        /// <summary>The size of a box of the kit: its mass in kilograms (three boxes of 0.5 m of wood at 1000: 375 kg, Second Life's linkset check) is what a host's llGetMass is read against.</summary>
        private const float KitKilograms = 375f;

        private static float[] Parse(string joined)
        {
            return joined.Split('|').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        }

        private static IEnumerable<TestCaseData> AvatarCases(bool seated)
        {
            foreach (SecondLifeResultLine line in SecondLifeResultLines.Read(Fixture).Where(l => l.Text("call") == "avatar" && (l.Text("st") == "S") == seated))
                yield return new TestCaseData(line).SetName(line.Id);
        }

        private static IEnumerable<TestCaseData> StandingCases() { return AvatarCases(false); }

        private static IEnumerable<TestCaseData> SeatedCases() { return AvatarCases(true); }

        /// <summary>
        /// Visual parameters of a given height (shoes included) at the middle body mass index: body fat, thickness and the muscles at the middle, the four height sliders moved together
        /// (to the nearest byte, so the height is within a few millimetres of the one asked for).
        /// </summary>
        private static byte[] ShapeOfHeight(float height)
        {
            byte[] vp = new byte[AvatarAppearance.VISUALPARAM_COUNT];
            for (int i = 0; i < vp.Length; i++) vp[i] = 128;
            vp[AvatarBody.HeelHeight] = 0;
            vp[AvatarBody.PlatformHeight] = 0;
            float t = (height - 1.23077f) / (0.516945f + 0.072514f + 0.3836f + 0.076f);
            byte b = (byte)Math.Round(Math.Min(Math.Max(t, 0f), 1f) * 255f);
            foreach (int position in new[] { AvatarBody.BodyHeight, AvatarBody.HeadSize, AvatarBody.LegLength, AvatarBody.NeckLength })
                vp[position] = b;
            return vp;
        }

        /// <summary>An avatar in the region with the given sliders; the test scene gives it no physics body, as the answer is the sliders' and not the body's.</summary>
        private UUID Present(byte[] visualParams, bool child = false)
        {
            UUID id = UUID.Random();
            AvatarAppearance appearance = visualParams == null ? new AvatarAppearance(id) : new AvatarAppearance(id, null, null, visualParams);
            World.SceneContents.AddScenePresence(new ScenePresence(World, 256f, new MockClientAPI { AgentId = id, Scene = World })
            {
                UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = child, Appearance = appearance,
            });
            return id;
        }

        private float AppearanceMass(UUID avatar) { return World.GetScenePresence(avatar).Appearance.Mass; }

        /// <summary>A prim to host the script, with the mass the kit has: the numbers read from it say which unit llGetMass uses now.</summary>
        private SceneObjectPart UnitHost()
        {
            SceneObjectPart root = Kit(false)[0];
            Assert.That(SpinWait.SpinUntil(() => Math.Abs(root.GetMass() - KitKilograms) <= KitKilograms * 0.001f, 5000), Is.True, "the setup: the kit weighs " + KitKilograms + " kg, it is " + root.GetMass());
            return root;
        }

        private const string UnitScript = "string r; default { state_entry() { r = (string)llGetMass() + \"|\" + (string)llGetMassMKS(); } }";

        private float Unit(SceneObjectPart host)
        {
            float[] u = Parse((string)Run(host, UnitScript).ScriptState.Globals[0]);
            return u[0] / u[1];
        }

        private static string ReadScript(UUID avatar)
        {
            return "string r; default { state_entry() { vector s = llGetAgentSize(\"" + avatar + "\"); r = llDumpList2String([llGetObjectMass(\"" + avatar + "\"), iwGetObjectMassMKS(\"" + avatar + "\"), " +
                "s.x, s.y, s.z, llGetObjectMass(\"" + avatar + "\")], \"|\"); } }";
        }

        /// <summary>
        /// The eleven standing avatars of the probe, rebuilt as shapes of their heights at the middle index: llGetAgentSize is &lt;0.45, 0.6, height&gt; as in Second Life, and the mass is Halcyon's
        /// (22 x the height squared: 43.9 kg for the shortest of them, 109 for the tallest) where Second Life's was a constant times the height. The answer is the sliders' mass in
        /// iwGetObjectMassMKS, the same through llGetMass's unit in llGetObjectMass, and the same on the next read.
        /// </summary>
        [TestCaseSource(nameof(StandingCases))]
        public void TheMassOfAStandingAvatarIsItsSlidersMassAtTheHeightsOfTheSecondLifeAvatars(SecondLifeResultLine c)
        {
            Assert.That(c.Int("ok"), Is.EqualTo(1), "the measurement was valid");
            Vector3 size = c.Vector("sz0");
            Assert.That(size.Z, Is.EqualTo(c.Float("h")), "the measurement: h is the size's z");

            SceneObjectPart host = UnitHost();
            float unit = Unit(host);
            byte[] sliders = ShapeOfHeight(size.Z);
            UUID avatar = Present(sliders);
            float expected = AvatarBody.Mass(sliders);

            float[] a = Parse((string)Run(host, ReadScript(avatar)).ScriptState.Globals[0]);
            Assert.That(a[1], Is.EqualTo(expected).Within(expected * 1e-5f), c.Id + ": iwGetObjectMassMKS in kilograms, the sliders' mass");
            Assert.That(a[0], Is.EqualTo(expected * unit).Within(expected * unit * 1e-5f), c.Id + ": llGetObjectMass in llGetMass's unit");
            Assert.That(a[5], Is.EqualTo(a[0]), "the same answer on the next read");
            Assert.That(expected, Is.EqualTo(AvatarBody.MassOf(size.Z, 22f)).Within(AvatarBody.MassOf(size.Z, 22f) * 0.015f), c.Id + ": the table's number for that height at the middle index (the byte's steps are the rest)");

            Assert.That(a[2], Is.EqualTo(0.45f).Within(1e-4f), "the width");
            Assert.That(a[3], Is.EqualTo(0.6f).Within(1e-4f), "the depth");
            Assert.That(a[4], Is.EqualTo(World.GetScenePresence(avatar).Appearance.AvatarHeight).Within(1e-4f), "the height llGetAgentSize gives is the appearance's, as before");
            Assert.That(a[4], Is.EqualTo(size.Z).Within(0.005f), "the shape has Second Life's height");
            Assert.That(Say.Debug, Is.Empty);
        }

        /// <summary>
        /// The one SEATED avatar of the probe: Second Life answered 0.9531 of its standing law for it, one sample, cause not known. Halcyon's mass is the sliders' whether the avatar sits or stands (a
        /// seated avatar's body is the same body), and llGetAgentSize is the standing size, as in Second Life; the case records the difference.
        /// </summary>
        [TestCaseSource(nameof(SeatedCases))]
        public void ASeatedAvatarHasTheSameMassAsItsSlidersGive(SecondLifeResultLine c)
        {
            SceneObjectPart host = UnitHost();
            float unit = Unit(host);
            byte[] sliders = ShapeOfHeight(c.Float("h"));
            UUID avatar = Present(sliders);
            float[] a = Parse((string)Run(host, ReadScript(avatar)).ScriptState.Globals[0]);

            float expected = AvatarBody.Mass(sliders);
            Assert.That(a[1], Is.EqualTo(expected).Within(expected * 1e-5f));
            Assert.That(a[0], Is.EqualTo(expected * unit).Within(expected * unit * 1e-5f));
            Assert.That(a[4], Is.EqualTo(c.Float("h")).Within(0.005f), "llGetAgentSize is the standing size, as in Second Life");
        }

        /// <summary>
        /// The record: Second Life's llGetObjectMass of a standing avatar is a constant times its height (brief 76), 94.43 in kilograms for each metre, fitted here from the eleven standing avatars of
        /// the fixture. It is no longer Halcyon's law; this keeps the measurement honest, and says how far Halcyon's number is from it at the middle shape.
        /// </summary>
        [Test]
        public void SecondLifesLawIsTheRecordInTheFixture()
        {
            List<SecondLifeResultLine> lines = SecondLifeResultLines.Read(Fixture).Where(l => l.Text("call") == "avatar" && l.Text("st") != "S").ToList();
            Assert.That(lines.Count, Is.EqualTo(11));
            double sumHM = lines.Sum(l => (double)l.Float("h") * l.Float("m0"));
            double sumHH = lines.Sum(l => (double)l.Float("h") * l.Float("h"));
            double fitted = SecondLifeMksPerMassUnit * sumHM / sumHH;
            Assert.That(fitted, Is.EqualTo(94.43).Within(0.005), "kilograms a metre, the fit through the origin of the 11 standing avatars");
            foreach (SecondLifeResultLine l in lines)
                Assert.That(l.Float("m0"), Is.EqualTo(0.9443f * l.Float("h")).Within(l.Float("m0") * 2e-4f), l.Id);

            // Halcyon's number at the middle sliders is lighter than Second Life's for the same height (67.8 kg at 1.755 m against 165.7), by design: a person's mass.
            float height = AvatarBody.HeightWithoutShoes(ShapeOfHeight(1.755f));
            Assert.That(AvatarBody.Mass(ShapeOfHeight(1.755f)), Is.LessThan(0.5f * 94.43f * height));
        }

        /// <summary>It is the sliders that make the mass, not the height alone: the same height with more body fat is heavier, and the same sliders are the same mass.</summary>
        [Test]
        public void TheMassFollowsTheSlidersNotTheHeightAlone()
        {
            SceneObjectPart host = UnitHost();
            byte[] slim = ShapeOfHeight(1.7f);
            byte[] heavy = (byte[])slim.Clone();
            heavy[AvatarBody.BodyFat] = 255;
            float[] one = Parse((string)Run(host, ReadScript(Present(slim))).ScriptState.Globals[0]);
            float[] two = Parse((string)Run(host, ReadScript(Present(heavy))).ScriptState.Globals[0]);
            float[] again = Parse((string)Run(host, ReadScript(Present((byte[])slim.Clone()))).ScriptState.Globals[0]);

            Assert.That(two[4], Is.EqualTo(one[4]).Within(1e-4f), "the same height");
            Assert.That(two[1], Is.GreaterThan(one[1] * 1.2f), "6 index points of 22: a quarter heavier");
            Assert.That(again[1], Is.EqualTo(one[1]), "the same sliders, the same mass");
        }

        /// <summary>An avatar that has had no appearance message has the default appearance's mass; a shape changed in the session changes the answer at once.</summary>
        [Test]
        public void TheDefaultAppearanceAndAShapeChangedInASessionHaveTheirOwnMasses()
        {
            SceneObjectPart host = UnitHost();
            UUID avatar = Present(null);
            float[] first = Parse((string)Run(host, ReadScript(avatar)).ScriptState.Globals[0]);
            Assert.That(first[1], Is.EqualTo(AvatarBody.DefaultMass).Within(1e-4f), "the default appearance's mass");

            byte[] changed = (byte[])World.GetScenePresence(avatar).Appearance.VisualParams.Clone();
            changed[AvatarBody.BodyFat] = 255;
            changed[AvatarBody.BodyHeight] = 255;
            World.GetScenePresence(avatar).Appearance.SetVisualParams(changed);
            float[] next = Parse((string)Run(host, ReadScript(avatar)).ScriptState.Globals[0]);
            Assert.That(next[1], Is.EqualTo(AvatarBody.Mass(changed)).Within(1e-4f));
            Assert.That(next[1], Is.GreaterThan(first[1]));
        }

        /// <summary>A prim worn as an attachment answers the wearer's mass from llGetMass and llGetMassMKS, and adds nothing to it (ADR physics/0007 item 7).</summary>
        [Test]
        public void AnAttachmentReadsTheWearersMassAndAddsNothing()
        {
            SceneObjectPart root = Kit(false)[0];
            byte[] sliders = ShapeOfHeight(1.8f);
            UUID wearer = Present(sliders);
            float expected = AppearanceMass(wearer);

            root.Shape.State = 6;           // attached (an attachment point)
            root.OwnerID = wearer;          // to its owner
            Assert.That(root.IsAttachment, Is.True, "the setup");
            root.PhysActor = null;          // a worn attachment has no body of its own
            Assert.That(root.GetMass(), Is.EqualTo(expected).Within(expected * 1e-5f));

            // A bigger outfit on the same body: the same mass.
            AvatarAppearance appearance = World.GetScenePresence(wearer).Appearance;
            appearance.SetAttachment(6, true, UUID.Random(), UUID.Random());
            Assert.That(root.GetMass(), Is.EqualTo(expected).Within(expected * 1e-5f));
        }

        /// <summary>Not an avatar of the region: a child agent (the LSL wiki's 0.01, not measured) and a key that is nothing (0, measured) are as they were; llGetAgentSize of the child is zero.</summary>
        [Test]
        public void AChildAgentAndAKeyThatIsNothingAreAsTheyWere()
        {
            SceneObjectPart host = UnitHost();
            UUID child = Present(ShapeOfHeight(1.8f), child: true);
            float[] a = Parse((string)Run(host, "string r; default { state_entry() { vector s = llGetAgentSize(\"" + child + "\"); r = llDumpList2String([llGetObjectMass(\"" + child + "\"), llGetObjectMass(NULL_KEY), llGetObjectMass(llGenerateKey()), s.z], \"|\"); } }").ScriptState.Globals[0]);
            Assert.That(a[0], Is.EqualTo(0.01f), "a child agent");
            Assert.That(a[1], Is.EqualTo(0f), "NULL_KEY");
            Assert.That(a[2], Is.EqualTo(0f), "a key of nothing");
            Assert.That(a[3], Is.EqualTo(0f), "a child agent has no size here");
        }
    }
}
