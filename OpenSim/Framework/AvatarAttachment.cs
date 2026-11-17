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
 *     * Neither the name of the OpenSimulator Project nor the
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
using LibreMetaverse.StructuredData;

namespace Halcyon.Framework
{
    public class AvatarAttachment
    {
        public int AttachPoint;
        public UUID ItemID;

        /// <summary>
        /// No longer used. Asset ID is always looked up from the user inventory item
        /// </summary>
        [Obsolete]
        public UUID AssetID;

        /// <summary>The object is an item of the owner's inventory (a saved avatar's attachments are all of this kind).</summary>
        public const int SourceOwnerInventory = 0;

        /// <summary>
        /// The object is rezzed from <see cref="AssetID"/>, which is the asset of an item in a prim's inventory
        /// (botOutfitAdd): such an item has no row in the owner's inventory, so there is no item to look up. For this
        /// kind AssetID is the object's asset and is not "no longer used".
        /// </summary>
        public const int SourcePrimAsset = 1;

        /// <summary>Where the object comes from: <see cref="SourceOwnerInventory"/> or <see cref="SourcePrimAsset"/>. Saved in bot outfits only.</summary>
        public int Source;

        /// <summary>The item's name, which botOutfitRemove matches. Empty for an attachment saved without one. Saved in bot outfits only.</summary>
        public string Name = String.Empty;

        public AvatarAttachment(AvatarAttachment attach)
        {
            AttachPoint = attach.AttachPoint;
            ItemID = attach.ItemID;
            AssetID = attach.AssetID;
            Source = attach.Source;
            Name = attach.Name;
        }

        public AvatarAttachment(int point, UUID item, UUID asset)
        {
            AttachPoint = point;
            ItemID = item;
            AssetID = asset;
        }

        public AvatarAttachment(OSDMap args)
        {
            Unpack(args);
        }

        public OSDMap Pack()
        {
            OSDMap attachdata = new OSDMap();
            attachdata["point"] = OSD.FromInteger(AttachPoint);
            attachdata["item"] = OSD.FromUUID(ItemID);
            attachdata["asset"] = OSD.FromUUID(AssetID);

            // Only when they say something, so an attachment of an ordinary avatar packs exactly as it always did.
            if (Source != SourceOwnerInventory)
                attachdata["source"] = OSD.FromInteger(Source);
            if (!String.IsNullOrEmpty(Name))
                attachdata["name"] = OSD.FromString(Name);

            return attachdata;
        }

        public void Unpack(OSDMap args)
        {
            if (args["point"] != null)
                AttachPoint = args["point"].AsInteger();

            ItemID = args.ContainsKey("item") ? args["item"].AsUUID() : UUID.Zero;
            AssetID = args.ContainsKey("asset") ? args["asset"].AsUUID() : UUID.Zero;
            Source = args.ContainsKey("source") ? args["source"].AsInteger() : SourceOwnerInventory;
            Name = args.ContainsKey("name") ? args["name"].AsString() : String.Empty;
        }
    }
}
