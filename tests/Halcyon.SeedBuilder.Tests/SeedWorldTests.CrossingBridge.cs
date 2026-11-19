using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>
    /// The second bridge over the trench, built the classic way (the owner's request of 2026-11-19): two identically shaped prims, one rezzed in each region, lying on top of each other across the border,
    /// the one in region B fully transparent. An avatar crossing, from either side, has a collidable surface under it in the region it is in until the crossing completes.
    /// </summary>
    public sealed partial class SeedWorldTests
    {
        private const string BridgeNameA = "Crossing bridge A", BridgeNameB = "Crossing bridge B", BridgeSignName = "Crossing bridge sign";

        private static SceneObjectPart PlankA { get { return Find(A, BridgeNameA).RootPart; } }

        private static SceneObjectPart PlankB { get { return Find(B, BridgeNameB).RootPart; } }

        // The prim's box in global metres (region B is 256 m east of region A).
        private static float[] GlobalBox(SceneObjectPart part, BuiltRegion region)
        {
            float[] box = Box(part);
            float shift = region.Column * 256f;
            box[0] += shift;
            box[3] += shift;
            return box;
        }

        private static string ShapeKey(PrimitiveBaseShape s)
        {
            return string.Join("|", s.ProfileShape, s.PathCurve, s.ProfileBegin, s.ProfileEnd, s.ProfileHollow, s.HollowShape, s.PathBegin, s.PathEnd, s.PathScaleX, s.PathScaleY,
                s.PathShearX, s.PathShearY, s.PathTwist, s.PathTwistBegin, s.PathRadiusOffset, s.PathTaperX, s.PathTaperY, s.PathRevolutions, s.PathSkew, s.SculptEntry, s.State);
        }

        [Test]
        public void OnePrimOfTheBridgeIsInEachRegionAndNeitherRegionHasTheOther()
        {
            Assert.That(Named(A, "Crossing bridge ").Where(o => o.RootPart.Name != BridgeSignName).Select(o => o.RootPart.Name), Is.EqualTo(new[] { BridgeNameA }));
            Assert.That(Named(B, "Crossing bridge ").Select(o => o.RootPart.Name), Is.EqualTo(new[] { BridgeNameB }));
            Assert.That(Find(A, BridgeNameA).GetParts(), Has.Count.EqualTo(1), "one prim, not a linkset");
            Assert.That(Find(B, BridgeNameB).GetParts(), Has.Count.EqualTo(1));
        }

        [Test]
        public void TheTwoPrimsHaveTheSameSizeShapeAndRotation()
        {
            Assert.That(PlankB.Scale, Is.EqualTo(PlankA.Scale));
            Assert.That(PlankB.RotationOffset, Is.EqualTo(PlankA.RotationOffset));
            Assert.That(PlankA.RotationOffset, Is.EqualTo(Quaternion.Identity), "unrotated, like the rest of the world");
            Assert.That(ShapeKey(PlankB.Shape), Is.EqualTo(ShapeKey(PlankA.Shape)));
            Assert.That(ShapeKey(PlankA.Shape), Is.EqualTo(ShapeKey(RegionBuilder.Box())), "a plain box");
        }

        [Test]
        public void TheTwoPrimsFillTheSameVolumeInGlobalMetresToWithinACentimetreAndReachWellPastTheBorderInBothDirections()
        {
            float[] a = GlobalBox(PlankA, A);
            float[] b = GlobalBox(PlankB, B);

            // Each prim's centre is on its own side of the border, or on it: A's as close as a root may be (255.99, 1 cm short of the border at 256), B's on the border (x = 0).
            Assert.That(PlankA.GroupPosition.X, Is.InRange(255.98f, 255.99f), "region A's centre is its last centimetre");
            Assert.That(PlankB.GroupPosition.X, Is.EqualTo(0f), "region B's centre is on the border");
            for (int i = 0; i < 6; i++)
                Assert.That(b[i], Is.EqualTo(a[i]).Within(0.011), "the boxes differ by at most the centimetre of the root's last position, at index " + i);

            // The overlap is complete across the border: 20 m or more of each prim lies in the other region (the other region is where its twin is the only surface).
            Assert.That(256f - a[0], Is.GreaterThanOrEqualTo(20f), "A's prim reaches west of the border by this much");
            Assert.That(a[3] - 256f, Is.GreaterThanOrEqualTo(10f), "and east of it, into B");
            Assert.That(b[3] - 256f, Is.GreaterThanOrEqualTo(10f), "B's prim reaches east of its own west edge by this much");
            Assert.That(256f - b[0], Is.GreaterThanOrEqualTo(20f), "and west of it, into A");

            // The same height as the path, so that the two bridges compare: the underside at land level, a 0.2 m step up.
            Assert.That(a[2], Is.EqualTo(25f).Within(0.001));
            Assert.That(a[5], Is.EqualTo(25.2f).Within(0.001));
        }

        [Test]
        public void ThePrimsRootsAreInsideTheirRegionsAndTheyAreSolidAndFixed()
        {
            foreach ((SceneObjectPart part, BuiltRegion region) in new[] { (PlankA, A), (PlankB, B) })
            {
                Assert.That(part.GroupPosition.X, Is.InRange(0f, 255.99f), region.Name);
                Assert.That(part.GroupPosition.Y, Is.InRange(0f, 255.99f), region.Name);
                Assert.That(part.ObjectFlags & (uint)(PrimFlags.Phantom | PrimFlags.Physics), Is.EqualTo(0u), part.Name + " is solid and fixed: it must collide and never move");
                Assert.That(part.OwnerID, Is.EqualTo(SeedIdsTestAccount), part.Name);
                Assert.That(part.CreatorID, Is.EqualTo(SeedIdsTestAccount), part.Name);
            }
        }

        [Test]
        public void ThePrimInRegionBIsFullyTransparentOnEveryFaceAndTheOneInRegionAIsVisible()
        {
            Primitive.TextureEntry textureB = PlankB.Shape.Textures;
            Primitive.TextureEntry textureA = PlankA.Shape.Textures;

            for (int face = 0; face < 6; face++)
            {
                Primitive.TextureEntryFace b = textureB.GetFace((uint)face);
                Assert.That(b.RGBA.A, Is.EqualTo(0f).Within(0.004), "B face " + face + ": alpha 0");
                Assert.That(b.TextureID, Is.EqualTo(DefaultTextures.Transparent), "B face " + face + ": the transparent texture too");

                Primitive.TextureEntryFace a = textureA.GetFace((uint)face);
                Assert.That(a.RGBA.A, Is.EqualTo(1f).Within(0.004), "A face " + face + ": opaque");
                Assert.That(a.TextureID, Is.Not.EqualTo(DefaultTextures.Transparent), "A face " + face);
                Assert.That(DefaultTextures.Names.ContainsKey(a.TextureID), Is.True, "A face " + face + " uses a default texture of the grid");
                Assert.That(a.Glow, Is.EqualTo(0f));
            }

            // No face of B has an entry of its own that is visible (a per-face override would hide an opaque face behind a transparent default).
            Assert.That(textureB.FaceTextures.Where(f => f != null).All(f => f.RGBA.A < 0.004f), Is.True);
        }

        [Test]
        public void TheVisiblePrimSaysWhatItIsAndEachPrimsDescriptionNamesItsTwin()
        {
            Assert.That(PlankA.Text, Does.Contain("Crossing bridge: two overlapped prims, one per region; the one in the other region is invisible"));
            Assert.That(PlankA.Text.Length, Is.LessThanOrEqualTo(254));
            Assert.That(PlankB.Text, Is.Empty.Or.Null, "the invisible prim has no hover text: it would float in the air alone");

            Assert.That(PlankA.Description, Does.Contain("Region B").And.Contain("invisible"));
            Assert.That(PlankB.Description, Does.Contain("Region A").And.Contain("invisible"));
            Assert.That(PlankA.Description.Length, Is.LessThanOrEqualTo(127));
            Assert.That(PlankB.Description.Length, Is.LessThanOrEqualTo(127));
        }

        [Test]
        public void TheBridgeLiesBesideThePathClearOfItsTilesThePostsTheBallAndEveryOtherStationAndTheBuildArea()
        {
            float[] a = GlobalBox(PlankA, A);
            float[] b = GlobalBox(PlankB, B);
            Assert.That(Overlap(a, b), Is.True, "the twins overlap each other: that is the technique");

            List<(string name, float[] box)> others = new List<(string, float[])>();
            foreach (BuiltRegion region in s_world)
                foreach (SceneObjectGroup group in region.Objects.Where(o => o.RootPart.Name != BridgeNameA && o.RootPart.Name != BridgeNameB))
                    foreach (SceneObjectPart part in group.GetParts())
                        others.Add((region.Name + ": " + part.Name, GlobalBox(part, region)));

            foreach ((string name, float[] box) in others)
            {
                Assert.That(Overlap(a, box), Is.False, name + " overlaps the bridge's prim in region A");
                Assert.That(Overlap(b, box), Is.False, name + " overlaps the bridge's prim in region B");
            }

            // A margin of 2 m to the nearest tile of the path, so that the two crossings are told apart and an avatar on one does not step onto the other.
            foreach ((string name, float[] box) in others.Where(o => o.name.Contains("Border path ")))
                Assert.That(Math.Min(Math.Abs(box[1] - a[4]), Math.Abs(a[1] - box[4])), Is.GreaterThanOrEqualTo(2f), name);

            // The build area (region A x 150 to 230, y 20 to 100) is clear of it.
            Assert.That(a[1], Is.GreaterThan((float)TerrainModel.BuildMaxY));
        }

        [Test]
        public void BothEndsOfTheBridgeLieOnLandAtThePathHeightSoAnAvatarWalksOntoItFromEitherSide()
        {
            float[] a = GlobalBox(PlankA, A);
            double y = (a[1] + a[4]) / 2.0;

            // The ground under the ends is level at the land height (the trench and its ramp and rim are all between them), so the bridge starts and ends on solid ground.
            Assert.That(Land(a[0], y), Is.EqualTo(25.0).Within(1e-6), "the west end is where the ramp has reached land level");
            Assert.That(Land(a[3], y), Is.EqualTo(25.0).Within(1e-6), "the east end is on level land");
            for (double x = a[3] - 12; x <= a[3]; x += 1)
                Assert.That(Land(x, y), Is.EqualTo(25.0).Within(1e-6), "level land under the east end at " + x);

            // The trench is all under it: its floor, 16 m along the path and past the border on both sides, and the rim it needs, sit between the ends.
            Assert.That(a[0], Is.LessThanOrEqualTo((float)TerrainModel.TrenchMinX - (float)TerrainModel.TrenchRamp));
            Assert.That(a[3], Is.GreaterThanOrEqualTo((float)TerrainModel.TrenchMaxX + (float)TerrainModel.TrenchRim));

            // Across: the plank is inside the trench's floor in y, so a walker on it has the 5 m drop on both sides.
            Assert.That(a[1], Is.GreaterThanOrEqualTo((float)TerrainModel.TrenchMinY));
            Assert.That(a[4], Is.LessThanOrEqualTo((float)TerrainModel.TrenchMaxY));
            Assert.That(PlankA.Scale.Y, Is.GreaterThanOrEqualTo(3f), "wide enough to walk without the edge under the feet");
        }

        [Test]
        public void ASignNearTheBridgeOnLandSaysWhatItIsAndIsOwnedByTheTestAccount()
        {
            SceneObjectGroup sign = Find(A, BridgeSignName);
            Assert.That(sign.RootPart.Text, Does.Contain("Crossing bridge").And.Contain("Two identical planks"));
            Assert.That(sign.RootPart.Text.Length, Is.LessThanOrEqualTo(254));
            Assert.That(sign.RootPart.OwnerID, Is.EqualTo(SeedIdsTestAccount));
            Assert.That(Math.Abs(sign.RootPart.GroupPosition.X - 256f), Is.LessThanOrEqualTo(20f), "within sight of the seam");
            Assert.That(Math.Abs(sign.RootPart.GroupPosition.Y - PlankA.GroupPosition.Y), Is.LessThanOrEqualTo(16f), "within sight of the bridge");
        }

        [Test]
        public void TheManifestListsTheBridgeInEachRegionWithItsPrimsAndWhetherItIsTransparent()
        {
            JsonElement manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(s_output, "manifest.json"))).RootElement;
            JsonElement[] regions = manifest.GetProperty("regions").EnumerateArray().ToArray();

            JsonElement[] inA = regions[0].GetProperty("crossingBridge").GetProperty("objects").EnumerateArray().ToArray();
            JsonElement[] inB = regions[1].GetProperty("crossingBridge").GetProperty("objects").EnumerateArray().ToArray();
            Assert.That(inA.Select(o => o.GetProperty("name").GetString()), Is.EquivalentTo(new[] { BridgeNameA, BridgeSignName }));
            Assert.That(inB.Select(o => o.GetProperty("name").GetString()), Is.EqualTo(new[] { BridgeNameB }));
            Assert.That(inA.Single(o => o.GetProperty("name").GetString() == BridgeNameA).GetProperty("transparent").GetBoolean(), Is.False);
            Assert.That(inB.Single().GetProperty("transparent").GetBoolean(), Is.True);

            JsonElement geometry = regions[0].GetProperty("crossingBridge");
            Assert.That(geometry.GetProperty("y").GetDouble(), Is.EqualTo(PlankA.GroupPosition.Y).Within(0.001));
            Assert.That(geometry.GetProperty("minX").GetDouble(), Is.EqualTo(GlobalBox(PlankA, A)[0]).Within(0.001), "global metres");
            Assert.That(geometry.GetProperty("maxX").GetDouble(), Is.EqualTo(GlobalBox(PlankA, A)[3]).Within(0.001));
        }

        [Test]
        public void BothPrimsLoadIntoTheirRegionsWhereTheyAreAndTheTransparencyAndTheVisibilitySurviveTheArchive()
        {
            foreach ((BuiltRegion region, string name, float expectedAlpha) in new[] { (A, BridgeNameA, 1f), (B, BridgeNameB, 0f) })
            {
                Scene scene = LoadedRegion(region, out ArchiveLoadResult result);
                try
                {
                    SceneObjectGroup plank = scene.GetEntities().OfType<SceneObjectGroup>().Single(g => g.Name == name);
                    SceneObjectPart built = Find(region, name).RootPart;
                    Assert.That(plank.RootPart.GroupPosition, Is.EqualTo(built.GroupPosition), name + " stays where it was built: the load moves nothing");
                    Assert.That(plank.RootPart.Scale, Is.EqualTo(built.Scale));
                    for (uint face = 0; face < 6; face++)
                        Assert.That(plank.RootPart.Shape.Textures.GetFace(face).RGBA.A, Is.EqualTo(expectedAlpha).Within(0.004), name + " face " + face);
                    Assert.That(plank.OwnerID, Is.EqualTo(SeedIdsTestAccount));
                }
                finally
                {
                    SceneHelper.TearDownScene(scene);
                }
            }
        }
    }
}
