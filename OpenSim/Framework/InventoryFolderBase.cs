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

using LibreMetaverse;
using System.Collections.Generic;

namespace OpenSim.Framework
{
    /// <summary>
    /// A Class for folders which contain users inventory
    /// </summary>
    public class InventoryFolderBase : InventoryNodeBase
    {
        public enum FolderLevel : byte
        {
            Root = 0,
            TopLevel,
            Leaf
        }

        /// <summary>
        /// The folder this folder is contained in
        /// </summary>
        private UUID _parentID;

        /// <summary>
        /// Type of items normally stored in this folder
        /// </summary>
        private short _type;

        /// <summary>
        /// The folder's version: raised by one, in the database, by every change to the folder or its contents, and how
        /// a viewer decides what to fetch again. 32-bit, as the column is (ADR inventory/0002 point 8); it only goes up.
        /// </summary>
        private int _version;

        /// <summary>
        /// The level this folder is at (LEVEL: root, toplevel, leaf. leaf is default)
        /// </summary>
        private FolderLevel _level = FolderLevel.Leaf;

        /// <summary>
        /// Items in this folder
        /// </summary>
        private List<InventoryItemBase> _items = new List<InventoryItemBase>();

        /// <summary>
        /// Subfolder node information
        /// </summary>
        private List<InventorySubFolderBase> _subFolders = new List<InventorySubFolderBase>();


        public virtual UUID ParentID
        {
            get { return _parentID; }
            set { _parentID = value; }
        }

        public virtual short Type
        {
            get { return _type; }
            set { _type = value; }
        }

        public virtual int Version
        {
            get { return _version; }
            set { _version = value; }
        }

        public virtual FolderLevel Level
        {
            get { return _level; }
            set { _level = value; }
        }

        public virtual List<InventoryItemBase> Items
        {
            get { return _items; }
        }

        public virtual List<InventorySubFolderBase> SubFolders
        {
            get { return _subFolders; }
        }

        public void SerializeToLLSD(LLSDSerializationDictionary contents)
        {
            contents.WriteStartMap("folder"); //Start item kvp
            contents["folder_id"] = this.ID;
            contents["parent_id"] = this.ParentID;
            contents["name"] = this.Name;
            contents["type"] = this.Type;
            contents["preferred_type"] = this.Type;
            contents.WriteEndMap(/*"folder"*/); //end array items
        }
        public InventoryFolderBase()
        {
        }

        public InventoryFolderBase(UUID id)
        {
            ID = id;
        }

        public InventoryFolderBase(UUID id, UUID owner)
        {
            ID = id;
            Owner = owner;
        }

        public InventoryFolderBase(UUID id, string name, UUID owner, UUID parent)
        {
            ID = id;
            Name = name;
            Owner = owner;
            ParentID = parent;
        }

        public InventoryFolderBase(UUID id, string name, UUID owner, short type, UUID parent, int version)
        {
            ID = id;
            Name = name;
            Owner = owner;
            Type = type;
            ParentID = parent;
            Version = version;
        }
    }
}
