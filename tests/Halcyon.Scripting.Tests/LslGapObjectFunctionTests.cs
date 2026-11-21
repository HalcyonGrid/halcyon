using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGetInventoryDesc</c>, <c>llGetObjectLinkKey</c> and <c>llName2Key</c> (the LSL gap check, docs/lsl-coverage.md), through the real compiler and VM against a region with objects and
    /// avatars in it: what each reads, what it answers for what is not there, and that a hostile key or name is nothing but a NULL_KEY.
    /// </summary>
    [TestFixture]
    public class LslGapObjectFunctionTests : LslGapFixture
    {
        private const string NullKey = "00000000-0000-0000-0000-000000000000";
        private int nextLocalId = 9500;

        private object[] Results(SceneObjectPart host, string source)
        {
            return Run(host, source).ScriptState.Globals;
        }

        private SceneObjectPart InScene(SceneObjectPart host)
        {
            World.AddNewSceneObject(host.ParentGroup, false);
            return host;
        }

        private static void AddItem(SceneObjectPart part, string name, string description, AssetType type = AssetType.Notecard)
        {
            part.Inventory.AddInventoryItem(new TaskInventoryItem
            {
                ItemID = UUID.Random(), Name = name, Description = description, Type = (int)type, InvType = (int)InventoryType.Notecard, AssetID = UUID.Random(),
                OwnerID = part.OwnerID, CreatorID = part.OwnerID,
            }, false, false);
        }

        // ---- signatures

        [Test]
        public void TheCallsCompileWithTheirSignaturesAndRunWithNoDelay()
        {
            Assert.That(Compiles("default { state_entry() { string a = llGetInventoryDesc(\"n\"); key b = llGetObjectLinkKey(NULL_KEY, 1); key c = llName2Key(\"A B\"); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { integer a = llGetInventoryDesc(\"n\"); } }"), Is.False, "llGetInventoryDesc returns a string");
            Assert.That(Compiles("default { state_entry() { llGetObjectLinkKey(NULL_KEY); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { string s = llName2Key(\"A B\"); } }"), Is.True, "a key is a string where the compiler allows it");
            Assert.That(Compiles("default { state_entry() { llName2Key(); } }"), Is.False, "one argument");

            SceneObjectPart host = Host();
            AddItem(host, "n", "d");
            Run(host, "default { state_entry() { llGetInventoryDesc(\"n\"); llGetObjectLinkKey(NULL_KEY, 1); llName2Key(\"A B\"); } }");
            Assert.That(Delays, Is.Empty, "the wiki lists no forced delay");
        }

        // ---- llGetInventoryDesc

        [Test]
        public void LlGetInventoryDescReturnsTheDescriptionOfAnItemInThisPrim()
        {
            SceneObjectPart host = Host();
            AddItem(host, "Manual", "How to use it");
            AddItem(host, "Blank", "");
            object[] g = Results(host, "string a; string b; default { state_entry() { a = llGetInventoryDesc(\"Manual\"); b = llGetInventoryDesc(\"Blank\"); } }");
            Assert.That(g[0], Is.EqualTo("How to use it"));
            Assert.That(g[1], Is.EqualTo(string.Empty), "an item with no description is the empty string");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void LlGetInventoryDescKeepsTheDescriptionsTextAsItIs()
        {
            SceneObjectPart host = Host();
            AddItem(host, "Manual", "déjà vu \U0001F600");
            Assert.That(Results(host, "string a; default { state_entry() { a = llGetInventoryDesc(\"Manual\"); } }")[0], Is.EqualTo("déjà vu \U0001F600"));
        }

        [Test]
        public void LlGetInventoryDescOfAnItemThatIsNotThereIsEmptyWithAFixedPhraseThatNeverEchoesTheName()
        {
            SceneObjectPart host = Host();
            AddItem(host, "Manual", "How to use it");
            object[] g = Results(host, "string a; string b; default { state_entry() { a = llGetInventoryDesc(\"hunter2\"); b = llGetInventoryDesc(\"manual\"); } }");
            Assert.That(g[0], Is.EqualTo(string.Empty));
            Assert.That(g[1], Is.EqualTo(string.Empty), "a name is compared exactly, as every inventory function does");
            Assert.That(Say.Debug, Is.EqualTo(new[] { "llGetInventoryDesc: no item with that name", "llGetInventoryDesc: no item with that name" }));
        }

        [Test]
        public void LlGetInventoryDescReadsOnlyThePrimTheScriptIsIn()
        {
            SceneObjectPart host = Host();
            SceneObjectPart other = Host();
            AddItem(other, "Elsewhere", "not here");
            Assert.That(Results(host, "string a; default { state_entry() { a = llGetInventoryDesc(\"Elsewhere\"); } }")[0], Is.EqualTo(string.Empty));
            Assert.That(Say.Debug, Has.Count.EqualTo(1));
        }

        // ---- llGetObjectLinkKey

        /// <summary>An object in the region of a root and two children.</summary>
        private SceneObjectPart Rez(out SceneObjectPart first, out SceneObjectPart second)
        {
            SceneObjectPart root = new SceneObjectPart(Owner, PrimitiveBaseShape.CreateBox(), new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "Thing", OwnerID = Owner };
            SceneObjectGroup group = new SceneObjectGroup(root);
            first = new SceneObjectPart(Owner, PrimitiveBaseShape.CreateBox(), new Vector3(101, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "First", OwnerID = Owner };
            second = new SceneObjectPart(Owner, PrimitiveBaseShape.CreateBox(), new Vector3(102, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "Second", OwnerID = Owner };
            group.AddPart(first);
            group.AddPart(second);
            World.AddNewSceneObject(group, false);
            return root;
        }

        private string ObjectLinkKey(SceneObjectPart host, string objectId, string link)
        {
            return (string)Results(host, "key a; default { state_entry() { a = llGetObjectLinkKey(" + objectId + ", " + link + "); } }")[0];
        }

        [Test]
        public void LlGetObjectLinkKeyReturnsTheKeyOfEachPrimOfAnotherObjectByLinkNumber()
        {
            SceneObjectPart root = Rez(out SceneObjectPart first, out SceneObjectPart second);
            SceneObjectPart host = InScene(Host());
            string id = "\"" + root.UUID + "\"";
            Assert.That(ObjectLinkKey(host, id, "1"), Is.EqualTo(root.UUID.ToString()), "link 1 is the root");
            Assert.That(ObjectLinkKey(host, id, "LINK_ROOT"), Is.EqualTo(root.UUID.ToString()));
            Assert.That(ObjectLinkKey(host, id, "0"), Is.EqualTo(root.UUID.ToString()), "0 is the other name for the root, as for llGetLinkKey");
            Assert.That(ObjectLinkKey(host, id, "2"), Is.EqualTo(first.UUID.ToString()));
            Assert.That(ObjectLinkKey(host, id, "3"), Is.EqualTo(second.UUID.ToString()));
            Assert.That(Delays, Is.Empty);
        }

        [Test]
        public void LlGetObjectLinkKeyTakesTheKeyOfAnyPrimOfTheObject()
        {
            SceneObjectPart root = Rez(out SceneObjectPart first, out SceneObjectPart second);
            SceneObjectPart host = InScene(Host());
            Assert.That(ObjectLinkKey(host, "\"" + second.UUID + "\"", "2"), Is.EqualTo(first.UUID.ToString()), "the object is the linkset the prim is in");
        }

        [Test]
        public void LlGetObjectLinkKeyOfALinkThatIsNotThereIsNullKey()
        {
            SceneObjectPart root = Rez(out _, out _);
            SceneObjectPart host = InScene(Host());
            string id = "\"" + root.UUID + "\"";
            foreach (string link in new[] { "4", "5", "100", "2147483647", "-1", "-2", "-3", "-5", "-2147483648" })
                Assert.That(ObjectLinkKey(host, id, link), Is.EqualTo(NullKey), "link " + link);
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void LlGetObjectLinkKeyWithLinkThisIsThePrimOfTheScriptInItsOwnObjectAndNothingInAnother()
        {
            SceneObjectPart root = Rez(out _, out _);
            SceneObjectPart host = InScene(Host());
            Assert.That(ObjectLinkKey(host, "llGetKey()", "LINK_THIS"), Is.EqualTo(host.UUID.ToString()));
            Assert.That(ObjectLinkKey(host, "\"" + root.UUID + "\"", "LINK_THIS"), Is.EqualTo(NullKey));
        }

        [Test]
        public void LlGetObjectLinkKeyOfAKeyThatIsNoObjectIsNullKeyForEveryKindOfNonsense()
        {
            SceneObjectPart host = InScene(Host());
            foreach (string id in new[] { "NULL_KEY", "\"\"", "\"not a key\"", "\"" + UUID.Random() + "\"", "\"' OR 1=1 --\"", "\"{\\\"a\\\":1}\"" })
                Assert.That(ObjectLinkKey(host, id, "1"), Is.EqualTo(NullKey), id);
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void LlGetObjectLinkKeyDoesNotTakeAnAvatarForAnObject()
        {
            SceneObjectPart host = InScene(Host());
            UUID agent = UUID.Random();
            World.SceneContents.AddScenePresence(new ScenePresence(World, 256f, new MockClientAPI { AgentId = agent, Scene = World }) { UUID = agent, LocalId = (uint)nextLocalId++, IsChildAgent = false, Firstname = "Ann", Lastname = "Lee", Name = "Ann Lee" });
            Assert.That(ObjectLinkKey(host, "\"" + agent + "\"", "1"), Is.EqualTo(NullKey));
        }

        // ---- llName2Key

        private UUID Present(string first, string last, bool child = false)
        {
            UUID id = UUID.Random();
            World.SceneContents.AddScenePresence(new ScenePresence(World, 256f, new MockClientAPI { AgentId = id, Scene = World })
            {
                UUID = id, LocalId = (uint)nextLocalId++, IsChildAgent = child, Firstname = first, Lastname = last, Name = first + " " + last,
            });
            return id;
        }

        private string Name2Key(string name)
        {
            return (string)Results(Host(), "key a; default { state_entry() { a = llName2Key(\"" + name + "\"); } }")[0];
        }

        [Test]
        public void LlName2KeyFindsAnAvatarInTheRegionByItsLegacyName()
        {
            UUID ann = Present("Ann", "Lee");
            Assert.That(Name2Key("Ann Lee"), Is.EqualTo(ann.ToString()));
            Assert.That(Delays, Is.Empty);
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void LlName2KeyIgnoresCaseAndTakesTheDottedUserName()
        {
            UUID ann = Present("Ann", "Lee");
            Assert.That(Name2Key("ann lee"), Is.EqualTo(ann.ToString()));
            Assert.That(Name2Key("ANN LEE"), Is.EqualTo(ann.ToString()));
            Assert.That(Name2Key("ann.lee"), Is.EqualTo(ann.ToString()));
            Assert.That(Name2Key("Ann.Lee"), Is.EqualTo(ann.ToString()));
        }

        [Test]
        public void LlName2KeyTakesAFirstNameAloneAsAnAvatarWhoseLastNameIsResident()
        {
            UUID bob = Present("Bob", "Resident");
            Present("Cy", "Lee");
            Assert.That(Name2Key("Bob"), Is.EqualTo(bob.ToString()));
            Assert.That(Name2Key("bob"), Is.EqualTo(bob.ToString()));
            Assert.That(Name2Key("Bob Resident"), Is.EqualTo(bob.ToString()));
            Assert.That(Name2Key("bob.resident"), Is.EqualTo(bob.ToString()));
            Assert.That(Name2Key("Cy"), Is.EqualTo(NullKey), "Cy's last name is not Resident");
        }

        [Test]
        public void LlName2KeyOfAnAvatarThatIsNotHereIsNullKey()
        {
            Present("Ann", "Lee");
            Assert.That(Name2Key("Nobody Here"), Is.EqualTo(NullKey));
            Assert.That(Name2Key(""), Is.EqualTo(NullKey));
            Assert.That(Name2Key("   "), Is.EqualTo(NullKey));
            Assert.That(Name2Key("Ann"), Is.EqualTo(NullKey));
            Assert.That(Name2Key("Ann Lee Extra"), Is.EqualTo(NullKey));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void LlName2KeyDoesNotFindAnAvatarOfAnotherRegionThatIsOnlyAChildHere()
        {
            Present("Ann", "Lee", child: true);
            Assert.That(Name2Key("Ann Lee"), Is.EqualTo(NullKey));
        }

        [Test]
        public void LlName2KeyComparesNamesInAnyScriptIgnoringCase()
        {
            UUID elodie = Present("Élodie", "Müller");
            Assert.That(Name2Key("élodie müller"), Is.EqualTo(elodie.ToString()));
            Assert.That(Name2Key("élodie.müller"), Is.EqualTo(elodie.ToString()));
            Assert.That(Name2Key("elodie muller"), Is.EqualTo(NullKey), "an accent is a difference");
        }

        [Test]
        public void LlName2KeyTakesANameInDecomposedFormForTheStoredComposedOne()
        {
            // Account names are stored composed (NFC); a script may build the name decomposed (an E and a combining acute), and the same name is the same name.
            UUID eric = Present("Éric", "Lee");
            string decomposed = "Éric";
            Assert.That(decomposed, Is.Not.EqualTo("Éric"));
            Assert.That(Name2Key(decomposed + " Lee"), Is.EqualTo(eric.ToString()));
            Assert.That(Name2Key(decomposed.ToLowerInvariant() + ".lee"), Is.EqualTo(eric.ToString()), "dotted, and in lower case");
            Assert.That(Name2Key("Eric Lee"), Is.EqualTo(NullKey), "an accent is still a difference");
            Assert.That(ApiFor(Host()).llName2Key("\uD800 Lee"), Is.EqualTo(NullKey), "a lone surrogate cannot be normalised and is no one's name: no exception");
        }

        [Test]
        public void LlName2KeyIsNotConfusedByATrailingOrLeadingSpace()
        {
            UUID ann = Present("Ann", "Lee");
            Assert.That(Name2Key(" Ann Lee "), Is.EqualTo(ann.ToString()));
        }

        [Test]
        public void LlName2KeyWithTwoAvatarsOfTheSameLookAnswersTheExactOneAndNotTheWrongOne()
        {
            UUID ann = Present("Ann", "Lee");
            UUID anne = Present("Anne", "Lee");
            Assert.That(Name2Key("Ann Lee"), Is.EqualTo(ann.ToString()));
            Assert.That(Name2Key("Anne Lee"), Is.EqualTo(anne.ToString()));
        }
    }
}
