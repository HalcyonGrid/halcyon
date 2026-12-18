using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.IntegrationTests.Viewer;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>
    /// The ground beside region A for the crossing harness's earlier neighbours (handoff brief 123 item A9): <c>region-west.oar</c>, <c>region-north.oar</c> and <c>region-south.oar</c>, written by <c>--previous-neighbours</c> and not part of the
    /// seed world of a grid. Each is the one height field over its own place, so the ground is continuous with region A's at the shared edge, and the lanes of the harness's scenarios (<see cref="CrossingFrame"/>) are level ground and clear of
    /// region A's objects.
    /// </summary>
    public sealed partial class SeedWorldTests
    {
        private static BuiltRegion[] s_neighbours;

        /// <summary>Where the earlier neighbours' archives are written for a load (a directory of their own: the seed world's output has none of them).</summary>
        private static string s_neighbourOutput;

        private static BuiltRegion[] Neighbours { get { return s_neighbours ??= SeedWorld.BuildPreviousNeighbours(s_content); } }

        private static BuiltRegion NeighbourOn(CrossingSide side)
        {
            return Neighbours[side == CrossingSide.West ? 0 : side == CrossingSide.North ? 1 : 2];
        }

        private static readonly CrossingSide[] OpenSides = { CrossingSide.West, CrossingSide.North, CrossingSide.South };

        /// <summary>The lanes of the harness (the frame's Y): the bridge lane of the walk, run, fly and jump, the vehicle lane, and the ride platform's.</summary>
        private const double BridgeLane = 122, VehicleLane = 112;

        /// <summary>The ride platform's lane: 80, and 100 on the west, where the beach's slope at 80 left a rider that was teleported over the deck in the air.</summary>
        private static double PlatformLaneOn(CrossingSide side) { return side == CrossingSide.West ? 100 : 80; }

        [Test]
        public void TheEarlierNeighboursAreWrittenOnlyWhenAskedForAndAreNotInTheManifest()
        {
            Assert.That(File.Exists(Path.Combine(s_output, SeedWorld.RegionWestArchive)), Is.False, "the seed world of a grid has no neighbours of earlier releases");
            Assert.That(File.ReadAllText(Path.Combine(s_output, "manifest.json")), Does.Not.Contain("Test Region West"));

            string directory = Path.Combine(Path.GetTempPath(), "halcyon-seed-neighbours-" + Guid.NewGuid().ToString("N"));
            try
            {
                Assert.That(Program.Main(new[] { "--content", Path.Combine(s_root, "deploy", "compose", "seed"), "--output", directory, "--previous-neighbours" }), Is.EqualTo(0));

                foreach (string name in new[] { SeedWorld.RegionWestArchive, SeedWorld.RegionNorthArchive, SeedWorld.RegionSouthArchive, "region-a.oar", "region-b.oar" })
                    Assert.That(File.Exists(Path.Combine(directory, name)), Is.True, name);
                Assert.That(File.ReadAllText(Path.Combine(directory, "manifest.json")), Does.Not.Contain("Test Region West"), "the manifest is the seed world's: two regions");
            }
            finally
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, true);
            }
        }

        [Test]
        public void EachEarlierNeighbourIsTheGroundAndNothingElseInTheFormOfTheArchivesEarlierReleasesRead()
        {
            string directory = Path.Combine(Path.GetTempPath(), "halcyon-seed-neighbours-form-" + Guid.NewGuid().ToString("N"));
            try
            {
                Program.WritePreviousNeighbours(Path.Combine(s_root, "deploy", "compose", "seed"), directory);

                foreach (BuiltRegion region in Neighbours)
                {
                    Dictionary<string, byte[]> entries = ReadArchive(Path.Combine(directory, region.ArchiveName));

                    // The form of 10.0.x's own seed archives (archive.xml 0.8 with a terrains/NAME.r32 of 256 by 256 single-precision heights, no settings, no objects): what the 10.0 releases read.
                    Assert.That(entries.Keys.OrderBy(k => k, StringComparer.Ordinal), Is.EqualTo(new[] { "archive.xml", "terrains/" + region.Name + ".r32" }), region.Name);
                    string control = System.Text.Encoding.ASCII.GetString(entries["archive.xml"]);
                    Assert.That(control, Does.Contain("major_version=\"0\"").And.Contain("minor_version=\"8\""), region.Name);
                    Assert.That(control, Does.Contain("<size_in_meters>256,256</size_in_meters>"), region.Name);
                    Assert.That(entries["terrains/" + region.Name + ".r32"], Has.Length.EqualTo(256 * 256 * 4), region.Name);
                }
            }
            finally
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, true);
            }
        }

        [Test]
        public void EachEarlierNeighbourLoadsAsARegionWithItsOwnLand()
        {
            s_neighbourOutput = Path.Combine(Path.GetTempPath(), "halcyon-seed-neighbours-load-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (BuiltRegion region in Neighbours)
                    OarWriter.Write(Path.Combine(s_neighbourOutput, region.ArchiveName), region);

                foreach (BuiltRegion region in Neighbours)
                {
                    Scene scene = LoadedRegion(region, out ArchiveLoadResult result);
                    try
                    {
                        Assert.That(result.Failed, Is.False, region.Name);
                        Assert.That(scene.CountAllObjects(), Is.EqualTo(0), region.Name);
                        Assert.That(scene.Heightmap[100, 100], Is.EqualTo(region.Heights[100, 100]).Within(0.001), region.Name);
                        Assert.That(scene.Heightmap[255, 17], Is.EqualTo(region.Heights[255, 17]).Within(0.001), region.Name);
                    }
                    finally
                    {
                        SceneHelper.TearDownScene(scene);
                    }
                }
            }
            finally
            {
                if (Directory.Exists(s_neighbourOutput))
                    Directory.Delete(s_neighbourOutput, true);
                s_neighbourOutput = null;
            }
        }

        [Test]
        public void TheGroundOfEachNeighbourIsContinuousWithRegionAsAtTheSharedEdge([ValueSource(nameof(OpenSides))] CrossingSide side)
        {
            BuiltRegion neighbour = NeighbourOn(side);

            // The steepest the land is, 0.46 m for each metre (A's hill): the ground one metre over the edge is at most that far from the last metre of the other region.
            for (int along = 0; along < TerrainModel.Size; along++)
            {
                (float a, float n) = side switch
                {
                    CrossingSide.West => (A.Heights[0, along], neighbour.Heights[255, along]),
                    CrossingSide.North => (A.Heights[along, 255], neighbour.Heights[along, 0]),
                    _ => (A.Heights[along, 0], neighbour.Heights[along, 255]),
                };
                Assert.That(n, Is.EqualTo(a).Within(0.5), side + " at " + along);
            }
        }

        [Test]
        public void TheFeaturesOfRegionAsEdgesGoOnIntoTheNeighbourSoTheSeamsAreNotCliffs()
        {
            // The beach at A's south-west corner slopes down below the water and goes on into the regions west and south of it (the hill in the north-west ends at A's own edge).
            Assert.That(NeighbourOn(CrossingSide.West).Heights[255, 0], Is.LessThan(20f).And.GreaterThan(15f), "the beach reaches the west region's south-east corner");
            Assert.That(NeighbourOn(CrossingSide.South).Heights[0, 255], Is.LessThan(20f).And.GreaterThan(15f), "and the south region's north-west corner");
        }

        // The longest the harness goes in region A and in the neighbour on a lane: how far before the border a scenario starts (the 40 m/s vehicle at 150 m on the vehicle lane, the boosted flight at 90 on the bridge lane) and how far past it it is taken
        // (48 m for the vehicle at 40 m/s; the platform at 20 m/s goes 85 m out).
        private static IEnumerable<(double Lane, double From, double To)> LaneSegmentsInRegionA(CrossingSide side)
        {
            yield return (BridgeLane, 256 - 90, 256);
            yield return (VehicleLane, 256 - 150, 256);
            yield return (PlatformLaneOn(side), 256 - 60, 256);
        }

        [Test]
        public void TheLanesAreLevelLandInRegionAAndInTheNeighbourOnEverySide([ValueSource(nameof(OpenSides))] CrossingSide side)
        {
            CrossingFrame frame = CrossingFrame.Of(side);

            foreach ((double lane, double from, double to) in LaneSegmentsInRegionA(side))
            {
                const double tolerance = 0.001;
                for (double x = from; x <= to; x += 1.0)
                {
                    (double lx, double ly) = frame.Local(false, x, lane);
                    Assert.That(TerrainModel.HeightAt(0, 0, lx, ly), Is.EqualTo(TerrainModel.Land).Within(tolerance), side + " lane " + lane + " in A at " + x);
                }
                for (double along = 0; along <= 90; along += 1.0)
                {
                    (double lx, double ly) = frame.Local(true, along, lane);
                    BuiltRegion region = NeighbourOn(side);
                    Assert.That(region.Heights[(int)Math.Min(255, Math.Floor(lx)), (int)Math.Min(255, Math.Floor(ly))], Is.EqualTo(TerrainModel.Land).Within(tolerance), side + " lane " + lane + " in the neighbour at " + along);
                }
            }
        }

        [Test]
        public void NothingOfRegionAIsWithin3mOfALaneOnTheWestNorthAndSouthSides([ValueSource(nameof(OpenSides))] CrossingSide side)
        {
            CrossingFrame frame = CrossingFrame.Of(side);
            // The tiles of the border path (0.2 m high, along y 128) cross the north and south lanes: no scenario puts a body on foot there (a walk, run, jump or flight to the north starts at y 166 or more, one to the south at y 90 or less),
            // and a vehicle passes over them at its hover height. Everything else is to be clear.
            List<float[]> boxes = A.Objects.SelectMany(o => o.GetParts()).Where(p => !p.Name.StartsWith("Border path", StringComparison.Ordinal)).Select(SweptBox).ToList();

            foreach ((double lane, double from, double to) in LaneSegmentsInRegionA(side))
            {
                for (double x = from; x <= to; x += 0.5)
                {
                    (double lx, double ly) = frame.Local(false, x, lane);
                    foreach (float[] b in boxes)
                    {
                        double dx = Math.Max(Math.Max(b[0] - lx, lx - b[3]), 0.0), dy = Math.Max(Math.Max(b[1] - ly, ly - b[4]), 0.0);
                        Assert.That(Math.Sqrt(dx * dx + dy * dy), Is.GreaterThanOrEqualTo(3.0), side + " lane " + lane + " at " + x + " (" + lx + ", " + ly + ") is within 3 m of an object's box " + string.Join(",", b));
                    }
                }
            }
        }
    }
}
