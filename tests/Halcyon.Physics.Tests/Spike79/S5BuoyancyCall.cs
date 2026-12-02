using System.Numerics;
using JoltPhysicsSharp;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike79
{
    /// <summary>Brief 79 part 1, spike S5: what the binding's ApplyBuoyancyImpulse does to one box half under a surface, by both entry points.</summary>
    [TestFixture, Explicit, Category("Spike79")]
    public class S5BuoyancyCall
    {
        [Test]
        public void OneCall()
        {
            using SpikeWorld w = new SpikeWorld(gravity: 0f);
            BodyID box = w.Add(new BoxShape(new Vector3(0.5f, 0.5f, 0.5f), 0.05f), new Vector3(128f, 128f, 100f), Quaternion.Identity, 600f);
            Vector3 surface = new Vector3(0f, 0f, 100f), up = Vector3.UnitZ, still = Vector3.Zero, g = new Vector3(0f, 0f, -9.8f);
            bool hit = w.Bodies.ApplyBuoyancyImpulse(box, surface, up, 1.708f, 0f, 0f, still, g, 0.015f);
            TestContext.Out.WriteLine("BodyInterface: returned " + hit + ", velocity " + w.Bodies.GetLinearVelocity(box) + " (expected 1.708 x 0.5 x 9.8 x 0.015 = 0.1256 up), active " + w.Bodies.IsActive(box));

            BodyLockInterface locks = w.World.System.BodyLockInterface;
            locks.LockWrite(box, out BodyLockWrite bodyLock);
            try
            {
                bool hit2 = bodyLock.Body.ApplyBuoyancyImpulse(surface, up, 1.708f, 0f, 0f, still, g, 0.015f);
                TestContext.Out.WriteLine("Body: returned " + hit2 + ", velocity " + bodyLock.Body.GetLinearVelocity());
            }
            finally
            {
                locks.UnlockWrite(bodyLock);
            }

            // A surface well above the box: wholly submerged.
            bool hit3 = w.Bodies.ApplyBuoyancyImpulse(box, new Vector3(0f, 0f, 200f), up, 1.708f, 0f, 0f, still, g, 0.015f);
            TestContext.Out.WriteLine("BodyInterface, submerged wholly: returned " + hit3 + ", velocity " + w.Bodies.GetLinearVelocity(box));
        }
    }
}
