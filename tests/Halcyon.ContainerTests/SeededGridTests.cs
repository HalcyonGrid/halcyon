using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The Compose test grid with its seed world (handoff brief 32; <c>mise run grid:up</c> does what the fixture does by hand: <c>HALCYON_SEED=1</c> and <c>HALCYON_SEED_DIR</c> at <c>artifacts/seed</c>, which
    /// <c>mise run seed:build</c> writes). When <c>up --wait</c> returns both regions hold the objects the build's manifest lists, owned by the test account; a restart does not load the archive again; and a region
    /// that has content and no marker is left as it is. One grid for the fixture, always taken down with its volumes.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class SeededGridTests
    {
        private static readonly TimeSpan UpTimeLimit = TimeSpan.FromMinutes(15);
        private const string TestAccount = "5d8a2c10-0000-4000-8000-000000ac0001";
        private const string RegionAId = "5d8a2c10-0000-4000-8000-0000000a0001";
        private const string RegionBId = "5d8a2c10-0000-4000-8000-0000000b0001";

        private string m_composeFile;
        private string m_project;
        private JsonElement m_manifest;
        private JsonElement m_labManifest;
        private readonly Dictionary<string, string> m_environment = new Dictionary<string, string>();

        [OneTimeSetUp]
        public void BringUpTheGridWithTheSeed()
        {
            string seed = Path.Combine(RepositoryRoot(), "artifacts", "seed");
            string manifest = Path.Combine(seed, "manifest.json");
            Assert.That(File.Exists(manifest), Is.True, "Not found: " + manifest + ". Run `mise run seed:build` first (`mise run test:containers` does).");
            m_manifest = JsonDocument.Parse(File.ReadAllText(manifest)).RootElement.Clone();
            string labManifest = Path.Combine(seed, "maplab-manifest.json");
            Assert.That(File.Exists(labManifest), Is.True, "Not found: " + labManifest + ". Run `mise run seed:build` first (`mise run test:containers` does).");
            m_labManifest = JsonDocument.Parse(File.ReadAllText(labManifest)).RootElement.Clone();

            m_composeFile = Path.Combine(RepositoryRoot(), "deploy", "compose", "compose.yaml");
            m_project = "halcyon-seed-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            // What deploy/compose/seed-switch.sh sets for the mise tasks.
            m_environment["HALCYON_SEED"] = "1";
            m_environment["HALCYON_SEED_DIR"] = seed;
            foreach (KeyValuePair<string, string> pair in m_environment)
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);

            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull");
            Assert.That(up.ExitCode, Is.EqualTo(0),
                "docker compose up --wait failed (are ports 8000, 8002, 8004, 9000 and 9001 free on 127.0.0.1, and are the images built with `mise run images:build`?)\n" + up.Output + "\n" + Logs());
        }

        [OneTimeTearDown]
        public void TakeDownTheGrid()
        {
            if (m_project != null)
                Compose(TimeSpan.FromMinutes(3), "down", "--volumes", "--remove-orphans");

            foreach (string name in m_environment.Keys)
                Environment.SetEnvironmentVariable(name, null);
        }

        private JsonElement Expected(string name)
        {
            return m_manifest.GetProperty("regions").EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);
        }

        private int Prims(string regionId)
        {
            return int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM prims WHERE RegionUUID = '" + regionId + "'").Trim());
        }

        private int PrimsWithoutPhysicalEdgeBoxes(string regionId)
        {
            return int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM prims WHERE RegionUUID = '" + regionId + "' AND Name NOT LIKE 'Edge physical %'").Trim());
        }

        [Test, Order(1)]
        public void BothRegionsHoldTheSeededObjectsOwnedAndCreatedByTheTestAccountWhenUpReturns()
        {
            Assert.That(m_manifest.GetProperty("owner").GetString(), Is.EqualTo(TestAccount));

            foreach ((string name, string id) in new[] { ("Test Region A", RegionAId), ("Test Region B", RegionBId) })
            {
                int prims = Expected(name).GetProperty("prims").GetInt32();
                Assert.That(prims, Is.GreaterThan(0), name);
                Assert.That(Prims(id), Is.EqualTo(prims), name + " does not hold the prims of its archive\n" + Logs("region-a") + Logs("region-b"));

                // Owner and creator of every prim: the test account, not the estate owner the archive's strangers would have become.
                string owners = Mysql("halcyon_rdb", "SELECT DISTINCT OwnerID, CreatorID FROM prims WHERE RegionUUID = '" + id + "'").Trim();
                Assert.That(owners, Is.EqualTo(TestAccount + "\t" + TestAccount), name);

            }

            // The Hello box's script is an inventory item of its prim, owned by the test account.
            Assert.That(Mysql("halcyon_rdb", "SELECT ownerID, assetType FROM primitems WHERE name = 'hello' AND primID IN (SELECT UUID FROM prims WHERE RegionUUID = '" + RegionAId + "')").Trim(), Is.EqualTo(TestAccount + "\t10"));

            // The estate of a new grid is the test account's.
            Assert.That(Mysql("halcyon", "SELECT EstateOwner FROM estate_settings").Trim().Split('\n'), Does.Contain(TestAccount), "the estate is not the test account's");
        }

        [Test, Order(1)]
        public void TheMapLabRegionsHoldTheirObjectsTheirTerrainAndTheirWaterHeightAndAreRegisteredAtTheirCells()
        {
            // The regions of the map lab (handoff brief 107, stage 1) are services of the grid, seeded like the two test regions: what the lab's manifest says of each is in the databases.
            JsonElement[] regions = m_labManifest.GetProperty("regions").EnumerateArray().ToArray();
            Assert.That(regions.Select(r => r.GetProperty("number").GetString()), Is.EquivalentTo(MapLab.Numbers));

            // The lab's physical edge boxes ("Edge physical <side>", feature edge-kit/physical-prim) are physical objects 1 m from a boundary, over a neighbour whose ground differs on purpose: they
            // cross it and come back for as long as the grid runs (the point of the item), and an object in a crossing is in neither region's database for a moment. So a region's count is exact for
            // everything else, and the physical edge boxes are counted together: each lab-wide, once, below (polled, since a crossing in progress is not a failure). A box may also be stored in a
            // neighbour of its home region, which is why they are left out of every region's count rather than counted per region.
            const string EdgePhysical = "Edge physical %";
            int edgePhysicalExpected = 0;
            foreach (JsonElement region in regions)
            {
                string id = region.GetProperty("uuid").GetString();
                string number = region.GetProperty("number").GetString();
                string who = "region-lab-" + number;
                int edgePhysical = region.GetProperty("features").EnumerateArray().Where(f => f.GetProperty("feature").GetString() == "edge-kit/physical-prim").Sum(f => f.GetProperty("count").GetInt32());
                edgePhysicalExpected += edgePhysical;
                int prims = region.GetProperty("counts").GetProperty("prims").GetInt32() - edgePhysical;
                int stored = int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM prims WHERE RegionUUID = '" + id + "' AND Name NOT LIKE '" + EdgePhysical + "'").Trim()); // one query: a box moving between two would be counted wrongly
                Assert.That(stored, Is.EqualTo(prims), who + " does not hold the prims of its archive (the physical edge boxes aside)\n" + Logs(who));
                if (prims > 0)
                {
                    // The test account's, and a captured object's (deploy/compose/seed/captured/) the owner and creator it had in the developer grid, one of the two test accounts.
                    string[] owners = new[] { TestAccount + "\t" + TestAccount }.Concat(region.GetProperty("features").EnumerateArray().Where(f => f.GetProperty("feature").GetString() == "captured/hand-made")
                        .SelectMany(f => f.GetProperty("objects").EnumerateArray()).Select(o => o.GetProperty("ownerAccount").GetString() + "\t" + o.GetProperty("creatorAccount").GetString())).Distinct().OrderBy(o => o, StringComparer.Ordinal).ToArray();
                    string[] storedOwners = Mysql("halcyon_rdb", "SELECT DISTINCT OwnerID, CreatorID FROM prims WHERE RegionUUID = '" + id + "'").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Trim()).OrderBy(o => o, StringComparer.Ordinal).ToArray();
                    Assert.That(storedOwners, Is.EqualTo(owners), who);
                }

                // The plants are stored as the simulator stores them: the shape table (primshapes, keyed by the prim's UUID) holds PCode 255, 111 (region 02's two samples only) or 95 and the species in State.
                int plants = region.GetProperty("counts").GetProperty("plants").GetInt32();
                string ofRegion = "UUID IN (SELECT UUID FROM prims WHERE RegionUUID = '" + id + "')";
                Assert.That(int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM primshapes WHERE PCode IN (255, 111, 95) AND " + ofRegion).Trim()), Is.EqualTo(plants), who + " plants");
                string[] species = Mysql("halcyon_rdb", "SELECT DISTINCT PCode, State FROM primshapes WHERE PCode IN (255, 111, 95) AND " + ofRegion).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Trim().Replace('\t', ',')).OrderBy(r => r, StringComparer.Ordinal).ToArray();
                string[] cited = region.GetProperty("features").EnumerateArray().SelectMany(f => f.GetProperty("objects").EnumerateArray())
                    .Where(o => o.TryGetProperty("pcode", out _) && o.TryGetProperty("state", out _)).Select(o => o.GetProperty("pcode").GetInt32() + "," + o.GetProperty("state").GetInt32()).Distinct().OrderBy(r => r, StringComparer.Ordinal).ToArray();
                Assert.That(species, Is.EqualTo(cited), who + ": the species (PCode and State) the manifest cites are the ones stored");

                Assert.That(int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM terrain WHERE RegionUUID = '" + id + "'").Trim()), Is.EqualTo(1), who + " has no stored terrain");
                Assert.That(double.Parse(Mysql("halcyon_rdb", "SELECT water_height FROM regionsettings WHERE regionUUID = '" + id + "'").Trim(), System.Globalization.CultureInfo.InvariantCulture),
                    Is.EqualTo(region.GetProperty("waterHeight").GetDouble()), who + " water height");

                // Registered in the core registry at its cell: regions.locX and locY hold the cell numbers (1010, 1000), as the grid server reads them (GetRegions(locX - 1, ...)) and makes the region handle from them (locX * 256 is in the handle, not in the column).
                JsonElement cell = region.GetProperty("cell");
                string registered = Mysql("halcyon", "SELECT locX, locY FROM regions WHERE uuid = '" + id + "'").Trim();
                Assert.That(registered, Is.EqualTo(cell.GetProperty("x").GetInt32() + "\t" + cell.GetProperty("y").GetInt32()), who + " is not registered at its cell");
            }

            // Every physical edge box is stored exactly once somewhere in the lab, in the end. A box that crosses is removed from the database of the region it left at once (Scene.RemoveSceneObject,
            // when the crossing is complete) and the region it arrived in stores it at one of its backup ticks, once it has been still for MinimumTimeBeforePersistenceConsidered (60 s) and at the latest
            // after MaximumTimeBeforePersistenceConsidered (600 s): so a box that keeps crossing is in no database, and the count is short by that box. The lab's boxes cross for minutes: in the
            // second CI run region-lab-05's box crossed every 1.5 s from the start until 8 minutes later, and the count was still 13 after 14 minutes (the poll was 11 minutes from the start of the test
            // and the last crossing was the 8th minute: a box is allowed 10 minutes more after it stops). The wait is therefore until the boxes have had time to stop and be stored, 25 minutes at
            // most, and ends at the first read that finds all of them; more than expected in three reads in a row (a duplicate) fails.
            // A count that never reaches the expected one is a lost box, and the failure says which regions hold how many, to start the search from.
            string allIds = string.Join(", ", regions.Select(r => "'" + r.GetProperty("uuid").GetString() + "'"));
            int edgeStored = -1;
            DateTime edgeDeadline = DateTime.UtcNow.AddMinutes(25);
            int tooMany = 0;
            while (true)
            {
                edgeStored = int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM prims WHERE RegionUUID IN (" + allIds + ") AND Name LIKE '" + EdgePhysical + "'").Trim());
                tooMany = edgeStored > edgePhysicalExpected ? tooMany + 1 : 0;
                if (edgeStored == edgePhysicalExpected || tooMany >= 3 || DateTime.UtcNow >= edgeDeadline)
                    break;
                Thread.Sleep(tooMany > 0 ? 1000 : 2000);
            }
            if (edgeStored != edgePhysicalExpected)
            {
                string held = Mysql("halcyon_rdb", "SELECT RegionUUID, Name, COUNT(*) FROM prims WHERE RegionUUID IN (" + allIds + ") AND Name LIKE '" + EdgePhysical + "' GROUP BY RegionUUID, Name ORDER BY Name, RegionUUID");
                string crossings = string.Join("\n", regions.Select(r => "region-lab-" + r.GetProperty("number").GetString() + ": " + FullLogs("region-lab-" + r.GetProperty("number").GetString())
                    .Split('\n').Count(l => l.Contains("Crossing for object took")) + " crossings logged"));
                Assert.Fail("the physical edge boxes are each stored once in the lab, in a crossing or not: expected " + edgePhysicalExpected + ", stored " + edgeStored + " after " + (edgeStored > edgePhysicalExpected ? "a read that found too many" : "25 minutes")
                    + "\nstored (region, name, count):\n" + held + "\n" + crossings);
            }

            // The block's six are at six adjacent cells: x 1020 to 1022, y 1000 and 1001.
            string[] block = regions.Where(r => r.GetProperty("group").GetString() == "block").Select(r => r.GetProperty("cell").GetProperty("x").GetInt32() + "," + r.GetProperty("cell").GetProperty("y").GetInt32()).OrderBy(c => c).ToArray();
            Assert.That(block, Is.EqualTo(new[] { "1020,1000", "1020,1001", "1021,1000", "1021,1001", "1022,1000", "1022,1001" }));
            Assert.That(regions.Single(r => r.GetProperty("number").GetString() == "01").GetProperty("counts").GetProperty("objects").GetInt32(), Is.EqualTo(0), "region 01 holds no objects at all");
        }

        [Test, Order(1)]
        public void TheMapLabRegionEnvironmentsAreStoredAsAViewerSetsThemAndTheDefaultRegionsHaveNone()
        {
            // Handoff brief 107, stage 2: the archive's environment entry is applied through the environment store, which stores source 1 (a viewer's); a region with the default has no row.
            foreach (JsonElement region in m_labManifest.GetProperty("regions").EnumerateArray())
            {
                string id = region.GetProperty("uuid").GetString();
                string kind = region.GetProperty("environment").GetProperty("kind").GetString();
                string row = Mysql("halcyon_rdb", "SELECT source, (day_cycle IS NOT NULL) FROM region_environment WHERE region_id = '" + id + "'").Trim();
                if (kind == "default")
                    Assert.That(row, Is.Empty, region.GetProperty("name").GetString() + " has the default environment and no row");
                else
                    Assert.That(row, Is.EqualTo("1\t1"), region.GetProperty("name").GetString() + ": " + kind + "\n" + Logs("region-lab-" + region.GetProperty("number").GetString()));
            }
        }

        [Test, Order(1)]
        public void TheProjectorsOfRegionNightAreInItsDatabaseWithTheExtraParamsBytesTheBuilderWrote()
        {
            // Handoff brief 107, stage 2e: region 04 holds the projectors, found by name (the archive loader gives every object a new identifier, so the name is the key); each prim's stored extra parameters
            // (the light parameter and the light-image parameter, ExtraParams) are the bytes the builder wrote, which the manifest gives as hexadecimal.
            JsonElement night = m_labManifest.GetProperty("regions").EnumerateArray().Single(r => r.GetProperty("number").GetString() == "04");
            string id = night.GetProperty("uuid").GetString();
            JsonElement[] projectors = night.GetProperty("features").EnumerateArray().Where(f => f.GetProperty("feature").GetString() == "projectors").SelectMany(f => f.GetProperty("objects").EnumerateArray()).ToArray();
            Assert.That(projectors.Select(p => p.GetProperty("item").GetInt32()).Distinct().OrderBy(i => i), Is.EqualTo(Enumerable.Range(1, 14)), "the manifest lists the 14 cases");
            Assert.That(projectors, Has.Length.EqualTo(17));

            foreach (JsonElement projector in projectors)
            {
                string name = projector.GetProperty("carrier").GetString().Replace("'", "''");
                string rows = Mysql("halcyon_rdb", "SELECT HEX(s.ExtraParams) FROM prims p JOIN primshapes s ON s.UUID = p.UUID WHERE p.RegionUUID = '" + id + "' AND p.Name = '" + name + "'");
                string[] stored = rows.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.Trim()).ToArray();
                Assert.That(stored, Has.Length.EqualTo(1), projector.GetProperty("carrier").GetString() + " is not in the database exactly once\n" + Logs("region-lab-04"));
                Assert.That(stored[0], Is.EqualTo(projector.GetProperty("extraParams").GetString()).IgnoreCase, projector.GetProperty("carrier").GetString() + " stored other extra parameters than the builder wrote");
            }

            // The two plain cases: a light-image parameter naming the null UUID beside a light, and one with no light parameter at all.
            string zeroTexture = projectors.Single(p => p.GetProperty("item").GetInt32() == 12).GetProperty("extraParams").GetString();
            Assert.That(zeroTexture, Does.Contain("00000000000000000000000000000000"), "the null texture UUID is in the parameter");
            Assert.That(projectors.Single(p => p.GetProperty("item").GetInt32() == 13).GetProperty("extraParams").GetString(), Does.StartWith("014000"), "one parameter, the light image alone");
        }

        [Test, Order(1)]
        public void TheMapLabLandFilesWereAppliedTheParcelsAndTheirEnvironmentsAndTheSwitchAreInTheRegionDatabase()
        {
            // Handoff brief 107, stage 2b: [Startup] seed_land (06, 07 and 08). Every cell is in exactly one parcel, a parcel is the manifest's, an environment is a row, the switch is the file's.
            foreach (JsonElement region in m_labManifest.GetProperty("regions").EnumerateArray().Where(r => r.TryGetProperty("land", out JsonElement l) && l.ValueKind == JsonValueKind.Object))
            {
                string id = region.GetProperty("uuid").GetString();
                string number = region.GetProperty("number").GetString();
                string who = "region-lab-" + number;
                JsonElement land = region.GetProperty("land");
                JsonElement[] expected = land.GetProperty("parcels").EnumerateArray().ToArray();

                string[] rows = Mysql("halcyon_rdb", "SELECT UUID, Name, OwnerUUID, IsGroupOwned, HEX(Bitmap) FROM land WHERE RegionUUID = '" + id + "'").Split('\n', StringSplitOptions.RemoveEmptyEntries);
                Assert.That(rows.Length, Is.EqualTo(land.GetProperty("parcelCount").GetInt32()), who + " parcels\n" + Logs(who));
                int[] covered = new int[4096];
                foreach (string row in rows)
                {
                    string[] f = row.Split('\t');
                    JsonElement parcel = expected.Single(p => p.GetProperty("id").GetString() == f[0]);
                    Assert.That(f[1], Is.EqualTo(parcel.GetProperty("name").GetString()), who);
                    Assert.That(f[2], Is.EqualTo(parcel.GetProperty("ownerId").GetString()), who);
                    Assert.That(f[3] == "1", Is.EqualTo(parcel.GetProperty("groupOwned").GetBoolean()), who + " " + f[1]);
                    byte[] bitmap = Convert.FromHexString(f[4]);
                    Assert.That(bitmap.Length, Is.EqualTo(512), who + " the bitmap is 64 by 64 bits");
                    int cells = 0;
                    for (int bit = 0; bit < 4096; bit++)
                        if ((bitmap[bit / 8] & (1 << (bit % 8))) != 0)
                        {
                            covered[bit]++;
                            cells++;
                        }
                    Assert.That(cells, Is.EqualTo(parcel.GetProperty("cellCount").GetInt32()), who + " " + f[1]);
                }
                Assert.That(covered, Has.All.EqualTo(1), who + ": the bitmaps cover all 4096 cells exactly once");

                int withEnvironment = expected.Count(p => p.GetProperty("environment").GetString() != "none of its own");
                Assert.That(int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM parcel_environment WHERE region_id = '" + id + "' AND day_cycle IS NOT NULL").Trim()), Is.EqualTo(withEnvironment), who + " parcel_environment rows");

                if (land.TryGetProperty("allowParcelEnvironment", out JsonElement allow) && allow.ValueKind != JsonValueKind.Null)
                {
                    // 07 stores no region environment row at all (the default, parcels allowed); 08 stores its fog with the switch off.
                    string flag = Mysql("halcyon_rdb", "SELECT allow_parcel_override FROM region_environment WHERE region_id = '" + id + "'").Trim();
                    Assert.That(flag == "" ? true : flag == "1", Is.EqualTo(allow.GetBoolean()), who + " the switch \"parcels may override\"");
                }
                if (land.TryGetProperty("regionScriptOverride", out JsonElement overrideText) && overrideText.ValueKind == JsonValueKind.String)
                    Assert.That(Mysql("halcyon_rdb", "SELECT script_overrides FROM region_environment WHERE region_id = '" + id + "'"), Does.Contain("water_fog_color"), who + " the red water fog");
                Assert.That(MarkerExists(who, id, ".land.done"), Is.True, who + " no land marker");
            }
        }

        [Test, Order(1)]
        public void TheWalkFieldOfRegionBIsInItsDatabaseAsTheManifestListsItWithItsHoverTextAndItsPhysicalObjects()
        {
            JsonElement field = Expected("Test Region B").GetProperty("walkField");
            JsonElement[] objects = field.GetProperty("objects").EnumerateArray().ToArray();
            Assert.That(objects, Is.Not.Empty, "the manifest lists no walk field");
            Assert.That(Expected("Test Region A").GetProperty("walkField").ValueKind, Is.EqualTo(JsonValueKind.Null), "the field is in region B only");

            string rows = Mysql("halcyon_rdb", "SELECT Name FROM prims WHERE RegionUUID = '" + RegionBId + "' AND Name LIKE 'Walk field: %' ORDER BY Name");
            string[] names = rows.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim()).ToArray();
            Assert.That(names.Distinct(), Is.SupersetOf(objects.Select(o => o.GetProperty("name").GetString())), "the field's objects are missing\n" + Logs("region-b"));
            Assert.That(objects.Sum(o => o.GetProperty("prims").GetInt32()), Is.GreaterThanOrEqualTo(30));

            // Hover text on every object of the field (the roots; the parts of a linkset have none), as built.
            // Each object's own hover text, byte for byte as the manifest has it (not every object's text has the same words: the bot partner's is "Bot partner (check 18): touch, or say ..."),
            // so one that lost its text, or whose text was changed, is named.
            foreach (JsonElement o in objects)
            {
                string name = o.GetProperty("name").GetString();
                string expectedHex = Convert.ToHexString(Encoding.UTF8.GetBytes(o.GetProperty("text").GetString()));
                string[] stored = Mysql("halcyon_rdb", "SELECT HEX(Text) FROM prims WHERE RegionUUID = '" + RegionBId + "' AND Name = '" + name.Replace("'", "''") + "' AND Text IS NOT NULL AND Text <> ''")
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim()).ToArray();
                Assert.That(stored, Does.Contain(expectedHex), name + " lost its hover text or it was changed");
            }

            // The physical ones (ObjectFlags bit 1 is Physics) are exactly the ones the manifest says.
            string[] physical = Mysql("halcyon_rdb", "SELECT Name FROM prims WHERE RegionUUID = '" + RegionBId + "' AND Name LIKE 'Walk field: %' AND (ObjectFlags & 1) = 1 ORDER BY Name")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim()).ToArray();
            Assert.That(physical, Is.EquivalentTo(objects.Where(o => o.GetProperty("physical").GetBoolean()).Select(o => o.GetProperty("name").GetString())));
            Assert.That(physical, Is.Not.Empty);
        }

        [Test, Order(1)]
        public void TheContentsTestBoxOfRegionAHoldsEveryItemTheManifestListsInItsDatabase()
        {
            JsonElement box = Expected("Test Region A").GetProperty("contentsTest");
            string name = box.GetProperty("name").GetString();
            int items = box.GetProperty("items").GetInt32();
            Assert.That(items, Is.GreaterThan(26), "the box is there to hold more than the 26 a viewer once stopped at");
            Assert.That(Expected("Test Region B").GetProperty("contentsTest").ValueKind, Is.EqualTo(JsonValueKind.Null), "the box is in region A only");

            string prim = "SELECT UUID FROM prims WHERE RegionUUID = '" + RegionAId + "' AND Name = '" + name + "'";
            Assert.That(int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM primitems WHERE primID IN (" + prim + ")").Trim()), Is.EqualTo(items), "the box lost items on the way into the database\n" + Logs("region-a"));
            Assert.That(int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(DISTINCT name) FROM primitems WHERE primID IN (" + prim + ")").Trim()), Is.EqualTo(items), "the names are unique");
            Assert.That(int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM primitems WHERE primID IN (" + prim + ") AND (name LIKE 'Item 001 %' OR name LIKE 'Item 100 %')").Trim()), Is.EqualTo(2), "the first and the last item");
            Assert.That(Mysql("halcyon_rdb", "SELECT DISTINCT ownerID FROM primitems WHERE primID IN (" + prim + ")").Trim(), Is.EqualTo(TestAccount));
        }

        [Test, Order(2)]
        public void EachRegionWroteItsMarkerAndSaidSoOnceInItsLog()
        {
            foreach ((string service, string id) in new[] { ("region-a", RegionAId), ("region-b", RegionBId) }.Concat(m_labManifest.GetProperty("regions").EnumerateArray().Select(r => ("region-lab-" + r.GetProperty("number").GetString(), r.GetProperty("uuid").GetString()))))
            {
                // The whole log, not its tail: a lab region's physical edge box crosses its border every second or two for minutes (see the edge boxes' test), four log lines each time, and the seed
                // lines at the start of region-lab-05's log were pushed out of the last 600 lines (the second CI run).
                string log = FullLogs(service);
                Assert.That(log, Does.Contain("[SEED]: Region ").And.Contain(" is seeded: ").And.Contain("[ARCHIVER]: Terrain loaded."), service + " (" + log.Length + " characters of log, its last lines follow)\n" + string.Join("\n", log.Split('\n').TakeLast(40)));
                Assert.That(MarkerExists(service, id), Is.True, "no marker for " + service);
            }
        }

        [Test, Order(3)]
        public async Task TheTestAccountLogsInAndIsSentToARegion()
        {
            string hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("password"))).ToLowerInvariant();
            string request = "<?xml version=\"1.0\"?><methodCall><methodName>login_to_simulator</methodName><params><param><value><struct>"
                + Member("first", "Test") + Member("last", "User") + Member("passwd", "$1$" + hash) + Member("start", "last")
                + Member("channel", "containertest") + Member("version", "1") + Member("platform", "Lin") + Member("mac", "00:00:00:00:00:00")
                + Member("id0", "0") + Member("agree_to_tos", "true") + Member("read_critical", "true")
                + "</struct></value></param></params></methodCall>";

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) })
            using (HttpResponseMessage response = await client.PostAsync("http://127.0.0.1:8002/", new StringContent(request, Encoding.UTF8, "text/xml")))
            {
                string body = await response.Content.ReadAsStringAsync();
                Assert.That(Regex.IsMatch(body, @"<name>login</name>\s*<value>\s*<string>true</string>"), Is.True, "The test account's login was refused.\n" + body + "\n" + Logs("userserver"));
                Assert.That(Regex.IsMatch(body, @"<name>sim_port</name>\s*<value>\s*<i4>900[01]</i4>"), Is.True, body);
            }
        }

        [Test, Order(4)]
        public void ARestartOfARegionDoesNotLoadTheArchiveAgain()
        {
            int before = Prims(RegionAId);

            Assert.That(Compose(TimeSpan.FromMinutes(3), "restart", "--timeout", "60", "region-a").ExitCode, Is.EqualTo(0));
            Assert.That(Compose(TimeSpan.FromMinutes(5), "up", "-d", "--wait", "region-a").ExitCode, Is.EqualTo(0), Logs("region-a"));

            Assert.That(Prims(RegionAId), Is.EqualTo(before), "the archive was loaded again");
            Assert.That(Logs("region-a"), Does.Contain("has used its seed already"));
        }

        [Test, Order(5)]
        public void ARegionWithContentAndNoMarkerIsNeverSeededOverThatContent()
        {
            int before = Prims(RegionAId);
            Assert.That(Compose(TimeSpan.FromMinutes(3), "stop", "--timeout", "60", "region-a").ExitCode, Is.EqualTo(0));

            // A tester's edit, and a volume that has lost its marker (or never had one: a grid that was started without the seed and given the seed after).
            Mysql("halcyon_rdb", "UPDATE prims SET Name = 'edited by hand' WHERE RegionUUID = '" + RegionAId + "' AND Name = 'Hello box'");
            RemoveMarker(RegionAId);
            Assert.That(MarkerExists("region-a", RegionAId), Is.False);

            Assert.That(Compose(TimeSpan.FromMinutes(5), "up", "-d", "--wait", "region-a").ExitCode, Is.EqualTo(0), Logs("region-a"));

            Assert.That(Prims(RegionAId), Is.EqualTo(before), "the archive was loaded over the region's content");
            Assert.That(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM prims WHERE RegionUUID = '" + RegionAId + "' AND Name = 'edited by hand'").Trim(), Is.EqualTo("1"), "the edit was lost");
            Assert.That(Logs("region-a"), Does.Contain("the seed is for an empty region"));
            Assert.That(MarkerExists("region-a", RegionAId), Is.False, "a skipped region is not marked");
        }

        [Test, Order(6)]
        public void TheTakeDownStepStopsTheOfflineRegionCleanlyAndKillsTheCrashedOneAndTheirContentStaysInTheDatabase()
        {
            // Handoff brief 107, stage 3: after the readiness wait (which this fixture has passed with both regions healthy) deploy/compose/maplab/take-down.sh, the step grid:up runs, takes the two down.
            JsonElement offline = LabRegion(MapLab.OfflineService);
            JsonElement crashed = LabRegion(MapLab.CrashedService);
            string[] before = ContainerStates();
            Assert.That(before, Does.Contain(MapLab.OfflineService + " running 0").And.Contain(MapLab.CrashedService + " running 0"), "both are ready before the step\n" + string.Join("\n", before));

            ProcessResult step = TakeDown();
            Assert.That(step.ExitCode, Is.EqualTo(0), step.Output);

            string[] after = ContainerStates();
            Assert.That(after, Does.Contain(MapLab.OfflineService + " exited 0"), "a SIGTERM is an orderly exit, 0\n" + step.Output + string.Join("\n", after));
            Assert.That(after, Does.Contain(MapLab.CrashedService + " exited 137"), "a SIGKILL is 128 + 9\n" + step.Output + string.Join("\n", after));
            Assert.That(after.Where(l => l.StartsWith("region-") && l.Contains(" running ")).Select(l => l.Split(' ')[0]), Is.EquivalentTo(MapLab.AllRegionServices.Except(MapLab.TakenDown)), "every other region is still running");

            // What each leaves behind. The registry: a clean stop closes the region, which deregisters it from the grid (the row of `regions` is deleted); a kill leaves the row. The region database keeps everything in both cases.
            Assert.That(RegistryRows(offline.GetProperty("uuid").GetString()), Is.EqualTo(0), "a clean stop deregisters the region: if this row stays, the README's account of offline is wrong\n" + Logs(MapLab.OfflineService));
            Assert.That(RegistryRows(crashed.GetProperty("uuid").GetString()), Is.EqualTo(1), "a killed region is still registered");
            foreach (JsonElement region in new[] { offline, crashed })
            {
                string id = region.GetProperty("uuid").GetString();
                string who = region.GetProperty("name").GetString();
                // The physical edge boxes wander between the lab's regions for as long as the grid runs (see the first test of this fixture), so a stopped region may hold one that crossed in from a
                // neighbour (the CI run counted one more than the archive), or lack one of its own that is in a neighbour. Everything else is exact; the boxes are left out of both sides.
                int edgePhysical = region.GetProperty("features").EnumerateArray().Where(f => f.GetProperty("feature").GetString() == "edge-kit/physical-prim").Sum(f => f.GetProperty("count").GetInt32());
                int withoutBoxes = PrimsWithoutPhysicalEdgeBoxes(id);
                Assert.That(withoutBoxes, Is.EqualTo(region.GetProperty("counts").GetProperty("prims").GetInt32() - edgePhysical), who + " keeps every prim (the physical edge boxes aside)");
                Assert.That(int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM terrain WHERE RegionUUID = '" + id + "'").Trim()), Is.EqualTo(1), who + " keeps its terrain");
                Assert.That(int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM regionsettings WHERE regionUUID = '" + id + "'").Trim()), Is.EqualTo(1), who + " keeps its settings");
                Assert.That(int.Parse(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM land WHERE RegionUUID = '" + id + "'").Trim()), Is.GreaterThanOrEqualTo(1), who + " keeps its parcel");
                Assert.That(MarkerExists("region-lab-" + region.GetProperty("number").GetString(), id), Is.True, who + " keeps its seed marker, so it is not seeded again");
            }
        }

        [Test, Order(7)]
        public void TheStepIsRepeatableUpStartsBothAgainWithoutSeedingTwiceAndTheStepTakesThemDownAgain()
        {
            JsonElement offline = LabRegion(MapLab.OfflineService);
            JsonElement crashed = LabRegion(MapLab.CrashedService);
            // Without the physical edge boxes, which wander between regions for as long as the grid runs (the first test of this fixture): a count with them moves with them, not with an archive loaded again.
            int offlinePrims = PrimsWithoutPhysicalEdgeBoxes(offline.GetProperty("uuid").GetString());
            int crashedPrims = PrimsWithoutPhysicalEdgeBoxes(crashed.GetProperty("uuid").GetString());

            // Again with both down: nothing to stop or kill, and the step still succeeds.
            ProcessResult again = TakeDown();
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(again.Output, Does.Contain(MapLab.OfflineService + " is not running: left as it is.").And.Contain(MapLab.CrashedService + " is not running: left as it is."));
            Assert.That(ContainerStates(), Does.Contain(MapLab.OfflineService + " exited 0").And.Contain(MapLab.CrashedService + " exited 137"), "left as they were");

            // `up --wait` of the whole grid is what grid:up does: with both down it must succeed (they are started again and become ready).
            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull");
            Assert.That(up.ExitCode, Is.EqualTo(0), "up --wait with the two regions down failed\n" + up.Output + "\n" + Logs(MapLab.OfflineService) + Logs(MapLab.CrashedService));
            Assert.That(ContainerStates(), Does.Contain(MapLab.OfflineService + " running 0").And.Contain(MapLab.CrashedService + " running 0"));
            Assert.That(RegistryRows(offline.GetProperty("uuid").GetString()), Is.EqualTo(1), "an offline region registers again when it starts");
            Assert.That(PrimsWithoutPhysicalEdgeBoxes(offline.GetProperty("uuid").GetString()), Is.EqualTo(offlinePrims), "the archive was loaded again");
            Assert.That(PrimsWithoutPhysicalEdgeBoxes(crashed.GetProperty("uuid").GetString()), Is.EqualTo(crashedPrims), "the archive was loaded again");
            Assert.That(Logs(MapLab.OfflineService), Does.Contain("has used its seed already"));
            Assert.That(Logs(MapLab.CrashedService), Does.Contain("has used its seed already"));

            // And the step takes them down again, to the same states.
            ProcessResult second = TakeDown();
            Assert.That(second.ExitCode, Is.EqualTo(0), second.Output);
            Assert.That(ContainerStates(), Does.Contain(MapLab.OfflineService + " exited 0").And.Contain(MapLab.CrashedService + " exited 137"));
            Assert.That(RegistryRows(offline.GetProperty("uuid").GetString()), Is.EqualTo(0));
            Assert.That(RegistryRows(crashed.GetProperty("uuid").GetString()), Is.EqualTo(1));
        }

        #region Docker

        private static string Member(string name, string value)
        {
            return "<member><name>" + name + "</name><value><string>" + System.Security.SecurityElement.Escape(value) + "</string></value></member>";
        }

        private ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            List<string> all = new List<string> { "compose", "-p", m_project, "-f", m_composeFile };
            all.AddRange(arguments);
            return Run(limit, "docker", all.ToArray());
        }

        private JsonElement LabRegion(string service)
        {
            return m_labManifest.GetProperty("regions").EnumerateArray().Single(r => "region-lab-" + r.GetProperty("number").GetString() == service);
        }

        private int RegistryRows(string regionId)
        {
            return int.Parse(Mysql("halcyon", "SELECT COUNT(*) FROM regions WHERE uuid = '" + regionId + "'").Trim());
        }

        /// <summary>One line per container of the project, "service state exitcode" (for example <c>region-lab-0a exited 137</c>), from <c>docker compose ps -a</c>.</summary>
        private string[] ContainerStates()
        {
            ProcessResult ps = Compose(TimeSpan.FromSeconds(60), "ps", "-a", "--format", "{{.Service}} {{.State}} {{.ExitCode}}");
            Assert.That(ps.ExitCode, Is.EqualTo(0), ps.Output);
            return ps.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Split(' ').Length == 3).ToArray();
        }

        /// <summary>The step the grid tasks run after the readiness wait, on this fixture's project: <c>deploy/compose/maplab/take-down.sh docker compose -p PROJECT -f FILE</c>.</summary>
        private ProcessResult TakeDown()
        {
            return Run(TimeSpan.FromMinutes(5), "sh", Path.Combine(RepositoryRoot(), "deploy", "compose", "maplab", "take-down.sh"), "docker", "compose", "-p", m_project, "-f", m_composeFile);
        }

        /// <summary>The whole log of a service since the project came up (no <c>--tail</c>).</summary>
        private string FullLogs(string service)
        {
            ProcessResult logs = Compose(TimeSpan.FromMinutes(2), "logs", "--no-color", service);
            return Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        private string Logs(string service = null)
        {
            ProcessResult logs = service == null
                ? Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "200")
                : Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "600", service);
            return Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        /// <summary>Whether <c>/data/seed/ID.done</c> is in the region's volume (docker cp needs no shell in the image).</summary>
        private bool MarkerExists(string service, string regionId, string suffix = ".done")
        {
            string target = Path.Combine(Path.GetTempPath(), "halcyon-marker-" + Guid.NewGuid().ToString("N"));
            try
            {
                return Compose(TimeSpan.FromSeconds(60), "cp", service + ":/data/seed/" + regionId + suffix, target).ExitCode == 0 && File.Exists(target);
            }
            finally
            {
                if (File.Exists(target))
                    File.Delete(target);
            }
        }

        /// <summary>Removes the marker from the region's volume with the MySQL image the grid already has (the region's own image has no shell).</summary>
        private void RemoveMarker(string regionId)
        {
            string image = Compose(TimeSpan.FromSeconds(30), "config", "--format", "json").Output;
            string mysql = JsonDocument.Parse(image).RootElement.GetProperty("services").GetProperty("mysql").GetProperty("image").GetString();
            ProcessResult removed = Run(TimeSpan.FromSeconds(120), "docker", "run", "--rm", "-v", m_project + "_region-a-data:/data", "--entrypoint", "rm", mysql, "-f", "/data/seed/" + regionId + ".done");
            Assert.That(removed.ExitCode, Is.EqualTo(0), removed.Output);
        }

        /// <summary>Runs a statement as root in the grid's MySQL and returns its rows, tab separated.</summary>
        private string Mysql(string database, string sql)
        {
            ProcessResult result = Compose(TimeSpan.FromSeconds(60), "exec", "-T", "-e", "MYSQL_PWD=halcyon-test-root", "mysql",
                "mysql", "-uroot", "-N", database, "-e", sql);
            Assert.That(result.ExitCode, Is.EqualTo(0), "mysql: " + result.Output);
            return result.Output;
        }

        #endregion
    }
}
