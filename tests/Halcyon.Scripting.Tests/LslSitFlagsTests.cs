using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Phlox.VM;
using Halcyon.Region.CoreModules.Agent.SceneView;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// Sit flags and scripted sitting (handoff brief 123 item B7, parity batch S2-3, ADR scripting/0008): <c>llSetLinkSitFlags</c>, <c>llGetLinkSitFlags</c> and <c>llSitOnLink</c>, the twelve constants and the two
    /// <c>HAL_</c> names, <c>PRIM_SIT_FLAGS</c> and the two older rules, which now work. <c>llSitOnLink</c> is checked in the ADR's order (the link, the object, the avatar, the permission, the parcel, the
    /// target); the permission is the viewers' own "Force your avatar to sit", <c>HAL_PERMISSION_FORCE_SIT</c> (0x20000), granted by the avatar to be seated. The region's behaviour for each flag is in
    /// <c>SitFlagsRegionTests</c>, the storage in <c>SitFlagsStorageTests</c>, the crossing in <c>SitFlagsCrossingTests</c> (the region tests).
    /// </summary>
    [TestFixture]
    public class LslSitFlagsTests : LslGapFixture
    {
        private const int ForceSit = 0x20000;
        private const int TriggerAnimation = 16;
        private const int AllowUnsit = 0x2, ScriptedOnly = 0x4, NoCollide = 0x10, NoDamage = 0x20, SitTargetFlag = 0x1;
        private int nextLocalId = 93000;

        [SetUp]
        public void SitFlagsSetUp()
        {
            World.RegisterModuleInterface<IUrlModule>(Substitute.For<IUrlModule>());   // a reset tells it
        }

        private sealed class Resident
        {
            public ScenePresence Presence;
            public MockClientAPI Client;
            public UUID Id => Presence.UUID;
        }

        private Resident Avatar(bool child = false, bool bot = false)
        {
            UUID uuid = UUID.Random();
            var client = new MockClientAPI { AgentId = uuid, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = uuid, LocalId = (uint)nextLocalId++, IsChildAgent = child, Firstname = "Sit", Lastname = "Ter", IsBot = bot };
            typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(presence, new SceneView(presence, false));   // what a sit sends to the viewers goes through it
            presence.RegisterToEvents();
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            presence.AgentInRegion = AgentInRegionFlags.FullyInRegion;
            World.SceneContents.AddScenePresence(presence);
            if (!child)
            {
                presence.AbsolutePosition = new Vector3(100f, 128f, 30f);
                presence.AddToPhysicalScene(false);
            }
            return new Resident { Presence = presence, Client = client };
        }

        private SceneObjectPart Prim(string name, Vector3 at, bool sitTarget)
        {
            SceneObjectPart part = new SceneObjectPart(Owner, PrimitiveBaseShape.CreateBox(), at, Quaternion.Identity, Vector3.Zero, false) { Name = name, LocalId = (uint)nextLocalId++ };
            if (sitTarget)
                part.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            return part;
        }

        private sealed class Rig
        {
            public SceneObjectPart Root;
            public List<SceneObjectPart> Children = new List<SceneObjectPart>();
            public UUID Item;
        }

        /// <summary>
        /// An object of 1 + <paramref name="children"/> prims; the script is in the root. <paramref name="targets"/> says which prims (0 the root) have a sit target. The script holds <paramref name="mask"/> from
        /// <paramref name="granter"/>.
        /// </summary>
        private Rig Build(int children = 1, int[] targets = null, UUID? granter = null, int mask = 0)
        {
            targets = targets ?? new[] { 0 };
            Rig rig = new Rig { Root = Prim("root", new Vector3(100f, 128f, 25f), targets.Contains(0)), Item = UUID.Random() };
            SceneObjectGroup group = new SceneObjectGroup(rig.Root);
            for (int i = 1; i <= children; i++)
            {
                SceneObjectPart child = Prim("child" + i, new Vector3(100f, 128f, 25f), targets.Contains(i));
                group.AddPart(child);
                rig.Children.Add(child);
            }
            World.AddNewSceneObject(group, false);   // every prim is in the region's lookups
            rig.Root.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = rig.Item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(),
                PermsGranter = granter ?? UUID.Zero, PermsMask = mask,
            }, false, false);
            return rig;
        }

        private Interpreter Do(Rig rig, string globals, string body)
        {
            return Run(rig.Root, globals + " default { state_entry() { " + body + " } }", rig.Item);
        }

        private LSLSystemAPI Api(Rig rig)
        {
            return ApiFor(rig.Root, item: rig.Item);
        }

        private static string Key(Resident r)
        {
            return r.Id.ToString();
        }

        // ---- the names and the values

        [Test]
        public void TheConstantsHaveSecondLifesValuesAndTheTwoHalNamesTheirOwn()
        {
            (string name, int value)[] constants =
            {
                ("PRIM_SIT_FLAGS", 50), ("SIT_FLAG_SIT_TARGET", 0x1), ("SIT_FLAG_ALLOW_UNSIT", 0x2), ("SIT_FLAG_SCRIPTED_ONLY", 0x4), ("SIT_FLAG_NO_COLLIDE", 0x10), ("SIT_FLAG_NO_DAMAGE", 0x20),
                ("SIT_OK", 1), ("SIT_NO_SIT_TARGET", -3), ("SIT_INVALID_AGENT", -4), ("SIT_INVALID_LINK", -5), ("SIT_NO_ACCESS", -6), ("SIT_INVALID_OBJECT", -7),
                ("HAL_PERMISSION_FORCE_SIT", 0x20000), ("HAL_SIT_NO_PERMISSION", -2), ("PRIM_ALLOW_UNSIT", 39), ("PRIM_SCRIPTED_SIT_ONLY", 40),
            };
            string globals = string.Join(" ", constants.Select((c, i) => "integer g" + i + ";"));
            string body = string.Join(" ", constants.Select((c, i) => "g" + i + " = " + c.name + ";"));

            Interpreter run = Do(Build(), globals, body);

            for (int i = 0; i < constants.Length; i++)
                Assert.That((int)run.ScriptState.Globals[i], Is.EqualTo(constants[i].value), constants[i].name);
        }

        [Test]
        public void TheExperienceNamesAreStillNotDefinedAndNoCallAnswersMinusOne()
        {
            Assert.That(Compiles("default { state_entry() { integer i = SIT_NOT_EXPERIENCE; } }"), Is.False, "Delayed with experiences");
            Assert.That(Compiles("default { state_entry() { integer i = SIT_NO_EXPERIENCE_PERMISSION; } }"), Is.False, "Delayed with experiences");
        }

        [Test]
        public void TheCallsCompileWithTheirSignatures()
        {
            Assert.That(Compiles("default { state_entry() { llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT); integer f = llGetLinkSitFlags(LINK_ROOT); integer r = llSitOnLink(llGetOwner(), 1); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llSetLinkSitFlags(1); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { integer i = llSetLinkSitFlags(1, 2); } }"), Is.False, "no value");
            Assert.That(Compiles("default { state_entry() { string s = llGetLinkSitFlags(1); } }"), Is.False, "an integer");
            Assert.That(Compiles("default { state_entry() { llSitOnLink(llGetOwner()); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { string s = llSitOnLink(llGetOwner(), 1); } }"), Is.False, "an integer");
        }

        // ---- llSetLinkSitFlags and llGetLinkSitFlags

        [Test]
        public void ANewPrimAnswersAllowUnsitAndASitTargetAddsItsFlag()
        {
            Rig rig = Build(children: 1, targets: new[] { 0 });

            Interpreter run = Do(rig, "integer root; integer child;", "root = llGetLinkSitFlags(LINK_ROOT); child = llGetLinkSitFlags(2);");

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(AllowUnsit | SitTargetFlag), "SIT_FLAG_SIT_TARGET is set while the prim's sit target is active");
            Assert.That((int)run.ScriptState.Globals[1], Is.EqualTo(AllowUnsit), "and not when it has none");
            Assert.That(Delays, Is.Empty, "neither function has a delay");
        }

        [Test]
        public void SettingReplacesTheFlagsAndTheStoredFlagsAreAnsweredWhetherOrNotThereIsASitTarget()
        {
            Rig rig = Build(children: 1, targets: new[] { 0 });

            Interpreter run = Do(rig, "integer root; integer child;",
                "llSetLinkSitFlags(LINK_ROOT, SIT_FLAG_SCRIPTED_ONLY | SIT_FLAG_NO_DAMAGE); llSetLinkSitFlags(2, SIT_FLAG_NO_COLLIDE); root = llGetLinkSitFlags(1); child = llGetLinkSitFlags(2);");

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(ScriptedOnly | NoDamage | SitTargetFlag), "replaced, not added: ALLOW_UNSIT is off now");
            Assert.That((int)run.ScriptState.Globals[1], Is.EqualTo(NoCollide), "a prim with no sit target keeps what a script set, to read it back");
            Assert.That(rig.Root.SitFlags, Is.EqualTo(ScriptedOnly | NoDamage));
        }

        [Test]
        public void ForgivingInputTheSitTargetBitAndUndefinedBitsAreIgnored()
        {
            Rig rig = Build(children: 0);

            Interpreter run = Do(rig, "integer a; integer b;",
                "llSetLinkSitFlags(LINK_ROOT, SIT_FLAG_SIT_TARGET | 0x8 | 0x40 | 0x80 | 0x100 | 0x40000000); a = llGetLinkSitFlags(1);" +
                "llSetLinkSitFlags(LINK_ROOT, -1); b = llGetLinkSitFlags(1);");

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(SitTargetFlag), "nothing was stored, so ALLOW_UNSIT is off too: the script passed none of the four");
            Assert.That((int)run.ScriptState.Globals[1], Is.EqualTo(AllowUnsit | ScriptedOnly | NoCollide | NoDamage | SitTargetFlag));
        }

        [Test]
        public void RemovingTheSitTargetLeavesTheFlagsAndTheSitTargetBitGoes()
        {
            Rig rig = Build(children: 0);
            Do(rig, "", "llSetLinkSitFlags(LINK_ROOT, SIT_FLAG_SCRIPTED_ONLY); llSetPrimitiveParams([PRIM_SIT_TARGET, FALSE, ZERO_VECTOR, ZERO_ROTATION]);");

            Interpreter run = Do(rig, "integer f;", "f = llGetLinkSitFlags(LINK_ROOT);");

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(ScriptedOnly));
        }

        [Test]
        public void SettingNamesPrimsAsEveryLinkFunctionDoes()
        {
            Rig rig = Build(children: 3, targets: new[] { 0, 1, 2, 3 });
            SceneObjectPart c1 = rig.Children[0], c2 = rig.Children[1], c3 = rig.Children[2];

            Do(rig, "", "llSetLinkSitFlags(LINK_SET, SIT_FLAG_NO_DAMAGE);");
            Assert.That(new[] { rig.Root, c1, c2, c3 }.Select(p => p.SitFlags), Is.All.EqualTo(NoDamage), "LINK_SET");

            Do(rig, "", "llSetLinkSitFlags(LINK_ALL_OTHERS, SIT_FLAG_NO_COLLIDE);");
            Assert.That(rig.Root.SitFlags, Is.EqualTo(NoDamage));
            Assert.That(new[] { c1, c2, c3 }.Select(p => p.SitFlags), Is.All.EqualTo(NoCollide), "LINK_ALL_OTHERS: everything but the script's prim");

            Do(rig, "", "llSetLinkSitFlags(LINK_ALL_CHILDREN, SIT_FLAG_SCRIPTED_ONLY);");
            Assert.That(rig.Root.SitFlags, Is.EqualTo(NoDamage));
            Assert.That(new[] { c1, c2, c3 }.Select(p => p.SitFlags), Is.All.EqualTo(ScriptedOnly), "LINK_ALL_CHILDREN");

            Do(rig, "", "llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT); llSetLinkSitFlags(3, SIT_FLAG_ALLOW_UNSIT | SIT_FLAG_NO_DAMAGE);");
            Assert.That(rig.Root.SitFlags, Is.EqualTo(AllowUnsit), "LINK_THIS is the root here");
            Assert.That(c2.SitFlags, Is.EqualTo(AllowUnsit | NoDamage), "a prim's number");
            Assert.That(c1.SitFlags, Is.EqualTo(ScriptedOnly), "and no other prim");
        }

        [Test]
        public void ANumberThatIsNoPrimAndASeatedAvatarsLinkDoNothingAndSayNothing()
        {
            Rig rig = Build(children: 1, targets: new[] { 0 });
            Resident rider = Avatar();
            Assert.That(rider.Presence.SitByScript(rig.Root), Is.SameAs(rig.Root), "the setup: a seated avatar has a link number after the prims");
            Interpreter run = Do(rig, "integer f;", "llSetLinkSitFlags(3, SIT_FLAG_NO_DAMAGE); llSetLinkSitFlags(99, SIT_FLAG_NO_DAMAGE); llSetLinkSitFlags(-77, SIT_FLAG_NO_DAMAGE); f = llGetLinkSitFlags(1);");

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(AllowUnsit | SitTargetFlag), "nothing changed");
            Assert.That(rig.Children[0].SitFlags, Is.EqualTo(AllowUnsit));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void StrictOutputAConstantForSeveralPrimsASeatedAvatarsLinkAndANumberThatIsNoPrimAnswerZero()
        {
            Rig rig = Build(children: 2, targets: new[] { 0, 1, 2 });
            Do(rig, "", "llSetLinkSitFlags(LINK_SET, SIT_FLAG_SCRIPTED_ONLY);");
            Resident rider = Avatar();
            Assert.That(rider.Presence.SitByScript(rig.Root), Is.Not.Null, "the setup");

            Interpreter run = Do(rig, "integer set; integer others; integer children; integer rideLink; integer none; integer negative; integer root; integer thisPrim; integer second;",
                "set = llGetLinkSitFlags(LINK_SET); others = llGetLinkSitFlags(LINK_ALL_OTHERS); children = llGetLinkSitFlags(LINK_ALL_CHILDREN); rideLink = llGetLinkSitFlags(4); none = llGetLinkSitFlags(50);" +
                "negative = llGetLinkSitFlags(-9); root = llGetLinkSitFlags(LINK_ROOT); thisPrim = llGetLinkSitFlags(LINK_THIS); second = llGetLinkSitFlags(2);");

            object[] g = run.ScriptState.Globals;
            Assert.That(new[] { (int)g[0], (int)g[1], (int)g[2], (int)g[3], (int)g[4], (int)g[5] }, Is.All.Zero, "several prims, a seated avatar, no prim: 0");
            Assert.That((int)g[6], Is.EqualTo(ScriptedOnly | SitTargetFlag));
            Assert.That((int)g[7], Is.EqualTo(ScriptedOnly | SitTargetFlag), "LINK_THIS");
            Assert.That((int)g[8], Is.EqualTo(ScriptedOnly | SitTargetFlag), "a prim's number");
        }

        // ---- the prim parameters

        [Test]
        public void PrimSitFlagsSetsAsTheFunctionDoesAndGetsTheFlags()
        {
            Rig rig = Build(children: 1, targets: new[] { 0 });

            Interpreter run = Do(rig, "list r; list child;",
                "llSetPrimitiveParams([PRIM_SIT_FLAGS, SIT_FLAG_SCRIPTED_ONLY | SIT_FLAG_NO_COLLIDE | SIT_FLAG_SIT_TARGET | 0x8000]); r = llGetPrimitiveParams([PRIM_SIT_FLAGS]);" +
                "llSetLinkPrimitiveParamsFast(2, [PRIM_SIT_FLAGS, SIT_FLAG_NO_DAMAGE]); child = llGetLinkPrimitiveParams(2, [PRIM_SIT_FLAGS]);");

            Assert.That(((Halcyon.Phlox.Types.LSLList)run.ScriptState.Globals[0]).Data.ToArray(), Is.EqualTo(new object[] { ScriptedOnly | NoCollide | SitTargetFlag }), "the get answers the flags as llGetLinkSitFlags does, the sit target bit included");
            Assert.That(rig.Root.SitFlags, Is.EqualTo(ScriptedOnly | NoCollide), "forgiving input as the function: the sit target bit and the undefined bit are not stored");
            Assert.That(((Halcyon.Phlox.Types.LSLList)run.ScriptState.Globals[1]).Data.ToArray(), Is.EqualTo(new object[] { NoDamage }));
        }

        [Test]
        public void PrimAllowUnsitAndPrimScriptedSitOnlySetOrClearOneFlagEachAndGetAnswerOneOrZero()
        {
            Rig rig = Build(children: 0);
            Do(rig, "", "llSetLinkSitFlags(LINK_ROOT, SIT_FLAG_NO_DAMAGE | SIT_FLAG_NO_COLLIDE);");

            Interpreter run = Do(rig, "list a; list b; list c; list d; list e;",
                "llSetPrimitiveParams([PRIM_ALLOW_UNSIT, 5]); a = llGetPrimitiveParams([PRIM_ALLOW_UNSIT, PRIM_SCRIPTED_SIT_ONLY]);" +
                "llSetPrimitiveParams([PRIM_SCRIPTED_SIT_ONLY, -1]); b = llGetPrimitiveParams([PRIM_ALLOW_UNSIT, PRIM_SCRIPTED_SIT_ONLY]);" +
                "llSetPrimitiveParams([PRIM_ALLOW_UNSIT, 0]); c = llGetPrimitiveParams([PRIM_ALLOW_UNSIT, PRIM_SCRIPTED_SIT_ONLY]);" +
                "llSetPrimitiveParams([PRIM_SCRIPTED_SIT_ONLY, FALSE]); d = llGetPrimitiveParams([PRIM_ALLOW_UNSIT, PRIM_SCRIPTED_SIT_ONLY]); e = llGetPrimitiveParams([PRIM_SIT_FLAGS]);");

            object[] g = run.ScriptState.Globals;
            Assert.That(((Halcyon.Phlox.Types.LSLList)g[0]).Data.ToArray(), Is.EqualTo(new object[] { 1, 0 }), "any non-zero value is on; the other flags are not touched");
            Assert.That(((Halcyon.Phlox.Types.LSLList)g[1]).Data.ToArray(), Is.EqualTo(new object[] { 1, 1 }));
            Assert.That(((Halcyon.Phlox.Types.LSLList)g[2]).Data.ToArray(), Is.EqualTo(new object[] { 0, 1 }));
            Assert.That(((Halcyon.Phlox.Types.LSLList)g[3]).Data.ToArray(), Is.EqualTo(new object[] { 0, 0 }));
            Assert.That(((Halcyon.Phlox.Types.LSLList)g[4]).Data.ToArray(), Is.EqualTo(new object[] { NoCollide | NoDamage | SitTargetFlag }), "the other two flags were never touched");
        }

        [Test]
        public void TheTwoOlderRulesConsumeTheirValueSoTheRuleAfterThemIsRead()
        {
            Rig rig = Build(children: 0);

            Do(rig, "", "llSetPrimitiveParams([PRIM_ALLOW_UNSIT, 0, PRIM_SCRIPTED_SIT_ONLY, 1, PRIM_NAME, \"after\"]);");

            Assert.That(rig.Root.Name, Is.EqualTo("after"), "before, the value was read as a rule of its own and the rest was lost");
            Assert.That(rig.Root.SitFlags, Is.EqualTo(ScriptedOnly));
        }

        [Test]
        public void AnIncompleteRuleSetsNothing()
        {
            Rig rig = Build(children: 1, targets: new[] { 0 });

            Do(rig, "", "llSetPrimitiveParams([PRIM_SIT_FLAGS]); llSetPrimitiveParams([PRIM_ALLOW_UNSIT]); llSetPrimitiveParams([PRIM_SCRIPTED_SIT_ONLY]);" +
                "llSetPrimitiveParams([PRIM_LINK_TARGET, 2, PRIM_SIT_FLAGS]); llSetPrimitiveParams([PRIM_NAME, \"kept\", PRIM_SIT_FLAGS]);");

            Assert.That(rig.Root.SitFlags, Is.EqualTo(AllowUnsit));
            Assert.That(rig.Children[0].SitFlags, Is.EqualTo(AllowUnsit));
            Assert.That(rig.Root.Name, Is.EqualTo("kept"), "what came before the incomplete rule was applied");
        }

        [Test]
        public void PrimLinkTargetSetsAndGetsPerPrimAndASeatedAvatarsLinkAnswersZero()
        {
            Rig rig = Build(children: 2, targets: new[] { 0, 1, 2 });
            Do(rig, "", "llSetLinkPrimitiveParamsFast(LINK_SET, [PRIM_SIT_FLAGS, SIT_FLAG_NO_DAMAGE, PRIM_LINK_TARGET, 3, PRIM_SIT_FLAGS, SIT_FLAG_SCRIPTED_ONLY]);");
            Resident rider = Avatar();
            Assert.That(rider.Presence.SitByScript(rig.Root), Is.Not.Null, "the setup");

            Interpreter run = Do(rig, "list all; list rider;", "all = llGetLinkPrimitiveParams(LINK_SET, [PRIM_SIT_FLAGS]); rider = llGetLinkPrimitiveParams(4, [PRIM_SIT_FLAGS, PRIM_ALLOW_UNSIT, PRIM_SCRIPTED_SIT_ONLY]);");

            Assert.That(((Halcyon.Phlox.Types.LSLList)run.ScriptState.Globals[0]).Data.ToArray(), Is.EqualTo(new object[] { NoDamage | SitTargetFlag, NoDamage | SitTargetFlag, ScriptedOnly | SitTargetFlag }).Or.EqualTo(new object[] { NoDamage | SitTargetFlag, NoDamage | SitTargetFlag, ScriptedOnly | SitTargetFlag, 0 }),
                "one answer per prim, in link order (an avatar's link adds a 0)");
            Assert.That(((Halcyon.Phlox.Types.LSLList)run.ScriptState.Globals[1]).Data.ToArray(), Is.EqualTo(new object[] { 0, 0, 0 }), "an avatar is no prim: strict output");
        }

        // ---- llSitOnLink: the checks in the ADR's order

        private Rig SeatRig(Resident granter = null, int mask = ForceSit, int children = 1, int[] targets = null)
        {
            return Build(children, targets ?? new[] { 0 }, granter?.Id, mask);
        }

        [Test]
        public void StepOneTheLink()
        {
            Resident r = Avatar();
            Rig rig = SeatRig(r, children: 2, targets: new[] { 0, 1, 2 });
            Resident rider = Avatar();
            Assert.That(rider.Presence.SitByScript(rig.Children[1]), Is.Not.Null, "the setup: an avatar's link number follows the prims");
            Assert.That(rider.Presence.SeatedByScript, Is.True);

            LSLSystemAPI api = Api(rig);

            Assert.That(api.llSitOnLink(Key(r), -1), Is.EqualTo(-5), "LINK_SET");
            Assert.That(api.llSitOnLink(Key(r), -2), Is.EqualTo(-5), "LINK_ALL_OTHERS");
            Assert.That(api.llSitOnLink(Key(r), -3), Is.EqualTo(-5), "LINK_ALL_CHILDREN");
            Assert.That(api.llSitOnLink(Key(r), 4), Is.EqualTo(-5), "a seated avatar's link");
            Assert.That(api.llSitOnLink(Key(r), 77), Is.EqualTo(-5), "a number that is no prim");
            Assert.That(api.llSitOnLink(Key(r), -77), Is.EqualTo(-5), "a number that is no prim");
            Assert.That(r.Presence.GetPosInfo().Parent, Is.Null, "nothing happened to the avatar on any failure");
        }

        [Test]
        public void StepOneComesBeforeEveryLaterStep()
        {
            Rig rig = SeatRig(granter: null, mask: 0);   // no permission, and the key below is no avatar

            Assert.That(Api(rig).llSitOnLink("not a key", -1), Is.EqualTo(-5));
            Assert.That(Say.Debug, Is.Empty, "a refusal at step 1 does not shout the permission");
        }

        [Test]
        public void StepTwoTheObject()
        {
            Resident r = Avatar();
            Rig worn = SeatRig(r);
            worn.Root.Shape.State = 6;   // an attachment point
            Assert.That(worn.Root.ParentGroup.IsAttachment, Is.True, "the setup");
            Rig deleted = SeatRig(r);
            typeof(SceneObjectGroup).GetField("m_isDeleted", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(deleted.Root.ParentGroup, true);   // a deletion in progress
            Rig claimed = SeatRig(r);
            claimed.Root.ParentGroup.IsBeingDerezzed = true;
            Rig crossing = SeatRig(r);
            crossing.Root.ParentGroup.StartTransit();

            Assert.That(Api(worn).llSitOnLink(Key(r), 1), Is.EqualTo(-7), "an attachment (a HUD too)");
            Assert.That(Api(deleted).llSitOnLink(Key(r), 1), Is.EqualTo(-7), "an object being deleted");
            Assert.That(Api(claimed).llSitOnLink(Key(r), 1), Is.EqualTo(-7), "being taken");
            Assert.That(Api(crossing).llSitOnLink(Key(r), 1), Is.EqualTo(-7), "or crossing");
            Assert.That(r.Presence.GetPosInfo().Parent, Is.Null);
        }

        [Test]
        public void StepTwoComesBeforeTheAvatarAndThePermission()
        {
            Rig worn = SeatRig(granter: null, mask: 0);
            worn.Root.Shape.State = 6;

            Assert.That(Api(worn).llSitOnLink("not a key", 1), Is.EqualTo(-7));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void StepThreeTheAvatar()
        {
            Resident absent = Avatar();
            World.SceneContents.RemoveScenePresence(absent.Id);
            Resident child = Avatar(child: true);
            Resident transit = Avatar();
            Rig rig = Build(1, new[] { 0 }, transit.Id, ForceSit);
            MarkInTransit(transit);

            LSLSystemAPI api = Api(rig);

            Assert.That(api.llSitOnLink("not a key", 1), Is.EqualTo(-4));
            Assert.That(api.llSitOnLink("", 1), Is.EqualTo(-4));
            Assert.That(api.llSitOnLink(UUID.Zero.ToString(), 1), Is.EqualTo(-4));
            Assert.That(api.llSitOnLink(UUID.Random().ToString(), 1), Is.EqualTo(-4), "a key that is nobody");
            Assert.That(api.llSitOnLink(Key(absent), 1), Is.EqualTo(-4), "an avatar that left");
            Assert.That(api.llSitOnLink(Key(child), 1), Is.EqualTo(-4), "not a root avatar of this region");
            Assert.That(api.llSitOnLink(Key(transit), 1), Is.EqualTo(-4), "in transit");
            Assert.That(Say.Debug, Is.Empty, "the permission is not shouted for an avatar that is none");
        }

        [Test]
        public void StepThreeComesBeforeThePermission()
        {
            Rig rig = SeatRig(granter: null, mask: 0);

            Assert.That(Api(rig).llSitOnLink(UUID.Random().ToString(), 1), Is.EqualTo(-4));
        }

        [Test]
        public void StepFourThePermissionAndTheShoutOncePerRun()
        {
            Resident r = Avatar();
            Rig rig = SeatRig(granter: null, mask: 0);
            LSLSystemAPI api = Api(rig);

            Assert.That(api.llSitOnLink(Key(r), 1), Is.EqualTo(-2), "HAL_SIT_NO_PERMISSION");
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
            Assert.That(Say.Debug[0], Does.Contain("llSitOnLink").And.Contain("HAL_PERMISSION_FORCE_SIT").And.Contain("llRequestPermissions"));
            Assert.That(api.llSitOnLink(Key(r), 1), Is.EqualTo(-2));
            Assert.That(api.llSitOnLink(Key(r), 1), Is.EqualTo(-2));
            Assert.That(Say.Debug, Has.Count.EqualTo(1), "once per run");
            Assert.That(r.Presence.GetPosInfo().Parent, Is.Null);

            api.OnScriptReset();
            Assert.That(api.llSitOnLink(Key(r), 1), Is.EqualTo(-2));
            Assert.That(Say.Debug, Has.Count.EqualTo(2), "a new run is told again");
        }

        [Test]
        public void StepFourAnotherAvatarsPermissionOrAnotherPermissionIsNone()
        {
            Resident r = Avatar();
            Resident other = Avatar();
            Rig byOther = SeatRig(other);
            Rig otherMask = SeatRig(r, mask: TriggerAnimation | 4);

            Assert.That(Api(byOther).llSitOnLink(Key(r), 1), Is.EqualTo(-2), "one granter per script: it was granted by another avatar");
            Assert.That(Api(otherMask).llSitOnLink(Key(r), 1), Is.EqualTo(-2), "the animation permission is not the sit permission");
        }

        [Test]
        public void StepFourTheOwnerOfTheObjectAndTheObjectsOwnerOnlyPermissionAreNotImplicit()
        {
            Resident owner = Avatar();
            Rig rig = Build(1, new[] { 0 });
            rig.Root.OwnerID = owner.Id;

            Assert.That(Api(rig).llSitOnLink(Key(owner), 1), Is.EqualTo(-2), "the object's owner is asked like anyone");
        }

        [Test]
        public void ABotIsNeverSeatedThisWayWhateverTheMask()
        {
            Resident bot = Avatar(bot: true);
            Rig rig = SeatRig(bot);

            Assert.That(Api(rig).llSitOnLink(Key(bot), 1), Is.EqualTo(-2));
            Assert.That(bot.Presence.GetPosInfo().Parent, Is.Null);
        }

        [Test]
        public void StepFiveTheParcel()
        {
            Resident r = Avatar();
            Rig rig = SeatRig(r);
            LandObject banned = new LandObject(UUID.Random(), false, World);
            banned.landData.ParcelAccessList.Add(new ParcelAccessEntry { AgentID = r.Id, Flags = AccessList.Ban, Time = new DateTime() });
            ILandChannel channel = Substitute.For<ILandChannel>();
            channel.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(banned);
            World.LandChannel = channel;
            World.Permissions.OnBypassPermissions += () => false;   // the fixture's region bypasses permissions; parcel bans are among them

            Assert.That(Api(rig).llSitOnLink(Key(r), 1), Is.EqualTo(-6), "SIT_NO_ACCESS: banned from the parcel of the script's prim");
            Assert.That(r.Presence.GetPosInfo().Parent, Is.Null);

            Resident other = Avatar();
            Rig fine = SeatRig(other);
            Assert.That(Api(fine).llSitOnLink(Key(other), 1), Is.EqualTo(1), "somebody else is not banned");
        }

        [Test]
        public void StepFiveComesAfterThePermissionAndBeforeTheTarget()
        {
            Resident r = Avatar();
            Rig noPermission = SeatRig(granter: null, mask: 0);
            Rig noTarget = SeatRig(r, targets: new int[0]);
            LandObject restricted = new LandObject(UUID.Random(), false, World);
            restricted.landData.Flags |= (uint)ParcelFlags.UseAccessList;   // an access list the avatar is not on
            ILandChannel channel = Substitute.For<ILandChannel>();
            channel.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(restricted);
            World.LandChannel = channel;
            World.Permissions.OnBypassPermissions += () => false;   // the fixture's region bypasses permissions; parcel bans are among them

            Assert.That(Api(noPermission).llSitOnLink(Key(r), 1), Is.EqualTo(-2), "the permission first");
            Assert.That(Api(noTarget).llSitOnLink(Key(r), 1), Is.EqualTo(-6), "then the parcel, before the target is looked for");
        }

        [Test]
        public void StepSixTheTarget()
        {
            Resident r = Avatar();
            Rig none = SeatRig(r, targets: new int[0]);
            Assert.That(Api(none).llSitOnLink(Key(r), 1), Is.EqualTo(-3), "SIT_NO_SIT_TARGET: no prim of the object has one");
            Assert.That(r.Presence.GetPosInfo().Parent, Is.Null);

            Rig full = SeatRig(r, children: 0, targets: new[] { 0 });
            Resident holder = Avatar();
            Assert.That(holder.Presence.SitByScript(full.Root), Is.Not.Null);
            Assert.That(Api(full).llSitOnLink(Key(r), 1), Is.EqualTo(-3), "every target is taken");
        }

        [Test]
        public void OnSuccessTheAvatarIsSeatedOnTheNamedTargetMarkedAndTheAnswerIsOk()
        {
            Resident r = Avatar();
            Rig rig = SeatRig(r, children: 2, targets: new[] { 0, 1, 2 });
            Do(rig, "", "llSetLinkSitFlags(2, SIT_FLAG_SCRIPTED_ONLY);");   // scripted-only targets count for a script

            Interpreter run = Do(rig, "integer r;", "r = llSitOnLink(\"" + Key(r) + "\", 2);");

            Assert.That((int)run.ScriptState.Globals[0], Is.EqualTo(1), "SIT_OK");
            Assert.That(r.Presence.GetSitTargetPart(), Is.SameAs(rig.Children[0]));
            Assert.That(r.Presence.SeatedByScript, Is.True);
            Assert.That(r.Presence.PhysicsActor, Is.Null);
            Assert.That(Delays, Is.Empty, "no delay: the wiki gives none");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void IfTheNamedTargetIsTakenTheNextFreeOneInLinkOrderIsUsed()
        {
            Resident first = Avatar();
            Resident second = Avatar();
            Rig rig = Build(2, new[] { 0, 1, 2 }, second.Id, ForceSit);
            Assert.That(first.Presence.SitByScript(rig.Children[0]), Is.SameAs(rig.Children[0]), "the setup: the named target is taken");

            Assert.That(Api(rig).llSitOnLink(Key(second), 2), Is.EqualTo(1));

            Assert.That(second.Presence.GetSitTargetPart(), Is.SameAs(rig.Root), "link order: the root before the third prim");
        }

        [Test]
        public void TheAvatarStandsFromWhereverItIsAndTheSeatItLeftIsFree()
        {
            Resident r = Avatar();
            Rig rig = SeatRig(r, children: 1, targets: new[] { 0 });
            Rig other = SeatRig(r, children: 0, targets: new[] { 0 });
            Assert.That(Api(other).llSitOnLink(Key(r), 1), Is.EqualTo(1));
            Assert.That(r.Presence.GetSitTargetPart(), Is.SameAs(other.Root));

            Assert.That(Api(rig).llSitOnLink(Key(r), 1), Is.EqualTo(1));

            Assert.That(r.Presence.GetSitTargetPart(), Is.SameAs(rig.Root));
            Assert.That(other.Root.ParentGroup.IsSeatedAnywhere(r.Id), Is.False);
        }

        [Test]
        public void AnAvatarAlreadyOnTheChosenTargetStaysAndIsMarked()
        {
            Resident r = Avatar();
            Rig rig = SeatRig(r, children: 0);
            r.Presence.HandleAgentRequestSit(r.Client, r.Id, rig.Root.UUID, Vector3.Zero);
            Assert.That(r.Presence.SeatedByScript, Is.False, "the setup: it sat by its own request");

            Assert.That(Api(rig).llSitOnLink(Key(r), 1), Is.EqualTo(1));

            Assert.That(r.Presence.GetSitTargetPart(), Is.SameAs(rig.Root));
            Assert.That(r.Presence.SeatedByScript, Is.True);
        }

        [Test]
        public void ASeatThatHoldsAnAvatarDoesNotHoldItFromAnotherSitOnLinkBecauseTheAvatarGrantedThisScriptToo()
        {
            Resident r = Avatar();
            Rig trap = SeatRig(r, children: 0);
            Do(trap, "", "llSetLinkSitFlags(LINK_ROOT, 0);");
            Assert.That(Api(trap).llSitOnLink(Key(r), 1), Is.EqualTo(1));
            Rig other = SeatRig(r, children: 0);

            Assert.That(Api(other).llSitOnLink(Key(r), 1), Is.EqualTo(1));

            Assert.That(r.Presence.GetSitTargetPart(), Is.SameAs(other.Root));
        }

        // ---- the permission lifecycle

        private Rig ThroughTheDialog(Resident r, int ask, int answer, out UUID item)
        {
            Rig rig = Build(1, new[] { 0 });
            item = rig.Item;
            Do(rig, "", "llRequestPermissions(\"" + Key(r) + "\", " + ask + ");");
            Assert.That(r.Client.ScriptQuestions, Has.Count.EqualTo(1), "the viewer is asked");
            r.Client.AnswerScript(rig.Root.UUID, rig.Item, answer);
            return rig;
        }

        [Test]
        public void TheRegionSendsAnOrdinaryScriptQuestionWithTheViewersOwnBit()
        {
            Resident r = Avatar();

            Rig rig = ThroughTheDialog(r, ForceSit | TriggerAnimation, ForceSit | TriggerAnimation, out _);

            Assert.That(r.Client.ScriptQuestions[0].Question, Is.EqualTo(ForceSit | TriggerAnimation), "alone or with other permissions");
            Assert.That(Api(rig).llSitOnLink(Key(r), 1), Is.EqualTo(1), "the answer granted it");
        }

        [Test]
        public void TheViewersAnswerHoldsNothingThatWasNotAskedFor()
        {
            Resident r = Avatar();

            Rig rig = ThroughTheDialog(r, TriggerAnimation, ForceSit | TriggerAnimation, out _);

            Assert.That(Api(rig).llSitOnLink(Key(r), 1), Is.EqualTo(-2), "a viewer's answer is data, not a grant");
        }

        [Test]
        public void AnyAvatarMayGrantItAndANoGrantIsNone()
        {
            Resident stranger = Avatar();
            Rig granted = ThroughTheDialog(stranger, ForceSit, ForceSit, out _);
            Assert.That(Api(granted).llSitOnLink(Key(stranger), 1), Is.EqualTo(1), "not only the owner");

            Resident refuses = Avatar();
            Rig refused = ThroughTheDialog(refuses, ForceSit, 0, out _);
            Assert.That(Api(refused).llSitOnLink(Key(refuses), 1), Is.EqualTo(-2));
        }

        [Test]
        public void ItIsNeverImplicitNotForAnAttachmentsWearerNotForAnAvatarSeatedOnTheObjectAndNotForTheOwner()
        {
            Resident wearer = Avatar();
            Rig worn = Build(0, new[] { 0 });
            worn.Root.OwnerID = wearer.Id;
            worn.Root.Shape.State = 6;
            Do(worn, "", "llRequestPermissions(llGetOwner(), PERMISSION_TRIGGER_ANIMATION | HAL_PERMISSION_FORCE_SIT);");
            Assert.That(wearer.Client.ScriptQuestions, Has.Count.EqualTo(1), "an attachment's wearer is asked: the automatic ones do not hold it");
            Assert.That(wearer.Client.ScriptQuestions[0].Question, Is.EqualTo(TriggerAnimation | ForceSit));

            Resident sitter = Avatar();
            Rig seat = Build(0, new[] { 0 });
            sitter.Presence.HandleAgentRequestSit(sitter.Client, sitter.Id, seat.Root.UUID, Vector3.Zero);
            Do(seat, "", "llRequestPermissions(\"" + Key(sitter) + "\", HAL_PERMISSION_FORCE_SIT);");
            Assert.That(sitter.Client.ScriptQuestions, Has.Count.EqualTo(1), "an avatar sitting on the object is asked");

            Resident owner = Avatar();
            Rig mine = Build(0, new[] { 0 });
            mine.Root.OwnerID = owner.Id;
            Do(mine, "", "llRequestPermissions(llGetOwner(), HAL_PERMISSION_FORCE_SIT);");
            Assert.That(owner.Client.ScriptQuestions, Has.Count.EqualTo(1), "the object's owner is asked");
        }

        [Test]
        public void ABotHasNoViewerToAnswerSoTheRequestGrantsNothing()
        {
            Resident bot = Avatar(bot: true);
            Rig rig = Build(0, new[] { 0 });

            Do(rig, "integer p;", "llRequestPermissions(\"" + Key(bot) + "\", HAL_PERMISSION_FORCE_SIT); p = llGetPermissions();");

            Assert.That(Api(rig).llSitOnLink(Key(bot), 1), Is.EqualTo(-2));
        }

        [Test]
        public void AResetANewRequestAndAskingForNothingEachLoseIt()
        {
            Resident r = Avatar();

            Rig reset = ThroughTheDialog(r, ForceSit, ForceSit, out _);
            Assert.That(Api(reset).llSitOnLink(Key(r), 1), Is.EqualTo(1), "the setup");
            r.Presence.StandUp(false, true);
            Api(reset).OnScriptReset();
            Assert.That(Api(reset).llSitOnLink(Key(r), 1), Is.EqualTo(-2), "after a reset");

            Resident r2 = Avatar();
            Rig again = ThroughTheDialog(r2, ForceSit, ForceSit, out _);
            Do(again, "", "llRequestPermissions(\"" + Key(r2) + "\", PERMISSION_TRIGGER_ANIMATION);");
            Assert.That(r2.Client.ScriptQuestions, Has.Count.EqualTo(2), "the setup: the new request asks again");
            r2.Client.AnswerScript(again.Root.UUID, again.Item, TriggerAnimation);   // as every permission, the answer to the new request replaces what was held
            Assert.That(Api(again).llSitOnLink(Key(r2), 1), Is.EqualTo(-2), "a new request replaces what was held, whatever it asks for");

            Resident r3 = Avatar();
            Rig zero = ThroughTheDialog(r3, ForceSit, ForceSit, out _);
            Do(zero, "", "llRequestPermissions(NULL_KEY, 0);");
            Assert.That(Api(zero).llSitOnLink(Key(r3), 1), Is.EqualTo(-2), "asking for 0");
        }

        /// <summary>Pinned behaviour (the same as every runtime permission in Halcyon): a new request replaces the grant when it is <b>answered</b>, not when it is made.</summary>
        [Test]
        public void ANewRequestToAnotherAvatarLeavesTheOldGrantInPlaceUntilItIsAnswered()
        {
            Resident a = Avatar();
            Resident b = Avatar();
            Rig rig = ThroughTheDialog(a, ForceSit, ForceSit, out _);
            Do(rig, "", "llRequestPermissions(\"" + Key(b) + "\", PERMISSION_TRIGGER_ANIMATION);");
            Assert.That(b.Client.ScriptQuestions, Has.Count.EqualTo(1), "the setup: the other avatar is asked and has not answered");

            Assert.That(Api(rig).llSitOnLink(Key(a), 1), Is.EqualTo(1), "the first avatar's grant stands while the new request is open");
            a.Presence.StandUp(false, true);

            b.Client.AnswerScript(rig.Root.UUID, rig.Item, TriggerAnimation);

            Assert.That(Api(rig).llSitOnLink(Key(a), 1), Is.EqualTo(-2), "a new request, once answered, replaced the grant: one granter per script");
        }

        [Test]
        public void ANewOwnerLosesIt()
        {
            Resident r = Avatar();
            Rig rig = ThroughTheDialog(r, ForceSit, ForceSit, out _);
            Assert.That(Api(rig).llSitOnLink(Key(r), 1), Is.EqualTo(1), "the setup");
            r.Presence.StandUp(false, true);

            // a change of owner clears every runtime permission of the object's scripts (as for any permission)
            rig.Root.Inventory.ApplyNextOwnerPermissions();

            Assert.That(Api(rig).llSitOnLink(Key(r), 1), Is.EqualTo(-2));
        }

        // ---- helpers

        /// <summary>Marks the avatar as in transit to another region, as the transit controller does while a crossing is sent.</summary>
        private void MarkInTransit(Resident r)
        {
            FieldInfo field = typeof(Scene).GetField("m_transitController", BindingFlags.NonPublic | BindingFlags.Instance);
            object controller = field.GetValue(World);
            if (controller == null)
            {
                controller = new Halcyon.Region.Framework.AvatarTransit.AvatarTransitController(World);
                field.SetValue(World, controller);
            }
            var table = (Dictionary<UUID, Halcyon.Region.Framework.AvatarTransit.InTransitAvatar>)typeof(Halcyon.Region.Framework.AvatarTransit.AvatarTransitController)
                .GetField("_inTransitAvatars", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(controller);
            lock (table)
                table[r.Id] = new Halcyon.Region.Framework.AvatarTransit.InTransitAvatar((Halcyon.Region.Framework.AvatarTransit.AvatarTransitController)controller,
                    new Halcyon.Region.Framework.AvatarTransit.TransitArguments { UserId = r.Id, Type = Halcyon.Region.Framework.AvatarTransit.TransitType.OutboundCrossing }, null);
        }
    }
}
