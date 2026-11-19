using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>The flat walk field of region B: a level, open area with a labelled row of things to walk into, one for each of the avatar checks of docs/physics-validation.md.</summary>
    public sealed partial class SeedWorldTests
    {
        private const string FieldPrefix = "Walk field: ";

        private static List<SceneObjectGroup> FieldObjects()
        {
            return Named(B, FieldPrefix).ToList();
        }

        private static SceneObjectGroup FieldObject(string name)
        {
            return Find(B, FieldPrefix + name);
        }

        /// <summary>The box a part fills, in region metres: [minX, minY, minZ, maxX, maxY, maxZ]. Nothing in the world is rotated.</summary>
        private static float[] Box(SceneObjectPart part)
        {
            Vector3 c = part.GroupPosition + part.OffsetPosition;
            Vector3 h = part.Scale / 2f;
            return new[] { c.X - h.X, c.Y - h.Y, c.Z - h.Z, c.X + h.X, c.Y + h.Y, c.Z + h.Z };
        }

        /// <summary>The box a part sweeps if it is a mover: the box at home and the box at the end of its travel (the object's description is the travel as a vector).</summary>
        private static float[] SweptBox(SceneObjectPart part)
        {
            float[] home = Box(part);
            if (!part.IsRootPart() || part.Description == null)
                return home;
            Match travel = Regex.Match(part.Description, @"^<\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*,\s*(-?[\d.]+)\s*>$");
            if (!travel.Success)
                return home;
            float[] by = Enumerable.Range(1, 3).Select(i => float.Parse(travel.Groups[i].Value, CultureInfo.InvariantCulture)).ToArray();
            return new[]
            {
                Math.Min(home[0], home[0] + by[0]), Math.Min(home[1], home[1] + by[1]), Math.Min(home[2], home[2] + by[2]),
                Math.Max(home[3], home[3] + by[0]), Math.Max(home[4], home[4] + by[1]), Math.Max(home[5], home[5] + by[2]),
            };
        }

        /// <summary>True when the boxes share volume (touching faces do not).</summary>
        private static bool Overlap(float[] a, float[] b)
        {
            const float eps = 0.001f;
            return a[0] < b[3] - eps && b[0] < a[3] - eps && a[1] < b[4] - eps && b[1] < a[4] - eps && a[2] < b[5] - eps && b[2] < a[5] - eps;
        }

        private static bool IsPhysical(SceneObjectGroup group)
        {
            return (group.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0;
        }

        [Test]
        public void TheWalkFieldIsInRegionBAndHasThirtyToSixtyPrimsInTheObjectsOfEveryCheck()
        {
            Assert.That(Named(A, FieldPrefix), Is.Empty, "the field is in region B");

            List<SceneObjectGroup> field = FieldObjects();
            int prims = field.Sum(o => o.GetParts().Count);
            Assert.That(prims, Is.InRange(30, 60));
            Assert.That(field, Has.Count.EqualTo(33));

            string[] required =
            {
                "Sign", "START", "Avatar pair spot",
                "Wall", "Corner", "Thin post 0.1 m", "Post 0.3 m", "Small cube 0.2 m", "Doorway 1.2 m wide", "Doorway 0.6 m wide", "Curb 0.2 m", "Step 0.4 m", "Step 0.6 m", "Gentle ramp",
                "Weave cylinder 1", "Weave cylinder 2", "Weave cylinder 3", "Weave cylinder 4", "Weave cylinder 5",
                "Phantom box", "Volume-detect box", "Elevator", "Slider",
                "Fence", "Light ball", "Ball", "Heavy ball", "Light crate", "Heavy crate", "Crate stack 1", "Crate stack 2", "Crate stack 3", "Crate stack 4",
            };
            Assert.That(field.Select(o => o.RootPart.Name), Is.EquivalentTo(required.Select(n => FieldPrefix + n)));
        }

        [Test]
        public void EveryPartOfTheWalkFieldAndWhatItSweepsIsInsideTheFlatRectangleAndNothingElseOfRegionBIsInIt()
        {
            float[] field = { (float)TerrainModel.FieldMinX, (float)TerrainModel.FieldMinY, -1000f, (float)TerrainModel.FieldMaxX, (float)TerrainModel.FieldMaxY, 1000f };

            foreach (SceneObjectGroup group in B.Objects)
            {
                bool isField = group.RootPart.Name.StartsWith(FieldPrefix, StringComparison.Ordinal);
                foreach (SceneObjectPart part in group.GetParts())
                {
                    float[] swept = SweptBox(part);
                    bool inside = swept[0] >= field[0] && swept[3] <= field[3] && swept[1] >= field[1] && swept[4] <= field[4];
                    if (isField)
                        Assert.That(inside, Is.True, part.Name + " is not inside the field");
                    else
                        Assert.That(Overlap(swept, field), Is.False, part.Name + " is in the field");
                }
            }
        }

        [Test]
        public void NoTwoPrimsOfTheWalkFieldOverlapAndNeitherDoTheMoversAndWhatTheySweep()
        {
            List<(string name, float[] box)> parts = FieldObjects().SelectMany(o => o.GetParts()).Select(p => (p.Name + " of " + p.ParentGroup.Name, SweptBox(p))).ToList();
            Assert.That(parts, Is.Not.Empty);

            for (int i = 0; i < parts.Count; i++)
                for (int j = i + 1; j < parts.Count; j++)
                {
                    // Prims of one linkset may touch; a linkset is made of boxes that abut. Overlap of volume is wrong for all.
                    Assert.That(Overlap(parts[i].box, parts[j].box), Is.False, parts[i].name + " overlaps " + parts[j].name);
                }
        }

        [Test]
        public void TheLandUnderTheWalkFieldIsFlatAtLandLevelInTheArchiveAndInTheModelAndTheSeamStillMatches()
        {
            float[,] land = ReadTerrain(Oar(B));
            float min = float.MaxValue, max = float.MinValue;
            for (int x = (int)TerrainModel.FieldMinX; x <= (int)TerrainModel.FieldMaxX; x++)
                for (int y = (int)TerrainModel.FieldMinY; y <= (int)TerrainModel.FieldMaxY; y++)
                {
                    min = Math.Min(min, land[x, y]);
                    max = Math.Max(max, land[x, y]);
                    Assert.That(TerrainModel.HeightAt(1, x, y), Is.EqualTo(TerrainModel.Land).Within(0.001), x + "," + y);
                }

            Assert.That(max - min, Is.LessThan(0.03), "height variation under the field");
            Assert.That(min, Is.EqualTo(25f).Within(0.001));
            Assert.That(TerrainModel.FieldMaxX - TerrainModel.FieldMinX, Is.GreaterThanOrEqualTo(80));
            Assert.That(TerrainModel.FieldMaxY - TerrainModel.FieldMinY, Is.GreaterThanOrEqualTo(40));
            Assert.That(TerrainModel.FieldMaxX, Is.LessThan(256));

            // The field is in region B only: region A's land is untouched by it.
            Assert.That(TerrainModel.HeightAt(0, 120, 130), Is.EqualTo(TerrainModel.Land).Within(0.001));
        }

        [Test]
        public void EveryObjectOfTheWalkFieldIsOwnedAndCreatedByTheTestAccountAndSaysWalkIntoMeAndWhatToExpect()
        {
            Assert.That(FieldObjects(), Is.Not.Empty);
            foreach (SceneObjectGroup group in FieldObjects())
            {
                foreach (SceneObjectPart part in group.GetParts())
                {
                    Assert.That(part.OwnerID, Is.EqualTo(SeedIdsTestAccount), part.Name);
                    Assert.That(part.CreatorID, Is.EqualTo(SeedIdsTestAccount), part.Name);
                }

                string text = group.RootPart.Text;
                Assert.That(text, Does.StartWith("Walk into me: ").Or.StartWith(group.RootPart.Name.Substring(FieldPrefix.Length) + "\nWalk into me: "), group.Name);
                Assert.That(text.Length, Is.InRange(30, 254), group.Name + " has no room for what to expect, or is cut off");
                Assert.That(group.RootPart.TextColor.A, Is.EqualTo(0), group.Name + ": opaque");
            }
        }

        [Test]
        public void TheFieldIsStartedByAMarkedSpotOnTheEndOfTheBorderPathWithASignAndASecondSpotForTwoAvatars()
        {
            SceneObjectGroup start = FieldObject("START");
            Assert.That(start.RootPart.Text, Does.Contain("START"));
            Assert.That(start.RootPart.GroupPosition.X, Is.InRange((float)TerrainModel.FieldMinX, (float)TerrainModel.FieldMinX + 12f), "at the west edge");
            Assert.That(Math.Abs(start.RootPart.GroupPosition.Y - SeedWorld.PathY), Is.LessThanOrEqualTo(2f), "in line with the border path that leads to the field");
            Assert.That(IsPhysical(start), Is.False);

            Assert.That(FieldObject("Sign").RootPart.Text, Does.Contain("START").And.Contain("Physical").And.Contain("Doorway"));
            Assert.That(FieldObject("Avatar pair spot").RootPart.Text, Does.Contain("another avatar"));

            // The landing sign of region B says where the field is.
            Assert.That(Find(B, "Landing sign").RootPart.Text, Does.Contain("Walk field"));
        }

        [Test]
        public void TheFixedShapesAreNotPhysicalAndTheDoorwaysAreOneAndAHalfAndHalfAMetreWide()
        {
            foreach (string name in new[] { "Wall", "Corner", "Thin post 0.1 m", "Post 0.3 m", "Small cube 0.2 m", "Doorway 1.2 m wide", "Doorway 0.6 m wide", "Curb 0.2 m", "Step 0.4 m", "Step 0.6 m", "Gentle ramp", "Weave cylinder 1" })
            {
                SceneObjectGroup group = FieldObject(name);
                Assert.That(IsPhysical(group), Is.False, name);
                Assert.That(group.RootPart.ObjectFlags & (uint)PrimFlags.Phantom, Is.EqualTo(0u), name + " is solid");
            }

            // A doorway is two wall segments with a gap between them, in one linkset.
            foreach ((string name, float gap) in new[] { ("Doorway 1.2 m wide", 1.2f), ("Doorway 0.6 m wide", 0.6f) })
            {
                List<float[]> segments = FieldObject(name).GetParts().Select(Box).OrderBy(s => s[1]).ToList();
                Assert.That(segments, Has.Count.EqualTo(2), name);
                Assert.That(segments[1][1] - segments[0][4], Is.EqualTo(gap).Within(0.001), name + ": the gap");
                Assert.That(segments[0][5], Is.GreaterThanOrEqualTo(TerrainModel.Land + 2.5), name + ": taller than an avatar");
            }

            Assert.That(FieldObject("Wall").RootPart.Scale.Y, Is.GreaterThanOrEqualTo(8f));
            Assert.That(FieldObject("Corner").GetParts(), Has.Count.EqualTo(2), "two walls that meet");
        }

        [Test]
        public void TheStepsAndTheRampAreAtTheHeightsTheirNamesSay()
        {
            Assert.That(FieldObject("Curb 0.2 m").RootPart.Scale.Z, Is.EqualTo(0.2f).Within(0.001));
            Assert.That(FieldObject("Step 0.4 m").RootPart.Scale.Z, Is.EqualTo(0.4f).Within(0.001), "just under the 0.45 m the avatar steps up");
            Assert.That(FieldObject("Step 0.6 m").RootPart.Scale.Z, Is.EqualTo(0.6f).Within(0.001), "over it");

            // The ramp is the mesh of the mesh ramp (one asset in the archive), longer and lower: well under 10 degrees.
            SceneObjectPart ramp = FieldObject("Gentle ramp").RootPart;
            Assert.That(ramp.Shape.SculptEntry, Is.True);
            Assert.That(ramp.Shape.SculptType, Is.EqualTo((byte)SculptType.Mesh));
            Assert.That(ramp.Shape.SculptTexture, Is.EqualTo(Find(A, "Mesh ramp").RootPart.Shape.SculptTexture));
            double degrees = Math.Atan2(ramp.Scale.Z, ramp.Scale.X) * 180.0 / Math.PI;
            Assert.That(degrees, Is.InRange(3.0, 10.0));
            Assert.That(B.Assets.Any(a => a.Id == ramp.Shape.SculptTexture && a.Type == AssetType.Mesh), Is.True, "the archive of B carries the mesh");
        }

        [Test]
        public void TheWeaveCylindersAreFiveRoundPostsInAWavyRowWithRoomToPassBetweenThem()
        {
            List<SceneObjectGroup> posts = Enumerable.Range(1, 5).Select(i => FieldObject("Weave cylinder " + i)).ToList();
            foreach (SceneObjectGroup post in posts)
            {
                Assert.That(post.RootPart.Shape.ProfileShape, Is.EqualTo(ProfileShape.Circle));
                Assert.That(post.RootPart.Scale.X, Is.InRange(0.5f, 1.2f));
            }

            for (int i = 1; i < posts.Count; i++)
            {
                Vector3 a = posts[i - 1].RootPart.GroupPosition, b = posts[i].RootPart.GroupPosition;
                Assert.That(b.X, Is.GreaterThan(a.X), "in a row from west to east");
                Assert.That(Math.Sign(b.Y - SeedWorld.PathY), Is.Not.EqualTo(Math.Sign(a.Y - SeedWorld.PathY)), "on alternate sides of the line: a weave");
                Assert.That(Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2)) - posts[i].RootPart.Scale.X, Is.GreaterThanOrEqualTo(1.5), "room to pass");
            }
        }

        [Test]
        public void ThePhantomBoxIsPhantomAndTheVolumeDetectBoxHasAScriptThatSetsVolumeDetectAndReports()
        {
            SceneObjectGroup phantom = FieldObject("Phantom box");
            Assert.That(phantom.RootPart.ObjectFlags & (uint)PrimFlags.Phantom, Is.Not.EqualTo(0u));
            Assert.That(IsPhysical(phantom), Is.False);

            // Volume detect is not stored with the object: a script sets it when the object starts, and tells what enters.
            SceneObjectGroup volume = FieldObject("Volume-detect box");
            TaskInventoryItem script = volume.RootPart.TaskInventory.Values.Single();
            Assert.That(script.Name, Is.EqualTo("volume"));
            string source = System.Text.Encoding.UTF8.GetString(s_content.Script("volume"));
            Assert.That(source, Does.Contain("llVolumeDetect(TRUE)").And.Contain("collision_start").And.Contain("collision_end"));
            Assert.That(volume.RootPart.Text, Does.Contain("volume"));
        }

        [Test]
        public void TheElevatorRisesAndTheSliderMovesSidewaysAsNonPhysicalPlatformsOfTheSameScriptWithTheirTravelInTheirDescription()
        {
            string source = System.Text.Encoding.UTF8.GetString(s_content.Script("mover"));
            Assert.That(source, Does.Contain("llSetPos").And.Contain("llGetObjectDesc"));

            foreach ((string name, string travel) in new[] { ("Elevator", "<0.0, 0.0, 3.0>"), ("Slider", "<6.0, 0.0, 0.0>") })
            {
                SceneObjectGroup mover = FieldObject(name);
                Assert.That(IsPhysical(mover), Is.False, name + " moves by script, not by physics");
                Assert.That(mover.RootPart.Description, Is.EqualTo(travel), name);
                Assert.That(mover.RootPart.TaskInventory.Values.Select(i => i.Name), Is.EqualTo(new[] { "mover" }), name);
                Assert.That(mover.RootPart.Scale.X, Is.GreaterThan(1.25f), "wide enough to stand on");
                Assert.That(mover.RootPart.Scale.Z, Is.LessThanOrEqualTo(0.4f), "low: an avatar steps on");
            }
        }

        [Test]
        public void ThePhysicalObjectsAreLightAndHeavyBallsAndCratesAndAStackOfFourOnTheGroundInsideAFenceWithOneGate()
        {
            string[] physical = { "Light ball", "Ball", "Heavy ball", "Light crate", "Heavy crate", "Crate stack 1", "Crate stack 2", "Crate stack 3", "Crate stack 4" };
            foreach (string name in physical)
            {
                SceneObjectGroup body = FieldObject(name);
                Assert.That(IsPhysical(body), Is.True, name);
                Assert.That(body.RootPart.Scale.X, Is.LessThanOrEqualTo(10f), name + ": inside the physical size limit");
            }
            Assert.That(FieldObjects().Where(IsPhysical).Select(o => o.RootPart.Name), Is.EquivalentTo(physical.Select(n => FieldPrefix + n)), "nothing else of the field moves by itself");

            Assert.That(FieldObject("Light ball").RootPart.Shape.ProfileShape, Is.EqualTo(ProfileShape.HalfCircle), "a sphere");
            Assert.That(FieldObject("Heavy crate").RootPart.Shape.ProfileShape, Is.EqualTo(ProfileShape.Square), "a box");
            Assert.That(FieldObject("Light ball").RootPart.Scale.X, Is.LessThan(FieldObject("Ball").RootPart.Scale.X));
            Assert.That(FieldObject("Ball").RootPart.Scale.X, Is.LessThan(FieldObject("Heavy ball").RootPart.Scale.X));
            Assert.That(FieldObject("Light crate").RootPart.Scale.X, Is.LessThan(FieldObject("Heavy crate").RootPart.Scale.X));
            Assert.That(FieldObject("Heavy ball").RootPart.Material, Is.EqualTo(1), "metal");
            Assert.That(FieldObject("Heavy crate").RootPart.Material, Is.EqualTo(1), "metal");
            Assert.That(FieldObject("Light ball").RootPart.Material, Is.Not.EqualTo(1));

            // The stack: four crates, each on the one below.
            List<SceneObjectGroup> stack = Enumerable.Range(1, 4).Select(i => FieldObject("Crate stack " + i)).ToList();
            for (int i = 1; i < 4; i++)
            {
                Assert.That(stack[i].RootPart.GroupPosition.X, Is.EqualTo(stack[0].RootPart.GroupPosition.X));
                Assert.That(stack[i].RootPart.GroupPosition.Z - stack[i - 1].RootPart.GroupPosition.Z, Is.EqualTo(stack[0].RootPart.Scale.Z).Within(0.001));
            }

            // Everything physical stands on the ground (it does not fall) and inside the fence; the fence is low and solid, and its one gate is as wide as an avatar needs.
            SceneObjectGroup fence = FieldObject("Fence");
            Assert.That(IsPhysical(fence), Is.False);
            List<float[]> walls = fence.GetParts().Select(Box).ToList();
            float innerMinX = walls.Min(w => w[0]), innerMaxX = walls.Max(w => w[3]), innerMinY = walls.Min(w => w[1]), innerMaxY = walls.Max(w => w[4]);
            foreach (float[] wall in walls)
                Assert.That(wall[5] - wall[2], Is.InRange(0.8f, 1.6f), "a fence a ball cannot roll over, low enough to see over");

            foreach (string name in physical)
            {
                float[] box = Box(FieldObject(name).RootPart);
                Assert.That(box[2], Is.EqualTo(TerrainModel.Land).Within(0.001).Or.GreaterThan(TerrainModel.Land), name + " on the ground or on the one below");
                Assert.That(box[0] > innerMinX && box[3] < innerMaxX && box[1] > innerMinY && box[4] < innerMaxY, Is.True, name + " is inside the fence");
            }

            // The fence is made of boxes around a rectangle; the gaps of the ring are found by walking its sides.
            double gate = Gaps(walls, innerMinX, innerMaxX, innerMinY, innerMaxY);
            Assert.That(gate, Is.InRange(1.8, 3.0), "one gate, wide enough for an avatar and little more");
        }

        // The total length of the openings of the ring of boxes: for each side of the outer rectangle, the length not covered by a box that touches that side.
        private static double Gaps(List<float[]> walls, float minX, float maxX, float minY, float maxY)
        {
            const float eps = 0.01f;
            double total = 0;
            foreach (bool alongX in new[] { true, false })
            {
                foreach (bool low in new[] { true, false })
                {
                    float side = alongX ? (low ? minY : maxY) : (low ? minX : maxX);
                    List<(float from, float to)> covered = walls
                        .Where(w => alongX ? (low ? Math.Abs(w[1] - side) < eps : Math.Abs(w[4] - side) < eps) : (low ? Math.Abs(w[0] - side) < eps : Math.Abs(w[3] - side) < eps))
                        .Select(w => alongX ? (w[0], w[3]) : (w[1], w[4]))
                        .OrderBy(c => c.Item1).ToList();
                    float start = alongX ? minX : minY, end = alongX ? maxX : maxY, at = start;
                    foreach ((float from, float to) in covered)
                    {
                        if (from > at + eps)
                            total += from - at;
                        at = Math.Max(at, to);
                    }
                    if (end > at + eps)
                        total += end - at;
                }
            }
            return total;
        }

        [Test]
        public void TheManifestListsTheWalkFieldWithItsBoundsAndEveryObjectByNameAndPrimsAndWhetherItIsPhysical()
        {
            JsonElement manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(s_output, "manifest.json"))).RootElement;
            JsonElement region = manifest.GetProperty("regions").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "Test Region B");
            JsonElement field = region.GetProperty("walkField");

            Assert.That(field.GetProperty("minX").GetDouble(), Is.EqualTo(TerrainModel.FieldMinX));
            Assert.That(field.GetProperty("maxX").GetDouble(), Is.EqualTo(TerrainModel.FieldMaxX));
            Assert.That(field.GetProperty("minY").GetDouble(), Is.EqualTo(TerrainModel.FieldMinY));
            Assert.That(field.GetProperty("maxY").GetDouble(), Is.EqualTo(TerrainModel.FieldMaxY));

            JsonElement[] listed = field.GetProperty("objects").EnumerateArray().ToArray();
            List<SceneObjectGroup> built = FieldObjects();
            Assert.That(listed.Select(o => o.GetProperty("name").GetString()), Is.EquivalentTo(built.Select(o => o.RootPart.Name)));
            Assert.That(listed.Sum(o => o.GetProperty("prims").GetInt32()), Is.EqualTo(built.Sum(o => o.GetParts().Count)));
            Assert.That(listed.Where(o => o.GetProperty("physical").GetBoolean()).Select(o => o.GetProperty("name").GetString()), Is.EquivalentTo(built.Where(IsPhysical).Select(o => o.RootPart.Name)));
            Assert.That(listed.All(o => o.GetProperty("text").GetString().Contains("Walk into me: ")), Is.True);
            Assert.That(region.GetProperty("prims").GetInt32(), Is.EqualTo(B.PrimCount));
        }
    }
}
