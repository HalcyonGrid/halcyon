using System.Linq;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.CoreModules.World.Permissions;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NSubstitute;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// Who may change an environment, as <c>llSetEnvironment</c> asks it of the script's OWNER (docs/environment.md "llSetEnvironment"): the pure rule <see cref="EnvironmentPermission.MayChange"/> against the
    /// real permissions module the simulator loads. It is the rule the <c>ExtEnvironment</c> capability applies to a person, so a script can do nothing its owner could not do from the viewer: a region by an
    /// estate manager (the estate owner, a god); a parcel by its owner, a member of the owning group with the land-environment power (group power 46) or a god (an estate manager only when one of those holds for them: brief 98), and, once an estate manager
    /// has switched parcel environments off, by a god only.
    /// </summary>
    [TestFixture]
    public class ScriptEnvironmentPermissionTests
    {
        private Scene m_scene;
        private TestCommunicationsManager.TestProfiles m_profiles;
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
            m_scene = SceneHelper.CreateFullScene(9271, 1000, 1000, UUID.Random(), "Script Environment Permission Region");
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

            m_groups = Substitute.For<IGroupsModule>();
            m_scene.RegisterModuleInterface<IGroupsModule>(m_groups);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private bool May(UUID user, ILandObject parcel, bool allowParcelOverride = true)
        {
            return EnvironmentPermission.MayChange(m_scene, allowParcelOverride, user, parcel);
        }

        /// <summary>The land is group-owned and <paramref name="agent"/> is in the group with these powers.</summary>
        private void GroupOwns(UUID agent, ulong powers)
        {
            m_land.GroupID = m_group;
            m_land.IsGroupOwned = true;
            m_land.OwnerID = m_group;
            m_groups.GetMembershipData(agent).Returns(new[] { new GroupMembershipData { GroupID = m_group, GroupPowers = powers } });
        }

        // ---- the region

        [Test]
        public void TheRegionsEnvironmentMayBeChangedByAnEstateManagerTheEstateOwnerAndAGod()
        {
            Assert.That(May(m_manager, null), Is.True, "a real estate manager who is not a god");
            Assert.That(May(m_estateOwner, null), Is.True);
            Assert.That(May(m_god, null), Is.True);
        }

        [Test]
        public void TheRegionsEnvironmentMayNotBeChangedByAStrangerOrByTheOwnerOfAParcel()
        {
            Assert.That(May(m_stranger, null), Is.False);
            Assert.That(May(m_owner, null), Is.False, "owning a parcel is not owning the region");
        }

        [Test]
        public void TheSwitchForParcelEnvironmentsDoesNotTouchTheRegionsOwnRule()
        {
            Assert.That(May(m_manager, null, allowParcelOverride: false), Is.True);
            Assert.That(May(m_stranger, null, allowParcelOverride: false), Is.False);
        }

        // ---- a parcel

        [Test]
        public void AParcelsEnvironmentMayBeChangedByItsOwner()
        {
            Assert.That(May(m_owner, m_parcel), Is.True);
        }

        [Test]
        public void AParcelsEnvironmentMayNotBeChangedByAStranger()
        {
            Assert.That(May(m_stranger, m_parcel), Is.False);
        }

        [Test]
        public void AParcelsEnvironmentMayBeChangedByAGod()
        {
            Assert.That(May(m_god, m_parcel), Is.True);
        }

        [Test]
        public void AnEstateManagerWithNoRightOnAParcelMayNotChangeItEvenThoughTheRegionsIsTheirs()
        {
            // Brief 98, measured in Second Life: an estate manager who is no more than a member of the group that owns the parcel changes nothing there. There is no estate-manager clause for a parcel.
            Assert.That(May(m_manager, m_parcel), Is.False, "resident-owned land (not measured in Second Life: the same rule)");
            Assert.That(May(m_estateOwner, m_parcel), Is.False, "the estate owner is an estate manager too");
            Assert.That(May(m_manager, null), Is.True, "the region's own environment stays theirs");

            m_land.GroupID = m_group;
            m_land.IsGroupOwned = true;
            m_land.OwnerID = m_group;
            Assert.That(May(m_manager, m_parcel), Is.False, "group-owned land and no group power");
        }

        [Test]
        public void AnEstateManagerWhoIsAlsoAMemberOfTheOwningGroupNeedsThePowerLikeAnyoneElse()
        {
            UUID withoutPower = UUID.Random();
            m_scene.RegionInfo.EstateSettings.AddEstateManager(withoutPower);
            GroupOwns(withoutPower, (1UL << 45) | (1UL << 47));
            Assert.That(May(withoutPower, m_parcel), Is.False, "a plain member of the group, with a neighbouring power");

            UUID withPower = UUID.Random();
            m_scene.RegionInfo.EstateSettings.AddEstateManager(withPower);
            GroupOwns(withPower, ExtEnvironmentModule.LandEnvironmentPower);
            Assert.That(May(withPower, m_parcel), Is.True, "a group member with power 46 keeps it whether or not they manage the estate");
        }

        [Test]
        public void AnEstateManagerWhoOwnsTheParcelMayChangeIt()
        {
            m_land.OwnerID = m_manager;
            Assert.That(May(m_manager, m_parcel), Is.True);

            m_land.OwnerID = m_estateOwner;
            Assert.That(May(m_estateOwner, m_parcel), Is.True);
        }

        [Test]
        public void AnEstateManagerWhoseScriptIsDeededToTheOwningGroupMayStillBeTheGroupsScript()
        {
            // The script's owner is then the group, which is not an estate manager.
            GroupOwns(m_manager, 0);
            Assert.That(May(m_group, m_parcel), Is.True);
            Assert.That(May(m_manager, m_parcel), Is.False);
        }

        [Test]
        public void AMemberOfTheOwningGroupMayChangeItOnlyWithTheLandEnvironmentPower()
        {
            // One agent for each case: the permissions module caches a member's powers for a while.
            UUID withPower = UUID.Random(), neighbour = UUID.Random(), none = UUID.Random();
            GroupOwns(withPower, ExtEnvironmentModule.LandEnvironmentPower);
            GroupOwns(neighbour, (1UL << 45) | (1UL << 47));
            GroupOwns(none, 0);

            Assert.That(May(withPower, m_parcel), Is.True, "power 46 in the group that owns the parcel");
            Assert.That(May(neighbour, m_parcel), Is.False, "a neighbouring power is not the land-environment power");
            Assert.That(May(none, m_parcel), Is.False, "a member with no power");
        }

        [Test]
        public void AMemberOfAnotherGroupMayNot()
        {
            m_land.GroupID = m_group;
            m_land.IsGroupOwned = true;
            m_land.OwnerID = m_group;
            m_groups.GetMembershipData(m_stranger).Returns(new[] { new GroupMembershipData { GroupID = UUID.Random(), GroupPowers = ulong.MaxValue } });

            Assert.That(May(m_stranger, m_parcel), Is.False);
        }

        [Test]
        public void AScriptDeededToTheGroupThatOwnsTheParcelMayChangeIt()
        {
            // The owner of a group-deeded object is the group itself.
            GroupOwns(m_stranger, 0);
            Assert.That(May(m_group, m_parcel), Is.True);
        }

        [Test]
        public void ThePowerOfAGroupThatDoesNotOwnTheParcelCountsForNothing()
        {
            m_land.GroupID = m_group;   // the parcel is only tagged with the group, it is still the owner's
            m_groups.GetMembershipData(m_stranger).Returns(new[] { new GroupMembershipData { GroupID = m_group, GroupPowers = ExtEnvironmentModule.LandEnvironmentPower } });

            Assert.That(May(m_stranger, m_parcel), Is.False);
        }

        // ---- the groups lookup is bounded

        private int Lookups(UUID agent)
        {
            return m_groups.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(IGroupsModule.GetMembershipData) && (UUID)c.GetArguments()[0] == agent);
        }

        [Test]
        public void AStrangerWithNoPresenceOnGroupLandCostsOneGroupsLookupNoMatterHowOftenItAsks()
        {
            // The owner is logged out (no ScenePresence) and the target parcel is group-owned: the answer comes from the groups service, once, and the refusal is remembered (a negative cache entry).
            GroupOwns(m_owner, ExtEnvironmentModule.LandEnvironmentPower);   // a member: someone else, so that the parcel is a group parcel
            for (int i = 0; i < 200; i++)
                Assert.That(May(m_stranger, m_parcel), Is.False);

            Assert.That(Lookups(m_stranger), Is.LessThanOrEqualTo(1), "a script looping with no sleep must not become a stream of groups-service lookups");
        }

        [Test]
        public void AnOwnerThatIsAnotherGroupAlsoCostsOneLookup()
        {
            GroupOwns(m_owner, ExtEnvironmentModule.LandEnvironmentPower);
            UUID otherGroup = UUID.Random();   // a script deeded to a group that does not own the parcel
            for (int i = 0; i < 200; i++)
                Assert.That(May(otherGroup, m_parcel), Is.False);

            Assert.That(Lookups(otherGroup), Is.LessThanOrEqualTo(1));
        }

        [Test]
        public void AMemberWhoIsLoggedOutMayChangeTheParcelThroughTheLookupAndANonMemberMayNot()
        {
            // docs/environment.md: no active agent is needed; the groups service says who is a member. Fails closed for a non-member.
            UUID memberWithPower = UUID.Random(), memberWithout = UUID.Random(), nonMember = UUID.Random();
            GroupOwns(memberWithPower, ExtEnvironmentModule.LandEnvironmentPower);
            m_groups.GetMembershipData(memberWithout).Returns(new[] { new GroupMembershipData { GroupID = m_group, GroupPowers = 0 } });
            m_groups.GetMembershipData(nonMember).Returns(new GroupMembershipData[0]);

            Assert.That(m_scene.GetScenePresence(memberWithPower), Is.Null, "no agent in the region");
            Assert.That(May(memberWithPower, m_parcel), Is.True);
            Assert.That(May(memberWithout, m_parcel), Is.False);
            Assert.That(May(nonMember, m_parcel), Is.False, "fails closed");
        }

        [Test]
        public void AScriptOwnedByTheOwnerOfParcelAMayNotChangeParcelB()
        {
            LandData landB = new LandData { GlobalID = UUID.Random(), OwnerID = UUID.Random() };
            ILandObject parcelB = Substitute.For<ILandObject>();
            parcelB.landData.Returns(landB);

            Assert.That(May(m_owner, m_parcel), Is.True, "its own parcel");
            Assert.That(May(m_owner, parcelB), Is.False, "another resident's parcel");
            Assert.That(May(landB.OwnerID, parcelB), Is.True);
            Assert.That(May(landB.OwnerID, m_parcel), Is.False);
        }

        // ---- the switch

        [Test]
        public void WithParcelEnvironmentsSwitchedOffOnlyAGodMayChangeAParcel()
        {
            Assert.That(May(m_god, m_parcel, allowParcelOverride: false), Is.True, "the viewers' own rule: a god always");
            m_land.OwnerID = m_manager;
            Assert.That(May(m_manager, m_parcel, allowParcelOverride: false), Is.False, "an estate manager who owns the parcel is told no too");
            m_land.OwnerID = m_owner;
            Assert.That(May(m_owner, m_parcel, allowParcelOverride: false), Is.False);
            Assert.That(May(m_manager, m_parcel, allowParcelOverride: false), Is.False, "an estate manager too, as the viewers have it");
            Assert.That(May(m_stranger, m_parcel, allowParcelOverride: false), Is.False);
        }

        [Test]
        public void AccountWithALowerGodLevelThanTheModuleRequiresIsNoGod()
        {
            m_profiles.Set(m_stranger, 100);
            Assert.That(May(m_stranger, m_parcel, allowParcelOverride: false), Is.False);
            Assert.That(May(m_stranger, null), Is.False);
        }

        [Test]
        public void TheNullUserMayDoNothing()
        {
            Assert.That(May(UUID.Zero, m_parcel), Is.False);
            Assert.That(May(UUID.Zero, null), Is.False);
        }
    }
}
