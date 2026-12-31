using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The privacy zone of an avatar and the one rule of ADR 0049 points 1 and 2: the zone is the global id of the parcel when that parcel has "Avatars on other parcels can see and chat with avatars on
    /// this parcel" off and the avatar is below the ground and 50 m, and the open zone otherwise; two avatars see each other exactly when their zones are equal. The land is the real land channel, the ground
    /// is flat at <see cref="PrivacyWorld.Ground"/> metres so the line is at <see cref="PrivacyWorld.Line"/>.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacyZoneTests
    {
        private PrivacyWorld m_world;

        [SetUp]
        public void SetUp()
        {
            m_world = new PrivacyWorld();
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private static readonly Vector3 West = new Vector3(60f, 128f, 30f);
        private static readonly Vector3 East = new Vector3(68f, 128f, 30f);

        // ---- the zone of a point (point 1)

        [Test]
        public void ARegionWithNoLandHasOnlyTheOpenZone()
        {
            Scene bare = SceneHelper.CreateFullScene(0, 1100, 1100);
            try
            {
                Assert.That(ParcelPrivacy.RecordAt(bare, new Vector3(60f, 128f, 30f)).Zone, Is.EqualTo(UUID.Zero));
            }
            finally
            {
                SceneHelper.TearDownScene(bare);
            }
        }

        [Test]
        public void AnOpenParcelIsTheOpenZoneAndAClosedOneBelowTheLineIsItsOwnGlobalId()
        {
            ILandObject closed = m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);

            Assert.That(ParcelPrivacy.RecordAt(m_world.Scene, East).Zone, Is.EqualTo(UUID.Zero), "the rest of the region is the open default parcel");
            Assert.That(ParcelPrivacy.RecordAt(m_world.Scene, West).Zone, Is.EqualTo(closed.landData.GlobalID));
        }

        [Test]
        public void TheLineIsTheGroundAndFiftyMetresAndAtItOrAboveItTheParcelHidesNoOne()
        {
            ILandObject closed = m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);

            Assert.That(ParcelPrivacy.RecordAt(m_world.Scene, West.WithZ(PrivacyWorld.Line - 0.1f)).Zone, Is.EqualTo(closed.landData.GlobalID), "just below");
            Assert.That(ParcelPrivacy.RecordAt(m_world.Scene, West.WithZ(PrivacyWorld.Line)).Zone, Is.EqualTo(UUID.Zero), "at the line");
            Assert.That(ParcelPrivacy.RecordAt(m_world.Scene, West.WithZ(PrivacyWorld.Line + 100f)).Zone, Is.EqualTo(UUID.Zero), "far above");
        }

        [Test]
        public void TheParcelOfAnAvatarAboveTheLineIsStillKnownForTheSoundRuleWithTheSettingsOfTheParcel()
        {
            UUID group = UUID.Random();
            ILandObject closed = m_world.MakeParcel(0, 0, 64, 256, seeAvs: false, anyAvSounds: false, groupAvSounds: true, group: group);

            PrivacyRecord above = ParcelPrivacy.RecordAt(m_world.Scene, West.WithZ(PrivacyWorld.Line + 10f));

            Assert.That(above.Zone, Is.EqualTo(UUID.Zero));
            Assert.That(above.Parcel, Is.EqualTo(closed.landData.GlobalID), "the sound options have no height line");
            Assert.That(new[] { above.AnyAVSounds, above.GroupAVSounds }, Is.EqualTo(new[] { false, true }));
            Assert.That(above.Group, Is.EqualTo(group));
        }

        [Test]
        public void AnOpenParcelHasNoZoneWhateverItsHeight()
        {
            Assert.That(ParcelPrivacy.RecordAt(m_world.Scene, East.WithZ(5f)).Zone, Is.EqualTo(UUID.Zero));
            Assert.That(ParcelPrivacy.RecordAt(m_world.Scene, East.WithZ(500f)).Zone, Is.EqualTo(UUID.Zero));
        }

        [TestCase(255.9f, 255.9f)]
        [TestCase(0f, 0f)]
        [TestCase(256.5f, 128f)]
        [TestCase(-3f, 128f)]
        [TestCase(128f, 259f)]
        public void APointOnTheEdgeOrJustOffTheRegionIsOnTheNearestParcel(float x, float y)
        {
            ILandObject closed = m_world.MakeParcel(0, 0, 256, 256, seeAvs: false);   // the whole region closed

            Assert.That(ParcelPrivacy.RecordAt(m_world.Scene, new Vector3(x, y, 30f)).Zone, Is.EqualTo(closed.landData.GlobalID));
        }

        [Test]
        public void TheLineIsMeasuredFromTheGroundUnderTheAvatarSoARisingGroundMovesIt()
        {
            ILandObject parcel = m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            Assert.That(ParcelPrivacy.ZoneOf(parcel, 100f, 21f), Is.EqualTo(UUID.Zero), "79 m over a ground at 21: above the line");
            Assert.That(ParcelPrivacy.ZoneOf(parcel, 100f, 60f), Is.EqualTo(parcel.landData.GlobalID), "40 m over a ground at 60: below it");
            Assert.That(ParcelPrivacy.ZoneOf(parcel, 110f, 60f), Is.EqualTo(UUID.Zero), "at 50 m over it");
        }

        [Test]
        public void AnAvatarWhoseGroundRisesUnderItIsBelowTheLineAtTheNextLook()
        {
            ILandObject closed = m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar avatar = m_world.AddAvatar(West.WithZ(PrivacyWorld.Line + 5f));
            Assert.That(avatar.Presence.Privacy.Zone, Is.EqualTo(UUID.Zero), "above the line of the flat ground");

            double[,] hill = new double[256, 256];
            for (int i = 0; i < 256; i++)
                for (int j = 0; j < 256; j++)
                    hill[i, j] = PrivacyWorld.Ground + 30f;
            m_world.Scene.Heightmap = new TerrainChannel(hill);
            avatar.Presence.RefreshPrivacy();

            Assert.That(avatar.Presence.Privacy.Zone, Is.EqualTo(closed.landData.GlobalID), "the line rose with the ground");
        }

        [Test]
        public void ThePureFunctionKnowsNoParcelAsOpen()
        {
            Assert.That(ParcelPrivacy.ZoneOf(null, 30f, 21f), Is.EqualTo(UUID.Zero));
            Assert.That(ParcelPrivacy.RecordOf(null, 30f, 21f), Is.SameAs(PrivacyRecord.Open));
        }

        // ---- two avatars (point 1: one comparison)

        [Test]
        public void TwoAvatarsOnOpenLandSeeEachOther()
        {
            PrivacyWorld.Avatar a = m_world.AddAvatar(East), b = m_world.AddAvatar(East + new Vector3(3f, 0f, 0f));

            Assert.That(ParcelPrivacy.MaySee(a.Presence, b.Presence), Is.True);
            Assert.That(ParcelPrivacy.MaySee(b.Presence, a.Presence), Is.True);
        }

        [Test]
        public void TwoAvatarsOnTheSameClosedParcelBelowTheLineSeeEachOther()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar a = m_world.AddAvatar(West), b = m_world.AddAvatar(West + new Vector3(-5f, 0f, 0f));

            Assert.That(ParcelPrivacy.MaySee(a.Presence, b.Presence), Is.True);
            Assert.That(ParcelPrivacy.MaySee(b.Presence, a.Presence), Is.True);
        }

        [Test]
        public void AnAvatarOnAClosedParcelAndOneAnywhereElseDoNotSeeEachOtherInEitherDirection()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar inside = m_world.AddAvatar(West), outside = m_world.AddAvatar(East);

            Assert.That(ParcelPrivacy.MaySee(inside.Presence, outside.Presence), Is.False);
            Assert.That(ParcelPrivacy.MaySee(outside.Presence, inside.Presence), Is.False);
        }

        [Test]
        public void TwoClosedParcelsDoNotSeeEachOther()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            m_world.MakeParcel(64, 0, 128, 256, seeAvs: false);
            PrivacyWorld.Avatar one = m_world.AddAvatar(new Vector3(60f, 128f, 30f)), two = m_world.AddAvatar(new Vector3(70f, 128f, 30f));

            Assert.That(ParcelPrivacy.MaySee(one.Presence, two.Presence), Is.False);
            Assert.That(ParcelPrivacy.MaySee(two.Presence, one.Presence), Is.False);
        }

        [Test]
        public void AboveTheLineOfAClosedParcelAnAvatarSeesTheOthersAndTheOthersSeeIt()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar skybox = m_world.AddAvatar(West.WithZ(PrivacyWorld.Line + 20f)), outside = m_world.AddAvatar(East);

            Assert.That(ParcelPrivacy.MaySee(skybox.Presence, outside.Presence), Is.True);
            Assert.That(ParcelPrivacy.MaySee(outside.Presence, skybox.Presence), Is.True);
        }

        [Test]
        public void OnOneClosedParcelAnAvatarAboveTheLineAndOneBelowItDoNotSeeEachOther()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar skybox = m_world.AddAvatar(West.WithZ(PrivacyWorld.Line + 20f)), ground = m_world.AddAvatar(West);

            Assert.That(ParcelPrivacy.MaySee(skybox.Presence, ground.Presence), Is.False, "the forum's report: a skybox and the ground of one closed parcel");
            Assert.That(ParcelPrivacy.MaySee(ground.Presence, skybox.Presence), Is.False);
        }

        [Test]
        public void AnAvatarAlwaysSeesItself()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar inside = m_world.AddAvatar(West);

            Assert.That(ParcelPrivacy.MaySee(inside.Presence, inside.Presence), Is.True);
        }

        [Test]
        public void TheRuleOnTwoZonesIsEquality()
        {
            UUID closed = UUID.Random(), other = UUID.Random();

            Assert.That(ParcelPrivacy.MaySee(UUID.Zero, UUID.Zero), Is.True);
            Assert.That(ParcelPrivacy.MaySee(closed, closed), Is.True);
            Assert.That(ParcelPrivacy.MaySee(closed, UUID.Zero), Is.False);
            Assert.That(ParcelPrivacy.MaySee(UUID.Zero, closed), Is.False);
            Assert.That(ParcelPrivacy.MaySee(closed, other), Is.False);
        }

        // ---- a child agent (point 1, "a child agent's zone")

        [Test]
        public void AChildAgentWithNoReportedZoneIsInTheOpenZone()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar child = m_world.AddChildAgent(), inside = m_world.AddAvatar(West), outside = m_world.AddAvatar(East);

            Assert.That(child.Presence.Privacy.Zone, Is.EqualTo(UUID.Zero));
            Assert.That(ParcelPrivacy.MaySee(child.Presence, outside.Presence), Is.True, "an open avatar is seen from next door");
            Assert.That(ParcelPrivacy.MaySee(child.Presence, inside.Presence), Is.False, "a closed parcel's avatar is not (this needs nothing from the neighbour)");
        }

        [Test]
        public void AChildAgentWhoseRootIsOnAClosedParcelOfAnotherRegionSeesNoneOfThisRegionsAvatars()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar child = m_world.AddChildAgent(), inside = m_world.AddAvatar(West), outside = m_world.AddAvatar(East);

            child.Presence.ReportPrivacy(new PrivacyRecord(UUID.Random(), UUID.Random(), true, true, UUID.Zero));

            Assert.That(ParcelPrivacy.MaySee(child.Presence, outside.Presence), Is.False);
            Assert.That(ParcelPrivacy.MaySee(child.Presence, inside.Presence), Is.False);
            Assert.That(ParcelPrivacy.MaySee(outside.Presence, child.Presence), Is.False, "and the reverse");
        }

        [Test]
        public void ADroppedReportMakesTheChildAgentOpenAgain()
        {
            PrivacyWorld.Avatar child = m_world.AddChildAgent();
            child.Presence.ReportPrivacy(new PrivacyRecord(UUID.Random(), UUID.Random(), true, true, UUID.Zero));
            child.Presence.ReportPrivacy(null);

            Assert.That(child.Presence.Privacy.Zone, Is.EqualTo(UUID.Zero));
        }

        // ---- the record is kept and replaced whole (point 1, "where an avatar's zone is kept"; when it is computed)

        [Test]
        public void WalkingAcrossTheEdgeOfAClosedParcelChangesTheZoneAtTheNextLook()
        {
            ILandObject closed = m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar walker = m_world.AddAvatar(East);
            Assert.That(walker.Presence.Privacy.Zone, Is.EqualTo(UUID.Zero));

            m_world.MoveTo(walker, West);
            Assert.That(walker.Presence.Privacy.Zone, Is.EqualTo(closed.landData.GlobalID));

            m_world.MoveTo(walker, East);
            Assert.That(walker.Presence.Privacy.Zone, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void CrossingTheLineInAFlightChangesTheZone()
        {
            ILandObject closed = m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar flyer = m_world.AddAvatar(West);

            m_world.MoveTo(flyer, West.WithZ(PrivacyWorld.Line + 1f));
            Assert.That(flyer.Presence.Privacy.Zone, Is.EqualTo(UUID.Zero));

            m_world.MoveTo(flyer, West.WithZ(PrivacyWorld.Line - 1f));
            Assert.That(flyer.Presence.Privacy.Zone, Is.EqualTo(closed.landData.GlobalID));
        }

        [Test]
        public void TheLandHolderToggingTheOptionChangesEveryRootsZoneAtItsNextLook()
        {
            ILandObject closed = m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar inside = m_world.AddAvatar(West);
            Assert.That(inside.Presence.Privacy.Zone, Is.EqualTo(closed.landData.GlobalID));

            m_world.SetSeeAvs(60f, 128f, true);
            Assert.That(inside.Presence.RefreshPrivacy().Zone, Is.EqualTo(UUID.Zero), "the option on again: no zone");

            m_world.SetSeeAvs(60f, 128f, false);
            Assert.That(inside.Presence.RefreshPrivacy().Zone, Is.EqualTo(closed.landData.GlobalID));
        }

        [Test]
        public void ASubdivisionOrAJoinIsSeenAtTheNextLook()
        {
            ILandObject whole = m_world.MakeParcel(0, 0, 128, 256, seeAvs: false);
            PrivacyWorld.Avatar avatar = m_world.AddAvatar(new Vector3(100f, 128f, 30f));
            Assert.That(avatar.Presence.Privacy.Zone, Is.EqualTo(whole.landData.GlobalID));

            ILandObject carved = m_world.MakeParcel(96, 0, 128, 256, seeAvs: true);   // a parcel cut out of its east edge, open
            Assert.That(avatar.Presence.RefreshPrivacy().Zone, Is.EqualTo(UUID.Zero), "the cell is now on the open parcel");
            Assert.That(carved.landData.GlobalID, Is.Not.EqualTo(UUID.Zero));
        }

        [Test]
        public void ARecordThatDidNotChangeIsTheSameReferenceAndCostsNoLandLookup()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar avatar = m_world.AddAvatar(West);
            PrivacyRecord first = avatar.Presence.RefreshPrivacy();

            ILandChannel real = m_world.Scene.LandChannel;
            int lookups = 0;
            ILandChannel counting = Substitute.For<ILandChannel>();
            counting.GetLandObject(Arg.Any<float>(), Arg.Any<float>()).Returns(call => { lookups++; return real.GetLandObject(call.ArgAt<float>(0), call.ArgAt<float>(1)); });
            counting.GetNearestLandObjectInRegion(Arg.Any<float>(), Arg.Any<float>()).Returns(call => { lookups++; return real.GetNearestLandObjectInRegion(call.ArgAt<float>(0), call.ArgAt<float>(1)); });

            int looked = 0;
            for (int i = 0; i < 100; i++)
            {
                avatar.Presence.AbsolutePosition = West + new Vector3(0.01f * (i % 10), 0.01f, 0f);   // inside one 4 m cell (the position's own set looks the land up too: it is not counted)
                m_world.Scene.LandChannel = counting;
                int before = lookups;
                PrivacyRecord again = avatar.Presence.RefreshPrivacy();
                looked += lookups - before;
                m_world.Scene.LandChannel = real;
                Assert.That(again, Is.SameAs(first));
            }

            Assert.That(looked, Is.EqualTo(0), "the full lookup is made only when the cell, the side of the line or the land changed");
        }

        [Test]
        public void ACellChangeIsOneLookupAndANewRecord()
        {
            m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            PrivacyWorld.Avatar avatar = m_world.AddAvatar(West);
            PrivacyRecord first = avatar.Presence.RefreshPrivacy();

            avatar.Presence.AbsolutePosition = West + new Vector3(-8f, 0f, 0f);
            PrivacyRecord second = avatar.Presence.RefreshPrivacy();

            Assert.That(second, Is.Not.SameAs(first), "replaced whole");
            Assert.That(second.Zone, Is.EqualTo(first.Zone));
        }

        [Test]
        public void ASeatedAvatarsZoneIsItsSeatsPosition()
        {
            ILandObject closed = m_world.MakeParcel(0, 0, 64, 256, seeAvs: false);
            SceneObjectPart seat = SceneUtil.RandomSOP("seat", 4242);
            seat.Shape.PCode = (byte)PCode.Prim;
            seat.GroupPosition = West;
            SceneObjectGroup vehicle = new SceneObjectGroup(seat);
            m_world.Scene.AddNewSceneObject(vehicle, false);
            PrivacyWorld.Avatar rider = m_world.AddAvatar(East);
            Assert.That(rider.Presence.Privacy.Zone, Is.EqualTo(UUID.Zero));

            rider.Presence.SetAgentPositionInfo(false, new Vector3(0f, 0f, 0.5f), seat, seat.GetWorldPosition());
            rider.Presence.RefreshPrivacy();

            Assert.That(rider.Presence.Privacy.Zone, Is.EqualTo(closed.landData.GlobalID), "the rider is where its seat is");
        }
    }
}
