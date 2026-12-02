using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llSetRegionPos</c> answers as Second Life does where Halcyon's rules agree (measured on the beta grid, handoff check 52): 1 when the move is done as asked, 0 when it is refused or
    /// clamped (below the ground, outside the region, or higher than the physics engine takes, <c>JoltScene.MaxPlacementCoordinate</c>). Halcyon keeps a wider height range than Second Life's
    /// 4096 m (no refusal there: 5000 and 10000 are done, and answer 1), so what a script reads is the only part aligned (brief 70, decision 2).
    /// </summary>
    [TestFixture]
    public class LslSetRegionPosTests : LslGapFixture
    {
        private SceneObjectPart Cube(out List<Vector3> asked)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(1f, 1f, 1f);
            SceneObjectPart part = new SceneObjectPart(Owner, shape, new Vector3(100f, 100f, 60f), Quaternion.Identity, Vector3.Zero, false);
            part.Name = "Cube";
            part.OwnerID = Owner;
            World.AddNewSceneObject(new SceneObjectGroup(part), false);

            // The test scene has no parcels, so a move is never carried out; the group announces where it was asked to go before the parcel is looked up. Refusing it here keeps the object where it is.
            List<Vector3> seen = new List<Vector3>();
            World.EventManager.OnSceneGroupMove += (id, pos) => { seen.Add(pos); return false; };
            asked = seen;
            return part;
        }

        private int Ask(string target, out List<Vector3> asked)
        {
            SceneObjectPart part = Cube(out asked);
            object[] g = Run(part, "integer r; default { state_entry() { r = llSetRegionPos(" + target + "); } }").ScriptState.Globals;
            return (int)g[0];
        }

        [TestCase("<100, 100, 100>", 1, 100f)]
        [TestCase("<100, 100, 4095>", 1, 4095f)]
        [TestCase("<100, 100, 4096>", 1, 4096f)]
        [TestCase("<100, 100, 4097>", 1, 4097f)]
        [TestCase("<100, 100, 5000>", 1, 5000f)]
        [TestCase("<100, 100, 8192>", 1, 8192f)]
        public void AMoveDoneAsAskedAnswersOneAndIsNotRefusedAboveFourThousandNinetySix(string target, int answer, float z)
        {
            List<Vector3> asked;
            Assert.That(Ask(target, out asked), Is.EqualTo(answer));
            Assert.That(asked, Has.Count.EqualTo(1));
            Assert.That(asked[0].Z, Is.EqualTo(z), "the height asked for is the height the region was told to go to");
        }

        [TestCase("<100, 100, 8193>")]
        [TestCase("<100, 100, 10000>")]
        [TestCase("<100, 100, 100000>")]
        public void AHeightBeyondWhatThePhysicsEngineTakesIsBoundedAndAnswersZero(string target)
        {
            List<Vector3> asked;
            Assert.That(Ask(target, out asked), Is.EqualTo(0), "clamped: 0");
            Assert.That(asked, Has.Count.EqualTo(1));
            Assert.That(asked[0].Z, Is.EqualTo(Halcyon.Physics.JoltScene.MaxPlacementCoordinate), "to the bound, not beyond it");
        }

        [TestCase("<100, 100, 0>")]
        [TestCase("<100, 100, 1>")]
        [TestCase("<100, 100, -1>")]
        [TestCase("<100, 100, -50>")]
        public void AHeightBelowTheGroundIsRaisedToItAndAnswersZero(string target)
        {
            List<Vector3> asked;
            Assert.That(Ask(target, out asked), Is.EqualTo(0), "clamped: 0");
            Assert.That(asked, Has.Count.EqualTo(1));
            Assert.That(asked[0].Z, Is.EqualTo(World.Heightmap.CalculateHeightAt(100f, 100f)).Within(0.001f), "the ground");
        }

        [TestCase("<-5, 100, 100>", 0f, 100f)]
        [TestCase("<100, 300, 100>", 100f, 255.99f)]
        public void APlaceOutsideTheRegionIsPulledToItsEdgeAndAnswersZero(string target, float x, float y)
        {
            List<Vector3> asked;
            Assert.That(Ask(target, out asked), Is.EqualTo(0), "clamped: 0");
            Assert.That(asked, Has.Count.EqualTo(1));
            Assert.That(asked[0].X, Is.EqualTo(x).Within(0.001f));
            Assert.That(asked[0].Y, Is.EqualTo(y).Within(0.001f));
        }

        [Test]
        public void TheEdgeItselfIsAPlaceInTheRegionAndAnswersOne()
        {
            List<Vector3> asked;
            Assert.That(Ask("<0, 100, 100>", out asked), Is.EqualTo(1));
        }
    }
}
