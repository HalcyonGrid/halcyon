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
using System.IO;
using System.Reflection;
using log4net;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.Framework;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.CoreModules.Agent.AssetTransaction
{
    public class AssetXferUploader
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private AssetBase m_asset;
        private int m_assetSize = 0;
        private int m_xferPacketSize = 1000;
        private UUID InventFolder = UUID.Zero;
        private sbyte invType = 0;
        private bool m_createItem = false;
        private uint m_createItemCallback = 0;
        private string m_description = String.Empty;
        private bool m_finished = false;
        private string m_name = String.Empty;
        private bool m_stored;
        private sbyte m_storedType;
        private AgentAssetTransactions m_userTransactions;
        private uint nextPerm = 0;
        private IClientAPI ourClient;
        private UUID TransactionID = UUID.Zero;
        private sbyte type = 0;
        private byte wearableType = 0;
        public ulong XferID;

        private DateTime m_lastAccess;
        public DateTime LastAccess
        {
            get { return m_lastAccess; }
        }

        public delegate void UploadCompleteDelegate(AssetBase asset);
        private UploadCompleteDelegate m_assetUploadedDelegate = null;

        public AssetXferUploader(AgentAssetTransactions transactions)
        {
            m_userTransactions = transactions;
            m_lastAccess = DateTime.Now;
        }

        /// <summary>
        /// Process transfer data received from the client.
        /// </summary>
        /// <param name="xferID"></param>
        /// <param name="packetID"></param>
        /// <param name="data"></param>
        /// <returns>True if the transfer is complete, false otherwise or if the xferID was not valid</returns>
        private const uint PACKETID_COMPLETE = 0x80000000;
        public bool HandleXferPacket(ulong xferID, uint packetID, byte[] data)
        {
            bool isComplete = false;
            if (XferID == xferID)
            {
                m_lastAccess = DateTime.Now;
                if ((packetID & PACKETID_COMPLETE) != 0)
                {
                    isComplete = true;
                    packetID &= ~PACKETID_COMPLETE;
                }

                if (packetID == 0)
                {
                    // First (special) header packet with length.
                    int headerLen = sizeof(uint);  // 'size' field below
                    m_assetSize = Utils.BytesToInt(data);
                    m_xferPacketSize = data.Length - headerLen;
                    // We must use any existing buffer, in case we didn't get the first packet first.
                    if ((m_asset.Data == null) || (m_asset.Data.Length <  m_xferPacketSize))
                        m_asset.Data = new byte[m_xferPacketSize];
                    Array.Copy(data, headerLen, m_asset.Data, 0, data.Length - headerLen);
                    m_log.DebugFormat("[XFER]: xferID={0} packetID={1:X4} buffer={2} +{3}@0)", xferID, packetID, m_asset.Data.Length, m_xferPacketSize);
                }
                else
                {
                    // normal header, we already know how big it should be (m_xferPacketSize==1000).
                    if (m_asset.Data == null)
                        m_asset.Data = new byte[0]; // just in case we get the second packet first...

                    int offset = (int)packetID * m_xferPacketSize;  // destination for new data block
                    m_log.DebugFormat("[XFER]: xferID={0} packetID={1:X4} buffer={2} +{3}@{4}", xferID, packetID, m_asset.Data.Length, data.Length, offset);

                    int datalen = data.Length;                  // additional data block size
                    if (datalen > m_xferPacketSize)
                    {
                        // new data packet won't fit based on m_xferPacketSize
                        m_log.ErrorFormat("[XFER]: Expected {0}-byte data packet, received {1} bytes of data.", m_xferPacketSize, datalen);
                        datalen = m_xferPacketSize;
                    }

                    int newbuflen = offset + datalen;           // required size when inserting new block
                    int oldbuflen = m_asset.Data.Length;        // existing data size
                    if (newbuflen > oldbuflen)
                    {
                        // grow buffer
                        byte[] destinationArray = new byte[newbuflen];
                        Array.Copy(m_asset.Data, 0, destinationArray, 0, oldbuflen);
                        m_asset.Data = destinationArray;
                    }
                    // insert data at the correct offset
                    Array.Copy(data, 0, m_asset.Data, offset, datalen);
                }
                ourClient.SendConfirmXfer(xferID, packetID);

                if (isComplete)
                {
                    m_log.DebugFormat("[XFER]: xferID={0} packetID={1:X4} buffer={2} asset={3} (COMPLETE)", xferID, packetID, m_asset.Data.Length, m_assetSize);
                    SendCompleteMessage();
                }
            }

            return isComplete;
        }

        /// <summary>
        /// Initialize asset transfer from the client
        /// </summary>
        /// <param name="xferID"></param>
        /// <param name="packetID"></param>
        /// <param name="data"></param>
        /// <returns>True if the transfer is complete, false otherwise</returns>
        public bool Initialize(IClientAPI remoteClient, UUID assetID, UUID transaction, sbyte type, byte[] data, bool storeLocal, bool tempFile)
        {
            ourClient = remoteClient;
            m_asset = new AssetBase();
            m_asset.FullID = assetID;
            m_asset.Type = type;
            m_asset.Data = data;
            m_asset.Name = "blank";
            m_asset.Description = "empty";
            m_asset.Local = storeLocal;
            m_asset.Temporary = tempFile;

            TransactionID = transaction;
            m_lastAccess = DateTime.Now;

            if (m_asset.Data.Length > 2)
            {
                SendCompleteMessage();
                return true;
            }
            else
            {
                RequestStartXfer();
            }

            return false;
        }

        protected void RequestStartXfer()
        {
            XferID = Util.GetNextXferID();
            ourClient.SendXferRequest(XferID, m_asset.Type, m_asset.FullID, 0, new byte[0]);
            m_lastAccess = DateTime.Now;
        }

        /// <summary>
        /// Stores the uploaded asset under its own ID, <c>UUID.Combine(transaction, secure session)</c>, once. Every upload is
        /// stored when it completes (ADR inventory/0002 point 9): a viewer that saves a wearable or a gesture through AISv3
        /// names the upload to the inventory service by its transaction (<c>hash_id</c>), and the service sets the item's
        /// asset to that ID without ever seeing the upload. The UDP update and create paths use the same stored asset.
        /// </summary>
        /// <returns>False when the asset service refused it; the viewer has been told.</returns>
        public bool StoreUploadedAsset()
        {
            if (m_stored)
                return true;

            // A notecard is checked and recorded before it is stored, whoever it is saved for later: an AISv3 update names this upload by its transaction and
            // the region never sees that item (ADR inventory/0004 decision 3). A record that cannot be written, or a notecard over the size limit, means the
            // upload failed and the asset is not stored; the viewer has been told. The check here is rule (a); rule (b) follows when an item names the upload.
            Scene scene = m_userTransactions.Manager.MyScene;
            if (m_asset.Type == (sbyte)AssetType.Notecard && !scene.RecordNotecardSave(ourClient, ourClient.AgentId, m_asset.FullID, m_asset.Data, UUID.Zero))
                return false;

            try
            {
                scene.CommsManager.AssetCache.AddAsset(m_asset, AssetRequestInfo.GenericNetRequest());
                m_stored = true;
                m_storedType = m_asset.Type;
                return true;
            }
            catch (AssetServerException e)
            {
                m_log.ErrorFormat("[ASSET TRANSACTIONS]: Error uploading asset data for transaction {0}", e);
                ourClient.SendAgentAlertMessage("Unable to upload asset. Please try again later.", false);
                return false;
            }
            catch (NotSupportedException)
            {
                // A type the store does not take from the network (an object), or a material that does not pass the check (ADR 0042 point 3): nothing is stored, and the upload is not complete.
                m_log.ErrorFormat("[ASSET TRANSACTIONS]: The store refused the asset of transaction {0}: it is not accepted from a viewer", TransactionID);
                ourClient.SendAgentAlertMessage("Unable to upload asset.", false);
                return false;
            }
        }

        /// <summary>The type the asset was stored as: what an item update that names this upload can rely on having been checked (a notecard) or not.</summary>
        public sbyte StoredType { get { return m_storedType; } }

        protected void SendCompleteMessage()
        {
            // The upload is finished only once its asset is stored (and a notecard recorded): what waits for a finished upload (an item update that
            // names the transaction, the data a caller asks for) never sees an asset that is not there, and cannot store it itself under another type.
            // The asset is stored first, also when an item is asked for: when that fails the upload is reported failed.
            bool stored = m_createItem ? DoCreateItem(m_createItemCallback) : StoreUploadedAsset();
            if (!stored)
            {
                ourClient.SendAssetUploadCompleteMessage(m_asset.Type, false, UUID.Zero);
                return;
            }

            m_finished = true;
            ourClient.SendAssetUploadCompleteMessage(m_asset.Type, true, m_asset.FullID);
            m_log.DebugFormat("[ASSET TRANSACTIONS]: Uploaded asset data for transaction {0}", TransactionID);

            // Callback to the completion delegate if defined.
            if (m_assetUploadedDelegate != null)
                TriggerWhenUploadComplete(m_assetUploadedDelegate);
        }

        public void RequestCreateInventoryItem(IClientAPI remoteClient, UUID transactionID, UUID folderID,
                                               uint callbackID, string description, string name, sbyte invType,
                                               sbyte type, byte wearableType, uint nextOwnerMask)
        {
            if (TransactionID == transactionID)
            {
                InventFolder = folderID;
                m_name = name;
                m_description = description;
                this.type = type;
                this.invType = invType;
                this.wearableType = wearableType;
                nextPerm = nextOwnerMask;
                m_asset.Name = name;
                m_asset.Description = description;
                m_asset.Type = type;

                if (m_finished)
                {
                    DoCreateItem(callbackID);
                }
                else
                {
                    m_createItem = true; //set flag so the inventory item is created when upload is complete
                    m_createItemCallback = callbackID;
                }
                m_lastAccess = DateTime.Now;
            }
        }

        /// <returns>False when the asset could not be stored (or, for a notecard, recorded); the viewer has been told.</returns>
        private bool DoCreateItem(uint callbackID)
        {
            m_createItem = false;   // don't create or bill for the same item more than once

            // Stored at completion unless the create arrived first; either way only once.
            if (!StoreUploadedAsset())
                return false;

            CachedUserInfo userInfo =
                m_userTransactions.Manager.MyScene.CommsManager.UserService.GetUserDetails(
                    ourClient.AgentId);

            if (userInfo != null)
            {
                InventoryItemBase item = new InventoryItemBase();
                item.Owner = ourClient.AgentId;
                item.CreatorId = ourClient.AgentId.ToString();
                item.ID = UUID.Random();
                item.AssetID = m_asset.FullID;
                item.Description = m_description;
                item.Name = m_name;
                item.AssetType = type;
                item.InvType = invType;
                item.Folder = InventFolder;
                item.BasePermissions = (uint)(PermissionMask.All | PermissionMask.Export);
                item.CurrentPermissions = (uint)(PermissionMask.All | PermissionMask.Export);
                item.GroupPermissions = (uint)PermissionMask.None;
                item.EveryOnePermissions = (uint)PermissionMask.None;
                item.NextPermissions = nextPerm;
                item.Flags = (uint)wearableType;

                item.CreationDate = Util.UnixTimeSinceEpoch();

                // Charge first, store second (handoff brief 117): an upload is stored only once it is paid for, and the charge goes back when the store did not complete the item (the viewer is told).
                IMoneyModule mm = ourClient.Scene.RequestModuleInterface<IMoneyModule>();
                bool charged = false;
                if (mm != null && mm.UploadChargeApplies((AssetType)m_asset.Type) && !m_asset.Temporary)
                {
                    if (!mm.ApplyUploadCharge(ourClient.AgentId))
                    {
                        ourClient.SendAgentAlertMessage("Unable to upload asset. The upload charge could not be made.", false);
                        return true;   // the asset was received; no item is made for an upload that was not paid for
                    }
                    charged = true;
                }

                if (!InventoryWriteGuard.Run(ourClient, "Storing the uploaded item " + item.ID, () => userInfo.AddItem(item)))
                {
                    if (charged)
                        mm.RefundCharge(ourClient.AgentId, mm.GetEconomyData().PriceUpload, "Upload charge refunded");
                    return true;   // the upload itself worked; the viewer has been told the item was not stored
                }
                ourClient.SendInventoryItemCreateUpdate(item, callbackID);
            }
            else
            {
                m_log.ErrorFormat("[ASSET TRANSACTIONS]: Could not find user {0} for inventory item creation", ourClient.AgentId);
            }

            return true;
        }

        public void TriggerWhenUploadComplete(UploadCompleteDelegate callback)
        {
            if (m_finished && m_stored && callback != null)
            {
                callback(m_asset);
                m_assetUploadedDelegate = null; // we've used this one
            }
            else
            {
                m_assetUploadedDelegate = callback; // save it for later
            }
        }
    }
}
