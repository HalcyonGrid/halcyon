using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a script's reads of an avatar answer for an avatar on a closed parcel (ADR 0049 point 8, stage 6): a script sees an avatar only when the avatar's zone is the script's (the zone of the script's
    /// object: its root's position; an attachment's is its wearer's), and a hidden avatar is <b>absent</b>, not blanked: every read answers exactly as it answers for a key that is not in the region (compared with
    /// that answer, never with a fixed value). One test per row of the ADR's table; the rows that are not sensing (a delivery, a permission the avatar granted, the land holder's authority, an account lookup) are
    /// unaffected, and say so here. The parcel is the west 64 m, closed; the avatar is above the line only where a test says so.
    /// </summary>
    [TestFixture]
    public class ScriptPrivacyReadsTests : ScriptPrivacyFixture
    {
        private static readonly UUID GroupA = new UUID("11111111-2222-3333-4444-555555555555");

        private PrivacyWorld.Avatar m_av;
        private SceneObjectGroup m_hat;
        private SceneObjectPart m_host;

        [SetUp]
        public void SetUpAvatarAndHost()
        {
            m_av = Resident(Outside2, "Ina", "Inside");
            m_av.Viewer.ActiveGroupIdOverride = GroupA;
            AnimationSet anims = m_av.Presence.Animations;
            UUID stand = new UUID("2408fe9e-df1d-1d7d-f4ff-1384fa7b350f");   // the standing animation (the table of names is read from a file the tests do not run beside)
            AnimationSet.Animations.AnimStateNames.TryAdd(stand, "Standing");
            anims.SetStateAnimation(stand, stand, 1, UUID.Zero);
            m_hat = Land.Wear(m_av, "Hat");
            m_hat.RootPart.GroupID = GroupA;
            m_host = Object(Outside, Owner, "Reader");
            m_host.GroupID = GroupA;
            // the land holder is the script's owner on both parcels (llOverMyLand), the avatar is the owner's friend (llIsFriend)
            Land.Land.GetLandObject(30f, 128f).landData.OwnerID = Owner;
            Land.Land.GetLandObject(100f, 128f).landData.OwnerID = Owner;
            ScriptRegionLimits.For(World).Friends.Run = work => work();
            ScriptRegionLimits.For(World).Friends.Source = owner => owner == Owner ? new[] { m_av.Id } : new UUID[0];
        }

        // The four places the script and the avatar are in, each as it matters: a script outside a closed parcel and the avatar inside, the reverse, both on the parcel, both on open land.
        private void Place(Vector3 script, Vector3 avatar)
        {
            MoveObject(m_host, script);
            Land.MoveTo(m_av, avatar);
        }

        private string Fill(string expression, bool absent)
        {
            string key = absent ? UUID.Random().ToString() : m_av.Id.ToString();
            string hat = absent ? UUID.Random().ToString() : m_hat.UUID.ToString();
            return expression.Replace("{K}", key).Replace("{A}", hat).Replace("{G}", GroupA.ToString())
                .Replace("{NAME}", absent ? "Nobody Here" : "Ina Inside").Replace("{FIRST}", absent ? "Nobody" : "Ina").Replace("{LAST}", absent ? "Here" : "Inside");
        }

        /// <summary>What the script of <see cref="m_host"/> reads, as a string, with the keys of the avatar (or of nobody).</summary>
        private string Read(string expression, bool absent = false)
        {
            return Ask(m_host, Fill(expression, absent));
        }

        /// <summary>One row of the ADR's table: a read of an avatar by its key (or its name, or its worn object's key) that answers as for a key not in the region when the avatar is hidden.</summary>
        public sealed record Row(string Function, string Expression);

        public static IEnumerable<TestCaseData> ReadsOfAnAvatar()
        {
            Row[] rows =
            {
                new Row("llGetObjectDetails", "llList2CSV(llGetObjectDetails(\"{K}\", [OBJECT_NAME, OBJECT_POS, OBJECT_OWNER]))"),
                new Row("llGetAgentInfo", "(string)llGetAgentInfo(\"{K}\")"),
                new Row("llGetAgentSize", "(string)llGetAgentSize(\"{K}\")"),
                new Row("llGetAgentLanguage", "llGetAgentLanguage(\"{K}\")"),
                new Row("llGetAnimation", "llGetAnimation(\"{K}\")"),
                new Row("llGetAnimationList", "llList2CSV(llGetAnimationList(\"{K}\"))"),
                new Row("llGetVisualParams", "llList2CSV(llGetVisualParams(\"{K}\", [33]))"),
                new Row("iwGetAppearanceParam", "(string)iwGetAppearanceParam(\"{K}\", 31)"),
                new Row("llGetAttachedList", "llList2CSV(llGetAttachedList(\"{K}\"))"),
                new Row("llGetAttachedListFiltered", "llList2CSV(llGetAttachedListFiltered(\"{K}\", []))"),
                new Row("llSameGroup", "(string)llSameGroup(\"{K}\")"),
                new Row("iwActiveGroup", "(string)iwActiveGroup(\"{K}\", \"{G}\")"),
                new Row("llIsFriend", "(string)llIsFriend(\"{K}\")"),
                new Row("llKey2Name", "llKey2Name(\"{K}\")"),
                new Row("llGetDisplayName", "llGetDisplayName(\"{K}\")"),
                new Row("llGetUsername", "llGetUsername(\"{K}\")"),
                new Row("llName2Key", "(string)llName2Key(\"{NAME}\")"),
                new Row("llGetObjectMass", "(string)llGetObjectMass(\"{K}\")"),
                new Row("iwGetObjectMassMKS", "(string)iwGetObjectMassMKS(\"{K}\")"),
                new Row("llGetBoundingBox", "llList2CSV(llGetBoundingBox(\"{K}\"))"),
                new Row("iwGetWorldBoundingBox", "llList2CSV(iwGetWorldBoundingBox(\"{K}\"))"),
                new Row("llOverMyLand", "(string)llOverMyLand(\"{K}\")"),
                new Row("llGetHealth", "(string)llGetHealth(\"{K}\")"),
                new Row("llGetObjectDetails OBJECT_HEALTH, OBJECT_DAMAGE, OBJECT_DAMAGE_TYPE", "llList2CSV(llGetObjectDetails(\"{K}\", [OBJECT_HEALTH, OBJECT_DAMAGE, OBJECT_DAMAGE_TYPE]))"),
                new Row("iwGetAgentData DATA_ONLINE (the shortcut that a present avatar is online)", "iwGetAgentData(\"{K}\", DATA_ONLINE)"),
            };

            foreach (Row row in rows)
                yield return new TestCaseData(row).SetName(row.Function);
        }

        [TestCaseSource(nameof(ReadsOfAnAvatar))]
        public void AHiddenAvatarIsAnsweredAsAKeyThatIsNotInTheRegion(Row row)
        {
            string absent = Read(row.Expression, absent: true);

            Place(Outside, Outside2);
            Assert.That(Read(row.Expression), Is.Not.EqualTo(absent), "the setup: both on open land, the read sees the avatar");

            Place(Outside, Inside);   // the script is outside the closed parcel, the avatar on it
            Assert.That(Read(row.Expression), Is.EqualTo(absent), "a script outside a closed parcel reads an avatar on it as absent");

            Place(Inside, Outside2);  // the script is on the closed parcel, the avatar outside it
            Assert.That(Read(row.Expression), Is.EqualTo(absent), "a script on a closed parcel reads an avatar outside it as absent");

            Place(Inside, new Vector3(40f, 100f, 30f));   // both on the closed parcel
            Assert.That(Read(row.Expression), Is.Not.EqualTo(absent), "on the same closed parcel they see each other");

            Place(Outside, Outside2);
            Assert.That(Read(row.Expression), Is.Not.EqualTo(absent), "and the avatar is seen again when it steps off the parcel, at once");
        }

        [TestCaseSource(nameof(ReadsOfAnAvatar))]
        public void AnAvatarAboveTheLineOfAClosedParcelIsSeenByEveryScript(Row row)
        {
            string absent = Read(row.Expression, absent: true);

            Place(Outside, InsideAbove);

            Assert.That(Read(row.Expression), Is.Not.EqualTo(absent), "above 50 m an avatar on a closed parcel is open");
        }

        // ---- the reads of an avatar's worn object: a hidden avatar's attachments are absent too

        public static IEnumerable<TestCaseData> ReadsOfAnAttachment()
        {
            Row[] rows =
            {
                new Row("llGetObjectDetails of an attachment", "llList2CSV(llGetObjectDetails(\"{A}\", [OBJECT_NAME, OBJECT_POS, OBJECT_OWNER, OBJECT_ATTACHED_POINT]))"),
                new Row("llKey2Name of an attachment", "llKey2Name(\"{A}\")"),
                new Row("llGetObjectMass of an attachment", "(string)llGetObjectMass(\"{A}\")"),
                new Row("llGetBoundingBox of an attachment", "llList2CSV(llGetBoundingBox(\"{A}\"))"),
                new Row("llGetObjectPrimCount of an attachment", "(string)llGetObjectPrimCount(\"{A}\")"),
                new Row("llGetObjectLinkKey of an attachment", "(string)llGetObjectLinkKey(\"{A}\", 1)"),
                new Row("llOverMyLand of an attachment", "(string)llOverMyLand(\"{A}\")"),
                new Row("iwActiveGroup of an attachment", "(string)iwActiveGroup(\"{A}\", \"{G}\")"),
                new Row("llGetOwnerKey of an attachment (the key itself, as for an object not in the region)", "(string)llGetOwnerKey(\"{A}\")"),
            };

            foreach (Row row in rows)
                yield return new TestCaseData(row).SetName(row.Function);
        }

        [TestCaseSource(nameof(ReadsOfAnAttachment))]
        public void AHiddenAvatarsAttachmentIsAnsweredAsAnObjectThatIsNotInTheRegion(Row row)
        {
            Place(Outside, Outside2);
            Assert.That(Read(row.Expression), Is.Not.EqualTo(Read(row.Expression, absent: true)), "the setup: on open land the read sees the attachment");

            Place(Outside, Inside);
            string hidden = Read(row.Expression);

            string absent = Read(row.Expression, absent: true);
            if (row.Function.StartsWith("llGetOwnerKey"))
                Assert.That(hidden, Is.EqualTo(m_hat.UUID.ToString()), "the key itself, which is what the read answers for an object that is not in the region");
            else
                Assert.That(hidden, Is.EqualTo(absent), "a hidden avatar's attachment is absent");
        }

        // ---- lists and counts

        [Test]
        public void llGetAgentListLeavesOutTheAvatarsOfAnotherZone()
        {
            PrivacyWorld.Avatar onTheParcel = Resident(Inside, "Una", "Parcel");
            PrivacyWorld.Avatar open = Resident(Outside2, "Olga", "Open");
            Place(Outside, Outside2);   // the script on open land; m_av is on open land too, onTheParcel is on the closed parcel

            string fromOutside = Read("llList2CSV(llGetAgentList(AGENT_LIST_REGION, []))");

            Assert.That(fromOutside, Does.Contain(m_av.Id.ToString()).And.Contain(open.Id.ToString()));
            Assert.That(fromOutside, Does.Not.Contain(onTheParcel.Id.ToString()), "an avatar on the closed parcel is left out of the list of a script outside it");

            MoveObject(m_host, Inside);   // the script on the closed parcel, below the line
            string fromInside = Read("llList2CSV(llGetAgentList(AGENT_LIST_REGION, []))");

            Assert.That(fromInside, Does.Contain(onTheParcel.Id.ToString()));
            Assert.That(fromInside, Does.Not.Contain(m_av.Id.ToString()).And.Not.Contain(open.Id.ToString()), "and a script on the parcel lists that parcel's avatars and no one else");
        }

        [TestCase(ScriptBaseClass.AGENT_LIST_PARCEL, "AGENT_LIST_PARCEL")]
        [TestCase(ScriptBaseClass.AGENT_LIST_PARCEL_OWNER, "AGENT_LIST_PARCEL_OWNER")]
        [TestCase(ScriptBaseClass.AGENT_LIST_REGION, "AGENT_LIST_REGION")]
        public void iwGetAgentListAndllGetAgentListLeaveOutAHiddenAvatarInEveryScope(int scope, string name)
        {
            PrivacyWorld.Avatar onTheParcel = Resident(Inside, "Una", "Parcel");
            Place(Outside, Outside2);
            string list = "llList2CSV(llGetAgentList(" + name + ", []))";
            string wide = "llList2CSV(iwGetAgentList(" + name + ", ZERO_VECTOR, ZERO_VECTOR, [OBJECT_OWNER]))";

            Assert.That(Read(list) + Read(wide), Does.Not.Contain(onTheParcel.Id.ToString()), "scope " + scope);
            Assert.That(Read(list) + Read(wide), Does.Contain(m_av.Id.ToString()), "the setup: an avatar of the script's own zone is listed");
        }

        [Test]
        public void llGetRegionAgentCountCountsOnlyTheAvatarsTheScriptMaySee()
        {
            Resident(Inside, "Una", "Parcel");
            Resident(new Vector3(40f, 100f, 30f), "Uli", "Parcel");
            Resident(Outside, "Olga", "Open");
            Place(Outside, Outside2);   // m_av and Olga are open, two on the parcel

            Assert.That(Read("(string)llGetRegionAgentCount()"), Is.EqualTo("2"), "a script on open land counts the two open avatars, not the two on the closed parcel");

            MoveObject(m_host, Inside);
            Assert.That(Read("(string)llGetRegionAgentCount()"), Is.EqualTo("2"), "a script on the parcel counts the two on the parcel");

            MoveObject(m_host, Outside);
            Land.SetSeeAvs(30f, 128f, true);   // the land holder opens the parcel: everyone is open
            Assert.That(Read("(string)llGetRegionAgentCount()"), Is.EqualTo("4"));
        }

        // ---- the name reads that fall back to the grid

        [Test]
        public void iwAvatarName2KeyFindsAnAvatarOnlyInItsOwnZone()
        {
            Place(Outside, Outside2);
            Engine.SysReturns.Clear();
            ApiFor(m_host).iwAvatarName2Key("Ina", "Inside");
            Assert.That(Answer().Value.ToString(), Is.EqualTo(m_av.Id.ToString()), "the setup: on open land the name finds the avatar");

            Place(Outside, Inside);
            ApiFor(m_host).iwAvatarName2Key("Ina", "Inside");

            Assert.That(Answer().Value.ToString(), Is.EqualTo(UUID.Zero.ToString()), "a hidden avatar's name finds no one in the region");
        }

        // ---- llCastRay, llPushObject: an avatar's body

        [Test]
        public void llPushObjectOnAHiddenAvatarDoesNothing()
        {
            m_av.Presence.AddToPhysicalScene(false);
            StepPhysics(2);
            Assert.That(m_av.Presence.PhysicsActor, Is.Not.Null, "the setup: the avatar has a body");
            // The impulse a push gives is kept in the character until its next move; the test region does not run the moves, so what the push left there is what it read
            System.Reflection.FieldInfo impulse = typeof(Halcyon.Physics.JoltCharacter).GetField("_vForces", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            string push = Fill("default { state_entry() { llPushObject(\"{K}\", <200.0, 0.0, 0.0>, ZERO_VECTOR, FALSE); } }", absent: false);

            Place(Outside, Inside);
            Run(m_host, push);
            StepPhysics(1);
            float hidden = ((Vector3)impulse.GetValue(m_av.Presence.PhysicsActor)).X;

            Place(Outside, Outside2);
            Run(m_host, push);
            StepPhysics(1);
            float seen = ((Vector3)impulse.GetValue(m_av.Presence.PhysicsActor)).X;

            Assert.That(seen, Is.GreaterThan(0.01f), "the setup: a push of an avatar the script sees reaches its body");
            Assert.That(hidden, Is.EqualTo(0f), "a push of an avatar that is absent is not made");
        }

        [Test]
        public void llCastRayPastAHiddenAvatarReportsWhatLiesBehindIt()
        {
            m_av.Presence.AddToPhysicalScene(false);
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(4f, 0.5f, 4f);
            SceneObjectPart wall = new SceneObjectPart(Owner, shape, new Vector3(150f, 100f, 30f), Quaternion.Identity, Vector3.Zero, false) { Name = "Wall", OwnerID = Owner };
            wall.Shape.PCode = (byte)PCode.Prim;
            World.AddNewSceneObject(new SceneObjectGroup(wall), false);
            DrainPhysics();
            Assert.That(wall.PhysActor, Is.Not.Null, "the setup: the wall has a body");
            const string cast = "llList2CSV(llCastRay(<150.0, 40.0, 30.0>, <150.0, 140.0, 30.0>, [RC_MAX_HITS, 1]))";

            Place(Outside, Outside2);
            string seen = Read(cast);
            MoveObject(m_host, Inside);   // the script on the closed parcel, the avatar on open land in the line of the ray
            string hidden = Read(cast);

            Assert.That(seen, Does.StartWith(m_av.Id.ToString()), "the setup: a script that sees the avatar has the ray stop at it");
            Assert.That(hidden, Does.StartWith(wall.UUID.ToString()), "a script that does not see the avatar has the ray pass through it to the wall behind");
        }

        // ---- not sensing: unaffected

        [Test]
        public void ALookUpOfAnAccountAnswersTheSameForAHiddenAvatar()
        {
            Place(Outside, Outside2);
            string[] account =
            {
                "iwGetAgentData(\"{K}\", DATA_NAME)", "iwGetAgentData(\"{K}\", DATA_ACCOUNT_TYPE)", "(string)iwIsPlusUser(\"{K}\")", "iwGetAgentData(\"{K}\", DATA_BORN)",
                "iwGetAgentData(\"{K}\", DATA_PAYINFO)", "(string)llGetOwnerKey(\"{K}\")",
            };
            string[] seen = account.Select(e => Read(e)).ToArray();

            Place(Outside, Inside);
            string[] hidden = account.Select(e => Read(e)).ToArray();

            Assert.That(hidden, Is.EqualTo(seen), "an account's data, its name and an avatar's own key are not sensing: they answer the same wherever the avatar is");
        }

        [Test]
        public void ARequestForPermissionsOfAHiddenAvatarAsksNoOneAndSaysNothingBackThatAnAbsentKeyDoesNot()
        {
            Place(Outside, Inside);
            UUID item = UUID.Random();
            m_host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), OwnerID = m_host.OwnerID,
                BasePermissions = All, CurrentPermissions = All, NextPermissions = All,
            }, false, false);

            Run(m_host, Fill("default { state_entry() { llRequestPermissions(\"{K}\", PERMISSION_TRIGGER_ANIMATION); } }", absent: false), item);

            Assert.That(m_av.Viewer.ScriptQuestions, Is.Empty, "a permission request does not reach an avatar the script may not see: the key is answered as one that is not in the region (the refusal at once, ScriptPrivacyLeakTests)");
            Assert.That(Say.Debug, Is.Empty, "and nothing is said on the debug channel that is not said for a key that is not in the region");
        }

        [Test]
        public void APermissionTheAvatarGrantedKeepsWorkingWhileTheAvatarIsHidden()
        {
            Place(Outside, Inside);
            UUID item = UUID.Random();
            m_host.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = item, Name = "script", Type = (int)AssetType.LSLText, InvType = (int)InventoryType.LSL, AssetID = UUID.Random(), OwnerID = m_host.OwnerID,
                PermsGranter = m_av.Id, PermsMask = ScriptBaseClass.PERMISSION_TRIGGER_ANIMATION, BasePermissions = All, CurrentPermissions = All, NextPermissions = All,
            }, false, false);
            Quaternion before = m_av.Presence.Rotation;

            Run(m_host, "default { state_entry() { llSetAgentRot(<0.0, 0.0, 0.7071068, 0.7071068>, 0); } }", item);

            Assert.That(m_av.Presence.Rotation, Is.Not.EqualTo(before), "a grant is the avatar's consent to the object: llSetAgentRot turned the avatar though it is hidden from the object");
            Assert.That(Say.Debug, Is.Empty);
        }

        // ---- the three relationships that keep an avatar visible to an object's scripts

        [Test]
        public void ASitterIsVisibleToTheScriptsOfTheLinksetItSitsOnWhateverTheZones()
        {
            SceneObjectPart vehicle = Object(Outside, Owner, "Vehicle");
            Land.MoveTo(m_av, Inside);          // the rider's seat has crossed into the closed parcel; the vehicle's root is on open land
            SitOn(m_av.Presence, vehicle);
            m_host = vehicle;
            Assert.That(Read("(string)llGetAgentInfo(\"{K}\")"), Is.Not.EqualTo(Read("(string)llGetAgentInfo(\"{K}\")", absent: true)), "llGetAgentInfo");
            Assert.That(Read("llKey2Name(\"{K}\")"), Is.EqualTo("Ina Inside"), "a name");
            Assert.That(Read("llList2CSV(llGetObjectDetails(\"{K}\", [OBJECT_NAME]))"), Is.EqualTo("Ina Inside"), "llGetObjectDetails");
            Assert.That(Read("(string)llGetAgentSize(\"{K}\")"), Is.Not.EqualTo(Read("(string)llGetAgentSize(\"{K}\")", absent: true)), "llGetAgentSize");

            SceneObjectPart other = Object(Outside2, Owner, "Not the vehicle");
            m_host = other;
            Assert.That(Read("llKey2Name(\"{K}\")"), Is.Empty, "another object outside the parcel does not have the rider");
        }

        [Test]
        public void AnOwnerIsNeverHiddenFromTheirOwnObjectsNorTheOwnersBots()
        {
            PrivacyWorld.Avatar owner = Resident(Inside, "Olga", "Owner");
            SceneObjectPart pet = Object(Outside, owner.Id, "Pet");
            m_host = pet;

            Assert.That(Read("llKey2Name(\"" + owner.Id + "\")"), Is.EqualTo("Olga Owner"), "an owner on a closed parcel is seen by their object outside it");
            Assert.That(Read("llKey2Name(\"{K}\")"), Is.EqualTo("Ina Inside"), "another avatar on open land is seen by the pet");

            Land.MoveTo(m_av, Inside);
            Assert.That(Read("llKey2Name(\"{K}\")"), Is.Empty, "the owner's relationship is the owner's alone: another avatar on the parcel stays hidden from the owner's object");
        }

        [Test]
        public void AnAttachmentTakesItsWearersZoneAndTheViewChangesWithTheWearerAtTheLine()
        {
            PrivacyWorld.Avatar friend = Resident(Outside2, "Fred", "Friend");
            SceneObjectGroup worn = Land.Wear(friend, "Radar");
            worn.RootPart.OwnerID = friend.Id;
            string key = m_av.Id.ToString();

            Land.MoveTo(m_av, Inside);
            Land.MoveTo(friend, Outside2);
            Assert.That(Ask(worn.RootPart, "llKey2Name(\"" + key + "\")"), Is.Empty, "a radar worn on open land does not see an avatar on the closed parcel");

            Land.MoveTo(friend, new Vector3(40f, 100f, 30f));
            Assert.That(Ask(worn.RootPart, "llKey2Name(\"" + key + "\")"), Is.EqualTo("Ina Inside"), "it sees what its wearer sees as the wearer steps onto the parcel");

            Land.MoveTo(friend, new Vector3(40f, 100f, PrivacyWorld.Line + 5f));
            Assert.That(Ask(worn.RootPart, "llKey2Name(\"" + key + "\")"), Is.Empty, "and above the line the wearer is open: the closed parcel's avatar below it is not seen");
        }

        [Test]
        public void AHudTakesItsWearersZone()
        {
            PrivacyWorld.Avatar friend = Resident(Outside2, "Fred", "Friend");
            SceneObjectGroup hud = Land.Wear(friend, "HUD", 31);
            hud.RootPart.OwnerID = friend.Id;
            Land.MoveTo(m_av, Inside);

            Assert.That(Ask(hud.RootPart, "llKey2Name(\"" + m_av.Id + "\")"), Is.Empty, "a HUD of an avatar on open land does not see the avatar on the closed parcel");

            Land.MoveTo(friend, new Vector3(50f, 60f, 30f));
            Assert.That(Ask(hud.RootPart, "llKey2Name(\"" + m_av.Id + "\")"), Is.EqualTo("Ina Inside"));
        }

        // ---- an object's zone is read at the call, from its root's position

        [Test]
        public void AnObjectsZoneIsItsRootsPositionAtTheCallWhateverMovedIt()
        {
            Land.MoveTo(m_av, Inside);
            string read = "llKey2Name(\"" + m_av.Id + "\")";
            SceneObjectPart root = Object(Outside, Owner, "Mover");
            SceneObjectPart child = Object(Outside, Owner, "Child");
            root.ParentGroup.LinkOtherGroupPrimsToThisGroup(child.ParentGroup);

            Assert.That(Ask(child, read), Is.Empty, "a child prim runs in the zone of its root");
            MoveObject(root, Inside);
            Assert.That(Ask(child, read), Is.EqualTo("Ina Inside"), "a move of the root by llSetPos or by physics changes the zone of the next call");
            MoveObject(root, Outside2);
            Assert.That(Ask(child, read), Is.Empty);

            MoveObject(root, new Vector3(30f, 128f, PrivacyWorld.Line + 5f));
            Assert.That(Ask(child, read), Is.Empty, "above the line it is open, and the avatar is on the parcel below it");
        }

        [Test]
        public void AScriptThatMovesItselfWithllSetPosReadsTheNewZoneInTheSameRun()
        {
            Land.MoveTo(m_av, Inside);
            SceneObjectPart mover = Object(new Vector3(68f, 128f, 30f), Owner, "Mover");   // llSetPos moves at most 10 m
            mover.OwnerID = Owner;

            Interpreter run = Run(mover, "string a; string b; default { state_entry() { a = llKey2Name(\"" + m_av.Id + "\"); llSetPos(<60.0, 128.0, 30.0>); b = llKey2Name(\"" + m_av.Id + "\"); } }");

            Assert.That(Text(run, 0), Is.Empty);
            Assert.That(Text(run, 1), Is.EqualTo("Ina Inside"));
        }

        [Test]
        public void AnAvatarMovedBetweenTwoCallsIsReadInItsNewZoneAtOnce()
        {
            string read = "llKey2Name(\"" + m_av.Id + "\")";
            Place(Outside, Outside2);
            Assert.That(Ask(m_host, read), Is.EqualTo("Ina Inside"));

            m_av.Presence.AbsolutePosition = Inside;   // moved, as the avatar's own movement does, with no call into the scene to refresh the zone

            Assert.That(Ask(m_host, read), Is.Empty, "the read looks at the avatar's position, not at what was last looked at");
        }

        // ---- the land holder's options

        [Test]
        public void OpeningTheParcelMakesEveryAvatarVisibleAgainAndClosingItHidesThemAgain()
        {
            Place(Outside, Inside);
            string read = "llKey2Name(\"" + m_av.Id + "\")";
            Assert.That(Ask(m_host, read), Is.Empty);

            Land.SetSeeAvs(30f, 128f, true);
            Assert.That(Ask(m_host, read), Is.EqualTo("Ina Inside"));

            Land.SetSeeAvs(30f, 128f, false);
            Assert.That(Ask(m_host, read), Is.Empty);
        }

        // ---- bots: an avatar that is looked up by the bot functions

        /// <summary>A bot manager that knows the bots it is given: who they are, who owns them, and what they are called.</summary>
        private IBotManager BotManager(params (PrivacyWorld.Avatar Bot, UUID Owner)[] bots)
        {
            IBotManager manager = Substitute.For<IBotManager>();
            manager.GetAllBots().Returns(bots.Select(b => b.Bot.Id).ToList());
            manager.IsBot(Arg.Any<UUID>()).Returns(call => bots.Any(b => b.Bot.Id == call.ArgAt<UUID>(0)));
            manager.GetBotOwner(Arg.Any<UUID>()).Returns(call => bots.Where(b => b.Bot.Id == call.ArgAt<UUID>(0)).Select(b => b.Owner).FirstOrDefault());
            manager.GetBotName(Arg.Any<UUID>()).Returns(call => bots.Any(b => b.Bot.Id == call.ArgAt<UUID>(0)) ? "Bot" : string.Empty);
            manager.StartFollowingAvatar(Arg.Any<UUID>(), Arg.Any<UUID>(), Arg.Any<Dictionary<int, object>>(), Arg.Any<UUID>()).Returns(BotMovementResult.Success);
            manager.CheckPermission(Arg.Any<UUID>(), Arg.Any<UUID>()).Returns(true);
            World.RegisterModuleInterface<IBotManager>(manager);
            return manager;
        }

        private PrivacyWorld.Avatar ABotAt(Vector3 position, string first = "Bo")
        {
            PrivacyWorld.Avatar bot = Resident(position, first, "Bot");
            bot.Presence.IsBot = true;
            return bot;
        }

        [Test]
        public void ABotOfAnotherOwnerOnAClosedParcelIsLeftOutOfEveryBotRead()
        {
            PrivacyWorld.Avatar hidden = ABotAt(Inside);
            PrivacyWorld.Avatar seen = ABotAt(Outside2, "Bea");
            UUID other = UUID.Random();
            BotManager((hidden, other), (seen, other));
            m_host = Object(Outside, Owner, "Bot reader");

            Assert.That(Ask(m_host, "llList2CSV(botGetAllBotsInRegion())"), Is.EqualTo(seen.Id.ToString()), "botGetAllBotsInRegion");
            Assert.That(Ask(m_host, "(string)botIsBot(\"" + hidden.Id + "\")"), Is.EqualTo("0"), "botIsBot, as for a key that is not a bot");
            Assert.That(Ask(m_host, "(string)botIsBot(\"" + seen.Id + "\")"), Is.EqualTo("1"), "and the one on open land is");
            Assert.That(Ask(m_host, "botGetOwner(\"" + hidden.Id + "\")"), Is.EqualTo(UUID.Zero.ToString()), "botGetOwner, as for a key that is not a bot");
            Assert.That(Ask(m_host, "botGetOwner(\"" + seen.Id + "\")"), Is.EqualTo(other.ToString()));
            Assert.That(Ask(m_host, "botGetName(\"" + hidden.Id + "\")"), Is.Empty, "botGetName");
            Assert.That(Ask(m_host, "botGetName(\"" + seen.Id + "\")"), Is.EqualTo("Bot"));
        }

        [Test]
        public void TheOwnersOwnBotIsNeverHiddenFromTheOwnersScripts()
        {
            PrivacyWorld.Avatar mine = ABotAt(Inside);
            BotManager((mine, Owner));
            m_host = Object(Outside, Owner, "Bot keeper");

            Assert.That(Ask(m_host, "llList2CSV(botGetAllBotsInRegion())"), Is.EqualTo(mine.Id.ToString()));
            Assert.That(Ask(m_host, "(string)botIsBot(\"" + mine.Id + "\")"), Is.EqualTo("1"));
            Assert.That(Ask(m_host, "botGetOwner(\"" + mine.Id + "\")"), Is.EqualTo(Owner.ToString()));
        }

        [Test]
        public void ABotToldToFollowAHiddenAvatarBehavesAsWhenTheTargetIsNotInTheRegion()
        {
            PrivacyWorld.Avatar mine = ABotAt(Outside2);
            BotManager((mine, Owner));
            Land.MoveTo(m_av, Inside);
            m_host = Object(Outside, Owner, "Bot keeper");
            string follow = "(string)botFollowAvatar(\"" + mine.Id + "\", \"" + m_av.Id + "\", [])";

            Assert.That(Ask(m_host, follow), Is.EqualTo(ScriptBaseClass.BOT_USER_NOT_FOUND.ToString()), "a hidden target is not there for the script");

            Land.MoveTo(m_av, Outside2);
            Assert.That(Ask(m_host, follow), Is.EqualTo(ScriptBaseClass.BOT_SUCCESS.ToString()));
        }
    }
}
