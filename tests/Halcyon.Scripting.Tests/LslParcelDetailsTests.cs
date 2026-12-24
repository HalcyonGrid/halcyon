using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Phlox.VM;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The <c>PARCEL_DETAILS_*</c> that <c>llGetParcelDetails</c> did not answer: the parcel's flags, landing point, landing look-at, teleport routing, the owner's prim
    /// capacity and use across the region, and the script danger of the parcel. Each is a read of what the parcel already holds; nothing is stored. Values and types as Second Life's (the guard holds the numbers).
    /// </summary>
    [TestFixture]
    public class LslParcelDetailsTests : LslGapFixture
    {
        private LandData m_data;

        [SetUp]
        public void ParcelSetUp()
        {
            m_data = new LandData
            {
                GlobalID = UUID.Random(), OwnerID = UUID.Random(), Name = "Home", Area = 4096, Flags = 0x0100_8123u,
                UserLocation = new Vector3(10f, 20f, 30f), UserLookAt = new Vector3(0f, 1f, 0f), LandingType = 1,
                SimwidePrims = 321,
            };
            ILandObject parcel = Substitute.For<ILandObject>();
            parcel.landData.Returns(m_data);
            parcel.getSimulatorMaxPrimCount(Arg.Any<ILandObject>()).Returns(7500);
            ILandChannel land = Substitute.For<ILandChannel>();
            land.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(parcel);
            land.GetLandObject(Arg.Any<int>(), Arg.Any<int>()).Returns(parcel);
            World.LandChannel = land;
        }

        private object[] Details(string constants)
        {
            Interpreter run = Run("list r; default { state_entry() { r = llGetParcelDetails(<10., 10., 20.>, [" + constants + "]); } }");
            return ((LSLList)run.ScriptState.Globals[0]).Data;
        }

        [Test]
        public void TheFlagsAreTheParcelFlagsLlGetParcelFlagsAnswers()
        {
            Assert.That(Details("PARCEL_DETAILS_FLAGS"), Is.EqualTo(new object[] { 0x0100_8123 }));
        }

        [Test]
        public void TheLandingPointAndItsLookAtAreVectors()
        {
            object[] answer = Details("PARCEL_DETAILS_LANDING_POINT, PARCEL_DETAILS_LANDING_LOOKAT");

            Assert.That(answer[0], Is.EqualTo(new Vector3(10, 20, 30)));
            Assert.That(answer[1], Is.EqualTo(new Vector3(0, 1, 0)));
        }

        [Test]
        public void ANoLandingPointAnswersTheZeroVector()
        {
            m_data.UserLocation = Vector3.Zero;
            m_data.UserLookAt = Vector3.Zero;

            Assert.That(Details("PARCEL_DETAILS_LANDING_POINT"), Is.EqualTo(new object[] { Vector3.Zero }));
        }

        [TestCase(0, 0, "TP_ROUTING_BLOCKED")]
        [TestCase(1, 1, "TP_ROUTING_LANDINGP")]
        [TestCase(2, 2, "TP_ROUTING_FREE")]
        public void TheRoutingIsTheParcelsLandingTypeAndTheConstantsNameIt(int landingType, int expected, string constant)
        {
            m_data.LandingType = (byte)landingType;

            Interpreter run = Run("list r; integer c; default { state_entry() { r = llGetParcelDetails(<10., 10., 20.>, [PARCEL_DETAILS_TP_ROUTING]); c = " + constant + "; } }");

            Assert.That(((LSLList)run.ScriptState.Globals[0]).Data, Is.EqualTo(new object[] { expected }));
            Assert.That(run.ScriptState.Globals[1], Is.EqualTo(expected), "the routing is the constant's number");
        }

        [TestCase(true, 1)]
        [TestCase(false, 0)]
        public void TheSeeAvatarsDetailIsTheParcelsSettingOfAvatarsOnOtherParcelsSeeingAndChattingWithThoseOnIt(bool seeAvs, int expected)
        {
            m_data.SeeAVs = seeAvs;

            Interpreter run = Run("list r; integer c; default { state_entry() { r = llGetParcelDetails(<10., 10., 20.>, [PARCEL_DETAILS_SEE_AVATARS]); c = PARCEL_DETAILS_SEE_AVATARS; } }");

            Assert.That(((LSLList)run.ScriptState.Globals[0]).Data, Is.EqualTo(new object[] { expected }));
            Assert.That(run.ScriptState.Globals[1], Is.EqualTo(6), "the constant's number");
        }

        [Test]
        public void TheSeeAvatarsDetailFollowsTheSettingWhenItChangesBetweenCalls()
        {
            m_data.SeeAVs = false;
            Assert.That(Details("PARCEL_DETAILS_SEE_AVATARS"), Is.EqualTo(new object[] { 0 }));

            m_data.SeeAVs = true;
            Assert.That(Details("PARCEL_DETAILS_SEE_AVATARS"), Is.EqualTo(new object[] { 1 }));
        }

        [Test]
        public void ThePrimCapacityAndUseAreTheOwnersAcrossTheRegion()
        {
            Assert.That(Details("PARCEL_DETAILS_PRIM_CAPACITY, PARCEL_DETAILS_PRIM_USED"), Is.EqualTo(new object[] { 7500, 321 }));
        }

        [Test]
        public void TheScriptDangerIsTheAnswerOfLlScriptDangerAtThatPlaceForTheCallingObject()
        {
            Interpreter both = Run("list r; integer d; default { state_entry() { r = llGetParcelDetails(<10., 10., 20.>, [PARCEL_DETAILS_SCRIPT_DANGER]); d = llScriptDanger(<10., 10., 20.>); } }");

            Assert.That(((LSLList)both.ScriptState.Globals[0]).Data, Is.EqualTo(new object[] { both.ScriptState.Globals[1] }));
        }

        [Test]
        public void TheNewConstantsAreSecondLifesNumbers()
        {
            Assert.That(ScriptBaseClass.PARCEL_DETAILS_FLAGS, Is.EqualTo(12));
            Assert.That(ScriptBaseClass.PARCEL_DETAILS_SCRIPT_DANGER, Is.EqualTo(13));
            Assert.That(ScriptBaseClass.PARCEL_DETAILS_TP_ROUTING, Is.EqualTo(11));
            Assert.That(ScriptBaseClass.PARCEL_DETAILS_PRIM_CAPACITY, Is.EqualTo(7));
            Assert.That(ScriptBaseClass.PARCEL_DETAILS_PRIM_USED, Is.EqualTo(8));
            Assert.That(ScriptBaseClass.PARCEL_DETAILS_LANDING_POINT, Is.EqualTo(9));
            Assert.That(ScriptBaseClass.PARCEL_DETAILS_LANDING_LOOKAT, Is.EqualTo(10));
            Assert.That(ScriptBaseClass.TP_ROUTING_BLOCKED, Is.EqualTo(0));
            Assert.That(ScriptBaseClass.TP_ROUTING_LANDINGP, Is.EqualTo(1));
            Assert.That(ScriptBaseClass.TP_ROUTING_FREE, Is.EqualTo(2));
        }
    }
}
