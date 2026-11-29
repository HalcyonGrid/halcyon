using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Halcyon.Data;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>
    /// The map lab's land (handoff brief 107, stage 2b): the files <c>lab-07.land.json</c>, <c>lab-08.land.json</c> and <c>lab-06.land.json</c> that <c>[Startup] seed_land</c> applies: the parcel split of the two parcel regions with
    /// the environments of the block's, a parcel deeded to a group, the strip of 130 one-cell parcels, the switch (07 on, 08 off) and region 06's script override. The file's own checks are the start-up step's (<c>RegionLandSeederTests</c>
    /// and <c>MapLabLandApplyTests</c> apply these files to a region).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class MapLabLandTests
    {
        private static string s_output;
        private static LabBuilt[] s_lab;

        [OneTimeSetUp]
        public void Build()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            string content = Path.Combine(directory.FullName, "deploy", "compose", "seed");
            s_output = Path.Combine(Path.GetTempPath(), "halcyon-map-lab-land-" + Guid.NewGuid().ToString("N"));
            Program.Run(content, s_output);
            s_lab = LabBuild.Build(new ContentFiles(content));
        }

        [OneTimeTearDown]
        public void Remove()
        {
            if (s_output != null && Directory.Exists(s_output))
                Directory.Delete(s_output, true);
        }

        private static JsonElement File_(int number)
        {
            return JsonDocument.Parse(File.ReadAllText(Path.Combine(s_output, LabWorld.ByNumber(number).LandFileName))).RootElement.Clone();
        }

        private static JsonElement[] Parcels(int number) { return File_(number).GetProperty("parcels").EnumerateArray().ToArray(); }

        private static IEnumerable<(int X, int Y)> CellsOf(JsonElement parcel)
        {
            foreach (JsonElement r in parcel.GetProperty("cells").EnumerateArray())
            {
                int[] c = r.EnumerateArray().Select(e => e.GetInt32()).ToArray();
                for (int x = c[0]; x <= c[2]; x++)
                    for (int y = c[1]; y <= c[3]; y++)
                        yield return (x, y);
            }
        }

        private static string EnvName(JsonElement parcel)
        {
            if (!parcel.TryGetProperty("environment", out JsonElement env) || env.ValueKind == JsonValueKind.Null)
                return null;
            OSDMap map = (OSDMap)((OSDMap)OSDParser.DeserializeLLSDXml(env.GetString()))["environment"];
            return ((OSDMap)map["day_cycle"])["name"].AsString();
        }

        [Test]
        public void ThreeRegionsHaveALandFileAndTheOthersDoNot()
        {
            foreach (LabRegion region in LabWorld.Regions)
                Assert.That(File.Exists(Path.Combine(s_output, region.LandFileName)), Is.EqualTo(region.Number == 6 || region.Number == 7 || region.Number == 8), region.Name);
            Assert.That(LabWorld.ByNumber(7).LandFileName, Is.EqualTo("lab-07.land.json"));
        }

        [TestCase(7)]
        [TestCase(8)]
        public void EveryCellIsInExactlyOneParcelAndTheParcelsAreTheBriefsLayoutWithTheStrip(int number)
        {
            JsonElement[] parcels = Parcels(number);
            int[,] covered = new int[64, 64];
            foreach (JsonElement parcel in parcels)
                foreach ((int x, int y) in CellsOf(parcel))
                    covered[x, y]++;
            foreach (int c in covered)
                Assert.That(c, Is.EqualTo(1));

            Assert.That(parcels.Length, Is.EqualTo(6 + 130), "four quadrants' parcels, the 5 by 5 parcel, the stripe and the strip of 130");
            JsonElement By(string name) { return parcels.Single(p => p.GetProperty("name").GetString() == name); }
            Assert.That(CellsOf(By("Map Lab NW")).Count(), Is.EqualTo(32 * 32));
            Assert.That(CellsOf(By("Map Lab NE")).Count(), Is.EqualTo(32 * 32));
            Assert.That(CellsOf(By("Map Lab SE script-override parcel")).Count(), Is.EqualTo(25), "5 by 5 cells");
            Assert.That(CellsOf(By("Map Lab SE murky stripe")).All(c => c.Y == 31), Is.True, "along the north edge of the SE quadrant");
            Assert.That(CellsOf(By("Map Lab SE murky stripe")).Count(), Is.EqualTo(32), "one cell wide");
            Assert.That(parcels.Count(p => p.GetProperty("name").GetString().StartsWith("Map Lab strip ", StringComparison.Ordinal)), Is.EqualTo(130));
            Assert.That(parcels.Where(p => p.GetProperty("name").GetString().StartsWith("Map Lab strip ", StringComparison.Ordinal)).All(p => CellsOf(p).Count() == 1), Is.True);
        }

        [TestCase(7)]
        [TestCase(8)]
        public void TheQuadrantsCarryTheNightFogAndDuskCyclesAndTheSouthEastHasNoneOfItsOwn(int number)
        {
            JsonElement[] parcels = Parcels(number);
            string Env(string name) => EnvName(parcels.Single(p => p.GetProperty("name").GetString() == name));
            Assert.That(Env("Map Lab NW"), Is.EqualTo(LabEnvironments.DayCycle(4)["name"].AsString()));
            Assert.That(Env("Map Lab NE"), Is.EqualTo(LabEnvironments.DayCycle(5)["name"].AsString()));
            Assert.That(Env("Map Lab SW"), Is.EqualTo(LabEnvironments.DayCycle(6)["name"].AsString()));
            Assert.That(Env("Map Lab SE"), Is.Null, "the SE quadrant has no environment of its own");
            Assert.That(Env("Map Lab SE script-override parcel"), Is.Null, "an override-only parcel cannot exist (no day to layer on): it has none, and shows the region's");
            Assert.That(Env("Map Lab SE murky stripe"), Is.Not.Null);
            JsonElement stripe = parcels.Single(p => p.GetProperty("name").GetString() == "Map Lab SE murky stripe");
            OSDMap day = (OSDMap)((OSDMap)((OSDMap)OSDParser.DeserializeLLSDXml(stripe.GetProperty("environment").GetString()))["environment"])["day_cycle"];
            Assert.That(LabEnvironments.WaterOf(day)["water_fog_density"].AsReal(), Is.GreaterThan(DefaultEnvironments.CalmWater()["water_fog_density"].AsReal()), "murky water");
            Assert.That(parcels.Where(p => p.GetProperty("name").GetString().StartsWith("Map Lab strip ", StringComparison.Ordinal)).All(p => EnvName(p) != null), Is.True, "each strip parcel has a tiny environment of its own");
        }

        [TestCase(7)]
        [TestCase(8)]
        public void OwnersAreTheTestAccountAndOneParcelIsDeededToTheTestGroup(int number)
        {
            JsonElement[] parcels = Parcels(number);
            string account = SeedIds.TestAccount.ToString();
            string group = TestGridData.GroupId(SeedIds.TestAccount).ToString();
            JsonElement[] deeded = parcels.Where(p => p.TryGetProperty("groupOwned", out JsonElement g) && g.GetBoolean()).ToArray();
            Assert.That(deeded, Has.Length.EqualTo(1));
            Assert.That(deeded[0].GetProperty("ownerId").GetString(), Is.EqualTo(group));
            Assert.That(parcels.Except(deeded).Select(p => p.GetProperty("ownerId").GetString()), Has.All.EqualTo(account));
            Assert.That(parcels.Select(p => p.GetProperty("id").GetString()), Is.Unique);
        }

        [Test]
        public void TheSwitchIsOnInRegion07AndOffInRegion08AndRegion08HasTheFogAsItsOwnEnvironment()
        {
            Assert.That(File_(7).GetProperty("allowParcelEnvironment").GetBoolean(), Is.True);
            Assert.That(File_(8).GetProperty("allowParcelEnvironment").GetBoolean(), Is.False);
            Assert.That(s_lab.Single(l => l.Region.Number == 8).Archive.EnvironmentXml, Is.Not.Null, "the region's fog is in its archive");
            Assert.That(s_lab.Single(l => l.Region.Number == 7).Archive.EnvironmentXml, Is.Null, "07 has the default region environment");
        }

        [Test]
        public void TheParcelLayoutsOf07And08AreTheSameAndOnlyTheIdsDifferByRegion()
        {
            JsonElement[] a = Parcels(7), b = Parcels(8);
            Assert.That(a.Select(p => p.GetProperty("name").GetString()), Is.EqualTo(b.Select(p => p.GetProperty("name").GetString())));
            Assert.That(a.Select(p => p.GetProperty("cells").GetRawText()), Is.EqualTo(b.Select(p => p.GetProperty("cells").GetRawText())));
            Assert.That(a.Select(p => p.GetProperty("id").GetString()).Intersect(b.Select(p => p.GetProperty("id").GetString())), Is.Empty, "a parcel's id is its region's");
        }

        [Test]
        public void RegionDuskHasAnOverrideOfRedWaterFogAndOneWholeRegionParcel()
        {
            JsonElement file = File_(6);
            JsonElement[] parcels = Parcels(6);
            Assert.That(parcels, Has.Length.EqualTo(1));
            Assert.That(CellsOf(parcels[0]).Count(), Is.EqualTo(4096));
            JsonElement rule = file.GetProperty("regionScriptOverrides").EnumerateArray().Single();
            Assert.That(rule.GetProperty("rule").GetString(), Is.EqualTo("WATER_FOG"));
            double[] colour = rule.GetProperty("args")[0].EnumerateArray().Select(e => e.GetDouble()).ToArray();
            Assert.That(colour[0], Is.GreaterThan(colour[1]).And.GreaterThan(colour[2]), "red");
            Assert.That(file.TryGetProperty("allowParcelEnvironment", out _), Is.False, "06's switch is left as it is");
        }

        [Test]
        public void ThePlantsOnTheParcelLinesStandBetweenParcelsThatDifferInTheirEnvironments()
        {
            foreach (int number in new[] { 7, 8 })
            {
                JsonElement[] parcels = Parcels(number);
                string[,] owner = new string[64, 64];
                foreach (JsonElement p in parcels)
                {
                    string env = EnvName(p) ?? "(region)";
                    // The strip parcels differ from each other and from everything else.
                    string key = p.GetProperty("name").GetString().StartsWith("Map Lab strip", StringComparison.Ordinal) ? p.GetProperty("id").GetString() : env;
                    foreach ((int x, int y) in CellsOf(p))
                        owner[x, y] = key;
                }

                LabBuilt lab = s_lab.Single(l => l.Region.Number == number);
                foreach (LabRecord plant in lab.Records.Where(r => r.Feature == LabPlants.ParcelBoundary))
                {
                    Vector3 at = plant.Group.RootPart.GroupPosition;
                    bool vertical = Math.Abs(at.X - 128f) < 0.001f;
                    string before = vertical ? owner[31, (int)at.Y / 4] : owner[(int)at.X / 4, 31];
                    string after = vertical ? owner[32, (int)at.Y / 4] : owner[(int)at.X / 4, 32];
                    Assert.That(before, Is.Not.EqualTo(after), number + " " + plant.Group.RootPart.Name);
                }
            }
        }

        [Test]
        public void TheLandFilesAreTheSameFromBuildToBuild()
        {
            string again = Path.Combine(Path.GetTempPath(), "halcyon-map-lab-land2-" + Guid.NewGuid().ToString("N"));
            try
            {
                DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
                while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                    directory = directory.Parent;
                Program.Run(Path.Combine(directory.FullName, "deploy", "compose", "seed"), again);
                foreach (int n in new[] { 6, 7, 8 })
                    Assert.That(File.ReadAllBytes(Path.Combine(again, LabWorld.ByNumber(n).LandFileName)), Is.EqualTo(File.ReadAllBytes(Path.Combine(s_output, LabWorld.ByNumber(n).LandFileName))));
            }
            finally
            {
                if (Directory.Exists(again)) Directory.Delete(again, true);
            }
        }

        [Test]
        public void TheManifestListsTheLandFilesParcelsAndSwitch()
        {
            JsonElement manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(s_output, LabWorld.ManifestName))).RootElement;
            JsonElement r7 = manifest.GetProperty("regions").EnumerateArray().Single(r => r.GetProperty("number").GetString() == "07");
            JsonElement land = r7.GetProperty("land");
            Assert.That(land.GetProperty("file").GetString(), Is.EqualTo("lab-07.land.json"));
            Assert.That(land.GetProperty("allowParcelEnvironment").GetBoolean(), Is.True);
            Assert.That(land.GetProperty("parcelCount").GetInt32(), Is.EqualTo(136));
            Assert.That(land.GetProperty("parcels").GetArrayLength(), Is.EqualTo(136));
            JsonElement first = land.GetProperty("parcels")[0];
            Assert.That(first.TryGetProperty("id", out _) && first.TryGetProperty("name", out _) && first.TryGetProperty("ownerId", out _) && first.TryGetProperty("cellCount", out _) && first.TryGetProperty("environment", out _), Is.True);
            JsonElement r04 = manifest.GetProperty("regions").EnumerateArray().Single(r => r.GetProperty("number").GetString() == "04");
            Assert.That(r04.TryGetProperty("land", out JsonElement none) && none.ValueKind != JsonValueKind.Null, Is.False, "a region with no land file has no land entry");
        }
    }
}
