// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Data;
using Halcyon.Framework;
using LibreMetaverse;
using NSubstitute;

namespace Halcyon.Region.Tests
{
    /// <summary>What a substitute inventory store needs to answer for the region's writes.</summary>
    public static class InventoryStorageSubstitutes
    {
        /// <summary>
        /// Makes <paramref name="storage"/> run <see cref="IInventoryStorage.ModifyItem"/> for <paramref name="item"/> as the MySQL store does: the
        /// change is given a copy of the stored item, and what it changed is kept (on <paramref name="item"/>, the stored row here) only when it
        /// returns true. Every field the region sets is copied back.
        /// </summary>
        public static void RunsModifyItemOn(this IInventoryStorage storage, InventoryItemBase item)
        {
            storage.ModifyItem(item.ID, Arg.Any<Func<InventoryItemBase, bool>>()).Returns(call =>
            {
                InventoryItemBase copy = (InventoryItemBase)item.Clone();
                if (!call.Arg<Func<InventoryItemBase, bool>>()(copy))
                    return null;
                item.AssetID = copy.AssetID;
                item.AssetType = copy.AssetType;
                item.InvType = copy.InvType;
                item.Name = copy.Name;
                item.Description = copy.Description;
                item.Flags = copy.Flags;
                item.Folder = copy.Folder;
                return new Dictionary<UUID, int> { [item.Folder] = 2 };
            });
        }
    }
}
