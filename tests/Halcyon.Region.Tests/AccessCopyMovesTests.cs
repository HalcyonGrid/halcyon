using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The copy moves (ADR 0050 point 4, handoff brief 63d-c stage C3): two regions of one process, each a real region on its own socket, the east one holding a copy of the west one's edge. A neighbour coming up gets
    /// the snapshot; a change of anything it holds is pushed within the gathering second and no more than once a second; the holder asks for the version every ten seconds and takes the answer; a copy not confirmed
    /// for thirty seconds, or whose region goes down, is dropped; a neighbour of the previous minor answers 404 and is left alone until it comes up again; and none of it is stored or logged. The clock is driven: no sleeps.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class AccessCopyMovesTests
    {
        private AccessCopyPair m_pair;
        private Scene m_west;       // the owner of the edge land
        private Scene m_east;       // the holder of the copy
        private ulong m_westHandle;
        private ulong m_eastHandle;
        private ILandObject m_edge; // the west region's parcel over the cells (62 to 63, 24 to 27): the band that faces the east region
        private readonly List<UUID> m_blacklisted = new List<UUID>();
        private LogCapture m_log;

        [SetUp]
        public void SetUp()
        {
            m_log = new LogCapture(Level.All);
            m_terrain = null;   // the fixture's one instance runs every test: a terrain module is of one region
            Build(new AccessCopyPair());
        }

        private void Build(AccessCopyPair pair)
        {
            m_pair = pair;
            m_west = pair.West.Scene;
            m_east = pair.East.Scene;
            m_westHandle = m_west.RegionInfo.RegionHandle;
            m_eastHandle = m_east.RegionInfo.RegionHandle;
            m_edge = pair.West.Parcel(248, 96, 256, 112);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (UUID id in m_blacklisted)
                m_west.RemoveBlacklistEntry(BlacklistKind.User, id, null, out _);
            m_pair.Dispose();
            m_log.Dispose();
        }

        private static void Pump(Scene scene)
        {
            AccessCopyPair.Pump(scene);
        }

        private AccessCopyService WestService { get { return m_west.AccessCopyService; } }

        private AccessCopyService EastService { get { return m_east.AccessCopyService; } }

        private AccessSnapshot HeldByEast()
        {
            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out AccessSnapshot held), Is.True, "the east region holds a copy of the west one");
            return held;
        }

        /// <summary>Whether the east region's copy lets the avatar stand over the west region's band.</summary>
        private bool EastAllows(UUID avatar)
        {
            return m_east.MayOccupy(avatar, m_pair.OverWestsBand());
        }

        private void Update(Action<LandData> change)
        {
            LandData changed = m_edge.landData.Copy();
            change(changed);
            m_pair.West.World.Land.UpdateLandObject(m_edge.landData.LocalID, changed);
        }

        /// <summary>The first push, and the clock moved past the gathering second, so that the next change is due at once.</summary>
        private void FirstPush()
        {
            Pump(m_west);
            m_pair.Advance(2000);
        }

        // ---- a neighbour coming up

        [Test]
        public void ANeighbourComingUpGetsASnapshot()
        {
            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.False, "nothing is sent until the region's timer runs");

            Pump(m_west);

            AccessSnapshot held = HeldByEast();
            Assert.That(held.RegionHandle, Is.EqualTo(m_westHandle));
            Assert.That((held.FacingX, held.FacingY), Is.EqualTo((1, 0)), "the band that faces the east region");
            Assert.That(WestService.PushesSent, Is.EqualTo(1));
            Assert.That(EastService.PushesTaken, Is.EqualTo(1));
        }

        [Test]
        public void TheCopyIsHeldFromTheFirstPushAndAnswersFromIt()
        {
            UUID banned = UUID.Random();
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(banned, AccessList.Ban, default(DateTime)); return true; });

            Pump(m_west);

            Assert.That(EastAllows(banned), Is.False);
            Assert.That(EastAllows(UUID.Random()), Is.True);
        }

        [Test]
        public void EachRegionPushesToTheOtherAndNobodyElse()
        {
            Pump(m_west);
            Pump(m_east);

            Assert.That(m_west.AccessCopies.TryGet(m_eastHandle, out AccessSnapshot westHolds), Is.True);
            Assert.That((westHolds.FacingX, westHolds.FacingY), Is.EqualTo((-1, 0)));
            Assert.That(WestService.PushesSent, Is.EqualTo(1));
            Assert.That(EastService.PushesSent, Is.EqualTo(1));
        }

        [Test]
        public void TheSnapshotCarriesTheRegionsRealStartTime()
        {
            Pump(m_west);

            Assert.That(HeldByEast().StartedUtcTicks, Is.EqualTo(m_west.AccessStartedUtcTicks));
            Assert.That(m_west.AccessStartedUtcTicks, Is.GreaterThan(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks));
            Assert.That(m_west.AccessStartedUtcTicks, Is.LessThanOrEqualTo(DateTime.UtcNow.Ticks));
        }

        [Test]
        public void ARegionStartedLaterHasALaterStart()
        {
            using (AccessCopyWorld later = new AccessCopyWorld(1002, 1000))
                Assert.That(later.Scene.AccessStartedUtcTicks, Is.GreaterThan(m_west.AccessStartedUtcTicks));
        }

        [Test]
        public void ANeighbourThatComesBackIsSentTheSnapshotAgain()
        {
            Pump(m_west);
            Assert.That(WestService.PushesSent, Is.EqualTo(1));

            // the east region goes down (its copy of the west one is gone with it) and comes up again
            m_pair.Announce(m_west, m_east, "regiondown");
            m_east.AccessCopies.Drop(m_westHandle);
            m_pair.Announce(m_west, m_east, "regionup");
            Pump(m_west);

            Assert.That(WestService.PushesSent, Is.EqualTo(2), "nothing changed, and the neighbour has nothing: it is sent the snapshot all the same");
            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.True);
        }

        [Test]
        public void ANeighbourThatIsNotSentToTwiceWithNothingChangedIsLeftAlone()
        {
            Pump(m_west);
            m_pair.Advance(2000);
            Pump(m_west);
            m_pair.Advance(2000);
            Pump(m_west);

            Assert.That(WestService.PushesSent, Is.EqualTo(1));
        }

        // ---- every kind of change is pushed

        public static IEnumerable<TestCaseData> Changes()
        {
            // name, what is arranged before the first push, what changes after it
            yield return Change("a ban added", (t, a) => { }, (t, a) => t.m_edge.ChangeAccessList(d => { d.SetAccessEntry(a, AccessList.Ban, default(DateTime)); return true; }));
            yield return Change("a ban with a time added", (t, a) => { }, (t, a) => t.m_edge.ChangeAccessList(d => { d.SetAccessEntry(a, AccessList.Ban, DateTime.UtcNow.AddHours(4)); return true; }));
            yield return Change("a ban removed", (t, a) => t.m_edge.ChangeAccessList(d => { d.SetAccessEntry(a, AccessList.Ban, default(DateTime)); return true; }), (t, a) => t.m_edge.ChangeAccessList(d => d.RemoveAccessEntry(a, AccessList.Ban)));
            yield return Change("a pass added", (t, a) => { }, (t, a) => t.m_edge.ChangeAccessList(d => { d.SetAccessEntry(a, AccessList.Access, default(DateTime)); return true; }));
            yield return Change("a pass removed", (t, a) => t.m_edge.ChangeAccessList(d => { d.SetAccessEntry(a, AccessList.Access, default(DateTime)); return true; }), (t, a) => t.m_edge.ChangeAccessList(d => d.RemoveAccessEntry(a, AccessList.Access)));
            yield return Change("the flag UseAccessList", (t, a) => { }, (t, a) => t.Update(d => d.Flags |= (uint)ParcelFlags.UseAccessList));
            yield return Change("the flag UseAccessList cleared", (t, a) => t.Update(d => d.Flags |= (uint)ParcelFlags.UseAccessList), (t, a) => t.Update(d => d.Flags &= ~(uint)ParcelFlags.UseAccessList));
            yield return Change("the flag UseAccessGroup", (t, a) => { }, (t, a) => t.Update(d => d.Flags |= (uint)ParcelFlags.UseAccessGroup));
            yield return Change("the parcel's group", (t, a) => { }, (t, a) => t.Update(d => d.GroupID = UUID.Random()));
            yield return Change("the parcel's owner", (t, a) => { }, (t, a) => t.Update(d => d.OwnerID = a));
            yield return Change("the parcel made group-owned", (t, a) => { }, (t, a) => t.Update(d => { d.IsGroupOwned = true; d.GroupID = UUID.Random(); }));
            yield return Change("the owner forced by a god", (t, a) => { }, (t, a) => t.GodForcesTheOwner(a));
            yield return Change("a parcel split in the band", (t, a) => { }, (t, a) => t.Split());
            yield return Change("a parcel joined in the band", (t, a) => t.Split(), (t, a) => t.Join());
            yield return Change("a parcel added in the band", (t, a) => { }, (t, a) => t.m_pair.West.Parcel(252, 200, 256, 208));
            yield return Change("an estate ban", (t, a) => { }, (t, a) => { t.m_pair.West.Estate.AddBan(new EstateBan { BannedUserID = a }); t.m_pair.West.Estate.Save((uint)EstateSettings.EstateSaveOptions.EstateSaveBans); });
            yield return Change("an estate ban lifted", (t, a) => t.m_pair.West.Estate.AddBan(new EstateBan { BannedUserID = a }), (t, a) => { t.m_pair.West.Estate.RemoveBan(a); t.m_pair.West.Estate.Save((uint)EstateSettings.EstateSaveOptions.EstateSaveBans); });
            yield return Change("an estate access entry", (t, a) => { }, (t, a) => { t.m_pair.West.Estate.AddAccess(a); t.m_pair.West.Estate.Save((uint)EstateSettings.EstateSaveOptions.EstateSaveUsers); });
            yield return Change("an estate group", (t, a) => { }, (t, a) => { t.m_pair.West.Estate.AddGroup(a); t.m_pair.West.Estate.Save((uint)EstateSettings.EstateSaveOptions.EstateSaveGroups); });
            yield return Change("an estate manager", (t, a) => { }, (t, a) => { t.m_pair.West.Estate.AddEstateManager(a); t.m_pair.West.Estate.Save((uint)EstateSettings.EstateSaveOptions.EstateSaveManagers); });
            yield return Change("the estate made private", (t, a) => { }, (t, a) => { t.m_pair.West.Estate.PublicAccess = false; t.m_pair.West.Estate.Save((uint)EstateSettings.EstateSaveOptions.EstateSaveSettingsOnly); });
            yield return Change("the estate's settings reloaded", (t, a) => { }, (t, a) => { EstateSettings reloaded = new EstateSettings { PublicAccess = false }; reloaded.AddAccess(a); t.m_west.RegionInfo.EstateSettings = reloaded; t.m_west.AccessDataChanged(); });
            yield return Change("the region's blacklist", (t, a) => { }, (t, a) => { t.m_blacklisted.Add(a); t.m_west.AddBlacklistedUser(a); });
            yield return Change("the blacklist cleared of one", (t, a) => { t.m_blacklisted.Add(a); t.m_west.AddBlacklistedUser(a); }, (t, a) => t.m_west.BlacklistRemove(a));
            yield return Change("a band cell's highest ground", (t, a) => { }, (t, a) => t.Terraform(253, 100, 44.0));
        }

        private static TestCaseData Change(string name, Action<AccessCopyMovesTests, UUID> arrange, Action<AccessCopyMovesTests, UUID> act)
        {
            return new TestCaseData(arrange, act) { TestName = "AChangeOf(" + name + ")IsPushedAtOnce" };
        }

        [TestCaseSource(nameof(Changes))]
        public void AChangeIsPushedWithinTheGatheringSecond(Action<AccessCopyMovesTests, UUID> arrange, Action<AccessCopyMovesTests, UUID> act)
        {
            UUID avatar = UUID.Random();
            arrange(this, avatar);
            FirstPush();
            long before = WestService.PushesSent;
            long versionBefore = HeldByEast().Sequence;

            act(this, avatar);
            Pump(m_west);

            Assert.That(WestService.PushesSent, Is.EqualTo(before + 1), "one push");
            AccessSnapshot held = HeldByEast();
            Assert.That(held.Sequence, Is.GreaterThan(versionBefore), "a newer version");
            Assert.That(held.SameContentAs(m_west.BuildAccessSnapshot(1, 0), DateTime.UtcNow), Is.True, "the copy is the region's land as it is now");
        }

        private void GodForcesTheOwner(UUID owner)
        {
            UUID god = UUID.Random();
            m_pair.West.Gods.Add(god);
            m_pair.West.World.Land.handleParcelGodForceOwner(m_edge.landData.LocalID, owner, new MockClientAPI { AgentId = god, Scene = m_west });
        }

        private void Split()
        {
            m_pair.West.World.Land.handleParcelDivideRequest(252, 100, 256, 104, new MockClientAPI { AgentId = UUID.Random(), Scene = m_west });
        }

        private void Join()
        {
            m_pair.West.World.Land.handleParcelJoinRequest(248, 96, 256, 112, new MockClientAPI { AgentId = UUID.Random(), Scene = m_west });
        }

        private TerrainModule m_terrain;

        /// <summary>A stroke of the terrain tool on the west region: the ground raised at a vertex, the module told, the scene's terrain tick.</summary>
        private void Terraform(int x, int y, double height)
        {
            if (m_terrain == null)
            {
                m_terrain = new TerrainModule();
                ConfigSource config = new ConfigSource();
                config.AddConfig("Startup");
                m_terrain.Initialize(config);
                m_terrain.AddRegion(m_west);
            }
            m_west.Heightmap[x, y] = height;
            m_terrain.TaintTerrain();
            m_west.EventManager.TriggerTerrainTick();
        }

        [Test]
        public void ABanPushedIsWhatTheHolderRefusesAt()
        {
            UUID banned = UUID.Random();
            FirstPush();

            m_edge.ChangeAccessList(d => { d.SetAccessEntry(banned, AccessList.Ban, default(DateTime)); return true; });
            Pump(m_west);

            Assert.That(EastAllows(banned), Is.False);
        }

        // ---- what is not a change, and how often

        [Test]
        public void AChangeOutsideTheBandSendsNothing()
        {
            FirstPush();

            m_pair.West.Parcel(100, 100, 140, 140);                           // a parcel in the middle of the region
            m_pair.West.Estate.EstateName = "Another name";                    // a setting the copy does not hold
            Terraform(100, 100, 41.0);                                         // the ground away from the band
            Pump(m_west);

            Assert.That(WestService.PushesSent, Is.EqualTo(1));
        }

        [Test]
        public void AHundredTerrainStrokesInTheBandAreOnePushASecond()
        {
            FirstPush();
            long before = WestService.PushesSent;

            for (int i = 0; i < 100; i++)
            {
                Terraform(252 + i % 4, 96 + i % 8, 30.0 + i * 0.1);
                Pump(m_west);
            }
            Assert.That(WestService.PushesSent - before, Is.EqualTo(1), "a hundred strokes in one moment: one push, at the first");

            m_pair.Advance(999);
            Terraform(254, 100, 90.0);
            Pump(m_west);
            Assert.That(WestService.PushesSent - before, Is.EqualTo(1), "999 ms later: the second is not over");

            m_pair.Advance(1);
            Pump(m_west);
            Assert.That(WestService.PushesSent - before, Is.EqualTo(2), "a second after the first push: the strokes since are pushed together");
            Assert.That(HeldByEast().SameContentAs(m_west.BuildAccessSnapshot(1, 0), DateTime.UtcNow), Is.True);
        }

        [Test]
        public void ManyChangesInOneSecondArePushedTogetherAsOneAndTheLastWins()
        {
            FirstPush();
            long before = WestService.PushesSent;
            UUID first = UUID.Random(), second = UUID.Random();

            m_edge.ChangeAccessList(d => { d.SetAccessEntry(first, AccessList.Ban, default(DateTime)); return true; });
            Pump(m_west);
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(second, AccessList.Ban, default(DateTime)); return true; });
            m_pair.Advance(400);
            Pump(m_west);
            Assert.That(WestService.PushesSent - before, Is.EqualTo(1));
            Assert.That(EastAllows(second), Is.True, "the second ban is held back for the rest of the second");

            m_pair.Advance(600);
            Pump(m_west);

            Assert.That(WestService.PushesSent - before, Is.EqualTo(2));
            Assert.That(EastAllows(first), Is.False);
            Assert.That(EastAllows(second), Is.False);
        }

        [Test]
        public void AnEntryThatMerelyExpiresIsNotAChange()
        {
            DateTime start = DateTime.UtcNow;
            UUID passed = UUID.Random();
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(passed, AccessList.Access, start.AddMinutes(1)); return true; });
            DateTime now = start;
            WestService.UtcNow = () => now;
            FirstPush();
            long before = WestService.PushesSent;

            now = start.AddMinutes(10);               // the pass has run out
            m_pair.Advance(AccessCopy.CheckSeconds * 1000 + 1);   // and the rescan every ten seconds has looked
            Pump(m_west);

            Assert.That(WestService.PushesSent, Is.EqualTo(before), "nothing was changed: the holder compares the time itself");
            Assert.That(HeldByEast().Parcels.Sum(p => p.Access.Length), Is.EqualTo(1), "the copy still holds the entry, with its time");
        }

        [Test]
        public void AnExpiredPassIsRefusedByTheHolderAtItsOwnTimeWithNoPush()
        {
            // a parcel for the access list only, a pass until one minute from now
            Update(d => d.Flags |= (uint)ParcelFlags.UseAccessList);
            UUID passed = UUID.Random();
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(passed, AccessList.Access, DateTime.UtcNow.AddMinutes(1)); return true; });
            Pump(m_west);
            AccessSnapshot held = HeldByEast();

            DateTime later = DateTime.UtcNow.AddMinutes(2);

            Assert.That(AccessRules.Evaluate(held, m_east.AccessAvatarFor(passed), 253.5f, AccessCopyWorld.Y, AccessCopyWorld.Z, DateTime.UtcNow), Is.EqualTo(AccessDecision.Allowed));
            Assert.That(AccessRules.Evaluate(held, m_east.AccessAvatarFor(passed), 253.5f, AccessCopyWorld.Y, AccessCopyWorld.Z, later), Is.EqualTo(AccessDecision.ParcelNotOnList));
        }

        // ---- the version check, and the lost push

        [Test]
        public void ALostPushIsRecoveredByTheNextCheck()
        {
            UUID banned = UUID.Random();
            FirstPush();
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(banned, AccessList.Ban, default(DateTime)); return true; });
            // the push never arrives: the west region's timer does not run
            Assert.That(EastAllows(banned), Is.True, "the copy is stale");

            m_pair.Advance(AccessCopy.CheckSeconds * 1000);
            Pump(m_east);

            Assert.That(EastService.ChecksSent, Is.EqualTo(1));
            Assert.That(EastAllows(banned), Is.False, "the owner's answer to the check is its state at that moment");
        }

        [Test]
        public void TheCheckIsEveryTenSecondsAndNotBefore()
        {
            FirstPush();
            m_pair.Advance(AccessCopy.CheckSeconds * 1000 - 2001);
            Pump(m_east);
            Assert.That(EastService.ChecksSent, Is.EqualTo(0), "just under ten seconds from the start");

            m_pair.Advance(2);
            Pump(m_east);
            Assert.That(EastService.ChecksSent, Is.EqualTo(1));

            m_pair.Advance(AccessCopy.CheckSeconds * 1000 - 1);
            Pump(m_east);
            Assert.That(EastService.ChecksSent, Is.EqualTo(1));

            m_pair.Advance(1);
            Pump(m_east);
            Assert.That(EastService.ChecksSent, Is.EqualTo(2));
        }

        [Test]
        public void AnAnswerThatSaysTheSameConfirmsTheCopy()
        {
            Pump(m_west);

            for (int i = 0; i < 6; i++)
            {
                m_pair.Advance(AccessCopy.CheckSeconds * 1000);
                Pump(m_east);
            }

            Assert.That(EastService.ChecksSent, Is.EqualTo(6));
            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.True, "a minute on, held: every check confirmed it");
            Assert.That(WestService.PushesSent, Is.EqualTo(1), "and nothing was sent again");
        }

        [Test]
        public void TheAnswerToACheckIsTakenWhateverNumberItCarries()
        {
            Pump(m_west);
            AccessSnapshot real = HeldByEast();
            // a copy with a number higher than the owner's: a copy of an earlier run of the region, say
            m_east.AccessCopies.Set(m_westHandle, real.WithSequence(real.Sequence + 500));
            m_pair.Advance(AccessCopy.CheckSeconds * 1000);

            Pump(m_east);

            Assert.That(HeldByEast().Sequence, Is.EqualTo(real.Sequence), "the owner's own state replaces it");
        }

        [Test]
        public void AHolderWithNoCopyAsksForOneAtTheNextCheck()
        {
            // the east region never heard the push (the west one has not pumped); its check gets the snapshot
            m_pair.Advance(AccessCopy.CheckSeconds * 1000);

            Pump(m_east);

            Assert.That(EastService.ChecksSent, Is.EqualTo(1));
            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.True);
        }

        // ---- the expiry

        [Test]
        public void ACopyNotConfirmedForThirtySecondsIsGoneAndNobodyRidesAlong()
        {
            UUID avatar = UUID.Random();
            Pump(m_west);
            Assert.That(m_east.DecideOccupy(avatar, m_pair.OverWestsBand()), Is.EqualTo(AccessDecision.Allowed));

            m_pair.Advance(AccessCopy.ExpirySeconds * 1000 - 1);
            Assert.That(m_east.DecideOccupy(avatar, m_pair.OverWestsBand()), Is.EqualTo(AccessDecision.Allowed), "29.999 s");

            m_pair.Advance(2);
            Assert.That(m_east.DecideOccupy(avatar, m_pair.OverWestsBand()), Is.EqualTo(AccessDecision.NoCopy), "30.001 s: nothing is known");
            Assert.That(EastAllows(avatar), Is.False);
        }

        [Test]
        public void ARegionDownDropsTheCopyAtOnce()
        {
            UUID avatar = UUID.Random();
            Pump(m_west);
            Assert.That(EastAllows(avatar), Is.True);

            m_pair.Announce(m_east, m_west, "regiondown");

            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.False);
            Assert.That(m_east.DecideOccupy(avatar, m_pair.OverWestsBand()), Is.EqualTo(AccessDecision.NoCopy));
        }

        [Test]
        public void ARegionDownAlsoForgetsWhatWasSentToIt()
        {
            Pump(m_west);
            m_pair.Announce(m_west, m_east, "regiondown");
            long before = WestService.PushesSent;

            m_pair.Advance(2000);
            Pump(m_west);

            Assert.That(WestService.PushesSent, Is.EqualTo(before), "a region that is down is not sent to");
            Assert.That(WestService.ChecksSent, Is.EqualTo(0));
        }

        // ---- both directions of staleness

        [Test]
        public void ABanAddedInTheOwnerWithThePushHeldBackIsStillAllowedByTheCopy()
        {
            UUID avatar = UUID.Random();
            FirstPush();

            m_edge.ChangeAccessList(d => { d.SetAccessEntry(avatar, AccessList.Ban, default(DateTime)); return true; });

            Assert.That(m_west.MayOccupy(avatar, m_pair.OverWestsBand()), Is.False, "the owner refuses");
            Assert.That(EastAllows(avatar), Is.True, "the copy, with no push yet, allows: the gate is the owner's");

            Pump(m_west);
            Assert.That(EastAllows(avatar), Is.False, "until the push arrives");
        }

        [Test]
        public void ABanLiftedInTheOwnerWithThePushHeldBackIsStillRefusedByTheCopy()
        {
            UUID avatar = UUID.Random();
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(avatar, AccessList.Ban, default(DateTime)); return true; });
            FirstPush();

            m_edge.ChangeAccessList(d => d.RemoveAccessEntry(avatar, AccessList.Ban));

            Assert.That(m_west.MayOccupy(avatar, m_pair.OverWestsBand()), Is.True, "the owner allows");
            Assert.That(EastAllows(avatar), Is.False, "the copy refuses: no ride-along, the avatar crosses by its own position and the gate lets it in");

            Pump(m_west);
            Assert.That(EastAllows(avatar), Is.True);
        }

        // ---- a neighbour of the previous minor

        /// <summary>The route as a region of 10.0.x has it: not there at all.</summary>
        private List<IRequestHandler> TakeTheRouteAway(Scene scene)
        {
            BaseHttpServer server = (BaseHttpServer)scene.CommsManager.HttpServer;
            List<IRequestHandler> taken = new List<IRequestHandler>();
            foreach (string method in new[] { "PUT", "GET" })
            {
                Assert.That(server.TryFindStreamHandler(method, AccessCopy.Path, out IRequestHandler handler), Is.True);
                taken.Add(handler);
                server.RemoveStreamHandler(method, AccessCopy.Path);
            }
            return taken;
        }

        [Test]
        public void ANeighbourWithNoRouteAnswers404AndGetsNoCopyAndNoMorePushes()
        {
            TakeTheRouteAway(m_east);

            Pump(m_west);
            Assert.That(WestService.PushesSent, Is.EqualTo(1), "tried once");

            for (int i = 0; i < 4; i++)
            {
                m_pair.Advance(AccessCopy.CheckSeconds * 1000);
                m_edge.ChangeAccessList(d => { d.SetAccessEntry(UUID.Random(), AccessList.Ban, default(DateTime)); return true; });
                Pump(m_west);
            }

            Assert.That(WestService.PushesSent, Is.EqualTo(1), "no further pushes until that neighbour comes up again");
            Assert.That(WestService.ChecksSent, Is.EqualTo(0), "and no checks");
            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.False);
        }

        [Test]
        public void ANeighbourWithNoRouteIsLoggedNoHigherThanAWarningOnce()
        {
            TakeTheRouteAway(m_east);

            for (int i = 0; i < 4; i++)
            {
                m_pair.Advance(AccessCopy.CheckSeconds * 1000);
                m_edge.ChangeAccessList(d => { d.SetAccessEntry(UUID.Random(), AccessList.Ban, default(DateTime)); return true; });
                Pump(m_west);
                Pump(m_east);
            }

            Assert.That(m_log.Events.Where(e => e.Level >= Level.Error && e.RenderedMessage.Contains("[ACCESS COPY]")), Is.Empty);
            Assert.That(m_log.Events.Count(e => e.Level >= Level.Warn && e.RenderedMessage.Contains("[ACCESS COPY]")), Is.LessThanOrEqualTo(1));
        }

        [Test]
        public void ANeighbourWithNoRouteIsSentToAgainWhenItComesUpAgain()
        {
            List<IRequestHandler> taken = TakeTheRouteAway(m_east);
            Pump(m_west);
            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.False);

            // the region is restarted as a build that has the route
            BaseHttpServer server = (BaseHttpServer)m_east.CommsManager.HttpServer;
            foreach (IRequestHandler handler in taken)
                server.AddStreamHandler(handler);
            m_pair.Announce(m_west, m_east, "regiondown");
            m_pair.Announce(m_west, m_east, "regionup");
            m_pair.Advance(2000);
            Pump(m_west);

            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.True);
            Assert.That(WestService.PushesSent, Is.EqualTo(2));
        }

        [Test]
        public void ANeighbourOfThePreviousMinorIsAskedOnceAndHasNoCopy()
        {
            TakeTheRouteAway(m_west);

            for (int i = 0; i < 4; i++)
            {
                m_pair.Advance(AccessCopy.CheckSeconds * 1000);
                Pump(m_east);
            }

            Assert.That(EastService.PushesSent + EastService.ChecksSent, Is.EqualTo(1), "a 404 means no route there: no more questions until it comes up again");
            Assert.That(EastAllows(UUID.Random()), Is.False, "no copy: nobody rides along towards it");
            Assert.That(m_log.Events.Where(e => e.Level >= Level.Error && e.RenderedMessage.Contains("[ACCESS COPY]")), Is.Empty);
        }

        [Test]
        public void ANeighbourThatLosesTheRouteAfterAnAnswerLosesItsCopyAtTheNextCheck()
        {
            Pump(m_west);
            Pump(m_east);
            Assert.That(EastAllows(UUID.Random()), Is.True);
            TakeTheRouteAway(m_west);

            m_pair.Advance(AccessCopy.CheckSeconds * 1000);
            Pump(m_east);

            Assert.That(EastService.ChecksSent, Is.EqualTo(1));
            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.False, "a neighbour that no longer has the route is a build that has no copy to give");
            m_pair.Advance(AccessCopy.CheckSeconds * 1000);
            Pump(m_east);
            Assert.That(EastService.ChecksSent, Is.EqualTo(1));
        }

        // ---- the bound at the sender

        [Test]
        public void ASnapshotOverTheBoundIsNotSentAndIsLoggedOnce()
        {
            WestService.BoundBytes = 300;

            Pump(m_west);
            m_pair.Advance(2000);
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(UUID.Random(), AccessList.Ban, default(DateTime)); return true; });
            Pump(m_west);
            m_pair.Advance(2000);
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(UUID.Random(), AccessList.Ban, default(DateTime)); return true; });
            Pump(m_west);

            Assert.That(WestService.PushesSent, Is.EqualTo(0), "none was sent");
            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.False, "that neighbour has no copy");
            Assert.That(m_log.Events.Count(e => e.RenderedMessage.Contains("[ACCESS COPY]") && e.RenderedMessage.Contains("bound")), Is.EqualTo(1), "logged once");
        }

        [Test]
        public void ASnapshotThatFitsAgainIsSent()
        {
            WestService.BoundBytes = 300;
            Pump(m_west);
            m_pair.Advance(2000);

            WestService.BoundBytes = 1024 * 1024;
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(UUID.Random(), AccessList.Ban, default(DateTime)); return true; });
            Pump(m_west);

            Assert.That(WestService.PushesSent, Is.EqualTo(1));
            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.True);
        }

        [Test]
        public void ACheckAnsweredOverTheBoundGetsNoCopy()
        {
            WestService.BoundBytes = 300;
            m_pair.Advance(AccessCopy.CheckSeconds * 1000);

            Pump(m_east);

            Assert.That(m_east.AccessCopies.TryGet(m_westHandle, out _), Is.False);
            Assert.That(m_log.Events.Count(e => e.RenderedMessage.Contains("[ACCESS COPY]") && e.RenderedMessage.Contains("bound")), Is.EqualTo(1));
        }

        // ---- the route goes with the region

        [Test]
        public void AClosedRegionHasNoRouteAndNoTimer()
        {
            BaseHttpServer server = (BaseHttpServer)m_east.CommsManager.HttpServer;
            Assert.That(server.TryFindStreamHandler("PUT", AccessCopy.Path, out _), Is.True);

            m_east.SurroundingRegions.Close();

            Assert.That(server.TryFindStreamHandler("PUT", AccessCopy.Path, out _), Is.False);
            Assert.That(server.TryFindStreamHandler("GET", AccessCopy.Path, out _), Is.False);
        }

        // ---- nothing is stored, nothing is logged

        [Test]
        public void NothingIsStoredAndNoIdOfAListIsLogged()
        {
            m_pair.Dispose();
            CountingStore westStore = new CountingStore(), eastStore = new CountingStore();
            Build(new AccessCopyPair(true, westStore, eastStore));
            UUID banned = UUID.Random(), passed = UUID.Random(), estateBanned = UUID.Random(), blacklisted = UUID.Random(), managed = UUID.Random();
            UUID[] ids = { banned, passed, estateBanned, blacklisted, managed };

            // the changes the lists see: the land's own store calls are the land's, so the count starts after them
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(banned, AccessList.Ban, default(DateTime)); d.SetAccessEntry(passed, AccessList.Access, DateTime.UtcNow.AddHours(2)); return true; });
            m_pair.West.Estate.AddBan(new EstateBan { BannedUserID = estateBanned });
            m_pair.West.Estate.AddEstateManager(managed);
            m_pair.West.Blacklist(blacklisted);
            int westBefore = westStore.Calls, eastBefore = eastStore.Calls;

            Pump(m_west);
            Pump(m_east);
            m_pair.Advance(AccessCopy.CheckSeconds * 1000);
            Pump(m_east);
            Pump(m_west);
            m_pair.Advance(AccessCopy.ExpirySeconds * 1000 + 1);
            m_east.MayOccupy(banned, m_pair.OverWestsBand());
            Pump(m_east);
            m_pair.Announce(m_east, m_west, "regiondown");

            Assert.That(westStore.Calls, Is.EqualTo(westBefore), "no database call by the sender");
            Assert.That(eastStore.Calls, Is.EqualTo(eastBefore), "none by the holder");
            foreach (UUID id in ids)
                Assert.That(m_log.Events.Where(e => e.RenderedMessage.Contains(id.ToString()) || (e.MessageObject?.ToString().Contains(id.ToString()) ?? false)), Is.Empty, "no log line carries " + id);
            Assert.That(m_log.Events.Where(e => e.ExceptionObject != null && e.RenderedMessage.Contains("[ACCESS COPY]")), Is.Empty);
        }

        [Test]
        public void NoIdIsLoggedWhenAPushIsRefusedAtTheRoute()
        {
            UUID banned = UUID.Random();
            m_edge.ChangeAccessList(d => { d.SetAccessEntry(banned, AccessList.Ban, default(DateTime)); return true; });
            AccessCopyMessage message = m_west.BuildAccessSnapshot(1, 0).ToMessage();
            message.CellParcel[4] = 31000;   // refused as invalid, with the lists in the message

            Assert.That(AccessSnapshot.TryFromMessage(message, out _, out string problem), Is.False);
            Assert.That(problem, Does.Not.Contain(banned.ToString()));
            Assert.That(m_log.Events.Where(e => e.RenderedMessage.Contains(banned.ToString())), Is.Empty);
        }

        // ---- the counting store

        /// <summary>A region store that counts every call and keeps nothing: the null store behind it.</summary>
        private sealed class CountingStore : IRegionDataStore
        {
            private readonly Halcyon.Data.Null.NullDataStore m_inner = new Halcyon.Data.Null.NullDataStore();
            private int m_calls;

            public int Calls { get { return Volatile.Read(ref m_calls); } }

            private void Count() { Interlocked.Increment(ref m_calls); }

            public void Initialize(string filename) { m_inner.Initialize(filename); }
            public void Dispose() { m_inner.Dispose(); }
            public void BulkStoreObjects(IEnumerable<SceneObjectGroup> group) { Count(); m_inner.BulkStoreObjects(group); }
            public void BulkRemoveObjects(IEnumerable<SceneObjectGroup> groups) { Count(); m_inner.BulkRemoveObjects(groups); }
            public void RemoveObject(UUID uuid, UUID regionUUID) { Count(); m_inner.RemoveObject(uuid, regionUUID); }
            public List<SceneObjectGroup> LoadObjects(UUID regionUUID) { Count(); return m_inner.LoadObjects(regionUUID); }
            public void StoreTerrain(double[,] terrain, UUID regionID, int revision) { Count(); m_inner.StoreTerrain(terrain, regionID, revision); }
            public Tuple<double[,], int> LoadTerrain(UUID regionID) { Count(); return m_inner.LoadTerrain(regionID); }
            public void StoreLandObject(ILandObject parcel) { Count(); m_inner.StoreLandObject(parcel); }
            public void RemoveLandObject(UUID globalID) { Count(); m_inner.RemoveLandObject(globalID); }
            public List<LandData> LoadLandObjects(UUID regionUUID) { Count(); return m_inner.LoadLandObjects(regionUUID); }
            public void StoreRegionSettings(RegionSettings rs) { Count(); m_inner.StoreRegionSettings(rs); }
            public RegionSettings LoadRegionSettings(UUID regionUUID) { Count(); return m_inner.LoadRegionSettings(regionUUID); }
            public string LoadRegionEnvironmentString(UUID regionID) { Count(); return m_inner.LoadRegionEnvironmentString(regionID); }
            public void StoreRegionEnvironmentString(UUID regionID, string data) { Count(); m_inner.StoreRegionEnvironmentString(regionID, data); }
            public void RemoveRegionEnvironment(UUID regionID) { Count(); m_inner.RemoveRegionEnvironment(regionID); }
            public StoredEnvironment LoadRegionExtEnvironment(UUID regionID) { Count(); return m_inner.LoadRegionExtEnvironment(regionID); }
            public void StoreRegionExtEnvironment(StoredEnvironment environment) { Count(); m_inner.StoreRegionExtEnvironment(environment); }
            public List<StoredEnvironment> LoadParcelExtEnvironments(UUID regionID) { Count(); return m_inner.LoadParcelExtEnvironments(regionID); }
            public void StoreParcelExtEnvironment(StoredEnvironment environment) { Count(); m_inner.StoreParcelExtEnvironment(environment); }
            public void RemoveParcelExtEnvironment(UUID parcelID) { Count(); m_inner.RemoveParcelExtEnvironment(parcelID); }
            public StoredTerrainMaterials LoadTerrainMaterials(UUID regionID) { Count(); return m_inner.LoadTerrainMaterials(regionID); }
            public void StoreTerrainMaterials(UUID regionID, StoredTerrainMaterials value) { Count(); m_inner.StoreTerrainMaterials(regionID, value); }
            public void ClearTerrainMaterials(UUID regionID) { Count(); m_inner.ClearTerrainMaterials(regionID); }
            public RegionCombatSettings LoadRegionCombat(UUID regionID) { Count(); return m_inner.LoadRegionCombat(regionID); }
            public void StoreRegionCombat(UUID regionID, RegionCombatSettings settings) { Count(); m_inner.StoreRegionCombat(regionID, settings); }
            public void Shutdown() { m_inner.Shutdown(); }
            public void BulkStoreObjectInventories(IEnumerable<KeyValuePair<UUID, IEnumerable<TaskInventoryItem>>> objectInventories, IEnumerable<KeyValuePair<UUID, IEnumerable<UUID>>> deletedInventoryItems)
            {
                Count();
                m_inner.BulkStoreObjectInventories(objectInventories, deletedInventoryItems);
            }
        }

        /// <summary>What the region's log was sent while a test ran, at every level.</summary>
        private sealed class LogCapture : IDisposable
        {
            private readonly Hierarchy m_repository;
            private readonly MemoryAppender m_appender = new MemoryAppender();
            private readonly Level m_previousLevel;

            public LogCapture(Level threshold)
            {
                m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(AccessCopyService).Assembly);
                m_previousLevel = m_repository.Root.Level;
                m_appender.Threshold = threshold;
                m_appender.ActivateOptions();
                m_repository.Root.AddAppender(m_appender);
                m_repository.Root.Level = Level.All;
                m_repository.Configured = true;
            }

            public IList<LoggingEvent> Events { get { return m_appender.GetEvents(); } }

            public void Dispose()
            {
                m_repository.Root.RemoveAppender(m_appender);
                m_repository.Root.Level = m_previousLevel;
            }
        }
    }
}
