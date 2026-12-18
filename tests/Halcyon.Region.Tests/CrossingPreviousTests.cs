using System;
using System.Linq;
using Halcyon.IntegrationTests.Viewer;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The rules of the crossing harness's earlier neighbours (handoff brief 123 item A9, docs/crossings.md "Crossings with an older neighbour"): the setting <c>HALCYON_CROSSING_PREVIOUS</c>, the side each release takes, what is refused, and the frame
    /// that puts a neighbour on any side into the one the measurements are written in (a neighbour to the east of region A).
    /// </summary>
    [TestFixture]
    public class CrossingPreviousTests
    {
        private static readonly Version Build = new Version(10, 1, 0, 0);

        [Test]
        public void TheDefaultIsTheLatestPatchOfThePreviousMinorOnTheWest()
        {
            var neighbours = CrossingPrevious.Parse(null, Build);

            Assert.That(neighbours, Is.EqualTo(new[] { new PreviousNeighbour("10.0.2", CrossingSide.West) }));
        }

        [TestCase("")]
        [TestCase("   ")]
        public void AnEmptySettingIsNoEarlierNeighbourAtAll(string setting)
        {
            Assert.That(CrossingPrevious.Parse(setting, Build), Is.Empty);
        }

        [Test]
        public void TheTagsTakeTheOpenSidesInOrderWestThenNorthThenSouth()
        {
            var neighbours = CrossingPrevious.Parse("10.0.2, 10.0.1,10.0.0", Build);

            Assert.That(neighbours.Select(n => (n.Tag, n.Side)), Is.EqualTo(new[] { ("10.0.2", CrossingSide.West), ("10.0.1", CrossingSide.North), ("10.0.0", CrossingSide.South) }));
            Assert.That(neighbours.Select(n => n.Label), Is.EqualTo(new[] { "10.0.2-west", "10.0.1-north", "10.0.0-south" }));
        }

        [Test]
        public void TwoTagsLeaveTheSouthSideWithNoRegion()
        {
            var neighbours = CrossingPrevious.Parse("10.0.2,10.0.1", Build);

            Assert.That(neighbours.Select(n => n.Side), Is.EqualTo(new[] { CrossingSide.West, CrossingSide.North }));
        }

        [Test]
        public void MoreThanThreeTagsAreRefused()
        {
            ArgumentException refused = Assert.Throws<ArgumentException>(() => CrossingPrevious.Parse("10.0.3,10.0.2,10.0.1,10.0.0", Build));

            Assert.That(refused.Message, Does.Contain("at most 3"));
        }

        [Test]
        public void ATagListedTwiceIsRefused()
        {
            ArgumentException refused = Assert.Throws<ArgumentException>(() => CrossingPrevious.Parse("10.0.2,10.0.1,10.0.2", Build));

            Assert.That(refused.Message, Does.Contain("10.0.2 twice"));
        }

        [TestCase("10.1.0", Description = "the build itself")]
        [TestCase("10.1.1", Description = "a patch of the build's minor that the build is not past")]
        [TestCase("10.2.0")]
        [TestCase("11.0.0")]
        public void ATagThatIsNotEarlierThanTheBuildIsRefused(string tag)
        {
            ArgumentException refused = Assert.Throws<ArgumentException>(() => CrossingPrevious.Parse(tag, Build));

            Assert.That(refused.Message, Does.Contain("not an earlier version"));
        }

        [Test]
        public void ARefusedTagInTheMiddleOfTheListRefusesTheWholeSetting()
        {
            Assert.Throws<ArgumentException>(() => CrossingPrevious.Parse("10.0.2,10.1.0", Build));
        }

        [TestCase("v10.0.2")]
        [TestCase("10.0")]
        [TestCase("10.0.2-rc.1")]
        [TestCase("10.0.x")]
        [TestCase("latest")]
        [TestCase("10.0.02")]
        public void ATagThatIsNotAReleaseNumberIsRefused(string tag)
        {
            ArgumentException refused = Assert.Throws<ArgumentException>(() => CrossingPrevious.Parse(tag, Build));

            Assert.That(refused.Message, Does.Contain("not a release tag"));
        }

        [TestCase("10.0.2,")]
        [TestCase(",10.0.2")]
        [TestCase("10.0.2,,10.0.1")]
        public void AnEmptyEntryIsRefused(string setting)
        {
            ArgumentException refused = Assert.Throws<ArgumentException>(() => CrossingPrevious.Parse(setting, Build));

            Assert.That(refused.Message, Does.Contain("empty entry"));
        }

        [Test]
        public void ThePatchOfTheBuildDoesNotMatterToWhatIsEarlier()
        {
            // 10.1.0 is being worked towards: a build of the minor's later patch still has the whole of 10.0.x and 10.1.0 behind it.
            Assert.That(CrossingPrevious.Parse("10.1.0", new Version(10, 1, 1, 0)).Single().Tag, Is.EqualTo("10.1.0"));
        }

        // ---- the frame ---------------------------------------------------------------------------------------------------------------------------------------------

        private static readonly CrossingSide[] Sides = { CrossingSide.East, CrossingSide.West, CrossingSide.North, CrossingSide.South };

        [TestCase(CrossingSide.East, 300.0, 120.0, 300.0, 120.0)]
        [TestCase(CrossingSide.West, -40.0, 120.0, 296.0, 120.0)]
        [TestCase(CrossingSide.North, 120.0, 300.0, 300.0, 47.0)]
        [TestCase(CrossingSide.South, 120.0, -40.0, 296.0, 47.0)]
        public void ANeighbourOnAnySideIsBeyondTheBorderAt256InTheFrame(CrossingSide side, double globalX, double globalY, double frameX, double frameY)
        {
            (double x, double y) = CrossingFrame.Of(side).ToFrame(globalX, globalY);

            Assert.That(x, Is.EqualTo(frameX).Within(1e-9));
            Assert.That(y, Is.EqualTo(frameY).Within(1e-9));
        }

        [Test]
        public void RegionAIsAt0To256AlongTheTravelInTheFrameOnEverySide([ValueSource(nameof(Sides))] CrossingSide side)
        {
            CrossingFrame frame = CrossingFrame.Of(side);

            foreach ((double gx, double gy) in new[] { (0.0, 0.0), (255.0, 0.0), (0.0, 255.0), (255.0, 255.0), (128.0, 77.0) })
                Assert.That(frame.ToFrame(gx, gy).X, Is.InRange(0.0, 256.0), side + " x of " + gx + "," + gy);
        }

        [Test]
        public void TheFrameIsItsOwnInverse([ValueSource(nameof(Sides))] CrossingSide side)
        {
            CrossingFrame frame = CrossingFrame.Of(side);

            (double fx, double fy) = frame.ToFrame(37.5, 211.25);
            (double gx, double gy) = frame.ToGlobal(fx, fy);

            Assert.That(gx, Is.EqualTo(37.5).Within(1e-9));
            Assert.That(gy, Is.EqualTo(211.25).Within(1e-9));
        }

        [Test]
        public void AVelocityAlongTheTravelIsAlongPlusXInTheFrame()
        {
            Assert.That(CrossingFrame.West.VelocityToFrame(-3, 0), Is.EqualTo((3.0, 0.0)));
            Assert.That(CrossingFrame.North.VelocityToFrame(0, 3), Is.EqualTo((3.0, 0.0)));
            Assert.That(CrossingFrame.South.VelocityToFrame(0, -3), Is.EqualTo((3.0, 0.0)));
            Assert.That(CrossingFrame.East.VelocityToFrame(3, 1), Is.EqualTo((3.0, 1.0)));
            Assert.That(CrossingFrame.North.VelocityToFrame(1, 3), Is.EqualTo((3.0, 1.0)), "the frame's Y of a northward crossing is the world's east");
        }

        [TestCase(CrossingSide.East, 0.0)]
        [TestCase(CrossingSide.West, Math.PI)]
        [TestCase(CrossingSide.North, Math.PI / 2)]
        [TestCase(CrossingSide.South, -Math.PI / 2)]
        public void TheHeadingOfTheTravelIsTheDirectionOfTheNeighbour(CrossingSide side, double expected)
        {
            Assert.That(CrossingFrame.Of(side).GlobalYaw(0.0), Is.EqualTo(expected).Within(1e-9));
        }

        [TestCase(CrossingSide.East, Math.PI, Math.PI)]
        [TestCase(CrossingSide.West, Math.PI, 0.0)]
        [TestCase(CrossingSide.North, Math.PI, -Math.PI / 2)]
        [TestCase(CrossingSide.South, Math.PI, Math.PI / 2)]
        public void TheHeadingBackToRegionAIsTheOppositeDirection(CrossingSide side, double frameYaw, double expected)
        {
            Assert.That(Math.Cos(CrossingFrame.Of(side).GlobalYaw(frameYaw) - expected), Is.EqualTo(1.0).Within(1e-9));
        }

        [Test]
        public void TheLanesOfTheWestSideAreRegionAsOwnLanesContinued()
        {
            // The bridge lane is y 122 in the frame: on the west side that is y 122 in both regions, 20 m before the border is A's x 20, and the neighbour's x 256 - 14 for 14 m past it.
            Assert.That(CrossingFrame.West.Local(false, 236.0, 122.0), Is.EqualTo((20.0, 122.0)));
            Assert.That(CrossingFrame.West.Local(true, 14.0, 122.0), Is.EqualTo((242.0, 122.0)));
        }

        [Test]
        public void TheLanesOfTheNorthSideAreTheColumnsOfRegionAThatAreClearOfItsObjects()
        {
            // The bridge lane (122) is region A's column x 195, the vehicle lane (112) is x 185, the platform's lane (80) is x 153; 20 m before the border is A's y 236, and 14 m past it is the neighbour's y 14.
            Assert.That(CrossingFrame.North.Local(false, 236.0, 122.0), Is.EqualTo((195.0, 236.0)));
            Assert.That(CrossingFrame.North.Local(true, 14.0, 112.0), Is.EqualTo((185.0, 14.0)));
            Assert.That(CrossingFrame.North.Local(false, 226.0, 80.0), Is.EqualTo((153.0, 226.0)));
        }

        [Test]
        public void TheLanesOfTheSouthSideAreTheSameColumnsAndTheTravelIsSouth()
        {
            Assert.That(CrossingFrame.South.Local(false, 236.0, 122.0), Is.EqualTo((195.0, 20.0)));
            Assert.That(CrossingFrame.South.Local(true, 14.0, 112.0), Is.EqualTo((185.0, 242.0)));
        }

        [Test]
        public void TheEastSideIsTheIdentity()
        {
            Assert.That(CrossingFrame.East.Local(false, 236.0, 122.0), Is.EqualTo((236.0, 122.0)));
            Assert.That(CrossingFrame.East.Local(true, 14.0, 122.0), Is.EqualTo((14.0, 122.0)));
            Assert.That(CrossingFrame.East.ToFrame(300.5, 12.25), Is.EqualTo((300.5, 12.25)));
        }

        [Test]
        public void AStartInEitherRegionIsInsideItsRegionOnEverySide([ValueSource(nameof(Sides))] CrossingSide side)
        {
            CrossingFrame frame = CrossingFrame.Of(side);

            foreach (bool inNeighbour in new[] { false, true })
            {
                (double x, double y) = frame.Local(inNeighbour, 90.0, 122.0);
                Assert.That(x, Is.InRange(0.0, 256.0), side + " x");
                Assert.That(y, Is.InRange(0.0, 256.0), side + " y");
            }
        }
    }
}
