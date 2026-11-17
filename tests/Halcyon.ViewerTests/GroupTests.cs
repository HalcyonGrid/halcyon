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
    /// Groups with two simulator processes (brief 38 stage 2), as residents use them: no [Groups] setting at all, so the groups
    /// module runs on the core database by default. Alice and Carol are in the shared region, Bob is in a second simulator
    /// process, so every group message between Alice and Bob crosses processes. Group chat across processes was never run before
    /// these tests (docs/grid-features.md, row 15).
    ///
    /// Each test makes its own accounts and its own group, named uniquely. The second region is started once, by the fixture.
    /// </summary>
    [TestFixture]
    public class GroupTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }
        private const string SecondRegion = "Groups Two";
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(40);
        private static readonly TimeSpan Silence = TimeSpan.FromSeconds(6);

        private ChildProcess m_second;

        [OneTimeSetUp]
        public async Task StartTheSecondRegion()
        {
            // No group setting that changes what groups do: the defaults are the thing under test. Only the debug line of group chat is switched on in this
            // process, because "Bob has dropped the session" has no other sign that a test can wait for (the alternative was a sleep).
            m_second = await World.StartRegion(SecondRegion, 1001, config => config.Configs["Groups"].Set("XmlRpcDebugEnabled", "true"));   // the section is the sample's (Enabled, Module)
        }

        // ---- a viewer's view of groups ----

        private sealed class Resident : IAsyncDisposable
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

        private static async Task<Resident> NewResident(string who, bool inSecondRegion, Action<ViewerAccount> prepare = null)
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
            resident.Session = await ViewerSession.LogIn(World, account, inSecondRegion ? "uri:" + SecondRegion + "&128&128&30" : "last");
            resident.Hook();
            // The viewer asks for its groups at login; so does this one.
            resident.Client.Groups.RequestCurrentGroups();
            return resident;
        }

        private static async Task<T> Eventually<T>(Func<T> poll, string what, Func<T, bool> done = null, TimeSpan? patience = null, Func<string> detail = null)
        {
            DateTime deadline = DateTime.UtcNow + (patience ?? Patience);
            while (true)
            {
                T value = poll();
                if (done == null ? value != null : done(value))
                    return value;
                if (DateTime.UtcNow > deadline)
                    Assert.Fail("Gave up after " + (patience ?? Patience).TotalSeconds + " s waiting for " + what + "." + (detail == null ? "" : "\n" + detail()) + "\n" + World.Logs(m_secondStatic));
                await Task.Delay(100);
            }
        }

        private static ChildProcess m_secondStatic;

        [SetUp]
        public void KeepTheSecondLog()
        {
            m_secondStatic = m_second;
        }

        /// <summary>Waits for a message the resident's viewer was sent (InstantMessage is a struct, so nothing is "null").</summary>
        private static async Task<InstantMessage> Heard(Resident resident, Func<InstantMessage, bool> match, string what)
        {
            await Eventually(() => resident.Messages.Any(match), what, done: heard => heard);
            return resident.Messages.First(match);
        }

        private static async Task Quiet(Func<bool> arrived, string what)
        {
            DateTime deadline = DateTime.UtcNow + Silence;
            while (DateTime.UtcNow < deadline)
            {
                Assert.That(arrived(), Is.False, what + " arrived");
                await Task.Delay(200);
            }
        }

        private static async Task<UUID> CreateGroup(Resident founder, string name = null)
        {
            Group group = new Group
            {
                Name = name ?? "Test group " + Guid.NewGuid().ToString("N").Substring(0, 12),
                Charter = "A group made by a viewer test",
                ShowInList = true,
                OpenEnrollment = false,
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

        private static async Task JoinThroughInvitation(Resident inviter, Resident invitee, UUID group)
        {
            inviter.Client.Groups.Invite(group, new List<UUID> { UUID.Zero }, invitee.Id);
            await Eventually(() => invitee.Invitations.Count > 0, "the invitation", done: arrived => arrived);
            await Eventually(() => Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, invitee.Id) == 1, "the membership row", done: stored => stored);
            invitee.Client.Groups.RequestCurrentGroups();
            await Eventually(() => invitee.Groups.ContainsKey(group), "the new group in the invitee's group list", done: listed => listed,
                detail: () => "The viewer's group list updates, in the order handled: " + string.Join(" | ", invitee.GroupEvents));
        }

        private static long Count(string sql, UUID group, UUID agent)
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

        private static string StoredNotice(UUID group)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT CONCAT(Subject, '|', Message) FROM osgroupnotice WHERE GroupID = @g", connection))
                {
                    command.Parameters.AddWithValue("@g", group.ToString());
                    return Convert.ToString(command.ExecuteScalar());
                }
            }
        }

        private static string Texts(Resident resident)
        {
            return string.Join("\n", resident.Messages.Select(m => "IM dialog=" + m.Dialog + " from=" + m.FromAgentName + " session=" + m.IMSessionID + " group=" + m.GroupIM + " message=[" + m.Message + "] bucket=" + (m.BinaryBucket == null ? -1 : m.BinaryBucket.Length)));
        }

        /// <summary>
        /// A simulator log line as the harness captures it: a time, an optional level and a dash, then the text. A whole line is matched, so an id that is a prefix of
        /// another, or a message that merely contains the words, is not taken for the line that was waited for. Regular expression text in, so escape what is literal.
        /// </summary>
        private static System.Text.RegularExpressions.Regex LogLine(string text)
        {
            return new System.Text.RegularExpressions.Regex(@"\d\d:\d\d:\d\d(?: [A-Z]+)? +- " + text);
        }

        /// <summary>Logs the account in and out, and returns when the simulator has taken the avatar out of its scene (the grid hears of the logout slightly before).</summary>
        private static async Task LogInAndOut(ViewerAccount account)
        {
            await using (await ViewerSession.LogIn(World, account)) { }
            await Eventually(() => World.Simulator.HasLine(LogLine(@"\[EVENTQUEUE\]: Deregister caps for client " + account.Id + " in region .*")), "the simulator's line that it took " + account.Id + " out of the scene", done: gone => gone);
        }

        // ---- create ----

        [Test]
        public async Task AGroupIsCreatedAndStoredAndListed()
        {
            await using Resident alice = await NewResident("Alice", false);

            UUID group = await CreateGroup(alice);

            Assert.That(Count("SELECT COUNT(*) FROM osgroup WHERE GroupID = @g", group, alice.Id), Is.EqualTo(1));
            Assert.That(Count("SELECT COUNT(*) FROM osrole WHERE GroupID = @g", group, alice.Id), Is.EqualTo(2), "the Everyone and Owners roles");
            Assert.That(Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, alice.Id), Is.EqualTo(1), "the founder's membership");

            alice.Client.Groups.RequestCurrentGroups();
            await Eventually(() => alice.Groups.ContainsKey(group), "the new group in the founder's list", done: listed => listed);
        }

        // ---- invite across processes ----

        [Test]
        public async Task AnInvitationReachesAMemberInAnotherProcessAndTheAcceptMakesThemAMember()
        {
            await using Resident alice = await NewResident("Alice", false);
            await using Resident bob = await NewResident("Bob", true);
            UUID group = await CreateGroup(alice);

            await JoinThroughInvitation(alice, bob, group);

            alice.Client.Groups.RequestGroupMembers(group);
            Dictionary<UUID, GroupMember> members = await Eventually(() => alice.Members.TryGetValue(group, out Dictionary<UUID, GroupMember> m) ? m : null, "the roster");
            Assert.That(members.Keys, Does.Contain(bob.Id), "Alice's roster shows Bob");
        }

        // ---- notices ----

        [Test]
        public async Task ANoticeReachesAMemberInAnotherProcessIsListedAndAStrangerCannotListIt()
        {
            await using Resident alice = await NewResident("Alice", false);
            await using Resident bob = await NewResident("Bob", true);
            await using Resident carol = await NewResident("Carol", false);
            UUID group = await CreateGroup(alice);
            await JoinThroughInvitation(alice, bob, group);

            const string subject = "Fish & chips <hot>";
            const string text = "Visit https://example.org/menu?a=1&b=2<c> now, caf\u00E9 \u00FCber \u2603 and bring cash";
            alice.Client.Groups.SendGroupNotice(group, new GroupNotice { Subject = subject, Message = text });

            InstantMessage notice = await Heard(bob, m => m.Dialog == InstantMessageDialog.GroupNotice, "the notice at Bob");
            Assert.That(StoredNotice(group), Is.EqualTo(subject + "|" + text), "the notice is stored whole");
            Assert.That(notice.Message ?? "", Does.Contain(subject).And.Contain(text), "the text arrives unchanged");

            bob.Client.Groups.RequestGroupNoticesList(group);
            GroupNoticesListReplyEventArgs list = await Eventually(() => bob.NoticeLists.FirstOrDefault(l => l.GroupID == group), "the notice list for a member");
            Assert.That(list.Notices.Select(n => n.Subject), Does.Contain(subject));

            carol.Client.Groups.RequestGroupNoticesList(group);
            await Quiet(() => carol.NoticeLists.Any(l => l.GroupID == group), "a notice list for a non-member");
        }

        /// <summary>
        /// Found by the first run of these tests: osgroupnotice was DEFAULT CHARSET=utf8 (three bytes a character), so MySQL cut a
        /// notice at the first character outside the Basic Multilingual Plane (an emoji) and stored the rest of it nowhere; the
        /// notice then reached members short. The same held for every text column of the group tables (a group's name and
        /// charter, a role's title). Core upgrade 5 made them utf8mb4 and the connection says utf8mb4 (brief 42), so the notice
        /// is stored and delivered whole.
        /// </summary>
        [Test]
        public async Task ANoticeWithAnEmojiIsStoredAndDeliveredWhole()
        {
            await using Resident alice = await NewResident("Alice", false);
            await using Resident bob = await NewResident("Bob", true);
            UUID group = await CreateGroup(alice);
            await JoinThroughInvitation(alice, bob, group);

            const string text = "Bring a fish \U0001F41F and cash";
            alice.Client.Groups.SendGroupNotice(group, new GroupNotice { Subject = "Emoji", Message = text });

            InstantMessage notice = await Heard(bob, m => m.Dialog == InstantMessageDialog.GroupNotice, "the notice at Bob");
            Assert.That(StoredNotice(group), Is.EqualTo("Emoji|" + text));
            Assert.That(notice.Message, Does.Contain(text));
        }

        // ---- a role change reaches the members in the same process (decision 8b, brief 38 stage 3) ----

        [Test]
        public async Task ARoleChangeReachesTheOtherViewerOfAnOnlineMemberInTheSameProcess()
        {
            await using Resident alice = await NewResident("Alice", false);
            await using Resident carol = await NewResident("Carol", false);
            UUID group = await CreateGroup(alice);
            await JoinThroughInvitation(alice, carol, group);

            ulong before = carol.Groups[group].Powers == GroupPowers.None ? 0 : (ulong)carol.Groups[group].Powers;
            alice.Client.Groups.RequestGroupRoles(group);
            Dictionary<UUID, GroupRole> roles = await Eventually(() => alice.Roles.TryGetValue(group, out Dictionary<UUID, GroupRole> r) ? r : null, "the roles");
            GroupRole everyone = roles.Values.Single(r => r.ID == UUID.Zero);
            everyone.Powers |= GroupPowers.Invite;
            alice.Client.Groups.UpdateRole(everyone);

            await Eventually(() => (ulong)carol.Groups[group].Powers != before, "Carol's viewer learning of the changed power without asking", done: changed => changed);
        }

        // ---- group chat across processes ----

        [Test]
        public async Task GroupChatIsDeliveredBothWaysAcrossProcessesAndStopsWhenASessionIsDropped()
        {
            await using Resident alice = await NewResident("Alice", false);
            await using Resident bob = await NewResident("Bob", true);
            UUID group = await CreateGroup(alice);
            await JoinThroughInvitation(alice, bob, group);

            alice.Client.Self.RequestJoinGroupChat(group);
            bob.Client.Self.RequestJoinGroupChat(group);
            await Eventually(() => alice.ChatJoined > 0 && bob.ChatJoined > 0, "both joining the chat", done: joined => joined);

            // The cost of a message to a member in another process: sent by Alice's viewer, heard by Bob's, five times.
            List<double> millis = new List<double>();
            InstantMessage atBob = default;
            for (int i = 0; i < 5; i++)
            {
                string text = i == 0 ? "hello from Alice" : "hello again " + i;
                long sent = Stopwatch.GetTimestamp();
                alice.Client.Self.InstantMessageGroup(group, text);
                atBob = await Heard(bob, m => m.Message == text, "Alice's chat at Bob");
                millis.Add(Stopwatch.GetElapsedTime(sent, bob.Arrived[text]).TotalMilliseconds);
            }
            TestContext.Out.WriteLine("FANOUT: Alice to Bob across processes, milliseconds per message: " + string.Join(", ", millis.Select(m => m.ToString("F0"))));
            Assert.That(atBob.GroupIM, Is.True, "a group message");

            bob.Client.Self.InstantMessageGroup(group, "hello from Bob");
            await Heard(alice, m => m.Message == "hello from Bob", "Bob's chat at Alice");

            bob.Client.Self.RequestLeaveGroupChat(group);
            await Eventually(() => m_second.HasLine(LogLine(@"\[GROUPS-MESSAGING\]: Dropped " + bob.Id + @" from session [0-9a-f-]+")), "the second process's line that Bob dropped the chat session", done: dropped => dropped);
            alice.Client.Self.InstantMessageGroup(group, "after Bob left");
            await Quiet(() => bob.Messages.Any(m => m.Message == "after Bob left"), "a chat message after the session was dropped");
        }

        // ---- roles and powers ----

        [Test]
        public async Task ARoleWithTheInvitePowerLetsAMemberInviteAndAMemberWithoutItIsRefused()
        {
            await using Resident alice = await NewResident("Alice", false);
            await using Resident bob = await NewResident("Bob", true);
            await using Resident carol = await NewResident("Carol", false);
            await using Resident dave = await NewResident("Dave", false);
            UUID group = await CreateGroup(alice);
            await JoinThroughInvitation(alice, bob, group);
            await JoinThroughInvitation(alice, carol, group);

            // Carol is a plain member: she may not invite.
            dave.AcceptInvitations = true;
            carol.Client.Groups.Invite(group, new List<UUID> { UUID.Zero }, dave.Id);
            await Eventually(() => World.Simulator.HasLine(LogLine(@"\[GROUPS\]: " + carol.Id + " No permission to invite " + dave.Id + " to group " + group)), "the region's line that it refused Carol's invitation", done: refused => refused);
            Assert.That(dave.Invitations, Is.Empty, "an invitation from a member without the power");
            Assert.That(Count("SELECT COUNT(*) FROM osgroupinvite WHERE GroupID = @g AND AgentID = @a", group, dave.Id), Is.EqualTo(0), "nothing stored for a refused invitation");

            // Alice makes a role with the Invite power and gives it to Bob.
            alice.Client.Groups.CreateRole(group, new GroupRole { Name = "Recruiters", Title = "Recruiter", Description = "Invites", Powers = GroupPowers.Invite | GroupPowers.JoinChat });
            UUID role = UUID.Zero;
            for (int attempt = 0; role == UUID.Zero && attempt < 100; attempt++)
            {
                alice.Client.Groups.RequestGroupRoles(group);
                await Task.Delay(300);
                if (alice.Roles.TryGetValue(group, out Dictionary<UUID, GroupRole> roles))
                    role = roles.Values.Where(r => r.Name == "Recruiters").Select(r => r.ID).FirstOrDefault();
            }
            Assert.That(role, Is.Not.EqualTo(UUID.Zero), "the new role is listed");
            alice.Client.Groups.AddToRole(group, role, bob.Id);
            await Eventually(() => Count("SELECT COUNT(*) FROM osgrouprolemembership WHERE GroupID = @g AND AgentID = @a", group, bob.Id) >= 2, "Bob in the new role", done: stored => stored);

            // Bob (another process) invites Dave.
            bob.Client.Groups.Invite(group, new List<UUID> { UUID.Zero }, dave.Id);
            await Eventually(() => dave.Invitations.Count > 0, "the invitation from Bob", done: arrived => arrived);

            // Alice ejects Bob.
            alice.Client.Groups.EjectUser(group, bob.Id);
            await Eventually(() => Count("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = @g AND AgentID = @a", group, bob.Id) == 0, "Bob's membership gone", done: gone => gone);
        }

        /// <summary>Gives the account a notecard in its Notecards folder that may be copied and given away, as a notice's attachment must be; returns its item id.</summary>
        private static UUID GiveNotecard(ViewerAccount owner, string name)
        {
            UUID item = UUID.Random();
            Sql("INSERT INTO inventoryitems (assetID, assetType, inventoryName, inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType, creatorID, " +
                "inventoryBasePermissions, inventoryEveryOnePermissions, creationDate, inventoryID, avatarID, parentFolderID, inventoryGroupPermissions) " +
                "VALUES (@asset, 7, @name, '', 2147483647, 2147483647, 7, @owner, 2147483647, 0, 1, @item, @owner, " +
                "(SELECT folderID FROM inventoryfolders WHERE agentID = @owner AND type = 7), 0)",
                ("@asset", UUID.Random().ToString()), ("@name", name), ("@owner", owner.Id.ToString()), ("@item", item.ToString()));
            return item;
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

        private static long ItemsNamed(ViewerAccount owner, string name)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM inventoryitems WHERE avatarID = @a AND inventoryName = @n", connection))
                {
                    command.Parameters.AddWithValue("@a", owner.Id.ToString());
                    command.Parameters.AddWithValue("@n", name);
                    return Convert.ToInt64(command.ExecuteScalar());
                }
            }
        }

        /// <summary>What a viewer sends to take a notice's attachment (or to refuse it): an instant message of that dialog, with the notice IM's session id.</summary>
        private static void AnswerAttachment(GridClient client, UUID group, UUID session, InstantMessageDialog dialog)
        {
            client.Self.InstantMessage(client.Self.Name, group, string.Empty, session, dialog, InstantMessageOnline.Offline, Vector3.Zero, UUID.Zero, UUID.Zero.GetBytes());
        }

        [Test]
        public async Task ANoticeWithAnAttachmentIsAcceptedIntoTheInventoryAndAnotherProcessSaysThatTheNoticeIsNoLongerPending()
        {
            const string name = "Notice attachment";
            UUID item = UUID.Zero;
            await using Resident alice = await NewResident("Alice", false, account => item = GiveNotecard(account, name));
            await using Resident bob = await NewResident("Bob", true);
            UUID group = await CreateGroup(alice);
            await JoinThroughInvitation(alice, bob, group);

            // Bob is in the second process; the notice IM and the accept both go there.
            alice.Client.Groups.SendGroupNotice(group, new GroupNotice { Subject = "With a notecard", Message = "See attached", OwnerID = alice.Id, AttachmentID = item });
            InstantMessage first = await Heard(bob, m => m.Dialog == InstantMessageDialog.GroupNotice && (m.Message ?? "").StartsWith("With a notecard"), "the notice with its attachment at Bob");
            Assert.That(first.BinaryBucket, Is.Not.Null.And.Not.Empty);
            Assert.That(first.BinaryBucket[0], Is.Not.Zero, "the bucket says there is an attachment");

            AnswerAttachment(bob.Client, group, first.IMSessionID, InstantMessageDialog.GroupNoticeInventoryAccepted);
            await Eventually(() => ItemsNamed(bob.Account, name) == 1, "the attachment in Bob's inventory", done: copied => copied, detail: () => Texts(bob));
            Assert.That(ItemsNamed(alice.Account, name), Is.EqualTo(1), "Alice keeps hers: the group's copy is what Bob was given");

            // H7: the pending notices are in each process's memory. A second notice is delivered to Bob in the second process, he moves to the first (a new session
            // in the first process, holding the same viewer-side instant message) and takes it there: the first process has never heard of it.
            alice.Client.Groups.SendGroupNotice(group, new GroupNotice { Subject = "Another one", Message = "See attached", OwnerID = alice.Id, AttachmentID = item });
            InstantMessage second = await Heard(bob, m => m.Dialog == InstantMessageDialog.GroupNotice && (m.Message ?? "").StartsWith("Another one"), "the second notice at Bob");

            await bob.DisposeAsync();
            ConcurrentQueue<string> alerts = new ConcurrentQueue<string>();
            await using ViewerSession moved = await ViewerSession.LogIn(World, bob.Account, "uri:Integration Test Region&128&128&30", client =>
                client.Network.RegisterCallback(LibreMetaverse.Packets.PacketType.AgentAlertMessage, (s, e) => alerts.Enqueue(Utils.BytesToString(((LibreMetaverse.Packets.AgentAlertMessagePacket)e.Packet).AlertData.Message))));
            AnswerAttachment(moved.Client, group, second.IMSessionID, InstantMessageDialog.GroupNoticeInventoryAccepted);

            await Eventually(() => alerts.Any(a => a.Contains("no longer pending")), "the first process to say that the notice is no longer pending", done: told => told, detail: () => string.Join(" | ", alerts));
            Assert.That(alerts.Any(a => a.EndsWith("The notice is no longer pending; open it again from the group's notice list.")), Is.True, string.Join(" | ", alerts));
            Assert.That(ItemsNamed(bob.Account, name), Is.EqualTo(1), "no second copy");
        }

        [Test]
        public async Task GroupChatReachesAMemberWhoseRoleKeepsTheChatPowerNotOneWhoseRoleLostItAndNobodyTriesAnOfflineMember()
        {
            await using Resident alice = await NewResident("Alice", false);
            await using Resident bob = await NewResident("Bob", true);
            await using Resident carol = await NewResident("Carol", false);
            UUID group = await CreateGroup(alice);
            await JoinThroughInvitation(alice, bob, group);
            await JoinThroughInvitation(alice, carol, group);

            // Dave is a member who is not logged in: he joins, then leaves.
            ViewerAccount daveAccount = await World.CreateAccount("Dave", "Groups" + Guid.NewGuid().ToString("N").Substring(0, 6));
            await LogInAndOut(daveAccount);
            Sql("INSERT INTO osgroupmembership (GroupID, AgentID, Contribution, ListInProfile, AcceptNotices, SelectedRoleID) VALUES (@g, @a, 0, 1, 1, @r)",
                ("@g", group.ToString()), ("@a", daveAccount.Id.ToString()), ("@r", UUID.Zero.ToString()));
            Sql("INSERT INTO osgrouprolemembership (GroupID, RoleID, AgentID) VALUES (@g, @r, @a)", ("@g", group.ToString()), ("@r", UUID.Zero.ToString()), ("@a", daveAccount.Id.ToString()));

            // The Everyone role loses the chat power; a "Chatters" role has it, and only Bob holds that.
            alice.Client.Groups.RequestGroupRoles(group);
            Dictionary<UUID, GroupRole> roles = await Eventually(() => alice.Roles.TryGetValue(group, out Dictionary<UUID, GroupRole> r) ? r : null, "the roles");
            GroupRole everyone = roles.Values.Single(r => r.ID == UUID.Zero);
            everyone.Powers &= ~GroupPowers.JoinChat;
            alice.Client.Groups.UpdateRole(everyone);
            alice.Client.Groups.CreateRole(group, new GroupRole { Name = "Chatters", Title = "Chatter", Description = "May chat", Powers = GroupPowers.JoinChat });
            UUID chatters = UUID.Zero;
            await Eventually(() =>
            {
                alice.Client.Groups.RequestGroupRoles(group);
                if (alice.Roles.TryGetValue(group, out Dictionary<UUID, GroupRole> latest))
                    chatters = latest.Values.Where(r => r.Name == "Chatters").Select(r => r.ID).FirstOrDefault();
                return chatters != UUID.Zero;
            }, "the new role", done: listed => listed);
            alice.Client.Groups.AddToRole(group, chatters, bob.Id);
            await Eventually(() => Count("SELECT COUNT(*) FROM osgrouprolemembership WHERE GroupID = @g AND AgentID = @a AND RoleID = '" + chatters + "'", group, bob.Id) == 1, "Bob in the Chatters role", done: stored => stored);
            await Eventually(() => (Convert.ToUInt64(ScalarOf("SELECT Powers FROM osrole WHERE GroupID = @g AND RoleID = @r", ("@g", group.ToString()), ("@r", UUID.Zero.ToString()))) & (ulong)GroupPowers.JoinChat) == 0, "the Everyone role without the chat power", done: changed => changed);

            alice.Client.Self.RequestJoinGroupChat(group);
            bob.Client.Self.RequestJoinGroupChat(group);
            carol.Client.Self.RequestJoinGroupChat(group);
            await Eventually(() => alice.ChatJoined > 0 && bob.ChatJoined > 0, "Alice and Bob joining the chat", done: joined => joined);

            alice.Client.Self.InstantMessageGroup(group, "who is listening");

            await Heard(bob, m => m.Message == "who is listening", "the chat at Bob, whose role has the power");
            Assert.That(carol.Messages.Any(m => m.Message == "who is listening"), Is.False, "Carol's roles lost the power: she is not sent the chat (checked after Bob's, which was sent at the same time)");
            await Quiet(() => carol.Messages.Any(m => m.Message == "who is listening"), "the chat at Carol, whose roles lost the power");
            Assert.That(Count("SELECT COUNT(*) FROM offlines WHERE toAgentId = @a", group, daveAccount.Id), Is.Zero, "nothing was stored for the offline member: he was not tried");
        }

        private static object ScalarOf(string sql, params (string Name, object Value)[] parameters)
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

        // ---- offline: the invitation is kept by the offline message service (brief 37) ----

        [Test]
        public async Task AnOfflineAvatarGetsTheInvitationWhenTheyLogIn()
        {
            await using Resident alice = await NewResident("Alice", false);
            UUID group = await CreateGroup(alice);
            ViewerAccount dave = await World.CreateAccount("Dave", "Groups" + Guid.NewGuid().ToString("N").Substring(0, 6));
            await LogInAndOut(dave);   // a first login, so the account has a presence record

            // The grid marks an agent offline before the region takes the presence out of its scene, so a message sent in that moment found a closing client, which
            // dropped it and said it was delivered (found by repeating this test). The transfer module and the groups module skip a client that is closing, so the
            // invitation is stored the first time it is sent.
            alice.Client.Groups.Invite(group, new List<UUID> { UUID.Zero }, dave.Id);
            await Eventually(() => Count("SELECT COUNT(*) FROM offlines WHERE toAgentId = @a AND dialogVal = 3 AND @g IS NOT NULL", group, dave.Id) == 1, "the invitation to be stored for the offline avatar", done: stored => stored);

            // The invitation arrives during the login: the handler is hooked before it. LibreMetaverse's client does not ask for offline messages by itself, so
            // the test asks as a viewer does, with the RetrieveInstantMessages packet.
            ConcurrentQueue<GroupInvitationEventArgs> invitations = new ConcurrentQueue<GroupInvitationEventArgs>();
            await using ViewerSession session = await ViewerSession.LogIn(World, dave, "last", client => client.Groups.GroupInvitation += (s, e) => invitations.Enqueue(e));
            session.Client.Network.SendPacket(new LibreMetaverse.Packets.RetrieveInstantMessagesPacket
            {
                AgentData = new LibreMetaverse.Packets.RetrieveInstantMessagesPacket.AgentDataBlock { AgentID = session.Client.Self.AgentID, SessionID = session.Client.Self.SessionID },
            });
            await Eventually(() => invitations.Count > 0, "the invitation stored for an offline avatar", done: arrived => arrived);
        }
    }
}
