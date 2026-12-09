using System;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What a snapshot holds (ADR 0050 point 4, handoff brief 63d-c stage C2): the band of cells that faces one neighbour, as deep as the reach, each cell's parcel and highest ground, and the parcels, estate rules and
    /// lists the evaluation reads, and nothing else. A parcel that touches no band cell is not in it.
    /// </summary>
    [TestFixture]
    public class AccessSnapshotBandTests
    {
        private AccessCopyWorld m_world;
        private UUID m_west1, m_west2, m_south, m_middle, m_northEast, m_default;

        [SetUp]
        public void SetUp()
        {
            m_world = new AccessCopyWorld();
        }

        /// <summary>
        /// The whole west edge is two parcels, a strip on the south edge another, one in the middle, one at the north-east corner, and the rest of the region the default parcel. A later parcel takes the cells of
        /// an earlier one: the world's own first parcel (over the cells (0 to 1, 24 to 27)) is no longer on the land.
        /// </summary>
        private void Layout()
        {
            m_west1 = m_world.Parcel(0, 0, 8, 128).landData.OwnerID;
            m_west2 = m_world.Parcel(0, 128, 8, 256).landData.OwnerID;
            m_south = m_world.Parcel(100, 0, 140, 8).landData.OwnerID;
            m_middle = m_world.Parcel(100, 100, 140, 140).landData.OwnerID;
            m_northEast = m_world.Parcel(248, 248, 256, 256).landData.OwnerID;
            m_default = m_world.Scene.LandChannel.GetLandObject(200f, 200f).landData.OwnerID;
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private AccessSnapshot Snapshot(int facingX, int facingY, float reach = RideAlong.Reach)
        {
            return m_world.Scene.BuildAccessSnapshot(facingX, facingY, sequence: 1, reach: reach);
        }

        private static UUID[] Owners(AccessSnapshot snapshot)
        {
            return snapshot.Parcels.Select(p => p.Owner).ToArray();
        }

        // ---- the shape of the band

        [Test]
        public void TheReachIsFourMetresAndTheBandIsAsDeepAsTheReachInLandCells()
        {
            Assert.That(RideAlong.Reach, Is.EqualTo(4f));
            Assert.That(RideAlong.BandDepth(4f), Is.EqualTo(1));
            Assert.That(RideAlong.BandDepth(4.01f), Is.EqualTo(2));
            Assert.That(RideAlong.BandDepth(8f), Is.EqualTo(2));
            Assert.That(RideAlong.BandDepth(8.5f), Is.EqualTo(3));
            Assert.That(RideAlong.BandDepth(1f), Is.EqualTo(1), "a band is never empty");
            Assert.That(RideAlong.BandDepth(100000f), Is.EqualTo(64), "nor deeper than the region");
        }

        [TestCase(-1, 0, 0, 0, 1, 64, TestName = "AWestNeighbourGetsAStripOneCellDeepAlongTheWholeEdge")]
        [TestCase(1, 0, 63, 0, 1, 64, TestName = "AnEastNeighbourGetsTheEastStrip")]
        [TestCase(0, -1, 0, 0, 64, 1, TestName = "ASouthNeighbourGetsTheSouthStrip")]
        [TestCase(0, 1, 0, 63, 64, 1, TestName = "ANorthNeighbourGetsTheNorthStrip")]
        [TestCase(-1, -1, 0, 0, 1, 1, TestName = "ASouthWestNeighbourGetsTheCornerCell")]
        [TestCase(1, 1, 63, 63, 1, 1, TestName = "ANorthEastNeighbourGetsTheCornerCell")]
        [TestCase(1, -1, 63, 0, 1, 1, TestName = "ASouthEastNeighbourGetsTheCornerCell")]
        [TestCase(-1, 1, 0, 63, 1, 1, TestName = "ANorthWestNeighbourGetsTheCornerCell")]
        public void ASideNeighbourGetsAStripAndADiagonalOneTheCorner(int facingX, int facingY, int bandX, int bandY, int width, int height)
        {
            AccessSnapshot snapshot = Snapshot(facingX, facingY);

            Assert.That((snapshot.BandX, snapshot.BandY, snapshot.BandWidth, snapshot.BandHeight), Is.EqualTo((bandX, bandY, width, height)));
            Assert.That((snapshot.FacingX, snapshot.FacingY), Is.EqualTo((facingX, facingY)));
            Assert.That(snapshot.CellParcel, Has.Length.EqualTo(width * height));
            Assert.That(snapshot.CellGround, Has.Length.EqualTo(width * height));
        }

        [Test]
        public void TheDepthFollowsTheReach()
        {
            AccessSnapshot west = Snapshot(-1, 0, reach: 8f);
            AccessSnapshot east = Snapshot(1, 0, reach: 9f);
            AccessSnapshot corner = Snapshot(1, 1, reach: 8f);

            Assert.That((west.BandX, west.BandWidth, west.BandHeight), Is.EqualTo((0, 2, 64)));
            Assert.That((east.BandX, east.BandWidth, east.BandHeight), Is.EqualTo((61, 3, 64)), "a reach of 9 m is three cells");
            Assert.That((corner.BandX, corner.BandY, corner.BandWidth, corner.BandHeight), Is.EqualTo((62, 62, 2, 2)));
        }

        [Test]
        public void ANeighbourOfNoDirectionHasNoBand()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Snapshot(0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => Snapshot(2, 0));
        }

        // ---- which parcels are in it

        [Test]
        public void AParcelThatTouchesNoBandCellIsNotInTheSnapshot()
        {
            Layout();
            AccessSnapshot west = Snapshot(-1, 0);

            Assert.That(Owners(west), Is.EquivalentTo(new[] { m_west1, m_west2 }), "the two parcels on the west edge");
            Assert.That(Owners(west), Does.Not.Contain(m_middle));
            Assert.That(Owners(west), Does.Not.Contain(m_south));
            Assert.That(Owners(west), Does.Not.Contain(m_default));
        }

        [Test]
        public void ASideNeighbourGetsTheListsOfTheParcelsOnItsSideOfTheRegionAndNoOthers()
        {
            Layout();
            AccessSnapshot south = Snapshot(0, -1);
            AccessSnapshot north = Snapshot(0, 1);
            AccessSnapshot east = Snapshot(1, 0);

            Assert.That(Owners(south), Is.EquivalentTo(new[] { m_west1, m_south, m_default }), "the parcels over the cells along the south edge");
            Assert.That(Owners(north), Is.EquivalentTo(new[] { m_west2, m_default, m_northEast }));
            Assert.That(Owners(east), Is.EquivalentTo(new[] { m_default, m_northEast }));
        }

        [Test]
        public void ADiagonalNeighbourGetsTheParcelOfTheCornerCellOnly()
        {
            Layout();
            Assert.That(Owners(Snapshot(-1, -1)), Is.EqualTo(new[] { m_west1 }));
            Assert.That(Owners(Snapshot(1, 1)), Is.EqualTo(new[] { m_northEast }));
            Assert.That(Owners(Snapshot(1, -1)), Is.EqualTo(new[] { m_default }));
            Assert.That(Owners(Snapshot(-1, 1)), Is.EqualTo(new[] { m_west2 }));
        }

        [Test]
        public void ADeeperBandTakesTheParcelsOfTheDeeperCells()
        {
            Layout();
            m_world.Parcel(8, 0, 16, 40);   // the second cell row of the west strip, deeper than the first cell

            AccessSnapshot oneCell = Snapshot(-1, 0, reach: 4f);
            AccessSnapshot threeCells = Snapshot(-1, 0, reach: 12f);

            Assert.That(oneCell.Parcels, Has.Length.EqualTo(2));
            Assert.That(threeCells.Parcels, Has.Length.EqualTo(4), "the west strip's two parcels, the one at 8 to 16 m, and the default parcel past it");
        }

        [Test]
        public void EachCellNamesItsParcelAndAnAccessedCellOutsideTheBandNamesNone()
        {
            Layout();
            AccessSnapshot west = Snapshot(-1, 0);

            Assert.That(west.TryGetCell(0, 10, out AccessParcel low, out float _), Is.True);
            Assert.That(low.Owner, Is.EqualTo(m_west1));
            Assert.That(west.TryGetCell(0, 40, out AccessParcel high, out float _), Is.True);
            Assert.That(high.Owner, Is.EqualTo(m_west2));
            Assert.That(west.TryGetCell(1, 10, out _, out _), Is.False, "a cell past the band's depth");
            Assert.That(west.TryGetCell(-1, 10, out _, out _), Is.False);
            Assert.That(west.TryGetCell(0, 64, out _, out _), Is.False);
            Assert.That(west.TryGetCell(32, 32, out _, out _), Is.False, "the middle of the region");
        }

        // ---- the ground

        [Test]
        public void EachCellHoldsTheHighestGroundOfItsVerticesIncludingTheFarEdge()
        {
            m_world.Scene.Heightmap[1, 10] = 30.0;
            m_world.Scene.Heightmap[2, 9] = 44.0;
            m_world.Scene.Heightmap[4, 11] = 51.0;   // the far corner of cell (0, 2): the position 3.9 m is interpolated towards it
            m_world.Scene.Heightmap[5, 11] = 90.0;   // a vertex of the next cell, not this one

            AccessSnapshot west = Snapshot(-1, 0);

            west.TryGetCell(0, 2, out _, out float ground);   // cell (0, 2): vertices x 0 to 4, y 8 to 12
            Assert.That(ground, Is.EqualTo(51f));
            west.TryGetCell(0, 30, out _, out float flat);
            Assert.That(flat, Is.EqualTo(PrivacyWorld.Ground));
        }

        [Test]
        public void TheLastCellOfARowHoldsTheEdgeVertexAndNoMore()
        {
            m_world.Scene.Heightmap[255, 255] = 73.0;
            m_world.Scene.Heightmap[252, 252] = 12.0;

            AccessSnapshot corner = Snapshot(1, 1);

            corner.TryGetCell(63, 63, out _, out float ground);
            Assert.That(ground, Is.EqualTo(73f));
        }

        // ---- the region's rules and the lists

        [Test]
        public void TheRegionRulesAreTheRowsOfTheTableThatAreCopied()
        {
            UUID owner = UUID.Random(), manager = UUID.Random(), allowed = UUID.Random(), group = UUID.Random(), banned = UUID.Random(), blacklisted = UUID.Random(), master = UUID.Random(), partner = UUID.Random();
            m_world.Estate.EstateOwner = owner;
            m_world.Estate.AddEstateManager(manager);
            m_world.Estate.AddAccess(allowed);
            m_world.Estate.AddGroup(group);
            m_world.Estate.AddBan(new EstateBan { BannedUserID = banned });
            m_world.Estate.PublicAccess = false;
            m_world.Blacklist(blacklisted);
            m_world.Scene.RegionInfo.MasterAvatarAssignedUUID = master;
            m_world.SetProfile(owner, "", partner);
            m_world.RestrictToPlusAccounts();
            m_world.Scene.m_strictAccessControl = false;
            m_world.Bypass = true;

            AccessRegionRules rules = Snapshot(-1, 0).Region;

            Assert.That(rules.StrictAccessControl, Is.False);
            Assert.That(rules.BypassPermissions, Is.True);
            Assert.That(rules.ProductAccess, Is.EqualTo(ProductAccessUse.PlusOnly));
            Assert.That(rules.PublicAccess, Is.False);
            Assert.That(rules.EstateOwner, Is.EqualTo(owner));
            Assert.That(rules.EstateManagers, Is.EqualTo(new[] { manager }));
            Assert.That(rules.EstateAccess, Is.EqualTo(new[] { allowed }));
            Assert.That(rules.EstateGroups, Is.EqualTo(new[] { group }));
            Assert.That(rules.EstateBans, Is.EqualTo(new[] { banned }));
            Assert.That(rules.Blacklist, Is.EqualTo(new[] { blacklisted }));
            Assert.That(rules.MasterAvatar, Is.EqualTo(master));
            Assert.That(rules.EstateOwnerPartner, Is.EqualTo(partner), "read from the owner's profile when the snapshot is made");
        }

        [Test]
        public void TheEstateOwnersPartnerIsTheMasterAvatarsWhenTheEstateHasNoOwner()
        {
            UUID master = UUID.Random(), partner = UUID.Random();
            m_world.Scene.RegionInfo.MasterAvatarAssignedUUID = master;
            m_world.SetProfile(master, "", partner);

            Assert.That(Snapshot(-1, 0).Region.EstateOwnerPartner, Is.EqualTo(partner));
        }

        [Test]
        public void ParcelsCarryTheirOwnerGroupFlagsAndEntriesWithTheirExpiry()
        {
            ILandObject parcel = m_world.Band;
            UUID group = UUID.Random(), passed = UUID.Random(), banned = UUID.Random(), timed = UUID.Random(), gone = UUID.Random();
            DateTime until = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            parcel.landData.GroupID = group;
            parcel.landData.IsGroupOwned = true;
            parcel.landData.Flags |= (uint)(ParcelFlags.UseAccessList | ParcelFlags.UseAccessGroup);
            parcel.landData.SetAccessEntry(passed, AccessList.Access, default(DateTime));
            parcel.landData.SetAccessEntry(banned, AccessList.Ban, default(DateTime));
            parcel.landData.SetAccessEntry(timed, AccessList.Ban, until);
            parcel.landData.SetAccessEntry(gone, AccessList.Ban, DateTime.UtcNow.AddMinutes(-1));

            AccessParcel copied = Snapshot(-1, 0).Parcels.Single(p => p.Owner == parcel.landData.OwnerID);

            Assert.That(copied.Group, Is.EqualTo(group));
            Assert.That(copied.IsGroupOwned, Is.True);
            Assert.That(copied.UseAccessList, Is.True);
            Assert.That(copied.UseAccessGroup, Is.True);
            Assert.That(copied.Access.Select(e => e.Agent), Is.EqualTo(new[] { passed }));
            Assert.That(copied.Access[0].ExpiresTicks, Is.EqualTo(0L), "no time: for good");
            Assert.That(copied.Bans.Select(e => e.Agent), Is.EquivalentTo(new[] { banned, timed }), "an entry that has run out is not carried");
            Assert.That(copied.Bans.Single(e => e.Agent == timed).ExpiresTicks, Is.EqualTo(until.Ticks), "the time it stops counting, in UTC");
        }

        [Test]
        public void ALocalTimeIsCarriedAsTheUtcMomentItNames()
        {
            UUID banned = UUID.Random();
            DateTime utc = DateTime.UtcNow.AddHours(3);
            m_world.Band.landData.SetAccessEntry(banned, AccessList.Ban, utc.ToLocalTime());

            AccessParcel copied = Snapshot(-1, 0).Parcels.Single(p => p.Owner == m_world.Band.landData.OwnerID);

            Assert.That(copied.Bans.Single().ExpiresTicks, Is.EqualTo(utc.Ticks).Within(1));
        }

        [Test]
        public void ASnapshotIsASeparateCopyOfWhatWasHeldWhenItWasMade()
        {
            UUID banned = UUID.Random();
            AccessSnapshot before = Snapshot(-1, 0);
            m_world.Band.landData.SetAccessEntry(banned, AccessList.Ban, default(DateTime));
            m_world.Estate.AddAccess(banned);

            Assert.That(before.Parcels.Single(p => p.Owner == m_world.Band.landData.OwnerID).Bans, Is.Empty);
            Assert.That(before.Region.EstateAccess, Is.Empty);
        }

        [Test]
        public void ASnapshotHoldsItsRegionItsFacingAndItsVersion()
        {
            AccessSnapshot snapshot = m_world.Scene.BuildAccessSnapshot(-1, 0, sequence: 7, startedUtcTicks: 12345L);

            Assert.That(snapshot.RegionHandle, Is.EqualTo(m_world.Handle));
            Assert.That(snapshot.Sequence, Is.EqualTo(7L));
            Assert.That(snapshot.StartedUtcTicks, Is.EqualTo(12345L));
        }

        [Test]
        public void ACellWithNoParcelIsNotInTheBand()
        {
            // a region whose land channel has no parcel at a cell (it is loading): the cell is a place the copy knows nothing about, and the answer there is "refused"
            UUID avatar = UUID.Random();
            AccessSnapshot snapshot = new AccessSnapshot
            {
                RegionHandle = m_world.Handle, FacingX = -1, FacingY = 0, BandX = 0, BandY = 0, BandWidth = 1, BandHeight = 1,
                Region = Snapshot(-1, 0).Region, Parcels = new AccessParcel[0], CellParcel = new short[] { -1 }, CellGround = new float[] { 20f },
            };

            Assert.That(snapshot.TryGetCell(0, 0, out _, out _), Is.False);
            Assert.That(AccessRules.Evaluate(snapshot, m_world.Scene.AccessAvatarFor(avatar), 1f, 1f, 30f, DateTime.UtcNow), Is.EqualTo(AccessDecision.OutsideBand));
        }
    }
}
