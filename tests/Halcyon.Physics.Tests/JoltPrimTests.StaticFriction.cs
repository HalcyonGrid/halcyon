using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Manager.Vehicle;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79a stage 1: static and dynamic friction per contact (ADR physics/0007 item 2, spike S3). The contact callback uses the pair's static coefficient while the contact's slip is
    /// under 0.03 m/s and the dynamic one above it, so a box on a slope holds until atan(mu_s) and a slide decelerates at mu_k g.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>
        /// A 0.5 m box of <paramref name="boxMaterial"/> placed at rest on a wood ramp tilted <paramref name="degrees"/> (rising towards +x), left for 3 s: how far it has moved, in metres.
        /// </summary>
        private float SlideOnARamp(float degrees, Material boxMaterial, Material rampMaterial, Action<JoltPrim> configure = null)
        {
            float angle = degrees * (float)Math.PI / 180f;
            Quaternion pitch = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle);
            Vector3 along = new Vector3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle));
            Vector3 up = new Vector3(-(float)Math.Sin(angle), 0f, (float)Math.Cos(angle));

            const float thickness = 0.5f, boxSize = 0.5f;
            Vector3 centre = new Vector3(150f, 150f, Ground + 6f);
            AddBox(centre, new Vector3(12f, 4f, thickness), JoltScene.AddPrimShapeFlags.FromSceneStartup, rampMaterial, pitch);

            Vector3 start = centre + up * (thickness / 2f + boxSize / 2f + 0.001f);
            JoltPrim box = AddBox(start, new Vector3(boxSize, boxSize, boxSize), JoltScene.AddPrimShapeFlags.Physical, boxMaterial, pitch);
            if (configure != null)
            {
                configure(box);
                WaitFor(box);
            }

            Seconds(3f);

            return Vector3.Distance(PositionOf(box), start);
        }

        /// <summary>
        /// Wood on wood: mu_s 0.5, mu_k 0.4 (the geometric mean of the row with itself). The box holds at 24 degrees, where only the dynamic coefficient (atan 0.4 = 21.8) would let it slide,
        /// and slides at 29 (atan 0.5 = 26.6).
        /// </summary>
        [TestCase(24f, false)]
        [TestCase(29f, true)]
        public void AWoodBoxOnWoodStartsToSlideAtTheStaticAngle(float degrees, bool slides)
        {
            float moved = SlideOnARamp(degrees, Material.WOOD, Material.WOOD);

            if (slides)
                Assert.That(moved, Is.GreaterThan(0.5f), degrees + " degrees is past atan(0.5) = 26.6");
            else
                Assert.That(moved, Is.LessThan(0.01f), degrees + " degrees is below atan(0.5) = 26.6, past atan(0.4) = 21.8, where the dynamic coefficient alone would slide");
        }

        /// <summary>
        /// Brief 82 item 1 (review finding F1): the static band belongs to every body on the old vertical rule too, which compensates the weight with a force each step (a scripted buoyancy, a vehicle's
        /// buoyancy, a gravity multiplier other than 1, the air's buoyancy switched off). A wood box on a wood ramp at 24 degrees, past atan(0.4) and under atan(0.5), holds with every one of them
        /// as it does without; the compensating impulse used to read as slip.
        /// </summary>
        [TestCase("none")]
        [TestCase("llSetBuoyancy(-1)")]
        [TestCase("llSetBuoyancy(0.5)")]
        [TestCase("llSetBuoyancy(0.9)")]
        [TestCase("a gravity multiplier of 2")]
        [TestCase("a gravity multiplier of 0.5")]
        [TestCase("the air's buoyancy off, a multiplier of 2")]
        [TestCase("a vehicle's buoyancy")]
        public void ABoxOnTheOldVerticalRuleStillHoldsInTheStaticBand(string condition)
        {
            Action<JoltPrim> configure = null;
            switch (condition)
            {
                case "llSetBuoyancy(-1)": configure = b => b.Buoyancy = -1f; break;
                case "llSetBuoyancy(0.5)": configure = b => b.Buoyancy = 0.5f; break;
                case "llSetBuoyancy(0.9)": configure = b => b.Buoyancy = 0.9f; break;
                case "a gravity multiplier of 2": configure = b => b.SetMaterial(GravityTrim(2f), false, MaterialChanges.GravityMultiplier); break;
                case "a gravity multiplier of 0.5": configure = b => b.SetMaterial(GravityTrim(0.5f), false, MaterialChanges.GravityMultiplier); break;
                case "the air's buoyancy off, a multiplier of 2":
                    configure = b =>
                    {
                        b.SetMaterial(GravityTrim(2f), false, MaterialChanges.GravityMultiplier);
                        b.SetFluidModel(FluidBits.AirBuoyancy, false);
                    };
                    break;
                case "a vehicle's buoyancy":
                    configure = b =>
                    {
                        b.SetVehicleType(VehicleType.Car);
                        b.SetVehicleFloatParam(FloatParams.VehicleBuoyancy, -1f);
                        b.SetVehicleVectorParam(VectorParams.VehicleLinearFrictionTimescale, new Vector3(1000f, 1000f, 1000f));
                    };
                    break;
            }

            float moved = SlideOnARamp(24f, Material.WOOD, Material.WOOD, configure);

            Assert.That(moved, Is.LessThan(0.01f), condition + ": 24 degrees is under atan(0.5) = 26.6, so it holds as it does without");
        }

        /// <summary>Wood on metal is an explicit pair: mu_s 0.6, mu_k 0.49 (atan 0.6 = 31.0 degrees; the rule would give 0.61 and 31.4).</summary>
        [TestCase(29f, false)]
        [TestCase(33f, true)]
        public void AWoodBoxOnMetalStartsToSlideAtTheExplicitPairsAngle(float degrees, bool slides)
        {
            float moved = SlideOnARamp(degrees, Material.WOOD, Material.METAL);

            if (slides)
                Assert.That(moved, Is.GreaterThan(0.5f), degrees + " degrees is past atan(0.6) = 31.0");
            else
                Assert.That(moved, Is.LessThan(0.01f), degrees + " degrees is below atan(0.6) = 31.0");
        }

        /// <summary>A slide decelerates at mu_k g: wood on wood, 3 m/s, stops in v^2 / (2 x 0.4 x g).</summary>
        [Test]
        public void ASlideDeceleratesAtTheDynamicCoefficient()
        {
            AddBox(new Vector3(150f, 150f, Ground + 0.5f), new Vector3(60f, 60f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Material.WOOD);
            JoltPrim box = AddPhysicalBox(new Vector3(125f, 150f, Ground + 1.25f + 0.001f), new Vector3(0.5f, 0.5f, 0.5f), Material.WOOD);
            Seconds(1f);

            Vector3 start = PositionOf(box);
            const float speed = 3f;
            box.AddForce(new Vector3(speed * box.Mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(3f);

            float expected = speed * speed / (2f * 0.4f * 9.8f);
            Assert.That(PositionOf(box).X - start.X, Is.EqualTo(expected).Within(10).Percent);
        }

        /// <summary>A stack of eight stays still: the static coefficient holds without chatter between the coefficients.</summary>
        [Test]
        public void AStackOfEightWoodBoxesRestsWithoutChatter()
        {
            AddBox(new Vector3(150f, 150f, Ground + 0.5f), new Vector3(60f, 60f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Material.WOOD);
            List<JoltPrim> boxes = new List<JoltPrim>();
            for (int i = 0; i < 8; i++)
                boxes.Add(AddPhysicalBox(new Vector3(150f, 150f, Ground + 1f + 0.25f + 0.5f * i + 0.002f * i), new Vector3(0.5f, 0.5f, 0.5f), Material.WOOD));

            Seconds(3f);

            float peak = 0f;
            Vector3 topBefore = PositionOf(boxes[7]);
            for (int s = 0; s < 200; s++)
            {
                Step(1);
                foreach (JoltPrim b in boxes)
                    peak = Math.Max(peak, PhysVelocity(b) + 0.25f * PhysSpin(b));
            }

            Vector3 topAfter = PositionOf(boxes[7]);
            Assert.That(peak, Is.LessThan(0.02f), "no chatter: the peak speed of any point of any box over 3 s");
            Assert.That(Vector3.Distance(topBefore, topAfter), Is.LessThan(0.01f), "and the top box has not crept");
        }

        private float PhysVelocity(JoltPrim p)
        {
            float v = 0f;
            RunSync(scene => v = p.Velocity.Length());
            return v;
        }

        private float PhysSpin(JoltPrim p)
        {
            float v = 0f;
            RunSync(scene => v = p.AngularVelocity.Length());
            return v;
        }
    }
}
