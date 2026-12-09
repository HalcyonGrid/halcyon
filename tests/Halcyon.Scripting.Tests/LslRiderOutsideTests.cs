using System;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Scripting.Shared;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a script reads of a standing rider that is up to 4 m outside its region (ADR 0050 point 10, handoff brief 63d-c stage C4): the position a script is told is the true one (outside 0 to 256; with
    /// <c>llGetRegionCorner</c> it is still the true global position), and the land queries about a place just outside answer for the edge cell of the region that holds the rider.
    /// The rider is on a deck, 2 m east of the east edge, over a parcel the script's owner owns at the edge.
    /// </summary>
    [TestFixture]
    public class LslRiderOutsideTests : ScriptPrivacyFixture
    {
        private const float Y = 100.5f;
        private const float East = 258f;
        private AccessCopyWorld m_neighbour;
        private PrivacyWorld.Avatar m_rider;
        private ILandObject m_edge;
        private long m_rideClock = 100000;

        [SetUp]
        public void TheRiderIsOutside()
        {
            World.m_physicalPrim = true;   // the test scene is made with physical prims off
            m_neighbour = new AccessCopyWorld(1001, 1000);
            World.AccessCopies.Set(m_neighbour.Handle, m_neighbour.Scene.BuildAccessSnapshot(-1, 0));

            // the land the rider is next to: a parcel at the east edge that the script's owner owns
            m_edge = Land.MakeParcel(248, 96, 256, 112);
            m_edge.landData.OwnerID = Owner;
            m_edge.landData.Name = "edge parcel";
            for (int vertex = 250; vertex < 256; vertex++)
                World.Heightmap[vertex, 100] = 33.0;   // the edge cell's ground is not the flat 21 m of the rest

            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(14f, 6f, 0.5f);
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), shape, new Vector3(253f, Y, 40f), Quaternion.Identity, Vector3.Zero, false);
            root.OwnerID = UUID.Random();
            SceneObjectGroup deck = new SceneObjectGroup(root);
            root.AddFlag(PrimFlags.Physics);
            World.AddNewSceneObject(deck, false);
            Assert.That(SpinWait.SpinUntil(() => root.PhysActor != null && root.PhysActor.IsPhysical, 10000), Is.True, "the setup: a physical deck");

            m_rider = Resident(new Vector3(100f, Y, 40f), "Rita", "Rider");
            m_rider.Presence.RideClock = () => Interlocked.Read(ref m_rideClock);
            m_rider.Presence.StartRiding(deck.UUID);
            m_rider.Presence.SetAgentPositionInfo(true, new Vector3(East, Y, 41.5f), null, Vector3.Zero);
            Assert.That(m_rider.Presence.AbsolutePosition.X, Is.EqualTo(East).Within(0.01f), "the setup: the rider is outside");
        }

        [TearDown]
        public void TheNeighbourGoes()
        {
            m_neighbour.Dispose();
        }

        // ---- the positions

        [Test]
        public void ADetectedRiderIsDetectedWhereItIsOutsideTheRegion()
        {
            DetectParams detected = new DetectParams { Key = m_rider.Id };
            detected.Populate(World);

            Assert.That(detected.Position.X, Is.EqualTo(East).Within(0.01f), "the position llDetectedPos reads: not clamped, not wrapped");
        }

        [Test]
        public void ObjectPosGivesTheTruePosition()
        {
            SceneObjectPart host = Object(new Vector3(100f, 128f, 30f));
            string key = m_rider.Id.ToString();

            object[] r = ((LSLList)Run(host, "list r; default { state_entry() { r = llGetObjectDetails((key)\"" + key + "\", [OBJECT_POS]); } }").ScriptState.Globals[0]).Data;

            Assert.That(r, Has.Length.EqualTo(1));
            Assert.That(((Vector3)r[0]).X, Is.EqualTo(East).Within(0.01f));
        }

        [Test]
        public void AnAttachmentsLlGetPosIsTheWearersTruePosition()
        {
            SceneObjectPart prim = new SceneObjectPart(m_rider.Id, PrimitiveBaseShape.CreateBox(), new Vector3(10f, 10f, 10f), Quaternion.Identity, Vector3.Zero, false);
            prim.OwnerID = m_rider.Id;
            prim.Shape.State = (byte)AttachmentPoint.Skull;
            SceneObjectGroup worn = new SceneObjectGroup(prim);
            m_rider.Presence.AddAttachment(worn);
            worn.AttachToScene(World, false);   // the worn prim belongs to the region: its position is the wearer's

            Interpreter ran = Run(prim, "vector r; default { state_entry() { r = llGetPos(); } }");

            Assert.That(((Vector3)ran.ScriptState.Globals[0]).X, Is.EqualTo(East).Within(0.5f), "an attachment is where its wearer is, and the wearer is outside by 2 m");
        }

        // ---- the land queries

        [Test]
        public void LlGroundFromAPlaceOutsideReadsTheEdgeCell()
        {
            SceneObjectPart host = Object(new Vector3(250f, 100f, 60f));

            object[] g = Run(host, "float inside; float outside; default { state_entry() { inside = llGround(<-100.0, 0.0, 0.0>); outside = llGround(<10.0, 0.0, 0.0>); } }").ScriptState.Globals;

            Assert.That((float)g[1], Is.EqualTo(33.0f).Within(0.5f), "the edge cell's ground, as before: the position is clamped into the region");
        }

        [Test]
        public void LlGetParcelDetailsAtAPlaceJustOutsideAnswersForTheEdgeParcel()
        {
            SceneObjectPart host = Object(new Vector3(100f, 128f, 30f));

            object[] r = ((LSLList)Run(host, "list r; default { state_entry() { r = llGetParcelDetails(<258.0, 100.5, 41.5>, [PARCEL_DETAILS_NAME]); } }").ScriptState.Globals[0]).Data;

            Assert.That(r, Has.Length.EqualTo(1), "before: no parcel was found outside and the list was empty");
            Assert.That(r[0].ToString(), Is.EqualTo("edge parcel"));
        }

        // The fixture's "edge parcel" is the east edge between y 96 and 112; the rest of the region is the default parcel, "Your Parcel".
        [TestCase("<300.0, 100.5, 0.0>", "edge parcel")]
        [TestCase("<290.0, 100.5, 41.5>", "edge parcel")]
        [TestCase("<1000000.0, 100.5, 0.0>", "edge parcel")]
        [TestCase("<300.0, 128.0, 0.0>", "Your Parcel")]
        [TestCase("<-50.0, -50.0, 0.0>", "Your Parcel")]
        [TestCase("<100.0, 400.0, 0.0>", "Your Parcel")]
        public void LlGetParcelDetailsFarOutsideAnswersForTheParcelAtTheClampedEdgeCell(string place, string expected)
        {
            SceneObjectPart host = Object(new Vector3(100f, 128f, 30f));

            object[] r = ((LSLList)Run(host, "list r; default { state_entry() { r = llGetParcelDetails(" + place + ", [PARCEL_DETAILS_NAME]); } }").ScriptState.Globals[0]).Data;

            Assert.That(r, Has.Length.EqualTo(1));
            Assert.That(r[0].ToString(), Is.EqualTo(expected), "the Second Life wiki (llGetParcelDetails): x and y are clamped to 0 to 256 at any distance, z is ignored; this region's parcel at the clamped cell, never a neighbour's");
        }

        [Test]
        public void LlGetParcelDetailsOfAPlaceThatIsNotANumberDoesNotThrow()
        {
            SceneObjectPart host = Object(new Vector3(100f, 128f, 30f));

            Assert.DoesNotThrow(() => Run(host, "list r; default { state_entry() { float n = llSqrt(-1.0); r = llGetParcelDetails(<n, n, 0.0>, [PARCEL_DETAILS_NAME]); } }"));
        }

        [Test]
        public void LlOverMyLandOfARiderOutsideAnswersForTheEdgeParcel()
        {
            SceneObjectPart host = Object(new Vector3(100f, 128f, 30f));
            string key = m_rider.Id.ToString();

            object[] g = Run(host, "integer r; default { state_entry() { r = llOverMyLand((key)\"" + key + "\"); } }").ScriptState.Globals;

            Assert.That((int)g[0], Is.EqualTo(1), "the script's owner owns the parcel the rider is next to; before, no parcel was found outside and the answer was 0");
        }
    }
}
