using System.Linq;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// UUID-looking strings stay strings (handoff brief 69, the owner's decision of 2026-11-23: no automatic heuristic conversion). <c>llGetListEntryType</c> says <c>TYPE_KEY</c> for an entry that is a key by
    /// its type in the script (a key variable, a <c>(key)</c> cast, a key constant, a function that returns a key) or that a function of the host answers as a key, and <c>TYPE_STRING</c> for every string,
    /// whatever its text looks like: through every list operation, and for what the list functions of the host build. The Second Life answers come from the beta-grid checks <c>17-gltf</c> (a UUID-looking
    /// <c>llGetRenderMaterial</c> answer is a string in a list; an override's texture is a key; what is not overridden is the empty string) and <c>08-lsl-json</c> (a UUID-looking JSON string is a string).
    /// </summary>
    [TestFixture]
    public class LslKeyTypingTests : LslGapFixture
    {
        private const string Uuid = "093ad249-5eae-9ed7-9585-c4a82ee98792";
        private const string Other = "11111111-2222-3333-4444-555555555555";

        // The type digits of a list (1 integer, 2 float, 3 string, 4 key, 5 vector, 6 rotation, 7 list), as the harness of the Second Life checks writes them.
        private const string Types = @"
string t(list l)
{
    string s = """";
    integer n = llGetListLength(l);
    integer i;
    for (i = 0; i < n; ++i)
        s += (string)llGetListEntryType(l, i);
    return s;
}
";

        /// <summary>Runs <paramref name="body"/> in a state_entry that can call <c>t(list)</c>; the globals are the answers, in the order declared.</summary>
        private object[] Answers(string globals, string body, SceneObjectPart host = null)
        {
            return Run(host ?? Host(), Types + globals + "\ndefault { state_entry() {\n" + body + "\n} }").ScriptState.Globals;
        }

        private SceneObjectPart RezzedHost()
        {
            SceneObjectPart host = Host();
            host.OwnerMask = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer);
            World.AddNewSceneObject(host.ParentGroup, false);
            return host;
        }

        [Test]
        public void AnEntryIsAKeyWhenItsTypeInTheScriptIsKeyAndAStringWhateverItsTextLooksLike()
        {
            object[] a = Answers("string gA; string gB;", @"
    key k = """ + Uuid + @""";
    string s = """ + Uuid + @""";
    gA = t([k, s, (key)s, (string)k, NULL_KEY, ""x"", 1, 2.5, <1.0, 2.0, 3.0>, ZERO_ROTATION, llGetOwner(), llGetKey(), TEXTURE_BLANK]);
    gB = t([s, """ + Other + @""", (string)NULL_KEY]);");

            Assert.That(a[0], Is.EqualTo("4343431256444"), "k s (key)s (string)k NULL_KEY x 1 2.5 vector rotation llGetOwner() llGetKey() TEXTURE_BLANK");
            Assert.That(a[1], Is.EqualTo("333"), "a string that parses as a UUID is a string");
        }

        [Test]
        public void TheKeyAnEntryHoldsSurvivesEveryListOperationAndAStringNeverBecomesOne()
        {
            object[] a = Answers("string gA; string gB; string gC; string gD; string gE; string gF; string gG; string gH; string gI; string gJ; string gK; string gL; string gM;", @"
    key k = """ + Uuid + @""";
    string s = """ + Uuid + @""";
    list a = [k, s];
    gA = t(a + k);
    gB = t(s + a);
    a += k;
    a += s;
    gC = t(a);
    gD = t((list)k) + t((list)s);
    gE = t(llList2List(a, 1, 2));
    gF = t(llDeleteSubList(a, 0, 0));
    gG = t(llListInsertList([s], [k], 1));
    gH = t(llListReplaceList(a, [s], 0, 0));
    gI = t(llListSort([""" + Other + @""", (key)""" + Uuid + @"""], 1, TRUE)) + ""/"" + t(llListSort([""" + Other + @""", (key)""" + Uuid + @"""], 1, FALSE));
    gJ = t(llListRandomize([k, s], 2));
    gK = t(llList2ListStrided([k, s, k, s, k], 0, -1, 2));
    gL = t(llList2ListSlice([k, 1, s, 2], 0, -1, 2, 0));
    gM = t(llListRandomize([k, k, s, s], 1));");

            Assert.That(a[0], Is.EqualTo("434"));
            Assert.That(a[1], Is.EqualTo("343"));
            Assert.That(a[2], Is.EqualTo("4343"));
            Assert.That(a[3], Is.EqualTo("43"), "(list)k is a key, (list)s a string");
            Assert.That(a[4], Is.EqualTo("34"));
            Assert.That(a[5], Is.EqualTo("343"));
            Assert.That(a[6], Is.EqualTo("34"));
            Assert.That(a[7], Is.EqualTo("3343"));
            Assert.That(a[8], Is.EqualTo("43/34"), "a sort moves each entry with its type: " + Uuid + " is the key and sorts before " + Other + ", the string");
            Assert.That(a[9], Is.EqualTo("43"));
            Assert.That(a[10], Is.EqualTo("444"));
            Assert.That(a[11], Is.EqualTo("43"));
            Assert.That(((string)a[12]).OrderBy(c => c), Is.EqualTo("3344"), "a shuffle moves the entries with their types: two keys, two strings");
        }

        [Test]
        public void ASortedStrideKeepsTheTypeOfEachEntry()
        {
            object[] a = Answers("string gA; list gB;", @"
    gB = llListSortStrided([""b"", (key)""" + Uuid + @""", ""a"", (key)""" + Other + @"""], 2, 0, TRUE);
    gA = t(gB);");

            Assert.That(a[0], Is.EqualTo("3434"), "the stride moves as one: what was a key is still a key");
            Assert.That(((LSLList)a[1]).Data, Is.EqualTo(new object[] { "a", Other, "b", Uuid }));
        }

        [Test]
        public void WhatTheHostBuildsIsAKeyWhereSecondLifeAnswersAKeyAndAStringElsewhere()
        {
            SceneObjectPart host = RezzedHost();
            object[] a = Answers("string gA; string gB; string gC; string gD; string gE; string gF;", @"
    gA = t(llGetObjectDetails(llGetKey(), [OBJECT_NAME, OBJECT_OWNER, OBJECT_GROUP, OBJECT_CREATOR, OBJECT_ROOT, OBJECT_LAST_OWNER_ID, OBJECT_POS, OBJECT_DESC]));
    gB = t([llGetRenderMaterial(0), llGetTexture(0), llGetInventoryKey(""none""), llGetOwner(), llGetCreator(), (string)llGetKey()]);
    gC = t(llGetPrimitiveParams([PRIM_TEXTURE, 0]));
    gD = t(llJson2List(""[\""" + Uuid + @"\""]"")) + t(llJson2List(llList2Json(JSON_ARRAY, [(key)""" + Uuid + @"""])));
    gE = t(llParseString2List(""" + Uuid + @""", [""x""], [])) + t(llCSV2List(""" + Uuid + "," + Other + @""")) + t(llParseStringKeepNulls(""" + Uuid + @""", [""x""], []));
    gF = t([llList2Key([""" + Uuid + @"""], 0), llList2String([(key)""" + Uuid + @"""], 0)]);", host);

            Assert.That(a[0], Is.EqualTo("34444453"), "name, owner, group, creator, root, last owner, position, description");
            Assert.That(a[1], Is.EqualTo("334443"), "llGetRenderMaterial and llGetTexture answer strings (a UUID-looking one included), llGetInventoryKey, llGetOwner and llGetCreator keys, a cast a string");
            Assert.That(a[2], Is.EqualTo("3552"), "PRIM_TEXTURE's texture is a string, the item's name or the key's text (the wiki)");
            Assert.That(a[3], Is.EqualTo("33"), "a UUID-looking JSON string is a string, and stays one through llList2Json");
            Assert.That(a[4], Is.EqualTo("3333"), "the parsers answer strings");
            Assert.That(a[5], Is.EqualTo("43"), "llList2Key answers a key, llList2String a string");
        }

        [Test]
        public void AnOverridesTextureIsAKeyAndEveryValueNotOverriddenIsAString()
        {
            // Second Life, beta grid, 17-gltf cases types-normal and types-base: 4 5 5 2 for the normal rule and 4 5 5 2 5 2 1 2 1 for the base colour; nothing overridden: 3 5 5 2 and 3 5 5 2 3 3 3 3 3.
            SceneObjectPart host = RezzedHost();
            host.Inventory.AddInventoryItem(new TaskInventoryItem { ItemID = UUID.Random(), Name = "tex", Type = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, AssetID = new UUID(Uuid), OwnerID = Owner, CreatorID = Owner }, false, false);
            object[] a = Answers("string gA; string gB;", @"
    llSetRenderMaterial(""" + Other + @""", ALL_SIDES);
    gA = t(llGetPrimitiveParams([PRIM_GLTF_NORMAL, 0, PRIM_GLTF_BASE_COLOR, 0]));
    llSetPrimitiveParams([PRIM_GLTF_NORMAL, 0, ""tex"", <2.0, 3.0, 0.0>, <0.0, 0.0, 0.0>, 0.5, PRIM_GLTF_BASE_COLOR, 0, ""tex"", <1.0, 1.0, 0.0>, <0.0, 0.0, 0.0>, 0.0, <1.0, 0.5, 0.25>, 0.5, PRIM_GLTF_ALPHA_MODE_MASK, 0.25, TRUE]);
    gB = t(llGetPrimitiveParams([PRIM_GLTF_NORMAL, 0, PRIM_GLTF_BASE_COLOR, 0]));", host);

            Assert.That(a[0], Is.EqualTo("3552" + "355233333"));
            Assert.That(a[1], Is.EqualTo("4552" + "455252121"));
        }
    }
}
