// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Reflection;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;

namespace Halcyon.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// <c>GroupAPIv1</c> for one agent (handoff brief 20 session B item 5, <c>docs/groups.md</c> "The ban list"): the group's ban list, which is what the viewer uses this capability for (Firestorm
    /// <c>llgroupmgr.cpp</c>: <c>getGroupBanRequestCoro</c>, <c>postGroupBanRequestCoro</c>, <c>processGroupBanRequest</c>, and <c>llpanelgroupbulkban.cpp</c>, which limits a request to 100 ids "to match
    /// server cap" and a list to 500). <c>GET {cap}?group_id=</c> answers <c>{ group_id, ban_list: { id: { ban_date } } }</c>; <c>POST {cap}?group_id=</c> takes <c>{ ban_action, ban_ids }</c>, 1 to ban and
    /// 2 to lift, and answers the list as it is afterwards. Only an agent whose role holds the ban power may read or change a list, and every other reason to refuse (not a member, no such group)
    /// is the same 403, so the capability tells nobody which groups exist or who is banned from them. The member list the viewer shows for a large group is <c>GroupMemberData</c>, not this.
    /// </summary>
    public sealed class GroupBanCaps
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The viewer's own limits: ids in one request (<c>MAX_BANS_PER_REQUEST</c>) and bans in a list (<c>GB_MAX_BANNED_AGENTS</c>).</summary>
        public const int MaxIdsPerRequest = 100;
        public const int MaxBansPerGroup = 500;

        /// <summary>A request of 100 ids is about 5 KB: a body of more than this is refused with 413 unread.</summary>
        public const int MaxRequestBytes = 16 * 1024;

        private const int BanCreate = 1;
        private const int BanDelete = 2;

        public sealed class Reply
        {
            public int Status = 200;
            public OSDMap Body = new OSDMap();
        }

        /// <summary>What the capability needs from the groups module: the rules and the list. Delegates, so that the handler is tested without a database.</summary>
        public sealed class Operations
        {
            /// <summary>Whether the agent may read and change the group's ban list (a member whose role has the ban power, or a god). False for a group that does not exist.</summary>
            public Func<UUID, UUID, bool> MayManage;
            public Func<UUID, List<GroupBanEntry>> List;
            /// <summary>Bans the account (the second argument) from the group (the first); the third is who bans.</summary>
            public Func<UUID, UUID, UUID, GroupBanResult> Add;
            public Func<UUID, UUID, bool> Remove;
            /// <summary>The group's owners, who cannot be banned from it. One read of the group's members: <see cref="GroupBanCaps"/> asks once for a request, never once for each id.</summary>
            public Func<UUID, ISet<UUID>> Owners;
            /// <summary>Whether the account exists: a ban of an id that is no account is refused (a ban list is not a place to keep arbitrary ids).</summary>
            public Func<UUID, bool> AccountExists;
        }

        private readonly UUID m_agentId;
        private readonly Operations m_ops;
        private readonly AgentRateLimiter m_limiter;
        private readonly int m_perMinute;

        public GroupBanCaps(UUID agentId, Operations ops, AgentRateLimiter limiter, int perMinute)
        {
            m_agentId = agentId;
            m_ops = ops;
            m_limiter = limiter;
            m_perMinute = perMinute;
        }

        public string HandleGet(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            return Write(Get(httpRequest.QueryString), httpResponse);
        }

        public string HandlePost(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            return Write(Post(httpRequest.QueryString, request), httpResponse);
        }

        private static string Write(Reply reply, OSHttpResponse httpResponse)
        {
            httpResponse.StatusCode = reply.Status;
            httpResponse.ContentType = "application/llsd+xml";
            return OSDParser.SerializeLLSDXmlString(reply.Body);
        }

        /// <summary>The ban list of the group the query names.</summary>
        public Reply Get(NameValueCollection query)
        {
            return Run("GET", query, null, applyChanges: false);
        }

        /// <summary>Applies a change to the ban list of the group the query names and answers the list as it is afterwards.</summary>
        public Reply Post(NameValueCollection query, string body)
        {
            return Run("POST", query, body, applyChanges: true);
        }

        private Reply Run(string verb, NameValueCollection query, string body, bool applyChanges)
        {
            try
            {
                if (!m_limiter.TryTake(m_agentId, m_perMinute))
                    return Failure(429, "Too many requests");

                string[] values = query == null ? null : query.GetValues("group_id");
                if (values == null || values.Length != 1 || !UUID.TryParse(values[0], out UUID group) || group == UUID.Zero)
                    return Failure(400, "group_id is the id of the group");

                // The power is asked before the body is read or anything is looked up, and its answer is one answer for a group that is not there, an agent who is not in it and a role without the power.
                if (!m_ops.MayManage(m_agentId, group))
                    return Failure(403, "You may not change that group's ban list");

                if (applyChanges)
                {
                    if (!TryReadChange(body, out int action, out List<UUID> ids))
                        return Failure(400, "ban_action is 1 or 2 and ban_ids is one to " + MaxIdsPerRequest + " account ids");

                    if (action == BanDelete)
                    {
                        foreach (UUID id in ids)
                            m_ops.Remove(group, id);   // a failure of the database is an exception: a 500, never an answer that says the ban is gone
                    }
                    else
                    {
                        // The viewer takes oneself out of the request, and an owner cannot be banned from the group they own: the owners are read once for the whole request.
                        ISet<UUID> owners = m_ops.Owners(group);
                        List<UUID> targets = ids.FindAll(id => id != m_agentId && !owners.Contains(id));

                        // Every id must be an account, and the request is refused whole, with nothing written, when one is not.
                        foreach (UUID id in targets)
                        {
                            if (!m_ops.AccountExists(id))
                                return Failure(404, "One of the ids is not an account");
                        }

                        foreach (UUID id in targets)
                        {
                            GroupBanResult result = m_ops.Add(group, id, m_agentId);
                            if (result == GroupBanResult.Unavailable)
                                return Failure(503, "Groups are temporarily unavailable");
                            if (result == GroupBanResult.ListFull)
                                break;   // what fit is in; the answer is the list as it is, which is how the viewer sees it
                        }
                    }
                }

                return ListReply(group, m_ops.List(group));
            }
            catch (Exception e)
            {
                // The type only: the exception's text can hold a statement or an address.
                m_log.ErrorFormat("[GROUPS]: GroupAPIv1 {0} for {1} failed ({2})", verb, m_agentId, e.GetType().Name);
                return Failure(500, "The ban list could not be read");
            }
        }

        private static bool TryReadChange(string body, out int action, out List<UUID> ids)
        {
            action = 0;
            ids = null;

            OSDMap map;
            try
            {
                map = OSDParser.DeserializeLLSDXml(body ?? string.Empty) as OSDMap;
            }
            catch (Exception)
            {
                return false;
            }

            if (map == null || !map.TryGetValue("ban_action", out OSD actionValue) || actionValue.Type != OSDType.Integer)
                return false;

            action = actionValue.AsInteger();
            if (action != BanCreate && action != BanDelete)
                return false;

            if (!map.TryGetValue("ban_ids", out OSD idsValue) || !(idsValue is OSDArray array) || array.Count == 0 || array.Count > MaxIdsPerRequest)
                return false;

            ids = new List<UUID>(array.Count);
            HashSet<UUID> seen = new HashSet<UUID>();
            foreach (OSD item in array)
            {
                UUID id;
                if (item.Type == OSDType.UUID)
                    id = item.AsUUID();
                else if (item.Type != OSDType.String || !UUID.TryParse(item.AsString(), out id))
                    return false;

                if (id == UUID.Zero)
                    return false;
                if (seen.Add(id))
                    ids.Add(id);
            }

            return true;
        }

        private static Reply ListReply(UUID group, List<GroupBanEntry> bans)
        {
            OSDMap list = new OSDMap();
            foreach (GroupBanEntry ban in bans)
                list[ban.AgentID.ToString()] = new OSDMap { ["ban_date"] = OSD.FromDate(DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, Math.Min(ban.BannedAt, 4294967295L))).UtcDateTime) };

            return new Reply { Body = new OSDMap { ["group_id"] = OSD.FromUUID(group), ["ban_list"] = list } };
        }

        private static Reply Failure(int status, string message)
        {
            return new Reply { Status = status, Body = new OSDMap { ["error"] = OSD.FromString(message) } };
        }
    }
}
