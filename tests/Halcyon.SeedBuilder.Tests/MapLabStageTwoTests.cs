using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Halcyon.Data.Null;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>
    /// The map lab, stage 2 (handoff brief 107): the region environments the archives carry (04 night, 05 fog, 06 dusk, 08 fog; 0b and 07 the default), applied through the environment store's own entry
    /// point as an archive load applies them, the 200 lamps of 04, and the two parcel regions' scene. Parcels are not here: an archive carries none (the loader neither reads nor writes land data).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class MapLabStageTwoTests
    {
        private static LabBuilt[] s_lab;
        private static string s_output;
        private static JsonElement s_manifest;

        private static LabBuilt Lab(int number) { return s_lab.Single(l => l.Region.Number == number); }

        [OneTimeSetUp]
        public void Build()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            string content = Path.Combine(directory.FullName, "deploy", "compose", "seed");
            s_lab = LabBuild.Build(new ContentFiles(content));
            s_output = Path.Combine(Path.GetTempPath(), "halcyon-map-lab-two-" + Guid.NewGuid().ToString("N"));
            Program.Run(content, s_output);
            s_manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(s_output, LabWorld.ManifestName))).RootElement;
        }

        [OneTimeTearDown]
        public void Remove()
        {
            if (s_output != null && Directory.Exists(s_output))
                Directory.Delete(s_output, true);
        }

        // ---- who is built -------------------------------------------------------------------------------------

        [Test]
        public void AllThirteenRegionsAreBuiltNow()
        {
            Assert.That(s_lab.Select(l => l.Region.Number), Is.EquivalentTo(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 0x0a, 0x0b, 0x0c, 0x0d }));
            Assert.That(File.Exists(Path.Combine(s_output, "lab-07.oar")) && File.Exists(Path.Combine(s_output, "lab-08.oar")), Is.True);
        }

        // ---- the environments -------------------------------------------------------------------------------------

        private static EnvironmentState Applied(string archiveEntry, out NullDataStore store, out EnvironmentUpdate update, out UUID region)
        {
            store = new NullDataStore();
            region = UUID.Random();
            EnvironmentState state = new EnvironmentState(region, store, id => null);
            Assert.That(state.Load(), Is.True);
            update = state.ApplyArchiveEntry(archiveEntry);
            return state;
        }

        private static string[] WithEnvironment = { "04", "05", "06", "08" };

        [TestCaseSource(nameof(WithEnvironment))]
        public void EachEnvironmentIsAcceptedByTheStoreAsAnArchiveLoadAppliesItAndIsStoredAsAViewerSetsIt(string hex)
        {
            LabBuilt lab = Lab(Convert.ToInt32(hex, 16));
            Assert.That(lab.Archive.EnvironmentXml, Is.Not.Null, hex);

            Applied(lab.Archive.EnvironmentXml, out NullDataStore store, out EnvironmentUpdate update, out UUID region);
            Assert.That(update.Ok, Is.True, update.Message);
            Assert.That(update.Changed, Is.True, "it is not the default day");

            StoredEnvironment row = store.LoadRegionExtEnvironment(region);
            Assert.That(row, Is.Not.Null);
            Assert.That(row.Source, Is.EqualTo(StoredEnvironment.SourceViewer), "what is stored is what a viewer-set environment looks like");
            Assert.That(row.DayCycle, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void EveryDayCycleOfTheLabPassesTheStoresOwnCheck()
        {
            foreach (int number in new[] { 4, 5, 6, 8 })
            {
                SettingsCheck check = SettingsAsset.CheckParsed(LabEnvironments.DayCycle(number));
                Assert.That(check.Ok, Is.True, number + ": " + check.Error);
                Assert.That(check.Kind, Is.EqualTo(SettingsKind.DayCycle));
            }
        }

        [Test]
        public void TheEdgeRegionAndTheOpenParcelRegionHaveTheDefaultEnvironmentAndNoEntry()
        {
            Assert.That(Lab(0x0b).Archive.EnvironmentXml, Is.Null);
            Assert.That(Lab(7).Archive.EnvironmentXml, Is.Null);
            foreach (int number in new[] { 1, 2, 3, 9, 0x0a })
                Assert.That(Lab(number).Archive.EnvironmentXml, Is.Null, number.ToString("x2"));
        }

        [Test]
        public void NightHasNoSunUpInAnyKeyframeAndAMoonUpAndDarkAmbient()
        {
            OSDMap day = LabEnvironments.DayCycle(4);
            List<(double Key, OSDMap Sky)> keyframes = LabEnvironments.SkyKeyframes(day);
            Assert.That(keyframes.Count, Is.GreaterThanOrEqualTo(2));
            foreach ((double key, OSDMap sky) in keyframes)
            {
                Assert.That(LabEnvironments.SunAltitudeDegrees(sky["sun_rotation"]), Is.LessThan(0), "the sun is below the horizon at " + key);
                Assert.That(LabEnvironments.MoonAltitudeDegrees(sky["moon_rotation"]), Is.GreaterThan(5), "a moon is up at " + key);
                OSDMap haze = (OSDMap)sky["legacy_haze"];
                OSDArray ambient = (OSDArray)haze["ambient"];
                Assert.That(ambient.Max(c => c.AsReal()), Is.LessThan(0.3), "dark ambient at " + key);
            }
        }

        [Test]
        public void FogIsDenserThanTheDefaultInTheAirAndInTheWaterWithADaytimeSun()
        {
            OSDMap defaults = DefaultEnvironments.ClearDaySky();
            double defaultHaze = ((OSDMap)defaults["legacy_haze"])["haze_density"].AsReal();
            OSDMap day = LabEnvironments.DayCycle(5);
            foreach ((double key, OSDMap sky) in LabEnvironments.SkyKeyframes(day))
            {
                Assert.That(((OSDMap)sky["legacy_haze"])["haze_density"].AsReal(), Is.GreaterThan(defaultHaze * 3), "dense haze at " + key);
                Assert.That(LabEnvironments.SunAltitudeDegrees(sky["sun_rotation"]), Is.GreaterThan(20), "a daytime sun at " + key);
            }

            OSDMap water = LabEnvironments.WaterOf(day);
            OSDArray fog = (OSDArray)water["water_fog_color"];
            Assert.That(fog[1].AsReal(), Is.GreaterThan(fog[0].AsReal()).And.GreaterThan(fog[2].AsReal()), "a murky green");
            Assert.That(water["water_fog_density"].AsReal(), Is.GreaterThan(DefaultEnvironments.CalmWater()["water_fog_density"].AsReal()));
            Assert.That(LabEnvironments.DayCycle(8).ToString(), Is.EqualTo(day.ToString()), "region 08's fog is the fog of 05");
        }

        [Test]
        public void DuskHasAtLeastFourKeyframesAndItsHighestSunIsAtAbout062OfTheDayAndNoMoreThan15DegreesUp()
        {
            List<(double Key, OSDMap Sky)> keyframes = LabEnvironments.SkyKeyframes(LabEnvironments.DayCycle(6));
            Assert.That(keyframes.Count, Is.GreaterThanOrEqualTo(4));
            (double key, OSDMap sky) highest = keyframes.OrderByDescending(k => LabEnvironments.SunAltitudeDegrees(k.Sky["sun_rotation"])).First();
            Assert.That(highest.key, Is.EqualTo(0.62).Within(0.02));
            Assert.That(LabEnvironments.SunAltitudeDegrees(highest.sky["sun_rotation"]), Is.InRange(5.0, 15.0));
            Assert.That(Math.Abs(highest.key - 0.5), Is.GreaterThan(0.1), "not at the middle of the cycle");
        }

        [Test]
        public void TheFourBlockEnvironmentsAreAllDifferentFromEachOther()
        {
            string[] days = new[] { 4, 5, 6 }.Select(n => LabEnvironments.DayCycle(n).ToString()).Concat(new[] { DefaultEnvironments.DefaultDayCycle().ToString() }).ToArray();
            Assert.That(days, Is.Unique);
        }

        [Test]
        public void TheDuskScriptOverrideAndTheParcelEnvironmentsAreNotInTheArchiveBecauseAnArchiveHasNoPlaceForThem()
        {
            // The archive's environment is the day the region keeps (ExportRegionEnvironment writes it without the script layer, and the load applies the day only): a red water fog set the way llSetEnvironment stores it
            // is not something an archive can carry.
            Assert.That(LabEnvironments.ScriptOverridesOfDusk, Is.Null, "left to the step that applies land and overrides: see the STATUS entry");
        }

        // ---- the lamps ---------------------------------------------------------------------------------------------

        private static IEnumerable<SceneObjectGroup> LampsOf(LabBuilt lab, string feature) { return lab.Records.Where(r => r.Feature == feature).Select(r => r.Group); }

        [Test]
        public void RegionNightHasTwoHundredLampsInASpiralWithDistinctColoursAndTheRangesOfRadiusIntensityAndFalloff()
        {
            LabBuilt night = Lab(4);
            SceneObjectGroup[] spiral = LampsOf(night, LabLamps.Spiral).ToArray();
            Assert.That(spiral.Length, Is.GreaterThanOrEqualTo(200));
            Assert.That(spiral.Select(l => (l.RootPart.Shape.LightColorR, l.RootPart.Shape.LightColorG, l.RootPart.Shape.LightColorB)).Distinct().Count(), Is.EqualTo(spiral.Length), "distinct colours");
            Assert.That(spiral.Min(l => l.RootPart.Shape.LightRadius), Is.EqualTo(0f));
            Assert.That(spiral.Max(l => l.RootPart.Shape.LightRadius), Is.EqualTo(20f));
            Assert.That(spiral.Min(l => l.RootPart.Shape.LightIntensity), Is.LessThanOrEqualTo(0.1f));
            Assert.That(spiral.Max(l => l.RootPart.Shape.LightIntensity), Is.EqualTo(1f));
            Assert.That(spiral.Min(l => l.RootPart.Shape.LightFalloff), Is.LessThanOrEqualTo(0.05f));
            Assert.That(spiral.Max(l => l.RootPart.Shape.LightFalloff), Is.GreaterThanOrEqualTo(1.9f));
            Assert.That(spiral.Select(l => l.RootPart.Shape.LightEntry), Has.All.True);

            // A spiral: the distance from the middle grows with the lamp's number.
            double[] distance = spiral.Select(l => Math.Sqrt(Math.Pow(l.RootPart.GroupPosition.X - 128, 2) + Math.Pow(l.RootPart.GroupPosition.Y - 128, 2))).ToArray();
            Assert.That(distance, Is.Ordered.Ascending);
        }

        [Test]
        public void TheOddLampsAreThereTinyUntexturedPhantomPhysicalOnALinksetChildUnderWaterAndThreeHundredMetresUp()
        {
            LabBuilt night = Lab(4);
            Assert.That(LampsOf(night, LabLamps.Tiny).Any(l => l.RootPart.Scale.X <= 0.011f), Is.True, "tiny");
            Assert.That(LampsOf(night, LabLamps.Untextured).Any(l => l.RootPart.Shape.Textures.DefaultTexture.TextureID == DefaultEnvironments.BlankTexture), Is.True, "untextured");
            Assert.That(LampsOf(night, LabLamps.Phantom).Any(l => (l.RootPart.ObjectFlags & (uint)PrimFlags.Phantom) != 0), Is.True, "phantom");
            Assert.That(LampsOf(night, LabLamps.Physical).Any(l => (l.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0), Is.True, "physical");

            SceneObjectGroup linkset = LampsOf(night, LabLamps.LinksetChild).Single();
            Assert.That(linkset.RootPart.Shape.LightEntry, Is.False, "the root is no light");
            Assert.That(linkset.GetParts().Count(p => p.Shape.LightEntry), Is.EqualTo(1), "a child is");

            SceneObjectGroup under = LampsOf(night, LabLamps.UnderWater).Single();
            Assert.That(under.RootPart.GroupPosition.Z, Is.LessThan((float)night.Water));
            SceneObjectGroup high = LampsOf(night, LabLamps.High).Single();
            Assert.That(high.RootPart.GroupPosition.Z - (float)LabTerrain.GroundAt(night.Heights, high.RootPart.GroupPosition.X, high.RootPart.GroupPosition.Y), Is.EqualTo(300f).Within(0.01));
        }

        [Test]
        public void OnlyRegionNightHasTheSpiral()
        {
            foreach (LabBuilt lab in s_lab.Where(l => l.Region.Number != 4))
                Assert.That(lab.Records.Any(r => r.Feature.StartsWith("lamps/", StringComparison.Ordinal)), Is.False, lab.Region.Name);
        }

        // ---- the parcel regions' scene ---------------------------------------------------------------------------------

        [Test]
        public void TheParcelRegionsCarryTheSharedScenePlacedAsTheBlocksDoAndTheirPlantsAndEdges()
        {
            foreach (int number in new[] { 7, 8 })
            {
                LabBuilt lab = Lab(number);
                Assert.That(lab.Records.Where(r => r.Feature.StartsWith("scene/", StringComparison.Ordinal)).Select(r => (r.Group.RootPart.Name, r.Group.RootPart.GroupPosition, r.Group.RootPart.Scale)),
                    Is.EqualTo(Lab(5).Records.Where(r => r.Feature.StartsWith("scene/", StringComparison.Ordinal)).Select(r => (r.Group.RootPart.Name, r.Group.RootPart.GroupPosition, r.Group.RootPart.Scale))), "placed identically");
                Assert.That(lab.Records.Any(r => r.Feature == LabPlants.Grove), Is.True);
                Assert.That(lab.Records.Count(r => r.Feature == LabPlants.EdgeInside), Is.EqualTo(24), "all four edges of an isolated region");
                Assert.That(lab.Records.Any(r => r.Feature.StartsWith("edge-kit/", StringComparison.Ordinal)), Is.False, "the edge kit is the block's");
            }
            Assert.That(Lab(7).Water, Is.EqualTo(20));
        }

        [Test]
        public void PlantsStandCentredOnTheBoundaryBetweenTwoParcelsThatDifferInTheirEnvironmentsInBothParcelRegions()
        {
            // The parcels split the region at x 128 and y 128 (the quadrants of the brief); a plant centred on each of the two lines.
            foreach (int number in new[] { 7, 8 })
            {
                LabRecord[] onLine = Lab(number).Records.Where(r => r.Feature == LabPlants.ParcelBoundary).ToArray();
                Assert.That(onLine.Length, Is.GreaterThanOrEqualTo(2));
                Assert.That(onLine.Any(r => Math.Abs(r.Group.RootPart.GroupPosition.X - 128f) < 0.001f), Is.True, "on the north-south line");
                Assert.That(onLine.Any(r => Math.Abs(r.Group.RootPart.GroupPosition.Y - 128f) < 0.001f), Is.True, "on the east-west line");
                Assert.That(onLine.Select(r => r.Group.GetParts().Count), Has.All.EqualTo(1));
            }
        }

        // ---- the manifest ---------------------------------------------------------------------------------------------

        [Test]
        public void TheManifestDescribesEachRegionsEnvironmentAndHoldsAllThirteenRegions()
        {
            JsonElement[] regions = s_manifest.GetProperty("regions").EnumerateArray().ToArray();
            Assert.That(regions.Length, Is.EqualTo(13));
            JsonElement Of(string hex) { return regions.Single(r => r.GetProperty("number").GetString() == hex); }

            Assert.That(Of("0b").GetProperty("environment").GetProperty("kind").GetString(), Is.EqualTo("default"));
            Assert.That(Of("04").GetProperty("environment").GetProperty("kind").GetString(), Is.EqualTo("night"));
            Assert.That(Of("05").GetProperty("environment").GetProperty("kind").GetString(), Is.EqualTo("fog"));
            Assert.That(Of("06").GetProperty("environment").GetProperty("kind").GetString(), Is.EqualTo("dusk"));
            Assert.That(Of("08").GetProperty("environment").GetProperty("kind").GetString(), Is.EqualTo("fog"));
            Assert.That(Of("06").GetProperty("environment").GetProperty("highestSunKeyframe").GetDouble(), Is.EqualTo(0.62).Within(0.02));
            Assert.That(Of("04").GetProperty("environment").GetProperty("skyKeyframes").GetInt32(), Is.GreaterThanOrEqualTo(2));
        }
    }
}
