using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>The trench under the border path at the seam (handoff brief 58, stage 2): a fall through the path at the crossing drops the avatar 5 m to a floor it can see, and a ramp lets it walk out.</summary>
    public sealed partial class SeedWorldTests
    {
        private const double SeamX = 256.0;

        // The height of the land on the path's line at global x (the model; the archives are read in the tests that say so).
        private static double OnThePath(double globalX)
        {
            return globalX < SeamX ? TerrainModel.HeightAt(0, globalX, SeedWorld.PathY) : TerrainModel.HeightAt(1, globalX - SeamX, SeedWorld.PathY);
        }

        private static double Land(double globalX, double y)
        {
            return globalX < SeamX ? TerrainModel.HeightAt(0, globalX, y) : TerrainModel.HeightAt(1, globalX - SeamX, y);
        }

        [Test]
        public void TheLandAlongThePathOnBothSidesOfTheTrenchIsDeadLevelAtLandHeight()
        {
            // No feature of the land but the trench reaches the path at the seam (stage 0 (d) of brief 58): clear of the trench the land is exactly level.
            for (double x = 200; x <= 227; x += 1)
                Assert.That(OnThePath(x), Is.EqualTo(25.0).Within(1e-9), "x " + x);
            for (double x = 270; x <= 300; x += 1)
                Assert.That(OnThePath(x), Is.EqualTo(25.0).Within(1e-9), "x " + x);
        }

        [Test]
        public void TheTrenchIsAtLeast16mAlongThePathAndAtLeast20mAcrossAndFiveMetresDeepWithAFlatFloorCentredOnTheSeam()
        {
            const double floor = 25.0 - 5.0;

            // Along the path (y 128): the floor runs from 8 m west of the border to 8 m east of it, flat.
            double west = double.NaN, east = double.NaN;
            for (double x = 200; x <= 300; x += 0.25)
            {
                if (Math.Abs(OnThePath(x) - floor) < 1e-6)
                {
                    if (double.IsNaN(west))
                        west = x;
                    east = x;
                }
            }
            Assert.That(east - west, Is.GreaterThanOrEqualTo(16.0), "the floor along the path");
            Assert.That(west, Is.LessThanOrEqualTo(SeamX - 8.0));
            Assert.That(east, Is.GreaterThanOrEqualTo(SeamX + 8.0));

            // Across it (x at the seam, global 256): from y 118 to 138.
            double south = double.NaN, north = double.NaN;
            for (double y = 90; y <= 170; y += 0.25)
            {
                if (Math.Abs(Land(SeamX, y) - floor) < 1e-6)
                {
                    if (double.IsNaN(south))
                        south = y;
                    north = y;
                }
            }
            Assert.That(north - south, Is.GreaterThanOrEqualTo(20.0), "the floor across the path");
            Assert.That(south, Is.LessThanOrEqualTo(SeedWorld.PathY - 10.0));
            Assert.That(north, Is.GreaterThanOrEqualTo(SeedWorld.PathY + 10.0));

            // Flat: every point of the 16 by 20 floor is at the floor height, on both sides of the seam.
            for (double x = SeamX - 8; x <= SeamX + 8; x += 1)
                for (double y = 118; y <= 138; y += 1)
                    Assert.That(Land(x, y), Is.EqualTo(floor).Within(1e-6), x + "," + y);

            // Never deeper than 5 m anywhere.
            for (double x = 200; x <= 300; x += 1)
                for (double y = 90; y <= 170; y += 1)
                    Assert.That(Land(x, y), Is.GreaterThanOrEqualTo(floor - 1e-9), x + "," + y);
        }

        [Test]
        public void TheTrenchIsInBothArchivesAndTheSeamStillMatchesAcrossIt()
        {
            float[,] west = ReadTerrain(Oar(A));
            float[,] east = ReadTerrain(Oar(B));

            for (int x = 248; x <= 255; x++)
                for (int y = 118; y <= 138; y++)
                    Assert.That(west[x, y], Is.EqualTo(20f).Within(0.001), "A " + x + "," + y);
            for (int x = 0; x <= 8; x++)
                for (int y = 118; y <= 138; y++)
                    Assert.That(east[x, y], Is.EqualTo(20f).Within(0.001), "B " + x + "," + y);

            // The seam is one height field: the trench is the same on both sides of it, row by row.
            for (int y = 0; y < 256; y++)
                Assert.That(Math.Abs(west[255, y] - east[0, y]), Is.LessThanOrEqualTo(0.1), "row " + y);
        }

        [Test]
        public void ARampOfTheLandWalksOutOfTheTrenchAtItsWestEndAtAWalkableSlope()
        {
            // From the floor at the west end of the floor (global 248, y 128) west to where the land is level again: it only rises, never more than 0.4 m for each metre.
            double previous = OnThePath(248);
            Assert.That(previous, Is.EqualTo(20.0).Within(1e-6));
            double steepest = 0;
            for (double x = 247; x >= 220; x -= 1)
            {
                double height = OnThePath(x);
                Assert.That(height, Is.GreaterThanOrEqualTo(previous - 1e-9), "it only rises going west, at " + x);
                steepest = Math.Max(steepest, height - previous);
                previous = height;
            }

            TestContext.Out.WriteLine("the steepest metre of the walk-out ramp: {0:0.000} m", steepest);
            Assert.That(steepest, Is.LessThanOrEqualTo(0.4));
            Assert.That(previous, Is.EqualTo(25.0).Within(1e-9), "back at land level");
        }

        [Test]
        public void EveryTileOfThePathThatCrossesTheTrenchIsASolidPrimAtThePathHeightSoThePathStaysLevel()
        {
            SceneObjectGroup[] tiles = A.Objects.Concat(B.Objects).Where(o => o.RootPart.Name.StartsWith("Border path ", StringComparison.Ordinal)).ToArray();
            int over = 0;
            foreach (SceneObjectGroup tile in tiles)
            {
                SceneObjectPart part = tile.RootPart;
                double bottom = part.GroupPosition.Z - part.Scale.Z / 2.0;
                double top = part.GroupPosition.Z + part.Scale.Z / 2.0;
                Assert.That(bottom, Is.EqualTo(25.0).Within(0.001), part.Name + ": the underside is at land level, as before the trench");
                Assert.That(top, Is.EqualTo(25.2).Within(0.001), part.Name);
                Assert.That(part.Scale.Y, Is.GreaterThanOrEqualTo(4f), part.Name);
                Assert.That((part.ObjectFlags & (uint)(PrimFlags.Phantom | PrimFlags.Physics)), Is.EqualTo(0u), part.Name + " is solid and fixed");

                // Whether it crosses a place where the land is below the path.
                double x0 = part.GroupPosition.X - part.Scale.X / 2.0 + (tile.RootPart.Name.Contains(" B ") ? SeamX : 0);
                double x1 = x0 + part.Scale.X;
                bool crosses = false;
                for (double x = x0; x <= x1; x += 0.5)
                    crosses |= OnThePath(x) < 24.9;
                if (crosses)
                    over++;
            }

            Assert.That(over, Is.GreaterThanOrEqualTo(2), "the path crosses the trench on tiles of both regions");
        }

        [Test]
        public void TheTilesOverTheSeamSayThePathCrossesTheBorderOverATrenchAndWhereAFallingAvatarLands()
        {
            SceneObjectGroup[] overSeam =
            {
                A.Objects.Single(o => o.RootPart.Name.StartsWith("Border path A ", StringComparison.Ordinal) && Math.Abs(o.RootPart.GroupPosition.X + o.RootPart.Scale.X / 2.0 - 256.0) < 0.001),
                B.Objects.Single(o => o.RootPart.Name.StartsWith("Border path B ", StringComparison.Ordinal) && Math.Abs(o.RootPart.GroupPosition.X - o.RootPart.Scale.X / 2.0) < 0.001),
            };
            foreach (SceneObjectGroup tile in overSeam)
            {
                Assert.That(tile.RootPart.Text, Is.EqualTo("The path crosses the border over a trench 5 m deep: if you fall through at the crossing, you land in the trench."), tile.Name);
                Assert.That(tile.RootPart.Text.Length, Is.LessThanOrEqualTo(254));
            }
        }

        [Test]
        public void NothingOfTheWorldButThePathIsInTheTrenchOrOnItsSlopesAndTheMarkersAndTheBallAreStillNearTheBorder()
        {
            foreach (BuiltRegion region in s_world)
            {
                double shift = region.Column * SeamX;
                foreach (SceneObjectGroup group in region.Objects.Where(o => !o.RootPart.Name.StartsWith("Border path ", StringComparison.Ordinal) && (!o.RootPart.Name.StartsWith("Crossing bridge ", StringComparison.Ordinal) || o.RootPart.Name == "Crossing bridge sign")))
                {
                    foreach (SceneObjectPart part in group.GetParts())
                    {
                        Vector3 centre = part.GroupPosition + part.OffsetPosition;
                        double reach = Math.Max(part.Scale.X, part.Scale.Y) / 2.0 + 1.0;
                        for (double dx = -reach; dx <= reach; dx += 0.5)
                            for (double dy = -reach; dy <= reach; dy += 0.5)
                                Assert.That(Land(shift + centre.X + dx, centre.Y + dy), Is.GreaterThanOrEqualTo(24.99), group.Name + " is in or at the trench (" + region.Name + " " + (centre.X + dx) + "," + (centre.Y + dy) + ")");
                    }
                }
            }

            // Still where a walker crossing finds them: both markers within 16 m of the seam and beside the path, and the ball a few metres from it.
            SceneObjectGroup postA = Find(A, "Border post A");
            SceneObjectGroup postB = Find(B, "Border post B");
            Assert.That(256f - postA.RootPart.GroupPosition.X, Is.InRange(0f, 16f));
            Assert.That(postB.RootPart.GroupPosition.X, Is.InRange(0f, 16f));
            Assert.That(Math.Abs(postA.RootPart.GroupPosition.Y - SeedWorld.PathY), Is.InRange(10f, 24f));
            Assert.That(postA.RootPart.Text, Does.Contain("trench"));
            Assert.That(postB.RootPart.Text, Does.Contain("trench"));
        }
    }
}
