using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The seed world of the Compose test grid: Region A (1000, 1000), the main test yard, and Region B (1001, 1000), its neighbour across A's east edge. The hand pass in a viewer before a release
    /// needs something to sit on, a border to cross, a script that talks: this is where those are, the same on every grid. The layout is C# so that a place and a
    /// size are checked by the compiler and by the tests; the scripts and the notecards are readable files in <c>deploy/compose/seed/</c>.
    /// <para>Region A, north is +y: the welcome sign at the landing point (128, 128 is where a new avatar arrives), the chair, the Hello box, the giver box and the teleporter pad in a row 6 m south of the
    /// border path, the no-copy cube beside them; the shape gallery and the texture wall to the north, the mesh ramp north-east, the contents test box (a hundred items inside it) 8 m west of the welcome sign, the physical objects south-west of the flat 80 m square build area (x 150 to 230,
    /// y 20 to 100), and a physical ball 6 m from the border. The ride platform (<see cref="RidePlatform"/>, a box that carries a rider over the border and back) waits at A 226, 104. The border path runs east along y = 128 from the middle of A into B, and crosses the border over a trench 5 m deep (16 m along the path, 20 m across, with a walk-out ramp at its west end): the tiles are a bridge at the path height, so a fall through at the crossing is visible.</para>
    /// </summary>
    public static class SeedWorld
    {
        /// <summary>The names the regions have in <c>deploy/compose/config/regions</c>.</summary>
        public const string RegionAName = "Test Region A", RegionBName = "Test Region B";

        /// <summary>The landing point: where a new avatar arrives (the account's home is 128, 128), and the welcome sign's neighbourhood.</summary>
        public static readonly Vector3 Landing = new Vector3(128, 128, (float)TerrainModel.Land);

        /// <summary>Where the border path runs: the line y = 128, from the middle of region A to 96 m into region B.</summary>
        public const float PathY = 128f;

        /// <summary>The world as it has it: the stations of region A, for the docs and the tests to name.</summary>
        public static readonly string[] StationNames =
        {
            "Welcome sign", "Chair", "Hello box", "Giver box", "Teleporter to Region B", "No-copy cube", "Mesh ramp", "Physical ball at the border", "Contents test box",
        };

        /// <summary>Builds both regions.</summary>
        public static BuiltRegion[] Build(ContentFiles content)
        {
            return new[] { BuildRegionA(content), BuildRegionB(content) };
        }

        /// <summary>The names of the regions the crossing harness puts beside region A when it runs a release of an earlier minor there (brief 123 item A9), and the archives they are written to.</summary>
        public const string RegionWestName = "Test Region West", RegionNorthName = "Test Region North", RegionSouthName = "Test Region South";
        public const string RegionWestArchive = "region-west.oar", RegionNorthArchive = "region-north.oar", RegionSouthArchive = "region-south.oar";

        /// <summary>
        /// The ground of the regions west, north and south of region A, for the crossing harness's earlier neighbours (brief 123 item A9): <c>region-west.oar</c>, <c>region-north.oar</c> and <c>region-south.oar</c>. Each is the one height field of
        /// <see cref="TerrainModel"/> over the region's own place, so its ground is continuous with A's at the shared edge, and nothing else: the lanes of the harness's scenarios are level ground in A and in the neighbour (the lanes are in
        /// <c>tests/Halcyon.ViewerTests/CrossingPrevious.cs</c>, checked against A's objects by the tests of this project), and the region of an earlier release is given nothing that release might not read but the
        /// archive's terrain. They are not part of the seed world of a grid: <c>--previous-neighbours</c> writes them beside the others.
        /// </summary>
        public static BuiltRegion[] BuildPreviousNeighbours(ContentFiles content)
        {
            return new[]
            {
                new RegionBuilder(RegionWestName, content).Finish(RegionWestArchive, -1, 0),
                new RegionBuilder(RegionNorthName, content).Finish(RegionNorthArchive, 0, 1),
                new RegionBuilder(RegionSouthName, content).Finish(RegionSouthArchive, 0, -1),
            };
        }

        /// <summary>The z of the centre of a prim of height <paramref name="height"/> standing on the level ground.</summary>
        internal static float OnGround(float height)
        {
            return (float)TerrainModel.Land + height / 2f;
        }

        private static BuiltRegion BuildRegionA(ContentFiles content)
        {
            RegionBuilder b = new RegionBuilder(RegionAName, content);

            WelcomeSign(b);
            BorderPath(b, 'A', firstCentreX: 136f, count: 8, markerX: 248f, markerText: "Region A\nThe border is 8 m east: walk on into Region B.\nThe path crosses it over a trench.", markerRed: 255, markerGreen: 90, markerBlue: 90);
            CrossingBridge.Build(b, 'A');
            RidePlatform.Build(b);
            Chair(b);
            HelloBox(b, 136f, 122f);
            GiverBox(b);
            Teleporter(b, "Teleporter to Region B", "teleport-to-b", 156f, 122f, "Touch: the map opens at Region B.", 120, 200, 255);
            NoCopyCube(b);
            ShapeGallery(b);
            TextureWall(b);
            PhysicalObjects(b);
            MeshRamp(b);
            ContentsTest.Build(b);
            Captured.Add(b, "region-a");

            return b.Finish("region-a.oar", 0);
        }

        private static BuiltRegion BuildRegionB(ContentFiles content)
        {
            RegionBuilder b = new RegionBuilder(RegionBName, content);

            BorderPath(b, 'B', firstCentreX: 8f, count: 6, markerX: 8f, markerText: "Region B\nYou crossed the border: Region A is back to the west.\nThe trench was under the path.", markerRed: 110, markerGreen: 150, markerBlue: 255);
            CrossingBridge.Build(b, 'B');
            LandingSign(b);
            Teleporter(b, "Teleporter to Region A", "teleport-to-a", 32f, 122f, "Touch: the map opens at Region A.", 255, 190, 120);
            HelloBox(b, 40f, 122f);
            WalkField.Build(b);
            Captured.Add(b, "region-b");

            return b.Finish("region-b.oar", 1);
        }

        // Item 1: the welcome sign, at the landing point (the avatar lands on 128, 128; the sign stands 8 m north of it, facing south).
        private static void WelcomeSign(RegionBuilder b)
        {
            SceneObjectGroup sign = b.Add("Welcome sign", RegionBuilder.Box(), new Vector3(4f, 0.2f, 2.5f), new Vector3(128f, 136f, OnGround(2.5f)));
            RegionBuilder.Colour(sign.RootPart, 0.95f, 0.9f, 0.7f);
            RegionBuilder.HoverText(sign.RootPart,
                "Halcyon test world: Region A\n"
                + "Sit: chair   Cross regions: path east, over a trench\n"
                + "Scripts: Hello box   Give: giver box\n"
                + "Teleport: pad   Textures: wall   Shapes: gallery\n"
                + "No-copy: red cube   Physics: balls, stack\n"
                + "Mesh: ramp   Build: the flat square south-east");
        }

        // Region B's sign: where the pad of Region A sends the map (24, 128).
        private static void LandingSign(RegionBuilder b)
        {
            SceneObjectGroup sign = b.Add("Landing sign", RegionBuilder.Box(), new Vector3(4f, 0.2f, 2.5f), new Vector3(24f, 136f, OnGround(2.5f)));
            RegionBuilder.Colour(sign.RootPart, 0.7f, 0.8f, 0.95f);
            RegionBuilder.HoverText(sign.RootPart,
                "Halcyon test world: Region B\n"
                + "Teleport: the pad takes you back to Region A\n"
                + "Cross regions: the path west is the border path\n"
                + "Scripts: the Hello box\n"
                + "Walk field: the flat area east of the path's end (x 104 to 204)");
        }

        /// <summary>The hover text of the two tiles that meet at the border: what a fall through the path there means (brief 58).</summary>
        public const string TrenchText = "The path crosses the border over a trench 5 m deep: if you fall through at the crossing, you land in the trench.";

        // Item 2: the border path, a line of flat prims from A's centre east over the seam and on into B, and a post on each side of the border. Under the path at the seam is a trench
        // (TerrainModel): the tiles are a bridge at the path height, so a fall through at the crossing drops the avatar 5 m to a floor where it is seen, and staying on the tiles shows the crossing holds.
        private static void BorderPath(RegionBuilder b, char side, float firstCentreX, int count, float markerX, string markerText, byte markerRed, byte markerGreen, byte markerBlue)
        {
            for (int i = 0; i < count; i++)
            {
                SceneObjectGroup tile = b.Add("Border path " + side + " " + (i + 1), RegionBuilder.Box(), new Vector3(16f, 4f, 0.2f), new Vector3(firstCentreX + 16f * i, PathY, OnGround(0.2f)));
                // Alternate two greys so that the tiles can be told apart from the air: a path of one colour is hard to see edge on.
                float grey = i % 2 == 0 ? 0.55f : 0.65f;
                RegionBuilder.Colour(tile.RootPart, grey, grey, grey);

                // The tile on each side of the border says what is under it.
                bool overSeam = side == 'A' ? i == count - 1 : i == 0;
                if (overSeam)
                    RegionBuilder.HoverText(tile.RootPart, TrenchText, 255, 220, 120);
            }

            // The posts stand beside the path, north of the trench (its rim ends 3 m beyond y 138). They are markers, so they are phantom: they stand in the sweep of the crossing measurements'
            // vehicle turns (a 1 m vehicle flying at 30.8 m clears their 31 m tops by nothing), and a vehicle that struck one after a clean crossing was counted as bounced back.
            SceneObjectGroup post = b.Add("Border post " + side, RegionBuilder.Cylinder(), new Vector3(0.6f, 0.6f, 6f), new Vector3(markerX, PathY + 18f, OnGround(6f)));
            RegionBuilder.Phantom(post);
            RegionBuilder.Colour(post.RootPart, markerRed / 255f, markerGreen / 255f, markerBlue / 255f);
            RegionBuilder.HoverText(post.RootPart, markerText, markerRed, markerGreen, markerBlue);
        }

        // Item 3: a chair of six prims with a sit target on the root (the seat).
        private static void Chair(RegionBuilder b)
        {
            const float x = 120f, y = 122f;
            SceneObjectGroup chair = b.Add("Chair", RegionBuilder.Box(), new Vector3(0.8f, 0.8f, 0.1f), new Vector3(x, y, OnGround(0.1f) + 0.45f));
            RegionBuilder.Colour(chair.RootPart, 0.55f, 0.32f, 0.15f);
            RegionBuilder.HoverText(chair.RootPart, "Chair\nRight-click, Sit Here\n(then stand, and link and unlink its parts)", 255, 220, 180);

            // The back is on the west side: the avatar sits facing east, towards the path.
            SceneObjectPart back = b.Link(chair, "Back", RegionBuilder.Box(), new Vector3(0.1f, 0.8f, 0.8f), new Vector3(x - 0.35f, y, OnGround(0.1f) + 0.45f + 0.45f));
            RegionBuilder.Colour(back, 0.55f, 0.32f, 0.15f);

            foreach ((string name, float dx, float dy) in new[] { ("Leg front left", 0.33f, 0.33f), ("Leg front right", 0.33f, -0.33f), ("Leg back left", -0.33f, 0.33f), ("Leg back right", -0.33f, -0.33f) })
            {
                SceneObjectPart leg = b.Link(chair, name, RegionBuilder.Box(), new Vector3(0.1f, 0.1f, 0.45f), new Vector3(x + dx, y + dy, OnGround(0.45f)));
                RegionBuilder.Colour(leg, 0.4f, 0.24f, 0.1f);
            }

            // Sitting: 0.5 m above the middle of the seat, facing east (no rotation).
            chair.RootPart.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
        }

        // Item 4: the Hello box says Hello when touched and every 60 seconds.
        private static void HelloBox(RegionBuilder b, float x, float y)
        {
            SceneObjectGroup box = b.Add("Hello box", RegionBuilder.Box(), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(x, y, OnGround(0.5f)));
            RegionBuilder.Colour(box.RootPart, 0.3f, 0.8f, 0.4f);
            RegionBuilder.HoverText(box.RootPart, "Hello box\nTouch me: I say Hello.\nI say it every minute too.", 190, 255, 200);
            b.AddScript(box.RootPart, "hello");
        }

        // Item 7: the giver box holds a notecard and a full-permission object, and gives both on touch (checklist: give; task inventory).
        private static void GiverBox(RegionBuilder b)
        {
            SceneObjectGroup box = b.Add("Giver box", RegionBuilder.Box(), new Vector3(0.6f, 0.6f, 0.6f), new Vector3(146f, 122f, OnGround(0.6f)));
            RegionBuilder.Colour(box.RootPart, 0.9f, 0.75f, 0.2f);
            RegionBuilder.HoverText(box.RootPart, "Giver box\nTouch me: I give you a notecard and a cube.\nOpen my Content tab to see them.", 255, 235, 150);
            b.AddNotecard(box.RootPart, "test-notecard", "Test notecard");
            b.AddObjectItem(box.RootPart, "Test cube", new Vector3(0.5f, 0.5f, 0.5f));
            b.AddScript(box.RootPart, "giver");
        }

        // Item 8: a teleporter pad; touch shows the map at the other region's landing point (llMapDestination).
        private static void Teleporter(RegionBuilder b, string name, string script, float x, float y, string text, byte red, byte green, byte blue)
        {
            SceneObjectGroup pad = b.Add(name, RegionBuilder.Cylinder(), new Vector3(2f, 2f, 0.2f), new Vector3(x, y, OnGround(0.2f)));
            RegionBuilder.Colour(pad.RootPart, red / 255f, green / 255f, blue / 255f);
            RegionBuilder.HoverText(pad.RootPart, name + "\n" + text, red, green, blue);
            b.AddScript(pad.RootPart, script);
        }

        // Item 9: a no-copy cube with hover text that says so (the take and rez permission lines).
        private static void NoCopyCube(RegionBuilder b)
        {
            SceneObjectGroup cube = b.Add("No-copy cube", RegionBuilder.Box(), new Vector3(1f, 1f, 1f), new Vector3(110f, 122f, OnGround(1f)));
            RegionBuilder.Colour(cube.RootPart, 0.85f, 0.15f, 0.15f);
            RegionBuilder.HoverText(cube.RootPart, "No-copy cube\nYou may not copy me: Take me and I leave the world;\nrez me from inventory and I leave your inventory.", 255, 170, 170);
            RegionBuilder.NoCopy(cube);
        }

        // Item 5: one of each primitive type, then variants with a cut, a hollow, a twist and a taper. All solid (not phantom), so they also test the mesher and the physics shapes.
        private static void ShapeGallery(RegionBuilder b)
        {
            const float size = 2f;
            const float baseY = 150f, variantY = 156f, firstX = 92f, step = 4f;

            (string name, PrimitiveBaseShape shape)[] basics =
            {
                ("Box", Shapes.Box()),
                ("Cylinder", Shapes.Cylinder()),
                ("Prism", Shapes.Prism()),
                ("Sphere", Shapes.Sphere()),
                ("Torus", Shapes.Torus()),
                ("Tube", Shapes.Tube()),
                ("Ring", Shapes.Ring()),
            };
            for (int i = 0; i < basics.Length; i++)
                GalleryPiece(b, "Shape: " + basics[i].name, basics[i].shape, firstX + step * i, baseY, size);

            (string name, PrimitiveBaseShape shape)[] variants =
            {
                ("Box, cut 25% to 75%", Shapes.Cut(Shapes.Box(), 0.25f, 0.75f)),
                ("Cylinder, hollow 50%", Shapes.Hollow(Shapes.Cylinder(), 0.5f)),
                ("Box, twisted", Shapes.Twist(Shapes.Box(), 0.5f)),
                ("Cylinder, tapered", Shapes.Taper(Shapes.Cylinder(), 0.5f)),
                ("Sphere, profile cut 0 to 50%", Shapes.ProfileCut(Shapes.Sphere(), 0f, 0.5f)),
                ("Prism, hollow 40%", Shapes.Hollow(Shapes.Prism(), 0.4f)),
                ("Torus, twisted", Shapes.Twist(Shapes.Torus(), 0.5f)),
                ("Tube, hollow 30%, cut 0 to 75%", Shapes.Cut(Shapes.Hollow(Shapes.Tube(), 0.3f), 0f, 0.75f)),
            };
            for (int i = 0; i < variants.Length; i++)
                GalleryPiece(b, "Shape: " + variants[i].name, variants[i].shape, firstX + step * i, variantY, size);
        }

        private static void GalleryPiece(RegionBuilder b, string name, PrimitiveBaseShape shape, float x, float y, float size)
        {
            SceneObjectGroup piece = b.Add(name, shape, new Vector3(size, size, size), new Vector3(x, y, OnGround(size)));
            RegionBuilder.Colour(piece.RootPart, 0.75f, 0.8f, 0.9f);
            RegionBuilder.HoverText(piece.RootPart, name.Substring("Shape: ".Length), 220, 230, 255);
        }

        // Item 6: ten panels of default textures; each shows one thing a face can have: repeats, an offset, a rotation, a colour, glow, transparency, full bright, a flip, shine.
        private static void TextureWall(RegionBuilder b)
        {
            (string name, UUID texture, Action<Primitive.TextureEntryFace> face)[] panels =
            {
                ("Plain (the default texture)", DefaultTextures.Plywood, null),
                ("Repeats 4 by 4", DefaultTextures.Bricks, f => { f.RepeatU = 4f; f.RepeatV = 4f; }),
                ("Offset 0.25, 0.25; repeats 2 by 2", DefaultTextures.Cobbles, f => { f.RepeatU = 2f; f.RepeatV = 2f; f.OffsetU = 0.25f; f.OffsetV = 0.25f; }),
                ("Rotated 45 degrees", DefaultTextures.Cedar, f => { f.Rotation = (float)(Math.PI / 4.0); }),
                ("Colour: a red tint", DefaultTextures.Mahogany, f => { f.RGBA = new Color4(1f, 0.4f, 0.4f, 1f); }),
                ("Glow 0.5", DefaultTextures.GraniteBlock, f => { f.Glow = 0.5f; }),
                ("Transparency 50%", DefaultTextures.GlassTile, f => { f.RGBA = new Color4(1f, 1f, 1f, 0.5f); }),
                ("Full bright", DefaultTextures.Mosaic, f => { f.Fullbright = true; }),
                ("Mirrored (repeat U -1)", DefaultTextures.Grass, f => { f.RepeatU = -1f; }),
                ("Shiny: high", DefaultTextures.Steel, f => { f.Shiny = Shininess.High; }),
            };

            for (int i = 0; i < panels.Length; i++)
            {
                SceneObjectGroup panel = b.Add("Texture: " + panels[i].name, RegionBuilder.Box(), new Vector3(2f, 0.2f, 2f), new Vector3(150f + 3f * i, 164f, OnGround(2f)));
                RegionBuilder.Texture(panel.RootPart, panels[i].texture, panels[i].face);
                RegionBuilder.HoverText(panel.RootPart, panels[i].name, 255, 255, 255);
            }
        }

        /// <summary>The boxes of region A's stack: eight of 0.3 m.</summary>
        internal const int StackBoxes = 8;
        internal const float StackBoxSize = 0.3f;

        // Item 10: a stack of eight physical boxes and a physical ball near the build area, and a physical ball 6 m from the border. The boxes are 0.3 m of wood, 16 kg each: a person can topple them (brief 79d,
        // ADR physics/0008: an avatar is a body of 68 kg, and the old stack of five 1 m boxes weighed 3 tonnes and stood against a walk, a run and a flight; boxes of 0.5 m, 75 kg each, still stand against a
        // walk and a run and fall only to an avatar flying into them).
        private static void PhysicalObjects(RegionBuilder b)
        {
            for (int i = 0; i < StackBoxes; i++)
            {
                SceneObjectGroup box = b.Add("Physical box " + (i + 1), RegionBuilder.Box(), new Vector3(StackBoxSize, StackBoxSize, StackBoxSize), new Vector3(140f, 106f, OnGround(StackBoxSize) + StackBoxSize * i));
                RegionBuilder.Colour(box.RootPart, 0.3f, 0.5f + 0.05f * i, 0.9f - 0.05f * i);
                RegionBuilder.Physical(box);
            }

            SceneObjectGroup ball = b.Add("Physical ball", RegionBuilder.Sphere(), new Vector3(1f, 1f, 1f), new Vector3(144f, 108f, OnGround(1f) + 3f));
            RegionBuilder.Colour(ball.RootPart, 0.95f, 0.5f, 0.1f);
            RegionBuilder.Physical(ball);

            // It starts 3 m up and falls when the region starts: the first thing that shows physics runs. 6 m west of the border, 16 m north of the path (beside the trench), it is where an avatar crossing finds it.
            SceneObjectGroup borderBall = b.Add("Physical ball at the border", RegionBuilder.Sphere(), new Vector3(1f, 1f, 1f), new Vector3(250f, 144f, OnGround(1f) + 3f));
            RegionBuilder.Colour(borderBall.RootPart, 0.95f, 0.85f, 0.1f);
            RegionBuilder.HoverText(borderBall.RootPart, "Physical ball: push it over the border.", 255, 240, 150);
            RegionBuilder.Physical(borderBall);
        }

        // Item 11: a mesh ramp with a physics shape, that an avatar can walk up and stand on (checklist: rez and edit mesh).
        private static void MeshRamp(RegionBuilder b)
        {
            // 8 m long and 4 m wide, 3 m high at the east end: 0.375 of a metre of rise for each metre.
            SceneObjectGroup ramp = b.Add("Mesh ramp", RampShape(b), new Vector3(8f, 4f, 3f), new Vector3(205f, 150f, OnGround(3f)));
            RegionBuilder.HoverText(ramp.RootPart, "Mesh ramp\nWalk up it: the mesh has a physics shape.", 255, 255, 200);
        }

        /// <summary>A mesh prim shape of the ramp mesh (the wedge that rises to the east; the prim's size scales it), whose asset the archive of the region carries.</summary>
        internal static PrimitiveBaseShape RampShape(RegionBuilder b)
        {
            byte[] mesh = RampMesh.Build();
            UUID meshId = SeedIds.ForContent("mesh/ramp", mesh);
            b.AddAsset(new SeedAsset(meshId, AssetType.Mesh, mesh));

            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.SculptEntry = true;
            shape.SculptType = (byte)SculptType.Mesh;
            shape.SculptTexture = meshId;
            return shape;
        }
    }
}
