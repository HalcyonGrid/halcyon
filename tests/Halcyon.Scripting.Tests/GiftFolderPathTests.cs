using System.Collections.Generic;
using System.Linq;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>The destination path of <c>llGiveAgentInventory</c> on its own (brief 123 item B3): names, levels and the walk down an account's folders.</summary>
    [TestFixture]
    public class GiftFolderPathTests
    {
        [Test]
        public void ANameLosesItsControlCharactersAndItsEdgeSpacesAndIsCutAtSixtyThreeCharacters()
        {
            Assert.That(GiftFolderPath.CleanName("  a\tb\u0007c\n "), Is.EqualTo("abc"));
            Assert.That(GiftFolderPath.CleanName(new string('x', 70)), Has.Length.EqualTo(63));
            Assert.That(GiftFolderPath.CleanName("\u0007\u0008 "), Is.Empty);
            Assert.That(GiftFolderPath.CleanName(null), Is.Empty);
            Assert.That(GiftFolderPath.CleanName("Café 漢字 \U0001F600"), Is.EqualTo("Café 漢字 \U0001F600"), "full Unicode is kept");
        }

        [Test]
        public void ACutNeverSplitsASurrogatePair()
        {
            string name = new string('x', 62) + "\U0001F600" + "tail";

            string cut = GiftFolderPath.CleanName(name);

            Assert.That(cut, Is.EqualTo(new string('x', 62)), "the pair does not fit, so neither half stays");
        }

        [TestCase("a", 1)]
        [TestCase("a|b|c|d", 4)]
        [TestCase(" a | b ", 2)]
        public void APathOfOneToFourLevelsIsParsedLevelByLevel(string path, int levels)
        {
            Assert.That(GiftFolderPath.TryParse(path, out List<string> segments), Is.True);
            Assert.That(segments, Has.Count.EqualTo(levels));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("|")]
        [TestCase("a||b")]
        [TestCase("a|")]
        [TestCase("|a")]
        [TestCase("a|b|c|d|e")]
        [TestCase("a|\u0007")]
        public void AnEmptyPathALevelThatIsNothingAndMoreThanFourLevelsAreInvalid(string path)
        {
            Assert.That(GiftFolderPath.TryParse(path, out _), Is.False);
        }

        private static List<InventoryFolderBase> Account(UUID owner, params (string Name, short Type, int ParentIndex)[] extra)
        {
            List<InventoryFolderBase> folders = InventorySkeleton.Create(owner);
            foreach (var (name, type, parent) in extra)
                folders.Add(InventorySkeleton.NewFolder(owner, folders[parent].ID, name, type));
            return folders;
        }

        [Test]
        public void NoLevelsIsTheRootAndAPathWalksDownWhatExistsAndStopsAtWhatDoesNot()
        {
            UUID me = UUID.Random();
            List<InventoryFolderBase> account = Account(me, ("Shop", -1, 1));   // moved under Objects below
            InventoryFolderBase root = account[0];
            InventoryFolderBase objects = account.Single(f => f.Type == (short)FolderType.Object);
            InventoryFolderBase shop = account.Single(f => f.Name == "Shop");
            shop.ParentID = objects.ID;

            Assert.That(GiftFolderPath.Resolve(account, new string[0], out UUID parent, out int existing), Is.EqualTo(GiftPathOutcome.Ok));
            Assert.That((parent, existing), Is.EqualTo((root.ID, 0)));

            Assert.That(GiftFolderPath.Resolve(account, new[] { "OBJECTS", "shop", "Boxes", "Big" }, out parent, out existing), Is.EqualTo(GiftPathOutcome.Ok));
            Assert.That((parent, existing), Is.EqualTo((shop.ID, 2)), "found whatever the case, the other two are to be made");

            Assert.That(GiftFolderPath.Resolve(account, new[] { "Brand new" }, out parent, out existing), Is.EqualTo(GiftPathOutcome.Ok));
            Assert.That((parent, existing), Is.EqualTo((root.ID, 0)));
        }

        [TestCase("Trash")]
        [TestCase("trash")]
        [TestCase("Calling Cards")]
        [TestCase("Lost And Found")]
        [TestCase("Favorites")]
        [TestCase("Current Outfit")]
        [TestCase("My Outfits")]
        [TestCase("Received Items")]
        [TestCase("Inbox")]
        [TestCase("Outbox")]
        [TestCase("Marketplace Listings")]
        [TestCase("My Inventory")]
        public void TheFoldersTheRegionAndTheViewerManageAreNeverFilledUnderTheRoot(string name)
        {
            List<InventoryFolderBase> account = Account(UUID.Random());

            Assert.That(GiftFolderPath.Resolve(account, new[] { name }, out _, out _), Is.EqualTo(GiftPathOutcome.BadRoot));
        }

        [TestCase("Objects")]
        [TestCase("Notecards")]
        [TestCase("Textures")]
        [TestCase("Sounds")]
        [TestCase("Landmarks")]
        [TestCase("Clothing")]
        [TestCase("Body Parts")]
        [TestCase("Animations")]
        [TestCase("Gestures")]
        [TestCase("Scripts")]
        [TestCase("Photo Album")]
        [TestCase("Settings")]
        [TestCase("Materials")]
        public void TheFoldersOfAKindOfThingMayBeFilled(string name)
        {
            List<InventoryFolderBase> account = Account(UUID.Random());

            Assert.That(GiftFolderPath.Resolve(account, new[] { name }, out UUID parent, out int existing), Is.EqualTo(GiftPathOutcome.Ok));
            Assert.That(existing, Is.EqualTo(1));
            Assert.That(account.Single(f => f.ID == parent).Name, Is.EqualTo(name));
        }

        [Test]
        public void ARenamedTrashIsFoundByItsTypeAndAnAccountWithNoRootHasNoWhere()
        {
            List<InventoryFolderBase> account = Account(UUID.Random());
            account.Single(f => f.Type == (short)FolderType.Trash).Name = "Rubbish";

            Assert.That(GiftFolderPath.Resolve(account, new[] { "Rubbish" }, out _, out _), Is.EqualTo(GiftPathOutcome.BadRoot));
            Assert.That(GiftFolderPath.Resolve(new List<InventoryFolderBase>(), new[] { "a" }, out _, out _), Is.EqualTo(GiftPathOutcome.NoRoot));
        }

        // ---------------------------------------------------------------- the review of the batch: format characters, look-alikes and the names a viewer reserves

        [TestCase("Tra\u200Bsh", "Trash")]               // a zero width space
        [TestCase("\u2060Trash\u2060", "Trash")]         // word joiners
        [TestCase("T\u00ADrash", "Trash")]               // a soft hyphen
        [TestCase("\uFEFFTrash", "Trash")]               // a byte order mark
        [TestCase("Tr\u202Eash", "Trash")]               // a right to left override
        [TestCase("Tr\U000E0041ash", "Trash")]           // a tag character, outside the basic plane
        public void AFormatCharacterIsTakenOutOfAName(string given, string expected)
        {
            Assert.That(GiftFolderPath.CleanName(given), Is.EqualTo(expected));
        }

        [Test]
        public void ANameOfNothingButFormatCharactersIsNothing()
        {
            Assert.That(GiftFolderPath.CleanName("\u200B\u200B\u2060"), Is.Empty);
            Assert.That(GiftFolderPath.TryParse("a|\u200B", out _), Is.False, "a level that is nothing once its invisible characters are gone");
        }

        [Test]
        public void TheJoinersARealScriptAndAnEmojiNeedAreKept()
        {
            Assert.That(GiftFolderPath.CleanName("\U0001F468\u200D\U0001F469\u200D\U0001F467 family"), Is.EqualTo("\U0001F468\u200D\U0001F469\u200D\U0001F467 family"), "an emoji sequence");
            Assert.That(GiftFolderPath.CleanName("\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645"), Is.EqualTo("\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645"), "a Persian word with its half space");
        }

        [Test]
        public void AnUnpairedSurrogateIsNotKeptInAName()
        {
            Assert.That(GiftFolderPath.CleanName("a\uD800b"), Is.EqualTo("a\uFFFDb"), "the store is not handed invalid text");
        }

        [TestCase("Tra\u200Dsh")]            // a joiner the name keeps: it is not the trash all the same
        [TestCase("Tr\u0430sh")]             // a Cyrillic a
        [TestCase("TRASH")]
        [TestCase("Tr\u00E1sh")]             // an accented a
        [TestCase("Cal1ing Cards")]
        [TestCase("\uFF34rash")]             // a full width T
        [TestCase("#RLV")]
        [TestCase("#rlv")]
        [TestCase("#RLV shared")]
        [TestCase("#RLV/Gifts")]
        [TestCase("#RLVa")]
        [TestCase("\uFF03RLV")]              // a full width number sign
        [TestCase("#R\u200BLV")]
        [TestCase("#\uFF32LV")]              // a full width R
        [TestCase("Inb\u043Ex")]             // a Cyrillic o
        public void ANameThatLooksLikeAReservedOneIsReservedToo(string name)
        {
            Assert.That(GiftFolderPath.IsReservedRootName(GiftFolderPath.CleanName(name)), Is.True, name);
        }

        [TestCase("Gifts")]
        [TestCase("RLV")]
        [TestCase("My #RLV")]
        [TestCase("Trash can")]
        [TestCase("Objects")]
        [TestCase("\u0422\u0430\u0431\u043B\u0438\u0446\u0430")]    // an ordinary Russian word
        [TestCase("\u6F22\u5B57")]
        public void AnOrdinaryNameIsNotReserved(string name)
        {
            Assert.That(GiftFolderPath.IsReservedRootName(GiftFolderPath.CleanName(name)), Is.False, name);
        }

        [Test]
        public void ALookAlikeOfARenamedSystemFolderIsBadRootToo()
        {
            List<InventoryFolderBase> account = Account(UUID.Random());
            account.Single(f => f.Type == (short)FolderType.Trash).Name = "Rubbish";

            Assert.That(GiftFolderPath.Resolve(account, new[] { "Rubb\u0456sh" }, out _, out _), Is.EqualTo(GiftPathOutcome.BadRoot), "a Cyrillic i");
            Assert.That(GiftFolderPath.Resolve(account, new[] { "Objects", "Rubb\u0456sh" }, out _, out _), Is.EqualTo(GiftPathOutcome.Ok), "below a folder that may be filled it is just a name");
        }

        [Test]
        public void ANewFolderDirectlyUnderTheRootIsHeldToTheSameNames()
        {
            List<InventoryFolderBase> account = Account(UUID.Random());
            account.Single(f => f.Type == (short)FolderType.Trash).Name = "Rubbish";

            Assert.That(GiftFolderPath.IsBarredUnderRoot(account, "Trash"), Is.True);
            Assert.That(GiftFolderPath.IsBarredUnderRoot(account, "#RLV"), Is.True);
            Assert.That(GiftFolderPath.IsBarredUnderRoot(account, "Rubbish"), Is.True, "the renamed trash");
            Assert.That(GiftFolderPath.IsBarredUnderRoot(account, "Rubb\u0456sh"), Is.True, "a look-alike of it");
            Assert.That(GiftFolderPath.IsBarredUnderRoot(account, "Gifts"), Is.False);
            Assert.That(GiftFolderPath.IsBarredUnderRoot(account, "Objects"), Is.False, "a folder of a kind of thing may be named again");
        }
    }
}
