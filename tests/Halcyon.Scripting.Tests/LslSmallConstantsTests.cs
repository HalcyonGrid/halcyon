using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The small constants of handoff brief 105 batch S1-2 whose feature Halcyon already has: <c>PAYMENT_INFO_*</c> and <c>DATA_RESERVED_0</c> (llRequestAgentData), <c>INVENTORY_SETTING</c>,
    /// <c>PRIM_CLICK_ACTION</c> (the rule of llSetPrimitiveParams and its link forms, and what llGetPrimitiveParams reads) with <c>CLICK_ACTION_DISABLED</c> and <c>CLICK_ACTION_IGNORE</c>
    /// (the viewer resolves those two: the region stores the number and sends it, as for the others).
    /// </summary>
    [TestFixture]
    public class LslSmallConstantsTests : LslLinksetFixture
    {
        private SceneObjectPart[] kit;

        [SetUp]
        public void SetUpKit()
        {
            SceneObjectPart[] made = Kit(false);
            kit = new[] { made[0], made[0].ParentGroup.GetLinkNumPart(2), made[0].ParentGroup.GetLinkNumPart(3) };
        }

        [Test]
        public void TheConstantsHaveSecondLifesValues()
        {
            object[] g = Run(kit[0], "integer a; integer b; integer c; integer d; integer e; integer f; integer g; default { state_entry() { a = PAYMENT_INFO_ON_FILE; b = PAYMENT_INFO_USED; " +
                "c = DATA_RESERVED_0; d = INVENTORY_SETTING; e = PRIM_CLICK_ACTION; f = CLICK_ACTION_DISABLED; g = CLICK_ACTION_IGNORE; } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { 1, 2, 9, 56, 43, 8, 9 }));
        }

        [Test]
        public void ASettingsItemIsCountedAndTypedAsInventorySetting()
        {
            kit[0].Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "sky", Type = 56, InvType = 56, AssetID = UUID.Random() }, false, false);

            object[] g = Run(kit[0], "integer n; integer t; integer m; default { state_entry() { n = llGetInventoryNumber(INVENTORY_SETTING); t = llGetInventoryType(\"sky\"); m = llGetInventoryNumber(INVENTORY_MATERIAL); } }").ScriptState.Globals;

            Assert.That(g, Is.EqualTo(new object[] { 1, 56, 0 }));
        }

        [Test]
        public void TheClickActionIsSetAndReadAsARule()
        {
            Run(kit[0], "default { state_entry() { llSetPrimitiveParams([PRIM_CLICK_ACTION, CLICK_ACTION_SIT]); } }");
            Assert.That(kit[0].ClickAction, Is.EqualTo((byte)1));
            Assert.That(kit[1].ClickAction, Is.EqualTo((byte)0), "only the prim of the script");

            object[] g = Run(kit[0], "list r; integer o; default { state_entry() { r = llGetPrimitiveParams([PRIM_CLICK_ACTION]); o = llList2Integer(llGetObjectDetails(llGetKey(), [OBJECT_CLICK_ACTION]), 0); } }").ScriptState.Globals;
            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 1 }));
            Assert.That(g[1], Is.EqualTo(1));
        }

        [Test]
        public void TheLinkFormsReachTheirPrimsAndTheNewValuesAreKept()
        {
            Run(kit[0], "default { state_entry() { llSetLinkPrimitiveParams(2, [PRIM_CLICK_ACTION, CLICK_ACTION_DISABLED]); llSetLinkPrimitiveParams(3, [PRIM_CLICK_ACTION, CLICK_ACTION_IGNORE]); } }");

            Assert.That(kit[1].ClickAction, Is.EqualTo((byte)8));
            Assert.That(kit[2].ClickAction, Is.EqualTo((byte)9));
            object[] g = Run(kit[0], "list r; default { state_entry() { r = llGetLinkPrimitiveParams(LINK_SET, [PRIM_CLICK_ACTION]); } }").ScriptState.Globals;
            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 0, 8, 9 }), "one answer per prim, in link order");
        }

        [Test]
        public void LlSetClickActionAgreesWithTheRule()
        {
            Run(kit[0], "default { state_entry() { llSetClickAction(CLICK_ACTION_IGNORE); } }");

            object[] g = Run(kit[0], "list r; default { state_entry() { r = llGetPrimitiveParams([PRIM_CLICK_ACTION]); } }").ScriptState.Globals;
            Assert.That(((LSLList)g[0]).Data, Is.EqualTo(new object[] { 9 }));
        }

        [Test]
        public void AnIncompleteRuleChangesNothing()
        {
            kit[0].ClickAction = 2;

            Assert.DoesNotThrow(() => Run(kit[0], "default { state_entry() { llSetPrimitiveParams([PRIM_CLICK_ACTION]); } }"));

            Assert.That(kit[0].ClickAction, Is.EqualTo((byte)2));
        }
    }
}
