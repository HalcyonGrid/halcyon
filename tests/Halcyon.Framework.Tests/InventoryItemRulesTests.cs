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
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Data;

namespace Halcyon.Framework.Tests
{
    /// <summary>The item-update rules (ADR inventory/0002 point 3): fields, masks limited by base, the slam, the worn refusal.</summary>
    [TestFixture]
    public class InventoryItemRulesTests
    {
        private static readonly UUID Agent = UUID.Random();

        private static InventoryItemBase Stored(InventoryType invType = InventoryType.Object, uint basePerms = 0x7FFFFFFF)
        {
            return new InventoryItemBase(UUID.Random(), Agent)
            {
                Name = "thing", Description = "d", AssetID = UUID.Random(), AssetType = (int)AssetType.Object, InvType = (int)invType,
                Folder = UUID.Random(), CreatorId = UUID.Random().ToString(), BasePermissions = basePerms, CurrentPermissions = basePerms,
                NextPermissions = basePerms, EveryOnePermissions = 0, GroupPermissions = 0, CreationDate = 1234, Flags = 0,
            };
        }

        [Test]
        public void OnlyTheFieldsAViewerMayChangeAreApplied()
        {
            InventoryItemBase stored = Stored();
            InventoryItemBase requested = (InventoryItemBase)stored.Clone();
            requested.Name = "new";
            requested.Description = "new d";
            requested.AssetID = UUID.Random();
            requested.AssetType = (int)AssetType.Texture;
            requested.Folder = UUID.Random();
            requested.Owner = UUID.Random();
            requested.CreatorId = UUID.Random().ToString();
            requested.BasePermissions = 0;
            requested.CurrentPermissions = 0;
            requested.SalePrice = 5;
            requested.SaleType = 2;

            InventoryItemUpdate update = InventoryItemRules.CheckUpdate(Agent, stored, requested, false);

            Assert.That(update.Refused, Is.Null);
            InventoryItemBase item = update.Item;
            Assert.That(item.Name, Is.EqualTo("new"));
            Assert.That(item.Description, Is.EqualTo("new d"));
            Assert.That(item.SalePrice, Is.EqualTo(5));
            Assert.That(item.SaleType, Is.EqualTo((byte)2));
            Assert.That(item.AssetID, Is.EqualTo(stored.AssetID));
            Assert.That(item.AssetType, Is.EqualTo(stored.AssetType));
            Assert.That(item.Folder, Is.EqualTo(stored.Folder));
            Assert.That(item.Owner, Is.EqualTo(Agent));
            Assert.That(item.CreatorId, Is.EqualTo(stored.CreatorId));
            Assert.That(item.BasePermissions, Is.EqualTo(stored.BasePermissions));
            Assert.That(item.CurrentPermissions, Is.EqualTo(stored.CurrentPermissions));
            Assert.That(stored.Name, Is.EqualTo("thing"), "the stored item is not changed");
        }

        [Test]
        public void MasksAreLimitedByBaseAndZeroMeansNone()
        {
            uint basePerms = (uint)(PermissionMask.Copy | PermissionMask.Transfer | PermissionMask.Move);
            InventoryItemBase stored = Stored(InventoryType.Notecard, basePerms);
            stored.EveryOnePermissions = (uint)PermissionMask.Copy;
            InventoryItemBase requested = (InventoryItemBase)stored.Clone();
            requested.EveryOnePermissions = 0;
            requested.GroupPermissions = 0x7FFFFFFF;
            requested.NextPermissions = 0x7FFFFFFF;

            InventoryItemBase item = InventoryItemRules.CheckUpdate(Agent, stored, requested, false).Item;
            Assert.That(item.EveryOnePermissions, Is.EqualTo(0u));
            Assert.That(item.GroupPermissions, Is.EqualTo(basePerms));
            Assert.That(item.NextPermissions, Is.EqualTo(basePerms));
            Assert.That(item.CurrentPermissions & InventoryItemRules.SlamBit, Is.EqualTo(0u), "a notecard is not slammed");
        }

        [Test]
        public void AnObjectsPermissionChangeSetsTheSlamBitAndFlag()
        {
            // Without the slam bit to start with (0x7FFFFFFF has it), so the assertion below sees the rules set it.
            InventoryItemBase stored = Stored(InventoryType.Object, 0x7FFFFFFF & ~InventoryItemRules.SlamBit);
            InventoryItemBase requested = (InventoryItemBase)stored.Clone();
            requested.NextPermissions = (uint)(PermissionMask.Move | PermissionMask.Transfer);
            requested.Flags = 0;

            InventoryItemUpdate update = InventoryItemRules.CheckUpdate(Agent, stored, requested, false);
            Assert.That(update.PermissionsChanged, Is.True);
            Assert.That(update.Item.CurrentPermissions & InventoryItemRules.SlamBit, Is.Not.EqualTo(0u));
            Assert.That(update.Item.Flags & (uint)InventoryItemFlags.ObjectSlamPerm, Is.Not.EqualTo(0u));

            InventoryItemBase rename = (InventoryItemBase)stored.Clone();
            rename.Name = "only the name";
            InventoryItemUpdate renamed = InventoryItemRules.CheckUpdate(Agent, stored, rename, false);
            Assert.That(renamed.PermissionsChanged, Is.False);
            Assert.That(renamed.Item.CurrentPermissions, Is.EqualTo(stored.CurrentPermissions));
        }

        [Test]
        public void TheSlamFollowsTheStoredTypeNotTheOneTheUpdateNames()
        {
            // The region always decided "object" from the stored item; an update naming another type does not avoid the slam,
            // and an update naming an object does not slam a notecard.
            // Stored masks without the slam bit (0x7FFFFFFF has it), so the test sees whether the update sets it.
            const uint noSlam = 0x7FFFFFFF & ~InventoryItemRules.SlamBit;
            InventoryItemBase storedObject = Stored(InventoryType.Object, noSlam);
            InventoryItemBase asNotecard = (InventoryItemBase)storedObject.Clone();
            asNotecard.InvType = (int)InventoryType.Notecard;
            asNotecard.NextPermissions = (uint)(PermissionMask.Move | PermissionMask.Transfer);
            Assert.That(InventoryItemRules.CheckUpdate(Agent, storedObject, asNotecard, false).Item.CurrentPermissions & InventoryItemRules.SlamBit, Is.Not.EqualTo(0u));

            InventoryItemBase storedNotecard = Stored(InventoryType.Notecard, noSlam);
            InventoryItemBase asObject = (InventoryItemBase)storedNotecard.Clone();
            asObject.InvType = (int)InventoryType.Object;
            asObject.NextPermissions = (uint)(PermissionMask.Move | PermissionMask.Transfer);
            Assert.That(InventoryItemRules.CheckUpdate(Agent, storedNotecard, asObject, false).Item.CurrentPermissions & InventoryItemRules.SlamBit, Is.EqualTo(0u));
        }

        [Test]
        public void TheExportBitInEveryoneNeedsExportInBaseAndCurrentAndFullPermissionsForTheNextOwner()
        {
            // The in-world rule (SceneObjectPart.UpdatePermissions, Everyone and NextOwner), applied to an item (review finding 5).
            const uint export = (uint)PermissionMask.Export;
            const uint mct = (uint)(PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Transfer);
            const uint withExport = 0x7FFFFFFF;   // a creator's full item: export in base and current
            const uint noSlam = ~InventoryItemRules.SlamBit;

            InventoryItemBase stored = Stored(InventoryType.Object, withExport & noSlam);
            InventoryItemBase ask = (InventoryItemBase)stored.Clone();
            ask.EveryOnePermissions = export;
            ask.NextPermissions = mct | (uint)PermissionMask.Move;
            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, ask, false).Item.EveryOnePermissions, Is.EqualTo(export), "full for the next owner: kept");

            ask.NextPermissions = (uint)(PermissionMask.Copy | PermissionMask.Transfer | PermissionMask.Move);
            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, ask, false).Item.EveryOnePermissions, Is.EqualTo(0u), "next owner not full: cleared");

            InventoryItemBase noExportInBase = Stored(InventoryType.Object, (withExport & ~export) & noSlam);
            InventoryItemBase askNoBase = (InventoryItemBase)noExportInBase.Clone();
            askNoBase.EveryOnePermissions = export;
            askNoBase.NextPermissions = mct;
            Assert.That(InventoryItemRules.CheckUpdate(Agent, noExportInBase, askNoBase, false).Item.EveryOnePermissions & export, Is.EqualTo(0u), "no export in base: cleared");

            InventoryItemBase noExportInCurrent = Stored(InventoryType.Object, withExport & noSlam);
            noExportInCurrent.CurrentPermissions &= ~export;
            InventoryItemBase askNoCurrent = (InventoryItemBase)noExportInCurrent.Clone();
            askNoCurrent.EveryOnePermissions = export;
            askNoCurrent.NextPermissions = mct;
            Assert.That(InventoryItemRules.CheckUpdate(Agent, noExportInCurrent, askNoCurrent, false).Item.EveryOnePermissions & export, Is.EqualTo(0u), "no export in current: cleared");

            // Reducing the next owner's permissions clears an export that was set.
            InventoryItemBase exported = Stored(InventoryType.Object, withExport & noSlam);
            exported.EveryOnePermissions = export;
            exported.NextPermissions = mct;
            InventoryItemBase reduce = (InventoryItemBase)exported.Clone();
            reduce.NextPermissions = (uint)(PermissionMask.Copy | PermissionMask.Transfer);
            Assert.That(InventoryItemRules.CheckUpdate(Agent, exported, reduce, false).Item.EveryOnePermissions & export, Is.EqualTo(0u), "reduced next owner: export cleared");
        }

        [Test]
        public void TheInventoryTypeIsKeptFromTheStoredItem()
        {
            // Review finding 4 of brief 28: an update naming another type would otherwise be stored, and a later give or
            // permission edit would then no longer treat an object as one.
            InventoryItemBase stored = Stored(InventoryType.Object);
            InventoryItemBase requested = (InventoryItemBase)stored.Clone();
            requested.InvType = (int)InventoryType.Notecard;

            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, requested, false).Item.InvType, Is.EqualTo((int)InventoryType.Object));
        }

        [Test]
        public void TheStructuralFlagBitIsKeptFromTheStoredItemAndTheOtherFlagsAreTheViewers()
        {
            // OBJECT_HAS_MULTIPLE_ITEMS says the asset is a coalesced one; the rez reads it. A client cannot clear it (the next
            // rez would take the single-object path on a coalesced asset) or set it on an item that is not coalesced.
            const uint multiple = (uint)InventoryItemBase.Flag.OBJECT_HAS_MULTIPLE_ITEMS;
            InventoryItemBase coalesced = Stored(InventoryType.Object);
            coalesced.Flags = multiple | 0x2;
            InventoryItemBase cleared = (InventoryItemBase)coalesced.Clone();
            cleared.Flags = 0x5;

            uint after = InventoryItemRules.CheckUpdate(Agent, coalesced, cleared, false).Item.Flags;
            Assert.That(after & multiple, Is.EqualTo(multiple), "the bit stays");
            Assert.That(after & ~multiple, Is.EqualTo(0x5u), "the viewer's other flags are applied");

            InventoryItemBase single = Stored(InventoryType.Object);
            InventoryItemBase set = (InventoryItemBase)single.Clone();
            set.Flags = multiple | 0x5;
            Assert.That(InventoryItemRules.CheckUpdate(Agent, single, set, false).Item.Flags, Is.EqualTo(0x5u), "the bit is not set where the stored item does not have it");
        }

        #region Group fields (the owner's question after the brief 28 review, finding 4)

        // A viewer may set an item's group only to a group the agent belongs to, and mark it group-owned only for such a group;
        // clearing is always allowed. The rules do not read group data: the caller passes a membership predicate (the region
        // asks the agent's client; the inventory service has none and passes nothing, so it keeps what it cannot verify).

        private static readonly UUID MyGroup = UUID.Random();
        private static readonly UUID OtherGroup = UUID.Random();

        private static Func<UUID, bool> MemberOf(params UUID[] groups)
        {
            return group => Array.IndexOf(groups, group) >= 0;
        }

        private static InventoryItemBase WithGroup(InventoryItemBase item, UUID group, bool owned)
        {
            InventoryItemBase copy = (InventoryItemBase)item.Clone();
            copy.GroupID = group;
            copy.GroupOwned = owned;
            return copy;
        }

        [Test]
        public void AnItemsGroupMayBeSetToAGroupTheAgentBelongsTo()
        {
            InventoryItemBase stored = Stored(InventoryType.Notecard);
            InventoryItemUpdate update = InventoryItemRules.CheckUpdate(Agent, stored, WithGroup(stored, MyGroup, false), false, MemberOf(MyGroup));

            Assert.That(update.Item.GroupID, Is.EqualTo(MyGroup));
            Assert.That(update.GroupKept, Is.False);
        }

        [Test]
        public void AnItemsGroupIsNotSetToAGroupTheAgentDoesNotBelongTo()
        {
            InventoryItemBase stored = WithGroup(Stored(InventoryType.Notecard), MyGroup, false);
            InventoryItemBase ask = WithGroup(stored, OtherGroup, false);
            ask.Name = "renamed";
            InventoryItemUpdate update = InventoryItemRules.CheckUpdate(Agent, stored, ask, false, MemberOf(MyGroup));

            Assert.That(update.Refused, Is.Null, "the rest of the update still applies");
            Assert.That(update.Item.Name, Is.EqualTo("renamed"));
            Assert.That(update.Item.GroupID, Is.EqualTo(MyGroup), "the stored group is kept");
            Assert.That(update.GroupKept, Is.True);
        }

        [Test]
        public void AnItemsGroupMayAlwaysBeCleared()
        {
            InventoryItemBase stored = WithGroup(Stored(InventoryType.Notecard), OtherGroup, true);   // a group the agent has since left
            InventoryItemUpdate update = InventoryItemRules.CheckUpdate(Agent, stored, WithGroup(stored, UUID.Zero, false), false, MemberOf());

            Assert.That(update.Item.GroupID, Is.EqualTo(UUID.Zero));
            Assert.That(update.Item.GroupOwned, Is.False);
            Assert.That(update.GroupKept, Is.False);

            // With no membership information at all (the inventory service), clearing is still allowed.
            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, WithGroup(stored, UUID.Zero, false), false).Item.GroupID, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void AnUpdateThatCarriesTheStoredGroupBackIsNotAGroupChange()
        {
            // Viewers send every field on every update, so the stored group comes back unchanged on a rename: it is kept even
            // when the agent has left the group, and nothing is reported as kept.
            InventoryItemBase stored = WithGroup(Stored(InventoryType.Notecard), OtherGroup, true);
            InventoryItemBase rename = (InventoryItemBase)stored.Clone();
            rename.Name = "renamed";

            InventoryItemUpdate update = InventoryItemRules.CheckUpdate(Agent, stored, rename, false, MemberOf());
            Assert.That(update.Item.Name, Is.EqualTo("renamed"));
            Assert.That(update.Item.GroupID, Is.EqualTo(OtherGroup));
            Assert.That(update.Item.GroupOwned, Is.True);
            Assert.That(update.GroupKept, Is.False);
        }

        [Test]
        public void TheGroupOwnedFlagIsSetOnlyForAGroupTheAgentBelongsTo()
        {
            InventoryItemBase stored = WithGroup(Stored(InventoryType.Notecard), MyGroup, false);

            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, WithGroup(stored, MyGroup, true), false, MemberOf(MyGroup)).Item.GroupOwned, Is.True,
                "a member: set");

            InventoryItemUpdate notMember = InventoryItemRules.CheckUpdate(Agent, stored, WithGroup(stored, MyGroup, true), false, MemberOf());
            Assert.That(notMember.Item.GroupOwned, Is.False, "not a member of the group it would be owned by: kept as stored");
            Assert.That(notMember.GroupKept, Is.True);

            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, WithGroup(stored, UUID.Zero, true), false, MemberOf(MyGroup)).Item.GroupOwned, Is.False,
                "no group, nothing to own it");

            // Naming a new group the agent is not in, with the flag, changes neither (the pair is kept as stored).
            InventoryItemUpdate both = InventoryItemRules.CheckUpdate(Agent, stored, WithGroup(stored, OtherGroup, true), false, MemberOf(MyGroup));
            Assert.That(both.Item.GroupID, Is.EqualTo(MyGroup));
            Assert.That(both.Item.GroupOwned, Is.False);
            Assert.That(both.GroupKept, Is.True);
        }

        [Test]
        public void TheGroupOwnedFlagMayAlwaysBeCleared()
        {
            InventoryItemBase stored = WithGroup(Stored(InventoryType.Notecard), OtherGroup, true);
            InventoryItemUpdate update = InventoryItemRules.CheckUpdate(Agent, stored, WithGroup(stored, OtherGroup, false), false, MemberOf());

            Assert.That(update.Item.GroupOwned, Is.False);
            Assert.That(update.Item.GroupID, Is.EqualTo(OtherGroup));
            Assert.That(update.GroupKept, Is.False);
        }

        [Test]
        public void WithNoMembershipInformationTheGroupFieldsAreKeptAsStored()
        {
            // The inventory service has no group service: it passes no predicate, so a change it cannot verify does not happen.
            InventoryItemBase stored = WithGroup(Stored(InventoryType.Notecard), MyGroup, false);
            InventoryItemUpdate update = InventoryItemRules.CheckUpdate(Agent, stored, WithGroup(stored, OtherGroup, true), false);

            Assert.That(update.Item.GroupID, Is.EqualTo(MyGroup));
            Assert.That(update.Item.GroupOwned, Is.False);
            Assert.That(update.GroupKept, Is.True);
        }

        #endregion

        [Test]
        public void AWornItemsPermissionsDoNotChangeButItsNameDoes()
        {
            InventoryItemBase stored = Stored();
            InventoryItemBase requested = (InventoryItemBase)stored.Clone();
            requested.EveryOnePermissions = (uint)PermissionMask.Copy;

            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, requested, true).Refused, Is.EqualTo(InventoryItemRule.WornPermissions));

            InventoryItemBase rename = (InventoryItemBase)stored.Clone();
            rename.Name = "worn";
            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, rename, true).Item.Name, Is.EqualTo("worn"));
        }

        [Test]
        public void ARenameOfAWornItemThatCarriesAnEveryoneMaskOfZeroIsRefusedWhileTheStoredOneIsNotZero()
        {
            // A consequence of "a mask of 0 is none": viewers send every mask on every update, so a rename that carries everyone 0
            // changes a worn item's permissions when the stored everyone mask is not 0 (review finding 7, compatibility.md).
            InventoryItemBase stored = Stored();
            stored.EveryOnePermissions = (uint)PermissionMask.Copy;
            InventoryItemBase rename = (InventoryItemBase)stored.Clone();
            rename.Name = "renamed";
            rename.EveryOnePermissions = 0;

            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, rename, true).Refused, Is.EqualTo(InventoryItemRule.WornPermissions));
            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, rename, false).Item.Name, Is.EqualTo("renamed"), "not worn: allowed");

            rename.EveryOnePermissions = stored.EveryOnePermissions;
            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, rename, true).Item.Name, Is.EqualTo("renamed"), "carrying the stored mask: allowed");
        }

        [Test]
        public void AnotherAgentsItemIsRefusedAndACreationDateOfZeroIsNow()
        {
            InventoryItemBase stored = Stored();
            Assert.That(InventoryItemRules.CheckUpdate(UUID.Random(), stored, stored, false).Refused, Is.EqualTo(InventoryItemRule.ItemNotOwned));

            InventoryItemBase requested = (InventoryItemBase)stored.Clone();
            requested.CreationDate = 0;
            Assert.That(InventoryItemRules.CheckUpdate(Agent, stored, requested, false).Item.CreationDate, Is.GreaterThan(1234));
        }

        [Test]
        public void NoMaskIsEverRaisedAboveBase()
        {
            Random random = new Random(18);
            for (int i = 0; i < 5000; i++)
            {
                uint basePerms = (uint)random.Next() | (random.Next(2) == 0 ? 0u : 0x80000000u);
                InventoryItemBase stored = Stored(InventoryType.Object, basePerms);
                InventoryItemBase requested = (InventoryItemBase)stored.Clone();
                requested.EveryOnePermissions = (uint)random.Next() | 0x80000000u;
                requested.GroupPermissions = (uint)random.Next();
                requested.NextPermissions = (uint)random.Next();

                InventoryItemBase item = InventoryItemRules.CheckUpdate(Agent, stored, requested, false).Item;
                Assert.That(item.EveryOnePermissions & ~basePerms, Is.EqualTo(0u));
                Assert.That(item.GroupPermissions & ~basePerms, Is.EqualTo(0u));
                Assert.That(item.NextPermissions & ~basePerms, Is.EqualTo(0u));
                Assert.That(item.BasePermissions, Is.EqualTo(basePerms));
            }
        }
    }
}
