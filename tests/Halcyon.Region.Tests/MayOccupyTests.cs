using System;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// "May avatar X occupy global position P?" (ADR 0050 point 3, handoff brief 63d-c stage C2). In this region: today's checks. In a neighbour this region holds a current copy of: the same rules evaluated on the copy.
    /// Anywhere else (no region there, no copy, a position deeper than the band): refused. Two regions in one process, the holder to the west of the owner, the copy handed over by the test (no transport in this stage).
    /// </summary>
    [TestFixture]
    public class MayOccupyTests
    {
        private AccessCopyWorld m_holder;   // 999, 1000
        private AccessCopyWorld m_owner;    // 1000, 1000: east of the holder

        [SetUp]
        public void SetUp()
        {
            m_holder = new AccessCopyWorld(999, 1000);
            m_owner = new AccessCopyWorld(1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            m_holder.Dispose();
            m_owner.Dispose();
        }

        /// <summary>The holder takes the owner's snapshot as its copy (what a push does in stage C3).</summary>
        private void HoldTheOwnersCopy(AccessSnapshot snapshot = null)
        {
            m_holder.Scene.AccessCopies.Set(m_owner.Handle, snapshot ?? m_owner.Scene.BuildAccessSnapshot(-1, 0));
        }

        /// <summary>The position in the owner's band, in the global frame.</summary>
        private Vector3d InTheOwnersBand(float z = AccessCopyWorld.Z)
        {
            return m_owner.Global(AccessCopyWorld.X, AccessCopyWorld.Y, z);
        }

        // ---- in this region

        [Test]
        public void InThisRegionTheAnswerIsTodaysParcelCheck()
        {
            UUID avatar = UUID.Random();
            Assert.That(m_holder.Scene.MayOccupy(avatar, m_holder.Global(AccessCopyWorld.X, AccessCopyWorld.Y, AccessCopyWorld.Z)), Is.True);

            m_holder.Band.landData.SetAccessEntry(avatar, AccessList.Ban, default(DateTime));

            Assert.That(m_holder.Scene.MayOccupy(avatar, m_holder.Global(AccessCopyWorld.X, AccessCopyWorld.Y, AccessCopyWorld.Z)), Is.False, "banned from the parcel");
            Assert.That(m_holder.Scene.MayOccupy(avatar, m_holder.Global(AccessCopyWorld.X, AccessCopyWorld.Y, 6000f)), Is.True, "above the ban height nothing is restricted");
            Assert.That(m_holder.Scene.MayOccupy(avatar, m_holder.Global(100f, 200f, AccessCopyWorld.Z)), Is.True, "another parcel");
            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), m_holder.Global(AccessCopyWorld.X, AccessCopyWorld.Y, AccessCopyWorld.Z)), Is.True, "another avatar");
        }

        [Test]
        public void InThisRegionItAgreesWithAuthorizeUserInParcelAtThePosition()
        {
            UUID avatar = UUID.Random();
            m_holder.Band.landData.Flags |= (uint)ParcelFlags.UseAccessList;

            foreach (float z in new[] { 25f, 60f, 71.5f, 90f })
            {
                bool today = m_holder.Scene.AuthorizeUserInParcel(avatar, null, null, m_holder.Scene.LandChannel.GetLandObject(AccessCopyWorld.X, AccessCopyWorld.Y), new Vector3(AccessCopyWorld.X, AccessCopyWorld.Y, z), out string _);
                Assert.That(m_holder.Scene.MayOccupy(avatar, m_holder.Global(AccessCopyWorld.X, AccessCopyWorld.Y, z)), Is.EqualTo(today), "z " + z);
            }
        }

        [Test]
        public void AnAvatarEnteringIsAskedTheRegionsRulesToo()
        {
            UUID avatar = UUID.Random();
            m_holder.Estate.AddBan(new EstateBan { BannedUserID = avatar });
            Vector3d at = m_holder.Global(100f, 200f, AccessCopyWorld.Z);

            Assert.That(m_holder.Scene.MayOccupy(avatar, at), Is.True, "an avatar already here was let in once: its position is the parcel's question");
            Assert.That(m_holder.Scene.MayOccupy(avatar, at, entering: true), Is.False, "one that enters is asked everything");
            Assert.That(m_holder.Scene.DecideOccupy(avatar, at, entering: true), Is.EqualTo(AccessDecision.RegionRefused));
        }

        // ---- in a neighbour with a copy

        [Test]
        public void InANeighbourWithACopyTheCopyAnswers()
        {
            UUID avatar = UUID.Random();
            HoldTheOwnersCopy();
            Assert.That(m_holder.Scene.MayOccupy(avatar, InTheOwnersBand()), Is.True);

            m_owner.Band.landData.SetAccessEntry(avatar, AccessList.Ban, default(DateTime));
            Assert.That(m_holder.Scene.MayOccupy(avatar, InTheOwnersBand()), Is.True, "the copy is a copy: the ban is not in it yet");

            HoldTheOwnersCopy();
            Assert.That(m_holder.Scene.MayOccupy(avatar, InTheOwnersBand()), Is.False);
            Assert.That(m_holder.Scene.DecideOccupy(avatar, InTheOwnersBand()), Is.EqualTo(AccessDecision.ParcelBanned));
            Assert.That(m_holder.Scene.MayOccupy(avatar, InTheOwnersBand(6000f)), Is.True, "above the ban height");
        }

        [Test]
        public void TheCopyAnswersWithTheOwnersRegionRulesToo()
        {
            UUID avatar = UUID.Random();
            m_owner.Estate.AddBan(new EstateBan { BannedUserID = avatar });
            HoldTheOwnersCopy();

            Assert.That(m_holder.Scene.DecideOccupy(avatar, InTheOwnersBand()), Is.EqualTo(AccessDecision.EstateBanned));
        }

        [Test]
        public void TheAvatarsOwnFactsAreTheHoldersNotTheOwnersTheGroupsItIsInAreThoseItsHolderKnows()
        {
            UUID avatar = UUID.Random(), group = UUID.Random();
            m_owner.Band.landData.Flags |= (uint)(ParcelFlags.UseAccessList | ParcelFlags.UseAccessGroup);
            m_owner.Band.landData.GroupID = group;
            m_holder.JoinGroup(avatar, group);   // only the holder's groups service knows the membership
            HoldTheOwnersCopy();

            Assert.That(m_holder.Scene.MayOccupy(avatar, InTheOwnersBand()), Is.True);
            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), InTheOwnersBand()), Is.False);
        }

        [Test]
        public void ADiagonalNeighbourWithACopyAnswersAtItsCorner()
        {
            using (AccessCopyWorld corner = new AccessCopyWorld(1000, 1001))   // north-east of the holder at (999, 1000)
            {
                UUID avatar = UUID.Random();
                corner.Parcel(0, 0, 8, 8).landData.SetAccessEntry(avatar, AccessList.Ban, default(DateTime));
                m_holder.Scene.AccessCopies.Set(corner.Handle, corner.Scene.BuildAccessSnapshot(-1, -1));

                Assert.That(m_holder.Scene.MayOccupy(avatar, corner.Global(1.5f, 1.5f, AccessCopyWorld.Z)), Is.False);
                Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), corner.Global(1.5f, 1.5f, AccessCopyWorld.Z)), Is.True);
                Assert.That(m_holder.Scene.MayOccupy(avatar, corner.Global(5f, 1.5f, AccessCopyWorld.Z)), Is.False, "past the corner cell along the edge");
            }
        }

        // ---- everything else is refused

        [Test]
        public void NoRegionThereIsRefused()
        {
            Vector3d noRegion = m_holder.Global(-100f, 100f, AccessCopyWorld.Z);   // the region at 998, 1000: a neighbour, but not one this region has a copy of

            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), noRegion), Is.False);
            Assert.That(m_holder.Scene.DecideOccupy(UUID.Random(), noRegion), Is.EqualTo(AccessDecision.NoCopy));
        }

        [Test]
        public void ARegionThatSendsNoCopyIsRefused()
        {
            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), InTheOwnersBand()), Is.False);
            Assert.That(m_holder.Scene.DecideOccupy(UUID.Random(), InTheOwnersBand()), Is.EqualTo(AccessDecision.NoCopy));
        }

        [Test]
        public void ADroppedCopyIsNoCopy()
        {
            HoldTheOwnersCopy();
            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), InTheOwnersBand()), Is.True);

            m_holder.Scene.AccessCopies.Drop(m_owner.Handle);

            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), InTheOwnersBand()), Is.False);
        }

        [Test]
        public void ADeeperPositionThanTheBandIsRefused()
        {
            HoldTheOwnersCopy();
            Vector3d deeper = m_owner.Global(5f, AccessCopyWorld.Y, AccessCopyWorld.Z);   // the second cell, the band is one deep

            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), deeper), Is.False);
            Assert.That(m_holder.Scene.DecideOccupy(UUID.Random(), deeper), Is.EqualTo(AccessDecision.OutsideBand));
        }

        [Test]
        public void ADeeperBandAnswersAsFarAsItGoes()
        {
            HoldTheOwnersCopy(m_owner.Scene.BuildAccessSnapshot(-1, 0, reach: 8f));

            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), m_owner.Global(5f, AccessCopyWorld.Y, AccessCopyWorld.Z)), Is.True);
            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), m_owner.Global(9f, AccessCopyWorld.Y, AccessCopyWorld.Z)), Is.False);
        }

        [Test]
        public void ACopyThatFacesAnotherWayIsRefused()
        {
            // the owner's band for a neighbour to the north is not the band this holder, at the owner's west, needs
            HoldTheOwnersCopy(m_owner.Scene.BuildAccessSnapshot(0, 1));

            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), InTheOwnersBand()), Is.False);
        }

        [Test]
        public void ARegionTwoAwayIsRefusedEvenWithACopy()
        {
            using (AccessCopyWorld far = new AccessCopyWorld(1001, 1000))
            {
                m_holder.Scene.AccessCopies.Set(far.Handle, far.Scene.BuildAccessSnapshot(-1, 0));

                Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), far.Global(1.5f, 100.5f, AccessCopyWorld.Z)), Is.False, "the copy is of the eight neighbours only");
            }
        }

        [Test]
        public void ANotANumberOrAnInfinitePositionIsRefused()
        {
            HoldTheOwnersCopy();

            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), new Vector3d(double.NaN, 1.0, 30.0)), Is.False);
            Assert.That(m_holder.Scene.MayOccupy(UUID.Random(), new Vector3d(1.0, double.PositiveInfinity, 30.0)), Is.False);
        }

        // ---- the holder of copies

        [Test]
        public void ACopyIsHeldPerNeighbourAndAnotherReplacesIt()
        {
            AccessSnapshot first = m_owner.Scene.BuildAccessSnapshot(-1, 0, sequence: 1);
            AccessSnapshot second = m_owner.Scene.BuildAccessSnapshot(-1, 0, sequence: 2);

            m_holder.Scene.AccessCopies.Set(m_owner.Handle, first);
            Assert.That(m_holder.Scene.AccessCopies.TryGet(m_owner.Handle, out AccessSnapshot held), Is.True);
            Assert.That(held, Is.SameAs(first));

            m_holder.Scene.AccessCopies.Set(m_owner.Handle, second);
            m_holder.Scene.AccessCopies.TryGet(m_owner.Handle, out held);
            Assert.That(held, Is.SameAs(second));

            Assert.That(m_holder.Scene.AccessCopies.TryGet(m_holder.Handle, out _), Is.False);
        }

        [Test]
        public void ACopyIsNeverHeldInTheDatabaseOrAFile()
        {
            // the copy is memory only (ADR 0050 decision 5): the type has no member that stores
            Assert.That(typeof(AccessCopies).GetInterfaces(), Is.Empty);
            Assert.That(typeof(AccessCopies).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly),
                Has.None.Matches<System.Reflection.MethodInfo>(m => m.Name.Contains("Save") || m.Name.Contains("Store") || m.Name.Contains("Write")));
        }
    }
}
