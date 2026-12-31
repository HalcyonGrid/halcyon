using System;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What <c>llGetOmega</c> and <c>llGetObjectDetails</c>' <c>OBJECT_OMEGA</c> answer: for a physical object the spin its body has (radians per second, in the region's frame),
    /// for any other the spin <c>llTargetOmega</c> asked for. <c>llGetOmega</c> in a child prim answers for the root (Second Life's wiki).
    /// </summary>
    [TestFixture]
    public class LslOmegaTests : LslLinksetFixture
    {
        private const string ReadBoth = "vector a; vector b; default { state_entry() { a = llGetOmega(); b = llList2Vector(llGetObjectDetails(llGetKey(), [OBJECT_OMEGA]), 0); } }";

        private Vector3[] Read(SceneObjectPart part)
        {
            object[] g = Run(part, ReadBoth).ScriptState.Globals;
            return new[] { (Vector3)g[0], (Vector3)g[1] };
        }

        private void StepPhysics(int frames)
        {
            JoltScene scene = (JoltScene)World.PhysicsScene;
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                scene.QueueCommand(new Halcyon.Physics.Commands.GenericSyncCmd(s =>
                {
                    try
                    {
                        for (uint frame = 1; frame <= frames; frame++)
                            s.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, frame, false);
                    }
                    finally
                    {
                        done.Set();
                    }
                }));
                Assert.That(done.Wait(120000), Is.True, "the physics thread ran its steps");
            }
        }

        [Test]
        public void APhysicalObjectThatSpinsAnswersTheSpinItHasFromEveryPrim()
        {
            SceneObjectPart[] kit = Kit(true);
            SceneObjectPart root = kit[0];
            Run(root, "default { state_entry() { llApplyRotationalImpulse(<0.0, 0.0, 1.0> * llGetMass(), FALSE); } }");
            Assert.That(SpinWait.SpinUntil(() => { StepPhysics(2); return root.PhysicalAngularVelocity.Z > 0.05f; }, 10000), Is.True, "the setup: the body spins");

            float spin = root.PhysicalAngularVelocity.Z;
            foreach (SceneObjectPart part in new[] { root, kit[1] })
            {
                Vector3[] read = Read(part);
                Assert.That(read[0].Z, Is.EqualTo(spin).Within(0.1f * spin), "llGetOmega in " + part.Name);
                Assert.That(read[1].Z, Is.EqualTo(spin).Within(0.1f * spin), "OBJECT_OMEGA of " + part.Name);
            }
        }

        [Test]
        public void APhysicalObjectThatDoesNotTurnAnswersZeroWhateverItsTargetWas()
        {
            SceneObjectPart root = Kit(true)[0];
            Vector3[] read = Read(root);
            Assert.That(read[0].Length(), Is.LessThan(0.01f));
            Assert.That(read[1].Length(), Is.LessThan(0.01f));
        }

        [Test]
        public void AnObjectThatIsNotPhysicalAnswersTheTargetOmega()
        {
            SceneObjectPart root = Kit(false)[0];
            Run(root, "default { state_entry() { llTargetOmega(<0.0, 0.0, 1.0>, 2.0, 1.0); } }");

            Vector3[] read = Read(root);
            Assert.That(read[0], Is.EqualTo(new Vector3(0f, 0f, 2f)));
            Assert.That(read[1], Is.EqualTo(new Vector3(0f, 0f, 2f)));
        }

        [Test]
        public void LlGetOmegaInAChildPrimAnswersTheRootsOmega()
        {
            SceneObjectPart[] kit = Kit(false);
            kit[0].AngularVelocity = new Vector3(0f, 0f, 2f);
            kit[1].AngularVelocity = new Vector3(3f, 0f, 0f);

            Vector3[] read = Read(kit[1]);
            Assert.That(read[0], Is.EqualTo(new Vector3(0f, 0f, 2f)), "llGetOmega");
            Assert.That(read[1], Is.EqualTo(new Vector3(3f, 0f, 0f)), "OBJECT_OMEGA stays the prim's own");
        }
    }
}
