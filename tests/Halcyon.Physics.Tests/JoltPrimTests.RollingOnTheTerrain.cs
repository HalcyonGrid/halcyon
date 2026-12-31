using System;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The terrain is one even surface to a ball that rolls on it, although it is made of triangles: where two triangles meet in the same plane there is nothing to feel. A ball rolls straight down an even
    /// slope, and it stays on level ground.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>How far a ball went to the side of its way and how far it rose off the land, m, the largest over the lanes it was rolled in.</summary>
        private (float Aside, float Hop, float Along) RollAlongTheTerrain(float diameter, float slope, float speed)
        {
            float steepness = MathF.Sqrt(1f + slope * slope);
            Quaternion lying = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan(slope));
            Vector3 off = Vector3.UnitZ * lying, along = Vector3.UnitX * lying;

            float aside = 0f, hop = 0f, least = float.MaxValue;
            foreach (float lane in new[] { 127.3f, 128f, 128.5f })
            {
                RecreateWithHeightmap((x, y) => 60f - slope * x);   // a lane to itself: the ball before it lies where it stopped
                Vector3 from = new Vector3(20f, lane, 60f - slope * 20f) + off * (diameter / 2f);
                JoltPrim ball = AddPhysicalSphere(from, diameter, Material.WOOD);
                WaitFor(ball);
                RunSync(scene =>
                {
                    scene.World.Bodies.SetPosition(ball.Body, PhysUtil.OmvVectorToJolt(from), JoltPhysicsSharp.Activation.Activate);
                    scene.World.Bodies.SetLinearAndAngularVelocity(ball.Body, PhysUtil.OmvVectorToJolt(along * speed), new System.Numerics.Vector3(0f, speed / (diameter / 2f), 0f));
                });

                Vector3 at = from;
                for (int i = 0; i < 2000 && at.X < 39f && (i < 10 || ball.Velocity.Length() > 0.01f); i++)
                {
                    Step(1);
                    at = PositionOf(ball);
                    hop = Math.Max(hop, (at.Z - (60f - slope * at.X)) / steepness - diameter / 2f);
                }

                aside = Math.Max(aside, Math.Abs(at.Y - lane));
                least = Math.Min(least, at.X - 20f);
            }

            return (aside, hop, least);
        }

        /// <summary>A wooden ball let go on an even slope of 7 in 100 that falls to the east goes east: under 5 cm to the side in 19 m, and never off the land.</summary>
        [Test]
        public void ABallRollsStraightDownAnEvenSlope([Values(0.1f, 0.25f, 0.5f, 1f)] float diameter)
        {
            (float aside, float hop, float along) = RollAlongTheTerrain(diameter, 0.07f, 0.3f);

            Assert.That(along, Is.GreaterThan(18.9f), "it rolled down the slope, m");
            Assert.That(aside, Is.LessThan(0.05f), "to the side, m");
            Assert.That(hop, Is.LessThan(0.005f), "off the land, m");
        }

        /// <summary>A wooden ball rolling at 3 m/s over level ground stays on it and keeps its line until it stops: no line between two triangles kicks it up.</summary>
        [Test]
        public void ABallRollsOverLevelGroundWithoutHopping([Values(0.1f, 0.25f, 0.5f, 1f)] float diameter)
        {
            (float aside, float hop, float _) = RollAlongTheTerrain(diameter, 0f, 3f);

            Assert.That(hop, Is.LessThan(0.005f), "off the land, m");
            Assert.That(aside, Is.LessThan(0.05f), "to the side, m");
        }
    }
}
