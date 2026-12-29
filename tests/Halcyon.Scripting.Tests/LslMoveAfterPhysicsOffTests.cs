using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// A script that turns physics off and goes straight on to move, turn or resize the object is let do so: the object is no longer physical as far as the script is concerned, whether or not the physics thread has
    /// handled the change. With the real physics, its thread held so that the body is still dynamic while the script's calls run.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class LslMoveAfterPhysicsOffTests : LslLinksetFixture
    {
        private const int StatusPhysics = 1;
        private static readonly Vector3 Target = new Vector3(104f, 103f, 45f);

        /// <summary>The root of a physical linkset in a region with a parcel, which an object needs to be moved.</summary>
        private SceneObjectPart PhysicalObject()
        {
            KeyframedMotionKit.GiveOneParcel(World);
            return Kit(true)[0];
        }

        /// <summary>
        /// Runs <paramref name="script"/>, on a thread of its own as a script runs, with the physics thread held for its first 300 milliseconds, then lets the physics thread run everything that was queued, what those
        /// commands queue included.
        /// </summary>
        private void WithPhysicsThreadHeld(System.Action script)
        {
            DrainPhysics();
            using (ManualResetEventSlim held = new ManualResetEventSlim())
            using (ManualResetEventSlim release = new ManualResetEventSlim())
            {
                ((Halcyon.Physics.JoltScene)World.PhysicsScene).QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(scene => { held.Set(); release.Wait(30000); }));
                Assert.That(held.Wait(30000), Is.True, "the setup: the physics thread is held");
                Task running;
                try
                {
                    running = Task.Run(script);
                    running.Wait(300);
                }
                finally
                {
                    release.Set();
                }

                running.GetAwaiter().GetResult();
            }

            for (int i = 0; i < 3; i++)
            {
                DrainPhysics();
                Thread.Sleep(100);
            }
        }

        private static void AssertAt(Vector3 actual, Vector3 expected)
        {
            Assert.That(Vector3.Distance(actual, expected), Is.LessThan(0.01f), actual + " is not " + expected);
        }

        [Test]
        public void SetRegionPosRightAfterPhysicsOffMovesTheObject()
        {
            SceneObjectPart root = PhysicalObject();
            LSLSystemAPI api = ApiFor(root);
            int moved = 0;

            WithPhysicsThreadHeld(() =>
            {
                api.llSetStatus(StatusPhysics, 0);
                Assert.That(root.PhysActor.IsPhysical, Is.True, "the setup: the body is still dynamic");
                moved = api.llSetRegionPos(Target);
            });

            Assert.That(moved, Is.EqualTo(1));
            AssertAt(root.ParentGroup.AbsolutePosition, Target);
            AssertAt(root.PhysActor.Position, Target);
        }

        [Test]
        public void SetPosRightAfterPhysicsOffMovesTheObject()
        {
            SceneObjectPart root = PhysicalObject();
            LSLSystemAPI api = ApiFor(root);

            WithPhysicsThreadHeld(() =>
            {
                api.llSetStatus(StatusPhysics, 0);
                api.llSetPos(Target);
            });

            AssertAt(root.ParentGroup.AbsolutePosition, Target);
            AssertAt(root.PhysActor.Position, Target);
        }

        [Test]
        public void SetRotRightAfterPhysicsOffTurnsTheObject()
        {
            SceneObjectPart root = PhysicalObject();
            LSLSystemAPI api = ApiFor(root);
            Quaternion turned = Quaternion.CreateFromAxisAngle(0f, 0f, 1f, 1.2f);

            WithPhysicsThreadHeld(() =>
            {
                api.llSetStatus(StatusPhysics, 0);
                api.llSetRot(turned);
            });

            Assert.That(System.Math.Abs(Quaternion.Dot(root.RotationOffset, turned)), Is.GreaterThan(0.999f), root.RotationOffset.ToString());
            Assert.That(System.Math.Abs(Quaternion.Dot(root.PhysActor.Rotation, turned)), Is.GreaterThan(0.999f), "the body: " + root.PhysActor.Rotation);
        }

        [Test]
        public void SetScaleRightAfterPhysicsOffResizesThePrim()
        {
            SceneObjectPart root = PhysicalObject();
            LSLSystemAPI api = ApiFor(root);
            Vector3 larger = new Vector3(1f, 1.5f, 2f);

            WithPhysicsThreadHeld(() =>
            {
                api.llSetStatus(StatusPhysics, 0);
                api.llSetScale(larger);
            });

            AssertAt(root.Scale, larger);
        }

        [Test]
        public void PhysicsOnAgainStraightAfterTheMoveLeavesTheObjectAtTheNewPlace()
        {
            SceneObjectPart root = PhysicalObject();
            LSLSystemAPI api = ApiFor(root);
            int moved = 0;

            WithPhysicsThreadHeld(() =>
            {
                api.llSetStatus(StatusPhysics, 0);
                moved = api.llSetRegionPos(Target);
                api.llSetStatus(StatusPhysics, 1);
            });

            Assert.That(moved, Is.EqualTo(1));
            Assert.That(root.PhysActor.IsPhysical, Is.True, "it is physical again");
            Vector3 at = root.ParentGroup.AbsolutePosition;
            Assert.That(at.X, Is.EqualTo(Target.X).Within(0.05f));
            Assert.That(at.Y, Is.EqualTo(Target.Y).Within(0.05f));
            Assert.That(at.Z, Is.InRange(Target.Z - 3f, Target.Z + 0.01f), "it falls from the new place");
        }

        [Test]
        public void AnObjectStillPhysicalStaysRefused()
        {
            SceneObjectPart root = PhysicalObject();
            LSLSystemAPI api = ApiFor(root);
            int moved = 1;

            WithPhysicsThreadHeld(() => moved = api.llSetRegionPos(Target));

            Assert.That(moved, Is.EqualTo(0));
            Assert.That(Vector3.Distance(root.ParentGroup.AbsolutePosition, Target), Is.GreaterThan(1f));
        }
    }
}
