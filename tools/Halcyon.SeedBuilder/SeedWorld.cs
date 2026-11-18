using System;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The seed world of the Compose test grid: Region A (1000, 1000), the main test yard, and Region B (1001, 1000), its neighbour across A's east edge. The release checklist
    /// (<c>docs/viewer-validation.md</c>) needs something to sit on, a border to cross, a script that talks: this is where those are, the same on every grid. The layout is C# so that a place and a
    /// size are checked by the compiler and by the tests; the scripts and the notecards are readable files in <c>deploy/compose/seed/</c>.
    /// </summary>
    public static class SeedWorld
    {
        /// <summary>The names the regions have in <c>deploy/compose/config/regions</c>.</summary>
        public const string RegionAName = "Test Region A", RegionBName = "Test Region B";

        /// <summary>The landing point: where a new avatar arrives (the account's home is 128, 128), and the welcome sign's neighbourhood.</summary>
        public static readonly Vector3 Landing = new Vector3(128, 128, (float)TerrainModel.Land);

        /// <summary>Where the border path runs: the line y = 128, from the middle of region A to 96 m into region B.</summary>
        public const float PathY = 128f;

        /// <summary>Builds both regions.</summary>
        public static BuiltRegion[] Build(ContentFiles content)
        {
            return new[] { BuildRegionA(content), BuildRegionB(content) };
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
            BorderPath(b, RegionAName, 'A', firstCentreX: 136f, count: 8, markerX: 248f, markerText: "Region A\nThe border is 8 m east: walk on into Region B.", markerRed: 255, markerGreen: 90, markerBlue: 90);
            Chair(b);
            HelloBox(b);

            return b.Finish("region-a.oar", 0);
        }

        private static BuiltRegion BuildRegionB(ContentFiles content)
        {
            RegionBuilder b = new RegionBuilder(RegionBName, content);

            BorderPath(b, RegionBName, 'B', firstCentreX: 8f, count: 6, markerX: 8f, markerText: "Region B\nYou crossed the border: Region A is back to the west.", markerRed: 110, markerGreen: 150, markerBlue: 255);

            return b.Finish("region-b.oar", 1);
        }

        // Item 1: the welcome sign, at the landing point (the avatar lands on 128, 128; the sign stands 8 m north of it, facing south).
        private static void WelcomeSign(RegionBuilder b)
        {
            SceneObjectGroup sign = b.Add("Welcome sign", RegionBuilder.Box(), new Vector3(4f, 0.2f, 2.5f), new Vector3(128f, 136f, OnGround(2.5f)));
            RegionBuilder.Colour(sign.RootPart, 0.95f, 0.9f, 0.7f);
            RegionBuilder.HoverText(sign.RootPart,
                "Halcyon test world: Region A\n"
                + "Sit: the chair, south-west of here\n"
                + "Cross regions: the path east, over the border\n"
                + "Scripts run and chat: the Hello box\n"
                + "Land: the flat 80 m square to the south-east is for building");
        }

        // Item 2: the border path, a line of flat prims from A's centre east over the seam and on into B, and a post on each side of the border.
        private static void BorderPath(RegionBuilder b, string regionName, char side, float firstCentreX, int count, float markerX, string markerText, byte markerRed, byte markerGreen, byte markerBlue)
        {
            for (int i = 0; i < count; i++)
            {
                SceneObjectGroup tile = b.Add("Border path " + side + " " + (i + 1), RegionBuilder.Box(), new Vector3(16f, 4f, 0.2f), new Vector3(firstCentreX + 16f * i, PathY, OnGround(0.2f)));
                // Alternate two greys so that the tiles can be told apart from the air: a path of one colour is hard to see edge on.
                float grey = i % 2 == 0 ? 0.55f : 0.65f;
                RegionBuilder.Colour(tile.RootPart, grey, grey, grey);
            }

            SceneObjectGroup post = b.Add("Border post " + side, RegionBuilder.Cylinder(), new Vector3(0.6f, 0.6f, 6f), new Vector3(markerX, PathY + 6f, OnGround(6f)));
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

            // Sitting: 0.45 m above the middle of the seat, facing east (no rotation).
            chair.RootPart.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
        }

        // Item 4: the Hello box says Hello when touched and every 60 seconds.
        private static void HelloBox(RegionBuilder b)
        {
            SceneObjectGroup box = b.Add("Hello box", RegionBuilder.Box(), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(136f, 122f, OnGround(0.5f)));
            RegionBuilder.Colour(box.RootPart, 0.3f, 0.8f, 0.4f);
            RegionBuilder.HoverText(box.RootPart, "Hello box\nTouch me: I say Hello.\nI say it every minute too.", 190, 255, 200);
            b.AddScript(box.RootPart, "hello");
        }
    }
}
