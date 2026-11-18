using System;
using System.Collections.Generic;
using LibreMetaverse;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// The estates an account owns (<c>estate_settings.EstateOwner</c>) or manages (<c>estate_managers</c>), read from the core
    /// database when the admin API hydrates a login (ADR 0019 point 2). Read fresh each time: a role change must show at the
    /// next login.
    /// </summary>
    public sealed class MySQLEstateRoles
    {
        public const string Owner = "owner";
        public const string Manager = "manager";

        private readonly ConnectionFactory m_connections;

        /// <param name="connect">The core database's connection string.</param>
        public MySQLEstateRoles(string connect)
        {
            m_connections = new ConnectionFactory("MySQL", connect);
        }

        /// <summary>(estate id, role) pairs, owner rows first, at most <paramref name="limit"/>.</summary>
        public IReadOnlyList<(uint EstateId, string Role)> For(UUID user, int limit)
        {
            List<(uint, string)> roles = new List<(uint, string)>();
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?uuid"] = user.ToString() };

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                foreach (Dictionary<string, string> row in conn.QueryWithResults(
                    "SELECT EstateID AS id FROM estate_settings WHERE EstateOwner = ?uuid ORDER BY EstateID LIMIT " + limit, parms))
                {
                    if (uint.TryParse(row["id"], out uint id))
                        roles.Add((id, Owner));
                }

                if (roles.Count < limit)
                {
                    foreach (Dictionary<string, string> row in conn.QueryWithResults(
                        "SELECT DISTINCT EstateId AS id FROM estate_managers WHERE uuid = ?uuid ORDER BY EstateId LIMIT " + (limit - roles.Count), parms))
                    {
                        if (uint.TryParse(row["id"], out uint id))
                            roles.Add((id, Manager));
                    }
                }
            }

            return roles;
        }
    }
}
