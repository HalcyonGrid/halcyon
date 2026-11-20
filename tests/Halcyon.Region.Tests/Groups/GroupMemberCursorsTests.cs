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
    /// A group of more than a page through <c>GroupMemberData</c> (review of brief 20 session B, finding 4). Firestorm, with <c>UseGroupMemberPagination</c> on, repeats its request with <b>the same
    /// <c>page_start</c></b> while the page it got was full and brought a new member (<c>LLGroupMgr::processCapGroupMembersResponse</c>), which only converges if the server remembers where the last page
    /// ended: a repeat of the same request within <see cref="GroupMemberCursors.Life"/> is answered with the next page. The order puts the owners first, then the members who hold a power beyond the
    /// Everyone role's, then the rest, so that a cut never hides the people who matter.
    /// </summary>
    [TestFixture]
    public class GroupMemberCursorsTests
    {
        private sealed class FakeTime : TimeProvider
        {
            private long m_ticks;
            public override long TimestampFrequency { get { return 1000; } }
            public override long GetTimestamp() { return m_ticks; }
            public void Advance(TimeSpan by) { m_ticks += (long)(by.TotalSeconds * 1000); }
        }

        private static readonly ulong Everyone = (ulong)Constants.DefaultEveryonePowers;
        private const ulong Officer = (ulong)GroupPowers.Invite | (ulong)GroupPowers.Eject;

        /// <summary>A group of <paramref name="count"/> members in an order the database might give (shuffled), with 3 owners and 10 officers among them.</summary>
        private static List<GroupMembersData> Group(int count, int seed = 7)
        {
            List<GroupMembersData> list = new List<GroupMembersData>();
            for (int i = 0; i < count; i++)
                list.Add(new GroupMembersData
                {
                    AgentID = new UUID(new Guid(i + 1, 0, 0, new byte[8])),
                    AgentPowers = i % 1000 == 3 ? Everyone | Officer : Everyone,
                    IsOwner = i == 11 || i == 5000 || i == count - 1,
                    Title = "t",
                });
            Random random = new Random(seed);
            return list.OrderBy(_ => random.Next()).ToList();
        }

        private static List<UUID> ViewerPaging(GroupMemberCursors cursors, UUID agent, UUID group, List<GroupMembersData> members, int pageSize, out int requests, int start = 0)
        {
            // What Firestorm does: the same request again while the page was full and brought a new member.
            List<UUID> seen = new List<UUID>();
            HashSet<UUID> known = new HashSet<UUID>();
            requests = 0;
            while (requests < 1000)
            {
                requests++;
                List<GroupMembersData> page = cursors.Serve(agent, group, members, pageSize, start, 0, false);
                int before = known.Count;
                foreach (GroupMembersData m in page)
                {
                    seen.Add(m.AgentID);
                    known.Add(m.AgentID);
                }

                if (!(page.Count >= pageSize && known.Count > before))
                    break;
            }

            return seen;
        }

        [Test]
        public void ARepeatOfTheSameRequestIsTheNextPageSoAViewerThatRepeatsItselfConvergesOnAGroupOfTwelveThousand()
        {
            List<GroupMembersData> members = Group(12000);
            GroupMemberCursors cursors = new GroupMemberCursors(new FakeTime());

            List<UUID> seen = ViewerPaging(cursors, UUID.Random(), UUID.Random(), members, 50, out int requests);

            Assert.That(seen, Has.Count.EqualTo(12000), "every member arrived");
            Assert.That(seen.Distinct().Count(), Is.EqualTo(12000), "none twice");
            Assert.That(requests, Is.EqualTo(241), "twelve thousand in pages of fifty, and the one that came back empty");
            Assert.That(cursors.Count, Is.EqualTo(0), "the end of the list ends the cursor");
        }

        [Test]
        public void TheOwnersAndThenTheMembersWithPowersComeFirstSoTheFirstPageHasThePeopleWhoMatter()
        {
            List<GroupMembersData> members = Group(12000);
            GroupMemberCursors cursors = new GroupMemberCursors(new FakeTime());

            List<GroupMembersData> first = cursors.Serve(UUID.Random(), UUID.Random(), members, 50, 0, 0, false);

            Assert.That(first.Take(3).All(m => m.IsOwner), Is.True, "the three owners lead");
            Assert.That(first.Skip(3).Take(12).All(m => !m.IsOwner && (m.AgentPowers & ~Everyone) != 0), Is.True, "then the twelve with a power beyond the Everyone role's");
            Assert.That(first.Skip(15).All(m => !m.IsOwner && (m.AgentPowers & ~Everyone) == 0), Is.True, "and then the rest");
            Assert.That(first.Skip(15).Select(m => m.AgentID.Guid), Is.Ordered, "the rest by account id");
        }

        [Test]
        public void ASortTheViewerAsksForOrdersTheWholeListAndTheOwnersLeadOnlyWhereNothingIsSorted()
        {
            // The viewer that asks for a sort and a page gets that page of the sorted list (the owners are wherever the sort puts them: every page arrives); with no sort the owners lead,
            // and with no page size the owners lead whatever the sort, because that answer is cut.
            List<GroupMembersData> members = Group(300);
            for (int i = 0; i < members.Count; i++)
            {
                GroupMembersData m = members[i];
                m.Contribution = m.IsOwner ? 0 : 1 + (int)(m.AgentID.Guid.ToByteArray()[0] % 50);
                members[i] = m;
            }

            List<GroupMembersData> sorted = GroupMemberPaging.Page(members, 300, 0, 2, true);
            Assert.That(sorted.Select(m => m.Contribution), Is.Ordered.Descending, "a page of the sorted list: by what they donated, the most first");
            Assert.That(sorted.Take(2).Any(m => m.IsOwner), Is.False, "the owners donated nothing: they are not first");

            List<GroupMembersData> unpaged = GroupMemberPaging.Page(members, 0, 0, 2, true);
            Assert.That(unpaged.Take(2).All(m => m.IsOwner), Is.True, "an answer that is cut keeps the owners inside the cut, whatever the sort");
        }

        [Test]
        public void ANoPageSizeRequestIsCutAtTheBoundWithTheOwnersAndOfficersInsideItAndLeavesNoCursor()
        {
            List<GroupMembersData> members = Group(12000);
            GroupMemberCursors cursors = new GroupMemberCursors(new FakeTime());

            List<GroupMembersData> answer = cursors.Serve(UUID.Random(), UUID.Random(), members, 0, 0, 0, false);

            Assert.That(answer, Has.Count.EqualTo(GroupMemberPaging.MaxUnpaged));
            Assert.That(answer.Count(m => m.IsOwner), Is.EqualTo(3), "the cut hides no owner");
            Assert.That(answer.Count(m => !m.IsOwner && (m.AgentPowers & ~Everyone) != 0), Is.EqualTo(members.Count(m => !m.IsOwner && (m.AgentPowers & ~Everyone) != 0)), "and no officer");
            Assert.That(cursors.Count, Is.EqualTo(0), "an unpaged request is answered as ever: nothing is remembered");
            Assert.That(cursors.Serve(UUID.Random(), UUID.Random(), members, 0, 0, 0, false).Select(m => m.AgentID), Is.EqualTo(answer.Select(m => m.AgentID)), "and again the same");
        }

        [Test]
        public void ADifferentPageStartPageSizeOrSortIsAFreshRequestNotAContinuation()
        {
            List<GroupMembersData> members = Group(500);
            GroupMemberCursors cursors = new GroupMemberCursors(new FakeTime());
            UUID agent = UUID.Random(), group = UUID.Random();

            List<UUID> zero = cursors.Serve(agent, group, members, 50, 0, 0, false).Select(m => m.AgentID).ToList();
            List<UUID> one = cursors.Serve(agent, group, members, 50, 0, 0, false).Select(m => m.AgentID).ToList();
            Assert.That(one, Is.Not.EqualTo(zero), "the repeat is the next page");
            Assert.That(one, Is.EqualTo(GroupMemberPaging.Page(members, 50, 50, 0, false).Select(m => m.AgentID)));

            Assert.That(cursors.Serve(agent, group, members, 50, 200, 0, false).Select(m => m.AgentID), Is.EqualTo(GroupMemberPaging.Page(members, 50, 200, 0, false).Select(m => m.AgentID)), "another page_start starts there");
            Assert.That(cursors.Serve(agent, group, members, 20, 200, 0, false).Select(m => m.AgentID), Is.EqualTo(GroupMemberPaging.Page(members, 20, 200, 0, false).Select(m => m.AgentID)), "another page_size starts at its page_start");
            Assert.That(cursors.Serve(agent, group, members, 20, 200, 2, true).Select(m => m.AgentID), Is.EqualTo(GroupMemberPaging.Page(members, 20, 200, 2, true).Select(m => m.AgentID)), "another sort too");
            Assert.That(cursors.Serve(agent, group, members, 20, 200, 2, true).Select(m => m.AgentID), Is.EqualTo(GroupMemberPaging.Page(members, 20, 220, 2, true).Select(m => m.AgentID)), "and the repeat of it continues");
        }

        [Test]
        public void ACursorIsAnAgentsAndAGroupsAndNobodyElsesRepeatContinuesIt()
        {
            List<GroupMembersData> members = Group(500);
            GroupMemberCursors cursors = new GroupMemberCursors(new FakeTime());
            UUID agent = UUID.Random(), group = UUID.Random();
            cursors.Serve(agent, group, members, 50, 0, 0, false);

            List<UUID> otherAgent = cursors.Serve(UUID.Random(), group, members, 50, 0, 0, false).Select(m => m.AgentID).ToList();
            List<UUID> otherGroup = cursors.Serve(agent, UUID.Random(), members, 50, 0, 0, false).Select(m => m.AgentID).ToList();

            List<UUID> first = GroupMemberPaging.Page(members, 50, 0, 0, false).Select(m => m.AgentID).ToList();
            Assert.That(otherAgent, Is.EqualTo(first), "another agent's first request is the first page");
            Assert.That(otherGroup, Is.EqualTo(first), "so is the same agent's first request of another group");
        }

        [Test]
        public void ACursorExpiresAfterSixtySecondsAndTheRepeatIsTheFirstPageAgain()
        {
            List<GroupMembersData> members = Group(500);
            FakeTime time = new FakeTime();
            GroupMemberCursors cursors = new GroupMemberCursors(time);
            UUID agent = UUID.Random(), group = UUID.Random();
            List<UUID> first = cursors.Serve(agent, group, members, 50, 0, 0, false).Select(m => m.AgentID).ToList();

            time.Advance(TimeSpan.FromSeconds(59));
            Assert.That(cursors.Serve(agent, group, members, 50, 0, 0, false).Select(m => m.AgentID), Is.Not.EqualTo(first), "at 59 seconds it still continues (and renews)");
            time.Advance(TimeSpan.FromSeconds(61));
            Assert.That(cursors.Serve(agent, group, members, 50, 0, 0, false).Select(m => m.AgentID), Is.EqualTo(first), "at 61 seconds after the last request it is a fresh request");
        }

        [Test]
        public void AnAgentHoldsAtMostEightCursorsAndTheOldestGoesFirst()
        {
            List<GroupMembersData> members = Group(500);
            FakeTime time = new FakeTime();
            GroupMemberCursors cursors = new GroupMemberCursors(time);
            UUID agent = UUID.Random();
            UUID[] groups = Enumerable.Range(0, 9).Select(_ => UUID.Random()).ToArray();

            foreach (UUID group in groups)
            {
                cursors.Serve(agent, group, members, 50, 0, 0, false);
                time.Advance(TimeSpan.FromSeconds(1));
            }

            Assert.That(cursors.Count, Is.EqualTo(GroupMemberCursors.MaxGroupsPerAgent));
            List<UUID> first = GroupMemberPaging.Page(members, 50, 0, 0, false).Select(m => m.AgentID).ToList();
            Assert.That(cursors.Serve(agent, groups[0], members, 50, 0, 0, false).Select(m => m.AgentID), Is.EqualTo(first), "the first group's cursor was the oldest and is gone");
            Assert.That(cursors.Serve(agent, groups[8], members, 50, 0, 0, false).Select(m => m.AgentID), Is.Not.EqualTo(first), "the newest is kept");
        }

        [Test]
        public void TheStoreIsBoundedInTotalAndForgetsAgentsWhoLeftWhenTheirCursorsExpire()
        {
            List<GroupMembersData> members = Group(200);
            FakeTime time = new FakeTime();
            GroupMemberCursors cursors = new GroupMemberCursors(time);
            UUID group = UUID.Random();

            for (int i = 0; i < GroupMemberCursors.MaxEntries + 500; i++)
            {
                cursors.Serve(UUID.Random(), group, members, 50, 0, 0, false);
                if (i % 10 == 0)
                    time.Advance(TimeSpan.FromMilliseconds(5));
            }
            Assert.That(cursors.Count, Is.LessThanOrEqualTo(GroupMemberCursors.MaxEntries), "a crowd of agents cannot grow the store past its bound");

            // They all leave: nobody asks again, and the next request from anyone sweeps what expired.
            time.Advance(TimeSpan.FromSeconds(70));
            time.Advance(AgentSweep);
            cursors.Serve(UUID.Random(), group, members, 50, 0, 0, false);
            Assert.That(cursors.Count, Is.EqualTo(1), "no leak: only the new request's cursor is left");
        }

        private static readonly TimeSpan AgentSweep = TimeSpan.FromSeconds(11);

        [Test]
        public void AShortPageAndAnEmptyPageEndTheCursorSoTheNextOpeningStartsAtTheTop()
        {
            List<GroupMembersData> members = Group(120);
            GroupMemberCursors cursors = new GroupMemberCursors(new FakeTime());
            UUID agent = UUID.Random(), group = UUID.Random();

            Assert.That(cursors.Serve(agent, group, members, 50, 0, 0, false), Has.Count.EqualTo(50));
            Assert.That(cursors.Serve(agent, group, members, 50, 0, 0, false), Has.Count.EqualTo(50));
            Assert.That(cursors.Serve(agent, group, members, 50, 0, 0, false), Has.Count.EqualTo(20), "the short page");
            Assert.That(cursors.Count, Is.EqualTo(0));
            Assert.That(cursors.Serve(agent, group, members, 50, 0, 0, false).Select(m => m.AgentID), Is.EqualTo(GroupMemberPaging.Page(members, 50, 0, 0, false).Select(m => m.AgentID)), "the top again");
        }

        [Test]
        public void ThePageSizeIsTheBoundNotTheRequestAndNegativeValuesAreNoCrash()
        {
            List<GroupMembersData> members = Group(2500);
            GroupMemberCursors cursors = new GroupMemberCursors(new FakeTime());
            UUID agent = UUID.Random(), group = UUID.Random();

            Assert.That(cursors.Serve(agent, group, members, 100000, 0, 0, false), Has.Count.EqualTo(GroupMemberPaging.MaxPageSize));
            Assert.That(cursors.Serve(agent, group, members, 50, -7, 0, false), Has.Count.EqualTo(50));
            Assert.That(cursors.Serve(agent, group, null, 50, 0, 0, false), Is.Empty);
        }
    }
}
