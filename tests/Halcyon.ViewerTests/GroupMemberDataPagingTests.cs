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
    /// The member list of a group through <c>GroupMemberData</c> (handoff brief 20 session B item 5): the viewer's paging (<c>page_size</c>, <c>page_start</c>) answers a page in a fixed order, a request with no
    /// page size answers the whole list of a small group, a request is bounded, and who may see the list is unchanged (a member; anyone else sees the owners).
    /// </summary>
    [TestFixture]
    public class GroupMemberDataPagingTests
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

        private static async Task<LlsdResponse> Ask(Resident as_, UUID group, int? pageSize = null, int? pageStart = null, int? sortColumn = null, bool descending = false)
        {
            Uri cap = await as_.Session.Capability("GroupMemberData");
            Assert.That(cap, Is.Not.Null, "The region did not offer GroupMemberData.\n" + World.Logs());
            OSDMap body = new OSDMap { ["group_id"] = OSD.FromUUID(group) };
            if (pageSize.HasValue) body["page_size"] = OSD.FromInteger(pageSize.Value);
            if (pageStart.HasValue) body["page_start"] = OSD.FromInteger(pageStart.Value);
            if (sortColumn.HasValue) body["sort_column"] = OSD.FromInteger(sortColumn.Value);
            if (descending) body["sort_descending"] = OSD.FromInteger(1);
            return await ViewerSession.PostLlsd(cap, body);
        }

        private static string[] MemberIds(LlsdResponse response)
        {
            Assert.That(response.Status, Is.EqualTo(HttpStatusCode.OK), response.Raw);
            return ((OSDMap)((OSDMap)response.Body)["members"]).Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        }

        private static async Task<UUID> GroupWithMembers(Resident founder, int others)
        {
            UUID group = await CreateGroup(founder);
            for (int i = 0; i < others; i++)
            {
                ViewerAccount member = await World.CreateAccount("Paged" + i, "Groups" + Guid.NewGuid().ToString("N").Substring(0, 6));
                await using (await ViewerSession.LogIn(World, member)) { }   // the member list reads the agents table, which has a row once an account has logged in
                Sql("INSERT INTO osgroupmembership (GroupID, AgentID, Contribution, ListInProfile, AcceptNotices, SelectedRoleID) VALUES (@g, @a, @c, 1, 1, @r)",
                    ("@g", group.ToString()), ("@a", member.Id.ToString()), ("@c", i), ("@r", UUID.Zero.ToString()));
                Sql("INSERT INTO osgrouprolemembership (GroupID, RoleID, AgentID) VALUES (@g, @r, @a)", ("@g", group.ToString()), ("@r", UUID.Zero.ToString()), ("@a", member.Id.ToString()));
            }
            return group;
        }

        [Test]
        public async Task PagesCoverTheListOnceInAFixedOrderAndNoPageSizeIsTheWholeSmallList()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            UUID group = await GroupWithMembers(alice, 5);   // six members with the founder

            string[] all = MemberIds(await Ask(alice, group));
            Assert.That(all, Has.Length.EqualTo(6), "a small group asked for with no page is whole");

            string[] first = MemberIds(await Ask(alice, group, pageSize: 4, pageStart: 0));
            string[] second = MemberIds(await Ask(alice, group, pageSize: 4, pageStart: 4));
            string[] third = MemberIds(await Ask(alice, group, pageSize: 4, pageStart: 8));
            Assert.That(new[] { first.Length, second.Length, third.Length }, Is.EqualTo(new[] { 4, 2, 0 }));
            Assert.That(first.Concat(second).Concat(third).OrderBy(i => i, StringComparer.Ordinal), Is.EqualTo(all), "every member once, none twice");

            Assert.That(MemberIds(await Ask(alice, group, pageSize: 4, pageStart: 4)), Is.EqualTo(second), "a request that differs from the last one in its page_start is that page, whatever came before");
            Assert.That(MemberIds(await Ask(alice, group, pageSize: 4, pageStart: 800)), Is.Empty, "past the end is empty, not an error");
        }

        [Test]
        public async Task ARepeatOfTheSameRequestIsTheNextPageSoAViewerThatRepeatsItselfSeesTheWholeGroupWithTheOwnerFirst()
        {
            // Firestorm with UseGroupMemberPagination on repeats its request with the same page_start while the page was full and brought a new member.
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            UUID group = await GroupWithMembers(alice, 6);   // seven members with the founder, who is the owner

            string[] first = MemberIds(await Ask(alice, group, pageSize: 3, pageStart: 0));
            string[] second = MemberIds(await Ask(alice, group, pageSize: 3, pageStart: 0));
            string[] third = MemberIds(await Ask(alice, group, pageSize: 3, pageStart: 0));
            string[] fourth = MemberIds(await Ask(alice, group, pageSize: 3, pageStart: 0));

            Assert.That(new[] { first.Length, second.Length, third.Length }, Is.EqualTo(new[] { 3, 3, 1 }), "the same request, the next page each time, and the short page is the end");
            Assert.That(first.Concat(second).Concat(third).Distinct().Count(), Is.EqualTo(7), "every member once");
            Assert.That(first, Does.Contain(alice.Id.ToString()), "the owner is in the first page");
            Assert.That(fourth, Is.EqualTo(first), "after the end the next opening starts at the top again");
        }

        [Test]
        public async Task ADonatedSortOrdersThePageAndAHugePageSizeIsTheBoundNotTheRequest()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            UUID group = await GroupWithMembers(alice, 4);

            LlsdResponse descending = await Ask(alice, group, pageSize: 100000, sortColumn: 2, descending: true);
            OSDMap members = (OSDMap)((OSDMap)descending.Body)["members"];
            List<int> donated = members.Values.Select(m => ((OSDMap)m)["donated_square_meters"].AsInteger()).ToList();

            Assert.That(members.Count, Is.EqualTo(5), "all of a small group, whatever the page size");
            Assert.That(donated, Is.EqualTo(donated.OrderByDescending(d => d).ToList()), "by what they donated, the most first");
        }

        [Test]
        public async Task WhoMaySeeTheListIsUnchangedAndABodyOverTheBoundIsRefused()
        {
            await using Resident alice = await GroupTestKit.NewResident("Alice", false);
            await using Resident mallory = await GroupTestKit.NewResident("Mallory", false);
            UUID group = await GroupWithMembers(alice, 3);

            string[] seenByAStranger = MemberIds(await Ask(mallory, group));
            Assert.That(seenByAStranger, Is.EqualTo(new[] { alice.Id.ToString() }), "a stranger sees the owners only, as before");

            Uri cap = await alice.Session.Capability("GroupMemberData");
            try
            {
                LlsdResponse big = await ViewerSession.PostLlsd(cap, new OSDMap { ["group_id"] = OSD.FromUUID(group), ["padding"] = OSD.FromString(new string('x', 8000)) });
                Assert.That(big.Status, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));
            }
            catch (System.Net.Http.HttpRequestException e) when (e.InnerException is System.IO.IOException)
            {
                // A 413 can reach the client as a broken pipe: the server answered before it read the body.
            }
        }
    }
}
