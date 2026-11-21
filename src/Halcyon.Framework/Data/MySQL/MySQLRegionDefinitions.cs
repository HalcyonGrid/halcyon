using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MySqlConnector;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// A region definition (<c>region_definitions</c>, core upgrade 8): what a region process needs to start a region, the attributes of the region XML
    /// (<c>sim_UUID</c>, <c>sim_name</c>, <c>internal_ip_port</c>, ...). <see cref="HttpPort"/> is the <c>http_listener_port</c> of the process the definition
    /// belongs to: a process finds its definitions by it, so a second region of one process is another row. <see cref="Enabled"/> false keeps the
    /// region offline across a restart. There is no estate here (estates are the region database's) and no status (enabled is what it would have been for).
    /// </summary>
    public sealed record RegionDefinition(
        Guid Id,
        string Name,
        uint LocationX,
        uint LocationY,
        string InternalAddress,
        int InternalPort,
        string ExternalHost,
        int HttpPort,
        bool AllowAlternatePorts,
        Guid OwnerId,
        int NonphysicalPrimMax,
        int PhysicalPrimMax,
        bool ClampPrimSize,
        int ObjectCapacity,
        int Product,
        int Access,
        string OutsideIp,
        bool Enabled,
        DateTime CreatedUtc,
        DateTime UpdatedUtc);

    /// <summary>What to change in a definition: only the fields that are not null. The id never changes.</summary>
    public sealed record RegionPatch(
        string Name = null,
        uint? LocationX = null,
        uint? LocationY = null,
        string InternalAddress = null,
        int? InternalPort = null,
        string ExternalHost = null,
        int? HttpPort = null,
        bool? AllowAlternatePorts = null,
        Guid? OwnerId = null,
        int? NonphysicalPrimMax = null,
        int? PhysicalPrimMax = null,
        bool? ClampPrimSize = null,
        int? ObjectCapacity = null,
        int? Product = null,
        int? Access = null,
        string OutsideIp = null,
        bool? Enabled = null);

    /// <summary>What a write to the definitions came to. The three <c>*Taken</c> outcomes are the three unique keys; nothing was written for any outcome but <see cref="Done"/>.</summary>
    public enum RegionOutcome
    {
        Done,
        NotFound,
        IdTaken,
        NameTaken,
        LocationTaken,
        EndpointTaken,
    }

    public sealed record RegionWrite(RegionOutcome Outcome, RegionDefinition Region);

    /// <summary>
    /// The admin API's reads and writes of region definitions in the core database (handoff brief 11 stage 2). The unique keys (name, the pair of
    /// coordinates, and the pair of external host and UDP port) are the database's, so two requests at once cannot both pass: the loser gets the
    /// matching <see cref="RegionOutcome"/>. An update writes only the fields given, so two updates of different fields do not undo each other.
    /// Nothing here checks who asks or whether a value is allowed (<see cref="Halcyon.Framework.Communications.RegionDefinitionRules"/> is the route's) and nothing logs a value.
    /// </summary>
    public sealed class MySQLRegionDefinitions
    {
        public const int MaxPage = 200;

        public const int MaxOffset = 100000;

        private const string Columns = "id, name, locX, locY, internalAddress, internalPort, externalHost, httpPort, CAST(allowAlternatePorts AS UNSIGNED) AS allowAlternatePorts, ownerId, "
            + "nonphysicalPrimMax, physicalPrimMax, CAST(clampPrimSize AS UNSIGNED) AS clampPrimSize, objectCapacity, product, access, outsideIp, CAST(enabled AS UNSIGNED) AS enabled, created, updated";

        private readonly ConnectionFactory m_connections;

        /// <param name="connect">The core database's connection string (the schema that holds <c>region_definitions</c>).</param>
        public MySQLRegionDefinitions(string connect)
        {
            m_connections = new ConnectionFactory("MySQL", connect);
        }

        // ---- reads ----

        /// <summary>The definition with this id as the database has it now, or null.</summary>
        public RegionDefinition Find(Guid id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT " + Columns + " FROM region_definitions WHERE id = ?id",
                    new Dictionary<string, object> { ["?id"] = Text(id) });
                return rows.Count == 0 ? null : ToDefinition(rows[0]);
            }
        }

        /// <summary>Whether a definition other than <paramref name="excluding"/> has this name under the column's collation (case, accents, width, canonical equivalence): the exact duplicate the unique key refuses as <c>name_taken</c>.</summary>
        public bool NameExists(string name, Guid? excluding)
        {
            if (Halcyon.Data.MySQL.IdentifierText.HasUnpairedSurrogate(name))
                return false;

            Dictionary<string, object> parms = new Dictionary<string, object> { ["?name"] = name };
            string other = String.Empty;
            if (excluding != null)
            {
                parms["?self"] = Text(excluding.Value);
                other = " AND id <> ?self";
            }

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT id FROM region_definitions WHERE name = ?name" + other + " LIMIT 1", parms).Count > 0;
            }
        }

        /// <summary>Definitions whose name begins with <paramref name="namePrefix"/> (or all), <paramref name="take"/> from <paramref name="skip"/>, by name.</summary>
        public IReadOnlyList<RegionDefinition> Search(string namePrefix, int skip, int take)
        {
            Dictionary<string, object> parms = new Dictionary<string, object>();
            string where = String.Empty;
            if (!String.IsNullOrEmpty(namePrefix))
            {
                parms["?name"] = namePrefix.Replace("|", "||").Replace("%", "|%").Replace("_", "|_") + "%";
                where = " WHERE name LIKE ?name ESCAPE '|'";
            }

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT " + Columns + " FROM region_definitions" + where + " ORDER BY name, id LIMIT " + Math.Max(0, skip) + ", " + Math.Max(0, take), parms)
                    .Select(ToDefinition).ToList();
            }
        }

        /// <summary>
        /// The definitions of the process whose HTTP listener is on <paramref name="httpPort"/> (on <paramref name="externalHost"/> when given: the same port number
        /// may be in use on another host), disabled ones included, by location. Empty when nothing is defined for the port.
        /// </summary>
        public IReadOnlyList<RegionDefinition> ByHttpPort(int httpPort, string externalHost)
        {
            Dictionary<string, object> parms = new Dictionary<string, object> { ["?port"] = (long)httpPort };
            string where = "httpPort = ?port";
            if (!String.IsNullOrEmpty(externalHost))
            {
                parms["?host"] = externalHost;
                where += " AND externalHost = ?host";
            }

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryWithResults("SELECT " + Columns + " FROM region_definitions WHERE " + where + " ORDER BY locX, locY, id", parms).Select(ToDefinition).ToList();
            }
        }

        // ---- writes ----

        /// <summary>Writes a new definition (its id, <c>created</c> and <c>updated</c> as given or now).</summary>
        public RegionWrite Create(RegionDefinition region)
        {
            if (region == null)
                throw new ArgumentNullException(nameof(region));

            Dictionary<string, object> parms = new Dictionary<string, object>
            {
                ["?id"] = Text(region.Id),
                ["?name"] = region.Name,
                ["?locX"] = (long)region.LocationX,
                ["?locY"] = (long)region.LocationY,
                ["?addr"] = region.InternalAddress,
                ["?iport"] = (long)region.InternalPort,
                ["?host"] = region.ExternalHost,
                ["?hport"] = (long)region.HttpPort,
                ["?alt"] = region.AllowAlternatePorts ? 1 : 0,
                ["?owner"] = Text(region.OwnerId),
                ["?nonphys"] = (long)region.NonphysicalPrimMax,
                ["?phys"] = (long)region.PhysicalPrimMax,
                ["?clamp"] = region.ClampPrimSize ? 1 : 0,
                ["?cap"] = (long)region.ObjectCapacity,
                ["?product"] = (long)region.Product,
                ["?access"] = (long)region.Access,
                ["?outside"] = region.OutsideIp ?? String.Empty,
                ["?enabled"] = region.Enabled ? 1 : 0,
            };

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        conn.QueryNoResults(
                            "INSERT INTO region_definitions (id, name, locX, locY, internalAddress, internalPort, externalHost, httpPort, allowAlternatePorts, ownerId, nonphysicalPrimMax, "
                            + "physicalPrimMax, clampPrimSize, objectCapacity, product, access, outsideIp, enabled, created, updated) VALUES (?id, ?name, ?locX, ?locY, ?addr, ?iport, ?host, ?hport, "
                            + "?alt, ?owner, ?nonphys, ?phys, ?clamp, ?cap, ?product, ?access, ?outside, ?enabled, UTC_TIMESTAMP(), UTC_TIMESTAMP())", parms);
                        break;
                    }
                    catch (MySqlException e) when (e.Number == DuplicateKeyError)
                    {
                        RegionOutcome? taken = WhichKey(conn, e, region, null);
                        if (taken != null)
                            return new RegionWrite(taken.Value, null);
                        if (attempt >= 2)
                            throw;   // a duplicate-key error that names no key we know and finds no row: not ours to guess
                    }
                }
            }

            return new RegionWrite(RegionOutcome.Done, Find(region.Id));
        }

        /// <summary>Changes the fields of <paramref name="patch"/> that are not null, and <c>updated</c>. <see cref="RegionOutcome.NotFound"/> when there is no such definition.</summary>
        public RegionWrite Update(Guid id, RegionPatch patch)
        {
            if (patch == null)
                throw new ArgumentNullException(nameof(patch));

            Dictionary<string, object> parms = new Dictionary<string, object> { ["?id"] = Text(id) };
            List<string> set = new List<string> { "updated = UTC_TIMESTAMP()" };
            void Add(string column, string parameter, object value)
            {
                set.Add(column + " = " + parameter);
                parms[parameter] = value;
            }

            if (patch.Name != null) Add("name", "?name", patch.Name);
            if (patch.LocationX != null) Add("locX", "?locX", (long)patch.LocationX.Value);
            if (patch.LocationY != null) Add("locY", "?locY", (long)patch.LocationY.Value);
            if (patch.InternalAddress != null) Add("internalAddress", "?addr", patch.InternalAddress);
            if (patch.InternalPort != null) Add("internalPort", "?iport", (long)patch.InternalPort.Value);
            if (patch.ExternalHost != null) Add("externalHost", "?host", patch.ExternalHost);
            if (patch.HttpPort != null) Add("httpPort", "?hport", (long)patch.HttpPort.Value);
            if (patch.AllowAlternatePorts != null) Add("allowAlternatePorts", "?alt", patch.AllowAlternatePorts.Value ? 1 : 0);
            if (patch.OwnerId != null) Add("ownerId", "?owner", Text(patch.OwnerId.Value));
            if (patch.NonphysicalPrimMax != null) Add("nonphysicalPrimMax", "?nonphys", (long)patch.NonphysicalPrimMax.Value);
            if (patch.PhysicalPrimMax != null) Add("physicalPrimMax", "?phys", (long)patch.PhysicalPrimMax.Value);
            if (patch.ClampPrimSize != null) Add("clampPrimSize", "?clamp", patch.ClampPrimSize.Value ? 1 : 0);
            if (patch.ObjectCapacity != null) Add("objectCapacity", "?cap", (long)patch.ObjectCapacity.Value);
            if (patch.Product != null) Add("product", "?product", (long)patch.Product.Value);
            if (patch.Access != null) Add("access", "?access", (long)patch.Access.Value);
            if (patch.OutsideIp != null) Add("outsideIp", "?outside", patch.OutsideIp);
            if (patch.Enabled != null) Add("enabled", "?enabled", patch.Enabled.Value ? 1 : 0);

            using (ISimpleDB conn = m_connections.GetConnection())
            {
                int matched;
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        matched = conn.QueryNoResults("UPDATE region_definitions SET " + String.Join(", ", set) + " WHERE id = ?id", parms);
                        break;
                    }
                    catch (MySqlException e) when (e.Number == DuplicateKeyError)
                    {
                        RegionDefinition current = Find(id);
                        if (current == null)
                            return new RegionWrite(RegionOutcome.NotFound, null);

                        RegionOutcome? taken = WhichKey(conn, e, Apply(current, patch), id);
                        if (taken != null)
                            return new RegionWrite(taken.Value, null);
                        if (attempt >= 2)
                            throw;
                    }
                }

                if (matched == 0)
                    return new RegionWrite(RegionOutcome.NotFound, null);
            }

            RegionDefinition now = Find(id);
            return now == null ? new RegionWrite(RegionOutcome.NotFound, null) : new RegionWrite(RegionOutcome.Done, now);
        }

        /// <summary>Deletes the definition (only the row: a running region, its content and the grid's own record of it are untouched). False when there was none.</summary>
        public bool Delete(Guid id)
        {
            using (ISimpleDB conn = m_connections.GetConnection())
            {
                return conn.QueryNoResults("DELETE FROM region_definitions WHERE id = ?id", new Dictionary<string, object> { ["?id"] = Text(id) }) > 0;
            }
        }

        // ---- helpers ----

        /// <summary>MySQL's error number for a duplicate entry in a unique key.</summary>
        public const int DuplicateKeyError = 1062;

        /// <summary>
        /// Reads which unique key a duplicate-key error names from its message. The default is <see cref="Taken"/>; a message in another language, or from a server that words it
        /// otherwise, is not understood by it, and <see cref="Diagnose"/> then asks the table. A test sets this to a parser that understands nothing, to run that path.
        /// </summary>
        public Func<int, string, RegionOutcome?> DuplicateKeyParser { get; set; } = Taken;

        private RegionOutcome? WhichKey(ISimpleDB conn, MySqlException e, RegionDefinition effective, Guid? excluding)
        {
            return DuplicateKeyParser(e.Number, e.Message) ?? Diagnose(conn, effective, excluding);
        }

        /// <summary>
        /// Which unique key a definition with these values would hit, found by asking the table: the id (when <paramref name="excluding"/> is null: a create), then the name, the
        /// location pair and the pair of external host and UDP port, each ignoring <paramref name="excluding"/>'s own row. Null when none is held now (the other row went away between the
        /// write and this question). Used when the error's message cannot be read; it names the same outcomes as <see cref="Taken"/>.
        /// </summary>
        public static RegionOutcome? Diagnose(ISimpleDB conn, RegionDefinition values, Guid? excluding)
        {
            string other = excluding == null ? String.Empty : " AND id <> ?self";
            Dictionary<string, object> Parms()
            {
                Dictionary<string, object> parms = new Dictionary<string, object>
                {
                    ["?id"] = Text(values.Id), ["?name"] = values.Name, ["?locX"] = (long)values.LocationX, ["?locY"] = (long)values.LocationY,
                    ["?host"] = values.ExternalHost, ["?iport"] = (long)values.InternalPort,
                };
                if (excluding != null)
                    parms["?self"] = Text(excluding.Value);
                return parms;
            }

            bool Exists(string where)
            {
                return conn.QueryWithResults("SELECT id FROM region_definitions WHERE " + where + other + " LIMIT 1", Parms()).Count > 0;
            }

            if (excluding == null && Exists("id = ?id"))
                return RegionOutcome.IdTaken;
            if (Exists("name = ?name"))
                return RegionOutcome.NameTaken;
            if (Exists("locX = ?locX AND locY = ?locY"))
                return RegionOutcome.LocationTaken;
            if (Exists("externalHost = ?host AND internalPort = ?iport"))
                return RegionOutcome.EndpointTaken;
            return null;
        }

        /// <summary>The definition as it would be after the patch (for <see cref="Diagnose"/>).</summary>
        private static RegionDefinition Apply(RegionDefinition current, RegionPatch patch)
        {
            return current with
            {
                Name = patch.Name ?? current.Name,
                LocationX = patch.LocationX ?? current.LocationX,
                LocationY = patch.LocationY ?? current.LocationY,
                InternalPort = patch.InternalPort ?? current.InternalPort,
                ExternalHost = patch.ExternalHost ?? current.ExternalHost,
            };
        }

        /// <summary>Which unique key a duplicate-key error (1062) names, or null for any other error or a message this cannot read. The key is read from the part of the message after the value, which may itself hold any text.</summary>
        public static RegionOutcome? Taken(int errorNumber, string message)
        {
            if (errorNumber != DuplicateKeyError)
                return null;

            const string marker = " for key '";
            int at = (message ?? String.Empty).LastIndexOf(marker, StringComparison.Ordinal);
            string key = at < 0 ? String.Empty : message.Substring(at + marker.Length).TrimEnd('\'');
            int dot = key.LastIndexOf('.');
            if (dot >= 0)
                key = key.Substring(dot + 1);

            switch (key)
            {
                case "PRIMARY": return RegionOutcome.IdTaken;
                case "UQ_name": return RegionOutcome.NameTaken;
                case "UQ_location": return RegionOutcome.LocationTaken;
                case "UQ_endpoint": return RegionOutcome.EndpointTaken;
                default: return null;
            }
        }

        private static string Text(Guid id)
        {
            return id.ToString("D");
        }

        private static RegionDefinition ToDefinition(Dictionary<string, string> row)
        {
            int Int(string column)
            {
                return int.Parse(row[column], CultureInfo.InvariantCulture);
            }

            bool Flag(string column)
            {
                return row[column] == "1";
            }

            return new RegionDefinition(
                Guid.Parse(row["id"]),
                row["name"],
                uint.Parse(row["locX"], CultureInfo.InvariantCulture),
                uint.Parse(row["locY"], CultureInfo.InvariantCulture),
                row["internalAddress"],
                Int("internalPort"),
                row["externalHost"],
                Int("httpPort"),
                Flag("allowAlternatePorts"),
                Guid.Parse(row["ownerId"]),
                Int("nonphysicalPrimMax"),
                Int("physicalPrimMax"),
                Flag("clampPrimSize"),
                Int("objectCapacity"),
                Int("product"),
                Int("access"),
                row["outsideIp"] ?? String.Empty,
                Flag("enabled"),
                MySQLAdminAccess.ParseTime(row["created"]),
                MySQLAdminAccess.ParseTime(row["updated"]));
        }
    }
}
