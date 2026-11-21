/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using LibreMetaverse;
using log4net;
using System.Reflection;
using Halcyon.Framework;
using Halcyon.Framework.Names;
using Halcyon.Data.SimpleDB;

namespace Halcyon.Region.OptionalModules.Avatar.FlexiGroups
{
    class NativeGroupDataProvider : IGroupDataProvider
    {
        public readonly UUID EVERYONE_ROLEID = UUID.Zero;

        private ConnectionFactory _connectionFactory;

        /// <summary>The time the once-a-minute error line is measured against; a test sets it.</summary>
        internal Func<DateTime> Clock = () => DateTime.UtcNow;

        /// <summary>A test seam: called between the count of a group's bans and the insert, to widen the window the named lock closes.</summary>
        internal Action BetweenBanCountAndInsert;

        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly TimeSpan ErrorLogInterval = TimeSpan.FromMinutes(1);
        private readonly Dictionary<string, DateTime> _lastLogged = new Dictionary<string, DateTime>();

        // Whether a data call on this thread failed to reach the database. The module's actions run on one thread from the
        // request to the reply, so it can tell "the database is down" from "you may not" while the provider keeps returning
        // what it always returned.
        [ThreadStatic]
        private static bool s_connectionFailed;

        // Whether the last CreateGroup on this thread was refused by the look-alike policy (the same thread-bound way the connection failure is told).
        [ThreadStatic]
        private static bool s_nameRefused;

        /// <summary>
        /// The look-alike policy of group names (handoff brief 62, part B item 4): a group's name is unique by skeleton among the groups and is not a reserved pattern. Set by the factory from <c>[NamePolicy]</c>; null (a
        /// test, or the XML-RPC provider, whose service owns its groups) checks nothing.
        /// </summary>
        public NameGuard Names { get; set; }

        /// <summary>Whether <see cref="CreateGroup"/> on this thread refused the name since the last time this was asked: the one answer for every look-alike or reserved name, which says nothing of which.</summary>
        public bool TakeNameRefusal()
        {
            bool refused = s_nameRefused;
            s_nameRefused = false;
            return refused;
        }

        /// <summary>Whether a data call on this thread failed to reach the database since the last time this was asked.</summary>
        public bool TakeConnectionFailure()
        {
            bool failed = s_connectionFailed;
            s_connectionFailed = false;
            return failed;
        }

        private ISimpleDB GetConnection()
        {
            if (_connectionFactory == null) return null;

            try
            {
                return _connectionFactory.GetConnection();
            }
            catch (Exception e)
            {
                s_connectionFailed = true;
                LogConnectionFailure(e);
            }
            return null;
        }

        /// <summary>
        /// One Error line per cause per minute: the exception's type and, for MySQL, its error number. Never the connection string
        /// and never the exception's own text, which can carry a host and a user name.
        /// </summary>
        private void LogConnectionFailure(Exception e)
        {
            string cause = Describe(e);
            DateTime now = Clock();
            lock (_lastLogged)
            {
                DateTime last;
                if (_lastLogged.TryGetValue(cause, out last) && now - last < ErrorLogInterval)
                    return;
                _lastLogged[cause] = now;
            }

            m_log.ErrorFormat("[GROUPS]: The group database cannot be reached ({0}); groups are unavailable until it can be. This line is logged once a minute.", cause);
        }

        private static string Describe(Exception e)
        {
            MySqlConnector.MySqlException mysql = e as MySqlConnector.MySqlException;
            return mysql == null ? e.GetType().Name : e.GetType().Name + ", error " + mysql.Number;
        }

        public NativeGroupDataProvider(ConnectionFactory connectionFactory)
        {
            _connectionFactory = connectionFactory;
        }

        /// <summary>
        /// Opens the database once, at start-up. Throws, with a message that names the setting and the cause and carries no part
        /// of the string, when it cannot.
        /// </summary>
        internal void VerifyConnection(string setting, string connectionString)
        {
            try
            {
                using (ISimpleDB db = _connectionFactory.GetConnection())
                {
                }
            }
            catch (Exception e)
            {
                string hint = connectionString.Contains("SERVER") && connectionString.Contains("DATABASE")
                    ? " It looks like the sample's placeholder." : String.Empty;
                throw new InvalidOperationException(String.Format(
                    "[GROUPS] Groups are enabled but the group database cannot be opened ({0}): {1}.{2} Fix the connection string, or set [Groups] Enabled = false.",
                    setting, Describe(e), hint));
            }

            m_log.Info("[GROUPS]: Testing connection succeeded");
        }

        public int InviteTtlDays { get; set; }
        public int NoticeTtlDays { get; set; }

        // A notice's age is measured by the database's clock, one authority for every region: a region whose clock is wrong can neither hide
        // nor delete a notice by being asked. (The stamp itself is the clock of the region that wrote it.)
        private const string NoticeIsPastItsLife = "osgroupnotice.Timestamp < CAST(UNIX_TIMESTAMP() AS SIGNED) - (?noticeDays * 86400)";
        private const string NoticeIsInItsLife = "osgroupnotice.Timestamp >= CAST(UNIX_TIMESTAMP() AS SIGNED) - (?noticeDays * 86400)";

        /// <summary>
        /// Deletes the invitations and notices that are past their life. Plain DELETE statements on the age alone, so any number of
        /// regions may run them at once and a row that is still good is never touched (ADR 0032, point 3). Ages are the database's own
        /// clock (an invitation's TMStamp is set by MySQL itself).
        /// </summary>
        private const int PurgeBatch = 500;

        /// <summary>
        /// A statement of the form DELETE ... WHERE &lt;age&gt;, run <c>LIMIT 500</c> at a time until a batch is short, so a backlog is not one long statement
        /// holding locks that block (or deadlock with) the inserts of invitations and notices. Each batch is the same safe age test.
        /// </summary>
        private static int DeleteInBatches(ISimpleDB db, string statement, Dictionary<string, object> parms)
        {
            int total = 0;
            int batch;
            int rounds = 0;
            do
            {
                batch = db.QueryNoResults(statement + " LIMIT " + PurgeBatch, parms);
                total += batch;
            }
            while (batch >= PurgeBatch && ++rounds < 100000);
            return total;
        }

        public int DeleteExpired()
        {
            int removed = 0;
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return 0;

                if (InviteTtlDays > 0)
                {
                    removed += DeleteInBatches(db, "DELETE FROM osgroupinvite WHERE TMStamp < DATE_SUB(NOW(), INTERVAL ?days DAY)",
                        new Dictionary<string, object> { { "?days", InviteTtlDays } });
                }

                if (NoticeTtlDays > 0)
                {
                    removed += DeleteInBatches(db, "DELETE FROM osgroupnotice WHERE " + NoticeIsPastItsLife,
                        new Dictionary<string, object> { { "?noticeDays", NoticeTtlDays } });
                }
            }
            return removed;
        }

        #region IGroupDataProvider Members

        public LibreMetaverse.UUID CreateGroup(GroupRequestID requestID, string name, string charter, bool showInList, LibreMetaverse.UUID insigniaID, int membershipFee, bool openEnrollment, bool allowPublish, bool maturePublish, LibreMetaverse.UUID founderID)
        {
            name = GroupText.Name(name);
            charter = GroupText.Body(charter);
            s_nameRefused = false;
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return UUID.Zero;

                UUID groupID = UUID.Random();
                UUID ownerRoleID = UUID.Random();

                // The name's skeleton is checked and recorded in one step before the group is made (a race between two look-alikes is settled by the table's primary key), and released if the group is not made.
                NameGuard names = Names;
                bool claimed = false;
                if (names != null)
                {
                    NameVerdict verdict;
                    try
                    {
                        verdict = names.Admit(NameSet.Group, name, groupID.ToString());
                    }
                    catch (Exception e)
                    {
                        // The name tables cannot be read (core upgrade 20 has not been run, or the database is away): no group is made rather than one the policy could not check.
                        m_log.ErrorFormat("[GROUPS]: The look-alike check of a group name failed ({0}); the group was not created. Run hc-database --upgrade --type core, or set [NamePolicy] Confusables = off", e.GetType().Name);
                        s_connectionFailed = true;
                        return UUID.Zero;
                    }

                    if (names.Refuses(verdict))
                    {
                        s_nameRefused = true;
                        return UUID.Zero;
                    }

                    claimed = names.Mode != ConfusablesMode.Off;
                }
                
                GroupPowers ownerPowers = Constants.OWNER_GROUP_POWERS;

                string query
                    =   "INSERT INTO osgroup " +
                            "(GroupID, Name, Charter, InsigniaID, FounderID, MembershipFee, OpenEnrollment, " +
                                "ShowInList, AllowPublish, MaturePublish, OwnerRoleID) " +
                        "VALUES(?groupid, ?name, ?charter, ?insigniaID, ?founderID, ?membershipFee, " +
                            "?openEnrollment, ?showInList, ?allowPublish, ?maturePublish, ?ownerRoleID)";
                
                Dictionary<string, object> parms = new Dictionary<string,object>();
                parms.Add("?groupid", groupID);
                parms.Add("?name", name);
                parms.Add("?charter", charter);
                parms.Add("?insigniaID", insigniaID);
                parms.Add("?founderID", founderID);
                parms.Add("?membershipFee", membershipFee.ToString());
                parms.Add("?openEnrollment", openEnrollment);
                parms.Add("?showInList", showInList);
                parms.Add("?allowPublish", allowPublish);
                parms.Add("?maturePublish", maturePublish);
                parms.Add("?ownerRoleID", ownerRoleID);

                db.QueryNoResults(query, parms);

                this.AddGroupRole(requestID, groupID, EVERYONE_ROLEID, "Everyone", "Everyone in the group is in the everyone role.", "Member of " + name, (ulong)Constants.DefaultEveryonePowers, true);
                this.AddGroupRole(requestID, groupID, ownerRoleID, "Owners", "Owners of " + name, "Owner of " + name, (ulong) ownerPowers, true);
                if (!this.AddAgentToGroup(requestID, founderID, groupID, ownerRoleID, true))
                {
                    // The founder could not be put in (they are in as many groups as there may be, or the database failed): a group nobody owns is
                    // not left behind. These are the rows made above, by this call's own ids.
                    m_log.WarnFormat("[GROUPS]: {0} could not be made the owner of a new group; it is removed again", founderID);
                    Dictionary<string, object> undo = new Dictionary<string, object> { { "?groupID", groupID } };
                    db.QueryNoResults("DELETE FROM osgrouprolemembership WHERE GroupID = ?groupID", undo);
                    db.QueryNoResults("DELETE FROM osgroupmembership WHERE GroupID = ?groupID", undo);
                    db.QueryNoResults("DELETE FROM osrole WHERE GroupID = ?groupID", undo);
                    db.QueryNoResults("DELETE FROM osgroup WHERE GroupID = ?groupID", undo);
                    if (claimed)
                    {
                        try
                        {
                            names.Release(NameSet.Group, groupID.ToString());
                        }
                        catch (Exception e)
                        {
                            // The creation failed already and answers so; the key stays (halcyon-admin names orphans lists it and names release frees it).
                            m_log.WarnFormat("[GROUPS]: The look-alike key of the group {0} that was not made could not be released ({1}); halcyon-admin names orphans lists it and names release frees it", groupID, e.GetType().Name);
                        }
                    }

                    return UUID.Zero;
                }
                this.SetAgentGroupSelectedRole(db, founderID, groupID, ownerRoleID);
                this.SetAgentActiveGroup(requestID, founderID, groupID);

                return groupID;
            }
        }

        private void SetAgentGroupSelectedRole(ISimpleDB db, LibreMetaverse.UUID agentID, LibreMetaverse.UUID groupID, LibreMetaverse.UUID roleID)
        {
            string query 
                =   "UPDATE osgroupmembership " +
                    "SET SelectedRoleID = ?roleID " +
                    "WHERE AgentID = ?agentID AND GroupID = ?groupID";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?roleID", roleID);
            parms.Add("?agentID", agentID);
            parms.Add("?groupID", groupID);

            db.QueryNoResults(query, parms);
        }

        /// <summary>The powers an agent holds in a group: the union of their roles' (0 for a stranger).</summary>
        private ulong PowersHeldBy(GroupRequestID requestID, LibreMetaverse.UUID agentID, LibreMetaverse.UUID groupID)
        {
            GroupMembershipData membership = GetAgentGroupMembership(requestID, agentID, groupID);
            return membership == null ? 0UL : membership.GroupPowers;
        }

        /// <summary>
        /// What a role's powers become when a sender asks for <paramref name="requested"/>: they may set or clear only the powers they hold themselves, and
        /// every power they do not hold stays as it is (the role's stored powers, or none for a role being made). So a role made by someone who lacks a
        /// power does not have it, and a power cannot be given to a role by someone who could not use it (brief 38 review, item 2).
        /// </summary>
        private static ulong WithinThePowersHeld(ulong requested, ulong stored, ulong held)
        {
            return (requested & held) | (stored & ~held);
        }

        private bool IsOwner(GroupRequestID requestID, LibreMetaverse.UUID agentID, LibreMetaverse.UUID groupID, LibreMetaverse.UUID ownerRoleID)
        {
            using (ISimpleDB db = GetConnection())
            {
                return db != null && IsAgentInRole(db, agentID, groupID, ownerRoleID);
            }
        }

        bool TestForPower(GroupRequestID requestID, LibreMetaverse.UUID agentID, LibreMetaverse.UUID groupID, ulong power)
        {
            GroupMembershipData membershipData = GetAgentGroupMembership(requestID, agentID, groupID);
            if (membershipData == null)
            {
                return false;
            }

            if ((membershipData.GroupPowers & power) == 0)
            {
                return false;
            }

            return true;
        }

        public void UpdateGroup(GroupRequestID requestID, LibreMetaverse.UUID groupID, string charter, bool showInList, LibreMetaverse.UUID insigniaID, int membershipFee, bool openEnrollment, bool allowPublish, bool maturePublish)
        {
            // The viewer's meaning of the powers (roles_constants.h): ChangeIdentity is the charter, insignia, "show in group list", "publish on
            // the web" and "mature"; ChangeOptions (GP_MEMBER_OPTIONS) is open enrollment and the signup fee. A request that changes a field its
            // sender may not change has that field left as it was, and the rest applies.
            charter = GroupText.Body(charter);
            GroupRecord stored = GetGroupRecord(requestID, groupID, null);
            if (stored == null)
                return;

            bool identityChanged = charter != stored.Charter || showInList != stored.ShowInList || insigniaID != stored.GroupPicture
                || allowPublish != stored.AllowPublish || maturePublish != stored.MaturePublish;
            bool optionsChanged = membershipFee != stored.MembershipFee || openEnrollment != stored.OpenEnrollment;

            if (identityChanged && !TestForPower(requestID, requestID.AgentID, groupID, (ulong)GroupPowers.ChangeIdentity))
            {
                m_log.WarnFormat("[GROUPS]: {0} No permission to change the identity of group {1}", requestID.AgentID, groupID);
                charter = stored.Charter; showInList = stored.ShowInList; insigniaID = stored.GroupPicture;
                allowPublish = stored.AllowPublish; maturePublish = stored.MaturePublish;
                identityChanged = false;
            }

            if (optionsChanged && !TestForPower(requestID, requestID.AgentID, groupID, (ulong)GroupPowers.ChangeOptions))
            {
                m_log.WarnFormat("[GROUPS]: {0} No permission to change the enrollment options of group {1}", requestID.AgentID, groupID);
                membershipFee = stored.MembershipFee; openEnrollment = stored.OpenEnrollment;
                optionsChanged = false;
            }

            if (!identityChanged && !optionsChanged)
                return;

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return;

                string query
                    = "UPDATE osgroup " +
                        "SET " +
                        "    Charter = ?charter" +
                        "    , InsigniaID = ?insigniaID" +
                        "    , MembershipFee = ?membershipFee" +
                        "    , OpenEnrollment= ?openEnrollment" +
                        "    , ShowInList    = ?showInList" +
                        "    , AllowPublish  = ?allowPublish" +
                        "    , MaturePublish = ?maturePublish" +
                        " WHERE " +
                        "    GroupID = ?groupID";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?charter", charter);
                parms.Add("?insigniaID", insigniaID);
                parms.Add("?membershipFee", membershipFee);
                parms.Add("?openEnrollment", openEnrollment);
                parms.Add("?showInList", showInList);
                parms.Add("?allowPublish", allowPublish);
                parms.Add("?maturePublish", maturePublish);
                parms.Add("?groupID", groupID);

                db.QueryNoResults(query, parms);
            }
            
        }

        public Halcyon.Framework.GroupRecord GetGroupRecord(GroupRequestID requestID, LibreMetaverse.UUID GroupID, string GroupName)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return null;

                string query =  " SELECT osgroup.GroupID, osgroup.Name, Charter, InsigniaID, FounderID, MembershipFee, " +
                                    "OpenEnrollment, ShowInList, AllowPublish, MaturePublish, OwnerRoleID " +
                                " , count(osrole.RoleID) as GroupRolesCount, count(osgroupmembership.AgentID) as GroupMembershipCount " + 
                                " FROM osgroup " +
                                " LEFT JOIN osrole ON (osgroup.GroupID = osrole.GroupID)" +
                                " LEFT JOIN osgroupmembership ON (osgroup.GroupID = osgroupmembership.GroupID)" +
                                " WHERE ";

                Dictionary<string, object> parms = new Dictionary<string,object>();

                if (GroupID != UUID.Zero)
                {
                    query += " osgroup.GroupID = ?groupID ";
                    parms.Add("?groupID", GroupID);
                }
                else if (!String.IsNullOrEmpty(GroupName))
                {
                    query += " osgroup.Name = ?groupName ";
                    parms.Add("?groupName", GroupName);
                }
                else
                {
                    throw new InvalidOperationException("Group name, or group id must be specified");
                }

                query += " GROUP BY osgroup.GroupID, osgroup.name, charter, insigniaID, founderID, membershipFee, openEnrollment, showInList, allowPublish, maturePublish, ownerRoleID ";

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);

                if (results.Count == 1 && results[0].ContainsKey("GroupID"))
                {
                    return this.MapGroupRecordFromResult(results[0]);
                }

                // string trace = Environment.StackTrace;
                // m_log.WarnFormat("[GROUPS]: GetGroupRecord: Could not find exact match for {0} '{1}':", GroupID, GroupName);
                // m_log.Warn(trace);
                return null;
            }
        }

        private Halcyon.Framework.GroupRecord MapGroupRecordFromResult(Dictionary<string, string> result)
        {
            //osgroup.GroupID, osgroup.Name, Charter, InsigniaID, FounderID, MembershipFee, " +
            //"OpenEnrollment, ShowInList, AllowPublish, MaturePublish, OwnerRoleID

            Halcyon.Framework.GroupRecord record = new Halcyon.Framework.GroupRecord();
            record.GroupID = new UUID(result["GroupID"]);
            record.GroupName = result["Name"];
            record.Charter = result["Charter"];
            record.GroupPicture = new UUID(result["InsigniaID"]);
            record.FounderID = new UUID(result["FounderID"]);
            record.MembershipFee = Int32.Parse(result["MembershipFee"]);
            record.OpenEnrollment = result["OpenEnrollment"] == "1";
            record.ShowInList = result["ShowInList"] == "1";
            record.AllowPublish = result["AllowPublish"] == "1";
            record.MaturePublish = result["MaturePublish"] == "1";
            record.OwnerRoleID = new UUID(result["OwnerRoleID"]);

            return record;
        }

        // Limits on what one group can hold (brief 38 review, item 10). Making a group is not limited (the owner's choice).
        public const int MaximumRolesPerGroup = 50;
        public const int MaximumPendingInvitesPerGroup = 500;
        public const int MaximumNoticesPerGroup = 200;

        public const int MinimumSearchLength = 3;
        public const int MaximumSearchLength = 100;
        public const int MaximumSearchResults = 100;

        /// <summary>
        /// The group search the viewer's Find shows: groups that are shown in the list, whose name or charter contains the text. The text is
        /// text: its % and _ match themselves, nothing in it is a pattern, and a query under three characters (after the spaces are trimmed) finds
        /// nothing, so one packet cannot list every group or make the database evaluate a regular expression a stranger wrote. At most a hundred
        /// are answered (brief 38 review, item 4).
        /// </summary>
        public List<Halcyon.Framework.DirGroupsReplyData> FindGroups(GroupRequestID requestID, string search)
        {
            List<Halcyon.Framework.DirGroupsReplyData> replyData = new List<Halcyon.Framework.DirGroupsReplyData>();

            search = (search ?? String.Empty).Trim();
            if (search.Length > MaximumSearchLength)
                search = search.Substring(0, MaximumSearchLength);
            if (search.Length < MinimumSearchLength)
                return replyData;

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return replyData;

                // ESCAPE '|' and not a backslash: a backslash is itself escaped by the string literal unless the server is told otherwise.
                string query = " SELECT osgroup.GroupID, osgroup.Name, count(osgroupmembership.AgentID) as Members " +
                                " FROM osgroup " +
                                    "LEFT JOIN osgroupmembership ON (osgroup.GroupID = osgroupmembership.GroupID) " +
                                " WHERE osgroup.ShowInList = 1 " +
                                " AND (osgroup.name LIKE ?likeSearch ESCAPE '|' OR osgroup.charter LIKE ?likeSearch ESCAPE '|') " +
                                " GROUP BY osgroup.GroupID, osgroup.Name " +
                                " ORDER BY osgroup.Name " +
                                " LIMIT " + MaximumSearchResults;

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?likeSearch", "%" + search.Replace("|", "||").Replace("%", "|%").Replace("_", "|_") + "%");

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                foreach (Dictionary<string, string> result in results)
                {
                    replyData.Add(MapGroupReplyDataFromResult(result));
                }
            }

            return replyData;
        }

        private Halcyon.Framework.DirGroupsReplyData MapGroupReplyDataFromResult(Dictionary<string, string> result)
        {
            Halcyon.Framework.DirGroupsReplyData replyData = new Halcyon.Framework.DirGroupsReplyData();
            replyData.groupID = new UUID(result["GroupID"]);
            replyData.groupName = result["Name"];
            replyData.members = Int32.Parse(result["Members"]);

            return replyData;
        }

        public List<Halcyon.Framework.GroupMembersData> GetGroupMembers(GroupRequestID requestID, LibreMetaverse.UUID GroupID, bool ownersOnly)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return new List<Halcyon.Framework.GroupMembersData>();

                string query = " SELECT osgroupmembership.AgentID" +
                                " , osgroupmembership.Contribution, osgroupmembership.ListInProfile, osgroupmembership.AcceptNotices" +
                                " , osgroupmembership.SelectedRoleID, osrole.Title" +
                                " , CASE WHEN OwnerRoleMembership.AgentID IS NOT NULL THEN 1 ELSE 0 END AS IsOwner " +
                                " , agents.agentOnline AS OnlineStatus, agents.logoutTime as LastLogout " +
                                " FROM osgroup JOIN osgroupmembership ON (osgroup.GroupID = osgroupmembership.GroupID)" +
                                "              JOIN osrole ON (osgroupmembership.SelectedRoleID = osrole.RoleID AND osgroupmembership.GroupID = osrole.GroupID)" +
                                "              JOIN osrole AS OwnerRole ON (osgroup.OwnerRoleID  = OwnerRole.RoleID AND osgroup.GroupID  = OwnerRole.GroupID)" +
                                "         LEFT JOIN osgrouprolemembership AS OwnerRoleMembership ON (osgroup.OwnerRoleID       = OwnerRoleMembership.RoleID " +
                                                                              " AND (osgroup.GroupID           = OwnerRoleMembership.GroupID) " +
                                                                              " AND (osgroupmembership.AgentID = OwnerRoleMembership.AgentID))" +
                                " INNER JOIN agents ON agents.uuid = osgroupmembership.AgentID " +
                                " WHERE osgroup.GroupID = ?groupID ";
                
                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?groupID", GroupID);

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);

                //map the group member data first into a dict so that it'll be easy to search to fill
                //the agent powers
                Dictionary<string, Halcyon.Framework.GroupMembersData> memberData = new Dictionary<string, Halcyon.Framework.GroupMembersData>();
                foreach (Dictionary<string, string> result in results)
                {
                    GroupMembersData member = this.MapGroupMemberFromResult(result);
                    if (member.IsOwner || !ownersOnly)
                        memberData.Add(result["AgentID"], member);
                }


                //now, assign the agent powers returned
                query = " SELECT BIT_OR(osrole.Powers) AS AgentPowers, osgrouprolemembership.AgentID " +
                        " FROM osgrouprolemembership " +
                            "JOIN osrole ON (osgrouprolemembership.GroupID = osrole.GroupID AND osgrouprolemembership.RoleID = osrole.RoleID) " +
                        " WHERE osgrouprolemembership.GroupID = ?groupID " +
                        " GROUP BY osgrouprolemembership.AgentID ";

                results = db.QueryWithResults(query, parms);
                foreach (Dictionary<string, string> result in results)
                {
                    if (memberData.ContainsKey(result["AgentID"]))
                    {
                        Halcyon.Framework.GroupMembersData currMemberData = memberData[result["AgentID"]];
                        currMemberData.AgentPowers = ulong.Parse(result["AgentPowers"]);
                        memberData[result["AgentID"]] = currMemberData;
                    }
                }

                return new List<Halcyon.Framework.GroupMembersData>(memberData.Values);
            }
        }

        private Halcyon.Framework.GroupMembersData MapGroupMemberFromResult(Dictionary<string, string> result)
        {
            //SELECT osgroupmembership.AgentID" +
            //" , osgroupmembership.Contribution, osgroupmembership.ListInProfile, osgroupmembership.AcceptNotices" +
            //" , osgroupmembership.SelectedRoleID, osrole.Title
            
            Halcyon.Framework.GroupMembersData membersData = new Halcyon.Framework.GroupMembersData();
            membersData.AgentID = new UUID(result["AgentID"]);
            membersData.Contribution = Int32.Parse(result["Contribution"]);
            membersData.ListInProfile = result["ListInProfile"] == "1";
            membersData.AcceptNotices = result["AcceptNotices"] == "1";
            membersData.Title = result["Title"];
            membersData.IsOwner = result["IsOwner"] == "1";
            membersData.OnlineStatus = result["OnlineStatus"] == "1";
            membersData.LastLogout = UInt32.Parse(result["LastLogout"]);

            return membersData;
        }

        public bool AddGroupRole(GroupRequestID requestID, LibreMetaverse.UUID groupID, LibreMetaverse.UUID roleID, string name, 
            string description, string title, ulong powers, bool skipPermissionTests)
        {
            name = GroupText.Name(name);
            description = GroupText.Name(description);
            title = GroupText.Name(title);

            if (!skipPermissionTests)
            {
                if (!TestForPower(requestID, requestID.AgentID, groupID, (ulong)GroupPowers.CreateRole))
                {
                    m_log.WarnFormat("[GROUPS]: {0} No permission to add group roles", requestID.AgentID);
                    return false;
                }

                if (GetGroupRoles(requestID, groupID).Count >= MaximumRolesPerGroup)
                {
                    m_log.WarnFormat("[GROUPS]: {0} Group {1} already has {2} roles; no more are made", requestID.AgentID, groupID, MaximumRolesPerGroup);
                    return false;
                }

                // A role is made with the powers its maker holds and no more (the rest of the request applies).
                ulong trimmed = WithinThePowersHeld(powers, 0, PowersHeldBy(requestID, requestID.AgentID, groupID));
                if (trimmed != powers)
                    m_log.WarnFormat("[GROUPS]: {0} asked for powers they do not hold in a new role of group {1}; they are left out", requestID.AgentID, groupID);
                powers = trimmed;
            }

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                string query
                    =   "INSERT INTO osrole (GroupID, RoleID, Name, Description, Title, Powers) " +
                        "VALUES(?groupID, ?roleID, ?name, ?desc, ?title, ?powers)";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?groupID", groupID);
                parms.Add("?roleID", roleID);
                parms.Add("?name", name);
                parms.Add("?desc", description);
                parms.Add("?title", title);
                parms.Add("?powers", powers);

                db.QueryNoResults(query, parms);
            }

            return true;
        }

        public bool UpdateGroupRole(GroupRequestID requestID, LibreMetaverse.UUID groupID, LibreMetaverse.UUID roleID, 
            string name, string description, string title, ulong powers)
        {
            if (name != null) name = GroupText.Name(name);
            if (description != null) description = GroupText.Name(description);
            if (title != null) title = GroupText.Name(title);

            // The viewer's meaning (roles_constants.h): RoleProperties changes a role's name, title and description; ChangeActions changes what the
            // role may do. Each part of a request is applied only when its sender has that power, and only when it is a change.
            List<GroupRolesData> roles = GetGroupRoles(requestID, groupID);
            int found = roles.FindIndex(r => r.RoleID == roleID);
            if (found < 0)
                return false;
            GroupRolesData stored = roles[found];

            bool dataChanged = (name != null && name != stored.Name) || (description != null && description != stored.Description) || (title != null && title != stored.Title);

            // What may change is the powers the sender holds; the others stay as they are. The Owners role's powers are the owners' to change.
            ulong newPowers = WithinThePowersHeld(powers, stored.Powers, PowersHeldBy(requestID, requestID.AgentID, groupID));
            bool powersChanged = newPowers != stored.Powers;
            if (powersChanged && roleID != EVERYONE_ROLEID)
            {
                GroupRecord group = GetGroupRecord(requestID, groupID, null);
                if (group != null && roleID == group.OwnerRoleID && !IsOwner(requestID, requestID.AgentID, groupID, group.OwnerRoleID))
                {
                    m_log.WarnFormat("[GROUPS]: {0} Only an owner may change what the Owners role of group {1} may do", requestID.AgentID, groupID);
                    powersChanged = false;
                }
            }

            if (dataChanged && !TestForPower(requestID, requestID.AgentID, groupID, (ulong)GroupPowers.RoleProperties))
            {
                m_log.WarnFormat("[GROUPS]: {0} No permission to change the name, title or description of a role of group {1}", requestID.AgentID, groupID);
                dataChanged = false;
            }

            if (powersChanged && !TestForPower(requestID, requestID.AgentID, groupID, (ulong)GroupPowers.ChangeActions))
            {
                m_log.WarnFormat("[GROUPS]: {0} No permission to change what a role of group {1} may do", requestID.AgentID, groupID);
                powersChanged = false;
            }

            if (!dataChanged && !powersChanged)
                return false;

            string query = "UPDATE osrole SET RoleID = ?roleID ";

            Dictionary<string, object> parms = new Dictionary<string,object>();

            if (dataChanged && name != null)
            {
                query += ", Name = ?name ";
                parms.Add("?name", name);
            }

            if (dataChanged && description != null)
            {
                query += ", Description = ?description ";
                parms.Add("?description", description);
            }

            if (dataChanged && title != null)
            {
                query += ", Title = ?title ";
                parms.Add("?title", title);
            }

            if (powersChanged)
            {
                query += ", Powers = ?powers ";
                parms.Add("?powers", newPowers);
            }
            
            query += " WHERE GroupID = ?groupID AND RoleID = ?roleID";
            parms.Add("?groupID", groupID);
            parms.Add("?roleID", roleID);

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                return db.QueryNoResults(query, parms) > 0;
            }
        }

        public bool RemoveGroupRole(GroupRequestID requestID, LibreMetaverse.UUID groupID, LibreMetaverse.UUID roleID)
        {
            if (!TestForPower(requestID, requestID.AgentID, groupID, (ulong)GroupPowers.DeleteRole))
            {
                m_log.WarnFormat("[GROUPS]: {0} No permission to remove group roles", requestID.AgentID);
                return false;
            }

            // Every member is in the Everyone role, and the group's owners are the Owners role: a group without either has nobody it can be run by.
            GroupRecord group = GetGroupRecord(requestID, groupID, null);
            if (group == null || roleID == EVERYONE_ROLEID || roleID == group.OwnerRoleID)
            {
                m_log.WarnFormat("[GROUPS]: {0} Cannot remove the Everyone or Owners role of group {1}", requestID.AgentID, groupID);
                return false;
            }

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                Dictionary<string, object> parms = new Dictionary<string,object>();
                parms.Add("?groupID", groupID);
                parms.Add("?roleID", roleID);

                // One transaction: a role is never half gone (members still in it, a title pointing at it, an invitation to it that can be accepted).
                using (ITransaction transaction = db.BeginTransaction())
                {
                    db.QueryNoResults("DELETE FROM osgrouprolemembership WHERE GroupID = ?groupID AND RoleID = ?roleID", parms);
                    db.QueryNoResults("UPDATE osgroupmembership SET SelectedRoleID = '" + EVERYONE_ROLEID.ToString() + "' WHERE GroupID = ?groupID AND SelectedRoleID = ?roleID", parms);
                    db.QueryNoResults("DELETE FROM osgroupinvite WHERE GroupID = ?groupID AND RoleID = ?roleID", parms);
                    bool removed = db.QueryNoResults("DELETE FROM osrole WHERE GroupID = ?groupID AND RoleID = ?roleID", parms) > 0;
                    transaction.Commit();
                    return removed;
                }
            }
        }

        public List<Halcyon.Framework.GroupRolesData> GetGroupRoles(GroupRequestID requestID, LibreMetaverse.UUID GroupID)
        {
            List<Halcyon.Framework.GroupRolesData> foundRoles = new List<Halcyon.Framework.GroupRolesData>();

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return foundRoles;

                string query 
                    =   " SELECT osrole.RoleID, osrole.Name, osrole.Title, osrole.Description, osrole.Powers, " +
                            " count(osgrouprolemembership.AgentID) as Members " +
                        " FROM osrole " +
                            " LEFT JOIN osgrouprolemembership ON (osrole.GroupID = osgrouprolemembership.GroupID " +
                                " AND osrole.RoleID = osgrouprolemembership.RoleID) " +
                        " WHERE osrole.GroupID = ?groupID " +
                        " GROUP BY osrole.RoleID, osrole.Name, osrole.Title, osrole.Description, osrole.Powers ";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?groupID", GroupID);

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                foreach (Dictionary<string, string> result in results)
                {
                    foundRoles.Add(this.MapGroupRolesDataFromResult(result));
                }

            }

            return foundRoles;
        }

        private Halcyon.Framework.GroupRolesData MapGroupRolesDataFromResult(Dictionary<string, string> result)
        {
            //osrole.RoleID, osrole.Name, osrole.Title, osrole.Description, osrole.Powers, " +
            //count(osgrouprolemembership.AgentID) as Members

            Halcyon.Framework.GroupRolesData rolesData = new Halcyon.Framework.GroupRolesData();
            rolesData.RoleID = new UUID(result["RoleID"]);
            rolesData.Name = result["Name"];
            rolesData.Title = result["Title"];
            rolesData.Description = result["Description"];
            rolesData.Powers = ulong.Parse(result["Powers"]);

            if (result.ContainsKey("Members"))
            {
                rolesData.Members = Int32.Parse(result["Members"]);
            }
            
            return rolesData;
        }

        public List<UUID> GetGroupMembersWithRole(GroupRequestID requestID, UUID GroupID, UUID RoleID)
        {
            string query = " SELECT * FROM osgrouprolemembership WHERE GroupID = ?groupID AND RoleID = ?roleID";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?groupID", GroupID);
            parms.Add("?roleID", RoleID);

            List<UUID> roleMembersData = new List<UUID>();
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return roleMembersData;

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                foreach (Dictionary<string, string> result in results)
                    roleMembersData.Add(new UUID(result["AgentID"]));
            }
            return roleMembersData;
        }

        public List<Halcyon.Framework.GroupRoleMembersData> GetGroupRoleMembers(GroupRequestID requestID, LibreMetaverse.UUID GroupID)
        {
            string query
                =   " SELECT osrole.RoleID, osgrouprolemembership.AgentID " +
                    " FROM osrole " +
                        " INNER JOIN osgrouprolemembership ON (osrole.GroupID = osgrouprolemembership.GroupID " +
                            " AND osrole.RoleID = osgrouprolemembership.RoleID)" +
                    " WHERE osrole.GroupID = ?groupID";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?groupID", GroupID);
            List<Halcyon.Framework.GroupRoleMembersData> foundMembersData = new List<Halcyon.Framework.GroupRoleMembersData>();

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return foundMembersData;

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                foreach (Dictionary<string, string> result in results)
                {
                    foundMembersData.Add(this.MapFoundMembersDataFromResult(result));
                }
            }

            return foundMembersData;
        }

        private Halcyon.Framework.GroupRoleMembersData MapFoundMembersDataFromResult(Dictionary<string, string> result)
        {
            Halcyon.Framework.GroupRoleMembersData mappedData = new Halcyon.Framework.GroupRoleMembersData();
            mappedData.MemberID = new UUID(result["AgentID"]);
            mappedData.RoleID = new UUID(result["RoleID"]);

            return mappedData;
        }

        private void DoInsertGroupMembership(ISimpleDB db, LibreMetaverse.UUID agentID, LibreMetaverse.UUID groupID, LibreMetaverse.UUID roleID)
        {
            string qInsMembership =
                "INSERT INTO osgroupmembership (GroupID, AgentID, Contribution, ListInProfile, AcceptNotices, SelectedRoleID) " +
                "VALUES (?groupID,?agentID, 0, 1, 1,?roleID)";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?agentID", agentID);
            parms.Add("?groupID", groupID);
            parms.Add("?roleID", roleID);

            db.QueryNoResults(qInsMembership, parms);
        }

        private bool IsAgentMemberOfGroup(ISimpleDB db, LibreMetaverse.UUID agentID, LibreMetaverse.UUID groupID)
        {
            // If the caller intends to allow a group operation for a null group ID (e.g. ActivateGroup),
            // then the caller is the one that needs to check that case and support it.
            if (groupID == UUID.Zero)
                return false;   // don't bother making the DB call

            string qIsAgentMember =
                    "SELECT count(AgentID) AS isMember " +
                    "FROM osgroupmembership " +
                    "WHERE AgentID = ?agentID AND GroupID = ?groupID";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?agentID", agentID);
            parms.Add("?groupID", groupID);

            List<Dictionary<string, string>> isAgentMemberResults = db.QueryWithResults(qIsAgentMember, parms);

            if (isAgentMemberResults.Count == 0)
            {
                //this shouldnt happen
                m_log.Error("[GROUPS]: IsAgentMemberOfGroup: Expected at least one record");
                return false;
            }
            if (Convert.ToInt32(isAgentMemberResults[0]["isMember"]) > 0)
            {
                return true;
            }
            return false;
        }

        public bool IsAgentInGroup(UUID groupID, UUID agentID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                return IsAgentMemberOfGroup(db, agentID, groupID);
            }
        }

        private bool AgentHasBeenInvitedToGroup(UUID AgentID, UUID GroupID, UUID RoleID)
        {
            string query
                = "SELECT COUNT(*) as C " +
                    "FROM osgroupinvite " +
                    "WHERE GroupID = ?groupID AND RoleID = ?roleID AND AgentID = ?agentID " +
                    "AND (?days <= 0 OR TMStamp >= DATE_SUB(NOW(), INTERVAL ?days DAY))";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?groupID", GroupID);
            parms.Add("?roleID", RoleID);
            parms.Add("?agentID", AgentID);
            parms.Add("?days", InviteTtlDays);

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                if (results.Count == 0)
                {
                    return false;
                }

                if (Convert.ToInt32(results[0]["C"]) > 0)
                {
                    return true;
                }

                return false;
            }
        }

        private bool AgentCanJoinGroup(GroupRequestID requestID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID, LibreMetaverse.UUID RoleID)
        {
            GroupRecord record = GetGroupRecord(requestID, GroupID, null);
            if (record == null)
            {
                return false;
            }

            //is the group open enrollment?
            if (record.OpenEnrollment && RoleID == EVERYONE_ROLEID)
            {
                return true;
            }

            //has the agent been invited?
            if (this.AgentHasBeenInvitedToGroup(AgentID, GroupID, RoleID))
            {
                return true;
            }

            //no way, agent can't join
            return false;
        }

        public bool AddAgentToGroup(GroupRequestID requestID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID, 
            LibreMetaverse.UUID RoleID, bool skipPermissionTests)
        {
            if (GroupID == UUID.Zero)
                return false;   // not a valid group

            // A group's ban holds against every way in, an invitation that skips the other checks included (docs/groups.md "The ban list").
            if (IsAgentBanned(GroupID, AgentID))
            {
                m_log.WarnFormat("[GROUPS]: {0} is banned from group {1} and was not added", AgentID, GroupID);
                return false;
            }

            if (!skipPermissionTests)
            {
                if (!AgentCanJoinGroup(requestID, AgentID, GroupID, RoleID))
                {
                    m_log.WarnFormat("[GROUPS]: {0} No permission to join group {1}", AgentID, GroupID);
                    return false;
                }
            }

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                uint numGroups = GetAgentGroupCount(AgentID);
                if (numGroups >= Constants.MaxGroups)
                {
                    m_log.WarnFormat("[GROUPS]: {0} Already in {1} groups, cannot join group {2}", AgentID, numGroups, GroupID);
                    return false;
                }

                if (!IsAgentMemberOfGroup(db, AgentID, GroupID))
                {
                    this.DoInsertGroupMembership(db, AgentID, GroupID, RoleID);
                }

                //add to everyone role
                this.AddAgentToGroupRole(requestID, requestID.AgentID, AgentID, GroupID, EVERYONE_ROLEID, true);

                if (RoleID != EVERYONE_ROLEID)
                {
                    //specified role
                    this.AddAgentToGroupRole(requestID, requestID.AgentID, AgentID, GroupID, RoleID, true);
                }
            }

            return true;
        }

        public int RemoveAgentFromGroup(GroupRequestID requestID, LibreMetaverse.UUID RequesterID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID)
        {
            // Extra check needed for group owner removals - cannot remove the Owner role unless you are the user
            GroupRecord groupRec = GetGroupRecord(requestID, GroupID, null);
            if (groupRec == null) return (int)Constants.GenericReturnCodes.PARAMETER;

            // Is this the last owner in a group? Don't let group managers shoot themselves in the foot.
            List<UUID> groupOwners = GetGroupMembersWithRole(requestID, GroupID, groupRec.OwnerRoleID);
            if (groupOwners.Contains(AgentID))
            {
                // Sorry Dave, I can't allow you to remove yourself if you are the only owner.
                if (groupOwners.Count < 2)
                {
                    m_log.WarnFormat("[GROUPS]: {0} Cannot remove the only owner {1} in group {2}", RequesterID, AgentID, GroupID);
                    return (int)Constants.GenericReturnCodes.PERMISSION;
                }
                // An owner can only be removed by themselves...
                if (RequesterID != AgentID)
                {
                    m_log.WarnFormat("[GROUPS]: {0} Cannot remove owner {1} of group {2}", RequesterID, AgentID, GroupID);
                    return (int)Constants.GenericReturnCodes.PERMISSION;
                }
            }

            //user can always remove themselves from a group so skip tests in that case
            if (RequesterID != AgentID)
            {
                if (!this.TestForPower(requestID, RequesterID, GroupID, (ulong)GroupPowers.Eject))
                {
                    m_log.WarnFormat("[GROUPS]: {0} No permission to remove {1} from group {2}", RequesterID, AgentID, GroupID);
                    return (int)Constants.GenericReturnCodes.PERMISSION;
                }
            }

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return (int)Constants.GenericReturnCodes.ERROR;

                if (!IsAgentMemberOfGroup(db, AgentID, GroupID))
                {
                    m_log.WarnFormat("[GROUPS]: {0} Cannot remove non-member {1} from group {2}", requestID.AgentID, AgentID, GroupID);
                    return (int)Constants.GenericReturnCodes.PERMISSION;
                }

                string query =  " UPDATE osagent " +
                                " SET ActiveGroupID = '" + UUID.Zero.ToString() + "' " +
                                " WHERE AgentID = ?agentID AND ActiveGroupID = ?groupID";

                Dictionary<string, object> parms = new Dictionary<string,object>();
                parms.Add("?agentID", AgentID);
                parms.Add("?groupID", GroupID);


                db.QueryNoResults(query, parms);
                
                query = " DELETE FROM osgroupmembership " +
                        " WHERE AgentID = ?agentID AND GroupID = ?groupID";
              
                db.QueryNoResults(query, parms);
               
                query = " DELETE FROM osgrouprolemembership " +
                        " WHERE AgentID = ?agentID AND GroupID = ?groupID";

                db.QueryNoResults(query, parms);
            }

            return (int)Constants.GenericReturnCodes.SUCCESS;
        }

        public int AddAgentToGroupInvite(GroupRequestID requestID, LibreMetaverse.UUID inviterID, LibreMetaverse.UUID inviteID, LibreMetaverse.UUID groupID, 
            LibreMetaverse.UUID roleID, LibreMetaverse.UUID agentID, out string reason)
        {
            if (!this.TestForPower(requestID, inviterID, groupID, (ulong)GroupPowers.Invite))
            {
                m_log.WarnFormat("[GROUPS]: {0} No permission to invite {1} to group {2}", inviterID, agentID, groupID);
                reason = "You do not have permission to invite others into that group.";
                return (int)Constants.GenericReturnCodes.PERMISSION;
            }

            if (roleID != EVERYONE_ROLEID)
            {
                if (!CanAddAgentToRole(requestID, inviterID, agentID, groupID, roleID, false))
                {
                    m_log.WarnFormat("[GROUPS]: {0} No permission to assign new role for user {1} in group {2}.", inviterID, agentID, groupID);
                    reason = "You do not have permission to invite others into that group role.";
                    return (int)Constants.GenericReturnCodes.PERMISSION;
                }
            }

            if (IsAgentBanned(groupID, agentID))
            {
                reason = "That resident cannot be invited to the group.";   // neutral: an inviter without the ban power must not learn that a ban exists
                return (int)Constants.GenericReturnCodes.PERMISSION;
            }

            // A group does not hold more invitations than it has had time to answer or expire (the invitee's own, if any, is replaced below).
            using (ISimpleDB counting = GetConnection())
            {
                if (counting != null)
                {
                    List<Dictionary<string, string>> pending = counting.QueryWithResults("SELECT COUNT(*) AS Pending FROM osgroupinvite WHERE GroupID = ?groupID AND AgentID <> ?agentID",
                        new Dictionary<string, object> { { "?groupID", groupID }, { "?agentID", agentID } });
                    if (pending.Count > 0 && Int64.Parse(pending[0]["Pending"]) >= MaximumPendingInvitesPerGroup)
                    {
                        m_log.WarnFormat("[GROUPS]: Group {0} has {1} pending invitations; {2}'s was refused", groupID, MaximumPendingInvitesPerGroup, inviterID);
                        reason = "This group already has " + MaximumPendingInvitesPerGroup + " pending invitations (the most there can be). Try again when some have been answered or have expired.";
                        return (int)Constants.GenericReturnCodes.ERROR;
                    }
                }
            }

            // In case they didn't get the IM or just closed it, offer them the invite again even if it's redundant.
            // if (AgentHasBeenInvitedToGroup(agentID, groupID, roleID))
            //    return (int)Constants.GenericReturnCodes.NOCHANGE;  // redundant request

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                {
                    reason = "MySQL connection failed";
                    return (int)Constants.GenericReturnCodes.ERROR;
                }

                if (IsAgentMemberOfGroup(db, agentID, groupID))
                {
                    // The target user is already a member of the group. See if they are already in that role.
                    if (roleID == EVERYONE_ROLEID)
                    {
                        reason = "That user is already a member of the group.";
                        return (int)Constants.GenericReturnCodes.NOCHANGE;   // redundant request
                    }
                    // See if they are already in that role.
                    if (IsAgentInRole(db, agentID, groupID, roleID))
                    {
                        reason = "The user is already in that group with that role.";
                        return (int)Constants.GenericReturnCodes.NOCHANGE;   // redundant request
                    }

                    // Otherwise, add the specified role.
                    AddAgentToGroupRole(requestID, inviterID, agentID, groupID, roleID, true);
                    reason = "The user has been assigned an additional new group role.";
                    return (int)Constants.GenericReturnCodes.SUCCESS;   // agent's group membership updated with specified role
                }

                // Remove any existing invites for this agent to this group
                string query =  " DELETE FROM osgroupinvite" +
                                " WHERE osgroupinvite.AgentID = ?agentID AND osgroupinvite.GroupID = ?groupID";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?agentID", agentID);
                parms.Add("?groupID", groupID);

                db.QueryNoResults(query, parms);
               
                // Add new invite for this agent to this group for the specifide role
                query =     " INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) " +
                            " VALUES (?inviteID, ?groupID, ?roleID, ?agentID)";

                parms.Add("?inviteID", inviteID);
                parms.Add("?roleID", roleID);

                db.QueryNoResults(query, parms);
            }

            reason = "The user has been invited into the group.";
            return (int)Constants.GenericReturnCodes.SUCCESS;
        }

        public GroupInviteInfo GetAgentToGroupInvite(GroupRequestID requestID, LibreMetaverse.UUID inviteID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return null;

                // Expired is worked out by the database, which stamped the row.
                string query =  " SELECT GroupID, RoleID, InviteID, AgentID, " +
                                " (?days > 0 AND TMStamp < DATE_SUB(NOW(), INTERVAL ?days DAY)) AS Expired FROM osgroupinvite" +
                                " WHERE osgroupinvite.InviteID = ?inviteID";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?inviteID", inviteID);
                parms.Add("?days", InviteTtlDays);

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                if (results.Count == 1)
                {
                    return this.MapGroupInviteInfoFromResult(results[0]);
                }
                else
                {
                    return null;
                }
            }
        }

        public GroupInviteInfo GetAgentInviteToGroup(GroupRequestID requestID, LibreMetaverse.UUID agentID, LibreMetaverse.UUID groupID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return null;

                // Expired is worked out by the database, which stamped the row. A group holds one invitation for an agent (AddAgentToGroupInvite replaces any), so the newest if there were ever two.
                string query =  " SELECT GroupID, RoleID, InviteID, AgentID, " +
                                " (?days > 0 AND TMStamp < DATE_SUB(NOW(), INTERVAL ?days DAY)) AS Expired FROM osgroupinvite" +
                                " WHERE osgroupinvite.AgentID = ?agentID AND osgroupinvite.GroupID = ?groupID ORDER BY TMStamp DESC LIMIT 1";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?agentID", agentID);
                parms.Add("?groupID", groupID);
                parms.Add("?days", InviteTtlDays);

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                return results.Count == 1 ? this.MapGroupInviteInfoFromResult(results[0]) : null;
            }
        }

        #region The ban list (core upgrade 18, docs/groups.md)

        private static bool NoSuchTable(Exception e)
        {
            return e is MySqlConnector.MySqlException mysql && mysql.Number == 1146;
        }

        public bool GroupBansAvailable()
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                List<Dictionary<string, string>> rows = db.QueryWithResults("SELECT COUNT(*) AS n FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = 'group_bans'");
                return rows.Count > 0 && Int64.Parse(rows[0]["n"]) > 0;
            }
        }

        /// <summary>
        /// A group database that has not had core upgrade 18 has no bans (it is not an error to join); any other failure reads as banned, so that a failing database is never a way past a ban, and
        /// is recorded as a database failure (the resident is told groups are unavailable).
        /// </summary>
        public bool IsAgentBanned(LibreMetaverse.UUID groupID, LibreMetaverse.UUID agentID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return true;

                try
                {
                    List<Dictionary<string, string>> rows = db.QueryWithResults("SELECT COUNT(*) AS n FROM group_bans WHERE group_id = ?groupID AND agent_id = ?agentID",
                        new Dictionary<string, object> { { "?groupID", groupID }, { "?agentID", agentID } });
                    return rows.Count > 0 && Int64.Parse(rows[0]["n"]) > 0;
                }
                catch (Exception e)
                {
                    if (NoSuchTable(e))
                        return false;

                    s_connectionFailed = true;
                    LogConnectionFailure(e);
                    return true;
                }
            }
        }

        public List<GroupBanEntry> GetGroupBans(LibreMetaverse.UUID groupID)
        {
            List<GroupBanEntry> bans = new List<GroupBanEntry>();
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    throw new GroupBansUnavailableException();

                try
                {
                    foreach (Dictionary<string, string> row in db.QueryWithResults("SELECT agent_id, banned_at FROM group_bans WHERE group_id = ?groupID ORDER BY banned_at, agent_id",
                        new Dictionary<string, object> { { "?groupID", groupID } }))
                    {
                        if (UUID.TryParse(row["agent_id"], out UUID agent))
                            bans.Add(new GroupBanEntry { AgentID = agent, BannedAt = Int64.Parse(row["banned_at"]) });
                    }
                }
                catch (Exception e)
                {
                    // A database without the table has no bans; any other failure is not "an empty list" (the viewer would show it as one).
                    if (NoSuchTable(e))
                        return bans;

                    s_connectionFailed = true;
                    LogConnectionFailure(e);
                    throw new GroupBansUnavailableException();
                }
            }

            return bans;
        }

        public GroupBanResult AddGroupBan(LibreMetaverse.UUID groupID, LibreMetaverse.UUID agentID, LibreMetaverse.UUID bannedBy, int maxBans)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return GroupBanResult.Unavailable;

                Dictionary<string, object> parms = new Dictionary<string, object>
                {
                    { "?groupID", groupID }, { "?agentID", agentID }, { "?by", bannedBy }, { "?lockName", "halcyon:group-bans:" + groupID },
                };

                try
                {
                    // The count and the insert are one step under a lock on the group (a named MySQL lock, held by this connection): the limit is exact whatever number of regions race for the last places.
                    List<Dictionary<string, string>> got = db.QueryWithResults("SELECT GET_LOCK(?lockName, 5) AS locked", parms);
                    if (got.Count == 0 || got[0]["locked"] != "1")
                        return GroupBanResult.Unavailable;

                    try
                    {
                        List<Dictionary<string, string>> there = db.QueryWithResults("SELECT COUNT(*) AS n FROM group_bans WHERE group_id = ?groupID AND agent_id = ?agentID", parms);
                        if (Int64.Parse(there[0]["n"]) > 0)
                            return GroupBanResult.AlreadyBanned;

                        List<Dictionary<string, string>> count = db.QueryWithResults("SELECT COUNT(*) AS n FROM group_bans WHERE group_id = ?groupID", parms);
                        if (Int64.Parse(count[0]["n"]) >= maxBans)
                            return GroupBanResult.ListFull;

                        BetweenBanCountAndInsert?.Invoke();
                        db.QueryNoResults("INSERT INTO group_bans (group_id, agent_id, banned_at, banned_by) VALUES (?groupID, ?agentID, UNIX_TIMESTAMP(), ?by)", parms);
                        return GroupBanResult.Added;
                    }
                    finally
                    {
                        db.QueryWithResults("SELECT RELEASE_LOCK(?lockName) AS released", parms);
                    }
                }
                catch (Exception e)
                {
                    s_connectionFailed = true;
                    LogConnectionFailure(e);
                    return GroupBanResult.Unavailable;
                }
            }
        }

        public bool RemoveGroupBan(LibreMetaverse.UUID groupID, LibreMetaverse.UUID agentID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    throw new GroupBansUnavailableException();

                try
                {
                    return db.QueryNoResults("DELETE FROM group_bans WHERE group_id = ?groupID AND agent_id = ?agentID", new Dictionary<string, object> { { "?groupID", groupID }, { "?agentID", agentID } }) > 0;
                }
                catch (Exception e)
                {
                    s_connectionFailed = true;
                    LogConnectionFailure(e);
                    throw new GroupBansUnavailableException();
                }
            }
        }

        #endregion

        private GroupInviteInfo MapGroupInviteInfoFromResult(Dictionary<string, string> result)
        {
            GroupInviteInfo inviteInfo = new GroupInviteInfo();
            inviteInfo.AgentID = new UUID(result["AgentID"]);
            inviteInfo.GroupID = new UUID(result["GroupID"]);
            inviteInfo.InviteID = new UUID(result["InviteID"]);
            inviteInfo.RoleID = new UUID(result["RoleID"]);
            inviteInfo.Expired = result["Expired"] == "1" || String.Equals(result["Expired"], "true", StringComparison.OrdinalIgnoreCase);

            return inviteInfo;
        }

        public bool TakeAgentToGroupInvite(GroupRequestID requestID, LibreMetaverse.UUID inviteID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                try
                {
                    // The row count is the answer: the one call that deletes the row is the one that answers the invitation.
                    return db.QueryNoResults("DELETE FROM osgroupinvite WHERE osgroupinvite.InviteID = ?inviteID", new Dictionary<string, object> { { "?inviteID", inviteID } }) > 0;
                }
                catch (Exception e)
                {
                    s_connectionFailed = true;
                    LogConnectionFailure(e);
                    return false;
                }
            }
        }

        public void RestoreAgentToGroupInvite(GroupInviteInfo invite)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return;

                try
                {
                    // Not over a newer invitation of the same agent to the same group, and not twice: the insert says what it is for in one statement.
                    db.QueryNoResults("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) " +
                        " SELECT ?inviteID, ?groupID, ?roleID, ?agentID FROM DUAL " +
                        " WHERE NOT EXISTS (SELECT 1 FROM osgroupinvite WHERE osgroupinvite.AgentID = ?agentID AND osgroupinvite.GroupID = ?groupID)" +
                        "   AND NOT EXISTS (SELECT 1 FROM osgroupinvite WHERE osgroupinvite.InviteID = ?inviteID)",
                        new Dictionary<string, object> { { "?inviteID", invite.InviteID }, { "?groupID", invite.GroupID }, { "?roleID", invite.RoleID }, { "?agentID", invite.AgentID } });
                }
                catch (Exception e)
                {
                    s_connectionFailed = true;
                    LogConnectionFailure(e);
                }
            }
        }

        public void RemoveAgentToGroupInvite(GroupRequestID requestID, LibreMetaverse.UUID inviteID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return;

                string query =  " DELETE FROM osgroupinvite " +
                                " WHERE osgroupinvite.InviteID = ?inviteID";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?inviteID", inviteID);

                db.QueryNoResults(query, parms);
            }
        }

        private bool IsAgentInRole(ISimpleDB db, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID, LibreMetaverse.UUID RoleID)
        {
            string query
                = "SELECT count(AgentID) as isMember " +
                    "FROM osgrouprolemembership " +
                    "WHERE AgentID = ?agentID AND RoleID = ?roleID AND GroupID = ?groupID";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?agentID", AgentID);
            parms.Add("?groupID", GroupID);
            parms.Add("?roleID", RoleID);

            List<Dictionary<string, string>> agentInRoleResults = db.QueryWithResults(query, parms);

            if (agentInRoleResults.Count == 0)
            {
                //this shouldnt happen
                m_log.Error("[GROUPS]: IsAgentInRole: Expected at least one record");
                return false;
            }
            else if (agentInRoleResults[0]["isMember"] == "0")
            {
                return false;
            }
            else
            {
                return true;
            }
        }

        public bool AgentHasOwnerRole(ISimpleDB db, GroupRequestID requestID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID)
        {
            GroupRecord groupInfo = GetGroupRecord(requestID, GroupID, null);
            if (groupInfo == null) return false;

            return IsAgentInRole(db, AgentID, GroupID, groupInfo.OwnerRoleID);
        }

        /// <summary>The role exists, and every power it carries is one the agent holds (the Everyone role is every member's already).</summary>
        private bool RoleIsWithinPowersOf(GroupRequestID requestID, LibreMetaverse.UUID agentID, LibreMetaverse.UUID groupID, LibreMetaverse.UUID roleID)
        {
            if (roleID == EVERYONE_ROLEID)
                return true;

            List<GroupRolesData> roles = GetGroupRoles(requestID, groupID);
            int found = roles.FindIndex(r => r.RoleID == roleID);
            if (found < 0)
                return false;

            ulong missing = roles[found].Powers & ~PowersHeldBy(requestID, agentID, groupID);
            if (missing != 0)
                m_log.WarnFormat("[GROUPS]: {0} does not hold every power of a role of group {1}, so cannot give it", agentID, groupID);
            return missing == 0;
        }

        public bool CanAddAgentToRole(GroupRequestID requestID, LibreMetaverse.UUID inviterID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID, LibreMetaverse.UUID RoleID, bool bypassChecks)
        {
            bool success = false;

            if (bypassChecks)
                return true;

            // Whoever may assign members may not make owners: that is for the owners (they hold every power, so what follows is no bar to them).
            if (RoleID != EVERYONE_ROLEID)
            {
                GroupRecord group = GetGroupRecord(requestID, GroupID, null);
                if (group == null)
                    return false;
                if (RoleID == group.OwnerRoleID)
                {
                    using (ISimpleDB db = GetConnection())
                    {
                        if (db == null || !IsAgentInRole(db, inviterID, GroupID, group.OwnerRoleID))
                        {
                            m_log.WarnFormat("[GROUPS]: {0} Only an owner may give the Owners role of group {1}", inviterID, GroupID);
                            return false;
                        }
                    }
                }
            }

            if (TestForPower(requestID, inviterID, GroupID, (ulong)GroupPowers.AssignMember))
            {
                // GP_ROLE_ASSIGN_MEMBER assigns members to roles; it does not let anyone hand out powers they lack, or a member who could make a role and
                // assign it could make themselves anything (review item 2). The role must hold no power its giver does not.
                success = RoleIsWithinPowersOf(requestID, inviterID, GroupID, RoleID);
            }
            else
            if (TestForPower(requestID, inviterID, GroupID, (ulong)GroupPowers.AssignMemberLimited))
            {
                using (ISimpleDB db = GetConnection())
                {
                    if (db != null)
                        if (IsAgentInRole(db, inviterID, GroupID, RoleID))
                            success = true;
                }
            }

            return success;
        }

        public bool AddAgentToGroupRole(GroupRequestID requestID, LibreMetaverse.UUID inviterID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID, LibreMetaverse.UUID RoleID,
            bool bypassChecks)
        {
            if (!CanAddAgentToRole(requestID, inviterID, AgentID, GroupID, RoleID, bypassChecks))
            {
                m_log.WarnFormat("[GROUPS]: {0} No permission to assign new role for user {1} in group {2}.", inviterID, AgentID, GroupID);
                return false;
            }

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                // A role is given to a member. (An invitation that carries a role makes the agent a member first, and asks for no check.)
                if (!bypassChecks && !IsAgentMemberOfGroup(db, AgentID, GroupID))
                {
                    m_log.WarnFormat("[GROUPS]: {0} Cannot give a role of group {1} to {2}, who is not a member", inviterID, GroupID, AgentID);
                    return false;
                }

                if (! IsAgentInRole(db, AgentID, GroupID, RoleID))
                {
                    string query 
                        =   "INSERT INTO osgrouprolemembership (GroupID, RoleID, AgentID) " +
                            "VALUES (?groupID, ?roleID, ?agentID)";

                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?agentID", AgentID);
                    parms.Add("?groupID", GroupID);
                    parms.Add("?roleID", RoleID);

                    return db.QueryNoResults(query, parms) > 0;
                }
            }

            return false;   // already in the role: nothing changed
        }

        public bool RemoveAgentFromGroupRole(GroupRequestID requestID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID, LibreMetaverse.UUID RoleID)
        {
            if (!this.TestForPower(requestID, requestID.AgentID, GroupID, (ulong)GroupPowers.RemoveMember))
            {
                m_log.WarnFormat("[GROUPS]: {0} No permission to remove role from user {1} in group {2}", requestID.AgentID, AgentID, GroupID);
                return false;
            }

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                // Extra check needed for group owner removals - cannot remove the Owner role unless you are the user
                GroupRecord groupRec = GetGroupRecord(requestID, GroupID, null);
                if (groupRec == null) return false;
                if (RoleID == groupRec.OwnerRoleID)
                {
                    // Is this the last owner in a group? Don't let group managers shoot themselves in the foot.
                    List<UUID> groupOwners = GetGroupMembersWithRole(requestID, GroupID, RoleID);
                    if (groupOwners.Count < 2)
                    {
                        m_log.WarnFormat("[GROUPS]: {0} Cannot remove the only owner {1} in group {2}", requestID.AgentID, AgentID, GroupID);
                        return false;
                    }

                    // Is the requesting agent the one being removed? Allow them to remove their own Ownership (if not the last owner).
                    if (requestID.AgentID != AgentID)
                    {
                        m_log.WarnFormat("[GROUPS]: {0} No permission to modify group owner roles for {1} in {2}", requestID.AgentID, AgentID, GroupID);
                        return false;
                    }
                }

                // If agent has this role selected, change their selection to everyone (uuidZero) role
                string query
                    = " UPDATE osgroupmembership SET SelectedRoleID = '" + EVERYONE_ROLEID + "'" +
                        " WHERE AgentID = ?agentID AND GroupID = ?groupID AND SelectedRoleID = ?roleID";

                Dictionary<string, object> parms = new Dictionary<string,object>();
                parms.Add("?agentID", AgentID);
                parms.Add("?groupID", GroupID);
                parms.Add("?roleID", RoleID);

                db.QueryNoResults(query, parms);

                query =     " DELETE FROM osgrouprolemembership " +
                            " WHERE AgentID = ?agentID AND GroupID = ?groupID AND RoleID = ?roleID";

                return db.QueryNoResults(query, parms) > 0;
            }
        }

        public List<Halcyon.Framework.GroupRolesData> GetAgentGroupRoles(GroupRequestID requestID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID)
        {
            List<Halcyon.Framework.GroupRolesData> foundGroupRoles = new List<Halcyon.Framework.GroupRolesData>();

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return foundGroupRoles;

                string query
                    =   " SELECT osrole.RoleID, osrole.GroupID, osrole.Title, osrole.Name, osrole.Description, osrole.Powers" +
                            " , CASE WHEN osgroupmembership.SelectedRoleID = osrole.RoleID THEN 1 ELSE 0 END AS Selected" +
                        " FROM osgroupmembership " +
                            " JOIN osgrouprolemembership  ON (osgroupmembership.GroupID = osgrouprolemembership.GroupID AND osgroupmembership.AgentID = osgrouprolemembership.AgentID)" +
                            " JOIN osrole ON ( osgrouprolemembership.RoleID = osrole.RoleID AND osgrouprolemembership.GroupID = osrole.GroupID)" +
                            "                   LEFT JOIN osagent ON (osagent.AgentID = osgroupmembership.AgentID)" +
                        " WHERE osgroupmembership.AgentID = ?agentID ";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?agentID", AgentID);

				if (GroupID != UUID.Zero)
                {
                    query += " AND osgroupmembership.GroupID = ?groupID ";
                    parms.Add("?groupID", GroupID);
                }

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                foreach (Dictionary<string, string> result in results)
                {
                    foundGroupRoles.Add(this.MapGroupRolesDataFromResult(result));
                }

            }

            return foundGroupRoles;
        }

        private bool AgentHasActiveGroup(ISimpleDB db, LibreMetaverse.UUID agentID)
        {
            string query
                = "SELECT COUNT(*) AS agentCount " +
                    "FROM osagent " +
                    "WHERE AgentID = ?agentID";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?agentID", agentID);

            List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
            if (results.Count > 0 && Int32.Parse(results[0]["agentCount"]) > 0)
            {
                return true;
            }
            else
            {
                return false;
            }
        }

        public void SetAgentActiveGroup(GroupRequestID requestID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID)
        {
            //only the agent making the call can change their own group
            if (requestID.AgentID != AgentID)
            {
                m_log.WarnFormat("[GROUPS]: User {0} No permission to change the active group for {1}", requestID.AgentID, AgentID);
                return;
            }

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return;

                //test to see if the user even exists in osagent
                if (AgentHasActiveGroup(db, AgentID))
                {
                    string query
                        = "UPDATE osagent " +
                            "SET ActiveGroupID = ?activeGroupID " +
                            "WHERE AgentID = ?agentID";

                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?activeGroupID", GroupID);
                    parms.Add("?agentID", AgentID);

                    db.QueryNoResults(query, parms);
                }
                else
                {
                    string query
                        =   "INSERT INTO osagent (ActiveGroupID, AgentID) " +
                            "VALUES(?groupID, ?agentID)";

                    Dictionary<string, object> parms = new Dictionary<string, object>();
                    parms.Add("?groupID", GroupID);
                    parms.Add("?agentID", AgentID);

                    db.QueryNoResults(query, parms);
                }
            }
        }

        public Halcyon.Framework.GroupMembershipData GetAgentActiveMembership(GroupRequestID requestID, LibreMetaverse.UUID AgentID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return null;

                string query
                    = " SELECT osgroup.GroupID, osgroup.Name as GroupName, osgroup.Charter, osgroup.InsigniaID, " +
                            "osgroup.FounderID, osgroup.MembershipFee, osgroup.OpenEnrollment, osgroup.ShowInList, " +
                            "osgroup.AllowPublish, osgroup.MaturePublish, osgroupmembership.Contribution, " +
                            "osgroupmembership.ListInProfile, osgroupmembership.AcceptNotices, osgroupmembership.SelectedRoleID, osrole.Title" +
                            " , osagent.ActiveGroupID " +
                        " FROM osagent JOIN osgroup ON (osgroup.GroupID = osagent.ActiveGroupID)" +
                        "              JOIN osgroupmembership ON (osgroup.GroupID = osgroupmembership.GroupID AND osagent.AgentID = osgroupmembership.AgentID)" +
                        "              JOIN osrole ON (osgroupmembership.SelectedRoleID = osrole.RoleID AND osgroupmembership.GroupID = osrole.GroupID)" +
                        " WHERE osagent.AgentID = ?agentID";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?agentID", AgentID);

                List<Dictionary<string, string>> groupResults = db.QueryWithResults(query, parms);
                if (groupResults.Count == 0)
                {
                    //no active group? no groups, etc
                    return null;
                }

                UUID groupID = new UUID(groupResults[0]["GroupID"]);
                Dictionary<string, string> powersResult = FindGroupPowersForAgent(db, groupID, AgentID);

                Halcyon.Framework.GroupMembershipData foundMembership
                    = this.MapGroupMembershipDataFromResult(groupResults[0], powersResult);

                return foundMembership;
            }
        }

        private Halcyon.Framework.GroupMembershipData MapGroupMembershipDataFromResult(Dictionary<string, string> groupResult, 
            Dictionary<string, string> powerResult)
        {
            // osgroup.GroupID, osgroup.Name as GroupName, osgroup.Charter, osgroup.InsigniaID, " +
            //"osgroup.FounderID, osgroup.MembershipFee, osgroup.OpenEnrollment, osgroup.ShowInList, " + 
            //"osgroup.AllowPublish, osgroup.MaturePublish, osgroupmembership.Contribution, " + 
            //"osgroupmembership.ListInProfile, osgroupmembership.AcceptNotices, osgroupmembership.SelectedRoleID, osrole.Title

            Halcyon.Framework.GroupMembershipData foundMembership = new Halcyon.Framework.GroupMembershipData();
            foundMembership.GroupID = new UUID(groupResult["GroupID"]);
            foundMembership.GroupName = groupResult["GroupName"];
            foundMembership.Charter = groupResult["Charter"];
            foundMembership.GroupPicture = new UUID(groupResult["InsigniaID"]);
            foundMembership.FounderID = new UUID(groupResult["FounderID"]);
            foundMembership.MembershipFee = Int32.Parse(groupResult["MembershipFee"]);
            foundMembership.OpenEnrollment = groupResult["OpenEnrollment"] == "0" ? false : true;
            foundMembership.ShowInList = groupResult["ShowInList"] == "0" ? false : true;
            foundMembership.AllowPublish = groupResult["AllowPublish"] == "0" ? false : true;
            foundMembership.MaturePublish = groupResult["MaturePublish"] == "0" ? false : true;
            foundMembership.Contribution = Int32.Parse(groupResult["Contribution"]);
            foundMembership.ListInProfile = groupResult["ListInProfile"] == "0" ? false : true;
            foundMembership.AcceptNotices = groupResult["AcceptNotices"] == "0" ? false : true;
            foundMembership.ActiveRole = new UUID(groupResult["SelectedRoleID"]);
            foundMembership.GroupTitle = groupResult["Title"];

            if (powerResult != null)
            {
                foundMembership.GroupPowers = ulong.Parse(powerResult["GroupPowers"]);
            }

            return foundMembership;
        }

        public void SetAgentActiveGroupRole(GroupRequestID requestID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID, LibreMetaverse.UUID RoleID)
        {
            //make sure the agent actually has the role they want to activate
            List<GroupRolesData> roles = GetAgentGroupRoles(requestID, AgentID, GroupID);
            bool foundRole = false;
            foreach (GroupRolesData role in roles)
            {
                if (role.RoleID == RoleID)
                {
                    foundRole = true;
                }
            }

            if (!foundRole)
            {
                //they are not in the role they selected
                return;
            }

            string query =
                "UPDATE osgroupmembership " +
                "SET SelectedRoleID = ?roleID " +
                "WHERE osgroupmembership.GroupID = ?groupID " +
                    "AND osgroupmembership.AgentID = ?agentID ";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?roleID", RoleID);
            parms.Add("?groupID", GroupID);
            parms.Add("?agentID", AgentID);

            using (ISimpleDB db = GetConnection())
            {
                if (db != null)
                    db.QueryNoResults(query, parms);
            }
        }

        public void SetAgentGroupInfo(GroupRequestID requestID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID, bool AcceptNotices, bool ListInProfile)
        {
            //the agent making the reuqest must be the target agent
            if (requestID.AgentID != AgentID)
            {
                m_log.WarnFormat("[GROUPS]: {0} No permission to change group info for {1}", requestID.AgentID, AgentID);
                return;
            }

            string query =
                "UPDATE osgroupmembership " +
                "SET AcceptNotices = ?acceptNotices, " +
                    "ListInProfile = ?listInProfile " +
                "WHERE osgroupmembership.GroupID = ?groupID " +
                    "AND osgroupmembership.AgentID = ?agentID ";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?acceptNotices", AcceptNotices);
            parms.Add("?listInProfile", ListInProfile);
            parms.Add("?groupID", GroupID);
            parms.Add("?agentID", AgentID);

            using (ISimpleDB db = GetConnection())
            {
                if (db != null)
                    db.QueryNoResults(query, parms);
            }
        }

        public Halcyon.Framework.GroupMembershipData GetAgentGroupMembership(GroupRequestID requestID, LibreMetaverse.UUID AgentID, LibreMetaverse.UUID GroupID)
        {
            //TODO?  Refactor?  This is very similar to another method, just different params and queries
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return null;

                string query
                    =   " SELECT osgroup.GroupID, osgroup.Name as GroupName, osgroup.Charter, osgroup.InsigniaID, " +
                            "osgroup.FounderID, osgroup.MembershipFee, osgroup.OpenEnrollment, osgroup.ShowInList, " +
                            "osgroup.AllowPublish, osgroup.MaturePublish, osgroupmembership.Contribution, " +
                            "osgroupmembership.ListInProfile, osgroupmembership.AcceptNotices, " +
                            "osgroupmembership.SelectedRoleID, osrole.Title" +
                        " FROM osgroup JOIN osgroupmembership ON (osgroup.GroupID = osgroupmembership.GroupID)" +
                        "              JOIN osrole ON (osgroupmembership.SelectedRoleID = osrole.RoleID AND osgroupmembership.GroupID = osrole.GroupID)" +
                        " WHERE osgroup.GroupID = ?groupID AND osgroupmembership.AgentID = ?agentID";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?groupID", GroupID);
                parms.Add("?agentID", AgentID);

                List<Dictionary<string, string>> groupResults = db.QueryWithResults(query, parms);
                if (groupResults.Count == 0)
                {
                    // no groups, etc?
                    return null;
                }

                Dictionary<string, string> powersResult = FindGroupPowersForAgent(db, GroupID, AgentID);

                Halcyon.Framework.GroupMembershipData foundMembership
                    = this.MapGroupMembershipDataFromResult(groupResults[0], powersResult);

                return foundMembership;
            }
        }

        private static Dictionary<string, string> FindGroupPowersForAgent(ISimpleDB db, UUID groupID, UUID agentID)
        {
            string query =  " SELECT BIT_OR(osrole.Powers) AS GroupPowers" +
                            " FROM osgrouprolemembership JOIN osrole ON (osgrouprolemembership.GroupID = osrole.GroupID AND osgrouprolemembership.RoleID = osrole.RoleID)" +
                            " WHERE osgrouprolemembership.GroupID = ?groupID AND osgrouprolemembership.AgentID = ?agentID";

            Dictionary<string, object> parms = new Dictionary<string, object>();
            parms.Add("?groupID", groupID);
            parms.Add("?agentID", agentID);

            List<Dictionary<string, string>> powersResults = db.QueryWithResults(query, parms);

            if (powersResults.Count == 0)
            {
                m_log.Error("[GROUPS]: Could not find any matching powers for agent");
                return null;
            }

            return powersResults[0];
        }

        public uint GetAgentGroupCount(LibreMetaverse.UUID AgentID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return 0;

                string query = "SELECT COUNT(osgroup.GroupID) AS GroupCount FROM osgroup" +
                                " JOIN osgroupmembership ON (osgroup.GroupID = osgroupmembership.GroupID) " +
                                " WHERE osgroupmembership.AgentID = ?agentID";
                
                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?agentID", AgentID);

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);

                if (results.Count == 0)
                    return 0;

                return Convert.ToUInt32(results[0]["GroupCount"]);
            }
        }

        public List<Halcyon.Framework.GroupMembershipData> GetAgentGroupMemberships(GroupRequestID requestID, LibreMetaverse.UUID AgentID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return new List<Halcyon.Framework.GroupMembershipData>();


                string query =  " SELECT osgroup.GroupID, osgroup.Name as GroupName, osgroup.Charter, osgroup.InsigniaID, osgroup.FounderID, osgroup.MembershipFee, osgroup.OpenEnrollment, osgroup.ShowInList, osgroup.AllowPublish, osgroup.MaturePublish" +
                                " , osgroupmembership.Contribution, osgroupmembership.ListInProfile, osgroupmembership.AcceptNotices" +
                                " , osgroupmembership.SelectedRoleID, osrole.Title" +
                                " , IFNULL(osagent.ActiveGroupID, '" + UUID.Zero + "') AS ActiveGroupID" +
                                " FROM osgroup JOIN osgroupmembership ON (osgroup.GroupID = osgroupmembership.GroupID)" +
                                "              JOIN osrole ON (osgroupmembership.SelectedRoleID = osrole.RoleID AND osgroupmembership.GroupID = osrole.GroupID)" +
                                "         LEFT JOIN osagent ON (osagent.AgentID = osgroupmembership.AgentID)" +
                                " WHERE osgroupmembership.AgentID = ?agentID";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?agentID", AgentID);

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);

                //map the group data first into a dict so that it'll be easy to search to fill
                //the group powers
                Dictionary<string, Halcyon.Framework.GroupMembershipData> membershipData = new Dictionary<string, Halcyon.Framework.GroupMembershipData>();
                foreach (Dictionary<string, string> result in results)
                {
                    membershipData.Add(result["GroupID"], this.MapGroupMembershipDataFromResult(result, null));
                }


                //now, assign the group powers returned
                query = " SELECT BIT_OR(osrole.Powers) AS GroupPowers, osgrouprolemembership.GroupID" +
                        " FROM osgrouprolemembership JOIN osrole ON (osgrouprolemembership.GroupID = osrole.GroupID AND osgrouprolemembership.RoleID = osrole.RoleID)" +
                        " WHERE osgrouprolemembership.AgentID = ?agentID " + 
                        " GROUP BY GroupID ";

                results = db.QueryWithResults(query, parms);
                foreach (Dictionary<string, string> result in results)
                {
                    if (result.ContainsKey("GroupID") && membershipData.ContainsKey(result["GroupID"]))
                    {
                        Halcyon.Framework.GroupMembershipData currMembershipData = membershipData[result["GroupID"]];
                        currMembershipData.GroupPowers = ulong.Parse(result["GroupPowers"]);
                    }
                }

                return new List<Halcyon.Framework.GroupMembershipData>(membershipData.Values);
            }
        }

        // Returns null on error, empty list if not in any groups.
        public List<UUID> GetAgentGroupList(GroupRequestID requestID, UUID AgentID)
        {
            List<UUID> groups = new List<UUID>();

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return null;    // signal error

                string query = " SELECT osgroupmembership.GroupID FROM osgroupmembership WHERE osgroupmembership.AgentID = ?agentID";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?agentID", AgentID);

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                foreach (Dictionary<string, string> result in results)
                {
                    groups.Add(new UUID(result["GroupID"]));
                }
            }

            return groups;
        }

        public bool AddGroupNotice(GroupRequestID requestID, LibreMetaverse.UUID groupID, LibreMetaverse.UUID noticeID, string fromName, string subject, string message, byte[] binaryBucket)
        {
            if (!this.TestForPower(requestID, requestID.AgentID, groupID, (ulong)GroupPowers.SendNotices))
            {
                m_log.WarnFormat("[GROUPS]: {0} No permission to send notices for group {1}", requestID.AgentID, groupID);
                return false;
            }

            fromName = GroupText.Name(fromName);
            subject = GroupText.Name(subject);
            message = GroupText.Body(message);

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return false;

                string binBucketString = LibreMetaverse.Utils.BytesToHexString(binaryBucket, String.Empty);

                string query = " INSERT INTO osgroupnotice" +
                                " (GroupID, NoticeID, Timestamp, FromName, Subject, Message, BinaryBucket)" +
                                " VALUES " +
                                " (?groupID, ?noticeID, CAST(UNIX_TIMESTAMP() AS UNSIGNED), ?fromName, ?subject, ?message, ?binaryBucket)";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?groupID", groupID);
                parms.Add("?noticeID", noticeID);
                parms.Add("?fromName", fromName);
                parms.Add("?subject", subject);
                parms.Add("?message", message);
                parms.Add("?binaryBucket", binBucketString);

                db.QueryNoResults(query, parms);

                // A group keeps its newest notices: the oldest beyond the limit go (never the one just made).
                db.QueryNoResults("DELETE FROM osgroupnotice WHERE GroupID = ?groupID AND NoticeID <> ?noticeID AND NoticeID NOT IN " +
                    "(SELECT NoticeID FROM (SELECT NoticeID FROM osgroupnotice WHERE GroupID = ?groupID AND NoticeID <> ?noticeID ORDER BY Timestamp DESC, NoticeID LIMIT " + (MaximumNoticesPerGroup - 1) + ") AS newest)",
                    new Dictionary<string, object> { { "?groupID", groupID }, { "?noticeID", noticeID } });
            }

            return true;
        }

        // WARNING: This method does not initialize all notice fields, namely the fields stored in the binary bucket.
        // See FlexiGroups.cs method InitializeNoticeFromBucket() for an example.
        public GroupNoticeInfo GetGroupNotice(GroupRequestID requestID, LibreMetaverse.UUID noticeID)
        {
            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return null;

                string query
                    =   " SELECT GroupID, NoticeID, Timestamp, FromName, Subject, Message, BinaryBucket" +
                        " FROM osgroupnotice" +
                        " WHERE osgroupnotice.NoticeID = ?noticeID";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?noticeID", noticeID);

                if (NoticeTtlDays > 0)   // a notice past its life is not there
                {
                    query += " AND " + NoticeIsInItsLife;
                    parms.Add("?noticeDays", NoticeTtlDays);
                }

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                if (results.Count == 0)
                {
                    return null;
                }
                else
                {
                    return this.MapGroupNoticeFromResult(results[0]);
                }
            }
        }

        // This fetches a summary list of all notices in the group.
        public List<Halcyon.Framework.GroupNoticeData> GetGroupNotices(GroupRequestID requestID, LibreMetaverse.UUID GroupID)
        {
            List<Halcyon.Framework.GroupNoticeData> foundNotices = new List<Halcyon.Framework.GroupNoticeData>();

            using (ISimpleDB db = GetConnection())
            {
                if (db == null)
                    return foundNotices;

                string query
                    = " SELECT GroupID, NoticeID, Timestamp, FromName, Subject, Message, BinaryBucket" +
                        " FROM osgroupnotice" +
                        " WHERE osgroupnotice.GroupID = ?groupID";

                Dictionary<string, object> parms = new Dictionary<string, object>();
                parms.Add("?groupID", GroupID);

                if (NoticeTtlDays > 0)
                {
                    query += " AND " + NoticeIsInItsLife;
                    parms.Add("?noticeDays", NoticeTtlDays);
                }

                List<Dictionary<string, string>> results = db.QueryWithResults(query, parms);
                foreach (Dictionary<string, string> result in results)
                {
                    foundNotices.Add(this.MapGroupNoticeDataFromResult(result));
                }
            }

            return foundNotices;
        }

        // This fetches a summary of a single notice for the notice list (no message body).
        private GroupNoticeData MapGroupNoticeDataFromResult(Dictionary<string, string> result)
        {
            GroupNoticeData data = new GroupNoticeData();
            GroupNoticeBuckets.StoredNotice stored = GroupNoticeBuckets.ReadStored(Utils.HexStringToBytes(result["BinaryBucket"], true));
            data.NoticeID = UUID.Parse(result["NoticeID"]);
            data.Timestamp = uint.Parse(result["Timestamp"]);
            data.FromName = result["FromName"];
            data.Subject = result["Subject"];
            data.HasAttachment = stored.HasAttachment;
            data.AssetType = stored.AssetType;
            data.OwnerID = stored.OwnerId;
            data.ItemID = stored.ItemId;
            data.Attachment = stored.Name;
            return data;
        }

        // This fetches a single notice in detail, including the message body.
        private GroupNoticeInfo MapGroupNoticeFromResult(Dictionary<string, string> result)
        {
            GroupNoticeInfo data = new GroupNoticeInfo();

            data.GroupID = UUID.Parse(result["GroupID"]);
            data.Message = result["Message"];
            data.noticeData.NoticeID = UUID.Parse(result["NoticeID"]);
            data.noticeData.Timestamp = uint.Parse(result["Timestamp"]);
            data.noticeData.FromName = result["FromName"];
            data.noticeData.Subject = result["Subject"];
            if (data.Message == null)
                data.Message = String.Empty;

            data.BinaryBucket = Utils.HexStringToBytes(result["BinaryBucket"], true);

            return data;
        }
        #endregion
    }
}
