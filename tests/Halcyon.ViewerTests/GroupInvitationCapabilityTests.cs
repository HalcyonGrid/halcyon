using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using MySqlConnector;
using NUnit.Framework;
using static Halcyon.IntegrationTests.Viewer.GroupTestKit;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Group invitations and their capabilities through a real simulator (handoff brief 20 session B item 3, <c>docs/invitations.md</c>): <c>AcceptGroupInvite</c> and <c>DeclineGroupInvite</c>
    /// (<c>POST {cap}</c> with <c>{ group }</c>, Firestorm <c>response_group_invitation_coro</c>). The invitation is the one sent to the caller for that group; it is answered once, not after it has
    /// expired, and by the same code the instant message uses, so the role, the Owners role and the number of groups are held to the same rule by either way.
    /// </summary>
    [TestFixture]
    public class GroupInvitationCapabilityTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        [SetUp]
        public void ShowTheRegionLogWhenAWaitFails()
        {
            GroupTestKit.ExtraLogs = () => World.Logs();
        }

        /// <summary>
        /// A resident whose viewer answers no invitation by itself (LibreMetaverse accepts or declines one by UDP the moment its handler returns, which would end the invitation before the test
        /// answers it by capability), unless <paramref name="acceptByUdp"/> asks for the library's own handler.
        /// </summary>
        private static async Task<Resident> NewOne(string who, bool acceptByUdp = false)
        {
            if (acceptByUdp)
                return await GroupTestKit.NewResident(who, false);

            ViewerAccount account = await World.CreateAccount(who, "Groups" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Resident resident = new Resident { Account = account };
            resident.Session = await ViewerSession.LogIn(World, account, "last", client =>
            {
                client.Self.IM += (s, e) => resident.Messages.Enqueue(e.IM);
                client.Groups.CurrentGroups += (s, e) => resident.Groups = new Dictionary<UUID, Group>(e.Groups);
            });
            return resident;
        }

        private static void Sql(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    command.ExecuteNonQuery();
                }
            }
        }

        private static string One(string sql, UUID group, UUID agent)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@g", group.ToString());
                    command.Parameters.AddWithValue("@a", agent.ToString());
                    return Convert.ToString(command.ExecuteScalar());
                }
            }
        }

        private static long Members(UUID group, UUID agent) { return Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, agent); }

        private static long Invites(UUID group, UUID agent) { return Count("SELECT COUNT(*) FROM osgroupinvite WHERE GroupID = @g AND AgentID = @a", group, agent); }

        private static async Task<LlsdResponse> Answer(Resident as_, string capability, UUID group)
        {
            Uri cap = await as_.Session.Capability(capability);
            Assert.That(cap, Is.Not.Null, "The region did not offer " + capability + ".\n" + World.Logs());
            return await ViewerSession.PostLlsd(cap, new OSDMap { ["group"] = OSD.FromUUID(group) });
        }

        private static bool Success(LlsdResponse response)
        {
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
            return ((OSDMap)response.Body)["success"].AsBoolean();
        }

        private static async Task Invite(Resident inviter, Resident invitee, UUID group, UUID role = default)
        {
            inviter.Client.Groups.Invite(group, new List<UUID> { role }, invitee.Id);
            await Eventually(() => Invites(group, invitee.Id) == 1, "the invitation to be stored", done: stored => stored);
        }

        [Test]
        public async Task BothCapabilitiesAreOffered()
        {
            await using Resident agent = await NewOne("Cap");
            IDictionary<string, Uri> offered = await agent.Session.Capabilities("AcceptGroupInvite", "DeclineGroupInvite");
            Assert.That(offered.Keys, Is.SupersetOf(new[] { "AcceptGroupInvite", "DeclineGroupInvite" }));
        }

        [Test]
        public async Task AnInvitationIsAcceptedByTheCapabilityOnceAndTheInviteeIsAMember()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await NewOne("Dave");
            UUID group = await CreateGroup(alice);
            await Invite(alice, dave, group);

            Assert.That(Members(group, dave.Id), Is.EqualTo(0), "an invitation is not a membership");
            Assert.That(Success(await Answer(dave, "AcceptGroupInvite", group)), Is.True);

            Assert.That(Members(group, dave.Id), Is.EqualTo(1));
            Assert.That(Invites(group, dave.Id), Is.EqualTo(0), "the invitation is gone");
            dave.Client.Groups.RequestCurrentGroups();
            await Eventually(() => dave.Groups.ContainsKey(group), "the group in Dave's group list", done: listed => listed);

            Assert.That(Success(await Answer(dave, "AcceptGroupInvite", group)), Is.False, "answered once");
            Assert.That(Members(group, dave.Id), Is.EqualTo(1), "and nothing was added again");
        }

        [Test]
        public async Task ConcurrentAcceptsOfOneInvitationMakeOneMemberAndAnswerYesOnce()
        {
            // The invitation is taken first by a conditional delete, so two answers at the same moment cannot both add the member and both say "You have been added".
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await NewOne("Dave");
            UUID group = await CreateGroup(alice);
            await Invite(alice, dave, group);

            LlsdResponse[] answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Answer(dave, "AcceptGroupInvite", group)));

            Assert.That(answers.Count(a => Success(a)), Is.EqualTo(1), "exactly one of six simultaneous accepts is the answer");
            Assert.That(Members(group, dave.Id), Is.EqualTo(1));
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.That(dave.Messages.Count(m => m.Message.StartsWith("You have been added to the group")), Is.EqualTo(1), "and the invitee is told once");
        }

        [Test]
        public async Task ADeclineByTheCapabilityEndsTheInvitationAndAnAcceptAfterItFindsNothing()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await NewOne("Dave");
            UUID group = await CreateGroup(alice);
            await Invite(alice, dave, group);

            Assert.That(Success(await Answer(dave, "DeclineGroupInvite", group)), Is.True);
            Assert.That(Invites(group, dave.Id), Is.EqualTo(0));
            Assert.That(Success(await Answer(dave, "AcceptGroupInvite", group)), Is.False, "no accepting after a decline");
            Assert.That(Success(await Answer(dave, "DeclineGroupInvite", group)), Is.False, "no declining twice");
            Assert.That(Members(group, dave.Id), Is.EqualTo(0));
        }

        [Test]
        public async Task AnotherAccountCannotAnswerSomebodyElsesInvitation()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await NewOne("Dave");
            await using Resident mallory = await NewOne("Mallory");
            UUID group = await CreateGroup(alice);
            await Invite(alice, dave, group);

            Assert.That(Success(await Answer(mallory, "AcceptGroupInvite", group)), Is.False, "Mallory was not invited");
            Assert.That(Success(await Answer(mallory, "DeclineGroupInvite", group)), Is.False, "and cannot decline Dave's invitation either");
            Assert.That(Members(group, mallory.Id), Is.EqualTo(0));
            Assert.That(Invites(group, dave.Id), Is.EqualTo(1), "Dave's invitation is untouched");

            // The invitation's own id is not a way in: a request that names it as the group is no group.
            string invite = One("SELECT InviteID FROM osgroupinvite WHERE GroupID = @g AND AgentID = @a", group, dave.Id);
            Assert.That(Success(await Answer(mallory, "AcceptGroupInvite", UUID.Parse(invite))), Is.False);
            Assert.That(Members(group, mallory.Id), Is.EqualTo(0));

            Assert.That(Success(await Answer(dave, "AcceptGroupInvite", group)), Is.True, "Dave can still accept it");
        }

        [Test]
        public async Task AnInvitationPastItsLifeCannotBeAcceptedAndIsRemoved()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await NewOne("Dave");
            UUID group = await CreateGroup(alice);
            await Invite(alice, dave, group);
            Sql("UPDATE osgroupinvite SET TMStamp = TIMESTAMPADD(DAY, -100, NOW()) WHERE GroupID = @g AND AgentID = @a", ("@g", group.ToString()), ("@a", dave.Id.ToString()));   // InviteTtlDays is 90

            Assert.That(Success(await Answer(dave, "AcceptGroupInvite", group)), Is.False, "expired");
            Assert.That(Members(group, dave.Id), Is.EqualTo(0));
            Assert.That(Invites(group, dave.Id), Is.EqualTo(0), "an expired invitation that is answered is removed");
        }

        [Test]
        public async Task TheOwnersRoleIsNotGivenByAnInvitationOnEitherPath()
        {
            // The invitation does not record who sent it, so an invitation to the Owners role makes the invitee a member and an owner gives the role (docs/groups.md): the same code answers by UDP and by capability.
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await NewOne("Dave");
            UUID group = await CreateGroup(alice);
            UUID ownerRole = UUID.Parse(One("SELECT OwnerRoleID FROM osgroup WHERE GroupID = @g AND @a IS NOT NULL", group, alice.Id));
            Sql("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES (@i, @g, @r, @a)", ("@i", UUID.Random().ToString()), ("@g", group.ToString()), ("@r", ownerRole.ToString()), ("@a", dave.Id.ToString()));

            Assert.That(Success(await Answer(dave, "AcceptGroupInvite", group)), Is.True);
            Assert.That(Members(group, dave.Id), Is.EqualTo(1), "a member");
            Assert.That(Count("SELECT COUNT(*) FROM osgrouprolemembership WHERE GroupID = @g AND AgentID = @a AND RoleID = '" + ownerRole + "'", group, dave.Id), Is.EqualTo(0), "and not an owner");
        }

        [Test]
        public async Task AnInvitationToARoleThatWasDeletedIsRefusedAndRemoved()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await NewOne("Dave");
            UUID group = await CreateGroup(alice);
            Sql("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES (@i, @g, @r, @a)", ("@i", UUID.Random().ToString()), ("@g", group.ToString()), ("@r", UUID.Random().ToString()), ("@a", dave.Id.ToString()));

            Assert.That(Success(await Answer(dave, "AcceptGroupInvite", group)), Is.False, "the role is not there");
            Assert.That(Members(group, dave.Id), Is.EqualTo(0));
            Assert.That(Invites(group, dave.Id), Is.EqualTo(0));
        }

        [Test]
        public async Task AnInviteeInAsManyGroupsAsThereCanBeCannotJoinAnother()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await NewOne("Dave");
            UUID group = await CreateGroup(alice);
            await Invite(alice, dave, group);
            for (int i = 0; i < 100; i++)
            {
                // The count is of groups that exist (it joins osgroup), so each is a real row.
                string other = UUID.Random().ToString();
                Sql("INSERT INTO osgroup (GroupID, Name, Charter, InsigniaID, FounderID, MembershipFee, OpenEnrollment, ShowInList, AllowPublish, MaturePublish, OwnerRoleID) VALUES (@g, @n, '', @z, @z, 0, 'false', 0, 0, 0, @z)",
                    ("@g", other), ("@n", "Filler " + other), ("@z", UUID.Zero.ToString()));
                Sql("INSERT INTO osgroupmembership (GroupID, AgentID, SelectedRoleID, Contribution, ListInProfile, AcceptNotices) VALUES (@g, @a, '00000000-0000-0000-0000-000000000000', 0, 1, 1)",
                    ("@g", other), ("@a", dave.Id.ToString()));
            }

            Assert.That(Success(await Answer(dave, "AcceptGroupInvite", group)), Is.False, "the limit is the same as by UDP");
            Assert.That(Members(group, dave.Id), Is.EqualTo(0));
        }

        [Test]
        public async Task AnInvitationForSomeoneWhoJoinedInTheMeantimeIsUsedUpWithoutAddingAnythingTwice()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await NewOne("Dave", acceptByUdp: true);
            UUID group = await CreateGroup(alice);
            await JoinThroughInvitation(alice, dave, group);
            Sql("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES (@i, @g, '00000000-0000-0000-0000-000000000000', @a)", ("@i", UUID.Random().ToString()), ("@g", group.ToString()), ("@a", dave.Id.ToString()));

            Assert.That(Success(await Answer(dave, "AcceptGroupInvite", group)), Is.True);
            Assert.That(Members(group, dave.Id), Is.EqualTo(1), "still one membership");
            Assert.That(Invites(group, dave.Id), Is.EqualTo(0));
        }

        [Test]
        public async Task AMalformedRequestIsRefusedAndAFloodIsRateLimited()
        {
            await using Resident dave = await NewOne("Dave");
            Uri cap = await dave.Session.Capability("AcceptGroupInvite");

            Assert.That((await ViewerSession.PostLlsd(cap, new OSDMap())).Status, Is.EqualTo(HttpStatusCode.BadRequest), "no group");
            Assert.That((await ViewerSession.PostLlsd(cap, new OSDMap { ["group"] = OSD.FromString("not-an-id") })).Status, Is.EqualTo(HttpStatusCode.BadRequest));

            HttpStatusCode last = HttpStatusCode.OK;
            for (int i = 0; i < 70 && last != (HttpStatusCode)429; i++)
                last = (await ViewerSession.PostLlsd(cap, new OSDMap { ["group"] = OSD.FromUUID(UUID.Random()) })).Status;
            Assert.That(last, Is.EqualTo((HttpStatusCode)429), "more than 60 a minute is refused");
        }
    }
}
