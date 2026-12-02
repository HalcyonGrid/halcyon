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
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using log4net;
using Halcyon.Configuration;
using LibreMetaverse;

namespace Halcyon.Framework.Communications.Cache
{
    /// <summary>The permission masks of an agent's copy of a library item.</summary>
    public struct LibraryCopyMasks
    {
        public uint Base, Current, Next, Everyone, Group;
    }

    /// <summary>
    /// Basically a hack to give us a Inventory library while we don't have a inventory server
    /// once the server is fully implemented then should read the data from that
    /// </summary>
    public class LibraryRootFolder : InventoryFolderImpl
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// The library's owner: Second Life's library owner, the id the viewers choose the library capability, the "from the library" rights and the library's
        /// cache file by (ADR inventory/0005). Every place that names the library's owner reads this.
        /// </summary>
        public static readonly UUID OwnerId = new UUID("ba2a564a-f0f1-4b82-9c61-b7520bfcd09f");

        /// <summary>
        /// The id the library had before ADR inventory/0005. It is no longer the owner of anything the library serves; it stays to recognise what was stored under it
        /// (the creator of an item copied out of the library, an OAR's creator, a fetch that still names it).
        /// </summary>
        public static readonly UUID LegacyOwnerId = new UUID("11111111-1111-0000-0000-000100bba000");

        /// <summary>The name the name service answers for the library's owner (and for the legacy id), as it always has (ADR inventory/0005 point 6).</summary>
        public const string OwnerFirstName = "Mr";

        /// <summary>The last name of the library owner's answer.</summary>
        public const string OwnerLastName = "Halcyon";

        /// <summary>Whether an id is the library's owner: the current one, or the legacy one that stored rows may still carry.</summary>
        public static bool IsLibraryOwner(UUID id)
        {
            return id == OwnerId || id == LegacyOwnerId;
        }

        /// <summary>
        /// The masks of the copy of a library item that an agent makes: the item's next-owner permissions, and never a right the library item's own base does not hold
        /// (a library file may list a next-owner mask beyond the base; the copy then is no stronger than the item). The everyone and group masks are limited the same way.
        /// </summary>
        public static LibraryCopyMasks CopyMasksOf(InventoryItemBase item)
        {
            uint next = item.NextPermissions & item.BasePermissions;
            return new LibraryCopyMasks
            {
                Base = next,
                Current = next,
                Next = next,
                Everyone = item.EveryOnePermissions & next,
                Group = item.GroupPermissions & next,
            };
        }

        private UUID libOwner = OwnerId;

        /// <summary>
        /// Holds the root library folder and all its descendents.  This is really only used during inventory
        /// setup so that we don't have to repeatedly search the tree of library folders.
        /// </summary>
        protected Dictionary<UUID, InventoryFolderImpl> libraryFolders
            = new Dictionary<UUID, InventoryFolderImpl>();
        
        public LibraryRootFolder(string pLibrariesLocation, string libraryName)
        {
            Owner = libOwner;
            ID = new UUID("00000112-000f-0000-0000-000100bba000");
            Name = libraryName;
            ParentID = UUID.Zero;
            Type = (short) 8;
            Version = (ushort) 1;

            libraryFolders.Add(ID, this);

            LoadLibraries(pLibrariesLocation);
            AssignVersions();
        }

        /// <summary>
        /// Gives every library folder a version made from what it holds. A viewer keeps the library in its cache and trusts a
        /// folder whose version still matches, and the library never changes while a process runs, so every folder once said 1:
        /// a viewer that had cached a folder without its items (or before the library gained some) was never told otherwise.
        /// The version is a hash of the folder's own items and subfolders (never 0 or 1), so it is the same in every process that
        /// reads the same files (the user server's login skeleton, the inventory service's answers) and changes when they do.
        /// </summary>
        private void AssignVersions()
        {
            foreach (InventoryFolderImpl folder in libraryFolders.Values)
            {
                // FNV-1a over the folder's name and type, then its items and subfolders in ID order.
                uint hash = 2166136261;
                Action<string> add = text =>
                {
                    foreach (byte b in System.Text.Encoding.UTF8.GetBytes(text ?? String.Empty))
                        hash = (hash ^ b) * 16777619;
                    hash = (hash ^ 0xFF) * 16777619;
                };

                add(folder.Name);
                add(folder.Type.ToString());
                foreach (InventoryItemBase item in folder.Items.OrderBy(i => i.ID))
                {
                    add(item.ID.ToString());
                    add(item.AssetID.ToString());
                    add(item.Name);
                    add(item.Description);
                    add(item.AssetType + "/" + item.InvType + "/" + item.Flags);
                    add(item.BasePermissions + "/" + item.CurrentPermissions + "/" + item.GroupPermissions + "/" + item.EveryOnePermissions + "/" + item.NextPermissions);
                }
                foreach (InventoryFolderImpl child in folder.RequestListOfFolderImpls().OrderBy(f => f.ID))
                {
                    add(child.ID.ToString());
                    add(child.Name);
                    add(child.Type.ToString());
                }

                folder.Version = 2 + (int)(hash % 1000000000u);
            }
        }

        public InventoryItemBase CreateItem(UUID inventoryID, UUID assetID, string name, string description,
                                            int assetType, int invType, UUID parentFolderID)
        {
            InventoryItemBase item = new InventoryItemBase();
            item.Owner = libOwner;
            item.CreatorId = libOwner.ToString();
            item.ID = inventoryID;
            item.AssetID = assetID;
            item.Description = description;
            item.Name = name;
            item.AssetType = assetType;
            item.InvType = invType;
            item.Folder = parentFolderID;
            item.BasePermissions = (uint)(PermissionMask.All | PermissionMask.Export);
            item.CurrentPermissions = (uint)(PermissionMask.All | PermissionMask.Export);
            item.GroupPermissions = (uint)PermissionMask.None;
            item.EveryOnePermissions = (uint)(PermissionMask.All | PermissionMask.Export);
            item.NextPermissions = (uint)(PermissionMask.All | PermissionMask.Export);
            return item;
        }

        /// <summary>
        /// Use the asset set information at path to load assets
        /// </summary>
        /// <param name="path"></param>
        /// <param name="assets"></param>
        protected void LoadLibraries(string librariesControlPath)
        {
            m_log.InfoFormat("[LIBRARY INVENTORY]: Loading library control file {0}", librariesControlPath);
            LoadFromFile(librariesControlPath, "Libraries control", ReadLibraryFromConfig);
        }

        /// <summary>
        /// Read a library set from config
        /// </summary>
        /// <param name="config"></param>
        protected void ReadLibraryFromConfig(IConfig config, string path)
        {
            string basePath = Path.GetDirectoryName(path);
            string foldersPath
                = Path.Combine(
                    basePath, config.GetString("foldersFile", String.Empty));

            LoadFromFile(foldersPath, "Library folders", ReadFolderFromConfig);

            string itemsPath
                = Path.Combine(
                    basePath, config.GetString("itemsFile", String.Empty));

            LoadFromFile(itemsPath, "Library items", ReadItemFromConfig);
        }

        /// <summary>
        /// Read a library inventory folder from a loaded configuration
        /// </summary>
        /// <param name="source"></param>
        private void ReadFolderFromConfig(IConfig config, string path)
        {
            InventoryFolderImpl folderInfo = new InventoryFolderImpl();

            folderInfo.ID = new UUID(config.GetString("folderID", ID.ToString()));
            folderInfo.Name = config.GetString("name", "unknown");
            folderInfo.ParentID = new UUID(config.GetString("parentFolderID", ID.ToString()));
            folderInfo.Type = (short)config.GetInt("type", 8);

            folderInfo.Owner = libOwner;
            folderInfo.Version = 1;

            if (libraryFolders.ContainsKey(folderInfo.ParentID))
            {
                InventoryFolderImpl parentFolder = libraryFolders[folderInfo.ParentID];

                libraryFolders.Add(folderInfo.ID, folderInfo);
                parentFolder.AddChildFolder(folderInfo);

//                 m_log.InfoFormat("[LIBRARY INVENTORY]: Adding folder {0} ({1})", folderInfo.name, folderInfo.folderID);
            }
            else
            {
                m_log.WarnFormat(
                    "[LIBRARY INVENTORY]: Couldn't add folder {0} ({1}) since parent folder with ID {2} does not exist!",
                    folderInfo.Name, folderInfo.ID, folderInfo.ParentID);
            }
        }

        /// <summary>
        /// Read a library inventory item metadata from a loaded configuration
        /// </summary>
        /// <param name="source"></param>
        private void ReadItemFromConfig(IConfig config, string path)
        {
            InventoryItemBase item = new InventoryItemBase();
            item.Owner = libOwner;
            item.CreatorId = libOwner.ToString();
            item.ID = new UUID(config.GetString("inventoryID", ID.ToString()));
            item.AssetID = new UUID(config.GetString("assetID", item.ID.ToString()));
            item.Folder = new UUID(config.GetString("folderID", ID.ToString()));
            item.Name = config.GetString("name", String.Empty);
            item.Description = config.GetString("description", item.Name);
            item.InvType = config.GetInt("inventoryType", 0);
            item.AssetType = config.GetInt("assetType", item.InvType);
            // The flags of an inventory item; for a wearable, its wearable type (what the default outfit reads, DefaultOutfit).
            item.Flags = (uint)config.GetLong("flags", 0);
            item.BasePermissions = (uint)config.GetLong("basePermissions",(uint)(PermissionMask.All | PermissionMask.Export));
            item.CurrentPermissions = (uint)config.GetLong("currentPermissions", (uint)(PermissionMask.All | PermissionMask.Export));
            item.GroupPermissions = (uint)config.GetLong("groupPermissions", (uint)PermissionMask.None);
            item.EveryOnePermissions = (uint)config.GetLong("everyonePermissions", (uint)(PermissionMask.All | PermissionMask.Export));
            item.NextPermissions = (uint)config.GetLong("nextPermissions", (uint)(PermissionMask.All | PermissionMask.Export));

            if (libraryFolders.ContainsKey(item.Folder))
            {
                InventoryFolderImpl parentFolder = libraryFolders[item.Folder];
                
                if (parentFolder.FindItem(item.ID) == null)
                {
                    parentFolder.Items.Add(item);
                }
                else
                {
                    m_log.WarnFormat("[LIBRARY INVENTORY] Item {1} [{0}] not added, duplicate item", item.ID, item.Name);
                }
            }
            else
            {
                m_log.WarnFormat(
                    "[LIBRARY INVENTORY]: Couldn't add item {0} ({1}) since parent folder with ID {2} does not exist!",
                    item.Name, item.ID, item.Folder);
            }
        }

        private delegate void ConfigAction(IConfig config, string path);

        /// <summary>
        /// Load the given configuration at a path and perform an action on each Config contained within it
        /// </summary>
        /// <param name="path"></param>
        /// <param name="fileDescription"></param>
        /// <param name="action"></param>
        private static void LoadFromFile(string path, string fileDescription, ConfigAction action)
        {
            if (File.Exists(path))
            {
                try
                {
                    ConfigSource source = SectionXmlFile.Read(path);

                    for (int i = 0; i < source.Configs.Count; i++)
                    {
                        action(source.Configs[i], path);
                    }
                }
                catch (XmlException e)
                {
                    m_log.ErrorFormat("[LIBRARY INVENTORY]: Error loading {0} : {1}", path, e);
                }
            }
            else
            {
                m_log.ErrorFormat("[LIBRARY INVENTORY]: {0} file {1} does not exist!", fileDescription, path);
            }
        }

        /// <summary>
        /// Looks like a simple getter, but is written like this for some consistency with the other Request
        /// methods in the superclass
        /// </summary>
        /// <returns></returns>
        public Dictionary<UUID, InventoryFolderImpl> RequestSelfAndDescendentFolders()
        {
            return libraryFolders;
        }
    }
}
