using System.Collections.Specialized;
using System.Net;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Who may change an extended environment, against the real permissions module (handoff brief 16 items 3, review M3 and H2): a region's by an estate manager (non-god), the estate owner or a god and
    /// nobody else; a parcel's by its owner, a member of the owning group with the land-environment power, an estate manager, or a god while the region allows parcel environments; and, once an estate
    /// manager has switched them off, only by a god. A refusal changes nothing, and an unknown parcel is not found.
    /// </summary>
    [TestFixture]
    public class ExtEnvironmentCapsTests
    {
        private readonly UUID m_regionId = UUID.Random();
        private Scene m_scene;
        private TestCommunicationsManager.TestProfiles m_profiles;
        private EnvironmentState m_state;
        private ILandObject m_parcel;
        private LandData m_land;
        private IGroupsModule m_groups;

        private readonly UUID m_owner = UUID.Random();
        private readonly UUID m_stranger = UUID.Random();
        private readonly UUID m_manager = UUID.Random();
        private readonly UUID m_estateOwner = UUID.Random();
        private readonly UUID m_god = UUID.Random();
        private readonly UUID m_group = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9262, 1000, 1000, m_regionId, "Environment Caps Region");
            m_profiles = ((TestCommunicationsManager)m_scene.CommsManager).Profiles;

            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            new PermissionsModule().Initialize(m_scene, startup);

            m_profiles.Set(m_god, 200);
            m_profiles.Set(m_manager, 0);
            m_scene.RegionInfo.EstateSettings.AddEstateManager(m_manager);
            m_scene.RegionInfo.EstateSettings.EstateOwner = m_estateOwner;

            m_land = new LandData { GlobalID = UUID.Random(), OwnerID = m_owner };
            m_parcel = Substitute.For<ILandObject>();
            m_parcel.landData.Returns(m_land);
            ILandChannel land = Substitute.For<ILandChannel>();
            land.GetLandObject(Arg.Any<int>()).Returns((ILandObject)null);
            land.GetLandObject(1).Returns(m_parcel);
            m_scene.LandChannel = land;

            m_groups = Substitute.For<IGroupsModule>();
            m_scene.RegisterModuleInterface<IGroupsModule>(m_groups);

            m_state = new EnvironmentState(m_regionId, new Halcyon.Data.Null.NullDataStore(), id => null);
            Assert.That(m_state.Load(), Is.True);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private ExtEnvironmentCaps For(UUID agent) { return new ExtEnvironmentCaps(m_scene, m_state, new ExtEnvironmentModule(), agent); }

        private static NameValueCollection Parcel { get { return new NameValueCollection { ["parcelid"] = "1" }; } }

        private static string Body(string name)
        {
            OSDMap day = DefaultEnvironments.DefaultDayCycle();
            day["name"] = OSD.FromString(name);
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = new OSDMap { ["day_cycle"] = day } });
        }

        private static HttpStatusCode Status(CapsAnswer answer) { return (HttpStatusCode)answer.Status; }

        /// <summary>The land is group-owned and <paramref name="agent"/> is in the group with these powers.</summary>
        private void GroupOwns(UUID agent, ulong powers)
        {
            m_land.GroupID = m_group;
            m_land.IsGroupOwned = true;
            m_land.OwnerID = m_group;
            m_groups.GetMembershipData(agent).Returns(new[] { new GroupMembershipData { GroupID = m_group, GroupPowers = powers } });
        }

        [Test]
        public void ARegionsEnvironmentIsChangedByAnEstateManagerTheEstateOwnerAndAGodAndByNoOneElse()
        {
            Assert.That(Status(For(m_manager).Set(new NameValueCollection(), Body("By a manager"))), Is.EqualTo(HttpStatusCode.OK), "a real, non-god estate manager");
            Assert.That(Status(For(m_estateOwner).Set(new NameValueCollection(), Body("By the owner"))), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Status(For(m_god).Set(new NameValueCollection(), Body("By a god"))), Is.EqualTo(HttpStatusCode.OK));

            int version = m_state.RegionVersion;
            Assert.That(Status(For(m_stranger).Set(new NameValueCollection(), Body("By a stranger"))), Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(Status(For(m_owner).Set(new NameValueCollection(), Body("By a parcel owner"))), Is.EqualTo(HttpStatusCode.Forbidden), "owning a parcel is not owning the region");
            Assert.That(Status(For(m_stranger).Reset(new NameValueCollection())), Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(m_state.RegionVersion, Is.EqualTo(version), "a refusal changes nothing");
        }

        [Test]
        public void ASettingsAssetIsUsedOnlyByAnAgentWhoseInventoryNamesItNotByAnyoneWhoKnowsItsId()
        {
            AssetBase asset = new AssetBase { FullID = UUID.Random(), Type = (sbyte)AssetType.Settings, Data = SettingsAsset.ToAssetBytes(DefaultEnvironments.DefaultDayCycle()) };
            m_state = new EnvironmentState(m_regionId, new Halcyon.Data.Null.NullDataStore(), id => id == asset.FullID ? asset : null, (agent, id) => agent == m_manager && id == asset.FullID);
            Assert.That(m_state.Load(), Is.True);
            string body = OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = new OSDMap { ["day_asset"] = OSD.FromUUID(asset.FullID) } });

            Assert.That(Status(For(m_estateOwner).Set(new NameValueCollection(), body)), Is.EqualTo(HttpStatusCode.BadRequest), "the estate owner may change the region but has no item for that asset");
            Assert.That(m_state.RegionVersion, Is.EqualTo(1));
            Assert.That(Status(For(m_manager).Set(new NameValueCollection(), body)), Is.EqualTo(HttpStatusCode.OK), "the manager has one");
        }

        [Test]
        public void AParcelOwnerWhoIsNotAGodChangesAndResetsTheirParcel()
        {
            CapsAnswer set = For(m_owner).Set(Parcel, Body("My parcel"));
            Assert.That(Status(set), Is.EqualTo(HttpStatusCode.OK), set.Body);
            Assert.That(m_state.ParcelVersion(m_land.GlobalID), Is.GreaterThan(0));
            Assert.That(Status(For(m_owner).Reset(Parcel)), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public void AStrangerIsRefusedAParcelAndTheAnswerDoesNotEchoTheRequest()
        {
            CapsAnswer answer = For(m_stranger).Set(Parcel, Body("Secret name"));

            Assert.That(Status(answer), Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(answer.Body, Does.Not.Contain("Secret name"));
            Assert.That(m_state.ParcelVersion(m_land.GlobalID), Is.EqualTo(EnvironmentState.UnsetVersion), "nothing was stored");
            Assert.That(Status(For(m_stranger).Reset(Parcel)), Is.EqualTo(HttpStatusCode.Forbidden));
        }

        [Test]
        public void AMemberOfTheOwningGroupMayChangeTheParcelOnlyWithTheLandEnvironmentPower()
        {
            UUID with = UUID.Random(), without = UUID.Random(), outsider = UUID.Random();
            GroupOwns(with, 1UL << 46);
            m_groups.GetMembershipData(without).Returns(new[] { new GroupMembershipData { GroupID = m_group, GroupPowers = ~(1UL << 46) } });

            Assert.That(Status(For(with).Set(Parcel, Body("Group day"))), Is.EqualTo(HttpStatusCode.OK), "power 46, the land-environment power");
            Assert.That(Status(For(without).Set(Parcel, Body("Other day"))), Is.EqualTo(HttpStatusCode.Forbidden), "a member with every power but that one");
            Assert.That(Status(For(outsider).Set(Parcel, Body("Outsider"))), Is.EqualTo(HttpStatusCode.Forbidden), "not a member");
        }

        [Test]
        public void AnEstateManagerWithNoRightOnTheParcelIsRefusedItThroughTheViewerAsItIsByScript()
        {
            // Brief 98, measured in Second Life: every control of About Land > Environment is disabled for an estate manager who is no more than a member of the owning group.
            CapsAnswer set = For(m_manager).Set(Parcel, Body("Manager's parcel day"));
            Assert.That(Status(set), Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(set.Body, Does.Contain("may not change the environment of this parcel"));
            Assert.That(Status(For(m_manager).Reset(Parcel)), Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(Status(For(m_estateOwner).Set(Parcel, Body("Estate owner's day"))), Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(m_state.ParcelVersion(m_land.GlobalID), Is.EqualTo(EnvironmentState.UnsetVersion), "nothing was stored");

            GroupOwns(m_manager, 0);
            Assert.That(Status(For(m_manager).Set(Parcel, Body("Member's day"))), Is.EqualTo(HttpStatusCode.Forbidden), "group-owned land, a member with no power");
        }

        [Test]
        public void AnEstateManagerWhoOwnsTheParcelOrHoldsPowerFortySixChangesIt()
        {
            m_land.OwnerID = m_manager;
            Assert.That(Status(For(m_manager).Set(Parcel, Body("Mine"))), Is.EqualTo(HttpStatusCode.OK));

            UUID member = UUID.Random();
            m_scene.RegionInfo.EstateSettings.AddEstateManager(member);
            GroupOwns(member, 1UL << 46);
            Assert.That(Status(For(member).Set(Parcel, Body("The group's"))), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public void WithParcelEnvironmentsSwitchedOffOnlyAGodMayChangeAParcelAndEveryoneElseIsToldWhy()
        {
            Assert.That(m_state.SetAllowParcelOverride(false), Is.True);

            foreach (UUID agent in new[] { m_owner, m_manager, m_estateOwner, m_stranger })
            {
                CapsAnswer set = For(agent).Set(Parcel, Body("Not now"));
                Assert.That(Status(set), Is.EqualTo(HttpStatusCode.Forbidden), "agent " + agent);
                Assert.That(set.Body, Does.Contain("does not allow parcel environments"));
                Assert.That(Status(For(agent).Reset(Parcel)), Is.EqualTo(HttpStatusCode.Forbidden));
            }
            Assert.That(m_state.ParcelVersion(m_land.GlobalID), Is.EqualTo(EnvironmentState.UnsetVersion));

            Assert.That(Status(For(m_god).Set(Parcel, Body("A god's day"))), Is.EqualTo(HttpStatusCode.OK), "the viewers let a god through");
            Assert.That(Status(For(m_manager).Set(new NameValueCollection(), Body("The region's day"))), Is.EqualTo(HttpStatusCode.OK), "the region's own is not affected by the switch");
        }

        [Test]
        public void AnEstateManagerSwitchesParcelEnvironmentsBackOnAndTheOwnerMayAgain()
        {
            m_state.SetAllowParcelOverride(false);
            Assert.That(Status(For(m_owner).Set(Parcel, Body("No"))), Is.EqualTo(HttpStatusCode.Forbidden));

            m_state.SetAllowParcelOverride(true);

            Assert.That(Status(For(m_owner).Set(Parcel, Body("Yes"))), Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public void ARegionsEnvironmentCanBeReadByAnyoneAndAParcelThatIsNotThereIsNotFound()
        {
            Assert.That(Status(For(m_stranger).Read(new NameValueCollection())), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Status(For(m_stranger).Read(Parcel)), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Status(For(m_stranger).Read(new NameValueCollection { ["parcelid"] = "77" })), Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(Status(For(m_owner).Set(new NameValueCollection { ["parcelid"] = "77" }, Body("x"))), Is.EqualTo(HttpStatusCode.NotFound), "the same answer whoever asks");
            Assert.That(Status(For(m_owner).Set(new NameValueCollection { ["parcelid"] = "x" }, Body("x"))), Is.EqualTo(HttpStatusCode.BadRequest));
        }

        private static UUID RegionIdOf(CapsAnswer answer)
        {
            OSDMap body = (OSDMap)OSDParser.DeserializeLLSDXml(answer.Body);
            return ((OSDMap)body["environment"])["region_id"].AsUUID();
        }

        [Test]
        public void AnAgentWhoseCircuitIsNotOpenYetIsToldNoRegionIdSoTheViewerDoesNotDropTheAnswer()
        {
            // A viewer learns its region's id from the RegionHandshake, sent when its circuit opens; an answer that names the region before then is dropped by the viewer, which keeps its own sky.
            UUID agent = UUID.Random();
            Assert.That(RegionIdOf(For(agent).Read(new NameValueCollection())), Is.EqualTo(UUID.Zero), "no presence yet");
            Assert.That(RegionIdOf(For(agent).Read(Parcel)), Is.EqualTo(UUID.Zero), "a parcel's answer is checked the same way");

            MockClientAPI client = new MockClientAPI { AgentId = agent, Scene = m_scene };
            m_scene.SceneContents.AddScenePresence(new ScenePresence(m_scene, 256f, client) { UUID = agent, LocalId = 901, IsChildAgent = false });

            Assert.That(RegionIdOf(For(agent).Read(new NameValueCollection())), Is.EqualTo(m_regionId), "once the viewer has its handshake the answer names the region, so a stale answer from another region is still dropped");
            Assert.That(RegionIdOf(For(agent).Read(Parcel)), Is.EqualTo(m_regionId));
        }
    }
}
