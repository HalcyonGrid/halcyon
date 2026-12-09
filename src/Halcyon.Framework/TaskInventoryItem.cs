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
using LibreMetaverse;

namespace Halcyon.Framework
{
    /// <summary>
    /// Represents an item in a task inventory
    /// </summary>
    public class TaskInventoryItem : IInventoryItem, ICloneable
    {
        /// <summary>
        /// XXX This should really be factored out into some constants class.
        /// </summary>
        private const uint FULL_MASK_PERMISSIONS_GENERAL = 2147483647;

        /// <summary>
        /// Inventory types
        /// </summary>
        public static string[] InvTypes = new string[]
            {
                "texture",
                "sound",
                "calling_card",
                "landmark",
                String.Empty,
                String.Empty,
                "object",
                "notecard",
                String.Empty,
                String.Empty,
                "lsl_text",
                String.Empty,
                String.Empty,
                "bodypart",
                String.Empty,
                "snapshot",
                String.Empty,
                String.Empty,
                "wearable",
                "animation",
                "gesture"
            };

        /// <summary>
        /// Asset types
        /// </summary>
        public static string[] Types = new string[]
            {
                "texture",
                "sound",
                "callcard",
                "landmark",
                "clothing", // Deprecated
                "clothing",
                "object",
                "notecard",
                "category",
                "root",
                "lsltext",
                "lslbyte",
                "txtr_tga",
                "bodypart",
                "trash",
                "snapshot",
                "lstndfnd",
                "snd_wav",
                "img_tga",
                "jpeg",
                "animatn",
                "gesture"
            };

        private UUID _assetID = UUID.Zero;

        private uint _baseMask = FULL_MASK_PERMISSIONS_GENERAL;
        private uint _creationDate = 0;
        private uint _acquiredDate = 0;
        private UUID _creatorID = UUID.Zero;
        private string _description = String.Empty;
        private uint _everyoneMask = FULL_MASK_PERMISSIONS_GENERAL;
        private uint _flags = 0;
        private UUID _groupID = UUID.Zero;
        private uint _groupMask = FULL_MASK_PERMISSIONS_GENERAL;

        private int _invType = 0;
        private UUID _itemID = UUID.Zero;
        private UUID _lastOwnerID = UUID.Zero;
        private string _name = String.Empty;
        private uint _nextOwnerMask = FULL_MASK_PERMISSIONS_GENERAL;
        private UUID _ownerID = UUID.Zero;
        private uint _ownerMask = FULL_MASK_PERMISSIONS_GENERAL;
        private UUID _parentID = UUID.Zero; //parent folder id
        private UUID _parentPartID = UUID.Zero; // SceneObjectPart this is inside
        private UUID _permsGranter;
        private int _permsMask;
        private int _type = 0;
        private UUID _oldID;
        private bool _hasControls = false;    // does not need to be serialized, reassigned on startup/rez

        public bool ContainsMultipleItems
        {
            get
            {
                return (Flags & (uint)InventoryItemBase.Flag.OBJECT_HAS_MULTIPLE_ITEMS) != 0;
            }
        }

        public UUID AssetID {
            get {
                return _assetID;
            }
            set {
                _assetID = value;
            }
        }

        public uint BasePermissions {
            get {
                return _baseMask;
            }
            set {
                _baseMask = value;
            }
        }

        public uint CreationDate {
            get {
                return _creationDate;
            }
            set {
                _creationDate = value;
            }
        }

        /// <summary>
        /// When the item came to the prim whose inventory holds it, in seconds since 1970 (UTC); 0 means no time was recorded (an item stored before 10.1, or last saved by a
        /// region of 10.0.x), and none is made up: it is NULL in the region database, absent in Thoosa and the XML, and llGetInventoryAcquireTime answers an empty string for it. It is not <see cref="CreationDate"/>, which is the item's creation in the inventory it came from. Set when the item is added to a prim; kept
        /// by an edit, a recompile, a restart, a crossing, taking the object and rezzing it again, and a copy of the object (ADR scripting/0005).
        /// </summary>
        public uint AcquiredDate {
            get {
                return _acquiredDate;
            }
            set {
                _acquiredDate = value;
            }
        }

        /// <summary>No element is written for an item with no recorded time, so an object that has none is stored as it was before 10.1.</summary>
        public bool ShouldSerializeAcquiredDate()
        {
            return _acquiredDate != 0;
        }

        public UUID CreatorID {
            get {
                return _creatorID;
            }
            set {
                _creatorID = value;
            }
        }

        public string Description {
            get {
                return _description;
            }
            set {
                _description = value;
            }
        }

        public uint EveryonePermissions {
            get {
                return _everyoneMask;
            }
            set {
                _everyoneMask = value;
            }
        }

        /// <summary>
        /// Added to support IInventoryItem
        /// </summary>
        public uint EveryOnePermissions
        {
            get { return EveryonePermissions; }
        }

        public uint Flags {
            get {
                return _flags;
            }
            set {
                _flags = value;
            }
        }

        public UUID GroupID {
            get {
                return _groupID;
            }
            set {
                _groupID = value;
            }
        }

        public uint GroupPermissions {
            get {
                return _groupMask;
            }
            set {
                _groupMask = value;
            }
        }

        public int InvType {
            get {
                return _invType;
            }
            set {
                _invType = value;
            }
        }

        public UUID ItemID {
            get {
                return _itemID;
            }
            set {
                _itemID = value;
            }
        }

        public UUID OldItemID {
            get {
                return _oldID;
            }
            set {
                _oldID = value;
            }
        }

        public UUID LastOwnerID {
            get {
                return _lastOwnerID;
            }
            set {
                _lastOwnerID = value;
            }
        }

        public string Name {
            get {
                return _name;
            }
            set {
                _name = value;
            }
        }

        public uint NextPermissions {
            get {
                return _nextOwnerMask;
            }
            set {
                _nextOwnerMask = value;
            }
        }

        public UUID OwnerID {
            get {
                return _ownerID;
            }
            set {
                _ownerID = value;
            }
        }

        /// <summary>
        /// Added to support IInventoryItem
        /// </summary>
        public UUID Owner
        {
            get { return OwnerID; }
        }

        public uint CurrentPermissions {
            get {
                return _ownerMask;
            }
            set {
                _ownerMask = value;
            }
        }

        public UUID ParentID {
            get {
                return _parentID;
            }
            set {
                _parentID = value;
            }
        }

        /// <summary>
        /// Added to support IInventoryItem
        /// </summary>
        public UUID Folder
        {
            get { return ParentID; }
        }

        public UUID ParentPartID {
            get {
                return _parentPartID;
            }
            set {
                _parentPartID = value;
            }
        }

        public UUID PermsGranter {
            get {
                return _permsGranter;
            }
            set {
                _permsGranter = value;
            }
        }

        public int PermsMask {
            get {
                return _permsMask;
            }
            set {
                _permsMask = value;
            }
        }

        /// <summary>
        /// Takes <paramref name="bits"/> out of the runtime permissions the script holds from <paramref name="granter"/>, the one place a single permission is let go of by someone other than the script: the
        /// avatar's own viewer revoking it (the viewer's "revoke permissions" message names the object and the bits), as <c>HAL_PERMISSION_FORCE_SIT</c> (0x20000) of <c>llSitOnLink</c> may be. Only the avatar that
        /// holds the grant may take it away: a call for another avatar changes nothing. The granter goes with the last bit. The caller marks the object's inventory for saving. Returns whether anything was taken.
        /// </summary>
        public bool RevokePermissions(UUID granter, int bits)
        {
            if (_permsGranter != granter || (_permsMask & bits) == 0)
                return false;

            _permsMask &= ~bits;
            if (_permsMask == 0)
                _permsGranter = UUID.Zero;
            return true;
        }

        /// <summary>
        /// The permissions an avatar's seat or worn object grants a script without a dialog, which end when the avatar stands up or the worn object is dropped (the owner's decision of 2026-12-08, ADR scripting/0009):
        /// <c>PERMISSION_TAKE_CONTROLS</c> (0x4), <c>PERMISSION_TRACK_CAMERA</c> (0x400), <c>PERMISSION_CONTROL_CAMERA</c> (0x800) and <c>PERMISSION_GAME_CONTROL</c> (0x100000). <c>PERMISSION_TRIGGER_ANIMATION</c> is not
        /// one of them: the usual unsit handlers stop an animation after the avatar is gone and still need it.
        /// </summary>
        public const int AutomaticPermissionsEndedByLeaving = 0x4 | 0x400 | 0x800 | 0x100000;

        /// <summary>
        /// The bits of the grant that the avatar gave in the viewer's dialog, which standing up does not take back. Set when a dialog's answer is taken and cleared when a seat or an attachment grants without one. Not
        /// stored: an item that was loaded or crossed with its object has none, and what it holds from an avatar leaving its seat counts as the seat's.
        /// </summary>
        public int DialogGrantedMask { get; set; }

        /// <summary>
        /// Takes from the grant <paramref name="granter"/> gave the bits that the seat or the worn object granted automatically (<see cref="AutomaticPermissionsEndedByLeaving"/>, less what the dialog granted).
        /// Returns the bits taken, 0 when the item holds nothing of the kind from that avatar. The caller marks the object's inventory for saving.
        /// </summary>
        public int RevokeAutomaticPermissions(UUID granter)
        {
            int bits = _permsMask & AutomaticPermissionsEndedByLeaving & ~DialogGrantedMask;
            return bits != 0 && RevokePermissions(granter, bits) ? bits : 0;
        }

        public int Type
        {
            get {
                return _type;
            }
            set {
                _type = value;
            }
        }

        public bool HasScriptedControls
        {
            get {
                return _hasControls;
            }
            set {
                _hasControls = value;
            }
        }

        // See ICloneable

        #region ICloneable Members

        public Object Clone()
        {
            return MemberwiseClone();
        }

        #endregion

        /// <summary>
        /// Reset the UUIDs for this item.
        /// </summary>
        /// <param name="partID">The new part ID to which this item belongs</param>
        public void ResetIDs(UUID partID)
        {
            _oldID  = _itemID;
            _itemID = UUID.Random();
            _parentPartID = partID;
            _parentID = partID;
        }

        public TaskInventoryItem()
        {
            _creationDate = (uint)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
        }
    }
}
