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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Packets;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Halcyon.Framework;
using static Halcyon.IntegrationTests.Viewer.NotecardTestKit;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// <c>CopyInventoryFromNotecard</c> (handoff brief 48, stage 1; GitHub #110): who may copy an item out of a notecard, and what it is
    /// refused for. Each of these was red against the code before stage 1. The permissions of a copy, the record and the bridge are in
    /// <c>NotecardRecordTests</c>: stage 2 reads the record, never the block, so a test of the block's masks is not here.
    /// </summary>
    [TestFixture]
    public class NotecardEmbeddedItemTests
    {
        /// <summary>
        /// Security. <c>CanCopyObjectInventory</c> answers true for everyone, and the copy read the notecard's asset without asking whether
        /// the agent may read the notecard. A visitor learns the notecard's item ID from the object's contents (<c>RequestTaskInventory</c>
        /// tells any viewer the item IDs) and copied its embedded item out of another resident's object, with full permissions.
        /// </summary>
        [Test]
        public async Task AVisitorCannotCopyAnEmbeddedItemOutOfANotecardInSomeoneElsesObject()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();
            string texName = Unique("vendor texture");
            (UUID texItem, Embedded record) = TextureItem(alice, texName, Full, Full, Full);
            string noteName = Unique("vendor note");
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, noteName, Full, Full, Full);

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                await SaveThroughCapability(aliceViewer, notecard, Notecard("For buyers: ", record));
                Primitive box = await RezBox(aliceViewer, alice);
                DropIntoContents(aliceViewer, box, alice, notecard, noteName);

                UUID taskNotecard = await TaskItemIdAsSeenBy(bobViewer, box.ID, noteName);

                HashSet<UUID> before = new HashSet<UUID>(Items(bob).Select(i => i.Id));
                LlsdResponse copied = await bobViewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(box.ID, taskNotecard, texItem));
                await Task.Delay(3000);
                Row taken = Items(bob).FirstOrDefault(i => !before.Contains(i.Id) && i.Name == texName);
                TestContext.Out.WriteLine("copy status " + copied.Status + "; Bob got: " + (taken == null ? "nothing" : Describe(taken)));
                Assert.That(taken, Is.Null, "Bob cannot read the notecard in Alice's object, so he cannot copy what it embeds: " + (taken == null ? "" : Describe(taken)));
                Assert.That(copied.Status, Is.EqualTo(HttpStatusCode.NotFound), "a refusal is the capability's 404");
            }
        }

        /// <summary>
        /// The same visitor with an item ID that is not in the object at all: refused without an exception in the region's log (the
        /// handler dereferenced the item it had just looked up).
        /// </summary>
        [Test]
        public async Task AnUnknownTaskItemIsRefusedWithoutAnExceptionInTheLog()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive box = await RezBox(viewer, alice);
                int before = Regex.Matches(World.Logs(), "NullReferenceException").Count;

                LlsdResponse copied = await viewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(box.ID, UUID.Random(), UUID.Random()));
                await Task.Delay(1500);

                Assert.That(copied.Status, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That(Regex.Matches(World.Logs(), "NullReferenceException").Count, Is.LessThanOrEqualTo(before), "the refusal threw inside the handler");
            }
        }

        /// <summary>
        /// Protocol. The viewer sends <c>callback-id</c> and waits for the created item with that ID to run what it registered: open the
        /// copied notecard, show the copied landmark. The region sent the item with callback 0.
        /// </summary>
        [Test]
        public async Task TheCopysCreateUpdateCarriesTheViewersCallbackId()
        {
            ViewerAccount alice = await World.CreateAccount();
            (UUID texItem, Embedded record) = TextureItem(alice, Unique("callback texture"), Full, Full, Full);
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("note"), Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                ConcurrentQueue<uint> callbacks = new ConcurrentQueue<uint>();
                viewer.Client.Network.RegisterCallback(PacketType.UpdateCreateInventoryItem, (s, e) =>
                {
                    foreach (UpdateCreateInventoryItemPacket.InventoryDataBlock block in ((UpdateCreateInventoryItemPacket)e.Packet).InventoryData)
                        if (block.AssetID == record.Asset)
                            callbacks.Enqueue(block.CallbackID);
                });

                await SaveThroughCapability(viewer, notecard, Notecard("Click: ", record));
                await viewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(UUID.Zero, notecard, texItem, 4242));
                await Halcyon.IntegrationTests.Viewer.LoginTests.WaitFor(() => !callbacks.IsEmpty, "the created item to reach the viewer", 15);
                Assert.That(callbacks.First(), Is.EqualTo(4242u), "the viewer's callback never runs");
            }
        }

        /// <summary>
        /// A notecard is what <c>notecard-id</c> names: the ID of a texture item whose asset happens to hold notecard text is refused (the
        /// handler took any item of the agent's, and decoded its asset whatever it was).
        /// </summary>
        [Test]
        public async Task ATextureItemsIdAsTheNotecardIsRefused()
        {
            ViewerAccount alice = await World.CreateAccount();
            string texName = Unique("embedded in a texture");
            (UUID texItem, Embedded record) = TextureItem(alice, texName, Full, Full, Full);
            AssetBase disguised = World.AddAsset(AssetType.Texture, Notecard("not a notecard", record), Unique("disguised"));
            UUID notTheNotecard = Seed(alice, FolderType.Texture, disguised.FullID, AssetType.Texture, InventoryType.Texture, Unique("disguised item"), Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                HashSet<UUID> before = new HashSet<UUID>(Items(alice).Select(i => i.Id));
                LlsdResponse copied = await viewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(UUID.Zero, notTheNotecard, texItem));
                await Task.Delay(2000);
                Row taken = Items(alice).FirstOrDefault(i => !before.Contains(i.Id) && i.Name == texName);
                Assert.That(taken, Is.Null, "a texture item is not a notecard: " + (taken == null ? "" : Describe(taken)));
                Assert.That(copied.Status, Is.EqualTo(HttpStatusCode.NotFound));
            }
        }

        /// <summary>The owner of the object may read the notecard in it: the copy out of it works, and carries the callback.</summary>
        [Test]
        public async Task TheOwnerCopiesAnEmbeddedItemOutOfANotecardInTheirOwnObject()
        {
            ViewerAccount alice = await World.CreateAccount();
            string texName = Unique("boxed texture");
            (UUID texItem, Embedded record) = TextureItem(alice, texName, Full, Full, Full);
            string noteName = Unique("boxed note");
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, noteName, Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                await SaveThroughCapability(viewer, notecard, Notecard("In a box: ", record));
                Primitive box = await RezBox(viewer, alice);
                DropIntoContents(viewer, box, alice, notecard, noteName);
                UUID taskNotecard = await TaskItemIdAsSeenBy(viewer, box.ID, noteName);

                HashSet<UUID> before = new HashSet<UUID>(Items(alice).Select(i => i.Id));
                LlsdResponse copied = await viewer.PostCapability("CopyInventoryFromNotecard", CopyRequest(box.ID, taskNotecard, texItem));
                Row copy = await NewItem(alice, before, texName);
                Assert.That(copied.Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(copy.Asset, Is.EqualTo(record.Asset));
            }
        }

        private static async Task<UUID> TaskItemIdAsSeenBy(ViewerSession viewer, UUID box, string itemName)
        {
            UUID found = UUID.Zero;
            await Halcyon.IntegrationTests.Viewer.LoginTests.WaitFor(() =>
            {
                LlsdResponse contents = TaskContents(viewer, box).GetAwaiter().GetResult();
                OSDMap entry = ((OSDArray)((OSDMap)contents.Body)["contents"]).Cast<OSDMap>().FirstOrDefault(i => i["name"].AsString() == itemName);
                if (entry == null)
                    return false;
                found = entry["item_id"].AsUUID();
                return true;
            }, "the notecard in Alice's box, as the viewer sees the contents", 15);
            return found;
        }
    }
}
