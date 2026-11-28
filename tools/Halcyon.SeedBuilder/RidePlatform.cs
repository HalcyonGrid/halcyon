using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The ride platform (handoff brief 63d, stage A; the owner's request of 2026-11-27): a 2 m box that waits at its home, non-physical, and when it is started turns physical and drives round trips over the A/B border
    /// with a rider seated or standing on it, so that the owner sees in Firestorm what a ridden physical object does at a border, and the headless viewer measures it (<c>CrossingPlatformTests</c>). The script is the owner's
    /// platform script (<c>llMoveToTarget</c>, tau 0.3, every 0.1 s, a target held in global coordinates, rotation locked, buoyancy 1) with a start, a stop and a home added (<c>deploy/compose/seed/scripts/ride-platform.lsl</c>).
    /// <para><b>Where it is.</b> Region A, on the lane y = 104, clear of everything the crossing harness uses: its vehicle lane (112), the bridge (122, 120.5 to 123.5), the border path (128) and the trench (rim y 115 to 141),
    /// and just north of the build area (y up to 100). The land is level 25 m the whole way (the test asserts it). It is a box 2 m by 2 m and 0.4 m thick centred at A x 226 (global 226), 30 m west of the border, so that a
    /// 60 m travel east puts its far end 30 m into region B (B x 30). Its top is 0.4 m above the ground at home: a step an avatar climbs (the same step the walk field's second step has; the limit is 0.45 m).</para>
    /// <para><b>Speed and travel</b> are the object's description, as the walk field's movers read their travel: <c>&lt;speed m/s, travel m, round trips&gt;</c>, <c>&lt;2.0, 60.0, 1.0&gt;</c> by default; the owner changes them in the
    /// Edit floater without editing the script (they are read each time it starts).</para>
    /// </summary>
    public static class RidePlatform
    {
        /// <summary>The platform's name and its sign's.</summary>
        public const string PlatformName = "Ride platform", SignName = "Ride platform sign";

        /// <summary>The lane (y, the same in both regions) it runs along, and the x of its centre at home (region A metres, which are global metres).</summary>
        public const float Y = 104f, HomeX = 226f;

        /// <summary>The platform: 2 m by 2 m by 0.4 m.</summary>
        public static readonly Vector3 Size = new Vector3(2f, 2f, 0.4f);

        /// <summary>The speed (m/s), the travel east of home (m) and the round trips, as the description holds them.</summary>
        public const float Speed = 2f, Travel = 60f, Trips = 1f;

        /// <summary>The channel the platform listens on (7000 and the number of check 62 of docs/physics-validation.md): <c>go</c> starts it for a rider who wants to stand on it, <c>home</c> sends it home.</summary>
        public const int Channel = 7062;

        /// <summary>The description: speed, travel and round trips.</summary>
        public const string Description = "<2.0, 60.0, 1.0>";

        /// <summary>The hover text of the platform: what it is and how to start it.</summary>
        public const string PlatformText = "Ride platform (check 62)\nSit: click it (Ride). Stand: right-click, Touch (or say /7062 go) and step on in the middle within 5 s.\nIt runs 60 m over the border at 2 m/s and comes home.";

        /// <summary>The hover text of the sign: what a good ride looks like.</summary>
        public const string SignText = "Ride platform: a good ride\nStanding: you stay on it across the border, no wall, no fall, no step back.\nSitting: it keeps its speed through the border with no stop and no catch-up.\nCamera on the platform. Compare it with the same ride in Second Life.";

        /// <summary>Builds what belongs in region A.</summary>
        public static void Build(RegionBuilder b)
        {
            SceneObjectGroup platform = b.Add(PlatformName, RegionBuilder.Box(), Size, new Vector3(HomeX, Y, SeedWorld.OnGround(Size.Z)));
            RegionBuilder.Texture(platform.RootPart, DefaultTextures.Mosaic, face => face.RGBA = new Color4(0.55f, 0.85f, 1f, 1f));
            RegionBuilder.HoverText(platform.RootPart, PlatformText, 150, 220, 255);
            platform.RootPart.Description = Description;
            b.AddScript(platform.RootPart, "ride-platform");

            // The sign stands 5 m west of the platform and 3 m north of its lane, where a rider arrives from: clear of the lane, the build area (its 2 m reach ends at y 105) and the harness's vehicle lane at y 112.
            SceneObjectGroup sign = b.Add(SignName, RegionBuilder.Box(), new Vector3(4f, 0.2f, 2.5f), new Vector3(HomeX - 5f, Y + 3f, SeedWorld.OnGround(2.5f)));
            RegionBuilder.Colour(sign.RootPart, 0.7f, 0.9f, 1f);
            RegionBuilder.HoverText(sign.RootPart, SignText, 150, 220, 255);
        }

        /// <summary>The manifest's account of the platform in <paramref name="region"/>: its lane, home and the far end of its travel in global metres, the speed and travel, and each object's name, text and whether it is physical; null for a region without it.</summary>
        public static object Manifest(BuiltRegion region)
        {
            List<SceneObjectGroup> objects = region.Objects.Where(o => o.RootPart.Name == PlatformName || o.RootPart.Name == SignName).ToList();
            if (objects.Count == 0)
                return null;

            SceneObjectPart platform = objects.Single(o => o.RootPart.Name == PlatformName).RootPart;
            double shift = region.Column * (double)TerrainModel.Size;
            return new
            {
                y = (double)platform.GroupPosition.Y,
                homeX = shift + platform.GroupPosition.X,
                farX = shift + platform.GroupPosition.X + Travel,
                speed = (double)Speed,
                travel = (double)Travel,
                trips = (int)Trips,
                channel = Channel,
                description = platform.Description,
                objects = objects.Select(o => new
                {
                    name = o.RootPart.Name,
                    prims = o.GetParts().Count,
                    physical = (o.RootPart.ObjectFlags & (uint)PrimFlags.Physics) != 0,
                    text = o.RootPart.Text,
                }).ToArray(),
            };
        }
    }
}
