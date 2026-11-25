using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Meshing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 85 item 1: a link of many prims works out the root's mass, centre of mass and inertia once, when the last child is in, not after every child (which made a link of N prims cost N
    /// times the size of the set so far). The result must be the one the per-child path gives: the equality tests link the same set both ways, the per-child way being the engine call
    /// <c>LinkPrimAsChildSync(..., delayInertiaRecalc: false)</c> in a loop, which is what the viewer's link did, and compare everything the root holds.
    /// </summary>
    public partial class JoltPrimTests
    {
        private enum PartForm
        {
            Box,

            /// <summary>A box 25 percent hollow: several convex hulls when physical (22 of them, so 11 parts reach the 256 hull cap), one triangle mesh when not.</summary>
            Hollow,
        }

        private static PrimitiveBaseShape FormShape(PartForm form)
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.Scale = new Vector3(0.5f, 0.5f, 0.5f);
            if (form == PartForm.Hollow) pbs.ProfileHollow = 25000;
            return pbs;
        }

        /// <summary>The cell of part <paramref name="i"/> in a cube of cubes, touching, as an offset from part 0.</summary>
        private static Vector3 CellOf(int i, int n)
        {
            int g = (int)Math.Ceiling(Math.Pow(n, 1.0 / 3.0) - 1e-9);
            return new Vector3(i % g * 0.5f, i / g % g * 0.5f, i / (g * g) * 0.5f);
        }

        private JoltPrim[] SeparateParts(PartForm form, int n, bool physical, Vector3 rootAt)
        {
            JoltScene.AddPrimShapeFlags flags = physical ? JoltScene.AddPrimShapeFlags.Physical : JoltScene.AddPrimShapeFlags.None;
            JoltPrim[] parts = new JoltPrim[n];
            for (int i = 0; i < n; i++)
                parts[i] = AddShaped(FormShape(form), rootAt + CellOf(i, n), flags);
            return parts;
        }

        /// <summary>What the old way did: each child meshed beforehand, then <c>LinkPrimAsChildSync</c> with the recalculation after every child, in link order, on the simulation thread.</summary>
        private void LinkPerChild(JoltPrim[] parts, bool physical)
        {
            int n = parts.Length;
            PhysicsShape[] shapes = new PhysicsShape[n];
            using (CountdownEvent done = new CountdownEvent(Math.Max(1, n - 1)))
            {
                if (n == 1) done.Signal();
                for (int i = 1; i < n; i++)
                {
                    int index = i;
                    m_scene.MeshingStageImpl.QueueForMeshing(parts[i].SOPName, parts[i].Shape, parts[i].Size, MeshingStage.SCULPT_MESH_LOD, physical, null, false, shape =>
                    {
                        shapes[index] = shape;
                        done.Signal();
                    });
                }

                Assert.That(done.Wait(60000), Is.True, "meshing did not finish");
            }

            RunSync(scene =>
            {
                for (int i = 1; i < n; i++)
                {
                    parts[i].Parent = parts[0];
                    parts[0].LinkPrimAsChildSync(shapes[i], parts[i], CellOf(i, n), Quaternion.Identity, false);
                }
            });
        }

        /// <summary>What the viewer's link does: a link command for each child, queued as it is sent, however the commands meet the meshing.</summary>
        private void LinkAsBatch(JoltPrim[] parts)
        {
            int n = parts.Length;
            RunSync(scene =>
            {
                // asked for on the simulation thread, so that none of the commands has run before the last is asked for
                for (int i = 1; i < n; i++)
                    parts[i].LinkToNewParent(parts[0], CellOf(i, n), Quaternion.Identity);
            });
            WaitForChildren(parts[0], n - 1);
        }

        private void WaitForChildren(JoltPrim root, int children)
        {
            for (int i = 0; i < 6000; i++)
            {
                int have = 0;
                RunSync(scene => have = root.ChildShapes.Count);
                if (have >= children) return;

                Thread.Sleep(5);
            }

            Assert.Fail("the children were not all linked");
        }

        /// <summary>Everything a link set's root holds that a result could be read from.</summary>
        private sealed class SetState
        {
            public float Mass;
            public Vector3 CentreOfMass;
            public Vector3 Inertia;
            public int Complexity;
            public int Children;
            public bool[] Attached;
            public float[] OwnMasses;
            public bool[] RayHitsRoot;
        }

        private SetState StateOf(JoltPrim[] parts, float rootX, float rootY)
        {
            SetState state = new SetState();
            int n = parts.Length;
            RunSync(scene =>
            {
                JoltPrim root = parts[0];
                state.Mass = root.Mass;
                state.CentreOfMass = root.CenterOfMass;
                state.Inertia = root.MassSpaceInertiaTensor;
                state.Complexity = root.TotalComplexity;
                state.Children = root.ChildShapes.Count;
                state.Attached = new bool[n];
                state.OwnMasses = new float[n];
                for (int i = 1; i < n; i++)
                    state.Attached[i] = root.ChildShapes.TryGetValue(parts[i], out RelatedShapes shapes) && shapes.Attached;
                state.Attached[0] = true;
                for (int i = 0; i < n; i++)
                    state.OwnMasses[i] = parts[i].OwnMass;
            });

            // a ray down through the middle of each part's cell, sampled: does the object answer there
            state.RayHitsRoot = new bool[n];
            for (int i = 0; i < n; i += Math.Max(1, n / 16))
            {
                Vector3 at = parts[0].Position + CellOf(i, n);
                List<ContactResult> hits = m_scene.RayCastWorld(new Vector3(at.X, at.Y, at.Z + 5f), new Vector3(0f, 0f, -1f), 10f, 4);
                state.RayHitsRoot[i] = hits.Count > 0 && ReferenceEquals(hits[0].CollisionActor, parts[0]);
            }

            return state;
        }

        private static void AssertSameState(SetState expected, SetState actual, string what)
        {
            Assert.That(actual.Mass, Is.EqualTo(expected.Mass), what + ": mass");
            Assert.That(actual.CentreOfMass, Is.EqualTo(expected.CentreOfMass), what + ": centre of mass");
            Assert.That(actual.Inertia, Is.EqualTo(expected.Inertia), what + ": inertia");
            Assert.That(actual.Complexity, Is.EqualTo(expected.Complexity), what + ": hulls in the body");
            Assert.That(actual.Children, Is.EqualTo(expected.Children), what + ": children recorded");
            Assert.That(actual.Attached, Is.EqualTo(expected.Attached), what + ": which parts are in the body");
            Assert.That(actual.OwnMasses, Is.EqualTo(expected.OwnMasses), what + ": each part's own mass");
            Assert.That(actual.RayHitsRoot, Is.EqualTo(expected.RayHitsRoot), what + ": where the shape answers");
        }

        private void AssertBatchEqualsPerChild(PartForm form, int n, bool physical)
        {
            Vector3 oldAt = new Vector3(60f, 60f, Ground + 40f);
            Vector3 newAt = new Vector3(160f, 160f, Ground + 40f);

            JoltPrim[] oldWay = SeparateParts(form, n, physical, oldAt);
            JoltPrim[] newWay = SeparateParts(form, n, physical, newAt);

            LinkPerChild(oldWay, physical);
            LinkAsBatch(newWay);
            WaitFor(newWay[0]);

            SetState expected = StateOf(oldWay, oldAt.X, oldAt.Y);
            SetState actual = StateOf(newWay, newAt.X, newAt.Y);
            AssertSameState(expected, actual, form + " x " + n + (physical ? " physical" : " not physical"));
        }

        [TestCase(1, false)]
        [TestCase(1, true)]
        [TestCase(2, false)]
        [TestCase(2, true)]
        [TestCase(10, false)]
        [TestCase(10, true)]
        [TestCase(255, false)]
        [TestCase(255, true)]
        [TestCase(256, false)]
        [TestCase(256, true)]
        [TestCase(257, false)]
        [TestCase(257, true)]
        public void ABatchOfBoxesGivesTheSameSetAsLinkingThemOneByOne(int n, bool physical)
        {
            AssertBatchEqualsPerChild(PartForm.Box, n, physical);
        }

        [TestCase(1, false)]
        [TestCase(3, false)]
        [TestCase(3, true)]
        [TestCase(11, true)]
        [TestCase(12, true)]
        [TestCase(12, false)]
        public void ABatchOfMultiHullPartsGivesTheSameSetAsLinkingThemOneByOne(int n, bool physical)
        {
            AssertBatchEqualsPerChild(PartForm.Hollow, n, physical);
        }

        [Test]
        public void TheBodyOfAPhysicalBatchHasTheMassOfItsParts()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 27, true, new Vector3(100f, 100f, Ground + 30f));
            LinkAsBatch(parts);
            WaitFor(parts[0]);

            // 27 boxes of 0.5 m at the wood density: nothing was left out of the sum
            Assert.That(parts[0].Mass, Is.EqualTo(27 * 0.125f * Material.WOOD.Density).Within(0.01f).Percent);
            Assert.That(parts[0].TotalComplexity, Is.EqualTo(27));
            Assert.That(parts[0].CenterOfMass.X, Is.EqualTo(0.5f).Within(0.001f), "the middle of a cube of cubes");
        }

        // The count: a set linked in one batch works out the mass once. Not time: a count of the calls.

        [TestCase(false)]
        [TestCase(true)]
        public void ABatchQueuedTogetherWorksOutTheMassOnce(bool physical)
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 30, physical, new Vector3(100f, 100f, Ground + 30f));
            int before = 0;
            RunSync(scene => before = parts[0].InertiaRecalculations);

            LinkAsBatch(parts);
            WaitFor(parts[0]);

            int after = 0;
            RunSync(scene => after = parts[0].InertiaRecalculations);
            Assert.That(after - before, Is.EqualTo(1), "one recalculation for the 29 children");
        }

        [Test]
        public void ABatchOfMultiHullPartsWorksOutTheMassOnce()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Hollow, 8, true, new Vector3(100f, 100f, Ground + 30f));
            int before = 0;
            RunSync(scene => before = parts[0].InertiaRecalculations);

            LinkAsBatch(parts);
            WaitFor(parts[0]);

            int after = 0;
            RunSync(scene => after = parts[0].InertiaRecalculations);
            Assert.That(after - before, Is.EqualTo(1));
        }

        [Test]
        public void ALoneLinkWorksOutTheMassOnceAndAtOnce()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 2, true, new Vector3(100f, 100f, Ground + 30f));
            int before = 0;
            RunSync(scene => before = parts[0].InertiaRecalculations);
            parts[1].LinkToNewParent(parts[0], CellOf(1, 2), Quaternion.Identity);
            WaitForLink(parts[0], parts[1]);

            // no step has run: what the link did is already in the mass, as when the recalculation came after every child
            Assert.That(parts[0].Mass, Is.EqualTo(2 * 0.125f * Material.WOOD.Density).Within(0.01f).Percent);
            int after = 0;
            RunSync(scene => after = parts[0].InertiaRecalculations);
            Assert.That(after - before, Is.EqualTo(1));
        }

        [Test]
        public void AnOpenBatchHoldsTheMassBackUntilItEndsAndANotherBatchLaterWorksItOutAgain()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 5, true, new Vector3(100f, 100f, Ground + 30f));
            int before = 0;
            RunSync(scene => before = parts[0].InertiaRecalculations);

            parts[0].BeginLinkBatch();
            for (int i = 1; i < 5; i++)
            {
                parts[i].LinkToNewParent(parts[0], CellOf(i, 5), Quaternion.Identity);
                WaitForLink(parts[0], parts[i]);
            }

            int during = 0;
            RunSync(scene => during = parts[0].InertiaRecalculations);
            Assert.That(during - before, Is.EqualTo(0), "the children are linked and the mass waits for the end of the batch");

            parts[0].EndLinkBatch();
            WaitFor(parts[0]);
            int after = 0;
            float mass = 0f;
            RunSync(scene =>
            {
                after = parts[0].InertiaRecalculations;
                mass = parts[0].Mass;
            });
            Assert.That(after - before, Is.EqualTo(1));
            Assert.That(mass, Is.EqualTo(5 * 0.125f * Material.WOOD.Density).Within(0.01f).Percent);

            // the hold is gone: the next link works its mass out by itself
            JoltPrim more = AddShaped(FormShape(PartForm.Box), new Vector3(100f, 100f, Ground + 32f), JoltScene.AddPrimShapeFlags.Physical);
            more.LinkToNewParent(parts[0], new Vector3(0f, 0f, 2f), Quaternion.Identity);
            WaitForLink(parts[0], more);
            RunSync(scene => mass = parts[0].Mass);
            Assert.That(mass, Is.EqualTo(6 * 0.125f * Material.WOOD.Density).Within(0.01f).Percent);
        }

        [Test]
        public void AStepNeverRunsOnAStaleMassWhileABatchIsOpen()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 4, true, new Vector3(100f, 100f, Ground + 30f));
            parts[0].BeginLinkBatch();
            for (int i = 1; i < 4; i++)
            {
                parts[i].LinkToNewParent(parts[0], CellOf(i, 4), Quaternion.Identity);
                WaitForLink(parts[0], parts[i]);
            }

            int before = 0;
            RunSync(scene => before = parts[0].InertiaRecalculations);
            Step(1);
            float mass = 0f;
            int afterStep = 0;
            RunSync(scene =>
            {
                afterStep = parts[0].InertiaRecalculations;
                mass = parts[0].Mass;
            });
            Assert.That(afterStep - before, Is.EqualTo(1), "the step found the mass stale and worked it out first");
            Assert.That(mass, Is.EqualTo(4 * 0.125f * Material.WOOD.Density).Within(0.01f).Percent);

            parts[0].EndLinkBatch();
            WaitFor(parts[0]);
            int end = 0;
            RunSync(scene => end = parts[0].InertiaRecalculations);
            Assert.That(end, Is.EqualTo(afterStep), "and the end of the batch had nothing left to do");
        }

        [Test]
        public void AChildDeletedBeforeItsLinkRanDoesNotLeaveTheMassWaiting()
        {
            JoltPrim[] parts = SeparateParts(PartForm.Box, 3, true, new Vector3(100f, 100f, Ground + 30f));

            RunSync(scene =>
            {
                Commands.PrepChildPrimAndLinkCmd gone = parts[1].CreateLinkCommand(parts[0], CellOf(1, 3), Quaternion.Identity);
                parts[2].LinkToNewParent(parts[0], CellOf(2, 3), Quaternion.Identity);
                scene.RemovePrimSync(parts[1]);
                gone.Execute(scene);
            });
            WaitForLink(parts[0], parts[2]);

            // the second child is in and the mass says so, with no step in between
            float mass = 0f;
            RunSync(scene => mass = parts[0].Mass);
            Assert.That(mass, Is.EqualTo(2 * 0.125f * Material.WOOD.Density).Within(0.01f).Percent);
        }
    }
}
