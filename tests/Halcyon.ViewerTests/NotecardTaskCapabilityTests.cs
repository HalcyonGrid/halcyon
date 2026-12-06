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
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Framework;
using static Halcyon.IntegrationTests.Viewer.NotecardTestKit;
using static Halcyon.IntegrationTests.Viewer.GroupTestKit;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// <c>UpdateNotecardTaskInventory</c> (handoff brief 48 stage 3): the capability that lets a Linden-derived viewer save a notecard in an object without the
    /// UDP path (it uses the capabilities only when it is offered this one as well as <c>UpdateNotecardAgentInventory</c>), and the refusals around it. Every
    /// test of the new capability was red before the capability existed.
    /// </summary>
    [TestFixture]
    public class NotecardTaskCapabilityTests
    {
        private const uint Held = M | C | T | V;

        internal static long Count(string sql, params (string Name, object Value)[] parameters)
        {
            return Convert.ToInt64(Scalar(sql, parameters));
        }

        internal static (UUID Item, Embedded Block) Embeddable(ViewerAccount saver, string name)
        {
            return TextureItem(saver, name, Held, Held, M | C | T);
        }

        [Test]
        public async Task BothNotecardCapabilitiesAreOffered()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                IDictionary<string, Uri> caps = await viewer.Capabilities("UpdateNotecardAgentInventory", "UpdateNotecardTaskInventory", "UpdateScriptTask");
                Assert.That(caps.ContainsKey("UpdateNotecardAgentInventory"), Is.True);
                Assert.That(caps.ContainsKey("UpdateNotecardTaskInventory"), Is.True, "the Linden viewer saves through the capabilities only when it is offered both");
                Assert.That(caps["UpdateNotecardTaskInventory"], Is.Not.EqualTo(caps["UpdateScriptTask"]), "its own handler, not the script's");
            }
        }

        /// <summary>
        /// The save changes the task item's asset to a stored notecard (type 7, not LSL: nothing is compiled), records what it embeds, and the owner copies the item
        /// out of it, before and after a relog.
        /// </summary>
        [Test]
        public async Task ATaskNotecardSavedThroughTheCapabilityIsStoredAsANotecardRecordedAndSurvivesARelog()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("task cap texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            string noteName = Unique("Task Note");
            UUID box, taskNote, saved;

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive prim = await RezBox(viewer, alice);
                box = prim.ID;
                taskNote = await CreateTaskNotecard(viewer, box, noteName);
                UUID before = await TaskAsset(viewer, box, taskNote);

                byte[] data = Notecard("Saved in the box: ", block);
                OSDMap answer = await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", box, taskNote, data);
                Assert.That(Completed(answer), Is.True, answer.ToString());
                saved = answer["new_asset"].AsUUID();
                Assert.That(saved, Is.Not.EqualTo(before));
                Assert.That(await TaskAsset(viewer, box, taskNote), Is.EqualTo(saved), "the task item names the new asset");

                AssetBase stored = World.Assets.GetAsset(saved, AssetRequestInfo.InternalRequest());
                Assert.That(stored, Is.Not.Null, "stored");
                Assert.That(stored.Type, Is.EqualTo((sbyte)AssetType.Notecard), "a notecard, never forced to LSL text");
                Assert.That(Encoding.UTF8.GetString(stored.Data), Does.Contain("Saved in the box: "));
                Assert.That(Count("SELECT COUNT(*) FROM notecard_checked WHERE notecard_asset = @a", ("@a", saved.ToString())), Is.EqualTo(1), "checked");
                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a AND item_id = @i AND saver_id = @s", ("@a", saved.ToString()), ("@i", texItem.ToString()), ("@s", alice.Id.ToString())), Is.EqualTo(1), "recorded");
            }

            await using (ViewerSession again = await ViewerSession.LogIn(World, alice))
            {
                Assert.That(await TaskAsset(again, box, taskNote), Is.EqualTo(saved), "the notecard in the object after a relog");
                Row copy = await CopyOut(again, alice, taskNote, texItem, name, box);
                Assert.That(copy.Asset, Is.EqualTo(block.Asset), "the embedded item is still copyable after the relog");
            }
        }

        [Test]
        public async Task ASecondSaveKeepsWhatTheFirstEmbeddedWhenTheSaverNoLongerHoldsIt()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("kept texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive prim = await RezBox(viewer, alice);
                UUID taskNote = await CreateTaskNotecard(viewer, prim.ID, Unique("kept note"));
                Assert.That(Completed(await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", prim.ID, taskNote, Notecard("One: ", block))), Is.True);
                Scalar("DELETE FROM inventoryitems WHERE inventoryID = @i", ("@i", texItem.ToString()));

                OSDMap second = await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", prim.ID, taskNote, Notecard("Two: ", block));
                Assert.That(Completed(second), Is.True);
                Row copy = await CopyOut(viewer, alice, taskNote, texItem, name, prim.ID);
                Assert.That(copy.Asset, Is.EqualTo(block.Asset), "rule (b): the replaced notecard had accepted the item");
            }
        }

        [Test]
        public async Task AVisitorWithoutPermissionToEditTheNotecardIsRefusedAndTheItemKeepsItsAsset()
        {
            ViewerAccount alice = await World.CreateAccount();
            ViewerAccount bob = await World.CreateAccount();

            await using (ViewerSession aliceViewer = await ViewerSession.LogIn(World, alice))
            await using (ViewerSession bobViewer = await ViewerSession.LogIn(World, bob))
            {
                Primitive prim = await RezBox(aliceViewer, alice);
                UUID taskNote = await CreateTaskNotecard(aliceViewer, prim.ID, Unique("not bobs"));
                UUID before = await TaskAsset(aliceViewer, prim.ID, taskNote);

                OSDMap answer = await UploadThroughTaskCapability(bobViewer, "UpdateNotecardTaskInventory", prim.ID, taskNote, Notecard("Bob was here"));

                Assert.That(Completed(answer), Is.False, "Bob may not edit Alice's notecard: " + answer);
                Assert.That(await TaskAsset(aliceViewer, prim.ID, taskNote), Is.EqualTo(before), "the item keeps its asset");
                Assert.That(Count("SELECT COUNT(*) FROM notecard_checked WHERE saver_id = @s", ("@s", bob.Id.ToString())), Is.EqualTo(0), "nothing was checked or recorded for a refused save");
            }
        }

        [Test]
        public async Task AScriptItemNamedToTheNotecardCapabilityIsRefused()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive prim = await RezBox(viewer, alice);
                UUID script = await CreateTaskScript(viewer, prim.ID, Unique("a script"));
                UUID before = await TaskAsset(viewer, prim.ID, script);

                OSDMap answer = await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", prim.ID, script, Notecard("not a script"));

                Assert.That(Completed(answer), Is.False, answer.ToString());
                Assert.That(await TaskAsset(viewer, prim.ID, script), Is.EqualTo(before), "a script's asset is not replaced by a notecard");
            }
        }

        [Test]
        public async Task UpdateScriptTaskRefusesAnItemThatIsNotAScript()
        {
            ViewerAccount alice = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive prim = await RezBox(viewer, alice);
                UUID taskNote = await CreateTaskNotecard(viewer, prim.ID, Unique("not a script"));
                UUID before = await TaskAsset(viewer, prim.ID, taskNote);

                OSDMap answer = await UploadThroughTaskCapability(viewer, "UpdateScriptTask", prim.ID, taskNote, Encoding.UTF8.GetBytes("default { state_entry() { } }"));
                await Task.Delay(1000);

                Assert.That(await TaskAsset(viewer, prim.ID, taskNote), Is.EqualTo(before), "the script capability does not point a notecard at a script asset: " + answer);
                OSDMap entry = await TaskEntry(viewer, prim.ID, taskNote);
                Assert.That(entry["type"].AsString(), Is.EqualTo("notecard"));
            }
        }

        [Test]
        public async Task ANotecardInTheAgentsInventorySavedThroughTheCapabilitySurvivesARelogAndKeepsItsRecord()
        {
            ViewerAccount alice = await World.CreateAccount();
            string name = Unique("inventory cap texture");
            (UUID texItem, Embedded block) = Embeddable(alice, name);
            UUID notecard = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("inventory cap note"), Full, Full, Full);
            byte[] data = Notecard("In the inventory: ", block);
            UUID saved;

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
                saved = await SaveThroughCapability(viewer, notecard, data);

            await using (ViewerSession again = await ViewerSession.LogIn(World, alice))
            {
                (int status, int size) = await FetchInventoryAsset(again, alice.Id, UUID.Zero, notecard, saved, AssetType.Notecard);
                Assert.That(status, Is.EqualTo(0), "the notecard after a relog");
                Assert.That(size, Is.EqualTo(data.Length));
                Row copy = await CopyOut(again, alice, notecard, texItem, name);
                Assert.That(copy.Asset, Is.EqualTo(block.Asset));
            }
        }

        /// <summary>
        /// A task id of zero is "no object" to the permission tests (<c>CanEditNotecard</c> then reads the agent's own inventory): it must never reach them, or the
        /// task capability would save a notecard in the agent's inventory, and an item that is in another object must not be reachable by naming the wrong one.
        /// </summary>
        [Test]
        public async Task ANoObjectAndTheWrongObjectAreRefused()
        {
            ViewerAccount alice = await World.CreateAccount();
            UUID inventoryNote = Seed(alice, FolderType.Notecard, UUID.Random(), AssetType.Notecard, InventoryType.Notecard, Unique("my own note"), Full, Full, Full);
            UUID inventoryAssetBefore = Items(alice).Single(i => i.Id == inventoryNote).Asset;

            await using (ViewerSession viewer = await ViewerSession.LogIn(World, alice))
            {
                Primitive one = await RezBox(viewer, alice);
                UUID taskNote = await CreateTaskNotecard(viewer, one.ID, Unique("in the first"));
                UUID before = await TaskAsset(viewer, one.ID, taskNote);

                Assert.That(Completed(await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", UUID.Zero, inventoryNote, Notecard("no object"))), Is.False, "task id zero");
                Assert.That(Items(alice).Single(i => i.Id == inventoryNote).Asset, Is.EqualTo(inventoryAssetBefore), "the inventory notecard is untouched");

                Assert.That(Completed(await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", UUID.Random(), taskNote, Notecard("no such object"))), Is.False, "an unknown object");
                Assert.That(Completed(await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", one.ID, UUID.Random(), Notecard("no such item"))), Is.False, "an unknown item");
                Assert.That(Completed(await UploadThroughTaskCapability(viewer, "UpdateNotecardTaskInventory", one.ID, inventoryNote, Notecard("an inventory item"))), Is.False, "an item that is not in the object");
                Assert.That(await TaskAsset(viewer, one.ID, taskNote), Is.EqualTo(before));
                Assert.That(Items(alice).Single(i => i.Id == inventoryNote).Asset, Is.EqualTo(inventoryAssetBefore));
            }
        }

        // ---- an object owned by a group ----

        /// <summary>The properties the region sent for the object after a selection (the region answers one), once they satisfy <paramref name="done"/>.</summary>
        internal static async Task<Primitive.ObjectProperties> Fresh(ViewerSession viewer, uint localId, Func<Primitive.ObjectProperties, bool> done, string what)
        {
            return await Eventually(() =>
            {
                Simulator sim = viewer.Client.Network.CurrentSim;
                viewer.Client.Objects.SelectObject(sim, localId);
                Primitive prim;
                return sim.ObjectsPrimitives.TryGetValue(localId, out prim) ? prim.Properties : null;
            }, what, done: properties => properties != null && done(properties));
        }

        /// <summary>
        /// The member's own view of the object, once the flags the region works out for the member carry what <paramref name="groupMask"/> gives the group (modify, copy
        /// and move each have their flag). This is the gate a viewer keeps: it lets a member edit an object's notecard only when its view of the object has the modify
        /// flag (Firestorm's <c>LLPreview::canModify</c> reads <c>permModify()</c>), so a member's request always follows the update that brought the flag. Waiting here
        /// rather than on the owner's view also checks that the region sends a member the changed flags.
        /// </summary>
        internal static async Task MemberSees(ViewerSession member, uint localId, PermissionMask groupMask, string what)
        {
            PrimFlags wanted = 0;
            if ((groupMask & PermissionMask.Modify) != 0)
                wanted |= PrimFlags.ObjectModify;
            if ((groupMask & PermissionMask.Copy) != 0)
                wanted |= PrimFlags.ObjectCopy;
            if ((groupMask & PermissionMask.Move) != 0)
                wanted |= PrimFlags.ObjectMove;
            Primitive Seen()
            {
                Primitive prim;
                return member.Client.Network.CurrentSim.ObjectsPrimitives.TryGetValue(localId, out prim) ? prim : null;
            }
            await Eventually(Seen, what, done: prim => prim != null && (prim.Flags & wanted) == wanted,
                detail: () => "wanted " + wanted + "; the member's view has " + (Seen() == null ? "no such object" : Seen().Flags.ToString()));
        }

        /// <summary>
        /// An object of Alice's with a task notecard in it, set to a group, then deeded to it when asked, with the group's permissions on it, returned once
        /// <paramref name="member"/>'s view of it shows them (<see cref="MemberSees"/>). A resident's view of the object does not name the resident as its owner once
        /// it is the group's.
        /// </summary>
        internal static async Task<(Primitive Box, UUID Note)> GroupObject(Resident alice, UUID group, bool deed, PermissionMask groupMask, Resident member)
        {
            ViewerSession viewer = alice.Session;
            Primitive box = await RezBox(viewer, alice.Account);
            Simulator sim = viewer.Client.Network.CurrentSim;
            UUID note = await CreateTaskNotecard(viewer, box.ID, Unique("group note"), groupMask: (uint)(PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Move));   // shared with the group, as the viewer's default does
            viewer.Client.Objects.SetObjectsGroup(sim, new List<uint> { box.LocalID }, group);
            await Fresh(viewer, box.LocalID, p => p.GroupID == group, "the object set to the group");
            viewer.Client.Objects.SetPermissions(sim, new List<uint> { box.LocalID }, PermissionWho.Group, groupMask, true);
            // The change is a UDP message nothing answers: a member's request sent at once can reach the region before it does (a CI flake). A viewer waits for the flags.
            await MemberSees(member.Session, box.LocalID, groupMask, "the member's view of the object to show the group's permissions");
            if (deed)
            {
                viewer.Client.Objects.DeedObject(sim, box.LocalID, group);
                await Fresh(viewer, box.LocalID, p => p.OwnerID != alice.Id, "the object deeded to the group");
            }
            return (box, note);
        }

        /// <summary>The item Bob holds, made before his first login (the region caches an agent's inventory when they log in).</summary>
        internal static Task<Resident> ResidentHolding(string who, string textureName, Action<(UUID Item, Embedded Block)> held)
        {
            return NewResident(who, false, account => held(TextureItem(account, textureName, Held, Held, M | C | T)));
        }

        /// <summary>
        /// The owning group's member saves the notecard, a stranger may not; and what the member embedded is what the object's notecard now offers (the copy reads the
        /// record of the asset the item names, so it proves the item was pointed at the new asset: the viewer cannot read the asset of an item the group owns).
        /// </summary>
        [Test]
        public async Task AMemberOfTheGroupThatOwnsTheObjectMayEditItsNotecardAndAStrangerMayNot()
        {
            string name = Unique("bobs texture");
            (UUID Item, Embedded Block) bobsTexture = default;
            await using (Resident alice = await NewResident("Alice", false))
            await using (Resident bob = await ResidentHolding("Bob", name, held => bobsTexture = held))
            await using (Resident carol = await NewResident("Carol", false))
            {
                UUID group = await CreateGroup(alice);
                await JoinThroughInvitation(alice, bob, group);
                (Primitive box, UUID note) = await GroupObject(alice, group, deed: true, groupMask: PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Move, member: bob);

                OSDMap stranger = await UploadThroughTaskCapability(carol.Session, "UpdateNotecardTaskInventory", box.ID, note, Notecard("Carol is in no group"));
                Assert.That(Completed(stranger), Is.False, "not a member of the group that owns the object: " + stranger);
                Assert.That(Count("SELECT COUNT(*) FROM notecard_checked WHERE saver_id = @s", ("@s", carol.Id.ToString())), Is.EqualTo(0), "nothing was checked or stored for the refused save");

                OSDMap member = await UploadThroughTaskCapability(bob.Session, "UpdateNotecardTaskInventory", box.ID, note, Notecard("Bob is a member: ", bobsTexture.Block));
                Assert.That(Completed(member), Is.True, "a member of the owning group, whose mask allows the group to modify: " + member);
                UUID saved = member["new_asset"].AsUUID();
                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a AND item_id = @i AND saver_id = @s", ("@a", saved.ToString()), ("@i", bobsTexture.Item.ToString()), ("@s", bob.Id.ToString())), Is.EqualTo(1),
                    "recorded, with Bob as the saver");

                Row copy = await CopyOut(bob.Session, bob.Account, note, bobsTexture.Item, name, box.ID);
                Assert.That(copy.Asset, Is.EqualTo(bobsTexture.Block.Asset), "the object's notecard names the saved asset, so its record answers");
                Assert.That(await RefusedCopy(carol.Session, carol.Account, note, bobsTexture.Item, name, box.ID), Is.True, "and the stranger cannot copy out of it either");
            }
        }

        /// <summary>The same object and member as the test above with the group's mask lacking modify: the one thing that differs, and the save is refused.</summary>
        [Test]
        public async Task AMemberIsRefusedWhenTheGroupsMaskOfTheDeededObjectDoesNotAllowModify()
        {
            string name = Unique("bobs texture");
            (UUID Item, Embedded Block) bobsTexture = default;
            await using (Resident alice = await NewResident("Alice", false))
            await using (Resident bob = await ResidentHolding("Bob", name, held => bobsTexture = held))
            {
                UUID group = await CreateGroup(alice);
                await JoinThroughInvitation(alice, bob, group);
                (Primitive box, UUID note) = await GroupObject(alice, group, deed: true, groupMask: PermissionMask.Copy | PermissionMask.Move, member: bob);

                OSDMap member = await UploadThroughTaskCapability(bob.Session, "UpdateNotecardTaskInventory", box.ID, note, Notecard("Bob may not: ", bobsTexture.Block));

                Assert.That(Completed(member), Is.False, member.ToString());
                Assert.That(Count("SELECT COUNT(*) FROM notecard_checked WHERE saver_id = @s", ("@s", bob.Id.ToString())), Is.EqualTo(0), "nothing was checked or stored");
            }
        }

        /// <summary>
        /// An object of Alice's that is only shared with the group (not deeded): a member with the group's modify saves a notecard Alice embedded an item in. What the replaced
        /// notecard accepted is carried with its saver (rule (b)); an item of Alice's that it never accepted and Bob does not hold is not added by his save (rule (a) is the
        /// saver's); and Bob copies Alice's item out of it with a give's permissions, not hers.
        /// </summary>
        [Test]
        public async Task AMembersSaveKeepsWhatTheOwnersEarlierSaveEmbeddedAndAddsNothingTheMemberDoesNotHold()
        {
            string name = Unique("alices texture");
            string otherName = Unique("alices other texture");
            (UUID Item, Embedded Block) alicesTexture = default, alicesOther = default;
            await using (Resident alice = await NewResident("Alice", false, account =>
            {
                alicesTexture = TextureItem(account, name, Held, Held, M | C | T);
                alicesOther = TextureItem(account, otherName, Held, Held, M | C | T);
            }))
            await using (Resident bob = await NewResident("Bob", false))
            {
                UUID group = await CreateGroup(alice);
                await JoinThroughInvitation(alice, bob, group);
                (Primitive box, UUID note) = await GroupObject(alice, group, deed: false, groupMask: PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Move, member: bob);

                Assert.That(Completed(await UploadThroughTaskCapability(alice.Session, "UpdateNotecardTaskInventory", box.ID, note, Notecard("Alice first: ", alicesTexture.Block))), Is.True);

                OSDMap member = await UploadThroughTaskCapability(bob.Session, "UpdateNotecardTaskInventory", box.ID, note, Notecard("Bob edits: ", alicesTexture.Block, alicesOther.Block));
                Assert.That(Completed(member), Is.True, member.ToString());
                UUID saved = member["new_asset"].AsUUID();

                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a AND item_id = @i AND saver_id = @s", ("@a", saved.ToString()), ("@i", alicesTexture.Item.ToString()), ("@s", alice.Id.ToString())), Is.EqualTo(1),
                    "the row of the replaced notecard is carried, with its saver");
                Assert.That(Count("SELECT COUNT(*) FROM notecard_embedded WHERE notecard_asset = @a AND item_id = @i", ("@a", saved.ToString()), ("@i", alicesOther.Item.ToString())), Is.EqualTo(0),
                    "an item Bob does not hold and the replaced notecard never accepted is not added by his save");

                Row copy = await CopyOut(bob.Session, bob.Account, note, alicesTexture.Item, name, box.ID);
                Assert.That(copy.Next, Is.EqualTo(M | C | T));
                Assert.That(copy.Base & Export, Is.EqualTo(0u), "no export");
                Assert.That(await RefusedCopy(bob.Session, bob.Account, note, alicesOther.Item, otherName, box.ID), Is.True, "the item that was not accepted stays in the text only");
            }
        }
    }
}
