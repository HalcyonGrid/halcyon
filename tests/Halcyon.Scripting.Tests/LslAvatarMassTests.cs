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
    /// Replays tests/Fixtures/sl-avatar-mass.txt: Second Life's answers for the mass and the size of avatars (brief 76: probe avatar-mass-probe, four runs on the beta grid, 2026-11-24: the owner's
    /// own shape and the Height slider at the middle, the minimum and the maximum, and eight other avatars). Second Life: llGetAgentSize is always &lt;0.45, 0.6, height&gt; and llGetObjectMass of a
    /// standing avatar is a constant times its height (0.94430 in llGetObjectMass's unit, to one part in 30000), whatever the sex or the attachments. Every expectation is a ratio to Second Life's
    /// own number (llGetObjectMass of the avatar, in the unit Halcyon's llGetMass makes of the same kilograms) or to Second Life's llGetMassMKS, which Halcyon's iwGetObjectMassMKS answers too,
    /// so none of these tests changes with the unit (the owner's decision of ADR physics/0005, Amendment 2026-11-24 (units)). Only what the SCRIPT sees is changed: the physics character's own
    /// mass, which pushes and jumps use, is pinned by JoltPrimTests.Characters.
    /// </summary>
    [TestFixture]
    public class LslAvatarMassTests : LslLinksetFixture
    {
        private const string Fixture = "sl-avatar-mass.txt";

        private int nextLocalId = 9700;

        /// <summary>Second Life: llGetMassMKS (kilograms) is a hundred times llGetMass and llGetObjectMass, whatever the object (ADR physics/0005, Amendment 2026-11-24 (units)).</summary>
        private const float SecondLifeMksPerMassUnit = 100f;

        /// <summary>The probe cuts to four decimals, and the constant of the law is known to a few parts in a hundred thousand: a relative tolerance a little above both.</summary>
        private const float Relative = 2e-4f;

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

        /// <summary>An avatar in the region with the given height; the test scene gives it no physics body, as Second Life's answer is not the physics layer's.</summary>
        private UUID Present(float height, bool child = false)
        {
            UUID id = UUID.Random();
            World.SceneContents.AddScenePresence(new ScenePresence(World, 256f, new MockClientAPI { AgentId = id, Scene = World })
            {
                UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = child, Appearance = new AvatarAppearance(id) { AvatarHeight = height },
            });
            return id;
        }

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
        /// The eleven standing avatars of the probe (the owner at four heights, seven others of 1.5456 to 2.2274 m): llGetAgentSize is &lt;0.45, 0.6, height&gt; and llGetObjectMass is Second Life's number,
        /// a constant times the height (0.94430 in Second Life's unit, a hundred times that in kilograms). Halcyon answered the physics character's mass (about 10 kg), and 0.01 when the avatar had no body.
        /// </summary>
        [TestCaseSource(nameof(StandingCases))]
        public void TheMassOfAStandingAvatarIsSecondLifesLinearLawOfItsHeight(SecondLifeResultLine c)
        {
            Assert.That(c.Int("ok"), Is.EqualTo(1), "the measurement was valid");
            Assert.That(c.Float("chg"), Is.EqualTo(0f), "Second Life's mass did not change over the 0.5 s");
            Vector3 size = c.Vector("sz0");
            Assert.That(size.Z, Is.EqualTo(c.Float("h")), "the measurement: h is the size's z");

            SceneObjectPart host = UnitHost();
            float unit = Unit(host);
            UUID avatar = Present(size.Z);

            float[] a = Parse((string)Run(host, ReadScript(avatar)).ScriptState.Globals[0]);
            float expectedMks = SecondLifeMksPerMassUnit * c.Float("m0");
            Assert.That(a[1], Is.EqualTo(expectedMks).Within(expectedMks * Relative), c.Id + ": iwGetObjectMassMKS in kilograms, Second Life's llGetMassMKS number of the avatar (" + c.Float("m0") + " x 100)");
            Assert.That(a[0], Is.EqualTo(expectedMks * unit).Within(expectedMks * unit * Relative), c.Id + ": llGetObjectMass in llGetMass's unit, Second Life: " + c.Float("m0"));
            Assert.That(a[5], Is.EqualTo(a[0]), "the same answer on the next read");

            Assert.That(a[2], Is.EqualTo(size.X).Within(1e-4f), "the width");
            Assert.That(a[3], Is.EqualTo(size.Y).Within(1e-4f), "the depth");
            Assert.That(a[4], Is.EqualTo(size.Z).Within(1e-4f), "the height");
            Assert.That(Say.Debug, Is.Empty);
        }

        /// <summary>
        /// The one SEATED avatar of the probe (sitting on an object, 1.7334 m, ten attachments): Second Life answered 1.5601, 0.9531 of the standing law's number for that height (1.6368); its
        /// llGetAgentSize was the standing size. One sample, cause not known (a seated avatar's body is shorter, or sitting has its own rule): Halcyon answers the standing law for every avatar,
        /// and this case records the difference (ADR physics/0005, Amendment 2026-11-24 (avatar mass)).
        /// </summary>
        [TestCaseSource(nameof(SeatedCases))]
        public void ASeatedAvatarIsTheKnownDifferenceAndGetsTheStandingLaw(SecondLifeResultLine c)
        {
            SceneObjectPart host = UnitHost();
            float unit = Unit(host);
            UUID avatar = Present(c.Float("h"));
            float[] a = Parse((string)Run(host, ReadScript(avatar)).ScriptState.Globals[0]);

            float standingMks = LSLSystemAPI.AvatarMassMksPerMetre * c.Float("h");
            Assert.That(a[1], Is.EqualTo(standingMks).Within(standingMks * Relative), "Halcyon: the standing law");
            Assert.That(a[0], Is.EqualTo(standingMks * unit).Within(standingMks * unit * Relative));
            float secondLifeMks = SecondLifeMksPerMassUnit * c.Float("m0");
            Assert.That(secondLifeMks / standingMks, Is.EqualTo(0.9531f).Within(0.001f), "the recorded difference: Second Life's seated avatar is lighter than the law by this ratio");
            Assert.That(a[4], Is.EqualTo(c.Float("h")).Within(1e-4f), "llGetAgentSize is the standing size, as in Second Life");
        }

        /// <summary>The constant of the law, from the eleven standing avatars alone: a straight line through the origin (no offset) in height, 0.94430 in Second Life's unit.</summary>
        [Test]
        public void TheConstantIsTheFitOfTheStandingAvatarsAndTheLawHasNoOffset()
        {
            List<SecondLifeResultLine> lines = SecondLifeResultLines.Read(Fixture).Where(l => l.Text("call") == "avatar" && l.Text("st") != "S").ToList();
            double sumHM = lines.Sum(l => (double)l.Float("h") * l.Float("m0"));
            double sumHH = lines.Sum(l => (double)l.Float("h") * l.Float("h"));
            double fitted = SecondLifeMksPerMassUnit * sumHM / sumHH;
            Assert.That(LSLSystemAPI.AvatarMassMksPerMetre, Is.EqualTo((float)fitted).Within((float)fitted * 5e-5f), "the constant is the fit through the origin of the 11 standing avatars (kilograms a metre)");
            foreach (SecondLifeResultLine l in lines)
                Assert.That(l.Float("m0"), Is.EqualTo(LSLSystemAPI.AvatarMassMksPerMetre / SecondLifeMksPerMassUnit * l.Float("h")).Within(l.Float("m0") * Relative), l.Id);
        }

        /// <summary>The law is a straight line: twice the height is twice the mass, in both functions, and a height between the probe's gives a number between theirs.</summary>
        [Test]
        public void TheMassIsInProportionToTheHeightOfAnyAvatar()
        {
            SceneObjectPart host = UnitHost();
            float unit = Unit(host);
            float[] one = Parse((string)Run(host, ReadScript(Present(1f))).ScriptState.Globals[0]);
            float[] two = Parse((string)Run(host, ReadScript(Present(2f))).ScriptState.Globals[0]);
            Assert.That(one[1], Is.EqualTo(LSLSystemAPI.AvatarMassMksPerMetre).Within(LSLSystemAPI.AvatarMassMksPerMetre * 1e-5f));
            Assert.That(two[1], Is.EqualTo(2f * one[1]).Within(one[1] * 1e-5f));
            Assert.That(two[0], Is.EqualTo(2f * one[0]).Within(one[0] * 1e-5f));
            Assert.That(one[0], Is.EqualTo(one[1] * unit).Within(one[1] * unit * 1e-5f), "llGetObjectMass is the kilograms through the unit boundary");
        }

        /// <summary>Not an avatar of the region: a child agent (the LSL wiki's 0.01, not measured) and a key that is nothing (0, measured) are as they were; llGetAgentSize of the child is zero.</summary>
        [Test]
        public void AChildAgentAndAKeyThatIsNothingAreAsTheyWere()
        {
            SceneObjectPart host = UnitHost();
            UUID child = Present(1.8f, child: true);
            float[] a = Parse((string)Run(host, "string r; default { state_entry() { vector s = llGetAgentSize(\"" + child + "\"); r = llDumpList2String([llGetObjectMass(\"" + child + "\"), llGetObjectMass(NULL_KEY), llGetObjectMass(llGenerateKey()), s.z], \"|\"); } }").ScriptState.Globals[0]);
            Assert.That(a[0], Is.EqualTo(0.01f), "a child agent");
            Assert.That(a[1], Is.EqualTo(0f), "NULL_KEY");
            Assert.That(a[2], Is.EqualTo(0f), "a key of nothing");
            Assert.That(a[3], Is.EqualTo(0f), "a child agent has no size here");
        }
    }
}
