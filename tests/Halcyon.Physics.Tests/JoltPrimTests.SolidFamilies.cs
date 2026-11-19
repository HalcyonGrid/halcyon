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

        /// <summary>
        /// The corner of a twisted cube is a spiral ramp: an avatar pushing into it rises smoothly (not
        /// in steps of the 0.45 m step offset) to the top and over it. This pins what the controller
        /// does (its 65 degree walkable limit), not a decision that it should: a plain cube is not
        /// climbed, and neither is the middle of a twisted face.
        /// </summary>
        [Test]
        public void AnAvatarClimbsTheCornerOfATwistedCubeButNotAPlainOne()
        {
            PrimitiveBaseShape twisted = PrimShapes.Box().Twist(0.5f).Sized(2f, 2f, 2f);
            AddStaticPrim(twisted, SolidAt);
            PrimOracle oracle = PrimOracle.Of(twisted);

            WalkResult corner = WalkAt(oracle, SolidAt, Quaternion.Identity, 135f, 4f, 6f);
            WalkResult face = WalkAt(oracle, SolidAt, Quaternion.Identity, 0f, 4f, 6f);

            Assert.That(corner.HighestCentre - Ground, Is.GreaterThan(2f + StandingCentre - 0.1f), "up the corner and onto the top, 2 m up");
            Assert.That(face.HighestCentre - Ground, Is.LessThan(StandingCentre + 0.1f), "a face is a wall");
            Assert.That(corner.FramesInside + face.FramesInside, Is.EqualTo(0));

            DestroyScene();
            CreateScene();
            PrimitiveBaseShape plain = PrimShapes.Box().Sized(2f, 2f, 2f);
            AddStaticPrim(plain, SolidAt, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 45f * Utils.DEG_TO_RAD));
            WalkResult plainCorner = WalkAt(PrimOracle.Of(plain), SolidAt, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 45f * Utils.DEG_TO_RAD), 135f, 4f, 6f);
            Assert.That(plainCorner.HighestCentre - Ground, Is.LessThan(StandingCentre + 0.1f), "a plain cube's corner is a wall");
        }

        [TestCase(0.5f, 4f, TestName = "AnAvatarWalksThroughAHollowPrimsHole_Box")]
        [TestCase(0.5f, 3.6f, TestName = "AnAvatarWalksThroughAHollowPrimsHole_SmallerBox")]
        public void AnAvatarWalksThroughAHollowPrimsHole(float hollow, float side)
        {
            // A hollow box lying on its side is a tunnel (a doorway): its hole is half the side each way.
            // The prim stands with the hole's floor on the ground.
            PrimitiveBaseShape pbs = PrimShapes.Box().Hollow(hollow).Sized(side, side, 6f);
            Quaternion onItsSide = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 90f * Utils.DEG_TO_RAD);
            Vector3 at = new Vector3(SolidAt.X, SolidAt.Y, Ground + side * hollow / 2f);
            AddStaticPrim(pbs, at, onItsSide);

            JoltCharacter avatar = AddAvatar(new Vector3(at.X - 7f, at.Y, Ground + StandingCentre + 0.05f));
            Seconds(1f);
            avatar.Velocity = new Vector3(2f, 0f, 0f);
            Seconds(10f);

            Vector3 end = Where(avatar);
            Assert.That(end.X, Is.GreaterThan(at.X + 3.5f), "through the tunnel and out of the far end");
            Assert.That(end.Y, Is.EqualTo(at.Y).Within(0.3f));
            Assert.That(end.Z, Is.EqualTo(Ground + StandingCentre).Within(0.1f), "on the ground, not lifted onto the prim");
        }

        /// <summary>
        /// A one-sided sheet, as a mesh asset can be (a wall or a floor made of a single layer of
        /// triangles, with no back to it): a 6 m by 3 m wall in the plane x = 0 facing +x.
        /// </summary>
        private static byte[] OneSidedWall()
        {
            System.Numerics.Vector3[] verts =
            {
                new System.Numerics.Vector3(0f, -3f, -1.5f), new System.Numerics.Vector3(0f, 3f, -1.5f),
                new System.Numerics.Vector3(0f, 3f, 1.5f), new System.Numerics.Vector3(0f, -3f, 1.5f),
            };

            return PhysicsShape.CreateTriMesh(verts, new[] { 0, 1, 2, 0, 2, 3 }, 12345UL).Serialize();
        }

        [TestCase(-1f, TestName = "AnAvatarIsStoppedByAOneSidedWall_FromItsFront")]
        [TestCase(1f, TestName = "AnAvatarIsStoppedByAOneSidedWall_FromItsBack")]
        public void AnAvatarIsStoppedByAOneSidedWall(float side)
        {
            // The wall faces +x: side -1 starts in front of it, 1 behind it.
            PrimitiveBaseShape pbs = PrimShapes.Box().Twist(0.5f).Sized(1f, 6f, 3f);
            Vector3 at = new Vector3(SolidAt.X, SolidAt.Y, Ground + 1.5f);
            AddStaticPrim(pbs, at, null, OneSidedWall());

            JoltCharacter avatar = AddAvatar(new Vector3(at.X + 4f * -side, at.Y, Ground + StandingCentre + 0.05f));
            Seconds(1f);
            avatar.Velocity = new Vector3(2f * side, 0f, 0f);
            Seconds(5f);

            float stillOnItsOwnSide = (Where(avatar).X - at.X) * -side;
            Assert.That(stillOnItsOwnSide, Is.GreaterThan(0f), "the avatar went through the wall");
        }

        [Test]
        public void APhysicalPrimThrownUpAtAOneSidedFloorFromBelowDoesNotPassThrough()
        {
            System.Numerics.Vector3[] verts =
            {
                new System.Numerics.Vector3(-3f, -3f, 0f), new System.Numerics.Vector3(3f, -3f, 0f),
                new System.Numerics.Vector3(3f, 3f, 0f), new System.Numerics.Vector3(-3f, 3f, 0f),
            };
            byte[] sheet = PhysicsShape.CreateTriMesh(verts, new[] { 0, 1, 2, 0, 2, 3 }, 54321UL).Serialize();

            // A floor facing up, 3 m over the ground, and a box thrown at it from below.
            AddStaticPrim(PrimShapes.Box().Twist(0.5f).Sized(6f, 6f, 0.1f), new Vector3(SolidAt.X, SolidAt.Y, Ground + 3f), null, sheet);
            JoltPrim box = AddPhysicalBox(new Vector3(SolidAt.X, SolidAt.Y, Ground + 1f), new Vector3(0.5f, 0.5f, 0.5f));
            WaitFor(box);
            box.SetVelocity(new Vector3(0f, 0f, 9f), false);
            WaitFor(box);

            float highest = 0f;
            for (int i = 0; i < 120; i++)
            {
                Step(1);
                highest = Math.Max(highest, PositionOf(box).Z);
            }

            Assert.That(highest, Is.GreaterThan(Ground + 2.3f), "the box reached the floor");
            Assert.That(highest, Is.LessThan(Ground + 3f), "the box came out on top of the floor");
        }

        [Test]
        public void AnAvatarCannotWalkThroughTheWallOfAHollowPrim()
        {
            // The same tunnel, walked at from the side: the wall is solid.
            PrimitiveBaseShape pbs = PrimShapes.Box().Hollow(0.5f).Sized(4f, 4f, 6f);
            Quaternion onItsSide = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 90f * Utils.DEG_TO_RAD);
            Vector3 at = new Vector3(SolidAt.X, SolidAt.Y, Ground + 1f);
            AddStaticPrim(pbs, at, onItsSide);

            JoltCharacter avatar = AddAvatar(new Vector3(at.X, at.Y - 5f, Ground + StandingCentre + 0.05f));
            Seconds(1f);
            avatar.Velocity = new Vector3(0f, 2f, 0f);
            Seconds(6f);

            Assert.That(Where(avatar).Y, Is.LessThan(at.Y - 2f - 0.15f), "held outside the wall (it is 2 m from the tunnel's axis)");
        }
    }
}
