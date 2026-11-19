using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The second bridge over the trench at the seam, built the classic way: two identically shaped prims, one rezzed in each region, lying on top of each other across the border, the one in region B
    /// fully transparent (the owner's request of 2026-11-19; the first bridge is the border path, whose tiles each region owns and which meet at the border). Whichever region the avatar is in, it has
    /// a collidable surface under it, made by a prim of that region, on both sides of the border. A viewer sees only the plank of region A.
    /// <para><b>Why the centres are where they are.</b> A prim's position (its root) must be inside its own region (0 to 255.99 m on each axis: a position of 256 is the neighbour's 0). Two prims at one
    /// global position would therefore have to be centred on the border, which only region B can do (x = 0 is its west edge); region A's last centimetre is x = 255.99, 1 cm short. So region B's plank
    /// is centred on the border (B x = 0, global 256) and region A's is centred 1 cm to the west of it (A x = 255.99): the same size, shape and rotation, and the same volume in global metres to within that centimetre.
    /// Each plank reaches half its length past the border into the neighbour. A prim whose centre is in a region may overhang that region's edge (only its position is limited), so each region's
    /// physics world holds the whole plank under the avatar as it approaches the border and as it crosses, and the twin in the other region does the same for the other direction.</para>
    /// <para><b>Why it is 56 m long.</b> The planks must start and end on solid ground at the path's height, and the trench is between: its floor is global x 248 to 264, its walk-out ramp reaches land level
    /// 20 m west of the floor (x = 228) and its east rim is level 3 m past it (x = 267). With the centres on the border the plank is as long on the east as on the west, so 28 m each side (228 to 284). The ends
    /// stand 0.2 m above the land, a step an avatar climbs (the same step the path's first tile has). It is 3 m wide and 0.2 m thick at y = 122, 6 m south of the border path's line, 2.5 m clear of its tiles and inside the trench's width.</para>
    /// </summary>
    public static class CrossingBridge
    {
        /// <summary>The planks' names: the visible one in region A, the transparent one in region B, and the sign beside the bridge.</summary>
        public const string PlankAName = "Crossing bridge A", PlankBName = "Crossing bridge B", SignName = "Crossing bridge sign", Prefix = "Crossing bridge ";

        /// <summary>The line the bridge runs along (y, the same in both regions), south of the border path's y = 128.</summary>
        public const float Y = 122f;

        /// <summary>The size of each plank: 56 m along the bridge, 3 m wide, 0.2 m thick.</summary>
        public static readonly Vector3 Size = new Vector3(56f, 3f, 0.2f);

        /// <summary>Region A's plank is centred here (region metres): the last centimetre of the region, 1 cm west of the border.</summary>
        public const float CentreInA = 255.99f;

        /// <summary>Region B's plank is centred here (region metres): on the border.</summary>
        public const float CentreInB = 0f;

        /// <summary>The hover text of the visible plank, at the border: what the bridge is.</summary>
        public const string PlankText = "Crossing bridge: two overlapped prims, one per region; the one in the other region is invisible. Walk it from either side: no fall at the border.";

        /// <summary>The hover text of the sign.</summary>
        public const string SignText = "Crossing bridge\nTwo identical planks, one in each region, lie on top of each other across the border (56 m long, the border at the middle). Region B's is invisible. Compare it with the grey path 6 m north.";

        /// <summary>Builds what belongs in the region (<paramref name="side"/> is 'A' or 'B').</summary>
        public static void Build(RegionBuilder b, char side)
        {
            if (side == 'A')
            {
                SceneObjectGroup plank = b.Add(PlankAName, RegionBuilder.Box(), Size, new Vector3(CentreInA, Y, SeedWorld.OnGround(Size.Z)));
                RegionBuilder.Texture(plank.RootPart, DefaultTextures.Cedar);
                RegionBuilder.HoverText(plank.RootPart, PlankText, 255, 230, 160);
                plank.RootPart.Description = "Region A's half of the crossing bridge: Region B holds an identical invisible one on top of it";

                // The sign stands south of the trench, clear of its rim (which ends 3 m south of y 118).
                SceneObjectGroup sign = b.Add(SignName, RegionBuilder.Box(), new Vector3(4f, 0.2f, 2.5f), new Vector3(244f, 110f, SeedWorld.OnGround(2.5f)));
                RegionBuilder.Colour(sign.RootPart, 0.95f, 0.85f, 0.6f);
                RegionBuilder.HoverText(sign.RootPart, SignText, 255, 230, 160);
            }
            else
            {
                SceneObjectGroup plank = b.Add(PlankBName, RegionBuilder.Box(), Size, new Vector3(CentreInB, Y, SeedWorld.OnGround(Size.Z)));

                // Fully transparent on every face: the transparent texture and an alpha of 0 on the default (a box has no face entries of its own). It still collides.
                RegionBuilder.Texture(plank.RootPart, DefaultTextures.Transparent, face => face.RGBA = new Color4(1f, 1f, 1f, 0f));
                plank.RootPart.Description = "Region B's half of the crossing bridge: invisible, identical to the visible one in Region A that lies on it";
            }
        }

        /// <summary>The manifest's account of the bridge in <paramref name="region"/>: its line and global extent, and every object with its name, prims, whether it is transparent and its text; null for a region without it.</summary>
        public static object Manifest(BuiltRegion region)
        {
            List<SceneObjectGroup> objects = region.Objects.Where(o => o.RootPart.Name.StartsWith(Prefix, StringComparison.Ordinal)).ToList();
            if (objects.Count == 0)
                return null;

            SceneObjectPart plank = objects.Single(o => o.RootPart.Name != SignName).RootPart;
            double shift = region.Column * (double)TerrainModel.Size;
            return new
            {
                y = (double)plank.GroupPosition.Y,
                minX = shift + plank.GroupPosition.X - plank.Scale.X / 2.0,
                maxX = shift + plank.GroupPosition.X + plank.Scale.X / 2.0,
                objects = objects.Select(o => new
                {
                    name = o.RootPart.Name,
                    prims = o.GetParts().Count,
                    transparent = o.RootPart.Shape.Textures.DefaultTexture.RGBA.A < 0.004f,
                    text = o.RootPart.Text,
                }).ToArray(),
            };
        }
    }
}
