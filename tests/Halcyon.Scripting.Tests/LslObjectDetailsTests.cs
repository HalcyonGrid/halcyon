using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The <c>OBJECT_*</c> constants of <c>llGetObjectDetails</c> that handoff brief 105 batch S1-2 adds (the account level, the animated count and slots, the creation and rez time, the group tag,
    /// the link number, mass, material, omega, the permissions (and the combined ones), the prim count, scale, sit count, temp-attached flag, text, text alpha, text colour, the total inventory
    /// count and the volume detect flag) and <c>OBJECT_UNKNOWN_DETAIL</c>, through the real compiler and VM on the three-prim kit (the script runs in the root, link 1) and on avatars.
    /// </summary>
    [TestFixture]
    public class LslObjectDetailsTests : LslLinksetFixture
    {
        private SceneObjectPart[] kit;
        private SceneObjectPart root => kit[0];
        private int nextLocalId = 71000;

        [SetUp]
        public void SetUpKit()
        {
            SceneObjectPart[] made = Kit(false);
            kit = new[] { made[0], made[0].ParentGroup.GetLinkNumPart(2), made[0].ParentGroup.GetLinkNumPart(3) };
        }

        private object[] Details(UUID id, string constants)
        {
            object[] g = Run(root, "list r; default { state_entry() { r = llGetObjectDetails(\"" + id + "\", [" + constants + "]); } }").ScriptState.Globals;
            return ((LSLList)g[0]).Data;
        }

        private object[] Details(SceneObjectPart part, string constants)
        {
            return Details(part.UUID, constants);
        }

        private ScenePresence Avatar(string firstName = "Ava", string lastName = "Tar")
        {
            UUID id = UUID.Random();
            MockClientAPI client = new MockClientAPI { AgentId = id, Scene = World };
            ScenePresence presence = new ScenePresence(World, 256f, client) { UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = false };
            presence.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            World.SceneContents.AddScenePresence(presence);
            return presence;
        }

        private static string Stamp(DateTime utc)
        {
            return utc.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", System.Globalization.CultureInfo.InvariantCulture);
        }

        [Test]
        public void TheConstantsHaveSecondLifesValues()
        {
            string[] names = { "OBJECT_ACCOUNT_LEVEL", "OBJECT_ANIMATED_COUNT", "OBJECT_ANIMATED_SLOTS_AVAILABLE", "OBJECT_CREATION_TIME", "OBJECT_GROUP_TAG", "OBJECT_LINK_NUMBER", "OBJECT_MASS", "OBJECT_MATERIAL",
                "OBJECT_OMEGA", "OBJECT_PERMS", "OBJECT_PERMS_COMBINED", "OBJECT_PRIM_COUNT", "OBJECT_REZ_TIME", "OBJECT_SCALE", "OBJECT_SIT_COUNT", "OBJECT_TEMP_ATTACHED", "OBJECT_TEXT", "OBJECT_TEXT_ALPHA",
                "OBJECT_TEXT_COLOR", "OBJECT_TOTAL_INVENTORY_COUNT", "OBJECT_UNKNOWN_DETAIL", "OBJECT_VOLUME_DETECT" };
            int[] values = { 41, 39, 40, 36, 33, 46, 43, 42, 29, 53, 54, 30, 45, 47, 38, 34, 44, 49, 48, 31, -1, 56 };
            string globals = string.Join(" ", names.Select((n, i) => "integer g" + i + ";"));
            string body = string.Join(" ", names.Select((n, i) => "g" + i + " = " + n + ";"));

            Assert.That(Run(globals + " default { state_entry() { " + body + " } }").ScriptState.Globals, Is.EqualTo(values.Cast<object>().ToArray()));
        }

        // ---- objects

        [Test]
        public void TheLinkNumberAndThePrimCountAreTheLinksetsOwn()
        {
            Assert.That(Details(root, "OBJECT_LINK_NUMBER, OBJECT_PRIM_COUNT"), Is.EqualTo(new object[] { 1, 3 }));
            Assert.That(Details(kit[1], "OBJECT_LINK_NUMBER, OBJECT_PRIM_COUNT"), Is.EqualTo(new object[] { 2, 3 }));
            Assert.That(Details(kit[2], "OBJECT_LINK_NUMBER"), Is.EqualTo(new object[] { 3 }));
        }

        [Test]
        public void ALonePrimIsLinkZeroLikeLlGetLinkNumber()
        {
            SceneObjectPart lone = SceneUtil.RandomSOP("Lone", 1);
            lone.OwnerID = Owner;
            World.AddNewSceneObject(new SceneObjectGroup(lone), false);

            Assert.That(Details(lone, "OBJECT_LINK_NUMBER, OBJECT_PRIM_COUNT"), Is.EqualTo(new object[] { 0, 1 }));
        }

        [Test]
        public void TheScaleMaterialAndVolumeDetectAreThePrims()
        {
            kit[1].Material = (byte)3;
            root.VolumeDetectActive = true;   // llVolumeDetect is the linkset's: the root's
            kit[1].Shape.Scale = new Vector3(1f, 2f, 3f);

            object[] d = Details(kit[1], "OBJECT_SCALE, OBJECT_MATERIAL, OBJECT_VOLUME_DETECT");
            Assert.That(d[0].ToString(), Does.Contain("1").And.Contain("2").And.Contain("3"));
            Assert.That(d.Skip(1), Is.EqualTo(new object[] { 3, 1 }));
            Assert.That(Details(kit[2], "OBJECT_VOLUME_DETECT"), Is.EqualTo(new object[] { 1 }), "asked of any prim of the object");
        }

        [Test]
        public void TheFloatingTextIsReadBackWithItsColourAndAlpha()
        {
            kit[2].SetText("hello", new Vector3(1f, 0.5f, 0f), 0.25);

            object[] d = Details(kit[2], "OBJECT_TEXT, OBJECT_TEXT_COLOR, OBJECT_TEXT_ALPHA");
            Assert.That(d[0], Is.EqualTo("hello"));
            Assert.That(d[2], Is.EqualTo(0.25f).Within(0.01f));

            Vector3 colour = (Vector3)d[1];
            Assert.That(new[] { colour.X, colour.Y, colour.Z }, Is.EqualTo(new[] { 1f, 0.5f, 0f }).Within(0.01f), "0 to 1 as llSetText takes it");
            Assert.That(Details(kit[1], "OBJECT_TEXT"), Is.EqualTo(new object[] { "" }));
        }

        [Test]
        public void TheMassIsTheOneLlGetObjectMassMksReports()
        {
            object[] g = Run(root, "float a; float b; default { state_entry() { a = llList2Float(llGetObjectDetails(llGetKey(), [OBJECT_MASS]), 0); b = iwGetObjectMassMKS(llGetKey()); } }").ScriptState.Globals;

            Assert.That((float)g[0], Is.GreaterThan(0f));
            Assert.That((float)g[0], Is.EqualTo((float)g[1]), "kilograms");
        }

        [Test]
        public void TheOmegaIsTheTargetOmegaOfThePrim()
        {
            kit[1].AngularVelocity = new Vector3(0f, 0f, 2f);

            object[] d = Details(kit[1], "OBJECT_OMEGA");
            Assert.That(d[0].ToString(), Does.Contain("2"));
            Assert.That(Details(kit[2], "OBJECT_OMEGA")[0].ToString(), Does.Not.Contain("2"));
        }

        [Test]
        public void ThePermissionsAreFiveMasksInTheOrderBaseOwnerGroupEveryoneNext()
        {
            root.BaseMask = 0x7FFFFFFF; root.OwnerMask = 0x7FFFFF00; root.GroupMask = 0x00000800; root.EveryoneMask = 0x00008000; root.NextOwnerMask = 0x00082000;

            Assert.That(Details(root, "OBJECT_PERMS"), Is.EqualTo(new object[] { 0x7FFFFFFF, 0x7FFFFF00, 0x800, 0x8000, 0x82000 }));
        }

        [Test]
        public void TheCombinedPermissionsAreTheObjectsAndEveryItemsInsideItAnded()
        {
            foreach (SceneObjectPart p in kit) { p.BaseMask = 0x7FFFFFFF; p.OwnerMask = 0x7FFFFFFF; p.GroupMask = 0x7FFFFFFF; p.EveryoneMask = 0x7FFFFFFF; p.NextOwnerMask = 0x7FFFFFFF; }
            kit[1].Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = "restricted", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random(),
                BasePermissions = 0x00080000, CurrentPermissions = 0x00004000, GroupPermissions = 0x00000100, EveryonePermissions = 0x00000010, NextPermissions = 0x00002000,
            }, false, false);

            Assert.That(Details(root, "OBJECT_PERMS_COMBINED"), Is.EqualTo(new object[] { 0x00080000, 0x00004000, 0x00000100, 0x00000010, 0x00002000 }), "a child's inventory counts: it is the object's");
            Assert.That(Details(root, "OBJECT_PERMS"), Is.EqualTo(new object[] { 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF, 0x7FFFFFFF }), "OBJECT_PERMS alone is the prim's");
        }

        [Test]
        public void TheTotalInventoryCountIsEveryItemOfEveryPrimOfTheObject()
        {
            kit[2].Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "n", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random() }, false, false);
            kit[2].Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "m", Type = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random() }, false, false);

            Assert.That(Details(root, "OBJECT_TOTAL_INVENTORY_COUNT"), Is.EqualTo(new object[] { 2 }));
            Assert.That(Details(kit[1], "OBJECT_TOTAL_INVENTORY_COUNT"), Is.EqualTo(new object[] { 2 }), "of the object, whichever prim is asked about");
        }

        [Test]
        public void TheCreationAndRezTimesAreTimestampsInUtc()
        {
            DateTime created = new DateTime(2024, 3, 5, 6, 7, 8, DateTimeKind.Utc);
            root.CreationDate = (int)(created - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            DateTime rezzed = new DateTime(2025, 12, 31, 23, 59, 58, DateTimeKind.Utc);
            root.Rezzed = rezzed.ToLocalTime();

            object[] d = Details(root, "OBJECT_CREATION_TIME, OBJECT_REZ_TIME");
            Assert.That(d, Is.EqualTo(new object[] { Stamp(created), Stamp(rezzed) }));
            Assert.That(((string)d[0]).Length, Is.EqualTo(27), "the wiki's 27 bytes");
        }

        [Test]
        public void ATemporaryAttachmentSaysSo()
        {
            Assert.That(Details(root, "OBJECT_TEMP_ATTACHED"), Is.EqualTo(new object[] { 0 }));
            root.ParentGroup.IsTempAttachment = true;
            Assert.That(Details(root, "OBJECT_TEMP_ATTACHED"), Is.EqualTo(new object[] { 1 }));
        }

        [Test]
        public void NobodySitsOnAnObjectNobodySitsOn()
        {
            Assert.That(Details(root, "OBJECT_SIT_COUNT"), Is.EqualTo(new object[] { 0 }));
        }

        [Test]
        public void AnObjectHasNoAccountLevelNoGroupTagAndNoSlots()
        {
            Assert.That(Details(root, "OBJECT_ACCOUNT_LEVEL, OBJECT_GROUP_TAG, OBJECT_ANIMATED_SLOTS_AVAILABLE"), Is.EqualTo(new object[] { -1, "", 0 }));
        }

        [Test]
        public void AnObjectWhoseRootIsNotAnimatedMeshHasAnAnimatedCountOfZero()
        {
            Assert.That(Details(root, "OBJECT_ANIMATED_COUNT"), Is.EqualTo(new object[] { 0 }));
            root.Shape.ExtendedMeshFlags = PrimitiveBaseShape.AnimatedMeshEnabledFlag;
            Assert.That(Details(kit[1], "OBJECT_ANIMATED_COUNT"), Is.EqualTo(new object[] { 1 }), "the flag of the root, asked of any prim");
        }

        // ---- unknown numbers

        [Test]
        public void AnIntegerThatNamesNoDetailIsAnUnknownDetailAndAStringIsIgnored()
        {
            Assert.That(Details(root, "OBJECT_NAME, 12345, \"x\", OBJECT_DESC"), Is.EqualTo(new object[] { "Root", -1, "" }));
        }

        // ---- avatars

        [Test]
        public void AnAvatarHasItsGroupTagAnAccountLevelAndFleshForAMaterial()
        {
            ScenePresence av = Avatar();
            av.Grouptitle = "Captain";

            object[] d = Details(av.UUID, "OBJECT_GROUP_TAG, OBJECT_ACCOUNT_LEVEL, OBJECT_MATERIAL, OBJECT_TEXT, OBJECT_TEXT_ALPHA, OBJECT_LINK_NUMBER, OBJECT_PRIM_COUNT, OBJECT_SIT_COUNT, OBJECT_TEMP_ATTACHED");
            Assert.That(d, Is.EqualTo(new object[] { "Captain", 0, 4, "", 1.0f, 0, 0, 0, 0 }));
        }

        [Test]
        public void AnAvatarHasNoCreationTimeAndEmptyPermissions()
        {
            ScenePresence av = Avatar();

            Assert.That(Details(av.UUID, "OBJECT_CREATION_TIME, OBJECT_PERMS"), Is.EqualTo(new object[] { "", 0, 0, 0, 0, 0 }));
        }

        [Test]
        public void AnAvatarsAnimatedSlotsAreWhatItsWearingLeavesOfTheLimit()
        {
            ScenePresence av = Avatar();
            int limit = World.ObjectAnimations.Settings.MaxAgentAttachments;

            Assert.That(Details(av.UUID, "OBJECT_ANIMATED_SLOTS_AVAILABLE, OBJECT_ANIMATED_COUNT"), Is.EqualTo(new object[] { limit, 0 }));
        }

        [Test]
        public void AnAvatarsMassIsItsOwnMassInKilograms()
        {
            ScenePresence av = Avatar();

            Assert.That((float)Details(av.UUID, "OBJECT_MASS")[0], Is.EqualTo(av.AvatarMass));
        }

        [Test]
        public void AnAvatarsScaleIsItsSize()
        {
            ScenePresence av = Avatar();
            object[] g = Run(root, "string a; string b; default { state_entry() { a = (string)llList2Vector(llGetObjectDetails(\"" + av.UUID + "\", [OBJECT_SCALE]), 0); b = (string)llGetAgentSize(\"" + av.UUID + "\"); } }").ScriptState.Globals;

            Assert.That(g[0], Is.EqualTo(g[1]));
        }

        [Test]
        public void AKeyThatIsNeitherGivesTheEmptyList()
        {
            Assert.That(Details(UUID.Random(), "OBJECT_MASS"), Is.Empty);
        }
    }
}
