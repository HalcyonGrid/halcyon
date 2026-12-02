using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.Null;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// A parcel's environment goes with the parcel (handoff brief 16 review L3): when the region's land is reset (clearing every parcel and making one whole-region parcel) each parcel that goes
    /// is announced as removed, so its <c>parcel_environment</c> row and its in-memory entry do not outlive it. A parcel made by subdividing has a new global id and starts with no environment
    /// (docs/environment.md).
    /// </summary>
    [TestFixture]
    public class ParcelEnvironmentCleanupTests
    {
        private Scene m_scene;
        private LandManagementModule m_land;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9265, 1000, 1000);
            m_land = new LandManagementModule();
            // Initialize reads the grid's database for the rdb hosts; the land list and the scene are all this needs.
            typeof(LandManagementModule).GetField("m_scene", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(m_land, m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [Test]
        public void ResettingTheLandAnnouncesEveryParcelThatGoes()
        {
            List<UUID> removed = new List<UUID>();
            m_scene.EventManager.OnLandObjectRemoved += id => removed.Add(id);

            m_land.ResetSimLandObjects();
            UUID first = m_land.AllParcels().Single().landData.GlobalID;
            Assert.That(removed, Is.Empty, "nothing was there to go the first time");

            m_land.ResetSimLandObjects();

            Assert.That(removed, Is.EqualTo(new[] { first }));
            Assert.That(m_land.AllParcels().Single().landData.GlobalID, Is.Not.EqualTo(first), "the new whole-region parcel has a global id of its own");
        }

        [Test]
        public void AParcelsEnvironmentRowAndEntryGoWhenTheLandIsReset()
        {
            NullDataStore store = new NullDataStore();
            EnvironmentState state = new EnvironmentState(m_scene.RegionInfo.RegionID, store, id => null);
            Assert.That(state.Load(), Is.True);
            m_scene.EventManager.OnLandObjectRemoved += state.ParcelRemoved;

            m_land.ResetSimLandObjects();
            UUID parcel = m_land.AllParcels().Single().landData.GlobalID;
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            Assert.That(state.ApplyTrusted(parcel, 1, -1, OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = new OSDMap { ["day_cycle"] = day } })).Ok, Is.True);
            Assert.That(store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID), Has.Count.EqualTo(1));

            m_land.ResetSimLandObjects();

            Assert.That(store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID), Is.Empty, "no row for a parcel that is gone");
            Assert.That(state.ParcelVersion(parcel), Is.EqualTo(EnvironmentState.UnsetVersion), "and no entry in memory");
        }
    }
}
