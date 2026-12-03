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
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// <c>RequestTaskInventory</c> and <c>CreateTaskInventoryItem</c> (brief 14 item 7): what the current viewers use in place of
    /// the UDP RequestTaskInventory, the Xfer of the inventory file and RezScript, to read and to add to a prim's contents.
    /// The wire format is read from the viewers' callers (llviewerobject.cpp, llpanelcontents.cpp); see docs/viewer-support.md.
    /// </summary>
    [TestFixture]
    public class TaskInventoryTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private static OSDMap Permissions(int everyone = 0, int nextOwner = 0, int group = 0)
        {
            return new OSDMap
            {
                ["base"] = OSD.FromInteger(0x7fffffff),
                ["owner"] = OSD.FromInteger(0x7fffffff),
                ["everyone"] = OSD.FromInteger(everyone),
                ["group"] = OSD.FromInteger(group),
                ["next_owner"] = OSD.FromInteger(nextOwner),
            };
        }

        /// <summary>What LLPanelContents::createTaskInventoryItemHelper sends for the New Script button.</summary>
        private static OSDMap NewScript(UUID primId, string name = "New Script", OSDMap parameters = null)
        {
            return new OSDMap
            {
                ["object_id"] = OSD.FromUUID(primId),
                ["inventory_type"] = OSD.FromInteger((int)InventoryType.LSL),
                ["asset_type"] = OSD.FromInteger((int)AssetType.LSLText),
                ["sub_type"] = OSD.FromInteger(0),
                ["name"] = OSD.FromString(name),
                ["description"] = OSD.FromString("(No Description)"),
                ["permissions"] = Permissions(0, 0x2000 | 0x8000),
                ["params"] = parameters ?? new OSDMap { ["enabled"] = OSD.FromBoolean(true), ["vm"] = OSD.FromString("mono") },
            };
        }

        private static OSDMap NewNotecard(UUID primId, string text = null)
        {
            OSDMap body = new OSDMap
            {
                ["object_id"] = OSD.FromUUID(primId),
                ["inventory_type"] = OSD.FromInteger((int)InventoryType.Notecard),
                ["asset_type"] = OSD.FromInteger((int)AssetType.Notecard),
                ["sub_type"] = OSD.FromInteger(0),
                ["name"] = OSD.FromString("New Notecard"),
                ["description"] = OSD.FromString("(No Description)"),
                ["permissions"] = Permissions(),
            };
            if (text != null)
                body["params"] = new OSDMap { ["text"] = OSD.FromString(text) };
            return body;
        }

        /// <summary>Rezzes a box next to the avatar and waits for the viewer to be told about it.</summary>
        internal static async Task<Primitive> RezBox(ViewerSession viewer, ViewerAccount account)
        {
            List<Primitive> seen = new List<Primitive>();
            HashSet<UUID> known = NotecardTestKit.KnownPrims(viewer);
            EventHandler<PrimEventArgs> handler = (s, e) =>
            {
                lock (seen)
                {
                    if (!known.Contains(e.Prim.ID) && (e.Prim.OwnerID == account.Id || e.Prim.Properties?.OwnerID == account.Id))
                        seen.Add(e.Prim);
                }
            };
            viewer.Client.Objects.ObjectUpdate += handler;
            try
            {
                Simulator sim = viewer.Client.Network.CurrentSim;
                Vector3 position = viewer.Client.Self.SimPosition + new Vector3(0, 0, 2);
                viewer.Client.Objects.AddPrim(sim, RegionTests.Box(), UUID.Zero, position, new Vector3(1, 1, 1), Quaternion.Identity);
                await LoginTests.WaitFor(() => { lock (seen) return seen.Count > 0; }, "the rezzed box to be sent to the viewer");
                return seen.First();
            }
            finally
            {
                viewer.Client.Objects.ObjectUpdate -= handler;
            }
        }

        internal static async Task<LlsdResponse> Request(ViewerSession viewer, UUID taskId, int? knownSerial = null)
        {
            Uri cap = await viewer.Capability("RequestTaskInventory");
            Assert.That(cap, Is.Not.Null, "The region did not offer RequestTaskInventory. " + World.Logs());
            string url = cap + "?task_id=" + taskId + (knownSerial.HasValue ? "&inventory_serial=" + knownSerial.Value : "");
            return await ViewerSession.GetLlsd(new Uri(url));
        }

        private static OSDMap Entry(LlsdResponse response, string name)
        {
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
            OSDMap reply = (OSDMap)response.Body;
            return ((OSDArray)reply["contents"]).Cast<OSDMap>().Single(item => item["name"].AsString() == name);
        }

        [Test]
        public async Task ANewScriptIsCreatedInAPrimAndRuns()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                // Let the avatar settle in the region: a script's chat reaches only an agent that has completed its movement.
                await Task.Delay(3000);
                Primitive box = await RezBox(viewer, account);

                // What a viewer sees of the prim before: nothing in it, and a serial that says so.
                LlsdResponse empty = await Request(viewer, box.ID);
                Assert.That(empty.Status, Is.EqualTo(HttpStatusCode.OK), empty.Raw);
                Assert.That(((OSDMap)empty.Body)["contents"], Is.InstanceOf<OSDArray>(), "A viewer reads \"contents\" to know the answer is good: " + empty.Raw);
                Assert.That(((OSDArray)((OSDMap)empty.Body)["contents"]).Count, Is.EqualTo(0));

                // The script says something the avatar can hear once it starts.
                bool heard = false;
                EventHandler<ChatEventArgs> listener = (s, e) =>
                {
                    if (e.Message == "Script running")
                        heard = true;
                };
                viewer.Client.Self.ChatFromSimulator += listener;
                try
                {
                    LlsdResponse created = await viewer.PostCapability("CreateTaskInventoryItem", NewScript(box.ID));
                    Assert.That(created.Status, Is.EqualTo(HttpStatusCode.OK), created.Raw);
                    OSDMap result = (OSDMap)created.Body;
                    Assert.That(result["success"].AsBoolean(), Is.True, created.Raw);
                    Assert.That(result["item_id"].AsUUID(), Is.Not.EqualTo(UUID.Zero));
                    Assert.That(result["name"].AsString(), Is.EqualTo("New Script"));

                    LlsdResponse contents = await Request(viewer, box.ID);
                    OSDMap script = Entry(contents, "New Script");
                    Assert.That(script["item_id"].AsUUID(), Is.EqualTo(result["item_id"].AsUUID()));
                    Assert.That(script["parent_id"].AsUUID(), Is.EqualTo(box.ID));
                    Assert.That(script["type"].AsString(), Is.EqualTo("lsltext"));
                    Assert.That(script["inv_type"].AsString(), Is.EqualTo("lsl_text"));
                    Assert.That(script["asset_id"].AsUUID(), Is.Not.EqualTo(UUID.Zero), "The owner is told the asset.");
                    OSDMap permissions = (OSDMap)script["permissions"];
                    Assert.That(permissions["owner_id"].AsUUID(), Is.EqualTo(account.Id));
                    Assert.That(permissions["creator_id"].AsUUID(), Is.EqualTo(account.Id));
                    Assert.That(permissions["next_owner_mask"].AsInteger(), Is.EqualTo(0x2000 | 0x8000));

                    // The asset is a real script in the asset server.
                    AssetBase asset = World.Assets.GetAsset(script["asset_id"].AsUUID(), AssetRequestInfo.InternalRequest());
                    Assert.That(asset, Is.Not.Null);
                    Assert.That(asset.Type, Is.EqualTo((sbyte)AssetType.LSLText));
                    Assert.That(System.Text.Encoding.UTF8.GetString(asset.Data), Does.Contain("default"));

                    await LoginTests.WaitFor(() => heard, "the new script to start and speak");
                }
                finally
                {
                    viewer.Client.Self.ChatFromSimulator -= listener;
                }
            }
        }

        [Test]
        public async Task ANewNotecardHoldsTheTextItWasMadeWith()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Primitive box = await RezBox(viewer, account);

                LlsdResponse created = await viewer.PostCapability("CreateTaskInventoryItem", NewNotecard(box.ID, "Hello from a notecard"));
                Assert.That(created.Status, Is.EqualTo(HttpStatusCode.OK), created.Raw);
                Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, created.Raw);

                OSDMap notecard = Entry(await Request(viewer, box.ID), "New Notecard");
                Assert.That(notecard["type"].AsString(), Is.EqualTo("notecard"));
                Assert.That(notecard["inv_type"].AsString(), Is.EqualTo("notecard"));

                AssetBase asset = World.Assets.GetAsset(notecard["asset_id"].AsUUID(), AssetRequestInfo.InternalRequest());
                Assert.That(asset, Is.Not.Null);
                Assert.That(asset.Type, Is.EqualTo((sbyte)AssetType.Notecard));
                Assert.That(System.Text.Encoding.UTF8.GetString(asset.Data), Does.StartWith("Linden text version 2").And.Contain("Hello from a notecard"));

                // An empty one too.
                LlsdResponse blank = await viewer.PostCapability("CreateTaskInventoryItem", NewNotecard(box.ID));
                Assert.That(((OSDMap)blank.Body)["success"].AsBoolean(), Is.True, blank.Raw);
            }
        }

        [Test]
        public async Task TheSameSerialIsNotModifiedAndANewItemChangesIt()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Primitive box = await RezBox(viewer, account);
                await viewer.PostCapability("CreateTaskInventoryItem", NewNotecard(box.ID, "one"));

                LlsdResponse first = await Request(viewer, box.ID);
                int serial = ((OSDMap)first.Body)["inventory_serial"].AsInteger();
                Assert.That(serial, Is.GreaterThan(0));

                LlsdResponse again = await Request(viewer, box.ID, serial);
                Assert.That(again.Status, Is.EqualTo(HttpStatusCode.NotModified), "The viewer takes 304 to mean it already has it.");
                Assert.That(again.Bytes, Is.Empty);

                await viewer.PostCapability("CreateTaskInventoryItem", NewNotecard(box.ID, "two"));
                LlsdResponse changed = await Request(viewer, box.ID, serial);
                Assert.That(changed.Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(((OSDMap)changed.Body)["inventory_serial"].AsInteger(), Is.Not.EqualTo(serial));
                Assert.That(((OSDArray)((OSDMap)changed.Body)["contents"]).Count, Is.EqualTo(2));
            }
        }

        [Test]
        public async Task AnotherAvatarIsNotToldTheAssetOrTheDescription()
        {
            ViewerAccount owner = await World.CreateAccount();
            ViewerAccount visitor = await World.CreateAccount();
            await using (ViewerSession ownerViewer = await ViewerSession.LogIn(World, owner))
            await using (ViewerSession visitorViewer = await ViewerSession.LogIn(World, visitor))
            {
                Primitive box = await RezBox(ownerViewer, owner);
                await ownerViewer.PostCapability("CreateTaskInventoryItem", NewNotecard(box.ID, "private"));

                OSDMap asSeenByOwner = Entry(await Request(ownerViewer, box.ID), "New Notecard");
                OSDMap asSeenByVisitor = Entry(await Request(visitorViewer, box.ID), "New Notecard");

                Assert.That(asSeenByOwner["asset_id"].AsUUID(), Is.Not.EqualTo(UUID.Zero));
                Assert.That(asSeenByOwner["desc"].AsString(), Is.EqualTo("(No Description)"));
                Assert.That(asSeenByVisitor["item_id"].AsUUID(), Is.EqualTo(asSeenByOwner["item_id"].AsUUID()));
                Assert.That(asSeenByVisitor["asset_id"].AsUUID(), Is.EqualTo(UUID.Zero));
                Assert.That(asSeenByVisitor["desc"].AsString(), Is.EqualTo("(not owner)"));

                // Nor can the visitor add to it.
                LlsdResponse refused = await visitorViewer.PostCapability("CreateTaskInventoryItem", NewNotecard(box.ID, "mine now"));
                Assert.That(((OSDMap)refused.Body)["success"].AsBoolean(), Is.False, refused.Raw);
                Assert.That(((OSDMap)refused.Body)["message"].AsString(), Is.Not.Empty);
            }
        }

        [Test]
        public async Task RequestsThatCannotBeMetAreAnsweredAsFailures()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Primitive box = await RezBox(viewer, account);

                Assert.That((await Request(viewer, UUID.Random())).Status, Is.EqualTo(HttpStatusCode.NotFound));

                Uri cap = await viewer.Capability("RequestTaskInventory");
                Assert.That((await ViewerSession.GetLlsd(cap)).Status, Is.EqualTo(HttpStatusCode.BadRequest), "task_id is required");

                // Each of these is what a viewer reads as "success: false" with a message, and nothing is added.
                OSDMap unknownObject = NewNotecard(UUID.Random());
                OSDMap luau = NewScript(box.ID, "Lua", new OSDMap { ["enabled"] = OSD.FromBoolean(true), ["vm"] = OSD.FromString("luau") });
                luau["sub_type"] = OSD.FromInteger(1);
                OSDMap sound = NewNotecard(box.ID);
                sound["asset_type"] = OSD.FromInteger((int)AssetType.Sound);
                sound["inventory_type"] = OSD.FromInteger((int)InventoryType.Sound);
                OSDMap unnamed = NewNotecard(box.ID);
                unnamed["name"] = OSD.FromString("   ");

                foreach (OSDMap body in new[] { unknownObject, luau, sound, unnamed })
                {
                    LlsdResponse refused = await viewer.PostCapability("CreateTaskInventoryItem", body);
                    Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.OK), refused.Raw);
                    Assert.That(((OSDMap)refused.Body)["success"].AsBoolean(), Is.False, refused.Raw);
                    Assert.That(((OSDMap)refused.Body)["message"].AsString(), Is.Not.Empty);
                }

                LlsdResponse stillEmpty = await Request(viewer, box.ID);
                Assert.That(((OSDArray)((OSDMap)stillEmpty.Body)["contents"]).Count, Is.EqualTo(0));
            }
        }

        [Test]
        public async Task AScriptCarriesItsRunningStateAndFaultedAndAnotherItemDoesNot()
        {
            // The viewers read "running" and "faulted" into a script's item (LLViewerInventoryItem::unpackMessage, Firestorm
            // and the Linden viewer): absent they stay false, so a script that is running must say so.
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                await Task.Delay(3000);
                Primitive box = await RezBox(viewer, account);

                await viewer.PostCapability("CreateTaskInventoryItem", NewScript(box.ID, "Runs"));
                await viewer.PostCapability("CreateTaskInventoryItem", NewScript(box.ID, "Stopped",
                    new OSDMap { ["enabled"] = OSD.FromBoolean(false), ["vm"] = OSD.FromString("mono") }));
                await viewer.PostCapability("CreateTaskInventoryItem", NewNotecard(box.ID, "text"));

                // The script is loaded by the engine a moment after the item exists.
                OSDMap runs = null;
                await LoginTests.WaitFor(() =>
                {
                    runs = Entry(Request(viewer, box.ID).GetAwaiter().GetResult(), "Runs");
                    return runs.ContainsKey("running") && runs["running"].AsBoolean();
                }, "the engine to run the new script");
                Assert.That(runs["running"], Is.InstanceOf<OSDBoolean>(), "a boolean, as the viewer reads it");
                Assert.That(runs["faulted"].AsBoolean(), Is.False);
                Assert.That(runs["faulted"], Is.InstanceOf<OSDBoolean>());

                LlsdResponse contents = await Request(viewer, box.ID);
                OSDMap stopped = Entry(contents, "Stopped");
                Assert.That(stopped.ContainsKey("running"), Is.True, contents.Raw);
                Assert.That(stopped["running"].AsBoolean(), Is.False, "created not enabled: not running");
                Assert.That(stopped["faulted"].AsBoolean(), Is.False);

                OSDMap note = Entry(contents, "New Notecard");
                Assert.That(note.ContainsKey("running"), Is.False, "only scripts have a running state");
                Assert.That(note.ContainsKey("faulted"), Is.False);
            }
        }

        [Test]
        public async Task AContentItemsEveryoneMaskIsSentOnBothPathsSoTheViewerDoesNotClearItWhenItSendsTheItemBack()
        {
            // The Xfer file and the capability used to report the everyone mask as 0 whatever it was. The viewer shows what it is
            // told and sends the whole item back on every change, so a mask set by the owner was cleared by the next edit.
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Primitive box = await RezBox(viewer, account);

                const int copy = 0x8000;   // PermissionMask.Copy
                OSDMap body = NewNotecard(box.ID, "shared");
                body["permissions"] = Permissions(everyone: copy);
                LlsdResponse created = await viewer.PostCapability("CreateTaskInventoryItem", body);
                Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, created.Raw);

                OSDMap viaCapability = Entry(await Request(viewer, box.ID), "New Notecard");
                Assert.That(((OSDMap)viaCapability["permissions"])["everyone_mask"].AsInteger(), Is.EqualTo(copy), "the capability");

                // The UDP path: the reply names an Xfer file, which holds the item's permissions as text.
                TaskInventoryReplyEventArgs reply = null;
                EventHandler<TaskInventoryReplyEventArgs> replied = (s, e) => { if (e.ItemID == box.ID) reply = e; };
                byte[] file = null;
                EventHandler<XferReceivedEventArgs> received = (s, e) => { if (reply != null && e.Xfer.Filename == reply.AssetFilename) file = e.Xfer.AssetData; };
                viewer.Client.Inventory.TaskInventoryReply += replied;
                viewer.Client.Assets.XferReceived += received;
                try
                {
                    viewer.Client.Inventory.RequestTaskInventory(box.LocalID);
                    await LoginTests.WaitFor(() => reply != null, "the UDP ReplyTaskInventory");
                    viewer.Client.Assets.RequestAssetXfer(reply.AssetFilename, true, false, UUID.Zero, AssetType.Unknown, false);
                    await LoginTests.WaitFor(() => file != null, "the Xfer of the inventory file");
                }
                finally
                {
                    viewer.Client.Inventory.TaskInventoryReply -= replied;
                    viewer.Client.Assets.XferReceived -= received;
                }

                string text = System.Text.Encoding.UTF8.GetString(file);
                Assert.That(text, Does.Match(@"everyone_mask\s+0*" + copy.ToString("x")), "the Xfer file: " + text);
            }
        }

        [Test]
        public async Task ANewItemsGroupMaskIsTheViewersShareWithGroupPreferenceLimitedToTheBaseMask()
        {
            // Firestorm's "Default permissions for new scripts/notecards: share with group" is the "group" of the request's
            // permissions (llpanelcontents.cpp createTaskInventoryItemHelper sends base, owner, everyone, group and next_owner).
            // The region used to take it for neither and stored 0.
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Primitive box = await RezBox(viewer, account);

                const int modifyCopy = 0x4000 | 0x8000;   // PermissionMask.Modify | Copy
                OSDMap script = NewScript(box.ID, "shared script");
                script["permissions"] = Permissions(nextOwner: 0x2000 | 0x8000, group: modifyCopy);
                LlsdResponse created = await viewer.PostCapability("CreateTaskInventoryItem", script);
                Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, created.Raw);

                OSDMap note = NewNotecard(box.ID, "shared note");
                note["name"] = OSD.FromString("shared note");
                note["permissions"] = Permissions(group: unchecked((int)0x80000000) | modifyCopy);   // a bit that is not a permission
                created = await viewer.PostCapability("CreateTaskInventoryItem", note);
                Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, created.Raw);

                OSDMap unshared = NewNotecard(box.ID, "not shared");
                unshared["name"] = OSD.FromString("unshared note");
                created = await viewer.PostCapability("CreateTaskInventoryItem", unshared);
                Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, created.Raw);

                OSDMap noGroupField = NewNotecard(box.ID, "no group field");
                noGroupField["name"] = OSD.FromString("old client note");
                ((OSDMap)noGroupField["permissions"]).Remove("group");
                created = await viewer.PostCapability("CreateTaskInventoryItem", noGroupField);
                Assert.That(((OSDMap)created.Body)["success"].AsBoolean(), Is.True, created.Raw);

                LlsdResponse contents = await Request(viewer, box.ID);
                Assert.That(((OSDMap)Entry(contents, "shared script")["permissions"])["group_mask"].AsInteger(), Is.EqualTo(modifyCopy), "a script");
                Assert.That(((OSDMap)Entry(contents, "shared note")["permissions"])["group_mask"].AsInteger(), Is.EqualTo(modifyCopy), "a notecard, without the bit that is no permission");
                Assert.That(((OSDMap)Entry(contents, "unshared note")["permissions"])["group_mask"].AsInteger(), Is.EqualTo(0), "no preference");
                Assert.That(((OSDMap)Entry(contents, "old client note")["permissions"])["group_mask"].AsInteger(), Is.EqualTo(0), "no group field");
            }
        }

        [Test]
        public async Task TheUdpPathStillAnswersWithTheSameSerial()
        {
            ViewerAccount account = await World.CreateAccount();
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account))
            {
                Primitive box = await RezBox(viewer, account);
                await viewer.PostCapability("CreateTaskInventoryItem", NewScript(box.ID));

                LlsdResponse viaCapability = await Request(viewer, box.ID);
                short serial = (short)((OSDMap)viaCapability.Body)["inventory_serial"].AsInteger();

                // The UDP and Xfer path is still there (brief 19 decides its removal): ReplyTaskInventory names the Xfer file
                // and carries the same serial.
                TaskInventoryReplyEventArgs reply = null;
                EventHandler<TaskInventoryReplyEventArgs> handler = (s, e) => { if (e.ItemID == box.ID) reply = e; };
                viewer.Client.Inventory.TaskInventoryReply += handler;
                try
                {
                    viewer.Client.Inventory.RequestTaskInventory(box.LocalID);
                    await LoginTests.WaitFor(() => reply != null, "the UDP ReplyTaskInventory");
                }
                finally
                {
                    viewer.Client.Inventory.TaskInventoryReply -= handler;
                }

                Assert.That(reply.Serial, Is.EqualTo(serial));
                Assert.That(reply.AssetFilename, Does.StartWith("inventory_"));
            }
        }
    }
}
