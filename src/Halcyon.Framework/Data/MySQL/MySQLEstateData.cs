/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using log4net;
using MySqlConnector;
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Data.MySQL
{
    /// <summary>One estate in a list: its id, its name, its owner and how many regions the map puts in it.</summary>
    public sealed record EstateSummary(uint Id, string Name, Guid Owner, int Regions);

    /// <summary>An estate as the admin API shows it: owner, managers and the regions the map puts in it. Never the estate's other settings.</summary>
    public sealed record EstateDetail(uint Id, string Name, Guid Owner, IReadOnlyList<Guid> Managers, IReadOnlyList<Guid> Regions);

    /// <summary>What assigning a region to an estate came to: whether the estate exists, and the estate the region was in before (null when it had none).</summary>
    public sealed record EstateAssignment(bool EstateFound, uint? Previous);

    public class MySQLEstateStore : IEstateDataStore
    {
        /// <summary>The most regions an estate's detail lists, and the most managers an estate may have through the admin API.</summary>
        public const int MaxListed = 5000;
        public const int MaxManagers = 100;
        public const int MaxPage = 200;

        private static readonly ILog m_log =
            LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private string m_connectionString;

        private FieldInfo[] m_Fields;
        private Dictionary<string, FieldInfo> m_FieldMap =
                new Dictionary<string, FieldInfo>();

        private MySqlConnection GetConnection()
        {
            var conn = new MySqlConnection(m_connectionString);
            conn.Open();

            return conn;
        }

        public void Initialize(string connectionString)
        {
            m_connectionString = connectionString;

            Type t = typeof(EstateSettings);
            m_Fields = t.GetFields(BindingFlags.NonPublic |
                                   BindingFlags.Instance |
                                   BindingFlags.DeclaredOnly);

            foreach (FieldInfo f in m_Fields)
            {
                if (f.Name.Substring(0, 2) == "m_")
                    m_FieldMap[f.Name.Substring(2)] = f;
            }
        }

        private string[] FieldList
        {
            get { return new List<string>(m_FieldMap.Keys).ToArray(); }
        }

        /// <summary>The columns of <c>estate_settings</c> the store reads and writes: the fields of <see cref="EstateSettings"/>, by name.</summary>
        internal IReadOnlyList<string> Columns
        {
            get { return FieldList; }
        }

        /// <summary>
        /// What this store last read or wrote for each settings object it handed out. Every region of an estate holds its own copy, read at its
        /// start and again when another region tells it the estate changed. A save wrote the whole copy (a REPLACE of the row, and each list
        /// deleted and inserted again), so a region whose copy was older undid what another region, or the admin API, had stored since: an
        /// estate owner the admin API changed came back at the next ban. A save now writes only the columns this copy changed since it was
        /// read, and adds and removes only the list entries it added and removed.
        /// </summary>
        private sealed class Stored
        {
            public readonly Dictionary<string, string> Fields = new Dictionary<string, string>();
            public readonly Dictionary<string, HashSet<UUID>> Lists = new Dictionary<string, HashSet<UUID>>();
        }

        private readonly ConditionalWeakTable<EstateSettings, Stored> m_stored = new ConditionalWeakTable<EstateSettings, Stored>();

        /// <summary>A column's value as the store writes it.</summary>
        private string ColumnValue(EstateSettings es, string name)
        {
            object value = m_FieldMap[name].GetValue(es);
            if (value is bool b)
                return b ? "1" : "0";
            return value.ToString();
        }

        private void RememberFields(EstateSettings es)
        {
            Stored stored = m_stored.GetValue(es, _ => new Stored());
            lock (stored)
            {
                foreach (string name in FieldList)
                    stored.Fields[name] = ColumnValue(es, name);
            }
        }

        private void RememberList(EstateSettings es, string table, IEnumerable<UUID> entries)
        {
            Stored stored = m_stored.GetValue(es, _ => new Stored());
            lock (stored)
                stored.Lists[table] = new HashSet<UUID>(entries);
        }

        private EstateSettings LoadEstateSettingsOnly(uint estateID)
        {
            EstateSettings es = new EstateSettings();
            es.OnSave += StoreEstateSettings;

            string sql = "select estate_settings." + String.Join(",estate_settings.", FieldList) + " from estate_settings where estate_settings.EstateID = ?EstateID";

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {

                    cmd.CommandText = sql;
                    cmd.Parameters.AddValue("?EstateID", estateID.ToString());

                    IDataReader r = cmd.ExecuteReader();

                    if (!r.Read())
                    {
                        r.Close();
                        return null;
                    }

                    foreach (string name in FieldList)
                    {
                        if (m_FieldMap[name].GetValue(es) is bool)
                        {
                            int v = Convert.ToInt32(r[name]);
                            if (v != 0)
                                m_FieldMap[name].SetValue(es, true);
                            else
                                m_FieldMap[name].SetValue(es, false);
                        }
                        else if (m_FieldMap[name].GetValue(es) is UUID)
                        {
                            UUID uuid = UUID.Zero;

                            UUID.TryParse(r[name].ToString(), out uuid);
                            m_FieldMap[name].SetValue(es, uuid);
                        }
                        else
                        {
                            m_FieldMap[name].SetValue(es, r[name]);
                        }
                    }
                    r.Close();
                    RememberFields(es);
                    return es;
                }
            }
        }

        private EstateSettings NewEstateSettings(uint estateID, string regionName, UUID masterAvatarID)
        {
            // 0 will be treated as "create estate settings with a new ID"

            EstateSettings es = new EstateSettings();
            es.OnSave += StoreEstateSettings;

            List<string> names = new List<string>(FieldList);

            using (MySqlConnection conn = GetConnection())
            {
                es.EstateName = regionName;
                if (estateID == 0)
                {
                    names.Remove("EstateID");   // generate one
                }
                else
                {
                    es.EstateID = estateID;     // use this one
                    es.ParentEstateID = estateID;   // default is same
                }

                // The EstateOwner is not filled in yet. It needs to be.
                es.EstateOwner = masterAvatarID;

                string sql = "insert into estate_settings (" + String.Join(",", names.ToArray()) + ") values ( ?" + String.Join(", ?", names.ToArray()) + ")";

                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    cmd.Parameters.Clear();

                    foreach (string name in FieldList)
                    {
                        if (m_FieldMap[name].GetValue(es) is bool)
                        {
                            if ((bool)m_FieldMap[name].GetValue(es))
                                cmd.Parameters.AddValue("?" + name, "1");
                            else
                                cmd.Parameters.AddValue("?" + name, "0");
                        }
                        else
                        {
                            cmd.Parameters.AddValue("?" + name, m_FieldMap[name].GetValue(es).ToString());
                        }
                    }
                    cmd.ExecuteNonQuery();

                    // If we generated a new estate ID, fetch it
                    if (estateID == 0)
                    {
                        // Now fetch the auto-generated estate ID.
                        cmd.CommandText = "select LAST_INSERT_ID() as id";
                        cmd.Parameters.Clear();
                        IDataReader r = cmd.ExecuteReader();
                        r.Read();
                        es.EstateID = Convert.ToUInt32(r["id"]);
                        r.Close();

                        // If we auto-generated the Estate ID, then ParentEstateID is still the default (100). Fix it to default to the same value.
                        es.ParentEstateID = es.EstateID;
                        cmd.CommandText = "UPDATE estate_settings SET ParentEstateID=?ParentEstateID WHERE EstateID=?EstateID";
                        cmd.Parameters.Clear();
                        cmd.Parameters.AddValue("ParentEstateID", es.ParentEstateID.ToString());
                        cmd.Parameters.AddValue("EstateID", es.EstateID.ToString());
                        cmd.ExecuteNonQuery();
                    }

                    // An estate is named after its region the first time the region starts: a look-alike of another estate's name, or a reserved name, is logged and kept, never refused (handoff brief 62, part B).
                    Halcyon.Framework.Names.NameGuard.Shared?.WarnAboutSet(Halcyon.Framework.Names.NameSet.Estate, es.EstateName, es.EstateID.ToString());
                    RememberFields(es);
                    return es;
                }
            }
        }

        /// <summary>
        /// Returns the EstateID from the estate_map for a specified regionID.
        /// </summary>
        /// <param name="regionID">The UUID of the target region</param>
        /// <returns>The UUID of the estate from the estate_map.</returns>
        private bool GetEstateMap(UUID regionID, out uint estateID)
        {
            bool result = false;
            estateID = 0;

            string sql = "select * from estate_map where RegionID = ?RegionID";

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    cmd.Parameters.AddValue("?RegionID", regionID.ToString());

                    IDataReader r = cmd.ExecuteReader();
                    if (r.Read())
                    {
                        if (uint.TryParse(r["EstateID"].ToString(), out estateID))
                            result = true;
                    }
                    r.Close();

                    return result;
                }
            }
        }

        private bool NewEstateMap(UUID regionID, uint estateID)
        {
            bool rc = true;

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "insert into estate_map (RegionID, EstateID) values (?RegionID, ?EstateID)";
                    cmd.Parameters.AddValue("?RegionID", regionID.ToString());
                    cmd.Parameters.AddValue("?EstateID", estateID.ToString());

                    // This throws on a duplicate key (the region already has an estate map row); any other
                    // failure is a real error, and is reported as one: the exception type and, for MySQL, its
                    // error number (never the message, which can carry the statement's values).
                    try
                    {
                        cmd.ExecuteNonQuery();
                    }
                    catch (MySqlException e) when (e.Number == MySQLRegionDefinitions.DuplicateKeyError)
                    {
                        m_log.WarnFormat("[ESTATE]: Region {0} already has an estate_map row (duplicate key).", regionID);
                        rc = false;
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat("[ESTATE]: Region {0}: inserting the estate_map row failed with {1}{2}.", regionID, e.GetType().Name,
                            e is MySqlException me ? " (MySQL error " + me.Number + ")" : string.Empty);
                        rc = false;
                    }

                    return rc;
                }
            }
        }

        public EstateSettings LoadEstateSettings(UUID regionID, string regionName, UUID masterAvatarID, bool writable)
        {
            EstateSettings es = null;
            uint estateID;

            if (GetEstateMap(regionID, out estateID))
            {
                if (estateID == 0)
                {
                    string message = "Region " + regionID.ToString() + " cannot use estate ID 0.";
                    if (writable)   // fatal startup error
                        throw new Exception(message);
                    else
                        m_log.ErrorFormat("[ESTATE]: {0}", message);
                    return null;
                }

                es = LoadEstateSettingsOnly(estateID);
                if (es == null)
                {
                    if (writable)
                    {
                        // estate settings don't exist yet for this estateID
                        es = NewEstateSettings(estateID, regionName, masterAvatarID);
                    }
                    else
                    {
                        // If writable is false, this is an after-startup error (or a different region).
                        m_log.ErrorFormat("[ESTATE]: Region {0} has estate map but no settings for estate {1}", regionID, estateID);
                        return null;
                    }
                }
                else
                {
                    // We successfully loaded an existing EstateSettings.
                    if (writable)
                    {
                        // And we own this data. Let's do a sanity check and repair invalid settings if possible.
                        if (es.EstateOwner == UUID.Zero)
                        {
                            // Assume the region.xml specifies a better user than no user.
                            es.EstateOwner = masterAvatarID;
                            StoreEstateSettingsOnly(es);
                        }
                    }
                }
            } 
            else
            {
                // Does not have an estate assigned yet.
                if (writable)
                {
                    // 0 will be treated as "create estate settings with a new estate ID"
                    es = NewEstateSettings(0, regionName, masterAvatarID);
                    m_log.WarnFormat("[ESTATE]: Region {0} does not have an estate assigned - repaired as estate {1}.", regionID, es.EstateID);
                    if (!NewEstateMap(regionID, es.EstateID))
                        m_log.ErrorFormat("[ESTATE]: Region {0} could not save estate_map for estate {1}.", regionID, es.EstateID);
                }
                else
                {
                    // If writable is false, this is an after-startup error (or a different region).
                    m_log.ErrorFormat("[ESTATE]: Region {0} error - region has no estate.", regionID);
                    return null;
                }
            }

            // Load the four estate lists.
            LoadBanList(es);
            es.EstateManagers = LoadUUIDList(es.EstateID, "estate_managers");
            es.EstateAccess = LoadUUIDList(es.EstateID, "estate_users");
            es.EstateGroups = LoadUUIDList(es.EstateID, "estate_groups");
            RememberList(es, "estateban", es.EstateBans.Select(b => b.BannedUserID));
            RememberList(es, "estate_managers", es.EstateManagers);
            RememberList(es, "estate_users", es.EstateAccess);
            RememberList(es, "estate_groups", es.EstateGroups);
            m_log.InfoFormat("[ESTATE]: Region {0} loaded estate {1} with {2} managers, {3} users, {4} groups, {5} bannned.",
                regionID, es.EstateID, es.EstateManagers.Length, es.EstateAccess.Length, es.EstateGroups.Length, es.EstateBans.Length);

            return es;
        }

        public EstateSettings LoadEstateSettings(UUID regionID)
        {
            return LoadEstateSettings(regionID, String.Empty, UUID.Zero, false);
        }

        private void StoreEstateSettingsOnly(EstateSettings es)
        {
            if (m_stored.TryGetValue(es, out Stored stored))
            {
                StoreChangedFields(es, stored);
                return;
            }

            // A settings object this store did not hand out (none of the region's own): the whole row, as before.
            UpsertEstateSettings(es);
            RememberFields(es);
        }

        /// <summary>Writes the columns whose value differs from what this copy last read or wrote, and nothing else of the row.</summary>
        private void StoreChangedFields(EstateSettings es, Stored stored)
        {
            lock (stored)
            {
                List<string> changed = FieldList.Where(n => n != "EstateID" && (!stored.Fields.TryGetValue(n, out string was) || was != ColumnValue(es, n))).ToList();
                if (changed.Count == 0)
                    return;

                using (MySqlConnection conn = GetConnection())
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "update estate_settings set " + String.Join(", ", changed.Select(n => n + " = ?" + n)) + " where EstateID = ?EstateID";
                    foreach (string name in changed)
                        cmd.Parameters.AddValue("?" + name, ColumnValue(es, name));
                    cmd.Parameters.AddValue("?EstateID", es.EstateID.ToString());
                    cmd.ExecuteNonQuery();
                }

                foreach (string name in changed)
                    stored.Fields[name] = ColumnValue(es, name);
            }
        }

        /// <summary>
        /// The statement that writes an estate's whole row: every column of <c>estate_settings</c> (the fields of <see cref="EstateSettings"/> are its columns), in the insert list and in the
        /// update list but for the key, which is only in the first (handoff brief 123 item G4).
        /// </summary>
        internal static string UpsertEstateSettingsSql(IReadOnlyList<string> fields)
        {
            return NamedColumnUpsert.Build("estate_settings", fields, new[] { "EstateID" });
        }

        private void UpsertEstateSettings(EstateSettings es)
        {
            string sql = UpsertEstateSettingsSql(FieldList);

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;

                    foreach (string name in FieldList)
                    {
                        if (m_FieldMap[name].GetValue(es) is bool)
                        {
                            if ((bool)m_FieldMap[name].GetValue(es))
                                cmd.Parameters.AddValue("?" + name, "1");
                            else
                                cmd.Parameters.AddValue("?" + name, "0");
                        }
                        else
                        {
                            cmd.Parameters.AddValue("?" + name, m_FieldMap[name].GetValue(es).ToString());
                        }
                    }

                    cmd.ExecuteNonQuery();
                }
            }
        }

        public void StoreEstateSettings(EstateSettings es, uint listsToSave)
        {
            StoreEstateSettingsOnly(es);
            if ((listsToSave & (uint)EstateSettings.EstateSaveOptions.EstateSaveBans) != 0)
                SaveList(es, "estateban", es.EstateBans.Select(b => b.BannedUserID), () => SaveBanList(es));
            if ((listsToSave & (uint)EstateSettings.EstateSaveOptions.EstateSaveManagers) != 0)
                SaveList(es, "estate_managers", es.EstateManagers, () => SaveUUIDList(es.EstateID, "estate_managers", es.EstateManagers));
            if ((listsToSave & (uint)EstateSettings.EstateSaveOptions.EstateSaveUsers) != 0)
                SaveList(es, "estate_users", es.EstateAccess, () => SaveUUIDList(es.EstateID, "estate_users", es.EstateAccess));
            if ((listsToSave & (uint)EstateSettings.EstateSaveOptions.EstateSaveGroups) != 0)
                SaveList(es, "estate_groups", es.EstateGroups, () => SaveUUIDList(es.EstateID, "estate_groups", es.EstateGroups));
        }

        /// <summary>
        /// Saves one of the estate's lists: the entries this copy added since it was read are inserted (unless another writer already did) and the
        /// ones it removed are deleted, under the estate row's lock (the admin API's list writes take it too); an entry another writer added or
        /// removed meanwhile stays as that writer left it. A list this store did not read is written whole, as before.
        /// </summary>
        private void SaveList(EstateSettings es, string table, IEnumerable<UUID> current, Action writeWhole)
        {
            HashSet<UUID> now = new HashSet<UUID>(current);
            if (!m_stored.TryGetValue(es, out Stored stored))
            {
                writeWhole();
                RememberList(es, table, now);
                return;
            }

            lock (stored)
            {
                if (!stored.Lists.TryGetValue(table, out HashSet<UUID> was))
                {
                    writeWhole();
                    stored.Lists[table] = now;
                    return;
                }

                List<UUID> added = now.Where(u => !was.Contains(u)).ToList();
                List<UUID> removed = was.Where(u => !now.Contains(u)).ToList();
                if (added.Count == 0 && removed.Count == 0)
                    return;

                string column = table == "estateban" ? "bannedUUID" : "uuid";
                string insert = table == "estateban"
                    ? "insert into estateban (EstateID, bannedUUID, bannedIp, bannedIpHostMask, bannedNameMask) select ?EstateID, ?uuid, '', '', '' from dual"
                    : "insert into " + table + " (EstateID, uuid) select ?EstateID, ?uuid from dual";

                using (MySqlConnection conn = GetConnection())
                using (MySqlTransaction transaction = conn.BeginTransaction())
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.Transaction = transaction;
                    cmd.CommandText = "select 1 from estate_settings where EstateID = ?EstateID for update";
                    cmd.Parameters.AddValue("?EstateID", es.EstateID.ToString());
                    cmd.ExecuteScalar();

                    foreach (UUID uuid in removed)
                    {
                        cmd.Parameters.Clear();
                        cmd.CommandText = "delete from " + table + " where EstateID = ?EstateID and " + column + " = ?uuid";
                        cmd.Parameters.AddValue("?EstateID", es.EstateID.ToString());
                        cmd.Parameters.AddValue("?uuid", uuid.ToString());
                        cmd.ExecuteNonQuery();
                    }
                    foreach (UUID uuid in added)
                    {
                        cmd.Parameters.Clear();
                        cmd.CommandText = insert + " where not exists (select 1 from " + table + " where EstateID = ?EstateID and " + column + " = ?uuid)";
                        cmd.Parameters.AddValue("?EstateID", es.EstateID.ToString());
                        cmd.Parameters.AddValue("?uuid", uuid.ToString());
                        cmd.ExecuteNonQuery();
                    }

                    transaction.Commit();
                }

                stored.Lists[table] = now;
            }
        }

        private void LoadBanList(EstateSettings es)
        {
            es.ClearBans();

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "select bannedUUID from estateban where EstateID = ?EstateID";
                    cmd.Parameters.AddValue("?EstateID", es.EstateID);

                    IDataReader r = cmd.ExecuteReader();

                    while (r.Read())
                    {
                        EstateBan eb = new EstateBan();

                        UUID uuid = new UUID();
                        UUID.TryParse(r["bannedUUID"].ToString(), out uuid);

                        eb.BannedUserID = uuid;
                        eb.BannedHostAddress = "0.0.0.0";
                        eb.BannedHostIPMask = "0.0.0.0";
                        es.AddBan(eb);
                    }
                    r.Close();
                }
            }
        }

        private void SaveBanList(EstateSettings es)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    using (MySqlTransaction transaction = conn.BeginTransaction())
                    {
                        cmd.Transaction = transaction; // MySqlConnector refuses a command that is not tied to the open transaction
                        cmd.CommandText = "delete from estateban where EstateID = ?EstateID";
                        cmd.Parameters.AddValue("?EstateID", es.EstateID.ToString());

                        cmd.ExecuteNonQuery();

                        cmd.Parameters.Clear();

                        cmd.CommandText = "insert into estateban (EstateID, bannedUUID, bannedIp, bannedIpHostMask, bannedNameMask) values ( ?EstateID, ?bannedUUID, '', '', '' )";

                        foreach (EstateBan b in es.EstateBans)
                        {
                            cmd.Parameters.AddValue("?EstateID", es.EstateID.ToString());
                            cmd.Parameters.AddValue("?bannedUUID", b.BannedUserID.ToString());

                            cmd.ExecuteNonQuery();
                            cmd.Parameters.Clear();
                        }

                        transaction.Commit();
                    }
                }
            }
        }

        void SaveUUIDList(uint EstateID, string table, UUID[] data)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    using (MySqlTransaction transaction = conn.BeginTransaction())
                    {
                        cmd.Transaction = transaction; // MySqlConnector refuses a command that is not tied to the open transaction
                        cmd.CommandText = "delete from " + table + " where EstateID = ?EstateID";
                        cmd.Parameters.AddValue("?EstateID", EstateID.ToString());

                        cmd.ExecuteNonQuery();

                        cmd.Parameters.Clear();

                        cmd.CommandText = "insert into " + table + " (EstateID, uuid) values ( ?EstateID, ?uuid )";

                        foreach (UUID uuid in data)
                        {
                            cmd.Parameters.AddValue("?EstateID", EstateID.ToString());
                            cmd.Parameters.AddValue("?uuid", uuid.ToString());

                            cmd.ExecuteNonQuery();
                            cmd.Parameters.Clear();
                        }

                        transaction.Commit();
                    }
                }
            }
        }

        UUID[] LoadUUIDList(uint EstateID, string table)
        {
            List<UUID> uuids = new List<UUID>();

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "select uuid from " + table + " where EstateID = ?EstateID";
                    cmd.Parameters.AddValue("?EstateID", EstateID);

                    IDataReader r = cmd.ExecuteReader();

                    while (r.Read())
                    {
                        // EstateBan eb = new EstateBan();

                        UUID uuid = new UUID();
                        UUID.TryParse(r["uuid"].ToString(), out uuid);

                        uuids.Add(uuid);
                    }
                    r.Close();

                    return uuids.ToArray();
                }
            }
        }

        public List<UUID> GetEstateRegions(uint estateID)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "select RegionID from estate_map where EstateID = ?EstateID";
                    cmd.Parameters.AddValue("?EstateID", estateID);

                    IDataReader r = cmd.ExecuteReader();

                    List<UUID> regions = new List<UUID>();
                    while (r.Read())
                    {
                        EstateBan eb = new EstateBan();

                        UUID uuid = new UUID();
                        UUID.TryParse(r["RegionID"].ToString(), out uuid);

                        regions.Add(uuid);
                    }
                    r.Close();
                    return regions;
                }
            }
        }


        #region The admin API's reads and writes (ADR 0037, brief 43 stage 3)

        // These write only what they are asked to: one column or one list, never the whole estate row, so a region process that saved the estate's other settings a moment ago is not overwritten with
        // what this read some time earlier. A region that is running keeps the estate it loaded (its owner, its managers, the estate it is in) until it is taken offline and brought online again.

        /// <summary>The estates by id, <paramref name="take"/> (at most <see cref="MaxPage"/>) from <paramref name="skip"/>, each with the number of regions the map puts in it.</summary>
        public IReadOnlyList<EstateSummary> ListEstates(int skip, int take)
        {
            take = Math.Min(Math.Max(take, 1), MaxPage);
            List<EstateSummary> estates = new List<EstateSummary>();

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "select s.EstateID, s.EstateName, s.EstateOwner, (select count(*) from estate_map m where m.EstateID = s.EstateID) as regions "
                        + "from estate_settings s order by s.EstateID limit ?take offset ?skip";
                    cmd.Parameters.AddValue("?take", take);
                    cmd.Parameters.AddValue("?skip", Math.Max(skip, 0));

                    using (IDataReader r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            Guid.TryParse(r["EstateOwner"].ToString(), out Guid owner);
                            estates.Add(new EstateSummary(Convert.ToUInt32(r["EstateID"]), r["EstateName"] == DBNull.Value ? String.Empty : r["EstateName"].ToString(), owner, Convert.ToInt32(r["regions"])));
                        }
                    }
                }
            }

            return estates;
        }

        /// <summary>One estate with its managers and its regions (at most <see cref="MaxListed"/>), or null when there is none.</summary>
        public EstateDetail FindEstate(uint estateId)
        {
            string name;
            Guid owner;
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "select EstateName, EstateOwner from estate_settings where EstateID = ?EstateID";
                    cmd.Parameters.AddValue("?EstateID", estateId);
                    using (IDataReader r = cmd.ExecuteReader())
                    {
                        if (!r.Read())
                            return null;
                        name = r["EstateName"] == DBNull.Value ? String.Empty : r["EstateName"].ToString();
                        Guid.TryParse(r["EstateOwner"].ToString(), out owner);
                    }
                }
            }

            List<Guid> managers = LoadUUIDList(estateId, "estate_managers").Select(u => u.Guid).ToList();
            List<Guid> regions = GetEstateRegions(estateId).Take(MaxListed).Select(u => u.Guid).ToList();
            return new EstateDetail(estateId, name, owner, managers, regions);
        }

        /// <summary>
        /// Whether the grid knows a region: it has a place in the estate map (it has run) or a definition (<c>region_definitions</c>, brief 11). A region that is neither is a typo, and putting it in an estate would
        /// leave a row for nothing.
        /// </summary>
        public bool RegionKnown(Guid regionId)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "select 1 from estate_map where RegionID = ?id union select 1 from region_definitions where id = ?id limit 1";
                    cmd.Parameters.AddValue("?id", regionId.ToString());
                    return cmd.ExecuteScalar() != null;
                }
            }
        }

        /// <summary>
        /// The regions of the estate (by the estate map) that are registered with the grid now, which is what "running" means to anything but the region itself: a region deregisters when it is taken offline or
        /// shuts down cleanly and registers when it starts. A region that crashed stays registered until it is brought online and offline again (the grid keeps no heartbeat), so this errs towards "running".
        /// At most <see cref="MaxListed"/>.
        /// </summary>
        public IReadOnlyList<Guid> RunningRegions(uint estateId)
        {
            List<Guid> running = new List<Guid>();
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "select m.RegionID from estate_map m join regions r on r.uuid = m.RegionID where m.EstateID = ?EstateID limit " + MaxListed;
                    cmd.Parameters.AddValue("?EstateID", estateId);
                    using (IDataReader r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            if (Guid.TryParse(r["RegionID"].ToString(), out Guid id))
                                running.Add(id);
                        }
                    }
                }
            }

            return running;
        }

        /// <summary>
        /// Puts a region in an estate: its place in the estate map is replaced (it was in one estate or none). One transaction, so two assignments at once leave one winner, and an estate that does not exist is
        /// <see cref="EstateAssignment.EstateFound"/> false with nothing written.
        /// </summary>
        public EstateAssignment AssignRegion(Guid regionId, uint estateId)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlTransaction transaction = conn.BeginTransaction())
                {
                    using (MySqlCommand cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = transaction;
                        cmd.CommandText = "select 1 from estate_settings where EstateID = ?EstateID lock in share mode";
                        cmd.Parameters.AddValue("?EstateID", estateId);
                        if (cmd.ExecuteScalar() == null)
                        {
                            transaction.Rollback();
                            return new EstateAssignment(false, null);
                        }

                        cmd.Parameters.Clear();
                        cmd.CommandText = "select EstateID from estate_map where RegionID = ?RegionID for update";
                        cmd.Parameters.AddValue("?RegionID", regionId.ToString());
                        object before = cmd.ExecuteScalar();
                        uint? previous = before == null ? null : Convert.ToUInt32(before);

                        cmd.Parameters.Clear();
                        cmd.CommandText = "insert into estate_map (RegionID, EstateID) values (?RegionID, ?EstateID) on duplicate key update EstateID = ?EstateID";
                        cmd.Parameters.AddValue("?RegionID", regionId.ToString());
                        cmd.Parameters.AddValue("?EstateID", estateId);
                        cmd.ExecuteNonQuery();

                        transaction.Commit();
                        return new EstateAssignment(true, previous);
                    }
                }
            }
        }

        /// <summary>Sets the estate's owner (one column). Returns the owner it had, or null when there is no such estate (nothing was written).</summary>
        public Guid? SetOwner(uint estateId, Guid owner)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlTransaction transaction = conn.BeginTransaction())
                {
                    using (MySqlCommand cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = transaction;
                        cmd.CommandText = "select EstateOwner from estate_settings where EstateID = ?EstateID for update";
                        cmd.Parameters.AddValue("?EstateID", estateId);
                        object before = cmd.ExecuteScalar();
                        if (before == null)
                        {
                            transaction.Rollback();
                            return null;
                        }

                        cmd.Parameters.Clear();
                        cmd.CommandText = "update estate_settings set EstateOwner = ?owner where EstateID = ?EstateID";
                        cmd.Parameters.AddValue("?owner", owner.ToString());
                        cmd.Parameters.AddValue("?EstateID", estateId);
                        cmd.ExecuteNonQuery();
                        transaction.Commit();

                        Guid.TryParse(before.ToString(), out Guid previous);
                        return previous;
                    }
                }
            }
        }

        /// <summary>Replaces the estate's list of managers (one transaction, as the in-world editor saves it). Returns the managers it had, or null when there is no such estate (nothing was written).</summary>
        public IReadOnlyList<Guid> SetManagers(uint estateId, IReadOnlyList<Guid> managers)
        {
            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlTransaction transaction = conn.BeginTransaction())
                {
                    using (MySqlCommand cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = transaction;
                        cmd.CommandText = "select 1 from estate_settings where EstateID = ?EstateID for update";
                        cmd.Parameters.AddValue("?EstateID", estateId);
                        if (cmd.ExecuteScalar() == null)
                        {
                            transaction.Rollback();
                            return null;
                        }

                        List<Guid> previous = new List<Guid>();
                        cmd.Parameters.Clear();
                        cmd.CommandText = "select uuid from estate_managers where EstateID = ?EstateID";
                        cmd.Parameters.AddValue("?EstateID", estateId);
                        using (IDataReader r = cmd.ExecuteReader())
                        {
                            while (r.Read())
                            {
                                if (Guid.TryParse(r["uuid"].ToString(), out Guid id))
                                    previous.Add(id);
                            }
                        }

                        cmd.Parameters.Clear();
                        cmd.CommandText = "delete from estate_managers where EstateID = ?EstateID";
                        cmd.Parameters.AddValue("?EstateID", estateId);
                        cmd.ExecuteNonQuery();

                        foreach (Guid manager in managers.Distinct())
                        {
                            cmd.Parameters.Clear();
                            cmd.CommandText = "insert into estate_managers (EstateID, uuid) values (?EstateID, ?uuid)";
                            cmd.Parameters.AddValue("?EstateID", estateId);
                            cmd.Parameters.AddValue("?uuid", manager.ToString());
                            cmd.ExecuteNonQuery();
                        }

                        transaction.Commit();
                        return previous.Distinct().ToList();
                    }
                }
            }
        }

        #endregion

        #region Telehub pieces

        /// <summary>A region's telehub, whole (every column of <c>telehubs</c>), keyed by the region's id.</summary>
        internal static readonly string UpsertTelehubSql = NamedColumnUpsert.Build("telehubs",
            new[] { "RegionID", "TelehubLoc", "TelehubRot", "ObjectUUID", "Spawns", "Name" }, new[] { "RegionID" });

        /// <summary>
        ///     Adds a new telehub in the region. Replaces an old one automatically.
        /// </summary>
        /// <param name="telehub"></param>
        /// <param name="regionhandle"> </param>
        public void AddTelehub(Telehub telehub)
        {
            string sql = UpsertTelehubSql;

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    cmd.Parameters.AddValue("?RegionID", telehub.RegionID.ToString());
                    cmd.Parameters.AddValue("?TelehubLoc", telehub.TelehubLoc.ToString());
                    cmd.Parameters.AddValue("?TelehubRot", telehub.TelehubRot.ToString());
                    cmd.Parameters.AddValue("?ObjectUUID", telehub.ObjectUUID.ToString());
                    cmd.Parameters.AddValue("?Spawns", telehub.BuildFromList(telehub.SpawnPos));
                    cmd.Parameters.AddValue("?Name", telehub.Name);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        ///     Removes the telehub if it exists.
        /// </summary>
        /// <param name="regionID"></param>
        /// <param name="regionHandle"> </param>
        public void RemoveTelehub(UUID regionID)
        {
            string sql = "DELETE FROM telehubs WHERE RegionID = ?RegionID;";

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    cmd.Parameters.AddValue("?RegionID", regionID.ToString());
                    cmd.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        ///     Attempts to find a telehub in the region; if one is not found, returns false.
        /// </summary>
        /// <param name="regionID">Region ID</param>
        /// <returns></returns>
        public Telehub FindTelehub(UUID regionID)
        {
            string sql = "SELECT * FROM telehubs where RegionID=?RegionID";

            using (MySqlConnection conn = GetConnection())
            {
                using (MySqlCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandText = sql;
                    cmd.Parameters.AddValue("?RegionID", regionID.ToString());
                    using (IDataReader r = cmd.ExecuteReader())
                    {
                        if (r.Read())
                        {
                            if (r.FieldCount == 0)
                                return null;

                            return new Telehub()
                            {
                                RegionID = UUID.Parse(r["RegionID"].ToString()),
                                TelehubLoc = Vector3.Parse(r["TelehubLoc"].ToString()),
                                TelehubRot = Quaternion.Parse(r["TelehubRot"].ToString()),
                                Name = r["Name"].ToString(),
                                ObjectUUID = UUID.Parse(r["ObjectUUID"].ToString()),
                                SpawnPos = Telehub.BuildToList(r["Spawns"].ToString())
                            };
                        }
                        return null;
                    }
                }
            }
        }

        #endregion
    }
}
