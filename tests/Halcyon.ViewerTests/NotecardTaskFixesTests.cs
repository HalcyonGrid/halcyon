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
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Halcyon.Framework;
using static Halcyon.IntegrationTests.Viewer.NotecardTestKit;
using static Halcyon.IntegrationTests.Viewer.GroupTestKit;
using static Halcyon.IntegrationTests.Viewer.NotecardTaskCapabilityTests;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The fixes the security review of brief 48 stage 3 asked for, in the paths beside the new capability: what a task item's asset transfer will serve, and the
    /// UDP update of a task notecard. Each was red before its fix.
    /// </summary>
    [TestFixture]
    public class NotecardTaskFixesTests
    {
        // ---- 1: the transfer of a task item's asset serves that item's asset and no other ----

        /// <summary>
        /// Mallory may edit a notecard in his own box, and a task script or notecard was served on that alone: the asset ID he named was never compared with the item's,
        /// so he could read any asset by ID (a no-mod script, a no-copy notecard, the asset behind an embedded item). Now only the item's own asset.
        /// </summary>
        [Test]
        public async Task AnEditorOfATaskItemCannotReadAnotherAssetThroughIt()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount mallory = await World.CreateAccount();
            UUID aliceNote = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("alices secret"), Full, Full, Full);
            byte[] secret = Notecard("Alice's secret text");

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession malloryViewer = await ViewerSession.LogIn(World, mallory))
            {
                UUID secretAsset = await SaveThroughCapability(aliceViewer, aliceNote, secret);
                Primitive box = await RezBox(malloryViewer, mallory);
                UUID ownNote = await CreateTaskNotecard(malloryViewer, box.ID, Unique("mallorys note"));
                UUID ownScript = await CreateTaskScript(malloryViewer, box.ID, Unique("mallorys script"));
                UUID ownNoteAsset = await TaskAsset(malloryViewer, box.ID, ownNote);
                UUID ownScriptAsset = await TaskAsset(malloryViewer, box.ID, ownScript);

                (int control, int size) = await FetchInventoryAsset(malloryViewer, mallory.Id, box.ID, ownNote, ownNoteAsset, AssetType.Notecard);
                Assert.That(control, Is.EqualTo(0), "his own notecard's own asset is served (control)");
                Assert.That(size, Is.GreaterThan(0));
                Assert.That((await FetchInventoryAsset(malloryViewer, mallory.Id, box.ID, ownScript, ownScriptAsset, AssetType.LSLText)).Status, Is.EqualTo(0), "and his script's (control)");

                Assert.That((await FetchInventoryAsset(malloryViewer, mallory.Id, box.ID, ownNote, secretAsset, AssetType.Notecard)).Status, Is.Not.EqualTo(0), "another asset by his notecard item");
                Assert.That((await FetchInventoryAsset(malloryViewer, mallory.Id, box.ID, ownScript, secretAsset, AssetType.Notecard)).Status, Is.Not.EqualTo(0), "another asset by his script item");
            }
        }

        /// <summary>
        /// A member of the group that owns an object edits its items, but <c>RequestTaskInventory</c> tells only the item's owner its asset ID, so the viewer asks for the
        /// asset with a zero ID (it had no way to open a group's notecard). The region answers with the item's own asset, for an editor only.
        /// </summary>
        [Test]
        public async Task AGroupEditorOfAGroupOwnedItemOpensItWithTheZeroAssetIdTheViewerHas()
        {
            await using (Resident alice = await NewResident("Alice", false))
            await using (Resident bob = await NewResident("Bob", false))
            await using (Resident carol = await NewResident("Carol", false))
            {
                UUID group = await CreateGroup(alice);
                await JoinThroughInvitation(alice, bob, group);
                (Primitive box, UUID note) = await GroupObject(alice, group, deed: true, groupMask: PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Move, member: bob);

                (int status, int size) = await FetchInventoryAsset(bob.Session, group, box.ID, note, UUID.Zero, AssetType.Notecard);
                Assert.That(status, Is.EqualTo(0), "the editor gets the notecard though the viewer was told no asset ID");
                Assert.That(size, Is.GreaterThan(0));

                Assert.That((await FetchInventoryAsset(carol.Session, group, box.ID, note, UUID.Zero, AssetType.Notecard)).Status, Is.Not.EqualTo(0), "a stranger gets nothing for a zero ID either");
            }
        }

        // ---- 2: the UDP update of a task item is no weaker than the capability ----

        private static async Task<UUID> UdpUpload(ViewerSession viewer, AssetType type, byte[] data)
        {
            UUID transaction = await viewer.Client.Assets.RequestUploadAsync(type, data, false, UUID.Random());
            return transaction;
        }

        /// <summary>
        /// The UDP update of a task item asked only whether the agent may edit the object's contents, so an item the agent may not edit (here one that lost modify
        /// when the object was deeded to a group, the member being allowed into the object) had its asset replaced over UDP while the capability refused. Now the
        /// same test, <c>CanEditNotecard</c>, and nothing of the refused update is applied. The notecard the member may edit still takes the update (the viewers that
        /// keep the UDP path). A group's member is not told the item's asset ID, so the effect is read as the notecard that is served (the editable one) and as the
        /// object's inventory serial, which any applied update moves (the other).
        /// </summary>
        [Test]
        public async Task AUdpUpdateOfATaskNotecardTheAgentMayNotEditIsRefusedAsTheCapabilityDoes()
        {
            await using (Resident alice = await NewResident("Alice", false))
            {
                UUID group = await CreateGroup(alice);
                ViewerSession viewer = alice.Session;
                Primitive box = await RezBox(viewer, alice.Account);
                Simulator sim = viewer.Client.Network.CurrentSim;
                UUID editable = await CreateTaskNotecard(viewer, box.ID, Unique("editable note"), groupMask: (uint)(PermissionMask.Modify | PermissionMask.Copy));
                UUID noModify = await CreateTaskNotecard(viewer, box.ID, Unique("no-modify note"), nextOwner: (uint)(PermissionMask.Copy | PermissionMask.Transfer | PermissionMask.Move), groupMask: (uint)(PermissionMask.Modify | PermissionMask.Copy));
                viewer.Client.Objects.SetObjectsGroup(sim, new List<uint> { box.LocalID }, group);
                await Fresh(viewer, box.LocalID, p => p.GroupID == group, "the object set to the group");
                viewer.Client.Objects.SetPermissions(sim, new List<uint> { box.LocalID }, PermissionWho.Group, PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Move, true);
                await Fresh(viewer, box.LocalID, p => (p.Permissions.GroupMask & PermissionMask.Modify) != 0, "the group's permissions on the object");
                viewer.Client.Objects.DeedObject(sim, box.LocalID, group);
                await Fresh(viewer, box.LocalID, p => p.OwnerID != alice.Id, "the object deeded to the group");

                OSDMap noModifyEntry = await TaskEntry(viewer, box.ID, noModify);
                Assert.That(((OSDMap)noModifyEntry["permissions"])["owner_mask"].AsInteger() & (int)PermissionMask.Modify, Is.EqualTo(0), "the deed took modify off this notecard");
                Assert.That(Completed(await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", box.ID, noModify, Notecard("capability"))), Is.False, "the capability refuses it");

                byte[] editableText = Notecard("a longer text for the editable one");
                SendTaskItemUpdate(viewer, box, await TaskEntry(viewer, box.ID, editable), await UdpUpload(viewer, AssetType.Notecard, editableText), AssetType.Notecard, InventoryType.Notecard);
                await Task.Delay(3000);
                Assert.That(await ServedSize(viewer, group, box.ID, editable), Is.EqualTo(editableText.Length), "the editable notecard takes the UDP update (control)");

                int serial = await InventorySerial(viewer, box.ID);
                SendTaskItemUpdate(viewer, box, noModifyEntry, await UdpUpload(viewer, AssetType.Notecard, Notecard("a different text for the other")), AssetType.Notecard, InventoryType.Notecard);
                await Task.Delay(3000);
                Assert.That(await InventorySerial(viewer, box.ID), Is.EqualTo(serial), "the UDP update of the item the agent may not edit is refused as the capability is");
            }
        }

        private static async Task<int> ServedSize(ViewerSession viewer, UUID owner, UUID box, UUID item)
        {
            return (await FetchInventoryAsset(viewer, owner, box, item, UUID.Zero, AssetType.Notecard)).Size;
        }

        private static async Task<int> InventorySerial(ViewerSession viewer, UUID box)
        {
            return ((OSDMap)(await TaskContents(viewer, box)).Body)["inventory_serial"].AsInteger();
        }

        // ---- 3: a refused save through the agent capability is an error, not a completed save ----

        /// <summary>
        /// A save the region refuses (the notecard is not modifiable) was answered <c>complete</c> with a zero asset, which a viewer takes for a notecard that was saved.
        /// It is <c>state: error</c>, as the task capability answers, and the item keeps its asset.
        /// </summary>
        [Test]
        public async Task ARefusedSaveThroughTheAgentCapabilityIsAnErrorNotACompletedSave()
        {
            ViewerAccount alice = await World.CreateAccount();
            UUID asset = UUID.Random();
            uint noModify = C | T | V;
            UUID locked = Seed(alice, FolderType.Notecard, asset, AssetType.Notecard, InventoryType.Notecard, Unique("locked note"), Full, noModify, noModify);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                OSDMap answer = await UploadThroughAgentCapability(viewer, locked, Notecard("not saved"));

                Assert.That(answer["state"].AsString(), Is.EqualTo("error"), answer.ToString());
                Assert.That(Completed(answer), Is.False);
                Assert.That(Items(alice).Single(i => i.Id == locked).Asset, Is.EqualTo(asset), "the item keeps its asset");
            }
        }

        // ---- 4: a group's member edits an item the group was given modify and copy on ----

        /// <summary>
        /// <c>CanEditNotecard</c>'s group branch looked at the member, the object's group mask and the item's own permissions, but never at the item's <b>group</b>
        /// permissions: an item its owner never shared with the group (group mask none) was open to every member of the group the object is set to. The item's group
        /// mask must carry modify and copy. The shared item beside it is the control. Both cases: an object only set to the group, and one deeded to it.
        /// </summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task AGroupMemberMayNotEditAnItemTheGroupWasNotGivenModifyAndCopyOn(bool deeded)
        {
            await using (Resident alice = await NewResident("Alice", false))
            await using (Resident bob = await NewResident("Bob", false))
            {
                UUID group = await CreateGroup(alice);
                await JoinThroughInvitation(alice, bob, group);
                ViewerSession viewer = alice.Session;
                Primitive box = await RezBox(viewer, alice.Account);
                Simulator sim = viewer.Client.Network.CurrentSim;
                UUID shared = await CreateTaskNotecard(viewer, box.ID, Unique("shared note"), groupMask: (uint)(PermissionMask.Modify | PermissionMask.Copy));
                UUID modifyOnly = await CreateTaskNotecard(viewer, box.ID, Unique("modify-only note"), groupMask: (uint)PermissionMask.Modify);
                UUID privateNote = await CreateTaskNotecard(viewer, box.ID, Unique("private note"));
                viewer.Client.Objects.SetObjectsGroup(sim, new List<uint> { box.LocalID }, group);
                await Fresh(viewer, box.LocalID, p => p.GroupID == group, "the object set to the group");
                viewer.Client.Objects.SetPermissions(sim, new List<uint> { box.LocalID }, PermissionWho.Group, PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Move, true);
                await MemberSees(bob.Session, box.LocalID, PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Move, "Bob's view of the object to show the group's permissions");
                if (deeded)
                {
                    viewer.Client.Objects.DeedObject(sim, box.LocalID, group);
                    await Fresh(viewer, box.LocalID, p => p.OwnerID != alice.Id, "the object deeded to the group");
                }

                Assert.That(Completed(await UploadThroughTaskCapability(bob.Session, "UpdateNotecardTaskInventory", box.ID, shared, Notecard("shared"))), Is.True, "control: the item the group may modify and copy");
                Assert.That(Completed(await UploadThroughTaskCapability(bob.Session, "UpdateNotecardTaskInventory", box.ID, modifyOnly, Notecard("modify only"))), Is.False, "modify without copy is not enough");
                Assert.That(Completed(await UploadThroughTaskCapability(bob.Session, "UpdateNotecardTaskInventory", box.ID, privateNote, Notecard("private"))), Is.False, "an item never shared with the group stays private");
            }
        }

        // ---- 5: what the new capability's tests did not yet pin ----

        /// <summary>
        /// The permission test runs again when the bytes arrive: Bob takes a ticket while the item is shared with the group, then its owner stops sharing it, and the
        /// upload is refused, nothing is stored and nothing is recorded for Bob. (Without the second check the ticket would be a standing permission.)
        /// </summary>
        [Test]
        public async Task APermissionTakenAwayBetweenTheTicketAndTheUploadRefusesTheUpload()
        {
            await using (Resident alice = await NewResident("Alice", false))
            await using (Resident bob = await NewResident("Bob", false))
            {
                UUID group = await CreateGroup(alice);
                await JoinThroughInvitation(alice, bob, group);
                (Primitive box, UUID note) = await GroupObject(alice, group, deed: false, groupMask: PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Move, member: bob);

                LlsdResponse ticket = await bob.Session.PostCapability("UpdateNotecardTaskInventory", new OSDMap { ["task_id"] = OSD.FromUUID(box.ID), ["item_id"] = OSD.FromUUID(note) });
                string uploader = ((OSDMap)ticket.Body)["uploader"].AsString();
                Assert.That(((OSDMap)ticket.Body)["state"].AsString(), Is.EqualTo("upload"), "control: Bob may edit it when he asks");

                SendTaskItemUpdate(alice.Session, box, await TaskEntry(alice.Session, box.ID, note), UUID.Zero, AssetType.Notecard, InventoryType.Notecard, groupMask: 0);
                await LoginTests.WaitFor(() => ((OSDMap)TaskEntry(alice.Session, box.ID, note).GetAwaiter().GetResult()["permissions"])["group_mask"].AsInteger() == 0, "the item to stop being shared", 15);

                using (HttpResponseMessage response = await Http.PostAsync(new Uri(uploader), new ByteArrayContent(Notecard("Bob, too late"))))
                {
                    OSDMap answer = (OSDMap)OSDParser.DeserializeLLSDXml(await response.Content.ReadAsStringAsync());
                    Assert.That(answer["state"].AsString(), Is.EqualTo("error"), answer.ToString());
                    Assert.That(answer.ContainsKey("new_asset"), Is.False);
                }
                Assert.That(Count("SELECT COUNT(*) FROM notecard_checked WHERE saver_id = @s", ("@s", bob.Id.ToString())), Is.EqualTo(0), "nothing was checked or recorded for the refused upload");
            }
        }

        /// <summary>An item is in one prim: another object, and the root of a linked object whose child holds the item, do not find it; the child that holds it does.</summary>
        [Test]
        public async Task AnItemIsOnlyFoundInThePrimThatHoldsIt()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive first = await RezBox(viewer, alice);
                Primitive second = await RezBox(viewer, alice);
                Assert.That(second.ID, Is.Not.EqualTo(first.ID), "two boxes, not one box told about twice");
                UUID note = await CreateTaskNotecard(viewer, first.ID, Unique("in the first"));
                Assert.That(Completed(await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", second.ID, note, Notecard("the other box"))), Is.False, "another object");

                viewer.Client.Objects.LinkPrims(viewer.Client.Network.CurrentSim, new List<uint> { second.LocalID, first.LocalID });   // the last is the root
                await Task.Delay(3000);
                UUID inChild = await CreateTaskNotecard(viewer, second.ID, Unique("in the child"));
                Assert.That(Completed(await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", first.ID, inChild, Notecard("asked of the root"))), Is.False, "the root of the object does not hold the child's item");
                Assert.That(Completed(await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", second.ID, inChild, Notecard("asked of the child"))), Is.True, "the prim that holds it does");
            }
        }

        /// <summary>
        /// The type check has two halves, the asset type and the inventory type: an item whose type says notecard and whose inventory type says something else, and
        /// the reverse, are not saved by the notecard capability. Such an item cannot be made through the capabilities: this one is dropped into the object from an
        /// inventory item that was seeded with the mismatch.
        /// </summary>
        [TestCase(AssetType.Notecard, InventoryType.Texture)]
        [TestCase(AssetType.Texture, InventoryType.Notecard)]
        public async Task AnItemWhoseTypeAndInventoryTypeDisagreeIsNotSavedByTheNotecardCapability(AssetType type, InventoryType invType)
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("odd item");
            UUID asset = UUID.Random();
            UUID item = Seed(alice, FolderType.Notecard, asset, type, invType, name, Full, Full, Full);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive box = await RezBox(viewer, alice);
                DropIntoContents(viewer, box, alice, item, name);
                UUID inObject = UUID.Zero;
                await LoginTests.WaitFor(() =>
                {
                    OSDMap entry = ((OSDArray)((OSDMap)TaskContents(viewer, box.ID).GetAwaiter().GetResult().Body)["contents"]).Cast<OSDMap>().FirstOrDefault(i => i["name"].AsString() == name);
                    if (entry == null)
                        return false;
                    inObject = entry["item_id"].AsUUID();
                    return true;
                }, "the odd item in the box", 15);

                OSDMap answer = await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", box.ID, inObject, Notecard("not for this item"));

                Assert.That(Completed(answer), Is.False, answer.ToString());
                Assert.That(Count("SELECT COUNT(*) FROM notecard_checked WHERE saver_id = @s", ("@s", alice.Id.ToString())), Is.EqualTo(0), "nothing was checked or recorded");
            }
        }

        /// <summary>An upload stored as one type is not made the asset of an item of another: a script upload for a notecard item and a notecard upload for a script item.</summary>
        [Test]
        public async Task AnUploadOfAnotherTypeIsNotMadeATaskItemsAssetOverUdp()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive box = await RezBox(viewer, alice);
                UUID note = await CreateTaskNotecard(viewer, box.ID, Unique("typed note"));
                UUID script = await CreateTaskScript(viewer, box.ID, Unique("typed script"));
                OSDMap noteEntry = await TaskEntry(viewer, box.ID, note);
                OSDMap scriptEntry = await TaskEntry(viewer, box.ID, script);
                UUID noteBefore = noteEntry["asset_id"].AsUUID();
                UUID scriptBefore = scriptEntry["asset_id"].AsUUID();

                UUID asScript = await UdpUpload(viewer, AssetType.LSLText, Encoding.UTF8.GetBytes("default { state_entry() { } }"));
                SendTaskItemUpdate(viewer, box, noteEntry, asScript, AssetType.Notecard, InventoryType.Notecard);
                UUID asNotecard = await UdpUpload(viewer, AssetType.Notecard, Notecard("a notecard"));
                SendTaskItemUpdate(viewer, box, scriptEntry, asNotecard, AssetType.LSLText, InventoryType.LSL);

                Assert.That(await TaskAssetAfterChange(viewer, box.ID, note, noteBefore), Is.EqualTo(noteBefore), "a script upload does not become a notecard item's asset");
                Assert.That(await TaskAssetAfterChange(viewer, box.ID, script, scriptBefore), Is.EqualTo(scriptBefore), "a notecard upload does not become a script item's asset");
            }
        }
    }
}
