using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Tests.CoreModules;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Terrain
{
    /// <summary>
    /// The region's terrain materials in memory and the one writer of their row (handoff brief 61 stage T2, ADR 0043 points 1 and 3, <see cref="TerrainMaterialService"/>): loaded when the region starts,
    /// store first and then memory, a change that changes nothing writes nothing, a store failure leaves memory as it was and is reported, and a table that cannot be read says so once and turns the
    /// feature off. It holds no permission and no asset rule: those are its callers'.
    /// </summary>
    [TestFixture]
    public class TerrainMaterialServiceTests
    {
        private readonly UUID m_regionId = UUID.Random();
        private RecordingDataStore m_store;
        private Scene m_scene;

        private static UUID[] Four() { return new[] { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() }; }

        private void Start(Action<RecordingDataStore> before = null)
        {
            m_store = new RecordingDataStore();
            before?.Invoke(m_store);
            m_scene = SceneHelper.CreateFullScene(9401, 1000, 1000, m_regionId, "Terrain Region", null, m_store);
        }

        [TearDown]
        public void TearDown()
        {
            if (m_scene != null)
                SceneHelper.TearDownScene(m_scene);
        }

        private static GltfOverride Slot(uint face, float roughness)
        {
            return new GltfOverride { Face = face, Roughness = roughness };
        }

        [Test]
        public void ARegionWithNoRowHasNoSetAndIsAvailable()
        {
            Start();

            Assert.That(m_scene.TerrainMaterials.Available, Is.True);
            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(m_scene.TerrainMaterials.Ids(), Is.Null);
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
        }

        [Test]
        public void ARegionStartsWithWhatIsStored()
        {
            UUID[] ids = Four();
            m_store = new RecordingDataStore();
            m_store.StoreTerrainMaterials(m_regionId, new StoredTerrainMaterials { Materials = ids, Overrides = { Slot(1, 0.5f) } });

            m_scene = SceneHelper.CreateFullScene(9402, 1000, 1000, m_regionId, "Terrain Region", null, m_store);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.True);
            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(ids));
            Assert.That(m_scene.TerrainMaterials.Overrides().Select(o => o.Face), Is.EqualTo(new uint[] { 1 }));
        }

        [Test]
        public void ARowWithOnlyOverridesIsNoSetAndKeepsTheOverrides()
        {
            m_store = new RecordingDataStore();
            m_store.StoreTerrainMaterials(m_regionId, new StoredTerrainMaterials { Overrides = { Slot(0, 0.25f) } });

            m_scene = SceneHelper.CreateFullScene(9403, 1000, 1000, m_regionId, "Terrain Region", null, m_store);

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(m_scene.TerrainMaterials.Overrides(), Has.Count.EqualTo(1));
        }

        [Test]
        public void ATableThatCannotBeReadIsOneErrorLineAndTheFeatureIsUnavailable()
        {
            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Error))
            {
                Start(store => store.TerrainMaterialsFailing = true);

                string[] lines = log.Messages.Where(m => m.Contains("terrain", StringComparison.OrdinalIgnoreCase)).ToArray();
                Assert.That(lines, Has.Length.EqualTo(1), "exactly one error");
                Assert.That(lines[0], Does.Contain("hc-database --upgrade --type rdb"));
            }
            Assert.That(m_scene.TerrainMaterials.Available, Is.False);
            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
        }

        [Test]
        public void AnUnavailableServiceChangesNothingAndWritesNothing()
        {
            Start(store => store.TerrainMaterialsFailing = true);
            m_store.TerrainMaterialsFailing = false;
            int stores = m_store.TerrainMaterialStores;

            Assert.That(m_scene.TerrainMaterials.SetMaterials(Four()), Is.EqualTo(TerrainChange.Failed));

            Assert.That(m_store.TerrainMaterialStores, Is.EqualTo(stores));
            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
        }

        [Test]
        public void ASetIsStoredFirstAndThenHeldInMemoryAsCopies()
        {
            Start();
            UUID[] ids = Four();

            Assert.That(m_scene.TerrainMaterials.SetMaterials(ids), Is.EqualTo(TerrainChange.Changed));

            Assert.That(m_store.LoadTerrainMaterials(m_regionId).Materials, Is.EqualTo(ids));
            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(ids));
            ids[0] = UUID.Random();
            Assert.That(m_scene.TerrainMaterials.Ids()[0], Is.Not.EqualTo(ids[0]), "the caller's array is not the service's");
            m_scene.TerrainMaterials.Ids()[1] = UUID.Zero;
            Assert.That(m_scene.TerrainMaterials.Ids()[1], Is.Not.EqualTo(UUID.Zero), "what it hands out is a copy");
        }

        [Test]
        public void TheSameSetAgainChangesNothingAndWritesNothing()
        {
            Start();
            UUID[] ids = Four();
            m_scene.TerrainMaterials.SetMaterials(ids);
            int stores = m_store.TerrainMaterialStores;

            Assert.That(m_scene.TerrainMaterials.SetMaterials((UUID[])ids.Clone()), Is.EqualTo(TerrainChange.Unchanged));

            Assert.That(m_store.TerrainMaterialStores, Is.EqualTo(stores));
        }

        [Test]
        public void ASetOfTheWrongSizeOrWithANullIdIsRefused()
        {
            Start();
            UUID[] ids = Four();

            Assert.That(m_scene.TerrainMaterials.SetMaterials(new[] { ids[0], ids[1], ids[2] }), Is.EqualTo(TerrainChange.Failed));
            Assert.That(m_scene.TerrainMaterials.SetMaterials(new[] { ids[0], ids[1], ids[2], UUID.Zero }), Is.EqualTo(TerrainChange.Failed));
            Assert.That(m_scene.TerrainMaterials.SetMaterials(null), Is.EqualTo(TerrainChange.Failed));

            Assert.That(m_store.TerrainMaterialStores, Is.EqualTo(0));
            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
        }

        [Test]
        public void ChangingTheSetKeepsTheOverrides()
        {
            Start();
            m_scene.TerrainMaterials.SetMaterials(Four());
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { Slot(2, 0.75f) });

            m_scene.TerrainMaterials.SetMaterials(Four());

            Assert.That(m_scene.TerrainMaterials.Overrides().Select(o => o.Face), Is.EqualTo(new uint[] { 2 }));
            Assert.That(m_store.LoadTerrainMaterials(m_regionId).Overrides, Has.Count.EqualTo(1));
        }

        [Test]
        public void OverridesAreStoredWhetherOrNotTheRegionHasASet()
        {
            Start();

            Assert.That(m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { Slot(0, 0.5f), Slot(3, 0.25f) }), Is.EqualTo(TerrainChange.Changed));

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            StoredTerrainMaterials row = m_store.LoadTerrainMaterials(m_regionId);
            Assert.That(row.HasMaterials, Is.False);
            Assert.That(row.Overrides, Has.Count.EqualTo(2));
        }

        [Test]
        public void TheSameOverridesAgainChangeNothingAndWriteNothing()
        {
            Start();
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { Slot(0, 0.5f) });
            int stores = m_store.TerrainMaterialStores;

            Assert.That(m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { Slot(0, 0.5f) }), Is.EqualTo(TerrainChange.Unchanged));

            Assert.That(m_store.TerrainMaterialStores, Is.EqualTo(stores));
        }

        [Test]
        public void OverridesAreNormalisedAndOnlyTheFourSlotsAreKept()
        {
            Start();

            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { new GltfOverride { Face = 0, Metallic = 9f }, Slot(4, 0.5f), new GltfOverride { Face = 1 } });

            List<GltfOverride> kept = m_scene.TerrainMaterials.Overrides();
            Assert.That(kept, Has.Count.EqualTo(1), "a slot of 4 or more and an empty record are dropped");
            Assert.That(kept[0].Metallic, Is.EqualTo(1f));
        }

        [Test]
        public void NoOverridesAndNoSetRemovesTheRow()
        {
            Start();
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { Slot(0, 0.5f) });

            Assert.That(m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride>()), Is.EqualTo(TerrainChange.Changed));

            Assert.That(m_store.LoadTerrainMaterials(m_regionId), Is.Null, "no row means textures, as before");
        }

        [Test]
        public void ClearRemovesTheSetAndTheOverridesAndTheRow()
        {
            Start();
            m_scene.TerrainMaterials.SetMaterials(Four());
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { Slot(1, 0.5f) });

            Assert.That(m_scene.TerrainMaterials.Clear(), Is.EqualTo(TerrainChange.Changed));

            Assert.That(m_scene.TerrainMaterials.HasMaterials, Is.False);
            Assert.That(m_scene.TerrainMaterials.Overrides(), Is.Empty);
            Assert.That(m_store.LoadTerrainMaterials(m_regionId), Is.Null);
        }

        [Test]
        public void ClearingWhatIsNotThereChangesNothingAndWritesNothing()
        {
            Start();

            Assert.That(m_scene.TerrainMaterials.Clear(), Is.EqualTo(TerrainChange.Unchanged));

            Assert.That(m_store.TerrainMaterialClears + m_store.TerrainMaterialStores, Is.EqualTo(0));
        }

        [Test]
        public void AStoreFailureLeavesMemoryAsItWasAndIsReported()
        {
            Start();
            UUID[] first = Four();
            m_scene.TerrainMaterials.SetMaterials(first);
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { Slot(0, 0.5f) });

            m_store.TerrainMaterialsFailing = true;
            Assert.That(m_scene.TerrainMaterials.SetMaterials(Four()), Is.EqualTo(TerrainChange.Failed));
            Assert.That(m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { Slot(1, 0.9f) }), Is.EqualTo(TerrainChange.Failed));
            Assert.That(m_scene.TerrainMaterials.Clear(), Is.EqualTo(TerrainChange.Failed));

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(first));
            Assert.That(m_scene.TerrainMaterials.Overrides().Select(o => o.Face), Is.EqualTo(new uint[] { 0 }));
        }

        [Test]
        public void AFailureIsLoggedWithTheTypeOfTheExceptionAndNoIds()
        {
            Start();
            m_scene.TerrainMaterials.SetMaterials(Four());
            m_store.TerrainMaterialsFailing = true;
            UUID[] second = Four();

            using (RegionLogCapture log = new RegionLogCapture(log4net.Core.Level.Warn))
            {
                m_scene.TerrainMaterials.SetMaterials(second);

                Assert.That(log.Messages, Is.Not.Empty);
                Assert.That(string.Join("\n", log.Messages), Does.Contain(nameof(InvalidOperationException)));
                foreach (UUID id in second)
                    Assert.That(string.Join("\n", log.Messages), Does.Not.Contain(id.ToString()));
            }
        }

        [Test]
        public void HoldsAnswersForAnySlot()
        {
            Start();
            UUID[] ids = Four();
            m_scene.TerrainMaterials.SetMaterials(ids);

            Assert.That(ids.All(id => m_scene.TerrainMaterials.Holds(id)), Is.True);
            Assert.That(m_scene.TerrainMaterials.Holds(UUID.Random()), Is.False);
            Assert.That(m_scene.TerrainMaterials.Holds(UUID.Zero), Is.False);
        }

        [Test]
        public void ReplaceSetsTheSetAndTheOverridesTogetherInOneWrite()
        {
            Start();
            UUID[] ids = Four();

            Assert.That(m_scene.TerrainMaterials.Replace(ids, new List<GltfOverride> { Slot(2, 0.5f) }), Is.EqualTo(TerrainChange.Changed));

            Assert.That(m_store.TerrainMaterialStores, Is.EqualTo(1));
            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(ids));
            Assert.That(m_scene.TerrainMaterials.Overrides(), Has.Count.EqualTo(1));
        }

        [Test]
        public void TheLegacyTerrainTexturesAreNeverTouched()
        {
            Start();
            UUID legacy = UUID.Random();
            m_scene.RegionInfo.RegionSettings.TerrainTexture1 = legacy;
            int settingsStores = m_store.RegionSettingsStores;

            m_scene.TerrainMaterials.SetMaterials(Four());
            m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { Slot(0, 0.5f) });
            m_scene.TerrainMaterials.Clear();

            Assert.That(m_scene.RegionInfo.RegionSettings.TerrainTexture1, Is.EqualTo(legacy));
            Assert.That(m_store.RegionSettingsStores, Is.EqualTo(settingsStores), "regionsettings is not written");
        }

        // ---- the write is outside the lock readers take (review of brief 61 stage b; EnvironmentState was restructured the same way)

        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        [Test]
        public void AReaderCompletesWhileAWriteIsInTheStore()
        {
            Start();
            System.Threading.ManualResetEventSlim inStore = new System.Threading.ManualResetEventSlim(false);
            System.Threading.ManualResetEventSlim release = new System.Threading.ManualResetEventSlim(false);
            m_store.BeforeTerrainWrite = () => { inStore.Set(); release.Wait(Patience); };
            UUID[] ids = Four();
            try
            {
                System.Threading.Tasks.Task<TerrainChange> writer = System.Threading.Tasks.Task.Run(() => m_scene.TerrainMaterials.SetMaterials(ids));
                Assert.That(inStore.Wait(Patience), Is.True, "the write reached the store");

                System.Threading.Tasks.Task<bool> reader = System.Threading.Tasks.Task.Run(() =>
                {
                    // What sendRegionHandshake and the GET call on every login and every broadcast.
                    return m_scene.TerrainMaterials.Ids() == null && !m_scene.TerrainMaterials.HasMaterials && !m_scene.TerrainMaterials.Holds(ids[0])
                        && m_scene.TerrainMaterials.Overrides().Count == 0 && m_scene.TerrainMaterials.Available;
                });

                Assert.That(reader.Wait(TimeSpan.FromSeconds(3)), Is.True, "a reader is not held up by a write in the store");
                Assert.That(reader.Result, Is.True, "a change is visible only after it is stored");

                release.Set();
                Assert.That(writer.Wait(Patience), Is.True);
                Assert.That(writer.Result, Is.EqualTo(TerrainChange.Changed));
                Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(ids));
            }
            finally
            {
                release.Set();
            }
        }

        [Test]
        public void TwoWritersAtOnceLoseNeitherUpdate()
        {
            Start();
            System.Threading.ManualResetEventSlim inStore = new System.Threading.ManualResetEventSlim(false);
            System.Threading.ManualResetEventSlim release = new System.Threading.ManualResetEventSlim(false);
            int writes = 0;
            m_store.BeforeTerrainWrite = () =>
            {
                if (System.Threading.Interlocked.Increment(ref writes) == 1)
                {
                    inStore.Set();
                    release.Wait(Patience);
                }
            };
            UUID[] ids = Four();
            try
            {
                // A (the set) is in the store when B (the overrides) starts: B must build on A's result, not on the state A started from.
                System.Threading.Tasks.Task<TerrainChange> a = System.Threading.Tasks.Task.Run(() => m_scene.TerrainMaterials.SetMaterials(ids));
                Assert.That(inStore.Wait(Patience), Is.True);
                System.Threading.Tasks.Task<TerrainChange> b = System.Threading.Tasks.Task.Run(() => m_scene.TerrainMaterials.SetOverrides(new List<GltfOverride> { Slot(1, 0.5f) }));
                System.Threading.Thread.Sleep(200);
                release.Set();

                Assert.That(System.Threading.Tasks.Task.WaitAll(new System.Threading.Tasks.Task[] { a, b }, Patience), Is.True);
                Assert.That(a.Result, Is.EqualTo(TerrainChange.Changed));
                Assert.That(b.Result, Is.EqualTo(TerrainChange.Changed));
                Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(ids), "the set survived the overrides' write");
                Assert.That(m_scene.TerrainMaterials.Overrides().Select(o => o.Face), Is.EqualTo(new uint[] { 1 }), "the overrides survived the set's write");
                Assert.That(m_store.LoadTerrainMaterials(m_regionId).Materials, Is.EqualTo(ids), "and so did the stored row");
                Assert.That(m_store.LoadTerrainMaterials(m_regionId).Overrides, Has.Count.EqualTo(1));
            }
            finally
            {
                release.Set();
            }
        }

        [Test]
        public void AFailedWriteLeavesTheMemoryAsItWas()
        {
            Start();
            UUID[] ids = Four();
            m_scene.TerrainMaterials.SetMaterials(ids);
            m_store.BeforeTerrainWrite = () => throw new InvalidOperationException("away");

            Assert.That(m_scene.TerrainMaterials.Clear(), Is.EqualTo(TerrainChange.Failed));

            Assert.That(m_scene.TerrainMaterials.Ids(), Is.EqualTo(ids));
        }
    }
}
