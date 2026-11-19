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
using System.Linq;
using System.Reflection;
using log4net;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Capabilities;
using OSDMap = LibreMetaverse.StructuredData.OSDMap;
using OSDArray = LibreMetaverse.StructuredData.OSDArray;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// What the moved fetch capabilities remember about failures, per capability: a folder or item that failed to load
    /// several times recently is not tried again for a while. Soft state, as it was in the region.
    /// </summary>
    public sealed class FetchFailures
    {
        internal readonly Dictionary<UUID, TimestampedItem<int>> Folders = new Dictionary<UUID, TimestampedItem<int>>();
        internal readonly Dictionary<UUID, TimestampedItem<int>> Items = new Dictionary<UUID, TimestampedItem<int>>();
    }

    /// <summary>
    /// The four fetch capabilities, moved from the region's InventoryCapsModule unchanged in behaviour (ADR inventory/0002
    /// point 2): FetchInventoryDescendents2 and FetchLibDescendents2 (one handler), FetchInventory2 and FetchLib2. Every
    /// read is as the capability's agent, through <see cref="ICheckedInventoryStorage"/>. The one difference from the
    /// region is in <see cref="InventoryServer"/>: no UTF-8 byte-order mark before the LLSD (point 10).
    /// </summary>
    public sealed class FetchCapabilities
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private const int MAX_FOLDER_FAIL_COUNT = 5;
        private const int FOLDER_FAIL_TRACKING_TIME = 15 * 60; //15 minutes
        private const int MAX_ITEM_FAIL_COUNT = 5;
        private const int ITEM_FAIL_TRACKING_TIME = 5 * 60; //5 minutes

        private readonly ICheckedInventoryStorage m_checkedStorageProvider;
        private readonly InventoryFolderImpl m_libraryFolder;

        public FetchCapabilities(ICheckedInventoryStorage storage, InventoryFolderImpl library)
        {
            m_checkedStorageProvider = storage;
            m_libraryFolder = library;
        }

        /// <summary>FetchInventoryDescendents2 and FetchLibDescendents2.</summary>
        public byte[] FetchInventoryDescendentsRequest(string request, UUID agentId, FetchFailures failures)
        {
            Dictionary<UUID, TimestampedItem<int>> m_blackListedFolders = failures.Folders;

            OSDMap map = (OSDMap)OSDParser.DeserializeLLSDXml(request);
            OSDArray osdFoldersRequested = (OSDArray)map["folders"];

            LLSDSerializationDictionary contents = new LLSDSerializationDictionary();
            contents.WriteStartMap("llsd"); //Start llsd

            contents.WriteKey("folders"); //Start array items
            contents.WriteStartArray("folders"); //Start array folders

            foreach (OSD folderInfo in osdFoldersRequested)
            {
                OSDMap fiMap = folderInfo as OSDMap;
                if (fiMap == null)
                    continue;

                UUID folderId = fiMap["folder_id"].AsUUID();
                bool fetchItems = fiMap["fetch_items"].AsBoolean();
                bool fetchFolders = fiMap["fetch_folders"].AsBoolean();
                int count = 0;

                InventoryFolderBase folder = null;

                try
                {
                    if (folderId == UUID.Zero)
                    {
                        //indicates the client wants the root for this user
                        folder = m_checkedStorageProvider.FindFolderForType(agentId, (AssetType)FolderType.Root);
                        folderId = folder.ID;
                    }
                    else
                    {
                        lock (m_blackListedFolders)
                        {
                            TimestampedItem<int> entry;
                            if (m_blackListedFolders.TryGetValue(folderId, out entry))
                            {
                                if (entry.ElapsedSeconds > FOLDER_FAIL_TRACKING_TIME)
                                {
                                    m_blackListedFolders.Remove(folderId);
                                }
                                else
                                {
                                    if (entry.Item >= MAX_FOLDER_FAIL_COUNT)
                                    {
                                        //we're at the fail threshold. return a fake folder
                                        folder = new InventoryFolderBase { ID = folderId, Name = "[unable to load folder]", Owner = agentId };

                                        m_log.ErrorFormat("[CAPS/INVENTORY]: Fail threshold reached for {0}, sending empty folder", folderId);
                                    }
                                }
                            }
                        }

                        if (folder == null)
                        {
                            // See if its a library folder
                            if (m_libraryFolder != null)
                                folder = m_libraryFolder.FindFolder(folderId);

                            if (folder == null)
                            {
                                // Nope, Look for it in regular folders
                                folder = m_checkedStorageProvider.GetFolder(agentId, folderId);
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[CAPS/INVENTORY] Could not retrieve requested folder {0} for {1}: {2}",
                        folderId, agentId, e);

                    if (folderId != UUID.Zero)
                    {
                        lock (m_blackListedFolders)
                        {
                            TimestampedItem<int> entry;
                            if (m_blackListedFolders.TryGetValue(folderId, out entry))
                            {
                                entry.ResetTimestamp();
                                entry.Item = entry.Item + 1;
                            }
                            else
                            {
                                m_blackListedFolders.Add(folderId, new TimestampedItem<int>(1));
                            }
                        }
                    }

                    continue;
                }

                contents.WriteStartMap("internalContents"); //Start internalContents kvp

                //Set the normal stuff
                contents["agent_id"] = folder.Owner;
                contents["owner_id"] = folder.Owner;
                contents["folder_id"] = folder.ID;

                contents.WriteKey("items"); //Start array items
                contents.WriteStartArray("items");

                List<UUID> linkedFolders = new List<UUID>();

                if (fetchItems)
                {
                    foreach (InventoryItemBase item in folder.Items)
                    {
                        if (item.AssetType == (int)AssetType.LinkFolder)
                        {
                            // Add this when we do categories below
                            linkedFolders.Add(item.AssetID);
                        }
                        else if (item.AssetType == (int)AssetType.Link)
                        {
                            try
                            {
                                InventoryItemBase linkedItem = m_checkedStorageProvider.GetItem(agentId, item.AssetID, UUID.Zero);

                                if (linkedItem != null)
                                {
                                    linkedItem.SerializeToLLSD(contents);
                                }
                                else
                                {
                                    m_log.ErrorFormat(
                                        "[CAPS/INVENTORY] Failed to resolve link to item {0} for {1}",
                                        item.AssetID, agentId);
                                }
                                // Don't add it to the count. It was accounted for with the link.
                                //count++;
                            }
                            catch (Exception e)
                            {
                                m_log.ErrorFormat(
                                    "[CAPS/INVENTORY] Failed to resolve link to item {0} for {1}: {2}",
                                    item.AssetID, agentId, e.Message);
                            }
                        }

                        // Now that we've sent the original to the viewer, and it has created a dummy
                        // node for the parent if it's new to the viewer, we can send the actual link
                        // to the item or folder it is now aware of.
                        item.SerializeToLLSD(contents);
                        count++;
                    }
                }

                contents.WriteEndArray(/*"items"*/); //end array items

                contents.WriteKey("categories"); //Start array cats
                contents.WriteStartArray("categories"); //We don't send any folders

                // If there were linked folders include the folders referenced here
                if (linkedFolders.Count > 0)
                {
                    foreach (UUID linkedFolderID in linkedFolders)
                    {
                        try
                        {
                            InventoryFolderBase linkedFolder = m_checkedStorageProvider.GetFolderAttributes(agentId, linkedFolderID);
                            if (linkedFolder != null)
                            {
                                linkedFolder.SerializeToLLSD(contents);
                                // Don't add it to the count.. it was accounted for with the link.
                                //count++;
                            }
                        }
                        catch (InventoryObjectMissingException)
                        {
                            m_log.ErrorFormat("[CAPS/INVENTORY] Failed to resolve link to folder {0} for {1}",
                                linkedFolderID, agentId);
                        }
                        catch (Exception e)
                        {
                            m_log.ErrorFormat(
                                "[CAPS/INVENTORY] Failed to resolve link to folder {0} for {1}: {2}",
                                linkedFolderID, agentId, e);
                        }
                    }
                }

                if (fetchFolders)
                {
                    foreach (InventorySubFolderBase subFolder in SubFoldersOf(folder))
                    {
                        subFolder.SerializeToLLSD(contents, folder.ID);
                        count++;
                    }
                }

                contents.WriteEndArray(/*"categories"*/);

                contents["descendents"] = count;
                contents["version"] = folder.Version;

                //Now add it to the folder array
                contents.WriteEndMap(); //end array internalContents
            }

            contents.WriteEndArray(); //end array folders
            contents.WriteEndMap(/*"llsd"*/); //end llsd

            return (contents.GetSerializer());
        }

        /// <summary>
        /// The subfolders of a folder as a fetch lists them. The database store fills a folder's <c>SubFolders</c>; the library
        /// (<see cref="InventoryFolderImpl"/>, built from files) keeps its children in its own tree and leaves <c>SubFolders</c> empty,
        /// so a fetch of a library folder named none of its subfolders and counted none of them (handoff brief 59).
        /// </summary>
        private static IEnumerable<InventorySubFolderBase> SubFoldersOf(InventoryFolderBase folder)
        {
            if (folder is InventoryFolderImpl library && folder.SubFolders.Count == 0)
            {
                return library.RequestListOfFolderImpls()
                    .Select(child => new InventorySubFolderBase { ID = child.ID, Name = child.Name, Owner = child.Owner, Type = child.Type })
                    .ToList();
            }

            return folder.SubFolders;
        }

        /// <summary>
        /// Tracks that there was an error fetching an item
        /// </summary>
        private static void AccountItemFetchFailure(Dictionary<UUID, TimestampedItem<int>> m_BlacklistedItems, UUID itemId)
        {
            lock (m_BlacklistedItems)
            {
                TimestampedItem<int> entry;
                if (m_BlacklistedItems.TryGetValue(itemId, out entry))
                {
                    entry.ResetTimestamp();
                    entry.Item = entry.Item + 1;
                }
                else
                {
                    //add this brand new one
                    m_BlacklistedItems.Add(itemId, new TimestampedItem<int>(1));

                    //also clean out old ones
                    System.Lazy<List<UUID>> deadKeys = new System.Lazy<List<UUID>>();
                    foreach (var kvp in m_BlacklistedItems)
                    {
                        if (kvp.Value.ElapsedSeconds > ITEM_FAIL_TRACKING_TIME)
                        {
                            deadKeys.Value.Add(kvp.Key);
                        }
                    }

                    if (deadKeys.IsValueCreated)
                    {
                        foreach (UUID id in deadKeys.Value)
                        {
                            m_BlacklistedItems.Remove(id);
                        }
                    }
                }
            }
        }

        /// <summary>FetchInventory2.</summary>
        public string FetchInventoryRequest(string request, UUID agentId, FetchFailures failures)
        {
            Dictionary<UUID, TimestampedItem<int>> m_BlacklistedItems = failures.Items;

            OSDMap requestmap = (OSDMap)OSDParser.DeserializeLLSDXml(Utils.StringToBytes(request));
            OSDArray itemsRequested = (OSDArray)requestmap["items"];
            string reply;
            LLSDFetchInventory llsdReply = new LLSDFetchInventory();
            llsdReply.agent_id = agentId;

            foreach (OSDMap osdItemId in itemsRequested)
            {
                UUID itemId = osdItemId["item_id"].AsUUID();

                if (itemId == UUID.Zero)
                    continue;   // don't bother

                try
                {
                    //see if we already know that this is a fail
                    lock (m_BlacklistedItems)
                    {
                        TimestampedItem<int> val;
                        if (m_BlacklistedItems.TryGetValue(itemId, out val))
                        {
                            //expired?
                            if (val.ElapsedSeconds > ITEM_FAIL_TRACKING_TIME)
                            {
                                m_BlacklistedItems.Remove(itemId);
                            }
                            else
                            {
                                if (val.Item >= MAX_ITEM_FAIL_COUNT)
                                {
                                    //at the max fail count, don't even try to look this one up
                                    continue;
                                }
                            }
                        }
                    }

                    InventoryItemBase item = m_checkedStorageProvider.GetItem(agentId, itemId, UUID.Zero);

                    if (item != null)
                    {
                        llsdReply.items.Array.Add(ConvertInventoryItem(item));
                    }
                    else
                    {
                        AccountItemFetchFailure(m_BlacklistedItems, itemId);
                    }
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[CAPS/FETCH INVENTORY HANDLER] Could not retrieve requested inventory item {0} for {1}: {2}",
                        itemId, agentId, e);

                    AccountItemFetchFailure(m_BlacklistedItems, itemId);
                }
            }

            reply = LLSDHelpers.SerializeLLSDReply(llsdReply);

            return reply;
        }

        /// <summary>FetchLib2.</summary>
        public string FetchLibraryRequest(string request, UUID agentId)
        {
            OSDMap requestmap = (OSDMap)OSDParser.DeserializeLLSDXml(Utils.StringToBytes(request));
            OSDArray itemsRequested = null;
            string reply;

            LLSDFetchInventory llsdReply = new LLSDFetchInventory();

            if (requestmap.ContainsKey("items"))
            {
                itemsRequested = (OSDArray)requestmap["items"];

                foreach (OSDMap osdItemId in itemsRequested)
                {
                    UUID itemId = osdItemId["item_id"].AsUUID();

                    try
                    {
                        InventoryItemBase item = m_libraryFolder.FindItem(itemId);

                        if (item != null)
                        {
                            llsdReply.agent_id = item.Owner;
                            llsdReply.items.Array.Add(ConvertInventoryItem(item));
                        }
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat(
                            "[CAPS/FETCH LIBRARY HANDLER] Could not retrieve requested library item {0} for {1}: {2}",
                            itemId, agentId, e);
                    }
                }
            }
            else
            {
                // Cool VL seems to invoke this with only "agent_id" and "cap_name"=="FetchLib2" (perhaps for the root folder of the Library?)
                // At any rate, this causes an exception and craps out the whole function with no handling.
                // Instead, we'll respond to Cool VL with an empty LLSDFetchInventory response, which has agent_id filled and empty items array.
                if (requestmap.ContainsKey("cap_name") && requestmap.ContainsKey("agent_id"))
                {
                    UUID agent_id = requestmap["agent_id"].AsUUID();
                    string cap_name = requestmap["cap_name"].AsString();
                    // Since we don't understand the request, and nothing was passed for requestmap["items"],
                    // rather than crash with an exception, leave llsdReply.items as an empty array.
                    llsdReply.agent_id = agent_id;
                    m_log.ErrorFormat(
                        "[CAPS/FETCH LIBRARY HANDLER] Did not understand library request {0} for {1}", cap_name, agent_id);
                }
            }

            reply = LLSDHelpers.SerializeLLSDReply(llsdReply);

            return reply;
        }

        /// <summary>
        /// Convert an internal inventory item object into an LLSD object.
        /// </summary>
        private static LLSDInventoryItem ConvertInventoryItem(InventoryItemBase invItem)
        {
            LLSDInventoryItem llsdItem = new LLSDInventoryItem();
            llsdItem.asset_id = invItem.AssetID;
            llsdItem.created_at = invItem.CreationDate;
            llsdItem.desc = invItem.Description;
            llsdItem.flags = (int)Halcyon.Data.InventoryItemRules.FlagsForViewer(invItem);
            llsdItem.item_id = invItem.ID;
            llsdItem.name = invItem.Name;
            llsdItem.parent_id = invItem.Folder;
            llsdItem.type = invItem.AssetType;
            llsdItem.inv_type = invItem.InvType;

            llsdItem.permissions = new LLSDPermissions();
            llsdItem.permissions.creator_id = invItem.CreatorIdAsUuid;
            llsdItem.permissions.base_mask = (int)invItem.CurrentPermissions;
            llsdItem.permissions.everyone_mask = (int)invItem.EveryOnePermissions;
            llsdItem.permissions.group_id = invItem.GroupID;
            llsdItem.permissions.group_mask = (int)invItem.GroupPermissions;
            llsdItem.permissions.is_owner_group = invItem.GroupOwned;
            llsdItem.permissions.next_owner_mask = (int)invItem.NextPermissions;
            llsdItem.permissions.owner_id = invItem.Owner;
            llsdItem.permissions.owner_mask = (int)Halcyon.Data.InventoryItemRules.OwnerMaskForViewer(invItem);
            llsdItem.sale_info = new LLSDSaleInfo();
            llsdItem.sale_info.sale_price = invItem.SalePrice;
            llsdItem.sale_info.sale_type = invItem.SaleType;

            return llsdItem;
        }
    }
}
