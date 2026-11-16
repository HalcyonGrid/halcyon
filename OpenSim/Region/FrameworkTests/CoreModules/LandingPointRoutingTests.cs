using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.CoreModules.World.Land;
using LandingType = OpenSim.Region.Framework.Scenes.LandingType;

namespace OpenSim.Region.FrameworkTests.CoreModules
{
    /// <summary>
    /// Setting a parcel's landing point switches its teleport routing from Anywhere to Landing Point
    /// (HalcyonGrid/halcyon#70; owner decision 2026-11-13: a better experience than Second Life's, and the owner of the parcel
    /// can change it back).
    /// </summary>
    [TestFixture]
    public class LandingPointRoutingTests
    {
        private static readonly Vector3 None = Vector3.Zero;
        private static readonly Vector3 Here = new Vector3(40, 50, 22);
        private static readonly Vector3 There = new Vector3(60, 70, 22);

        [Test]
        public void SettingALandingPointOnAnAnywhereParcelSwitchesToLandingPoint()
        {
            Assert.That(LandObject.RoutingAfterUpdate(LandingType.Anywhere, None, LandingType.Anywhere, Here), Is.EqualTo(LandingType.LandingPoint));
        }

        [Test]
        public void MovingTheLandingPointOfAnAnywhereParcelSwitchesToLandingPoint()
        {
            Assert.That(LandObject.RoutingAfterUpdate(LandingType.Anywhere, Here, LandingType.Anywhere, There), Is.EqualTo(LandingType.LandingPoint));
        }

        [Test]
        public void TheOwnerChangingTheRoutingBackToAnywhereKeepsIt()
        {
            // The parcel is in Landing Point mode with a point; the owner picks Anywhere and the viewer resends the same point.
            Assert.That(LandObject.RoutingAfterUpdate(LandingType.LandingPoint, Here, LandingType.Anywhere, Here), Is.EqualTo(LandingType.Anywhere));
        }

        [Test]
        public void AnyOtherChangeToAParcelWithAnUnchangedLandingPointKeepsAnywhere()
        {
            // Every parcel edit resends the whole parcel, so an unchanged point is not a new landing point.
            Assert.That(LandObject.RoutingAfterUpdate(LandingType.Anywhere, Here, LandingType.Anywhere, Here), Is.EqualTo(LandingType.Anywhere));
            Assert.That(LandObject.RoutingAfterUpdate(LandingType.Anywhere, None, LandingType.Anywhere, None), Is.EqualTo(LandingType.Anywhere));
        }

        [Test]
        public void ClearingTheLandingPointKeepsTheRequestedRouting()
        {
            Assert.That(LandObject.RoutingAfterUpdate(LandingType.Anywhere, Here, LandingType.Anywhere, None), Is.EqualTo(LandingType.Anywhere));
        }

        [Test]
        public void ABlockedParcelStaysBlockedWhenItsLandingPointIsSet()
        {
            Assert.That(LandObject.RoutingAfterUpdate(LandingType.Blocked, None, LandingType.Blocked, Here), Is.EqualTo(LandingType.Blocked));
        }

        [Test]
        public void ARoutingTheOwnerChoseInTheSameUpdateIsKept()
        {
            Assert.That(LandObject.RoutingAfterUpdate(LandingType.Anywhere, None, LandingType.Blocked, Here), Is.EqualTo(LandingType.Blocked));
            Assert.That(LandObject.RoutingAfterUpdate(LandingType.Blocked, None, LandingType.Anywhere, Here), Is.EqualTo(LandingType.Anywhere));
            Assert.That(LandObject.RoutingAfterUpdate(LandingType.Anywhere, None, LandingType.LandingPoint, Here), Is.EqualTo(LandingType.LandingPoint));
        }
    }
}
