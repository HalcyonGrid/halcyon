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
using Halcyon.Data.MySQL;
using Halcyon.Framework;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>The region's side of the notecard record (handoff brief 48, ADR inventory/0004): the keeper, what a save does with its answer, and the item a copy makes.</summary>
    public partial class Scene
    {
        public const string NotecardTooLargeAlert = "That notecard is too large to save.";

        private NotecardRecordKeeper m_notecardRecords;

        /// <summary>Where the keeper comes from: the process's registry, which the inventory plugin fills at start-up. A test replaces it.</summary>
        public Func<NotecardRecordKeeper> NotecardRecordsSource = NotecardRecordKeeper.FromRegistry;

        /// <summary>
        /// The record of the items embedded in notecards, from <see cref="NotecardRecordsSource"/> unless a test set one. A keeper made before the record was
        /// registered has none and fails closed; it is not kept: the next use asks again, so a scene that was touched early heals when the plugin has registered.
        /// </summary>
        public NotecardRecordKeeper NotecardRecords
        {
            get
            {
                NotecardRecordKeeper keeper = m_notecardRecords;
                if (keeper == null || !keeper.HasRecord)
                {
                    NotecardRecordKeeper resolved = NotecardRecordsSource();
                    if (keeper == null || resolved.HasRecord)
                        m_notecardRecords = keeper = resolved;
                }

                return keeper;
            }
            set { m_notecardRecords = value; }
        }

        /// <summary>
        /// The check and the record of a notecard asset about to be stored by <paramref name="saver"/>, to be called before the asset is stored and before an
        /// item points at it. False means the save must not go on: the viewer has been told (too large, or the inventory could not be updated), and nothing
        /// was recorded. <paramref name="replacedAsset"/> is the notecard asset the item being saved names now, or zero when no item is known yet.
        /// </summary>
        public bool RecordNotecardSave(IClientAPI client, UUID saver, UUID notecardAsset, byte[] data, UUID replacedAsset)
        {
            return AnswerNotecardSave(client, notecardAsset, NotecardRecords.RecordSave(saver, notecardAsset, data, replacedAsset));
        }

        /// <summary>The rule (b) rows of a notecard already checked at upload, once the item it replaces is known. See <see cref="NotecardRecordKeeper.RecordCarried"/>.</summary>
        public bool RecordNotecardCarried(IClientAPI client, UUID saver, UUID notecardAsset, byte[] data, UUID replacedAsset)
        {
            return AnswerNotecardSave(client, notecardAsset, NotecardRecords.RecordCarried(saver, notecardAsset, data, replacedAsset));
        }

        /// <summary>A notecard the server made, with nothing embedded: recorded as checked. False when the record could not be written.</summary>
        public bool RecordNotecardMadeByTheServer(IClientAPI client, UUID saver, UUID notecardAsset)
        {
            return AnswerNotecardSave(client, notecardAsset, NotecardRecords.RecordNone(saver, notecardAsset));
        }

        private bool AnswerNotecardSave(IClientAPI client, UUID notecardAsset, NotecardSaveOutcome outcome)
        {
            switch (outcome)
            {
                case NotecardSaveOutcome.Recorded:
                    return true;
                case NotecardSaveOutcome.TooLarge:
                    client?.SendAgentAlertMessage(NotecardTooLargeAlert, false);
                    return false;
                default:
                    InventoryWriteGuard.Failed(client, "Recording notecard asset " + notecardAsset);
                    return false;
            }
        }

        /// <summary>
        /// The item a copy out of a notecard puts in <paramref name="agent"/>'s inventory (ADR inventory/0004 point 4): owned by the agent; creator, asset,
        /// types, flags, name and description from the row (the saver's stored item, never the notecard's block); permissions a give's
        /// (<see cref="CalcItemPermsFromInvItem"/> with an owner transfer: base and current cut by next-owner, everyone and group none, no group) unless the agent
        /// is the row's saver, who keeps their own masks. <paramref name="folder"/> is already known to be one of the agent's, or zero (the store then chooses the
        /// folder of the type).
        /// </summary>
        public InventoryItemBase NewItemFromNotecardRow(UUID agent, NotecardEmbeddedRow row, UUID folder)
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), agent)
            {
                CreatorId = row.CreatorId, CreationDate = Util.UnixTimeSinceEpoch(), AssetID = row.AssetId, Name = row.Name, Description = row.Description,
                AssetType = row.AssetType, InvType = row.InvType, Flags = row.Flags, Folder = folder, GroupID = UUID.Zero,
            };

            InventoryItemBase source = row.AsSourceItem();
            if (row.SaverId == agent)
            {
                item.BasePermissions = row.BaseMask;
                item.CurrentPermissions = row.CurrentMask;
            }
            else
            {
                CalcItemPermsFromInvItem(item, source, true);
            }

            item.NextPermissions = row.NextMask;
            item.EveryOnePermissions = (uint)PermissionMask.None;
            item.GroupPermissions = (uint)PermissionMask.None;
            item.GroupID = UUID.Zero;
            return item;
        }
    }
}
