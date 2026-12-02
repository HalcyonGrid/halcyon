// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// Where a paging viewer has got to in a group's member list (<c>docs/groups.md</c>, "The member list of a large group"). Firestorm, with <c>UseGroupMemberPagination</c> on, repeats a request with
    /// <b>the same <c>page_start</c></b> while the page it got was full and brought a new member (<c>LLGroupMgr::processCapGroupMembersResponse</c>): a server that answers the page asked for answers page one
    /// for ever. So a repeat of the same request (agent, group, <c>page_start</c>, <c>page_size</c>, sort) within <see cref="Life"/> is answered with the <b>next</b> page, and the end of the list (a page
    /// shorter than asked for) ends the cursor. A request that differs in any of those starts at its own <c>page_start</c>. A request with no <c>page_size</c> leaves nothing here.
    /// <para>The store is bounded: at most <see cref="MaxGroupsPerAgent"/> cursors for an agent (the oldest goes), at most <see cref="MaxEntries"/> in all (the oldest goes), each for
    /// <see cref="Life"/> after the request that made or moved it. Nothing is removed when an agent leaves, and nothing needs to be: an entry that nobody asks for again is swept at the next request
    /// after <see cref="Life"/> (a sweep is made at most every <see cref="SweepInterval"/>).</para>
    /// </summary>
    public sealed class GroupMemberCursors
    {
        public const int MaxGroupsPerAgent = 8;
        public const int MaxEntries = 4096;
        public static readonly TimeSpan Life = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(10);

        private struct Entry
        {
            public int PageStart;
            public int PageSize;
            public int SortColumn;
            public bool Descending;
            public long Next;
            public long Expires;
            public long Made;
        }

        private readonly object m_lock = new object();
        private readonly Dictionary<(UUID Agent, UUID Group), Entry> m_entries = new Dictionary<(UUID, UUID), Entry>();
        private readonly TimeProvider m_time;
        private long m_lastSweep;

        public GroupMemberCursors() : this(TimeProvider.System) { }

        public GroupMemberCursors(TimeProvider time)
        {
            m_time = time;
        }

        /// <summary>How many cursors the store holds (for tests and diagnostics).</summary>
        public int Count { get { lock (m_lock) return m_entries.Count; } }

        private long Ticks(TimeSpan span)
        {
            return (long)(span.TotalSeconds * m_time.TimestampFrequency);
        }

        /// <summary>
        /// The page this request is answered with: the one it asks for, or, when it repeats a request the agent made for this group within <see cref="Life"/>, the one after that. With no page size, as
        /// <see cref="GroupMemberPaging.Page"/> answers it, up to <see cref="GroupMemberPaging.MaxUnpaged"/>.
        /// </summary>
        public List<GroupMembersData> Serve(UUID agent, UUID group, List<GroupMembersData> members, int pageSize, int pageStart, int sortColumn, bool descending)
        {
            if (pageSize <= 0)
                return GroupMemberPaging.Page(members, pageSize, pageStart, sortColumn, descending);

            int take = GroupMemberPaging.PageLength(pageSize);
            int start = Math.Max(0, pageStart);
            long now = m_time.GetTimestamp();

            lock (m_lock)
            {
                Sweep(now);

                if (m_entries.TryGetValue((agent, group), out Entry entry) && entry.Expires > now
                    && entry.PageStart == start && entry.PageSize == pageSize && entry.SortColumn == sortColumn && entry.Descending == descending)
                {
                    start = (int)Math.Min(entry.Next, int.MaxValue);
                }
                else
                {
                    entry = new Entry { PageStart = start, PageSize = pageSize, SortColumn = sortColumn, Descending = descending, Made = now };
                    m_entries.Remove((agent, group));
                }

                entry.Next = (long)start + take;
                entry.Expires = now + Ticks(Life);
                entry.Made = now;

                List<GroupMembersData> page = GroupMemberPaging.Page(members, pageSize, start, sortColumn, descending);
                if (page.Count < take)
                {
                    m_entries.Remove((agent, group));   // the end of the list (or nothing there): the next opening starts at the top
                    return page;
                }

                Store(agent, group, entry, now);
                return page;
            }
        }

        private void Store(UUID agent, UUID group, Entry entry, long now)
        {
            if (!m_entries.ContainsKey((agent, group)))
            {
                // At most MaxGroupsPerAgent for this agent: the oldest goes.
                List<KeyValuePair<(UUID Agent, UUID Group), Entry>> mine = m_entries.Where(p => p.Key.Agent == agent).ToList();
                if (mine.Count >= MaxGroupsPerAgent)
                    m_entries.Remove(mine.MinBy(p => p.Value.Made).Key);

                // At most MaxEntries in all: expired ones first, then the oldest.
                if (m_entries.Count >= MaxEntries)
                {
                    SweepNow(now);
                    while (m_entries.Count >= MaxEntries)
                        m_entries.Remove(m_entries.MinBy(p => p.Value.Made).Key);
                }
            }

            m_entries[(agent, group)] = entry;
        }

        private void Sweep(long now)
        {
            if (m_entries.Count > 0 && now - m_lastSweep >= Ticks(SweepInterval))
                SweepNow(now);
        }

        private void SweepNow(long now)
        {
            m_lastSweep = now;
            foreach ((UUID, UUID) key in m_entries.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToList())
                m_entries.Remove(key);
        }
    }
}
