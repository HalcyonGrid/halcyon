using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// What a test that needs groups shares with <see cref="GroupTests"/> (moved out of that fixture by handoff brief 48 stage 3, for the group-owned task
    /// notecard): a resident with a viewer that records what the groups module sends it, a group made and joined the way a resident does it, and a wait that
    /// polls. A test that does not need a second region never names one.
    /// </summary>
    public static class GroupTestKit
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        public static readonly TimeSpan Patience = TimeSpan.FromSeconds(40);

        /// <summary>Extra log text a failure of <see cref="Eventually"/> adds (a second region's log); a fixture that starts one sets it.</summary>
        public static Func<string> ExtraLogs = () => "";

        public sealed class Resident : IAsyncDisposable
        {
            public ViewerAccount Account;
            public ViewerSession Session;
            public readonly ConcurrentQueue<InstantMessage> Messages = new ConcurrentQueue<InstantMessage>();
            public readonly ConcurrentQueue<GroupInvitationEventArgs> Invitations = new ConcurrentQueue<GroupInvitationEventArgs>();
            public volatile Dictionary<UUID, Group> Groups = new Dictionary<UUID, Group>();
            public readonly ConcurrentQueue<string> GroupEvents = new ConcurrentQueue<string>();
            public readonly ConcurrentQueue<GroupNoticesListReplyEventArgs> NoticeLists = new ConcurrentQueue<GroupNoticesListReplyEventArgs>();
            public readonly ConcurrentQueue<GroupCreatedReplyEventArgs> Created = new ConcurrentQueue<GroupCreatedReplyEventArgs>();
            public readonly ConcurrentDictionary<UUID, Dictionary<UUID, GroupRole>> Roles = new ConcurrentDictionary<UUID, Dictionary<UUID, GroupRole>>();
            public readonly ConcurrentDictionary<UUID, Dictionary<UUID, GroupMember>> Members = new ConcurrentDictionary<UUID, Dictionary<UUID, GroupMember>>();
            public readonly ConcurrentDictionary<string, long> Arrived = new ConcurrentDictionary<string, long>();
            public bool AcceptInvitations = true;
            public int ChatJoined;

            public GridClient Client { get { return Session.Client; } }
            public UUID Id { get { return Account.Id; } }

            public void Hook()
            {
                Client.Self.IM += (s, e) => { Arrived[e.IM.Message ?? ""] = Stopwatch.GetTimestamp(); Messages.Enqueue(e.IM); };
                Client.Groups.GroupInvitation += (s, e) => { Invitations.Enqueue(e); e.Accept = AcceptInvitations; };
                Client.Groups.CurrentGroups += (s, e) => { GroupEvents.Enqueue(DateTime.UtcNow.ToString("HH:mm:ss.fff") + " CurrentGroups " + e.Groups.Count); Groups = new Dictionary<UUID, Group>(e.Groups); };
                Client.Groups.GroupNoticesListReply += (s, e) => NoticeLists.Enqueue(e);
                Client.Groups.GroupCreatedReply += (s, e) => Created.Enqueue(e);
                Client.Groups.GroupRoleDataReply += (s, e) => Roles[e.GroupID] = new Dictionary<UUID, GroupRole>(e.Roles);
                Client.Groups.GroupMembersReply += (s, e) => Members[e.GroupID] = new Dictionary<UUID, GroupMember>(e.Members);
                Client.Self.GroupChatJoined += (s, e) => { if (e.Success) ChatJoined++; };
            }

            public async ValueTask DisposeAsync()
            {
                if (Session != null)
                    await Session.DisposeAsync();
            }
        }

        public static async Task<Resident> NewResident(string who, bool inSecondRegion, Action<ViewerAccount> prepare = null, string secondRegion = null)
        {
            ViewerAccount account = await World.CreateAccount(who, "Groups" + Guid.NewGuid().ToString("N").Substring(0, 6));
            prepare?.Invoke(account);   // before the first login: the region caches an agent's inventory when it logs in
            if (inSecondRegion)
            {
                // The login service sends an account's first login to the grid's default region; later ones honour the start location.
                await using (await ViewerSession.LogIn(World, account))
                {
                }
            }

            Resident resident = new Resident { Account = account };
            resident.Session = await ViewerSession.LogIn(World, account, inSecondRegion ? "uri:" + secondRegion + "&128&128&30" : "last");
            resident.Hook();
            // The viewer asks for its groups at login; so does this one.
            resident.Client.Groups.RequestCurrentGroups();
            return resident;
        }

        public static async Task<T> Eventually<T>(Func<T> poll, string what, Func<T, bool> done = null, TimeSpan? patience = null, Func<string> detail = null)
        {
            DateTime deadline = DateTime.UtcNow + (patience ?? Patience);
            while (true)
            {
                T value = poll();
                if (done == null ? value != null : done(value))
                    return value;
                if (DateTime.UtcNow > deadline)
                    Assert.Fail("Gave up after " + (patience ?? Patience).TotalSeconds + " s waiting for " + what + "." + (detail == null ? "" : "\n" + detail()) + "\n" + ExtraLogs());
                await Task.Delay(100);
            }
        }

        public static async Task<UUID> CreateGroup(Resident founder, string name = null, bool openEnrollment = false)
        {
            Group group = new Group
            {
                Name = name ?? "Test group " + Guid.NewGuid().ToString("N").Substring(0, 12),
                Charter = "A group made by a viewer test",
                ShowInList = true,
                OpenEnrollment = openEnrollment,
                AllowPublish = false,
                MaturePublish = false,
                MembershipFee = 0,
            };
            founder.Client.Groups.RequestCreateGroup(group);
            GroupCreatedReplyEventArgs reply = await Eventually(() => founder.Created.TryPeek(out GroupCreatedReplyEventArgs e) ? e : null, "the reply to creating a group");
            Assert.That(reply.Success, Is.True, "creating a group: " + reply.Message);
            Assert.That(reply.GroupID, Is.Not.EqualTo(UUID.Zero));
            return reply.GroupID;
        }

        public static async Task JoinThroughInvitation(Resident inviter, Resident invitee, UUID group)
        {
            inviter.Client.Groups.Invite(group, new List<UUID> { UUID.Zero }, invitee.Id);
            await Eventually(() => invitee.Invitations.Count > 0, "the invitation", done: arrived => arrived);
            await Eventually(() => Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, invitee.Id) == 1, "the membership row", done: stored => stored);
            invitee.Client.Groups.RequestCurrentGroups();
            await Eventually(() => invitee.Groups.ContainsKey(group), "the new group in the invitee's group list", done: listed => listed,
                detail: () => "The viewer's group list updates, in the order handled: " + string.Join(" | ", invitee.GroupEvents));
        }

        public static long Count(string sql, UUID group, UUID agent)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    command.Parameters.AddWithValue("@g", group.ToString());
                    command.Parameters.AddWithValue("@a", agent.ToString());
                    return Convert.ToInt64(command.ExecuteScalar());
                }
            }
        }
    }
}
