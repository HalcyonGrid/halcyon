using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>One object of <c>captured/</c>, as the builder made it: the file it came from and the object.</summary>
    public sealed record CapturedObject(string Key, string File, SceneObjectGroup Group);

    /// <summary>
    /// What was built by hand in the developer grid and is now part of the seed (<c>deploy/compose/seed/captured/</c>, its README says how it was taken): objects in the object XML a region writes, the
    /// assets they need that are not default assets of the grid (scripts and meshes), and terrain patches (<c>terrain.csv</c>: the samples that differ from the builder's own ground). The objects are
    /// recreated exactly (positions, rotations, shapes, faces, inventories); only their identifiers and dates are the seed's own: every part and item identifier is made from the file and the link number,
    /// every carried asset has an identifier made from its bytes, and every part and item has the seed's creation date. The owners stay as captured (the two test accounts).
    /// </summary>
    public static class Captured
    {
        /// <summary>The folder under the content directory.</summary>
        public const string Folder = "captured";

        /// <summary>The manifest feature of a captured object.</summary>
        public const string Feature = "captured/hand-made";

        private static string Dir(ContentFiles content, string key) { return Path.Combine(content.Directory, Folder, key); }

        /// <summary>The carried assets: each file of <c>captured/assets</c> by the identifier it had in the developer grid, with its new identifier and type.</summary>
        public static IReadOnlyDictionary<UUID, SeedAsset> Assets(ContentFiles content)
        {
            Dictionary<UUID, SeedAsset> assets = new Dictionary<UUID, SeedAsset>();
            string dir = Path.Combine(content.Directory, Folder, "assets");
            if (!Directory.Exists(dir))
                return assets;
            foreach (string file in Directory.GetFiles(dir).OrderBy(f => f, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(file);
                int cut = name.IndexOf('_');
                UUID old = new UUID(name.Substring(0, cut));
                string extension = name.Substring(cut);
                sbyte type = ArchiveConstants.EXTENSION_TO_ASSET_TYPE[extension];
                byte[] data = File.ReadAllBytes(file);
                UUID id = SeedIds.ForContent("captured/asset" + extension, data);
                assets[old] = new SeedAsset(id, (AssetType)type, data);
            }
            return assets;
        }

        /// <summary>The object files of one capture, in order (<c>NNN-name.xml</c>).</summary>
        public static IReadOnlyList<string> Files(ContentFiles content, string key)
        {
            string dir = Path.Combine(Dir(content, key), "objects");
            return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.xml").Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal).ToArray() : Array.Empty<string>();
        }

        /// <summary>Adds the captured objects of <paramref name="key"/> to the region, with the assets they carry.</summary>
        public static IReadOnlyList<CapturedObject> Add(RegionBuilder builder, string key)
        {
            IReadOnlyDictionary<UUID, SeedAsset> assets = Assets(builder.Content);
            List<CapturedObject> added = new List<CapturedObject>();
            foreach (string file in Files(builder.Content, key))
            {
                string xml = File.ReadAllText(Path.Combine(Dir(builder.Content, key), "objects", file), Encoding.UTF8);
                string stem = Path.GetFileNameWithoutExtension(file);

                // The identifiers of the parts and their items, as captured, and the seed's own for each.
                SceneObjectGroup first = SceneObjectSerializer.FromOriginalXmlFormat(xml);
                Dictionary<string, string> ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                SceneObjectPart[] parts = first.GetParts().OrderBy(p => p.IsRootPart() ? 0 : 1).ThenBy(p => p.LinkNum).ToArray();
                for (int i = 0; i < parts.Length; i++)
                {
                    string partKey = "captured/" + key + "/" + stem + "/part/" + i;
                    ids[parts[i].UUID.ToString()] = SeedIds.Named(partKey).ToString();
                    foreach (TaskInventoryItem item in parts[i].TaskInventory.Values.OrderBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.ItemID.ToString()))
                        ids[item.ItemID.ToString()] = SeedIds.Named(partKey + "/item/" + item.Name + "/" + ids.Count).ToString();
                }
                foreach (KeyValuePair<string, string> id in ids)
                    xml = xml.Replace(id.Key, id.Value, StringComparison.OrdinalIgnoreCase);

                SceneObjectGroup group = SceneObjectSerializer.FromOriginalXmlFormat(xml);
                foreach (SceneObjectPart part in group.GetParts())
                {
                    part.CreationDate = RegionBuilder.CreationDate;
                    part.Rezzed = DateTime.UnixEpoch.AddSeconds(RegionBuilder.CreationDate);
                    if (part.Shape.SculptTexture != UUID.Zero && assets.TryGetValue(part.Shape.SculptTexture, out SeedAsset sculpt))
                    {
                        part.Shape.SculptTexture = sculpt.Id;
                        builder.AddAsset(sculpt);
                    }
                    Primitive.TextureEntry textures = part.Shape.Textures;
                    bool changed = false;
                    foreach (Primitive.TextureEntryFace face in new[] { textures.DefaultTexture }.Concat(textures.FaceTextures).Where(f => f != null))
                        if (assets.TryGetValue(face.TextureID, out SeedAsset texture))
                        {
                            face.TextureID = texture.Id;
                            builder.AddAsset(texture);
                            changed = true;
                        }
                    if (changed)
                        part.Shape.Textures = textures;
                    foreach (TaskInventoryItem item in part.TaskInventory.Values)
                    {
                        item.CreationDate = (uint)RegionBuilder.CreationDate;
                        item.AcquiredDate = (uint)RegionBuilder.CreationDate;
                        if (assets.TryGetValue(item.AssetID, out SeedAsset carried))
                        {
                            item.AssetID = carried.Id;
                            builder.AddAsset(carried);
                        }
                    }
                }
                builder.AddGroup(group);
                CapturedObject captured = new CapturedObject(key, Folder + "/" + key + "/objects/" + file, group);
                builder.NoteCaptured(captured);
                added.Add(captured);
            }
            return added;
        }

        /// <summary>The manifest entries of captured objects: the file, the archive's identifier, name, position, rotation, parts and the assets the archive carries for it.</summary>
        public static object[] Manifest(IEnumerable<CapturedObject> captured)
        {
            return captured.Select(c => (object)new
            {
                source = c.File,
                archiveId = c.Group.RootPart.UUID.ToString(),
                name = c.Group.RootPart.Name,
                position = LabManifest.V(c.Group.RootPart.GroupPosition),
                rotation = new[] { Math.Round(c.Group.RootPart.RotationOffset.X, 4), Math.Round(c.Group.RootPart.RotationOffset.Y, 4), Math.Round(c.Group.RootPart.RotationOffset.Z, 4), Math.Round(c.Group.RootPart.RotationOffset.W, 4) },
                parts = c.Group.GetParts().Count,
                owner = c.Group.RootPart.OwnerID.ToString(),
                physical = (c.Group.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0,
                meshes = c.Group.GetParts().Where(p => p.Shape.SculptEntry && p.Shape.SculptType == (byte)SculptType.Mesh).Select(p => p.Shape.SculptTexture.ToString()).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                scripts = c.Group.GetParts().SelectMany(p => p.TaskInventory.Values).Where(i => i.Type == (int)AssetType.LSLText).Select(i => i.Name + " " + i.AssetID).OrderBy(s => s, StringComparer.Ordinal).ToArray(),
            }).ToArray();
        }

        /// <summary>The terrain patch of <paramref name="key"/>: (x, y, height) for each sample that differs from the builder's ground; none when there is no patch.</summary>
        public static IReadOnlyList<(int X, int Y, float Height)> TerrainPatch(ContentFiles content, string key)
        {
            string path = Path.Combine(Dir(content, key), "terrain.csv");
            List<(int, int, float)> samples = new List<(int, int, float)>();
            if (!File.Exists(path))
                return samples;
            foreach (string line in File.ReadAllLines(path))
            {
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string[] f = line.Split(',');
                samples.Add((int.Parse(f[0], CultureInfo.InvariantCulture), int.Parse(f[1], CultureInfo.InvariantCulture), float.Parse(f[2], CultureInfo.InvariantCulture)));
            }
            return samples;
        }

        /// <summary>Writes the terrain patch of <paramref name="key"/> over <paramref name="heights"/>; the number of samples written.</summary>
        public static int ApplyTerrain(ContentFiles content, string key, float[,] heights)
        {
            int count = 0;
            foreach ((int x, int y, float height) in TerrainPatch(content, key))
            {
                heights[x, y] = height;
                count++;
            }
            return count;
        }
    }
}
