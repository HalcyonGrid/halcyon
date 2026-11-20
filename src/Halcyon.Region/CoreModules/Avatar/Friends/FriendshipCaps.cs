// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Specialized;
using System.Net;
using System.Reflection;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;

namespace Halcyon.Region.CoreModules.Avatar.Friends
{
    /// <summary>
    /// What <c>AcceptFriendship</c> and <c>DeclineFriendship</c> do for one agent (handoff brief 20 session B item 3, <c>docs/invitations.md</c>). The viewer answers an offer it was given
    /// offline with <c>POST {cap}?from={offering account}&amp;agent_name="..."</c> and <c>DELETE {cap}?from={offering account}</c> (Firestorm <c>llviewermessage.cpp</c>, <c>accept_friendship_coro</c> and
    /// <c>decline_friendship_coro</c>) and reads <c>{ success }</c>. The caller is the capability's agent and the request names only the offering account, so an agent can answer only an offer made
    /// to <i>them</i>: what the request says of the invitee (<c>agent_name</c>) is never read. What the offer needs to be, and what answering it does, is the module's: the two delegates, which
    /// are the very ones the UDP messages use, so the two paths agree. Whatever the reason an offer cannot be answered (never made, made to someone else, already answered, expired) the answer is
    /// the same, so a probe learns nothing about other accounts' offers.
    /// </summary>
    public sealed class FriendshipCaps
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>A request is a name and an id: a body of more than this is refused with 413 unread.</summary>
        public const int MaxRequestBytes = 4 * 1024;

        public enum Answer { Done, NoOffer, Unavailable }

        public sealed class Reply
        {
            public int Status = 200;
            public OSDMap Body = new OSDMap();
        }

        private readonly UUID m_agentId;
        private readonly FriendSettings m_settings;
        private readonly AgentRateLimiter m_limiter;
        private readonly int m_perMinute;
        private readonly Func<UUID, UUID, Answer> m_accept;
        private readonly Func<UUID, UUID, Answer> m_decline;

        /// <param name="accept">Answers the offer made to the first agent by the second with yes.</param>
        /// <param name="decline">Answers it with no.</param>
        public FriendshipCaps(UUID agentId, FriendSettings settings, AgentRateLimiter limiter, int perMinute, Func<UUID, UUID, Answer> accept, Func<UUID, UUID, Answer> decline)
        {
            m_agentId = agentId;
            m_settings = settings;
            m_limiter = limiter;
            m_perMinute = perMinute;
            m_accept = accept;
            m_decline = decline;
        }

        public string Accept(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            return Write(Handle(true, httpRequest.QueryString), httpResponse);
        }

        public string Decline(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            return Write(Handle(false, httpRequest.QueryString), httpResponse);
        }

        private static string Write(Reply reply, OSHttpResponse httpResponse)
        {
            httpResponse.StatusCode = reply.Status;
            httpResponse.ContentType = "application/llsd+xml";
            return OSDParser.SerializeLLSDXmlString(reply.Body);
        }

        /// <summary>One request: the pure part, so a test can drive it without a listener.</summary>
        public Reply Handle(bool accept, NameValueCollection query)
        {
            try
            {
                if (!m_limiter.TryTake(m_agentId, m_perMinute))
                    return Failure(429, "Too many requests");

                string[] values = query == null ? null : query.GetValues("from");
                if (values == null || values.Length != 1 || !UUID.TryParse(values[0], out UUID from) || from == UUID.Zero)
                    return Failure(400, "from is the id of the account that made the offer");

                if (from == m_agentId)
                    return Success(false);

                switch ((accept ? m_accept : m_decline)(m_agentId, from))
                {
                    case Answer.Done: return Success(true);
                    case Answer.NoOffer: return Success(false);
                    default: return Failure(503, "Friendship offers are temporarily unavailable");
                }
            }
            catch (Exception e)
            {
                // The type only: the exception's text can hold a statement or an address.
                m_log.ErrorFormat("[FRIEND]: {0} for {1} failed ({2})", accept ? "AcceptFriendship" : "DeclineFriendship", m_agentId, e.GetType().Name);
                return Failure(500, "The offer could not be answered");
            }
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
