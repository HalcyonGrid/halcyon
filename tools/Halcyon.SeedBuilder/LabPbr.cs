using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using SkiaSharp;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The PBR (glTF) content of the map lab: the row of PBR panels in region 03 (F1 to F11), their night copies in region 04, and the textured terrain material set of region 0d. Every texture is
    /// generated here from a pixel function (first-party content, the same bytes on every build), 256 px on a side, stored as a texture asset the way the lab's other generated textures are; every
    /// material is Halcyon's canonical material asset (type 57) of <see cref="GltfMaterialDocument.ToAssetBytes"/>, its identifier made from its bytes.
    /// </summary>
    public static class LabPbr
    {
        /// <summary>The manifest features: the panels of region 03, the night copies of region 04.</summary>
        public const string Panels = "materials/pbr-panels", Night = "materials/pbr-night";

        /// <summary>The size of every generated PBR texture, in pixels on a side.</summary>
        public const int TextureSize = 256;

        /// <summary>
        /// The row of panels in region 03: its y, the x of its first object, the step between objects. North of the existing panels (rows at y 14, 22 and 30, x 14 to 68) and east of the grove's line of
        /// trees at x 28: x 38 to 122, at least 1 m clear of every other object (4 m of room on either end).
        /// </summary>
        public const float RowY = 46f, FirstX = 38f, Step = 6f;

        /// <summary>A panel: 3 by 3 m, 0.3 m thick, lying flat with face 0 (its top) up.</summary>
        public static readonly Vector3 PanelSize = new Vector3(3f, 3f, 0.3f);

        /// <summary>The diameter of the curved samples (F11) and of the night spheres.</summary>
        public const float SphereSize = 2f;

        private const float Degrees = (float)(Math.PI / 180.0);

        // ---- textures ---------------------------------------------------------------------------------------------------

        /// <summary>A generated texture: its name, what it shows, whether it has an alpha channel, and its pixels.</summary>
        private sealed record TextureSpec(string Name, string Kind, bool Alpha, Func<int, int, SKColor> Pixel);

        private static readonly Dictionary<string, byte[]> s_encoded = new Dictionary<string, byte[]>();

        private static byte[] Encode(TextureSpec spec)
        {
            lock (s_encoded)
            {
                if (s_encoded.TryGetValue(spec.Name, out byte[] data))
                    return data;
                using (SKBitmap bitmap = new SKBitmap(TextureSize, TextureSize, SKColorType.Rgba8888, spec.Alpha ? SKAlphaType.Unpremul : SKAlphaType.Opaque))
                {
                    for (int y = 0; y < TextureSize; y++)
                        for (int x = 0; x < TextureSize; x++)
                            bitmap.SetPixel(x, y, spec.Pixel(x, y));
                    data = J2K.Encode(bitmap, true);
                }
                s_encoded[spec.Name] = data;
                return data;
            }
        }

        /// <summary>Carries a generated texture in the lab region's archive and names it in the manifest; its identifier.</summary>
        private static UUID Texture(LabBuilder lab, TextureSpec spec)
        {
            byte[] data = Encode(spec);
            UUID id = SeedIds.ForContent("texture/" + spec.Name, data);
            if (!lab.NotedAssets.Any(a => a.Id == id))
            {
                lab.Builder.AddAsset(new SeedAsset(id, AssetType.Texture, data));
                lab.NoteAsset(spec.Name, id, spec.Kind, TextureSize, TextureSize, data.Length);
            }
            return id;
        }

        /// <summary>A material asset in the lab region's archive, named in the manifest; its identifier.</summary>
        private static UUID Material(LabBuilder lab, string name, string kind, GltfMaterialValues values)
        {
            byte[] data = GltfMaterialDocument.ToAssetBytes(values);
            UUID id = SeedIds.ForContent("material/" + name, data);
            if (!lab.NotedAssets.Any(a => a.Id == id))
            {
                lab.Builder.AddAsset(new SeedAsset(id, AssetType.Material, data));
                lab.NoteAsset("material " + name, id, kind, 0, 0, data.Length);
            }
            return id;
        }

        private static byte B(double v) { return (byte)Math.Max(0, Math.Min(255, Math.Round(v * 255.0))); }

        private static SKColor Rgb(double r, double g, double b, double a = 1.0) { return new SKColor(B(r), B(g), B(b), B(a)); }

        // A value noise from integer hashing: the same numbers on every machine.
        private static double Hash(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 2147483647);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (double)0xFFFFFF;
            }
        }

        /// <summary>Smooth value noise in 0 to 1, tiling every <see cref="TextureSize"/> pixels, at a cell of <paramref name="cell"/> pixels.</summary>
        private static double Noise(int x, int y, int cell, int seed)
        {
            int cells = TextureSize / cell;
            int cx = x / cell, cy = y / cell;
            double fx = (x % cell) / (double)cell, fy = (y % cell) / (double)cell;
            double sx = fx * fx * (3 - 2 * fx), sy = fy * fy * (3 - 2 * fy);
            double a = Hash(cx % cells, cy % cells, seed), b = Hash((cx + 1) % cells, cy % cells, seed);
            double c = Hash(cx % cells, (cy + 1) % cells, seed), d = Hash((cx + 1) % cells, (cy + 1) % cells, seed);
            return (a * (1 - sx) + b * sx) * (1 - sy) + (c * (1 - sx) + d * sx) * sy;
        }

        private static double Fractal(int x, int y, int seed)
        {
            return (Noise(x, y, 64, seed) * 0.5 + Noise(x, y, 32, seed + 1) * 0.3 + Noise(x, y, 8, seed + 2) * 0.2);
        }

        // Bricks: 64 by 32 px, mortar 4 px, every other row offset by half a brick. The height is 1 on a brick (bevelled over 3 px) and 0 in the mortar.
        private static double BrickHeight(int x, int y)
        {
            int row = y / 32;
            int bx = (x + (row % 2 == 1 ? 32 : 0)) % 64, by = y % 32;
            double edge = Math.Min(Math.Min(bx, 64 - bx - 4), Math.Min(by, 32 - by - 4));
            if (bx >= 60 || by >= 28)
                return 0.0;
            return Math.Min(1.0, (edge + 1) / 3.0);
        }

        private static bool Mortar(int x, int y) { return BrickHeight(x, y) <= 0.0; }

        private static TextureSpec BricksBase = new TextureSpec("pbr bricks base colour", "PBR base colour: bricks 64 x 32 px with 4 px mortar", false, (x, y) =>
        {
            if (Mortar(x, y))
                return Rgb(0.78, 0.76, 0.7);
            int row = y / 32, column = (x + (row % 2 == 1 ? 32 : 0)) / 64;
            double v = 0.85 + 0.15 * Hash(column, row, 11) - 0.1 * Noise(x, y, 8, 12);
            return Rgb(0.62 * v, 0.27 * v, 0.2 * v);
        });

        private static TextureSpec BricksNormal = new TextureSpec("pbr bricks normal", "PBR normal map (tangent space, +Y up, OpenGL), from the bricks' height: bevelled edges, flat mortar", false, (x, y) =>
        {
            const double strength = 2.0;
            double dx = BrickHeight((x + 1) % TextureSize, y) - BrickHeight((x + TextureSize - 1) % TextureSize, y);
            double dy = BrickHeight(x, (y + TextureSize - 1) % TextureSize) - BrickHeight(x, (y + 1) % TextureSize);
            double nx = -dx * strength, ny = -dy * strength, nz = 1.0;
            double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            return Rgb(0.5 + 0.5 * nx / length, 0.5 + 0.5 * ny / length, 0.5 + 0.5 * nz / length);
        });

        private static TextureSpec BricksOrm = new TextureSpec("pbr bricks occlusion-roughness-metallic", "PBR metallic-roughness texture in glTF ORM packing: R occlusion (0.45 in the mortar, 1 on a brick), G roughness (1 in the mortar, 0.7 on a brick), B metallic 0", false,
            (x, y) => Mortar(x, y) ? Rgb(0.45, 1.0, 0.0) : Rgb(1.0, 0.7 - 0.1 * Noise(x, y, 8, 13), 0.0));

        private static TextureSpec AlphaHoles = new TextureSpec("pbr alpha gradient with holes", "PBR base colour with alpha: orange to blue, alpha 1 at the left falling to 0.1 at the right, and a 4 x 4 grid of fully clear round holes (alpha 0, radius 18 px)", true, (x, y) =>
        {
            double cx = (x % 64) - 31.5, cy = (y % 64) - 31.5;
            if (cx * cx + cy * cy < 18 * 18)
                return new SKColor(255, 255, 255, 0);
            double t = x / (double)(TextureSize - 1);
            return Rgb(1.0 - 0.8 * t, 0.55, 0.15 + 0.8 * t, 1.0 - 0.9 * t);
        });

        // An arrow pointing up the texture (towards row 0) with a bar on its left side only, and a red square in the top-left corner: no rotation or mirror leaves it the same.
        private static TextureSpec Arrow = new TextureSpec("pbr asymmetric arrow", "PBR base colour: a black arrow pointing to row 0 (up), a bar on its left only, a red square at the top left, on white", false, (x, y) =>
        {
            if (x < 40 && y < 40)
                return Rgb(0.85, 0.1, 0.1);
            bool shaft = x >= 112 && x < 144 && y >= 110 && y < 230;
            bool head = y >= 30 && y < 110 && Math.Abs(x - 127.5) <= (y - 30) * 0.9;
            bool bar = x >= 64 && x < 112 && y >= 150 && y < 172;
            return shaft || head || bar ? Rgb(0.05, 0.05, 0.05) : Rgb(0.97, 0.97, 0.95);
        });

        private static TextureSpec EmissivePattern = new TextureSpec("pbr emissive rings", "PBR emissive texture: white rings 8 px wide every 32 px from the centre on black, and a white cross", false, (x, y) =>
        {
            double r = Math.Sqrt((x - 127.5) * (x - 127.5) + (y - 127.5) * (y - 127.5));
            bool ring = (int)r % 32 < 8;
            bool cross = Math.Abs(x - 127.5) < 4 || Math.Abs(y - 127.5) < 4;
            return ring || cross ? Rgb(1, 1, 1) : Rgb(0, 0, 0);
        });

        // The terrain set (region 0d).
        private static TextureSpec RockBase = new TextureSpec("terrain rock base colour", "terrain base colour: grey rock with darker cracks", false, (x, y) =>
        {
            double n = Fractal(x, y, 21);
            double crack = Math.Abs(Noise(x, y, 32, 24) - 0.5) < 0.03 ? 0.6 : 1.0;
            double v = (0.42 + 0.25 * n) * crack;
            return Rgb(v, v * 0.98, v * 0.95);
        });

        private static double RockHeight(int x, int y) { return Fractal(x, y, 21) - (Math.Abs(Noise(x, y, 32, 24) - 0.5) < 0.03 ? 0.3 : 0.0); }

        private static TextureSpec RockNormal = new TextureSpec("terrain rock normal", "terrain normal map (tangent space, +Y up, OpenGL), from the rock's height", false, (x, y) =>
        {
            const double strength = 6.0;
            double dx = RockHeight((x + 1) % TextureSize, y) - RockHeight((x + TextureSize - 1) % TextureSize, y);
            double dy = RockHeight(x, (y + TextureSize - 1) % TextureSize) - RockHeight(x, (y + 1) % TextureSize);
            double nx = -dx * strength, ny = -dy * strength, nz = 1.0;
            double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            return Rgb(0.5 + 0.5 * nx / length, 0.5 + 0.5 * ny / length, 0.5 + 0.5 * nz / length);
        });

        private static TextureSpec RockOrm = new TextureSpec("terrain rock occlusion-roughness-metallic", "terrain metallic-roughness texture in glTF ORM packing: R occlusion (darker in the cracks), G roughness 0.6 to 0.9, B metallic 0.1", false,
            (x, y) => Rgb(Math.Abs(Noise(x, y, 32, 24) - 0.5) < 0.03 ? 0.5 : 1.0, 0.6 + 0.3 * Noise(x, y, 16, 25), 0.1));

        private static TextureSpec GrassBase = new TextureSpec("terrain grass base colour", "terrain base colour: green grass with blade-sized speckle", false, (x, y) =>
        {
            double n = Fractal(x, y, 31), s = Hash(x, y, 32);
            return Rgb(0.18 + 0.12 * n, 0.42 + 0.2 * n + 0.1 * s, 0.12 + 0.06 * n);
        });

        private static TextureSpec SandBase = new TextureSpec("terrain sand base colour", "terrain base colour: pale sand with ripples", false, (x, y) =>
        {
            double ripple = 0.5 + 0.5 * Math.Sin((y + 6 * Noise(x, y, 32, 41)) * Math.PI / 8.0);
            double v = 0.88 - 0.08 * ripple - 0.05 * Hash(x, y, 42);
            return Rgb(v, v * 0.88, v * 0.62);
        });

        private static TextureSpec SoilBase = new TextureSpec("terrain soil base colour", "terrain base colour: dark brown soil with pebbles", false, (x, y) =>
        {
            double n = Fractal(x, y, 51);
            bool pebble = Noise(x, y, 8, 52) > 0.82;
            return pebble ? Rgb(0.55, 0.5, 0.45) : Rgb(0.3 + 0.12 * n, 0.2 + 0.08 * n, 0.12 + 0.05 * n);
        });

        // ---- materials ------------------------------------------------------------------------------------------------------

        private static GltfMaterialValues Values(float r, float g, float b, float metallic, float roughness, float a = 1f)
        {
            GltfMaterialValues v = GltfMaterialValues.Default();
            v.BaseColor[0] = r; v.BaseColor[1] = g; v.BaseColor[2] = b; v.BaseColor[3] = a;
            v.Metallic = metallic; v.Roughness = roughness;
            return v;
        }

        /// <summary>The blue metal of the first PBR face of region 03 (the "Render material (blue metal)" box): base (0.2, 0.6, 0.9), metallic 0.8, roughness 0.3. The same bytes, so the same id.</summary>
        public static UUID BlueMetal(LabBuilder lab, out byte[] bytes)
        {
            GltfMaterialValues values = GltfMaterialValues.Default();
            values.BaseColor[0] = 0.2f; values.BaseColor[1] = 0.6f; values.BaseColor[2] = 0.9f;
            values.Metallic = 0.8f; values.Roughness = 0.3f;
            bytes = GltfMaterialDocument.ToAssetBytes(values);
            UUID id = SeedIds.ForContent("material/blue-metal", bytes);
            lab.Builder.AddAsset(new SeedAsset(id, AssetType.Material, bytes));
            return id;
        }

        private static UUID RoughDielectric(LabBuilder lab) { return Material(lab, "F1 rough dielectric", "PBR: base (0.3, 0.6, 0.25), metallic 0, roughness 1, no textures", Values(0.3f, 0.6f, 0.25f, 0f, 1f)); }

        private static UUID RoughMetal(LabBuilder lab) { return Material(lab, "F2 rough metal", "PBR: base (0.9, 0.6, 0.2), metallic 1, roughness 0.5, no textures", Values(0.9f, 0.6f, 0.2f, 1f, 0.5f)); }

        private static UUID MirrorMetal(LabBuilder lab) { return Material(lab, "F3 mirror metal", "PBR: base (0.95, 0.95, 0.95), metallic 1, roughness 0, no textures", Values(0.95f, 0.95f, 0.95f, 1f, 0f)); }

        private static UUID Emissive(LabBuilder lab, out UUID texture)
        {
            texture = Texture(lab, EmissivePattern);
            GltfMaterialValues v = Values(0.05f, 0.05f, 0.06f, 0f, 0.8f);
            v.Emissive[0] = 1f; v.Emissive[1] = 0.5f; v.Emissive[2] = 0f;
            v.TextureIds[GltfMaterialValues.EmissiveSlot] = texture.Guid;
            return Material(lab, "F7 emissive", "PBR: dark base (0.05, 0.05, 0.06), metallic 0, roughness 0.8, emissive factor (1, 0.5, 0) with the emissive rings texture", v);
        }

        /// <summary>Puts <paramref name="material"/> on every face of the part (one <c>0x80</c> entry for each face).</summary>
        public static int OnAllFaces(SceneObjectPart part, UUID material)
        {
            int faces = part.GetNumberOfSides();
            for (int face = 0; face < faces; face++)
                if (!part.Shape.SetGltfMaterial((byte)face, material))
                    throw new InvalidOperationException("The material could not be put on face " + face + " of " + part.Name);
            return faces;
        }

        private static void Legacy(SceneObjectPart part, Action<Primitive.TextureEntryFace> edit)
        {
            Primitive.TextureEntry textures = part.Shape.Textures;
            edit(textures.DefaultTexture);
            part.Shape.Textures = textures;
        }

        private static string Id(UUID id) { return id.ToString(); }

        // ---- region 03: the row of panels ----------------------------------------------------------------------------------

        /// <summary>Builds the row F1 to F11 on the flat land of region 03, north of the existing panels.</summary>
        public static void BuildPanels(LabBuilder lab)
        {
            int slot = 0;
            Vector3 Next(float height)
            {
                float x = FirstX + Step * slot++;
                return new Vector3(x, RowY, (float)lab.Ground(x, RowY) + height / 2f);
            }

            SceneObjectGroup Panel(string name, UUID material, string legacy, params (string, object)[] facts)
            {
                SceneObjectGroup panel = lab.Builder.Add(name, RegionBuilder.Box(), PanelSize, Next(PanelSize.Z));
                int faces = OnAllFaces(panel.RootPart, material);
                List<(string, object)> all = new List<(string, object)> { ("id", name.Split(' ')[0]), ("material", Id(material)), ("pbrFaces", faces), ("faceUp", 0), ("legacy", legacy) };
                all.AddRange(facts);
                lab.Cite(Panels, panel, false, all.ToArray());
                return panel;
            }

            const string plain = "plywood, every repeat, offset and rotation the default, alpha 1";

            UUID f1 = RoughDielectric(lab), f2 = RoughMetal(lab), f3 = MirrorMetal(lab);
            Panel("F1 rough dielectric", f1, plain, ("baseColor", "0.3, 0.6, 0.25"), ("metallic", 0.0), ("roughness", 1.0), ("textures", "none"));
            Panel("F2 rough metal", f2, plain, ("baseColor", "0.9, 0.6, 0.2"), ("metallic", 1.0), ("roughness", 0.5), ("textures", "none"));
            Panel("F3 mirror metal", f3, plain, ("baseColor", "0.95, 0.95, 0.95"), ("metallic", 1.0), ("roughness", 0.0), ("textures", "none"));

            UUID blue = BlueMetal(lab, out _);
            Panel("F4 blue metal on top", blue, plain, ("baseColor", "0.2, 0.6, 0.9"), ("metallic", 0.8), ("roughness", 0.3), ("sameAs", "Render material (blue metal), face 4"));

            UUID holes = Texture(lab, AlphaHoles);
            foreach ((string name, int mode, string modeName) in new[] { ("F5a alpha opaque", 0, "OPAQUE"), ("F5b alpha mask 0.5", 2, "MASK"), ("F5c alpha blend", 1, "BLEND") })
            {
                GltfMaterialValues v = Values(1f, 1f, 1f, 0f, 0.9f);
                v.TextureIds[GltfMaterialValues.BaseColorSlot] = holes.Guid;
                v.AlphaMode = mode;
                v.AlphaCutoff = 0.5f;
                UUID material = Material(lab, name, "PBR: the alpha gradient with holes as base colour, white factor, alpha mode " + modeName + (mode == 2 ? ", cutoff 0.5" : ""), v);
                SceneObjectGroup panel = Panel(name, material, mode == 0 ? "the Default Transparent Texture (fully transparent)" : plain,
                    ("alphaMode", modeName), ("alphaCutoff", mode == 2 ? 0.5 : (object)null), ("baseColorTexture", Id(holes)));
                if (mode == 0)
                    Legacy(panel.RootPart, f => f.TextureID = DefaultTextures.Transparent);
            }

            {
                UUID arrow = Texture(lab, Arrow);
                GltfMaterialValues v = Values(1f, 1f, 1f, 0f, 0.9f);
                v.TextureIds[GltfMaterialValues.BaseColorSlot] = arrow.Guid;
                GltfTransformValues t = v.Transforms[GltfMaterialValues.BaseColorSlot];
                t.ScaleX = 2f; t.ScaleY = 3f; t.OffsetX = 0.25f; t.OffsetY = 0.1f; t.Rotation = 30f * Degrees;
                UUID material = Material(lab, "F6 transforms", "PBR: the asymmetric arrow as base colour with KHR_texture_transform scale (2, 3), offset (0.25, 0.1), rotation 30 degrees", v);
                SceneObjectGroup panel = Panel("F6 transforms", material, "plywood with repeats 4 x 4 and rotation 45 degrees (ignored on a PBR face)",
                    ("baseColorTexture", Id(arrow)), ("transformScale", "2, 3"), ("transformOffset", "0.25, 0.1"), ("transformRotationDegrees", 30.0), ("legacyRepeats", "4, 4"), ("legacyRotationDegrees", 45.0));
                Legacy(panel.RootPart, f => { f.RepeatU = 4f; f.RepeatV = 4f; f.Rotation = 45f * Degrees; });
            }

            {
                UUID material = Emissive(lab, out UUID rings);
                Panel("F7 emissive", material, plain, ("baseColor", "0.05, 0.05, 0.06"), ("emissiveFactor", "1, 0.5, 0"), ("emissiveTexture", Id(rings)));
            }

            {
                UUID baseColour = Texture(lab, BricksBase), normal = Texture(lab, BricksNormal), orm = Texture(lab, BricksOrm);
                GltfMaterialValues v = Values(1f, 1f, 1f, 1f, 1f);
                v.TextureIds[GltfMaterialValues.BaseColorSlot] = baseColour.Guid;
                v.TextureIds[GltfMaterialValues.NormalSlot] = normal.Guid;
                v.TextureIds[GltfMaterialValues.MetallicRoughnessSlot] = orm.Guid;
                UUID material = Material(lab, "F8 full texture set", "PBR: bricks base colour, matching normal map, ORM metallic-roughness texture (also the occlusion texture), factors 1", v);
                Panel("F8 full texture set", material, plain, ("baseColorTexture", Id(baseColour)), ("normalTexture", Id(normal)), ("metallicRoughnessTexture", Id(orm)), ("ormPacking", "R occlusion, G roughness, B metallic"));
            }

            {
                SceneObjectGroup panel = Panel("F9 override", f2, plain, ("copyOf", "F2 rough metal"), ("override", "every face: baseColor 1, 0, 0, 1 and roughness 0.1"));
                for (uint face = 0; face < panel.RootPart.GetNumberOfSides(); face++)
                    if (!panel.RootPart.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = face, BaseColor = new[] { 1f, 0f, 0f, 1f }, Roughness = 0.1f }))
                        throw new InvalidOperationException("The override of face " + face + " was refused");
            }

            {
                GltfMaterialValues hidden = Values(0.9f, 0.2f, 0.2f, 0f, 0.9f, 0f);
                hidden.AlphaMode = 1;
                UUID material = Material(lab, "F10a visibility hidden", "PBR: base (0.9, 0.2, 0.2) with alpha 0, alpha mode BLEND: nothing drawn", hidden);
                Panel("F10a visibility: hidden", material, "plywood, alpha 1 (opaque)", ("alphaMode", "BLEND"), ("baseColorAlpha", 0.0), ("inWorld", "invisible"), ("onTheMap", "absent"));

                GltfMaterialValues shown = Values(0.2f, 0.5f, 0.9f, 0f, 0.9f);
                UUID material2 = Material(lab, "F10b visibility shown", "PBR: base (0.2, 0.5, 0.9), alpha mode OPAQUE", shown);
                SceneObjectGroup panel = Panel("F10b visibility: shown", material2, "plywood with alpha 0 (fully transparent)", ("alphaMode", "OPAQUE"), ("legacyAlpha", 0.0), ("inWorld", "visible"), ("onTheMap", "present"));
                Legacy(panel.RootPart, f => f.RGBA = new Color4(1f, 1f, 1f, 0f));
            }

            foreach ((string name, UUID material, string like) in new[] { ("F11 curved rough metal", f2, "F2 rough metal"), ("F11 curved mirror metal", f3, "F3 mirror metal") })
            {
                SceneObjectGroup sphere = lab.Builder.Add(name, RegionBuilder.Sphere(), new Vector3(SphereSize, SphereSize, SphereSize), Next(SphereSize));
                int faces = OnAllFaces(sphere.RootPart, material);
                lab.Cite(Panels, sphere, false, ("id", "F11"), ("material", Id(material)), ("pbrFaces", faces), ("materialOf", like), ("legacy", plain));
            }
        }

        // ---- region 04: the night copies -------------------------------------------------------------------------------

        /// <summary>The light radius of the night lamp and projector, and their height above the top of their sphere.</summary>
        public const float NightLightRadius = 6f, NightLightAbove = 3f;

        /// <summary>The least distance between two of the night samples, and from each to any other object or light of the region (each is put at the clearest place left).</summary>
        public const float NightSpacing = 20f, NightMinimumClearance = 8f;

        /// <summary>
        /// Builds, in region 04 and after everything else there (the projectors are placed by a search over what stands, so nothing here may move them): a copy of F7, a sphere in F1's material under a
        /// point light and one under a projector, in a row on flat dry ground, as far from every other object and light of the region as the region allows (at least <see cref="NightMinimumClearance"/> m) and outside every lab projector's reach.
        /// </summary>
        public static void BuildNight(LabBuilder lab)
        {
            List<LabProjectors.Obstacle> obstacles = new List<LabProjectors.Obstacle>();
            foreach (SceneObjectGroup group in lab.Builder.Objects)
                obstacles.AddRange(LabProjectors.ObstaclesOf(group, Vector3.Zero));
            Vector3 Centre(SceneObjectPart p) { return p.IsRootPart() ? p.GroupPosition : p.GroupPosition + p.OffsetPosition * p.ParentGroup.RootPart.RotationOffset; }
            SceneObjectPart[] parts = lab.Builder.Objects.SelectMany(g => g.GetParts()).ToArray();
            List<Vector3> projectors = parts.Where(p => p.Shape.ProjectionEntry).Select(Centre).ToList();
            List<Vector3> lights = parts.Where(p => p.Shape.LightEntry && !p.Shape.ProjectionEntry).Select(Centre).ToList();

            List<Vector3> mine = new List<Vector3>();

            // The clearance of a place: the least distance from it to another object or another light of the region; negative infinity where a sample may not stand (not flat within 4 m, not
            // dry, near the region's edge, inside a lab projector's reach, nearer than NightSpacing to a sample already placed, nearer than NightMinimumClearance to anything).
            double Clearance(float x, float y)
            {
                if (x < 12f || x > 244f || y < 12f || y > 244f)
                    return double.NegativeInfinity;
                double ground = lab.Ground(x, y);
                if (ground < LabTerrain.WaterOf(lab.Region) + 2.0)
                    return double.NegativeInfinity;
                for (double dx = -4; dx <= 4; dx += 2)
                    for (double dy = -4; dy <= 4; dy += 2)
                        if (Math.Abs(lab.Ground(x + dx, y + dy) - ground) > 0.1)
                            return double.NegativeInfinity;
                Vector3 centre = new Vector3(x, y, (float)ground + 3f);
                foreach (Vector3 projector in projectors)
                    if (Vector3.Distance(projector, centre) < LabProjectors.ClearanceOf(LabProjectors.Radius))
                        return double.NegativeInfinity;
                foreach (Vector3 placed in mine)
                    if (Vector3.Distance(placed, centre) < NightSpacing)
                        return double.NegativeInfinity;
                double least = double.MaxValue;
                foreach (LabProjectors.Obstacle o in obstacles)
                    least = Math.Min(least, LabProjectors.Distance(centre, o));
                foreach (Vector3 light in lights)
                    least = Math.Min(least, Vector3.Distance(light, centre));
                return least < NightMinimumClearance ? double.NegativeInfinity : least;
            }

            // The clearest place left, scanning every 2 m (the first of equals, so the same on every build).
            (float X, float Y, double Clearance) Clearest()
            {
                (float X, float Y, double C) found = (0f, 0f, double.NegativeInfinity);
                for (float y = 12f; y <= 244f; y += 2f)
                    for (float x = 12f; x <= 244f; x += 2f)
                    {
                        double c = Clearance(x, y);
                        if (c > found.C)
                            found = (x, y, c);
                    }
                if (double.IsNegativeInfinity(found.C))
                    throw new InvalidOperationException("No flat, clear place left for a night PBR sample in " + lab.Region.Name);
                mine.Add(new Vector3(found.X, found.Y, (float)lab.Ground(found.X, found.Y) + 3f));
                return (found.X, found.Y, Math.Round(found.C, 2));
            }

            // The most demanding first: the projector's sphere, the lamp's sphere, then the F7 copy.
            var places = new (float X, float Y, double Clearance)[3];
            places[2] = Clearest();
            places[1] = Clearest();
            places[0] = Clearest();

            UUID f1 = RoughDielectric(lab);
            UUID emissive = Emissive(lab, out UUID rings);

            float g0 = (float)lab.Ground(places[0].X, places[0].Y);
            SceneObjectGroup copy = lab.Builder.Add("F7 emissive (night copy)", RegionBuilder.Box(), PanelSize, new Vector3(places[0].X, places[0].Y, g0 + PanelSize.Z / 2f));
            lab.Cite(Night, copy, false, ("id", "F7"), ("material", Id(emissive)), ("pbrFaces", OnAllFaces(copy.RootPart, emissive)), ("emissiveTexture", Id(rings)), ("copyOf", "F7 emissive of region 03"), ("clearanceMetres", places[0].Clearance));

            UUID arrow = Texture(lab, Arrow);
            for (int i = 1; i <= 2; i++)
            {
                bool projector = i == 2;
                float x = places[i].X, oy = places[i].Y;
                float ground = (float)lab.Ground(x, oy);
                string what = projector ? "under a projector" : "under a point light";
                SceneObjectGroup sphere = lab.Builder.Add("F1 sphere " + what, RegionBuilder.Sphere(), new Vector3(SphereSize, SphereSize, SphereSize), new Vector3(x, oy, ground + SphereSize / 2f));
                int faces = OnAllFaces(sphere.RootPart, f1);

                PrimitiveBaseShape shape = LabLights.WithLight(RegionBuilder.Box(), 1f, 1f, 1f, NightLightRadius, LabProjectors.DefaultIntensity, LabProjectors.DefaultFalloff);
                if (projector)
                {
                    shape.ProjectionEntry = true;
                    shape.ProjectionTextureUUID = arrow;
                    shape.ProjectionFOV = LabProjectors.DefaultFov;
                    shape.ProjectionFocus = 0f;
                    shape.ProjectionAmbiance = 0f;
                }
                float lampZ = ground + SphereSize + NightLightAbove;
                SceneObjectGroup lamp = lab.Builder.Add(projector ? "Night projector over the F1 sphere" : "Night lamp over the F1 sphere", shape, new Vector3(0.5f, 0.5f, 0.1f), new Vector3(x, oy, lampZ));
                RegionBuilder.Colour(lamp.RootPart, 0.25f, 0.25f, 0.3f);

                lab.Cite(Night, sphere, false, ("id", "F1"), ("material", Id(f1)), ("pbrFaces", faces), ("lit", projector ? "projector straight down" : "point light"), ("light", lamp.RootPart.UUID.ToString()), ("clearanceMetres", places[i].Clearance));
                lab.Cite(Night, lamp, false, ("for", sphere.RootPart.Name), ("lightRadius", (double)NightLightRadius), ("intensity", (double)LabProjectors.DefaultIntensity), ("falloff", (double)LabProjectors.DefaultFalloff),
                    ("projector", projector), ("projectorTexture", projector ? Id(arrow) : null), ("fov", projector ? (double)LabProjectors.DefaultFov : (object)null), ("heightAboveSphere", (double)NightLightAbove));
            }
        }

        // ---- region 0d: the textured terrain ---------------------------------------------------------------------------

        /// <summary>The terrain override's slot (0-based face index; slot 2 of the region's four, counting from 1), and its transform: scale 2, rotation 30 degrees, on all four texture infos as the viewer's Terrain tab writes it.</summary>
        public const int OverrideSlot = 1;

        public const float OverrideScale = 2f, OverrideRotationDegrees = 30f;

        /// <summary>The four terrain materials of region 0d (slot 1 rock with a normal map and an ORM texture, 2 grass, 3 sand, 4 soil) and the one override.</summary>
        public static (UUID[] Materials, List<GltfOverride> Overrides) TerrainSet(LabBuilder lab)
        {
            UUID rock = Texture(lab, RockBase), rockNormal = Texture(lab, RockNormal), rockOrm = Texture(lab, RockOrm);
            UUID grass = Texture(lab, GrassBase), sand = Texture(lab, SandBase), soil = Texture(lab, SoilBase);

            GltfMaterialValues Textured(UUID baseColour)
            {
                GltfMaterialValues v = Values(1f, 1f, 1f, 0f, 1f);
                v.TextureIds[GltfMaterialValues.BaseColorSlot] = baseColour.Guid;
                return v;
            }

            GltfMaterialValues rockValues = Textured(rock);
            rockValues.Metallic = 1f;
            rockValues.TextureIds[GltfMaterialValues.NormalSlot] = rockNormal.Guid;
            rockValues.TextureIds[GltfMaterialValues.MetallicRoughnessSlot] = rockOrm.Guid;

            UUID[] materials =
            {
                Material(lab, "terrain rock", "terrain slot 1: rock base colour, rock normal map, rock ORM texture; factors base 1, metallic 1 (the texture's B is 0.1), roughness 1", rockValues),
                Material(lab, "terrain grass", "terrain slot 2: grass base colour; metallic 0, roughness 1; the region's override (scale 2, rotation 30 degrees) is on this slot", Textured(grass)),
                Material(lab, "terrain sand", "terrain slot 3: sand base colour; metallic 0, roughness 1", Textured(sand)),
                Material(lab, "terrain soil", "terrain slot 4: soil base colour; metallic 0, roughness 1", Textured(soil)),
            };

            GltfTextureTransform Transform() { return new GltfTextureTransform { Scale = new[] { OverrideScale, OverrideScale }, Rotation = OverrideRotationDegrees * Degrees }; }
            GltfOverride slot = new GltfOverride
            {
                Face = OverrideSlot,
                BaseColorTransform = Transform(),
                NormalTransform = Transform(),
                MetallicRoughnessTransform = Transform(),
                EmissiveTransform = Transform(),
            };
            if (!slot.Normalise())
                throw new InvalidOperationException("The terrain override does not normalise");
            return (materials, new List<GltfOverride> { slot });
        }
    }
}
