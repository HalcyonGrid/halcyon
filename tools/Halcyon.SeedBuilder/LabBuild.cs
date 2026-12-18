using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>A lab region as built: the archive's content and what the manifest cites.</summary>
    public sealed class LabBuilt
    {
        public LabRegion Region { get; init; }

        public BuiltRegion Archive { get; init; }

        public IReadOnlyList<LabRecord> Records { get; init; }

        /// <summary>The generated assets the manifest names.</summary>
        public IReadOnlyList<LabAsset> NotedAssets { get; init; }

        public float[,] Heights { get; init; }

        /// <summary>The water height of the archive's settings.</summary>
        public double Water { get; init; }

        /// <summary>The four terrain textures of the archive's settings.</summary>
        public UUID[] TerrainTextures { get; init; }

        /// <summary>The terrain samples a captured terrain patch wrote over the lab's own ground (<see cref="Captured"/>).</summary>
        public int TerrainPatchSamples { get; init; }
    }

    /// <summary>Builds the lab's regions (brief 107, stage 1: 01 to 06, 09, 0a and 0b; the motion region 0c; the textured PBR terrain 0d).</summary>
    public static class LabBuild
    {
        private static readonly Dictionary<int, float[,]> s_heights = new Dictionary<int, float[,]>();

        /// <summary>The height field of a lab region (computed once).</summary>
        public static float[,] HeightsOf(LabRegion region)
        {
            lock (s_heights)
            {
                if (!s_heights.TryGetValue(region.Number, out float[,] heights))
                    s_heights[region.Number] = heights = LabTerrain.Heights(region);
                return heights;
            }
        }

        /// <summary>The terrain material set of region 01: four PBR materials (a flat base colour each), one for each slot. A set is all four slots: the archive's entry holds four ids or none.</summary>
        private static UUID[] TerrainMaterialSet(LabBuilder lab)
        {
            (string Name, float R, float G, float B)[] colours = { ("brick", 0.65f, 0.3f, 0.25f), ("grass", 0.3f, 0.6f, 0.25f), ("rock", 0.5f, 0.5f, 0.52f), ("sand", 0.85f, 0.78f, 0.55f) };
            UUID[] ids = new UUID[4];
            for (int i = 0; i < 4; i++)
            {
                Halcyon.Framework.Materials.GltfMaterialValues values = Halcyon.Framework.Materials.GltfMaterialValues.Default();
                values.BaseColor[0] = colours[i].R; values.BaseColor[1] = colours[i].G; values.BaseColor[2] = colours[i].B;
                values.Metallic = 0f; values.Roughness = 1f;
                byte[] data = Halcyon.Framework.Materials.GltfMaterialDocument.ToAssetBytes(values);
                ids[i] = SeedIds.ForContent("terrain-material/" + colours[i].Name, data);
                lab.Builder.AddAsset(new SeedAsset(ids[i], AssetType.Material, data));
                lab.NoteAsset("terrain material " + (i + 1) + " (" + colours[i].Name + ")", ids[i], "terrain material, slot " + (i + 1), 0, 0, data.Length);
            }
            return ids;
        }

        public static LabBuilt[] Build(ContentFiles content)
        {
            return LabWorld.Built.Select(r => Build(r, content)).ToArray();
        }

        public static LabBuilt Build(LabRegion region, ContentFiles content)
        {
            LabBuilder lab = new LabBuilder(region, content);

            switch (region.Number)
            {
                case 0x01:
                    // Terrain and water only: no objects.
                    break;
                case 0x02:
                    LabShapes.Build(lab);
                    LabPlants.BuildGrove(lab);
                    LabPlants.BuildEdges(lab);
                    // The lab's only trees of the code viewers do not draw (111), at known places.
                    LabPlants.BuildNotDrawn(lab);
                    break;
                case 0x03:
                    LabMaterials.Build(lab);
                    LabPlants.BuildGrove(lab);
                    LabPlants.BuildEdges(lab);
                    LabPbr.BuildPanels(lab);
                    break;
                case 0x09:
                case 0x0a:
                    // The offline and the crashed regions: the edge kit and the plants, not the shared scene.
                    LabEdgeKit.Build(lab, HeightsOf);
                    LabPlants.BuildGrove(lab);
                    LabPlants.BuildEdges(lab);
                    break;
                case 0x0c:
                    // The motion region: plain ground, and everything that moves (bots, vehicles, physical prims) with the control that stops it.
                    LabMotion.Build(lab);
                    break;
                case 0x0d:
                    // The textured PBR terrain: terrain and its material set only, no objects.
                    break;
                default:
                    LabScene.Build(lab);
                    LabEdgeKit.Build(lab, HeightsOf);
                    LabPlants.BuildGrove(lab);
                    LabPlants.BuildEdges(lab);
                    if (region.Number == 0x04)
                    {
                        LabLamps.Build(lab);
                        LabProjectors.Build(lab, HeightsOf);
                        // After the projectors, which are placed by a search over what already stands.
                        LabPbr.BuildNight(lab);
                    }
                    if (region.Number == 0x07 || region.Number == 0x08)
                        LabPlants.BuildParcelBoundaries(lab);
                    break;
            }

            // What was built by hand in the developer grid and is now part of the seed, last, so that nothing above moves; the ground under it is patched after every object stands.
            foreach (CapturedObject captured in Captured.Add(lab.Builder, "lab-" + region.Hex))
                lab.Cite(Captured.Feature, captured.Group, false, ("source", captured.File), ("capturedFrom", "the developer grid, 2026-12-17"), ("physical", (captured.Group.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0),
                    ("ownerAccount", captured.Group.RootPart.OwnerID.ToString()), ("creatorAccount", captured.Group.RootPart.CreatorID.ToString()));
            int patched = Captured.ApplyTerrain(content, "lab-" + region.Hex, lab.Heights);

            UUID[] materials = null;
            List<Halcyon.Framework.Materials.GltfOverride> overrides = null;
            if (region.Number == 0x01)
                materials = TerrainMaterialSet(lab);
            else if (region.Number == 0x0d)
                (materials, overrides) = LabPbr.TerrainSet(lab);
            double water = LabTerrain.WaterOf(region);
            UUID[] textures = region.Number == 0x01
                ? new[] { DefaultTextures.Grass, DefaultTextures.Cobbles, DefaultTextures.GraniteBlock, DefaultTextures.Bricks }
                : new[] { Halcyon.Framework.RegionSettings.DEFAULT_TERRAIN_TEXTURE_1, Halcyon.Framework.RegionSettings.DEFAULT_TERRAIN_TEXTURE_2, Halcyon.Framework.RegionSettings.DEFAULT_TERRAIN_TEXTURE_3, Halcyon.Framework.RegionSettings.DEFAULT_TERRAIN_TEXTURE_4 };

            // A settings entry only where the lab region differs from a new region (its water height or its terrain textures).
            bool settings = water != LabTerrain.DefaultWater || region.Number == 0x01;
            BuiltRegion archive = lab.Builder.FinishLab(region.ArchiveName, "lab-" + region.Hex, lab.Heights, settings ? new LabSettings(water, textures) : null, materials, LabEnvironments.EntryXml(region.Number), overrides, patched);
            return new LabBuilt { Region = region, Archive = archive, Records = lab.Records, NotedAssets = lab.NotedAssets, Heights = lab.Heights, Water = water, TerrainTextures = textures, TerrainPatchSamples = patched };
        }
    }
}
