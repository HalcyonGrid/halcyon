using System;
using System.Linq;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Testing;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using Halcyon.Phlox.Types;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGiveAgentInventory</c> (brief 123 item B3, batch S1-6; SECURITY: it puts items into another resident's inventory). Each test is a row of the permission table in docs/lsl-coverage.md: who may be the
    /// target, which items go, in what folder, with whose permissions, and what every refusal answers.
    /// </summary>
    [TestFixture]
    public class LslGiveAgentInventoryTests : LslGivingFixture
    {
        private (object Value, int Delay) Give(LSLSystemAPI api, object agent, string folder, LSLList items, LSLList options = null)
        {
            Engine.SysReturns.Clear();
            Say.Debug.Clear();
            api.llGiveAgentInventory(agent.ToString(), folder, items, options ?? Options());
            return Answer();
        }

        // ---------------------------------------------------------------- the names

        [Test]
        public void TheCallAndItsConstantsCompileWithTheirSignaturesAndSecondLifesNumbers()
        {
            Assert.That(Compiles("default { state_entry() { integer r = llGiveAgentInventory(llGetOwner(), \"f\", [\"a\"], [TRANSFER_DEST, \"Objects\", TRANSFER_FLAGS, 0]); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llGiveAgentInventory(llGetOwner(), \"f\", [\"a\"]); } }"), Is.False, "three arguments");
            Assert.That(Compiles("default { state_entry() { string r = llGiveAgentInventory(llGetOwner(), \"f\", [], []); } }"), Is.False, "an integer");

            Assert.That(new[] { TRANSFER_OK, TRANSFER_BAD_OPTS, TRANSFER_NO_TARGET, TRANSFER_THROTTLE, TRANSFER_NO_ITEMS, TRANSFER_BAD_ROOT, TRANSFER_NO_PERMS, TRANSFER_NO_ATTACHMENT },
                Is.EqualTo(new[] { 0, -1, -2, -3, -4, -5, -6, -7 }));
            Assert.That(new[] { TRANSFER_DEST, TRANSFER_FLAGS, TRANSFER_FLAG_RESERVED, TRANSFER_FLAG_TAKE, TRANSFER_FLAG_COPY }, Is.EqualTo(new[] { 0, 1, 1, 2, 4 }));
        }

        private const int TRANSFER_OK = ScriptBaseClass.TRANSFER_OK, TRANSFER_BAD_OPTS = ScriptBaseClass.TRANSFER_BAD_OPTS, TRANSFER_NO_TARGET = ScriptBaseClass.TRANSFER_NO_TARGET,
            TRANSFER_THROTTLE = ScriptBaseClass.TRANSFER_THROTTLE, TRANSFER_NO_ITEMS = ScriptBaseClass.TRANSFER_NO_ITEMS, TRANSFER_BAD_ROOT = ScriptBaseClass.TRANSFER_BAD_ROOT,
            TRANSFER_NO_PERMS = ScriptBaseClass.TRANSFER_NO_PERMS, TRANSFER_NO_ATTACHMENT = ScriptBaseClass.TRANSFER_NO_ATTACHMENT, TRANSFER_DEST = ScriptBaseClass.TRANSFER_DEST,
            TRANSFER_FLAGS = ScriptBaseClass.TRANSFER_FLAGS, TRANSFER_FLAG_RESERVED = ScriptBaseClass.TRANSFER_FLAG_RESERVED, TRANSFER_FLAG_TAKE = ScriptBaseClass.TRANSFER_FLAG_TAKE,
            TRANSFER_FLAG_COPY = ScriptBaseClass.TRANSFER_FLAG_COPY;

        // ---------------------------------------------------------------- the gift

        [Test]
        public void ItemsGoIntoANewFolderUnderTheRecipientsRootAndTheScriptSleepsThreeSeconds()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card one");
            Add(giver, "card two");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            var answer = Give(api, taker, "Gift basket", Items("card one", "card two"));

            Assert.That(answer, Is.EqualTo(((object)TRANSFER_OK, 3000)));
            InventoryFolderBase folder = FoldersNamed(taker, "Gift basket").Single();
            Assert.That(folder.ParentID, Is.EqualTo(RootOf(taker).ID), "under the root");
            Assert.That(Store.ItemsIn(folder.ID).Select(i => i.Name).OrderBy(n => n), Is.EqualTo(new[] { "card one", "card two" }));
            Assert.That(Store.ItemsIn(folder.ID).All(i => i.Owner == taker), Is.True);
            Assert.That(Say.Debug, Is.Empty, "no word on the debug channel");
        }

        [Test]
        public void EveryCallMakesANewFolderEvenWhenOneOfThatNameExists()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Give(api, taker, "Again", Items("card"));
            Give(api, taker, "Again", Items("card"));

            Assert.That(FoldersNamed(taker, "Again"), Has.Count.EqualTo(2));
        }

        [Test]
        public void ANewOwnersItemsGetTheNextOwnerPermissionsAndNoGroupOrEveryoneRights()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            TaskInventoryItem item = Add(giver, "card", current: All, next: NoTransfer & ~(uint)PermissionMask.Modify);
            item.GroupPermissions = All;
            item.EveryonePermissions = All;
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "perm", Items("card")).Value, Is.EqualTo(TRANSFER_OK));

            InventoryItemBase given = AllItems(taker).Single(i => i.Name == "card");
            Assert.That(given.CurrentPermissions & (uint)(PermissionMask.All), Is.EqualTo((All & ~(uint)PermissionMask.Transfer & ~(uint)PermissionMask.Modify)), "current: the item's current masked by its next-owner permissions");
            Assert.That(given.NextPermissions, Is.EqualTo(item.NextPermissions));
            Assert.That(given.GroupPermissions, Is.Zero, "a transfer clears group");
            Assert.That(given.EveryOnePermissions, Is.Zero, "and everyone");
        }

        [Test]
        public void TheOwnersOwnItemsKeepTheirPermissionsWhenTheOwnerIsTheRecipient()
        {
            SceneObjectGroup giver = Thing();
            UUID ownerAvatar = Avatar(who: Owner);
            Add(giver, "no-transfer card", current: NoTransfer, next: 0);
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, ownerAvatar, "mine", Items("no-transfer card")).Value, Is.EqualTo(TRANSFER_OK), "a no-transfer item may go to the owner of the script");
            Assert.That(AllItems(ownerAvatar).Single(i => i.Name == "no-transfer card").CurrentPermissions & (uint)PermissionMask.All, Is.EqualTo(NoTransfer), "unchanged");
        }

        // ---------------------------------------------------------------- which items go

        [Test]
        public void ANoCopyItemIsLeftOutAndStaysInTheObject()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "kept", current: NoCopy);
            Add(giver, "sent");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "f", Items("kept", "sent")).Value, Is.EqualTo(TRANSFER_OK));

            Assert.That(AllItems(taker).Select(i => i.Name), Is.EqualTo(new[] { "sent" }));
            Assert.That(giver.RootPart.Inventory.GetInventoryItem(giver.RootPart.Inventory.GetInventoryList().Select(id => giver.RootPart.Inventory.GetInventoryItem(id)).Single(i => i.Name == "kept").ItemID), Is.Not.Null, "the item is still in the object");
        }

        [Test]
        public void ANoTransferItemIsLeftOutUnlessTheRecipientIsTheScriptsOwner()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "stuck", current: NoTransfer);
            Add(giver, "sent");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "f", Items("stuck", "sent")).Value, Is.EqualTo(TRANSFER_OK));

            Assert.That(AllItems(taker).Select(i => i.Name), Is.EqualTo(new[] { "sent" }));
        }

        [Test]
        public void AnEmptyListAndAListOfOnlyUnusableItemsAreNoItemsAndMakeNoFolder()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "kept", current: NoCopy);
            Add(giver, "stuck", current: NoTransfer);
            LSLSystemAPI api = ApiFor(giver.RootPart);
            int folders = Store.GetInventorySkeleton(taker).Count;

            Assert.That(Give(api, taker, "empty", Items()).Value, Is.EqualTo(TRANSFER_NO_ITEMS), "an empty list");
            Assert.That(Give(api, taker, "empty", Items("kept", "stuck")).Value, Is.EqualTo(TRANSFER_NO_ITEMS), "no-copy and no-transfer only");
            Assert.That(Give(api, taker, "empty", Items("nothing of that name")).Value, Is.EqualTo(TRANSFER_NO_ITEMS), "a name that is not there");
            Assert.That(Give(api, taker, "empty", Items(1, 2.5f, Vector3.One)).Value, Is.EqualTo(TRANSFER_NO_ITEMS), "entries that are not names");

            Assert.That(Store.GetInventorySkeleton(taker).Count, Is.EqualTo(folders), "no folder was made for nothing");
        }

        [Test]
        public void AnItemIsFoundByNameInTheCallingPrimOnlyAndAKeyIsNotAName()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            SceneObjectPart child = new SceneObjectPart(Owner, PrimitiveBaseShape.CreateBox(), new Vector3(101f, 104f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "child", OwnerID = Owner };
            giver.AddPart(child);
            Add(giver, "in the child", part: child);
            TaskInventoryItem inRoot = Add(giver, "in the root");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "f", Items("in the child")).Value, Is.EqualTo(TRANSFER_NO_ITEMS), "another prim's item is not this script's to give");
            Assert.That(Give(api, taker, "f", Items(inRoot.ItemID.ToString())).Value, Is.EqualTo(TRANSFER_NO_ITEMS), "an item's key is not its name");
            Assert.That(AllItems(taker), Is.Empty);
        }

        [Test]
        public void AnItemThatIsNotTheObjectOwnersIsLeftOut()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "somebody else's", owner: UUID.Random());
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "f", Items("somebody else's")).Value, Is.EqualTo(TRANSFER_NO_ITEMS));
        }

        [Test]
        public void ANameListedTwiceIsGivenOnceAndAListOverAHundredEntriesIsNoItems()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "twice", Items("card", "card")).Value, Is.EqualTo(TRANSFER_OK));
            Assert.That(AllItems(taker), Has.Count.EqualTo(1));

            object[] many = Enumerable.Repeat((object)"card", 101).ToArray();
            Assert.That(Give(api, taker, "many", new LSLList(many)).Value, Is.EqualTo(TRANSFER_NO_ITEMS), "more entries than a call may carry: nothing is given");
            Assert.That(AllItems(taker), Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- the target

        [Test]
        public void ATargetThatIsNotAnAvatarOfThisRegionIsNoTarget()
        {
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);
            UUID child = Avatar(child: true);
            UUID bot = Avatar(bot: true);
            UUID away = AvatarElsewhere();
            SceneObjectGroup other = Thing(name: "an object");

            foreach (object target in new object[] { "not a key", UUID.Zero, UUID.Random(), child, bot, away, other.RootPart.UUID, "" })
                Assert.That(Give(api, target, "f", Items("card")), Is.EqualTo(((object)TRANSFER_NO_TARGET, 3000)), "target " + target);

            Assert.That(AllItems(child).Concat(AllItems(bot)).Concat(AllItems(away)), Is.Empty);
        }

        // ---------------------------------------------------------------- the options

        [Test]
        public void ABadOptionListIsBadOptsAndNothingIsGiven()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            LSLList[] bad =
            {
                Options(TRANSFER_DEST),                                    // an odd list
                Options("TRANSFER_DEST", "Objects"),                       // a name, not a constant
                Options(TRANSFER_DEST, 5),                                 // a path that is not text
                Options(TRANSFER_FLAGS, "x"),                              // flags that are not a number
                Options(TRANSFER_FLAGS, 1),                                // no flag is defined
                Options(TRANSFER_FLAGS, -1),
                Options(7, "x"),                                           // an option that does not exist
                Options(TRANSFER_DEST, "Objects", TRANSFER_DEST, "Notecards", TRANSFER_FLAGS, 0, TRANSFER_FLAGS, 0, TRANSFER_DEST, "x", TRANSFER_DEST, "y", TRANSFER_DEST, "z", TRANSFER_DEST, "w", TRANSFER_DEST, "v"), // a list that is too long
            };
            foreach (LSLList options in bad)
                Assert.That(Give(api, taker, "f", Items("card"), options).Value, Is.EqualTo(TRANSFER_BAD_OPTS), options.ToString());

            Assert.That(AllItems(taker), Is.Empty);
        }

        [Test]
        public void ANoFlagsOptionAndALaterOptionOfTheSameNameReplacesTheEarlier()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "f", Items("card"), Options(TRANSFER_FLAGS, 0, TRANSFER_DEST, "Objects", TRANSFER_DEST, "Notecards")).Value, Is.EqualTo(TRANSFER_OK));

            InventoryFolderBase folder = FoldersNamed(taker, "f").Single();
            Assert.That(folder.ParentID, Is.EqualTo(SystemFolder(taker, FolderType.Notecard).ID), "the last TRANSFER_DEST");
        }

        [Test]
        public void TheDestinationPathReusesWhatExistsAndCreatesWhatIsMissingOnce()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "gift", Items("card"), Options(TRANSFER_DEST, "Objects|Shop|Boxes")).Value, Is.EqualTo(TRANSFER_OK));
            Assert.That(Give(api, taker, "gift", Items("card"), Options(TRANSFER_DEST, "objects| Shop |Boxes")).Value, Is.EqualTo(TRANSFER_OK), "a name is found whatever its case, and a space around it is dropped");

            Assert.That(Store.GetInventorySkeleton(taker).Count(f => f.Name == "Objects"), Is.EqualTo(1), "the system folder was reused");
            InventoryFolderBase shop = FoldersNamed(taker, "Shop").Single();
            Assert.That(shop.ParentID, Is.EqualTo(SystemFolder(taker, FolderType.Object).ID));
            InventoryFolderBase boxes = FoldersNamed(taker, "Boxes").Single();
            Assert.That(boxes.ParentID, Is.EqualTo(shop.ID), "the subfolder was reused too");
            Assert.That(FoldersNamed(taker, "gift"), Has.Count.EqualTo(2), "and a new folder each time");
            Assert.That(FoldersNamed(taker, "gift").All(f => f.ParentID == boxes.ID), Is.True);
            Assert.That(shop.Type, Is.EqualTo((short)-1), "a folder the script made is an ordinary folder");
        }

        [Test]
        public void AMissingFirstFolderIsMadeUnderTheRoot()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "gift", Items("card"), Options(TRANSFER_DEST, "My shop")).Value, Is.EqualTo(TRANSFER_OK));

            Assert.That(FoldersNamed(taker, "My shop").Single().ParentID, Is.EqualTo(RootOf(taker).ID));
        }

        [TestCase("")]
        [TestCase("|")]
        [TestCase(" | | ")]
        [TestCase("a|b|c|d|e")]                  // five folders: the path may have four
        [TestCase("Trash")]
        [TestCase("trash")]
        [TestCase("Trash|Sub")]
        [TestCase("Current Outfit")]
        [TestCase("My Outfits|Fun")]
        [TestCase("Inbox")]
        [TestCase("Marketplace Listings")]
        [TestCase("Calling Cards")]
        [TestCase("Lost And Found")]
        [TestCase("Favorites")]
        [TestCase("My Inventory")]
        [TestCase("Received Items")]
        [TestCase("Outbox")]
        [TestCase("Objects|\u0007")]            // a level that is nothing once its control characters are gone
        [TestCase("Objects||Boxes")]
        public void ADestinationThatIsNothingOrASystemFolderTheScriptMayNotFillIsBadRoot(string path)
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);
            int folders = Store.GetInventorySkeleton(taker).Count;

            var answer = Give(api, taker, "gift", Items("card"), Options(TRANSFER_DEST, path));

            Assert.That(answer.Value, Is.EqualTo(TRANSFER_BAD_ROOT), path);
            Assert.That(Store.GetInventorySkeleton(taker).Count, Is.EqualTo(folders), "nothing was made");
            Assert.That(AllItems(taker), Is.Empty);
        }

        [Test]
        public void ARenamedSystemFolderIsStillTheTrashAndIsNotFilled()
        {
            UUID taker = Avatar();
            InventoryFolderBase trash = SystemFolder(taker, FolderType.Trash);
            trash.Name = "Rubbish";
            Store.Seed(trash);
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "gift", Items("card"), Options(TRANSFER_DEST, "Rubbish")).Value, Is.EqualTo(TRANSFER_BAD_ROOT), "found by its type, not by its name");
            Assert.That(Give(api, taker, "gift", Items("card"), Options(TRANSFER_DEST, "Objects|Trash")).Value, Is.EqualTo(TRANSFER_OK), "below a folder that may be filled, any name is just a name");
            Assert.That(Give(api, taker, "gift", Items("card"), Options(TRANSFER_DEST, "A folder I made")).Value, Is.EqualTo(TRANSFER_OK), "an ordinary folder name");
        }

        // ---------------------------------------------------------------- the folder's name

        [TestCase("Trash")]
        [TestCase("trash")]
        [TestCase("Tra\u200Bsh")]
        [TestCase("Tr\u0430sh")]
        [TestCase("#RLV")]
        [TestCase("#RLV shared")]
        [TestCase("My Outfits")]
        [TestCase("Calling Cards")]
        [TestCase("Inbox")]
        [TestCase("Marketplace Listings")]
        public void AFolderNamedLikeASystemFolderOrLikeRlvDirectlyUnderTheRootIsBadRoot(string name)
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);
            int folders = Store.GetInventorySkeleton(taker).Count;

            Assert.That(Give(api, taker, name, Items("card")).Value, Is.EqualTo(TRANSFER_BAD_ROOT), "the folder argument is held to the names the destination is");

            Assert.That(Store.GetInventorySkeleton(taker).Count, Is.EqualTo(folders), "nothing was made");
            Assert.That(AllItems(taker), Is.Empty);
        }

        [TestCase("#RLV")]
        [TestCase("#rlv")]
        [TestCase("#RLVa")]
        [TestCase("#R\u200BLV")]
        public void ADestinationOfRlvIsBadRootBecauseNothingHereAsksTheResidentFirst(string path)
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "gift", Items("card"), Options(TRANSFER_DEST, path)).Value, Is.EqualTo(TRANSFER_BAD_ROOT));
            Assert.That(Give(api, taker, "gift", Items("card"), Options(TRANSFER_DEST, path + "|inside")).Value, Is.EqualTo(TRANSFER_BAD_ROOT));
            Assert.That(FoldersNamed(taker, "#RLV"), Is.Empty);
            Assert.That(AllItems(taker), Is.Empty);
        }

        [Test]
        public void ASystemFoldersNameIsOnlyReservedDirectlyUnderTheRoot()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "Trash", Items("card"), Options(TRANSFER_DEST, "Objects")).Value, Is.EqualTo(TRANSFER_OK), "below a folder that may be filled it is a name like any");
            Assert.That(Give(api, taker, "#RLV", Items("card"), Options(TRANSFER_DEST, "Objects")).Value, Is.EqualTo(TRANSFER_OK), "a viewer looks for #RLV at the root only");
            Assert.That(Give(api, taker, "Trash can", Items("card")).Value, Is.EqualTo(TRANSFER_OK));
            Assert.That(Give(api, taker, "\u0422\u0430\u0431\u043B\u0438\u0446\u0430", Items("card")).Value, Is.EqualTo(TRANSFER_OK), "an ordinary name in another script");
        }

        [Test]
        public void AFolderNameOfNothingButInvisibleCharactersIsBadOptions()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "\u200B\u2060", Items("card")).Value, Is.EqualTo(TRANSFER_BAD_OPTS));
        }

        [Test]
        public void TheFoldersNameIsCutAtSixtyThreeCharactersWithItsControlCharactersTakenOut()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, new string('x', 100), Items("card")).Value, Is.EqualTo(TRANSFER_OK));
            Assert.That(Give(api, taker, "tab\there\u0007!", Items("card")).Value, Is.EqualTo(TRANSFER_OK));

            Assert.That(FoldersNamed(taker, new string('x', 63)), Has.Count.EqualTo(1));
            Assert.That(FoldersNamed(taker, "tabhere!"), Has.Count.EqualTo(1));
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("\u0007\u0008")]
        public void AFolderWithNoNameIsBadOpts(string name)
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, name, Items("card")).Value, Is.EqualTo(TRANSFER_BAD_OPTS));
            Assert.That(AllItems(taker), Is.Empty);
        }

        // ---------------------------------------------------------------- who is giving

        [Test]
        public void AnObjectDeededToAGroupGivesNothing()
        {
            UUID taker = Avatar();
            UUID group = UUID.Random();
            SceneObjectGroup giver = Thing(owner: group);
            giver.RootPart.GroupID = group;
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "f", Items("card")).Value, Is.EqualTo(TRANSFER_NO_PERMS), "an object a group owns hands out nothing of the group's to an avatar by script");
            Assert.That(AllItems(taker), Is.Empty);
        }

        [Test]
        public void AnObjectThatCannotBeTransferredGivesNothingToAnyone()
        {
            UUID taker = Avatar();
            UUID ownerAvatar = Avatar(who: Owner);
            SceneObjectGroup giver = Thing(objectPerms: NoTransfer);
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Give(api, taker, "f", Items("card")).Value, Is.EqualTo(TRANSFER_NO_PERMS), "the wiki: the object lacks transfer permission");
            Assert.That(Give(api, ownerAvatar, "f", Items("card")).Value, Is.EqualTo(TRANSFER_NO_PERMS), "read as it is written: not even to the owner (listed for the check request)");
            Assert.That(AllItems(taker).Concat(AllItems(ownerAvatar)), Is.Empty);
        }

        [Test]
        public void AnAttachmentMayGive()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            giver.RootPart.Shape.State = 1;   // worn
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(giver.IsAttachment, Is.True, "the setup");
            Assert.That(Give(api, taker, "f", Items("card")).Value, Is.EqualTo(TRANSFER_OK));
        }

        // ---------------------------------------------------------------- the mute, and what the sender is told

        [Test]
        public void ARecipientWhoMutedTheSenderIsTheSameOkAndGetsNothing()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            Halcyon.Region.Framework.Interfaces.IMuteListModule mutes = NSubstitute.Substitute.For<Halcyon.Region.Framework.Interfaces.IMuteListModule>();
            mutes.IsMuted(Owner, taker).Returns(true);
            World.RegisterModuleInterface<Halcyon.Region.Framework.Interfaces.IMuteListModule>(mutes);
            LSLSystemAPI api = ApiFor(giver.RootPart);

            var answer = Give(api, taker, "f", Items("card"));

            Assert.That(answer, Is.EqualTo(((object)TRANSFER_OK, 3000)), "the sender cannot tell a mute from a gift");
            Assert.That(AllItems(taker), Is.Empty);
            Assert.That(Say.Debug, Is.Empty);
        }

        // ---------------------------------------------------------------- the throttle

        [Test]
        public void ARecipientGetsTenOffersAMinuteAndTheThrottleIsReportedNotHidden()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            for (int i = 0; i < GiftRateLimiter.MaxPerTarget; i++)
                Assert.That(Give(api, taker, "f" + i, Items("card")).Value, Is.EqualTo(TRANSFER_OK), "offer " + i);

            Assert.That(Give(api, taker, "late", Items("card")), Is.EqualTo(((object)TRANSFER_THROTTLE, 3000)));
            Assert.That(FoldersNamed(taker, "late"), Is.Empty, "a throttled call gives nothing");

            Now += 61_000;
            Assert.That(Give(api, taker, "later", Items("card")).Value, Is.EqualTo(TRANSFER_OK));
        }

        [Test]
        public void ACallRefusedForItsOwnReasonUsesNoTurn()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            for (int i = 0; i < 50; i++)
            {
                Give(api, taker, "f", Items("not there"));                       // no items
                Give(api, taker, "f", Items("card"), Options(7, 7));             // bad options
                Give(api, UUID.Random(), "f", Items("card"));                    // no target
            }

            for (int i = 0; i < GiftRateLimiter.MaxPerTarget; i++)
                Assert.That(Give(api, taker, "g" + i, Items("card")).Value, Is.EqualTo(TRANSFER_OK), "offer " + i);
        }

        [Test]
        public void ACallThatReachesTheInventoryUsesATurnEvenWhenItsPathIsRefused()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);

            InventoryFolderBase trash = SystemFolder(taker, FolderType.Trash);
            trash.Name = "Rubbish";   // only the inventory knows that this is the trash: the refusal comes from reading it
            Store.Seed(trash);

            for (int i = 0; i < GiftRateLimiter.MaxPerTarget; i++)
                Assert.That(Give(api, taker, "f", Items("card"), Options(TRANSFER_DEST, "Rubbish")).Value, Is.EqualTo(TRANSFER_BAD_ROOT), "refused at the inventory " + i);

            Assert.That(Give(api, taker, "f", Items("card")).Value, Is.EqualTo(TRANSFER_THROTTLE), "a script cannot read a resident's folders for nothing");
        }

        [Test]
        public void AnOwnersScriptsShareTheirOwnThrottleAndAnotherOwnersAreNotAffected()
        {
            UUID taker = Avatar();
            SceneObjectGroup mine = Thing();
            Add(mine, "card");
            SceneObjectGroup strangers = Thing(owner: UUID.Random());
            Add(strangers, "card");
            LSLSystemAPI myApi = ApiFor(mine.RootPart);
            LSLSystemAPI strangersApi = ApiFor(strangers.RootPart);

            for (int i = 0; i < GiftRateLimiter.MaxPerTarget; i++)
                Give(myApi, taker, "f" + i, Items("card"));

            Assert.That(Give(myApi, taker, "mine", Items("card")).Value, Is.EqualTo(TRANSFER_THROTTLE));
            Assert.That(Give(strangersApi, taker, "theirs", Items("card")).Value, Is.EqualTo(TRANSFER_OK), "someone else's offer still reaches the recipient");
        }

        // ---------------------------------------------------------------- when the store fails

        [Test]
        public void AStoreThatCannotBeWrittenGivesNothingAndKeepsTheItemsAndTheAnswerIsNoTarget()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = ApiFor(giver.RootPart);
            Store.FailWrites = true;

            Assert.That(Give(api, taker, "f", Items("card")).Value, Is.EqualTo(TRANSFER_NO_TARGET), "no code says the inventory failed: the recipient could not be given to");

            Store.FailWrites = false;
            Assert.That(AllItems(taker), Is.Empty);
            Assert.That(giver.RootPart.Inventory.GetInventoryList(), Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- through the compiler

        [Test]
        public void AScriptThatGivesGetsTheCodeBack()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            Assert.That(Compiles("integer r; default { state_entry() { r = llGiveAgentInventory((key)\"" + taker + "\", \"folder\", [\"card\"], [TRANSFER_DEST, \"Objects\"]); } }"), Is.True);
        }
    }
}
