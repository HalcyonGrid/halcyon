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
using System.Data;
using LibreMetaverse;
using OpenSim.Data.SimpleDB;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// Which of an agent's items are worn, from the attachment list the region stores (<c>avatarattachments</c>, in the core
    /// database), for the rule that a worn item's permissions do not change (ADR inventory/0002 point 3). The region saves
    /// the list about three seconds after each attach and detach, so the answer can lag by that much; the ADR accepts that.
    /// </summary>
    public sealed class WornAttachments
    {
        private readonly ConnectionFactory m_connections;

        public WornAttachments(string coreConnectionString)
        {
            m_connections = new ConnectionFactory("MySQL", coreConnectionString);
        }

        /// <summary>The item IDs the agent's stored attachment list names. Throws when the database cannot be read.</summary>
        public ICollection<UUID> WornItems(UUID agentId)
        {
            HashSet<UUID> items = new HashSet<UUID>();
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?uuid"] = agentId.ToString() };
            using (ISimpleDB conn = m_connections.GetConnection())
            using (IDataReader reader = conn.QueryAndUseReader("SELECT item FROM avatarattachments WHERE UUID = ?uuid", parms))
            {
                while (reader.Read())
                {
                    UUID item;
                    if (UUID.TryParse(Convert.ToString(reader["item"]), out item))
                        items.Add(item);
                }
            }
            return items;
        }
    }
}
