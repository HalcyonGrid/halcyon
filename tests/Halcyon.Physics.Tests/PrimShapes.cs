using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Prim shapes as the viewer's build floater makes them, with the parameters the seed world's
    /// shape gallery gives its pieces (a box, a cylinder, a torus and so on, then a cut, a hollow,
    /// a twist, a taper), for the tests of how solid each one is.
    /// </summary>
    internal static class PrimShapes
    {
        public static PrimitiveBaseShape Box() { return Swept(ProfileShape.Square, Extrusion.Straight); }

        public static PrimitiveBaseShape Cylinder() { return Swept(ProfileShape.Circle, Extrusion.Straight); }

        public static PrimitiveBaseShape Prism() { return Swept(ProfileShape.EquilateralTriangle, Extrusion.Straight); }

        public static PrimitiveBaseShape Sphere() { return Swept(ProfileShape.HalfCircle, Extrusion.Curve1); }

        public static PrimitiveBaseShape Torus() { return Ring(ProfileShape.Circle); }

        public static PrimitiveBaseShape Tube() { return Ring(ProfileShape.Square); }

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

        public static PrimitiveBaseShape Sized(this PrimitiveBaseShape shape, float x, float y, float z)
        {
            shape.Scale = new Vector3(x, y, z);
            return shape;
        }

        public static PrimitiveBaseShape Cut(this PrimitiveBaseShape shape, float begin, float end)
        {
            shape.SetPathRange(begin, end);
            return shape;
        }

        public static PrimitiveBaseShape ProfileCut(this PrimitiveBaseShape shape, float begin, float end)
        {
            shape.SetProfileRange(begin, end);
            return shape;
        }

        public static PrimitiveBaseShape Hollow(this PrimitiveBaseShape shape, float fraction)
        {
            shape.ProfileHollow = Primitive.PackProfileHollow(fraction);
            return shape;
        }

        public static PrimitiveBaseShape Twist(this PrimitiveBaseShape shape, float amount)
        {
            shape.PathTwist = Primitive.PackPathTwist(amount);
            shape.PathTwistBegin = 0;
            return shape;
        }

        public static PrimitiveBaseShape Taper(this PrimitiveBaseShape shape, float amount)
        {
            shape.PathTaperX = Primitive.PackPathTaper(amount);
            shape.PathTaperY = Primitive.PackPathTaper(amount);
            return shape;
        }

        public static PrimitiveBaseShape Shear(this PrimitiveBaseShape shape, float x, float y)
        {
            shape.PathShearX = (byte)Primitive.PackPathShear(x);
            shape.PathShearY = (byte)Primitive.PackPathShear(y);
            return shape;
        }
    }
}
