using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Scripting.Shared.Api.Plugins;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What handoff brief 123 item B1 (brief 105 batch S1-2b) built of the constants S1-2 left: the object details <c>OBJECT_LOCKED</c> and <c>OBJECT_SELECT_COUNT</c>, the agent flags <c>AGENT_AUTOMATED</c> and
    /// <c>AGENT_AUTOPILOT</c>, the sensor types <c>AGENT_BY_LEGACY_NAME</c> and <c>AGENT_BY_USERNAME</c>, <c>MASK_COMBINED</c>, <c>CHANGED_RENDER_MATERIAL</c>, <c>PRIM_PROJECTOR</c> and the sculpt constants, through the real
    /// compiler and VM on the three-prim kit and on avatars.
    /// </summary>
    [TestFixture]
    public class LslSmallConstantsRestTests : LslLinksetFixture
    {
        private SceneObjectPart[] kit;
        private SceneObjectPart root => kit[0];
        private int nextLocalId = 74000;

        private const uint Move = 524288;
        private const uint Modify = 16384;

        private bool addedSitAnimation;

        [SetUp]
        public void SetUpKit()
        {
            // llGetAgentInfo looks for the ground-sit animation in a table a test run does not load
            addedSitAnimation = AnimationSet.Animations.AnimsUUID.TryAdd("SIT_GROUND_CONSTRAINED", UUID.Random());

            SceneObjectPart[] made = Kit(false);
            kit = new[] { made[0], made[0].ParentGroup.GetLinkNumPart(2), made[0].ParentGroup.GetLinkNumPart(3) };
        }

        [TearDown]
        public void TearDownAnimations()
        {
            if (addedSitAnimation) AnimationSet.Animations.AnimsUUID.Remove("SIT_GROUND_CONSTRAINED");
        }

        private (ScenePresence Presence, MockClientAPI Client) Avatar(string first = "Ava", string last = "Tar")
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = false, Firstname = first, Lastname = last };
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            World.SceneContents.AddScenePresence(presence);
            return (presence, client);
        }

        private object[] Globals(SceneObjectPart host, string declarations, string body)
        {
            return Run(host, declarations + " default { state_entry() { " + body + " } }").ScriptState.Globals;
        }

        private object[] Details(UUID id, string constants)
        {
            object[] g = Globals(root, "list r;", "r = llGetObjectDetails(\"" + id + "\", [" + constants + "]);");
            return ((LSLList)g[0]).Data;
        }

        [Test]
        public void TheConstantsHaveSecondLifesValues()
        {
            string[] names = { "OBJECT_LOCKED", "OBJECT_SELECT_COUNT", "AGENT_AUTOMATED", "AGENT_AUTOPILOT", "AGENT_BY_LEGACY_NAME", "AGENT_BY_USERNAME", "MASK_COMBINED", "CHANGED_RENDER_MATERIAL",
                "PRIM_PROJECTOR", "PRIM_SCULPT_TYPE_MESH", "PRIM_SCULPT_TYPE_MASK", "PRIM_SCULPT_FLAG_ANIMESH" };
            int[] values = { 55, 37, 0x4000, 0x2000, 1, 0x10, 0x10, 0x1000, 42, 5, 7, 32 };
            string globals = string.Join(" ", names.Select((n, i) => "integer g" + i + ";"));
            string body = string.Join(" ", names.Select((n, i) => "g" + i + " = " + n + ";"));

            Assert.That(Run(globals + " default { state_entry() { " + body + " } }").ScriptState.Globals, Is.EqualTo(values.Cast<object>().ToArray()));
        }

        // ---- OBJECT_LOCKED: the viewer's lock removes the owner's move and modify bits

        [Test]
        public void AnObjectWithNeitherMoveNorModifyForItsOwnerIsLocked()
        {
            root.OwnerMask = 0x7FFFFFFFu & ~(Move | Modify);
            Assert.That(Details(root.UUID, "OBJECT_LOCKED"), Is.EqualTo(new object[] { 1 }));

            root.OwnerMask = 0x7FFFFFFFu & ~Move;
            Assert.That(Details(root.UUID, "OBJECT_LOCKED"), Is.EqualTo(new object[] { 0 }), "one of the two bits is enough to be unlocked: the permission check's own rule");

            root.OwnerMask = 0x7FFFFFFFu;
            Assert.That(Details(root.UUID, "OBJECT_LOCKED"), Is.EqualTo(new object[] { 0 }));
        }

        [Test]
        public void TheLockIsTheObjectsAndAnyPrimAnswersForTheRoot()
        {
            root.OwnerMask = 0x7FFFFFFFu & ~(Move | Modify);
            kit[1].OwnerMask = 0x7FFFFFFFu;   // a child's own mask does not matter: the lock is the object's

            Assert.That(Details(kit[1].UUID, "OBJECT_LOCKED"), Is.EqualTo(new object[] { 1 }));
        }

        [Test]
        public void AnAvatarIsNeverLocked()
        {
            Assert.That(Details(Avatar().Presence.UUID, "OBJECT_LOCKED"), Is.EqualTo(new object[] { 0 }));
        }

        // ---- OBJECT_SELECT_COUNT: the agents selecting any prim of the object

        [Test]
        public void TheCountIsTheAgentsSelectingAnyPrimOfTheObject()
        {
            (ScenePresence a, MockClientAPI ca) = Avatar("Ann", "A");
            (ScenePresence b, MockClientAPI cb) = Avatar("Bob", "B");
            Assert.That(Details(root.UUID, "OBJECT_SELECT_COUNT"), Is.EqualTo(new object[] { 0 }));

            World.SelectPrim(root.LocalId, ca);
            Assert.That(Details(root.UUID, "OBJECT_SELECT_COUNT"), Is.EqualTo(new object[] { 1 }));

            World.SelectPrim(kit[2].LocalId, cb);   // a child, as an edit of linked parts selects
            World.SelectPrim(root.LocalId, ca);     // again: the same agent counts once
            Assert.That(Details(root.UUID, "OBJECT_SELECT_COUNT"), Is.EqualTo(new object[] { 2 }));
            Assert.That(Details(kit[1].UUID, "OBJECT_SELECT_COUNT"), Is.EqualTo(new object[] { 2 }), "any prim of the object answers for it");

            World.DeselectPrim(kit[2].LocalId, cb);
            Assert.That(Details(root.UUID, "OBJECT_SELECT_COUNT"), Is.EqualTo(new object[] { 1 }), "a child's deselect releases that agent");

            World.DeselectPrim(root.LocalId, ca);
            Assert.That(Details(root.UUID, "OBJECT_SELECT_COUNT"), Is.EqualTo(new object[] { 0 }));
            Assert.That(a.UUID, Is.Not.EqualTo(b.UUID));
        }

        [Test]
        public void AnAgentWhoIsNoLongerHereDoesNotCountAndAnAvatarAnswersZero()
        {
            (ScenePresence a, MockClientAPI ca) = Avatar("Ann", "A");
            World.SelectPrim(root.LocalId, ca);
            Assert.That(Details(root.UUID, "OBJECT_SELECT_COUNT"), Is.EqualTo(new object[] { 1 }));

            a.IsChildAgent = true;   // it went to another region without deselecting
            Assert.That(Details(root.UUID, "OBJECT_SELECT_COUNT"), Is.EqualTo(new object[] { 0 }));
            Assert.That(Details(a.UUID, "OBJECT_SELECT_COUNT"), Is.EqualTo(new object[] { 0 }), "an avatar, even a child one, is not an object that is selected");
        }

        // ---- AGENT_AUTOMATED and AGENT_AUTOPILOT

        [Test]
        public void ABotIsAutomatedAndAnotherAvatarIsNot()
        {
            (ScenePresence person, _) = Avatar("Pat", "P");
            (ScenePresence bot, _) = Avatar("Bo", "T");
            bot.IsBot = true;

            object[] g = Globals(root, "integer p; integer b;", "p = llGetAgentInfo(\"" + person.UUID + "\"); b = llGetAgentInfo(\"" + bot.UUID + "\");");
            Assert.That((int)g[0] & 0x4000, Is.EqualTo(0));
            Assert.That((int)g[1] & 0x4000, Is.EqualTo(0x4000));
        }

        [Test]
        public void AClickToWalkIsAutopilot()
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = World };
            ScenePresence walker = new ScenePresence(World, 256f, client) { UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = false, Firstname = "Wal", Lastname = "Ker" };
            walker.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            walker.AbsolutePosition = new Vector3(100f, 128f, 30f);
            World.SceneContents.AddScenePresence(walker);
            walker.AddToPhysicalScene(false);

            string ask = "integer f; default { state_entry() { f = llGetAgentInfo(\"" + id + "\"); } }";
            Assert.That((int)Run(root, ask).ScriptState.Globals[0] & 0x2000, Is.EqualTo(0));

            walker.HandleAutopilotMessage(client, "autopilot", new List<string>
            {
                (256000.0 + 150).ToString(System.Globalization.CultureInfo.InvariantCulture), (256000.0 + 128).ToString(System.Globalization.CultureInfo.InvariantCulture), "30",
            });
            Assert.That(walker.AutoWalkActive, Is.True, "the setup: a walk is under way");
            Assert.That((int)Run(root, ask).ScriptState.Globals[0] & 0x2000, Is.EqualTo(0x2000));

            Assert.That(walker.AutoWalkActive, Is.True);
        }

        // ---- AGENT_BY_LEGACY_NAME and AGENT_BY_USERNAME: the sensor's agent types

        private static bool Matches(string filter, int type, string first, string last)
        {
            return SensorRepeat.AgentNameMatches(filter, type, first + " " + last, first, last);
        }

        [Test]
        public void TheLegacyNameTypeIsTheAgentTypeAndTheUsernameTypeSelectsAgentsToo()
        {
            Assert.That(SensorRepeat.SelectsAgents(1), Is.True, "AGENT");
            Assert.That(SensorRepeat.SelectsAgents(0x10), Is.True, "AGENT_BY_USERNAME alone");
            Assert.That(SensorRepeat.SelectsAgents(0x10 | 2), Is.True);
            Assert.That(SensorRepeat.SelectsAgents(2 | 4), Is.False, "objects only");
            Assert.That(SensorRepeat.SelectsAgents(0x10 | 8), Is.False, "SCRIPTED asks for scripted objects, as it does for AGENT");
        }

        [Test]
        public void TheNameFilterIsTheLegacyNameForAgentAndTheUsernameForTheUsernameType()
        {
            // AGENT (= AGENT_BY_LEGACY_NAME): the name as it always was, exact.
            Assert.That(Matches("Ava Tar", 1, "Ava", "Tar"), Is.True);
            Assert.That(Matches("ava tar", 1, "Ava", "Tar"), Is.False, "unchanged: exact");
            Assert.That(Matches("ava.tar", 1, "Ava", "Tar"), Is.False);

            // AGENT_BY_USERNAME: the lower-case dotted name, without case, and "Resident" is not part of it.
            Assert.That(Matches("ava.tar", 0x10, "Ava", "Tar"), Is.True);
            Assert.That(Matches("Ava.Tar", 0x10, "Ava", "Tar"), Is.True, "forgiving of case");
            Assert.That(Matches("ava tar", 0x10, "Ava", "Tar"), Is.False, "a username has no space");
            Assert.That(Matches("joe", 0x10, "Joe", "Resident"), Is.True, "the username of an account named Resident is the first name alone");

            // Both types given: either name finds the agent.
            Assert.That(Matches("Ava Tar", 1 | 0x10, "Ava", "Tar"), Is.True);
            Assert.That(Matches("ava.tar", 1 | 0x10, "Ava", "Tar"), Is.True);
            Assert.That(Matches("someone.else", 1 | 0x10, "Ava", "Tar"), Is.False);

            // No filter finds everyone.
            Assert.That(Matches("", 0x10, "Ava", "Tar"), Is.True);
            Assert.That(Matches(null, 1, "Ava", "Tar"), Is.True);
        }

        // ---- MASK_COMBINED: the permissions of the object with its contents

        [Test]
        public void TheCombinedMaskIsTheObjectsMaskLessWhatItsContentsTakeAway()
        {
            foreach (SceneObjectPart prim in kit)
            {
                prim.BaseMask = 0x7FFFFFFFu; prim.OwnerMask = 0x7FFFFFFFu; prim.GroupMask = 0x7FFFFFFFu; prim.EveryoneMask = 0x7FFFFFFFu; prim.NextOwnerMask = 0x7FFFFFFFu;
            }
            root.BaseMask = 0x7FFFFFFFu; root.OwnerMask = 0x7FFFFFFFu; root.GroupMask = 0x7FFFFFFFu; root.EveryoneMask = 0x7FFFFFFFu; root.NextOwnerMask = 0x0008E000u;
            kit[2].Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "thing", Type = 7, InvType = 7, AssetID = UUID.Random(),
                BasePermissions = 0x00080000u, CurrentPermissions = 0x00080000u, GroupPermissions = 0x00010000u, EveryonePermissions = 0x00000000u, NextPermissions = 0x00004000u,
            }, false, false);

            object[] g = Globals(root, "integer own; integer cOwn; integer cNext; integer cBase; integer cGroup; integer cEveryone; integer odd;",
                "own = llGetObjectPermMask(MASK_OWNER); cOwn = llGetObjectPermMask(MASK_OWNER | MASK_COMBINED); cNext = llGetObjectPermMask(MASK_NEXT | MASK_COMBINED); " +
                "cBase = llGetObjectPermMask(MASK_BASE | MASK_COMBINED); cGroup = llGetObjectPermMask(MASK_GROUP | MASK_COMBINED); cEveryone = llGetObjectPermMask(MASK_EVERYONE | MASK_COMBINED); " +
                "odd = llGetObjectPermMask(MASK_COMBINED | 5);");

            Assert.That(g[0], Is.EqualTo(0x7FFFFFFF), "without the flag: the prim's own, as it always was");
            Assert.That(g[1], Is.EqualTo(0x00080000), "the item's current permissions narrow the owner's mask");
            Assert.That(g[2], Is.EqualTo(0x0008E000 & 0x00004000), "the next owner's");
            Assert.That(g[3], Is.EqualTo(0x00080000));
            Assert.That(g[4], Is.EqualTo(0x00010000));
            Assert.That(g[5], Is.EqualTo(0));
            Assert.That(g[6], Is.EqualTo(0), "a mask number that is none of the five: the answer an unknown mask always had");
        }

        // ---- CHANGED_RENDER_MATERIAL

        [Test]
        public void ARenderMaterialOrOverrideChangeRaisesTheChangedBitAndNothingElseDoes()
        {
            List<(uint Local, uint Change)> seen = new List<(uint, uint)>();
            World.EventManager.OnScriptChangedEvent += (local, change) => seen.Add((local, change));

            UUID material = UUID.Random();
            Assert.That(World.GltfMaterials.SetMaterial(kit[1], 0, material, null), Is.EqualTo(GltfChange.Applied));
            Assert.That(seen.Where(s => s.Local == kit[1].LocalId).Select(s => s.Change), Does.Contain(0x1000u), "a new material on a face");

            seen.Clear();
            Assert.That(World.GltfMaterials.SetMaterial(kit[1], 0, material, null), Is.EqualTo(GltfChange.Applied));
            Assert.That(seen.Where(s => (s.Change & 0x1000u) != 0), Is.Empty, "the same material again changes nothing");

            seen.Clear();
            Assert.That(World.GltfMaterials.SetMaterial(kit[1], 0, UUID.Zero, null), Is.EqualTo(GltfChange.Applied));
            Assert.That(seen.Where(s => s.Local == kit[1].LocalId).Select(s => s.Change), Does.Contain(0x1000u), "the material removed");
            Assert.That((uint)Changed.RENDER_MATERIAL, Is.EqualTo(0x1000u));
        }

        // ---- PRIM_PROJECTOR: the light projection of the prim: texture, field of view, focus, ambiance

        [Test]
        public void TheProjectorRuleSetsAndReadsTheSameProjectionTheIwRuleDoes()
        {
            UUID texture = UUID.Random();
            Globals(root, "", "llSetPrimitiveParams([PRIM_PROJECTOR, \"" + texture + "\", 1.5, 2.5, 0.25]);");

            Assert.That(root.Shape.ProjectionEntry, Is.True, "a texture turns the projector on");
            Assert.That(root.Shape.ProjectionTextureUUID, Is.EqualTo(texture));
            Assert.That(root.Shape.ProjectionFOV, Is.EqualTo(1.5f));
            Assert.That(root.Shape.ProjectionFocus, Is.EqualTo(2.5f));
            Assert.That(root.Shape.ProjectionAmbiance, Is.EqualTo(0.25f));
            Assert.That(kit[1].Shape.ProjectionEntry, Is.False, "only the prim of the script");

            object[] g = Globals(root, "list r; list iw;", "r = llGetPrimitiveParams([PRIM_PROJECTOR]); iw = llGetPrimitiveParams([IW_PRIM_PROJECTOR]);");
            object[] r = ((LSLList)g[0]).Data;
            Assert.That(r.Length, Is.EqualTo(4));
            Assert.That(r[0].ToString(), Is.EqualTo(texture.ToString()));
            Assert.That(r.Skip(1), Is.EqualTo(new object[] { 1.5f, 2.5f, 0.25f }));
            Assert.That(((LSLList)g[1]).Data[0], Is.EqualTo(1), "the other name's view of the same prim");
        }

        [Test]
        public void TheNullKeyTurnsTheProjectorOffAndAPrimWithoutOneReadsTheNullKey()
        {
            UUID texture = UUID.Random();
            Globals(root, "", "llSetPrimitiveParams([PRIM_PROJECTOR, \"" + texture + "\", 1.5, 2.5, 0.25]);");
            Globals(root, "", "llSetPrimitiveParams([PRIM_PROJECTOR, NULL_KEY, 1.0, 2.0, 0.5]);");

            Assert.That(root.Shape.ProjectionEntry, Is.False);
            object[] none = ((LSLList)Globals(kit[1], "list r;", "r = llGetPrimitiveParams([PRIM_PROJECTOR]);")[0]).Data;
            Assert.That(none[0].ToString(), Is.EqualTo(UUID.Zero.ToString()), "the wiki: a prim that is not a projector has the null key");
        }

        [Test]
        public void TheProjectorRuleTakesALinkNumberAndAnIncompleteRuleChangesNothing()
        {
            UUID texture = UUID.Random();
            Globals(root, "", "llSetLinkPrimitiveParamsFast(2, [PRIM_PROJECTOR, \"" + texture + "\", 1.0, 1.0, 0.1]);");
            Assert.That(kit[1].Shape.ProjectionEntry, Is.True);
            Assert.That(root.Shape.ProjectionEntry, Is.False);

            Globals(root, "", "llSetPrimitiveParams([PRIM_PROJECTOR, \"" + texture + "\", 1.0]);");
            Assert.That(root.Shape.ProjectionEntry, Is.False, "a rule with its parameters missing sets nothing");
        }

        // ---- the sculpt type constants

        [Test]
        public void ARenderedMeshReadsTypeFiveAndTheAnimeshFlagIsOnlyEverRead()
        {
            kit[1].Shape.SculptEntry = true;
            kit[1].Shape.SculptType = 5;   // a mesh
            kit[1].Shape.SculptTexture = UUID.Random();

            object[] plain = ((LSLList)Globals(root, "list r;", "r = llGetLinkPrimitiveParams(2, [PRIM_TYPE]);")[0]).Data;
            int type = (int)plain[2];
            Assert.That(type, Is.EqualTo(5));
            Assert.That(type & 7, Is.EqualTo(5), "PRIM_SCULPT_TYPE_MASK picks the type out of the flags");

            kit[1].Shape.ExtendedMeshFlags = PrimitiveBaseShape.AnimatedMeshEnabledFlag;
            object[] animated = ((LSLList)Globals(root, "list r;", "r = llGetLinkPrimitiveParams(2, [PRIM_TYPE]);")[0]).Data;
            Assert.That((int)animated[2], Is.EqualTo(5 | 32), "the animated-mesh flag is read back with the type");
            Assert.That((int)animated[2] & 7, Is.EqualTo(5));

            kit[1].Shape.SculptType = 5 | 0x40;
            Assert.That((int)((LSLList)Globals(root, "list r;", "r = llGetLinkPrimitiveParams(2, [PRIM_TYPE]);")[0]).Data[2], Is.EqualTo(5 | 0x40 | 32));
        }

        [Test]
        public void ANonAnimatedSculptReadsExactlyWhatItDid()
        {
            kit[1].Shape.SculptEntry = true;
            kit[1].Shape.SculptType = (byte)((byte)LibreMetaverse.SculptType.Sphere | 0x80);
            kit[1].Shape.SculptTexture = UUID.Random();

            Assert.That((int)((LSLList)Globals(root, "list r;", "r = llGetLinkPrimitiveParams(2, [PRIM_TYPE]);")[0]).Data[2], Is.EqualTo(1 | 0x80));
        }
    }
}
