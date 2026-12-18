using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>What was built by hand in the developer grid and is part of the seed (<c>deploy/compose/seed/captured/</c>, <see cref="Captured"/>).</summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class CapturedTests
    {
        private static readonly UUID TestAccount = new UUID("5d8a2c10-0000-4000-8000-000000ac0001");
        private static readonly UUID TestFriend = new UUID("5d8a2c10-0000-4000-8000-000000ac0002");

        private static string s_root;
        private static ContentFiles s_content;
        private static BuiltRegion[] s_world;
        private static LabBuilt[] s_lab;

        [OneTimeSetUp]
        public void Build()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            s_root = directory.FullName;
            s_content = new ContentFiles(Path.Combine(s_root, "deploy", "compose", "seed"));
            s_world = SeedWorld.Build(s_content);
            s_lab = LabBuild.Build(s_content);
        }

        // Every region with a capture, its key (the folder under captured/), and what it was built into.
        private static IEnumerable<(string Key, BuiltRegion Region, float[,] Designed)> Regions()
        {
            yield return ("region-a", s_world[0], TerrainModel.Heights(s_world[0].Column));
            yield return ("region-b", s_world[1], TerrainModel.Heights(s_world[1].Column));
            foreach (LabBuilt lab in s_lab)
                yield return ("lab-" + lab.Region.Hex, lab.Archive, LabTerrain.Heights(lab.Region));
        }

        [Test]
        public void EveryCapturedFileIsOneObjectOfItsRegionAndTheCountsAreTheOnesTaken()
        {
            Dictionary<string, (int Objects, int Prims)> expected = new Dictionary<string, (int, int)>
            {
                ["region-a"] = (12, 13), ["region-b"] = (13, 13), ["lab-02"] = (3, 3), ["lab-03"] = (11, 33), ["lab-06"] = (1, 1), ["lab-0b"] = (1, 1),
            };
            foreach ((string key, BuiltRegion region, _) in Regions())
            {
                IReadOnlyList<string> files = Captured.Files(s_content, key);
                Assert.That(region.Captured.Select(c => Path.GetFileName(c.File)), Is.EqualTo(files), key);
                Assert.That(region.Captured.All(c => region.Objects.Contains(c.Group)), Is.True, key);
                Assert.That(region.Seeded.Count + region.Captured.Count, Is.EqualTo(region.Objects.Count), key);
                (int objects, int prims) = expected.TryGetValue(key, out var e) ? e : (0, 0);
                Assert.That((region.Captured.Count, region.Captured.Sum(c => c.Group.GetParts().Count)), Is.EqualTo((objects, prims)), key);
            }
        }

        [Test]
        public void ACapturedObjectHasTheSeedsOwnIdentifiersTheSameOnEveryBuildAndNoneFromTheDeveloperGrid()
        {
            BuiltRegion[] again = SeedWorld.Build(s_content);
            LabBuilt[] labAgain = LabBuild.Build(s_content);
            HashSet<UUID> all = new HashSet<UUID>();
            foreach ((string key, BuiltRegion region, _) in Regions())
            {
                BuiltRegion other = key == "region-a" ? again[0] : key == "region-b" ? again[1] : labAgain.Single(l => "lab-" + l.Region.Hex == key).Archive;
                Assert.That(other.Captured.SelectMany(c => c.Group.GetParts()).Select(p => p.UUID), Is.EqualTo(region.Captured.SelectMany(c => c.Group.GetParts()).Select(p => p.UUID)), key);
                Assert.That(other.Captured.SelectMany(c => c.Group.GetParts()).SelectMany(p => p.TaskInventory.Values).Select(i => i.ItemID).OrderBy(i => i.ToString()),
                    Is.EqualTo(region.Captured.SelectMany(c => c.Group.GetParts()).SelectMany(p => p.TaskInventory.Values).Select(i => i.ItemID).OrderBy(i => i.ToString())), key);

                foreach (CapturedObject captured in region.Captured)
                {
                    string xml = File.ReadAllText(Path.Combine(s_content.Directory, captured.File));
                    HashSet<string> fileIds = Regex.Matches(xml, "<UUID><Guid>([0-9a-f-]{36})</Guid></UUID>").Select(m => m.Groups[1].Value).ToHashSet();
                    foreach (SceneObjectPart part in captured.Group.GetParts())
                    {
                        Assert.That(fileIds.Contains(part.UUID.ToString()), Is.False, captured.File + ": a part keeps its developer grid identifier");
                        Assert.That(all.Add(part.UUID), Is.True, captured.File + ": an identifier used twice");
                        Assert.That(part.CreationDate, Is.EqualTo(RegionBuilder.CreationDate), captured.File);
                        foreach (TaskInventoryItem item in part.TaskInventory.Values)
                        {
                            Assert.That(all.Add(item.ItemID), Is.True, captured.File + ": an item identifier used twice");
                            Assert.That(item.ParentPartID, Is.EqualTo(part.UUID), captured.File + "/" + item.Name);
                        }
                    }
                }
            }
        }

        [Test]
        public void CapturedObjectsKeepTheirTestAccountOwners()
        {
            foreach ((string key, BuiltRegion region, _) in Regions())
                foreach (SceneObjectPart part in region.Captured.SelectMany(c => c.Group.GetParts()))
                {
                    Assert.That(new[] { TestAccount, TestFriend }, Does.Contain(part.OwnerID), key + " " + part.Name);
                    Assert.That(part.CreatorID, Is.EqualTo(part.OwnerID), key + " " + part.Name);
                }
            Assert.That(s_lab.Single(l => l.Region.Number == 0x0b).Archive.Captured.Single().Group.OwnerID, Is.EqualTo(TestFriend), "the one Test Friend built");
        }

        [Test]
        public void EveryAssetACapturedObjectNeedsIsCarriedOrIsADefaultAssetOfTheGrid()
        {
            // The grid's own assets (bin/assets): a capture carries only what is not among them.
            string defaults = string.Join("\n", Directory.GetFiles(Path.Combine(s_root, "bin", "assets"), "*.xml", SearchOption.AllDirectories).Select(File.ReadAllText));
            foreach ((string key, BuiltRegion region, _) in Regions())
                foreach (SceneObjectPart part in region.Captured.SelectMany(c => c.Group.GetParts()))
                {
                    bool Known(UUID id) { return id == UUID.Zero || region.Assets.Any(a => a.Id == id) || DefaultTextures.Names.ContainsKey(id) || defaults.Contains(id.ToString(), StringComparison.Ordinal); }

                    Primitive.TextureEntry textures = part.Shape.Textures;
                    foreach (Primitive.TextureEntryFace face in new[] { textures.DefaultTexture }.Concat(textures.FaceTextures).Where(f => f != null))
                        Assert.That(Known(face.TextureID), Is.True, key + " " + part.Name + " uses texture " + face.TextureID);
                    if (part.Shape.SculptEntry)
                        Assert.That(Known(part.Shape.SculptTexture), Is.True, key + " " + part.Name + " sculpt or mesh " + part.Shape.SculptTexture);
                    foreach (TaskInventoryItem item in part.TaskInventory.Values)
                        Assert.That(region.Assets.Any(a => a.Id == item.AssetID) || defaults.Contains(item.AssetID.ToString(), StringComparison.Ordinal), Is.True, key + " " + part.Name + "/" + item.Name);
                }
        }

        [Test]
        public void TheArchivesLandIsTheBuildersWithTheCapturedPatchOverIt()
        {
            Dictionary<string, int> expected = new Dictionary<string, int> { ["region-a"] = 269, ["region-b"] = 0, ["lab-01"] = 2379, ["lab-02"] = 446 };
            foreach ((string key, BuiltRegion region, float[,] designed) in Regions())
            {
                Dictionary<(int, int), float> patch = Captured.TerrainPatch(s_content, key).ToDictionary(s => (s.X, s.Y), s => s.Height);
                Assert.That(patch.Count, Is.EqualTo(expected.TryGetValue(key, out int count) ? count : 0), key);
                Assert.That(region.TerrainPatchSamples, Is.EqualTo(patch.Count), key);
                for (int x = 0; x < 256; x++)
                    for (int y = 0; y < 256; y++)
                    {
                        float want = patch.TryGetValue((x, y), out float h) ? h : designed[x, y];
                        if (region.Heights[x, y] != want)
                            Assert.Fail(key + " " + x + "," + y + ": " + region.Heights[x, y] + ", not " + want);
                    }
            }
        }
    }
}
