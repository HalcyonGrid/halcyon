using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Physics.Manager;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGetAttachedListFiltered</c> (with <c>FILTER_*</c> and <c>ATTACH_ANY_HUD</c>), <c>llGetVisualParams</c>, <c>llGetCenterOfMass</c> and <c>llCollisionFilter</c> of handoff brief 105
    /// batch S1-2, through the real compiler and VM.
    /// </summary>
    [TestFixture]
    public class LslAvatarAndPhysicsReadsTests : LslLinksetFixture
    {
        private const string NullKey = "00000000-0000-0000-0000-000000000000";
        private int nextLocalId = 72000;

        private ScenePresence Avatar(bool child = false)
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = child };
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            World.SceneContents.AddScenePresence(presence);
            return presence;
        }

        /// <summary>Puts a worn prim on the avatar at an attachment point (the root's State is the point).</summary>
        private SceneObjectGroup Wear(ScenePresence wearer, int point)
        {
            SceneObjectPart prim = new SceneObjectPart(wearer.UUID, PrimitiveBaseShape.CreateBox(), new Vector3(10f, 10f, 10f), Quaternion.Identity, Vector3.Zero, false);
            prim.Name = "worn " + point;
            prim.OwnerID = wearer.UUID;
            prim.Shape.State = (byte)point;
            SceneObjectGroup group = new SceneObjectGroup(prim);
            wearer.AddAttachment(group);
            return group;
        }

        private object[] ListOf(string source)
        {
            return ((LSLList)Run(Host(), "list r; default { state_entry() { r = " + source + "; } }").ScriptState.Globals[0]).Data;
        }

        // ---- the names

        [Test]
        public void TheCallsCompileWithTheirSignaturesAndTheConstantsAreSecondLifes()
        {
            Assert.That(Compiles("default { state_entry() { list a = llGetAttachedListFiltered(NULL_KEY, [FILTER_INCLUDE, ATTACH_RHAND]); list b = llGetVisualParams(NULL_KEY, [33, \"height\"]); " +
                "vector c = llGetCenterOfMass(); llCollisionFilter(\"n\", NULL_KEY, TRUE); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llGetAttachedListFiltered(NULL_KEY); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { integer i = llCollisionFilter(\"n\", NULL_KEY, TRUE); } }"), Is.False, "no return value");

            object[] g = Run("integer a; integer b; integer c; integer d; default { state_entry() { a = FILTER_INCLUDE; b = FILTER_FLAGS; c = FILTER_FLAG_HUDS; d = ATTACH_ANY_HUD; } }").ScriptState.Globals;
            Assert.That(g, Is.EqualTo(new object[] { 1, 2, 1, -1 }));
        }

        [Test]
        public void NoneOfThemSleeps()
        {
            Run(Host(), "default { state_entry() { llGetAttachedListFiltered(NULL_KEY, []); llGetVisualParams(NULL_KEY, [33]); llGetCenterOfMass(); llCollisionFilter(\"\", NULL_KEY, TRUE); } }");

            Assert.That(Delays, Is.Empty, "the wiki lists no forced delay for any of the four");
        }

        // ---- llGetAttachedListFiltered

        [Test]
        public void WithNoFilterEveryAttachmentComesBackInTheOrderItWasWornAndNoHud()
        {
            ScenePresence av = Avatar();
            SceneObjectGroup head = Wear(av, (int)AttachmentPoint.Skull);
            SceneObjectGroup hud = Wear(av, 31);
            SceneObjectGroup hand = Wear(av, (int)AttachmentPoint.RightHand);

            object[] r = ListOf("llGetAttachedListFiltered(\"" + av.UUID + "\", [])");

            Assert.That(r.Select(k => k.ToString()), Is.EqualTo(new[] { head.UUID.ToString(), hand.UUID.ToString() }));
        }

        [Test]
        public void IncludeNamesTheAttachmentPointsAndMayBeRepeated()
        {
            ScenePresence av = Avatar();
            SceneObjectGroup head = Wear(av, (int)AttachmentPoint.Skull);
            SceneObjectGroup chest = Wear(av, (int)AttachmentPoint.Chest);
            SceneObjectGroup hand = Wear(av, (int)AttachmentPoint.RightHand);

            Assert.That(ListOf("llGetAttachedListFiltered(\"" + av.UUID + "\", [FILTER_INCLUDE, ATTACH_RHAND])").Select(k => k.ToString()), Is.EqualTo(new[] { hand.UUID.ToString() }));
            Assert.That(ListOf("llGetAttachedListFiltered(\"" + av.UUID + "\", [FILTER_INCLUDE, ATTACH_HEAD, FILTER_INCLUDE, ATTACH_CHEST])").Select(k => k.ToString()),
                Is.EqualTo(new[] { head.UUID.ToString(), chest.UUID.ToString() }), "in the order they were worn, not the order asked");
            Assert.That(ListOf("llGetAttachedListFiltered(\"" + av.UUID + "\", [FILTER_INCLUDE, ATTACH_LHAND])"), Is.Empty, "nothing worn there");
        }

        [Test]
        public void AHudIsNeverReturnedBecauseTheHudFlagNeedsAnExperienceAndThereAreNone()
        {
            ScenePresence av = Avatar();
            Wear(av, 31);
            SceneObjectGroup body = Wear(av, (int)AttachmentPoint.Chest);

            Assert.That(ListOf("llGetAttachedListFiltered(\"" + av.UUID + "\", [FILTER_FLAGS, FILTER_FLAG_HUDS, FILTER_INCLUDE, ATTACH_ANY_HUD])"), Is.Empty);
            Assert.That(ListOf("llGetAttachedListFiltered(\"" + av.UUID + "\", [FILTER_FLAGS, FILTER_FLAG_HUDS])").Select(k => k.ToString()), Is.EqualTo(new[] { body.UUID.ToString() }));
        }

        [Test]
        public void AnOptionThatIsNotUnderstoodIsLeftOut()
        {
            ScenePresence av = Avatar();
            SceneObjectGroup chest = Wear(av, (int)AttachmentPoint.Chest);

            Assert.That(ListOf("llGetAttachedListFiltered(\"" + av.UUID + "\", [99, 1, \"x\", FILTER_INCLUDE])").Select(k => k.ToString()), Is.EqualTo(new[] { chest.UUID.ToString() }),
                "unknown pairs are skipped; a trailing option with no value is ignored");
        }

        [Test]
        public void AChildAgentIsNotOnTheRegionAndAnythingElseIsNotFound()
        {
            ScenePresence child = Avatar(child: true);

            Assert.That(ListOf("llGetAttachedListFiltered(\"" + child.UUID + "\", [])"), Is.EqualTo(new object[] { "NOT ON REGION" }));
            Assert.That(ListOf("llGetAttachedListFiltered(\"" + UUID.Random() + "\", [])"), Is.EqualTo(new object[] { "NOT FOUND" }));
            Assert.That(ListOf("llGetAttachedListFiltered(\"not a key\", [])"), Is.EqualTo(new object[] { "NOT FOUND" }));
        }

        // ---- llGetVisualParams

        private ScenePresence AvatarWith(Action<byte[]> sliders)
        {
            ScenePresence av = Avatar();
            byte[] vp = AvatarAppearance.GetDefaultVisualParams();
            sliders(vp);
            av.Appearance = new AvatarAppearance(UUID.Zero, null, null, vp);
            return av;
        }

        [Test]
        public void AParameterIsReadByIdOrByNameAsAFloatBetweenItsLimits()
        {
            ScenePresence av = AvatarWith(vp => { vp[AvatarBody.BodyHeight] = 255; vp[AvatarBody.Male] = 0; vp[AvatarBody.LegLength] = 255; vp[AvatarBody.HeadSize] = 255; });

            object[] r = ListOf("llGetVisualParams(\"" + av.UUID + "\", [33, \"male\", 692, \"head_size\", \"HEIGHT\"])");

            Assert.That(r.Select(v => Convert.ToSingle(v)), Is.EqualTo(new[] { 2.0f, 0.0f, 1.0f, 1.0f, 2.0f }).Within(0.001f), "the maximum of height is 2, of leg length 1");
        }

        [Test]
        public void AParameterAtItsMinimumReadsItsMinimum()
        {
            ScenePresence av = AvatarWith(vp => { vp[AvatarBody.BodyHeight] = 0; vp[AvatarBody.LegLength] = 0; });

            Assert.That(ListOf("llGetVisualParams(\"" + av.UUID + "\", [\"height\", \"leg_length\"])").Select(v => Convert.ToSingle(v)), Is.EqualTo(new[] { -2.3f, -1.0f }).Within(0.001f));
        }

        [Test]
        public void EveryParameterTheWikiNamesIsKnownByItsIdAndItsName()
        {
            ScenePresence av = Avatar();
            string[] names = { "height", "torso_length", "male", "heel_height", "platform_height", "shoe_height", "hand_size", "head_size", "leg_length", "arm_length", "neck_length", "waist_height", "hip_length", "hover" };
            int[] ids = { 33, 38, 80, 198, 503, 616, 675, 682, 692, 693, 756, 814, 842, 11001 };

            object[] byId = ListOf("llGetVisualParams(\"" + av.UUID + "\", [" + string.Join(", ", ids) + "])");
            object[] byName = ListOf("llGetVisualParams(\"" + av.UUID + "\", [" + string.Join(", ", names.Select(n => "\"" + n + "\"")) + "])");

            Assert.That(byId, Has.Length.EqualTo(14));
            Assert.That(byId, Is.All.InstanceOf<float>());
            Assert.That(byName, Is.EqualTo(byId));
        }

        [Test]
        public void AnUnknownParameterIsAnEmptyStringInItsPlaceAndAMissingAgentIsAnEmptyList()
        {
            ScenePresence av = Avatar();
            ScenePresence child = Avatar(child: true);

            object[] r = ListOf("llGetVisualParams(\"" + av.UUID + "\", [\"bogus\", 33, 12345, 1.5])");
            Assert.That(r, Has.Length.EqualTo(4));
            Assert.That(new[] { r[0], r[2], r[3] }, Is.All.EqualTo(""));
            Assert.That(r[1], Is.InstanceOf<float>());

            Assert.That(ListOf("llGetVisualParams(\"" + UUID.Random() + "\", [33])"), Is.Empty);
            Assert.That(ListOf("llGetVisualParams(\"" + child.UUID + "\", [33])"), Is.Empty, "an agent in this region");
            Assert.That(ListOf("llGetVisualParams(\"not a key\", [33])"), Is.Empty);
        }

        [Test]
        public void TheTableMatchesTheAppearanceFileInTheLibrariesContent()
        {
            // Rebuilt the way the appearance message is made (groups 0 and 3 of avatar_lad.xml, in the order of their distinct ids), as the test of AvatarBody does for its table.
            string path = System.IO.Path.Combine(AppContext.BaseDirectory, "linden", "character", "avatar_lad.xml");
            Assert.That(System.IO.File.Exists(path), Is.True, "the appearance file is copied to the test output by LibreMetaverse's content");
            var message = System.Xml.Linq.XDocument.Load(path).Descendants("param")
                .Where(p => p.Attribute("id") != null && ((string)p.Attribute("group") is "0" or "3"))
                .GroupBy(p => (int)p.Attribute("id")).OrderBy(g => g.Key).Select(g => g.First()).ToList();

            foreach (var row in LSLSystemAPI.VisualParameters)
            {
                var p = message[row.Position];
                Assert.That((int)p.Attribute("id"), Is.EqualTo(row.Id), row.Name + ": the id at that position");
                Assert.That((float)p.Attribute("value_min"), Is.EqualTo(row.Min).Within(1e-6f), row.Name + " minimum");
                Assert.That((float)p.Attribute("value_max"), Is.EqualTo(row.Max).Within(1e-6f), row.Name + " maximum");
            }
            Assert.That(message.Count, Is.EqualTo(AvatarAppearance.VISUALPARAM_COUNT));
        }

        // ---- llGetCenterOfMass

        [Test]
        public void APhysicalObjectsCenterOfMassIsTheMeanOfItsEqualPrimsInRegionCoordinates()
        {
            SceneObjectPart[] kit = Kit(true);
            Vector3 mean = (kit[0].AbsolutePosition + kit[1].AbsolutePosition + kit[2].AbsolutePosition) / 3f;

            Vector3 c = (Vector3)Run(kit[0], "vector c; default { state_entry() { c = llGetCenterOfMass(); } }").ScriptState.Globals[0];

            Assert.That(c.X, Is.EqualTo(mean.X).Within(0.02f));
            Assert.That(c.Y, Is.EqualTo(mean.Y).Within(0.02f));
            Assert.That(c.Z, Is.EqualTo(mean.Z).Within(0.02f));
            Assert.That(c, Is.Not.EqualTo(kit[0].AbsolutePosition), "not the root's own position");
        }

        [Test]
        public void ANonPhysicalObjectAnswersItsPosition()
        {
            SceneObjectPart[] kit = Kit(false);

            Vector3 c = (Vector3)Run(kit[0], "vector c; default { state_entry() { c = llGetCenterOfMass(); } }").ScriptState.Globals[0];

            Assert.That(c, Is.EqualTo(kit[0].AbsolutePosition), "llGetPos's answer: the wiki says a non-physical object has no centre of mass of its own to give");
        }

        [Test]
        public void AChildPrimsCenterOfMassIsItsOwn()
        {
            SceneObjectPart[] kit = Kit(true);
            SceneObjectPart child = kit[0].ParentGroup.GetLinkNumPart(2);

            Vector3 c = (Vector3)Run(child, "vector c; default { state_entry() { c = llGetCenterOfMass(); } }").ScriptState.Globals[0];

            Assert.That(c.X, Is.EqualTo(child.GetWorldPosition().X).Within(0.001f));
            Assert.That(c.Z, Is.EqualTo(child.GetWorldPosition().Z).Within(0.001f));
        }

        // ---- llCollisionFilter

        private List<string> Heard(SceneObjectPart listener)
        {
            var names = new List<string>();
            listener.SetScriptEvents(UUID.Random(), (int)(ScriptEvents.collision_start | ScriptEvents.collision | ScriptEvents.collision_end));
            World.EventManager.OnScriptColliderStart += (id, args) => names.AddRange(args.Colliders.Select(c => c.nameStr));
            return names;
        }

        private void Hit(SceneObjectPart victim, SceneObjectPart other)
        {
            victim.PhysicsCollision(new CollisionEventUpdate { Type = CollisionEventUpdateType.CollisionBegan, OtherColliderLocalId = other.LocalId, OtherColliderUUID = other.UUID });
        }

        private (SceneObjectPart victim, SceneObjectPart striker, List<string> heard) Pair()
        {
            SceneObjectPart[] kit = Kit(true);
            SceneObjectPart striker = kit[1];
            striker.Name = "Striker";
            striker.GroupID = UUID.Random();
            return (kit[0], striker, Heard(kit[0]));
        }

        [Test]
        public void WithNoFilterACollisionIsHeard()
        {
            var (victim, striker, heard) = Pair();
            Hit(victim, striker);
            Assert.That(heard, Is.EqualTo(new[] { "Striker" }));
        }

        [TestCase("Striker", false, 0)]
        [TestCase("Other", false, 1)]
        [TestCase("Striker", true, 1)]
        [TestCase("Other", true, 0)]
        public void ANameKeepsOrDropsTheCollisionsOfThatObject(string name, bool accept, int heardCount)
        {
            var (victim, striker, heard) = Pair();
            Run(victim, "default { state_entry() { llCollisionFilter(\"" + name + "\", NULL_KEY, " + (accept ? "TRUE" : "FALSE") + "); } }");

            Hit(victim, striker);

            Assert.That(heard, Has.Count.EqualTo(heardCount));
        }

        [Test]
        public void AnIdMatchesTheObjectsKeyOrItsGroup()
        {
            var (victim, striker, heard) = Pair();

            Run(victim, "default { state_entry() { llCollisionFilter(\"\", \"" + striker.UUID + "\", FALSE); } }");
            Hit(victim, striker);
            Assert.That(heard, Is.Empty, "excluded by its key");

            Run(victim, "default { state_entry() { llCollisionFilter(\"\", \"" + striker.GroupID + "\", FALSE); } }");
            Hit(victim, striker);
            Assert.That(heard, Is.Empty, "excluded by its group");

            Run(victim, "default { state_entry() { llCollisionFilter(\"\", \"" + UUID.Random() + "\", TRUE); } }");
            Hit(victim, striker);
            Assert.That(heard, Is.Empty, "only another key is accepted");

            Run(victim, "default { state_entry() { llCollisionFilter(\"\", \"" + striker.UUID + "\", TRUE); } }");
            Hit(victim, striker);
            Assert.That(heard, Is.EqualTo(new[] { "Striker" }));
        }

        [Test]
        public void ANameAndAnIdMustBothMatch()
        {
            var (victim, striker, heard) = Pair();

            Run(victim, "default { state_entry() { llCollisionFilter(\"Striker\", \"" + UUID.Random() + "\", FALSE); } }");
            Hit(victim, striker);
            Assert.That(heard, Is.EqualTo(new[] { "Striker" }), "the name matches but the id does not: not excluded");

            heard.Clear();
            Run(victim, "default { state_entry() { llCollisionFilter(\"Striker\", \"" + striker.UUID + "\", FALSE); } }");
            Hit(victim, striker);
            Assert.That(heard, Is.Empty);
        }

        [Test]
        public void ABlankFilterThatAcceptsEverythingClearsItAndOneThatRefusesEverythingSilencesIt()
        {
            var (victim, striker, heard) = Pair();

            Run(victim, "default { state_entry() { llCollisionFilter(\"Nobody\", NULL_KEY, TRUE); } }");
            Hit(victim, striker);
            Assert.That(heard, Is.Empty);

            Run(victim, "default { state_entry() { llCollisionFilter(\"\", NULL_KEY, TRUE); } }");
            Hit(victim, striker);
            Assert.That(heard, Is.EqualTo(new[] { "Striker" }), "the documented way to stop filtering");

            heard.Clear();
            Run(victim, "default { state_entry() { llCollisionFilter(\"\", NULL_KEY, FALSE); } }");
            Hit(victim, striker);
            Assert.That(heard, Is.Empty, "the documented way to filter every collision out");
        }

        [Test]
        public void AnInvalidKeyIsTakenAsBlank()
        {
            var (victim, striker, heard) = Pair();

            Run(victim, "default { state_entry() { llCollisionFilter(\"Striker\", \"not a key\", FALSE); } }");
            Hit(victim, striker);

            Assert.That(heard, Is.Empty, "the name alone");
        }
    }
}
