using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Meshing;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.SeedBuilder.Tests
{
    /// <summary>Stations 5 to 11 of the world (handoff brief 32, stage 2): the shape gallery, the texture wall, the giver box, the teleporter pads, the no-copy cube, the physical objects and the mesh ramp.</summary>
    public sealed partial class SeedWorldTests
    {
        private static IEnumerable<SceneObjectPart> Parts(BuiltRegion region)
        {
            return region.Seeded.SelectMany(o => o.GetParts());
        }

        private static IEnumerable<SceneObjectGroup> Named(BuiltRegion region, string prefix)
        {
            return region.Seeded.Where(o => o.RootPart.Name.StartsWith(prefix, StringComparison.Ordinal));
        }

        [Test]
        public void TheWorldHasTheObjectsOfEveryStationAndNoMore()
        {
            Assert.That(A.Seeded.Count, Is.EqualTo(56), "region A: the contents test box 1, the sign 1, the path 8, the crossing bridge 1 and its sign 1, the ride platform 1 and its sign 1, the post 1, the chair 1, the Hello box 1, the giver 1, the pad 1, the no-copy cube 1, the gallery 15, the wall 10, the physical objects 10, the ramp 1");
            Assert.That(A.Seeded.Sum(g => g.GetParts().Count), Is.EqualTo(61), "the chair is six prims");
            Assert.That(B.Seeded.Count, Is.EqualTo(45), "region B: the path 6, the crossing bridge 1, the post 1, the sign 1, the pad 1, the Hello box 1, the walk field 34");
            Assert.That(B.Seeded.Sum(g => g.GetParts().Count), Is.EqualTo(52), "the walk field has 34 objects in 41 prims: the corner, the two doorways and the fence are linksets");
        }

        [Test]
        public void EveryObjectIsInsideItsRegionAndNoneIsBuriedOrFloatingExceptThePhysicalOnesThatFall()
        {
            foreach (BuiltRegion region in s_world)
            {
                foreach (SceneObjectGroup group in region.Seeded)
                {
                    Vector3 root = group.RootPart.GroupPosition;
                    Assert.That(root.X, Is.InRange(0f, 255.99f), group.Name);
                    Assert.That(root.Y, Is.InRange(0f, 255.99f), group.Name);

                    double ground = TerrainModel.HeightAt(region.Column, root.X, root.Y);
                    double lowest = group.GetParts().Min(p => (double)(p.GroupPosition.Z + p.OffsetPosition.Z - p.Scale.Z / 2f));
                    Assert.That(lowest, Is.GreaterThanOrEqualTo(ground - 0.001), group.Name + " is below the ground");
                    bool physical = (group.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0;

                    // The tiles of the border path that cross the trench are a bridge: they float over it on purpose (brief 58), at the path height.
                    if (group.RootPart.Name.StartsWith("Border path ", StringComparison.Ordinal) || group.RootPart.Name.StartsWith("Crossing bridge ", StringComparison.Ordinal) && group.RootPart.Name != "Crossing bridge sign")
                        continue;
                    Assert.That(lowest, Is.LessThanOrEqualTo(physical ? ground + 4.0 : ground + 0.001), group.Name + (physical ? " starts too high" : " floats"));
                }
            }
        }

        [Test]
        public void TheShapeGalleryHasOneOfEachPrimitiveTypeAndCutHollowTwistAndTaperVariantsAllSolid()
        {
            SceneObjectPart Shape(string name) { return A.Seeded.Single(o => o.RootPart.Name == "Shape: " + name).RootPart; }

            // One of each type: the profile (cross-section) and the path they are swept along.
            Assert.That((Shape("Box").Shape.ProfileShape, Shape("Box").Shape.PathCurve), Is.EqualTo((ProfileShape.Square, (byte)Extrusion.Straight)));
            Assert.That((Shape("Cylinder").Shape.ProfileShape, Shape("Cylinder").Shape.PathCurve), Is.EqualTo((ProfileShape.Circle, (byte)Extrusion.Straight)));
            Assert.That((Shape("Prism").Shape.ProfileShape, Shape("Prism").Shape.PathCurve), Is.EqualTo((ProfileShape.EquilateralTriangle, (byte)Extrusion.Straight)));
            Assert.That((Shape("Sphere").Shape.ProfileShape, Shape("Sphere").Shape.PathCurve), Is.EqualTo((ProfileShape.HalfCircle, (byte)Extrusion.Curve1)));
            Assert.That((Shape("Torus").Shape.ProfileShape, Shape("Torus").Shape.PathCurve), Is.EqualTo((ProfileShape.Circle, (byte)Extrusion.Curve1)));
            Assert.That((Shape("Tube").Shape.ProfileShape, Shape("Tube").Shape.PathCurve), Is.EqualTo((ProfileShape.Square, (byte)Extrusion.Curve1)));
            Assert.That((Shape("Ring").Shape.ProfileShape, Shape("Ring").Shape.PathCurve), Is.EqualTo((ProfileShape.EquilateralTriangle, (byte)Extrusion.Curve1)));
            Assert.That(Shape("Box").Shape.PathScaleX, Is.EqualTo(PrimitiveBaseShape.CreateBox().PathScaleX), "a box has the full size at the top, as the viewer makes it");
            Assert.That(Shape("Torus").Shape.PathScaleY, Is.Not.EqualTo(PrimitiveBaseShape.CreateBox().PathScaleY), "a torus has a hole in the middle");

            // The variants.
            Assert.That(Shape("Box, cut 25% to 75%").Shape.PathBegin, Is.Not.EqualTo(PrimitiveBaseShape.CreateBox().PathBegin));
            Assert.That(Shape("Box, cut 25% to 75%").Shape.PathEnd, Is.Not.EqualTo(PrimitiveBaseShape.CreateBox().PathEnd));
            Assert.That(Shape("Cylinder, hollow 50%").Shape.ProfileHollow, Is.GreaterThan((ushort)0));
            Assert.That(Shape("Box, twisted").Shape.PathTwist, Is.Not.EqualTo((sbyte)0));
            Assert.That(Shape("Cylinder, tapered").Shape.PathTaperX, Is.Not.EqualTo((sbyte)0));
            Assert.That(Shape("Cylinder, tapered").Shape.PathTaperY, Is.Not.EqualTo((sbyte)0));
            Assert.That(Shape("Sphere, profile cut 0 to 50%").Shape.ProfileEnd, Is.Not.EqualTo(PrimitiveBaseShape.CreateSphere().ProfileEnd));
            Assert.That(Named(A, "Shape: ").Count(), Is.EqualTo(15));

            foreach (SceneObjectGroup piece in Named(A, "Shape: "))
                Assert.That(piece.RootPart.ObjectFlags & (uint)PrimFlags.Phantom, Is.EqualTo(0u), piece.Name + " is phantom");
        }

        [Test]
        public void EveryShapeOfTheGalleryMeshesToTriangles()
        {
            ProviderRegistry.Instance.RegisterInterface<AssetStore>(SceneHelper.CreateLocalAssetStore());
            Meshmerizer mesher = new Meshmerizer();

            foreach (SceneObjectGroup piece in Named(A, "Shape: "))
            {
                MeshingResult result = mesher.CreateMeshFromPrimMesher(piece.Name, piece.RootPart.Shape.Copy(), piece.RootPart.Scale, 32f, ShapeType.TriMesh, true);
                Assert.That(result, Is.Not.Null, piece.Name);
                Assert.That(result.TriMesh, Is.Not.Null, piece.Name);
                Assert.That(result.TriMesh.getTriangleList().Count, Is.GreaterThanOrEqualTo(8), piece.Name);
            }
        }

        [Test]
        public void TheTextureWallHasTenPanelsOfDefaultTexturesEachShowingOneThingAFaceCanHave()
        {
            List<SceneObjectPart> panels = Named(A, "Texture: ").Select(o => o.RootPart).ToList();
            Assert.That(panels, Has.Count.EqualTo(10));

            Primitive.TextureEntryFace Face(string name) { return panels.Single(p => p.Name == "Texture: " + name).Shape.Textures.DefaultTexture; }

            Assert.That(Face("Repeats 4 by 4").RepeatU, Is.EqualTo(4f));
            Assert.That(Face("Offset 0.25, 0.25; repeats 2 by 2").OffsetU, Is.EqualTo(0.25f));
            Assert.That(Face("Rotated 45 degrees").Rotation, Is.EqualTo((float)(Math.PI / 4)).Within(0.001));
            Assert.That(Face("Colour: a red tint").RGBA.G, Is.LessThan(0.5f));
            Assert.That(Face("Glow 0.5").Glow, Is.EqualTo(0.5f).Within(0.01));
            Assert.That(Face("Transparency 50%").RGBA.A, Is.EqualTo(0.5f).Within(0.01));
            Assert.That(Face("Full bright").Fullbright, Is.True);
            Assert.That(Face("Mirrored (repeat U -1)").RepeatU, Is.EqualTo(-1f));
            Assert.That(Face("Shiny: high").Shiny, Is.EqualTo(Shininess.High));
            Assert.That(panels.Select(p => p.Shape.Textures.DefaultTexture.TextureID).Distinct().Count(), Is.GreaterThanOrEqualTo(9), "different textures, not one texture ten times");
        }

        [Test]
        public void EveryTextureOfTheWorldIsADefaultAssetOfTheGridAndTheListHereMatchesTheAssetSet()
        {
            XDocument set = XDocument.Load(Path.Combine(s_root, "bin", "assets", "TexturesAssetSet", "TexturesAssetSet.xml"));
            Dictionary<UUID, string> inTheSet = new Dictionary<UUID, string>();
            foreach (XElement section in set.Descendants("Section"))
            {
                Dictionary<string, string> keys = section.Elements("Key").ToDictionary(k => (string)k.Attribute("Name"), k => (string)k.Attribute("Value"));
                if (keys.ContainsKey("assetID") && keys.ContainsKey("name"))
                    inTheSet[new UUID(keys["assetID"])] = keys["name"];
            }

            foreach (KeyValuePair<UUID, string> texture in DefaultTextures.Names)
            {
                Assert.That(inTheSet.ContainsKey(texture.Key), Is.True, texture.Value + " " + texture.Key + " is not in bin/assets/TexturesAssetSet");
                Assert.That(inTheSet[texture.Key], Is.EqualTo(texture.Value));
            }

            foreach (BuiltRegion region in s_world)
                foreach (SceneObjectPart part in Parts(region))
                    foreach (Primitive.TextureEntryFace face in new[] { part.Shape.Textures.DefaultTexture }.Concat(part.Shape.Textures.FaceTextures.Where(f => f != null)))
                        Assert.That(DefaultTextures.Names.ContainsKey(face.TextureID), Is.True, part.Name + " uses " + face.TextureID + ", which is not a default texture the world lists");
        }

        [Test]
        public void TheGiverBoxHoldsANotecardAndAFullPermissionObjectItsScriptGivesBothAndTheArchiveCarriesThem()
        {
            SceneObjectGroup giver = Find(A, "Giver box");
            TaskInventoryItem[] items = giver.RootPart.TaskInventory.Values.ToArray();
            Assert.That(items, Has.Length.EqualTo(3));
            TaskInventoryItem card = items.Single(i => i.Type == (int)AssetType.Notecard);
            TaskInventoryItem gift = items.Single(i => i.Type == (int)AssetType.Object);

            // Every permission, for the owner and for whoever it is given to.
            uint all = (uint)(PermissionMask.Copy | PermissionMask.Modify | PermissionMask.Transfer);
            foreach (TaskInventoryItem item in new[] { card, gift })
            {
                Assert.That(item.CurrentPermissions & all, Is.EqualTo(all), item.Name);
                Assert.That(item.NextPermissions & all, Is.EqualTo(all), item.Name);
            }

            // The script gives what is there, by name.
            string source = Encoding.UTF8.GetString(s_content.Script("giver"));
            Assert.That(source, Does.Contain("llGiveInventory(toucher, \"" + card.Name + "\")").And.Contain("llGiveInventory(toucher, \"" + gift.Name + "\")"));
            Assert.That(source, Does.Contain("touch_start"));

            Dictionary<string, byte[]> archive = ReadArchive(Oar(A));
            Assert.That(Encoding.UTF8.GetString(archive["assets/" + card.AssetID + "_notecard.txt"]), Does.StartWith("Linden text version 2").And.Contain("Halcyon test world"));
            string cubeXml = Encoding.UTF8.GetString(archive["assets/" + gift.AssetID + "_object.xml"]);
            Assert.That(cubeXml, Does.StartWith("<SceneObjectGroup>").And.Contain("<Name>Test cube</Name>"));
            Assert.That(Halcyon.Region.Framework.Scenes.Serialization.SceneObjectSerializer.FromOriginalXmlFormat(cubeXml).OwnerID, Is.EqualTo(SeedIdsTestAccount));
        }

        [Test]
        public void TheNotecardIsWellFormedLikeTheViewersWriteIt()
        {
            string text = "Line one\nLine two\n";
            string card = Encoding.UTF8.GetString(RegionBuilder.Notecard(text));
            Assert.That(card, Is.EqualTo("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length " + text.Length + "\n" + text + "}\n"));
        }

        [Test]
        public void EachTeleporterPadSendsTheMapToTheOtherRegionsLandingPointWhereAnObjectStands()
        {
            SceneObjectGroup padA = Find(A, "Teleporter to Region B");
            SceneObjectGroup padB = Find(B, "Teleporter to Region A");
            string toB = Encoding.UTF8.GetString(s_content.Script("teleport-to-b"));
            string toA = Encoding.UTF8.GetString(s_content.Script("teleport-to-a"));

            Assert.That(toB, Does.Contain("llMapDestination(\"Test Region B\", <24.0, 128.0, 26.0>"));
            Assert.That(toA, Does.Contain("llMapDestination(\"Test Region A\", <128.0, 128.0, 26.0>"));
            Assert.That(padA.RootPart.TaskInventory.Values.Single().Type, Is.EqualTo((int)AssetType.LSLText));
            Assert.That(padB.RootPart.TaskInventory.Values.Single().Type, Is.EqualTo((int)AssetType.LSLText));

            // The landing points are where the signs stand next to the path: B's at 24, 128 (its sign is 8 m north), A's at the welcome sign's 128, 128.
            Assert.That(Find(B, "Landing sign").RootPart.GroupPosition.X, Is.EqualTo(24f));
            Assert.That(Find(A, "Welcome sign").RootPart.GroupPosition.X, Is.EqualTo(128f));
            Assert.That(B.Seeded.Where(o => o.Name.StartsWith("Border path ", StringComparison.Ordinal)).Any(t => Math.Abs(t.RootPart.GroupPosition.X - 24f) <= t.RootPart.Scale.X / 2f), Is.True, "the landing point is on the path");
        }

        [Test]
        public void TheNoCopyCubeCannotBeCopiedAndSaysSo()
        {
            SceneObjectGroup cube = Find(A, "No-copy cube");
            uint copy = (uint)PermissionMask.Copy;

            Assert.That(cube.RootPart.BaseMask & copy, Is.EqualTo(0u));
            Assert.That(cube.RootPart.OwnerMask & copy, Is.EqualTo(0u));
            Assert.That(cube.RootPart.NextOwnerMask & copy, Is.EqualTo(0u));
            Assert.That(cube.RootPart.OwnerMask & (uint)(PermissionMask.Modify | PermissionMask.Transfer), Is.EqualTo((uint)(PermissionMask.Modify | PermissionMask.Transfer)), "it can still be moved and given");
            Assert.That(cube.RootPart.Text, Does.Contain("No-copy").And.Contain("may not copy"));

            // Nothing else is no-copy: the other stations are copyable.
            foreach (SceneObjectGroup other in A.Seeded.Concat(B.Seeded).Where(o => o != cube))
                Assert.That(other.RootPart.BaseMask & copy, Is.EqualTo(copy), other.Name);
        }

        [Test]
        public void ThePhysicalObjectsAreAStackOfEightLightBoxesAndABallNearTheBuildAreaAndABallSixMetresFromTheBorder()
        {
            List<SceneObjectGroup> boxes = Named(A, "Physical box ").OrderBy(o => o.RootPart.GroupPosition.Z).ToList();
            Assert.That(boxes, Has.Count.EqualTo(8));
            for (int i = 1; i < 8; i++)
            {
                Assert.That(boxes[i].RootPart.GroupPosition.X, Is.EqualTo(boxes[0].RootPart.GroupPosition.X), "one stack");
                Assert.That(boxes[i].RootPart.GroupPosition.Z - boxes[i - 1].RootPart.GroupPosition.Z, Is.EqualTo(0.3f).Within(0.001), "each box on the one below");
                Assert.That(boxes[i].RootPart.Scale.Z, Is.EqualTo(0.3f).Within(0.001), "a box of 0.3 m: 16 kg of wood, which a person can topple");
            }

            SceneObjectGroup ball = Find(A, "Physical ball");
            SceneObjectGroup borderBall = Find(A, "Physical ball at the border");
            foreach (SceneObjectGroup body in boxes.Concat(new[] { ball, borderBall }))
            {
                Assert.That(body.RootPart.ObjectFlags & (uint)PrimFlags.Physics, Is.Not.EqualTo(0u), body.Name);
                Assert.That(body.RootPart.Scale.X, Is.LessThanOrEqualTo(10f), "inside the region's physical size limit");
            }

            // Near the build area (within 20 m of its corner) and not in it (the other test), and the border ball 6 m from the seam.
            double toBuild = Math.Sqrt(Math.Pow(Math.Max(0, TerrainModel.BuildMinX - ball.RootPart.GroupPosition.X), 2) + Math.Pow(Math.Max(0, ball.RootPart.GroupPosition.Y - TerrainModel.BuildMaxY), 2));
            Assert.That(toBuild, Is.LessThanOrEqualTo(20.0));
            Assert.That(256f - borderBall.RootPart.GroupPosition.X, Is.InRange(3f, 10f), "a few metres from the seam");
        }

        [Test]
        public void TheMeshRampIsAMeshAssetInTheArchiveWithAPhysicsShapeTheSimulatorsMesherReadsBack()
        {
            SceneObjectGroup ramp = Find(A, "Mesh ramp");
            PrimitiveBaseShape shape = ramp.RootPart.Shape;
            Assert.That(shape.SculptEntry, Is.True);
            Assert.That(shape.SculptType, Is.EqualTo((byte)SculptType.Mesh));

            Dictionary<string, byte[]> archive = ReadArchive(Oar(A));
            string entry = "assets/" + shape.SculptTexture + "_mesh.llmesh";
            Assert.That(archive.ContainsKey(entry), Is.True, entry + " is not in the archive");
            byte[] asset = archive[entry];
            Assert.That(asset, Is.EqualTo(RampMesh.Build()));

            ProviderRegistry.Instance.RegisterInterface<AssetStore>(SceneHelper.CreateLocalAssetStore());
            Meshmerizer mesher = new Meshmerizer();
            Vector3 size = ramp.RootPart.Scale;

            // The triangle mesh (the static shape a prim made of the mesh has): the eight triangles of the wedge, filling the prim's box.
            PrimitiveBaseShape forMesh = shape.Copy();
            forMesh.SculptData = asset;
            MeshingResult tri = mesher.CreateMeshFromPrimMesher("Mesh ramp", forMesh, size, 32f, ShapeType.TriMesh, true);
            Assert.That(tri, Is.Not.Null);
            Assert.That(tri.TriMesh.getTriangleList().Count, Is.EqualTo(RampMesh.TriangleCount));
            float[] vertices = tri.TriMesh.getVertexListAsFloat();
            float maxX = float.MinValue, maxZ = float.MinValue, minZ = float.MaxValue;
            for (int i = 0; i < vertices.Length; i += 3)
            {
                maxX = Math.Max(maxX, vertices[i]);
                maxZ = Math.Max(maxZ, vertices[i + 2]);
                minZ = Math.Min(minZ, vertices[i + 2]);
            }
            Assert.That(maxX, Is.EqualTo(size.X / 2f).Within(0.01), "it spans the prim's box");
            Assert.That(maxZ - minZ, Is.EqualTo(size.Z).Within(0.01), "and rises the whole height");
        }

        [Test]
        public void TheMeshAssetHasAllFourLevelsOfDetailAndTheHullAndThePhysicsMeshAsTheViewersWriteThem()
        {
            byte[] asset = RampMesh.Build();
            OSDMap header;
            long start;
            using (MemoryStream stream = new MemoryStream(asset))
            {
                header = (OSDMap)OSDParser.DeserializeLLSDBinary(stream);
                start = stream.Position;
            }

            Assert.That(header["version"].AsInteger(), Is.EqualTo(1));
            foreach (string block in new[] { "lowest_lod", "low_lod", "medium_lod", "high_lod", "physics_convex", "physics_mesh" })
            {
                OSDMap where = (OSDMap)header[block];
                int offset = (int)start + where["offset"].AsInteger();
                int size = where["size"].AsInteger();
                Assert.That(offset + size, Is.LessThanOrEqualTo(asset.Length), block);

                // zlib: 0x78 first, then deflate; it inflates to LLSD.
                Assert.That(asset[offset], Is.EqualTo(0x78), block);
                using (MemoryStream inflated = new MemoryStream())
                {
                    using (ZLibStream zlib = new ZLibStream(new MemoryStream(asset, offset, size), CompressionMode.Decompress))
                        zlib.CopyTo(inflated);
                    OSD content = OSDParser.DeserializeLLSDBinary(inflated.ToArray());
                    if (block == "physics_convex")
                        Assert.That(((OSDMap)content).ContainsKey("HullList"), Is.True);
                    else
                        Assert.That(((OSDArray)content)[0], Is.InstanceOf<OSDMap>(), block);
                }
            }
        }

        [Test]
        public void RegionBHasItsOwnHelloBoxSoTheSecondSimulatorRunsAScript()
        {
            SceneObjectGroup box = Find(B, "Hello box");
            TaskInventoryItem script = box.RootPart.TaskInventory.Values.Single();
            Assert.That(ReadArchive(Oar(B)).ContainsKey("assets/" + script.AssetID + "_script.lsl"), Is.True);
        }
    }
}
