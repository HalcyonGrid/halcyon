using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Region.CoreModules.World.MapNotices;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules.MapNotices
{
    /// <summary>
    /// Handoff brief 123 item M1, how the notices are sent: one pending set of categories for each region, coalesced and debounced, sent from a background sender and never from the thread that made the
    /// change; a quiet region sends nothing; several regions in one process each keep their own set; a stop at shutdown never holds the shutdown.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MapNoticeSendingTests : MapNoticeFixture
    {
        [Test]
        public async Task ChangesInOneWindowAreOneNoticeWithEachCategoryOnceInTheServicesOrder()
        {
            await StartOnline();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            Scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            await Quiet();
            Assert.That(Service.Updates, Has.Length.EqualTo(2), "one notice for all of them");
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { "TerrainElevation", "TerrainTexture", "Environment" }));
        }

        [Test]
        public async Task TheChangeIsSentAtTheEndOfTheWindowAndNotBefore()
        {
            await StartOnline();
            long changed = Stopwatch.GetTimestamp();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Task.Delay(DebounceMs / 3);
            Assert.That(Service.Updates, Has.Length.EqualTo(1), "still inside the window");

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            TimeSpan waited = Stopwatch.GetElapsedTime(changed, updates[1].At);
            Assert.That(waited.TotalMilliseconds, Is.GreaterThanOrEqualTo(DebounceMs * 0.8), "not sent at once");
            Assert.That(waited.TotalMilliseconds, Is.LessThan(DebounceMs + 1500), "sent when the window ended");
        }

        [Test]
        public async Task ConstantChangeDoesNotPostponeTheNoticeForever()
        {
            await StartOnline();
            using CancellationTokenSource stop = new CancellationTokenSource();
            Task churn = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
                    await Task.Delay(DebounceMs / 5);
                }
            });

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(3, null, 4000);
            stop.Cancel();
            await churn;

            Assert.That(updates.Length, Is.GreaterThanOrEqualTo(3), "a window opens at the first change and the notice goes when it ends, whatever comes after");
        }

        [Test]
        public async Task AChangeAfterTheWindowIsAnotherNotice()
        {
            await StartOnline();
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Service.WaitForUpdates(2);

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(3);
            Assert.That(updates.Select(u => string.Join(",", u.Changes)), Is.EqualTo(new[] { "RegionStart", "TerrainElevation", "TerrainTexture" }));
        }

        [Test]
        public async Task AQuietRegionSendsNothingAfterItsStart()
        {
            MapNoticeModule module = await StartOnline();

            await Task.Delay(DebounceMs * 8);
            Scene.EventManager.TriggerTerrainTick();
            Scene.EventManager.TriggerObjectsStored(Stopwatch.GetTimestamp());
            await Task.Delay(DebounceMs * 3);

            Assert.That(Service.Updates, Has.Length.EqualTo(1), "only the start");
            Assert.That(Service.RulesRequests, Has.Length.EqualTo(1), "and the rules, read once at start");
        }

        [Test]
        public async Task TheChangingThreadNeverWaitsForTheNetwork()
        {
            Service.OnUpdate = seen => new MapServiceStandIn.Answer { Hang = true };
            Start(Scene);
            Scene.EventManager.TriggerRegionOnline();
            await Service.WaitForUpdates(1);   // the start is sent and never answered

            Stopwatch clock = Stopwatch.StartNew();
            for (int i = 0; i < 1000; i++)
                Scene.MarkMapTileTainted(i % 2 == 0 ? WorldMapTaintReason.TerrainElevationChange : WorldMapTaintReason.TerrainTextureChange);
            clock.Stop();

            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(200), "a thousand changes made while a request hangs");
        }

        [Test]
        public async Task TwoRegionsInOneProcessEachKeepTheirOwnSet()
        {
            Scene other = NewScene();
            MapNoticeModule first = Start(Scene);
            MapNoticeModule second = Start(other);
            Scene.EventManager.TriggerRegionOnline();
            other.EventManager.TriggerRegionOnline();
            await Service.WaitForUpdates(1, Scene.RegionInfo.RegionID.Guid);
            await Service.WaitForUpdates(1, other.RegionInfo.RegionID.Guid);

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            other.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            other.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);

            MapServiceStandIn.Seen[] a = await Service.WaitForUpdates(2, Scene.RegionInfo.RegionID.Guid);
            MapServiceStandIn.Seen[] b = await Service.WaitForUpdates(2, other.RegionInfo.RegionID.Guid);
            await Quiet();
            Assert.That(Service.Updates_(Scene.RegionInfo.RegionID.Guid).Select(u => string.Join(",", u.Changes)), Is.EqualTo(new[] { "RegionStart", "TerrainElevation" }));
            Assert.That(Service.Updates_(other.RegionInfo.RegionID.Guid).Select(u => string.Join(",", u.Changes)), Is.EqualTo(new[] { "RegionStart", "TerrainTexture,Environment" }));
            Assert.That(Service.RulesRequests.Select(r => r.RegionId).OrderBy(x => x), Is.EqualTo(new[] { Scene.RegionInfo.RegionID.Guid.ToString("D"), other.RegionInfo.RegionID.Guid.ToString("D") }.OrderBy(x => x)), "each region reads its own rules");
        }

        [Test]
        public async Task OneRegionLeavingLeavesTheOtherSending()
        {
            Scene other = NewScene();
            MapNoticeModule first = Start(Scene);
            MapNoticeModule second = Start(other);
            Scene.EventManager.TriggerRegionOnline();
            other.EventManager.TriggerRegionOnline();
            await Service.WaitForUpdates(1, other.RegionInfo.RegionID.Guid);

            first.RemoveRegion(Scene);
            other.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);

            MapServiceStandIn.Seen[] b = await Service.WaitForUpdates(2, other.RegionInfo.RegionID.Guid);
            Assert.That(b[1].Changes, Is.EqualTo(new[] { "TerrainElevation" }));
            Assert.That(Service.Updates_(Scene.RegionInfo.RegionID.Guid).Last().Changes, Is.EqualTo(new[] { "RegionStop" }));
        }

        [Test]
        public async Task AStopWithChangesStillPendingSendsThemWithTheStop()
        {
            MapNoticeModule module = await StartOnline();
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);

            module.RemoveRegion(Scene);

            MapServiceStandIn.Seen last = Service.Updates.Last();
            Assert.That(last.Changes, Is.EqualTo(new[] { "RegionStop", "TerrainElevation" }), "one request: the shutdown has one call to wait for");
        }

        // ---- the stop never holds the shutdown

        [Test]
        public async Task AStopTheServiceNeverAnswersEndsAtTheStopTimeout()
        {
            MapNoticeModule module = await StartOnline(settings => settings.StopTimeout = TimeSpan.FromMilliseconds(400));
            Service.OnUpdate = seen => new MapServiceStandIn.Answer { Hang = true };
            using LogCapture log = new LogCapture();

            Stopwatch clock = Stopwatch.StartNew();
            module.RemoveRegion(Scene);
            clock.Stop();

            Assert.That(clock.ElapsedMilliseconds, Is.InRange(300, 2500), "the stop waited its timeout and no more");
            Assert.That(Service.Updates, Has.Length.EqualTo(2), "it was sent");
            Assert.That(log.Lines(log4net.Core.Level.Error), Is.Empty);
        }

        [Test]
        public async Task AStopToAServiceThatIsNotThereReturnsAtOnce()
        {
            MapNoticeModule module = await StartOnline();
            Service.Dispose();

            Stopwatch clock = Stopwatch.StartNew();
            module.RemoveRegion(Scene);
            clock.Stop();

            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(2000));
        }

        [Test]
        public async Task OnceAStopHasTimedOutTheNextStopsOfTheProcessWaitLess()
        {
            Scene other = NewScene();
            MapNoticeModule first = Start(Scene, null, settings => settings.StopTimeout = TimeSpan.FromMilliseconds(800));
            MapNoticeModule second = Start(other, null, settings => settings.StopTimeout = TimeSpan.FromMilliseconds(800));
            Scene.EventManager.TriggerRegionOnline();
            other.EventManager.TriggerRegionOnline();
            await Service.WaitForUpdates(2);
            Service.OnUpdate = seen => new MapServiceStandIn.Answer { Hang = true };

            Stopwatch clock = Stopwatch.StartNew();
            first.RemoveRegion(Scene);
            long firstTook = clock.ElapsedMilliseconds;
            clock.Restart();
            second.RemoveRegion(other);
            long secondTook = clock.ElapsedMilliseconds;

            Assert.That(firstTook, Is.GreaterThanOrEqualTo(600));
            Assert.That(secondTook, Is.LessThan(firstTook / 2 + 100), "the service did not answer the first: the rest of a shutdown does not wait for it again");
        }

        [Test]
        public async Task AModuleClosedWithoutAStopLeavesNoSenderRunning()
        {
            MapNoticeModule module = await StartOnline();
            module.Close();

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Quiet();

            Assert.That(Service.Updates, Has.Length.EqualTo(1));
        }
    }
}
