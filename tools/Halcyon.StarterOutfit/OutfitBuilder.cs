using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using SkiaSharp;

namespace Halcyon.StarterOutfit
{
    /// <summary>A file the generator writes: its path below <c>bin/</c> (with <c>/</c> separators) and its bytes.</summary>
    public sealed class OutfitFile
    {
        public string Path;
        public byte[] Bytes;
    }

    /// <summary>Makes every file of the outfit from the parameter file, with no input but the parameters and no output but the list: the writing and the comparing are the caller's.</summary>
    public static class OutfitBuilder
    {
        public const string AssetSetFolder = "assets/StarterOutfitAssetSet";
        public const string AssetSetFile = AssetSetFolder + "/StarterOutfitAssetSet.xml";
        public const string LibraryItemsFile = "inventory/InitialOutfitsLibrary/InitialOutfitsLibraryItems.xml";

        /// <summary>One wearable of the outfit: its slot name in the parameter file, the wearable type, the asset type (13 body part, 5 clothing) and the file in the asset set.</summary>
        internal sealed class WearableSlot
        {
            public string Slot;
            public int Type;
            public int AssetType;
            public string File;
        }

        internal static readonly WearableSlot[] Slots =
        {
            new WearableSlot { Slot = "shape", Type = 0, AssetType = 13, File = "starter_shape.dat" },
            new WearableSlot { Slot = "skin", Type = 1, AssetType = 13, File = "starter_skin.dat" },
            new WearableSlot { Slot = "hair", Type = 2, AssetType = 13, File = "starter_hair.dat" },
            new WearableSlot { Slot = "eyes", Type = 3, AssetType = 13, File = "starter_eyes.dat" },
            new WearableSlot { Slot = "shirt", Type = 4, AssetType = 5, File = "starter_shirt.dat" },
            new WearableSlot { Slot = "pants", Type = 5, AssetType = 5, File = "starter_pants.dat" },
        };

        internal const string ShirtTextureSlot = "shirt_texture";
        internal const string PantsTextureSlot = "pants_texture";

        /// <summary>The textures of each wearable by texture index (the viewer's: 0 head body paint, 1 shirt, 2 trousers, 3 iris, 4 hair, 5 upper body paint, 6 lower body paint).</summary>
        private static IReadOnlyDictionary<int, string> TexturesOf(string slot, OutfitSettings settings)
        {
            switch (slot)
            {
                case "skin":
                    return new Dictionary<int, string> { [0] = WearableWriter.InvisibleTexture, [5] = WearableWriter.InvisibleTexture, [6] = WearableWriter.InvisibleTexture };
                case "hair":
                    return new Dictionary<int, string> { [4] = WearableWriter.DefaultHair };
                case "eyes":
                    return new Dictionary<int, string> { [3] = WearableWriter.DefaultIris };
                case "shirt":
                    return new Dictionary<int, string> { [1] = StarterIds.Asset(settings.Revision, ShirtTextureSlot) };
                case "pants":
                    return new Dictionary<int, string> { [2] = StarterIds.Asset(settings.Revision, PantsTextureSlot) };
                default:
                    return new Dictionary<int, string>();
            }
        }

        /// <summary>The six wearable assets (<c>starter_shape.dat</c> and so on).</summary>
        public static IReadOnlyList<OutfitFile> Wearables(OutfitSettings settings)
        {
            return Slots.Select(s => new OutfitFile
            {
                Path = AssetSetFolder + "/" + s.File,
                Bytes = WearableWriter.Write(settings.Names[s.Slot], s.Type, settings.Parameters[s.Slot], TexturesOf(s.Slot, settings)),
            }).ToList();
        }

        /// <summary>The two clothing textures (<c>starter_shirt.jp2</c>, <c>starter_pants.jp2</c>).</summary>
        public static IReadOnlyList<OutfitFile> Textures(OutfitSettings settings)
        {
            using (SKBitmap shirt = ClothingTextures.Shirt(settings.ShirtTexture, settings.Parameters["shirt"]))
            using (SKBitmap pants = ClothingTextures.Pants(settings.PantsTexture, settings.Parameters["pants"]))
            {
                return new[]
                {
                    new OutfitFile { Path = AssetSetFolder + "/starter_shirt.jp2", Bytes = J2K.Encode(shirt, false) },
                    new OutfitFile { Path = AssetSetFolder + "/starter_pants.jp2", Bytes = J2K.Encode(pants, false) },
                };
            }
        }

        /// <summary>The asset set listing: every wearable and texture with its id, name, type and file.</summary>
        public static OutfitFile AssetSet(OutfitSettings settings)
        {
            throw new NotImplementedException();
        }

        /// <summary>The library items of the default outfit folder: one per wearable, with the wearable type in its flags.</summary>
        public static OutfitFile LibraryItems(OutfitSettings settings)
        {
            throw new NotImplementedException();
        }

        /// <summary>Everything, in a fixed order.</summary>
        public static IReadOnlyList<OutfitFile> Build(OutfitSettings settings)
        {
            return Wearables(settings).Concat(Textures(settings)).Concat(new[] { AssetSet(settings), LibraryItems(settings) }).ToList();
        }
    }
}
