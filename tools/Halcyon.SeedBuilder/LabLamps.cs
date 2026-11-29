using System;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The lamps of region 04 (brief 107, stage 2): 200 lights in a spiral from 4 m to 124 m out of the middle of the region (more than a consumer is likely to want to draw), each a different colour, with radii from 0 to 20 m
    /// and intensities and falloffs across their ranges; and six odd ones: a tiny one (0.01 m), an untextured one, a phantom one, one on a physical prim, one on the child of a linkset (the root is no light), one under the water
    /// and one 300 m above the ground.
    /// </summary>
    public static class LabLamps
    {
        public const string Spiral = "lamps/spiral", Tiny = "lamps/tiny", Untextured = "lamps/untextured", Phantom = "lamps/phantom", Physical = "lamps/physical", LinksetChild = "lamps/linkset-child", UnderWater = "lamps/under-water", High = "lamps/high";

        /// <summary>The lamps of the spiral.</summary>
        public const int Count = 200;

        public static void Build(LabBuilder lab)
        {
            for (int i = 0; i < Count; i++)
            {
                double t = i / (double)(Count - 1);
                double distance = 4.0 + 120.0 * t, angle = i * 0.5;
                float x = 128f + (float)(distance * Math.Cos(angle)), y = 128f + (float)(distance * Math.Sin(angle));
                (float r, float g, float b) = LabLights.Wheel(i, Count);
                float radius = i % 21;
                float intensity = 0.05f + 0.95f * ((i * 7) % 20) / 19f;
                float falloff = 0.01f + 1.99f * ((i * 3) % 25) / 24f;
                PrimitiveBaseShape shape = LabLights.WithLight(RegionBuilder.Sphere(), r, g, b, radius, intensity, falloff);
                SceneObjectGroup lamp = lab.Put(Spiral, "Lamp spiral " + (i + 1), shape, new Vector3(0.5f, 0.5f, 0.5f), new Vector3(x, y, (float)lab.Ground(x, y) + 2f), false,
                    ("radius", (double)radius), ("intensity", Math.Round(intensity, 3)), ("falloff", Math.Round(falloff, 3)));
                RegionBuilder.Colour(lamp.RootPart, r, g, b);
            }

            SceneObjectGroup tiny = lab.Put(Tiny, "Lamp tiny", LabLights.WithLight(RegionBuilder.Sphere(), 1f, 1f, 1f, 10f, 1f, 0.5f), new Vector3(0.01f, 0.01f, 0.01f), new Vector3(30f, 200f, (float)lab.Ground(30, 200) + 2f), false, ("size", 0.01), ("radius", 10.0));

            SceneObjectGroup untextured = lab.Put(Untextured, "Lamp untextured", LabLights.WithLight(RegionBuilder.Sphere(), 0.4f, 0.8f, 1f, 12f, 1f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(36f, 200f, (float)lab.Ground(36, 200) + 2f), false, ("texture", "the viewers' blank texture"));
            RegionBuilder.Texture(untextured.RootPart, DefaultEnvironments.BlankTexture);

            SceneObjectGroup phantom = lab.Put(Phantom, "Lamp phantom", LabLights.WithLight(RegionBuilder.Sphere(), 1f, 0.4f, 0.4f, 12f, 1f, 0.5f), new Vector3(1f, 1f, 1f), new Vector3(42f, 200f, (float)lab.Ground(42, 200) + 2f), false, ("phantom", true));
            RegionBuilder.Phantom(phantom);

            SceneObjectGroup physical = lab.Put(Physical, "Lamp physical", LabLights.WithLight(RegionBuilder.Sphere(), 0.4f, 1f, 0.4f, 12f, 1f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(48f, 200f, (float)lab.Ground(48, 200) + 2f), false, ("physical", true));
            RegionBuilder.Physical(physical);

            // The root is a plain prim and the light is on its child.
            float lz = (float)lab.Ground(54, 200) + 2f;
            SceneObjectGroup linkset = lab.Put(LinksetChild, "Lamp on a linkset child", RegionBuilder.Box(), new Vector3(1f, 1f, 1f), new Vector3(54f, 200f, lz), false, ("children", 1), ("lightIsOn", "the child"));
            SceneObjectPart child = lab.Builder.Link(linkset, "Light child", LabLights.WithLight(RegionBuilder.Sphere(), 1f, 1f, 0.4f, 12f, 1f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(54f, 200f, lz + 1.5f));
            RegionBuilder.Colour(child, 1f, 1f, 0.4f);

            // On the bottom of the pond, under the water.
            float ux = 176f, uy = 70f;
            lab.Put(UnderWater, "Lamp under water", LabLights.WithLight(RegionBuilder.Sphere(), 0.3f, 0.6f, 1f, 15f, 1f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(ux, uy, (float)lab.Ground(ux, uy) + 0.5f), false, ("ground", Math.Round(lab.Ground(ux, uy), 3)), ("water", LabTerrain.WaterOf(lab.Region)));

            lab.Put(High, "Lamp 300 m up", LabLights.WithLight(RegionBuilder.Sphere(), 1f, 1f, 1f, 20f, 1f, 0.2f), new Vector3(1f, 1f, 1f), new Vector3(128f, 128f, (float)lab.Ground(128, 128) + 300f), false, ("aboveGround", 300.0));
        }
    }
}
