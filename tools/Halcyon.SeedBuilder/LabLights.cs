using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>A light on a prim: the point-light extra parameter (<c>PARAMS_LIGHT</c>), the way a script's <c>PRIM_POINT_LIGHT</c> stores it.</summary>
    public static class LabLights
    {
        /// <summary>Makes the shape a point light: colour (0 to 1 each), radius in metres (0 to 20), intensity (0 to 1) and falloff (0.01 to 2).</summary>
        public static PrimitiveBaseShape WithLight(PrimitiveBaseShape shape, float red, float green, float blue, float radius, float intensity, float falloff, float cutoff = 0f)
        {
            shape.LightEntry = true;
            shape.LightColorR = red;
            shape.LightColorG = green;
            shape.LightColorB = blue;
            shape.LightColorA = 1f;
            shape.LightRadius = radius;
            shape.LightIntensity = intensity;
            shape.LightFalloff = falloff;
            shape.LightCutoff = cutoff;
            return shape;
        }

        /// <summary>The colour of lamp <paramref name="index"/> of <paramref name="count"/> around the colour wheel (full saturation and brightness).</summary>
        public static (float R, float G, float B) Wheel(int index, int count)
        {
            double hue = 6.0 * index / count;
            int sector = (int)hue;
            float f = (float)(hue - sector);
            switch (sector % 6)
            {
                case 0: return (1f, f, 0f);
                case 1: return (1f - f, 1f, 0f);
                case 2: return (0f, 1f, f);
                case 3: return (0f, 1f - f, 1f);
                case 4: return (f, 0f, 1f);
                default: return (1f, 0f, 1f - f);
            }
        }
    }
}
