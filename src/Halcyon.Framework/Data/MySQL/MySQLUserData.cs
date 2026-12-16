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
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using log4net;
using LibreMetaverse;
using Halcyon.Security;
using Halcyon.Framework;
using Halcyon.Data.SimpleDB;
using System.Text;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// A database interface class to a user profile storage system
    /// </summary>
    public class MySQLUserData : UserDataBase
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private ConnectionFactory _connFactory;

        private string m_agentsTableName = "agents";
        private string m_usersTableName = "users";
        private string m_userFriendsTableName = "userfriends";
        private string m_appearanceTableName = "avatarappearance";
        private string m_attachmentsTableName = "avatarattachments";

        /// <summary>
        /// Initialize User Interface
        /// Loads and initializes the MySQL storage plugin
        /// Warns and uses the obsolete mysql_connection.ini if connect string is empty.
        /// Checks for migration
        /// </summary>
        /// <param name="connect">connect string.</param>
        public override void Initialize(string connect)
        {
            _connFactory = new ConnectionFactory("MySQL", connect);

            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                RequirePasswordColumns(conn);
                WarnIfTextIsThreeBytes(conn);
                m_log.Info("[MySQLUserData]: Started");
            }
        }

        /// <summary>
        /// Residents' text is utf8mb4 since core upgrade 5. On a database that has not had it an emoji is stored as a question mark
        /// (or the write is refused in a strict sql_mode): nothing refuses to start, the old schema works as it did, but the operator is told once.
        /// </summary>
        private static void WarnIfTextIsThreeBytes(ISimpleDB conn)
        {
            List<Dictionary<string, string>> found = conn.QueryWithResults(
                "SELECT COUNT(*) AS n FROM information_schema.columns WHERE table_schema = DATABASE() AND character_set_name <> 'utf8mb4' " +
                "AND ((table_name = 'users' AND column_name = 'profileAboutText') OR (table_name = 'inventoryitems' AND column_name = 'inventoryName'))");

            if (found.Count > 0 && found[0]["n"] != "0")
            {
                m_log.Warn("[MySQLUserData]: Residents' text is stored three bytes a character: an emoji is replaced by '?' (or the write is refused in a strict sql_mode). " +
                    "Run `hc-database --upgrade --type core` on this database with an administrative account (`--type both` if the core and region tables share one schema), " +
                    "and `--type rdb --schema NAME` on every region database (docs/database.md).");
            }
        }

        /// <summary>
        /// The login code reads the Argon2id columns of every account (ADR 0021). A database made by an older version does not have them
        /// until `hc-database --upgrade` has run; saying so here is clearer than every login failing later.
        /// </summary>
        private static void RequirePasswordColumns(ISimpleDB conn)
        {
            List<Dictionary<string, string>> found = conn.QueryWithResults(
                "SELECT COUNT(*) AS n FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users' " +
                "AND column_name IN ('passwordHash2', 'passwordScheme', 'passwordMarker')");

            if (found.Count == 0 || found[0]["n"] != "3")
            {
                throw new InvalidOperationException(
                    "The users table has no passwordHash2, passwordScheme and passwordMarker columns. This database was made by an older " +
                    "version: run `hc-database --upgrade --type core` on it with an administrative account (docs/database.md).");
            }
        }

        public override void SaveUserPreferences(UserPreferencesData userPrefs)
        {
            try
            {
                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms["?user_id"] = userPrefs.UserId;
                // RetrieveUserPreferences tests for "0" and "1"
                parms["?recv_ims_via_email"] = userPrefs.ReceiveIMsViaEmail ? "1" : "0";
                parms["?listed_in_directory"] = userPrefs.ListedInDirectory ? "1" : "0";

                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "INSERT INTO userpreferences(user_id, recv_ims_via_email, listed_in_directory) ";
                    query += "VALUES (?user_id, ?recv_ims_via_email, ?listed_in_directory) ";
                    query += "ON DUPLICATE KEY UPDATE user_id=VALUES(user_id), recv_ims_via_email=VALUES(recv_ims_via_email), listed_in_directory=VALUES(listed_in_directory) ";

                    conn.QueryNoResults(query, parms);
                }
            }
            catch (Exception e)
            {
                m_log.Error("[MySQLUserData]: Could not save user preferences: " + e.ToString());
            }
        }

        public override UserPreferencesData RetrieveUserPreferences(UUID userId)
        {
            try
            {
                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms["?userId"] = userId;

                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "SELECT * FROM userpreferences WHERE user_id = ?userId";
                    List<Dictionary<string, string>> results = conn.QueryWithResults(query, parms);

                    if (results.Count > 0)
                    {
                        UserPreferencesData foundPrefs = new UserPreferencesData(userId,
                            Util.String2Bool(results[0]["recv_ims_via_email"]),
                            Util.String2Bool(results[0]["listed_in_directory"]));

                        return foundPrefs;
                    }
                    else
                    {
                        return UserPreferencesData.GetDefaultPreferences(userId);
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error("[MySQLUserData]: Could not retrieve user preferences: " + e.ToString());
                return null;
            }
        }


        // see IUserDataPlugin

        /// <summary>
        /// Reads a user profile from an active data reader
        /// </summary>
        /// <param name="reader">An active database reader</param>
        /// <returns>A user profile</returns>
        internal static UserProfileData readUserRow(IDataReader reader)
        {
            UserProfileData retval = new UserProfileData();

            if (reader.Read())
            {
                UUID id;
                if (!UUID.TryParse(Convert.ToString(reader["UUID"]), out id))
                    return null;

                retval.ID = id;
                retval.FirstName = (string)reader["username"];
                retval.SurName = (string)reader["lastname"];
                retval.Email = (reader.IsDBNull(reader.GetOrdinal("email"))) ? String.Empty : (string)reader["email"];

                retval.PasswordHash = (string)reader["passwordHash"];
                retval.PasswordSalt = (string)reader["passwordSalt"];
                retval.PasswordHash2 = reader.IsDBNull(reader.GetOrdinal("passwordHash2")) ? null : (string)reader["passwordHash2"];
                retval.PasswordScheme = reader.IsDBNull(reader.GetOrdinal("passwordScheme")) ? (int?)null : Convert.ToInt32(reader["passwordScheme"]);
                retval.PasswordMarker = reader.IsDBNull(reader.GetOrdinal("passwordMarker")) ? null : (string)reader["passwordMarker"];

                // These columns are nullable (HalcyonGrid/halcyon#129): NULL reads as unset.
                retval.HomeRegion = reader.IsDBNull(reader.GetOrdinal("homeRegion")) ? 0UL : Convert.ToUInt64(reader["homeRegion"].ToString());
                retval.HomeLocation = new Vector3(
                    ReadNullableSingle(reader, "homeLocationX"),
                    ReadNullableSingle(reader, "homeLocationY"),
                    ReadNullableSingle(reader, "homeLocationZ"));
                retval.HomeLookAt = new Vector3(
                    ReadNullableSingle(reader, "homeLookAtX"),
                    ReadNullableSingle(reader, "homeLookAtY"),
                    ReadNullableSingle(reader, "homeLookAtZ"));

                UUID regionID = UUID.Zero;
                UUID.TryParse(reader["homeRegionID"].ToString(), out regionID); // it's ok if it doesn't work; just use UUID.Zero
                retval.HomeRegionID = regionID;

                retval.Created = Convert.ToInt32(reader["created"].ToString());
                retval.LastLogin = Convert.ToInt32(reader["lastLogin"].ToString());

                retval.UserInventoryURI = reader.IsDBNull(reader.GetOrdinal("userInventoryURI")) ? String.Empty : (string)reader["userInventoryURI"];
                retval.UserAssetURI = reader.IsDBNull(reader.GetOrdinal("userAssetURI")) ? String.Empty : (string)reader["userAssetURI"];

                if (reader.IsDBNull(reader.GetOrdinal("profileAboutText")))
                    retval.AboutText = String.Empty;
                else
                    retval.AboutText = (string)reader["profileAboutText"];

                if (reader.IsDBNull(reader.GetOrdinal("profileFirstText")))
                    retval.FirstLifeAboutText = String.Empty;
                else
                    retval.FirstLifeAboutText = (string)reader["profileFirstText"];

                if (reader.IsDBNull(reader.GetOrdinal("profileImage")))
                    retval.Image = UUID.Zero;
                else
                {
                    UUID tmp;
                    UUID.TryParse(Convert.ToString(reader["profileImage"]), out tmp);
                    retval.Image = tmp;
                }

                if (reader.IsDBNull(reader.GetOrdinal("profileFirstImage")))
                    retval.FirstLifeImage = UUID.Zero;
                else
                {
                    UUID tmp;
                    UUID.TryParse(Convert.ToString(reader["profileFirstImage"]), out tmp);
                    retval.FirstLifeImage = tmp;
                }

                if (reader.IsDBNull(reader.GetOrdinal("webLoginKey")))
                {
                    retval.WebLoginKey = UUID.Zero;
                }
                else
                {
                    UUID tmp;
                    UUID.TryParse(Convert.ToString(reader["webLoginKey"]), out tmp);
                    retval.WebLoginKey = tmp;
                }

                retval.UserFlags = Convert.ToInt32(reader["userFlags"].ToString());
                retval.GodLevel = Convert.ToInt32(reader["godLevel"].ToString());
                if (reader.IsDBNull(reader.GetOrdinal("customType")))
                    retval.CustomType = String.Empty;
                else
                    retval.CustomType = reader["customType"].ToString();

                if (reader.IsDBNull(reader.GetOrdinal("partner")))
                {
                    retval.Partner = UUID.Zero;
                }
                else
                {
                    UUID tmp;
                    UUID.TryParse(Convert.ToString(reader["partner"]), out tmp);
                    retval.Partner = tmp;
                }

                if (reader.IsDBNull(reader.GetOrdinal("profileURL")))
                    retval.ProfileURL = String.Empty;
                else
                    retval.ProfileURL = (string)reader["profileURL"];

            }
            else
            {
                return null;
            }
            return retval;
        }

        private static float ReadNullableSingle(IDataReader reader, string column)
        {
            return reader.IsDBNull(reader.GetOrdinal(column)) ? 0f : Convert.ToSingle(reader[column].ToString());
        }

        public override UserProfileData GetUserByName(string user, string last)
        {
            try
            {
                return ReadUserByName(user, last);
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>
        /// See IUserDataPlugin: the row of the account with this name, null when there is none, and a failed read thrown (<see cref="GetUserByName"/> logs it and says null, which is "no such account" to its callers).
        /// </summary>
        public override UserProfileData ReadUserByName(string user, string last)
        {
            // Account names are utf8mb4 (core upgrade 19): any character may match. Half of a surrogate pair is not a character, and no name holds it.
            if (IdentifierText.HasUnpairedSurrogate(user) || IdentifierText.HasUnpairedSurrogate(last))
                return null;

            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?first"] = user;
            param["?second"] = last;

            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                string query = "SELECT * FROM " + m_usersTableName + " WHERE username = ?first AND lastname = ?second";
                using (IDataReader reader = conn.QueryAndUseReader(query, param))
                {
                    return readUserRow(reader);
                }
            }
        }

        /// <summary>
        /// See IUserDataPlugin: the database's own key for a name, the weight string of each name column's text under that column's collation (<c>utf8mb4_unicode_520_ci</c>, written out for the
        /// <c>username</c> and <c>lastname</c> columns by core upgrade 19 and held by <c>TextColumnTests</c>), as hexadecimal. Two first and last names have the same key exactly when
        /// <c>username = ?first AND lastname = ?second</c> would match them to one row. Trailing spaces are cut first (the collation pads, and <c>WEIGHT_STRING</c> does not), and a part is read to
        /// <see cref="NameFold.MaxCodePoints"/> characters at most. Null for a name that holds half of a surrogate pair (it matches no account, and the caller folds it in process).
        /// </summary>
        public override string ReadNameKey(string user, string last)
        {
            if (IdentifierText.HasUnpairedSurrogate(user) || IdentifierText.HasUnpairedSurrogate(last))
                return null;

            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?first"] = TextLimits.TruncateCodePoints(NameFold.TrimPad(user), NameFold.MaxCodePoints);
            param["?second"] = TextLimits.TruncateCodePoints(NameFold.TrimPad(last), NameFold.MaxCodePoints);

            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                const string query = "SELECT HEX(WEIGHT_STRING(CONVERT(?first USING utf8mb4) COLLATE utf8mb4_unicode_520_ci)) AS firstKey, "
                    + "HEX(WEIGHT_STRING(CONVERT(?second USING utf8mb4) COLLATE utf8mb4_unicode_520_ci)) AS lastKey";
                using (IDataReader reader = conn.QueryAndUseReader(query, param))
                {
                    if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1))
                        return null;
                    return "db:" + Convert.ToString(reader["firstKey"]) + ":" + Convert.ToString(reader["lastKey"]);
                }
            }
        }

        #region User Friends List Data

        public override void AddNewUserFriend(UUID friendlistowner, UUID friend, uint perms)
        {
            int dtvalue = Util.UnixTimeSinceEpoch();

            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?ownerID"] = friendlistowner.ToString();
            param["?friendID"] = friend.ToString();
            param["?friendPerms"] = perms.ToString();
            param["?datetimestamp"] = dtvalue.ToString();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(
                        "INSERT INTO `" + m_userFriendsTableName + "` " +
                        "(`ownerID`,`friendID`,`friendPerms`,`datetimestamp`) " +
                        "VALUES " +
                        "(?ownerID,?friendID,?friendPerms,?datetimestamp)," +
                        "(?friendID,?ownerID,?friendPerms,?datetimestamp)",
                        param);
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return;
            }
        }

        public override void RemoveUserFriend(UUID friendlistowner, UUID friend)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?ownerID"] = friendlistowner.ToString();
            param["?friendID"] = friend.ToString();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(
                        "delete from " + m_userFriendsTableName + " where " +
                        "(ownerID = ?ownerID and friendID = ?friendID) OR " +
                        "(ownerID = ?friendID and friendID = ?ownerID) ",
                        param);
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return;
            }
        }

        public override void UpdateUserFriendPerms(UUID friendlistowner, UUID friend, uint perms)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?ownerID"] = friendlistowner.ToString();
            param["?friendID"] = friend.ToString();
            param["?friendPerms"] = perms.ToString();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(
                        "update " + m_userFriendsTableName +
                        " SET friendPerms = ?friendPerms " +
                        "where ownerID = ?ownerID and friendID = ?friendID",
                        param);
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return;
            }
        }

        public override List<FriendListItem> GetUserFriendList(UUID friendlistowner)
        {
            List<FriendListItem> Lfli = new List<FriendListItem>();

            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?ownerID"] = friendlistowner.ToString();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "select a.ownerID,a.friendID,a.friendPerms,b.friendPerms as ownerperms from " +
                            m_userFriendsTableName + " as a, " + m_userFriendsTableName + " as b" +
                            " where a.ownerID = ?ownerID and b.ownerID = a.friendID and b.friendID = a.ownerID";

                    using (IDataReader reader = conn.QueryAndUseReader(query, param))
                    {
                        while (reader.Read())
                        {
                            FriendListItem fli = new FriendListItem();
                            fli.FriendListOwner = new UUID(Convert.ToString(reader["ownerID"]));
                            fli.Friend = new UUID(Convert.ToString(reader["friendID"]));
                            fli.FriendPerms = (uint)Convert.ToInt32(reader["friendPerms"]);

                            // This is not a real column in the database table, it's a joined column from the opposite record
                            fli.FriendListOwnerPerms = (uint)Convert.ToInt32(reader["ownerperms"]);

                            Lfli.Add(fli);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return Lfli;
            }

            return Lfli;
        }

        private string GenerateInList(List<UUID> uuids)
        {
            StringBuilder inList = new StringBuilder("(");

            bool first = true;
            foreach (UUID uuid in uuids)
            {
                if (first) first = false;
                else inList.Append(",");

                inList.Append("'" + uuid.ToString() + "'");
            }

            inList.Append(")");

            return inList.ToString();
        }

        override public Dictionary<UUID, FriendRegionInfo> GetFriendRegionInfos(List<UUID> uuids)
        {
            Dictionary<UUID, FriendRegionInfo> infos = new Dictionary<UUID, FriendRegionInfo>();
            if (uuids.Count == 0) return infos;

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "select UUID, agentOnline, currentHandle from " + m_agentsTableName +
                                          " where UUID IN " + GenerateInList(uuids);

                    using (IDataReader reader = conn.QueryAndUseReader(query))
                    {
                        while (reader.Read())
                        {
                            FriendRegionInfo fri = new FriendRegionInfo();
                            fri.isOnline = (sbyte)reader["agentOnline"] != 0;
                            fri.regionHandle = (ulong)reader["currentHandle"];

                            infos[new UUID((string)reader["UUID"])] = fri;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Warn("[MYSQL]: Got exception on trying to find friends regions:", e);
                m_log.Error(e.ToString());
            }

            return infos;
        }

        #endregion

        /// <summary>
        /// The statement and parameters of a search for accounts by name, or null when the text has nothing to search for. The text is cleaned as <see cref="PickerNameText"/> does (ASCII letters and digits, words
        /// separated by spaces), a word that is empty after cleaning is dropped, and <b>a text with no word finds nothing</b>: an empty word is the pattern <c>LIKE '%'</c>, which matches every account. One word is
        /// a prefix of either name; two or more are a prefix of the first name and one of the last (the first two words).
        /// </summary>
        public static string BuildPickerStatement(string usersTable, string query, out Dictionary<string, object> parameters)
        {
            parameters = new Dictionary<string, object>();
            List<string> words = new List<string>(2);
            foreach (string word in PickerNameText.Clean(query).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (words.Count < 2)
                    words.Add(word);
            if (words.Count == 0)
                return null;

            parameters["?first"] = words[0] + "%";
            if (words.Count == 1)
                return "SELECT UUID,username,lastname FROM " + usersTable + " WHERE username like ?first OR lastname like ?first LIMIT 100";

            parameters["?second"] = words[1] + "%";
            return "SELECT UUID,username,lastname FROM " + usersTable + " WHERE username like ?first AND lastname like ?second LIMIT 100";
        }

        public override List<AvatarPickerAvatar> GeneratePickerResults(UUID queryID, string query)
        {
            try
            {
                return ReadPickerResults(queryID, query);
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return new List<AvatarPickerAvatar>();
            }
        }

        /// <summary>See IUserDataPlugin: the accounts the search finds (an empty list is a search that found nothing), and a search that could not be made thrown (<see cref="GeneratePickerResults"/> logs it and says an empty list).</summary>
        public override List<AvatarPickerAvatar> ReadPickerResults(UUID queryID, string query)
        {
            List<AvatarPickerAvatar> returnlist = new List<AvatarPickerAvatar>();

            string statement = BuildPickerStatement(m_usersTableName, query, out Dictionary<string, object> param);
            if (statement == null)
                return returnlist;   // nothing to search for is nothing found

            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                using (IDataReader reader = conn.QueryAndUseReader(statement, param))
                {
                    while (reader.Read())
                    {
                        AvatarPickerAvatar user = new AvatarPickerAvatar();
                        user.AvatarID = new UUID(Convert.ToString(reader["UUID"]));
                        user.firstName = (string)reader["username"];
                        user.lastName = (string)reader["lastname"];
                        returnlist.Add(user);
                    }
                }
            }
            return returnlist;
        }

        /// <summary>
        /// See IUserDataPlugin
        /// </summary>
        /// <param name="uuid">User UUID</param>
        /// <returns>User profile data</returns>
        public override UserProfileData GetUserByUUID(UUID uuid)
        {
            try
            {
                return ReadUserByUUID(uuid);
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>
        /// See IUserDataPlugin: the row of the account, null when there is none, and a failed read thrown (<see cref="GetUserByUUID"/> logs it and says null, which is "no such account" to its callers).
        /// </summary>
        public override UserProfileData ReadUserByUUID(UUID uuid)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?uuid"] = uuid.ToString();

            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                using (IDataReader reader = conn.QueryAndUseReader("SELECT * FROM " + m_usersTableName + " WHERE UUID = ?uuid", param))
                {
                    return readUserRow(reader);
                }
            }
        }

        /// <summary>
        /// Returns a user session searching by name
        /// </summary>
        /// <param name="name">The account name : "Username Lastname"</param>
        /// <returns>The users session</returns>
        public override UserAgentData GetAgentByName(string name)
        {
            return GetAgentByName(name.Split(' ')[0], name.Split(' ')[1]);
        }

        /// <summary>
        /// Returns a user session by account name
        /// </summary>
        /// <param name="user">First part of the users account name</param>
        /// <param name="last">Second part of the users account name</param>
        /// <returns>The users session</returns>
        public override UserAgentData GetAgentByName(string user, string last)
        {
            try
            {
                UserProfileData profile = ReadUserByName(user, last);
                return profile == null ? null : ReadAgentByUUID(profile.ID);   // no such account has no agent
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>
        /// </summary>
        /// <param name="AgentID"></param>
        /// <param name="WebLoginKey"></param>
        /// <remarks>is it still used ?</remarks>

        public override void StoreWebLoginKey(UUID AgentID, UUID webLoginKey)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?UUID"] = AgentID.ToString();
            param["?webLoginKey"] = webLoginKey.ToString();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(
                         "update " + m_usersTableName + " SET webLoginKey = ?webLoginKey " +
                         "where UUID = ?UUID",
                         param);
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return;
            }
        }

        /// <summary>
        /// Reads an agent row from a database reader
        /// </summary>
        /// <param name="reader">An active database reader</param>
        /// <returns>A user session agent</returns>
        private UserAgentData readAgentRow(IDataReader reader)
        {
            UserAgentData retval = new UserAgentData();

            if (reader.Read())
            {
                // Agent IDs
                UUID tmp;
                if (!UUID.TryParse(Convert.ToString(reader["UUID"]), out tmp))
                    return null;
                retval.ProfileID = tmp;

                UUID.TryParse(Convert.ToString(reader["sessionID"]), out tmp);
                retval.SessionID = tmp;

                UUID.TryParse(Convert.ToString(reader["secureSessionID"]), out tmp);
                retval.SecureSessionID = tmp;

                // Agent Who?
                retval.AgentIP = (string)reader["agentIP"];
                retval.AgentPort = Convert.ToUInt32(reader["agentPort"].ToString());
                retval.AgentOnline = Convert.ToBoolean(Convert.ToInt16(reader["agentOnline"].ToString()));

                // Login/Logout times (UNIX Epoch)
                retval.LoginTime = Convert.ToInt32(reader["loginTime"].ToString());
                retval.LogoutTime = Convert.ToInt32(reader["logoutTime"].ToString());

                // Current position
                retval.Region = new UUID(Convert.ToString(reader["currentRegion"]));
                retval.Handle = Convert.ToUInt64(reader["currentHandle"].ToString());
                Vector3 tmp_v;
                Vector3.TryParse((string)reader["currentPos"], out tmp_v);
                retval.Position = tmp_v;
                Vector3.TryParse((string)reader["currentLookAt"], out tmp_v);
                retval.LookAt = tmp_v;
            }
            else
            {
                return null;
            }
            return retval;
        }

        /// <summary>
        /// Returns an agent session by account UUID
        /// </summary>
        /// <param name="uuid">The accounts UUID</param>
        /// <returns>The users session</returns>
        public override UserAgentData GetAgentByUUID(UUID uuid)
        {
            try
            {
                return ReadAgentByUUID(uuid);
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>The agent's row; null when there is none. A read that fails throws: unlike <see cref="GetAgentByUUID"/> it never answers null for an error.</summary>
        public override UserAgentData ReadAgentByUUID(UUID uuid)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?uuid"] = uuid.ToString();

            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                using (IDataReader reader = conn.QueryAndUseReader("SELECT * FROM " + m_agentsTableName + " WHERE UUID = ?uuid", param))
                {
                    return this.readAgentRow(reader);
                }
            }
        }

        /// <summary>
        /// Creates a new user and inserts it into the database
        /// </summary>
        /// <param name="uuid">User ID</param>
        /// <param name="username">First part of the login</param>
        /// <param name="lastname">Second part of the login</param>
        /// <param name="passwordHash">A salted hash of the users password</param>
        /// <param name="passwordSalt">The salt used for the password hash</param>
        /// <param name="homeRegion">A regionHandle of the users home region</param>
        /// <param name="homeRegionID"> The UUID of the user's home region</param>
        /// <param name="homeLocX">Home region position vector</param>
        /// <param name="homeLocY">Home region position vector</param>
        /// <param name="homeLocZ">Home region position vector</param>
        /// <param name="homeLookAtX">Home region 'look at' vector</param>
        /// <param name="homeLookAtY">Home region 'look at' vector</param>
        /// <param name="homeLookAtZ">Home region 'look at' vector</param>
        /// <param name="created">Account created (unix timestamp)</param>
        /// <param name="lastlogin">Last login (unix timestamp)</param>
        /// <param name="inventoryURI">Users inventory URI</param>
        /// <param name="assetURI">Users asset URI</param>
        /// <param name="canDoMask">I can do mask</param>
        /// <param name="wantDoMask">I want to do mask</param>
        /// <param name="aboutText">Profile text</param>
        /// <param name="firstText">Firstlife text</param>
        /// <param name="profileImage">UUID for profile image</param>
        /// <param name="firstImage">UUID for firstlife image</param>
        /// <param name="webLoginKey">Ignored</param>
        /// <param name="profileURL">ProfileURL</param>
        /// <returns>Success?</returns>
        public bool insertUserRow(UUID uuid, string username, string lastname, string email, string passwordHash,
                                  string passwordSalt, UInt64 homeRegion, UUID homeRegionID, float homeLocX, float homeLocY, float homeLocZ,
                                  float homeLookAtX, float homeLookAtY, float homeLookAtZ, int created, int lastlogin,
                                  string inventoryURI, string assetURI, string aboutText, string firstText,
                                  UUID profileImage, UUID firstImage, UUID webLoginKey, int userFlags, int godLevel, string customType, UUID partner, string ProfileURL,
                                  string passwordHash2 = null, int? passwordScheme = null, string passwordMarker = null)
        {
            m_log.Debug("[MySQLManager]: Inserting profile for " + uuid.ToString());
            string sql =
                "INSERT INTO users (`UUID`, `username`, `lastname`, `email`, `passwordHash`, `passwordSalt`, `homeRegion`, `homeRegionID`, ";
            sql +=
                "`homeLocationX`, `homeLocationY`, `homeLocationZ`, `homeLookAtX`, `homeLookAtY`, `homeLookAtZ`, `created`, ";
            sql +=
                "`lastLogin`, `userInventoryURI`, `userAssetURI`, ";
            sql += "`profileFirstText`, `profileImage`, `profileFirstImage`, `webLoginKey`, `userFlags`, `godLevel`, `customType`, `partner`, `profileURL`, `passwordHash2`, `passwordScheme`, `passwordMarker`) VALUES ";

            sql += "(?UUID, ?username, ?lastname, ?email, ?passwordHash, ?passwordSalt, ?homeRegion, ?homeRegionID, ";
            sql +=
                "?homeLocationX, ?homeLocationY, ?homeLocationZ, ?homeLookAtX, ?homeLookAtY, ?homeLookAtZ, ?created, ";
            sql +=
                "?lastLogin, ?userInventoryURI, ?userAssetURI, ";
            sql += "?profileFirstText, ?profileImage, ?profileFirstImage, ?webLoginKey, ?userFlags, ?godLevel, ?customType, ?partner, ?profileURL, ?passwordHash2, ?passwordScheme, ?passwordMarker)";

            Dictionary<string, object> parameters = new Dictionary<string, object>();
            parameters["?UUID"] = uuid.ToString();
            parameters["?username"] = username;
            parameters["?lastname"] = lastname;
            parameters["?email"] = email;
            parameters["?passwordHash"] = passwordHash;
            parameters["?passwordSalt"] = passwordSalt;
            parameters["?passwordHash2"] = (object)passwordHash2 ?? DBNull.Value;
            parameters["?passwordScheme"] = passwordScheme.HasValue ? (object)passwordScheme.Value : DBNull.Value;
            parameters["?passwordMarker"] = (object)passwordMarker ?? DBNull.Value;
            parameters["?homeRegion"] = homeRegion;
            parameters["?homeRegionID"] = homeRegionID.ToString();
            parameters["?homeLocationX"] = homeLocX;
            parameters["?homeLocationY"] = homeLocY;
            parameters["?homeLocationZ"] = homeLocZ;
            parameters["?homeLookAtX"] = homeLookAtX;
            parameters["?homeLookAtY"] = homeLookAtY;
            parameters["?homeLookAtZ"] = homeLookAtZ;
            parameters["?created"] = created;
            parameters["?lastLogin"] = lastlogin;
            parameters["?userInventoryURI"] = inventoryURI;
            parameters["?userAssetURI"] = assetURI;
            parameters["?profileAboutText"] = aboutText;
            parameters["?profileFirstText"] = firstText;
            parameters["?profileImage"] = profileImage.ToString();
            parameters["?profileFirstImage"] = firstImage.ToString();
            parameters["?webLoginKey"] = webLoginKey.ToString();
            parameters["?userFlags"] = userFlags;
            parameters["?godLevel"] = godLevel;
            parameters["?customType"] = customType == null ? String.Empty : customType;
            parameters["?partner"] = partner.ToString();
            parameters["?profileURL"] = ProfileURL;
            bool returnval = false;

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(sql, parameters);
                    returnval = true;
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return false;
            }

            return returnval;
        }

        /// <summary>
        /// Creates a new users profile
        /// </summary>
        /// <param name="user">The user profile to create</param>
        public override void AddNewUserProfile(UserProfileData user)
        {
            UUID zero = UUID.Zero;
            if (user.ID == zero)
            {
                return;
            }

            try
            {
                this.insertUserRow(user.ID, user.FirstName, user.SurName, user.Email, user.PasswordHash, user.PasswordSalt,
                                      user.HomeRegion, user.HomeRegionID, user.HomeLocation.X, user.HomeLocation.Y,
                                      user.HomeLocation.Z,
                                      user.HomeLookAt.X, user.HomeLookAt.Y, user.HomeLookAt.Z, user.Created,
                                      user.LastLogin, user.UserInventoryURI, user.UserAssetURI,
                                      user.AboutText, user.FirstLifeAboutText, user.Image,
                                      user.FirstLifeImage, user.WebLoginKey, user.UserFlags, user.GodLevel, user.CustomType, user.Partner, user.ProfileURL,
                                      user.PasswordHash2, user.PasswordScheme, user.PasswordMarker);
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
            }
        }

        /// <summary>
        /// The agent's whole row (every column of <c>agents</c>), keyed by the account's id. The table has two more unique keys, the session id and the secure session id. The
        /// statement used to be a REPLACE, which deletes every row that collides on any of the three; an upsert collides on the account's id only, and a second account's row
        /// that held the same session id would make it fail instead. A session id is a fresh random id of one login, so no row does.
        /// </summary>
        internal static readonly string UpsertAgentSql = NamedColumnUpsert.Build("agents",
            new[] { "UUID", "sessionID", "secureSessionID", "agentIP", "agentPort", "agentOnline", "loginTime", "logoutTime", "currentRegion", "currentHandle", "currentPos", "currentLookAt" },
            new[] { "UUID" });

        /// <summary>
        /// Creates a new agent and inserts it into the database
        /// </summary>
        /// <param name="agentdata">The agent data to be inserted</param>
        /// <returns>Success?</returns>
        public bool insertAgentRow(UserAgentData agentdata)
        {
            string sql = UpsertAgentSql;
            Dictionary<string, object> parameters = new Dictionary<string, object>();

            parameters["?UUID"] = agentdata.ProfileID.ToString();
            parameters["?sessionID"] = agentdata.SessionID.ToString();
            parameters["?secureSessionID"] = agentdata.SecureSessionID.ToString();
            parameters["?agentIP"] = agentdata.AgentIP.ToString();
            parameters["?agentPort"] = agentdata.AgentPort.ToString();
            parameters["?agentOnline"] = (agentdata.AgentOnline == true) ? "1" : "0";
            parameters["?loginTime"] = agentdata.LoginTime.ToString();
            parameters["?logoutTime"] = agentdata.LogoutTime.ToString();
            parameters["?currentRegion"] = agentdata.Region.ToString();
            parameters["?currentHandle"] = agentdata.Handle.ToString();
            parameters["?currentPos"] = VectorText(agentdata.Position);
            parameters["?currentLookAt"] = VectorText(agentdata.LookAt);

            bool returnval = false;

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(sql, parameters);
                    returnval = true;
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return false;
            }

            return returnval;
        }

        /// <summary>
        /// One statement that ends a session: offline and the logout time, and only while the row is still that session's. The columns are named, so a login that has replaced the row in the meantime
        /// (a different <c>sessionID</c>) is not touched, and no other column is written. The connection reports the rows that matched, not the rows that changed (MySqlConnector's default).
        /// </summary>
        internal const string EndAgentSessionSql = "UPDATE agents SET agentOnline = 0, logoutTime = ?logoutTime WHERE UUID = ?uuid AND sessionID = ?sessionID";

        /// <summary>
        /// <see cref="EndAgentSessionSql"/> that also sets where the agent was: the handle, and the region, position and look-at that the place has. The same one statement with the same condition; every
        /// fragment is a constant and every value a parameter.
        /// </summary>
        internal static string EndAgentSessionSqlAt(AgentLogoffPlace place)
        {
            if (place == null)
                return EndAgentSessionSql;

            StringBuilder sql = new StringBuilder("UPDATE agents SET agentOnline = 0, logoutTime = ?logoutTime, currentHandle = ?currentHandle");
            if (place.Region != UUID.Zero)
                sql.Append(", currentRegion = ?currentRegion");
            if (place.Position.HasValue)
                sql.Append(", currentPos = ?currentPos");
            if (place.LookAt.HasValue)
                sql.Append(", currentLookAt = ?currentLookAt");
            sql.Append(" WHERE UUID = ?uuid AND sessionID = ?sessionID");
            return sql.ToString();
        }

        /// <summary>The text a vector has in the <c>currentPos</c> and <c>currentLookAt</c> columns.</summary>
        private static string VectorText(Vector3 v)
        {
            return "<" + (v.X).ToString().Replace(",", ".") + "," + (v.Y).ToString().Replace(",", ".") + "," + (v.Z).ToString().Replace(",", ".") + ">";
        }

        public override bool EndAgentSession(UUID uuid, UUID session, int logoutTime)
        {
            return EndAgentSession(uuid, session, logoutTime, null);
        }

        public override bool EndAgentSession(UUID uuid, UUID session, int logoutTime, AgentLogoffPlace place)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?uuid"] = uuid.ToString();
            param["?sessionID"] = session.ToString();
            param["?logoutTime"] = logoutTime;
            if (place != null)
            {
                param["?currentHandle"] = place.Handle.ToString();
                if (place.Region != UUID.Zero)
                    param["?currentRegion"] = place.Region.ToString();
                if (place.Position.HasValue)
                    param["?currentPos"] = VectorText(place.Position.Value);
                if (place.LookAt.HasValue)
                    param["?currentLookAt"] = VectorText(place.LookAt.Value);
            }

            bool matched;
            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                matched = conn.QueryNoResults(EndAgentSessionSqlAt(place), param) > 0;
            }

            if (matched)
            {
                // the login history gets the session's end (and the region it ended in), as AddNewUserAgent of an offline agent wrote it; best effort, as there
                try
                {
                    bool region = place != null && place.Region != UUID.Zero;
                    Dictionary<string, object> history = new Dictionary<string, object>();
                    history["?sessionId"] = session;
                    history["?logoutTime"] = DateTime.Now;
                    if (region)
                        history["?lastRegion"] = place.Region;
                    using (ISimpleDB conn = _connFactory.GetConnection())
                    {
                        conn.QueryNoResults(region
                            ? "UPDATE LoginHistory SET last_region = ?lastRegion, logout_time = ?logoutTime WHERE session_id = ?sessionId"
                            : "UPDATE LoginHistory SET logout_time = ?logoutTime WHERE session_id = ?sessionId", history);
                    }
                }
                catch (Exception e)
                {
                    m_log.Error("[MySQLUserData] EndAgentSession: the login history was not written: " + e.GetType().Name);
                }
            }
            return matched;
        }

        /// <summary>
        /// One statement that records where a session's agent is: the region and its handle, and the online mark when asked, and only while the row is still that session's. Named columns, every fragment a constant
        /// and every value a parameter; a login that has replaced the row in the meantime (a different <c>sessionID</c>) is not touched, and no other column is written. Rows that matched are counted, not rows
        /// that changed (see <see cref="EndAgentSessionSql"/>).
        /// </summary>
        internal static string UpdateAgentLocationSql(bool markOnline)
        {
            return markOnline
                ? "UPDATE agents SET currentRegion = ?currentRegion, currentHandle = ?currentHandle, agentOnline = 1 WHERE UUID = ?uuid AND sessionID = ?sessionID"
                : "UPDATE agents SET currentRegion = ?currentRegion, currentHandle = ?currentHandle WHERE UUID = ?uuid AND sessionID = ?sessionID";
        }

        public override bool UpdateAgentLocation(UUID uuid, UUID session, UUID region, ulong regionHandle, bool markOnline)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?uuid"] = uuid.ToString();
            param["?sessionID"] = session.ToString();
            param["?currentRegion"] = region.ToString();
            param["?currentHandle"] = regionHandle.ToString();

            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                return conn.QueryNoResults(UpdateAgentLocationSql(markOnline), param) > 0;
            }
        }

        /// <summary>
        /// Creates a new agent
        /// </summary>
        /// <param name="agent">The agent to create</param>
        public override void AddNewUserAgent(UserAgentData agent)
        {
            UUID zero = UUID.Zero;
            if (agent.ProfileID == zero || agent.SessionID == zero)
                return;

            try
            {
                this.insertAgentRow(agent);
                this.UpdateLoginHistory(agent);
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
            }
        }

        /// <summary>
        /// A session's login: its row is written whole, keyed by the session id. The logout time is named and set to NULL, as the REPLACE this was did by leaving it out: a
        /// session that is written as logged in again has not logged out.
        /// </summary>
        internal const string UpsertLoginHistorySql =
            "INSERT INTO LoginHistory (session_id, user_id, login_time, logout_time, session_ip, last_region) " +
            "VALUES (?sessionId, ?userId, ?loginTime, NULL, ?sessionIp, ?lastRegion) " +
            "ON DUPLICATE KEY UPDATE user_id = VALUES(user_id), login_time = VALUES(login_time), logout_time = VALUES(logout_time), " +
            "session_ip = VALUES(session_ip), last_region = VALUES(last_region)";

        private void UpdateLoginHistory(UserAgentData agent)
        {
            if (agent.AgentOnline)
            {
                Dictionary<string, object> parameters = new Dictionary<string, object>();
                parameters["?sessionId"] = agent.SessionID;
                parameters["?userId"] = agent.ProfileID;
                parameters["?loginTime"] = Util.UnixToLocalDateTime(agent.LoginTime);
                parameters["?sessionIp"] = agent.AgentIP;
                parameters["?lastRegion"] = agent.Region;

                try
                {
                    using (ISimpleDB conn = _connFactory.GetConnection())
                    {
                        conn.QueryNoResults(UpsertLoginHistorySql, parameters);
                    }
                }
                catch (Exception e)
                {
                    m_log.Error("[MySQLUserData] UpdateLoginHistory: " + e.ToString());
                }
            }
            else
            {
                const string RECORD_LOGOUT =
                    @"UPDATE LoginHistory SET last_region = ?lastRegion, logout_time = ?logoutTime
                    WHERE session_id = ?sessionId";

                Dictionary<string, object> parameters = new Dictionary<string, object>();
                parameters["?lastRegion"] = agent.Region;
                parameters["?logoutTime"] = DateTime.Now;
                parameters["?sessionId"] = agent.SessionID;

                try
                {
                    using (ISimpleDB conn = _connFactory.GetConnection())
                    {
                        conn.QueryNoResults(RECORD_LOGOUT, parameters);
                    }
                }
                catch (Exception e)
                {
                    m_log.Error("[MySQLUserData] UpdateLoginHistory: " + e.ToString());
                }
            }
        }

        /// <summary>
        /// Update user data into the database where User ID = uuid
        /// </summary>
        /// <param name="uuid">User ID</param>
        /// <param name="username">First part of the login</param>
        /// <param name="lastname">Second part of the login</param>
        /// <param name="homeRegion">A regionHandle of the users home region</param>
        /// <param name="homeLocX">Home region position vector</param>
        /// <param name="homeLocY">Home region position vector</param>
        /// <param name="homeLocZ">Home region position vector</param>
        /// <param name="homeLookAtX">Home region 'look at' vector</param>
        /// <param name="homeLookAtY">Home region 'look at' vector</param>
        /// <param name="homeLookAtZ">Home region 'look at' vector</param>
        /// <param name="created">Account created (unix timestamp)</param>
        /// <param name="lastlogin">Last login (unix timestamp)</param>
        /// <param name="inventoryURI">Users inventory URI</param>
        /// <param name="assetURI">Users asset URI</param>
        /// <param name="canDoMask">I can do mask</param>
        /// <param name="wantDoMask">I want to do mask</param>
        /// <param name="aboutText">Profile text</param>
        /// <param name="firstText">Firstlife text</param>
        /// <param name="profileImage">UUID for profile image</param>
        /// <param name="firstImage">UUID for firstlife image</param>
        /// <param name="profileURL">Profile  URL text</param>
        /// <returns>Success?</returns>
        private bool updateUserRow(UUID uuid, string username, string lastname, string email, UInt64 homeRegion, UUID homeRegionID, float homeLocX, float homeLocY, float homeLocZ,
                                  float homeLookAtX, float homeLookAtY, float homeLookAtZ, int created, int lastlogin,
                                  string inventoryURI, string assetURI, string profileURL, string aboutText, string firstText,
                                  UUID profileImage, UUID firstImage, int userFlags, int godLevel, string customType, UUID partner)
        {
            // A soft-deleted account (the admin API, handoff brief 11) has an email that is not its own: a profile saved from a copy read before the delete must not write the old one back.
            string sql = "UPDATE users SET `username` = ?username , `lastname` = ?lastname, `email` = IF(`email` = ?deletedEmail, `email`, ?email) ";
            // The password columns are not written here: a profile read before a login upgraded the account, or before a website
            // reset its password, would write the old values back. SetUserPassword and the two conditional writes below own them.
            // The web login key is not written here either, for the same reason: a copy read before a password change holds the key the change cleared (brief 123 item C3 stage 0).
            // StoreWebLoginKey, SetUserPassword and the admin API's password store own it.
            sql += ", ";
            sql += "`homeRegion` = ?homeRegion , `homeRegionID` = ?homeRegionID, `homeLocationX` = ?homeLocationX , ";
            sql += "`homeLocationY`  = ?homeLocationY , `homeLocationZ` = ?homeLocationZ , ";
            sql += "`homeLookAtX` = ?homeLookAtX , `homeLookAtY` = ?homeLookAtY , ";
            sql += "`homeLookAtZ` = ?homeLookAtZ , `created` = ?created , `lastLogin` = ?lastLogin , ";
            sql += "`userInventoryURI` = ?userInventoryURI , `userAssetURI` = ?userAssetURI , ";
            sql += "`profileURL` =?profileURL , ";
            sql += "`profileAboutText` = ?profileAboutText , `profileFirstText` = ?profileFirstText, ";
            sql += "`profileImage` = ?profileImage , `profileFirstImage` = ?profileFirstImage , ";
            sql += "`userFlags` = ?userFlags , `godLevel` = ?godLevel , ";
            sql += "`customType` = ?customType WHERE UUID = ?UUID";

            Dictionary<string, object> parameters = new Dictionary<string, object>();
            parameters["?UUID"] = uuid.ToString();
            parameters["?username"] = username;
            parameters["?lastname"] = lastname;
            parameters["?email"] = email;
            parameters["?deletedEmail"] = Halcyon.Framework.Communications.AccountRules.DeletedEmail(uuid.Guid);
            parameters["?homeRegion"] = homeRegion;
            parameters["?homeRegionID"] = homeRegionID.ToString();
            parameters["?homeLocationX"] = homeLocX;
            parameters["?homeLocationY"] = homeLocY;
            parameters["?homeLocationZ"] = homeLocZ;
            parameters["?homeLookAtX"] = homeLookAtX;
            parameters["?homeLookAtY"] = homeLookAtY;
            parameters["?homeLookAtZ"] = homeLookAtZ;
            parameters["?created"] = created;
            parameters["?lastLogin"] = lastlogin;
            parameters["?userInventoryURI"] = inventoryURI;
            parameters["?userAssetURI"] = assetURI;
            parameters["?profileURL"] = profileURL;
            parameters["?profileAboutText"] = aboutText;
            parameters["?profileFirstText"] = firstText;
            parameters["?profileImage"] = profileImage.ToString();
            parameters["?profileFirstImage"] = firstImage.ToString();
            parameters["?userFlags"] = userFlags;
            parameters["?godLevel"] = godLevel;
            parameters["?customType"] = customType == null ? String.Empty : customType;

            bool returnval = false;
            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(sql, parameters);
                    returnval = true;
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return false;
            }

            return returnval;
        }

        /// <summary>
        /// Updates a user profile stored in the DB
        /// </summary>
        /// <param name="user">The profile data to use to update the DB</param>
        public override bool UpdateUserProfile(UserProfileData user, UserProfileFields fields)
        {
            if (fields != UserProfileFields.All)
                return UpdateUserColumns(user, fields);

            this.updateUserRow(user.ID, user.FirstName, user.SurName, user.Email,
                              user.HomeRegion, user.HomeRegionID, user.HomeLocation.X, user.HomeLocation.Y,
                              user.HomeLocation.Z, user.HomeLookAt.X,
                              user.HomeLookAt.Y, user.HomeLookAt.Z, user.Created, user.LastLogin,
                              user.UserInventoryURI,
                              user.UserAssetURI, user.ProfileURL, user.AboutText,
                              user.FirstLifeAboutText, user.Image, user.FirstLifeImage,
                              user.UserFlags, user.GodLevel, user.CustomType, user.Partner);


            return true;
        }

        /// <summary>
        /// Writes only the columns of <paramref name="fields"/>, in one statement: the rest of <paramref name="user"/> may be a copy older than the
        /// row. The home region's ID alone is written only while the stored home region handle is the copy's.
        /// </summary>
        private bool UpdateUserColumns(UserProfileData user, UserProfileFields fields)
        {
            List<string> set = new List<string>();
            Dictionary<string, object> parameters = new Dictionary<string, object>();
            string where = "`UUID` = ?UUID";
            parameters["?UUID"] = user.ID.ToString();

            if ((fields & UserProfileFields.AboutText) != 0)
            {
                set.Add("`profileAboutText` = ?profileAboutText");
                parameters["?profileAboutText"] = user.AboutText;
            }
            if ((fields & UserProfileFields.FirstLifeAboutText) != 0)
            {
                set.Add("`profileFirstText` = ?profileFirstText");
                parameters["?profileFirstText"] = user.FirstLifeAboutText;
            }
            if ((fields & UserProfileFields.Image) != 0)
            {
                set.Add("`profileImage` = ?profileImage");
                parameters["?profileImage"] = user.Image.ToString();
            }
            if ((fields & UserProfileFields.FirstLifeImage) != 0)
            {
                set.Add("`profileFirstImage` = ?profileFirstImage");
                parameters["?profileFirstImage"] = user.FirstLifeImage.ToString();
            }
            if ((fields & UserProfileFields.ProfileUrl) != 0)
            {
                set.Add("`profileURL` = ?profileURL");
                parameters["?profileURL"] = user.ProfileURL;
            }
            if ((fields & UserProfileFields.Home) != 0)
            {
                set.Add("`homeRegion` = ?homeRegion, `homeRegionID` = ?homeRegionID, `homeLocationX` = ?homeLocationX, `homeLocationY` = ?homeLocationY, " +
                    "`homeLocationZ` = ?homeLocationZ, `homeLookAtX` = ?homeLookAtX, `homeLookAtY` = ?homeLookAtY, `homeLookAtZ` = ?homeLookAtZ");
                parameters["?homeRegion"] = user.HomeRegion;
                parameters["?homeRegionID"] = user.HomeRegionID.ToString();
                parameters["?homeLocationX"] = user.HomeLocation.X;
                parameters["?homeLocationY"] = user.HomeLocation.Y;
                parameters["?homeLocationZ"] = user.HomeLocation.Z;
                parameters["?homeLookAtX"] = user.HomeLookAt.X;
                parameters["?homeLookAtY"] = user.HomeLookAt.Y;
                parameters["?homeLookAtZ"] = user.HomeLookAt.Z;
            }
            else if ((fields & UserProfileFields.HomeRegionId) != 0)
            {
                set.Add("`homeRegionID` = ?homeRegionID");
                parameters["?homeRegionID"] = user.HomeRegionID.ToString();
                where += " AND `homeRegion` = ?homeRegion";
                parameters["?homeRegion"] = user.HomeRegion;
            }
            if ((fields & UserProfileFields.LastLogin) != 0)
            {
                set.Add("`lastLogin` = ?lastLogin");
                parameters["?lastLogin"] = user.LastLogin;
            }

            if (set.Count == 0)
                return true;

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults("UPDATE users SET " + String.Join(", ", set) + " WHERE " + where, parameters);
                    return true;
                }
            }
            catch (Exception e)
            {
                // Not logged with its values: the texts are the resident's.
                m_log.Error("[MySQLUserData]: Could not update the profile of " + user.ID + ": " + e.GetType().Name);
                return false;
            }
        }

        public override bool SetUserPassword(UUID user, string passwordHash, string passwordSalt, string passwordHash2, int passwordScheme, string passwordMarker)
        {
            Dictionary<string, object> parameters = new Dictionary<string, object>();
            parameters["?UUID"] = user.ToString();
            parameters["?passwordHash"] = passwordHash;
            parameters["?passwordSalt"] = passwordSalt;
            parameters["?passwordHash2"] = passwordHash2;
            parameters["?passwordScheme"] = passwordScheme;
            parameters["?passwordMarker"] = passwordMarker;
            parameters["?noWebLoginKey"] = UUID.Zero.ToString();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    // Not logged with its values: they are credentials. The web login key goes in the same statement: a key made with the old password must not open the account (brief 123 item C3 stage 0).
                    return conn.QueryNoResults(
                        "UPDATE users SET `passwordHash` = ?passwordHash, `passwordSalt` = ?passwordSalt, `passwordHash2` = ?passwordHash2, " +
                        "`passwordScheme` = ?passwordScheme, `passwordMarker` = ?passwordMarker, `webLoginKey` = ?noWebLoginKey WHERE `UUID` = ?UUID", parameters) > 0;
                }
            }
            catch (Exception e)
            {
                m_log.Error("[MySQLUserData]: Could not set the password of " + user + ": " + e.GetType().Name);
                return false;
            }
        }

        public override bool UpgradeLegacyPassword(UUID user, string expectedLegacyHash, string passwordHash2, string placeholder)
        {
            Dictionary<string, object> parameters = new Dictionary<string, object>();
            parameters["?UUID"] = user.ToString();
            parameters["?expected"] = expectedLegacyHash;
            parameters["?passwordHash2"] = passwordHash2;
            parameters["?placeholder"] = placeholder;

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    // One statement, and it only matches while the legacy hash that was verified is still the stored one: if a website
                    // reset the password after the row was read, nothing is written. BINARY makes the match exact (the verified value
                    // was compared without regard to case, but is stored as it was read).
                    return conn.QueryNoResults(
                        "UPDATE users SET `passwordHash2` = ?passwordHash2, `passwordScheme` = 1, `passwordMarker` = ?placeholder, " +
                        "`passwordHash` = ?placeholder WHERE `UUID` = ?UUID AND BINARY `passwordHash` = BINARY ?expected", parameters) > 0;
                }
            }
            catch (Exception e)
            {
                m_log.Error("[MySQLUserData]: Could not upgrade the password of " + user + ": " + e.GetType().Name);
                return false;
            }
        }

        public override bool ReplaceArgon2Hash(UUID user, string expectedHash2, string newHash2)
        {
            Dictionary<string, object> parameters = new Dictionary<string, object>();
            parameters["?UUID"] = user.ToString();
            parameters["?expected"] = expectedHash2;
            parameters["?passwordHash2"] = newHash2;

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    // Only while the account is still an upgraded one with this hash: `passwordHash` equal to the marker.
                    return conn.QueryNoResults(
                        "UPDATE users SET `passwordHash2` = ?passwordHash2 WHERE `UUID` = ?UUID AND `passwordHash2` = ?expected " +
                        "AND `passwordHash` = `passwordMarker`", parameters) > 0;
                }
            }
            catch (Exception e)
            {
                m_log.Error("[MySQLUserData]: Could not rehash the password of " + user + ": " + e.GetType().Name);
                return false;
            }
        }

        public override PasswordStats GetPasswordStats()
        {
            // Blocked first (the website's two markers), then the Argon2id accounts (hash equals marker), the rest are legacy.
            const string blocked = "(`passwordHash` = 'NoPass' OR (`passwordSalt` <> '' AND BINARY `passwordSalt` = BINARY IFNULL(`email`, '')))";
            const string argon = "(`passwordHash2` IS NOT NULL AND `passwordMarker` IS NOT NULL AND `passwordHash` = `passwordMarker`)";

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    List<Dictionary<string, string>> rows = conn.QueryWithResults(
                        "SELECT " +
                        "COALESCE(SUM(" + blocked + "), 0) AS blocked, " +
                        "COALESCE(SUM(NOT " + blocked + " AND " + argon + "), 0) AS argon, " +
                        "COALESCE(SUM(NOT " + blocked + " AND NOT " + argon + "), 0) AS legacy, " +
                        "COALESCE(SUM(NOT " + blocked + " AND NOT " + argon + " AND `passwordSalt` = ''), 0) AS unsalted " +
                        "FROM users");

                    return new PasswordStats
                    {
                        Blocked = long.Parse(rows[0]["blocked"]),
                        Argon2id = long.Parse(rows[0]["argon"]),
                        LegacyOnly = long.Parse(rows[0]["legacy"]),
                        UnsaltedLegacy = long.Parse(rows[0]["unsalted"]),
                    };
                }
            }
            catch (Exception e)
            {
                m_log.Error("[MySQLUserData]: Could not count the password states: " + e.GetType().Name);
                return null;
            }
        }

        /// <summary>
        /// Performs a money transfer request between two accounts
        /// </summary>
        /// <param name="from">The senders account ID</param>
        /// <param name="to">The receivers account ID</param>
        /// <param name="amount">The amount to transfer</param>
        /// <returns>Success?</returns>
        public override bool MoneyTransferRequest(UUID from, UUID to, uint amount)
        {
            return false;
        }

        /// <summary>
        /// Performs an inventory transfer request between two accounts
        /// </summary>
        /// <remarks>TODO: Move to inventory server</remarks>
        /// <param name="from">The senders account ID</param>
        /// <param name="to">The receivers account ID</param>
        /// <param name="item">The item to transfer</param>
        /// <returns>Success?</returns>
        public override bool InventoryTransferRequest(UUID from, UUID to, UUID item)
        {
            return false;
        }

        /// <summary>
        /// Reads an avatar appearence from an active data reader
        /// </summary>
        /// <param name="reader">An active database reader</param>
        /// <returns>An avatar appearence</returns>
        private AvatarAppearance readAppearanceRow(IDataReader reader)
        {
            AvatarAppearance appearance = null;
            if (reader.Read())
            {
                appearance = new AvatarAppearance();
                appearance.Owner = new UUID(Convert.ToString(reader["owner"]));
                appearance.Serial = Convert.ToInt32(reader["serial"]);
                appearance.VisualParams = (byte[])reader["visual_params"];

                if (reader["texture"] is DBNull)
                {
                    appearance.Texture = new Primitive.TextureEntry((Primitive.TextureEntryFace)null);
                }
                else
                {
                    appearance.Texture = new Primitive.TextureEntry((byte[])reader["texture"], 0, ((byte[])reader["texture"]).Length);
                }

                appearance.AvatarHeight = (float)Convert.ToDouble(reader["avatar_height"]);

                // This handles the v1 style wearables list with a 1:1 relationship.  
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.BODY, 
                        new UUID(Convert.ToString(reader["body_item"])), 
                        new UUID(Convert.ToString(reader["body_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.SKIN,
                        new UUID(Convert.ToString(reader["skin_item"])),
                        new UUID(Convert.ToString(reader["skin_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.HAIR,
                        new UUID(Convert.ToString(reader["hair_item"])),
                        new UUID(Convert.ToString(reader["hair_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.EYES,
                        new UUID(Convert.ToString(reader["eyes_item"])),
                        new UUID(Convert.ToString(reader["eyes_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.SHIRT,
                        new UUID(Convert.ToString(reader["shirt_item"])),
                        new UUID(Convert.ToString(reader["shirt_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.PANTS,
                        new UUID(Convert.ToString(reader["pants_item"])),
                        new UUID(Convert.ToString(reader["pants_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.SHOES,
                        new UUID(Convert.ToString(reader["shoes_item"])),
                        new UUID(Convert.ToString(reader["shoes_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.SOCKS,
                        new UUID(Convert.ToString(reader["socks_item"])),
                        new UUID(Convert.ToString(reader["socks_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.JACKET,
                        new UUID(Convert.ToString(reader["jacket_item"])),
                        new UUID(Convert.ToString(reader["jacket_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.GLOVES,
                        new UUID(Convert.ToString(reader["gloves_item"])),
                        new UUID(Convert.ToString(reader["gloves_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.UNDERSHIRT,
                        new UUID(Convert.ToString(reader["undershirt_item"])),
                        new UUID(Convert.ToString(reader["undershirt_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.UNDERPANTS,
                        new UUID(Convert.ToString(reader["underpants_item"])),
                        new UUID(Convert.ToString(reader["underpants_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.SKIRT,
                        new UUID(Convert.ToString(reader["skirt_item"])),
                        new UUID(Convert.ToString(reader["skirt_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.ALPHA,
                        new UUID(Convert.ToString(reader["alpha_item"])),
                        new UUID(Convert.ToString(reader["alpha_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.TATTOO,
                        new UUID(Convert.ToString(reader["tattoo_item"])),
                        new UUID(Convert.ToString(reader["tattoo_asset"]))));
                appearance.SetWearable(
                    new AvatarWearable(
                        AvatarWearable.PHYSICS,
                        new UUID(Convert.ToString(reader["physics_item"])),
                        new UUID(Convert.ToString(reader["physics_asset"]))));
            }
            return appearance;
        }

        /// <summary>
        /// Appearance
        /// TODO: stubs for now to get us to a compiling state gently
        /// override
        /// </summary>
        /// <summary>Whether the user has an appearance row; a missing row is the answer and not a warning (a new account's pre-check).</summary>
        public override bool HasUserAppearance(UUID user)
        {
            try
            {
                Dictionary<string, object> param = new Dictionary<string, object>();
                param["?owner"] = user.ToString();

                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "SELECT owner FROM " + m_appearanceTableName + " WHERE owner = ?owner LIMIT 1";
                    using (IDataReader reader = conn.QueryAndUseReader(query, param))
                    {
                        return reader.Read();
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return false;
            }
        }

        public override AvatarAppearance GetUserAppearance(UUID user)
        {
            try
            {
                Dictionary<string, object> param = new Dictionary<string, object>();
                param["?owner"] = user.ToString();

                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "SELECT * FROM " + m_appearanceTableName + " WHERE owner = ?owner";
                    using (IDataReader reader = conn.QueryAndUseReader(query, param))
                    {
                        AvatarAppearance appearance = this.readAppearanceRow(reader);

                        if (null == appearance)
                        {
                            m_log.WarnFormat("[USER DB] No appearance found for user {0}", user.ToString());
                            return null;
                        }

                        appearance.SetAttachments(GetUserAttachments(user));
                        return appearance;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>
        /// Appearance
        /// </summary>
        public override AvatarAppearance GetBotOutfit(UUID user, string outfitName)
        {
            try
            {
                Dictionary<string, object> param = new Dictionary<string, object>();
                param["?owner"] = user.ToString();
                param["?outfitName"] = outfitName.ToString();

                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "SELECT * FROM botappearance WHERE owner = ?owner AND outfitName = ?outfitName";
                    AvatarAppearance appearance = null;
                    using (IDataReader reader = conn.QueryAndUseReader(query, param))
                    {
                        appearance = this.readAppearanceRow(reader);

                        if (null == appearance)
                        {
                            m_log.WarnFormat("[USER DB] No appearance found for bot {0} - {1}", user.ToString(), outfitName);
                            return null;
                        }

                        appearance.SetAttachments(GetBotAttachments(user, outfitName));
                    }

                    //Update the last updated column
                    param.Add("?lastUsed", Util.UnixTimeSinceEpoch());
                    string sql = "UPDATE botappearance SET `lastUsed` = ?lastUsed WHERE owner = ?owner AND outfitName = ?outfitName";
                    conn.QueryNoResults(sql, param);

                    return appearance;
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>The wearables and attachment-free state of an appearance: every column of <c>avatarappearance</c> after the owner's, in the order the parameters are added.</summary>
        private static readonly string[] AppearanceColumns =
        {
            "serial", "visual_params", "texture", "avatar_height",
            "body_item", "body_asset", "skin_item", "skin_asset", "hair_item", "hair_asset", "eyes_item", "eyes_asset",
            "shirt_item", "shirt_asset", "pants_item", "pants_asset", "shoes_item", "shoes_asset", "socks_item", "socks_asset",
            "jacket_item", "jacket_asset", "gloves_item", "gloves_asset", "undershirt_item", "undershirt_asset", "underpants_item", "underpants_asset",
            "skirt_item", "skirt_asset", "alpha_item", "alpha_asset", "tattoo_item", "tattoo_asset", "physics_item", "physics_asset"
        };

        /// <summary>An avatar's appearance row, whole (every column of <c>avatarappearance</c>), keyed by the owner.</summary>
        internal static readonly string UpsertAppearanceSql = NamedColumnUpsert.Build("avatarappearance",
            new[] { "owner" }.Concat(AppearanceColumns).ToArray(), new[] { "owner" });

        /// <summary>A bot outfit's appearance row, whole (every column of <c>botappearance</c>), keyed by the owner and the outfit's name.</summary>
        internal static readonly string UpsertBotAppearanceSql = NamedColumnUpsert.Build("botappearance",
            new[] { "owner", "outfitName", "lastUsed" }.Concat(AppearanceColumns).ToArray(), new[] { "owner", "outfitName" });

        /// <summary>
        /// Create (or replace if existing) an avatar appearence
        /// </summary>
        /// <param name="appearance"></param>
        /// <returns>Succes?</returns>
        public bool insertAppearanceRow(AvatarAppearance appearance)
        {
            string sql = UpsertAppearanceSql;

            bool returnval = false;

            // we want to send in byte data, which means we can't just pass down strings
            try
            {
                Dictionary<string, object> parms = new Dictionary<string, object>();
                CreateParametersForAppearance(appearance, parms);

                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(sql, parms);
                    returnval = true;
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return false;
            }

            return returnval;

        }

        /// <summary>
        /// Create (or replace if existing) the appearance row of a bot outfit, on the connection (and in the transaction) the
        /// caller has. Throws when the database refuses it.
        /// </summary>
        private void InsertBotAppearanceRow(ISimpleDB conn, string outfitName, AvatarAppearance appearance)
        {
            string sql = UpsertBotAppearanceSql;

            // we want to send in byte data, which means we can't just pass down strings
            Dictionary<string, object> parms = new Dictionary<string, object>();
            CreateParametersForAppearance(appearance, parms);
            parms.Add("?outfitName", outfitName);
            parms.Add("?lastUsed", Util.UnixTimeSinceEpoch());

            conn.QueryNoResults(sql, parms);
        }

        private static void CreateParametersForAppearance(AvatarAppearance appearance, Dictionary<string, object> parms)
        {
            parms.Add("?owner", appearance.Owner.ToString());
            parms.Add("?serial", appearance.Serial);
            parms.Add("?visual_params", appearance.VisualParams);
            parms.Add("?texture", appearance.Texture.GetBytes());
            parms.Add("?avatar_height", appearance.AvatarHeight);

            // The Old Mechanism. 1:1 point to wearable
            AvatarWearable wearable;
            wearable = appearance.GetWearableOfType(AvatarWearable.BODY);
            parms.Add("?body_item", wearable.ItemID.ToString());
            parms.Add("?body_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.SKIN);
            parms.Add("?skin_item", wearable.ItemID.ToString());
            parms.Add("?skin_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.HAIR);
            parms.Add("?hair_item", wearable.ItemID.ToString());
            parms.Add("?hair_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.EYES);
            parms.Add("?eyes_item", wearable.ItemID.ToString());
            parms.Add("?eyes_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.SHIRT);
            parms.Add("?shirt_item", wearable.ItemID.ToString());
            parms.Add("?shirt_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.PANTS);
            parms.Add("?pants_item", wearable.ItemID.ToString());
            parms.Add("?pants_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.SHOES);
            parms.Add("?shoes_item", wearable.ItemID.ToString());
            parms.Add("?shoes_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.SOCKS);
            parms.Add("?socks_item", wearable.ItemID.ToString());
            parms.Add("?socks_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.JACKET);
            parms.Add("?jacket_item", wearable.ItemID.ToString());
            parms.Add("?jacket_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.GLOVES);
            parms.Add("?gloves_item", wearable.ItemID.ToString());
            parms.Add("?gloves_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.UNDERSHIRT);
            parms.Add("?undershirt_item", wearable.ItemID.ToString());
            parms.Add("?undershirt_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.UNDERPANTS);
            parms.Add("?underpants_item", wearable.ItemID.ToString());
            parms.Add("?underpants_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.SKIRT);
            parms.Add("?skirt_item", wearable.ItemID.ToString());
            parms.Add("?skirt_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.ALPHA);
            parms.Add("?alpha_item", wearable.ItemID.ToString());
            parms.Add("?alpha_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.TATTOO);
            parms.Add("?tattoo_item", wearable.ItemID.ToString());
            parms.Add("?tattoo_asset", wearable.AssetID.ToString());
            wearable = appearance.GetWearableOfType(AvatarWearable.PHYSICS);
            parms.Add("?physics_item", wearable.ItemID.ToString());
            parms.Add("?physics_asset", wearable.AssetID.ToString());
        }

        /// <summary>
        /// Updates an avatar appearence
        /// </summary>
        /// <param name="user">The user UUID</param>
        /// <param name="appearance">The avatar appearance</param>
        // override
        public override void UpdateUserAppearance(UUID user, AvatarAppearance appearance)
        {
            try
            {
                appearance.Owner = user;
                this.insertAppearanceRow(appearance);
                UpdateUserAttachments(user, appearance.GetAttachmentsForSave());
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
            }
        }

        /// <summary>
        /// Adds an outfit into the database, or replaces the one of that name: the appearance row and the attachment rows
        /// in one transaction, so a failure of either leaves what was there as it was.
        /// </summary>
        /// <remarks>
        /// The owner's limit is held here, where every writer (a region of this or of any other process, through the user server
        /// or not) goes through it: a named lock of the owner's, taken on the connection before the transaction begins, makes
        /// the count and the write one step as far as another writer for the same owner can see, in this process or in another
        /// copy of the user server (the lock is the database's). A name the owner already has, by the key's own collation (case
        /// and accents do not tell names apart), adds none and is never refused for the limit.
        /// </remarks>
        /// <param name="userID">The user UUID</param>
        /// <param name="outfitName">The outfit's name</param>
        /// <param name="appearance">The avatar appearance</param>
        /// <param name="maxOutfits">The most outfits the owner may have; <c>int.MaxValue</c> for no limit</param>
        // override
        public override BotOutfitStoreResult AddOrUpdateBotOutfit(UUID userID, string outfitName, AvatarAppearance appearance, int maxOutfits)
        {
            try
            {
                appearance.Owner = userID;
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string lockName = "halcyon.botoutfit." + userID;
                    if (!TryGetNamedLock(conn, lockName))
                    {
                        m_log.Error("[USERDATA]: Could not take the bot outfit lock of " + userID + " (another writer held it too long)");
                        return BotOutfitStoreResult.Failed;
                    }

                    try
                    {
                        // the transaction begins after the lock is held, so what it reads includes what the last holder committed
                        using (ITransaction transaction = conn.BeginTransaction())
                        {
                            if (maxOutfits != Int32.MaxValue && !HasBotOutfit(conn, userID, outfitName) && CountBotOutfits(conn, userID) >= maxOutfits)
                                return BotOutfitStoreResult.LimitReached;

                            InsertBotAppearanceRow(conn, outfitName, appearance);
                            WriteBotAttachments(conn, userID, outfitName, appearance.GetAttachments());
                            transaction.Commit();
                        }
                    }
                    finally
                    {
                        ReleaseNamedLock(conn, lockName);
                    }
                }
                return BotOutfitStoreResult.Stored;
            }
            catch (Exception e)
            {
                m_log.Error("[USERDATA]: Could not store bot outfit '" + outfitName + "' of " + userID + ": " + e);
                return BotOutfitStoreResult.Failed;
            }
        }

        private static bool TryGetNamedLock(ISimpleDB conn, string name)
        {
            var parms = new Dictionary<string, object> { { "?name", name } };
            List<Dictionary<string, string>> rows = conn.QueryWithResults("SELECT GET_LOCK(?name, 10) AS got", parms);
            return rows.Count == 1 && rows[0]["got"] == "1";
        }

        private void ReleaseNamedLock(ISimpleDB conn, string name)
        {
            try
            {
                conn.QueryWithResults("SELECT RELEASE_LOCK(?name) AS released", new Dictionary<string, object> { { "?name", name } });
            }
            catch (Exception e)
            {
                // a connection that cannot say so is closed with its lock
                m_log.Warn("[USERDATA]: Could not release the bot outfit lock " + name + ": " + e.Message);
            }
        }

        private static bool HasBotOutfit(ISimpleDB conn, UUID owner, string outfitName)
        {
            var parms = new Dictionary<string, object> { { "?owner", owner.ToString() }, { "?outfitName", outfitName } };
            return CountOf(conn, "SELECT COUNT(*) AS n FROM botappearance WHERE owner = ?owner AND outfitName = ?outfitName", parms) > 0;
        }

        private static int CountBotOutfits(ISimpleDB conn, UUID owner)
        {
            var parms = new Dictionary<string, object> { { "?owner", owner.ToString() } };
            return CountOf(conn, "SELECT COUNT(*) AS n FROM botappearance WHERE owner = ?owner", parms);
        }

        private static int CountOf(ISimpleDB conn, string sql, Dictionary<string, object> parms)
        {
            List<Dictionary<string, string>> rows = conn.QueryWithResults(sql, parms);
            return rows.Count == 1 ? Int32.Parse(rows[0]["n"], System.Globalization.CultureInfo.InvariantCulture) : 0;
        }

        public override void RemoveBotOutfit(UUID userID, string outfitName)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?UUID"] = userID.ToString();
            param["?outfitName"] = outfitName;

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(
                        "delete from botattachments where " +
                        "(UUID = ?UUID and outfitName = ?outfitName) ",
                        param);
                    conn.QueryNoResults(
                        "delete from botappearance where " +
                        "(owner = ?UUID and outfitName = ?outfitName) ",
                        param);
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return;
            }
        }

        public override List<string> GetBotOutfitsByOwner(UUID userID)
        {
            List<string> ret = new List<string>();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    Dictionary<string, object> param = new Dictionary<string, object>();
                    string query = "SELECT outfitName from botappearance WHERE owner = ?owner";
                    param["?owner"] = userID.ToString();

                    using (IDataReader reader = conn.QueryAndUseReader(query, param))
                    {
                        while (reader.Read())
                        {
                            string outfitName = reader["outfitName"].ToString();
                            ret.Add(outfitName);
                        }

                        reader.Close();
                        return ret;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        /// <summary>The baked textures of one request, a row each (cache id and texture id, both columns of <c>cachedbakedtextures</c>): a cache id already there takes the new texture.</summary>
        internal static string UpsertCachedBakedTexturesSql(int count)
        {
            List<IReadOnlyList<string>> rows = new List<IReadOnlyList<string>>();
            for (int i = 1; i < count + 1; i++)
                rows.Add(new[] { "?cache" + i, "?texture" + i });
            return NamedColumnUpsert.BuildRows("cachedbakedtextures", new[] { "cache", "texture" }, rows, new[] { "cache" });
        }

        public override void SetCachedBakedTextures(Dictionary<UUID, UUID> bakedTextures)
        {
            try
            {
                // An upsert, as if the clothing gets reworn, we want to be able to use
                //  the newest baked texture if something was corrupted the first time around
                string sql = UpsertCachedBakedTexturesSql(bakedTextures.Count);
                Dictionary<string, object> parms = new Dictionary<string, object>();
                int i = 1;
                foreach(KeyValuePair<UUID, UUID> kvp in bakedTextures)
                {
                    parms.Add("?cache" + i, kvp.Key.ToString());
                    parms.Add("?texture" + i, kvp.Value.ToString());
                    i++;
                }

                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(sql, parms);
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
            }
        }

        public override List<CachedAgentArgs> GetCachedBakedTextures(List<CachedAgentArgs> args)
        {
            List<CachedAgentArgs> ret = new List<CachedAgentArgs>();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    Dictionary<string, object> param = new Dictionary<string, object>();
                    string query = "SELECT cache, texture from cachedbakedtextures WHERE ";
                    int i = 0;
                    foreach (CachedAgentArgs arg in args)
                    {
                        query += "cache = ?uuid" + i + " OR ";
                        param["?uuid" + i++] = arg.ID;
                    }
                    query = query.Remove(query.Length - 4); //Remove " OR "

                    using (IDataReader reader = conn.QueryAndUseReader(query, param))
                    {
                        while (reader.Read())
                        {
                            UUID texture = new UUID(reader["texture"].ToString());
                            UUID cachedID = new UUID(reader["cache"].ToString());
                            CachedAgentArgs foundArg = args.Find((a) => a.ID == cachedID);
                            ret.Add(new CachedAgentArgs() { ID = texture, TextureIndex = foundArg.TextureIndex });
                        }

                        reader.Close();
                        return ret;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        public List<AvatarAttachment> GetUserAttachments(UUID agentID)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?uuid"] = agentID.ToString();
            List<AvatarAttachment> ret = new List<AvatarAttachment>();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "SELECT attachpoint, item, asset from " + m_attachmentsTableName + " WHERE UUID = ?uuid";
                    using (IDataReader reader = conn.QueryAndUseReader(query, param))
                    {
                        while (reader.Read())
                        {
                            int attachpoint = Convert.ToInt32(reader["attachpoint"]);
                            UUID itemID = new UUID(reader["item"].ToString());
                            UUID assetID = new UUID(reader["asset"].ToString());
                            AvatarAttachment attachment = new AvatarAttachment(attachpoint, itemID, assetID);
                            ret.Add(attachment);
                        }

                        reader.Close();
                        return ret;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        public List<AvatarAttachment> GetBotAttachments(UUID agentID, string outfitName)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?uuid"] = agentID.ToString();
            param["?outfitName"] = outfitName;
            List<AvatarAttachment> ret = new List<AvatarAttachment>();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    string query = "SELECT attachpoint, item, asset, source, name from botattachments WHERE UUID = ?uuid AND outfitName = ?outfitName";
                    using (IDataReader reader = conn.QueryAndUseReader(query, param))
                    {
                        while (reader.Read())
                        {
                            int attachpoint = Convert.ToInt32(reader["attachpoint"]);
                            UUID itemID = new UUID(reader["item"].ToString());
                            UUID assetID = new UUID(reader["asset"].ToString());
                            AvatarAttachment attachment = new AvatarAttachment(attachpoint, itemID, assetID);
                            attachment.Source = Convert.ToInt32(reader["source"]);
                            attachment.Name = reader["name"].ToString();
                            ret.Add(attachment);
                        }

                        reader.Close();
                        return ret;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return null;
            }
        }

        private string GenerateAttachmentParams(int number, string outfitName)
        {
            StringBuilder parms = new StringBuilder();
            if (number != 0) parms.Append(",");
            parms.Append("(");
            parms.Append("?uuid" + Convert.ToSingle(number) + ",");
            if (outfitName != null)
                parms.Append("?outfitName" + Convert.ToSingle(number) + ",");
            parms.Append("?attachpoint" + Convert.ToSingle(number) + ",");
            parms.Append("?item" + Convert.ToSingle(number) + ",");
            parms.Append("?asset" + Convert.ToSingle(number));
            if (outfitName != null)
            {
                // a bot outfit's attachment also records where it comes from and its name (core upgrade 3)
                parms.Append(",?source" + Convert.ToSingle(number) + ",");
                parms.Append("?name" + Convert.ToSingle(number));
            }
            parms.Append(")");

            return parms.ToString();
        }

        public void UpdateUserAttachments(UUID agentID, List<AvatarAttachment> attachments)
        {
            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                using (ITransaction transaction = conn.BeginTransaction())
                {
                    string sql = "delete from avatarattachments where UUID = ?uuid";

                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?uuid", agentID.ToString());

                    conn.QueryNoResults(sql, parms);

                    if (attachments == null || attachments.Count == 0)
                    {
                        transaction.Commit();
                        return;
                    }

                    parms.Clear();
                    sql = "insert into avatarattachments (UUID, attachpoint, item, asset) values ";

                    int number = 0;
                    foreach (AvatarAttachment attachment in attachments)
                    {
                        sql += this.GenerateAttachmentParams(number, null);

                        parms.Add("?uuid" + Convert.ToString(number), agentID.ToString());
                        parms.Add("?attachpoint" + Convert.ToString(number), attachment.AttachPoint);
                        parms.Add("?item" + Convert.ToString(number), attachment.ItemID.ToString());
                        parms.Add("?asset" + Convert.ToString(number), attachment.AssetID.ToString());

                        number++;
                    }

                    conn.QueryNoResults(sql, parms);
                    transaction.Commit();
                }
            }
        }

        /// <summary>The attachment rows of a bot outfit, replaced, on the caller's connection and in its transaction.</summary>
        private void WriteBotAttachments(ISimpleDB conn, UUID agentID, string outfitName, List<AvatarAttachment> attachments)
        {
            string sql = "delete from botattachments where UUID = ?uuid and outfitName = ?outfitName";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?uuid", agentID.ToString());
            parms.Add("?outfitName", outfitName);

            conn.QueryNoResults(sql, parms);

            if (attachments == null || attachments.Count == 0)
                return;

            parms.Clear();
            sql = "insert into botattachments (UUID, outfitName, attachpoint, item, asset, source, name) values ";

            int number = 0;
            foreach (AvatarAttachment attachment in attachments)
            {
                sql += this.GenerateAttachmentParams(number, outfitName);

                parms.Add("?uuid" + Convert.ToString(number), agentID.ToString());
                parms.Add("?outfitName" + Convert.ToString(number), outfitName);
                parms.Add("?attachpoint" + Convert.ToString(number), attachment.AttachPoint);
                parms.Add("?item" + Convert.ToString(number), attachment.ItemID.ToString());
                parms.Add("?asset" + Convert.ToString(number), attachment.AssetID.ToString());
                parms.Add("?source" + Convert.ToString(number), attachment.Source);
                parms.Add("?name" + Convert.ToString(number), attachment.Name ?? String.Empty);

                number++;
            }

            conn.QueryNoResults(sql, parms);
        }

        public override void ResetAttachments(UUID userID)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?uuid"] = userID.ToString();

            using (ISimpleDB conn = _connFactory.GetConnection())
            {
                conn.QueryNoResults(
                    "UPDATE " + m_attachmentsTableName +
                    " SET asset = '00000000-0000-0000-0000-000000000000' WHERE UUID = ?uuid",
                    param);
            }
        }

        public override void LogoutUsers(UUID regionID)
        {
            Dictionary<string, object> param = new Dictionary<string, object>();
            param["?regionID"] = regionID.ToString();
            param["?logoutTime"] = Util.UnixTimeSinceEpoch();

            try
            {
                using (ISimpleDB conn = _connFactory.GetConnection())
                {
                    conn.QueryNoResults(
                         "update " + m_agentsTableName + " SET agentOnline = 0, logoutTime = ?logoutTime " +
                         "where currentRegion = ?regionID and agentOnline != 0",
                         param);
                }
            }
            catch (Exception e)
            {
                m_log.Error(e.ToString());
                return;
            }
        }
    }
}
