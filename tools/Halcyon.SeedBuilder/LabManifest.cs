using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// <c>maplab-manifest.json</c> (brief 107, decision 6): the lab as facts about the world, per region: its identity and place, its water, its land, its counts, and for each feature the objects that realise it with their
    /// identifiers, positions, sizes and the regions they reach. It says nothing about what any program should do with them. Everything about an object is read from the object, so the manifest and the archive agree.
    /// </summary>
    public static class LabManifest
    {
        /// <summary>The seam deltas: samples within <see cref="ZeroDelta"/> m of 0, within <see cref="StepTolerance"/> m of <see cref="LabTerrain.SeamStep"/> and at least <see cref="CliffDelta"/> m.</summary>
        public const double ZeroDelta = 0.1, StepTolerance = 0.5, CliffDelta = 100.0;

        private static readonly JsonSerializerOptions s_options = new JsonSerializerOptions { WriteIndented = true };

        private static double R(double value) { return Math.Round(value, 3); }

        public static double[] V(Vector3 v) { return new[] { R(v.X), R(v.Y), R(v.Z) }; }

        public static void Write(string path, IReadOnlyList<LabBuilt> built)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            File.WriteAllText(path, Json(built) + "\n");
        }

        public static string Json(IReadOnlyList<LabBuilt> built)
        {
            object document = new
            {
                format = 1,
                owner = SeedIds.TestAccount.ToString(),
                regionSizeMetres = LabTerrain.Size,
                regions = built.Select(Region).ToArray(),
                seams = Seams(built).ToArray(),
            };
            return JsonSerializer.Serialize(document, s_options);
        }

        private static object Region(LabBuilt b)
        {
            LabRegion r = b.Region;
            float[,] h = b.Heights;
            double lowest = double.MaxValue, highest = double.MinValue;
            foreach (float v in h)
            {
                lowest = Math.Min(lowest, v);
                highest = Math.Max(highest, v);
            }

            Dictionary<string, string> neighbours = new Dictionary<string, string>();
            foreach (LabSide side in LabSides.All)
            {
                LabRegion n = LabWorld.Neighbour(r, side);
                if (n != null)
                    neighbours[side.ToString().ToLowerInvariant()] = n.Hex;
            }

            int plants = b.Archive.Objects.Count(LabPlants.IsPlant);
            return new
            {
                number = r.Hex,
                name = r.Name,
                uuid = r.Id.ToString(),
                archive = r.ArchiveName,
                service = r.Service,
                httpPort = r.HttpPort,
                adminPort = r.AdminPort,
                cell = new { x = r.CellX, y = r.CellY },
                group = r.Group == LabGroup.Block ? "block" : "isolated",
                purpose = r.Purpose,
                sizeMetres = LabTerrain.Size,
                neighbours,
                waterHeight = b.Water,
                terrain = new
                {
                    lowest = R(lowest),
                    highest = R(highest),
                    textures = b.TerrainTextures.Select(t => t.ToString()).ToArray(),
                    materials = b.Archive.TerrainMaterials?.Select(t => t.ToString()).ToArray(),
                    overrides = b.Archive.TerrainMaterialOverrides.Select(o => new
                    {
                        slot = o.Face + 1,
                        face = o.Face,
                        scale = o.BaseColorTransform?.Scale,
                        rotationDegrees = o.BaseColorTransform?.Rotation is float r ? Math.Round(r * 180.0 / Math.PI, 3) : (double?)null,
                        on = "base colour, normal, metallic-roughness and emissive transforms alike",
                    }).ToArray(),
                    capturedPatchSamples = b.TerrainPatchSamples,
                },
                environment = LabEnvironments.Summary(r.Number),
                parcels = LabLand.Has(r.Number) ? "see land: the parcels of the region's land file (an archive carries none)" : "one parcel over the whole region: an archive carries no parcels (the loader neither reads nor writes land data)",
                land = LabLand.Summary(r.Number),
                counts = new { objects = b.Archive.Objects.Count, prims = b.Archive.PrimCount, plants, assets = b.Archive.Assets.Count, cited = b.Records.Count },
                generatedAssets = b.NotedAssets.Select(a => new { name = a.Name, id = a.Id.ToString(), kind = a.Kind, width = a.Width, height = a.Height, bytes = a.Bytes }).ToArray(),
                features = b.Records.GroupBy(c => c.Feature).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new
                {
                    feature = g.Key,
                    count = g.Count(),
                    objects = g.Select(c => Object(r, c)).OrderBy(o => o["name"].ToString(), StringComparer.Ordinal).ThenBy(o => o["archiveId"].ToString(), StringComparer.Ordinal).ToArray(),
                }).ToArray(),
            };
        }

        private static Dictionary<string, object> Object(LabRegion owner, LabRecord record)
        {
            SceneObjectGroup group = record.Group;
            Dictionary<string, object> o = new Dictionary<string, object>
            {
                ["archiveId"] = group.RootPart.UUID.ToString(),
                ["name"] = group.RootPart.Name,
                ["position"] = V(group.RootPart.GroupPosition),
                ["size"] = V(group.RootPart.Scale),
                ["parts"] = group.GetParts().Count,
            };

            if (record.Crossing)
            {
                o["owner"] = owner.Hex;
                o["reaches"] = LabGeometry.Reaches(owner, group).Select(r => r.Hex).ToArray();
                o["beyondEdge"] = LabGeometry.BeyondEdge(owner, group).Select(s => s.ToString().ToLowerInvariant()).ToArray();
            }

            foreach (KeyValuePair<string, object> fact in record.Facts)
                o[fact.Key] = fact.Value;
            return o;
        }

        /// <summary>The seams of the block: for each pair of regions that share a boundary, how the samples either side of it differ.</summary>
        private static IEnumerable<object> Seams(IReadOnlyList<LabBuilt> built)
        {
            foreach (LabBuilt a in built.Where(b => b.Region.Group == LabGroup.Block).OrderBy(b => b.Region.Number))
                foreach (LabSide side in new[] { LabSide.East, LabSide.North })
                {
                    LabRegion other = LabWorld.Neighbour(a.Region, side);
                    LabBuilt b = other == null ? null : built.FirstOrDefault(x => x.Region == other);
                    if (b == null)
                        continue;

                    int zero = 0, step = 0, cliff = 0;
                    double largest = 0;
                    foreach (double delta in SeamDeltas(a.Heights, b.Heights, side))
                    {
                        double d = Math.Abs(delta);
                        largest = Math.Max(largest, d);
                        if (d <= ZeroDelta) zero++;
                        else if (Math.Abs(d - LabTerrain.SeamStep) <= StepTolerance) step++;
                        else if (d >= CliffDelta) cliff++;
                    }

                    yield return new
                    {
                        between = new[] { a.Region.Hex, b.Region.Hex },
                        axis = side == LabSide.East ? "west-east" : "south-north",
                        raised = LabTerrain.IsRaised(a.Region, side) ? a.Region.Hex : b.Region.Hex,
                        samples = LabTerrain.Size,
                        zeroDeltaSamples = zero,
                        stepDeltaSamples = step,
                        cliffDeltaSamples = cliff,
                        largestDelta = R(largest),
                        waterHeights = new[] { a.Water, b.Water },
                    };
                }
        }

        /// <summary>The height differences along a boundary: the east (or north) edge samples of <paramref name="first"/> against the west (or south) edge samples of <paramref name="second"/>.</summary>
        public static IEnumerable<double> SeamDeltas(float[,] first, float[,] second, LabSide side)
        {
            for (int t = 0; t < LabTerrain.Size; t++)
                yield return side == LabSide.East ? second[0, t] - first[LabTerrain.Size - 1, t] : second[t, 0] - first[t, LabTerrain.Size - 1];
        }
    }
}
