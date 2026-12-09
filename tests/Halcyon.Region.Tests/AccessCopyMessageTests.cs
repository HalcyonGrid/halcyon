using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The snapshot as the message that travels (ADR 0050 point 4, handoff brief 63d-c stage C3): <see cref="AccessCopyMessage"/> is protobuf with optional fields, the mapping loses nothing the copy needs, and a message
    /// that no sound sender writes is read as no snapshot at all (a bad band, a cell naming a parcel that is not there, a ground that is not a number). The bytes themselves are recorded in the wire goldens.
    /// </summary>
    [TestFixture]
    public class AccessCopyMessageTests
    {
        private AccessCopyWorld m_world;

        [SetUp]
        public void SetUp()
        {
            m_world = new AccessCopyWorld(1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        private AccessSnapshot Busy(int facingX = -1, int facingY = 0)
        {
            UUID banned = UUID.Random(), passed = UUID.Random();
            m_world.Band.landData.SetAccessEntry(banned, AccessList.Ban, default(DateTime));
            m_world.Band.landData.SetAccessEntry(passed, AccessList.Access, DateTime.UtcNow.AddHours(3));
            m_world.Band.landData.Flags |= (uint)(ParcelFlags.UseAccessList | ParcelFlags.UseAccessGroup);
            m_world.Band.landData.GroupID = UUID.Random();
            m_world.Estate.AddBan(new EstateBan { BannedUserID = UUID.Random() });
            m_world.Estate.AddAccess(UUID.Random());
            m_world.Estate.AddGroup(UUID.Random());
            m_world.Estate.AddEstateManager(UUID.Random());
            m_world.Estate.EstateOwner = UUID.Random();
            m_world.Blacklist(UUID.Random());
            m_world.Estate.PublicAccess = false;
            return m_world.Scene.BuildAccessSnapshot(facingX, facingY, sequence: 12, startedUtcTicks: 637_000_000_000_000_000L);
        }

        private static AccessSnapshot RoundTrip(AccessSnapshot snapshot)
        {
            byte[] bytes = AccessCopyWire.Write(snapshot);
            Assert.That(AccessCopyWire.TryRead(bytes, out AccessSnapshot read, out string problem), Is.True, problem);
            return read;
        }

        [Test]
        public void ASnapshotGoesThroughTheWireAndComesBackWithEverythingTheCopyNeeds()
        {
            AccessSnapshot sent = Busy();

            AccessSnapshot read = RoundTrip(sent);

            Assert.That(read.RegionHandle, Is.EqualTo(sent.RegionHandle));
            Assert.That(read.StartedUtcTicks, Is.EqualTo(637_000_000_000_000_000L));
            Assert.That(read.Sequence, Is.EqualTo(12));
            Assert.That((read.FacingX, read.FacingY), Is.EqualTo((-1, 0)));
            Assert.That((read.BandX, read.BandY, read.BandWidth, read.BandHeight), Is.EqualTo((sent.BandX, sent.BandY, sent.BandWidth, sent.BandHeight)));
            Assert.That(read.CellParcel, Is.EqualTo(sent.CellParcel));
            Assert.That(read.CellGround, Is.EqualTo(sent.CellGround));
            Assert.That(read.Parcels, Has.Length.EqualTo(sent.Parcels.Length));
            AccessParcel band = read.Parcels[read.CellParcel[25 * read.BandWidth]];
            AccessParcel original = sent.Parcels[sent.CellParcel[25 * sent.BandWidth]];
            Assert.That(band.Owner, Is.EqualTo(original.Owner));
            Assert.That(band.Group, Is.EqualTo(original.Group));
            Assert.That(band.UseAccessList, Is.True);
            Assert.That(band.UseAccessGroup, Is.True);
            Assert.That(band.Bans.Select(e => (e.Agent, e.ExpiresTicks)), Is.EqualTo(original.Bans.Select(e => (e.Agent, e.ExpiresTicks))));
            Assert.That(band.Access.Select(e => (e.Agent, e.ExpiresTicks)), Is.EqualTo(original.Access.Select(e => (e.Agent, e.ExpiresTicks))));
            Assert.That(band.Access.Single().ExpiresTicks, Is.GreaterThan(0), "a timed pass carries its time");
            Assert.That(band.Bans.Single().ExpiresTicks, Is.EqualTo(0), "a ban for good carries none");
        }

        [Test]
        public void TheRegionsRulesGoThroughTheWire()
        {
            AccessSnapshot sent = Busy();

            AccessRegionRules rules = RoundTrip(sent).Region;

            Assert.That(rules.PublicAccess, Is.False);
            Assert.That(rules.StrictAccessControl, Is.EqualTo(sent.Region.StrictAccessControl));
            Assert.That(rules.BypassPermissions, Is.EqualTo(sent.Region.BypassPermissions));
            Assert.That(rules.ProductAccess, Is.EqualTo(sent.Region.ProductAccess));
            Assert.That(rules.EstateOwner, Is.EqualTo(sent.Region.EstateOwner));
            Assert.That(rules.MasterAvatar, Is.EqualTo(sent.Region.MasterAvatar));
            Assert.That(rules.EstateOwnerPartner, Is.EqualTo(sent.Region.EstateOwnerPartner));
            Assert.That(rules.EstateManagers, Is.EqualTo(sent.Region.EstateManagers));
            Assert.That(rules.EstateAccess, Is.EqualTo(sent.Region.EstateAccess));
            Assert.That(rules.EstateGroups, Is.EqualTo(sent.Region.EstateGroups));
            Assert.That(rules.EstateBans, Is.EqualTo(sent.Region.EstateBans));
            Assert.That(rules.Blacklist, Is.EqualTo(sent.Region.Blacklist));
            Assert.That(rules.EstateBans, Has.Length.EqualTo(1));
            Assert.That(rules.Blacklist, Has.Length.EqualTo(1));
        }

        [Test]
        public void TheCopyReadFromTheWireAnswersAsTheOwnerDoes()
        {
            UUID banned = UUID.Random(), stranger = UUID.Random();
            m_world.Band.landData.SetAccessEntry(banned, AccessList.Ban, default(DateTime));
            AccessSnapshot read = RoundTrip(m_world.Scene.BuildAccessSnapshot(-1, 0));

            Assert.That(AccessRules.Evaluate(read, m_world.Scene.AccessAvatarFor(banned), AccessCopyWorld.X, AccessCopyWorld.Y, AccessCopyWorld.Z, DateTime.UtcNow), Is.EqualTo(AccessDecision.ParcelBanned));
            Assert.That(AccessRules.Evaluate(read, m_world.Scene.AccessAvatarFor(stranger), AccessCopyWorld.X, AccessCopyWorld.Y, AccessCopyWorld.Z, DateTime.UtcNow), Is.EqualTo(AccessDecision.Allowed));
        }

        [Test]
        public void AFieldALaterMinorAddsIsIgnoredAndAMessageWithNoRulesIsStillRead()
        {
            // an unknown field (number 90, a varint) appended to a good message
            byte[] good = AccessCopyWire.Write(m_world.Scene.BuildAccessSnapshot(-1, 0));
            byte[] extended = good.Concat(new byte[] { 0xD0, 0x05, 0x01 }).ToArray();

            Assert.That(AccessCopyWire.TryRead(extended, out AccessSnapshot read, out string problem), Is.True, problem);
            Assert.That(read.Sequence, Is.EqualTo(1));
        }

        // ---- a message no sound sender writes

        private AccessCopyMessage Good()
        {
            return RoundTripMessage(m_world.Scene.BuildAccessSnapshot(-1, 0));
        }

        private static AccessCopyMessage RoundTripMessage(AccessSnapshot snapshot)
        {
            return snapshot.ToMessage();
        }

        private static void Refused(AccessCopyMessage message, string why)
        {
            Assert.That(AccessSnapshot.TryFromMessage(message, out AccessSnapshot snapshot, out string problem), Is.False, why);
            Assert.That(snapshot, Is.Null);
            Assert.That(problem, Is.Not.Empty);
        }

        [Test]
        public void AGoodMessageIsRead()
        {
            Assert.That(AccessSnapshot.TryFromMessage(Good(), out AccessSnapshot snapshot, out string problem), Is.True, problem);
            Assert.That(snapshot.CellParcel, Has.Length.EqualTo(snapshot.BandWidth * snapshot.BandHeight));
        }

        [Test]
        public void ABytesBodyThatIsNotAMessageIsNotRead()
        {
            Assert.That(AccessCopyWire.TryRead(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, out AccessSnapshot snapshot, out string problem), Is.False);
            Assert.That(snapshot, Is.Null);
            Assert.That(problem, Is.Not.Empty);
            Assert.That(AccessCopyWire.TryRead(Array.Empty<byte>(), out snapshot, out problem), Is.False, "an empty body has no facing");
        }

        [Test]
        public void AFacingThatIsNoNeighbourIsRefused()
        {
            AccessCopyMessage message = Good();
            message.FacingX = 0;
            message.FacingY = 0;
            Refused(message, "the region is not its own neighbour");

            message = Good();
            message.FacingX = 2;
            Refused(message, "two regions away");
        }

        [Test]
        public void ABandThatIsNotTheBandOfThatFacingIsRefused()
        {
            AccessCopyMessage message = Good();
            message.BandX = 5;
            Refused(message, "a strip facing west starts at the first cell");

            message = Good();
            message.BandWidth = 70;
            Refused(message, "wider than the region");

            message = Good();
            message.BandHeight = 0;
            Refused(message, "no cells");

            message = Good();
            message.BandWidth = 3;   // a strip three cells deep needs three times the cells
            Refused(message, "the arrays are the band's size");
        }

        [Test]
        public void ADiagonalBandMustBeSquare()
        {
            AccessCopyMessage message = m_world.Scene.BuildAccessSnapshot(-1, -1).ToMessage();
            Assert.That(AccessSnapshot.TryFromMessage(message, out _, out string problem), Is.True, problem);

            message.BandHeight = 2;
            Refused(message, "a corner is a block as deep as wide");
        }

        [Test]
        public void ACellThatNamesAParcelThatIsNotThereIsRefused()
        {
            AccessCopyMessage message = Good();
            message.CellParcel[3] = (short)(message.Parcels.Count + 4);
            Refused(message, "beyond the parcels");

            message = Good();
            message.CellParcel[3] = -2;
            Refused(message, "below no parcel");
        }

        [Test]
        public void AGroundThatIsNotANumberIsRefused()
        {
            AccessCopyMessage message = Good();
            message.CellGround[10] = float.NaN;
            Refused(message, "NaN would compare as neither above nor below the ban height");

            message = Good();
            message.CellGround[10] = float.PositiveInfinity;
            Refused(message, "infinity");
        }

        [Test]
        public void MoreParcelsThanCellsAreRefused()
        {
            AccessCopyMessage message = Good();
            for (int i = 0; i < message.BandWidth * message.BandHeight + 1; i++)
                message.Parcels.Add(new AccessParcelMessage());
            Refused(message, "a parcel that owns no cell of the band is not in the snapshot");
        }

        [Test]
        public void AProductAccessThatIsNoneIsRefused()
        {
            AccessCopyMessage message = Good();
            message.Region.ProductAccess = 7;
            Refused(message, "not an access the region knows");
        }

        // ---- the same content

        [Test]
        public void TwoSnapshotsOfTheSameLandAreTheSameContentWhateverTheirVersion()
        {
            AccessSnapshot a = m_world.Scene.BuildAccessSnapshot(-1, 0, sequence: 1);
            AccessSnapshot b = m_world.Scene.BuildAccessSnapshot(-1, 0, sequence: 9);

            Assert.That(a.SameContentAs(b, DateTime.UtcNow), Is.True);
        }

        [Test]
        public void ABanAddedIsADifferentContent()
        {
            AccessSnapshot before = m_world.Scene.BuildAccessSnapshot(-1, 0);
            m_world.Band.landData.SetAccessEntry(UUID.Random(), AccessList.Ban, default(DateTime));
            AccessSnapshot after = m_world.Scene.BuildAccessSnapshot(-1, 0);

            Assert.That(before.SameContentAs(after, DateTime.UtcNow), Is.False);
        }

        [Test]
        public void AnEntryThatMerelyRanOutIsTheSameContent()
        {
            // a pass until 12:00; one snapshot made at 11:00 holds it, the next, at 13:00, does not: nothing was changed, so nothing is due
            DateTime noon = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
            UUID passed = UUID.Random(), banned = UUID.Random();
            m_world.Band.landData.SetAccessEntry(passed, AccessList.Access, noon);
            m_world.Band.landData.SetAccessEntry(banned, AccessList.Ban, noon.AddMinutes(30));
            AccessSnapshot early = m_world.Scene.BuildAccessSnapshot(-1, 0, nowUtc: noon.AddHours(-1));
            AccessSnapshot late = m_world.Scene.BuildAccessSnapshot(-1, 0, nowUtc: noon.AddHours(1));

            Assert.That(early.Parcels.Sum(p => p.Access.Length + p.Bans.Length), Is.EqualTo(2));
            Assert.That(late.Parcels.Sum(p => p.Access.Length + p.Bans.Length), Is.EqualTo(0));
            Assert.That(early.SameContentAs(late, noon.AddHours(1)), Is.True, "an entry the clock took off is not a change");
        }

        [Test]
        public void ARemovedEntryThatHadNotRunOutIsAChange()
        {
            DateTime noon = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
            UUID passed = UUID.Random();
            m_world.Band.landData.SetAccessEntry(passed, AccessList.Access, noon.AddHours(5));
            AccessSnapshot early = m_world.Scene.BuildAccessSnapshot(-1, 0, nowUtc: noon);
            m_world.Band.landData.SetAccessEntry(passed, AccessList.Access, noon.AddHours(5));   // still there
            m_world.Band.landData.RemoveAccessEntry(passed, AccessList.Access);
            AccessSnapshot late = m_world.Scene.BuildAccessSnapshot(-1, 0, nowUtc: noon.AddHours(1));

            Assert.That(early.SameContentAs(late, noon.AddHours(1)), Is.False, "the entry was to run until 17:00 and is gone at 13:00: someone took it off");
        }

        [Test]
        public void AHighestGroundThatChangedIsADifferentContent()
        {
            AccessSnapshot before = m_world.Scene.BuildAccessSnapshot(-1, 0);
            m_world.SetGround(0, 96, 4, 100, 40.0);
            AccessSnapshot after = m_world.Scene.BuildAccessSnapshot(-1, 0);

            Assert.That(before.SameContentAs(after, DateTime.UtcNow), Is.False);
        }

        [Test]
        public void AWorstCaseSnapshotFitsTheBound()
        {
            // the most the grid allows a parcel: measured, not assumed (the ADR's 0.6 MiB was for ids alone)
            AccessSnapshot snapshot = new AccessSnapshot
            {
                RegionHandle = 1, FacingX = -1, FacingY = 0, BandX = 0, BandY = 0, BandWidth = 1, BandHeight = 64, StartedUtcTicks = 637_000_000_000_000_000L, Sequence = 1,
                CellParcel = Enumerable.Range(0, 64).Select(i => (short)i).ToArray(), CellGround = new float[64],
                Parcels = Enumerable.Range(0, 64).Select(i => new AccessParcel
                {
                    Owner = UUID.Random(), Group = UUID.Random(),
                    Access = Enumerable.Range(0, 300).Select(j => new AccessCopyEntry(UUID.Random(), 637_100_000_000_000_000L + j)).ToArray(),
                    Bans = Enumerable.Range(0, 300).Select(j => new AccessCopyEntry(UUID.Random(), 0)).ToArray(),
                }).ToArray(),
            };

            int bytes = AccessCopyWire.Write(snapshot).Length;

            TestContext.Out.WriteLine("64 parcels of 300 timed pass entries and 300 bans: " + bytes + " bytes; the bound " + Halcyon.Region.CoreModules.ServiceConnectors.Interregion.InterregionBounds.AccessCopyBytes);
            Assert.That(bytes, Is.LessThan(Halcyon.Region.CoreModules.ServiceConnectors.Interregion.InterregionBounds.AccessCopyBytes));
        }
    }
}
