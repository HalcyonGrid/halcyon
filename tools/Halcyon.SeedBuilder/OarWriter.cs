using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Halcyon.Framework;
using Halcyon.Framework.Serialization;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// Writes a built region as a region archive in the format <c>load oar</c> reads: <c>archive.xml</c>, <c>terrains/NAME.r32</c>, <c>assets/ID_TYPE.ext</c> and <c>objects/NAME_X-Y-Z__ID.xml</c>, in a tar
    /// compressed with gzip, by the same writer and serializer the simulator saves archives with (it reads nothing back that it did not write). There are no region settings in it (the world keeps the
    /// region's own), and no parcels (an archive cannot carry them). The file is written whole or not at all (a temporary file renamed over it).
    /// </summary>
    public static class OarWriter
    {
        /// <summary>The name of the terrain entry, <c>terrains/NAME.r32</c>: little-endian single-precision heights, one row after another from y = 0, x from 0 in each.</summary>
        public static string TerrainEntryName(BuiltRegion region)
        {
            return ArchiveConstants.TERRAINS_PATH + (region.EntryName ?? region.Name) + ".r32";
        }

        public static void Write(string path, BuiltRegion region)
        {
            string full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            string temporary = AtomicFile.TemporaryPathFor(full);

            try
            {
                using (FileStream file = new FileStream(temporary, FileMode.CreateNew))
                using (GZipStream gzip = new GZipStream(file, CompressionLevel.Optimal))
                {
                    TarArchiveWriter tar = new TarArchiveWriter(gzip);
                    tar.WriteFile(ArchiveConstants.CONTROL_FILE_PATH, Encoding.ASCII.GetBytes(ControlFile(region)));
                    if (region.Settings != null)
                        tar.WriteFile(ArchiveConstants.SETTINGS_PATH + (region.EntryName ?? region.Name) + ".xml", Encoding.UTF8.GetBytes(Settings(region.Settings)));
                    if (region.EnvironmentXml != null)
                        tar.WriteFile(ArchiveConstants.ENVIRONMENT_PATH + (region.EntryName ?? region.Name) + ".xml", Encoding.UTF8.GetBytes(region.EnvironmentXml));
                    if (region.TerrainMaterials != null)
                        tar.WriteFile(ArchiveConstants.TERRAIN_MATERIALS_PATH + (region.EntryName ?? region.Name) + ".xml", Encoding.UTF8.GetBytes(Halcyon.Region.CoreModules.World.Archiver.TerrainMaterialArchive.Write(region.TerrainMaterials, new System.Collections.Generic.List<Halcyon.Framework.Materials.GltfOverride>())));
                    tar.WriteFile(TerrainEntryName(region), Terrain(region.Heights));

                    foreach (SeedAsset asset in region.Assets)
                        tar.WriteFile(ArchiveConstants.ASSETS_PATH + asset.Id + ArchiveConstants.ASSET_TYPE_TO_EXTENSION[(sbyte)asset.Type], asset.Data);

                    foreach (SceneObjectGroup group in region.Objects)
                    {
                        Vector3 position = group.AbsolutePosition;
                        // The tar header holds ASCII, so a name with other characters is shown with question marks in the entry name; the name in the object is what counts.
                        string entry = string.Format(CultureInfo.InvariantCulture, "{0}{1}_{2:000}-{3:000}-{4:000}__{5}.xml",
                            ArchiveConstants.OBJECTS_PATH, EntrySafe(group.Name), Math.Round(position.X), Math.Round(position.Y), Math.Round(position.Z), group.UUID);
                        string xml = SceneObjectSerializer.ToOriginalXmlFormat(group, false);
                        tar.WriteFile(entry, new UTF8Encoding(false).GetBytes(xml));
                    }

                    tar.Close(); // closes the stream
                }

                AtomicFile.Publish(temporary, full, true);
            }
            catch
            {
                AtomicFile.Discard(temporary);
                throw;
            }
        }

        private static string EntrySafe(string name)
        {
            return name.Replace('/', '_').Replace('\\', '_');
        }

        // The settings of a new region with the water height and the terrain textures of the lab region: what the load copies is every field of the entry, so the rest are a new region's own.
        private static string Settings(LabSettings settings)
        {
            Halcyon.Framework.RegionSettings regionSettings = new Halcyon.Framework.RegionSettings
            {
                WaterHeight = settings.WaterHeight,
                TerrainTexture1 = settings.TerrainTextures[0],
                TerrainTexture2 = settings.TerrainTextures[1],
                TerrainTexture3 = settings.TerrainTextures[2],
                TerrainTexture4 = settings.TerrainTextures[3],
            };
            return Halcyon.Framework.Serialization.External.RegionSettingsSerializer.Serialize(regionSettings);
        }

        private static byte[] Terrain(float[,] heights)
        {
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                for (int y = 0; y < TerrainModel.Size; y++)
                    for (int x = 0; x < TerrainModel.Size; x++)
                        writer.Write(heights[x, y]);
                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>The control file, as the simulator writes it (version 0.8).</summary>
        private static string ControlFile(BuiltRegion region)
        {
            using (StringWriter text = new StringWriter(CultureInfo.InvariantCulture))
            {
                using (XmlTextWriter xml = new XmlTextWriter(text) { Formatting = Formatting.Indented })
                {
                    xml.WriteStartDocument();
                    xml.WriteStartElement("archive");
                    xml.WriteAttributeString("major_version", "0");
                    xml.WriteAttributeString("minor_version", "8");
                    xml.WriteStartElement("creation_info");
                    // A fixed time: the same sources give the same archive.
                    xml.WriteElementString("datetime", RegionBuilder.CreationDate.ToString(CultureInfo.InvariantCulture));
                    xml.WriteElementString("id", SeedIds.Named("archive/" + region.Name).ToString());
                    xml.WriteEndElement();
                    xml.WriteElementString("assets_included", region.Assets.Count > 0 ? "True" : "False");
                    xml.WriteStartElement("region_info");
                    xml.WriteElementString("is_megaregion", "False");
                    xml.WriteElementString("size_in_meters", TerrainModel.Size + "," + TerrainModel.Size);
                    xml.WriteEndElement();
                    xml.WriteEndElement();
                    xml.Flush();
                }
                return text.ToString();
            }
        }
    }
}
