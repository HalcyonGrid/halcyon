using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The scripted land lists (handoff brief 123 item L1): <c>llAddToLandPassList</c>, <c>llAddToLandBanList</c> and the four that take an avatar off or empty a list. <c>ParcelAccessEntry</c> is a struct without its
    /// own <c>Equals</c>, so a lookup that probed with <c>Time = new DateTime()</c> never found an entry a script had added with the time it expires: a scripted ban or pass did nothing. An entry is now found by its
    /// agent and its list; the time only says when it stops counting (none, the default, is for good). The wiki: llAddToLandPassList "Add avatar to the land pass list for hours, or indefinitely if hours is zero"
    /// and "The maximum usable value for hours is 144. Any value greater than 144 will be silently reduced to 144"; llAddToLandBanList "A value of 0 for hours will add the agent indefinitely" and "The smallest
    /// value that hours will accept is 0.01; anything smaller will be seen as 0".
    /// </summary>
    [TestFixture]
    public class LslLandListsTests : LslGapFixture
    {
        private PrivacyWorld m_land;
        private SceneObjectPart m_prim;
        private LandObject m_parcel;
        private readonly List<GroupPowers> m_asked = new List<GroupPowers>();
        private readonly HashSet<GroupPowers> m_refused = new HashSet<GroupPowers>();
        private int m_landUpdates;
        private uint m_nextLocal = 71000;

        [SetUp]
        public void LandSetUp()
        {
            m_refused.Clear();
            m_land = new PrivacyWorld(World);
            m_parcel = (LandObject)m_land.Land.GetLandObject(100f, 128f);
            m_parcel.landData.OwnerID = Owner;
            World.Permissions.OnBypassPermissions += () => false;   // the fixture's region bypasses permissions, and a ban is among them
            World.Permissions.OnEditParcel += (user, parcel, power, scene) =>
            {
                m_asked.Add(power);
                return !m_refused.Contains(power);
            };
            World.EventManager.OnLandObjectAdded += parcel => m_landUpdates++;   // what stores the parcel, and tells the others, is bound to it (Scene.cs)

            m_prim = SceneUtil.RandomSOP("Lister", m_nextLocal++);
            m_prim.OwnerID = Owner;
            m_prim.GroupPosition = new Vector3(100f, 128f, 30f);
            World.AddNewSceneObject(new SceneObjectGroup(m_prim), false);
            m_asked.Clear();
            m_landUpdates = 0;
        }

        [TearDown]
        public void LandTearDown()
        {
            m_land.Dispose();
        }

        private LSLSystemAPI Api()
        {
            return ApiFor(m_prim);
        }

        private LandObject Parcel
        {
            get { return (LandObject)m_land.Land.GetLandObject(100f, 128f); }
        }

        private static string Key(UUID id)
        {
            return id.ToString();
        }

        private List<ParcelAccessEntry> Entries(UUID agent, AccessList list)
        {
            return Parcel.landData.ParcelAccessList.Where(e => e.AgentID == agent && e.Flags == list).ToList();
        }

        // ---- a scripted entry is found by the lookups

        [Test]
        public void ABanWithHoursBansTheAvatar()
        {
            UUID bad = UUID.Random();

            Api().llAddToLandBanList(Key(bad), 2f);

            Assert.That(Parcel.isBannedFromLand(bad), Is.True);
            Assert.That(Parcel.isBannedFromLand(UUID.Random()), Is.False, "somebody else is not banned");
        }

        [Test]
        public void ABanWithZeroHoursIsForGood()
        {
            UUID bad = UUID.Random();

            Api().llAddToLandBanList(Key(bad), 0f);

            Assert.That(Parcel.isBannedFromLand(bad), Is.True);
            Assert.That(Entries(bad, AccessList.Ban).Single().Time, Is.EqualTo(new DateTime()), "no time: it does not expire");
        }

        [Test]
        public void APassWithHoursLetsTheAvatarOntoAnAccessListParcel()
        {
            UUID guest = UUID.Random();
            Parcel.landData.Flags |= (uint)ParcelFlags.UseAccessList;

            Api().llAddToLandPassList(Key(guest), 2f);

            Assert.That(Parcel.isRestrictedFromLand(guest), Is.False, "on the list");
            Assert.That(Parcel.isRestrictedFromLand(UUID.Random()), Is.True, "somebody else is not");
        }

        [Test]
        public void APassWithZeroHoursIsForGood()
        {
            UUID guest = UUID.Random();
            Parcel.landData.Flags |= (uint)ParcelFlags.UseAccessList;

            Api().llAddToLandPassList(Key(guest), 0f);

            Assert.That(Parcel.isRestrictedFromLand(guest), Is.False);
            Assert.That(Entries(guest, AccessList.Access).Single().Time, Is.EqualTo(new DateTime()));
        }

        [Test]
        public void ABanAndAPassAreTwoLists()
        {
            UUID agent = UUID.Random();
            Parcel.landData.Flags |= (uint)ParcelFlags.UseAccessList;

            Api().llAddToLandBanList(Key(agent), 0f);

            Assert.That(Parcel.isBannedFromLand(agent), Is.True);
            Assert.That(Parcel.isRestrictedFromLand(agent), Is.True, "a ban is not a pass");

            UUID other = UUID.Random();
            Api().llAddToLandPassList(Key(other), 0f);
            Assert.That(Parcel.isBannedFromLand(other), Is.False, "a pass is not a ban");
        }

        [Test]
        public void AnEntryThatHasNotExpiredCountsWhateverItsKind()
        {
            UUID bad = UUID.Random();
            UUID guest = UUID.Random();
            Parcel.landData.Flags |= (uint)ParcelFlags.UseAccessList;
            Parcel.landData.ParcelAccessList.Add(new ParcelAccessEntry { AgentID = bad, Flags = AccessList.Ban, Time = DateTime.UtcNow.AddHours(1) });
            Parcel.landData.ParcelAccessList.Add(new ParcelAccessEntry { AgentID = guest, Flags = AccessList.Access, Time = DateTime.UtcNow.AddHours(1) });

            Assert.That(Parcel.isBannedFromLand(bad), Is.True);
            Assert.That(Parcel.isRestrictedFromLand(guest), Is.False);
        }

        [Test]
        public void AnExpiredEntryNoLongerCounts()
        {
            UUID bad = UUID.Random();
            UUID guest = UUID.Random();
            Parcel.landData.Flags |= (uint)ParcelFlags.UseAccessList;
            Parcel.landData.ParcelAccessList.Add(new ParcelAccessEntry { AgentID = bad, Flags = AccessList.Ban, Time = DateTime.UtcNow.AddSeconds(-1) });
            Parcel.landData.ParcelAccessList.Add(new ParcelAccessEntry { AgentID = guest, Flags = AccessList.Access, Time = DateTime.UtcNow.AddSeconds(-1) });

            Assert.That(Parcel.isBannedFromLand(bad), Is.False, "the ban ran out");
            Assert.That(Parcel.isRestrictedFromLand(guest), Is.True, "and so did the pass");
        }

        // ---- the time

        [Test]
        public void TheTimeIsHoursFromNow()
        {
            UUID bad = UUID.Random();
            DateTime before = DateTime.UtcNow;

            Api().llAddToLandBanList(Key(bad), 2f);

            DateTime expires = Entries(bad, AccessList.Ban).Single().Time.ToUniversalTime();
            Assert.That(expires, Is.EqualTo(before.AddHours(2)).Within(TimeSpan.FromSeconds(30)));
        }

        [Test]
        public void APassIsHeldTo144Hours()
        {
            UUID guest = UUID.Random();
            DateTime before = DateTime.UtcNow;

            Api().llAddToLandPassList(Key(guest), 500f);

            DateTime expires = Entries(guest, AccessList.Access).Single().Time.ToUniversalTime();
            Assert.That(expires, Is.EqualTo(before.AddHours(144)).Within(TimeSpan.FromSeconds(30)), "the wiki: any value greater than 144 is silently reduced to 144");
        }

        [Test]
        public void ABanSmallerThanAHundredthOfAnHourIsSeenAsZero()
        {
            UUID a = UUID.Random(), b = UUID.Random(), c = UUID.Random();

            Api().llAddToLandBanList(Key(a), 0.005f);
            Api().llAddToLandBanList(Key(b), -3f);
            Api().llAddToLandBanList(Key(c), 0.01f);

            Assert.That(Entries(a, AccessList.Ban).Single().Time, Is.EqualTo(new DateTime()), "the wiki: anything smaller than 0.01 will be seen as 0, which is for good");
            Assert.That(Entries(b, AccessList.Ban).Single().Time, Is.EqualTo(new DateTime()), "a negative number is smaller");
            Assert.That(Entries(c, AccessList.Ban).Single().Time, Is.Not.EqualTo(new DateTime()), "0.01 is the smallest that is a time");
        }

        [Test]
        public void AddingAnAvatarAgainReplacesTheEntryAndItsTime()
        {
            UUID bad = UUID.Random();

            Api().llAddToLandBanList(Key(bad), 2f);
            Api().llAddToLandBanList(Key(bad), 0f);
            Assert.That(Entries(bad, AccessList.Ban), Has.Count.EqualTo(1), "one entry for an avatar and a list");
            Assert.That(Entries(bad, AccessList.Ban).Single().Time, Is.EqualTo(new DateTime()), "the second call is for good");

            Api().llAddToLandBanList(Key(bad), 5f);
            Assert.That(Entries(bad, AccessList.Ban), Has.Count.EqualTo(1));
            Assert.That(Entries(bad, AccessList.Ban).Single().Time, Is.Not.EqualTo(new DateTime()), "and the third has a time again");
        }

        [Test]
        public void ANameThatIsNotAKeyAddsNothing()
        {
            Api().llAddToLandBanList("not a key", 1f);
            Api().llAddToLandPassList("", 1f);

            Assert.That(Parcel.landData.ParcelAccessList, Is.Empty);
        }

        // ---- taking off, and emptying

        [Test]
        public void RemovingTakesTheEntryOffWhateverItsTime()
        {
            UUID bad = UUID.Random(), guest = UUID.Random();
            Api().llAddToLandBanList(Key(bad), 3f);
            Api().llAddToLandPassList(Key(guest), 3f);

            Api().llRemoveFromLandBanList(Key(bad));
            Api().llRemoveFromLandPassList(Key(guest));

            Assert.That(Parcel.landData.ParcelAccessList, Is.Empty);
        }

        [Test]
        public void RemovingFromOneListLeavesTheOther()
        {
            UUID agent = UUID.Random();
            Api().llAddToLandBanList(Key(agent), 3f);
            Api().llAddToLandPassList(Key(agent), 3f);

            Api().llRemoveFromLandBanList(Key(agent));

            Assert.That(Entries(agent, AccessList.Ban), Is.Empty);
            Assert.That(Entries(agent, AccessList.Access), Has.Count.EqualTo(1));
        }

        [Test]
        public void ResettingTheBanListEmptiesItAndOnlyIt()
        {
            UUID a = UUID.Random(), b = UUID.Random(), guest = UUID.Random();
            Api().llAddToLandBanList(Key(a), 0f);
            Api().llAddToLandBanList(Key(b), 2f);
            Api().llAddToLandPassList(Key(guest), 2f);

            Assert.DoesNotThrow(() => Api().llResetLandBanList());

            Assert.That(Parcel.landData.ParcelAccessList.Where(e => e.Flags == AccessList.Ban), Is.Empty);
            Assert.That(Entries(guest, AccessList.Access), Has.Count.EqualTo(1), "the pass list is as it was");
        }

        [Test]
        public void ResettingThePassListEmptiesItAndOnlyIt()
        {
            UUID a = UUID.Random(), b = UUID.Random(), bad = UUID.Random();
            Api().llAddToLandPassList(Key(a), 0f);
            Api().llAddToLandPassList(Key(b), 2f);
            Api().llAddToLandBanList(Key(bad), 2f);

            Assert.DoesNotThrow(() => Api().llResetLandPassList());

            Assert.That(Parcel.landData.ParcelAccessList.Where(e => e.Flags == AccessList.Access), Is.Empty);
            Assert.That(Entries(bad, AccessList.Ban), Has.Count.EqualTo(1), "the ban list is as it was");
        }

        // ---- the same path as a viewer's edit

        [Test]
        public void EveryChangeGoesThroughTheLandUpdate()
        {
            UUID agent = UUID.Random();

            Api().llAddToLandBanList(Key(agent), 1f);
            Assert.That(m_landUpdates, Is.EqualTo(1), "an add");
            Api().llAddToLandPassList(Key(agent), 1f);
            Assert.That(m_landUpdates, Is.EqualTo(2));
            Api().llRemoveFromLandBanList(Key(agent));
            Assert.That(m_landUpdates, Is.EqualTo(3), "a remove");
            Api().llRemoveFromLandPassList(Key(agent));
            Assert.That(m_landUpdates, Is.EqualTo(4));
            Api().llAddToLandBanList(Key(agent), 1f);
            Api().llResetLandBanList();
            Assert.That(m_landUpdates, Is.EqualTo(6), "a reset");
            Api().llAddToLandPassList(Key(agent), 1f);
            Api().llResetLandPassList();
            Assert.That(m_landUpdates, Is.EqualTo(8));
            Api().llResetLandPassList();
            Api().llRemoveFromLandBanList(Key(agent));
            Assert.That(m_landUpdates, Is.EqualTo(8), "a call that changes nothing stores nothing");
        }

        [Test]
        public void ARefusedCallChangesNothingAndStoresNothing()
        {
            m_refused.Add(GroupPowers.LandManageBanned);
            UUID bad = UUID.Random();

            Api().llAddToLandBanList(Key(bad), 1f);

            Assert.That(Parcel.landData.ParcelAccessList, Is.Empty);
            Assert.That(m_landUpdates, Is.EqualTo(0));
        }

        // ---- a viewer's edit keeps what a script set

        [Test]
        public void AViewerEditKeepsTheTimeOfAnEntryItKeepsAndAddsNewOnesForGood()
        {
            UUID timed = UUID.Random(), added = UUID.Random();
            Api().llAddToLandBanList(Key(timed), 4f);
            DateTime expires = Entries(timed, AccessList.Ban).Single().Time;

            Parcel.updateAccessList((uint)AccessList.Ban, new List<ParcelAccessEntry>
            {
                new ParcelAccessEntry { AgentID = timed, Flags = AccessList.Ban },
                new ParcelAccessEntry { AgentID = added, Flags = AccessList.Ban },
            }, new MockClientAPI { AgentId = Owner, Scene = World });

            Assert.That(Entries(timed, AccessList.Ban).Single().Time, Is.EqualTo(expires), "the entry the viewer sent back keeps its time");
            Assert.That(Entries(added, AccessList.Ban).Single().Time, Is.EqualTo(new DateTime()), "an entry the viewer added is for good");
        }

        [Test]
        public void AViewerBanForSomeHoursIsStoredWithItsTimeExpiresAndIsSentBack()
        {
            UUID agent = UUID.Random();
            DateTime until = DateTime.UtcNow.AddHours(3);
            int updatesBefore = m_landUpdates;

            Parcel.updateAccessList((uint)AccessList.Ban, new List<ParcelAccessEntry>
            {
                new ParcelAccessEntry { AgentID = agent, Flags = AccessList.Ban, Time = LandData.AccessTimeFromWire((int)new DateTimeOffset(until).ToUnixTimeSeconds()) },
            }, new MockClientAPI { AgentId = Owner, Scene = World });

            ParcelAccessEntry entry = Entries(agent, AccessList.Ban).Single();
            Assert.That(entry.Time, Is.EqualTo(LandData.AccessTimeFromWire((int)new DateTimeOffset(until).ToUnixTimeSeconds())));
            Assert.That(Parcel.isBannedFromLand(agent), Is.True);
            Assert.That(m_landUpdates, Is.EqualTo(updatesBefore + 1), "through the land update, so it is stored");

            // it ran out: the ban no longer counts
            Parcel.landData.SetAccessEntry(agent, AccessList.Ban, DateTime.UtcNow.AddSeconds(-1));
            Assert.That(Parcel.isBannedFromLand(agent), Is.False);
        }

        [Test]
        public void AViewerBanWhoseTimeHasPassedIsNotAdded()
        {
            UUID agent = UUID.Random();

            Parcel.updateAccessList((uint)AccessList.Ban, new List<ParcelAccessEntry>
            {
                new ParcelAccessEntry { AgentID = agent, Flags = AccessList.Ban, Time = DateTime.UtcNow.AddHours(-2) },
            }, new MockClientAPI { AgentId = Owner, Scene = World });

            Assert.That(Entries(agent, AccessList.Ban), Is.Empty);
            Assert.That(Parcel.isBannedFromLand(agent), Is.False);
        }

        [Test]
        public void AViewerEditDropsWhatItLeftOut()
        {
            UUID gone = UUID.Random(), kept = UUID.Random(), guest = UUID.Random();
            Api().llAddToLandBanList(Key(gone), 4f);
            Api().llAddToLandBanList(Key(kept), 4f);
            Api().llAddToLandPassList(Key(guest), 4f);

            Parcel.updateAccessList((uint)AccessList.Ban, new List<ParcelAccessEntry> { new ParcelAccessEntry { AgentID = kept } }, new MockClientAPI { AgentId = Owner, Scene = World });

            Assert.That(Entries(gone, AccessList.Ban), Is.Empty);
            Assert.That(Entries(kept, AccessList.Ban), Has.Count.EqualTo(1));
            Assert.That(Entries(guest, AccessList.Access), Has.Count.EqualTo(1), "the other list is not the viewer's to change in this update");
        }

        [Test]
        public void AViewerEditMakesNoTimedEntryOfADefaultOne()
        {
            UUID agent = UUID.Random();

            Parcel.updateAccessList((uint)AccessList.Access, new List<ParcelAccessEntry> { new ParcelAccessEntry { AgentID = agent } }, new MockClientAPI { AgentId = Owner, Scene = World });

            Assert.That(Entries(agent, AccessList.Access).Single().Time, Is.EqualTo(new DateTime()), "an entry a viewer adds with no time is for good");
        }

        [Test]
        public void AViewerEditThatClearsTheListEmptiesIt()
        {
            UUID agent = UUID.Random();
            Api().llAddToLandBanList(Key(agent), 4f);

            Parcel.updateAccessList((uint)AccessList.Ban, new List<ParcelAccessEntry> { new ParcelAccessEntry { AgentID = UUID.Zero } }, new MockClientAPI { AgentId = Owner, Scene = World });

            Assert.That(Entries(agent, AccessList.Ban), Is.Empty, "the viewer sends one null key for an empty list");
        }

        // ---- the power each list asks of a group

        [Test]
        public void ThePassFunctionsAskTheAllowedPower()
        {
            UUID agent = UUID.Random();

            Api().llAddToLandPassList(Key(agent), 1f);
            Api().llRemoveFromLandPassList(Key(agent));
            Api().llResetLandPassList();

            Assert.That(m_asked, Is.EquivalentTo(new[] { GroupPowers.LandManageAllowed, GroupPowers.LandManageAllowed, GroupPowers.LandManageAllowed }));
        }

        [Test]
        public void TheBanFunctionsAskTheBannedPower()
        {
            UUID agent = UUID.Random();

            Api().llAddToLandBanList(Key(agent), 1f);
            Api().llRemoveFromLandBanList(Key(agent));
            Api().llResetLandBanList();

            Assert.That(m_asked, Is.EquivalentTo(new[] { GroupPowers.LandManageBanned, GroupPowers.LandManageBanned, GroupPowers.LandManageBanned }));
        }

        [Test]
        public void AMemberWhoMayManageBansButNotPassesDoesTheBansAndNotThePasses()
        {
            m_refused.Add(GroupPowers.LandManageAllowed);
            UUID agent = UUID.Random();

            Api().llAddToLandBanList(Key(agent), 1f);
            Api().llAddToLandPassList(Key(agent), 1f);

            Assert.That(Entries(agent, AccessList.Ban), Has.Count.EqualTo(1));
            Assert.That(Entries(agent, AccessList.Access), Is.Empty);
        }

        [Test]
        public void AMemberWhoMayManagePassesButNotBansDoesThePassesAndNotTheBans()
        {
            m_refused.Add(GroupPowers.LandManageBanned);
            UUID agent = UUID.Random();

            Api().llAddToLandBanList(Key(agent), 1f);
            Api().llAddToLandPassList(Key(agent), 1f);

            Assert.That(Entries(agent, AccessList.Ban), Is.Empty);
            Assert.That(Entries(agent, AccessList.Access), Has.Count.EqualTo(1));
        }

        [Test]
        public void AScriptOnLandWithNoParcelDoesNothing()
        {
            m_prim.GroupPosition = new Vector3(-50f, 128f, 30f);

            Assert.DoesNotThrow(() => Api().llAddToLandBanList(Key(UUID.Random()), 1f));
            Assert.DoesNotThrow(() => Api().llResetLandPassList());
        }
    }
}
