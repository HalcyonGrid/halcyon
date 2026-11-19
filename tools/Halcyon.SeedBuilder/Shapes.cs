using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.SeedBuilder
{
    /// <summary>
    /// The primitive types as the viewer's build floater makes them, and the cut, hollow, twist and taper it adds. A primitive type is a profile (the cross-section) swept along a path: a box is a square swept
    /// straight, a cylinder a circle, a prism an equilateral triangle, a sphere a half circle swept round a circle, a torus a circle swept round a circle with a hole in the middle, a tube a square and a ring an
    /// equilateral triangle swept the same way. Sizes are not set here: the prim's size does that.
    /// </summary>
    public static class Shapes
    {
        public static PrimitiveBaseShape Box() { return Swept(ProfileShape.Square, Extrusion.Straight); }

        public static PrimitiveBaseShape Cylinder() { return Swept(ProfileShape.Circle, Extrusion.Straight); }

        public static PrimitiveBaseShape Prism() { return Swept(ProfileShape.EquilateralTriangle, Extrusion.Straight); }

        public static PrimitiveBaseShape Sphere() { return Swept(ProfileShape.HalfCircle, Extrusion.Curve1); }

        // A hole size of 0.25 (the viewer's default for a torus) is the path's second scale.
        public static PrimitiveBaseShape Torus() { return Ring(ProfileShape.Circle); }

        public static PrimitiveBaseShape Tube() { return Ring(ProfileShape.Square); }

        public static PrimitiveBaseShape Ring() { return Ring(ProfileShape.EquilateralTriangle); }

        private static PrimitiveBaseShape Ring(ProfileShape profile)
        {
            PrimitiveBaseShape shape = Swept(profile, Extrusion.Curve1);
            shape.PathScaleY = Primitive.PackPathScale(0.25f);
            return shape;
        }

        private static PrimitiveBaseShape Swept(ProfileShape profile, Extrusion path)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.Create();
            shape.PathCurve = (byte)path;
            shape.ProfileShape = profile;
            shape.PathScaleX = Primitive.PackPathScale(1f);
            shape.PathScaleY = Primitive.PackPathScale(1f);
            return shape;
        }

        /// <summary>A path cut: only the part of the path from <paramref name="begin"/> to <paramref name="end"/> (0 to 1) is there.</summary>
        public static PrimitiveBaseShape Cut(PrimitiveBaseShape shape, float begin, float end)
        {
            shape.SetPathRange(begin, end);
            return shape;
        }

        /// <summary>A profile cut (a dimple): only the part of the cross-section from <paramref name="begin"/> to <paramref name="end"/> (0 to 1) is there.</summary>
        public static PrimitiveBaseShape ProfileCut(PrimitiveBaseShape shape, float begin, float end)
        {
            shape.SetProfileRange(begin, end);
            return shape;
        }

        /// <summary>A hollow of <paramref name="fraction"/> (0 to 0.95) of the cross-section, the same shape as the profile.</summary>
        public static PrimitiveBaseShape Hollow(PrimitiveBaseShape shape, float fraction)
        {
            shape.ProfileHollow = Primitive.PackProfileHollow(fraction);
            return shape;
        }

        /// <summary>A twist of the path's end of <paramref name="amount"/> (-1 to 1, a full turn of 180 degrees each way).</summary>
        public static PrimitiveBaseShape Twist(PrimitiveBaseShape shape, float amount)
        {
            shape.PathTwist = Primitive.PackPathTwist(amount);
            shape.PathTwistBegin = 0;
            return shape;
        }

        /// <summary>A taper of <paramref name="amount"/> (-1 to 1) in both directions.</summary>
        public static PrimitiveBaseShape Taper(PrimitiveBaseShape shape, float amount)
        {
            shape.PathTaperX = Primitive.PackPathTaper(amount);
            shape.PathTaperY = Primitive.PackPathTaper(amount);
            return shape;
        }
    }
}
