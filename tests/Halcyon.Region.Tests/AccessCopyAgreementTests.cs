using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The copy answers as the region that owns the ground (ADR 0050 points 3 and 4, handoff brief 63d-c stage C2). For every row of the ADR's table of inputs that is copied, or is the avatar's own fact, there is an avatar
    /// and a position where the owning region's own answer (<c>AuthorizeUserInRegion</c>, then <c>AuthorizeUserInParcel</c> at the position) is "refused" for that reason and one where it is "allowed", and the copy
    /// built from that region gives the same answer. The copy mirrors the owner's checks as they are, the ones that look like bugs included, and is never more permissive.
    /// </summary>
    [TestFixture]
    public class AccessCopyAgreementTests
    {
        /// <summary>One state of the region and the avatar asked about: arranged on the region, answered "allowed" or refused for a reason.</summary>
        public sealed class Row
        {
            public string Name;
            public Func<AccessCopyWorld, UUID> Arrange;   // arranges the region; answers the avatar to ask about
            public AccessDecision Expected;
            public float Z = AccessCopyWorld.Z;
            public override string ToString() { return Name; }
        }

        private static Row Allowed(string name, Func<AccessCopyWorld, UUID> arrange, float z = AccessCopyWorld.Z)
        {
            return new Row { Name = name + " (allowed)", Arrange = arrange, Expected = AccessDecision.Allowed, Z = z };
        }

        private static Row Refused(string name, AccessDecision reason, Func<AccessCopyWorld, UUID> arrange, float z = AccessCopyWorld.Z)
        {
            return new Row { Name = name + " (refused: " + reason + ")", Arrange = arrange, Expected = reason, Z = z };
        }

        private static UUID Banned(AccessCopyWorld w, DateTime? until = null)
        {
            UUID avatar = UUID.Random();
            w.Band.landData.SetAccessEntry(avatar, AccessList.Ban, until ?? default(DateTime));
            return avatar;
        }

        private static UUID OnTheListOfAPrivateEstate(AccessCopyWorld w)
        {
            w.Estate.PublicAccess = false;
            return UUID.Random();
        }

        private static UUID KeptOutByTheAccessList(AccessCopyWorld w)
        {
            w.Band.landData.Flags |= (uint)ParcelFlags.UseAccessList;
            return UUID.Random();
        }

        private static UUID RaisedPlateau(AccessCopyWorld w, double height)
        {
            w.SetGround(0, 90, 12, 118, height);   // the vertices of the band's cell and every cell round it: the ground is one height under the position
            return UUID.Random();
        }

        public static IEnumerable<Row> Rows()
        {
            // ---- the region's rules (AuthorizeUserInRegion)

            yield return Allowed("an avatar nothing is held against", w => UUID.Random());
            yield return Refused("estate ban", AccessDecision.EstateBanned, w => { UUID a = UUID.Random(); w.Estate.AddBan(new EstateBan { BannedUserID = a }); return a; });
            yield return Refused("estate ban of the estate owner (the owner's check has no exemption)", AccessDecision.EstateBanned, w =>
            {
                UUID a = UUID.Random();
                w.Estate.EstateOwner = a;
                w.Estate.AddBan(new EstateBan { BannedUserID = a });
                return a;
            });
            yield return Refused("region blacklist", AccessDecision.Blacklisted, w => { UUID a = UUID.Random(); w.Blacklist(a); return a; });
            yield return Refused("blacklisted and estate-listed: the blacklist first", AccessDecision.Blacklisted, w => { UUID a = UUID.Random(); w.Blacklist(a); w.Estate.AddAccess(a); return a; });

            yield return Refused("product access: Plus only, an ordinary account", AccessDecision.ProductAccess, w =>
            {
                w.RestrictToPlusAccounts();
                UUID a = UUID.Random();
                w.SetProfile(a, "Normal");
                return a;
            });
            yield return Allowed("product access: Plus only, a Plus account", w =>
            {
                w.RestrictToPlusAccounts();
                UUID a = UUID.Random();
                w.SetProfile(a, "plus");
                return a;
            });
            yield return Allowed("product access: Plus only, a founding member", w =>
            {
                w.RestrictToPlusAccounts();
                UUID a = UUID.Random();
                w.SetProfile(a, "Founding Member");
                return a;
            });
            yield return Refused("product access: Plus only, an account the user server does not know", AccessDecision.ProductAccess, w => { w.RestrictToPlusAccounts(); return UUID.Random(); });
            yield return Refused("product access first: a Plus-only region refuses an account the private estate lists", AccessDecision.ProductAccess, w =>
            {
                w.RestrictToPlusAccounts();
                w.Estate.PublicAccess = false;
                UUID a = UUID.Random();
                w.SetProfile(a, "Normal");
                w.Estate.AddAccess(a);
                return a;
            });

            yield return Refused("a private estate, the avatar not on any list", AccessDecision.NotOnEstateList, OnTheListOfAPrivateEstate);
            yield return Allowed("a private estate, the avatar on the access list", w => { UUID a = OnTheListOfAPrivateEstate(w); w.Estate.AddAccess(a); return a; });
            yield return Allowed("a private estate, the avatar in an estate group", w =>
            {
                UUID a = OnTheListOfAPrivateEstate(w);
                UUID group = UUID.Random();
                w.Estate.AddGroup(group);
                w.JoinGroup(a, group);
                return a;
            });
            yield return Refused("a private estate, the avatar in a group the estate does not list", AccessDecision.NotOnEstateList, w =>
            {
                UUID a = OnTheListOfAPrivateEstate(w);
                w.Estate.AddGroup(UUID.Random());
                w.JoinGroup(a, UUID.Random());
                return a;
            });
            yield return Allowed("a private estate, the estate owner", w => { UUID a = OnTheListOfAPrivateEstate(w); w.Estate.EstateOwner = a; return a; });
            yield return Allowed("a private estate, an estate manager", w => { UUID a = OnTheListOfAPrivateEstate(w); w.Estate.AddEstateManager(a); return a; });
            yield return Refused("a private estate, the master avatar (the region check lists the estate's own people only)", AccessDecision.NotOnEstateList, w => { UUID a = OnTheListOfAPrivateEstate(w); w.Scene.RegionInfo.MasterAvatarAssignedUUID = a; return a; });
            yield return Refused("a private estate, the owner's partner (the same)", AccessDecision.NotOnEstateList, w =>
            {
                UUID a = OnTheListOfAPrivateEstate(w);
                UUID owner = UUID.Random();
                w.Estate.EstateOwner = owner;
                w.SetProfile(owner, "", a);
                return a;
            });
            yield return Allowed("a public estate, nobody listed", w => UUID.Random());

            yield return Allowed("StrictAccessControl off: a private estate, the avatar on no list", w => { UUID a = OnTheListOfAPrivateEstate(w); w.Scene.m_strictAccessControl = false; return a; });
            yield return Allowed("StrictAccessControl off: an estate-banned avatar", w => { UUID a = UUID.Random(); w.Estate.AddBan(new EstateBan { BannedUserID = a }); w.Scene.m_strictAccessControl = false; return a; });
            yield return Refused("StrictAccessControl off does not lift a parcel's ban", AccessDecision.ParcelBanned, w => { UUID a = Banned(w); w.Scene.m_strictAccessControl = false; return a; });
            yield return Allowed("the permission bypass: a private estate, the avatar on no list", w => { UUID a = OnTheListOfAPrivateEstate(w); w.Bypass = true; return a; });
            yield return Allowed("the permission bypass: a banned avatar", w => { UUID a = Banned(w); w.Bypass = true; return a; });

            // ---- the parcel's rules (AuthorizeUserInParcel, isBannedFromLand and isRestrictedFromLand)

            yield return Refused("parcel ban", AccessDecision.ParcelBanned, w => Banned(w));
            yield return Refused("parcel ban that runs for another hour", AccessDecision.ParcelBanned, w => Banned(w, DateTime.UtcNow.AddHours(1)));
            yield return Allowed("parcel ban that has run out", w => Banned(w, DateTime.UtcNow.AddMinutes(-5)));
            yield return Allowed("parcel ban of another avatar", w => { Banned(w); return UUID.Random(); });
            yield return Allowed("parcel ban, the parcel's owner on it", w =>
            {
                UUID owner = w.Band.landData.OwnerID;
                w.Band.landData.SetAccessEntry(owner, AccessList.Ban, default(DateTime));
                return owner;
            });
            yield return Allowed("parcel ban, an estate manager on it", w => { UUID a = Banned(w); w.Estate.AddEstateManager(a); return a; });
            yield return Allowed("parcel ban, the estate owner on it", w => { UUID a = Banned(w); w.Estate.EstateOwner = a; return a; });
            yield return Allowed("parcel ban, the master avatar on it", w => { UUID a = Banned(w); w.Scene.RegionInfo.MasterAvatarAssignedUUID = a; return a; });
            yield return Allowed("parcel ban, the estate owner's partner on it", w =>
            {
                UUID a = Banned(w);
                UUID owner = UUID.Random();
                w.Estate.EstateOwner = owner;
                w.SetProfile(owner, "", a);
                return a;
            });

            yield return Refused("parcel access list: the avatar is not on it", AccessDecision.ParcelNotOnList, KeptOutByTheAccessList);
            yield return Allowed("parcel access list: the avatar is on it", w => { UUID a = KeptOutByTheAccessList(w); w.Band.landData.SetAccessEntry(a, AccessList.Access, default(DateTime)); return a; });
            yield return Allowed("parcel access list: the avatar's pass runs for another hour", w => { UUID a = KeptOutByTheAccessList(w); w.Band.landData.SetAccessEntry(a, AccessList.Access, DateTime.UtcNow.AddHours(1)); return a; });
            yield return Refused("parcel access list: the avatar's pass has run out", AccessDecision.ParcelNotOnList, w => { UUID a = KeptOutByTheAccessList(w); w.Band.landData.SetAccessEntry(a, AccessList.Access, DateTime.UtcNow.AddMinutes(-5)); return a; });
            yield return Refused("parcel access list: the avatar is on the ban list, not the pass list", AccessDecision.ParcelBanned, w => { UUID a = KeptOutByTheAccessList(w); w.Band.landData.SetAccessEntry(a, AccessList.Ban, default(DateTime)); return a; });
            yield return Allowed("parcel access list: the parcel's owner", w => { KeptOutByTheAccessList(w); return w.Band.landData.OwnerID; });
            yield return Allowed("parcel access list: an estate manager", w => { UUID a = KeptOutByTheAccessList(w); w.Estate.AddEstateManager(a); return a; });
            yield return Allowed("parcel access list: the master avatar", w => { UUID a = KeptOutByTheAccessList(w); w.Scene.RegionInfo.MasterAvatarAssignedUUID = a; return a; });
            yield return Allowed("parcel access list: the flag is off, the avatar is on no list", w => UUID.Random());
            yield return Allowed("parcel access list: the permission bypass", w => { UUID a = KeptOutByTheAccessList(w); w.Bypass = true; return a; });

            yield return Allowed("access group: a member of the parcel's group", w =>
            {
                UUID a = KeptOutByTheAccessList(w);
                UUID group = UUID.Random();
                w.Band.landData.GroupID = group;
                w.Band.landData.Flags |= (uint)ParcelFlags.UseAccessGroup;
                w.JoinGroup(a, group);
                return a;
            });
            yield return Refused("access group: not a member of the parcel's group", AccessDecision.ParcelNotOnList, w =>
            {
                UUID a = KeptOutByTheAccessList(w);
                w.Band.landData.GroupID = UUID.Random();
                w.Band.landData.Flags |= (uint)ParcelFlags.UseAccessGroup;
                w.JoinGroup(a, UUID.Random());
                return a;
            });
            yield return Refused("access group: the flag is off, so the group does not open the parcel", AccessDecision.ParcelNotOnList, w =>
            {
                UUID a = KeptOutByTheAccessList(w);
                UUID group = UUID.Random();
                w.Band.landData.GroupID = group;
                w.JoinGroup(a, group);
                return a;
            });
            yield return Allowed("a group-owned parcel: a member of its group", w =>
            {
                UUID a = KeptOutByTheAccessList(w);
                UUID group = UUID.Random();
                w.Band.landData.GroupID = group;
                w.Band.landData.IsGroupOwned = true;
                w.JoinGroup(a, group);
                return a;
            });
            yield return Refused("a group-owned parcel: not a member", AccessDecision.ParcelNotOnList, w =>
            {
                UUID a = KeptOutByTheAccessList(w);
                w.Band.landData.GroupID = UUID.Random();
                w.Band.landData.IsGroupOwned = true;
                return a;
            });
            yield return Refused("a group-owned parcel: no group set", AccessDecision.ParcelNotOnList, w =>
            {
                UUID a = KeptOutByTheAccessList(w);
                w.Band.landData.IsGroupOwned = true;
                return a;
            });

            // the flags the owner's checks never read: stored, and no part of the answer
            yield return Allowed("a flag that is never read: UsePassList, the avatar on no list", w => { w.Band.landData.Flags |= (uint)ParcelFlags.UsePassList; return UUID.Random(); });
            yield return Refused("a flag that is never read: UseBanList off, a ban counts all the same", AccessDecision.ParcelBanned, w => { w.Band.landData.Flags &= ~(uint)ParcelFlags.UseBanList; return Banned(w); });
            yield return Allowed("a flag that is never read: DenyAnonymous", w => { w.Band.landData.Flags |= (uint)ParcelFlags.DenyAnonymous; return UUID.Random(); });
            yield return Allowed("a flag that is never read: DenyAgeUnverified", w => { w.Band.landData.Flags |= (uint)ParcelFlags.DenyAgeUnverified; return UUID.Random(); });

            // ---- below and above the height of the rule, over ground that is not the flat 21 m (TestBelowHeightLimit)

            yield return Refused("an access list over raised ground: 10 m above it", AccessDecision.ParcelNotOnList, w => { RaisedPlateau(w, 100); return KeptOutByTheAccessList(w); }, z: 110f);
            yield return Refused("an access list over raised ground: 49 m above it", AccessDecision.ParcelNotOnList, w => { RaisedPlateau(w, 100); return KeptOutByTheAccessList(w); }, z: 149f);
            yield return Allowed("an access list over raised ground: 51 m above it", w => { RaisedPlateau(w, 100); return KeptOutByTheAccessList(w); }, z: 151f);
            yield return Refused("an access list over raised ground: still inside the 50 m of the raised ground (and over the flat ground's 71 m)", AccessDecision.ParcelNotOnList, w => { RaisedPlateau(w, 100); return KeptOutByTheAccessList(w); }, z: 100.5f);
            yield return Refused("a ban over raised ground: 4000 m above the sea", AccessDecision.ParcelBanned, w => { RaisedPlateau(w, 100); return Banned(w); }, z: 4000f);
            yield return Refused("a ban over raised ground: 4900 m (inside the 5000 m over the ground at 100 m)", AccessDecision.ParcelBanned, w => { RaisedPlateau(w, 100); return Banned(w); }, z: 4900f);
            yield return Allowed("a ban: above 5000 m nothing is restricted", w => Banned(w), z: 5001f);
            yield return Refused("a ban over the flat ground: 4900 m", AccessDecision.ParcelBanned, w => Banned(w), z: 4900f);
            yield return Allowed("an access list over the flat ground: 51 m above it", w => KeptOutByTheAccessList(w), z: PrivacyWorld.Ground + 51f);
            yield return Refused("an access list over the flat ground: 49 m above it", AccessDecision.ParcelNotOnList, w => KeptOutByTheAccessList(w), z: PrivacyWorld.Ground + 49f);
            yield return Refused("a ban, an avatar below the ground", AccessDecision.ParcelBanned, w => Banned(w), z: -5f);
        }

        public static IEnumerable<TestCaseData> RowCases()
        {
            foreach (Row row in Rows())
                yield return new TestCaseData(row).SetName(row.Name);
        }

        private AccessCopyWorld m_world;

        [SetUp]
        public void SetUp()
        {
            m_world = new AccessCopyWorld();
        }

        [TearDown]
        public void TearDown()
        {
            m_world.Dispose();
        }

        [TestCaseSource(nameof(RowCases))]
        public void TheCopyAnswersAsTheOwningRegionDoes(Row row)
        {
            UUID avatar = row.Arrange(m_world);

            bool owner = m_world.OwnerAllows(avatar, z: row.Z);
            AccessDecision copy = m_world.CopyAnswer(avatar, z: row.Z);

            Assert.That(owner, Is.EqualTo(row.Expected == AccessDecision.Allowed), "the row's own claim about the owning region's answer");
            Assert.That(copy, Is.EqualTo(row.Expected), "the copy built from that region");
        }

        [Test]
        public void EveryRowOfTheTableIsAskedBothWays()
        {
            // a guard on the table itself: each reason that the copy can give is in the rows as a refusal and as an allowance somewhere
            List<Row> rows = Rows().ToList();
            foreach (AccessDecision reason in new[] { AccessDecision.Blacklisted, AccessDecision.EstateBanned, AccessDecision.ProductAccess, AccessDecision.NotOnEstateList, AccessDecision.ParcelBanned, AccessDecision.ParcelNotOnList })
                Assert.That(rows.Any(r => r.Expected == reason), Is.True, reason.ToString());
            Assert.That(rows.Count(r => r.Expected == AccessDecision.Allowed), Is.GreaterThan(20));
        }

        // ---- the parts of the answer that are the avatar's own, made by the holder

        [Test]
        public void ABotIsAskedAboutItsOwnerToo()
        {
            // the owner's DenyParcelAccess asks about a bot's owner as well as the bot
            AccessCopyWorld world = m_world;
            PrivacyWorld.Avatar bot = world.World.AddAvatar(new Vector3(100f, 128f, 30f));
            UUID botOwner = UUID.Random();
            bot.Presence.IsBot = true;
            bot.Presence.OwnerID = botOwner;
            world.Band.landData.SetAccessEntry(botOwner, AccessList.Ban, default(DateTime));

            bool owner = world.OwnerAllows(bot.Id);
            AccessDecision copy = world.CopyAnswer(bot.Id);

            Assert.That(owner, Is.False, "the owner refuses a bot whose owner is banned");
            Assert.That(copy, Is.EqualTo(AccessDecision.ParcelBanned));
        }

        [Test]
        public void ANonBotIsNotAskedAboutAnOwnerItHasNot()
        {
            PrivacyWorld.Avatar walker = m_world.World.AddAvatar(new Vector3(100f, 128f, 30f));
            walker.Presence.OwnerID = UUID.Random();
            m_world.Band.landData.SetAccessEntry(walker.Presence.OwnerID, AccessList.Ban, default(DateTime));

            Assert.That(m_world.OwnerAllows(walker.Id), Is.True);
            Assert.That(m_world.CopyAnswer(walker.Id), Is.EqualTo(AccessDecision.Allowed));
        }

        // ---- an entry runs out while the copy is held: no push is due, the holder compares the times itself

        [Test]
        public void AnEntryThatRunsOutAfterTheSnapshotWasMadeStopsCountingAtItsTimeAndNeedsNoPush()
        {
            UUID banned = UUID.Random(), passed = UUID.Random();
            DateTime until = DateTime.UtcNow.AddHours(1);
            m_world.Band.landData.SetAccessEntry(banned, AccessList.Ban, until);
            m_world.Band.landData.SetAccessEntry(passed, AccessList.Access, until);
            m_world.Band.landData.Flags |= (uint)ParcelFlags.UseAccessList;
            AccessSnapshot snapshot = m_world.Scene.BuildAccessSnapshot(-1, 0);

            AccessDecision Ask(UUID who, DateTime at) => AccessRules.Evaluate(snapshot, m_world.Scene.AccessAvatarFor(who), AccessCopyWorld.X, AccessCopyWorld.Y, AccessCopyWorld.Z, at);

            Assert.That(Ask(banned, until.AddMinutes(-1)), Is.EqualTo(AccessDecision.ParcelBanned));
            Assert.That(Ask(banned, until), Is.EqualTo(AccessDecision.ParcelNotOnList), "at the moment it stops counting it is absent (IsExpired: the time is reached), and the parcel's access list keeps the avatar out");
            Assert.That(Ask(banned, until.AddMinutes(1)), Is.EqualTo(AccessDecision.ParcelNotOnList));
            Assert.That(Ask(passed, until.AddMinutes(-1)), Is.EqualTo(AccessDecision.Allowed));
            Assert.That(Ask(passed, until.AddMinutes(1)), Is.EqualTo(AccessDecision.ParcelNotOnList), "a pass that has run out no longer lets the avatar in");
        }

        [Test]
        public void TheCopysExpiryRuleIsTheLandDatasForEveryEntryAndMoment()
        {
            DateTime now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
            foreach (DateTime time in new[] { default(DateTime), now.AddTicks(-1), now, now.AddTicks(1), now.AddDays(1), now.AddDays(-1), now.ToLocalTime().AddHours(1) })
            {
                ParcelAccessEntry entry = new ParcelAccessEntry { AgentID = UUID.Random(), Flags = AccessList.Ban, Time = time };
                AccessCopyEntry copy = new AccessCopyEntry(entry.AgentID, LandData.AccessExpiryUtc(entry).Ticks);

                Assert.That(copy.Counts(now), Is.EqualTo(!LandData.IsExpired(entry, now)), time.ToString("o"));
            }
        }

        // ---- never more permissive

        [Test]
        public void AGodLevelAccountTheOwnerAllowsIsRefusedByTheCopyWhereAListWouldRefuseIt()
        {
            UUID god = UUID.Random();
            m_world.Gods.Add(god);
            m_world.Estate.PublicAccess = false;

            Assert.That(m_world.OwnerAllows(god), Is.True, "the owner lets a god in whatever the lists say");
            Assert.That(m_world.CopyAnswer(god), Is.EqualTo(AccessDecision.NotOnEstateList), "the copy does not know the owning region's permission settings: it never allows on god level");
        }

        [Test]
        public void AGodLevelAccountOnAListIsAllowedByTheCopyAsAnyone()
        {
            UUID god = UUID.Random();
            m_world.Gods.Add(god);
            m_world.Estate.PublicAccess = false;
            m_world.Estate.AddAccess(god);

            Assert.That(m_world.CopyAnswer(god), Is.EqualTo(AccessDecision.Allowed));
        }

        [Test]
        public void APresenceWithAGodLevelAboveZeroIsLetOntoABannedParcelByTheOwnerAndNotByTheCopy()
        {
            // AllowAccessEstatewide: "never deny grid gods in godmode", read from a presence in the owning region: not a fact the copy has
            PrivacyWorld.Avatar god = m_world.World.AddAvatar(new Vector3(100f, 128f, 30f));
            m_world.SetGodLevel(god.Presence, 200f);
            m_world.Band.landData.SetAccessEntry(god.Id, AccessList.Ban, default(DateTime));

            Assert.That(m_world.OwnerAllows(god.Id), Is.True);
            Assert.That(m_world.CopyAnswer(god.Id), Is.EqualTo(AccessDecision.ParcelBanned));
        }

        [Test]
        public void TheCopyUsesTheHighestGroundOfTheCellSoItRefusesAboveASlopeWhereTheOwnerAllows()
        {
            // the owner interpolates between the vertices at the position; the copy has the highest vertex of the whole cell (the vertices 0 to 4 on each axis)
            UUID avatar = KeptOutAt(m_world);
            m_world.SetGround(4, 100, 4, 100, 100.0);   // a spike at the cell's far corner, away from the vertices (1, 100) to (2, 101) the position lies between
            float z = 100f;   // 79 m above the owner's ground there, 0 m above the spike

            Assert.That(m_world.OwnerAllows(avatar, z: z), Is.True, "over the owner's ground the avatar is above the 50 m");
            Assert.That(m_world.CopyAnswer(avatar, z: z), Is.EqualTo(AccessDecision.ParcelNotOnList), "the copy's ground is the spike");
        }

        private static UUID KeptOutAt(AccessCopyWorld w)
        {
            w.Band.landData.Flags |= (uint)ParcelFlags.UseAccessList;
            return UUID.Random();
        }

        [Test]
        public void OverRandomGroundTheCopyNeverAllowsWhereTheOwnerRefuses()
        {
            Random random = new Random(1210);
            int refusedMoreThanOwner = 0;
            for (int round = 0; round < 40; round++)
            {
                using (AccessCopyWorld world = new AccessCopyWorld())
                {
                    for (int x = 0; x <= 12; x++)
                        for (int y = 90; y <= 118; y++)
                            world.Scene.Heightmap[x, y] = 10.0 + random.NextDouble() * 120.0;
                    UUID banned = UUID.Random(), restricted = UUID.Random();
                    world.Band.landData.SetAccessEntry(banned, AccessList.Ban, default(DateTime));
                    world.Band.landData.Flags |= (uint)ParcelFlags.UseAccessList;

                    for (int probe = 0; probe < 25; probe++)
                    {
                        float x = (float)(random.NextDouble() * 3.99), y = 96f + (float)(random.NextDouble() * 15.99), z = (float)(random.NextDouble() * 250.0);
                        foreach (UUID avatar in new[] { banned, restricted })
                        {
                            bool owner = world.OwnerAllows(avatar, x, y, z);
                            bool copy = world.CopyAnswer(avatar, x, y, z) == AccessDecision.Allowed;
                            Assert.That(copy && !owner, Is.False, "the copy allowed what the region refuses at (" + x + ", " + y + ", " + z + ")");
                            if (owner && !copy)
                                refusedMoreThanOwner++;
                        }
                    }
                }
            }
            Assert.That(refusedMoreThanOwner, Is.GreaterThan(0), "over rough ground the copy refuses a little more than the owner, as the ADR says");
        }
    }
}
