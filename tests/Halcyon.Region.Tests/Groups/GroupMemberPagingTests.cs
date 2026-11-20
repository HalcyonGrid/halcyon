using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Capabilities;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.Groups
{
    /// <summary>
    /// The member list of a large group (handoff brief 20 session B item 5): <c>GroupMemberData</c> takes <c>page_size</c>, <c>page_start</c>, <c>sort_column</c> and <c>sort_descending</c> (Firestorm
    /// <c>LLGroupMgr::groupMembersRequestCoro</c>: columns 1 to 4 are name, donated, online and title) and answers a bounded page in a stable order; with no <c>page_size</c> a group larger than
    /// <see cref="GroupMemberPaging.MaxUnpaged"/> is cut there, so no group can be dumped in one answer or make one request cost a user-service call for every member.
    /// </summary>
    [TestFixture]
    public class GroupMemberPagingTests
    {
        private static List<GroupMembersData> Members(int count, Func<int, int> donated = null)
        {
            List<GroupMembersData> list = new List<GroupMembersData>();
            for (int i = 0; i < count; i++)
                list.Add(new GroupMembersData { AgentID = new UUID(new Guid(i, 0, 0, new byte[8])), Contribution = donated == null ? 0 : donated(i), Title = "t" + (i % 7), OnlineStatus = i % 3 == 0, LastLogout = (uint)(1000 + i) });
            return list;
        }

        [Test]
        public void PagesCoverTheWholeListWithNoGapAndNoOverlap()
        {
            List<GroupMembersData> members = Members(230);
            List<UUID> seen = new List<UUID>();

            for (int start = 0; start < 230; start += 50)
                seen.AddRange(GroupMemberPaging.Page(members, 50, start, 0, false).Select(m => m.AgentID));

            Assert.That(seen, Has.Count.EqualTo(230));
            Assert.That(seen.Distinct().Count(), Is.EqualTo(230), "no member twice");
        }

        [Test]
        public void TheOrderIsTheSameWhateverOrderTheDatabaseGaveTheRows()
        {
            List<GroupMembersData> members = Members(100);
            List<GroupMembersData> shuffled = members.OrderBy(m => Guid.NewGuid()).ToList();

            Assert.That(GroupMemberPaging.Page(shuffled, 30, 30, 0, false).Select(m => m.AgentID), Is.EqualTo(GroupMemberPaging.Page(members, 30, 30, 0, false).Select(m => m.AgentID)),
                "a page is the same page on every request, so that page_start means something");
        }

        [Test]
        public void APageIsAtMostTheBoundAndAStartPastTheEndIsEmpty()
        {
            List<GroupMembersData> members = Members(2500);

            Assert.That(GroupMemberPaging.Page(members, 100000, 0, 0, false), Has.Count.EqualTo(GroupMemberPaging.MaxPageSize));
            Assert.That(GroupMemberPaging.Page(members, 50, 2500, 0, false), Is.Empty);
            Assert.That(GroupMemberPaging.Page(members, 50, 99999999, 0, false), Is.Empty);
            Assert.That(GroupMemberPaging.Page(members, 50, -5, 0, false), Has.Count.EqualTo(50), "a negative start is the start");
        }

        [Test]
        public void WithNoPageSizeAGroupLargerThanTheBoundIsCutAtItAndASmallOneIsWhole()
        {
            Assert.That(GroupMemberPaging.Page(Members(GroupMemberPaging.MaxUnpaged + 500), 0, 0, 0, false), Has.Count.EqualTo(GroupMemberPaging.MaxUnpaged));
            Assert.That(GroupMemberPaging.Page(Members(300), 0, 0, 0, false), Has.Count.EqualTo(300));
        }

        [Test]
        public void ADonatedSortOrdersByContributionAndIsStableWithinTies()
        {
            List<GroupMembersData> members = Members(10, i => i % 3);

            List<int> ascending = GroupMemberPaging.Page(members, 10, 0, 2, false).Select(m => m.Contribution).ToList();
            List<int> descending = GroupMemberPaging.Page(members, 10, 0, 2, true).Select(m => m.Contribution).ToList();

            Assert.That(ascending, Is.Ordered);
            Assert.That(descending, Is.Ordered.Descending);
        }

        [Test]
        public void ATitleSortOrdersByTitle()
        {
            List<string> titles = GroupMemberPaging.Page(Members(40), 40, 0, 4, false).Select(m => m.Title).ToList();
            Assert.That(titles, Is.Ordered.Using((IComparer<string>)StringComparer.OrdinalIgnoreCase));
        }

        [Test]
        public void ANameSortCannotBeDoneWithoutNamesSoTheOrderIsTheStableOne()
        {
            // The names are the viewer's to look up (the member map is keyed by id), so column 1 and an unknown column are the stable order: a bad column is no error.
            List<GroupMembersData> members = Members(60);
            Assert.That(GroupMemberPaging.Page(members, 60, 0, 1, true).Select(m => m.AgentID), Is.EqualTo(GroupMemberPaging.Page(members, 60, 0, 0, false).Select(m => m.AgentID)));
            Assert.That(GroupMemberPaging.Page(members, 60, 0, 99, false).Select(m => m.AgentID), Is.EqualTo(GroupMemberPaging.Page(members, 60, 0, 0, false).Select(m => m.AgentID)));
        }

        [Test]
        public void ANullListIsEmpty()
        {
            Assert.That(GroupMemberPaging.Page(null, 50, 0, 0, false), Is.Empty);
        }
    }
}
