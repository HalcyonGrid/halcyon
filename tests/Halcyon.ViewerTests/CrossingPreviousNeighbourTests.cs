using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// What a crossing does when the region on the other side is of an earlier release (ADR 0047: a grid upgrades one region at a time, and every crossing item of 10.1 falls back to the old crossing when the neighbour
    /// is older). Region A is this build's; its neighbour, on the side the setting <c>HALCYON_CROSSING_PREVIOUS</c> gives that release (the first tag west, the second north, the third south: <see cref="CrossingPrevious"/>), is the release's own simulator,
    /// fetched from its GitHub release and run beside A (<see cref="PreviousRelease"/>), on ground that is continuous with A's (<c>SeedBuilder --previous-neighbours</c>). Every scenario of <c>docs/crossings.md</c> that the build's own B runs is run both ways, from A
    /// into the earlier region and back, and the gate is the fall-back: every crossing is <c>clean</c>, and its numbers are within <see cref="PreviousGuard"/>, the limits of the 10.0.x baseline (63a2 and 63c-0) and not the build's own.
    /// One fixture per side, so a run with a tag for that side only; a side with no tag is ignored. The fixtures are in the <c>CrossingMeasurement</c> category (left out of <c>test:viewer</c> as the other crossing measurements are) and in <c>CrossingPrevious</c>,
    /// so that the gate run picks them: <c>dotnet test tests/Halcyon.ViewerTests --filter Category=CrossingPrevious</c>. Run them on a quiet machine, as the others (docs/crossings.md "The check"); the first run needs the network.
    /// </summary>
    [NonParallelizable]
    [Category("CrossingPrevious")]
    public abstract class CrossingPreviousNeighbourTests : CrossingMeasurement
    {
        /// <summary>The open side of region A this fixture's earlier neighbour is on.</summary>
        protected abstract CrossingSide Side { get; }

        private PreviousNeighbour m_neighbour;
        private PreviousRelease m_release;

        protected override CrossingFrame Frame { get { return CrossingFrame.Of(Side); } }

        protected override string PairLabel { get { return m_neighbour.Tag + " " + Side.ToString().ToLowerInvariant(); } }

        protected override string ArtifactName { get { return "previous-" + m_neighbour.Label; } }

        protected override string[] SeedBuilderArguments { get { return new[] { "--previous-neighbours" }; } }

        protected override string NeighbourName { get { return "Measure " + m_neighbour.Tag.Replace('.', '_') + " " + Side.ToString().ToLowerInvariant() + " " + m_blockX; } }

        protected override void BeforeTheRegionsStart()
        {
            IReadOnlyList<PreviousNeighbour> neighbours;
            try
            {
                neighbours = CrossingPrevious.FromEnvironment(typeof(CrossingPreviousNeighbourTests).Assembly.GetName().Version);
            }
            catch (ArgumentException e)
            {
                Assert.Fail(e.Message);
                return;
            }

            m_neighbour = neighbours.FirstOrDefault(n => n.Side == Side);
            if (m_neighbour == null)
                Assert.Ignore(CrossingPrevious.Setting + " names no release for the " + Side.ToString().ToLowerInvariant() + " side of region A (" + (neighbours.Count == 0 ? "it names none" : "it names " + string.Join(", ", neighbours.Select(n => n.Label))) + ").");

            m_release = PreviousRelease.Fetch(m_neighbour.Tag);
        }

        /// <summary>
        /// The first crossing of an object in a region process is slower than the rest (the cold start of the object's transit: the first crossing into a freshly started 10.0.2 region took 0.3 s from the border to its first update, and 0.29 s from the receipt to the add,
        /// where the next ones took 0.03 s and 3 ms; docs/crossings.md "Crossings with an older neighbour"). The regions are warmed with one vehicle crossing each way, which is not recorded (its line is in the test output), so that the gate measures what a running grid does.
        /// </summary>
        internal override Task AfterTheRegionsStart()
        {
            return WarmUpWith(VehicleAt(10));
        }

        protected override Task<ChildProcess> StartNeighbour(Action<Halcyon.Configuration.ConfigSource> configure)
        {
            (int dx, int dy) = Frame.GridOffset;
            string archive = "region-" + Side.ToString().ToLowerInvariant() + ".oar";   // the names SeedBuilder --previous-neighbours writes (its tests pin them)
            return World.StartRegion(m_nameB, m_blockX + dx, config =>
            {
                config.Configs["Startup"].Set("seed_oar", Path.Combine(m_seedDirectory, archive));
                configure(config);
            }, regionY: 1000 + dy, previousRelease: m_release);
        }

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        // ---- on foot ----------------------------------------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task Walking() { AssertWithin(await Measure(Walk), PreviousGuard.Walk); }

        [Test]
        public async Task Running() { AssertRunnersWithin(await Measure(Run), PreviousGuard.Run); }

        [Test]
        public async Task JumpingIntoTheBorder() { AssertRunnersWithin(await Measure(Jump), PreviousGuard.Jump); }

        [Test]
        public async Task Flying() { AssertWithin(await Measure(Fly), PreviousGuard.Fly); }

        [Test]
        public async Task FlyingWithTheBoost() { AssertWithin(await Measure(FlyFast), PreviousGuard.FlyBoosted); }

        /// <summary>A run into this build's region is held to the guard's limits; a run into the earlier region has that region's own burst of speed (<see cref="PreviousGuard.IntoTheEarlierRegion"/>).</summary>
        private static void AssertRunnersWithin(List<CrossingRun> runs, Guard.Limits limits)
        {
            Assert.Multiple(() =>
            {
                AssertWithin(runs.Where(r => r.East).ToList(), PreviousGuard.IntoTheEarlierRegion(limits));
                AssertWithin(runs.Where(r => !r.East).ToList(), limits);
            });
        }

        // ---- on a vehicle -----------------------------------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task AVehicleAt5MetresASecond() { AssertWithin(await Measure(VehicleAt(5)), PreviousGuard.Vehicle5); }

        [Test]
        public async Task AVehicleAt10MetresASecond() { AssertWithin(await Measure(VehicleAt(10)), PreviousGuard.Vehicle10); }

        [Test]
        public async Task AVehicleAt20MetresASecond() { AssertWithin(await Measure(VehicleAt(20)), PreviousGuard.Vehicle20); }

        [Test]
        public async Task AVehicleAt40MetresASecond() { AssertWithin(await Measure(VehicleAt(40)), PreviousGuard.Vehicle40); }

        [Test]
        public async Task AVehicleCrossingAtAnAngle() { AssertWithin(await Measure(VehicleAt(20, 30)), PreviousGuard.VehicleAngled); }

        // ---- on the ride platform ---------------------------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task SeatedOnThePlatform()
        {
            await RidesAreAsRecorded(PlatformRide.Seated, await MeasurePlatform(PlatformRide.Seated));
        }

        [Test]
        public async Task StandingOnThePlatform()
        {
            await RidesAreAsRecorded(PlatformRide.Standing, await MeasurePlatform(PlatformRide.Standing, speed: PlatformSpeed));
        }

        /// <summary>
        /// A ride across the border into a region that never knew riding across one: what happens is the result, not a failure of the harness (docs/crossings.md "Crossings with an older neighbour"). Every session ran (none is <c>harness failed</c>), and the outcomes
        /// are those the documentation records for the earlier release (<see cref="ExpectedPlatformOutcome"/>).
        /// </summary>
        private Task RidesAreAsRecorded(PlatformRide ride, List<CrossingRun> runs)
        {
            Assert.That(runs.Where(r => r.Outcome.StartsWith("harness failed", StringComparison.Ordinal)), Is.Empty, "every session of the ride was made");
            Assert.That(runs.Where(r => !ExpectedPlatformOutcome(ride, r)).Select(r => r.Direction + ": " + r.Outcome), Is.Empty, "outcomes the documentation does not record for the earlier release");
            return Task.CompletedTask;
        }

        /// <summary>
        /// The outcomes of a ride that docs/crossings.md records for an earlier neighbour (10.0.2 and 10.0.1, measured): a seated rider crosses cleanly both ways, and so does a standing rider into the earlier region; the standing rider whose platform
        /// comes out of the earlier region does not carry its rider (the earlier region does not hand the platform and its rider over as one ride): the platform crosses cleanly and the rider stops at the line, is left behind, or sends no more updates, whichever of the
        /// three the session comes to. That is the outcome recorded and guarded, not a clean one.
        /// </summary>
        private static bool ExpectedPlatformOutcome(PlatformRide ride, CrossingRun run)
        {
            if (run.Outcome == "clean")
                return true;
            return ride == PlatformRide.Standing && !run.East
                && (run.Outcome.StartsWith("rider stopped at the line", StringComparison.Ordinal) || run.Outcome.StartsWith("rider left behind", StringComparison.Ordinal) || run.Outcome == "rider: no updates");
        }
    }

    /// <summary>The earlier release the setting names first, on region A's west side (the default, 10.0.2).</summary>
    [TestFixture]
    public class CrossingPreviousWestTests : CrossingPreviousNeighbourTests
    {
        protected override CrossingSide Side { get { return CrossingSide.West; } }
    }

    /// <summary>The earlier release the setting names second, on region A's north side.</summary>
    [TestFixture]
    public class CrossingPreviousNorthTests : CrossingPreviousNeighbourTests
    {
        protected override CrossingSide Side { get { return CrossingSide.North; } }
    }

    /// <summary>The earlier release the setting names third, on region A's south side.</summary>
    [TestFixture]
    public class CrossingPreviousSouthTests : CrossingPreviousNeighbourTests
    {
        protected override CrossingSide Side { get { return CrossingSide.South; } }
    }
}
