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
    /// <c>GroupAPIv1</c>, a group's ban list, through a real simulator (handoff brief 20 session B item 5, <c>docs/groups.md</c> "The ban list"): the viewer's "Banned Residents" tab reads the list with
    /// <c>GET {cap}?group_id=</c> and changes it with <c>POST</c> (<c>ban_action</c> 1 or 2, <c>ban_ids</c>), a ban stops a join by any path, only an agent whose role has the ban power may touch the list, and
    /// every other reason to refuse is the same answer.
    /// </summary>
    [TestFixture]
    public class GroupBanCapabilityTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        [SetUp]
        public void ShowTheRegionLogWhenAWaitFails()
        {
            GroupTestKit.ExtraLogs = () => World.Logs();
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

        private static long Bans(UUID group) { return Count("SELECT COUNT(*) FROM group_bans WHERE group_id = @g AND @a IS NOT NULL", group, UUID.Zero); }

        private static async Task<LlsdResponse> Get(Resident as_, UUID group)
        {
            Uri cap = await as_.Session.Capability("GroupAPIv1");
            Assert.That(cap, Is.Not.Null, "The region did not offer GroupAPIv1.\n" + World.Logs());
            return await ViewerSession.GetLlsd(new Uri(cap + "?group_id=" + group));
        }

        private static async Task<LlsdResponse> Post(Resident as_, UUID group, int action, params UUID[] ids)
        {
            Uri cap = await as_.Session.Capability("GroupAPIv1");
            Assert.That(cap, Is.Not.Null, "The region did not offer GroupAPIv1.\n" + World.Logs());
            return await ViewerSession.PostLlsd(new Uri(cap + "?group_id=" + group), new OSDMap { ["ban_action"] = OSD.FromInteger(action), ["ban_ids"] = IdArray(ids) });
        }

        private static OSDArray IdArray(UUID[] ids)
        {
            OSDArray array = new OSDArray();
            foreach (UUID id in ids)
                array.Add(OSD.FromUUID(id));
            return array;
        }

        private static OSDMap List(LlsdResponse response)
        {
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
            OSDMap body = (OSDMap)response.Body;
            return (OSDMap)body["ban_list"];
        }

        /// <summary>A resident whose viewer answers no invitation itself, as <see cref="GroupInvitationCapabilityTests"/> explains.</summary>
        private static async Task<Resident> Quiet(string who)
        {
            ViewerAccount account = await World.CreateAccount(who, "Groups" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Resident resident = new Resident { Account = account };
            resident.Session = await ViewerSession.LogIn(World, account, "last", client => client.Self.IM += (s, e) => resident.Messages.Enqueue(e.IM));
            return resident;
        }

        /// <summary>The id of an account that exists: a ban of an id that is no account is a 404.</summary>
        private static async Task<UUID> Account(string who)
        {
            return (await World.CreateAccount(who, "Groups" + Guid.NewGuid().ToString("N").Substring(0, 6))).Id;
        }

        private static void StoreInvitation(UUID group, UUID agent)
        {
            Sql("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES (@i, @g, '00000000-0000-0000-0000-000000000000', @a)", ("@i", UUID.Random().ToString()), ("@g", group.ToString()), ("@a", agent.ToString()));
        }

        [Test]
        public async Task TheCapabilityIsOfferedAndAFoundersListStartsEmpty()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            UUID group = await CreateGroup(alice);

            Assert.That(List(await Get(alice, group)).Count, Is.EqualTo(0));
            OSDMap body = (OSDMap)(await Get(alice, group)).Body;
            Assert.That(body["group_id"].AsUUID(), Is.EqualTo(group));
        }

        [Test]
        public async Task ABanIsListedWithADateAndLiftedAndTheAnswerIsTheListAsItIs()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            UUID group = await CreateGroup(alice);
            UUID target = await Account("Target");   // a ban is of an account that exists

            OSDMap after = List(await Post(alice, group, 1, target));
            Assert.That(after.Keys, Is.EqualTo(new[] { target.ToString() }));
            Assert.That(((OSDMap)after[target.ToString()])["ban_date"].AsDate().ToUniversalTime(), Is.EqualTo(DateTime.UtcNow).Within(TimeSpan.FromMinutes(2)));
            Assert.That(Bans(group), Is.EqualTo(1));
            Assert.That(List(await Get(alice, group)).Keys, Is.EqualTo(new[] { target.ToString() }));

            Assert.That(List(await Post(alice, group, 1, target)).Count, Is.EqualTo(1), "banned once");
            Assert.That(List(await Post(alice, group, 2, target)).Count, Is.EqualTo(0));
            Assert.That(List(await Post(alice, group, 2, target)).Count, Is.EqualTo(0), "lifting what is not there is not an error");
        }

        [Test]
        public async Task ABannedAccountCannotBeInvitedAndCannotAcceptAnInvitationItAlreadyHad()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await Quiet("Dave");
            UUID group = await CreateGroup(alice);
            StoreInvitation(group, dave.Id);   // an invitation from before the ban

            Assert.That(List(await Post(alice, group, 1, dave.Id)).ContainsKey(dave.Id.ToString()), Is.True);

            Uri accept = await dave.Session.Capability("AcceptGroupInvite");
            LlsdResponse answer = await ViewerSession.PostLlsd(accept, new OSDMap { ["group"] = OSD.FromUUID(group) });
            Assert.That(((OSDMap)answer.Body)["success"].AsBoolean(), Is.False, "the ban holds against an invitation that was sent before it");
            Assert.That(Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, dave.Id), Is.EqualTo(0));

            Sql("DELETE FROM osgroupinvite WHERE GroupID = @g AND AgentID = @a", ("@g", group.ToString()), ("@a", dave.Id.ToString()));
            alice.Client.Groups.Invite(group, new List<UUID> { UUID.Zero }, dave.Id);
            await Task.Delay(TimeSpan.FromSeconds(4));
            Assert.That(Count("SELECT COUNT(*) FROM osgroupinvite WHERE GroupID = @g AND AgentID = @a", group, dave.Id), Is.EqualTo(0), "and a new invitation is not made");

            Assert.That(List(await Post(alice, group, 2, dave.Id)).Count, Is.EqualTo(0));
            StoreInvitation(group, dave.Id);
            LlsdResponse after = await ViewerSession.PostLlsd(accept, new OSDMap { ["group"] = OSD.FromUUID(group) });
            Assert.That(((OSDMap)after.Body)["success"].AsBoolean(), Is.True, "lifted: the invitation is good");
        }

        [Test]
        public async Task ABannedAccountCannotJoinAnOpenEnrollmentGroupAndAnAccountThatIsNotBannedCan()
        {
            // JoinGroupRequest is the UDP message of "Join" in the group's profile: the provider refuses a banned account whatever the path (review of brief 20 session B, item 8).
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident dave = await Quiet("Dave");
            await using Resident erin = await GroupTestKit.NewResident("Erin", false);
            UUID group = await CreateGroup(alice, openEnrollment: true);
            Assert.That(List(await Post(alice, group, 1, dave.Id)).ContainsKey(dave.Id.ToString()), Is.True);

            dave.Client.Groups.RequestJoinGroup(group);
            await Task.Delay(TimeSpan.FromSeconds(4));
            Assert.That(Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, dave.Id), Is.EqualTo(0), "the banned account is not a member after asking to join an open group");

            erin.Client.Groups.RequestJoinGroup(group);
            await Eventually(() => Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, erin.Id) == 1, "an account that is not banned joining the open group", done: joined => joined);

            Assert.That(List(await Post(alice, group, 2, dave.Id)).Count, Is.EqualTo(0));
            dave.Client.Groups.RequestJoinGroup(group);
            await Eventually(() => Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, dave.Id) == 1, "the account joining once its ban was lifted", done: joined => joined);
        }

        [Test]
        public async Task ABanOfAnIdThatIsNoAccountIsA404AndWritesNothing()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident carol = await GroupTestKit.NewResident("Carol", false);
            UUID group = await CreateGroup(alice);

            LlsdResponse refused = await Post(alice, group, 1, carol.Id, UUID.Random());

            Assert.That(refused.Status, Is.EqualTo(HttpStatusCode.NotFound), refused.Raw);
            Assert.That(List(await Get(alice, group)).Count, Is.EqualTo(0), "not even the id that is an account was banned");
            Assert.That(List(await Post(alice, group, 1, carol.Id)).ContainsKey(carol.Id.ToString()), Is.True, "and a request of real accounts still works");
        }

        [Test]
        public async Task ABanDoesNotRemoveAMemberAndOwnersAndOneselfAreNotBanned()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident carol = await GroupTestKit.NewResident("Carol", false);
            UUID group = await CreateGroup(alice);
            await JoinThroughInvitation(alice, carol, group);

            OSDMap list = List(await Post(alice, group, 1, carol.Id, alice.Id));

            Assert.That(list.Keys, Is.EqualTo(new[] { carol.Id.ToString() }), "Alice is an owner and the one asking: not banned");
            Assert.That(Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, carol.Id), Is.EqualTo(1), "a ban stops a join; it does not eject");
        }

        [Test]
        public async Task OnlyAnAgentWhoseRoleHasTheBanPowerMayReadOrChangeTheListAndEveryOtherReasonIsTheSameAnswer()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident carol = await GroupTestKit.NewResident("Carol", false);
            await using Resident mallory = await GroupTestKit.NewResident("Mallory", false);
            UUID group = await CreateGroup(alice);
            await JoinThroughInvitation(alice, carol, group);
            UUID victim = UUID.Random();

            LlsdResponse member = await Get(carol, group);
            LlsdResponse stranger = await Get(mallory, group);
            LlsdResponse nowhere = await Get(mallory, UUID.Random());
            Assert.That(new[] { member.Status, stranger.Status, nowhere.Status }, Is.EqualTo(new[] { HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden }));
            Assert.That(stranger.Raw, Is.EqualTo(nowhere.Raw), "a group that exists and one that does not are not told apart");

            Assert.That((await Post(carol, group, 1, victim)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "an ordinary member");
            Assert.That((await Post(mallory, group, 1, victim)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "a stranger");
            Assert.That((await Post(mallory, group, 2, victim)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(Bans(group), Is.EqualTo(0));

            Assert.That((await Get(alice, group)).Status, Is.EqualTo(HttpStatusCode.OK), "the founder, who holds every power");
        }

        [Test]
        public async Task ARequestIsBoundedAndAListHoldsAtMostFiveHundred()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            UUID group = await CreateGroup(alice);

            Assert.That((await Post(alice, group, 1, Enumerable.Range(0, 101).Select(_ => UUID.Random()).ToArray())).Status, Is.EqualTo(HttpStatusCode.BadRequest), "a hundred and one ids");
            Assert.That(Bans(group), Is.EqualTo(0), "nothing was done");
            Assert.That((await Post(alice, group, 7, UUID.Random())).Status, Is.EqualTo(HttpStatusCode.BadRequest), "an action that is neither");

            for (int i = 0; i < 499; i++)
                Sql("INSERT INTO group_bans (group_id, agent_id, banned_at, banned_by) VALUES (@g, @a, UNIX_TIMESTAMP(), @b)", ("@g", group.ToString()), ("@a", UUID.Random().ToString()), ("@b", alice.Id.ToString()));

            OSDMap list = List(await Post(alice, group, 1, await Account("One"), await Account("Two"), await Account("Three")));
            Assert.That(list.Count, Is.EqualTo(500), "one fitted and the answer is the list as it is");
            Assert.That(Bans(group), Is.EqualTo(500));
        }

        [Test]
        public async Task AFloodIsRateLimited()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            UUID group = await CreateGroup(alice);

            HttpStatusCode last = HttpStatusCode.OK;
            for (int i = 0; i < 40 && last != (HttpStatusCode)429; i++)
                last = (await Get(alice, group)).Status;
            Assert.That(last, Is.EqualTo((HttpStatusCode)429), "more than 30 a minute are refused");
        }
    }
}
