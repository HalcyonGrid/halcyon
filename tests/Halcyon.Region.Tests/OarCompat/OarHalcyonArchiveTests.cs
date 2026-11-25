using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.Region.Tests.OarCompat
{
    /// <summary>
    /// Brief 86 item 5: an archive made by Halcyon 0.9 (archive format 0.2: terrain and settings only) loaded into an in-process scene, and what the load applied. Report only. Explicit: the archive is
    /// outside the repository (<see cref="OarTestData.Variable"/>).
    /// </summary>
    [TestFixture]
    [Explicit("Reads a real archive from the folder named by HALCYON_TEST_DATA")]
    [Category("OarCompat")]
    public class OarHalcyonArchiveTests
    {
        [Test]
        public void LoadTheHalcyonNineArchive()
        {
            string path = OarTestData.PathOf(OarTestData.HalcyonArchive);
            using OarScene scene = new OarScene(1000, 1000);
            RegionSettings s = scene.Scene.RegionInfo.RegionSettings;
            // The region starts with values that are not the archive's, so that a field the load applies shows as changed.
            s.WaterHeight = 33; s.AgentLimit = 7; s.ObjectBonus = 3; s.FixedSun = true; s.UseEstateSun = false; s.AllowDamage = false; s.BlockFly = true; s.DisableScripts = true;
            s.TerrainRaiseLimit = 5; s.TerrainLowerLimit = -5; s.Elevation1SW = 1; s.Elevation2NE = 2; s.Maturity = 2;
            s.TerrainTexture1 = LibreMetaverse.UUID.Random();
            string before = Describe(scene.Scene, s);
            ArchiveLoadResult result = null;
            Exception failure = null;
            Stopwatch clock = Stopwatch.StartNew();
            using (LogCapture log = new LogCapture())
            {
                try
                {
                    result = scene.Archiver.LoadArchive(path, false, false, null, CancellationToken.None, () => true, null, ArchiveLimits.Default);
                }
                catch (Exception e)
                {
                    failure = e;
                }
                clock.Stop();
                OarTestData.Say("load: " + clock.Elapsed.TotalMilliseconds.ToString("F0") + " ms; result " + (result != null ? result.ToString() : "threw " + failure.GetType().Name));
                OarLoadTests.SayLog(log);
                foreach (log4net.Core.LoggingEvent e in log.Events.Where(e => e.LoggerName.EndsWith("ArchiveReadRequest", StringComparison.Ordinal)))
                    OarTestData.Say("  archiver " + e.Level.Name + ": " + OarLoadTests.Normalize(e.RenderedMessage));
            }
            // What the archive itself holds: entries by folder, the control file's version, the settings values (numbers, booleans and ids only).
            using (Stream gz = new System.IO.Compression.GZipStream(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), System.IO.Compression.CompressionMode.Decompress))
            {
                Halcyon.Framework.Serialization.TarArchiveReader tar = new Halcyon.Framework.Serialization.TarArchiveReader(gz);
                string name;
                Halcyon.Framework.Serialization.TarArchiveReader.TarEntryType type;
                byte[] data;
                while ((data = tar.ReadEntry(out name, out type)) != null)
                {
                    if (type == Halcyon.Framework.Serialization.TarArchiveReader.TarEntryType.TYPE_DIRECTORY)
                        continue;
                    string folder = name.Contains('/') ? name.Substring(0, name.IndexOf('/') + 1) : name;
                    OarTestData.Say("archive entry in " + folder + ": " + data.Length + " bytes");
                    if (folder == "archive.xml" || folder == "settings/")
                    {
                        System.Xml.XmlDocument doc = new System.Xml.XmlDocument { XmlResolver = null };
                        doc.LoadXml(System.Text.Encoding.UTF8.GetString(data));
                        foreach (System.Xml.XmlAttribute a in doc.DocumentElement.Attributes)
                            OarTestData.Say("    attribute " + a.Name + " = " + a.Value);
                        foreach (System.Xml.XmlNode n in doc.SelectNodes("//*[not(*)]"))
                            if (System.Text.RegularExpressions.Regex.IsMatch(n.InnerText, @"^(-?[0-9]+(\.[0-9]+)?|True|False|true|false|[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12})$"))
                                OarTestData.Say("    " + n.LocalName + " = " + n.InnerText);
                    }
                }
            }
            OarTestData.Say("before: " + before);
            OarTestData.Say("after:  " + Describe(scene.Scene, s));
            OarTestData.Say("objects " + scene.Groups().Count);
            Assert.That(failure, Is.Null);
        }

        private static string Describe(Scene scene, RegionSettings s)
        {
            ITerrainChannel t = scene.Heightmap;
            double min = double.MaxValue, max = double.MinValue;
            for (int x = 0; x < t.Width; x++)
                for (int y = 0; y < t.Height; y++)
                {
                    min = Math.Min(min, t[x, y]);
                    max = Math.Max(max, t[x, y]);
                }
            return "terrain " + t.Width + "x" + t.Height + " range " + min.ToString("F2") + ".." + max.ToString("F2") + "; water " + s.WaterHeight + "; agent limit " + s.AgentLimit + "; object bonus " + s.ObjectBonus
                + "; fixed sun " + s.FixedSun + "; use estate sun " + s.UseEstateSun + "; terrain limits " + s.TerrainLowerLimit + ".." + s.TerrainRaiseLimit + "; maturity " + s.Maturity
                + "; elevations 1 " + s.Elevation1NW + "/" + s.Elevation1NE + "/" + s.Elevation1SW + "/" + s.Elevation1SE + " 2 " + s.Elevation2NW + "/" + s.Elevation2NE + "/" + s.Elevation2SW + "/" + s.Elevation2SE
                + "; textures " + s.TerrainTexture1 + " " + s.TerrainTexture2 + " " + s.TerrainTexture3 + " " + s.TerrainTexture4
                + "; flags damage " + s.AllowDamage + " fly-block " + s.BlockFly + " terraform-block " + s.BlockTerraform + " physics-off " + s.DisablePhysics + " scripts-off " + s.DisableScripts + " collisions-off " + s.DisableCollisions
                + " push-restrict " + s.RestrictPushing + " land join/divide " + s.AllowLandJoinDivide + " resell " + s.AllowLandResell + " search-block " + s.BlockShowInSearch;
        }
    }
}
