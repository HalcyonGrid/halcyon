using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.CoreModules.World.MapNotices;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules.MapNotices
{
    /// <summary>
    /// Handoff brief 123 item M1, the wire and each category: the region tells a map service what changed with <c>POST {base}/updateregion/{region}</c>, the raw key in <c>Authorization</c> and the body
    /// <c>{"changes":[...]}</c>, in the six names the service reads. A prim change goes after the store has written it, terrain after it is saved, an environment after it is stored; start comes with the
    /// region coming online, stop with the region leaving.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MapNoticeCategoryTests : MapNoticeFixture
    {
        [Test]
        public async Task TheRegionComingOnlineSendsRegionStartInTheServicesWire()
        {
            await StartOnline();

            MapServiceStandIn.Seen update = Service.Updates.Single();
            Assert.That(update.Method, Is.EqualTo("POST"));
            Assert.That(update.Path, Is.EqualTo("/updateregion/" + RegionId.ToString("D")));
            Assert.That(update.Authorization, Is.EqualTo(MapServiceStandIn.Key), "the raw key: no Bearer, no Basic");
            Assert.That(update.ContentType, Does.StartWith("application/json"));
            Assert.That(update.Body, Is.EqualTo("{\"changes\":[\"RegionStart\"]}"));
        }

        [Test]
        public async Task TheRulesAreReadAtStartForTheRegionWithoutTheKey()
        {
            await StartOnline();

            MapServiceStandIn.Seen rules = Service.RulesRequests.First();
            Assert.That(rules.Path, Is.EqualTo("/maprules/" + RegionId.ToString("D")));
            Assert.That(rules.Authorization, Is.Null, "the rules are public: the key is for the updates only");
        }

        [Test]
        public async Task TheRegionLeavingSendsRegionStopBeforeTheRemovalReturns()
        {
            MapNoticeModule module = await StartOnline();

            module.RemoveRegion(Scene);

            MapServiceStandIn.Seen[] updates = Service.Updates;
            Assert.That(updates, Has.Length.EqualTo(2), "the start, then the stop, and the stop had arrived when RemoveRegion returned");
            Assert.That(updates[1].Body, Is.EqualTo("{\"changes\":[\"RegionStop\"]}"));
            Assert.That(updates[1].Authorization, Is.EqualTo(MapServiceStandIn.Key));
        }

        [Test]
        public async Task ARegionTakenOfflineAndBroughtOnlineAgainSendsStopThenStart()
        {
            MapNoticeModule first = await StartOnline();
            first.RemoveRegion(Scene);
            first.Close();

            // The admin API's online makes the region again: a new module instance, as a new region is made with new modules.
            MapNoticeModule second = Start(Scene);
            Scene.EventManager.TriggerRegionOnline();
            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(3);

            Assert.That(updates.Select(u => string.Join(",", u.Changes)), Is.EqualTo(new[] { "RegionStart", "RegionStop", "RegionStart" }));
        }

        [TestCase(WorldMapTaintReason.TerrainElevationChange, "TerrainElevation")]
        [TestCase(WorldMapTaintReason.TerrainTextureChange, "TerrainTexture")]
        public async Task ATerrainChangeIsSentUnderItsName(WorldMapTaintReason reason, string name)
        {
            await StartOnline();

            Scene.MarkMapTileTainted(reason);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            Assert.That(updates, Has.Length.EqualTo(2));
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { name }));
        }

        [Test]
        public async Task ATerrainEditIsSentWhenTheTerrainTickHasSavedIt()
        {
            TerrainModule terrain = new TerrainModule();
            terrain.Initialize(new ConfigSource());
            terrain.AddRegion(Scene);
            await StartOnline();

            Scene.Heightmap[20, 20] = 61.5;   // an edit taints the channel
            typeof(TerrainModule).GetMethod("CheckForTerrainUpdates", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null).Invoke(terrain, null);
            Assert.That(Store.LastTerrain, Is.Null, "nothing is saved until the tick");
            Scene.EventManager.TriggerTerrainTick();

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { "TerrainElevation" }));
            Assert.That(Store.LastTerrain, Is.Not.Null, "the terrain was saved before the notice was sent");
        }

        [Test]
        public async Task APrimChangeIsNotSentUntilTheStoreHasWrittenIt()
        {
            await StartOnline();
            long storeEnded = 0;
            Store.OnStore = call =>
            {
                Thread.Sleep(4 * DebounceMs);   // the write takes longer than a debounce window
                Interlocked.Exchange(ref storeEnded, Stopwatch.GetTimestamp());
            };
            AddPrim(Scene);

            await Quiet();
            Assert.That(Service.Updates, Has.Length.EqualTo(1), "the prim is changed in memory and not yet stored: nothing is sent");

            Scene.Backup(true);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            Assert.That(updates, Has.Length.EqualTo(2));
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { "Prim" }));
            Assert.That(updates[1].At, Is.GreaterThanOrEqualTo(Interlocked.Read(ref storeEnded)), "the notice came after the store's write ended");
            Assert.That(Store.StoreCalls, Is.EqualTo(1));
        }

        [Test]
        public async Task APrimChangeWhoseStoreFailedIsNotSentButTheNextStoreSendsIt()
        {
            await StartOnline();
            AddPrim(Scene);
            Store.Failing = true;

            Scene.Backup(true);
            await Quiet();
            Assert.That(Service.Updates, Has.Length.EqualTo(1), "the store failed: the database does not hold the change");

            Store.Failing = false;
            Scene.Backup(true);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { "Prim" }));
        }

        [Test]
        public async Task APrimChangeMadeWhileTheStoreRanWaitsForTheNextStore()
        {
            await StartOnline();
            AddPrim(Scene, 100f);
            Store.OnStore = call =>
            {
                if (call == 1)
                    AddPrim(Scene, 110f);   // changed after the store began choosing what to write: the first store may not hold it
            };

            Scene.Backup(true);
            MapServiceStandIn.Seen[] first = await Service.WaitForUpdates(2);
            Assert.That(first[1].Changes, Is.EqualTo(new[] { "Prim" }));

            await Quiet();
            Assert.That(Service.Updates, Has.Length.EqualTo(2), "the second prim is not announced by the first store");

            Scene.Backup(true);

            MapServiceStandIn.Seen[] second = await Service.WaitForUpdates(3);
            Assert.That(second, Has.Length.EqualTo(3), "the second store announces it");
            Assert.That(second[2].Changes, Is.EqualTo(new[] { "Prim" }));
        }

        [Test]
        public async Task ARegionWithNothingToStoreSendsNoPrimNotice()
        {
            await StartOnline();

            Scene.Backup(true);
            await Quiet();

            Assert.That(Service.Updates, Has.Length.EqualTo(1));
        }

        [Test]
        public async Task AnEnvironmentChangeIsSentOnceTheRegionsEnvironmentIsStored()
        {
            ExtEnvironmentModule environment = new ExtEnvironmentModule();
            environment.Initialize(new ConfigSource());
            environment.AddRegion(Scene);
            await StartOnline();

            Assert.That(environment.SetAllowParcelEnvironment(false), Is.True);

            MapServiceStandIn.Seen[] updates = await Service.WaitForUpdates(2);
            Assert.That(updates[1].Changes, Is.EqualTo(new[] { "Environment" }));
        }

        [Test]
        public async Task AnEnvironmentChangeThatDoesNotChangeTheStoredRowSendsNothing()
        {
            ExtEnvironmentModule environment = new ExtEnvironmentModule();
            environment.Initialize(new ConfigSource());
            environment.AddRegion(Scene);
            await StartOnline();
            Assert.That(environment.SetAllowParcelEnvironment(false), Is.True);
            await Service.WaitForUpdates(2);

            Assert.That(environment.SetAllowParcelEnvironment(false), Is.True, "the same value again is not a change: nothing is stored");
            await Quiet();

            Assert.That(Service.Updates, Has.Length.EqualTo(2));
        }

        [Test]
        public async Task NothingBeforeTheRegionIsOnlineIsSentApartFromTheStart()
        {
            MapNoticeModule module = Start(Scene);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            AddPrim(Scene);
            Scene.Backup(true);
            await Quiet();
            Assert.That(Service.Updates, Is.Empty, "the region is not online: nothing is announced");

            Scene.EventManager.TriggerRegionOnline();
            await Service.WaitForUpdates(1);
            await Quiet();

            Assert.That(Service.Updates.Select(u => string.Join(",", u.Changes)), Is.EqualTo(new[] { "RegionStart" }), "the start covers what was loaded");
        }

        [Test]
        public async Task NothingAfterTheRegionLeftIsSent()
        {
            MapNoticeModule module = await StartOnline();
            module.RemoveRegion(Scene);
            int sent = Service.Updates.Length;

            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            Scene.EventManager.TriggerRegionOnline();
            await Quiet();

            Assert.That(Service.Updates, Has.Length.EqualTo(sent), "a module that was removed is not listening");
        }
    }
}
