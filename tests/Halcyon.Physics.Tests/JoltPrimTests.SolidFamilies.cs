using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;

namespace Halcyon.Physics.Tests
{
    public partial class JoltPrimTests
    {
        /// <summary>A prim of a family and its pose, named for the test report.</summary>
        public sealed class SolidCase
        {
            public string Name;
            public Func<PrimitiveBaseShape> Shape;
            public Quaternion Rotation = Quaternion.Identity;

            public override string ToString() { return Name; }
        }

        private static SolidCase Solid(string name, Func<PrimitiveBaseShape> shape, Quaternion? rotation = null)
        {
            return new SolidCase { Name = name, Shape = shape, Rotation = rotation ?? Quaternion.Identity };
        }

        /// <summary>
        /// Every prim family that is a solid with no way in from the side, in the size the seed
        /// world's shape gallery uses (2 m) and with the viewer's usual parameters. The first is the
        /// gallery's twisted cube.
        /// </summary>
        public static IEnumerable<SolidCase> ClosedSolids()
        {
            yield return Solid("twisted cube", () => PrimShapes.Box().Twist(0.5f).Sized(2f, 2f, 2f));
            yield return Solid("cube twisted the other way", () => PrimShapes.Box().Twist(-0.5f).Sized(2f, 2f, 2f));
            yield return Solid("cube twisted 0.45", () => PrimShapes.Box().Twist(0.45f).Sized(2f, 2f, 2f));
            yield return Solid("cube twisted a half turn", () => PrimShapes.Box().Twist(1f).Sized(2f, 2f, 2f));
            yield return Solid("cube twisted and tapered", () => PrimShapes.Box().Twist(0.5f).Taper(0.4f).Sized(2f, 2f, 2f));
            yield return Solid("twisted cylinder", () => PrimShapes.Cylinder().Twist(0.5f).Sized(2f, 2f, 2f));
            yield return Solid("twisted prism", () => PrimShapes.Prism().Twist(0.5f).Sized(2f, 2f, 2f));
            yield return Solid("plain cube", () => PrimShapes.Box().Sized(2f, 2f, 2f));
            yield return Solid("cube turned on two axes", () => PrimShapes.Box().Sized(2f, 2f, 2f),
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 30f * Utils.DEG_TO_RAD) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, 20f * Utils.DEG_TO_RAD));
            yield return Solid("tapered cube", () => PrimShapes.Box().Taper(0.5f).Sized(2f, 2f, 2f));
            yield return Solid("sheared cube", () => PrimShapes.Box().Shear(0.3f, 0.2f).Sized(2f, 2f, 2f));
            yield return Solid("path cut cube", () => PrimShapes.Box().Cut(0.25f, 0.75f).Sized(2f, 2f, 2f));
            yield return Solid("profile cut cube", () => PrimShapes.Box().ProfileCut(0.25f, 0.75f).Sized(2f, 2f, 2f));
            yield return Solid("cylinder", () => PrimShapes.Cylinder().Sized(2f, 2f, 2f));
            yield return Solid("prism", () => PrimShapes.Prism().Sized(2f, 2f, 2f));
            yield return Solid("dimpled sphere", () => PrimShapes.Sphere().ProfileCut(0f, 0.5f).Sized(2f, 2f, 2f));
            yield return Solid("torus", () => PrimShapes.Torus().Sized(2f, 2f, 2f));
            yield return Solid("twisted torus", () => PrimShapes.Torus().Twist(0.5f).Sized(2f, 2f, 2f));
            yield return Solid("hollow cube", () => PrimShapes.Box().Hollow(0.5f).Sized(2f, 2f, 2f));
            yield return Solid("hollow twisted cube", () => PrimShapes.Box().Hollow(0.5f).Twist(0.5f).Sized(2f, 2f, 2f));
            yield return Solid("hollow cut tube", () => PrimShapes.Tube().Hollow(0.3f).Cut(0f, 0.75f).Sized(2f, 2f, 2f));
        }

        [TestCaseSource(nameof(ClosedSolids))]
        public void AnAvatarWalkingIntoASolidPrimNeverEntersItsVolume(SolidCase solid)
        {
            PrimitiveBaseShape pbs = solid.Shape();
            PrimOracle oracle = PrimOracle.Of(pbs);
            AddStaticPrim(pbs, SolidAt, solid.Rotation);

            List<string> entered = new List<string>();
            for (int degrees = 0; degrees < 360; degrees += 45)
            {
                // At the prim's middle, and to one side of it.
                foreach (float aim in new[] { 0f, 0.7f })
                {
                    WalkResult r = WalkAt(oracle, SolidAt, solid.Rotation, degrees, 4f, 6f, aimOffset: aim);
                    if (r.FramesInside > 0)
                        entered.Add(string.Format("from {0} degrees aiming {1} m off centre: inside for {2} frames, first at {3}", degrees, aim, r.FramesInside, r.FirstInside));
                }
            }

            Assert.That(entered, Is.Empty, "the avatar's centre was inside the visual mesh");
        }

        [TestCaseSource(nameof(ClosedSolids))]
        public void AnAvatarLandingOnASolidPrimDoesNotSinkIntoIt(SolidCase solid)
        {
            // From above, over a grid across the top and what is round it.
            PrimitiveBaseShape pbs = solid.Shape();
            PrimOracle oracle = PrimOracle.Of(pbs);
            AddStaticPrim(pbs, SolidAt, solid.Rotation);

            System.Numerics.Quaternion inverse = System.Numerics.Quaternion.Inverse(new System.Numerics.Quaternion(solid.Rotation.X, solid.Rotation.Y, solid.Rotation.Z, solid.Rotation.W));
            float top = oracle.Max.Z + SolidAt.Z + 3f;

            List<string> entered = new List<string>();
            foreach (float dx in new[] { -0.9f, -0.45f, 0f, 0.45f, 0.9f })
            {
                foreach (float dy in new[] { -0.9f, 0f, 0.9f })
                {
                    JoltCharacter avatar = AddAvatar(new Vector3(SolidAt.X + dx, SolidAt.Y + dy, top));
                    for (int i = 0; i < 180; i++)
                    {
                        Step(1);
                        Vector3 p = Where(avatar);
                        if (oracle.Contains(System.Numerics.Vector3.Transform(Num(p - SolidAt), inverse)))
                        {
                            entered.Add(string.Format("dropped at {0}, {1}: inside at {2} after {3} frames", dx, dy, p, i));
                            break;
                        }
                    }

                    m_scene.RemoveAvatar(avatar);
                    Step(5);
                }
            }

            Assert.That(entered, Is.Empty, "the avatar's centre was inside the visual mesh");
        }
    }
}
