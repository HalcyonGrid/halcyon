using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using Halcyon.Framework.Serialization;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>The map lab's PBR content (LabPbr): the row of panels F1 to F11 in region 03, the night samples in region 04, and the textured terrain of region 0d.</summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class MapLabPbrTests
    {
        private static ContentFiles s_content;
        private static LabBuilt s_materials, s_night, s_terrain;
        private static string s_output;

        [OneTimeSetUp]
        public void Build()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            s_content = new ContentFiles(Path.Combine(directory.FullName, "deploy", "compose", "seed"));
            s_materials = LabBuild.Build(LabWorld.ByNumber(0x03), s_content);
            s_night = LabBuild.Build(LabWorld.ByNumber(0x04), s_content);
            s_terrain = LabBuild.Build(LabWorld.ByNumber(0x0d), s_content);
            s_output = Path.Combine(Path.GetTempPath(), "halcyon-map-lab-pbr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(s_output);
            OarWriter.Write(Path.Combine(s_output, s_terrain.Archive.ArchiveName), s_terrain.Archive);
        }

        [OneTimeTearDown]
        public void RemoveTheOutput()
        {
            if (s_output != null && Directory.Exists(s_output))
                Directory.Delete(s_output, true);
        }

        private static LabRecord[] Of(LabBuilt lab, string feature) { return lab.Records.Where(r => r.Feature == feature).ToArray(); }

        private static object Fact(LabRecord record, string key) { return record.Facts.Single(f => f.Key == key).Value; }

        private static SceneObjectGroup Panel(string name) { return s_materials.Archive.Seeded.Single(g => g.RootPart.Name == name); }

        private static UUID MaterialOf(string name) { return new UUID((string)Fact(Of(s_materials, LabPbr.Panels).Single(r => r.Group.RootPart.Name == name), "material")); }

        // ---- region 03: the panels ------------------------------------------------------------------------------------

        [Test]
        public void TheRowHoldsF1ToF11EachABoxLyingFlatOrASphereNamedForItsId()
        {
            string[] names = Of(s_materials, LabPbr.Panels).Select(r => r.Group.RootPart.Name).ToArray();
            Assert.That(names, Is.EqualTo(new[]
            {
                "F1 rough dielectric", "F2 rough metal", "F3 mirror metal", "F4 blue metal on top", "F5a alpha opaque", "F5b alpha mask 0.5", "F5c alpha blend", "F6 transforms", "F7 emissive", "F8 full texture set",
                "F9 override", "F10a visibility: hidden", "F10b visibility: shown", "F11 curved rough metal", "F11 curved mirror metal",
            }));
            foreach (LabRecord record in Of(s_materials, LabPbr.Panels))
            {
                SceneObjectPart part = record.Group.RootPart;
                Assert.That(record.Group.GetParts(), Has.Count.EqualTo(1), part.Name);
                Assert.That(part.RotationOffset, Is.EqualTo(Quaternion.Identity), part.Name + " lies flat: face 0, the top of a box, is up");
                bool sphere = part.Name.StartsWith("F11 ", StringComparison.Ordinal);
                Assert.That(part.Scale, Is.EqualTo(sphere ? new Vector3(LabPbr.SphereSize, LabPbr.SphereSize, LabPbr.SphereSize) : LabPbr.PanelSize), part.Name);
                Assert.That(part.Shape.ProfileShape, Is.EqualTo(sphere ? ProfileShape.HalfCircle : ProfileShape.Square), part.Name);
                double ground = LabTerrain.GroundAt(s_materials.Heights, part.GroupPosition.X, part.GroupPosition.Y);
                Assert.That(part.GroupPosition.Z - part.Scale.Z / 2f, Is.EqualTo(ground).Within(0.01), part.Name + " stands on the ground");
            }
        }

        [Test]
        public void EveryFaceOfEveryPanelHasAnEntryOfTheMaterialItCites()
        {
            foreach (LabRecord record in Of(s_materials, LabPbr.Panels).Concat(Of(s_night, LabPbr.Night).Where(r => r.Facts.Any(f => f.Key == "material"))))
            {
                SceneObjectPart part = record.Group.RootPart;
                int sides = part.GetNumberOfSides();
                Assert.That(sides, Is.EqualTo(part.Shape.ProfileShape == ProfileShape.HalfCircle ? 1 : 6), part.Name + ": a box has six faces, a sphere one");
                Assert.That(Fact(record, "pbrFaces"), Is.EqualTo(sides), part.Name);
                Assert.That(part.Shape.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(Enumerable.Range(0, sides)), part.Name + ": an 0x80 entry for every face");
                Assert.That(part.Shape.GltfMaterials.Select(m => m.Asset).Distinct(), Is.EqualTo(new[] { new UUID((string)Fact(record, "material")) }), part.Name);

                // The entries are in the extra parameters (what the region database stores), and a copy of the shape read back from them holds them.
                PrimitiveBaseShape copy = new PrimitiveBaseShape { ExtraParams = part.Shape.ExtraParams };
                Assert.That(copy.GltfMaterials.Count, Is.EqualTo(sides), part.Name + ": the entries are in ExtraParams");
            }
        }

        [Test]
        public void EveryMaterialIsATypeFiftySevenAssetOfTheArchiveAndEveryTextureItNamesIsToo()
        {
            foreach (UUID id in Of(s_materials, LabPbr.Panels).Select(r => new UUID((string)Fact(r, "material"))).Distinct())
            {
                SeedAsset asset = s_materials.Archive.Assets.Single(a => a.Id == id);
                Assert.That(asset.Type, Is.EqualTo(AssetType.Material), id.ToString());
                Assert.That(GltfMaterialDocument.TryReadAsset(asset.Data, out GltfMaterialValues values, out string reason), Is.True, reason);
                foreach (Guid texture in values.TextureIds.Where(t => t != Guid.Empty))
                    Assert.That(s_materials.Archive.Assets.Any(a => a.Id.Guid == texture && a.Type == AssetType.Texture), Is.True, id + " names " + texture + ", which the archive does not carry");
            }
        }

        [Test]
        public void F4IsTheBlueMetalOfTheRenderMaterialBoxSameAsset()
        {
            SceneObjectGroup box = s_materials.Archive.Seeded.Single(g => g.Name == "Render material (blue metal)");
            UUID blue = box.RootPart.Shape.GltfMaterials.Single(m => m.Face == 4).Asset;
            Assert.That(MaterialOf("F4 blue metal on top"), Is.EqualTo(blue));
            Assert.That(s_materials.Archive.Assets.Count(a => a.Id == blue), Is.EqualTo(1));
        }

        [Test]
        public void TheMaterialsAreWhatTheBriefSays()
        {
            GltfMaterialValues Values(string name)
            {
                Assert.That(GltfMaterialDocument.TryReadAsset(s_materials.Archive.Assets.Single(a => a.Id == MaterialOf(name)).Data, out GltfMaterialValues v, out string reason), Is.True, reason);
                return v;
            }

            GltfMaterialValues f1 = Values("F1 rough dielectric"), f2 = Values("F2 rough metal"), f3 = Values("F3 mirror metal");
            Assert.That((f1.BaseColor[0], f1.BaseColor[1], f1.BaseColor[2], f1.Metallic, f1.Roughness), Is.EqualTo((0.3f, 0.6f, 0.25f, 0f, 1f)));
            Assert.That((f2.BaseColor[0], f2.BaseColor[1], f2.BaseColor[2], f2.Metallic, f2.Roughness), Is.EqualTo((0.9f, 0.6f, 0.2f, 1f, 0.5f)));
            Assert.That((f3.BaseColor[0], f3.BaseColor[1], f3.BaseColor[2], f3.Metallic, f3.Roughness), Is.EqualTo((0.95f, 0.95f, 0.95f, 1f, 0f)));

            Assert.That(new[] { Values("F5a alpha opaque").AlphaMode, Values("F5b alpha mask 0.5").AlphaMode, Values("F5c alpha blend").AlphaMode }, Is.EqualTo(new[] { 0, 2, 1 }), "OPAQUE, MASK, BLEND");
            Assert.That(Values("F5b alpha mask 0.5").AlphaCutoff, Is.EqualTo(0.5f));
            Assert.That(Panel("F5a alpha opaque").RootPart.Shape.Textures.DefaultTexture.TextureID, Is.EqualTo(DefaultTextures.Transparent), "F5a's legacy face is the fully transparent texture");

            GltfMaterialValues f6 = Values("F6 transforms");
            GltfTransformValues t = f6.Transforms[GltfMaterialValues.BaseColorSlot];
            Assert.That((t.ScaleX, t.ScaleY, t.OffsetX, t.OffsetY), Is.EqualTo((2f, 3f, 0.25f, 0.1f)));
            Assert.That(t.Rotation, Is.EqualTo((float)(30 * Math.PI / 180)).Within(1e-5));
            Primitive.TextureEntryFace f6Legacy = Panel("F6 transforms").RootPart.Shape.Textures.DefaultTexture;
            Assert.That((f6Legacy.RepeatU, f6Legacy.RepeatV), Is.EqualTo((4f, 4f)));
            Assert.That(f6Legacy.Rotation, Is.EqualTo((float)(45 * Math.PI / 180)).Within(1e-3));

            GltfMaterialValues f7 = Values("F7 emissive");
            Assert.That((f7.Emissive[0], f7.Emissive[1], f7.Emissive[2]), Is.EqualTo((1f, 0.5f, 0f)));
            Assert.That(f7.TextureIds[GltfMaterialValues.EmissiveSlot], Is.Not.EqualTo(Guid.Empty));
            Assert.That(f7.BaseColor.Take(3).All(c => c < 0.1f), Is.True, "a dark base");

            GltfMaterialValues f8 = Values("F8 full texture set");
            foreach (int slot in new[] { GltfMaterialValues.BaseColorSlot, GltfMaterialValues.NormalSlot, GltfMaterialValues.MetallicRoughnessSlot })
                Assert.That(f8.TextureIds[slot], Is.Not.EqualTo(Guid.Empty), "F8 slot " + slot);
            Assert.That(f8.TextureIds.Where(g => g != Guid.Empty).Distinct().Count(), Is.EqualTo(3));

            GltfMaterialValues hidden = Values("F10a visibility: hidden"), shown = Values("F10b visibility: shown");
            Assert.That((hidden.AlphaMode, hidden.BaseColor[3]), Is.EqualTo((1, 0f)), "BLEND with alpha 0");
            Assert.That(Panel("F10a visibility: hidden").RootPart.Shape.Textures.DefaultTexture.RGBA.A, Is.EqualTo(1f));
            Assert.That(shown.AlphaMode, Is.EqualTo(0), "OPAQUE");
            Assert.That(Panel("F10b visibility: shown").RootPart.Shape.Textures.DefaultTexture.RGBA.A, Is.EqualTo(0f));

            Assert.That(MaterialOf("F11 curved rough metal"), Is.EqualTo(MaterialOf("F2 rough metal")));
            Assert.That(MaterialOf("F11 curved mirror metal"), Is.EqualTo(MaterialOf("F3 mirror metal")));
        }

        // Member 2 of a top-level protobuf message: the tag byte 0x12 (field 2, length-delimited) at the start of a field.
        private static bool HasMember2(byte[] message)
        {
            int i = 0;
            while (i < message.Length)
            {
                ulong tag = Varint(message, ref i);
                if (tag >> 3 == 2)
                    return true;
                switch ((int)(tag & 7))
                {
                    case 0: Varint(message, ref i); break;
                    case 1: i += 8; break;
                    case 2: i += (int)Varint(message, ref i); break;
                    case 5: i += 4; break;
                    default: return false;
                }
            }
            return false;
        }

        private static ulong Varint(byte[] b, ref int i)
        {
            ulong v = 0;
            for (int shift = 0; ; shift += 7)
            {
                byte c = b[i++];
                v |= (ulong)(c & 0x7f) << shift;
                if ((c & 0x80) == 0)
                    return v;
            }
        }

        [Test]
        public void F9IsF2WithAnOverrideOnEveryFaceAndItsMaterialsBlobHasMemberTwo()
        {
            SceneObjectPart f9 = Panel("F9 override").RootPart;
            Assert.That(MaterialOf("F9 override"), Is.EqualTo(MaterialOf("F2 rough metal")));
            List<GltfOverride> overrides = f9.Shape.RenderMaterials.GetOverrides();
            Assert.That(overrides.Select(o => o.Face), Is.EqualTo(Enumerable.Range(0, 6).Select(f => (uint)f)));
            foreach (GltfOverride o in overrides)
            {
                Assert.That(o.BaseColor, Is.EqualTo(new[] { 1f, 0f, 0f, 1f }));
                Assert.That(o.Roughness, Is.EqualTo(0.1f));
            }
            byte[] blob = f9.Shape.RenderMaterials.ToBytes();
            Assert.That(HasMember2(blob), Is.True, "the Materials blob the region stores has member 2");
            Assert.That(HasMember2(Panel("F2 rough metal").RootPart.Shape.RenderMaterials.ToBytes()), Is.False, "and F2's has none");
            Assert.That(RenderMaterials.FromBytes(blob, 0).GetOverrides(), Is.EqualTo(overrides), "the blob reads back to the same overrides");
        }

        [Test]
        public void TheRowIsClearOfEveryOtherObjectOfTheRegion()
        {
            // The footprint of a part: its centre and the larger of its two horizontal sizes, as a square (generous for a rotated part).
            (float X0, float X1, float Y0, float Y1) Footprint(SceneObjectPart p, float margin)
            {
                Vector3 c = p.IsRootPart() ? p.GroupPosition : p.GroupPosition + p.OffsetPosition * p.ParentGroup.RootPart.RotationOffset;
                float r = Math.Max(p.Scale.X, p.Scale.Y) / 2f + margin;
                return (c.X - r, c.X + r, c.Y - r, c.Y + r);
            }

            HashSet<SceneObjectGroup> row = Of(s_materials, LabPbr.Panels).Select(r => r.Group).ToHashSet();
            foreach (SceneObjectGroup panel in row)
            {
                (float X0, float X1, float Y0, float Y1) a = Footprint(panel.RootPart, 0.5f);
                foreach (SceneObjectPart other in s_materials.Archive.Objects.Where(g => !row.Contains(g)).SelectMany(g => g.GetParts()))
                {
                    (float X0, float X1, float Y0, float Y1) b = Footprint(other, 0f);
                    bool overlaps = a.X0 < b.X1 && b.X0 < a.X1 && a.Y0 < b.Y1 && b.Y0 < a.Y1;
                    Assert.That(overlaps, Is.False, panel.Name + " is within 0.5 m of " + other.Name + " at " + other.GroupPosition);
                }
            }
        }

        // ---- region 04: the night samples ----------------------------------------------------------------------------

        [Test]
        public void TheNightSamplesAreACopyOfF7AndTwoF1SpheresOneUnderALampOneUnderAProjector()
        {
            LabRecord[] night = Of(s_night, LabPbr.Night);
            Assert.That(night.Select(r => r.Group.RootPart.Name), Is.EquivalentTo(new[]
            {
                "F7 emissive (night copy)", "F1 sphere under a point light", "F1 sphere under a projector", "Night lamp over the F1 sphere", "Night projector over the F1 sphere",
            }));

            LabBuilt materials = s_materials;
            Assert.That(Fact(night.Single(r => r.Group.RootPart.Name == "F7 emissive (night copy)"), "material"), Is.EqualTo(Fact(Of(materials, LabPbr.Panels).Single(r => r.Group.RootPart.Name == "F7 emissive"), "material")));
            foreach (string sphere in new[] { "F1 sphere under a point light", "F1 sphere under a projector" })
                Assert.That(Fact(night.Single(r => r.Group.RootPart.Name == sphere), "material"), Is.EqualTo(Fact(Of(materials, LabPbr.Panels).Single(r => r.Group.RootPart.Name == "F1 rough dielectric"), "material")));

            SceneObjectPart lamp = night.Single(r => r.Group.RootPart.Name == "Night lamp over the F1 sphere").Group.RootPart;
            SceneObjectPart projector = night.Single(r => r.Group.RootPart.Name == "Night projector over the F1 sphere").Group.RootPart;
            Assert.That(lamp.Shape.LightEntry && !lamp.Shape.ProjectionEntry, Is.True, "a point light");
            Assert.That(projector.Shape.LightEntry && projector.Shape.ProjectionEntry, Is.True, "a projector");
            Assert.That(s_night.Archive.Assets.Any(a => a.Id == projector.Shape.ProjectionTextureUUID), Is.True, "the projector's texture is carried");

            foreach ((SceneObjectPart light, string under) in new[] { (lamp, "F1 sphere under a point light"), (projector, "F1 sphere under a projector") })
            {
                SceneObjectPart sphere = night.Single(r => r.Group.RootPart.Name == under).Group.RootPart;
                Assert.That((light.GroupPosition.X, light.GroupPosition.Y), Is.EqualTo((sphere.GroupPosition.X, sphere.GroupPosition.Y)), "straight above");
                Assert.That(light.GroupPosition.Z - (sphere.GroupPosition.Z + LabPbr.SphereSize / 2f), Is.EqualTo(LabPbr.NightLightAbove).Within(0.01));
            }
        }

        [Test]
        public void TheNightSamplesAreOutsideEveryLabProjectorsReachAndApartFromEachOtherAndEverythingElse()
        {
            LabRecord[] samples = Of(s_night, LabPbr.Night).Where(r => r.Facts.Any(f => f.Key == "clearanceMetres")).ToArray();
            Assert.That(samples, Has.Length.EqualTo(3));
            HashSet<SceneObjectGroup> mine = Of(s_night, LabPbr.Night).Select(r => r.Group).ToHashSet();
            SceneObjectPart[] others = s_night.Archive.Objects.Where(g => !mine.Contains(g)).SelectMany(g => g.GetParts()).ToArray();
            Vector3 Centre(SceneObjectPart p) { return p.IsRootPart() ? p.GroupPosition : p.GroupPosition + p.OffsetPosition * p.ParentGroup.RootPart.RotationOffset; }

            // The place of a sample as the search measures it: 3 m above the ground at its centre.
            Vector3 Place(LabRecord r) { Vector3 p = r.Group.RootPart.GroupPosition; return new Vector3(p.X, p.Y, (float)LabTerrain.GroundAt(s_night.Heights, p.X, p.Y) + 3f); }
            foreach (LabRecord sample in samples)
            {
                Vector3 at = Place(sample);
                foreach (SceneObjectPart projector in others.Where(p => p.Shape.ProjectionEntry))
                    Assert.That(Vector3.Distance(Centre(projector), at), Is.GreaterThanOrEqualTo(LabProjectors.ClearanceOf(LabProjectors.Radius)), sample.Group.Name + " is in the reach of " + projector.Name);
                foreach (LabRecord other in samples.Where(s => s != sample))
                    Assert.That(Vector3.Distance(Place(other), at), Is.GreaterThanOrEqualTo(LabPbr.NightSpacing), sample.Group.Name + " and " + other.Group.Name);
                Assert.That((double)Fact(sample, "clearanceMetres"), Is.GreaterThanOrEqualTo(LabPbr.NightMinimumClearance));
            }
        }

        // ---- region 0d: the textured terrain --------------------------------------------------------------------------

        [Test]
        public void RegionZeroDIsAnIsolatedRegionWithNoObjectsGentleHillsAndItsOwnCell()
        {
            LabRegion region = LabWorld.ByNumber(0x0d);
            Assert.That((region.Name, region.CellX, region.CellY, region.Group), Is.EqualTo(("Map Lab PBR Terrain", 1010, 1030, LabGroup.Isolated)));
            Assert.That((region.HttpPort, region.AdminPort), Is.EqualTo((9014, 9716)));
            Assert.That(region.Id.ToString(), Is.EqualTo("5d8a2c10-0000-4000-8000-0000000c000d"));
            Assert.That(s_terrain.Archive.Objects, Is.Empty);

            float[,] h = s_terrain.Heights;
            float low = float.MaxValue, high = float.MinValue;
            double steepest = 0;
            for (int x = 0; x < 256; x++)
                for (int y = 0; y < 256; y++)
                {
                    low = Math.Min(low, h[x, y]);
                    high = Math.Max(high, h[x, y]);
                    if (x > 0 && y > 0)
                        steepest = Math.Max(steepest, Math.Max(Math.Abs(h[x, y] - h[x - 1, y]), Math.Abs(h[x, y] - h[x, y - 1])));
                }
            Assert.That(low, Is.GreaterThan((float)s_terrain.Water), "all dry");
            Assert.That(high - low, Is.GreaterThan(40f), "from the lowest band to the highest");
            Assert.That(steepest, Is.LessThan(0.5), "gentle");
        }

        [Test]
        public void RegionZeroDCarriesFourTexturedMaterialsOneWithANormalMapAndAMetallicRoughnessTexture()
        {
            Assert.That(s_terrain.Archive.TerrainMaterials, Has.Length.EqualTo(4));
            Assert.That(s_terrain.Archive.TerrainMaterials, Is.Unique);
            List<Guid> baseColours = new List<Guid>();
            int full = 0;
            foreach (UUID id in s_terrain.Archive.TerrainMaterials)
            {
                SeedAsset asset = s_terrain.Archive.Assets.Single(a => a.Id == id);
                Assert.That(asset.Type, Is.EqualTo(AssetType.Material));
                Assert.That(GltfMaterialDocument.TryReadAsset(asset.Data, out GltfMaterialValues v, out string reason), Is.True, reason);
                baseColours.Add(v.TextureIds[GltfMaterialValues.BaseColorSlot]);
                if (v.TextureIds[GltfMaterialValues.NormalSlot] != Guid.Empty && v.TextureIds[GltfMaterialValues.MetallicRoughnessSlot] != Guid.Empty)
                    full++;
                foreach (Guid texture in v.TextureIds.Where(t => t != Guid.Empty))
                    Assert.That(s_terrain.Archive.Assets.Any(a => a.Id.Guid == texture && a.Type == AssetType.Texture), Is.True, texture.ToString());
            }
            Assert.That(baseColours, Has.None.EqualTo(Guid.Empty));
            Assert.That(baseColours, Is.Unique, "four distinct base colour textures");
            Assert.That(full, Is.EqualTo(1));
        }

        [Test]
        public void RegionZeroDsArchiveHasTheOverrideOnSlotTwoScaleTwoRotationThirty()
        {
            Dictionary<string, byte[]> entries = new Dictionary<string, byte[]>();
            using (FileStream stream = File.OpenRead(Path.Combine(s_output, s_terrain.Archive.ArchiveName)))
            using (GZipStream gzip = new GZipStream(stream, CompressionMode.Decompress))
            {
                TarArchiveReader tar = new TarArchiveReader(gzip);
                byte[] data;
                while ((data = tar.ReadEntry(out string path, out TarArchiveReader.TarEntryType type)) != null)
                    if (type != TarArchiveReader.TarEntryType.TYPE_DIRECTORY)
                        entries[path] = data;
            }
            string entry = entries.Keys.Single(k => k.StartsWith("terrain-materials/", StringComparison.Ordinal));
            Assert.That(TerrainMaterialArchive.TryRead(entries[entry], out UUID[] ids, out List<GltfOverride> overrides, out string reason), Is.True, reason);
            Assert.That(ids, Is.EqualTo(s_terrain.Archive.TerrainMaterials));
            GltfOverride slot = overrides.Single();
            Assert.That(slot.Face, Is.EqualTo((uint)LabPbr.OverrideSlot), "slot 2 of four, face 1");
            foreach (GltfTextureTransform t in new[] { slot.BaseColorTransform, slot.NormalTransform, slot.MetallicRoughnessTransform, slot.EmissiveTransform })
            {
                Assert.That(t.Scale, Is.EqualTo(new[] { 2f, 2f }));
                Assert.That(t.Rotation, Is.EqualTo((float)(30 * Math.PI / 180)).Within(1e-5));
            }
        }

        // ---- the textures -----------------------------------------------------------------------------------------------------

        [Test]
        public void EveryGeneratedTextureIs256PxAndTheSameBytesOnEveryBuild()
        {
            LabBuilt[] built = { s_materials, s_night, s_terrain };
            Dictionary<UUID, byte[]> first = built.SelectMany(l => l.Archive.Assets).Where(a => a.Type == AssetType.Texture || a.Type == AssetType.Material).GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First().Data);
            foreach (LabBuilt lab in built)
                foreach (LabAsset noted in lab.NotedAssets.Where(n => n.Name.StartsWith("pbr ", StringComparison.Ordinal) || n.Name.StartsWith("terrain ", StringComparison.Ordinal) && n.Width > 0))
                    Assert.That((noted.Width, noted.Height), Is.EqualTo((LabPbr.TextureSize, LabPbr.TextureSize)), noted.Name);

            // Forget the encoded bytes LabPbr keeps, and build again: every id and every byte is the same.
            FieldInfo cache = typeof(LabPbr).GetField("s_encoded", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(cache, Is.Not.Null);
            ((System.Collections.IDictionary)cache.GetValue(null)).Clear();
            LabBuilt[] again = { LabBuild.Build(LabWorld.ByNumber(0x03), s_content), LabBuild.Build(LabWorld.ByNumber(0x04), s_content), LabBuild.Build(LabWorld.ByNumber(0x0d), s_content) };
            Dictionary<UUID, byte[]> second = again.SelectMany(l => l.Archive.Assets).Where(a => a.Type == AssetType.Texture || a.Type == AssetType.Material).GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First().Data);
            Assert.That(second.Keys, Is.EquivalentTo(first.Keys));
            foreach (KeyValuePair<UUID, byte[]> asset in first)
                Assert.That(second[asset.Key], Is.EqualTo(asset.Value), asset.Key.ToString());
        }
    }
}
