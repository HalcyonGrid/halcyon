using System.Linq;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llTransferOwnership</c> (brief 123 item B3, batch S1-6; SECURITY: it puts an object into another resident's inventory, and with TRANSFER_FLAG_TAKE takes it out of the world). Each test is a row of
    /// the permission table in docs/lsl-coverage.md.
    /// </summary>
    [TestFixture]
    public class LslTransferOwnershipTests : LslGivingFixture
    {
        private const int Take = ScriptBaseClass.TRANSFER_FLAG_TAKE;
        private const int Copy = ScriptBaseClass.TRANSFER_FLAG_COPY;

        private (object Value, int Delay) Transfer(LSLSystemAPI api, object agent, int flags, LSLList options = null)
        {
            Engine.SysReturns.Clear();
            Say.Debug.Clear();
            api.llTransferOwnership(agent.ToString(), flags, options ?? new LSLList());
            return Answer();
        }

        /// <summary>The API of a script in the object that its owner has allowed to give the object away (<c>HAL_PERMISSION_TRANSFER_OWNERSHIP</c>, ADR scripting/0006): the rules of this fixture are the ones that hold once it is.</summary>
        private LSLSystemAPI Allowed(SceneObjectGroup group)
        {
            return ScriptIn(group.RootPart, group.RootPart.OwnerID, ScriptBaseClass.HAL_PERMISSION_TRANSFER_OWNERSHIP);
        }

        private InventoryItemBase TheObjectItem(UUID avatar)
        {
            InventoryFolderBase objects = SystemFolder(avatar, FolderType.Object);
            return Store.ItemsIn(objects.ID).Single();
        }

        [Test]
        public void TheCallCompilesWithItsSignature()
        {
            Assert.That(Compiles("default { state_entry() { integer r = llTransferOwnership(llGetOwner(), TRANSFER_FLAG_COPY, []); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { llTransferOwnership(llGetOwner(), TRANSFER_FLAG_COPY); } }"), Is.False, "two arguments");
            Assert.That(Compiles("default { state_entry() { string r = llTransferOwnership(llGetOwner(), 0, []); } }"), Is.False, "an integer");
        }

        // ---------------------------------------------------------------- the two modes

        [Test]
        public void ACopyGoesIntoTheObjectsFolderAndTheObjectStaysInTheWorld()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(nextOwner: All);
            LSLSystemAPI api = Allowed(giver);

            var answer = Transfer(api, taker, Copy);

            Assert.That(answer, Is.EqualTo(((object)ScriptBaseClass.TRANSFER_OK, 0)), "the wiki: no forced delay");
            InventoryItemBase item = TheObjectItem(taker);
            Assert.That(item.Name, Is.EqualTo("giver"));
            Assert.That(item.Owner, Is.EqualTo(taker));
            Assert.That(item.InvType, Is.EqualTo((int)InventoryType.Object));
            Assert.That(giver.IsDeleted, Is.False);
            Assert.That(World.GetSceneObjectPart(giver.RootPart.LocalId), Is.Not.Null, "still in the world");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void TheObjectItself_TakenIntoTheInventory_IsGoneFromTheWorld()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            LSLSystemAPI api = Allowed(giver);

            Assert.That(Transfer(api, taker, Take).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK));

            Assert.That(TheObjectItem(taker).Name, Is.EqualTo("giver"));
            Assert.That(World.GetSceneObjectPart(giver.RootPart.LocalId), Is.Null, "gone from the world once the item is stored");
        }

        [Test]
        public void TheItemHasTheNextOwnerPermissionsOfTheObjectAndNoGroupOrEveryoneRights()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing(nextOwner: All & ~(uint)PermissionMask.Modify);
            giver.RootPart.EveryoneMask = (uint)PermissionMask.Copy;
            giver.RootPart.GroupMask = (uint)PermissionMask.Copy;
            LSLSystemAPI api = Allowed(giver);

            Assert.That(Transfer(api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK));

            InventoryItemBase item = TheObjectItem(taker);
            Assert.That(item.CurrentPermissions & (uint)PermissionMask.Modify, Is.Zero, "the next owner's rights, not the giver's");
            Assert.That(item.EveryOnePermissions, Is.Zero);
            Assert.That(item.GroupPermissions, Is.Zero);
        }

        [Test]
        public void ANoCopyObjectCanBeTakenButNotCopied()
        {
            UUID taker = Avatar();
            SceneObjectGroup copying = Thing(objectPerms: NoCopy);
            SceneObjectGroup taking = Thing(objectPerms: NoCopy);

            Assert.That(Transfer(Allowed(copying), taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_PERMS), "the wiki: no-copy with COPY");
            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
            Assert.That(copying.IsDeleted, Is.False);

            Assert.That(Transfer(Allowed(taking), taker, Take).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "it moves, it is not copied");
            Assert.That(World.GetSceneObjectPart(taking.RootPart.LocalId), Is.Null);
        }

        // ---------------------------------------------------------------- the options and the flags

        [TestCase(0)]
        [TestCase(ScriptBaseClass.TRANSFER_FLAG_RESERVED)]
        [TestCase(ScriptBaseClass.TRANSFER_FLAG_TAKE | ScriptBaseClass.TRANSFER_FLAG_COPY)]
        [TestCase(ScriptBaseClass.TRANSFER_FLAG_RESERVED | ScriptBaseClass.TRANSFER_FLAG_COPY)]
        [TestCase(8)]
        [TestCase(-1)]
        [TestCase(int.MinValue)]
        public void AnyFlagsButTakeAloneOrCopyAloneAreBadOptions(int flags)
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            LSLSystemAPI api = Allowed(giver);

            Assert.That(Transfer(api, taker, flags).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_BAD_OPTS), "flags " + flags);

            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
            Assert.That(giver.IsDeleted, Is.False);
        }

        [Test]
        public void AnyOptionIsBadOptionsBecauseNoneIsDefined()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            LSLSystemAPI api = Allowed(giver);

            Assert.That(Transfer(api, taker, Copy, new LSLList(new object[] { 0, "x" })).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_BAD_OPTS));
            Assert.That(Transfer(api, taker, Copy, new LSLList(new object[] { 1 })).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_BAD_OPTS));
            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
        }

        // ---------------------------------------------------------------- who

        [Test]
        public void ATargetThatIsNotAnAvatarOfThisRegionIsNoTarget()
        {
            SceneObjectGroup giver = Thing();
            LSLSystemAPI api = Allowed(giver);
            UUID child = Avatar(child: true);
            UUID bot = Avatar(bot: true);
            UUID away = AvatarElsewhere();

            foreach (object target in new object[] { "not a key", UUID.Zero, UUID.Random(), child, bot, away, giver.RootPart.UUID })
                Assert.That(Transfer(api, target, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_TARGET), "target " + target);

            Assert.That(giver.IsDeleted, Is.False);
        }

        [Test]
        public void AnAttachmentIsNoAttachment()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            giver.RootPart.Shape.State = 1;
            LSLSystemAPI api = Allowed(giver);

            Assert.That(giver.IsAttachment, Is.True, "the setup");
            Assert.That(Transfer(api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_ATTACHMENT));
            Assert.That(Transfer(api, taker, Take).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_ATTACHMENT));
        }

        [Test]
        public void ANoTransferObjectAndAGroupsObjectAndOneWithANoTransferItemInsideAreNoPerms()
        {
            UUID taker = Avatar();
            SceneObjectGroup noTransfer = Thing(objectPerms: NoTransfer);
            UUID group = UUID.Random();
            SceneObjectGroup deeded = Thing(owner: group);
            deeded.RootPart.GroupID = group;
            SceneObjectGroup withHeldItem = Thing();
            Add(withHeldItem, "stuck", current: NoTransfer);

            Assert.That(Transfer(Allowed(noTransfer), taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_PERMS), "the wiki");
            Assert.That(Transfer(Allowed(deeded), taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_PERMS), "a group's object is not an avatar's to give");
            Assert.That(Transfer(Allowed(withHeldItem), taker, Take).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_PERMS), "the wiki: no-trans contents make it untransferable");
            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
            Assert.That(new[] { noTransfer, deeded, withHeldItem }.Any(g => g.IsDeleted), Is.False);
        }

        [Test]
        public void AnObjectThatIsAlreadyBeingTakenCannotBeTakenAgain()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Assert.That(giver.TryClaim(), Is.True, "another taker has it");
            Assert.That(giver.TryClaim(), Is.False, "and only one can");
            LSLSystemAPI api = Allowed(giver);

            Assert.That(Transfer(api, taker, Take).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_PERMS));
            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
        }

        [Test]
        public void TheOwnerCanTakeOrCopyTheirOwnObjectWithTheirOwnPermissionsAndNeedsNoConsent()
        {
            UUID ownerAvatar = Avatar(who: Owner);
            SceneObjectGroup giver = Thing(nextOwner: 0);
            LSLSystemAPI api = ApiFor(giver.RootPart);

            Assert.That(Transfer(api, ownerAvatar, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK));

            Assert.That(TheObjectItem(ownerAvatar).CurrentPermissions & (uint)PermissionMask.Modify, Is.Not.Zero, "to the owner nothing is taken away");
        }

        // ---------------------------------------------------------------- the mute and the throttle

        [Test]
        public void ARecipientWhoMutedTheSenderGetsNothingAndTheAnswerIsTheSame()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Halcyon.Region.Framework.Interfaces.IMuteListModule mutes = Substitute.For<Halcyon.Region.Framework.Interfaces.IMuteListModule>();
            mutes.IsMuted(Owner, taker).Returns(true);
            World.RegisterModuleInterface<Halcyon.Region.Framework.Interfaces.IMuteListModule>(mutes);
            LSLSystemAPI api = Allowed(giver);

            Assert.That(Transfer(api, taker, Take), Is.EqualTo(((object)ScriptBaseClass.TRANSFER_OK, 0)), "the wiki: the sender cannot detect an ignored transfer");

            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
            Assert.That(giver.IsDeleted, Is.False, "and the object is still here");
            Assert.That(World.GetSceneObjectPart(giver.RootPart.LocalId), Is.Not.Null);
        }

        [Test]
        public void TheGiftThrottleIsSharedWithGivingItems()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            Add(giver, "card");
            LSLSystemAPI api = Allowed(giver);

            for (int i = 0; i < GiftRateLimiter.MaxPerTarget; i++)
                Assert.That(Transfer(api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "transfer " + i);

            Assert.That(Transfer(api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_THROTTLE));
            api.llGiveAgentInventory(taker.ToString(), "f", new LSLList(new object[] { "card" }), new LSLList());
            Assert.That(Answer().Value, Is.EqualTo(ScriptBaseClass.TRANSFER_THROTTLE), "one turn for both calls");
            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Has.Count.EqualTo(GiftRateLimiter.MaxPerTarget));
        }

        [Test]
        public void ACallRefusedForItsOwnReasonUsesNoTurn()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            LSLSystemAPI api = Allowed(giver);

            for (int i = 0; i < 50; i++)
            {
                Transfer(api, taker, 0);                 // bad options
                Transfer(api, UUID.Random(), Copy);       // no target
            }

            for (int i = 0; i < GiftRateLimiter.MaxPerTarget; i++)
                Assert.That(Transfer(api, taker, Copy).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "transfer " + i);
        }

        // ---------------------------------------------------------------- when the store fails

        [Test]
        public void AStoreThatCannotBeWrittenLeavesTheObjectWhereItIsAndAnswersNoTarget()
        {
            UUID taker = Avatar();
            SceneObjectGroup giver = Thing();
            LSLSystemAPI api = Allowed(giver);
            Store.FailWrites = true;

            Assert.That(Transfer(api, taker, Take).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_NO_TARGET));

            Store.FailWrites = false;
            Assert.That(World.GetSceneObjectPart(giver.RootPart.LocalId), Is.Not.Null, "a take that could not be stored put the object back");
            Assert.That(giver.IsBeingDerezzed, Is.False, "and can be taken again");
            Assert.That(Store.ItemsIn(SystemFolder(taker, FolderType.Object).ID), Is.Empty);
            Assert.That(Transfer(api, taker, Take).Value, Is.EqualTo(ScriptBaseClass.TRANSFER_OK), "the next try works");
        }
    }
}
