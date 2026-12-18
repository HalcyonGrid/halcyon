using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>
    /// The ride platform (handoff brief 63d, stage A; the owner's request of 2026-11-27): a 2 m box that waits at its home, non-physical, and when started turns physical and drives round trips over the border with a rider
    /// seated or standing on it, in region A on a lane clear of the harness's lanes, the bridge, the path, the trench and the build area, with a script, a hover text and a sign that say what a good ride looks like.
    /// </summary>
    public sealed partial class SeedWorldTests
    {
        private static SceneObjectGroup RidePlatformGroup { get { return Find(A, RidePlatform.PlatformName); } }

        private static string RidePlatformSource()
        {
            return Encoding.UTF8.GetString(s_content.Script("ride-platform"));
        }

        // The platform's box at home, and the box it sweeps along its travel (+x, in global metres: the home is in region A, whose metres are global ones).
        private static float[] RideHomeBox()
        {
            return GlobalBox(RidePlatformGroup.RootPart, A);
        }

        private static float[] RideSweptBox()
        {
            float[] home = RideHomeBox();
            home[3] += RidePlatform.Travel;
            return home;
        }

        [Test]
        public void TheRidePlatformAndItsSignAreInRegionAOnlyOnePrimEach()
        {
            Assert.That(Named(A, "Ride platform").Select(o => o.RootPart.Name), Is.EquivalentTo(new[] { RidePlatform.PlatformName, RidePlatform.SignName }));
            Assert.That(Named(B, "Ride platform"), Is.Empty);
            Assert.That(RidePlatformGroup.GetParts(), Has.Count.EqualTo(1));
            Assert.That(Find(A, RidePlatform.SignName).GetParts(), Has.Count.EqualTo(1));
        }

        [Test]
        public void ThePlatformIsA2mBoxThatWaitsNonPhysicalAndSolidWithNoRotationOwnedByTheTestAccount()
        {
            SceneObjectPart part = RidePlatformGroup.RootPart;

            Assert.That(part.Scale.X, Is.EqualTo(2f));
            Assert.That(part.Scale.Y, Is.EqualTo(2f));
            Assert.That(ShapeKey(part.Shape), Is.EqualTo(ShapeKey(RegionBuilder.Box())), "a plain box");
            Assert.That(part.RotationOffset, Is.EqualTo(Quaternion.Identity));
            Assert.That(part.ObjectFlags & (uint)(PrimFlags.Physics | PrimFlags.Phantom), Is.EqualTo(0u), "it waits at home non-physical and solid: the script turns it physical when it is started");
            Assert.That(part.OwnerID, Is.EqualTo(SeedIdsTestAccount));
            Assert.That(part.CreatorID, Is.EqualTo(SeedIdsTestAccount));
            Assert.That(part.GroupPosition.X, Is.InRange(0f, 255.99f));
            Assert.That(part.GroupPosition.Y, Is.InRange(0f, 255.99f));
        }

        [Test]
        public void TheTopOfThePlatformAtHomeIsAStepAnAvatarClimbsFromTheGround()
        {
            float[] box = RideHomeBox();
            double ground = Land((box[0] + box[3]) / 2.0, (box[1] + box[4]) / 2.0);

            Assert.That(box[2], Is.EqualTo((float)ground).Within(0.001f), "it stands on the ground");
            Assert.That(box[5] - ground, Is.GreaterThan(0.0).And.LessThanOrEqualTo(0.45), "an avatar climbs 0.45 m (the walk field's 0.4 m step is climbed)");
        }

        [Test]
        public void ItHomeIsThirtyMetresWestOfTheBorderAndTheFarEndOfItsTravelThirtyMetresIntoRegionB()
        {
            float[] box = RideHomeBox();
            float centre = (box[0] + box[3]) / 2f;

            Assert.That(256f - centre, Is.InRange(25f, 35f), "about 30 m west of the border at home");
            Assert.That(centre + RidePlatform.Travel - 256f, Is.InRange(25f, 35f), "and about 30 m into region B at the far end");
        }

        [Test]
        public void TheDescriptionIsTheSpeedTheTravelAndTheRoundTripsAsAVectorTheScriptReads()
        {
            string description = RidePlatformGroup.RootPart.Description;
            Match match = Regex.Match(description, @"^<\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*>$");

            Assert.That(match.Success, Is.True, description);
            float[] v = Enumerable.Range(1, 3).Select(i => float.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
            Assert.That(v[0], Is.EqualTo(2f), "2 m/s");
            Assert.That(v[1], Is.EqualTo(RidePlatform.Travel));
            Assert.That(v[2], Is.GreaterThanOrEqualTo(1f), "one or more round trips");
            Assert.That(description.Length, Is.LessThanOrEqualTo(127));

            string source = RidePlatformSource();
            Assert.That(source, Does.Contain("llGetObjectDesc()"));
            Assert.That(source, Does.Contain("(vector)llGetObjectDesc()"));
        }

        [Test]
        public void TheLaneIsClearOfEveryObjectOfBothRegionsAlongTheWholeTravelAndOfTheHarnessLanesTheBridgeThePathTheTrenchAndTheBuildArea()
        {
            float[] swept = RideSweptBox();

            foreach (BuiltRegion region in s_world)
                foreach (SceneObjectGroup group in region.Seeded.Where(o => o.RootPart.Name != RidePlatform.PlatformName))
                    foreach (SceneObjectPart part in group.GetParts())
                        Assert.That(Overlap(swept, GlobalBox(part, region)), Is.False, region.Name + ": " + part.Name + " is in the way of the platform's travel");

            // The harness drives its vehicle on y 112, walks on 122 and the bridge and path lie on 122 and 128: nothing of the platform's lane or its margin reaches y 110 to 130.
            Assert.That(swept[4] + 2f, Is.LessThanOrEqualTo(110f), "a clear 2 m below the harness's lanes (y 110 to 130)");
            // The trench's rim reaches y 115; the build area (A x 150 to 230) ends at y 100.
            Assert.That(swept[4], Is.LessThan((float)TerrainModel.TrenchMinY - (float)TerrainModel.TrenchRim));
            Assert.That(swept[1], Is.GreaterThan((float)TerrainModel.BuildMaxY), "north of the build area, which is kept clear of objects");
        }

        [Test]
        public void TheLandUnderTheWholeTravelAndAMetreEitherSideIsDeadLevelAtLandHeight()
        {
            float[] swept = RideSweptBox();

            for (double x = swept[0] - 1; x <= swept[3] + 1; x += 0.5)
                foreach (double y in new[] { swept[1] - 1, (swept[1] + swept[4]) / 2.0, swept[4] + 1 })
                    Assert.That(Land(x, y), Is.EqualTo(TerrainModel.Land).Within(1e-6), "x " + x + ", y " + y);
        }

        [Test]
        public void ThePlatformAndTheSignSayWhatItIsAndWhatAGoodRideLooksLikeStandingAndSeated()
        {
            string text = RidePlatformGroup.RootPart.Text;
            Assert.That(text.Length, Is.LessThanOrEqualTo(254));
            Assert.That(text, Does.Contain("Sit").And.Contain("click"), "the sit start");
            Assert.That(text, Does.Contain("Touch").And.Contain("/" + RidePlatform.Channel + " go"), "the standing start: the pie menu's Touch, or the chat command");
            Assert.That(text, Does.Contain("within 5 s"), "the delay a standing rider has to step on");
            Assert.That(text, Does.Contain("60 m").And.Contain("2 m/s"));

            SceneObjectPart sign = Find(A, RidePlatform.SignName).RootPart;
            Assert.That(sign.Text.Length, Is.LessThanOrEqualTo(254));
            Assert.That(sign.Text, Does.Contain("Standing").And.Contain("Sitting").And.Contain("border"));
            Assert.That(sign.OwnerID, Is.EqualTo(SeedIdsTestAccount));
            Assert.That(sign.GroupPosition.Y + sign.Scale.Y / 2f + 2f, Is.LessThanOrEqualTo(110f), "clear of the harness's lanes (y 110 to 130)");
            Assert.That(Vector3.Distance(sign.GroupPosition, RidePlatformGroup.RootPart.GroupPosition), Is.LessThanOrEqualTo(8f), "beside the platform, where a rider arrives");
        }

        [Test]
        public void TheScriptIsInThePlatformsInventoryAndItsSourceIsInTheArchive()
        {
            TaskInventoryItem script = RidePlatformGroup.RootPart.TaskInventory.Values.Single();

            Assert.That(script.Name, Is.EqualTo("ride-platform"));
            Assert.That(script.Type, Is.EqualTo((int)AssetType.LSLText));
            Assert.That(script.OwnerID, Is.EqualTo(SeedIdsTestAccount));
            Assert.That(A.Assets.Any(a => a.Id == script.AssetID && Encoding.UTF8.GetString(a.Data) == RidePlatformSource()), Is.True);
        }

        [Test]
        public void TheScriptIsTheOwnersPlatformMoveToTargetInGlobalCoordinatesWithTheRotationLockedAndBuoyancyOne()
        {
            string source = RidePlatformSource();

            Assert.That(source, Does.Contain("llMoveToTarget(targetGlobal - llGetRegionCorner(), TAU);"), "the target is held in global coordinates");
            Assert.That(source, Does.Contain("float TICK = 0.1;"));
            Assert.That(source, Does.Contain("float TAU = 0.3;"));
            Assert.That(source, Does.Contain("homeGlobal = llGetPos() + llGetRegionCorner();"), "its home is global too, so that no restart or run that ends in the other region creeps it");
            Assert.That(source, Does.Contain("llSetStatus(STATUS_ROTATE_X | STATUS_ROTATE_Y | STATUS_ROTATE_Z, FALSE);"));
            Assert.That(source, Does.Contain("llSetBuoyancy(1.0);"));
            Assert.That(source, Does.Contain("llSetStatus(STATUS_PHYSICS, TRUE);"), "physical for the run");
            Assert.That(source, Does.Contain("llSetStatus(STATUS_PHYSICS, FALSE);"), "and non-physical again at home");
            Assert.That(source, Does.Contain("llSetClickAction(CLICK_ACTION_SIT);"));
            Assert.That(source, Does.Contain("llSetSitText(\"Ride\");"));
            Assert.That(source, Does.Contain("llSitTarget("));
        }

        [Test]
        public void TheScriptStartsOnASitOnATouchAndOnTheWordGoOnTheChannelTheHoverTextNames()
        {
            string source = RidePlatformSource();

            Assert.That(source, Does.Contain("integer CHANNEL = " + RidePlatform.Channel + ";"));
            Assert.That(source, Does.Contain("llListen(CHANNEL"));
            Assert.That(source, Does.Contain("\"go\""));
            Assert.That(source, Does.Contain("touch_start("));
            Assert.That(source, Does.Contain("CHANGED_LINK"));
            Assert.That(source, Does.Contain("llAvatarOnSitTarget()"));
            Assert.That(source, Does.Contain("integer TOUCH_SECONDS = 5;"), "the hover text says 5 s");
        }

        [Test]
        public void TheManifestListsThePlatformInRegionAWithItsHomeAndFarEndInGlobalMetresAndNothingInRegionB()
        {
            JsonElement manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(s_output, "manifest.json"))).RootElement;
            JsonElement[] regions = manifest.GetProperty("regions").EnumerateArray().ToArray();

            Assert.That(regions[1].GetProperty("ridePlatform").ValueKind, Is.EqualTo(JsonValueKind.Null));
            JsonElement platform = regions[0].GetProperty("ridePlatform");
            Assert.That(platform.GetProperty("y").GetDouble(), Is.EqualTo(RidePlatformGroup.RootPart.GroupPosition.Y).Within(0.001));
            Assert.That(platform.GetProperty("homeX").GetDouble(), Is.EqualTo(RideHomeBox()[0] + 1.0).Within(0.001));
            Assert.That(platform.GetProperty("farX").GetDouble(), Is.EqualTo(RideHomeBox()[0] + 1.0 + RidePlatform.Travel).Within(0.001));
            Assert.That(platform.GetProperty("channel").GetInt32(), Is.EqualTo(RidePlatform.Channel));
            Assert.That(platform.GetProperty("objects").EnumerateArray().Select(o => o.GetProperty("name").GetString()), Is.EquivalentTo(new[] { RidePlatform.PlatformName, RidePlatform.SignName }));
            Assert.That(platform.GetProperty("objects").EnumerateArray().Any(o => o.GetProperty("physical").GetBoolean()), Is.False);
        }

        [Test]
        public void ThePlatformLoadsIntoRegionAWhereItWasBuiltStillNonPhysicalWithItsScript()
        {
            Scene scene = LoadedRegion(A, out ArchiveLoadResult result);
            try
            {
                // The one where it was built: a captured copy (deploy/compose/seed/captured/) has its name and stands elsewhere.
                SceneObjectGroup loaded = scene.GetEntities().OfType<SceneObjectGroup>().Where(g => g.Name == RidePlatform.PlatformName)
                    .OrderBy(g => Vector3.Distance(g.RootPart.GroupPosition, RidePlatformGroup.RootPart.GroupPosition)).First();
                Assert.That(loaded.RootPart.GroupPosition, Is.EqualTo(RidePlatformGroup.RootPart.GroupPosition));
                Assert.That(loaded.RootPart.Description, Is.EqualTo(RidePlatform.Description));
                Assert.That(loaded.RootPart.ObjectFlags & (uint)PrimFlags.Physics, Is.EqualTo(0u));
                Assert.That(loaded.RootPart.TaskInventory.Values.Select(i => i.Name), Is.EqualTo(new[] { "ride-platform" }));
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}
