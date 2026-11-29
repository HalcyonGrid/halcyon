using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using SkiaSharp;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// Region 02, "Map Lab Shapes" (brief 107): every primitive shape, size, altitude and linkset arrangement, on the scene ground, in rows on the flat land in the south-west of the region. Nothing here needs a neighbour: the region is
    /// isolated. The features' names are in the manifest; what was left out, and why, is in <c>deploy/compose/maplab/README.md</c>.
    /// </summary>
    public static class LabShapes
    {
        public const string Primitive = "shapes/primitive", Sculpt = "shapes/sculpt", Mesh = "shapes/mesh", Size = "shapes/size", Altitude = "shapes/altitude", Linkset = "shapes/linkset", EdgeNoNeighbour = "shapes/edge-no-neighbour",
            Flag = "shapes/flag", ExtraParam = "shapes/extra-parameter";

        /// <summary>The four sculpt types of the protocol: sphere 1, torus 2, plane 3, cylinder 4; the high bits are mirror (64) and invert (128).</summary>
        public static readonly (string Name, byte Type)[] SculptKinds = { ("sphere", 1), ("torus", 2), ("plane", 3), ("cylinder", 4) };

        private const byte Mirror = 64, Invert = 128;

        // The grid of the rows: 6 m apart, rows 8 m apart, on the flat land at x 14 to 110 and y 14 to 120.
        private static (float X, float Y) Slot(int row, int column) { return (14f + 6f * column, 14f + 8f * row); }

        public static void Build(LabBuilder lab)
        {
            Primitives(lab);
            Sculpts(lab);
            RampMesh(lab);
            Sizes(lab);
            Altitudes(lab);
            Linksets(lab);
            EdgesWithNoNeighbour(lab);
            Flags(lab);
            ExtraParameters(lab);
        }

        // ---- primitives ----------------------------------------------------------------------------------

        private static void Piece(LabBuilder lab, string feature, string name, PrimitiveBaseShape shape, int row, int column, Vector3 size, params (string, object)[] facts)
        {
            (float x, float y) = Slot(row, column);
            SceneObjectGroup piece = lab.Put(feature, name, shape, size, new Vector3(x, y, (float)lab.Ground(x, y) + size.Z / 2f), false, facts);
            RegionBuilder.Colour(piece.RootPart, 0.55f + 0.04f * (column % 6), 0.7f, 0.9f - 0.05f * (row % 5));
        }

        private static void Primitives(LabBuilder lab)
        {
            (string name, Func<PrimitiveBaseShape> make)[] types =
            {
                ("Box", Shapes.Box), ("Cylinder", Shapes.Cylinder), ("Prism", Shapes.Prism), ("Sphere", Shapes.Sphere), ("Torus", Shapes.Torus), ("Tube", Shapes.Tube), ("Ring", Shapes.Ring),
            };

            // Row 0: each type plain; row 1: each hollow 95% (the most the viewer's editor allows); row 2: each with a path cut of 5% to 95%; row 3: each with a profile cut of 20% to 80%.
            for (int i = 0; i < types.Length; i++)
            {
                Piece(lab, Primitive, types[i].name + " plain", types[i].make(), 0, i, new Vector3(2f, 2f, 2f), ("parameter", "none"));
                Piece(lab, Primitive, types[i].name + " hollow 95%", Shapes.Hollow(types[i].make(), 0.95f), 1, i, new Vector3(2f, 2f, 2f), ("parameter", "hollow"), ("value", 0.95));
                Piece(lab, Primitive, types[i].name + " path cut 5% to 95%", Shapes.Cut(types[i].make(), 0.05f, 0.95f), 2, i, new Vector3(2f, 2f, 2f), ("parameter", "pathCut"), ("begin", 0.05), ("end", 0.95));
                Piece(lab, Primitive, types[i].name + " profile cut 20% to 80%", Shapes.ProfileCut(types[i].make(), 0.2f, 0.8f), 3, i, new Vector3(2f, 2f, 2f), ("parameter", "profileCut"), ("begin", 0.2), ("end", 0.8));
            }

            // Rows 4 and 5: the path's own parameters at their extremes, on a box, a cylinder and a torus: twist, taper, shear, skew, radius offset and revolutions.
            (string name, Func<PrimitiveBaseShape> make)[] bases = { ("Box", Shapes.Box), ("Cylinder", Shapes.Cylinder), ("Torus", Shapes.Torus) };
            int column = 0;
            foreach ((string name, Func<PrimitiveBaseShape> make) in bases)
            {
                Piece(lab, Primitive, name + " twist +1", Shapes.Twist(make(), 1f), 4, column, new Vector3(2f, 2f, 2f), ("parameter", "twist"), ("value", 1.0));
                Piece(lab, Primitive, name + " twist -1", Shapes.Twist(make(), -1f), 4, column + 1, new Vector3(2f, 2f, 2f), ("parameter", "twist"), ("value", -1.0));
                Piece(lab, Primitive, name + " taper +1", Shapes.Taper(make(), 1f), 4, column + 2, new Vector3(2f, 2f, 2f), ("parameter", "taper"), ("value", 1.0));
                column += 3;
            }

            column = 0;
            foreach ((string name, Func<PrimitiveBaseShape> make) in bases)
            {
                PrimitiveBaseShape taper = make();
                taper = Shapes.Taper(taper, -1f);
                Piece(lab, Primitive, name + " taper -1", taper, 5, column, new Vector3(2f, 2f, 2f), ("parameter", "taper"), ("value", -1.0));

                PrimitiveBaseShape shear = make();
                shear.PathShearX = (byte)LibreMetaverse.Primitive.PackPathShear(0.5f);
                shear.PathShearY = (byte)LibreMetaverse.Primitive.PackPathShear(-0.5f);
                Piece(lab, Primitive, name + " shear 0.5, -0.5", shear, 5, column + 1, new Vector3(2f, 2f, 2f), ("parameter", "shear"), ("x", 0.5), ("y", -0.5));

                PrimitiveBaseShape skew = make();
                skew.PathSkew = LibreMetaverse.Primitive.PackPathTwist(0.9f);
                Piece(lab, Primitive, name + " skew 0.9", skew, 5, column + 2, new Vector3(2f, 2f, 2f), ("parameter", "skew"), ("value", 0.9));
                column += 3;
            }

            PrimitiveBaseShape radius = Shapes.Torus();
            radius.PathRadiusOffset = LibreMetaverse.Primitive.PackPathTwist(1f);
            Piece(lab, Primitive, "Torus radius offset +1", radius, 6, 0, new Vector3(2f, 2f, 2f), ("parameter", "radiusOffset"), ("value", 1.0));
            PrimitiveBaseShape radiusDown = Shapes.Torus();
            radiusDown.PathRadiusOffset = LibreMetaverse.Primitive.PackPathTwist(-1f);
            Piece(lab, Primitive, "Torus radius offset -1", radiusDown, 6, 1, new Vector3(2f, 2f, 2f), ("parameter", "radiusOffset"), ("value", -1.0));
            PrimitiveBaseShape revolutions = Shapes.Torus();
            revolutions.PathRevolutions = LibreMetaverse.Primitive.PackPathRevolutions(4f);
            Piece(lab, Primitive, "Torus revolutions 4", revolutions, 6, 2, new Vector3(2f, 2f, 2f), ("parameter", "revolutions"), ("value", 4.0));
            PrimitiveBaseShape combined = Shapes.Cut(Shapes.Hollow(Shapes.Twist(Shapes.Taper(Shapes.Box(), 0.7f), 0.8f), 0.9f), 0.1f, 0.9f);
            Piece(lab, Primitive, "Box twisted, tapered, hollow and cut", combined, 6, 3, new Vector3(2f, 2f, 2f), ("parameter", "combined"));
        }

        // ---- sculpts ---------------------------------------------------------------------------------------

        /// <summary>The sculpt map of a kind: 64 by 64, each pixel's red, green and blue the position of a point of the surface in the unit cube (0 to 255 for -1 to 1).</summary>
        public static byte[] SculptMap(string kind)
        {
            const int n = 64;
            using (SKBitmap bitmap = new SKBitmap(n, n, SKColorType.Rgba8888, SKAlphaType.Opaque))
            {
                for (int j = 0; j < n; j++)
                    for (int i = 0; i < n; i++)
                    {
                        double u = i / (double)(n - 1), v = j / (double)(n - 1);
                        (double x, double y, double z) = Surface(kind, u, v);
                        bitmap.SetPixel(i, j, new SKColor(Channel(x), Channel(y), Channel(z), 255));
                    }
                return J2K.Encode(bitmap, true);
            }
        }

        private static byte Channel(double value)
        {
            return (byte)Math.Max(0, Math.Min(255, Math.Round((value + 1.0) * 0.5 * 255.0)));
        }

        private static (double, double, double) Surface(string kind, double u, double v)
        {
            double around = 2.0 * Math.PI * u;
            switch (kind)
            {
                case "sphere":
                    return (Math.Sin(Math.PI * v) * Math.Cos(around), Math.Sin(Math.PI * v) * Math.Sin(around), -Math.Cos(Math.PI * v));
                case "torus":
                {
                    double ring = 2.0 * Math.PI * v;
                    double radius = 0.65 + 0.35 * Math.Cos(ring);
                    return (radius * Math.Cos(around), radius * Math.Sin(around), 0.35 * Math.Sin(ring));
                }
                case "plane":
                    return (u * 2 - 1, v * 2 - 1, 0.25 * Math.Sin(2.0 * Math.PI * u) * Math.Cos(2.0 * Math.PI * v));
                default:
                    return (Math.Cos(around), Math.Sin(around), v * 2 - 1);
            }
        }

        private static void Sculpts(LabBuilder lab)
        {
            int row = 8;
            foreach ((string name, byte type) in SculptKinds)
            {
                byte[] map = SculptMap(name);
                UUID id = SeedIds.ForContent("sculpt/" + name, map);
                lab.Builder.AddAsset(new SeedAsset(id, AssetType.Texture, map));

                int column = 0;
                foreach ((string flagName, byte flag) in new[] { ("", (byte)0), (" mirrored", Mirror), (" inverted", Invert), (" mirrored and inverted", (byte)(Mirror | Invert)) })
                {
                    PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
                    shape.SculptEntry = true;
                    shape.SculptType = (byte)(type | flag);
                    shape.SculptTexture = id;
                    Piece(lab, Sculpt, "Sculpt " + name + flagName, shape, row, column++, new Vector3(3f, 3f, 3f), ("sculptType", (int)type), ("flags", (int)flag), ("map", id.ToString()));
                }
                row++;
            }
        }

        private static void RampMesh(LabBuilder lab)
        {
            (float x, float y) = Slot(12, 0);
            // The ramp of the seed world (a mesh of one level of detail; a mesh with several is left out), with its physics shape.
            SceneObjectGroup ramp = lab.Put(Mesh, "Mesh ramp", SeedWorld.RampShape(lab.Builder), new Vector3(8f, 4f, 3f), new Vector3(x + 4f, y, (float)lab.Ground(x, y) + 1.5f), false, ("levelsOfDetail", 1));
            RegionBuilder.Colour(ramp.RootPart, 0.9f, 0.9f, 0.6f);
        }

        // ---- sizes -----------------------------------------------------------------------------------------

        private static void Sizes(LabBuilder lab)
        {
            int column = 0;
            foreach (float k in new[] { 0.99f, 1.0f, 1.01f })
            {
                Piece(lab, Size, "Size " + k.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " on one axis", Shapes.Box(), 14, column, new Vector3(k, 2f, 2f), ("axes", 1), ("value", (double)k));
                Piece(lab, Size, "Size " + k.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " on two axes", Shapes.Box(), 14, column + 3, new Vector3(k, k, 2f), ("axes", 2), ("value", (double)k));
                Piece(lab, Size, "Size " + k.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " on three axes", Shapes.Box(), 14, column + 6, new Vector3(k, k, k), ("axes", 3), ("value", (double)k));
                column++;
            }

            Piece(lab, Size, "Size 0.011 on three axes", Shapes.Box(), 15, 0, new Vector3(0.011f, 0.011f, 0.011f), ("axes", 3), ("value", 0.011));

            // The megaprim (256 m on one axis, 8 on the others) along the north edge of the region, and a sliver 256 m long and 0.01 m thick across the middle.
            float mz = (float)lab.Ground(128, 240) + 30f;
            lab.Put(Size, "Megaprim 256 m", Shapes.Box(), new Vector3(256f, 8f, 8f), new Vector3(128f, 240f, mz), false, ("axes", 1), ("value", 256.0));
            float sz = (float)lab.Ground(128, 8) + 2f;
            lab.Put(Size, "Sliver 256 by 0.01 by 0.01", Shapes.Box(), new Vector3(256f, 0.01f, 0.01f), new Vector3(128f, 8f, sz), false, ("axes", 3), ("value", 0.01));
        }

        // ---- altitudes -------------------------------------------------------------------------------------

        private static void Altitudes(LabBuilder lab)
        {
            // Over level ground in the middle of the flat land: on the ground, 255, 256 and 257 m above it, and at the absolute heights 765, 766 and 767.
            int column = 0;
            foreach (float above in new[] { 0f, 255f, 256f, 257f })
            {
                float x = 30f + 8f * column++, y = 128f;
                float ground = (float)lab.Ground(x, y);
                lab.Put(Altitude, "Altitude " + above.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m above the ground", Shapes.Box(), new Vector3(4f, 4f, 4f), new Vector3(x, y, ground + 2f + above), false,
                    ("aboveGround", (double)above), ("ground", Math.Round(ground, 3)));
            }

            foreach (float z in new[] { 765f, 766f, 767f })
            {
                float x = 30f + 8f * column++, y = 128f;
                lab.Put(Altitude, "Altitude Z " + z.ToString("0", System.Globalization.CultureInfo.InvariantCulture), Shapes.Box(), new Vector3(4f, 4f, 4f), new Vector3(x, y, z), false, ("absoluteZ", (double)z), ("ground", Math.Round(lab.Ground(x, y), 3)));
            }
        }

        // ---- linksets --------------------------------------------------------------------------------------

        private static void Linksets(LabBuilder lab)
        {
            // A tiny root with children 40 m away on each side.
            (float x1, float y1) = (100f, 45f);
            float z1 = (float)lab.Ground(x1, y1) + 3f;
            SceneObjectGroup tiny = lab.Put(Linkset, "Linkset tiny root, far children", Shapes.Box(), new Vector3(0.05f, 0.05f, 0.05f), new Vector3(x1, y1, z1), false, ("kind", "tiny root, large child offsets"), ("children", 4));
            foreach ((float dx, float dy) in new[] { (40f, 0f), (-15f, 0f), (0f, 40f), (0f, -40f) })
                lab.Builder.Link(tiny, "Far child", Shapes.Box(), new Vector3(4f, 4f, 4f), new Vector3(x1 + dx, y1 + dy, z1));

            // A rotated root with rotated children: the root 30 degrees about z and 15 about x, children offset in the root's frame and turned again.
            (float x2, float y2) = (85f, 20f);
            float z2 = (float)lab.Ground(x2, y2) + 4f;
            SceneObjectGroup turned = lab.Put(Linkset, "Linkset rotated root, rotated children", Shapes.Box(), new Vector3(3f, 2f, 1f), new Vector3(x2, y2, z2), false, ("kind", "rotated root and children"), ("children", 3));
            turned.RootPart.RotationOffset = Quaternion.CreateFromEulers(15f * (float)Math.PI / 180f, 0f, 30f * (float)Math.PI / 180f);
            int k = 0;
            foreach ((float dx, float dy, float dz) in new[] { (4f, 0f, 0f), (0f, 4f, 1f), (-4f, -2f, 2f) })
            {
                SceneObjectPart child = lab.Builder.Link(turned, "Rotated child " + (++k), Shapes.Box(), new Vector3(2f, 1f, 1f), new Vector3(x2, y2, z2));
                child.OffsetPosition = new Vector3(dx, dy, dz);
                child.RotationOffset = Quaternion.CreateFromEulers(0f, 20f * k * (float)Math.PI / 180f, 45f * k * (float)Math.PI / 180f);
            }

            // Thirty prims: a root and 29 children in a spiral.
            (float x3, float y3) = (110f, 20f);
            float z3 = (float)lab.Ground(x3, y3) + 1f;
            SceneObjectGroup thirty = lab.Put(Linkset, "Linkset of 30", Shapes.Box(), new Vector3(1f, 1f, 1f), new Vector3(x3, y3, z3), false, ("kind", "thirty prims"), ("children", 29));
            for (int i = 0; i < 29; i++)
            {
                double angle = i * 0.7;
                float r = 1.5f + 0.4f * i;
                lab.Builder.Link(thirty, "Spiral " + (i + 1), Shapes.Box(), new Vector3(1f, 1f, 1f), new Vector3(x3 + r * (float)Math.Cos(angle), y3 + r * (float)Math.Sin(angle), z3 + 0.4f * i));
            }

            // A child 80 m from its root.
            (float x4, float y4) = (70f, 45f);
            float z4 = (float)lab.Ground(x4, y4) + 1f;
            SceneObjectGroup far = lab.Put(Linkset, "Linkset child far from its root", Shapes.Box(), new Vector3(1f, 1f, 1f), new Vector3(x4, y4, z4), false, ("kind", "a child 80 m from its root"), ("children", 1));
            lab.Builder.Link(far, "Far child", Shapes.Box(), new Vector3(2f, 2f, 2f), new Vector3(x4 + 80f, y4, z4 + 10f));
        }

        // ---- edges with no neighbour ---------------------------------------------------------------------------

        private static void EdgesWithNoNeighbour(LabBuilder lab)
        {
            // On each of the four sides (nothing is on the other side): a prim 1 m inside that extends 20 m outside (42 m wide, centred 1 m inside, so its far face is 20 m beyond the edge), and one centred exactly on the boundary
            // coordinate the owner stores (255.999, or 0.0). A prim whose centre is outside the region is a border crossing, not a stored position: left out.
            foreach (LabSide side in LabSides.All)
            {
                string sideName = side.ToString().ToLowerInvariant();
                (float x, float y) = LabEdgeKit.Local(side, 1f, 128f);
                Vector3 size = side == LabSide.East || side == LabSide.West ? new Vector3(42f, 10f, 10f) : new Vector3(10f, 42f, 10f);
                if (side == LabSide.North || side == LabSide.South) size = new Vector3(10f, 42f, 10f);
                // The prim is 42 m through the boundary: the long axis is x for east and west, y for north and south.
                float ground = (float)lab.Ground(x, y);
                SceneObjectGroup reach = lab.Put(EdgeNoNeighbour, "No neighbour: 1 m inside, 20 m outside, " + sideName, Shapes.Box(), size, new Vector3(x, y, ground + 5f), true, ("side", sideName), ("depthInside", 1.0), ("reachesBeyond", 20.0));
                RegionBuilder.Colour(reach.RootPart, 0.9f, 0.5f, 0.5f);

                (float bx, float by) = LabEdgeKit.Local(side, LabEdgeKit.OnBoundaryDepth(side), 200f);
                float bg = (float)lab.Ground(bx, by);
                SceneObjectGroup onBoundary = lab.Put(EdgeNoNeighbour, "No neighbour: on the boundary, " + sideName, Shapes.Box(), new Vector3(20f, 20f, 20f), new Vector3(bx, by, bg + 10f), true, ("side", sideName),
                    ("ownerCoordinate", side == LabSide.East || side == LabSide.North ? "255.999" : "0.0"));
                RegionBuilder.Colour(onBoundary.RootPart, 0.5f, 0.5f, 0.9f);
            }
        }

        // ---- flags -----------------------------------------------------------------------------------------

        private static void Flags(LabBuilder lab)
        {
            // A physical linkset: a root with three children, the root physical (the linkset is one body).
            (float x, float y) = (90f, 60f);
            float z = (float)lab.Ground(x, y) + 3f;
            SceneObjectGroup body = lab.Put(Flag, "Physical linkset", Shapes.Box(), new Vector3(1f, 1f, 1f), new Vector3(x, y, z), false, ("flag", "physical"), ("children", 3));
            for (int i = 0; i < 3; i++)
                lab.Builder.Link(body, "Part " + (i + 1), Shapes.Box(), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(x + 1f + i * 0.6f, y, z));
            RegionBuilder.Physical(body);

            (float px, float py) = (100f, 60f);
            SceneObjectGroup phantom = lab.Put(Flag, "Phantom prim", Shapes.Box(), new Vector3(4f, 4f, 4f), new Vector3(px, py, (float)lab.Ground(px, py) + 2f), false, ("flag", "phantom"));
            RegionBuilder.Phantom(phantom);

            (float hx, float hy) = (110f, 60f);
            SceneObjectGroup text = lab.Put(Flag, "Prim with hover text", Shapes.Box(), new Vector3(2f, 2f, 2f), new Vector3(hx, hy, (float)lab.Ground(hx, hy) + 1f), false, ("flag", "hoverText"));
            RegionBuilder.HoverText(text.RootPart, "A prim with hover text", 255, 255, 120);

            // Temporary prims (PrimFlags.Temporary and TemporaryOnRez) are never backed up (Scene.AddGroupToSceneGraph: attachToBackup is false for them), so no database holds one: left out.
        }

        // ---- extra parameters ------------------------------------------------------------------------------------

        private static void ExtraParameters(LabBuilder lab)
        {
            (float fx, float fy) = (90f, 100f);
            PrimitiveBaseShape flexible = Shapes.Cylinder();
            flexible.FlexiEntry = true;
            flexible.FlexiSoftness = 2;
            flexible.FlexiTension = 1f;
            flexible.FlexiDrag = 2f;
            flexible.FlexiGravity = 0.3f;
            flexible.FlexiWind = 1f;
            SceneObjectGroup flex = lab.Put(ExtraParam, "Flexible prim", flexible, new Vector3(0.4f, 0.4f, 6f), new Vector3(fx, fy, (float)lab.Ground(fx, fy) + 3f), false, ("parameter", "flexible"));
            RegionBuilder.Colour(flex.RootPart, 0.3f, 0.9f, 0.4f);

            // A light followed by a sculpt (the order the extra parameters are written in: flexible, light, sculpt): a lit sculpt.
            byte[] map = SculptMap("sphere");
            UUID id = SeedIds.ForContent("sculpt/sphere", map);
            lab.Builder.AddAsset(new SeedAsset(id, AssetType.Texture, map));
            PrimitiveBaseShape lit = PrimitiveBaseShape.CreateBox();
            lit.SculptEntry = true;
            lit.SculptType = 1;
            lit.SculptTexture = id;
            LabLights.WithLight(lit, 1f, 0.8f, 0.4f, 8f, 1f, 0.5f);
            (float lx, float ly) = (100f, 100f);
            SceneObjectGroup lamp = lab.Put(ExtraParam, "Light then sculpt", lit, new Vector3(2f, 2f, 2f), new Vector3(lx, ly, (float)lab.Ground(lx, ly) + 1f), false, ("parameter", "light, sculpt"), ("sculptMap", id.ToString()));
            RegionBuilder.Colour(lamp.RootPart, 1f, 0.8f, 0.4f);
            // Two light parameters in one prim cannot be written: a shape has one light entry (the format has room for one).
        }
    }
}
