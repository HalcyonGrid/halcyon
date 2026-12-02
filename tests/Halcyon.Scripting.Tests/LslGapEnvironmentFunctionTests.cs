using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// <c>llGetDayLength</c>, <c>llGetDayOffset</c>, <c>llGetRegionDayLength</c>, <c>llGetRegionDayOffset</c>, <c>llGetRegionTimeOfDay</c>, <c>llGetSunRotation</c>, <c>llGetRegionSunRotation</c>,
    /// <c>llGetMoonRotation</c> and <c>llGetRegionMoonRotation</c> (the LSL gap check, docs/lsl-coverage.md): the day cycle of the region and of the parcel the script is over, through the real
    /// compiler and VM, against the real extended environment module. The model is <c>llGetEnvironment</c>, which reads the same day.
    /// </summary>
    [TestFixture]
    public class LslGapEnvironmentFunctionTests : LslGapFixture
    {
        private ExtEnvironmentModule module;
        private ILandObject parcel;
        private readonly UUID parcelOwner = UUID.Random();

        [SetUp]
        public void SetUpEnvironment()
        {
            var land = new LandData { GlobalID = UUID.Random(), OwnerID = parcelOwner, LocalID = 3 };
            parcel = Substitute.For<ILandObject>();
            parcel.landData.Returns(land);
            ILandChannel channel = Substitute.For<ILandChannel>();
            channel.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns((ILandObject)null);
            channel.GetLandObject(128f, 128f).Returns(parcel);
            channel.GetLandObject(3).Returns(parcel);
            channel.AllParcels().Returns(new List<ILandObject> { parcel });
            World.LandChannel = channel;

            module = new ExtEnvironmentModule();
            module.Initialize(new Halcyon.Configuration.ConfigSource());
            module.AddRegion(World);
        }

        private SceneObjectPart HostAt(float x, float y, float z)
        {
            SceneObjectPart host = Host();
            host.GroupPosition = new Vector3(x, y, z);
            return host;
        }

        /// <summary>The parcel gets a day of its own: a length, an offset and the default day cycle.</summary>
        private void GiveTheParcelADay(int length, int offset)
        {
            var environment = new OSDMap { ["day_length"] = length, ["day_offset"] = offset, ["day_cycle"] = DefaultEnvironments.DefaultDayCycle() };
            string body = OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = environment });
            EnvironmentState state = (EnvironmentState)typeof(ExtEnvironmentModule).GetField("m_state", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(module);
            ExtEnvironmentCaps caps = new ExtEnvironmentCaps(World, state, module, parcelOwner);
            Assert.That(caps.Set(new NameValueCollection { ["parcelid"] = "3" }, body).Status, Is.EqualTo(200));
        }

        private object[] Results(SceneObjectPart host, string source)
        {
            return Run(host, source).ScriptState.Globals;
        }

        private static double Angle(Quaternion a, Quaternion b)
        {
            double dot = Math.Abs(a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W) / (Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z + a.W * a.W) * Math.Sqrt(b.X * b.X + b.Y * b.Y + b.Z * b.Z + b.W * b.W));
            return 2 * Math.Acos(Math.Min(1.0, dot));
        }

        // ---- signatures

        [Test]
        public void TheCallsCompileWithTheirSignaturesAndRunWithNoDelay()
        {
            Assert.That(Compiles("default { state_entry() { integer a = llGetDayLength(); integer b = llGetDayOffset(); integer c = llGetRegionDayLength(); integer d = llGetRegionDayOffset(); float e = llGetRegionTimeOfDay(); rotation f = llGetSunRotation(); rotation g = llGetRegionSunRotation(); rotation h = llGetMoonRotation(); rotation i = llGetRegionMoonRotation(); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { float a = llGetDayLength(); string b = llGetRegionDayOffset(); } }"), Is.False, "the day functions return integers");
            Assert.That(Compiles("default { state_entry() { integer e = llGetRegionTimeOfDay(); } }"), Is.False, "the time of day is a float");
            Assert.That(Compiles("default { state_entry() { vector f = llGetSunRotation(); } }"), Is.False, "the sun rotation is a rotation");
            Assert.That(Compiles("default { state_entry() { llGetDayLength(1); } }"), Is.False, "no arguments");

            Run(HostAt(128, 128, 30), "default { state_entry() { llGetDayLength(); llGetDayOffset(); llGetRegionDayLength(); llGetRegionDayOffset(); llGetRegionTimeOfDay(); llGetSunRotation(); llGetRegionSunRotation(); llGetMoonRotation(); llGetRegionMoonRotation(); } }");
            Assert.That(Delays, Is.Empty, "the wiki lists no forced delay");
            Assert.That(Say.Debug, Is.Empty);
        }

        // ---- the region's day

        [Test]
        public void TheRegionsDayLengthAndOffsetAreTheOnesLlGetEnvironmentReads()
        {
            object[] g = Results(HostAt(128, 128, 30), "integer a; integer b; list c; default { state_entry() { a = llGetRegionDayLength(); b = llGetRegionDayOffset(); c = llGetEnvironment(<-1, -1, 0>, [ENVIRONMENT_DAYINFO]); } }");
            Assert.That(g[0], Is.EqualTo(14400), "the default day is four hours");
            Assert.That(g[1], Is.EqualTo(57600));
            Assert.That(((LSLList)g[2]).Data[0], Is.EqualTo(g[0]));
            Assert.That(((LSLList)g[2]).Data[1], Is.EqualTo(g[1]));
        }

        /// <summary>Says when the region started (epoch seconds), so that the region's uptime is a number the test chooses.</summary>
        private void TheRegionStartedAt(long epochSeconds)
        {
            typeof(Scene).GetField("m_regionStartTime", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(World, (int)epochSeconds);
        }

        /// <summary>The time of day with a fake clock: the region has been up <paramref name="uptime"/> seconds and the day (four hours, offset a whole number of days) is <paramref name="into"/> seconds in.</summary>
        private float TimeOfDay(int uptime, int into, bool fixedSun)
        {
            const int day = 14400;
            long now = 1_700_000_000L - 1_700_000_000L % day + 5 * day + into;   // a moment that is `into` seconds into a day (the offset is 4 days)
            TheRegionStartedAt(now - uptime);
            World.RegionInfo.RegionSettings.FixedSun = fixedSun;
            LSLSystemAPI api = ApiFor(HostAt(128, 128, 30));
            DateTime clock = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(now);
            api.UtcNow = () => clock;
            return api.llGetRegionTimeOfDay();
        }

        [Test]
        public void TheRegionsTimeOfDayIsTheSmallerOfTheSecondsIntoTheDayAndTheRegionsUptime()
        {
            Assert.That(TimeOfDay(600, 10800, false), Is.EqualTo(600f).Within(1f), "up ten minutes, three hours into the day: the uptime");
            Assert.That(TimeOfDay(36000, 3600, false), Is.EqualTo(3600f).Within(1f), "up ten hours, an hour into the day: the day's seconds");
            Assert.That(TimeOfDay(14400, 14399, false), Is.EqualTo(14399f).Within(1f), "up a day and not yet into the next: the smaller of two close numbers");
        }

        [Test]
        public void ARegionWithAFixedSunGetsItsUptime()
        {
            Assert.That(TimeOfDay(20000, 3600, true), Is.EqualTo(20000f).Within(1f), "up longer than the day is long: the uptime, not the smaller number");
            Assert.That(TimeOfDay(600, 10800, true), Is.EqualTo(600f).Within(1f));
        }

        [Test]
        public void TheRegionsTimeOfDayIsSecondsIntoTheDayAndFollowsLlGetEnvironment()
        {
            TheRegionStartedAt(1_000_000_000);   // up for years: the day's seconds are the smaller
            object[] g = Results(HostAt(128, 128, 30), "float a; list c; default { state_entry() { a = llGetRegionTimeOfDay(); c = llGetEnvironment(<-1, -1, 0>, [ENVIRONMENT_DAYINFO]); } }");
            float t = (float)g[0];
            float info = (float)((LSLList)g[1]).Data[2];
            Assert.That(t, Is.InRange(0f, 14400f));
            double apart = Math.Abs(t - info);
            Assert.That(Math.Min(apart, 14400 - apart), Is.LessThan(5.0), "the two reads are moments apart");
        }

        [Test]
        public void TheRegionsDayDoesNotDependOnWhereTheScriptIs()
        {
            object[] g = Results(HostAt(300, 300, 30), "integer a; integer b; float c; default { state_entry() { a = llGetRegionDayLength(); b = llGetRegionDayOffset(); c = llGetRegionTimeOfDay(); } }");
            Assert.That(g[0], Is.EqualTo(14400));
            Assert.That(g[1], Is.EqualTo(57600));
            Assert.That((float)g[2], Is.InRange(0f, 14400f));
        }

        // ---- the parcel's day

        [Test]
        public void AParcelWithNoDayOfItsOwnHasTheRegionsDay()
        {
            object[] g = Results(HostAt(128, 128, 30), "integer a; integer b; default { state_entry() { a = llGetDayLength(); b = llGetDayOffset(); } }");
            Assert.That(g[0], Is.EqualTo(14400));
            Assert.That(g[1], Is.EqualTo(57600));
        }

        [Test]
        public void AParcelWithADayOfItsOwnHasItsLengthAndOffsetWhileTheRegionKeepsItsOwn()
        {
            GiveTheParcelADay(20000, 7200);
            object[] g = Results(HostAt(128, 128, 30), "integer a; integer b; integer c; integer d; default { state_entry() { a = llGetDayLength(); b = llGetDayOffset(); c = llGetRegionDayLength(); d = llGetRegionDayOffset(); } }");
            Assert.That(g[0], Is.EqualTo(20000));
            Assert.That(g[1], Is.EqualTo(7200));
            Assert.That(g[2], Is.EqualTo(14400));
            Assert.That(g[3], Is.EqualTo(57600));
        }

        [Test]
        public void AScriptOverNoParcelGetsZeroForTheParcelsDayAndNoError()
        {
            object[] g = Results(HostAt(300, 300, 30), "integer a; integer b; default { state_entry() { a = llGetDayLength(); b = llGetDayOffset(); } }");
            Assert.That(g[0], Is.EqualTo(0));
            Assert.That(g[1], Is.EqualTo(0));
            Assert.That(Say.Debug, Is.Empty);
        }

        // ---- sun and moon rotations

        [Test]
        public void TheRegionsSunAndMoonRotationsAreThoseOfTheRegionsSky()
        {
            object[] g = Results(HostAt(128, 128, 30), "rotation a; rotation b; list c; list d; default { state_entry() { a = llGetRegionSunRotation(); b = llGetRegionMoonRotation(); c = llGetEnvironment(<-1, -1, 30>, [SKY_SUN]); d = llGetEnvironment(<-1, -1, 30>, [SKY_MOON]); } }");
            Assert.That(Angle((Quaternion)g[0], (Quaternion)((LSLList)g[2]).Data[0]), Is.LessThan(0.01));
            Assert.That(Angle((Quaternion)g[1], (Quaternion)((LSLList)g[3]).Data[0]), Is.LessThan(0.01));
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AParcelWithNoEnvironmentOfItsOwnHasTheRegionsSunAndMoon()
        {
            object[] g = Results(HostAt(128, 128, 30), "rotation a; rotation b; rotation c; rotation d; default { state_entry() { a = llGetSunRotation(); b = llGetRegionSunRotation(); c = llGetMoonRotation(); d = llGetRegionMoonRotation(); } }");
            Assert.That(Angle((Quaternion)g[0], (Quaternion)g[1]), Is.LessThan(0.01));
            Assert.That(Angle((Quaternion)g[2], (Quaternion)g[3]), Is.LessThan(0.01));
        }

        [Test]
        public void AParcelsSunAndMoonAreThoseOfItsOwnDayAndTheRegionsAreNot()
        {
            GiveTheParcelADay(14400, 7200);   // half a day away from the region's (57600 is a whole number of days)
            object[] g = Results(HostAt(128, 128, 30), "rotation a; rotation b; list c; rotation d; rotation e; list f; default { state_entry() { a = llGetSunRotation(); b = llGetRegionSunRotation(); c = llGetEnvironment(<128, 128, 30>, [SKY_SUN]); d = llGetMoonRotation(); e = llGetRegionMoonRotation(); f = llGetEnvironment(<128, 128, 30>, [SKY_MOON]); } }");
            Assert.That(Angle((Quaternion)g[0], (Quaternion)((LSLList)g[2]).Data[0]), Is.LessThan(0.01), "the parcel's sun is what llGetEnvironment reads at the parcel");
            Assert.That(Angle((Quaternion)g[3], (Quaternion)((LSLList)g[5]).Data[0]), Is.LessThan(0.01));
            Assert.That(Angle((Quaternion)g[0], (Quaternion)g[1]), Is.GreaterThan(1.0), "half a day apart, the sun is on the other side of the sky");
            Assert.That(Angle((Quaternion)g[3], (Quaternion)g[4]), Is.GreaterThan(1.0));
        }

        [Test]
        public void AScriptOverNoParcelGetsTheZeroRotationForTheParcelsSunAndMoon()
        {
            object[] g = Results(HostAt(300, 300, 30), "rotation a; rotation b; default { state_entry() { a = llGetSunRotation(); b = llGetMoonRotation(); } }");
            Assert.That((Quaternion)g[0], Is.EqualTo(Quaternion.Identity));
            Assert.That((Quaternion)g[1], Is.EqualTo(Quaternion.Identity));
            Assert.That(Say.Debug, Is.Empty);
        }

        // ---- sun and moon directions (brief 67 item 6)

        private static void AssertVector(Vector3 actual, float x, float y, float z, string what)
        {
            Assert.That(actual.X, Is.EqualTo(x).Within(1e-4f), what + " x");
            Assert.That(actual.Y, Is.EqualTo(y).Within(1e-4f), what + " y");
            Assert.That(actual.Z, Is.EqualTo(z).Within(1e-4f), what + " z");
        }

        [Test]
        public void TheDirectionCallsCompileWithTheirSignaturesAndRunWithNoDelay()
        {
            Assert.That(Compiles("default { state_entry() { vector a = llGetSunDirection(); vector b = llGetRegionSunDirection(); vector c = llGetMoonDirection(); vector d = llGetRegionMoonDirection(); } }"), Is.True);
            Assert.That(Compiles("default { state_entry() { rotation a = llGetMoonDirection(); } }"), Is.False, "a direction is a vector");
            Assert.That(Compiles("default { state_entry() { llGetRegionMoonDirection(1); } }"), Is.False, "no arguments");

            Run(HostAt(128, 128, 30), "default { state_entry() { llGetSunDirection(); llGetRegionSunDirection(); llGetMoonDirection(); llGetRegionMoonDirection(); } }");
            Assert.That(Delays, Is.Empty);
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void TheForwardAxisOfTheRotationsSecondLifeAnsweredIsTheDirectionItAnswered()
        {
            // Second Life (beta grid, 63-lsl-gap cases sunrotation, moonrotation, sundirection and moon-rot-axes): the sun's rotation <0, 0.57490, 0, 0.81823> has the forward (+X) axis
            // <0.33899, 0, -0.94079>, which is what llGetSunDirection returned; the moon's rotation <0, -0.81823, 0, 0.57490> has the forward axis <-0.33899, 0, 0.94079>.
            AssertVector(LSLSystemAPI.ForwardOf(new Quaternion(0f, 0.57490f, 0f, 0.81823f)), 0.33899f, 0f, -0.94079f, "the sun");
            AssertVector(LSLSystemAPI.ForwardOf(new Quaternion(0f, -0.81823f, 0f, 0.57490f)), -0.33899f, 0f, 0.94079f, "the moon");
            AssertVector(LSLSystemAPI.ForwardOf(Quaternion.Identity), 1f, 0f, 0f, "no rotation");
        }

        [Test]
        public void TheSunAndMoonDirectionsAreTheForwardAxisOfTheirRotationsForTheParcelAndTheRegion()
        {
            object[] g = Results(HostAt(128, 128, 30), @"
vector a; vector b; vector c; vector d; rotation e; rotation f; rotation g; rotation h;
default { state_entry() {
    a = llGetSunDirection(); b = llGetRegionSunDirection(); c = llGetMoonDirection(); d = llGetRegionMoonDirection();
    e = llGetSunRotation(); f = llGetRegionSunRotation(); g = llGetMoonRotation(); h = llGetRegionMoonRotation(); } }");
            for (int i = 0; i < 4; i++)
            {
                Vector3 forward = Vector3.UnitX * (Quaternion)g[4 + i];
                AssertVector((Vector3)g[i], forward.X, forward.Y, forward.Z, "direction " + i);
                Assert.That(((Vector3)g[i]).Length(), Is.EqualTo(1f).Within(1e-3f), "a direction is a unit vector");
            }
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void AParcelWithADayOfItsOwnHasItsOwnSunDirectionAndTheRegionsIsNot()
        {
            GiveTheParcelADay(14400, 7200);   // half a day away from the region's
            object[] g = Results(HostAt(128, 128, 30), "vector a; vector b; default { state_entry() { a = llGetSunDirection(); b = llGetRegionSunDirection(); } }");
            Assert.That(Vector3.Distance((Vector3)g[0], (Vector3)g[1]), Is.GreaterThan(1.0f), "half a day apart, the sun is on another side of the sky");
        }

        [Test]
        public void AScriptOverNoParcelOrInARegionWithNoModuleGetsTheForwardAxisOfTheZeroRotation()
        {
            object[] g = Results(HostAt(300, 300, 30), "vector a; vector b; vector c; default { state_entry() { a = llGetSunDirection(); b = llGetMoonDirection(); c = llGetRegionSunDirection(); } }");
            AssertVector((Vector3)g[0], 1f, 0f, 0f, "over no parcel, the sun");
            AssertVector((Vector3)g[1], 1f, 0f, 0f, "over no parcel, the moon");
            Assert.That(((Vector3)g[2]).Length(), Is.EqualTo(1f).Within(1e-3f), "the region's does not need a parcel");
            Assert.That(Say.Debug, Is.Empty);

            World.UnregisterModuleInterface<IExtEnvironment>(module);
            object[] h = Results(HostAt(128, 128, 30), "vector a; vector b; default { state_entry() { a = llGetRegionSunDirection(); b = llGetRegionMoonDirection(); } }");
            AssertVector((Vector3)h[0], 1f, 0f, 0f, "no module, the sun");
            AssertVector((Vector3)h[1], 1f, 0f, 0f, "no module, the moon");
            Assert.That(Say.Debug, Is.Empty);
        }

        [Test]
        public void ARegionWithNoEnvironmentModuleGivesZeroAndTheZeroRotationAndNoError()
        {
            World.UnregisterModuleInterface<IExtEnvironment>(module);
            object[] g = Results(HostAt(128, 128, 30), "integer a; integer b; float c; rotation d; rotation e; default { state_entry() { a = llGetRegionDayLength(); b = llGetDayOffset(); c = llGetRegionTimeOfDay(); d = llGetSunRotation(); e = llGetRegionMoonRotation(); } }");
            Assert.That(g[0], Is.EqualTo(0));
            Assert.That(g[1], Is.EqualTo(0));
            Assert.That(g[2], Is.EqualTo(0f));
            Assert.That((Quaternion)g[3], Is.EqualTo(Quaternion.Identity));
            Assert.That((Quaternion)g[4], Is.EqualTo(Quaternion.Identity));
            Assert.That(Say.Debug, Is.Empty);
        }
    }
}
