using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using SkiaSharp;

namespace Halcyon.SeedBuilder
{
    /// <summary>What the light-image parameter of a projector names.</summary>
    public enum ProjectorTexture
    {
        /// <summary>The builder's plain white texture, shared by every projector that does not say otherwise.</summary>
        White,

        /// <summary>The builder's quadrant texture: four solid quadrants of four colours.</summary>
        Quadrant,

        /// <summary>A fixed UUID that is not in the archive's assets (nor in the asset store).</summary>
        Missing,

        /// <summary>The null UUID.</summary>
        None,
    }

    /// <summary>
    /// The projectors of region 04, "Map Lab Night" (brief 107, stage 2e): a prim with a light parameter and a light-image parameter (<c>ExtraParams</c> kind <c>0x40</c>, 28 bytes: a texture UUID, then the field of view in radians,
    /// the focus and the ambiance, each a little-endian single), the way a script's projector rule stores it. Fourteen cases, seventeen projectors, each an object of its own with a unique name. A viewer casts the light along the prim's
    /// local -Z, so each is cited with its position, rotation, scale, light and light-image parameters as stored, the direction its local -Z points in region axes, and its texture.
    /// <para>Every case is put where the ground is level and nothing else stands within the projector's light radius times 1.5 plus 10 m; where the region cannot give that (the 200 lamps of the spiral fill it), the place with the
    /// largest shortfall that is smallest is taken, and the manifest says what is nearest and by how much it falls short (<c>clearance</c>). Placing is a search over whole metres in a fixed order: building twice gives the same places.</para>
    /// </summary>
    public static class LabProjectors
    {
        /// <summary>The manifest feature of the projectors themselves, and of the things that stand beside them (a wall, a box, a roof).</summary>
        public const string Feature = "projectors", Support = "projectors/support";

        /// <summary>The light radius of every projector that does not say otherwise, in metres.</summary>
        public const float Radius = 12f;

        /// <summary>The default light parameter of a projector: white, intensity 1, falloff 0.5.</summary>
        public const float DefaultIntensity = 1f, DefaultFalloff = 0.5f;

        /// <summary>The field of view of the projectors that do not say otherwise, in radians.</summary>
        public const float DefaultFov = 1.0f;

        /// <summary>The size of the two generated textures, in pixels on a side.</summary>
        public const int TextureSize = 64;

        /// <summary>The quadrant texture's colours (row 0 at the top): top-left, top-right, bottom-left, bottom-right.</summary>
        public static readonly SKColor TopLeft = new SKColor(220, 40, 40), TopRight = new SKColor(40, 180, 60), BottomLeft = new SKColor(50, 80, 220), BottomRight = new SKColor(240, 220, 50);

        /// <summary>A texture UUID that is in no asset store (fixed, made from a fixed name, as the missing texture of region 03).</summary>
        public static readonly UUID MissingTexture = SeedIds.Named("lab/projector/texture-not-in-the-store");

        private static readonly Vector3 Square = new Vector3(0.5f, 0.5f, 0.1f);

        /// <summary>The light's reach that counts as "something else stands within": 1.5 times its radius, and 10 m.</summary>
        public static float ClearanceOf(float lightRadius) { return lightRadius * 1.5f + 10f; }

        // ---- what is placed: a description of each case, that the search and the builder both read ------------------------

        private sealed class Part
        {
            public string Name;
            public float Dx, Dy, Height;            // the centre, from the case's origin and above the ground under it
            public Vector3 Scale;
            public Quaternion Rotation = Quaternion.Identity;
            public bool LinkedToFirst;              // a child of the case's first part, at ChildOffset in the root's own frame
            public Vector3 ChildOffset;
            public bool Projector;                  // carries a light or a light image: cited under Feature
            public int Item;
            public string Description;
            public bool Light;
            public float LightRadius = Radius;
            public bool Image;
            public ProjectorTexture Texture = ProjectorTexture.White;
            public float Fov = DefaultFov, Focus, Ambiance;
            public string For, Role;                // a support: the projector it is for, and what it is
            public float Clearance { get { return Projector ? ClearanceOf(Light ? LightRadius : 0f) : 0f; } }
        }

        private sealed class Layout
        {
            public List<Part> Parts = new List<Part>();
        }

        private static Part Proj(int item, string name, string description, float dx, float dy, float height, Vector3 scale, Quaternion rotation = default, bool light = true, bool image = true,
            ProjectorTexture texture = ProjectorTexture.White, float radius = Radius, float fov = DefaultFov, float focus = 0f, float ambiance = 0f)
        {
            return new Part
            {
                Name = name, Item = item, Description = description, Dx = dx, Dy = dy, Height = height, Scale = scale, Rotation = rotation == default ? Quaternion.Identity : rotation, Projector = true,
                Light = light, LightRadius = radius, Image = image, Texture = texture, Fov = fov, Focus = focus, Ambiance = ambiance,
            };
        }

        private static Part Prop(string name, string forProjector, string role, float dx, float dy, float height, Vector3 scale)
        {
            return new Part { Name = name, For = forProjector, Role = role, Dx = dx, Dy = dy, Height = height, Scale = scale };
        }

        private static Quaternion AboutX(double degrees) { return Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)(degrees * Math.PI / 180.0)); }

        private static Quaternion AboutZ(double degrees) { return Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(degrees * Math.PI / 180.0)); }

        /// <summary>The 14 cases of the brief's list, in order, in the shape the search places them.</summary>
        private static List<Layout> Cases()
        {
            float pair = ClearanceOf(Radius);
            List<Layout> cases = new List<Layout>();
            Layout Make(params Part[] parts) { Layout c = new Layout(); c.Parts.AddRange(parts); cases.Add(c); return c; }

            // 1 and 2: straight down, square and wide.
            Make(Proj(1, "Projector 01 down, square", "straight down, FOV 1.0, radius 12 m", 0, 0, 10f, Square));
            Make(Proj(2, "Projector 02 down, wide", "straight down, X twice Y", 0, 0, 10f, new Vector3(1.0f, 0.5f, 0.1f)));

            // 3: sideways, local -Z pointing north (a turn of 90 degrees about X), 2 m up, 8 m from a wall that faces it.
            Make(Proj(3, "Projector 03 sideways at a wall", "local -Z north, 2 m above the ground, a wall 8 m north", 0, 0, 2f, Square, AboutX(90)),
                Prop("Projector 03 wall", "Projector 03 sideways at a wall", "wall 10 x 0.5 x 6 m, centred 8 m north of the projector", 0, 8f, 3f, new Vector3(10f, 0.5f, 6f)));

            // 4: up (a turn of 180 degrees about X), 2 m above the ground.
            Make(Proj(4, "Projector 04 up", "local -Z straight up, 2 m above the ground", 0, 0, 2f, Square, AboutX(180)));

            // 5, 6 and 7: two of item 1 side by side, one clearance apart (each is "another projector" to the other).
            Make(Proj(5, "Projector 05 narrow", "FOV 0.2", 0, 0, 10f, Square, fov: 0.2f), Proj(5, "Projector 05 wide", "FOV 2.8", pair, 0, 10f, Square, fov: 2.8f));
            Make(Proj(6, "Projector 06 ambiance 0", "ambiance 0", 0, 0, 10f, Square, ambiance: 0f), Proj(6, "Projector 06 ambiance 1", "ambiance 1", pair, 0, 10f, Square, ambiance: 1f));
            Make(Proj(7, "Projector 07 focus 0", "focus 0", 0, 0, 10f, Square, focus: 0f), Proj(7, "Projector 07 focus 10", "focus 10", pair, 0, 10f, Square, focus: 10f));

            // 8 and 9: the quadrant texture, and a texture that is not in the store.
            Make(Proj(8, "Projector 08 quadrant texture", "the quadrant texture", 0, 0, 10f, Square, texture: ProjectorTexture.Quadrant));
            Make(Proj(9, "Projector 09 missing texture", "a texture UUID that is not in the asset store", 0, 0, 10f, Square, texture: ProjectorTexture.Missing));

            // 10: 12 m up, a 3 m box on the ground below it, off the axis.
            Make(Proj(10, "Projector 10 with a caster", "a 3 x 3 x 3 m box stands below it, 2.5 m east and 1.5 m north of its axis", 0, 0, 12f, Square),
                Prop("Projector 10 caster box", "Projector 10 with a caster", "caster, 3 x 3 x 3 m on the ground", 2.5f, 1.5f, 1.5f, new Vector3(3f, 3f, 3f)));

            // 11: a 12 m roof on four posts, its underside 4 m above the ground; the projector 0.5 m under it, 1.5 m inside the north edge, 45 degrees down and out to the north.
            {
                Layout eave = Make(Proj(11, "Projector 11 under an eave", "0.5 m below a roof, local -Z 45 degrees down and north past the roof's edge, radius 15 m", 0, 4.5f, 3.5f, Square, AboutX(45), radius: 15f));
                eave.Parts.Add(Prop("Projector 11 roof", "Projector 11 under an eave", "roof 12 x 12 x 0.3 m, underside 4 m above the ground", 0, 0, 4.15f, new Vector3(12f, 12f, 0.3f)));
                int post = 0;
                foreach ((float px, float py) in new[] { (-5.5f, -5.5f), (5.5f, -5.5f), (-5.5f, 5.5f), (5.5f, 5.5f) })
                    eave.Parts.Add(Prop("Projector 11 post " + (++post), "Projector 11 under an eave", "post 0.4 x 0.4 x 4 m", px, py, 2f, new Vector3(0.4f, 0.4f, 4f)));
            }

            // 12: a light with a light-image parameter whose texture is the null UUID. 13: a light-image parameter on a prim with no light parameter.
            Make(Proj(12, "Projector 12 no texture", "light with a light-image parameter naming UUID.Zero", 0, 0, 10f, Square, texture: ProjectorTexture.None));
            Make(Proj(13, "Projector 13 no light", "a light-image parameter and no light parameter", 0, 0, 10f, Square, light: false));

            // 14: a linkset whose root is turned 90 degrees about Z and whose child carries item 1's parameters, turned 45 degrees about X in the root's frame. The child's local -Z points
            // (-0.7071, 0, -0.7071) in region axes: west and down; the root alone gives straight down, the child alone north and down.
            {
                Layout turned = Make(Prop("Projector 14 on a rotated child", "Projector 14 on a rotated child", "root, a plain 0.5 m box turned 90 degrees about Z, no light", 0, 0, 10f, new Vector3(0.5f, 0.5f, 0.5f)));
                turned.Parts[0].Rotation = AboutZ(90);
                Part child = Proj(14, "Projector 14 child carrying the parameters", "a child of the turned root, 2 m along the root's X, turned 45 degrees about X in the root's frame", 0, 0, 0, Square, AboutX(45));
                child.LinkedToFirst = true;
                child.ChildOffset = new Vector3(2f, 0f, 0f);
                turned.Parts.Add(child);
            }

            return cases;
        }

        // ---- obstacles: boxes, and the distance of a point from one -----------------------------------------------------

        /// <summary>A thing in the way: the axis-aligned box of one part (rotated parts are enclosed), in the region's metres.</summary>
        public readonly record struct Obstacle(string Name, Vector3 Min, Vector3 Max, int Case);

        /// <summary>The distance from a point to a box (0 inside it).</summary>
        public static double Distance(Vector3 point, Obstacle box)
        {
            double dx = Math.Max(Math.Max(box.Min.X - point.X, point.X - box.Max.X), 0.0);
            double dy = Math.Max(Math.Max(box.Min.Y - point.Y, point.Y - box.Max.Y), 0.0);
            double dz = Math.Max(Math.Max(box.Min.Z - point.Z, point.Z - box.Max.Z), 0.0);
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>The box that holds a part of the given centre, size and rotation.</summary>
        public static (Vector3 Min, Vector3 Max) BoxOf(Vector3 centre, Vector3 size, Quaternion rotation)
        {
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3(((i & 1) == 0 ? -0.5f : 0.5f) * size.X, ((i & 2) == 0 ? -0.5f : 0.5f) * size.Y, ((i & 4) == 0 ? -0.5f : 0.5f) * size.Z) * rotation + centre;
                minX = Math.Min(minX, corner.X); maxX = Math.Max(maxX, corner.X);
                minY = Math.Min(minY, corner.Y); maxY = Math.Max(maxY, corner.Y);
                minZ = Math.Min(minZ, corner.Z); maxZ = Math.Max(maxZ, corner.Z);
            }
            return (new Vector3((float)minX, (float)minY, (float)minZ), new Vector3((float)maxX, (float)maxY, (float)maxZ));
        }

        /// <summary>The obstacles the parts of an object make, shifted by <paramref name="shift"/> (to put another region's object into this region's metres).</summary>
        public static IEnumerable<Obstacle> ObstaclesOf(SceneObjectGroup group, Vector3 shift, string prefix = "")
        {
            SceneObjectPart root = group.RootPart;
            foreach (SceneObjectPart part in group.GetParts())
            {
                Vector3 centre = part.IsRootPart() ? part.GroupPosition : part.GroupPosition + part.OffsetPosition * root.RotationOffset;
                Quaternion rotation = part.IsRootPart() ? part.RotationOffset : root.RotationOffset * part.RotationOffset;
                (Vector3 min, Vector3 max) = BoxOf(centre + shift, part.Scale, rotation);
                yield return new Obstacle(prefix + part.Name, min, max, -1);
            }
        }

        // The objects of the lab regions around 04 that reach into it, in 04's metres: the edge kit and the edge plants of each, built as their own regions build them.
        private static IEnumerable<Obstacle> FromNeighbours(LabBuilder lab, Func<LabRegion, float[,]> heightsOf)
        {
            foreach (LabRegion neighbour in LabWorld.Surrounding(lab.Region))
            {
                LabBuilder other = new LabBuilder(neighbour, lab.Builder.Content);
                LabEdgeKit.Build(other, heightsOf);
                LabPlants.BuildEdges(other);
                Vector3 shift = new Vector3((neighbour.CellX - lab.Region.CellX) * 256f, (neighbour.CellY - lab.Region.CellY) * 256f, 0f);
                foreach (SceneObjectGroup group in other.Builder.Objects)
                    foreach (Obstacle box in ObstaclesOf(group, shift, neighbour.Hex + ": "))
                        if (box.Max.X > -80f && box.Min.X < 336f && box.Max.Y > -80f && box.Min.Y < 336f)
                            yield return box;
            }
        }

        // ---- the search ---------------------------------------------------------------------------------------------------

        private const float Margin = 8f;

        private static (Vector3 Centre, Vector3 Min, Vector3 Max) Place(LabBuilder lab, Layout c, Part p, float ox, float oy)
        {
            float x = ox + p.Dx, y = oy + p.Dy;
            float z = (float)lab.Ground(x, y) + p.Height;
            Vector3 centre = new Vector3(x, y, z);
            if (p.LinkedToFirst)
            {
                Part root = c.Parts[0];
                float rx = ox + root.Dx, ry = oy + root.Dy;
                Vector3 rootCentre = new Vector3(rx, ry, (float)lab.Ground(rx, ry) + root.Height);
                centre = rootCentre + p.ChildOffset * root.Rotation;
                Quaternion world = root.Rotation * p.Rotation;
                (Vector3 cmin, Vector3 cmax) = BoxOf(centre, p.Scale, world);
                return (centre, cmin, cmax);
            }
            (Vector3 min, Vector3 max) = BoxOf(centre, p.Scale, p.Rotation);
            return (centre, min, max);
        }

        private static bool Flat(LabBuilder lab, double x, double y, double radius)
        {
            double low = double.MaxValue, high = double.MinValue;
            for (double dx = -radius; dx <= radius; dx += 2.0)
                for (double dy = -radius; dy <= radius; dy += 2.0)
                {
                    if (dx * dx + dy * dy > radius * radius)
                        continue;
                    double g = lab.Ground(x + dx, y + dy);
                    low = Math.Min(low, g);
                    high = Math.Max(high, g);
                }
            return high - low <= 0.1;
        }

        /// <summary>The smallest of (distance - clearance) over what the case and what is already there ask of each other, or negative infinity if the place is not usable (not level, not inside the region).</summary>
        private static double Slack(LabBuilder lab, Layout c, float ox, float oy, IReadOnlyList<Obstacle> obstacles, IReadOnlyList<(Vector3 Centre, float Clearance)> zones, double best, List<Obstacle> boxes, bool checkFlat)
        {
            double slack = double.MaxValue;
            boxes.Clear();
            List<(Vector3 Centre, float Clearance)> mine = new List<(Vector3, float)>();
            foreach (Part p in c.Parts)
            {
                (Vector3 centre, Vector3 min, Vector3 max) = Place(lab, c, p, ox, oy);
                if (min.X < Margin || min.Y < Margin || max.X > 256f - Margin || max.Y > 256f - Margin)
                    return double.NegativeInfinity;
                boxes.Add(new Obstacle(p.Name, min, max, 0));
                if (p.Projector)
                    mine.Add((centre, p.Clearance));
            }

            foreach ((Vector3 centre, float clearance) in mine)
                foreach (Obstacle o in obstacles)
                {
                    slack = Math.Min(slack, Distance(centre, o) - clearance);
                    if (slack <= best)
                        return slack;
                }

            // What the case brings is in the way of the projectors already placed.
            foreach ((Vector3 centre, float clearance) in zones)
                foreach (Obstacle b in boxes)
                {
                    slack = Math.Min(slack, Distance(centre, b) - clearance);
                    if (slack <= best)
                        return slack;
                }

            if (checkFlat)
            {
                foreach (Part p in c.Parts)
                {
                    float radius = p.Projector ? Math.Max(p.Light ? p.LightRadius : 0f, 6f) : Math.Max(p.Scale.X, p.Scale.Y) * 0.71f + 0.5f;
                    float x = ox + p.Dx, y = oy + p.Dy;
                    if (!Flat(lab, x, y, radius) || lab.Ground(x, y) < LabTerrain.WaterOf(lab.Region) + 2.0)
                        return double.NegativeInfinity;
                }
            }
            return slack;
        }

        /// <summary>The generated textures of the projectors: the plain white one and the quadrant one.</summary>
        private static (UUID White, UUID Quadrant) AddTextures(LabBuilder lab)
        {
            UUID Add(string name, string kind, Func<int, int, SKColor> pixel)
            {
                using (SKBitmap bitmap = new SKBitmap(TextureSize, TextureSize, SKColorType.Rgba8888, SKAlphaType.Opaque))
                {
                    for (int y = 0; y < TextureSize; y++)
                        for (int x = 0; x < TextureSize; x++)
                            bitmap.SetPixel(x, y, pixel(x, y));
                    byte[] data = J2K.Encode(bitmap, true);
                    UUID id = SeedIds.ForContent("texture/" + name, data);
                    lab.Builder.AddAsset(new SeedAsset(id, AssetType.Texture, data));
                    lab.NoteAsset(name, id, kind, TextureSize, TextureSize, data.Length);
                    return id;
                }
            }

            UUID white = Add("projector white", "projector texture: plain white", (x, y) => new SKColor(255, 255, 255, 255));
            UUID quadrant = Add("projector quadrants", "projector texture: top-left red, top-right green, bottom-left blue, bottom-right yellow (row 0 at the top)",
                (x, y) => y < TextureSize / 2 ? (x < TextureSize / 2 ? TopLeft : TopRight) : (x < TextureSize / 2 ? BottomLeft : BottomRight));
            return (white, quadrant);
        }

        private static double[] V(Vector3 v) { return new[] { Math.Round(v.X + 0.0, 4), Math.Round(v.Y + 0.0, 4), Math.Round(v.Z + 0.0, 4) }; }

        /// <summary>The direction a projector's local -Z points in region axes, given its world rotation.</summary>
        public static Vector3 LocalMinusZ(Quaternion worldRotation) { return new Vector3(0f, 0f, -1f) * worldRotation; }

        /// <summary>Places and builds the projectors in <paramref name="lab"/> (region 04), after everything else of the region.</summary>
        public static void Build(LabBuilder lab, Func<LabRegion, float[,]> heightsOf)
        {
            (UUID white, UUID quadrant) = AddTextures(lab);
            UUID TextureId(ProjectorTexture t) { return t == ProjectorTexture.White ? white : t == ProjectorTexture.Quadrant ? quadrant : t == ProjectorTexture.Missing ? MissingTexture : UUID.Zero; }

            List<Obstacle> obstacles = new List<Obstacle>();
            foreach (SceneObjectGroup group in lab.Builder.Objects)
                obstacles.AddRange(ObstaclesOf(group, Vector3.Zero));
            obstacles.AddRange(FromNeighbours(lab, heightsOf));

            // ---- the places: the place of least shortfall for each case, whole metres, level ground; first in order, then three passes that move each case again with all the others in place ----------
            List<Layout> cases = Cases();
            List<Obstacle> fixedObstacles = obstacles;
            (float X, float Y)[] origins = new (float, float)[cases.Count];
            List<Obstacle>[] placedBoxes = new List<Obstacle>[cases.Count];
            List<(Vector3 Centre, float Clearance)>[] placedZones = new List<(Vector3, float)>[cases.Count];
            List<Obstacle> scratch = new List<Obstacle>();
            List<Obstacle> around = new List<Obstacle>();
            List<(Vector3 Centre, float Clearance)> zones = new List<(Vector3, float)>();

            void Surround(int except)
            {
                around.Clear();
                around.AddRange(fixedObstacles);
                zones.Clear();
                for (int j = 0; j < cases.Count; j++)
                    if (j != except && placedBoxes[j] != null)
                    {
                        around.AddRange(placedBoxes[j]);
                        zones.AddRange(placedZones[j]);
                    }
            }

            ((float X, float Y) At, double Slack) Search(int index, (float X, float Y) at, double best)
            {
                Layout c = cases[index];
                (float X, float Y) found = at;
                for (float x = Margin; x <= 256f - Margin; x += 4f)
                    for (float y = Margin; y <= 256f - Margin; y += 4f)
                    {
                        double slack = Slack(lab, c, x, y, around, zones, best, scratch, false);
                        if (slack > best && Slack(lab, c, x, y, around, zones, best, scratch, true) is double flat && flat > best)
                        {
                            best = flat;
                            found = (x, y);
                        }
                    }

                (float X, float Y) coarse = found;
                for (float x = coarse.X - 3f; x <= coarse.X + 3f; x += 1f)
                    for (float y = coarse.Y - 3f; y <= coarse.Y + 3f; y += 1f)
                    {
                        double slack = Slack(lab, c, x, y, around, zones, best, scratch, false);
                        if (slack > best && Slack(lab, c, x, y, around, zones, best, scratch, true) is double flat && flat > best)
                        {
                            best = flat;
                            found = (x, y);
                        }
                    }
                return (found, best);
            }

            void Store(int index, (float X, float Y) at)
            {
                Layout c = cases[index];
                origins[index] = at;
                Slack(lab, c, at.X, at.Y, new List<Obstacle>(), new List<(Vector3, float)>(), double.NegativeInfinity, scratch, false);
                placedBoxes[index] = scratch.Select(b => b with { Case = index + 1 }).ToList();
                placedZones[index] = new List<(Vector3, float)>();
                foreach (Part p in c.Parts.Where(p => p.Projector))
                {
                    (Vector3 centre, _, _) = Place(lab, c, p, at.X, at.Y);
                    placedZones[index].Add((centre, p.Clearance));
                }
            }

            for (int index = 0; index < cases.Count; index++)
            {
                Surround(index);
                Store(index, Search(index, (128f, 128f), double.NegativeInfinity).At);
            }

            for (int pass = 0; pass < 3; pass++)
                for (int index = 0; index < cases.Count; index++)
                {
                    Surround(index);
                    double current = Slack(lab, cases[index], origins[index].X, origins[index].Y, around, zones, double.NegativeInfinity, scratch, true);
                    ((float X, float Y) moved, double better) = Search(index, origins[index], current);
                    if (better > current)
                        Store(index, moved);
                }

            obstacles = new List<Obstacle>(fixedObstacles);
            foreach (List<Obstacle> boxes in placedBoxes)
                obstacles.AddRange(boxes);

            // ---- the objects ----------------------------------------------------------------------------------------------
            Dictionary<Part, SceneObjectGroup> groups = new Dictionary<Part, SceneObjectGroup>();
            for (int index = 0; index < cases.Count; index++)
            {
                Layout c = cases[index];
                (float ox, float oy) = origins[index];
                SceneObjectGroup root = null;
                foreach (Part p in c.Parts)
                {
                    (Vector3 centre, _, _) = Place(lab, c, p, ox, oy);
                    PrimitiveBaseShape shape = RegionBuilder.Box();
                    if (p.Projector && p.Light)
                        LabLights.WithLight(shape, 1f, 1f, 1f, p.LightRadius, DefaultIntensity, DefaultFalloff);
                    if (p.Projector && p.Image)
                    {
                        shape.ProjectionEntry = true;
                        shape.ProjectionTextureUUID = TextureId(p.Texture);
                        shape.ProjectionFOV = p.Fov;
                        shape.ProjectionFocus = p.Focus;
                        shape.ProjectionAmbiance = p.Ambiance;
                    }

                    SceneObjectPart part;
                    if (p.LinkedToFirst)
                    {
                        part = lab.Builder.Link(root, p.Name, shape, p.Scale, centre);
                        part.OffsetPosition = p.ChildOffset;
                        part.RotationOffset = p.Rotation;
                        groups[p] = root;
                    }
                    else
                    {
                        SceneObjectGroup group = lab.Builder.Add(p.Name, shape, p.Scale, centre);
                        group.RootPart.RotationOffset = p.Rotation;
                        if (root == null)
                            root = group;
                        groups[p] = group;
                        part = group.RootPart;
                    }

                    if (p.Projector)
                        RegionBuilder.Colour(part, 0.25f, 0.25f, 0.3f);
                    else
                        RegionBuilder.Colour(part, 0.82f, 0.8f, 0.74f);
                }
            }

            // ---- the facts, read from the objects and from what is nearest ---------------------------------------------------------
            for (int index = 0; index < cases.Count; index++)
            {
                Layout c = cases[index];
                SceneObjectGroup root = groups[c.Parts[0]];
                foreach (Part p in c.Parts)
                {
                    SceneObjectGroup cited = groups[p];
                    SceneObjectPart part = cited.GetParts().Single(q => q.Name == p.Name);
                    if (!p.Projector)
                    {
                        lab.Cite(Support, cited, false, ("for", p.For), ("role", p.Role));
                        continue;
                    }

                    Quaternion rotation = part.IsRootPart() ? part.RotationOffset : root.RootPart.RotationOffset * part.RotationOffset;
                    Vector3 position = part.IsRootPart() ? part.GroupPosition : part.GroupPosition + part.OffsetPosition * root.RootPart.RotationOffset;
                    PrimitiveBaseShape s = part.Shape;

                    // What is nearest to the projector: any part of another case, any other object of the region and any object of a neighbour that reaches in. A partner of the same case is not counted
                    // (a pair stands one clearance apart by construction), nor is what the case itself brings.
                    double nearest = double.MaxValue;
                    string nearestName = "";
                    foreach (Obstacle o in obstacles.Where(o => o.Case != index + 1))
                    {
                        double d = Distance(position, o);
                        if (d < nearest)
                        {
                            nearest = d;
                            nearestName = o.Name;
                        }
                    }

                    float clearance = p.Clearance;
                    string kind = !p.Image ? "none" : p.Texture.ToString().ToLowerInvariant();
                    bool inStore = p.Image && p.Texture != ProjectorTexture.Missing && p.Texture != ProjectorTexture.None;
                    object light = new { on = s.LightEntry, colour = new[] { s.LightColorR, s.LightColorG, s.LightColorB }, radius = s.LightRadius, intensity = s.LightIntensity, falloff = s.LightFalloff, cutoff = s.LightCutoff };
                    object image = new { on = s.ProjectionEntry, texture = s.ProjectionTextureUUID.ToString(), fov = s.ProjectionFOV, focus = s.ProjectionFocus, ambiance = s.ProjectionAmbiance };

                    lab.Cite(Feature, cited, false,
                        ("item", p.Item), ("case", p.Description), ("carrier", part.Name), ("carrierPosition", V(position)), ("carrierRotation", new[] { Math.Round(rotation.X + 0.0, 6), Math.Round(rotation.Y + 0.0, 6), Math.Round(rotation.Z + 0.0, 6), Math.Round(rotation.W + 0.0, 6) }),
                        ("carrierScale", V(part.Scale)), ("localMinusZ", V(LocalMinusZ(rotation))), ("light", light), ("lightImage", image),
                        ("extraParams", Convert.ToHexString(s.ExtraParams)), ("textureKind", kind), ("textureInAssetStore", inStore),
                        ("clearance", new { required = Math.Round(clearance, 3), nearest = nearestName, distance = Math.Round(nearest, 3), shortfall = Math.Round(Math.Max(0.0, clearance - nearest), 3) }));
                }
            }
        }
    }
}
