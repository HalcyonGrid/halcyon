// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Reflection;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;

namespace Halcyon.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// What <c>AcceptGroupInvite</c> and <c>DeclineGroupInvite</c> do for one agent (handoff brief 20 session B item 3, <c>docs/invitations.md</c>). A viewer answers an invitation it was given offline
    /// with <c>POST {cap}</c> and the LLSD <c>{ group }</c> (Firestorm <c>llviewermessage.cpp</c>, <c>response_group_invitation_coro</c>, and <c>LLIMProcessing::processNewMessage</c>, which decides
    /// that an offline invitation with no transaction id is answered this way) and reads <c>{ success }</c>. The caller is the capability's agent and the request names only the group, so an agent can
    /// answer only an invitation sent to <i>them</i>: the one that was sent to the caller for that group (a group holds one invitation for an agent at a time). What an answer does is the groups
    /// module's own, <c>FlexiGroupsModule.AnswerInvitation</c>, which the UDP instant message uses too, so the two paths agree. Whatever the reason an invitation cannot be answered the answer is
    /// the same, so a probe learns nothing about other accounts' invitations or a group's bans.
    /// </summary>
    public sealed class GroupInvitationCaps
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>A request is one id: a body of more than this is refused with 413 unread.</summary>
        public const int MaxRequestBytes = 4 * 1024;

        public enum Answer { Done, NoInvitation, Unavailable }

        public sealed class Reply
        {
            public int Status = 200;
            public OSDMap Body = new OSDMap();
        }

        private readonly UUID m_agentId;
        private readonly AgentRateLimiter m_limiter;
        private readonly int m_perMinute;
        private readonly Func<UUID, UUID, bool, Answer> m_answer;

        /// <param name="answer">Answers the invitation to the group (the second argument) that was sent to the agent (the first), with yes or no (the third).</param>
        public GroupInvitationCaps(UUID agentId, AgentRateLimiter limiter, int perMinute, Func<UUID, UUID, bool, Answer> answer)
        {
            m_agentId = agentId;
            m_limiter = limiter;
            m_perMinute = perMinute;
            m_answer = answer;
        }

        public string Accept(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            return Write(Handle(true, request), httpResponse);
        }

        public string Decline(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            return Write(Handle(false, request), httpResponse);
        }

        private static string Write(Reply reply, OSHttpResponse httpResponse)
        {
            httpResponse.StatusCode = reply.Status;
            httpResponse.ContentType = "application/llsd+xml";
            return OSDParser.SerializeLLSDXmlString(reply.Body);
        }

        /// <summary>One request: the pure part, so a test can drive it without a listener.</summary>
        public Reply Handle(bool accept, string body)
        {
            try
            {
                if (!m_limiter.TryTake(m_agentId, m_perMinute))
                    return Failure(429, "Too many requests");

                if (!TryReadGroup(body, out UUID group))
                    return Failure(400, "group is the id of the group that sent the invitation");

                switch (m_answer(m_agentId, group, accept))
                {
                    case Answer.Done: return Success(true);
                    case Answer.NoInvitation: return Success(false);
                    default: return Failure(503, "Groups are temporarily unavailable");
                }
            }
            catch (Exception e)
            {
                // The type only: the exception's text can hold a statement or an address.
                m_log.ErrorFormat("[GROUPS]: {0} for {1} failed ({2})", accept ? "AcceptGroupInvite" : "DeclineGroupInvite", m_agentId, e.GetType().Name);
                return Failure(500, "The invitation could not be answered");
            }
        }

        private static bool TryReadGroup(string body, out UUID group)
        {
            group = UUID.Zero;
            OSDMap map;
            try
            {
                map = OSDParser.DeserializeLLSDXml(body ?? string.Empty) as OSDMap;
            }
            catch (Exception)
            {
                return false;
            }

            if (map == null || !map.TryGetValue("group", out OSD value))
                return false;

            if (value.Type == OSDType.UUID)
                group = value.AsUUID();
            else if (value.Type != OSDType.String || !UUID.TryParse(value.AsString(), out group))
                return false;

            return group != UUID.Zero;
        }

        private static Reply Success(bool done)
        {
            return new Reply { Body = new OSDMap { ["success"] = OSD.FromBoolean(done) } };
        }

        private static Reply Failure(int status, string message)
        {
            return new Reply { Status = status, Body = new OSDMap { ["success"] = OSD.FromBoolean(false), ["error"] = OSD.FromString(message) } };
        }
    }
}
