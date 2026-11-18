/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using LibreMetaverse;
using Halcyon.Data.SimpleDB;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// Whether an agent is a member of a group, from the group data the regions keep (<c>osgroupmembership</c>, in the core database),
    /// for the rule that a viewer sets an item's group only to a group the agent is in (<see cref="Halcyon.Data.InventoryItemRules"/>).
    /// One parameterised query on the table's primary key (a point lookup: <c>EXPLAIN</c> says <c>const</c>, so no index is needed), and
    /// <b>no cache</b>: a member who leaves is refused by the very next call, on every copy of the service (ADR 0032 point 4: a cache
    /// needs a stated bound; this one's is none). It reads this one table and nothing else, so an account with only <c>SELECT</c> on it
    /// is enough. The group data are the database's truth, not the shared store's.
    /// </summary>
    public sealed class GroupMembership
    {
        /// <summary>The query, with its two parameters; public for the plan test.</summary>
        public const string Query = "SELECT 1 FROM osgroupmembership WHERE GroupID = ?g AND AgentID = ?a";

        private readonly ConnectionFactory m_connections;

        public GroupMembership(string coreConnectionString)
        {
            m_connections = new ConnectionFactory("MySQL", coreConnectionString);
        }

        /// <summary>
        /// True when the agent is a member of the group. The null group is nobody's (no query is made). Throws when the database cannot be
        /// read: the caller must treat that as "cannot tell", never as a yes, and not as a no that it then remembers.
        /// </summary>
        public bool IsMember(UUID agentId, UUID groupId)
        {
            if (groupId == UUID.Zero)
                return false;

            Dictionary<string, object> parms = new Dictionary<string, object>
            {
                ["?g"] = groupId.ToString(),
                ["?a"] = agentId.ToString(),
            };
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults(Query, parms);
                return rows.Count > 0;
            }
        }
    }
}
