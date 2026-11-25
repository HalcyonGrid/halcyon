using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79a stage 1: the gravity multiplier is the object's own weight trim (ADR physics/0007 item 2): it scales the object's weight and nothing else, and with a scripted buoyancy
    /// today's DG = GM - B stays the object's whole vertical rule. These pin what the physics layer does with it (the air's and the sea's buoyancy, which the trim does not scale, are stages 4 and 5).
    /// </summary>
    public partial class JoltPrimTests
    {
        private static MaterialDesc GravityTrim(float multiplier)
        {
            return new MaterialDesc { Density = 600f, StaticFriction = 0.5f, DynamicFriction = 0.4f, Restitution = 0.5f, GravityMultiplier = multiplier, MaterialPreset = MaterialDesc.NO_PRESET };
        }

        /// <summary>A 0.5 m wood box high above the ground, with a trim (and a scripted buoyancy), let go: its vertical speed after a second.</summary>
        private float FallSpeedAfterASecond(float multiplier, float buoyancy)
        {
            JoltPrim box = AddPhysicalBox(new Vector3(100f, 100f, Ground + 150f), new Vector3(0.5f, 0.5f, 0.5f));
            box.SetMaterial(GravityTrim(multiplier), false, MaterialChanges.GravityMultiplier);
            box.Buoyancy = buoyancy;
            WaitFor(box);

            Seconds(1f);

            float vz = 0f;
            RunSync(scene => vz = box.Velocity.Z);
            return -vz;
        }

        [TestCase(0f, 0f)]
        [TestCase(0.5f, 4.9f)]
        [TestCase(1f, 9.8f)]
        [TestCase(2f, 19.6f)]
        public void TheGravityMultiplierScalesTheWeightAndNothingElse(float multiplier, float expectedSpeed)
        {
            float speed = FallSpeedAfterASecond(multiplier, 0f);

            // 2%: Jolt's own damping (0.02 a second) is in these until the air model replaces it (stage 4)
            Assert.That(speed, Is.EqualTo(expectedSpeed).Within(0.05f + expectedSpeed * 0.03f), "a trim of " + multiplier + " weighs " + multiplier + " times");
        }

        /// <summary>With a scripted buoyancy the object's whole vertical rule is DG = GM - B: a buoyancy of 1 cancels a trim of 1 (it hangs), and with a trim of 2 it falls as at 1 g.</summary>
        [TestCase(1f, 1f, 0f)]
        [TestCase(2f, 1f, 9.8f)]
        [TestCase(1f, 0.5f, 4.9f)]
        public void AScriptedBuoyancyAndTheTrimMakeDeltaGravity(float multiplier, float buoyancy, float expectedSpeed)
        {
            float speed = FallSpeedAfterASecond(multiplier, buoyancy);

            Assert.That(speed, Is.EqualTo(expectedSpeed).Within(0.05f + expectedSpeed * 0.03f), "GM " + multiplier + " minus B " + buoyancy);
        }
    }
}
