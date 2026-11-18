/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using log4net;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.CoreModules.Agent.AssetTransaction
{
    /// <summary>
    /// Manage asset transactions for a single agent.
    /// </summary>
    public class AgentAssetTransactions
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        // Fields
        public AssetTransactionModule Manager;
        public UUID UserID;
        public Dictionary<UUID, AssetXferUploader> XferUploaders = new Dictionary<UUID, AssetXferUploader>();

        // Methods
        public AgentAssetTransactions(UUID agentID, AssetTransactionModule manager)
        {
            UserID = agentID;
            Manager = manager;
        }

        private void CleanupCallback(object state)
        {
            lock (XferUploaders)
            {
                List<UUID> expiredUploaders = new List<UUID>();

                foreach (KeyValuePair<UUID,AssetXferUploader> kvp in XferUploaders)
                {
                    AssetXferUploader uploader = kvp.Value;
                    if ((DateTime.Now - uploader.LastAccess).TotalMinutes > 10)
                    {
                        UUID transactionID = kvp.Key;
                        expiredUploaders.Add(transactionID);
                        m_log.WarnFormat("[ASSET TRANSACTIONS]: Timeout on asset upload for transaction {0}", transactionID);
                    }
                }

                foreach (UUID transactionID in expiredUploaders)
                {
                    XferUploaders.Remove(transactionID);
                }
            }

        }

        static Timer cleanupTimer = null;
        public AssetXferUploader RequestXferUploader(UUID transactionID)
        {
            lock (XferUploaders)
            {
                if (!XferUploaders.ContainsKey(transactionID))
                {
                    AssetXferUploader uploader = new AssetXferUploader(this);
                    if (uploader != null)
                    {
                        XferUploaders.Add(transactionID, uploader);
                        if (cleanupTimer == null)
                            cleanupTimer = new Timer(CleanupCallback, null, 0, 60000); // once per minute
                    }
                    return uploader;
                }
                return null;
            }
        }

        public void HandleXfer(ulong xferID, uint packetID, byte[] data)
        {
            lock (XferUploaders)
            {
                foreach (AssetXferUploader uploader in XferUploaders.Values)
                {
                    if (uploader.XferID == xferID)
                    {
                        if (uploader.HandleXferPacket(xferID, packetID, data))
                        {
                            // returns true when the xfer is complete
                            // signal the item update to check for completion
                            Monitor.PulseAll(XferUploaders);
                        }
                        break;
                    }
                }
            }
        }

        public void RequestCreateInventoryItem(IClientAPI remoteClient, UUID transactionID, UUID folderID,
                                               uint callbackID, string description, string name, sbyte invType,
                                               sbyte type, byte wearableType, uint nextOwnerMask)
        {
            AssetXferUploader uploader = null;

            lock (XferUploaders)
            {
                XferUploaders.TryGetValue(transactionID, out uploader);
            }

            if (uploader != null)
            {
                uploader.RequestCreateInventoryItem(remoteClient, transactionID, folderID,
                                                                        callbackID, description, name, invType, type,
                                                                        wearableType, nextOwnerMask);
            }
        }

        private AssetXferUploader GetTransactionUploader(UUID transactionID)
        {
            lock (XferUploaders)
            {
                AssetXferUploader value = null;
                if (XferUploaders.TryGetValue(transactionID, out value))
                    return value;
            }
            return null;
        }

        /// <summary>
        /// The record for an item update that names an upload. An upload stored as a notecard was checked when it completed (rule (a)), so what is added now is
        /// rule (b) against the asset the item replaces. An upload stored as anything else was never checked: when the item is a notecard the asset is being made
        /// a notecard's by the update, and it gets the whole check (rule (a) and (b), marked checked) like any notecard save. False: the viewer has been told and the
        /// item keeps its old asset.
        /// </summary>
        private bool RecordNotecardForUpdate(IClientAPI remoteClient, AssetXferUploader uploader, AssetBase asset, bool itemIsNotecard, UUID replacedAsset)
        {
            if (uploader.StoredType == (sbyte)AssetType.Notecard)
                return Manager.MyScene.RecordNotecardCarried(remoteClient, remoteClient.AgentId, asset.FullID, asset.Data, replacedAsset);
            if (itemIsNotecard)
                return Manager.MyScene.RecordNotecardSave(remoteClient, remoteClient.AgentId, asset.FullID, asset.Data, replacedAsset);
            return true;
        }

        /// <summary>A notecard and a script are each only the asset of an item of their own type; any other pairing of a stored type and an item type is as it was.</summary>
        private static bool UploadMatchesItem(sbyte storedType, int itemType)
        {
            bool special = itemType == (int)AssetType.Notecard || itemType == (int)AssetType.LSLText || storedType == (sbyte)AssetType.Notecard || storedType == (sbyte)AssetType.LSLText;
            return !special || storedType == itemType;
        }

        public bool RequestUpdateTaskInventoryItem(
           IClientAPI remoteClient, SceneObjectPart part, UUID transactionID, TaskInventoryItem item)
        {
            AssetXferUploader uploader = GetTransactionUploader(transactionID);
            if (uploader == null)
            {
                m_log.WarnFormat("[ASSET TRANSACTIONS]: Transaction {0} NOT FOUND (duplicate removed?) for inventory item update {1}", transactionID, item.Name);
                return false;
            }

            // This may complete now if upload complete, or later when the upload completes.
            uploader.TriggerWhenUploadComplete(delegate(AssetBase asset)
            {
                // This upload transaction is complete.
                XferUploaders.Remove(transactionID);

                if (asset == null)
                    return;         // UpdateItem() not called

                m_log.DebugFormat(
                    "[ASSET TRANSACTIONS]: Updating task item {0} in {1} with asset in transaction {2}",
                    item.Name, part.Name, transactionID);

                // The upload is stored (and, as a notecard, recorded) when it completes, and this update never stores it again: it used to retype the
                // asset to the item's type and store it here, which for an upload the store had refused (an object) was the first real store, as a notecard,
                // with no check and no record. An asset that is not there leaves the item on its old asset.
                if (!uploader.StoreUploadedAsset())
                    return;

                // A notecard item takes a notecard upload and a script item a script upload, and no other pairing: the viewer's word for the upload's type is
                // not the item's, and a script is compiled from what its asset holds.
                if (!UploadMatchesItem(uploader.StoredType, item.Type))
                {
                    m_log.WarnFormat("[ASSET TRANSACTIONS]: Transaction {0} was stored as type {1} and is not the asset of task item {2} of type {3}", transactionID, uploader.StoredType, item.ItemID, item.Type);
                    remoteClient.SendAgentAlertMessage("That upload is not the right kind of asset for that item.", false);
                    return;
                }

                if (!RecordNotecardForUpdate(remoteClient, uploader, asset, item.Type == (int)AssetType.Notecard, item.AssetID))
                    return;

                if (part.Inventory.UpdateTaskInventoryItemAsset(part.UUID, item.ItemID, asset.FullID))
                {
                    part.GetProperties(remoteClient);
                }
            });

            // We at least found an uploader with that transaction ID.
            return true;
        }

        public bool RequestUpdateInventoryItem(IClientAPI remoteClient, UUID transactionID, InventoryItemBase item)
        {
            AssetXferUploader uploader = GetTransactionUploader(transactionID);
            if (uploader == null)
            {
                m_log.WarnFormat("[ASSET TRANSACTIONS]: Transaction {0} NOT FOUND (duplicate removed?) for inventory item update {1}", transactionID, item.Name);
                return false;
            }

            CachedUserInfo userInfo = Manager.MyScene.CommsManager.UserService.GetUserDetails(remoteClient.AgentId);
            if (userInfo == null)
            {
                m_log.WarnFormat("[ASSET TRANSACTIONS]: Could not find user {0} for transaction {1} for inventory update {2}",
                                                                remoteClient.AgentId, transactionID, item.Name);
                return false;
            }

            // This may complete now if upload complete, or later when the upload completes.
            uploader.TriggerWhenUploadComplete(delegate(AssetBase asset)
            {
                // This upload transaction is complete.
                XferUploaders.Remove(transactionID);

                UUID assetID = UUID.Combine(transactionID, remoteClient.SecureSessionId);
                if (asset == null || asset.FullID != assetID)
                {
                    m_log.ErrorFormat("[ASSETS]: RequestUpdateInventoryItem wrong asset ID or not found {0}", asset == null ? "null" : asset.FullID.ToString());
                    return;
                }

                // The upload was stored under this transaction's own ID when it completed (ADR inventory/0002 point 9), the
                // ID an AISv3 update through the inventory service also derives; each transaction is a new asset.
                if (!uploader.StoreUploadedAsset())
                    return;

                m_log.DebugFormat("[ASSETS]: RequestUpdateInventoryItem for transaction {0}, asset {1}", transactionID, asset.FullID);

                // The item the upload replaces is known now (rule (b) of the notecard record, or the whole check when an upload stored as something else is
                // made a notecard's). A record that cannot be written leaves the item on its old asset (ADR inventory/0004 decision 8).
                if (!RecordNotecardForUpdate(remoteClient, uploader, asset, item.AssetType == (int)AssetType.Notecard, item.AssetID))
                    return;

                item.AssetID = asset.FullID;

                //wait for completion of the write to avoid reversion
                ManualResetEventSlim waitEvent = new ManualResetEventSlim();

                remoteClient.HandleWithInventoryWriteThread(() =>
                    {
                        try
                        {
                            // Update the asset ID. A write the store did not complete alerts the viewer; the thread waiting below is
                            // released whatever happens here, or it would wait for ever (it has no timeout).
                            InventoryWriteGuard.Run(remoteClient, "Updating item " + item.ID, () => userInfo.UpdateItem(item));
                        }
                        finally
                        {
                            waitEvent.Set();
                        }
                    });

                waitEvent.Wait();
                waitEvent.Dispose();
            });

            return true;    // userInfo item was updated
        }

    }
}
