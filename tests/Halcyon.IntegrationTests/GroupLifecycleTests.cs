using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Who may do what in a group, and for how long (brief 38 stage 3), against MySQL with the groups module driven through its own
    /// handlers: the notice list and the role lists are for members, a role change is pushed to the members in this process, an
    /// invitation expires, a notice may be given a life, and the checks that a role's powers and its owners stand behind. Alice
    /// founds each group (she is in the Owners role), Bob is a plain member, Carol is not in the group, Dave is a member whose
    /// role a test sets.
    /// </summary>
    [TestFixture]
    public class GroupLifecycleTests
    {
        private const ushort ScenePort = 9391;

        private sealed class RecordingTransfer : IMessageTransferModule
        {
            public readonly List<GridInstantMessage> Sent = new List<GridInstantMessage>();
#pragma warning disable CS0067 // part of the interface
            public event UndeliveredMessage OnUndeliveredMessage;
#pragma warning restore CS0067
            public void SendInstantMessage(GridInstantMessage im, MessageResultNotification result)
            {
                Sent.Add(im);
                result?.Invoke(true);
            }
        }

        private Scene m_scene;
        private FlexiGroupsModule m_module;
        private IGroupDataProvider m_groups;
        private RecordingTransfer m_transfer;
        private MockClientAPI m_alice, m_bob, m_carol, m_dave;
        private UUID m_god = UUID.Zero;
        private UUID m_group;
        private UUID m_ownerRole;

        [OneTimeSetUp]
        public void StartScene()
        {
            m_scene = SceneHelper.CreateFullScene(ScenePort, 1000, 1000);
            m_transfer = new RecordingTransfer();
            m_scene.RegisterModuleInterface<IMessageTransferModule>(m_transfer);

            // A scene with no permissions module says every agent is a god; the real one says so of the few. Here it is whoever a test names.
            m_scene.Permissions.OnIsGod += (user, scene) => user == m_god;

            var config = new global::Halcyon.Configuration.ConfigSource();
            var groups = config.AddConfig("Groups");
            groups.Set("XmlRpcDebugEnabled", "false");
            config.AddConfig("Startup").Set("core_connection_string", HalcyonDatabase.CoreConnectionString);
            m_module = new FlexiGroupsModule();
            m_module.Initialize(config);
            m_module.AddRegion(m_scene);
            m_module.RegionLoaded(m_scene);
            m_groups = (IGroupDataProvider)typeof(FlexiGroupsModule).GetField("m_groupData", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(m_module);
            Assert.That(m_groups, Is.Not.Null, "the module built its provider from the core database alone");
        }

        [OneTimeTearDown]
        public void StopScene()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [SetUp]
        public void NewGroup()
        {
            m_transfer.Sent.Clear();
            m_groups.InviteTtlDays = 90;
            m_groups.NoticeTtlDays = 0;
            m_module.RootClientOf = null;
            m_alice = NewAccount("Alice");
            m_bob = NewAccount("Bob");
            m_carol = NewAccount("Carol");
            m_dave = NewAccount("Dave");

            m_group = m_groups.CreateGroup(Request(m_alice), "Lifecycle " + Guid.NewGuid().ToString("N").Substring(0, 12), "charter", true, UUID.Zero, 0, false, false, false, m_alice.AgentId);
            Assert.That(m_group, Is.Not.EqualTo(UUID.Zero), "the group was created");
            m_ownerRole = m_groups.GetGroupRecord(Request(m_alice), m_group, null).OwnerRoleID;
            Assert.That(m_groups.AddAgentToGroup(Request(m_bob), m_bob.AgentId, m_group, UUID.Zero, true), Is.True);
            Assert.That(m_groups.AddAgentToGroup(Request(m_dave), m_dave.AgentId, m_group, UUID.Zero, true), Is.True);
        }

        [TearDown]
        public void RemoveWhatAgedRowsLeft()
        {
            // The purge is a statement on the age alone, so an aged row a test leaves behind is deleted by the next test that purges.
            Sql("DELETE FROM osgroupinvite WHERE GroupID = @g", ("@g", m_group.ToString()));
            Sql("DELETE FROM osgroupnotice WHERE GroupID = @g", ("@g", m_group.ToString()));
            m_god = UUID.Zero;
        }

        private MockClientAPI NewAccount(string name)
        {
            UUID agent = UUID.Random();
            UserProfileData profile = new UserProfileData { ID = agent, FirstName = name, SurName = "Lifecycle" + agent.ToString().Substring(0, 8) };
            ((Halcyon.Framework.Communications.UserProfileManager)m_scene.CommsManager.UserService).PreloadUserCache(profile);
            MockClientAPI client = new MockClientAPI { AgentId = agent, SessionId = UUID.Random(), Scene = m_scene };

            // The member list joins the agents table, so an account without a row would not be a member to it.
            Sql("INSERT INTO agents (UUID, sessionID, secureSessionID, agentIP, agentPort, agentOnline, loginTime, logoutTime, currentRegion, currentHandle, currentPos) VALUES ('" +
                agent + "', '" + client.SessionId + "', '" + UUID.Random() + "', '127.0.0.1', 9000, 0, 0, 0, '" + UUID.Zero + "', 0, '<1,1,1>')");
            return client;
        }

        private static GroupRequestID Request(MockClientAPI who)
        {
            return new GroupRequestID { AgentID = who.AgentId, SessionID = who.SessionId };
        }

        private static void Sql(string sql, params (string Name, object Value)[] parameters)
        {
            Scalar(sql, parameters);
        }

        private static object Scalar(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    return command.ExecuteScalar();
                }
            }
        }

        private long Count(string sql, UUID agent = default)
        {
            return Convert.ToInt64(Scalar(sql, ("@g", m_group.ToString()), ("@a", agent.ToString())));
        }

        private bool IsMember(MockClientAPI who)
        {
            return Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", who.AgentId) == 1;
        }

        private UUID MakeRole(string name, GroupPowers powers, params MockClientAPI[] holders)
        {
            UUID role = UUID.Random();
            m_groups.AddGroupRole(Request(m_alice), m_group, role, name, name, name, (ulong)powers, true);
            foreach (MockClientAPI holder in holders)
                m_groups.AddAgentToGroupRole(Request(m_alice), m_alice.AgentId, holder.AgentId, m_group, role, true);
            return role;
        }

        private ulong PowersOf(UUID role)
        {
            return Convert.ToUInt64(Scalar("SELECT Powers FROM osrole WHERE GroupID = @g AND RoleID = @r", ("@g", m_group.ToString()), ("@r", role.ToString())));
        }

        private string TitleOf(UUID role)
        {
            return Convert.ToString(Scalar("SELECT Title FROM osrole WHERE GroupID = @g AND RoleID = @r", ("@g", m_group.ToString()), ("@r", role.ToString())));
        }

        private bool RoleExists(UUID role)
        {
            return Convert.ToInt64(Scalar("SELECT COUNT(*) FROM osrole WHERE GroupID = @g AND RoleID = @r", ("@g", m_group.ToString()), ("@r", role.ToString()))) == 1;
        }

        private void AddNotice(string subject)
        {
            Assert.That(m_groups.AddGroupNotice(Request(m_alice), m_group, UUID.Random(), "Alice", subject, "message", new byte[] { 0 }), Is.True);
        }

        private void HandleAsRecipient(MockClientAPI recipient, GridInstantMessage im)
        {
            typeof(FlexiGroupsModule).GetMethod("OnInstantMessage", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_module, new object[] { recipient, im });
        }

        // ---- who may read what ----

        [Test]
        public void TheNoticeListIsForMembersAndANonMemberGetsNothing()
        {
            AddNotice("For members");

            Assert.That(m_module.GroupNoticesListRequest(m_bob, m_group).Select(n => n.Subject), Is.EqualTo(new[] { "For members" }), "a member reads the list");
            Assert.That(m_module.GroupNoticesListRequest(m_carol, m_group), Is.Empty, "a non-member gets nothing, whatever asks the module");
        }

        [Test]
        public void AGodReadsTheNoticeListAndTheRolesOfAGroupTheyAreNotIn()
        {
            AddNotice("For members");
            m_god = m_carol.AgentId;

            Assert.That(m_module.GroupNoticesListRequest(m_carol, m_group), Has.Length.EqualTo(1), "as the member list is open to gods");
            Assert.That(m_module.GroupRoleDataRequest(m_carol, m_group), Is.Not.Empty);
        }

        [Test]
        public void ARoleListAndItsMembersAreForMembersAndANonMemberGetsNothing()
        {
            Assert.That(m_module.GroupRoleDataRequest(m_bob, m_group), Has.Count.EqualTo(2), "a member reads the roles");
            Assert.That(m_module.GroupRoleMembersRequest(m_bob, m_group), Is.Not.Empty, "and who holds them");

            Assert.That(m_module.GroupRoleDataRequest(m_carol, m_group), Is.Empty, "a non-member may read the group's profile, not its roles");
            Assert.That(m_module.GroupRoleMembersRequest(m_carol, m_group), Is.Empty, "nor who holds a role");
        }

        [Test]
        public void AMemberWhoseRolesLackReceiveNoticesDoesNotGetTheNoticeListTheDetailOrNewNotices()
        {
            // The viewer's meaning of the power (roles_constants.h GP_NOTICES_RECEIVE): "Receive Notices and View Notice History".
            AddNotice("Before");
            Guid noticeId = Guid.Parse(Convert.ToString(Scalar("SELECT NoticeID FROM osgroupnotice WHERE GroupID = @g", ("@g", m_group.ToString()))));
            m_module.GroupRoleUpdate(m_alice, m_group, UUID.Zero, "Everyone", "Everyone", "Member", (ulong)(Constants.DefaultEveryonePowers & ~GroupPowers.ReceiveNotices), (byte)GroupRoleUpdate.UpdateAll);

            Assert.That(m_module.GroupNoticesListRequest(m_bob, m_group), Is.Empty, "no history without the power");
            Assert.That(m_module.GroupNoticesListRequest(m_alice, m_group), Has.Length.EqualTo(1), "the owners still have it");

            m_module.GroupNoticeRequest(m_bob, new UUID(noticeId));
            Assert.That(m_transfer.Sent.Where(m => new UUID(m.toAgentID) == m_bob.AgentId), Is.Empty, "no detail either");

            // A notice sent now (the viewer's IM: subject|message to the group) reaches the owners but not the member without the power.
            GridInstantMessage im = new GridInstantMessage(m_scene, m_alice.AgentId, "Alice Lifecycle", m_group, (byte)InstantMessageDialog.GroupNotice, true, "After|text", UUID.Random(), false, Vector3.Zero, new byte[] { 0 });
            HandleAsRecipient(m_alice, im);
            Assert.That(m_transfer.Sent.Select(m => new UUID(m.toAgentID)), Does.Contain(m_alice.AgentId));
            Assert.That(m_transfer.Sent.Select(m => new UUID(m.toAgentID)), Does.Not.Contain(m_bob.AgentId), "a member without ReceiveNotices is not sent the notice");
        }

        // ---- a role change reaches the members in this process ----

        [Test]
        public void ARoleChangeIsPushedToEveryOnlineMemberInThisProcessAndToNoOneElse()
        {
            Dictionary<UUID, MockClientAPI> here = new Dictionary<UUID, MockClientAPI> { { m_alice.AgentId, m_alice }, { m_bob.AgentId, m_bob }, { m_carol.AgentId, m_carol } };
            m_module.RootClientOf = id => here.TryGetValue(id, out MockClientAPI client) ? client : null;   // Dave is a member in another process (or offline): nobody here

            m_module.GroupRoleUpdate(m_alice, m_group, UUID.Zero, "Everyone", "Everyone", "Member", (ulong)(Constants.DefaultEveryonePowers | GroupPowers.Invite), (byte)GroupRoleUpdate.UpdateAll);

            GroupMembershipData Seen(MockClientAPI viewer)
            {
                return viewer.AvatarGroupsReplies.Where(r => r.Key == viewer.AgentId).Select(r => r.Value.SingleOrDefault(g => g.GroupID == m_group)).LastOrDefault(g => g != null);
            }

            Assert.That(Seen(m_bob), Is.Not.Null, "Bob's viewer was told his groups again, without asking");
            Assert.That(Seen(m_bob).GroupPowers & (ulong)GroupPowers.Invite, Is.Not.Zero, "with the new power");
            Assert.That(Seen(m_alice), Is.Not.Null, "and so was the one who made the change");
            Assert.That(m_carol.AvatarGroupsReplies, Is.Empty, "a non-member here is not told anything about the group");
            Assert.That(m_dave.AvatarGroupsReplies, Is.Empty);
        }

        [Test]
        public void AnUnauthorisedOrEmptyRolePacketPushesNothingToAnyone()
        {
            Dictionary<UUID, MockClientAPI> here = new Dictionary<UUID, MockClientAPI> { { m_alice.AgentId, m_alice }, { m_bob.AgentId, m_bob }, { m_carol.AgentId, m_carol }, { m_dave.AgentId, m_dave } };
            m_module.RootClientOf = id => here.TryGetValue(id, out MockClientAPI client) ? client : null;
            GroupRolesData everyone = m_groups.GetGroupRoles(Request(m_alice), m_group).Single(r => r.RoleID == UUID.Zero);

            // A stranger, and a member with no role power, send every kind of role packet for the group.
            foreach (MockClientAPI sender in new[] { m_carol, m_bob })
            {
                m_module.GroupRoleUpdate(sender, m_group, UUID.Zero, everyone.Name, everyone.Description, "Boss", (ulong)(Constants.DefaultEveryonePowers | GroupPowers.Eject), (byte)GroupRoleUpdate.UpdateAll);
                m_module.GroupRoleUpdate(sender, m_group, UUID.Zero, "Sneaky", "", "Sneaky", (ulong)GroupPowers.Eject, (byte)GroupRoleUpdate.Create);
                m_module.GroupRoleUpdate(sender, m_group, m_ownerRole, "Owners", "", "", 0, (byte)GroupRoleUpdate.Delete);
                m_module.GroupRoleChanges(sender, m_group, m_ownerRole, sender.AgentId, 0);
                m_module.GroupRoleChanges(sender, m_group, m_ownerRole, m_alice.AgentId, 1);
            }

            // A group that does not exist, from the owner of another.
            m_module.GroupRoleUpdate(m_alice, UUID.Random(), UUID.Zero, "x", "x", "x", 0, (byte)GroupRoleUpdate.UpdateAll);

            // The owner sends the role as it already is, and adds a member to a role they are in already.
            m_module.GroupRoleUpdate(m_alice, m_group, UUID.Zero, everyone.Name, everyone.Description, everyone.Title, everyone.Powers, (byte)GroupRoleUpdate.UpdateAll);
            m_module.GroupRoleChanges(m_alice, m_group, m_ownerRole, m_alice.AgentId, 0);

            foreach (MockClientAPI viewer in here.Values)
                Assert.That(viewer.AvatarGroupsReplies, Is.Empty, "no viewer was told anything: nothing was stored");
            Assert.That(PowersOf(UUID.Zero), Is.EqualTo(everyone.Powers));
        }

        [Test]
        public void AssigningAMemberToARoleIsPushedToThemToo()
        {
            m_module.RootClientOf = id => id == m_bob.AgentId ? m_bob : null;
            UUID recruiters = MakeRole("Recruiters", GroupPowers.Invite);

            m_module.GroupRoleChanges(m_alice, m_group, recruiters, m_bob.AgentId, 0);

            Assert.That(m_bob.AvatarGroupsReplies.Select(r => r.Value.SingleOrDefault(g => g.GroupID == m_group)).Last(g => g != null).GroupPowers & (ulong)GroupPowers.Invite, Is.Not.Zero);
        }

        // ---- invitations expire ----

        private UUID Invite(MockClientAPI invitee)
        {
            UUID invite = UUID.Random();
            Assert.That(m_groups.AddAgentToGroupInvite(Request(m_alice), m_alice.AgentId, invite, m_group, UUID.Zero, invitee.AgentId, out _), Is.EqualTo((int)Constants.GenericReturnCodes.SUCCESS));
            return invite;
        }

        private void AgeInvite(UUID invite, string interval)
        {
            Sql("UPDATE osgroupinvite SET TMStamp = NOW() - INTERVAL " + interval + " WHERE InviteID = @i", ("@i", invite.ToString()));
        }

        private void Answer(MockClientAPI who, UUID invite, InstantMessageDialog dialog)
        {
            HandleAsRecipient(who, new GridInstantMessage { fromAgentID = who.AgentId.Guid, toAgentID = m_group.Guid, dialog = (byte)dialog, imSessionID = invite.Guid });
        }

        private long InviteRows(UUID invite)
        {
            return Convert.ToInt64(Scalar("SELECT COUNT(*) FROM osgroupinvite WHERE InviteID = @i", ("@i", invite.ToString())));
        }

        [Test]
        public void AnInvitationPastItsLifeCannotBeAcceptedIsRemovedAndTheInviteeIsTold()
        {
            UUID invite = Invite(m_carol);
            AgeInvite(invite, "91 DAY");

            Answer(m_carol, invite, InstantMessageDialog.GroupInvitationAccept);

            Assert.That(IsMember(m_carol), Is.False, "an expired invitation does not make a member");
            Assert.That(m_carol.Alerts, Is.EqualTo(new[] { "This invitation has expired." }));
            Assert.That(InviteRows(invite), Is.Zero, "and it is removed");
        }

        [Test]
        public void AnInvitationJustInsideItsLifeStillWorks()
        {
            UUID invite = Invite(m_carol);
            AgeInvite(invite, "90 DAY + INTERVAL 1 HOUR");   // 90 days and an hour old would be past; this is 89 days and 23 hours

            Answer(m_carol, invite, InstantMessageDialog.GroupInvitationAccept);

            Assert.That(IsMember(m_carol), Is.True);
            Assert.That(m_carol.Alerts, Is.Empty);
        }

        [Test]
        public void AnExpiredInvitationDoesNotLetAnAgentJoinAClosedGroupAndAFreshOneDoes()
        {
            UUID invite = Invite(m_carol);
            AgeInvite(invite, "91 DAY");
            Assert.That(m_groups.AddAgentToGroup(Request(m_carol), m_carol.AgentId, m_group, UUID.Zero, false), Is.False, "the join request alone must not revive it");

            Invite(m_carol);
            Assert.That(m_groups.AddAgentToGroup(Request(m_carol), m_carol.AgentId, m_group, UUID.Zero, false), Is.True, "a new invitation replaces the old one");
        }

        [Test]
        public void DecliningAnExpiredInvitationRemovesItWithoutAlert()
        {
            UUID invite = Invite(m_carol);
            AgeInvite(invite, "91 DAY");

            Answer(m_carol, invite, InstantMessageDialog.GroupInvitationDecline);

            Assert.That(InviteRows(invite), Is.Zero);
            Assert.That(m_carol.Alerts, Is.Empty);
        }

        [Test]
        public void ALifeOfZeroKeepsInvitationsForEver()
        {
            m_groups.InviteTtlDays = 0;
            UUID invite = Invite(m_carol);
            AgeInvite(invite, "400 DAY");

            Answer(m_carol, invite, InstantMessageDialog.GroupInvitationAccept);

            Assert.That(IsMember(m_carol), Is.True);
        }

        [Test]
        public void ThePurgeDeletesOnlyInvitationsPastTheirLifeAndNothingTheSecondTime()
        {
            UUID old = Invite(m_carol);
            AgeInvite(old, "91 DAY");
            MockClientAPI erin = NewAccount("Erin");
            UUID young = Invite(erin);
            AgeInvite(young, "89 DAY");

            Assert.That(m_module.PurgeExpired(), Is.GreaterThanOrEqualTo(1), "the old invitation (and any other one that is past its life: it is the age that counts)");
            Assert.That(InviteRows(old), Is.Zero);
            Assert.That(InviteRows(young), Is.EqualTo(1), "an invitation inside its life stays");
            Assert.That(m_module.PurgeExpired(), Is.Zero, "the same statement again deletes nothing: any number of regions may run it");
            Assert.That(InviteRows(young), Is.EqualTo(1));
        }

        // ---- invitations that name a role ----

        private int InviteTo(MockClientAPI inviter, MockClientAPI invitee, UUID role, out UUID inviteId)
        {
            inviteId = UUID.Random();
            return m_groups.AddAgentToGroupInvite(Request(inviter), inviter.AgentId, inviteId, m_group, role, invitee.AgentId, out _);
        }

        [Test]
        public void AnInvitationNamesARoleThatExistsAndThatTheInviterMayGive()
        {
            UUID staff = MakeRole("Staff", GroupPowers.Eject | GroupPowers.Invite);
            MakeRole("Recruiters", GroupPowers.Invite, m_bob);   // Bob may invite, not assign

            Assert.That(InviteTo(m_alice, m_carol, UUID.Random(), out UUID gone), Is.Not.EqualTo((int)Constants.GenericReturnCodes.SUCCESS), "a role that is not in the group");
            Assert.That(InviteRows(gone), Is.Zero);
            Assert.That(InviteTo(m_bob, m_carol, staff, out UUID unauthorised), Is.Not.EqualTo((int)Constants.GenericReturnCodes.SUCCESS), "Bob cannot assign a role, so cannot invite into one");
            Assert.That(InviteRows(unauthorised), Is.Zero);
            Assert.That(InviteTo(m_alice, m_carol, staff, out UUID good), Is.EqualTo((int)Constants.GenericReturnCodes.SUCCESS));
            Assert.That(InviteRows(good), Is.EqualTo(1));
        }

        [Test]
        public void AcceptingAnInvitationToTheOwnersRoleMakesAMemberAndNotAnOwner()
        {
            Assert.That(InviteTo(m_alice, m_carol, m_ownerRole, out UUID invite), Is.EqualTo((int)Constants.GenericReturnCodes.SUCCESS), "an owner may offer it");

            Answer(m_carol, invite, InstantMessageDialog.GroupInvitationAccept);

            Assert.That(IsMember(m_carol), Is.True, "she is in the group");
            Assert.That(Count("SELECT COUNT(*) FROM osgrouprolemembership WHERE GroupID = @g AND AgentID = @a AND RoleID = '" + m_ownerRole + "'", m_carol.AgentId), Is.Zero,
                "the invitation does not record who sent it, so whether the sender is still an owner cannot be known: the Owners role is given by an owner afterwards");
            Assert.That(m_carol.Alerts.Concat(m_transfer.Sent.Select(m => m.message)).Any(t => t != null && t.Contains("Owners")), Is.True, "and she is told so");
        }

        /// <summary>Puts the agent in as many (hidden, real) groups as there may be, and returns the marker their names carry so that it can be undone.</summary>
        private string InAsManyGroupsAsThereMayBe(MockClientAPI who)
        {
            string marker = "Filler" + Guid.NewGuid().ToString("N").Substring(0, 10);
            for (int i = 0; i < Constants.MaxGroups; i++)
            {
                string id = UUID.Random().ToString();
                Sql("INSERT INTO osgroup (GroupID, Name, Charter, InsigniaID, FounderID, MembershipFee, OpenEnrollment, ShowInList, AllowPublish, MaturePublish, OwnerRoleID) " +
                    "VALUES (@g, @n, '', @z, @z, 0, '0', 0, 0, 0, @z)", ("@g", id), ("@n", marker + i), ("@z", UUID.Zero.ToString()));
                Sql("INSERT INTO osgroupmembership (GroupID, AgentID, Contribution, ListInProfile, AcceptNotices, SelectedRoleID) VALUES (@g, @a, 0, 1, 1, @r)",
                    ("@g", id), ("@a", who.AgentId.ToString()), ("@r", UUID.Zero.ToString()));
            }
            return marker;
        }

        private static void NotInTheFillerGroups(MockClientAPI who, string marker)
        {
            Sql("DELETE FROM osgroupmembership WHERE AgentID = @a AND GroupID IN (SELECT GroupID FROM osgroup WHERE Name LIKE @m)", ("@a", who.AgentId.ToString()), ("@m", marker + "%"));
            Sql("DELETE FROM osgroup WHERE Name LIKE @m", ("@m", marker + "%"));
        }

        [Test]
        public void AnAcceptWhoseJoinFailsIsToldSoAndNotThatTheyWereAdded()
        {
            UUID invite = Invite(m_carol);
            string marker = InAsManyGroupsAsThereMayBe(m_carol);
            m_transfer.Sent.Clear();
            try
            {
                Answer(m_carol, invite, InstantMessageDialog.GroupInvitationAccept);

                Assert.That(IsMember(m_carol), Is.False);
                Assert.That(m_carol.Alerts, Has.Count.EqualTo(1));
                Assert.That(m_carol.Alerts[0], Does.Not.Contain("added"));
                Assert.That(m_transfer.Sent.Where(m => new UUID(m.toAgentID) == m_carol.AgentId && (m.message ?? "").Contains("added")), Is.Empty, "no message that says she was added");
                Assert.That(InviteRows(invite), Is.EqualTo(1), "the invitation stays, for when she has room");
            }
            finally
            {
                NotInTheFillerGroups(m_carol, marker);
            }
        }

        [Test]
        public void AnInvitationToARoleThatIsGoneCannotBeAccepted()
        {
            UUID staff = MakeRole("Staff", GroupPowers.Invite);
            UUID invite = UUID.Random();
            Sql("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES (@i, @g, @r, @a)", ("@i", invite.ToString()), ("@g", m_group.ToString()), ("@r", UUID.Random().ToString()), ("@a", m_carol.AgentId.ToString()));
            Assert.That(staff, Is.Not.EqualTo(UUID.Zero));

            Answer(m_carol, invite, InstantMessageDialog.GroupInvitationAccept);

            Assert.That(IsMember(m_carol), Is.False);
            Assert.That(m_carol.Alerts, Is.EqualTo(new[] { "This invitation is no longer valid." }));
            Assert.That(InviteRows(invite), Is.Zero);
        }

        [Test]
        public void RemovingARoleRemovesItsPendingInvitationsAndMembersSelectionsOfItInOneStroke()
        {
            UUID staff = MakeRole("Staff", GroupPowers.Invite, m_bob);
            Sql("UPDATE osgroupmembership SET SelectedRoleID = @r WHERE GroupID = @g AND AgentID = @a", ("@r", staff.ToString()), ("@g", m_group.ToString()), ("@a", m_bob.AgentId.ToString()));
            Assert.That(InviteTo(m_alice, m_carol, staff, out UUID invite), Is.EqualTo((int)Constants.GenericReturnCodes.SUCCESS));

            m_module.GroupRoleUpdate(m_alice, m_group, staff, "Staff", "", "", 0, (byte)GroupRoleUpdate.Delete);

            Assert.That(RoleExists(staff), Is.False);
            Assert.That(InviteRows(invite), Is.Zero, "nobody can accept an invitation to a role that is gone");
            Assert.That(Convert.ToString(Scalar("SELECT SelectedRoleID FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", ("@g", m_group.ToString()), ("@a", m_bob.AgentId.ToString()))), Is.EqualTo(UUID.Zero.ToString()), "Bob's title falls back to Everyone");
            Assert.That(Count("SELECT COUNT(*) FROM osgrouprolemembership WHERE GroupID = @g AND AgentID = @a AND RoleID = '" + staff + "'", m_bob.AgentId), Is.Zero);
        }

        [Test]
        public void AGroupThatCannotHaveItsFounderLeavesNothingBehind()
        {
            MockClientAPI founder = NewAccount("Founder");
            string marker = InAsManyGroupsAsThereMayBe(founder);
            string name = "Orphan" + Guid.NewGuid().ToString("N").Substring(0, 12);
            try
            {
                UUID made = m_groups.CreateGroup(Request(founder), name, "charter", true, UUID.Zero, 0, false, false, false, founder.AgentId);

                Assert.That(made, Is.EqualTo(UUID.Zero), "the founder is in as many groups as there may be");
                Assert.That(Scalar("SELECT COUNT(*) FROM osgroup WHERE Name = @n", ("@n", name)), Is.EqualTo(0L), "no group without an owner");
                Assert.That(Scalar("SELECT COUNT(*) FROM osrole WHERE Name = 'Owners' AND Description = @d", ("@d", "Owners of " + name)), Is.EqualTo(0L), "and none of its roles");
            }
            finally
            {
                NotInTheFillerGroups(founder, marker);
            }
        }

        [Test]
        public void ThePurgeRemovesAHugeBacklogInBatchesAndKeepsWhatIsStillGood()
        {
            // 1,200 expired invitations (more than two batches of 500) and one that is good (made first: a group holds at most 500 pending ones).
            UUID good = Invite(m_carol);
            Sql("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID, TMStamp) " +
                "SELECT UUID(), @g, @r, UUID(), NOW() - INTERVAL 200 DAY FROM (SELECT 1 FROM information_schema.COLUMNS LIMIT 1200) AS many", ("@g", m_group.ToString()), ("@r", UUID.Zero.ToString()));
            Assert.That(Count("SELECT COUNT(*) FROM osgroupinvite WHERE GroupID = @g"), Is.EqualTo(1201));

            Assert.That(m_module.PurgeExpired(), Is.GreaterThanOrEqualTo(1200));

            Assert.That(Count("SELECT COUNT(*) FROM osgroupinvite WHERE GroupID = @g"), Is.EqualTo(1), "only the good one is left");
            Assert.That(InviteRows(good), Is.EqualTo(1));
        }

        [Test]
        public void ThePurgeDoesNothingToInvitationsWhenTheLifeIsZero()
        {
            m_groups.InviteTtlDays = 0;
            UUID old = Invite(m_carol);
            AgeInvite(old, "400 DAY");

            Assert.That(m_module.PurgeExpired(), Is.Zero);
            Assert.That(InviteRows(old), Is.EqualTo(1));
        }

        // ---- notices may be given a life ----

        private void AgeNotices(string subject, int days)
        {
            Sql("UPDATE osgroupnotice SET Timestamp = UNIX_TIMESTAMP() - @s WHERE GroupID = @g AND Subject = @subject", ("@s", days * 86400L), ("@g", m_group.ToString()), ("@subject", subject));
        }

        [Test]
        public void WithANoticeLifeTheListTheDetailAndThePurgeIgnoreOlderNotices()
        {
            AddNotice("Old");
            AddNotice("Recent");
            AgeNotices("Old", 31);
            AgeNotices("Recent", 29);
            UUID oldId = new UUID(Convert.ToString(Scalar("SELECT NoticeID FROM osgroupnotice WHERE GroupID = @g AND Subject = 'Old'", ("@g", m_group.ToString()))));

            Assert.That(m_module.GroupNoticesListRequest(m_bob, m_group).Select(n => n.Subject), Is.EquivalentTo(new[] { "Old", "Recent" }), "a life of 0 keeps everything");

            m_groups.NoticeTtlDays = 30;
            m_groups.InviteTtlDays = 0;   // only notices, so that the count is the notice's
            Assert.That(m_module.GroupNoticesListRequest(m_bob, m_group).Select(n => n.Subject), Is.EqualTo(new[] { "Recent" }), "the list ignores the older one");
            m_module.GroupNoticeRequest(m_bob, oldId);
            Assert.That(m_transfer.Sent.Where(m => new UUID(m.toAgentID) == m_bob.AgentId), Is.Empty, "and so does the detail");

            Assert.That(m_module.PurgeExpired(), Is.EqualTo(1), "the purge deletes the older notice");
            Assert.That(Count("SELECT COUNT(*) FROM osgroupnotice WHERE GroupID = @g"), Is.EqualTo(1));
            Assert.That(m_module.PurgeExpired(), Is.Zero);
        }

        [Test]
        public void TheDefaultNoticeLifeOfFourteenDaysShowsAndPurgesByTheDay()
        {
            AddNotice("Fifteen days");
            AddNotice("Thirteen days");
            AgeNotices("Fifteen days", 15);
            AgeNotices("Thirteen days", 13);

            m_groups.NoticeTtlDays = GroupsSettings.DefaultNoticeTtlDays;
            m_groups.InviteTtlDays = 0;
            Assert.That(m_groups.NoticeTtlDays, Is.EqualTo(14));
            Assert.That(m_module.GroupNoticesListRequest(m_bob, m_group).Select(n => n.Subject), Is.EqualTo(new[] { "Thirteen days" }));
            Assert.That(m_module.PurgeExpired(), Is.EqualTo(1), "the notice past 14 days is deleted");
            Assert.That(Count("SELECT COUNT(*) FROM osgroupnotice WHERE GroupID = @g"), Is.EqualTo(1));

            m_groups.NoticeTtlDays = 0;
            AgeNotices("Thirteen days", 400);
            Assert.That(m_module.PurgeExpired(), Is.Zero, "0 keeps notices for ever, as before");
            Assert.That(Count("SELECT COUNT(*) FROM osgroupnotice WHERE GroupID = @g"), Is.EqualTo(1));
        }

        // ---- checks that a power stands behind ----

        [Test]
        public void ChangingARolesPowersNeedsChangeActionsAndChangingItsTitleNeedsRoleProperties()
        {
            UUID staff = MakeRole("Staff", GroupPowers.Invite);
            UUID namers = MakeRole("Namers", GroupPowers.RoleProperties, m_bob);       // may name roles, not change what they can do
            UUID actors = MakeRole("Actors", GroupPowers.ChangeActions | GroupPowers.Invite | GroupPowers.Eject, m_dave);   // may change what roles can do (within his own powers), not name them

            // Bob (RoleProperties only) tries to give Staff more powers and a new title in one request.
            m_module.GroupRoleUpdate(m_bob, m_group, staff, "Staff", "Staff", "Chief", (ulong)(GroupPowers.Invite | GroupPowers.Eject), (byte)GroupRoleUpdate.UpdateAll);
            Assert.That(TitleOf(staff), Is.EqualTo("Chief"), "the title is his to change");
            Assert.That(PowersOf(staff), Is.EqualTo((ulong)GroupPowers.Invite), "the powers are not");

            // Dave (ChangeActions only) changes the powers and tries to rename.
            m_module.GroupRoleUpdate(m_dave, m_group, staff, "Staff", "Staff", "Boss", (ulong)(GroupPowers.Invite | GroupPowers.Eject), (byte)GroupRoleUpdate.UpdateAll);
            Assert.That(PowersOf(staff), Is.EqualTo((ulong)(GroupPowers.Invite | GroupPowers.Eject)), "the powers are his to change");
            Assert.That(TitleOf(staff), Is.EqualTo("Chief"), "the title is not");
            Assert.That(RoleExists(namers) && RoleExists(actors), Is.True, "both roles are still there");
        }

        private UUID RoleNamed(string name)
        {
            return new UUID(Convert.ToString(Scalar("SELECT RoleID FROM osrole WHERE GroupID = @g AND Name = @n", ("@g", m_group.ToString()), ("@n", name))));
        }

        private ulong HeldBy(MockClientAPI who)
        {
            return m_groups.GetAgentGroupMembership(Request(who), who.AgentId, m_group).GroupPowers;
        }

        [Test]
        public void ARoleIsMadeWithTheCreatorsOwnPowersAndTheExcessIsLeftOut()
        {
            MakeRole("Builders", GroupPowers.CreateRole | GroupPowers.Invite, m_dave);
            ulong everything = ulong.MaxValue;

            m_module.GroupRoleUpdate(m_dave, m_group, UUID.Zero, "Everything", "Everything", "Everything", everything, (byte)GroupRoleUpdate.Create);

            ulong stored = PowersOf(RoleNamed("Everything"));
            Assert.That(stored, Is.EqualTo(HeldBy(m_dave)), "the new role has what Dave holds and nothing else");
            Assert.That(stored & (ulong)GroupPowers.Eject, Is.Zero);
            Assert.That(stored & (ulong)GroupPowers.CreateRole, Is.Not.Zero, "the powers he holds are in it");
        }

        [Test]
        public void OnlyAnOwnerCanChangeWhatTheOwnersRoleMayDoAndTheEveryoneRoleStaysWithinTheSendersPowers()
        {
            MockClientAPI editor = m_dave;
            MakeRole("Editors", GroupPowers.ChangeActions | GroupPowers.Invite, editor);
            GroupRolesData owners = m_groups.GetGroupRoles(Request(m_alice), m_group).Single(r => r.RoleID == m_ownerRole);

            // ChangeActions is not ownership: the Owners role keeps its powers.
            m_module.GroupRoleUpdate(editor, m_group, m_ownerRole, owners.Name, owners.Description, owners.Title, (ulong)GroupPowers.JoinChat, (byte)GroupRoleUpdate.UpdatePowers);
            Assert.That(PowersOf(m_ownerRole), Is.EqualTo(owners.Powers), "a non-owner cannot strip the Owners role");

            // An owner may.
            m_module.GroupRoleUpdate(m_alice, m_group, m_ownerRole, owners.Name, owners.Description, owners.Title, owners.Powers & ~(ulong)GroupPowers.ModerateChat, (byte)GroupRoleUpdate.UpdatePowers);
            Assert.That(PowersOf(m_ownerRole) & (ulong)GroupPowers.ModerateChat, Is.Zero, "an owner can");

            // The Everyone role: with ChangeActions, within what the sender holds (Invite, not Eject); without it, nothing.
            ulong everyone = PowersOf(UUID.Zero);
            m_module.GroupRoleUpdate(editor, m_group, UUID.Zero, "Everyone", "Everyone in the group is in the everyone role.", "Member", everyone | (ulong)GroupPowers.Invite | (ulong)GroupPowers.Eject, (byte)GroupRoleUpdate.UpdatePowers);
            Assert.That(PowersOf(UUID.Zero), Is.EqualTo(everyone | (ulong)GroupPowers.Invite), "Invite is his to give, Eject is not");
            ulong afterEditor = PowersOf(UUID.Zero);
            m_module.GroupRoleUpdate(m_bob, m_group, UUID.Zero, "Everyone", "Everyone in the group is in the everyone role.", "Member", afterEditor | (ulong)GroupPowers.Eject, (byte)GroupRoleUpdate.UpdatePowers);
            Assert.That(PowersOf(UUID.Zero), Is.EqualTo(afterEditor), "Bob has no ChangeActions");
        }

        [Test]
        public void AMemberWhoCanMakeRolesAndAssignMembersCannotMakeThemselvesAnythingInTwoSteps()
        {
            MakeRole("Makers", GroupPowers.CreateRole | GroupPowers.AssignMember, m_dave);
            ulong before = HeldBy(m_dave);

            // Step one: an all-powers role. Step two: join it.
            m_module.GroupRoleUpdate(m_dave, m_group, UUID.Zero, "Boss", "Boss", "Boss", ulong.MaxValue, (byte)GroupRoleUpdate.Create);
            m_module.GroupRoleChanges(m_dave, m_group, RoleNamed("Boss"), m_dave.AgentId, 0);
            Assert.That(HeldBy(m_dave), Is.EqualTo(before), "the role has only what he held, so joining it gains nothing");

            // A role that already carries a power he lacks cannot be joined either.
            UUID staff = MakeRole("Staff", GroupPowers.Eject | GroupPowers.Invite);
            m_module.GroupRoleChanges(m_dave, m_group, staff, m_dave.AgentId, 0);
            Assert.That(Count("SELECT COUNT(*) FROM osgrouprolemembership WHERE GroupID = @g AND AgentID = @a AND RoleID = '" + staff + "'", m_dave.AgentId), Is.Zero);
            Assert.That(HeldBy(m_dave), Is.EqualTo(before));
        }

        // ---- the group search ----

        private List<DirGroupsReplyData> Find(string text)
        {
            return m_groups.FindGroups(Request(m_carol), text);
        }

        private UUID NewGroupNamed(string name, bool showInList)
        {
            return m_groups.CreateGroup(Request(m_alice), name, "charter of " + name, showInList, UUID.Zero, 0, false, false, false, m_alice.AgentId);
        }

        [Test]
        public void TheSearchListsOnlyGroupsThatAreShownInTheListAndNeedsThreeCharacters()
        {
            string token = "Seekable" + Guid.NewGuid().ToString("N").Substring(0, 10);
            UUID shown = NewGroupNamed(token + " shown", true);
            UUID hidden = NewGroupNamed(token + " hidden", false);

            Assert.That(Find(token).Select(g => g.groupID), Is.EqualTo(new[] { shown }), "a group that is not shown in the list is not found");
            Assert.That(Find(token.Substring(0, 2)), Is.Empty, "two characters are too few");
            Assert.That(Find("  " + token.Substring(0, 2) + "  "), Is.Empty, "spaces do not count");
            Assert.That(Find(""), Is.Empty);
            Assert.That(Find(token.Substring(0, 3)).Select(g => g.groupID), Does.Not.Contain(hidden));
        }

        [Test]
        public void WildcardsAndPatternsInTheSearchAreTextNotOperators()
        {
            string token = "Plain" + Guid.NewGuid().ToString("N").Substring(0, 10);
            UUID group = NewGroupNamed(token, true);

            Assert.That(Find("%%%"), Is.Empty, "a percent matches itself, not everything");
            Assert.That(Find("___"), Is.Empty);
            Assert.That(Find("Pla%" + token.Substring(token.Length - 4)), Is.Empty, "no wildcard in the middle");
            Assert.That(Find(".*."), Is.Empty, "a regular expression is not one");
            Assert.That(() => Find("[a-"), Throws.Nothing, "text that is not a valid pattern is only text");
            Assert.That(Find("[a-"), Is.Empty);
            Assert.That(Find(token.Substring(0, 8)).Select(g => g.groupID), Does.Contain(group));
        }

        [Test]
        public void TheSearchAnswersAtMostAHundredGroups()
        {
            string token = "Crowd" + Guid.NewGuid().ToString("N").Substring(0, 10);
            MockClientAPI[] founders = { m_alice, NewAccount("Founder1"), NewAccount("Founder2") };   // one agent may found a hundred groups at most
            for (int i = 0; i < 105; i++)
                Assert.That(m_groups.CreateGroup(Request(founders[i / 50]), token + " " + i, "charter", true, UUID.Zero, 0, false, false, false, founders[i / 50].AgentId), Is.Not.EqualTo(UUID.Zero));

            Assert.That(Find(token), Has.Count.EqualTo(100));
        }

        [Test]
        public void ASearchTheDatabaseCannotAnswerIsAnEmptyListNotAnExceptionInTheHandler()
        {
            // The module's handler: a text that is long, odd or made of control characters is answered and does not throw on the packet thread.
            MockClientAPI viewer = m_carol;
            System.Reflection.MethodInfo handler = typeof(FlexiGroupsModule).GetMethod("OnDirFindQuery", BindingFlags.NonPublic | BindingFlags.Instance);
            foreach (string text in new[] { "[", "(((", new string('x', 5000), "a\u0000b\u0007c", null })
                Assert.That(() => handler.Invoke(m_module, new object[] { viewer, UUID.Random(), text, (uint)DirectoryManager.DirFindFlags.Groups, 0 }), Throws.Nothing, "for " + (text == null ? "null" : text.Length + " characters"));
        }

        // ---- instant messages that arrive from the grid have no client ----

        private void FromTheGrid(GridInstantMessage im)
        {
            typeof(FlexiGroupsModule).GetMethod("OnGridInstantMessage", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_module, new object[] { im });
        }

        [Test]
        public void AGridMessageThatClaimsToBeANoticeFromAMemberOrAnAnswerToAnInvitationIsIgnoredAndDoesNotThrow()
        {
            UUID invite = Invite(m_carol);

            // The grid's instant message path has no client behind it, and anyone who can post to the region's XML-RPC port can write one.
            GridInstantMessage notice = new GridInstantMessage(m_scene, m_alice.AgentId, "Alice Lifecycle", m_group, (byte)InstantMessageDialog.GroupNotice, true, "Forged|text", UUID.Random(), false, Vector3.Zero, new byte[] { 0 });
            Assert.That(() => FromTheGrid(notice), Throws.Nothing, "a notice message with no client behind it");
            Assert.That(Count("SELECT COUNT(*) FROM osgroupnotice WHERE GroupID = @g"), Is.Zero, "stores nothing");
            Assert.That(m_transfer.Sent, Is.Empty, "and sends nothing");

            GridInstantMessage accept = new GridInstantMessage { fromAgentID = m_carol.AgentId.Guid, toAgentID = m_group.Guid, dialog = (byte)InstantMessageDialog.GroupInvitationAccept, imSessionID = invite.Guid };
            FromTheGrid(accept);
            Assert.That(IsMember(m_carol), Is.False, "an accept that arrives from the grid does not make Carol a member: only her own viewer answers for her");
            Assert.That(InviteRows(invite), Is.EqualTo(1));
        }

        [Test]
        public void ADropThisGroupMessageFromAnyoneIsIgnoredWhereverItComesFrom()
        {
            // Dialog 210 was a note sent to an ejector; the region never sends one to another process, and nothing but a forger sends one to a viewer.
            m_module.RootClientOf = id => id == m_bob.AgentId ? m_bob : null;
            GridInstantMessage drop = new GridInstantMessage { fromAgentID = m_group.Guid, toAgentID = m_bob.AgentId.Guid, dialog = 210, message = "You have been ejected from 'x' by someone.", fromAgentName = "Someone" };

            FromTheGrid(drop);
            typeof(FlexiGroupsModule).GetMethod("OnInstantMessage", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(m_module, new object[] { m_carol, drop });

            Assert.That(m_bob.DroppedGroups, Is.Empty, "Bob's viewer is not told to forget a group he is in");
            Assert.That(m_transfer.Sent, Is.Empty, "and is sent nothing");
            Assert.That(IsMember(m_bob), Is.True);
        }

        // ---- what may be written, and how much of it ----

        [Test]
        public void AGroupNamedWithAnInvisibleJoinerInsideAWordIsTheSameNameAsWithoutAndIsRefused()
        {
            // Review F1: "Adm" + zero width joiner + "ins" looks like "Admins"; it must not be a second group with that look.
            string tag = Guid.NewGuid().ToString("N").Substring(0, 8);
            string plain = "Admins" + tag;
            string joined = "Adm\u200Dins" + tag;

            // This scene has no money module, so the first group is made through the provider; the module's own check for the second comes before the money module is asked.
            UUID first = m_groups.CreateGroup(Request(m_alice), plain, "charter", true, UUID.Zero, 0, false, false, false, m_alice.AgentId);
            Assert.That(first, Is.Not.EqualTo(UUID.Zero), "the first group is made");

            UUID second = m_module.CreateGroup(m_bob, joined, "charter", true, UUID.Zero, 0, false, false, false);

            Assert.That(second, Is.EqualTo(UUID.Zero), "the second name is the first one once the joiner is stripped: refused by the uniqueness check");
            Assert.That(m_bob.Alerts, Is.Empty, "refused as a duplicate name (which answers by reply), not for want of a money module or a database");
            Assert.That(Scalar("SELECT COUNT(*) FROM osgroup WHERE Name = @n", ("@n", plain)), Is.EqualTo(1L));
            Assert.That(Scalar("SELECT COUNT(*) FROM osgroup WHERE Name = @n", ("@n", joined)), Is.EqualTo(1L), "the collation also takes the joiner as invisible, so this finds the one group");

            // The provider alone (it has no uniqueness check) stores the stripped name, whatever the caller passed.
            UUID viaProvider = m_groups.CreateGroup(Request(m_carol), "Adm\u200Dins" + tag + "x", "charter", true, UUID.Zero, 0, false, false, false, m_carol.AgentId);
            Assert.That(m_groups.GetGroupRecord(Request(m_carol), viaProvider, null).GroupName, Is.EqualTo("Admins" + tag + "x"), "no joiner inside the stored word");
        }

        [Test]
        public void GroupRoleAndTitleNamesAndCharactersAreWrittenWithoutControlOrBidiCharacters()
        {
            string name = "Clean" + Guid.NewGuid().ToString("N").Substring(0, 8);
            UUID made = m_groups.CreateGroup(Request(m_alice), name + "\u202E\u0007 group\n", "charter\u202E line one\nline two\u0000", true, UUID.Zero, 0, false, false, false, m_alice.AgentId);
            Assert.That(made, Is.Not.EqualTo(UUID.Zero));
            GroupRecord stored = m_groups.GetGroupRecord(Request(m_alice), made, null);
            Assert.That(stored.GroupName, Is.EqualTo(name + " group"));
            Assert.That(stored.Charter, Is.EqualTo("charter line one\nline two"), "a charter keeps its newlines");

            m_module.GroupRoleUpdate(m_alice, m_group, UUID.Zero, "Role\u202E\u0007", "desc\u200B", "Title\u0000\u202D", (ulong)GroupPowers.Invite, (byte)GroupRoleUpdate.Create);
            Assert.That(RoleExists(RoleNamed("Role")), Is.True, "the role is stored as Role");
            Assert.That(TitleOf(RoleNamed("Role")), Is.EqualTo("Title"));

            m_module.UpdateGroupInfo(m_alice, m_group, "new\u202E charter\nsecond line\u0007", true, UUID.Zero, 0, false, false, false);
            Assert.That(m_groups.GetGroupRecord(Request(m_alice), m_group, null).Charter, Is.EqualTo("new charter\nsecond line"));
        }

        [Test]
        public void AGroupHasAtMostFiftyRolesAndTheSenderIsToldWhyTheFiftyFirstWasRefused()
        {
            for (int i = 0; i < 48; i++)   // the Everyone and Owners roles are two
                MakeRole("Role " + i, GroupPowers.JoinChat);
            Assert.That(m_groups.GetGroupRoles(Request(m_alice), m_group), Has.Count.EqualTo(50));

            m_module.GroupRoleUpdate(m_alice, m_group, UUID.Zero, "One too many", "", "", (ulong)GroupPowers.JoinChat, (byte)GroupRoleUpdate.Create);

            Assert.That(m_groups.GetGroupRoles(Request(m_alice), m_group), Has.Count.EqualTo(50), "not stored");
            Assert.That(m_alice.Alerts, Has.Count.EqualTo(1));
            Assert.That(m_alice.Alerts[0], Does.Contain("50 roles"));
        }

        [Test]
        public void AGroupHasAtMost500PendingInvitationsAndTheInviterIsToldWhy()
        {
            for (int i = 0; i < 500; i++)
                Sql("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES (@i, @g, @r, @a)", ("@i", UUID.Random().ToString()), ("@g", m_group.ToString()), ("@r", UUID.Zero.ToString()), ("@a", UUID.Random().ToString()));

            int rc = m_groups.AddAgentToGroupInvite(Request(m_alice), m_alice.AgentId, UUID.Random(), m_group, UUID.Zero, m_carol.AgentId, out string reason);

            Assert.That(rc, Is.Not.EqualTo((int)Constants.GenericReturnCodes.SUCCESS));
            Assert.That(reason, Does.Contain("500"));
            Assert.That(Count("SELECT COUNT(*) FROM osgroupinvite WHERE GroupID = @g"), Is.EqualTo(500));
        }

        [Test]
        public void TheEveryoneAndOwnersRolesCannotBeDeleted()
        {
            m_module.GroupRoleUpdate(m_alice, m_group, UUID.Zero, "Everyone", "", "", 0, (byte)GroupRoleUpdate.Delete);
            m_module.GroupRoleUpdate(m_alice, m_group, m_ownerRole, "Owners", "", "", 0, (byte)GroupRoleUpdate.Delete);
            Assert.That(RoleExists(UUID.Zero), Is.True, "every member is in the Everyone role: it stays");
            Assert.That(RoleExists(m_ownerRole), Is.True, "the group's owners hold the Owners role: it stays");

            UUID staff = MakeRole("Staff", GroupPowers.Invite);
            m_module.GroupRoleUpdate(m_alice, m_group, staff, "Staff", "", "", 0, (byte)GroupRoleUpdate.Delete);
            Assert.That(RoleExists(staff), Is.False, "any other role may go");
        }

        [Test]
        public void OnlyAnOwnerCanGiveTheOwnersRoleToAnyoneAndOnlyToAMember()
        {
            MakeRole("Assigners", GroupPowers.AssignMember | GroupPowers.Invite, m_dave);

            // Dave may assign members to roles, which is not the same as making owners.
            m_module.GroupRoleChanges(m_dave, m_group, m_ownerRole, m_bob.AgentId, 0);
            Assert.That(Count("SELECT COUNT(*) FROM osgrouprolemembership WHERE GroupID = @g AND AgentID = @a AND RoleID = '" + m_ownerRole + "'", m_bob.AgentId), Is.Zero, "a non-owner cannot make an owner");
            Assert.That(m_groups.AddAgentToGroupInvite(Request(m_dave), m_dave.AgentId, UUID.Random(), m_group, m_ownerRole, m_carol.AgentId, out _), Is.Not.EqualTo((int)Constants.GenericReturnCodes.SUCCESS), "nor invite someone as one");

            // An owner may, and a role is only ever given to a member.
            m_module.GroupRoleChanges(m_alice, m_group, m_ownerRole, m_bob.AgentId, 0);
            Assert.That(Count("SELECT COUNT(*) FROM osgrouprolemembership WHERE GroupID = @g AND AgentID = @a AND RoleID = '" + m_ownerRole + "'", m_bob.AgentId), Is.EqualTo(1));
            m_module.GroupRoleChanges(m_alice, m_group, m_ownerRole, m_carol.AgentId, 0);
            Assert.That(Count("SELECT COUNT(*) FROM osgrouprolemembership WHERE GroupID = @g AND AgentID = @a", m_carol.AgentId), Is.Zero, "Carol is not in the group: no role row is made for her");
        }

        [Test]
        public void OpenEnrollmentAndTheFeeNeedChangeOptionsAndTheRestNeedChangeIdentity()
        {
            MakeRole("Identity", GroupPowers.ChangeIdentity, m_bob);
            MakeRole("Options", GroupPowers.ChangeOptions, m_dave);

            // Bob (ChangeIdentity) changes the charter and tries to open the group.
            m_module.UpdateGroupInfo(m_bob, m_group, "a new charter", true, UUID.Zero, 0, true, false, false);
            GroupRecord record = m_groups.GetGroupRecord(Request(m_alice), m_group, null);
            Assert.That(record.Charter, Is.EqualTo("a new charter"), "the charter is his to change");
            Assert.That(record.OpenEnrollment, Is.False, "open enrollment is not");

            // Dave (ChangeOptions) opens the group and tries to change the charter.
            m_module.UpdateGroupInfo(m_dave, m_group, "Dave's charter", true, UUID.Zero, 25, true, false, false);
            record = m_groups.GetGroupRecord(Request(m_alice), m_group, null);
            Assert.That(record.OpenEnrollment, Is.True, "open enrollment is his");
            Assert.That(record.MembershipFee, Is.EqualTo(25), "and the fee");
            Assert.That(record.Charter, Is.EqualTo("a new charter"), "the charter is not");
        }
    }
}
