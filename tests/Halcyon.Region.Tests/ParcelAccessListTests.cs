using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A parcel's pass and ban lists (handoff brief 123 item L1): the helpers of <see cref="LandData"/> that find an entry by its agent and its list (the entry is a struct with no <c>Equals</c> of its own),
    /// the time an entry stops counting, what a viewer is sent of the lists, the eject-and-ban of the parcel's owner, and the form an entry has in the region database (the database itself:
    /// <c>LandAccessListStoreTests</c>).
    /// </summary>
    [TestFixture]
    public class ParcelAccessListTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

        private static ParcelAccessEntry Entry(UUID agent, AccessList list, DateTime time = default(DateTime))
        {
            return new ParcelAccessEntry { AgentID = agent, Flags = list, Time = time };
        }

        // ---- the helpers of LandData

        [Test]
        public void AnEntryWithNoTimeNeverExpiresAndOneWithATimeExpiresAtIt()
        {
            Assert.That(LandData.IsExpired(Entry(UUID.Random(), AccessList.Ban), Now.AddYears(500)), Is.False);
            Assert.That(LandData.IsExpired(Entry(UUID.Random(), AccessList.Ban, Now.AddMinutes(1)), Now), Is.False);
            Assert.That(LandData.IsExpired(Entry(UUID.Random(), AccessList.Ban, Now), Now), Is.True, "at the moment");
            Assert.That(LandData.IsExpired(Entry(UUID.Random(), AccessList.Ban, Now.AddSeconds(-1)), Now), Is.True);
        }

        [Test]
        public void ATimeOfEitherKindIsReadAsTheMomentItNames()
        {
            DateTime utc = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);

            Assert.That(LandData.AccessExpiryUtc(Entry(UUID.Random(), AccessList.Ban, utc.ToLocalTime())), Is.EqualTo(utc));
            Assert.That(LandData.AccessExpiryUtc(Entry(UUID.Random(), AccessList.Ban, DateTime.SpecifyKind(utc, DateTimeKind.Unspecified))), Is.EqualTo(utc), "a stored time, of no kind, is UTC");
            Assert.That(LandData.AccessExpiryUtc(Entry(UUID.Random(), AccessList.Ban)), Is.EqualTo(default(DateTime)));
        }

        [TestCase(AccessList.Access, 0f, 0.0)]
        [TestCase(AccessList.Ban, 0f, 0.0)]
        [TestCase(AccessList.Ban, 0.009f, 0.0)]
        [TestCase(AccessList.Ban, -1f, 0.0)]
        [TestCase(AccessList.Ban, float.NaN, 0.0)]
        [TestCase(AccessList.Access, 0.01f, 0.01)]
        [TestCase(AccessList.Ban, 0.01f, 0.01)]
        [TestCase(AccessList.Access, 1.5f, 1.5)]
        [TestCase(AccessList.Access, 144f, 144.0)]
        [TestCase(AccessList.Access, 145f, 144.0)]
        [TestCase(AccessList.Access, float.PositiveInfinity, 144.0)]
        [TestCase(AccessList.Ban, 144f, 144.0)]
        [TestCase(AccessList.Ban, 200f, 200.0)]
        [TestCase(AccessList.Ban, 100000f, 8760.0)]
        public void TheHoursOfAScriptAreTheWikisRules(AccessList list, float hours, double expectedHours)
        {
            DateTime expires = LandData.AccessExpiryFor(list, hours, Now);

            if (expectedHours == 0.0)
                Assert.That(expires, Is.EqualTo(default(DateTime)), "for good");
            else
                Assert.That((expires - Now).TotalHours, Is.EqualTo(expectedHours).Within(0.0001));
        }

        [Test]
        public void AnEntryIsFoundByItsAgentAndItsListAndNotByItsTime()
        {
            LandData data = new LandData();
            UUID agent = UUID.Random();
            data.ParcelAccessList.Add(Entry(agent, AccessList.Ban, Now.AddHours(2)));

            Assert.That(data.IsOnAccessList(agent, AccessList.Ban, Now), Is.True);
            Assert.That(data.IsOnAccessList(agent, AccessList.Access, Now), Is.False, "the other list");
            Assert.That(data.IsOnAccessList(UUID.Random(), AccessList.Ban, Now), Is.False, "another agent");
            Assert.That(data.IsOnAccessList(agent, AccessList.Ban, Now.AddHours(3)), Is.False, "after it expired");
        }

        [Test]
        public void SettingAnEntryReplacesTheOneTheAgentHasOnThatList()
        {
            LandData data = new LandData();
            UUID agent = UUID.Random();

            data.SetAccessEntry(agent, AccessList.Ban, Now.AddHours(1));
            data.SetAccessEntry(agent, AccessList.Access, Now.AddHours(2));
            data.SetAccessEntry(agent, AccessList.Ban, default(DateTime));

            Assert.That(data.ParcelAccessList, Has.Count.EqualTo(2));
            Assert.That(data.ParcelAccessList.Single(e => e.Flags == AccessList.Ban).Time, Is.EqualTo(default(DateTime)));
            Assert.That(data.ParcelAccessList.Single(e => e.Flags == AccessList.Access).Time, Is.EqualTo(Now.AddHours(2)));
        }

        [Test]
        public void RemovingTakesTheEntryWhateverItsTimeAndOnlyFromItsList()
        {
            LandData data = new LandData();
            UUID agent = UUID.Random(), other = UUID.Random();
            data.SetAccessEntry(agent, AccessList.Ban, Now.AddHours(1));
            data.SetAccessEntry(agent, AccessList.Access, default(DateTime));
            data.SetAccessEntry(other, AccessList.Ban, default(DateTime));

            Assert.That(data.RemoveAccessEntry(agent, AccessList.Ban), Is.True);
            Assert.That(data.RemoveAccessEntry(agent, AccessList.Ban), Is.False, "nothing to remove");
            Assert.That(data.IsOnAccessList(agent, AccessList.Access, Now), Is.True);
            Assert.That(data.RemoveAccessEntries(AccessList.Ban), Is.EqualTo(1));
            Assert.That(data.ParcelAccessList.Select(e => e.AgentID), Is.EqualTo(new[] { agent }));
        }

        [Test]
        public void ExpiredEntriesOfBothListsAreTakenOff()
        {
            LandData data = new LandData();
            data.SetAccessEntry(UUID.Random(), AccessList.Ban, Now.AddSeconds(-1));
            data.SetAccessEntry(UUID.Random(), AccessList.Access, Now.AddSeconds(-1));
            UUID live = UUID.Random(), forGood = UUID.Random();
            data.SetAccessEntry(live, AccessList.Ban, Now.AddSeconds(1));
            data.SetAccessEntry(forGood, AccessList.Access, default(DateTime));

            Assert.That(data.RemoveExpiredAccessEntries(Now), Is.EqualTo(2));
            Assert.That(data.ParcelAccessList.Select(e => e.AgentID), Is.EquivalentTo(new[] { live, forGood }));
        }

        [Test]
        public void AViewersListKeepsTheTimeOfAnAgentItKeepsAndLeavesOtherListsAlone()
        {
            LandData data = new LandData();
            UUID kept = UUID.Random(), dropped = UUID.Random(), added = UUID.Random(), guest = UUID.Random(), expired = UUID.Random();
            data.SetAccessEntry(kept, AccessList.Ban, Now.AddHours(1));
            data.SetAccessEntry(dropped, AccessList.Ban, default(DateTime));
            data.SetAccessEntry(expired, AccessList.Ban, Now.AddSeconds(-5));
            data.SetAccessEntry(guest, AccessList.Access, Now.AddHours(1));

            data.ReplaceAccessList(AccessList.Ban, new[] { kept, added, kept, expired }.Select(a => Entry(a, AccessList.Ban)), Now);

            Assert.That(data.ParcelAccessList.Where(e => e.Flags == AccessList.Ban).Select(e => e.AgentID), Is.EquivalentTo(new[] { kept, added, expired }), "one entry each");
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == kept).Time, Is.EqualTo(Now.AddHours(1)));
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == added).Time, Is.EqualTo(default(DateTime)));
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == expired).Time, Is.EqualTo(default(DateTime)), "a viewer that sends an agent whose entry ran out puts the agent on the list for good");
            Assert.That(data.IsOnAccessList(guest, AccessList.Access, Now), Is.True);
        }

        // ---- a time a viewer sends (the "ban for N hours" dialog sends the absolute time, in seconds since 1970)

        private static DateTime WireSeconds(DateTime moment)
        {
            return new DateTime(moment.Ticks - moment.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        }

        [Test]
        public void ATimeFromTheViewerIsTheMomentInSecondsSince1970AndZeroIsNoTime()
        {
            Assert.That(LandData.AccessTimeFromWire(0), Is.EqualTo(default(DateTime)));
            Assert.That(LandData.AccessTimeFromWire(-5), Is.EqualTo(default(DateTime)), "a negative number is no time");
            DateTime moment = new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc);
            Assert.That(LandData.AccessTimeFromWire((int)new DateTimeOffset(moment).ToUnixTimeSeconds()), Is.EqualTo(moment));
            Assert.That(LandData.AccessTimeFromWire(1).Kind, Is.EqualTo(DateTimeKind.Utc));
        }

        [Test]
        public void ANewAgentWithATimeInTheFutureIsOnTheListUntilThen()
        {
            LandData data = new LandData();
            UUID agent = UUID.Random();
            DateTime until = WireSeconds(Now.AddHours(5));

            data.ReplaceAccessList(AccessList.Ban, new[] { Entry(agent, AccessList.Ban, until) }, Now);

            Assert.That(data.ParcelAccessList.Single().Time, Is.EqualTo(until));
            Assert.That(data.IsOnAccessList(agent, AccessList.Ban, Now.AddHours(4)), Is.True);
            Assert.That(data.IsOnAccessList(agent, AccessList.Ban, Now.AddHours(6)), Is.False);
        }

        [Test]
        public void ATimeBeyondTheLimitOfTheListIsHeldToIt()
        {
            LandData data = new LandData();
            UUID ban = UUID.Random(), pass = UUID.Random();

            data.ReplaceAccessList(AccessList.Ban, new[] { Entry(ban, AccessList.Ban, Now.AddHours(LandData.MaxBanHours + 500)) }, Now);
            data.ReplaceAccessList(AccessList.Access, new[] { Entry(pass, AccessList.Access, Now.AddHours(LandData.MaxPassHours + 500)) }, Now);

            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == ban).Time, Is.EqualTo(Now.AddHours(LandData.MaxBanHours)), "measured from now");
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == pass).Time, Is.EqualTo(Now.AddHours(LandData.MaxPassHours)));
        }

        [Test]
        public void ATimeThatHasPassedIsNotAddedButAFewSecondsOfSkewIsTheShortestTimedEntry()
        {
            LandData data = new LandData();
            UUID late = UUID.Random(), skewed = UUID.Random(), edge = UUID.Random();

            data.ReplaceAccessList(AccessList.Ban, new[]
            {
                Entry(late, AccessList.Ban, Now.AddSeconds(-(LandData.AccessClockSkewSeconds + 1))),
                Entry(skewed, AccessList.Ban, Now.AddSeconds(-2)),
                Entry(edge, AccessList.Ban, Now.AddSeconds(-LandData.AccessClockSkewSeconds)),
            }, Now);

            Assert.That(data.ParcelAccessList.Any(e => e.AgentID == late), Is.False, "already expired: not added");
            DateTime shortest = Now.AddHours(LandData.MinTimedHours);
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == skewed).Time, Is.EqualTo(shortest));
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == edge).Time, Is.EqualTo(shortest));
        }

        [Test]
        public void ATimeOfNowIsWithinTheSkew()
        {
            LandData data = new LandData();
            UUID agent = UUID.Random();

            data.ReplaceAccessList(AccessList.Ban, new[] { Entry(agent, AccessList.Ban, Now) }, Now);

            Assert.That(data.ParcelAccessList.Single().Time, Is.EqualTo(Now.AddHours(LandData.MinTimedHours)));
        }

        [Test]
        public void AnAgentAlreadyOnTheListKeepsItsEntryWhateverTheViewerEchoes()
        {
            LandData data = new LandData();
            UUID agent = UUID.Random(), forGood = UUID.Random();
            DateTime stored = Now.AddHours(3).AddMilliseconds(250);
            data.SetAccessEntry(agent, AccessList.Ban, stored);
            data.SetAccessEntry(forGood, AccessList.Ban, default(DateTime));

            data.ReplaceAccessList(AccessList.Ban, new[]
            {
                Entry(agent, AccessList.Ban, WireSeconds(stored)),
                Entry(forGood, AccessList.Ban, default(DateTime)),
            }, Now);

            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == agent).Time, Is.EqualTo(stored), "the same second: the stored entry, not the rounded one");
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == forGood).Time, Is.EqualTo(default(DateTime)));
        }

        [Test]
        public void AnAgentAlreadyOnTheListKeepsItsEntryWhenTheViewerSendsNoTimeOrAPastOne()
        {
            LandData data = new LandData();
            UUID none = UUID.Random(), past = UUID.Random();
            data.SetAccessEntry(none, AccessList.Ban, Now.AddHours(3));
            data.SetAccessEntry(past, AccessList.Ban, Now.AddHours(3));

            data.ReplaceAccessList(AccessList.Ban, new[]
            {
                Entry(none, AccessList.Ban),
                Entry(past, AccessList.Ban, Now.AddHours(-1)),
            }, Now);

            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == none).Time, Is.EqualTo(Now.AddHours(3)));
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == past).Time, Is.EqualTo(Now.AddHours(3)));
        }

        [Test]
        public void AnotherTimeInTheFutureFromTheViewerForAnAgentOnTheListWinsAndIsHeldToTheLimit()
        {
            LandData data = new LandData();
            UUID shorter = UUID.Random(), longer = UUID.Random(), beyond = UUID.Random(), forGood = UUID.Random();
            data.SetAccessEntry(shorter, AccessList.Ban, Now.AddHours(10));
            data.SetAccessEntry(longer, AccessList.Ban, Now.AddHours(10));
            data.SetAccessEntry(beyond, AccessList.Ban, Now.AddHours(10));
            data.SetAccessEntry(forGood, AccessList.Ban, default(DateTime));

            data.ReplaceAccessList(AccessList.Ban, new[]
            {
                Entry(shorter, AccessList.Ban, Now.AddHours(1)),
                Entry(longer, AccessList.Ban, Now.AddHours(20)),
                Entry(beyond, AccessList.Ban, Now.AddHours(LandData.MaxBanHours + 5)),
                Entry(forGood, AccessList.Ban, Now.AddHours(2)),
            }, Now);

            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == shorter).Time, Is.EqualTo(Now.AddHours(1)), "the owner editing it");
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == longer).Time, Is.EqualTo(Now.AddHours(20)));
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == beyond).Time, Is.EqualTo(Now.AddHours(LandData.MaxBanHours)));
            Assert.That(data.ParcelAccessList.Single(e => e.AgentID == forGood).Time, Is.EqualTo(Now.AddHours(2)), "an entry for good is given a time the same way");
        }

        [Test]
        public void TheTimeASentEntryHasWasReadFromTheUpdatePacket()
        {
            // the packet handler reads each block's Time through LandData.AccessTimeFromWire, the same conversion the reply is written with
            DateTime moment = WireSeconds(Now.AddHours(7));
            ParcelAccessEntry stored = Entry(UUID.Random(), AccessList.Ban, moment);

            Assert.That(LandData.AccessTimeFromWire(LLClientView.ParcelAccessWireTime(stored)), Is.EqualTo(moment));
        }

        [Test]
        public void OnlyThePassListAndTheBanListCanBeSet()
        {
            LandData data = new LandData();

            data.ReplaceAccessList((AccessList)3, new[] { Entry(UUID.Random(), AccessList.Ban) }, Now);

            Assert.That(data.ParcelAccessList, Is.Empty);
        }

        [Test]
        public void ACopyHoldsTheSameEntriesWithTheirTimes()
        {
            LandData data = new LandData();
            UUID agent = UUID.Random();
            data.SetAccessEntry(agent, AccessList.Ban, Now.AddHours(1));

            LandData copy = data.Copy();
            copy.RemoveAccessEntries(AccessList.Ban);

            Assert.That(data.IsOnAccessList(agent, AccessList.Ban, Now), Is.True, "the copy is a copy");
            Assert.That(data.Copy().ParcelAccessList.Single().Time, Is.EqualTo(Now.AddHours(1)));
        }

        // ---- what a viewer is sent

        [Test]
        public void TheViewerIsSentTheLiveEntriesWithTheirTimeAndANullKeyForAnEmptyList()
        {
            using (PrivacyWorld world = new PrivacyWorld())
            {
                ILandObject parcel = world.Land.GetLandObject(100f, 128f);
                UUID timed = UUID.Random(), forGood = UUID.Random();
                DateTime expires = DateTime.UtcNow.AddHours(2);
                parcel.landData.SetAccessEntry(timed, AccessList.Ban, expires);
                parcel.landData.SetAccessEntry(forGood, AccessList.Ban, default(DateTime));
                parcel.landData.ParcelAccessList.Add(Entry(UUID.Random(), AccessList.Ban, DateTime.UtcNow.AddMinutes(-1)));
                MockClientAPI viewer = new MockClientAPI { AgentId = UUID.Random(), Scene = world.Scene };

                parcel.sendAccessList((uint)(AccessList.Access | AccessList.Ban), viewer);

                Assert.That(viewer.SentLandAccessLists, Has.Count.EqualTo(2));
                List<ParcelAccessEntry> pass = viewer.SentLandAccessLists.Single(c => c.Key == (uint)AccessList.Access).Value;
                List<ParcelAccessEntry> bans = viewer.SentLandAccessLists.Single(c => c.Key == (uint)AccessList.Ban).Value;
                Assert.That(pass.Select(e => e.AgentID), Is.EqualTo(new[] { UUID.Zero }), "nobody: the null key");
                Assert.That(bans.Select(e => e.AgentID), Is.EquivalentTo(new[] { timed, forGood }), "the one that ran out is not sent");
                Assert.That(LandData.AccessExpiryUtc(bans.Single(e => e.AgentID == timed)), Is.EqualTo(expires).Within(TimeSpan.FromSeconds(1)));
            }
        }

        [Test]
        public void TheTimeOnTheWireIsTheMomentInSecondsSince1970AndZeroForNoTime()
        {
            Assert.That(LLClientView.ParcelAccessWireTime(Entry(UUID.Random(), AccessList.Ban)), Is.EqualTo(0));
            Assert.That(LLClientView.ParcelAccessWireTime(Entry(UUID.Random(), AccessList.Ban, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc))), Is.EqualTo((int)new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds()));
            Assert.That(LLClientView.ParcelAccessWireTime(Entry(UUID.Random(), AccessList.Ban, new DateTime(2200, 1, 1, 0, 0, 0, DateTimeKind.Utc))), Is.EqualTo(int.MaxValue), "past what 32 bits hold");
            Assert.That(LLClientView.ParcelAccessWireTime(Entry(UUID.Random(), AccessList.Ban, new DateTime(1969, 1, 1, 0, 0, 0, DateTimeKind.Utc))), Is.EqualTo(1), "never 0: that is no time");
        }

        // ---- the eject-and-ban of the parcel's owner

        [Test]
        public void ABanFromTheEjectDialogIsForGoodReplacesAScriptsAndGoesThroughTheLandUpdate()
        {
            using (PrivacyWorld world = new PrivacyWorld())
            {
                world.Scene.Permissions.OnBypassPermissions += () => false;
                PrivacyWorld.Avatar target = world.AddAvatar(new Vector3(100f, 128f, 30f));
                ILandObject parcel = world.Land.GetLandObject(100f, 128f);
                parcel.landData.SetAccessEntry(target.Id, AccessList.Ban, DateTime.UtcNow.AddHours(2));
                int updates = 0;
                world.Scene.EventManager.OnLandObjectAdded += p => updates++;

                bool banned = world.Land.BanUser(new MockClientAPI { AgentId = UUID.Random(), Scene = world.Scene }, parcel, target.Presence);

                Assert.That(banned, Is.True);
                Assert.That(updates, Is.EqualTo(1), "stored, as any change of the list");
                Assert.That(parcel.isBannedFromLand(target.Id), Is.True);
                Assert.That(world.Land.GetLandObject(100f, 128f).landData.ParcelAccessList.Single().Time, Is.EqualTo(default(DateTime)), "for good, one entry");
            }
        }

        // ---- the form of an entry in the database

        private static IDataReader Row(object expires)
        {
            DataTable table = new DataTable();
            table.Columns.Add("AccessUUID", typeof(string));
            table.Columns.Add("Flags", typeof(int));
            table.Columns.Add("Expires", typeof(long));
            table.Rows.Add(UUID.Random().ToString(), (int)AccessList.Ban, expires ?? DBNull.Value);
            IDataReader reader = table.CreateDataReader();
            Assert.That(reader.Read(), Is.True);
            return reader;
        }

        [Test]
        public void ANullExpiresIsAnEntryWithNoTimeAndANumberIsTheMomentInSeconds()
        {
            using (IDataReader none = Row(null))
                Assert.That(MySQLDataStore.BuildLandAccessData(none).Time, Is.EqualTo(default(DateTime)));

            long seconds = new DateTimeOffset(2026, 12, 9, 6, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            using (IDataReader timed = Row(seconds))
                Assert.That(LandData.AccessExpiryUtc(MySQLDataStore.BuildLandAccessData(timed)), Is.EqualTo(new DateTime(2026, 12, 9, 6, 0, 0, DateTimeKind.Utc)));
        }

        [Test]
        public void TheExpiresParameterIsNullForNoTimeAndTheMomentInSecondsOtherwise()
        {
            using (MySqlCommand none = new MySqlCommand())
            {
                MySQLDataStore.FillLandAccessCommand(none, Entry(UUID.Random(), AccessList.Ban), UUID.Random());
                Assert.That(none.Parameters["Expires"].Value, Is.EqualTo(DBNull.Value));
            }

            using (MySqlCommand timed = new MySqlCommand())
            {
                MySQLDataStore.FillLandAccessCommand(timed, Entry(UUID.Random(), AccessList.Ban, new DateTime(2026, 12, 9, 6, 0, 0, DateTimeKind.Utc)), UUID.Random());
                Assert.That(timed.Parameters["Expires"].Value, Is.EqualTo(new DateTimeOffset(2026, 12, 9, 6, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds()));
            }
        }
    }
}
