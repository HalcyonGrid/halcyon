using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules.MapNotices
{
    /// <summary>
    /// Handoff brief 123 item M1, where the hooks sit. The scene says when something that shows on the map was changed and stored (<c>EventManager.OnMapTileTainted</c>, <c>OnObjectsStored</c>); the
    /// environment state says when it has stored or removed a row. None of them does more than note the change: the work of sending is another thread's.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MapNoticeHookTests
    {
        private Scene m_scene;
        private RecordingDataStore m_store;
        private readonly List<(WorldMapTaintReason Reason, int PCode)> m_taints = new List<(WorldMapTaintReason, int)>();
        private readonly List<long> m_stored = new List<long>();

        [SetUp]
        public void SetUp()
        {
            m_taints.Clear();
            m_stored.Clear();
            m_store = new RecordingDataStore();
            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000, UUID.Random(), "Hook Region", null, m_store);
            m_scene.EventManager.OnMapTileTainted += (reason, pcode) => { lock (m_taints) m_taints.Add((reason, pcode)); };
            m_scene.EventManager.OnObjectsStored += at => { lock (m_stored) m_stored.Add(at); };
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Prim(float scale, PrimFlags flags = 0, float z = 40f)
        {
            SceneObjectPart root = new SceneObjectPart(UUID.Random(), PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, z), Quaternion.Identity, Vector3.Zero, false) { Name = "hook prim" };
            root.Scale = new Vector3(scale, scale, scale);
            root.Flags |= flags;
            SceneObjectGroup group = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(group, true);
            return group;
        }

        [Test]
        public void EveryReasonToTaintTheMapIsToldWithoutAPrimCode()
        {
            m_scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            m_scene.MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            m_scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);

            Assert.That(m_taints, Is.EqualTo(new[]
            {
                (WorldMapTaintReason.TerrainElevationChange, -1),
                (WorldMapTaintReason.TerrainTextureChange, -1),
                (WorldMapTaintReason.EnvironmentChange, -1),
            }));
        }

        [Test]
        public void APrimThatQualifiesTaintsWithItsPrimCode()
        {
            Prim(3f);

            Assert.That(m_taints, Does.Contain((WorldMapTaintReason.PrimChange, (int)PCode.Prim)));
        }

        [Test]
        public void APrimTheMapDoesNotShowTaintsNothing()
        {
            Prim(0.5f);
            Prim(3f, PrimFlags.Temporary);
            Prim(3f, PrimFlags.Physics);

            Assert.That(m_taints, Is.Empty, "too small, temporary, physical: the map does not draw them, so no notice for them");
        }

        [Test]
        public void ThePrimUpdateListNoLongerTaintsForEveryUpdateOfAPrimTheMapDoesNotShow()
        {
            SceneObjectGroup small = Prim(0.5f);
            m_taints.Clear();

            m_scene.SceneGraph.AddToUpdateList(small, small.RootPart, SceneObjectPart.UpdateLevel.Full, PrimUpdateFlags.FullUpdate);

            Assert.That(m_taints, Is.Empty);
        }

        [Test]
        public void AFinishedPersistTellsWhenItStarted()
        {
            long before = Stopwatch.GetTimestamp();
            Prim(3f);

            m_scene.Backup(true);
            long after = Stopwatch.GetTimestamp();

            Assert.That(m_stored, Has.Count.EqualTo(1));
            Assert.That(m_stored[0], Is.InRange(before, after));
        }

        [Test]
        public void APersistThatFailedTellsNothing()
        {
            Prim(3f);
            m_store.Failing = true;

            m_scene.Backup(true);

            Assert.That(m_stored, Is.Empty, "nothing was written");
        }

        [Test]
        public void TheCountOfTaintsStillCountsEveryReason()
        {
            int before = m_scene.MapTileTaintCount;

            m_scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);

            Assert.That(m_scene.MapTileTaintCount, Is.EqualTo(before + 1));
        }

        // ---- the environment state

        [Test]
        public void TheEnvironmentStateTellsAfterItStoredARow()
        {
            RecordingDataStore store = new RecordingDataStore();
            int stored = 0;
            EnvironmentState state = new EnvironmentState(UUID.Random(), store, id => null) { Stored = () => stored++ };
            state.Load();

            Assert.That(state.SetAllowParcelOverride(false), Is.True);
            Assert.That(stored, Is.EqualTo(1));

            Assert.That(state.SetAllowParcelOverride(false), Is.True, "the same again: nothing to store");
            Assert.That(stored, Is.EqualTo(1));
        }

        private static IRegionDataStore StoreHolding(params StoredEnvironment[] parcels)
        {
            IRegionDataStore store = NSubstitute.Substitute.For<IRegionDataStore>();
            store.LoadParcelExtEnvironments(NSubstitute.Arg.Any<UUID>()).Returns(new List<StoredEnvironment>(parcels));
            return store;
        }

        [Test]
        public void TheEnvironmentStateTellsAfterAParcelsRowIsRemoved()
        {
            UUID region = UUID.Random();
            UUID parcel = UUID.Random();
            IRegionDataStore store = StoreHolding(new StoredEnvironment { RegionId = region, ParcelId = parcel });
            int stored = 0;
            EnvironmentState state = new EnvironmentState(region, store, id => null);
            Assert.That(state.Load(), Is.True);
            state.Stored = () => stored++;

            state.ParcelRemoved(parcel);

            Assert.That(stored, Is.EqualTo(1));
            store.Received(1).RemoveParcelExtEnvironment(parcel);
        }

        [Test]
        public void AParcelThatHadNoEnvironmentTellsNothingWhenItGoes()
        {
            int stored = 0;
            EnvironmentState state = new EnvironmentState(UUID.Random(), StoreHolding(), id => null) { Stored = () => stored++ };
            state.Load();

            state.ParcelRemoved(UUID.Random());

            Assert.That(stored, Is.Zero, "there was nothing to remove");
        }

        [Test]
        public void TheEnvironmentStateThatCouldNotStoreTellsNothing()
        {
            IRegionDataStore store = StoreHolding();
            store.When(s => s.StoreRegionExtEnvironment(NSubstitute.Arg.Any<StoredEnvironment>())).Do(_ => throw new InvalidOperationException("the database is away"));
            int stored = 0;
            EnvironmentState state = new EnvironmentState(UUID.Random(), store, id => null) { Stored = () => stored++ };
            state.Load();

            Assert.That(state.SetAllowParcelOverride(false), Is.False);
            Assert.That(stored, Is.Zero, "the row was not written");
        }

        [Test]
        public void ACallbackThatThrowsDoesNotUndoTheStore()
        {
            RecordingDataStore store = new RecordingDataStore();
            EnvironmentState state = new EnvironmentState(UUID.Random(), store, id => null) { Stored = () => throw new InvalidOperationException("the hook failed") };
            state.Load();

            Assert.That(state.SetAllowParcelOverride(false), Is.True);
            Assert.That(state.AllowParcelOverride, Is.False, "the change is made whatever the hook does");
        }
    }
}
