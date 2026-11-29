using System;
using System.Collections.Generic;
using System.Globalization;
using CoreJ2K.Skia;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using SkiaSharp;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// Region 03, "Map Lab Mat&#233;riaux" (brief 107): what a face can look like, on a row of panels on the flat land: opacity, alpha and masks, full bright and glow, repeats, offsets and rotations, eight faces on one prim, textures of
    /// three sizes and of different kinds (alpha, grey, the layout a viewer reads and the wrapped file it does not), faces that name a texture that is not in the store, an asset that is not a texture and a texture cut short,
    /// a PBR material and a legacy material with a normal map and a specular map. Every texture is generated here (first-party content): a viewer-layout file by <see cref="J2K.Encode(SKBitmap, bool)"/>, the wrapped one by the
    /// library's own default.
    /// </summary>
    public static class LabMaterials
    {
        public const string Panel = "materials/panel", Faces8 = "materials/eight-faces", Texture = "materials/texture", Broken = "materials/broken-asset", Pbr = "materials/pbr", Legacy = "materials/legacy";

        private static (float X, float Y) Slot(int row, int column) { return (14f + 6f * column, 14f + 8f * row); }

        private static void Faces(SceneObjectPart part, Action<Primitive.TextureEntry> edit)
        {
            Primitive.TextureEntry textures = part.Shape.Textures;
            edit(textures);
            part.Shape.Textures = textures;
        }

        public static void Build(LabBuilder lab)
        {
            int row = 0, column = 0;
            void Next() { if (++column >= 10) { column = 0; row++; } }

            SceneObjectGroup Add(string feature, string name, PrimitiveBaseShape shape, Vector3 size, params (string, object)[] facts)
            {
                (float x, float y) = Slot(row, column);
                Next();
                return lab.Put(feature, name, shape, size, new Vector3(x, y, (float)lab.Ground(x, y) + size.Z / 2f), false, facts);
            }

            SceneObjectGroup Panelled(string feature, string name, UUID texture, Action<Primitive.TextureEntryFace> face, params (string, object)[] facts)
            {
                SceneObjectGroup panel = Add(feature, name, RegionBuilder.Box(), new Vector3(3f, 0.3f, 3f), facts);
                RegionBuilder.Texture(panel.RootPart, texture, face);
                return panel;
            }

            // ---- opacity, tint, full bright, glow --------------------------------------------------------
            Panelled(Panel, "Opaque", DefaultTextures.Plywood, null, ("alpha", 1.0));
            Panelled(Panel, "Alpha 50 percent", DefaultTextures.Plywood, f => f.RGBA = new Color4(1f, 1f, 1f, 0.5f), ("alpha", 0.5));
            Panelled(Panel, "Colour tint with alpha 0", DefaultTextures.Plywood, f => f.RGBA = new Color4(1f, 0.3f, 0.3f, 0f), ("alpha", 0.0));
            Panelled(Panel, "Standard invisible texture", DefaultTextures.Transparent, null, ("texture", "Default Transparent Texture"));
            Panelled(Panel, "Full bright", DefaultTextures.Mosaic, f => f.Fullbright = true, ("fullbright", true));
            foreach (float glow in new[] { 0.1f, 0.5f, 1.0f })
                Panelled(Panel, "Glow " + glow.ToString("0.0", CultureInfo.InvariantCulture), DefaultTextures.GraniteBlock, f => f.Glow = glow, ("glow", (double)glow));

            // ---- repeats, offsets, rotations ---------------------------------------------------------------
            Panelled(Panel, "Repeats 8 by 8", DefaultTextures.Bricks, f => { f.RepeatU = 8f; f.RepeatV = 8f; }, ("repeatU", 8.0), ("repeatV", 8.0));
            Panelled(Panel, "Offset 0.5, -0.5", DefaultTextures.Cobbles, f => { f.OffsetU = 0.5f; f.OffsetV = -0.5f; }, ("offsetU", 0.5), ("offsetV", -0.5));
            Panelled(Panel, "Rotated 90 degrees", DefaultTextures.Cedar, f => f.Rotation = (float)(Math.PI / 2.0), ("rotation", 90.0));
            Panelled(Panel, "Repeats 0.25, offset and rotation together", DefaultTextures.Grass, f => { f.RepeatU = 0.25f; f.RepeatV = 0.25f; f.OffsetU = 0.1f; f.Rotation = (float)(Math.PI / 6.0); }, ("repeatU", 0.25));

            // ---- eight faces on one prim ---------------------------------------------------------------------
            {
                PrimitiveBaseShape hollow = Shapes.Hollow(Shapes.Box(), 0.5f);
                SceneObjectGroup eight = Add(Faces8, "Eight faces", hollow, new Vector3(3f, 3f, 3f), ("facesSet", 8));
                UUID[] textures = { DefaultTextures.Plywood, DefaultTextures.Bricks, DefaultTextures.Cobbles, DefaultTextures.Cedar, DefaultTextures.Mahogany, DefaultTextures.GraniteBlock, DefaultTextures.Mosaic, DefaultTextures.Steel };
                Faces(eight.RootPart, t =>
                {
                    for (int face = 0; face < 8; face++)
                    {
                        Primitive.TextureEntryFace f = t.CreateFace((uint)face);
                        f.TextureID = textures[face];
                        f.RGBA = new Color4(1f - 0.1f * face, 0.6f + 0.05f * face, 0.4f + 0.07f * face, face == 5 ? 0.5f : 1f);
                        f.RepeatU = 1f + face;
                        f.Glow = face == 6 ? 0.5f : 0f;
                        f.Fullbright = face == 7;
                    }
                });
            }

            // ---- generated textures -------------------------------------------------------------------------------
            UUID Asset(string name, SKBitmap bitmap, string kind, bool jp2File = false, double cut = 0)
            {
                using (bitmap)
                {
                    byte[] data = jp2File ? bitmap.EncodeToJ2K(new CoreJ2K.Configuration.J2KEncoderConfiguration().WithFileFormat(true)) : (bitmap.Width >= 512 ? J2K.EncodeLossy(bitmap, 1.0) : J2K.Encode(bitmap, true));
                    if (cut > 0)
                        Array.Resize(ref data, (int)(data.Length * cut));
                    UUID id = SeedIds.ForContent("texture/" + name, data);
                    lab.Builder.AddAsset(new SeedAsset(id, AssetType.Texture, data));
                    lab.NoteAsset(name, id, kind, bitmap.Width, bitmap.Height, data.Length);
                    return id;
                }
            }

            UUID tiny = Asset("1 by 1", Image(1, 1, (x, y) => new SKColor(220, 90, 40, 255), true), "size");
            UUID small = Asset("4 by 4", Image(4, 4, (x, y) => (x + y) % 2 == 0 ? new SKColor(30, 120, 220, 255) : new SKColor(240, 240, 240, 255), true), "size");
            UUID large = Asset("1024 by 1024", Image(1024, 1024, (x, y) => new SKColor((byte)(x / 4), (byte)(y / 4), (byte)((x + y) / 8), 255), true), "size");
            UUID alpha = Asset("alpha channel", Image(64, 64, (x, y) => new SKColor(255, 200, 60, (byte)(x * 4)), false), "alpha");
            UUID grey = Asset("greyscale", Image(64, 64, (x, y) => new SKColor((byte)(x * 4), (byte)(x * 4), (byte)(x * 4), 255), true), "greyscale");
            UUID friendly = Asset("viewer layout", Image(64, 64, (x, y) => new SKColor(80, (byte)(x * 4), (byte)(y * 4), 255), true), "viewer layout");
            UUID wrapped = Asset("wrapped file", Image(64, 64, (x, y) => new SKColor((byte)(y * 4), 80, (byte)(x * 4), 255), true), "wrapped (JP2) file, not the viewer layout", jp2File: true);
            UUID transparent = Asset("fully transparent", Image(64, 64, (x, y) => new SKColor(255, 255, 255, 0), false), "alpha");
            UUID truncated = Asset("cut short", Image(64, 64, (x, y) => new SKColor((byte)(x * 4), (byte)(y * 4), 200, 255), true), "texture cut to 40% of its bytes", cut: 0.4);
            UUID normalMap = Asset("normal map", Image(64, 64, (x, y) => new SKColor((byte)(128 + 100 * Math.Sin(x / 4.0)), (byte)(128 + 100 * Math.Sin(y / 4.0)), 220, 255), true), "normal map");
            UUID specularMap = Asset("specular map", Image(64, 64, (x, y) => new SKColor(200, 200, 200, (byte)(128 + 100 * Math.Sin(x / 6.0))), false), "specular map");

            // Sizes and kinds.
            foreach ((string name, UUID id) in new[] { ("1 by 1", tiny), ("4 by 4", small), ("1024 by 1024", large), ("alpha channel", alpha), ("greyscale", grey), ("viewer layout", friendly), ("wrapped file", wrapped), ("fully transparent", transparent) })
                Panelled(Texture, "Texture " + name, id, null, ("texture", id.ToString()));

            // Alpha masks: the texture with an alpha channel under a legacy material in masking mode, at three cut-offs.
            foreach (byte cutoff in new byte[] { 64, 128, 192 })
            {
                SceneObjectGroup mask = Panelled(Legacy, "Alpha mask " + cutoff, alpha, null, ("diffuseAlphaMode", "mask"), ("cutoff", (int)cutoff));
                UUID material = mask.RootPart.Shape.RenderMaterials.AddMaterial(new RenderMaterial(UUID.Zero, UUID.Zero, diffuseAlphaMode: RenderMaterial.eDiffuseAlphaMode.DIFFUSE_ALPHA_MODE_MASK, alphaMaskCutoff: cutoff));
                Faces(mask.RootPart, t => t.DefaultTexture.MaterialID = material);
            }

            // ---- assets that are not what they should be --------------------------------------------------------------
            UUID missing = SeedIds.Named("lab/texture/not-in-the-store");
            Panelled(Broken, "Texture not in the asset store", missing, null, ("kind", "missing"), ("texture", missing.ToString()));
            byte[] card = RegionBuilder.Notecard("A notecard named as a texture.");
            UUID notTexture = SeedIds.ForContent("lab/notecard-as-texture", card);
            lab.Builder.AddAsset(new SeedAsset(notTexture, AssetType.Notecard, card));
            Panelled(Broken, "Asset that is not a texture", notTexture, null, ("kind", "notecard named as a texture"), ("texture", notTexture.ToString()));
            Panelled(Broken, "Texture cut short", truncated, null, ("kind", "truncated"), ("texture", truncated.ToString()));

            // ---- a render material and a legacy material -----------------------------------------------------------------
            GltfMaterialValues values = GltfMaterialValues.Default();
            values.BaseColor[0] = 0.2f; values.BaseColor[1] = 0.6f; values.BaseColor[2] = 0.9f;
            values.Metallic = 0.8f; values.Roughness = 0.3f;
            byte[] materialBytes = GltfMaterialDocument.ToAssetBytes(values);
            UUID materialId = SeedIds.ForContent("material/blue-metal", materialBytes);
            lab.Builder.AddAsset(new SeedAsset(materialId, AssetType.Material, materialBytes));
            SceneObjectGroup pbr = Add(Pbr, "Render material (blue metal)", RegionBuilder.Box(), new Vector3(3f, 0.3f, 3f), ("material", materialId.ToString()), ("baseColor", "0.2, 0.6, 0.9"), ("metallic", 0.8), ("roughness", 0.3));
            pbr.RootPart.Shape.SetGltfMaterial(4, materialId);

            SceneObjectGroup legacy = Panelled(Legacy, "Legacy material with normal and specular maps", DefaultTextures.Bricks, null, ("normalMap", normalMap.ToString()), ("specularMap", specularMap.ToString()));
            UUID legacyId = legacy.RootPart.Shape.RenderMaterials.AddMaterial(new RenderMaterial(normalMap, specularMap, specularLightExponent: 90, environmentIntensity: 40));
            Faces(legacy.RootPart, t => t.DefaultTexture.MaterialID = legacyId);
        }

        private static SKBitmap Image(int width, int height, Func<int, int, SKColor> pixel, bool opaque)
        {
            SKBitmap bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    bitmap.SetPixel(x, y, pixel(x, y));
            return bitmap;
        }
    }
}
