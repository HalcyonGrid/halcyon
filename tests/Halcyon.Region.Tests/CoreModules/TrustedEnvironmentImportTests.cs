using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Configuration;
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
    /// The two trusted imports beside <c>ImportRegionEnvironment</c> (handoff brief 107, stage 2b): <c>ImportParcelEnvironment</c> and <c>ImportScriptOverrides</c>, for the start-up step that seeds a region's land. They are the operator's:
    /// a parcel's environment is applied as an archive's region environment is (the store's trusted path, stored as a viewer's, source 1), and the layer scripts put on an environment is applied without the agent and script checks
    /// llSetEnvironment makes. Nothing a viewer, a script or an admin route can reach calls them (<see cref="NoLslCapabilityOrAdminRouteCallsThem"/>).
    /// </summary>
    [TestFixture]
    public class TrustedEnvironmentImportTests
    {
        private sealed class CountingEstate : IEstateModule
        {
            public string Name { get { return "Counting estate module"; } }
            public bool IsSharedModule { get { return false; } }
            public void Initialize(Scene scene, IConfigSource source) { }
            public void PostInitialize() { }
            public void Close() { }
            public uint GetRegionFlags() { return 0; }
            public bool IsManager(UUID avatarID) { return false; }
            public void sendRegionHandshakeToAll() { }
            public int RegionInfos;
            public void sendRegionInfoPacketToAll() { RegionInfos++; }
            public EstateResult EstateBanUser(UUID user, bool isBanned) { return EstateResult.Success; }
            public EstateResult EstateAllowUser(UUID user, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateAllowGroup(UUID group, bool isAllowed) { return EstateResult.Success; }
            public EstateResult EstateQueryBannedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedUser(UUID user) { return EstateResult.Success; }
            public EstateResult EstateQueryAllowedGroup(UUID group) { return EstateResult.Success; }
        }

        private Scene m_scene;
        private LandManagementModule m_land;
        private ExtEnvironmentModule m_environment;
        private CountingEstate m_estate;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9271, 1000, 1000);
            m_estate = new CountingEstate();
            m_scene.RegisterModuleInterface<IEstateModule>(m_estate);
            m_land = new LandManagementModule();
            typeof(LandManagementModule).GetField("m_scene", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(m_land, m_scene);
            m_scene.LandChannel = new LandChannel(m_scene, m_land);
            m_environment = new ExtEnvironmentModule();
            m_environment.Initialize(new ConfigSource());
            m_environment.AddRegion(m_scene);
            m_land.ResetSimLandObjects();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private NullDataStore Store { get { return (NullDataStore)m_scene.StorageManager.DataStore; } }

        private ILandObject Parcel { get { return m_land.AllParcels().Single(); } }

        private static string Body(string name)
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            day["name"] = OSD.FromString(name);
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = new OSDMap { ["day_cycle"] = day } });
        }

        private static IReadOnlyList<object> RedWater()
        {
            return new object[] { EnvironmentRule.WATER_FOG, new Vector3(0.9f, 0.1f, 0.1f), 3.0, 1.0 };
        }

        // ---- ImportParcelEnvironment ---------------------------------------------------------------------------------

        [Test]
        public void AParcelsEnvironmentIsAppliedAsAnArchiveAppliesARegionsAndStoredAsAViewerSetsIt()
        {
            ILandObject parcel = Parcel;
            int infos = m_estate.RegionInfos;

            Assert.That(m_environment.ImportParcelEnvironment(parcel.landData.GlobalID, parcel.landData.LocalID, Body("Parcel day")), Is.True);

            StoredEnvironment row = Store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID).Single();
            Assert.That(row.ParcelId, Is.EqualTo(parcel.landData.GlobalID));
            Assert.That(row.Source, Is.EqualTo(StoredEnvironment.SourceViewer), "source 1: what a viewer-set environment looks like");
            Assert.That(row.DayCycle, Does.Contain("Parcel day"));
            Assert.That(m_environment.ParcelEnvironmentVersion(parcel.landData.GlobalID), Is.GreaterThan(0));
            Assert.That(m_estate.RegionInfos, Is.EqualTo(infos), "a parcel's change is announced to the agents on the parcel, not as a region change");
        }

        [Test]
        public void AParcelEnvironmentThatTheStoreRefusesChangesNothing()
        {
            ILandObject parcel = Parcel;

            Assert.That(m_environment.ImportParcelEnvironment(parcel.landData.GlobalID, parcel.landData.LocalID, "not llsd at all"), Is.False);
            Assert.That(m_environment.ImportParcelEnvironment(parcel.landData.GlobalID, parcel.landData.LocalID, null), Is.False);
            Assert.That(m_environment.ImportParcelEnvironment(UUID.Zero, parcel.landData.LocalID, Body("A region, not a parcel")), Is.False, "the region's own is ImportRegionEnvironment");
            Assert.That(Store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID).Where(r => r.DayCycle != null), Is.Empty);
        }

        [Test]
        public void AParcelThatIsNotThereIsRefusedAndNothingIsStored()
        {
            Assert.That(m_environment.ImportParcelEnvironment(UUID.Random(), 99, Body("Nowhere")), Is.False);
            Assert.That(Store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID), Is.Empty);
        }

        // ---- ImportScriptOverrides -------------------------------------------------------------------------------------

        [Test]
        public void TheLayerScriptsPutOnTheRegionIsAppliedWithoutAScriptOrAnOwnerAndTheAgentsAreTold()
        {
            int infos = m_estate.RegionInfos;

            Assert.That(m_environment.ImportScriptOverrides(UUID.Zero, -1, RedWater()), Is.True);

            StoredEnvironment row = Store.LoadRegionExtEnvironment(m_scene.RegionInfo.RegionID);
            Assert.That(row.ScriptOverrides, Is.Not.Null.And.Contains("water_fog_color"));
            Assert.That(row.Source, Is.EqualTo(StoredEnvironment.SourceViewer));
            Assert.That(m_estate.RegionInfos, Is.GreaterThan(infos), "RegionChanged");
            OSDMap shown = (OSDMap)((OSDMap)OSDParser.DeserializeLLSDXml(m_environment.ExportRegionEnvironment()))["environment"];
            Assert.That(shown.ContainsKey("day_cycle"), Is.True);
        }

        [Test]
        public void AnOverrideListThatIsNotValidIsRefusedWholeAndNothingIsStored()
        {
            Assert.That(m_environment.ImportScriptOverrides(UUID.Zero, -1, new object[] { 9999, 1.0 }), Is.False, "a rule that is not one");
            Assert.That(m_environment.ImportScriptOverrides(UUID.Zero, -1, new object[] { EnvironmentRule.WATER_FOG, new Vector3(2f, 0f, 0f), 3.0, 1.0 }), Is.False, "out of range");
            Assert.That(m_environment.ImportScriptOverrides(UUID.Zero, -1, null), Is.False);
            Assert.That(Store.LoadRegionExtEnvironment(m_scene.RegionInfo.RegionID)?.ScriptOverrides, Is.Null);
        }

        [Test]
        public void AParcelWithItsOwnEnvironmentTakesAnOverrideAndOneWithoutIsRefused()
        {
            ILandObject parcel = Parcel;
            Assert.That(m_environment.ImportScriptOverrides(parcel.landData.GlobalID, parcel.landData.LocalID, RedWater()), Is.False,
                "a parcel with no environment of its own has no day to layer on: an override-only parcel cannot exist");

            Assert.That(m_environment.ImportParcelEnvironment(parcel.landData.GlobalID, parcel.landData.LocalID, Body("Own")), Is.True);
            Assert.That(m_environment.ImportScriptOverrides(parcel.landData.GlobalID, parcel.landData.LocalID, RedWater()), Is.True);
            Assert.That(Store.LoadParcelExtEnvironments(m_scene.RegionInfo.RegionID).Single().ScriptOverrides, Does.Contain("water_fog_color"));
        }

        // ---- the surface ---------------------------------------------------------------------------------------------------

        [Test]
        public void NoLslCapabilityOrAdminRouteCallsThem()
        {
            // The imports are for start-up code: nothing a viewer, a script or an operator's request can reach. A grep-style test: every file under src/ that names either method is the interface, the module, or the
            // start-up step in the simulator executable (src/Halcyon/Startup).
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            string src = Path.Combine(directory.FullName, "src");

            string[] allowed =
            {
                Path.Combine("Halcyon.Region", "Framework", "Interfaces", "IExtEnvironment.cs"),
                Path.Combine("Halcyon.Region", "CoreModules", "World", "Environment", "ExtEnvironmentModule.cs"),
                Path.Combine("Halcyon", "Startup", "RegionLandSeeder.cs"),
            };

            List<string> offenders = new List<string>();
            foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                    continue;
                string text = File.ReadAllText(file);
                if (!(text.Contains("ImportParcelEnvironment") || text.Contains("ImportScriptOverrides")))
                    continue;
                string relative = Path.GetRelativePath(src, file);
                if (!allowed.Contains(relative))
                    offenders.Add(relative);
            }

            Assert.That(offenders, Is.Empty, "only the interface, the module and the land seeding step may name the trusted imports");
        }
    }
}
