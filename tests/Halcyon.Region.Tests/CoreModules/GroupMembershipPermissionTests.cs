using Halcyon.Configuration;
using Halcyon.Framework;
using System.Collections.Generic;
using Halcyon.Region.CoreModules.World.Land;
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
    /// "Is this user in the group?" for a user the region has no presence for (the offline owner of a script, a user known only by id): the permissions module asks the groups module, and the
    /// answer for a user who is not in the group, or for no answer at all, is NO. It was once a member with no powers, so every group-membership check (a group-shared object's modify, copy and
    /// task inventory edit among them) passed for a stranger. A user the region does have is answered from the client, as before.
    /// </summary>
    [TestFixture]
    public class GroupMembershipPermissionTests
    {
        /// <summary>The module with its protected group checks made reachable.</summary>
        private sealed class Probe : PermissionsModule
        {
            public bool InRole(UUID group, UUID user, ulong powers) => IsAgentInGroupRole(group, user, powers);
            public bool Has(IClientAPI client, UUID user, UUID group, ulong power) => HasGroupPower(client, user, group, power);
            public ulong? PowersOrNull(IClientAPI client, UUID user, UUID group) => GetGroupPowersOrNull(client, user, group);
            public ulong Powers(IClientAPI client, UUID user, UUID group) => GetGroupPowers(client, user, group);
        }

        private const ulong PowerA = 1UL << 3;
        private const ulong PowerB = 1UL << 9;

        private Scene m_scene;
        private Probe m_module;
        private IGroupsModule m_groups;

        private readonly UUID m_group = UUID.Random();
        private readonly UUID m_otherGroup = UUID.Random();
        private readonly UUID m_owner = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9281, 1000, 1000, UUID.Random(), "Group Membership Region");
            ConfigSource startup = new ConfigSource();
            IConfig config = startup.AddConfig("Startup");
            config.Set("serverside_object_permissions", true);
            config.Set("allow_grid_gods", true);
            m_module = new Probe();
            m_module.Initialize(m_scene, startup);

            m_groups = Substitute.For<IGroupsModule>();
            m_scene.RegisterModuleInterface<IGroupsModule>(m_groups);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private UUID Member(UUID group, ulong powers)
        {
            UUID user = UUID.Random();
            m_groups.GetMembershipData(user).Returns(new[] { new GroupMembershipData { GroupID = group, GroupPowers = powers } });
            return user;
        }

        private UUID InOnlyAnotherGroup()
        {
            return Member(m_otherGroup, ulong.MaxValue);
        }

        // ---- a user with no presence

        [Test]
        public void ANonMemberWithNoPresenceIsNotInTheGroup()
        {
            UUID stranger = InOnlyAnotherGroup();

            Assert.That(m_module.InRole(m_group, stranger, 0), Is.False, "membership only");
            Assert.That(m_module.InRole(m_group, stranger, PowerA), Is.False, "a power");
            Assert.That(m_module.PowersOrNull(null, stranger, m_group), Is.Null, "no answer for a non-member is null, never 0");
        }

        [Test]
        public void AUserWhoIsInNoGroupAtAllIsNotInTheGroup()
        {
            UUID stranger = UUID.Random();
            m_groups.GetMembershipData(stranger).Returns(new GroupMembershipData[0]);

            Assert.That(m_module.InRole(m_group, stranger, 0), Is.False);
        }

        [Test]
        public void AMemberWithNoPresenceIsInTheGroupAndHoldsExactlyItsPowers()
        {
            UUID member = Member(m_group, PowerA);

            Assert.That(m_module.InRole(m_group, member, 0), Is.True, "membership");
            Assert.That(m_module.InRole(m_group, member, PowerA), Is.True, "a power it holds");
            Assert.That(m_module.InRole(m_group, member, PowerB), Is.False, "a power it does not hold");
            Assert.That(m_module.PowersOrNull(null, member, m_group), Is.EqualTo((ulong?)PowerA));
        }

        [Test]
        public void AMemberWithNoPowersIsStillAMemberButHoldsNoPower()
        {
            UUID member = Member(m_group, 0);

            Assert.That(m_module.InRole(m_group, member, 0), Is.True, "membership is not a power");
            Assert.That(m_module.InRole(m_group, member, PowerA), Is.False);
            Assert.That(m_module.PowersOrNull(null, member, m_group), Is.EqualTo((ulong?)0));
        }

        [Test]
        public void WithNoGroupsModuleNobodyWithNoPresenceIsInAGroup()
        {
            m_scene.UnregisterModuleInterface<IGroupsModule>(m_groups);
            UUID user = UUID.Random();

            Assert.That(m_module.InRole(m_group, user, 0), Is.False);
            Assert.That(m_module.InRole(m_group, user, PowerA), Is.False);
            Assert.That(m_module.PowersOrNull(null, user, m_group), Is.Null);
        }

        [Test]
        public void WhenTheGroupsModuleHasNoAnswerNobodyWithNoPresenceIsInAGroupAndItIsAskedOnce()
        {
            UUID user = UUID.Random();
            m_groups.GetMembershipData(user).Returns((GroupMembershipData[])null);

            for (int i = 0; i < 10; i++)
                Assert.That(m_module.InRole(m_group, user, 0), Is.False, "call " + i);

            m_groups.Received(1).GetMembershipData(user);
        }

        [Test]
        public void ANonMembersNegativeAnswerIsCachedAndStaysNo()
        {
            UUID stranger = InOnlyAnotherGroup();

            for (int i = 0; i < 10; i++)
                Assert.That(m_module.InRole(m_group, stranger, 0), Is.False, "call " + i);

            m_groups.Received(1).GetMembershipData(stranger);
        }

        [Test]
        public void AMembersAnswerIsCachedToo()
        {
            UUID member = Member(m_group, PowerA);

            for (int i = 0; i < 10; i++)
                Assert.That(m_module.InRole(m_group, member, PowerA), Is.True, "call " + i);

            m_groups.Received(1).GetMembershipData(member);
        }

        [Test]
        public void TheVariantThatComparesAgainstAnAbilityStillReadsANonMemberAsHavingNone()
        {
            UUID stranger = InOnlyAnotherGroup();

            Assert.That(m_module.Powers(null, stranger, m_group), Is.EqualTo(0UL));
            Assert.That(m_module.Powers(null, stranger, m_group) & PowerA, Is.EqualTo(0UL));
        }

        // ---- a user the region has (the client path, unchanged)

        [Test]
        public void ForAPresentUserTheClientAnswersAndTheGroupsModuleIsNotAsked()
        {
            UUID user = UUID.Random();
            IClientAPI client = Substitute.For<IClientAPI>();
            client.GetGroupPowersOrNull(m_group).Returns((ulong?)PowerB);
            client.GetGroupPowersOrNull(m_otherGroup).Returns((ulong?)null);

            Assert.That(m_module.Has(client, user, m_group, 0), Is.True, "a member");
            Assert.That(m_module.Has(client, user, m_group, PowerB), Is.True);
            Assert.That(m_module.Has(client, user, m_group, PowerA), Is.False);
            Assert.That(m_module.Has(client, user, m_otherGroup, 0), Is.False, "not in that group");
            Assert.That(m_module.Has(client, user, m_otherGroup, PowerB), Is.False);
            m_groups.DidNotReceiveWithAnyArgs().GetMembershipData(default(UUID));
        }

        [Test]
        public void ForAPresentUserWhoIsInTheGroupWithNoPowersMembershipHoldsAndNoPowerDoes()
        {
            IClientAPI client = Substitute.For<IClientAPI>();
            client.GetGroupPowersOrNull(m_group).Returns((ulong?)0UL);

            Assert.That(m_module.Has(client, UUID.Random(), m_group, 0), Is.True);
            Assert.That(m_module.Has(client, UUID.Random(), m_group, PowerA), Is.False);
        }

        [Test]
        public void TheNoGroupIsNeverAGroupThatAnyoneIsIn()
        {
            IClientAPI client = Substitute.For<IClientAPI>();
            client.GetGroupPowersOrNull(UUID.Zero).Returns((ulong?)0UL);   // a viewer with no active group answers its (empty) active group for the zero id

            Assert.That(m_module.Has(client, UUID.Random(), UUID.Zero, 0), Is.False);
            Assert.That(m_module.InRole(UUID.Zero, UUID.Random(), 0), Is.False);
        }

        // ---- the group's Owners role, for an agent the region has no presence for

        private LandObject GroupParcel()
        {
            return new LandObject(m_group, true, m_scene);
        }

        private void OwnersRole(UUID roleId, params UUID[] owners)
        {
            m_groups.GetGroupRecord(m_group).Returns(new GroupRecord { GroupID = m_group, OwnerRoleID = roleId });
            m_groups.GroupRoleDataRequest(null, m_group).Returns(new List<GroupRolesData> { new GroupRolesData { RoleID = roleId } });
            List<GroupRoleMembersData> members = new List<GroupRoleMembersData>();
            foreach (UUID owner in owners)
                members.Add(new GroupRoleMembersData { RoleID = roleId, MemberID = owner });
            members.Add(new GroupRoleMembersData { RoleID = UUID.Random(), MemberID = UUID.Random() });
            m_groups.GroupRoleMembersRequest(null, m_group).Returns(members);
        }

        [Test]
        public void AnAgentWithNoPresenceWhoIsNotInTheOwnersRoleIsNotTheGroupsOwner()
        {
            UUID ownersRole = UUID.Random(), owner = UUID.Random(), stranger = UUID.Random();
            OwnersRole(ownersRole, owner);

            Assert.That(GroupParcel().IsAgentGroupOwner(owner, m_group), Is.True, "a real owner");
            Assert.That(GroupParcel().IsAgentGroupOwner(stranger, m_group), Is.False, "the group has an Owners role: that does not make everyone one");
        }

        [Test]
        public void AnAgentWithNoPresenceIsNotTheGroupsOwnerWhenThereIsNoGroupsModule()
        {
            m_scene.UnregisterModuleInterface<IGroupsModule>(m_groups);

            Assert.That(GroupParcel().IsAgentGroupOwner(UUID.Random(), m_group), Is.False);
        }

        // ---- the object-level consequence

        private SceneObjectGroup RezGroupShared(uint groupMask, UUID group)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            SceneObjectPart root = new SceneObjectPart(m_owner, shape, new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false);
            root.Name = "Shared";
            root.OwnerID = m_owner;
            root.OwnerMask = (uint)PermissionMask.All;
            root.GroupID = group;
            root.GroupMask = groupMask;
            SceneObjectGroup obj = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(obj, false);
            return obj;
        }

        [Test]
        public void ANonMemberWithNoPresenceCannotModifyAGroupSharedObject()
        {
            SceneObjectGroup obj = RezGroupShared((uint)PermissionMask.Modify | (uint)PermissionMask.Copy, m_group);
            UUID stranger = InOnlyAnotherGroup();

            Assert.That(m_scene.Permissions.CanEditObject(obj.UUID, stranger, (uint)PermissionMask.Modify), Is.False, "modify");
            Assert.That(m_scene.Permissions.CanEditObjectInventory(obj.UUID, stranger), Is.False, "task inventory");
            Assert.That(m_scene.Permissions.CanEditObject(obj.UUID, m_owner, (uint)PermissionMask.Modify), Is.True, "the owner still may");
        }

        [Test]
        public void ANonMemberWhenTheGroupsModuleIsMissingCannotModifyAGroupSharedObject()
        {
            m_scene.UnregisterModuleInterface<IGroupsModule>(m_groups);
            SceneObjectGroup obj = RezGroupShared((uint)PermissionMask.Modify, m_group);

            Assert.That(m_scene.Permissions.CanEditObject(obj.UUID, UUID.Random(), (uint)PermissionMask.Modify), Is.False);
            Assert.That(m_scene.Permissions.CanEditObjectInventory(obj.UUID, UUID.Random()), Is.False);
        }

        [Test]
        public void AMemberWithNoPresenceMayModifyAGroupSharedObjectOnlyWhenTheGroupMaskAllowsIt()
        {
            UUID member = Member(m_group, 0);
            SceneObjectGroup modifiable = RezGroupShared((uint)PermissionMask.Modify, m_group);
            SceneObjectGroup readOnly = RezGroupShared(0, m_group);

            Assert.That(m_scene.Permissions.CanEditObject(modifiable.UUID, member, (uint)PermissionMask.Modify), Is.True);
            Assert.That(m_scene.Permissions.CanEditObjectInventory(modifiable.UUID, member), Is.True);
            Assert.That(m_scene.Permissions.CanEditObject(readOnly.UUID, member, (uint)PermissionMask.Modify), Is.False, "group mask without modify");
        }
    }
}
