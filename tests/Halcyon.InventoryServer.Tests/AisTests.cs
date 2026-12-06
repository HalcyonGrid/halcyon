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
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;

namespace Halcyon.InventoryServer.Tests
{
    /// <summary>
    /// AISv3 (<see cref="AisService"/>) over the real checked storage and folder rules, on an in-memory store with the
    /// MySQL store's version rules: what each request the target viewers make answers, and that every write goes through
    /// the rules.
    /// </summary>
    [TestFixture]
    public class AisTests
    {
        private MemoryInventoryStorage m_store;
        private AisService m_ais;
        private HashSet<UUID> m_worn;

        // The membership source (brief 38 decision 9): (agent, group) pairs that are members, how often it was asked, and what it throws.
        private HashSet<(UUID Agent, UUID Group)> m_members;
        private int m_memberLookups;
        private Exception m_memberFailure;
        private InventoryFolderImpl m_library;

        private readonly UUID m_agent = UUID.Random();
        private readonly UUID m_session = UUID.Random();
        private InventoryFolderBase m_root, m_clothing, m_objects, m_trash, m_cof, m_outfits, m_lost;
        private InventoryFolderBase m_a, m_b, m_c;
        private InventoryItemBase m_shirt, m_box;

        private InventoryFolderImpl m_libClothing, m_libSub;
        private InventoryItemBase m_libItem, m_libSubItem;

        private InventoryFolderBase Folder(string name, short type, InventoryFolderBase parent)
        {
            InventoryFolderBase folder = new InventoryFolderBase(UUID.Random(), name, m_agent, type, parent == null ? UUID.Zero : parent.ID, 1);
            m_store.Seed(folder);
            return folder;
        }

        private InventoryItemBase Item(string name, InventoryFolderBase folder, AssetType type, InventoryType invType, uint basePerms = 0x7FFFFFFF)
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent)
            {
                Name = name, Description = "", AssetType = (int)type, InvType = (int)invType, Folder = folder.ID, CreatorId = m_agent.ToString(),
                AssetID = UUID.Random(), BasePermissions = basePerms, CurrentPermissions = basePerms, NextPermissions = basePerms,
                EveryOnePermissions = 0, GroupPermissions = 0, CreationDate = 1000,
            };
            m_store.Seed(item);
            return item;
        }

        [SetUp]
        public void SetUp()
        {
            m_store = new MemoryInventoryStorage();
            m_root = Folder("My Inventory", (short)FolderType.Root, null);
            m_clothing = Folder("Clothing", (short)FolderType.Clothing, m_root);
            m_objects = Folder("Objects", (short)FolderType.Object, m_root);
            m_trash = Folder("Trash", (short)FolderType.Trash, m_root);
            m_cof = Folder("Current Outfit", (short)FolderType.CurrentOutfit, m_root);
            m_outfits = Folder("My Outfits", (short)FolderType.MyOutfits, m_root);
            m_lost = Folder("Lost And Found", (short)FolderType.LostAndFound, m_root);
            m_a = Folder("A", -1, m_objects);
            m_b = Folder("B", -1, m_a);
            m_c = Folder("C", -1, m_b);
            m_shirt = Item("shirt", m_clothing, AssetType.Clothing, InventoryType.Wearable);
            m_box = Item("box", m_c, AssetType.Object, InventoryType.Object);

            UUID libraryOwner = UUID.Random();
            m_library = new InventoryFolderImpl { ID = UUID.Random(), Name = "Library", Owner = libraryOwner, ParentID = UUID.Zero, Type = (short)FolderType.Root, Version = 1 };
            m_libClothing = m_library.CreateChildFolder(UUID.Random(), "Clothing", (ushort)FolderType.Clothing);
            m_libClothing.Owner = libraryOwner;
            m_libSub = m_libClothing.CreateChildFolder(UUID.Random(), "Outfit", (ushort)FolderType.Outfit);
            m_libSub.Owner = libraryOwner;
            m_libItem = new InventoryItemBase(UUID.Random(), libraryOwner)
            {
                Name = "library shirt", Description = "", AssetType = (int)AssetType.Clothing, InvType = (int)InventoryType.Wearable, Folder = m_libClothing.ID,
                CreatorId = libraryOwner.ToString(), AssetID = UUID.Random(), BasePermissions = 0x7FFFFFFF, CurrentPermissions = 0x7FFFFFFF,
                NextPermissions = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Move), EveryOnePermissions = 0x7FFFFFFF, Flags = 4,
            };
            m_libClothing.Items.Add(m_libItem);
            m_libSubItem = new InventoryItemBase(UUID.Random(), libraryOwner)
            {
                Name = "library pants", Description = "", AssetType = (int)AssetType.Clothing, InvType = (int)InventoryType.Wearable, Folder = m_libSub.ID,
                CreatorId = libraryOwner.ToString(), AssetID = UUID.Random(), BasePermissions = 0x7FFFFFFF, CurrentPermissions = 0x7FFFFFFF,
                NextPermissions = 0x7FFFFFFF, EveryOnePermissions = 0,
            };
            m_libSub.Items.Add(m_libSubItem);

            m_worn = new HashSet<UUID>();
            m_members = new HashSet<(UUID, UUID)>();
            m_memberLookups = 0;
            m_memberFailure = null;
            m_ais = new AisService(new CheckedInventoryStorage(m_store), m_library, agent => agent == m_agent ? m_worn : new HashSet<UUID>(), 1000,
                (agent, group) =>
                {
                    m_memberLookups++;
                    if (m_memberFailure != null)
                        throw m_memberFailure;
                    return m_members.Contains((agent, group));
                });
        }

        private AisResult Ais(string method, string path, OSD body = null, string query = null, bool library = false, UUID? agent = null, string destination = null)
        {
            Dictionary<string, string> q = new Dictionary<string, string>();
            if (query != null)
            {
                foreach (string pair in query.Split('&'))
                {
                    int eq = pair.IndexOf('=');
                    q[pair.Substring(0, eq)] = pair.Substring(eq + 1);
                }
            }
            return m_ais.Handle(new AisRequest
            {
                Method = method, AgentId = agent ?? m_agent, SecureSessionId = m_session, Library = library,
                Path = path.Split('/', StringSplitOptions.RemoveEmptyEntries), Query = q, Body = body, Destination = destination,
            });
        }

        private static OSDMap Map(AisResult result) { return (OSDMap)result.Body; }
        private static OSDMap Embedded(OSDMap map) { return (OSDMap)map["_embedded"]; }

        private static void AssertOk(AisResult result)
        {
            Assert.That(result.Status, Is.EqualTo(200), OSDParser.SerializeLLSDXmlString(result.Body));
        }

        private static OSDMap Link(UUID target, AssetType type, string name = "link")
        {
            return new OSDMap { ["linked_id"] = OSD.FromUUID(target), ["type"] = OSD.FromInteger((int)type), ["inv_type"] = OSD.FromInteger((int)InventoryType.Wearable), ["name"] = OSD.FromString(name), ["desc"] = OSD.FromString("") };
        }

        // ---- fetches ----

        [Test]
        public void AFetchToADepthEmbedsTheContentsOfEachFolderUpToThatDepthAndNoFurther()
        {
            AisResult result = Ais("GET", "category/" + m_objects.ID + "/children", query: "depth=1");
            AssertOk(result);

            OSDMap objects = Map(result);
            Assert.That(objects["category_id"].AsUUID(), Is.EqualTo(m_objects.ID));
            Assert.That(objects["version"].AsInteger(), Is.EqualTo(1));
            Assert.That(objects["agent_id"].AsUUID(), Is.EqualTo(m_agent));
            OSDMap a = (OSDMap)((OSDMap)Embedded(objects)["categories"])[m_a.ID.ToString()];
            Assert.That(Embedded(a).ContainsKey("categories") && Embedded(a).ContainsKey("items") && Embedded(a).ContainsKey("links"), Is.True,
                "a folder within the depth has all three, so the viewer trusts its version");
            OSDMap b = (OSDMap)((OSDMap)Embedded(a)["categories"])[m_b.ID.ToString()];
            Assert.That(b.ContainsKey("_embedded"), Is.False, "one level further: the folder alone");
        }

        [Test]
        public void AFullDepthFetchOfTheRootReachesTheDeepestItem()
        {
            AisResult result = Ais("GET", "category/root/children", query: "depth=50");
            AssertOk(result);

            OSDMap c = (OSDMap)((OSDMap)Embedded((OSDMap)((OSDMap)Embedded((OSDMap)((OSDMap)Embedded((OSDMap)((OSDMap)Embedded(Map(result))["categories"])[m_objects.ID.ToString()])["categories"])[m_a.ID.ToString()])["categories"])[m_b.ID.ToString()])["categories"])[m_c.ID.ToString()];
            OSDMap box = (OSDMap)((OSDMap)Embedded(c)["items"])[m_box.ID.ToString()];
            Assert.That(box["asset_id"].AsUUID(), Is.EqualTo(m_box.AssetID));
            Assert.That(box["type"].AsInteger(), Is.EqualTo((int)AssetType.Object));
            Assert.That(((OSDMap)box["permissions"])["owner_id"].AsUUID(), Is.EqualTo(m_agent));
        }

        [Test]
        public void ADepthOfZeroIsTheFolderAndItsChildren()
        {
            OSDMap root = Map(Ais("GET", "category/" + m_root.ID + "/children"));
            OSDMap categories = (OSDMap)Embedded(root)["categories"];
            Assert.That(categories.Count, Is.EqualTo(6));
            Assert.That(((OSDMap)categories[m_objects.ID.ToString()]).ContainsKey("_embedded"), Is.False);
        }

        [Test]
        public void AFetchTooBigIs403AndALowerDepthIsAnswered()
        {
            m_ais = new AisService(new CheckedInventoryStorage(m_store), m_library, agent => m_worn, 5);
            Assert.That(Ais("GET", "category/root/children", query: "depth=50").Status, Is.EqualTo(403));
            Assert.That(Ais("GET", "category/" + m_objects.ID + "/children", query: "depth=0").Status, Is.EqualTo(200));
        }

        [Test]
        public void AFetchAtTheDefaultLimitIsAnsweredInASecondOrTwo()
        {
            // The measurement behind ais_max_objects' default: 20000 objects (200 folders of 98 items) rendered and
            // serialized as the endpoint does. Measured 2026-11-15 at about 0.5 s and 25 MB of LLSD XML (1.2 KB an item) on a developer machine.
            for (int f = 0; f < 200; f++)
            {
                InventoryFolderBase folder = Folder("f" + f, -1, m_objects);
                for (int i = 0; i < 98; i++)
                    Item("item " + i, folder, AssetType.Notecard, InventoryType.Notecard);
            }
            m_ais = new AisService(new CheckedInventoryStorage(m_store), m_library, agent => m_worn, InventoryServerSettings.DefaultAisMaxObjects);

            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            AisResult result = Ais("GET", "category/" + m_objects.ID + "/children", query: "depth=50");
            byte[] bytes = OSDParser.SerializeLLSDXmlBytes(result.Body);
            watch.Stop();

            AssertOk(result);
            TestContext.Out.WriteLine("{0} objects: {1} ms, {2} bytes", 200 * 99 + 4, watch.ElapsedMilliseconds, bytes.Length);
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        }

        [Test]
        public void AFetchOfASubsetEmbedsOnlyTheChildrenNamed()
        {
            OSDMap root = Map(Ais("GET", "category/" + m_root.ID + "/children", query: "depth=0&children=" + m_clothing.ID + "," + m_trash.ID));
            Assert.That(((OSDMap)Embedded(root)["categories"]).Keys, Is.EquivalentTo(new[] { m_clothing.ID.ToString(), m_trash.ID.ToString() }));
        }

        [Test]
        public void AnItemPatchKeepsAnAssetTheRegionStoredAfterTheServiceReadTheItem()
        {
            // A viewer saves a new material: the region points the item at the upload while the viewer renames it here. The service wrote its whole
            // copy, read before the region's write, and the item named its old asset again (the failure on the 10.0.1 pull request).
            UUID upload = UUID.Random();
            m_store.AnotherWriterFirst = () => m_store.ModifyItem(m_shirt.ID, i => { i.AssetID = upload; return true; });

            AisResult result = Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["name"] = OSD.FromString("Polished brass"), ["desc"] = OSD.FromString("for the door") });

            AssertOk(result);
            InventoryItemBase stored = m_store.Item(m_shirt.ID);
            Assert.That(stored.AssetID, Is.EqualTo(upload), "the region's upload is kept");
            Assert.That(stored.Name, Is.EqualTo("Polished brass"));
            Assert.That(stored.Description, Is.EqualTo("for the door"));
            Assert.That(Map(result)["asset_id"].AsUUID(), Is.EqualTo(upload), "the answer is the item as stored");
        }

        [Test]
        public void AnItemPatchIsDecidedAgainOnTheItemAsStoredWhenItsPermissionsChangedSinceTheRead()
        {
            // The masks are limited by the base permissions as stored at the write, not as read: a base reduced meanwhile (a give, a slam) is not undone.
            m_store.AnotherWriterFirst = () => m_store.ModifyItem(m_shirt.ID, i => { i.BasePermissions = (uint)(PermissionMask.Move | PermissionMask.Transfer); return true; });

            AssertOk(Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["permissions"] = new OSDMap { ["everyone_mask"] = OSD.FromInteger((int)PermissionMask.All) } }));

            Assert.That(m_store.Item(m_shirt.ID).EveryOnePermissions, Is.EqualTo((uint)(PermissionMask.Move | PermissionMask.Transfer)));
        }

        [Test]
        public void ACategoryPatchKeepsAMoveStoredAfterTheServiceReadTheFolder()
        {
            m_store.AnotherWriterFirst = () => m_store.ModifyFolder(m_c.ID, f => { f.ParentID = m_a.ID; return true; });

            AssertOk(Ais("PATCH", "category/" + m_c.ID, new OSDMap { ["name"] = OSD.FromString("Builds") }));

            InventoryFolderBase stored = m_store.Folder(m_c.ID);
            Assert.That(stored.Name, Is.EqualTo("Builds"));
            Assert.That(stored.ParentID, Is.EqualTo(m_a.ID), "the rename did not move the folder back");
        }

        [Test]
        public void AnotherAgentsFolderOrItemIsNotFound()
        {
            UUID stranger = UUID.Random();
            Assert.That(Ais("GET", "category/" + m_root.ID + "/children", agent: stranger).Status, Is.EqualTo(404));
            Assert.That(Ais("GET", "item/" + m_shirt.ID, agent: stranger).Status, Is.EqualTo(404));
            Assert.That(Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["name"] = OSD.FromString("mine") }, agent: stranger).Status, Is.EqualTo(404));
            Assert.That(Ais("DELETE", "item/" + m_shirt.ID, agent: stranger).Status, Is.EqualTo(410));
            Assert.That(m_store.HasItem(m_shirt.ID), Is.True);
            Assert.That(Ais("DELETE", "category/" + m_a.ID, agent: stranger).Status, Is.EqualTo(410));
            Assert.That(m_store.HasFolder(m_a.ID), Is.True);
        }

        [Test]
        public void FetchItemAnswersTheItemAtTheTopLevel()
        {
            OSDMap item = Map(Ais("GET", "item/" + m_shirt.ID));
            Assert.That(item["item_id"].AsUUID(), Is.EqualTo(m_shirt.ID));
            Assert.That(item["parent_id"].AsUUID(), Is.EqualTo(m_clothing.ID));
            Assert.That(Ais("GET", "item/" + UUID.Random()).Status, Is.EqualTo(404));
        }

        [Test]
        public void TheSlamBitAndFlagAreSentOnlyForObjectsAsTheUdpPathDoes()
        {
            // Review finding 7 of brief 28: LLClientView repairs a slam bit on a non-object before it sends the item; AIS does too.
            const uint slamFlag = (uint)InventoryItemFlags.ObjectSlamPerm;
            InventoryItemBase note = Item("note", m_a, AssetType.Notecard, InventoryType.Notecard);
            note.Flags = slamFlag | 0x4;
            note.CurrentPermissions |= InventoryItemRules.SlamBit;
            m_store.Seed(note);
            InventoryItemBase box = m_store.Item(m_box.ID);
            box.Flags = slamFlag;
            box.CurrentPermissions |= InventoryItemRules.SlamBit;
            m_store.Seed(box);

            OSDMap fetchedNote = Map(Ais("GET", "item/" + note.ID));
            Assert.That(((OSDMap)fetchedNote["permissions"])["owner_mask"].AsInteger() & (int)InventoryItemRules.SlamBit, Is.EqualTo(0), "no slam bit on a notecard");
            Assert.That(fetchedNote["flags"].AsInteger(), Is.EqualTo(0x4), "no slam flag on a notecard; the other flags stay");

            OSDMap fetchedBox = Map(Ais("GET", "item/" + box.ID));
            Assert.That(((OSDMap)fetchedBox["permissions"])["owner_mask"].AsInteger() & (int)InventoryItemRules.SlamBit, Is.Not.EqualTo(0), "an object keeps it, as over UDP");
            Assert.That(fetchedBox["flags"].AsInteger() & (int)slamFlag, Is.Not.EqualTo(0));
        }

        private static OSDMap GroupPatch(UUID group, bool? owned = null)
        {
            OSDMap permissions = new OSDMap { ["group_id"] = OSD.FromUUID(group) };
            if (owned.HasValue)
                permissions["is_owner_group"] = OSD.FromBoolean(owned.Value);
            return new OSDMap { ["permissions"] = permissions };
        }

        private void InGroup(InventoryItemBase item, UUID group, bool owned = false)
        {
            InventoryItemBase stored = m_store.Item(item.ID);
            stored.GroupID = group;
            stored.GroupOwned = owned;
            m_store.Seed(stored);
        }

        [Test]
        public void AMembersPatchOfAnItemsGroupAndGroupOwnedFlagTakes()
        {
            UUID group = UUID.Random();
            m_members.Add((m_agent, group));

            AssertOk(Ais("PATCH", "item/" + m_shirt.ID, GroupPatch(group, true)));

            Assert.That(m_store.Item(m_shirt.ID).GroupID, Is.EqualTo(group));
            Assert.That(m_store.Item(m_shirt.ID).GroupOwned, Is.True, "the flag is set for a group the agent is in");
        }

        [Test]
        public void ANonMembersPatchOfAnItemsGroupIsKeptAsStoredAndLogged()
        {
            UUID stored = UUID.Random();
            UUID other = UUID.Random();
            InGroup(m_shirt, stored);
            m_members.Add((m_agent, stored));   // a member of the group it already has, not of the one asked for

            using (LogCapture log = new LogCapture())
            {
                OSDMap body = GroupPatch(other, true);
                body["name"] = OSD.FromString("renamed while sharing");
                body["desc"] = OSD.FromString("a new description");
                ((OSDMap)body["permissions"])["everyone_mask"] = OSD.FromInteger((int)PermissionMask.Copy);
                AisResult change = Ais("PATCH", "item/" + m_shirt.ID, body);

                Assert.That(change.Status, Is.EqualTo(200), "the other fields are applied; the answer shows the item as stored");
                Assert.That(m_store.Item(m_shirt.ID).Name, Is.EqualTo("renamed while sharing"), "the name is stored");
                Assert.That(m_store.Item(m_shirt.ID).Description, Is.EqualTo("a new description"), "the description is stored");
                Assert.That(m_store.Item(m_shirt.ID).EveryOnePermissions, Is.EqualTo((uint)PermissionMask.Copy), "a permission mask is stored");
                Assert.That(log.All, Does.Contain(m_agent.ToString()).And.Contain(m_shirt.ID.ToString()), "ids only");
            }
            Assert.That(m_store.Item(m_shirt.ID).GroupID, Is.EqualTo(stored), "a group the agent is not in is not set");
            Assert.That(m_store.Item(m_shirt.ID).GroupOwned, Is.False);
            Assert.That(m_memberLookups, Is.GreaterThan(0), "the membership source was asked, not assumed");
        }

        [Test]
        public void AnotherAgentsMembershipDoesNotCount()
        {
            UUID group = UUID.Random();
            m_members.Add((UUID.Random(), group));   // someone else is in the group

            Ais("PATCH", "item/" + m_shirt.ID, GroupPatch(group));

            Assert.That(m_store.Item(m_shirt.ID).GroupID, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void TheGroupOwnedFlagOfAnItemInAGroupTheAgentLeftCannotBeSet()
        {
            UUID group = UUID.Random();
            InGroup(m_shirt, group);   // shared while a member; the agent is not a member now

            Ais("PATCH", "item/" + m_shirt.ID, GroupPatch(group, true));

            Assert.That(m_store.Item(m_shirt.ID).GroupOwned, Is.False, "the flag needs a group the agent is in now");
            Assert.That(m_store.Item(m_shirt.ID).GroupID, Is.EqualTo(group), "and changes nothing else");
        }

        [Test]
        public void AClearIsAlwaysAllowedAndAsksNothing()
        {
            UUID group = UUID.Random();
            InGroup(m_shirt, group, owned: true);
            m_memberFailure = new InvalidOperationException("the database is away");

            AssertOk(Ais("PATCH", "item/" + m_shirt.ID, GroupPatch(UUID.Zero)));

            Assert.That(m_store.Item(m_shirt.ID).GroupID, Is.EqualTo(UUID.Zero));
            Assert.That(m_store.Item(m_shirt.ID).GroupOwned, Is.False);
            Assert.That(m_memberLookups, Is.EqualTo(0), "no lookup to clear");
        }

        [Test]
        public void AnUpdateThatDoesNotChangeTheGroupAsksNothing()
        {
            UUID group = UUID.Random();
            InGroup(m_shirt, group, owned: true);
            m_memberFailure = new InvalidOperationException("the database is away");

            // A rename, and the whole item as a viewer sends it: the stored group and flag echoed back.
            AssertOk(Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["name"] = OSD.FromString("renamed") }));
            AssertOk(Ais("PATCH", "item/" + m_shirt.ID, GroupPatch(group, true)));
            AssertOk(Ais("PATCH", "item/" + m_box.ID, new OSDMap { ["name"] = OSD.FromString("renamed box") }));

            Assert.That(m_memberLookups, Is.EqualTo(0), "the common update costs no query");
            Assert.That(m_store.Item(m_shirt.ID).Name, Is.EqualTo("renamed"));
            Assert.That(m_store.Item(m_shirt.ID).GroupID, Is.EqualTo(group));
        }

        [Test]
        public void AWornItemsGroupChangeUsesTheSameTestAndItsPermissionChangeIsStillRefused()
        {
            UUID member = UUID.Random();
            UUID outsider = UUID.Random();
            m_members.Add((m_agent, member));
            m_worn.Add(m_box.ID);

            AssertOk(Ais("PATCH", "item/" + m_box.ID, GroupPatch(member)));
            Assert.That(m_store.Item(m_box.ID).GroupID, Is.EqualTo(member), "a worn item may be shared to a group the agent is in");

            Ais("PATCH", "item/" + m_box.ID, GroupPatch(outsider));
            Assert.That(m_store.Item(m_box.ID).GroupID, Is.EqualTo(member), "and not to one it is not in");

            // A permission change on a worn item is refused; the two rule calls of one update ask the source at most once.
            m_memberLookups = 0;
            OSDMap both = GroupPatch(member);
            ((OSDMap)both["permissions"])["group_mask"] = OSD.FromInteger(1);
            Assert.That(Ais("PATCH", "item/" + m_box.ID, both).Status, Is.EqualTo(403), "no permission change while worn");
            Assert.That(m_memberLookups, Is.LessThanOrEqualTo(1), "the answer is read once for the two checks of one update");
            Assert.That(m_store.Item(m_box.ID).GroupPermissions, Is.EqualTo(0u));
        }

        [Test]
        public void AMembershipLookupThatFailsRefusesTheGroupChangeAndNeverSetsTheGroup()
        {
            UUID group = UUID.Random();
            m_members.Add((m_agent, group));   // a member, but it cannot be verified
            m_memberFailure = new InvalidOperationException("Access denied for user 'secret-user' using password 'hunter2'");

            using (LogCapture log = new LogCapture())
            {
                AisResult result = Ais("PATCH", "item/" + m_shirt.ID, GroupPatch(group, true));

                Assert.That(result.Status, Is.EqualTo(503), "cannot verify: the call is refused, not allowed");
                Assert.That(Map(result)["message"].AsString(), Does.Not.Contain("secret-user").And.Not.Contain("hunter2"));
                Assert.That(log.All, Does.Contain(m_agent.ToString()).And.Contain(group.ToString()).And.Contain(m_shirt.ID.ToString()));
                Assert.That(log.All, Does.Not.Contain("hunter2").And.Not.Contain("secret-user"), "ids and the exception's type only");
            }
            Assert.That(m_store.Item(m_shirt.ID).GroupID, Is.EqualTo(UUID.Zero), "nothing was stored");
            Assert.That(m_store.Item(m_shirt.ID).GroupOwned, Is.False);
        }

        [Test]
        public void ARefusedGroupChangeAppliesNoOtherField()
        {
            UUID group = UUID.Random();
            m_memberFailure = new InvalidOperationException("away");
            OSDMap body = GroupPatch(group);
            body["name"] = OSD.FromString("not stored");

            Assert.That(Ais("PATCH", "item/" + m_shirt.ID, body).Status, Is.EqualTo(503));

            Assert.That(m_store.Item(m_shirt.ID).Name, Is.EqualTo("shirt"), "the whole update is refused");
        }

        [Test]
        public void WithNoMembershipSourceAChangeToAnotherGroupIsKept()
        {
            AisService without = new AisService(new CheckedInventoryStorage(m_store), m_library, agent => m_worn, 1000);

            AisResult result = without.Handle(new AisRequest
            {
                Method = "PATCH", AgentId = m_agent, SecureSessionId = m_session, Path = new[] { "item", m_shirt.ID.ToString() },
                Body = GroupPatch(UUID.Random()),
            });

            Assert.That(result.Status, Is.EqualTo(200));
            Assert.That(m_store.Item(m_shirt.ID).GroupID, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void TheLibraryIsReadThroughTheLibraryCapabilityAndCannotBeChanged()
        {
            OSDMap root = Map(Ais("GET", "category/root/children", query: "depth=50", library: true));
            Assert.That(root["category_id"].AsUUID(), Is.EqualTo(m_library.ID));
            OSDMap clothing = (OSDMap)((OSDMap)Embedded(root)["categories"])[m_libClothing.ID.ToString()];
            Assert.That(((OSDMap)Embedded(clothing)["items"]).ContainsKey(m_libItem.ID.ToString()), Is.True);
            Assert.That(Map(Ais("GET", "item/" + m_libItem.ID, library: true))["name"].AsString(), Is.EqualTo("library shirt"));

            Assert.That(Ais("DELETE", "category/" + m_libClothing.ID, library: true).Status, Is.EqualTo(403));
            Assert.That(Ais("PATCH", "item/" + m_libItem.ID, new OSDMap(), library: true).Status, Is.EqualTo(403));
        }

        // ---- the library through the inventory capability: Firestorm asks InventoryAPIv3 for a library folder (handoff brief 59 review) ----
        // Its AIS fetch picks the library capability only for a folder owned by Second Life's library owner, and Halcyon's library has
        // another owner, so the viewer asks the agent's own capability for library folders and items.

        [Test]
        public void ALibraryFolderAskedOfTheInventoryCapabilityIsAnsweredWithItsItemsAndSubfolders()
        {
            AisResult result = Ais("GET", "category/" + m_libClothing.ID + "/children", query: "depth=0");
            AssertOk(result);
            OSDMap folder = Map(result);
            Assert.That(folder["category_id"].AsUUID(), Is.EqualTo(m_libClothing.ID));
            Assert.That(folder["agent_id"].AsUUID(), Is.EqualTo(m_library.Owner), "the library's owner, as the library capability says");
            Assert.That(folder["parent_id"].AsUUID(), Is.EqualTo(m_library.ID));
            OSDMap embedded = Embedded(folder);
            Assert.That(((OSDMap)embedded["items"]).ContainsKey(m_libItem.ID.ToString()), Is.True);
            Assert.That(((OSDMap)embedded["categories"]).ContainsKey(m_libSub.ID.ToString()), Is.True);
            // the same answer as the library capability gives
            Assert.That(OSDParser.SerializeLLSDXmlString(result.Body),
                Is.EqualTo(OSDParser.SerializeLLSDXmlString(Ais("GET", "category/" + m_libClothing.ID + "/children", query: "depth=0", library: true).Body)));
        }

        [Test]
        public void TheLibraryRootByIdAndTheDepthsAViewerAsksFor()
        {
            // depth 0: the root's own items and folders, the folders without contents; 1: their contents too; 2: and theirs.
            OSDMap root0 = Map(Ais("GET", "category/" + m_library.ID + "/children", query: "depth=0"));
            Assert.That(root0["category_id"].AsUUID(), Is.EqualTo(m_library.ID));
            OSDMap clothing0 = (OSDMap)((OSDMap)Embedded(root0)["categories"])[m_libClothing.ID.ToString()];
            Assert.That(clothing0.ContainsKey("_embedded"), Is.False);

            OSDMap clothing1 = (OSDMap)((OSDMap)Embedded(Map(Ais("GET", "category/" + m_library.ID + "/children", query: "depth=1")))["categories"])[m_libClothing.ID.ToString()];
            Assert.That(((OSDMap)Embedded(clothing1)["items"]).ContainsKey(m_libItem.ID.ToString()), Is.True);
            OSDMap sub1 = (OSDMap)((OSDMap)Embedded(clothing1)["categories"])[m_libSub.ID.ToString()];
            Assert.That(sub1.ContainsKey("_embedded"), Is.False);

            OSDMap clothing2 = (OSDMap)((OSDMap)Embedded(Map(Ais("GET", "category/" + m_library.ID + "/children", query: "depth=2")))["categories"])[m_libClothing.ID.ToString()];
            OSDMap sub2 = (OSDMap)((OSDMap)Embedded(clothing2)["categories"])[m_libSub.ID.ToString()];
            Assert.That(((OSDMap)Embedded(sub2)["items"]).ContainsKey(m_libSubItem.ID.ToString()), Is.True);

            // the viewer's recursive request: depth 50
            OSDMap all = Map(Ais("GET", "category/" + m_library.ID + "/children", query: "depth=50"));
            Assert.That(OSDParser.SerializeLLSDXmlString(all),
                Is.EqualTo(OSDParser.SerializeLLSDXmlString(Map(Ais("GET", "category/root/children", query: "depth=50", library: true)))));
        }

        [Test]
        public void TheRootAliasOnTheInventoryCapabilityIsStillTheAgentsOwnRoot()
        {
            Assert.That(Map(Ais("GET", "category/root/children", query: "depth=0"))["category_id"].AsUUID(), Is.EqualTo(m_root.ID));
        }

        [Test]
        public void ALibraryItemAskedOfTheInventoryCapabilityIsAnswered()
        {
            AisResult result = Ais("GET", "item/" + m_libItem.ID);
            AssertOk(result);
            Assert.That(Map(result)["name"].AsString(), Is.EqualTo("library shirt"));
            Assert.That(Map(result)["agent_id"].AsUUID(), Is.EqualTo(m_library.Owner));
            Assert.That(((OSDMap)Map(result)["permissions"])["owner_id"].AsUUID(), Is.EqualTo(m_library.Owner));
            Assert.That(OSDParser.SerializeLLSDXmlString(result.Body), Is.EqualTo(OSDParser.SerializeLLSDXmlString(Ais("GET", "item/" + m_libItem.ID, library: true).Body)));
            AssertOk(Ais("GET", "item/" + m_libSubItem.ID));
        }

        [Test]
        public void EveryWriteAgainstALibraryIdOnTheInventoryCapabilityIsRefusedAndChangesNothing()
        {
            string[] verbs = { "POST", "PUT", "PATCH", "DELETE", "COPY", "MOVE" };
            string[] paths =
            {
                "category/" + m_libClothing.ID, "category/" + m_libClothing.ID + "/children", "category/" + m_libClothing.ID + "/links",
                "category/" + m_library.ID, "item/" + m_libItem.ID, "item/" + m_libSubItem.ID,
            };
            int folders = m_store.GetAllFolders(m_agent).Count;
            foreach (string path in paths)
            {
                foreach (string verb in verbs)
                {
                    AisResult result = Ais(verb, path, new OSDMap { ["name"] = OSD.FromString("changed") }, destination: m_clothing.ID.ToString());
                    Assert.That(result.Status, Is.EqualTo(403), verb + " " + path + ": " + OSDParser.SerializeLLSDXmlString(result.Body));
                }
            }
            Assert.That(m_libItem.Name, Is.EqualTo("library shirt"));
            Assert.That(m_libClothing.Name, Is.EqualTo("Clothing"));
            Assert.That(m_libClothing.Items.Count, Is.EqualTo(1));
            Assert.That(m_store.GetAllFolders(m_agent).Count, Is.EqualTo(folders), "nothing copied into the agent's inventory");
        }

        [Test]
        public void AnUnknownIdIsStill404OnTheInventoryCapability()
        {
            Assert.That(Ais("GET", "category/" + UUID.Random() + "/children", query: "depth=0").Status, Is.EqualTo(404));
            Assert.That(Ais("GET", "item/" + UUID.Random()).Status, Is.EqualTo(404));
            Assert.That(Ais("POST", "category/" + UUID.Random(), new OSDMap()).Status, Is.EqualTo(404));
        }

        [Test]
        public void AnotherAgentsFolderAndItemAreStillNotFoundAndTheLibraryFallbackReachesOnlyTheLibrary()
        {
            UUID other = UUID.Random();
            Assert.That(Ais("GET", "category/" + m_objects.ID + "/children", query: "depth=1", agent: other).Status, Is.EqualTo(404));
            Assert.That(Ais("GET", "item/" + m_shirt.ID, agent: other).Status, Is.EqualTo(404));
            Assert.That(Ais("GET", "category/" + m_objects.ID + "/children", query: "depth=1").Status, Is.EqualTo(200), "its own owner still reads it");
            // and the library capability still knows nothing of an agent's folders
            Assert.That(Ais("GET", "category/" + m_objects.ID + "/children", query: "depth=1", library: true).Status, Is.EqualTo(404));
        }

        // ---- folder writes ----

        [Test]
        public void CreatingAFolderAssignsItsIdAndReportsTheParentsNewVersion()
        {
            OSDMap body = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("New Folder"), ["type_default"] = OSD.FromInteger(-1), ["category_id"] = OSD.FromUUID(UUID.Zero) } } };
            AisResult result = Ais("POST", "category/" + m_objects.ID, body, "tid=" + UUID.Random());
            AssertOk(result);

            OSDMap map = Map(result);
            UUID created = ((OSDArray)map["_created_categories"])[0].AsUUID();
            Assert.That(created, Is.Not.EqualTo(UUID.Zero));
            Assert.That(m_store.Folder(created).ParentID, Is.EqualTo(m_objects.ID));
            Assert.That(((OSDMap)map["_updated_category_versions"])[m_objects.ID.ToString()].AsInteger(), Is.EqualTo(2));
            Assert.That(m_store.VersionOf(m_objects.ID), Is.EqualTo(2));

            OSDMap category = (OSDMap)((OSDMap)Embedded(map)["categories"])[created.ToString()];
            Assert.That(category["name"].AsString(), Is.EqualTo("New Folder"));
            Assert.That(category["version"].AsInteger(), Is.EqualTo(1));
            Assert.That(Embedded(category).Count, Is.EqualTo(3), "an empty folder the viewer can count");
        }

        [Test]
        public void TheFolderRulesRefuseACreateThroughAis()
        {
            OSDMap secondCof = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("Current Outfit"), ["type_default"] = OSD.FromInteger((int)FolderType.CurrentOutfit) } } };
            Assert.That(Ais("POST", "category/" + m_root.ID, secondCof).Status, Is.EqualTo(403));
            OSDMap aRoot = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("x"), ["type_default"] = OSD.FromInteger(8) } } };
            Assert.That(Ais("POST", "category/" + m_objects.ID, aRoot).Status, Is.EqualTo(403));
            Assert.That(m_store.FoldersIn(m_root.ID).Count, Is.EqualTo(6));
        }

        [Test]
        public void AFolderCreatedThenRenamedKeepsItsIdAndRaisesItsVersion()
        {
            OSDMap body = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("New Folder"), ["type_default"] = OSD.FromInteger(-1) } } };
            UUID created = ((OSDArray)Map(Ais("POST", "category/" + m_objects.ID, body))["_created_categories"])[0].AsUUID();

            AisResult renamed = Ais("PATCH", "category/" + created, new OSDMap { ["name"] = OSD.FromString("Renamed"), ["type"] = OSD.FromInteger(-1), ["parent_id"] = OSD.FromUUID(m_objects.ID) });
            AssertOk(renamed);
            Assert.That(Map(renamed)["name"].AsString(), Is.EqualTo("Renamed"));
            Assert.That(((OSDMap)Map(renamed)["_updated_category_versions"])[created.ToString()].AsInteger(), Is.EqualTo(2));
            Assert.That(m_store.Folder(created).Name, Is.EqualTo("Renamed"));
        }

        [Test]
        public void AnUpdateWhoseTypeOrParentIsRefusedAppliesTheNameAndAnswersTheFolderAsStored()
        {
            AisResult retype = Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["name"] = OSD.FromString("A2"), ["type_default"] = OSD.FromInteger((int)FolderType.CurrentOutfit), ["parent_id"] = OSD.FromUUID(m_root.ID) });
            AssertOk(retype);
            Assert.That(Map(retype)["name"].AsString(), Is.EqualTo("A2"));
            Assert.That(Map(retype)["type_default"].AsInteger(), Is.EqualTo(-1), "not a second current outfit folder");
            Assert.That(Map(retype)["parent_id"].AsUUID(), Is.EqualTo(m_objects.ID));

            AisResult intoSubtree = Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["parent_id"] = OSD.FromUUID(m_c.ID) });
            AssertOk(intoSubtree);
            Assert.That(m_store.Folder(m_a.ID).ParentID, Is.EqualTo(m_objects.ID));
        }

        [Test]
        public void APatchWithAnotherParentMovesTheFolderAndRaisesBothParents()
        {
            AisResult moved = Ais("PATCH", "category/" + m_c.ID, new OSDMap { ["parent_id"] = OSD.FromUUID(m_a.ID) });
            AssertOk(moved);
            OSDMap versions = (OSDMap)Map(moved)["_updated_category_versions"];
            Assert.That(versions.Keys, Is.EquivalentTo(new[] { m_c.ID.ToString(), m_a.ID.ToString(), m_b.ID.ToString() }));
            Assert.That(m_store.Folder(m_c.ID).ParentID, Is.EqualTo(m_a.ID));
        }

        [Test]
        public void RemovingAFolderListsWhatWentAndASecondRemoveIsGone()
        {
            AisResult removed = Ais("DELETE", "category/" + m_a.ID);
            AssertOk(removed);
            Assert.That(((OSDArray)Map(removed)["_categories_removed"]).Select(o => o.AsUUID()), Is.EquivalentTo(new[] { m_a.ID, m_b.ID, m_c.ID }));
            Assert.That(((OSDArray)Map(removed)["_category_items_removed"]).Select(o => o.AsUUID()), Is.EquivalentTo(new[] { m_box.ID }));
            Assert.That(((OSDMap)Map(removed)["_updated_category_versions"])[m_objects.ID.ToString()].AsInteger(), Is.EqualTo(2));
            Assert.That(m_store.HasItem(m_box.ID), Is.False);

            Assert.That(Ais("DELETE", "category/" + m_a.ID).Status, Is.EqualTo(410));
        }

        [Test]
        public void TheRootAndSystemFoldersCannotBeRemoved()
        {
            Assert.That(Ais("DELETE", "category/" + m_root.ID).Status, Is.EqualTo(403));
            Assert.That(Ais("DELETE", "category/" + m_cof.ID).Status, Is.EqualTo(403));
            Assert.That(Ais("DELETE", "category/" + m_root.ID + "/children").Status, Is.EqualTo(403));
            Assert.That(m_store.HasFolder(m_cof.ID), Is.True);
        }

        [Test]
        public void PurgingTheTrashEmptiesItAndRaisesItsVersion()
        {
            InventoryFolderBase old = Folder("old", -1, m_trash);
            InventoryItemBase junk = Item("junk", old, AssetType.Notecard, InventoryType.Notecard);

            AisResult purged = Ais("DELETE", "category/trash/children");
            AssertOk(purged);
            Assert.That(((OSDArray)Map(purged)["_categories_removed"]).Select(o => o.AsUUID()), Is.EquivalentTo(new[] { old.ID }));
            Assert.That(((OSDArray)Map(purged)["_category_items_removed"]).Select(o => o.AsUUID()), Is.EquivalentTo(new[] { junk.ID }));
            Assert.That(((OSDMap)Map(purged)["_updated_category_versions"])[m_trash.ID.ToString()].AsInteger(), Is.EqualTo(2));
            Assert.That(m_store.HasFolder(m_trash.ID), Is.True);
            Assert.That(m_store.HasFolder(old.ID), Is.False);
        }

        // ---- links and the current outfit ----

        [Test]
        public void WearingCreatesALinkInTheCurrentOutfitWithItsTargetAndRaisesItsVersion()
        {
            OSDMap body = new OSDMap { ["links"] = new OSDArray { Link(m_shirt.ID, AssetType.Link, "shirt") } };
            AisResult result = Ais("POST", "category/" + m_cof.ID, body);
            AssertOk(result);

            UUID link = ((OSDArray)Map(result)["_created_items"])[0].AsUUID();
            OSDMap linkMap = (OSDMap)((OSDMap)Embedded(Map(result))["links"])[link.ToString()];
            Assert.That(linkMap["linked_id"].AsUUID(), Is.EqualTo(m_shirt.ID));
            Assert.That(((OSDMap)Embedded(linkMap)["item"])["item_id"].AsUUID(), Is.EqualTo(m_shirt.ID));
            Assert.That(((OSDMap)Map(result)["_updated_category_versions"])[m_cof.ID.ToString()].AsInteger(), Is.EqualTo(2));

            OSDMap cof = Map(Ais("GET", "category/current/links"));
            Assert.That(cof["category_id"].AsUUID(), Is.EqualTo(m_cof.ID));
            Assert.That(cof["version"].AsInteger(), Is.EqualTo(2));
            Assert.That(((OSDMap)Embedded(cof)["links"]).ContainsKey(link.ToString()), Is.True);
            Assert.That(m_store.Item(link).AssetType, Is.EqualTo((int)AssetType.Link));
            Assert.That(m_store.Item(link).CreatorId, Is.EqualTo(m_agent.ToString()));
        }

        [Test]
        public void AFolderLinkInTheCurrentOutfitReplacesTheOneThere()
        {
            Ais("POST", "category/" + m_cof.ID, new OSDMap { ["links"] = new OSDArray { Link(m_a.ID, AssetType.LinkFolder) } });
            AisResult second = Ais("POST", "category/" + m_cof.ID, new OSDMap { ["links"] = new OSDArray { Link(m_b.ID, AssetType.LinkFolder) } });
            AssertOk(second);

            Assert.That(((OSDArray)Map(second)["_category_items_removed"]).Count, Is.EqualTo(1));
            List<InventoryItemBase> links = m_store.ItemsIn(m_cof.ID);
            Assert.That(links.Select(l => l.AssetID), Is.EquivalentTo(new[] { m_b.ID }));
        }

        [Test]
        public void SlammingTheCurrentOutfitReplacesItsLinksAndKeepsOtherFolders()
        {
            Ais("POST", "category/" + m_cof.ID, new OSDMap { ["links"] = new OSDArray { Link(m_shirt.ID, AssetType.Link) } });
            InventoryItemBase pants = Item("pants", m_clothing, AssetType.Clothing, InventoryType.Wearable);

            AisResult slam = Ais("PUT", "category/" + m_cof.ID + "/links", new OSDMap { ["links"] = new OSDArray { Link(pants.ID, AssetType.Link), Link(m_box.ID, AssetType.Link) } });
            AssertOk(slam);
            Assert.That(m_store.ItemsIn(m_cof.ID).Select(l => l.AssetID), Is.EquivalentTo(new[] { pants.ID, m_box.ID }));
            Assert.That(((OSDArray)Map(slam)["_category_items_removed"]).Count, Is.EqualTo(1));
            Assert.That(((OSDArray)Map(slam)["_created_items"]).Count, Is.EqualTo(2));
            Assert.That(m_store.HasItem(m_shirt.ID), Is.True, "the shirt itself stays");
        }

        [Test]
        public void SavingAnOutfitLeavesTheOtherOutfitsAlone()
        {
            // #153: saving an outfit damaged the others. Each save is a new folder under My Outfits and links in it.
            UUID first = SaveOutfit("First", m_shirt.ID);
            UUID second = SaveOutfit("Second", m_box.ID);

            Assert.That(m_store.ItemsIn(first).Select(l => l.AssetID), Is.EquivalentTo(new[] { m_shirt.ID }));
            Assert.That(m_store.ItemsIn(second).Select(l => l.AssetID), Is.EquivalentTo(new[] { m_box.ID }));
            Assert.That(m_store.FoldersIn(m_outfits.ID).Select(f => f.Name), Is.EquivalentTo(new[] { "First", "Second" }));
            Assert.That(m_store.Folder(m_root.ID).ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(m_store.FoldersIn(m_root.ID).Count, Is.EqualTo(6));
        }

        private UUID SaveOutfit(string name, UUID item)
        {
            OSDMap folder = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString(name), ["type_default"] = OSD.FromInteger((int)FolderType.Outfit) } } };
            UUID created = ((OSDArray)Map(Ais("POST", "category/" + m_outfits.ID, folder))["_created_categories"])[0].AsUUID();
            AssertOk(Ais("POST", "category/" + created, new OSDMap { ["links"] = new OSDArray { Link(item, AssetType.Link) } }));
            return created;
        }

        [Test]
        public void TakingOffRemovesTheLinkAndASecondRemoveIsGone()
        {
            UUID link = ((OSDArray)Map(Ais("POST", "category/" + m_cof.ID, new OSDMap { ["links"] = new OSDArray { Link(m_shirt.ID, AssetType.Link) } }))["_created_items"])[0].AsUUID();

            AisResult removed = Ais("DELETE", "item/" + link);
            AssertOk(removed);
            Assert.That(((OSDArray)Map(removed)["_removed_items"])[0].AsUUID(), Is.EqualTo(link));
            Assert.That(((OSDMap)Map(removed)["_updated_category_versions"])[m_cof.ID.ToString()].AsInteger(), Is.EqualTo(3));
            Assert.That(Ais("DELETE", "item/" + link).Status, Is.EqualTo(410));
        }

        private static OSDMap SettingsSpec(int subType, string name = "My settings", OSD type = null, OSD invType = null, UUID? forgedAsset = null)
        {
            // As LLViewerInventoryItem::asLLSD writes a new settings item: type 56, inv_type 25, the sub type in flags, the next owner's mask.
            OSDMap spec = new OSDMap
            {
                ["name"] = OSD.FromString(name), ["desc"] = OSD.FromString("(No Description)"), ["type"] = type ?? OSD.FromInteger(56), ["inv_type"] = invType ?? OSD.FromInteger(25),
                ["flags"] = OSD.FromInteger(subType), ["permissions"] = new OSDMap { ["next_owner_mask"] = OSD.FromInteger((int)PermissionMask.All) },
            };
            if (forgedAsset != null)
                spec["asset_id"] = OSD.FromUUID(forgedAsset.Value);
            return spec;
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void ASettingsItemIsCreatedThroughAisWithTheDefaultAssetOfItsKind(int subType)
        {
            int before = Map(Ais("GET", "category/" + m_objects.ID + "/children", query: "depth=0"))["version"].AsInteger();

            AisResult result = Ais("POST", "category/" + m_objects.ID, new OSDMap { ["items"] = new OSDArray { SettingsSpec(subType, forgedAsset: UUID.Random()) } });

            AssertOk(result);
            UUID id = ((OSDArray)Map(result)["_created_items"])[0].AsUUID();
            InventoryItemBase stored = m_store.Item(id);
            Assert.That(stored.AssetType, Is.EqualTo(56));
            Assert.That(stored.InvType, Is.EqualTo(25));
            Assert.That(stored.Flags & 0xff, Is.EqualTo((uint)subType), "the sub type is in the flags");
            Assert.That(stored.AssetID, Is.EqualTo(Halcyon.Framework.DefaultSettingsAssets.ForSubType(subType)), "the default of its kind, whatever asset the request named");
            Assert.That(stored.Folder, Is.EqualTo(m_objects.ID));
            Assert.That(stored.CreatorId, Is.EqualTo(m_agent.ToString()));
            Assert.That(stored.Name, Is.EqualTo("My settings"));
            Assert.That(stored.NextPermissions, Is.EqualTo((uint)PermissionMask.All));
            Assert.That(((OSDMap)Embedded(Map(result))["items"]).ContainsKey(id.ToString()), Is.True, "the answer carries the new item");
            Assert.That(((OSDMap)Map(result)["_updated_category_versions"])[m_objects.ID.ToString()].AsInteger(), Is.GreaterThan(before));
        }

        [Test]
        public void ASettingsItemMayBeNamedByTypeNameAndAnUnknownSubTypeOrAnyOtherItemIsRefusedWithNothingCreated()
        {
            AssertOk(Ais("POST", "category/" + m_objects.ID, new OSDMap { ["items"] = new OSDArray { SettingsSpec(1, "By name", OSD.FromString("settings"), OSD.FromString("settings")) } }));

            int count = m_store.ItemsIn(m_objects.ID).Count;
            Assert.That(Ais("POST", "category/" + m_objects.ID, new OSDMap { ["items"] = new OSDArray { SettingsSpec(3) } }).Status, Is.EqualTo(400), "no sub type 3");
            Assert.That(Ais("POST", "category/" + m_objects.ID, new OSDMap { ["items"] = new OSDArray { SettingsSpec(0, invType: OSD.FromInteger(7)) } }).Status, Is.EqualTo(400), "settings asset type, notecard inventory type");
            Assert.That(Ais("POST", "category/" + m_objects.ID, new OSDMap { ["items"] = new OSDArray { SettingsSpec(0, type: OSD.FromInteger(7)) } }).Status, Is.EqualTo(400), "a notecard asset type is still not made through AIS");
            Assert.That(Ais("POST", "category/" + m_objects.ID, new OSDMap { ["items"] = new OSDArray { SettingsSpec(0), SettingsSpec(9) } }).Status, Is.EqualTo(400), "one bad item and none is made");
            Assert.That(m_store.ItemsIn(m_objects.ID).Count, Is.EqualTo(count));
        }

        [Test]
        public void ASettingsItemCannotBeMadeInTheLibraryOrSomeoneElsesFolder()
        {
            Assert.That(Ais("POST", "category/" + m_objects.ID, new OSDMap { ["items"] = new OSDArray { SettingsSpec(0) } }, library: true).Status, Is.Not.EqualTo(200));
            Assert.That(Ais("POST", "category/" + m_objects.ID, new OSDMap { ["items"] = new OSDArray { SettingsSpec(0) } }, agent: UUID.Random()).Status, Is.Not.EqualTo(200));
        }

        [Test]
        public void ALinkWhoseTypeIsNotALinkIsRefusedAndNoItemsAreCreated()
        {
            Assert.That(Ais("POST", "category/" + m_cof.ID, new OSDMap { ["links"] = new OSDArray { Link(m_shirt.ID, AssetType.Clothing) } }).Status, Is.EqualTo(400));
            OSDMap item = new OSDMap { ["items"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("forged"), ["asset_id"] = OSD.FromUUID(UUID.Random()) } } };
            Assert.That(Ais("POST", "category/" + m_objects.ID, item).Status, Is.EqualTo(400));
            Assert.That(m_store.ItemsIn(m_objects.ID), Is.Empty);
        }

        // ---- item updates ----

        [Test]
        public void AnItemUpdateAppliesTheViewersFieldsLimitedByBaseAndKeepsTheRest()
        {
            uint basePerms = (uint)(PermissionMask.Copy | PermissionMask.Move | PermissionMask.Transfer);
            InventoryItemBase item = Item("note", m_objects, AssetType.Notecard, InventoryType.Notecard, basePerms);
            item.EveryOnePermissions = (uint)PermissionMask.Copy;
            m_store.Seed(item);

            OSDMap body = new OSDMap
            {
                ["name"] = OSD.FromString("renamed"),
                ["desc"] = OSD.FromString("words"),
                ["asset_id"] = OSD.FromUUID(UUID.Random()),
                ["type"] = OSD.FromString("object"),
                ["permissions"] = new OSDMap
                {
                    ["everyone_mask"] = OSD.FromInteger(0),
                    ["next_owner_mask"] = OSD.FromInteger(unchecked((int)0x7FFFFFFF)),
                    ["base_mask"] = OSD.FromInteger(unchecked((int)0x7FFFFFFF)),
                },
                ["sale_info"] = new OSDMap { ["sale_price"] = OSD.FromInteger(10), ["sale_type"] = OSD.FromString("copy") },
            };
            AisResult result = Ais("PATCH", "item/" + item.ID, body);
            AssertOk(result);

            InventoryItemBase stored = m_store.Item(item.ID);
            Assert.That(stored.Name, Is.EqualTo("renamed"));
            Assert.That(stored.Description, Is.EqualTo("words"));
            Assert.That(stored.AssetID, Is.EqualTo(item.AssetID), "the asset changes only with an upload");
            Assert.That(stored.AssetType, Is.EqualTo((int)AssetType.Notecard));
            Assert.That(stored.BasePermissions, Is.EqualTo(basePerms));
            Assert.That(stored.NextPermissions, Is.EqualTo(basePerms), "limited by base");
            Assert.That(stored.EveryOnePermissions, Is.EqualTo(0u), "a zero mask means none");
            Assert.That(stored.SalePrice, Is.EqualTo(10));
            Assert.That(stored.SaleType, Is.EqualTo((byte)SaleType.Copy));
            Assert.That(((OSDMap)Map(result)["_updated_category_versions"])[m_objects.ID.ToString()].AsInteger(), Is.EqualTo(2));
        }

        [Test]
        public void ChangingAnObjectsPermissionsSetsTheSlamAndAWornObjectsAreRefused()
        {
            OSDMap next = new OSDMap { ["permissions"] = new OSDMap { ["next_owner_mask"] = OSD.FromInteger((int)(PermissionMask.Move | PermissionMask.Transfer)) } };

            m_worn.Add(m_box.ID);
            AisResult refused = Ais("PATCH", "item/" + m_box.ID, next);
            Assert.That(refused.Status, Is.EqualTo(403));
            Assert.That(Map(refused)["item_id"].AsUUID(), Is.EqualTo(m_box.ID), "the item as stored comes back");
            Assert.That(Map(refused)["message"].AsString(), Is.EqualTo(InventoryItemRules.WornPermissionsMessage));
            Assert.That(m_store.Item(m_box.ID).NextPermissions, Is.EqualTo(0x7FFFFFFFu));

            AssertOk(Ais("PATCH", "item/" + m_box.ID, new OSDMap { ["name"] = OSD.FromString("worn box") }));
            Assert.That(m_store.Item(m_box.ID).Name, Is.EqualTo("worn box"), "a worn item can still be renamed");

            m_worn.Clear();
            AssertOk(Ais("PATCH", "item/" + m_box.ID, next));
            InventoryItemBase stored = m_store.Item(m_box.ID);
            Assert.That(stored.NextPermissions, Is.EqualTo((uint)(PermissionMask.Move | PermissionMask.Transfer)));
            Assert.That(stored.CurrentPermissions & InventoryItemRules.SlamBit, Is.Not.EqualTo(0u));
            Assert.That(stored.Flags & (uint)InventoryItemFlags.ObjectSlamPerm, Is.Not.EqualTo(0u));
        }

        [Test]
        public void AnUpdateWithAHashIdSetsTheAssetTheRegionStoredForTheUpload()
        {
            UUID transaction = UUID.Random();
            AssertOk(Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["hash_id"] = OSD.FromUUID(transaction), ["flags"] = OSD.FromBinary(new byte[] { 0, 0, 0, 4 }) }));
            InventoryItemBase stored = m_store.Item(m_shirt.ID);
            Assert.That(stored.AssetID, Is.EqualTo(UUID.Combine(transaction, m_session)));
            Assert.That(stored.Flags, Is.EqualTo(4u), "flags as the four bytes viewers send");
        }

        /// <summary>The notecard record in memory: the rows by (asset, item), and a switch that makes a carry fail the way the real store does.</summary>
        private sealed class CarriedRows : MySQLNotecardRecords
        {
            public readonly Dictionary<(UUID Asset, UUID Item), NotecardEmbeddedRow> Rows = new Dictionary<(UUID, UUID), NotecardEmbeddedRow>();
            public bool Fail;
            public int Calls;

            public override void CarryRows(UUID fromNotecardAsset, UUID toNotecardAsset)
            {
                Calls++;
                if (Fail)
                    throw new NotecardRecordException();
                foreach (KeyValuePair<(UUID Asset, UUID Item), NotecardEmbeddedRow> row in Rows.Where(r => r.Key.Asset == fromNotecardAsset).ToList())
                    if (!Rows.ContainsKey((toNotecardAsset, row.Key.Item)))
                        Rows[(toNotecardAsset, row.Key.Item)] = row.Value;
            }
        }

        private AisService WithNotecardRecords(CarriedRows records)
        {
            m_ais = new AisService(new CheckedInventoryStorage(m_store), m_library, agent => m_worn, 1000, null, records);
            return m_ais;
        }

        private static NotecardEmbeddedRow EmbeddedRow(UUID saver)
        {
            return new NotecardEmbeddedRow
            {
                ItemId = UUID.Random(), AssetId = UUID.Random(), AssetType = (int)AssetType.Texture, InvType = (int)InventoryType.Texture, Name = "embedded", SaverId = saver,
                BaseMask = 0x7E000, CurrentMask = 0x7E000, NextMask = 0x7E000,
            };
        }

        [Test]
        public void AnUpdateWithAHashIdThatReplacesANotecardCarriesTheReplacedAssetsRowsToTheNewAsset()
        {
            // Rule (b) for a save the region never sees: the viewer uploaded the edited text over UDP and names it here.
            CarriedRows records = new CarriedRows();
            WithNotecardRecords(records);
            InventoryItemBase note = Item("a notecard", m_clothing, AssetType.Notecard, InventoryType.Notecard);
            NotecardEmbeddedRow earlier = EmbeddedRow(UUID.Random());
            records.Rows[(note.AssetID, earlier.ItemId)] = earlier;
            UUID transaction = UUID.Random();

            AssertOk(Ais("PATCH", "item/" + note.ID, new OSDMap { ["hash_id"] = OSD.FromUUID(transaction) }));

            UUID newAsset = UUID.Combine(transaction, m_session);
            Assert.That(m_store.Item(note.ID).AssetID, Is.EqualTo(newAsset));
            Assert.That(records.Rows[(newAsset, earlier.ItemId)], Is.SameAs(earlier), "the same row: the earlier saver and masks, whether or not anyone holds the original now");
        }

        [Test]
        public void ARowsCarryFailureRefusesTheUpdateAndTheNotecardKeepsItsAsset()
        {
            CarriedRows records = new CarriedRows { Fail = true };
            WithNotecardRecords(records);
            InventoryItemBase note = Item("a notecard", m_clothing, AssetType.Notecard, InventoryType.Notecard);

            AisResult result = Ais("PATCH", "item/" + note.ID, new OSDMap { ["hash_id"] = OSD.FromUUID(UUID.Random()), ["name"] = OSD.FromString("renamed too") });

            Assert.That(result.Status, Is.EqualTo(503), "fails closed: the change did not complete");
            Assert.That(m_store.Item(note.ID).AssetID, Is.EqualTo(note.AssetID), "nothing of the patch was applied");
            Assert.That(m_store.Item(note.ID).Name, Is.EqualTo("a notecard"));
        }

        [Test]
        public void AnUpdateWithAHashIdThatIsNotANotecardCarriesNothing()
        {
            CarriedRows records = new CarriedRows();
            WithNotecardRecords(records);

            AssertOk(Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["hash_id"] = OSD.FromUUID(UUID.Random()) }));

            Assert.That(records.Calls, Is.EqualTo(0));
        }

        [Test]
        public void AnUpdateOfANotecardWithNoHashIdCarriesNothing()
        {
            CarriedRows records = new CarriedRows();
            WithNotecardRecords(records);
            InventoryItemBase note = Item("a notecard", m_clothing, AssetType.Notecard, InventoryType.Notecard);

            AssertOk(Ais("PATCH", "item/" + note.ID, new OSDMap { ["name"] = OSD.FromString("renamed") }));

            Assert.That(records.Calls, Is.EqualTo(0));
        }

        [Test]
        public void AServiceWithNoNotecardRecordStillAppliesAHashIdUpdate()
        {
            InventoryItemBase note = Item("a notecard", m_clothing, AssetType.Notecard, InventoryType.Notecard);
            UUID transaction = UUID.Random();

            AssertOk(Ais("PATCH", "item/" + note.ID, new OSDMap { ["hash_id"] = OSD.FromUUID(transaction) }));

            Assert.That(m_store.Item(note.ID).AssetID, Is.EqualTo(UUID.Combine(transaction, m_session)));
        }

        [Test]
        public void AnUpdateWithAHashIdOfAnItemThatCannotBeModifiedIsRefused()
        {
            InventoryItemBase noMod = Item("no mod", m_clothing, AssetType.Clothing, InventoryType.Wearable, (uint)(PermissionMask.Copy | PermissionMask.Move | PermissionMask.Transfer));
            Assert.That(Ais("PATCH", "item/" + noMod.ID, new OSDMap { ["hash_id"] = OSD.FromUUID(UUID.Random()) }).Status, Is.EqualTo(403));
            Assert.That(m_store.Item(noMod.ID).AssetID, Is.EqualTo(noMod.AssetID));
        }

        [Test]
        public void AnItemUpdateWithAnotherParentMovesItAndRaisesBothFolders()
        {
            AisResult moved = Ais("PATCH", "item/" + m_box.ID, new OSDMap { ["parent_id"] = OSD.FromUUID(m_objects.ID) });
            AssertOk(moved);
            Assert.That(m_store.Item(m_box.ID).Folder, Is.EqualTo(m_objects.ID));
            Assert.That(((OSDMap)Map(moved)["_updated_category_versions"]).Keys, Is.EquivalentTo(new[] { m_objects.ID.ToString(), m_c.ID.ToString() }));

            InventoryFolderBase strangers = new InventoryFolderBase(UUID.Random(), "theirs", UUID.Random(), -1, UUID.Random(), 1);
            m_store.Seed(strangers);
            Assert.That(Ais("PATCH", "item/" + m_box.ID, new OSDMap { ["parent_id"] = OSD.FromUUID(strangers.ID) }).Status, Is.EqualTo(404));
            Assert.That(m_store.ItemsIn(strangers.ID), Is.Empty);
        }

        // ---- the library copy, orphans, failures ----

        [Test]
        public void CopyingALibraryFolderMakesTheAgentsOwnCopiesWithTheNextOwnersPermissions()
        {
            AisResult copied = Ais("COPY", "category/" + m_libClothing.ID, query: "tid=" + UUID.Random(), library: true, destination: m_clothing.ID.ToString());
            AssertOk(copied);

            OSDMap top = Map(copied);
            UUID copy = top["category_id"].AsUUID();
            Assert.That(top["parent_id"].AsUUID(), Is.EqualTo(m_clothing.ID));
            Assert.That(((OSDArray)top["_created_categories"]).Count, Is.EqualTo(2), "the folder and its subfolder");
            Assert.That(((OSDArray)top["_created_items"]).Count, Is.EqualTo(2));

            InventoryFolderBase stored = m_store.Folder(copy);
            Assert.That(stored.Owner, Is.EqualTo(m_agent));
            Assert.That(stored.Type, Is.EqualTo((short)FolderType.None), "a system type is copied as an ordinary folder");
            InventoryItemBase shirt = m_store.ItemsIn(copy).Single();
            Assert.That(shirt.Owner, Is.EqualTo(m_agent));
            Assert.That(shirt.AssetID, Is.EqualTo(m_libItem.AssetID));
            Assert.That(shirt.BasePermissions, Is.EqualTo(m_libItem.NextPermissions));
            Assert.That(shirt.CurrentPermissions, Is.EqualTo(m_libItem.NextPermissions));
            Assert.That(shirt.EveryOnePermissions, Is.EqualTo(m_libItem.NextPermissions));
            InventoryFolderBase outfit = m_store.FoldersIn(copy).Single();
            Assert.That(outfit.Type, Is.EqualTo((short)FolderType.Outfit), "an outfit stays an outfit");
        }

        [Test]
        public void ACopyOfALibraryItemHoldsNoRightTheLibraryItemsOwnBaseDoesNotHaveAndKeepsItsCreator()
        {
            // A library file that lists a next-owner mask beyond the item's base (ADR inventory/0005 point 7).
            uint limit = (uint)(PermissionMask.Copy | PermissionMask.Transfer);
            m_libSubItem.BasePermissions = limit;
            m_libSubItem.CurrentPermissions = limit;
            m_libSubItem.NextPermissions = 0x7FFFFFFF;
            m_libSubItem.EveryOnePermissions = 0x7FFFFFFF;

            AisResult copied = Ais("COPY", "category/" + m_libClothing.ID, query: "tid=" + UUID.Random(), library: true, destination: m_clothing.ID.ToString());
            AssertOk(copied);

            UUID outfitCopy = m_store.FoldersIn(Map(copied)["category_id"].AsUUID()).Single().ID;
            InventoryItemBase pants = m_store.ItemsIn(outfitCopy).Single();
            Assert.That(pants.Owner, Is.EqualTo(m_agent), "the copy is the agent's");
            Assert.That(pants.CreatorId, Is.EqualTo(m_libSubItem.CreatorId), "the library's creator is kept");
            Assert.That(pants.BasePermissions, Is.EqualTo(limit));
            Assert.That(pants.CurrentPermissions, Is.EqualTo(limit));
            Assert.That(pants.NextPermissions, Is.EqualTo(limit));
            Assert.That(pants.EveryOnePermissions & ~limit, Is.EqualTo(0u));
        }

        [Test]
        public void CopyingALibraryFolderWithDepthZeroLeavesItsSubfoldersOut()
        {
            AisResult copied = Ais("COPY", "category/" + m_libClothing.ID, query: "tid=" + UUID.Random() + ",depth=0", library: true, destination: m_clothing.ID.ToString());
            AssertOk(copied);
            UUID copy = Map(copied)["category_id"].AsUUID();
            Assert.That(m_store.FoldersIn(copy), Is.Empty);
            Assert.That(m_store.ItemsIn(copy).Count, Is.EqualTo(1));

            Assert.That(Ais("COPY", "category/" + m_libClothing.ID, library: true, destination: UUID.Random().ToString()).Status, Is.EqualTo(404));
            Assert.That(Ais("COPY", "category/" + m_libClothing.ID, library: true).Status, Is.EqualTo(400));
        }

        [Test]
        public void OrphansAreReportedWithNoParentSoTheViewerMovesThemToLostAndFound()
        {
            InventoryItemBase orphan = new InventoryItemBase(UUID.Random(), m_agent) { Name = "lost", Folder = UUID.Random(), CreatorId = m_agent.ToString(), AssetType = (int)AssetType.Notecard, InvType = (int)InventoryType.Notecard };
            m_store.Seed(orphan);

            OSDMap items = (OSDMap)Embedded(Map(Ais("GET", "orphans")))["items"];
            Assert.That(items.Keys, Is.EquivalentTo(new[] { orphan.ID.ToString() }));
            Assert.That(((OSDMap)items[orphan.ID.ToString()])["parent_id"].AsUUID(), Is.EqualTo(UUID.Zero));
        }

        private const string StoreDidNotComplete = "The inventory store did not complete the change.";

        [Test]
        public void AWriteTheStoreDidNotCompleteIs503WithTheFixedBody()
        {
            // The store throws InventoryStorageException when its transaction does not commit (brief 36): Handle answers it, a
            // 503 (the condition is temporary) with a fixed body that carries nothing of the store, not the 500 of a bug.
            m_store.FailWrites = true;
            AisResult[] failed =
            {
                Ais("POST", "category/" + m_objects.ID, new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("x") } } }),
                Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["name"] = OSD.FromString("x") }),
                Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["name"] = OSD.FromString("x") }),
                Ais("DELETE", "item/" + m_shirt.ID),
                Ais("DELETE", "category/" + m_a.ID),
                Ais("DELETE", "category/" + m_trash.ID + "/children"),
            };

            foreach (AisResult result in failed)
            {
                Assert.That(result.Status, Is.EqualTo(503));
                Assert.That(Map(result)["message"].AsString(), Is.EqualTo(StoreDidNotComplete));
            }
        }

        [Test]
        public void ARequestOfSeveralCallsThatLosesTheSecondIs503AndLeavesTheFirstChange()
        {
            // Not rolled back: each completed call is a whole, versioned change, and the 503 tells the viewer to refetch.
            int linksBefore = m_store.ItemsIn(m_cof.ID).Count;
            m_store.FailWritesAfter(1);

            AisResult result = Ais("POST", "category/" + m_cof.ID, new OSDMap { ["links"] = new OSDArray { Link(m_shirt.ID, AssetType.Link, "shirt"), Link(m_box.ID, AssetType.Link, "box") } });

            Assert.That(result.Status, Is.EqualTo(503));
            Assert.That(Map(result)["message"].AsString(), Is.EqualTo(StoreDidNotComplete));
            Assert.That(m_store.ItemsIn(m_cof.ID).Count, Is.EqualTo(linksBefore + 1), "the first link was made and stays");
        }

        [Test]
        public void AReadFailureOfTheStoreIsNotAWriteFailureAndKeepsItsOwnAnswer()
        {
            // Review of brief 36, A7: the 503 "did not complete the change" is for a failed write only. A read that throws the
            // same family (no root for the skeleton; "Unable to read item") goes up to the endpoint, which logs the whole exception
            // and answers 503 "could not be reached" as it always has.
            m_store.ReadFailure = new InventoryStorageException("Unable to read item (test)");

            Assert.That(() => Ais("GET", "category/root/children"), Throws.TypeOf<InventoryStorageException>());
        }

        [Test]
        public void ARefusalIsNotAFailureItKeepsItsStatusWhenTheStoreCannotWrite()
        {
            m_store.FailWrites = true;

            Assert.That(Ais("DELETE", "category/" + m_root.ID).Status, Is.EqualTo(403), "the rules refuse removing the root before the store is asked");
        }

        [Test]
        public void AStoreThatCannotBeReadThrowsForTheEndpointToAnswer503()
        {
            m_store.FailReads = true;
            Assert.Throws<InvalidOperationException>(() => Ais("GET", "category/root/children"));
        }

        [Test]
        public void TheCheckedStorageRefusesAnItemInAnotherAgentsFolder()
        {
            // Brief 29's finding: an item of one's own could be put in another agent's folder by naming it.
            InventoryFolderBase theirs = new InventoryFolderBase(UUID.Random(), "theirs", UUID.Random(), -1, UUID.Random(), 1);
            m_store.Seed(theirs);
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), m_agent) { Name = "grief", Folder = theirs.ID, CreatorId = m_agent.ToString() };

            Assert.Throws<InventorySecurityException>(() => new CheckedInventoryStorage(m_store).CreateItem(m_agent, item));
            Assert.That(m_store.HasItem(item.ID), Is.False);

            item.Folder = m_objects.ID;
            Assert.That(new CheckedInventoryStorage(m_store).CreateItem(m_agent, item).ContainsKey(m_objects.ID), Is.True);
        }

        [Test]
        public void ACheckedWriteOfARowThatIsNotThereIsAMissingRefusalNotANullReference()
        {
            // Brief 36, stage 3: callers that guard a write (the UDP handlers, the detach, the trash) catch the refusals; a missing
            // row was a NullReferenceException that no guard catches.
            CheckedInventoryStorage checkedStorage = new CheckedInventoryStorage(m_store);
            UUID nothing = UUID.Random();

            Assert.That(() => checkedStorage.PurgeItem(m_agent, nothing), Throws.TypeOf<InventoryObjectMissingException>());
            Assert.That(() => checkedStorage.SendItemToTrash(m_agent, nothing, m_trash.ID), Throws.TypeOf<InventoryObjectMissingException>());
            Assert.That(() => checkedStorage.PurgeFolderContents(m_agent, nothing), Throws.TypeOf<InventoryObjectMissingException>());
            Assert.That(() => checkedStorage.ModifyItem(m_agent, nothing, item => true), Throws.TypeOf<InventoryObjectMissingException>());
            Assert.That(() => checkedStorage.ModifyFolder(m_agent, nothing, folder => true), Throws.TypeOf<InventoryObjectMissingException>());
        }

        [Test]
        public void RequestsNoTargetViewerMakesAreNotServed()
        {
            Assert.That(Ais("GET", "category/" + m_root.ID + "/categories").Status, Is.EqualTo(404));
            Assert.That(Ais("COPY", "category/" + m_a.ID, destination: m_objects.ID.ToString()).Status, Is.EqualTo(405));
            Assert.That(Ais("GET", "something").Status, Is.EqualTo(404));
        }

        // ---- what the five retired UDP inventory writers' tests pinned, through AIS (docs/inventory/udp-writers-migration.md) ----

        private InventoryFolderBase TheirRoot()
        {
            InventoryFolderBase theirs = new InventoryFolderBase(UUID.Random(), "Their root", UUID.Random(), (short)FolderType.Root, UUID.Zero, 1);
            m_store.Seed(theirs);
            return theirs;
        }

        [Test]
        public void APatchOfTheRootKeepsItsParentAndTypeAndTakesTheNewName()
        {
            int folders = m_store.GetAllFolders(m_agent).Count;

            AisResult result = Ais("PATCH", "category/" + m_root.ID, new OSDMap { ["name"] = OSD.FromString("Renamed"), ["type_default"] = OSD.FromInteger((int)FolderType.Object), ["parent_id"] = OSD.FromUUID(m_objects.ID) });

            AssertOk(result);
            InventoryFolderBase root = m_store.Folder(m_root.ID);
            Assert.That(root.ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(root.Type, Is.EqualTo((short)FolderType.Root));
            Assert.That(root.Name, Is.EqualTo("Renamed"), "a rename still works when the rest is refused");
            Assert.That(m_store.GetAllFolders(m_agent).Count, Is.EqualTo(folders), "the account can still be read");
        }

        [Test]
        public void APatchWithAZeroParentOrAnUnsetOneLeavesTheParentAndAppliesTheName()
        {
            AssertOk(Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["name"] = OSD.FromString("still mine"), ["type_default"] = OSD.FromInteger(-1), ["parent_id"] = OSD.FromUUID(UUID.Zero) }));
            Assert.That(m_store.Folder(m_a.ID).ParentID, Is.EqualTo(m_objects.ID));
            Assert.That(m_store.Folder(m_a.ID).Name, Is.EqualTo("still mine"));

            AssertOk(Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["name"] = OSD.FromString("still mine, again") }));
            Assert.That(m_store.Folder(m_a.ID).ParentID, Is.EqualTo(m_objects.ID));
            Assert.That(m_store.GetAllFolders(m_agent).Count(f => f.ParentID == UUID.Zero), Is.EqualTo(1), "one root");
        }

        [Test]
        public void APatchCannotTouchAnotherAgentsFolderOrParentUnderOneThatIsNotTheAgents()
        {
            InventoryFolderBase theirs = TheirRoot();
            int folders = m_store.FoldersIn(m_objects.ID).Count;

            // A refused parent is the name-only update (as the UDP update was): answered with the folder as stored.
            AisResult intoTheirs = Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["name"] = OSD.FromString("A2"), ["parent_id"] = OSD.FromUUID(theirs.ID) });
            AssertOk(intoTheirs);
            Assert.That(Map(intoTheirs)["parent_id"].AsUUID(), Is.EqualTo(m_objects.ID), "another agent's folder as the parent");
            AssertOk(Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["parent_id"] = OSD.FromUUID(UUID.Random()) }));
            Assert.That(m_store.Folder(m_a.ID).ParentID, Is.EqualTo(m_objects.ID), "a parent that does not exist");
            Assert.That(m_store.Folder(m_a.ID).Name, Is.EqualTo("A2"));
            Assert.That(m_store.FoldersIn(theirs.ID), Is.Empty);

            Assert.That(Ais("PATCH", "category/" + theirs.ID, new OSDMap { ["name"] = OSD.FromString("mine now"), ["parent_id"] = OSD.FromUUID(m_objects.ID) }).Status, Is.EqualTo(404), "another agent's folder is not found");
            Assert.That(m_store.Folder(theirs.ID).ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(m_store.Folder(theirs.ID).Name, Is.EqualTo("Their root"));

            OSDMap create = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("planted"), ["type_default"] = OSD.FromInteger(-1) } } };
            Assert.That(Ais("POST", "category/" + theirs.ID, create).Status, Is.EqualTo(404), "no folder is created under another agent's folder");
            Assert.That(Ais("POST", "category/" + UUID.Random(), create).Status, Is.EqualTo(404), "none under a folder that does not exist");
            Assert.That(m_store.FoldersIn(theirs.ID), Is.Empty);
            Assert.That(m_store.FoldersIn(m_objects.ID).Count, Is.EqualTo(folders));
        }

        [Test]
        public void ARequestAboutAFolderThatDoesNotExistIsAnAnswerNotAnExceptionAndCreatesNothing()
        {
            UUID nothing = UUID.Random();
            int folders = m_store.GetAllFolders(m_agent).Count;

            Assert.That(Ais("PATCH", "category/" + nothing, new OSDMap { ["name"] = OSD.FromString("ghost"), ["parent_id"] = OSD.FromUUID(m_objects.ID) }).Status, Is.EqualTo(404));
            Assert.That(Ais("DELETE", "category/" + nothing).Status, Is.EqualTo(410));
            Assert.That(Ais("DELETE", "category/" + nothing + "/children").Status, Is.EqualTo(404));
            Assert.That(m_store.Folder(nothing), Is.Null);
            Assert.That(m_store.GetAllFolders(m_agent).Count, Is.EqualTo(folders));
        }

        [Test]
        public void AFolderOfTheAgentUnderAParentThatIsGoneIsRemovedLikeAnyOtherOfTheirFolders()
        {
            // The UDP purge refused it, but only through the handler's rule that a purge is of the trash or lost and found and what is under them
            // (decision 1 of docs/inventory/udp-writers-migration.md). It is the agent's own folder: the rules the service holds do not refuse it.
            InventoryFolderBase orphan = new InventoryFolderBase(UUID.Random(), "orphan", m_agent, -1, UUID.Random(), 1);
            m_store.Seed(orphan);
            InventoryItemBase inside = Item("inside", orphan, AssetType.Notecard, InventoryType.Notecard);

            AisResult removed = Ais("DELETE", "category/" + orphan.ID);

            AssertOk(removed);
            Assert.That(m_store.HasFolder(orphan.ID), Is.False);
            Assert.That(m_store.HasItem(inside.ID), Is.False);
            Assert.That(m_store.HasFolder(m_root.ID), Is.True);
        }

        [Test]
        public void APatchOfASystemFolderRenamesItAndKeepsItsTypeAndParent()
        {
            AssertOk(Ais("PATCH", "category/" + m_clothing.ID, new OSDMap { ["name"] = OSD.FromString("My clothes"), ["type_default"] = OSD.FromInteger(-1), ["parent_id"] = OSD.FromUUID(m_root.ID) }));
            InventoryFolderBase clothing = m_store.Folder(m_clothing.ID);
            Assert.That(clothing.Type, Is.EqualTo((short)FolderType.Clothing), "not retyped");
            Assert.That(clothing.ParentID, Is.EqualTo(m_root.ID));
            Assert.That(clothing.Name, Is.EqualTo("My clothes"));

            AssertOk(Ais("PATCH", "category/" + m_trash.ID, new OSDMap { ["name"] = OSD.FromString("Bin"), ["parent_id"] = OSD.FromUUID(m_objects.ID) }));
            Assert.That(m_store.Folder(m_trash.ID).ParentID, Is.EqualTo(m_root.ID), "a system folder is not moved out of the root");
            Assert.That(m_store.Folder(m_trash.ID).Name, Is.EqualTo("Bin"));
        }

        [Test]
        public void APatchCannotMakeASecondSystemFolderOrASecondRoot()
        {
            InventoryFolderBase ordinary = Folder("ordinary", -1, m_root);

            AssertOk(Ais("PATCH", "category/" + ordinary.ID, new OSDMap { ["name"] = OSD.FromString("ordinary"), ["type_default"] = OSD.FromInteger((int)FolderType.Trash), ["parent_id"] = OSD.FromUUID(m_root.ID) }));
            Assert.That(m_store.Folder(ordinary.ID).Type, Is.EqualTo((short)-1), "an ordinary folder under the root did not become a second Trash");

            AssertOk(Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["type_default"] = OSD.FromInteger((int)FolderType.Root), ["parent_id"] = OSD.FromUUID(m_objects.ID) }));
            Assert.That(m_store.Folder(m_a.ID).Type, Is.EqualTo((short)-1), "nor a second root");

            // One request that re-types a folder to a system type and moves it under the root would make a second Clothing.
            AssertOk(Ais("PATCH", "category/" + m_b.ID, new OSDMap { ["type_default"] = OSD.FromInteger((int)FolderType.Clothing), ["parent_id"] = OSD.FromUUID(m_root.ID) }));
            Assert.That(m_store.Folder(m_b.ID).Type, Is.EqualTo((short)-1));
            Assert.That(m_store.Folder(m_b.ID).ParentID, Is.EqualTo(m_a.ID));

            AssertOk(Ais("PATCH", "category/" + m_b.ID, new OSDMap { ["parent_id"] = OSD.FromUUID(m_root.ID) }));
            Assert.That(m_store.Folder(m_b.ID).ParentID, Is.EqualTo(m_root.ID), "an ordinary folder moves into the root freely");
        }

        [Test]
        public void ARemoveOrPurgeOfTheRootTheTrashOrASystemFolderIsRefusedAndChangesNothing()
        {
            int folders = m_store.GetAllFolders(m_agent).Count;

            foreach (InventoryFolderBase folder in new[] { m_root, m_trash, m_clothing, m_lost, m_cof })
                Assert.That(Ais("DELETE", "category/" + folder.ID).Status, Is.EqualTo(403), "removing " + folder.Name);
            Assert.That(Ais("DELETE", "category/" + m_root.ID + "/children").Status, Is.EqualTo(403), "emptying the root");

            Assert.That(m_store.GetAllFolders(m_agent).Count, Is.EqualTo(folders));
            Assert.That(m_store.HasItem(m_shirt.ID), Is.True, "what is in a system folder stays");
        }

        [Test]
        public void OrdinaryFolderWorkThroughAisRenamesMovesRemovesFromTheTrashAndEmptiesIt()
        {
            OSDMap body = new OSDMap { ["categories"] = new OSDArray { new OSDMap { ["name"] = OSD.FromString("Mine"), ["type_default"] = OSD.FromInteger(-1) } } };
            UUID mine = ((OSDArray)Map(Ais("POST", "category/" + m_objects.ID, body))["_created_categories"])[0].AsUUID();
            Assert.That(m_store.Folder(mine).Name, Is.EqualTo("Mine"));

            AssertOk(Ais("PATCH", "category/" + mine, new OSDMap { ["name"] = OSD.FromString("Mine, renamed"), ["type_default"] = OSD.FromInteger(-1), ["parent_id"] = OSD.FromUUID(m_objects.ID) }));
            Assert.That(m_store.Folder(mine).Name, Is.EqualTo("Mine, renamed"));

            AssertOk(Ais("PATCH", "category/" + mine, new OSDMap { ["parent_id"] = OSD.FromUUID(m_clothing.ID) }));
            Assert.That(m_store.Folder(mine).ParentID, Is.EqualTo(m_clothing.ID));

            // To the trash, and then removed from it.
            AssertOk(Ais("PATCH", "category/" + mine, new OSDMap { ["parent_id"] = OSD.FromUUID(m_trash.ID) }));
            Assert.That(m_store.Folder(mine).ParentID, Is.EqualTo(m_trash.ID));
            AssertOk(Ais("DELETE", "category/" + mine));
            Assert.That(m_store.HasFolder(mine), Is.False);

            // The trash is emptied by purging its contents, which is allowed; the trash itself stays.
            InventoryFolderBase junk = Folder("junk", -1, m_trash);
            AssertOk(Ais("DELETE", "category/" + m_trash.ID + "/children"));
            Assert.That(m_store.HasFolder(junk.ID), Is.False);
            Assert.That(m_store.HasFolder(m_trash.ID), Is.True, "the trash itself stays");
        }

        [Test]
        public void AGivenObjectNotYetRezzedMayHaveItsPermissionsChanged()
        {
            // ADR inventory/0002 point 12: nothing reads the object's asset, so an item given and not yet rezzed (its asset names its previous
            // owner, here an asset the region does not hold) takes a next-owner change, and the slam bit is set so the first rez applies it.
            const uint full = (uint)(PermissionMask.All | PermissionMask.Export);
            InventoryItemBase given = Item("given", m_objects, AssetType.Object, InventoryType.Object, full);
            given.CreatorId = UUID.Random().ToString();
            m_store.Seed(given);

            AssertOk(Ais("PATCH", "item/" + given.ID, new OSDMap { ["permissions"] = new OSDMap { ["next_owner_mask"] = OSD.FromInteger((int)(PermissionMask.Copy | PermissionMask.Transfer | PermissionMask.Move)) } }));

            InventoryItemBase stored = m_store.Item(given.ID);
            Assert.That(stored.NextPermissions & (uint)PermissionMask.Modify, Is.EqualTo(0u), "the next-owner change was stored");
            Assert.That(stored.CurrentPermissions & InventoryItemRules.SlamBit, Is.Not.EqualTo(0u), "and the slam bit set, so the first rez applies it");
        }

        [Test]
        public void AnUpdateClearsTheEveryoneMaskAndStoresTheSlamFlagWhateverFlagsWereSent()
        {
            const uint full = (uint)(PermissionMask.All | PermissionMask.Export);
            InventoryItemBase item = Item("everyone", m_objects, AssetType.Object, InventoryType.Object, full);
            item.EveryOnePermissions = (uint)PermissionMask.Copy;
            m_store.Seed(item);

            AssertOk(Ais("PATCH", "item/" + item.ID, new OSDMap { ["permissions"] = new OSDMap { ["everyone_mask"] = OSD.FromInteger(0) }, ["flags"] = OSD.FromInteger(0) }));

            InventoryItemBase stored = m_store.Item(item.ID);
            Assert.That(stored.EveryOnePermissions, Is.EqualTo(0u), "a mask of 0 is none");
            Assert.That(stored.CurrentPermissions & InventoryItemRules.SlamBit, Is.Not.EqualTo(0u), "the slam bit");
            Assert.That(stored.Flags & (uint)InventoryItemFlags.ObjectSlamPerm, Is.Not.EqualTo(0u), "and the slam flag with it, though the viewer sent flags of 0");
        }

        [Test]
        public void AHashIdUpdateAppliesTheRulesToTheRestOfTheBodyToo()
        {
            // The body of a viewer's whole-item update that carries a hash_id (a saved wearable or notecard): the stored item is the one the
            // rules decided (the type and the base are the stored ones, a mask of 0 is none), and the asset is the upload's.
            const uint full = (uint)(PermissionMask.All | PermissionMask.Export);
            InventoryItemBase note = Item("note", m_objects, AssetType.Notecard, InventoryType.Notecard, full);
            note.EveryOnePermissions = (uint)PermissionMask.Copy;
            m_store.Seed(note);
            UUID transaction = UUID.Random();

            AssertOk(Ais("PATCH", "item/" + note.ID, new OSDMap
            {
                ["name"] = OSD.FromString("note, saved"),
                ["inv_type"] = OSD.FromString("object"),
                ["permissions"] = new OSDMap { ["everyone_mask"] = OSD.FromInteger(0), ["base_mask"] = OSD.FromInteger(0) },
                ["hash_id"] = OSD.FromUUID(transaction),
            }));

            InventoryItemBase stored = m_store.Item(note.ID);
            Assert.That(stored.Name, Is.EqualTo("note, saved"));
            Assert.That(stored.EveryOnePermissions, Is.EqualTo(0u), "a mask of 0 is none");
            Assert.That(stored.BasePermissions, Is.EqualTo(full), "the base is the stored one");
            Assert.That(stored.InvType, Is.EqualTo((int)InventoryType.Notecard), "and the type");
            Assert.That(stored.AssetID, Is.EqualTo(UUID.Combine(transaction, m_session)), "and the asset is the upload's");
        }

        [Test]
        public void ARenameCutAtTheNameLimitCountsCodePointsAndNeverSplitsACharacter()
        {
            // AIS is the one way left to rename (the UDP update is retired), so its cut is the one that matters. The limit is in code points (brief 80; the columns are utf8mb4 and count characters, so a name
            // of 63 emoji fits): an emoji that is the last character that fits is kept whole, one that does not fit goes whole, and never half of one (docs/unicode.md, Halcyon.Framework.TextLimits).
            string name = new string('a', AisLlsd.MaxNameLength - 1) + "\U0001F600" + "tail";
            string description = new string('b', AisLlsd.MaxDescriptionLength - 1) + "\U0001F600" + "tail";

            AssertOk(Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["name"] = OSD.FromString(name), ["desc"] = OSD.FromString(description) }));
            AssertOk(Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["name"] = OSD.FromString(name) }));

            Assert.That(m_store.Item(m_shirt.ID).Name, Is.EqualTo(new string('a', AisLlsd.MaxNameLength - 1) + "\U0001F600"), "the emoji is the 63rd character and fits");
            Assert.That(m_store.Item(m_shirt.ID).Description, Is.EqualTo(new string('b', AisLlsd.MaxDescriptionLength - 1) + "\U0001F600"));
            Assert.That(m_store.Folder(m_a.ID).Name, Is.EqualTo(new string('a', AisLlsd.MaxNameLength - 1) + "\U0001F600"));

            string over = new string('a', AisLlsd.MaxNameLength) + "\U0001F600";
            string overDescription = new string('b', AisLlsd.MaxDescriptionLength) + "\U0001F600";
            AssertOk(Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["name"] = OSD.FromString(over), ["desc"] = OSD.FromString(overDescription) }));

            Assert.That(m_store.Item(m_shirt.ID).Name, Is.EqualTo(new string('a', AisLlsd.MaxNameLength)), "the whole character that does not fit is dropped, not half of it");
            Assert.That(m_store.Item(m_shirt.ID).Description, Is.EqualTo(new string('b', AisLlsd.MaxDescriptionLength)));
            Assert.That(m_store.Item(m_shirt.ID).Name.Any(char.IsSurrogate), Is.False);
        }

        [Test]
        public void ANameOfSixtyThreeEmojiAndADescriptionOfOneHundredTwentySevenAreKeptWhole()
        {
            // Before brief 80 the limit was in UTF-16 units: 31 emoji of a name and 63 of a description survived.
            string name = string.Concat(Enumerable.Repeat("\U0001F600", AisLlsd.MaxNameLength));
            string description = string.Concat(Enumerable.Repeat("\U0001F41F", AisLlsd.MaxDescriptionLength));

            AssertOk(Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["name"] = OSD.FromString(name), ["desc"] = OSD.FromString(description) }));
            AssertOk(Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["name"] = OSD.FromString(name) }));

            Assert.That(m_store.Item(m_shirt.ID).Name, Is.EqualTo(name));
            Assert.That(m_store.Item(m_shirt.ID).Description, Is.EqualTo(description));
            Assert.That(m_store.Folder(m_a.ID).Name, Is.EqualTo(name));
        }

        [Test]
        public void ANameOrDescriptionThatIsNotAStringChangesNothing()
        {
            // A forged body can send a map or an array where the name should be; AsString reads those as empty, which would blank the field.
            string name = m_shirt.Name;
            string description = m_shirt.Description;
            string folderName = m_a.Name;

            Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["name"] = new OSDMap(), ["desc"] = new OSDArray() });
            Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["name"] = new OSDArray() });

            Assert.That(m_store.Item(m_shirt.ID).Name, Is.EqualTo(name));
            Assert.That(m_store.Item(m_shirt.ID).Description, Is.EqualTo(description));
            Assert.That(m_store.Folder(m_a.ID).Name, Is.EqualTo(folderName));
        }

        [Test]
        public void AHashIdUpdateWhoseWriteFailsKeepsTheOldAsset()
        {
            InventoryItemBase note = Item("note", m_objects, AssetType.Notecard, InventoryType.Notecard);
            UUID before = note.AssetID;
            m_store.FailWrites = true;

            AisResult result = Ais("PATCH", "item/" + note.ID, new OSDMap { ["hash_id"] = OSD.FromUUID(UUID.Random()), ["name"] = OSD.FromString("after") });

            Assert.That(result.Status, Is.EqualTo(503));
            Assert.That(m_store.Item(note.ID).AssetID, Is.EqualTo(before), "the item keeps its asset");
            Assert.That(m_store.Item(note.ID).Name, Is.EqualTo("note"));
        }

        [Test]
        public void AFailedWriteChangesNothingAndTheLogNamesNoStoreText()
        {
            // Every write the retired UDP handlers made, through its AIS route: the answer is the 503, the stored data is as it was
            // (names, parents, items, every folder's version) and the log carries ids, never the exception.
            InventoryFolderBase old = Folder("old", -1, m_trash);
            InventoryItemBase junk = Item("junk", old, AssetType.Notecard, InventoryType.Notecard);
            Dictionary<UUID, int> versions = m_store.GetAllFolders(m_agent).ToDictionary(f => f.ID, f => f.Version);
            m_store.FailWrites = true;

            using (LogCapture log = new LogCapture())
            {
                AisResult[] failed =
                {
                    Ais("PATCH", "category/" + m_a.ID, new OSDMap { ["name"] = OSD.FromString("After") }),
                    Ais("PATCH", "item/" + m_shirt.ID, new OSDMap { ["name"] = OSD.FromString("After") }),
                    Ais("DELETE", "category/" + old.ID),
                    Ais("DELETE", "category/" + m_trash.ID + "/children"),
                    Ais("DELETE", "item/" + m_shirt.ID),
                };

                foreach (AisResult result in failed)
                    Assert.That(result.Status, Is.EqualTo(503));
                Assert.That(log.All, Does.Contain(m_agent.ToString()), "the log names the agent");
                Assert.That(log.All, Does.Not.Contain("InventoryWriteFailedException"), "and never the exception");
            }

            Assert.That(m_store.Folder(m_a.ID).Name, Is.EqualTo("A"));
            Assert.That(m_store.Item(m_shirt.ID).Name, Is.EqualTo("shirt"));
            Assert.That(m_store.HasFolder(old.ID), Is.True);
            Assert.That(m_store.HasItem(junk.ID), Is.True, "what is in a folder a failed purge kept stays");
            Assert.That(m_store.GetAllFolders(m_agent).ToDictionary(f => f.ID, f => f.Version), Is.EquivalentTo(versions));
        }
    }
}
