using System;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The shared scene (brief 107, decision 8): one function, placed identically, on the scene ground of <see cref="LabTerrain"/>. The block's 04, 05, 06 and 0b carry it, and the two parcel regions (07 and 08, stage 2)
    /// will: the only difference between them is the environment. It is: a field of twelve towers 5 to 60 m tall on ground that rises and falls (long shadows), a pond with a half-sunk pier and a box on the bottom,
    /// a translucent dome, a fullbright sign and a glowing sign, a ring of sixteen lamps, and the hill (the ground itself: <see cref="LabTerrain.SceneGround"/>).
    /// </summary>
    public static class LabScene
    {
        /// <summary>The features' names in the manifest.</summary>
        public const string Tower = "scene/tower", Pier = "scene/pier", SunkenBox = "scene/sunken-box", Dome = "scene/glass-dome", FullbrightSign = "scene/fullbright-sign", GlowSign = "scene/glow-sign", Lamp = "scene/lamp-ring";

        /// <summary>The towers' heights in metres, in the order they are placed (x then y).</summary>
        public static readonly float[] TowerHeights = { 5, 10, 15, 20, 25, 30, 35, 40, 45, 50, 55, 60 };

        /// <summary>The lamps of the ring.</summary>
        public const int LampCount = 16;

        public static void Build(LabBuilder lab)
        {
            Towers(lab);
            PondAndPier(lab);
            GlassDome(lab);
            Signs(lab);
            LampRing(lab);
        }

        private static void Towers(LabBuilder lab)
        {
            int index = 0;
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 3; j++)
                {
                    float height = TowerHeights[index];
                    float x = 60 + 24 * i, y = 148 + 26 * j;
                    float shade = 0.35f + 0.05f * (index % 6);
                    lab.BoxOnGround(Tower, "Tower " + (index + 1), x, y, new Vector3(8f, 8f, height), 0f, shade, shade + 0.05f, shade + 0.1f, false,
                        ("height", height), ("ground", Math.Round(lab.Ground(x, y), 3)));
                    index++;
                }
        }

        private static void PondAndPier(LabBuilder lab)
        {
            double water = LabTerrain.WaterOf(lab.Region);

            // The pier: twelve planks along y = 76 from the shore into the pond, a metre thick and centred on the water height, so that each plank is half under the water.
            for (int i = 0; i < 12; i++)
            {
                float x = 124 + 5 * i + 2.5f;
                SceneObjectGroup plank = lab.Put(Pier, "Pier plank " + (i + 1), RegionBuilder.Box(), new Vector3(5f, 2f, 1f), new Vector3(x, 76f, (float)water), false,
                    ("water", water), ("ground", Math.Round(lab.Ground(x, 76), 3)));
                RegionBuilder.Colour(plank.RootPart, 0.55f, 0.4f, 0.25f);
            }

            // Four posts that stand on the bottom and come out of the water.
            int postNumber = 0;
            foreach ((float x, float y) in new[] { (140f, 74f), (140f, 78f), (170f, 74f), (170f, 78f) })
            {
                postNumber++;
                float ground = (float)lab.Ground(x, y);
                float top = (float)water + 2f;
                float height = top - ground;
                SceneObjectGroup post = lab.Put(Pier, "Pier post " + postNumber, RegionBuilder.Cylinder(), new Vector3(0.6f, 0.6f, height), new Vector3(x, y, ground + height / 2f), false,
                    ("water", water), ("ground", Math.Round(ground, 3)));
                RegionBuilder.Colour(post.RootPart, 0.4f, 0.28f, 0.16f);
            }

            // A box on the bottom of the pond, wholly under the water.
            const float boxX = 176f, boxY = 84f;
            float bottom = (float)lab.Ground(boxX, boxY);
            SceneObjectGroup sunk = lab.Put(SunkenBox, "Sunken box", RegionBuilder.Box(), new Vector3(6f, 6f, 6f), new Vector3(boxX, boxY, bottom + 3f), false,
                ("water", water), ("bottom", Math.Round(bottom, 3)), ("top", Math.Round(bottom + 6.0, 3)));
            RegionBuilder.Colour(sunk.RootPart, 0.85f, 0.35f, 0.25f);
        }

        private static void GlassDome(LabBuilder lab)
        {
            const float x = 60f, y = 60f;
            float ground = (float)lab.Ground(x, y);
            SceneObjectGroup dome = lab.Put(Dome, "Glass dome", RegionBuilder.Sphere(), new Vector3(40f, 40f, 24f), new Vector3(x, y, ground + 6f), false,
                ("alpha", 0.25), ("ground", Math.Round(ground, 3)));
            RegionBuilder.Colour(dome.RootPart, 0.75f, 0.9f, 1f, 0.25f);
            RegionBuilder.Texture(dome.RootPart, DefaultTextures.GlassTile, f => { f.RGBA = new Color4(0.75f, 0.9f, 1f, 0.25f); f.Shiny = Shininess.High; });
        }

        private static void Signs(LabBuilder lab)
        {
            SceneObjectGroup bright = lab.BoxOnGround(FullbrightSign, "Fullbright sign", 100f, 40f, new Vector3(10f, 0.4f, 5f), 2f, 1f, 0.9f, 0.2f, false, ("fullbright", true));
            RegionBuilder.Texture(bright.RootPart, DefaultTextures.Plywood, f => { f.RGBA = new Color4(1f, 0.9f, 0.2f, 1f); f.Fullbright = true; });

            SceneObjectGroup glow = lab.BoxOnGround(GlowSign, "Glow sign", 100f, 52f, new Vector3(10f, 0.4f, 5f), 2f, 1f, 0.2f, 0.8f, false, ("glow", 1.0));
            RegionBuilder.Texture(glow.RootPart, DefaultTextures.Plywood, f => { f.RGBA = new Color4(1f, 0.2f, 0.8f, 1f); f.Glow = 1.0f; });
        }

        private static void LampRing(LabBuilder lab)
        {
            for (int i = 0; i < LampCount; i++)
            {
                double angle = 2.0 * Math.PI * i / LampCount;
                float x = 128f + 26f * (float)Math.Cos(angle), y = 128f + 26f * (float)Math.Sin(angle);
                (float r, float g, float b) = LabLights.Wheel(i, LampCount);
                float z = (float)lab.Ground(x, y) + 3f;
                PrimitiveBaseShape shape = LabLights.WithLight(RegionBuilder.Sphere(), r, g, b, 10f, 1f, 0.5f);
                SceneObjectGroup lamp = lab.Put(Lamp, "Lamp " + (i + 1), shape, new Vector3(0.6f, 0.6f, 0.6f), new Vector3(x, y, z), false,
                    ("radius", 10.0), ("intensity", 1.0), ("falloff", 0.5));
                RegionBuilder.Colour(lamp.RootPart, r, g, b);
            }
        }

        /// <summary>The footprints of the scene's objects on the ground, as rectangles (x0, x1, y0, y1), so that the plants can stay clear of them.</summary>
        public static readonly (double X0, double X1, double Y0, double Y1)[] Footprints =
        {
            (52, 142, 140, 214),     // the towers
            (36, 84, 36, 84),        // the dome
            (118, 184, 68, 90),      // the pier, its posts and the sunken box
            (92, 112, 34, 58),       // the two signs
            (96, 160, 96, 160),      // the ring of lamps
        };
    }
}
