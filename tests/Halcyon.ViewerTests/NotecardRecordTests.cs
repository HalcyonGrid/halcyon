/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Assets;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Halcyon.Framework;
using static Halcyon.IntegrationTests.Viewer.NotecardTestKit;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The record of the items embedded in notecards, through a real region (handoff brief 48 stage 2, ADR inventory/0004): what a save writes, what a
    /// copy reads, and what happens when the record cannot be written or read. The region's real MySQL record is the one under test; a failure is a trigger
    /// or a renamed table in that database.
    /// </summary>
    [TestFixture]
    public class NotecardRecordTests
    {
        private const uint Held = M | C | T | V;

        private static long Count(string sql, params (string Name, object Value)[] parameters)
        {
            return Convert.ToInt64(Scalar(sql, parameters));
        }

        /// <summary>An item of the saver's that passes rule (a), and the block that names it.</summary>
        private static (UUID Item, Embedded Block) Embeddable(ViewerAccount saver, string name)
        {
            return TextureItem(saver, name, Held, Held, M | C | T);
        }

        // ---- the permissions of a copy: the record, never the block ----

        [Test]
        public async Task TheSaverCopiesOutOfTheirOwnNotecardWithTheirOwnMasksAndNoExport()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("held texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("note"), Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                UUID newAsset = await SaveThroughCapability(viewer, notecard, Notecard("See: ", block));
                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a AND item_id = @i AND saver_id = @s AND source = 1",
                    ("@a", newAsset.ToString()), ("@i", texItem.ToString()), ("@s", alice.Id.ToString())), Is.EqualTo(1), "the save wrote the record, keyed by the new asset");
                Assert.That(Count("SELECT COUNT(*) FROM notecard_checked WHERE notecard_asset = @a", ("@a", newAsset.ToString())), Is.EqualTo(1));

                Row copy = await CopyOut(viewer, alice, notecard, texItem, name);

                Assert.That((copy.Base, copy.Current, copy.Next), Is.EqualTo((Held, Held, M | C | T)), "the saver keeps their own masks: " + Describe(copy));
                Assert.That(copy.Base & Export, Is.EqualTo(0u));
                Assert.That(copy.Everyone, Is.EqualTo(0u));
            }
        }

        [Test]
        public async Task AForgedBlockClaimingFullMasksForAnItemHeldCopyTransferGivesNothing()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("no-mod texture");
            (UUID texItem, Embedded block) = TextureItem(alice, name, C | T | V, C | T | V, T | V);
            block.Base = Full; block.Owner_ = Full; block.Next = Full;   // what a modified viewer writes
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("note"), Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                await SaveThroughCapability(viewer, notecard, Notecard("Forged: ", block));

                Assert.That(await RefusedCopy(viewer, alice, notecard, texItem, name), Is.True, "the item does not pass rule (a): kept in the text, not copyable");
            }
        }

        [Test]
        public async Task ARecipientCopiesAnEmbeddedItemWithTheNextOwnerMasksAfterTheSenderDeletedTheOriginal()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string name = Unique("given texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            string noteName = Unique("given note");
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, noteName, Full, Full, Full);

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                await SaveThroughCapability(aliceViewer, notecard, Notecard("A gift: ", block));
                HashSet<UUID> bobBefore = new HashSet<UUID>(Items(bob).Select(i => i.Id));
                aliceViewer.Client.Inventory.GiveItem(notecard, noteName, AssetType.Notecard, bob.Id, false);
                Row bobsNote = await NewItem(bob, bobBefore, noteName);
                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a", ("@a", bobsNote.Asset.ToString())), Is.EqualTo(1), "the notecard kept its asset ID through the give, so the record followed it");

                Scalar("DELETE FROM inventoryitems WHERE inventoryID = @i", ("@i", texItem.ToString()));

                Row copy = await CopyOut(bobViewer, bob, bobsNote.Id, texItem, name);

                Assert.That(copy.Asset, Is.EqualTo(block.Asset));
                Assert.That((copy.Base, copy.Current, copy.Next), Is.EqualTo((M | C | T, M | C | T, M | C | T)), "base and current cut by the next-owner mask: " + Describe(copy));
                Assert.That(copy.Creator, Is.EqualTo(alice.Id), "the stored item's creator");
                Assert.That(copy.Everyone, Is.EqualTo(0u));
            }
        }

        /// <summary>
        /// Transfers are unchanged and pinned (ADR inventory/0004 decision 5): a folder given with the notecard in it makes the recipient's notecard with the same
        /// asset ID, so the record follows it and the recipient copies the embedded item out with next-owner permissions. (A give of the notecard itself is
        /// <c>ARecipientCopiesAnEmbeddedItem...</c>, a copy out of a notecard in the owner's own object is <c>TheOwnerCopies...</c>.) A group notice attachment,
        /// <c>llGiveInventory</c> from an object, a drop into an object that someone else owns and a buy of contents all make an item with the notecard's asset
        /// ID through <c>CheckDeliverGroupItem</c>, <c>MoveTaskInventoryItem</c> and <c>AddInventoryItem</c>, which copy <c>AssetID</c> and never rewrite the
        /// asset: read, not run (they need a group, a script or a second object in the harness).
        /// </summary>
        [Test]
        public async Task AFolderGivenWithTheNotecardInItLetsTheRecipientCopyTheEmbeddedItemOut()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string name = Unique("folder texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            string noteName = Unique("folder note");
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, noteName, Full, Full, Full);

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                await SaveThroughCapability(aliceViewer, notecard, Notecard("In a folder: ", block));
                HashSet<UUID> bobBefore = new HashSet<UUID>(Items(bob).Select(i => i.Id));
                await aliceViewer.Client.Inventory.GiveFolderAsync(FolderOfType(alice, FolderType.Notecard), "Notecards", bob.Id, false);
                Row bobsNote = await NewItem(bob, bobBefore, noteName);

                Row copy = await CopyOut(bobViewer, bob, bobsNote.Id, texItem, name);

                Assert.That((copy.Base, copy.Current), Is.EqualTo((M | C | T, M | C | T)), "next-owner permissions: " + Describe(copy));
            }
        }

        [Test]
        public async Task TwoCopiesOfTheSameItemMakeTwoItems()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("twice texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("note"), Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                await SaveThroughCapability(viewer, notecard, Notecard("Twice: ", block));
                Row one = await CopyOut(viewer, alice, notecard, texItem, name);
                Row two = await CopyOut(viewer, alice, notecard, texItem, name);

                Assert.That(one.Id, Is.Not.EqualTo(two.Id), "each click is a copy");
            }
        }

        [Test]
        public async Task ANotecardEmbeddedInANotecardIsCopiedOutAndItsOwnItemCopiedOutInTurn()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string texName = Unique("nested texture");
            (UUID texItem, Embedded texBlock) = Embeddable(alice, texName);
            string innerName = Unique("inner note");
            UUID inner = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, innerName, Held, Held, M | C | T);
            string outerName = Unique("outer note");
            UUID outer = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, outerName, Full, Full, Full);

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                UUID innerAsset = await SaveThroughCapability(aliceViewer, inner, Notecard("Inside: ", texBlock));
                Embedded innerBlock = new Embedded
                {
                    ItemId = inner, ParentId = FolderOfType(alice, FolderType.Notecard), Asset = innerAsset, Creator = alice.Id, Owner = alice.Id,
                    Type = "notecard", InvType = "notecard", Name = innerName, Base = Held, Owner_ = Held, Next = M | C | T,
                };
                await SaveThroughCapability(aliceViewer, outer, Notecard("Outside: ", innerBlock));

                HashSet<UUID> bobBefore = new HashSet<UUID>(Items(bob).Select(i => i.Id));
                aliceViewer.Client.Inventory.GiveItem(outer, outerName, AssetType.Notecard, bob.Id, false);
                Row bobsOuter = await NewItem(bob, bobBefore, outerName);

                Row copiedInner = await CopyOut(bobViewer, bob, bobsOuter.Id, inner, innerName);
                Assert.That(copiedInner.Asset, Is.EqualTo(innerAsset));
                Row copiedTexture = await CopyOut(bobViewer, bob, copiedInner.Id, texItem, texName);
                Assert.That(copiedTexture.Asset, Is.EqualTo(texBlock.Asset), "the copied notecard's own item, one level per request");
                Assert.That(await RefusedCopy(bobViewer, bob, bobsOuter.Id, texItem, texName), Is.True, "an item of the inner notecard is not reached through the outer one");
            }
        }

        // ---- the bridge: a notecard saved before the record existed ----

        /// <summary>A legacy notecard: the asset is in the store and the item points at it, and nothing was ever recorded for it.</summary>
        private static (UUID Item, UUID Asset) LegacyNotecard(ViewerAccount owner, byte[] bytes, string name)
        {
            AssetBase asset = World.AddAsset(AssetType.Notecard, bytes, name);
            UUID item = Seed(owner, FolderType.Notecard, asset.FullID, AssetType.Notecard, InventoryType.Notecard, name, Full, Full, Full);
            return (item, asset.FullID);
        }

        [Test]
        public async Task ALegacyNotecardBridgesWhenItsCreatorHoldsTheItemAndTheBridgeRowSurvivesTheCreatorDeletingIt()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("legacy texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            (UUID notecard, UUID asset) = LegacyNotecard(alice, Notecard("Old: ", block), Unique("legacy note"));

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Row copy = await CopyOut(viewer, alice, notecard, texItem, name);

                Assert.That(copy.Asset, Is.EqualTo(block.Asset));
                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a AND item_id = @i AND source = 2", ("@a", asset.ToString()), ("@i", texItem.ToString())), Is.EqualTo(1), "the bridge wrote its row");
                Assert.That(Count("SELECT COUNT(*) FROM notecard_checked WHERE notecard_asset = @a", ("@a", asset.ToString())), Is.EqualTo(0), "and the notecard stays legacy for its other items");

                Scalar("DELETE FROM inventoryitems WHERE inventoryID = @i", ("@i", texItem.ToString()));
                Row again = await CopyOut(viewer, alice, notecard, texItem, name);
                Assert.That(again.Id, Is.Not.EqualTo(copy.Id), "later copies use the row, even after the creator deleted the original");
            }
        }

        [Test]
        public async Task ALegacyNotecardWhoseItemItsCreatorDoesNotHoldIsRefused()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount mallory = await World.CreateAccount();
            string name = Unique("someone else's texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);   // Alice's item, named by a notecard Mallory made
            (UUID notecard, UUID asset) = LegacyNotecard(mallory, Notecard("Forged long ago: ", block), Unique("forged legacy note"));

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, mallory))
            {
                Assert.That(await RefusedCopy(viewer, mallory, notecard, texItem, name), Is.True, "refused: no exception for any type");
                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a", ("@a", asset.ToString())), Is.EqualTo(0), "and no row");
            }
        }

        [Test]
        public async Task ALegacyNotecardWhoseAssetIsNotStoredAsANotecardIsRefused()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("disguised legacy texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            AssetBase script = World.AddAsset(AssetType.LSLText, Notecard("Text of a script: ", block), Unique("disguised"));
            UUID notecard = Seed(alice, FolderType.Notecard, script.FullID, AssetType.Notecard, InventoryType.Notecard, Unique("note named a notecard"), Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
                Assert.That(await RefusedCopy(viewer, alice, notecard, texItem, name), Is.True, "an item of notecard type that names a script asset has nothing to copy");
        }

        [Test]
        public async Task ALegacyNotecardIsBridgedAgainstItsCreatorNotAgainstWhoIsCopying()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string name = Unique("creators texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);   // Alice holds it
            AssetBase asset = World.AddAsset(AssetType.Notecard, Notecard("Made by Alice: ", block), Unique("legacy note"));
            UUID bobsNote = Seed(bob, FolderType.Notecard, asset.FullID, AssetType.Notecard, InventoryType.Notecard, Unique("given legacy note"), Full, Full, Full, creator: alice.Id);

            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                Row copy = await CopyOut(bobViewer, bob, bobsNote, texItem, name);

                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a AND item_id = @i AND saver_id = @s AND source = 2", ("@a", asset.FullID.ToString()), ("@i", texItem.ToString()), ("@s", alice.Id.ToString())), Is.EqualTo(1),
                    "the creator, who holds the item, is the saver of the bridge row");
                Assert.That((copy.Base, copy.Current), Is.EqualTo((M | C | T, M | C | T)), "Bob is not the saver, so a give's permissions: " + Describe(copy));
            }
        }

        [Test]
        public async Task ALegacyNotecardWhoseCreatorDoesNotHoldTheItemIsRefusedEvenIfTheOneCopyingDoes()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string name = Unique("copiers texture");
            (UUID texItem, Embedded block) = Embeddable(bob, name);   // Bob holds it; Alice, the creator of the notecard, does not
            AssetBase asset = World.AddAsset(AssetType.Notecard, Notecard("Made by Alice: ", block), Unique("legacy note"));
            UUID bobsNote = Seed(bob, FolderType.Notecard, asset.FullID, AssetType.Notecard, InventoryType.Notecard, Unique("given legacy note"), Full, Full, Full, creator: alice.Id);

            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
                Assert.That(await RefusedCopy(bobViewer, bob, bobsNote, texItem, name), Is.True);
        }

        // ---- what a request may name ----

        [Test]
        public async Task ACopyNamingAnotherAgentsFolderPutsTheItemInTheCopiersOwnFolder()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string name = Unique("folder texture");
            (UUID texItem, Embedded block) = Embeddable(bob, name);
            UUID notecard = Seed(bob, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("note"), Full, Full, Full);
            UUID alicesFolder = FolderOfType(alice, FolderType.Notecard);

            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                await SaveThroughCapability(bobViewer, notecard, Notecard("Folder: ", block));
                OSDMap request = CopyRequest(UUID.Zero, notecard, texItem);
                request["folder-id"] = OSD.FromUUID(alicesFolder);
                HashSet<UUID> before = new HashSet<UUID>(Items(bob).Select(i => i.Id));
                await bobViewer.PostCapability("CopyInventoryFromNotecard", request);
                Row copy = await NewItem(bob, before, name);

                Assert.That(Count("SELECT COUNT(*) FROM inventoryitems WHERE parentFolderID = @f AND inventoryName = @n", ("@f", alicesFolder.ToString()), ("@n", name)), Is.EqualTo(0), "nothing was put in Alice's folder");
                Assert.That(Count("SELECT COUNT(*) FROM inventoryitems WHERE inventoryID = @i AND avatarID = @b", ("@i", copy.Id.ToString()), ("@b", bob.Id.ToString())), Is.EqualTo(1), "the copy is Bob's, in a folder of Bob's");
            }
        }

        [Test]
        public async Task ACopyNamingAnotherAgentsInventoryNotecardIsRefused()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string name = Unique("alices texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            UUID alicesNote = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("alices note"), Full, Full, Full);

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                await SaveThroughCapability(aliceViewer, alicesNote, Notecard("Private: ", block));

                Assert.That(await RefusedCopy(bobViewer, bob, alicesNote, texItem, name), Is.True, "Bob names Alice's item id, which is not in Bob's inventory");
            }
        }

        // ---- failure ----

        [Test]
        public async Task AFailedReadOfTheRecordRefusesTheCopyAndIsNotTakenForLegacy()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("unreadable texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            (UUID notecard, UUID asset) = LegacyNotecard(alice, Notecard("Old: ", block), Unique("legacy note"));   // a bridge would pass

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Scalar("RENAME TABLE notecard_embedded TO notecard_embedded_away");
                try
                {
                    Assert.That(await RefusedCopy(viewer, alice, notecard, texItem, name), Is.True, "the record cannot be read: refused, and never taken as legacy");
                }
                finally
                {
                    Scalar("RENAME TABLE notecard_embedded_away TO notecard_embedded");
                }

                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a", ("@a", asset.ToString())), Is.EqualTo(0), "the bridge was not tried");
                Row copy = await CopyOut(viewer, alice, notecard, texItem, name);
                Assert.That(copy.Asset, Is.EqualTo(block.Asset), "once the record can be read, the copy works");
            }
        }

        [Test]
        public async Task ASaveWhoseRecordCannotBeWrittenIsRefusedAndTheItemKeepsItsOldAsset()
        {
            ViewerAccount alice = await World.CreateAccount();
            (UUID texItem, Embedded block) = Embeddable(alice, Unique("save texture"));
            string noteName = Unique("save note");
            UUID oldAsset = UUID.Random();
            UUID notecard = Seed(alice, FolderType.Notecard, oldAsset, AssetType.Notecard, InventoryType.Notecard, noteName, Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                LlsdResponse ticket = await viewer.PostCapability("UpdateNotecardAgentInventory", new OSDMap { ["item_id"] = OSD.FromUUID(notecard) });
                Uri uploader = new Uri(((OSDMap)ticket.Body)["uploader"].AsString());

                Scalar("DROP TRIGGER IF EXISTS notecard_checked_fail");
                Scalar("CREATE TRIGGER notecard_checked_fail BEFORE INSERT ON notecard_checked FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'a test failure'");
                try
                {
                    using (HttpResponseMessage response = await Http.PostAsync(uploader, new ByteArrayContent(Notecard("Not saved: ", block))))
                    {
                        string answer = await response.Content.ReadAsStringAsync();
                        OSDMap complete = (OSDMap)OSDParser.DeserializeLLSDXml(answer);
                        Assert.That(complete["new_asset"].AsUUID(), Is.EqualTo(UUID.Zero), "an empty update: the viewer is told no asset was made (and is alerted): " + answer);
                    }
                }
                finally
                {
                    Scalar("DROP TRIGGER IF EXISTS notecard_checked_fail");
                }

                Assert.That(Items(alice).Single(i => i.Id == notecard).Asset, Is.EqualTo(oldAsset), "the item keeps its old asset: nothing is half made");
                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE item_id = @i", ("@i", texItem.ToString())), Is.EqualTo(0));
            }
        }

        [Test]
        public async Task AnUploadWhoseRecordCannotBeWrittenIsNotStored()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                byte[] data = Notecard("Never stored");
                UUID transaction = UUID.Random();
                UUID expected = UUID.Combine(transaction, viewer.Client.Self.SecureSessionID);

                Scalar("DROP TRIGGER IF EXISTS notecard_checked_fail");
                Scalar("CREATE TRIGGER notecard_checked_fail BEFORE INSERT ON notecard_checked FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'a test failure'");
                try
                {
                    Task<UUID> upload = viewer.Client.Assets.RequestUploadAsync(AssetType.Notecard, data, false, transaction);
                    await Task.WhenAny(upload, Task.Delay(15000));
                    await Task.Delay(1000);
                }
                finally
                {
                    Scalar("DROP TRIGGER IF EXISTS notecard_checked_fail");
                }

                Assert.That(World.Assets.GetAsset(expected, AssetRequestInfo.InternalRequest()), Is.Null, "the upload was reported failed and the asset was not stored");
            }
        }

        // ---- the paths that are not the capability ----

        [Test]
        public async Task ANotecardSavedTheOldWayIsRecordedAndItsItemIsCopiedOut()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("old way texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("old way note"), Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                IDictionary<string, Uri> caps = await viewer.Capabilities("InventoryAPIv3");
                UUID transaction = await viewer.Client.Assets.RequestUploadAsync(AssetType.Notecard, Notecard("Old way: ", block), false, UUID.Random());
                UUID asset = UUID.Combine(transaction, viewer.Client.Self.SecureSessionID);
                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a AND item_id = @i", ("@a", asset.ToString()), ("@i", texItem.ToString())), Is.EqualTo(1), "recorded at the upload's completion");

                using (HttpRequestMessage patch = new HttpRequestMessage(new HttpMethod("PATCH"), caps["InventoryAPIv3"] + "/item/" + notecard))
                {
                    patch.Content = new StringContent(OSDParser.SerializeLLSDXmlString(new OSDMap { ["hash_id"] = OSD.FromUUID(transaction) }), Encoding.UTF8, "application/llsd+xml");
                    using (HttpResponseMessage response = await Http.SendAsync(patch))
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
                }

                Row copy = await CopyOut(viewer, alice, notecard, texItem, name);
                Assert.That(copy.Asset, Is.EqualTo(block.Asset));
            }
        }

        /// <summary>
        /// A viewer that saves a notecard as a UDP upload and then an AISv3 <c>hash_id</c> update (Firestorm's fallback) makes an update the region never sees: the
        /// inventory service carries the replaced notecard's rows to the new asset (rule (b)). The resident who embedded the item has since deleted their
        /// original, so rule (a) at the upload finds nothing: only the carried row keeps the embedded item copyable after an edit of the text.
        /// </summary>
        [Test]
        public async Task AnEditOfTheTextThroughTheUdpUploadAndTheAisPatchKeepsTheEmbeddedItemCopyable()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("edited texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("edited note"), Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                UUID first = await SaveThroughCapability(viewer, notecard, Notecard("Before: ", block));
                Scalar("DELETE FROM inventoryitems WHERE inventoryID = @i", ("@i", texItem.ToString()));

                IDictionary<string, Uri> caps = await viewer.Capabilities("InventoryAPIv3");
                UUID transaction = await viewer.Client.Assets.RequestUploadAsync(AssetType.Notecard, Notecard("After the edit: ", block), false, UUID.Random());
                UUID second = UUID.Combine(transaction, viewer.Client.Self.SecureSessionID);
                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a", ("@a", second.ToString())), Is.EqualTo(0), "the original is gone: rule (a) at the upload accepted nothing");

                using (HttpRequestMessage patch = new HttpRequestMessage(new HttpMethod("PATCH"), caps["InventoryAPIv3"] + "/item/" + notecard))
                {
                    patch.Content = new StringContent(OSDParser.SerializeLLSDXmlString(new OSDMap { ["hash_id"] = OSD.FromUUID(transaction) }), Encoding.UTF8, "application/llsd+xml");
                    using (HttpResponseMessage response = await Http.SendAsync(patch))
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
                }

                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a AND item_id = @i AND saver_id = @s", ("@a", second.ToString()), ("@i", texItem.ToString()), ("@s", alice.Id.ToString())), Is.EqualTo(1),
                    "the service carried the row of " + first + " to the new asset");

                Row copy = await CopyOut(viewer, alice, notecard, texItem, name);
                Assert.That(copy.Asset, Is.EqualTo(block.Asset), "the embedded item is still copyable after the edit");
            }
        }

        [Test]
        public async Task ATaskNotecardSavedTheOldWayIsRecordedAndOnlyThoseWhoMayReadItCopyOutOfIt()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string name = Unique("task texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                Primitive box = await RezBox(aliceViewer, alice);
                LlsdResponse created = await aliceViewer.PostCapability("CreateTaskInventoryItem", new OSDMap
                {
                    ["object_id"] = OSD.FromUUID(box.ID), ["inventory_type"] = OSD.FromInteger((int)InventoryType.Notecard),
                    ["asset_type"] = OSD.FromInteger((int)AssetType.Notecard), ["sub_type"] = OSD.FromInteger(0), ["name"] = OSD.FromString("Task Note"),
                    ["description"] = OSD.FromString(""), ["params"] = new OSDMap { ["text"] = OSD.FromString("first") },
                    ["permissions"] = new OSDMap { ["base"] = OSD.FromInteger(0x7fffffff), ["owner"] = OSD.FromInteger(0x7fffffff), ["everyone"] = OSD.FromInteger(0), ["group"] = OSD.FromInteger(0), ["next_owner"] = OSD.FromInteger(0x7fffffff) },
                });
                Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, created.Raw);
                OSDMap before = ((OSDArray)((OSDMap)(await TaskContents(aliceViewer, box.ID)).Body)["contents"]).Cast<OSDMap>().Single(i => i["name"].AsString() == "Task Note");
                UUID taskNote = before["item_id"].AsUUID();
                Assert.That(Count("SELECT COUNT(*) FROM notecard_checked WHERE notecard_asset = @a", ("@a", before["asset_id"].AsUUID().ToString())), Is.EqualTo(1), "a notecard made by the capability is recorded as checked");

                UUID transaction = await aliceViewer.Client.Assets.RequestUploadAsync(AssetType.Notecard, Notecard("In the box: ", block), false, UUID.Random());
                UUID expected = UUID.Combine(transaction, aliceViewer.Client.Self.SecureSessionID);
                OSDMap perms = (OSDMap)before["permissions"];
                aliceViewer.Client.Network.SendPacket(new UpdateTaskInventoryPacket
                {
                    AgentData = new UpdateTaskInventoryPacket.AgentDataBlock { AgentID = aliceViewer.Client.Self.AgentID, SessionID = aliceViewer.Client.Self.SessionID },
                    UpdateData = new UpdateTaskInventoryPacket.UpdateDataBlock { LocalID = box.LocalID, Key = 0 },
                    InventoryData = new UpdateTaskInventoryPacket.InventoryDataBlock
                    {
                        ItemID = taskNote, FolderID = box.ID, CreatorID = alice.Id, OwnerID = alice.Id, GroupID = UUID.Zero,
                        BaseMask = (uint)perms["base_mask"].AsInteger(), OwnerMask = (uint)perms["owner_mask"].AsInteger(), GroupMask = 0, EveryoneMask = 0,
                        NextOwnerMask = (uint)perms["next_owner_mask"].AsInteger(), GroupOwned = false, TransactionID = transaction,
                        Type = (sbyte)AssetType.Notecard, InvType = (sbyte)InventoryType.Notecard, Flags = 0, SaleType = 0, SalePrice = 10,
                        Name = Utils.StringToBytes("Task Note"), Description = Utils.StringToBytes(""), CreationDate = 1, CRC = 0,
                    },
                });
                await LoginTests.WaitFor(() => ((OSDArray)((OSDMap)TaskContents(aliceViewer, box.ID).GetAwaiter().GetResult().Body)["contents"]).Cast<OSDMap>().Single(i => i["name"].AsString() == "Task Note")["asset_id"].AsUUID() == expected,
                    "the task notecard to name the uploaded asset", 15);

                Row copy = await CopyOut(aliceViewer, alice, taskNote, texItem, name, box.ID);
                Assert.That(copy.Asset, Is.EqualTo(block.Asset), "the owner copies out of the notecard in their object");
                Assert.That(await RefusedCopy(bobViewer, bob, await TaskItemIdSeenBy(bobViewer, box.ID, "Task Note"), texItem, name, box.ID), Is.True, "a visitor cannot");
            }
        }

        private static async Task<UUID> TaskItemIdSeenBy(ViewerSession viewer, UUID box, string itemName)
        {
            UUID found = UUID.Zero;
            await LoginTests.WaitFor(() =>
            {
                OSDMap entry = ((OSDArray)((OSDMap)TaskContents(viewer, box).GetAwaiter().GetResult().Body)["contents"]).Cast<OSDMap>().FirstOrDefault(i => i["name"].AsString() == itemName);
                if (entry == null)
                    return false;
                found = entry["item_id"].AsUUID();
                return true;
            }, "the notecard in the box", 15);
            return found;
        }

        /// <summary>
        /// <c>NewFileAgentInventory</c> chooses the types from <c>inventory_type</c> and does not know <c>notecard</c>: whatever a viewer says, what it
        /// stores is never a notecard asset, so it is no way past the record.
        /// </summary>
        [Test]
        public async Task NewFileAgentInventoryNeverStoresANotecard()
        {
            ViewerAccount alice = await World.CreateAccount();
            (UUID texItem, Embedded block) = Embeddable(alice, Unique("new file texture"));
            string name = Unique("new file note");

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                LlsdResponse ticket = await viewer.PostCapability("NewFileAgentInventory", new OSDMap
                {
                    ["folder_id"] = OSD.FromUUID(FolderOfType(alice, FolderType.Notecard)), ["asset_type"] = OSD.FromString("notecard"), ["inventory_type"] = OSD.FromString("notecard"),
                    ["name"] = OSD.FromString(name), ["description"] = OSD.FromString(""), ["next_owner_mask"] = OSD.FromInteger((int)Full), ["group_mask"] = OSD.FromInteger(0), ["everyone_mask"] = OSD.FromInteger(0),
                });
                OSDMap body = (OSDMap)ticket.Body;
                if (body["state"].AsString() != "upload")
                    return;   // refused outright: also no way in

                using (HttpResponseMessage response = await Http.PostAsync(new Uri(body["uploader"].AsString()), new ByteArrayContent(Notecard("Via new file: ", block))))
                    await response.Content.ReadAsStringAsync();
                await Task.Delay(1500);

                Row stored = Items(alice).FirstOrDefault(i => i.Name == name);
                if (stored == null)
                    return;
                AssetBase asset = World.Assets.GetAsset(stored.Asset, AssetRequestInfo.InternalRequest());
                Assert.That(asset?.Type, Is.Not.EqualTo((sbyte)AssetType.Notecard), "never a notecard asset");
            }
        }

        // ---- smaller defects (stage 4) ----

        /// <summary>
        /// A new notecard made with no transaction (the viewer's "New Notecard" over UDP, <c>CreateInventoryItem</c>) got a one-byte asset, which is not a notecard
        /// at all: the viewer coped, the region's own readers (the check, the bridge) did not parse it. It is an empty notecard now, and is recorded as checked.
        /// </summary>
        [Test]
        public async Task ANewNotecardMadeWithNoTransactionIsAnEmptyNotecardNotOneByte()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("new notecard");

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                HashSet<UUID> before = new HashSet<UUID>(Items(alice).Select(i => i.Id));
                viewer.Client.Network.SendPacket(new CreateInventoryItemPacket
                {
                    AgentData = new CreateInventoryItemPacket.AgentDataBlock { AgentID = viewer.Client.Self.AgentID, SessionID = viewer.Client.Self.SessionID },
                    InventoryBlock = new CreateInventoryItemPacket.InventoryBlockBlock
                    {
                        CallbackID = 7, FolderID = FolderOfType(alice, FolderType.Notecard), TransactionID = UUID.Zero, NextOwnerMask = Full,
                        Type = (sbyte)AssetType.Notecard, InvType = (sbyte)InventoryType.Notecard, WearableType = 0,
                        Name = Utils.StringToBytes(name), Description = Utils.StringToBytes(""),
                    },
                });
                Row made = await NewItem(alice, before, name);

                AssetBase asset = World.Assets.GetAsset(made.Asset, AssetRequestInfo.InternalRequest());
                Assert.That(asset, Is.Not.Null);
                Assert.That(asset.Type, Is.EqualTo((sbyte)AssetType.Notecard));
                Assert.That(asset.Data.Length, Is.GreaterThan(1), "more than the one byte it was");
                AssetNotecard read = new AssetNotecard(made.Asset, asset.Data);
                Assert.That(read.Decode(), Is.True, "a notecard the viewer and the region both parse");
                Assert.That(read.BodyText ?? "", Is.Empty);
                Assert.That(read.EmbeddedItems?.Count ?? 0, Is.EqualTo(0));
                Assert.That(Count("SELECT COUNT(*) FROM notecard_checked WHERE notecard_asset = @a", ("@a", made.Asset.ToString())), Is.EqualTo(1), "recorded as checked, with nothing");
            }
        }

        // ---- the UDP path, kept (Firestorm has a UDP fallback) ----

        /// <summary>
        /// A viewer that does not use the capabilities (the Linden viewer does only when it is offered both <c>UpdateNotecardAgentInventory</c> and
        /// <c>UpdateNotecardTaskInventory</c>, which the region now does; Firestorm keeps a UDP fallback) saves a notecard as a UDP upload then the item update naming the
        /// transaction (AISv3 <c>hash_id</c>), and the notecard survives a relog.
        /// </summary>
        [Test]
        public async Task ANotecardSavedTheUdpWayStillSurvivesARelogNowThatTheCapabilitiesAreOffered()
        {
            ViewerAccount alice = await World.CreateAccount();
            string noteName = Unique("udp save");
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, noteName, Full, Full, Full);
            byte[] data = Notecard("Saved the UDP way");
            UUID expected;

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                IDictionary<string, Uri> caps = await viewer.Capabilities("UpdateNotecardAgentInventory", "UpdateNotecardTaskInventory", "InventoryAPIv3");
                Assert.That(caps.ContainsKey("UpdateNotecardTaskInventory"), Is.True, "offered: a Linden viewer would use the capabilities; this test is the viewer that does not");

                UUID transaction = await viewer.Client.Assets.RequestUploadAsync(AssetType.Notecard, data, false, UUID.Random());
                expected = UUID.Combine(transaction, viewer.Client.Self.SecureSessionID);
                using (HttpRequestMessage patch = new HttpRequestMessage(new HttpMethod("PATCH"), caps["InventoryAPIv3"] + "/item/" + notecard))
                {
                    patch.Content = new StringContent(OSDParser.SerializeLLSDXmlString(new OSDMap { ["hash_id"] = OSD.FromUUID(transaction) }), Encoding.UTF8, "application/llsd+xml");
                    using (HttpResponseMessage response = await Http.SendAsync(patch))
                        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
                }
            }

            Assert.That(Items(alice).Single(i => i.Id == notecard).Asset, Is.EqualTo(expected), "the item names the upload");
            await using (ViewerSession again = await ViewerSession.LogIn(World, alice))
            {
                (int status, int size) = await FetchInventoryAsset(again, alice.Id, UUID.Zero, notecard, expected, AssetType.Notecard);
                Assert.That(status, Is.EqualTo(0), "the notecard after a new login (-2 is the viewer's 'missing from database')");
                Assert.That(size, Is.EqualTo(data.Length));
            }
        }
    }
}
