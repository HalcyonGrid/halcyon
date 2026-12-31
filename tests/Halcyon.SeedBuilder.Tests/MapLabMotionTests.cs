using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>
    /// The motion region (lab 0c, "Map Lab Motion"): an isolated region with plain ground and one hill, and on it, moving all the time, six bots (made by a spawner), four vehicles with no driver and eight physical
    /// prims, at altitudes from the ground to 200 m, with one control that pauses them. The tests state what the world is: where each course goes, how high, how far from the edges, what each object carries
    /// (its script, its course notecard, its description), and that the manifest says the same. How the motion looks in a viewer is for the person who runs the grid; the dynamics are not tested here.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class MapLabMotionTests
    {
        private static ContentFiles s_content;
        private static LabBuilt s_lab;
        private static JsonElement s_manifest;

        [OneTimeSetUp]
        public void Build()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            s_content = new ContentFiles(Path.Combine(directory.FullName, "deploy", "compose", "seed"));
            s_lab = LabBuild.Build(LabWorld.ByNumber(0x0c), s_content);
            s_manifest = JsonDocument.Parse(LabManifest.Json(new[] { s_lab })).RootElement.GetProperty("regions").EnumerateArray().Single();
        }

        private static SceneObjectGroup Object(string name) { return s_lab.Archive.Objects.Single(o => o.RootPart.Name == name); }

        private static IEnumerable<Vector3> AllCourses()
        {
            return LabMotion.Things.SelectMany(t => t.Course).Concat(LabMotion.Bots.SelectMany(b => b.Course));
        }

        private static string Card(SceneObjectGroup group, string itemName)
        {
            TaskInventoryItem item = group.RootPart.TaskInventory.Values.Single(i => i.Name == itemName);
            SeedAsset asset = s_lab.Archive.Assets.Single(a => a.Id == item.AssetID);
            string document = Encoding.UTF8.GetString(asset.Data);
            int start = document.IndexOf("Text length", StringComparison.Ordinal);
            start = document.IndexOf('\n', start) + 1;
            return document.Substring(start, document.LastIndexOf("}\n", StringComparison.Ordinal) - start);
        }

        // ---- the region -------------------------------------------------------------------------------------

        [Test]
        public void TheRegionIsTheTwelfthLabRegionAloneInItsCellWithTheNextPortsAndItsOwnService()
        {
            LabRegion region = LabWorld.ByNumber(0x0c);
            Assert.That(region.Name, Is.EqualTo("Map Lab Motion"));
            Assert.That((region.CellX, region.CellY), Is.EqualTo((1040, 1010)));
            Assert.That(region.Group, Is.EqualTo(LabGroup.Isolated));
            Assert.That(LabWorld.Surrounding(region), Is.Empty);
            Assert.That(LabWorld.NearATestRegion(region.CellX, region.CellY), Is.False);
            Assert.That((region.HttpPort, region.AdminPort), Is.EqualTo((9013, 9715)));
            Assert.That(region.Service, Is.EqualTo("region-lab-0c"));
            Assert.That(region.ArchiveName, Is.EqualTo("lab-0c.oar"));
            Assert.That(region.Id.ToString(), Is.EqualTo("5d8a2c10-0000-4000-8000-0000000c000c"));
        }

        [Test]
        public void TheGroundIsPlainAndGentleAndAlwaysAboveTheWater()
        {
            float[,] heights = s_lab.Heights;
            double lowest = double.MaxValue, highest = double.MinValue, steepest = 0;
            for (int x = 0; x < 256; x++)
                for (int y = 0; y < 256; y++)
                {
                    lowest = Math.Min(lowest, heights[x, y]);
                    highest = Math.Max(highest, heights[x, y]);
                    steepest = Math.Max(steepest, LabTerrain.SlopeAt(heights, x, y));
                }
            Assert.That(lowest, Is.GreaterThan(s_lab.Water + 2), "no water to speak of: nothing that moves is near it");
            Assert.That(highest, Is.LessThan(40), "a hill of 12 m and a swell of 1.5 m on a plain of 24 m");
            Assert.That(steepest, Is.LessThan(0.4), "a car can climb the hill: under 22 degrees");
            Assert.That(s_lab.Archive.Settings, Is.Null, "the default water, and no settings entry");
        }

        // ---- what moves -------------------------------------------------------------------------------------

        [Test]
        public void ThereAreSixBotsFourVehiclesAndEightPhysicalPrimsOfDifferentKinds()
        {
            Assert.That(LabMotion.Bots, Has.Count.EqualTo(6));
            Assert.That(LabMotion.Bots.Count(b => b.Mode == "walk"), Is.EqualTo(2));
            Assert.That(LabMotion.Bots.Count(b => b.Mode == "fly"), Is.EqualTo(4));
            Assert.That(LabMotion.Vehicles.Select(v => v.Kind), Is.EquivalentTo(new[] { "airplane", "balloon", "car", "hovercraft" }));
            Assert.That(LabMotion.PhysicalPrims, Has.Count.EqualTo(8));
            Assert.That(LabMotion.PhysicalPrims.Select(p => p.Kind).Distinct(), Is.EquivalentTo(new[] { "target", "hover", "force", "drop" }));
            Assert.That(LabMotion.PhysicalPrims.Select(p => p.Shape).Distinct().Count(), Is.GreaterThanOrEqualTo(4), "different shapes");
            Assert.That(LabMotion.PhysicalPrims.Select(p => p.Size.X * p.Size.Y * p.Size.Z).Distinct().Count(), Is.GreaterThanOrEqualTo(6), "and sizes");
            Assert.That(LabMotion.Bots.Select(b => b.FullName), Is.Unique);
            Assert.That(LabMotion.Things.Select(t => t.Name), Is.Unique);
            Assert.That(LabMotion.Bots.All(b => b.First.Length > 0 && b.Last.Length > 0 && !b.FullName.Replace(" ", "").Any(char.IsWhiteSpace) && b.FullName.Count(c => c == ' ') == 1), Is.True, "a bot's name is a first and a last name with no whitespace");
        }

        [Test]
        public void EveryObjectNameIsUniqueInTheRegionAndEveryMovingThingIsInTheArchive()
        {
            Assert.That(s_lab.Archive.Objects.Select(o => o.RootPart.Name), Is.Unique);
            foreach (MotionThing thing in LabMotion.Things)
                Assert.That(Object(thing.Name).RootPart.GroupPosition, Is.EqualTo(thing.Home), thing.Name + " starts at its home");
            Assert.That(s_lab.Archive.Objects, Has.Count.EqualTo(LabMotion.Things.Count() + 2), "the things, the spawner and the control: nothing else");
        }

        [Test]
        public void NothingThatMovesHasACourseWithinTenMetresOfAnEdge()
        {
            foreach (Vector3 p in AllCourses())
            {
                Assert.That(p.X, Is.InRange(LabMotion.Margin, 256 - LabMotion.Margin), p.ToString());
                Assert.That(p.Y, Is.InRange(LabMotion.Margin, 256 - LabMotion.Margin), p.ToString());
            }
            foreach (SceneObjectGroup o in s_lab.Archive.Objects)
            {
                Vector3 at = o.RootPart.GroupPosition;
                Assert.That(at.X, Is.InRange(LabMotion.Margin, 256 - LabMotion.Margin), o.RootPart.Name);
                Assert.That(at.Y, Is.InRange(LabMotion.Margin, 256 - LabMotion.Margin), o.RootPart.Name);
            }
        }

        [Test]
        public void EveryCourseChangesAltitudeAndTogetherTheyReachFromTheGroundTo200Metres()
        {
            foreach (MotionThing thing in LabMotion.Things)
            {
                Assert.That(thing.Course.Count, Is.GreaterThanOrEqualTo(3), thing.Name);
                float range = thing.Highest - thing.Lowest;
                if (thing.Kind == "car")
                    Assert.That(range, Is.GreaterThanOrEqualTo(5f), thing.Name + ": over the hill, the ground itself changes");
                else if (thing.Kind == "drop")
                    Assert.That(thing.Highest, Is.GreaterThanOrEqualTo(110f), thing.Name + ": lifted high and let fall to the ground, so the whole height is the altitude it changes");
                else
                    Assert.That(range, Is.GreaterThanOrEqualTo(40f), thing.Name);
            }
            foreach (MotionBot bot in LabMotion.Bots)
                Assert.That(bot.Highest - bot.Lowest, Is.GreaterThanOrEqualTo(bot.Mode == "fly" ? 50f : 4f), bot.FullName);

            Assert.That(AllCourses().Max(p => p.Z), Is.EqualTo(LabMotion.Ceiling), "the highest waypoint is 200 m");
            Assert.That(AllCourses().All(p => p.Z <= LabMotion.Ceiling), Is.True);
            Assert.That(LabMotion.Things.Where(t => t.Group == MotionGroup.Physical).Max(t => t.Highest), Is.EqualTo(LabMotion.Ceiling), "a physical prim reaches 200 m");
            Assert.That(LabMotion.Vehicles.Max(t => t.Highest), Is.EqualTo(LabMotion.Ceiling), "a vehicle reaches 200 m");
            Assert.That(LabMotion.Bots.Max(t => t.Highest), Is.EqualTo(LabMotion.Ceiling), "a bot reaches 200 m");
            Assert.That(LabMotion.Bots.Where(b => b.Mode == "walk").Max(b => b.Highest), Is.LessThan(60f), "the walkers stay on the ground");
        }

        [Test]
        public void EveryAirborneWaypointIsWellClearOfTheGroundAndTheGroundWaypointsAreOnIt()
        {
            foreach (MotionThing thing in LabMotion.Things)
                foreach (Vector3 p in thing.Course)
                {
                    double ground = LabTerrain.TerrainMotion(p.X, p.Y);
                    if (thing.Kind == "car")
                        Assert.That(p.Z - ground, Is.InRange(0.3, 2.0), thing.Name + " " + p);
                    else if (thing.Kind == "drop")
                        Assert.That(p.Z - ground, Is.GreaterThan(80.0), thing.Name + " " + p + ": a drop is lifted high");
                    else
                        Assert.That(p.Z - ground, Is.GreaterThan(5.0), thing.Name + " " + p);
                }
            foreach (MotionBot bot in LabMotion.Bots)
                foreach (Vector3 p in bot.Course)
                {
                    double ground = LabTerrain.TerrainMotion(p.X, p.Y);
                    if (bot.Mode == "walk")
                        Assert.That(p.Z - ground, Is.InRange(0.5, 1.5), bot.FullName + " " + p);
                    else
                        Assert.That(p.Z - ground, Is.GreaterThan(10.0), bot.FullName + " " + p);
                }
        }

        [Test]
        public void ThePhysicalPrimsIncludeOneThatRisesHighAndFallsToTheGroundUnderGravity()
        {
            MotionThing[] drops = LabMotion.PhysicalPrims.Where(p => p.Kind == "drop").ToArray();
            Assert.That(drops, Has.Length.GreaterThanOrEqualTo(1));
            Assert.That(drops.Max(d => d.Highest), Is.EqualTo(LabMotion.Ceiling));
            string script = Encoding.UTF8.GetString(s_content.Script("motion-physical"));
            Assert.That(script, Does.Contain("llSetBuoyancy(0.0)").And.Contain("dropStage = FALL"), "the script lets go of it at the top");
        }

        [Test]
        public void NothingIsPhysicalInTheArchiveSoNothingFallsBeforeItsScriptRuns()
        {
            Assert.That(s_lab.Archive.Objects.Where(o => (o.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0), Is.Empty);
            Assert.That(s_lab.Archive.Objects.All(o => o.GetParts().Count == 1), Is.True);
        }

        // ---- what each carries ------------------------------------------------------------------------------

        [Test]
        public void EveryMovingObjectCarriesItsScriptItsCourseNotecardAndItsSettingsInTheDescription()
        {
            foreach (MotionThing thing in LabMotion.Things)
            {
                SceneObjectGroup group = Object(thing.Name);
                Assert.That(group.RootPart.TaskInventory.Values.Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(new[] { "course", thing.Script }), thing.Name);
                Assert.That(Card(group, "course"), Is.EqualTo(LabMotion.CourseText(thing)), thing.Name);
                Assert.That(group.RootPart.Description, Is.EqualTo(thing.Description));

                string[] settings = group.RootPart.Description.Split(' ');
                Assert.That(settings, Has.Length.EqualTo(4));
                Assert.That(settings[0], Is.EqualTo(thing.Kind));
                Assert.That(float.Parse(settings[1], System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(thing.Speed).Within(0.05));
                Assert.That(float.Parse(settings[2], System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(thing.Lowest).Within(0.05));
                Assert.That(float.Parse(settings[3], System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(thing.Highest).Within(0.05));
                Assert.That(group.RootPart.Text.Length, Is.LessThanOrEqualTo(254));
            }
        }

        [Test]
        public void TheCourseNotecardsParseTheWayTheScriptsReadThem()
        {
            foreach (MotionThing thing in LabMotion.Things)
            {
                string[] lines = Card(Object(thing.Name), "course").Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith('#')).ToArray();
                Assert.That(lines[0], Does.StartWith("home <"), thing.Name);
                Assert.That(lines.Length, Is.EqualTo(thing.Course.Count + 1), thing.Name);
                Assert.That(lines.Skip(1).All(l => Regex.IsMatch(l, @"^<-?\d+(\.\d+)?, -?\d+(\.\d+)?, -?\d+(\.\d+)?>$")), Is.True, thing.Name);
                Assert.That(lines[0].Substring(5), Is.EqualTo(lines[1]), "the home is the first waypoint");
            }

            SceneObjectGroup spawner = Object(LabMotion.SpawnerName);
            string[] bots = Card(spawner, "bots").Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith('#')).ToArray();
            Assert.That(bots.Count(l => l.StartsWith("bot ", StringComparison.Ordinal)), Is.EqualTo(6));
            Assert.That(bots.Count(l => l.StartsWith('<')), Is.EqualTo(LabMotion.Bots.Sum(b => b.Course.Count)));
            Assert.That(bots.Where(l => l.StartsWith("bot ", StringComparison.Ordinal)).Select(l => l.Split(' ')[3]), Is.All.AnyOf("walk", "fly"));
            Assert.That(spawner.RootPart.TaskInventory.Values.Select(i => i.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(new[] { "bots", "motion-bots" }));
        }

        [Test]
        public void TheControlHasItsScriptAndTheChannelTheScriptsListenOn()
        {
            SceneObjectGroup control = Object(LabMotion.ControlName);
            Assert.That(control.RootPart.TaskInventory.Values.Select(i => i.Name), Is.EqualTo(new[] { "motion-control" }));
            string controlScript = Encoding.UTF8.GetString(s_content.Script("motion-control"));
            Assert.That(controlScript, Does.Contain("integer CHANNEL = " + LabMotion.ChatChannel + ";"));
            foreach (string name in new[] { "motion-control", "motion-bots", "motion-physical", "motion-vehicle" })
            {
                string script = Encoding.UTF8.GetString(s_content.Script(name));
                Assert.That(script, Does.Contain("integer CONTROL_CHANNEL = -71200;").And.Contain("integer REPORT_CHANNEL = -71201;"), name);
                Assert.That(script.Split('\n')[0], Does.StartWith("// Motion"), name + " says what it is in its first line");
                Assert.That(script, Does.Contain("pause").And.Contain("resume"), name + " answers the control");
            }
        }

        [Test]
        public void TheScriptsSupportEveryKindAndTechniqueTheDescriptionsNameAndNoneIsFasterThanATenthOfASecond()
        {
            string vehicle = Encoding.UTF8.GetString(s_content.Script("motion-vehicle"));
            foreach (string kind in LabMotion.Vehicles.Select(v => v.Kind))
                Assert.That(vehicle, Does.Contain("\"" + kind + "\""), kind);
            string physical = Encoding.UTF8.GetString(s_content.Script("motion-physical"));
            foreach (string technique in LabMotion.PhysicalPrims.Select(v => v.Kind).Distinct())
                Assert.That(physical, Does.Contain("\"" + technique + "\""), technique);

            foreach (string name in new[] { "motion-control", "motion-bots", "motion-physical", "motion-vehicle" })
                foreach (Match timer in Regex.Matches(Encoding.UTF8.GetString(s_content.Script(name)), @"llSetTimerEvent\(\s*([0-9.]+)\s*\)"))
                {
                    double seconds = double.Parse(timer.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                    Assert.That(seconds == 0.0 || seconds >= 0.1, Is.True, name + " " + timer.Value);
                }
            Assert.That(vehicle, Does.Contain("llSetVehicleType").And.Contain("VEHICLE_TYPE_AIRPLANE").And.Contain("VEHICLE_TYPE_BALLOON").And.Contain("VEHICLE_TYPE_CAR").And.Contain("VEHICLE_TYPE_BOAT"));
            Assert.That(Encoding.UTF8.GetString(s_content.Script("motion-bots")), Does.Contain("botCreateBot").And.Contain("BOT_TRAVELMODE_FLY").And.Contain("BOT_MOVEMENT_FLAG_FOLLOW_INDEFINITELY").And.Contain("botGetAllMyBotsInRegion"));
        }

        // ---- the manifest -----------------------------------------------------------------------------------

        private static JsonElement Feature(string name)
        {
            return s_manifest.GetProperty("features").EnumerateArray().Single(f => f.GetProperty("feature").GetString() == name);
        }

        [Test]
        public void TheManifestListsTheMotionObjectsUnderTheirFeaturesWithTheirCoursesAndAltitudes()
        {
            Assert.That(s_manifest.GetProperty("service").GetString(), Is.EqualTo("region-lab-0c"));
            Assert.That(s_manifest.GetProperty("httpPort").GetInt32(), Is.EqualTo(9013));
            Assert.That(s_manifest.GetProperty("adminPort").GetInt32(), Is.EqualTo(9715));
            Assert.That(s_manifest.GetProperty("group").GetString(), Is.EqualTo("isolated"));

            JsonElement[] vehicles = Feature(LabMotion.VehicleFeature).GetProperty("objects").EnumerateArray().ToArray();
            JsonElement[] prims = Feature(LabMotion.PhysicalFeature).GetProperty("objects").EnumerateArray().ToArray();
            Assert.That(vehicles, Has.Length.EqualTo(4));
            Assert.That(prims, Has.Length.EqualTo(8));
            foreach (JsonElement o in vehicles.Concat(prims))
            {
                MotionThing thing = LabMotion.Things.Single(t => t.Name == o.GetProperty("name").GetString());
                Assert.That(o.GetProperty("kind").GetString(), Is.EqualTo(thing.Kind));
                Assert.That(o.GetProperty("lowestAltitude").GetDouble(), Is.EqualTo(thing.Lowest).Within(0.06));
                Assert.That(o.GetProperty("highestAltitude").GetDouble(), Is.EqualTo(thing.Highest).Within(0.06));
                Assert.That(o.GetProperty("waypoints").GetInt32(), Is.EqualTo(thing.Course.Count));
                Assert.That(o.GetProperty("course").GetArrayLength(), Is.EqualTo(thing.Course.Count));
                Assert.That(o.GetProperty("home")[2].GetDouble(), Is.EqualTo(thing.Home.Z).Within(0.06));
            }

            JsonElement spawner = Feature(LabMotion.BotsFeature).GetProperty("objects")[0];
            Assert.That(spawner.GetProperty("bots").GetInt32(), Is.EqualTo(6));
            Assert.That(spawner.GetProperty("highestAltitude").GetDouble(), Is.EqualTo(200.0));
            Assert.That(spawner.GetProperty("course").GetArrayLength(), Is.EqualTo(6));
            Assert.That(spawner.GetProperty("appearance").GetString(), Does.Contain("owner"));

            JsonElement control = Feature(LabMotion.ControlFeature).GetProperty("objects")[0];
            Assert.That(control.GetProperty("chatChannel").GetInt32(), Is.EqualTo(7120));
            Assert.That(control.GetProperty("controls").GetInt32(), Is.EqualTo(18));
        }

        [Test]
        public void TwoBuildsGiveTheSameBytes()
        {
            string directory = Path.Combine(Path.GetTempPath(), "halcyon-map-lab-motion-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                LabBuilt again = LabBuild.Build(LabWorld.ByNumber(0x0c), s_content);
                string first = Path.Combine(directory, "first.oar"), second = Path.Combine(directory, "second.oar");
                OarWriter.Write(first, s_lab.Archive);
                OarWriter.Write(second, again.Archive);
                Assert.That(File.ReadAllBytes(second), Is.EqualTo(File.ReadAllBytes(first)));
                Assert.That(LabManifest.Json(new[] { again }), Is.EqualTo(LabManifest.Json(new[] { s_lab })));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}
