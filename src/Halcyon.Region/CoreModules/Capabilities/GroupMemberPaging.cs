// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// The page of a group's member list that <c>GroupMemberData</c> answers (handoff brief 20 session B item 5, <c>docs/groups.md</c>). The viewer may ask for a page (Firestorm
    /// <c>LLGroupMgr::groupMembersRequestCoro</c>: <c>page_size</c>, <c>page_start</c>, <c>sort_column</c> 1 to 4 for name, donated, online and title, <c>sort_descending</c>; its option
    /// <c>UseGroupMemberPagination</c> is off by default) and a viewer that does not asks for the lot. The answer is bounded either way: a page is at most <see cref="MaxPageSize"/>, and with no page size
    /// a group larger than <see cref="MaxUnpaged"/> is cut there, so no group can be dumped in one answer and no request costs a user-service call for every one of a hundred thousand members. The order is
    /// fixed (owners, then the members with powers, then the rest; the sort inside each; the account id last), so that <c>page_start</c> means the same thing on every request.
    /// </summary>
    public static class GroupMemberPaging
    {
        /// <summary>The most members in one page: ten times what Firestorm asks for (50).</summary>
        public const int MaxPageSize = 1000;

        /// <summary>The most members an answer holds when the request asks for no page.</summary>
        public const int MaxUnpaged = 5000;

        /// <summary>0 for an owner, 1 for a member who holds a power beyond the default Everyone role's (an officer), 2 for the rest.</summary>
        public static int Tier(GroupMembersData member)
        {
            if (member.IsOwner)
                return 0;
            return (member.AgentPowers & ~(ulong)Constants.DefaultEveryonePowers) != 0 ? 1 : 2;
        }

        /// <summary>How many members a request for pages of <paramref name="pageSize"/> is answered with: the page size up to <see cref="MaxPageSize"/>, or <see cref="MaxUnpaged"/> when none is asked.</summary>
        public static int PageLength(int pageSize)
        {
            return pageSize > 0 ? Math.Min(pageSize, MaxPageSize) : MaxUnpaged;
        }

        public static List<GroupMembersData> Page(List<GroupMembersData> members, int pageSize, int pageStart, int sortColumn, bool descending)
        {
            if (members == null || members.Count == 0)
                return new List<GroupMembersData>();

            // The owners come first, then the members who hold a power beyond the Everyone role's, then the rest: a cut never hides the people who matter, and the viewer's eject and role screens find
            // them in the first page. That is the order when nothing is sorted (no column, or the name column, which the region cannot sort) and for an answer that is cut (no page size), where the
            // sort applies inside each tier. A viewer that asks for a sort and a page gets that page of the sorted list: its pages arrive in turn (the cursor), so nobody is hidden. The account id is the
            // last key in every order: the same members in the same order whatever order the rows came in.
            bool sorted = pageSize > 0 && sortColumn >= 2 && sortColumn <= 4;
            IOrderedEnumerable<GroupMembersData> ordered = sorted ? members.OrderBy(m => 0) : members.OrderBy(Tier);
            switch (sortColumn)
            {
                case 2:
                    ordered = descending ? ordered.ThenByDescending(m => m.Contribution) : ordered.ThenBy(m => m.Contribution);
                    break;
                case 3:
                    ordered = descending ? ordered.ThenByDescending(m => m.OnlineStatus).ThenByDescending(m => m.LastLogout) : ordered.ThenBy(m => m.OnlineStatus).ThenBy(m => m.LastLogout);
                    break;
                case 4:
                    ordered = descending ? ordered.ThenByDescending(m => m.Title ?? string.Empty, StringComparer.OrdinalIgnoreCase) : ordered.ThenBy(m => m.Title ?? string.Empty, StringComparer.OrdinalIgnoreCase);
                    break;
                default:
                    // Name (column 1) needs the names, which the viewer looks up itself: the stable order stands, and an unknown column is no error.
                    break;
            }

            IEnumerable<GroupMembersData> inOrder = ordered.ThenBy(m => m.AgentID.Guid);

            int take;
            int skip;
            if (pageSize > 0)
            {
                take = PageLength(pageSize);
                skip = Math.Max(0, pageStart);
            }
            else
            {
                take = MaxUnpaged;
                skip = 0;
            }

            return inOrder.Skip(skip).Take(take).ToList();
        }
    }
}
