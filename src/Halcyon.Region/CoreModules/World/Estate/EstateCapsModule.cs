// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.CoreModules.World.Estate
{
    /// <summary>
    /// The capabilities <c>EstateAccess</c>, <c>EstateChangeInfo</c> and <c>DispatchRegionInfo</c> (handoff brief 20 session C item 6, <c>docs/estate-capabilities.md</c>): how the current viewers' estate
    /// tools read the access lists and write the estate's and the region's settings besides the <c>EstateOwnerMessage</c> messages. They run on the one logic of the messages
    /// (<see cref="EstateManagementModule.ChangeEstateInfo"/> and <see cref="EstateManagementModule.SetRegionInfo"/>) and the same permission test (<c>CanIssueEstateCommand</c>), so the two ways agree.
    /// The messages stay.
    /// </summary>
    public class EstateCapsModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>A change request is a map of a dozen scalars: a body of more than this is refused with 413 unread.</summary>
        private const int MaxChangeBytes = 4 * 1024;

        private Scene m_scene;
        private readonly AgentRateLimiter m_reads = new AgentRateLimiter();
        private readonly AgentRateLimiter m_changes = new AgentRateLimiter();

        public string Name { get { return "EstateCapsModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source) { }

        public void AddRegion(Scene scene) { m_scene = scene; }

        public void RegionLoaded(Scene scene) { scene.EventManager.OnRegisterCaps += OnRegisterCaps; }

        public void RemoveRegion(Scene scene)
        {
            scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            m_scene = null;
        }

        public void Close() { }

        private void OnRegisterCaps(UUID agentId, Caps caps)
        {
            Scene scene = m_scene;
            // The estate module is the one logic of both ways; a region without it has no estate tools to serve.
            EstateManagementModule estate = scene?.RequestModuleInterface<IEstateModule>() as EstateManagementModule;
            if (estate == null)
                return;

            EstateCaps handler = new EstateCaps(scene, estate, agentId, m_reads, m_changes);
            caps.RegisterHandler("EstateAccess", new RestStreamHandler("GET", caps.CapsBase + "/" + UUID.Random(), handler.GetAccess) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });
            caps.RegisterHandler("EstateChangeInfo", new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), handler.PostChangeInfo) { MaxRequestBytes = MaxChangeBytes });
            caps.RegisterHandler("DispatchRegionInfo", new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), handler.PostRegionInfo) { MaxRequestBytes = MaxChangeBytes });
        }

        /// <summary>What the three capabilities do for one agent. Public so a test can build one over a scene.</summary>
        public sealed class EstateCaps
        {
            /// <summary>The most entries of one list the answer carries (the viewer's own limits are 500 to 750); a longer list is cut and the rest is not sent, with one Info line of counts.</summary>
            public const int MaxListEntries = 20000;

            /// <summary>The most bytes the four lists of one answer take together: 1 MiB (the entries are measured once, so this holds whatever the ids are); the lists are cut to fit as well as to <see cref="MaxListEntries"/>.</summary>
            public const int MaxAnswerBytes = 1024 * 1024;

            /// <summary><c>EstateAccess</c> reads one agent may make in a minute: the viewer asks when the access tab opens and after each change it makes.</summary>
            public const int ReadsPerMinute = 30;

            /// <summary><c>EstateChangeInfo</c> and <c>DispatchRegionInfo</c> requests one agent may make in a minute (one budget for both), whether or not they were accepted.</summary>
            public const int ChangesPerMinute = 20;

            /// <summary>The largest sun hour the estate tools can send: a Linden hour is 0 to 24 and the tools add 6.</summary>
            public const double MaxSunHour = 30.0;

            /// <summary>The smallest sun hour of a fixed sun (6: the sun's position 0 plus six); the only smaller one the tools send is 0, "use the global time".</summary>
            public const double MinSunHour = 6.0;

            // The bits of the estate flags word that EstateManagementModule.ChangeEstateInfo reads (the viewer's REGION_FLAGS_*, in llregionflags.h).
            private const uint SunFixed = 0x00000010;
            private const uint ExternallyVisible = 0x00008000;
            private const uint DirectTeleport = 0x00100000;
            private const uint DenyAnonymous = 0x00800000;
            private const uint AllowVoice = 0x10000000;
            private const uint DenyAgeUnverified = 0x40000000;
            private const uint AllowEnvironmentOverride = 1u << 9;

            public sealed class Reply
            {
                public int Status;
                public OSD Body;
            }

            private readonly Scene m_scene;
            private readonly EstateManagementModule m_estate;
            private readonly UUID m_agentId;
            private readonly AgentRateLimiter m_reads, m_changes;

            public EstateCaps(Scene scene, EstateManagementModule estate, UUID agentId, AgentRateLimiter reads, AgentRateLimiter changes)
            {
                m_scene = scene;
                m_estate = estate;
                m_agentId = agentId;
                m_reads = reads;
                m_changes = changes;
            }

            private static Reply Failure(int status, string message)
            {
                return new Reply { Status = status, Body = new OSDMap { ["error"] = OSD.FromString(message) } };
            }

            /// <summary>The estate tools' own test, the one every estate message uses: the estate owner, a manager, a god.</summary>
            private bool Permitted() { return m_scene.Permissions.CanIssueEstateCommand(m_agentId, false); }

            #region EstateAccess

            /// <summary>
            /// <c>GET {cap}</c> (<c>LLPanelEstateAccess::requestEstateGetAccessCoro</c>): <c>{ AllowedAgents: [ { id } ], AllowedGroups: [ { id } ], BannedAgents: [ { id, ban_date, banning_id, last_login_date } ],
            /// Managers: [ { agent_id } ] }</c>, what the <c>getinfo</c> estate message sends as lists, for the same agents. Halcyon does not record when or by whom an agent was banned, or when they last logged in: the
            /// date the viewer reads as "not known" and the null id are sent, and the last login is left empty.
            /// </summary>
            public Reply Access()
            {
                if (!m_reads.TryTake(m_agentId, ReadsPerMinute))
                    return Failure(429, "Too many requests");
                if (!Permitted())
                    return Failure(403, "You are not permitted to see the estate access lists.");

                EstateSettings estate = m_scene.RegionInfo.EstateSettings;
                OSDArray allowed = new OSDArray(), groups = new OSDArray(), banned = new OSDArray(), managers = new OSDArray();

                // Each list is cut at MaxListEntries and all four together at MaxAnswerBytes (each entry's size is measured once, so the bound holds whatever the ids are): the managers first, then the agents allowed,
                // the groups and the bans. The message sends every entry; the viewer's own limits are 500 to 750 and a grid with more has had to raise them there too.
                int budget = MaxAnswerBytes - 4096;   // room for the answer's own envelope
                UUID[] managerIds = estate.EstateManagers, allowedIds = estate.EstateAccess, groupIds = estate.EstateGroups;

                // The bans as the message sends them: a null entry and the null id are not bans.
                List<UUID> bannedIds = new List<UUID>();
                foreach (EstateBan ban in estate.EstateBans)
                    if (ban != null && ban.BannedUserID != UUID.Zero)
                        bannedIds.Add(ban.BannedUserID);

                int managersSent = Take(managerIds.Length, ManagerEntryBytes, ref budget);
                for (int i = 0; i < managersSent; i++)
                    managers.Add(new OSDMap { ["agent_id"] = OSD.FromUUID(managerIds[i]) });
                int allowedSent = Take(allowedIds.Length, IdEntryBytes, ref budget);
                for (int i = 0; i < allowedSent; i++)
                    allowed.Add(new OSDMap { ["id"] = OSD.FromUUID(allowedIds[i]) });
                int groupsSent = Take(groupIds.Length, IdEntryBytes, ref budget);
                for (int i = 0; i < groupsSent; i++)
                    groups.Add(new OSDMap { ["id"] = OSD.FromUUID(groupIds[i]) });
                int bannedSent = Take(bannedIds.Count, BanEntryBytes, ref budget);
                for (int i = 0; i < bannedSent; i++)
                {
                    banned.Add(new OSDMap
                    {
                        ["id"] = OSD.FromUUID(bannedIds[i]),
                        ["ban_date"] = OSD.FromString("0000-00-00 00:00:00"),
                        ["banning_id"] = OSD.FromUUID(UUID.Zero),
                        ["last_login_date"] = OSD.FromString(string.Empty),
                    });
                }

                if (managersSent < managerIds.Length || allowedSent < allowedIds.Length || groupsSent < groupIds.Length || bannedSent < bannedIds.Count)
                {
                    // Counts only: no name or id of the estate's lists goes into a log.
                    m_log.InfoFormat("[ESTATE CAPS]: EstateAccess was cut to its bounds: managers {0} of {1}, allowed agents {2} of {3}, allowed groups {4} of {5}, banned agents {6} of {7}",
                        managersSent, managerIds.Length, allowedSent, allowedIds.Length, groupsSent, groupIds.Length, bannedSent, bannedIds.Count);
                }

                return new Reply
                {
                    Status = 200,
                    Body = new OSDMap { ["AllowedAgents"] = allowed, ["AllowedGroups"] = groups, ["BannedAgents"] = banned, ["Managers"] = managers },
                };
            }

            /// <summary>How many of <paramref name="count"/> entries of <paramref name="entryBytes"/> each are sent: at most <see cref="MaxListEntries"/> and what is left of the answer's size budget, which is reduced by them.</summary>
            private static int Take(int count, int entryBytes, ref int budget)
            {
                int n = Math.Max(0, Math.Min(Math.Min(count, MaxListEntries), budget / entryBytes));
                budget -= n * entryBytes;
                return n;
            }

            // The size of one entry as the answer serialises it (LLSD XML, UTF-8), taken from a sample: every id is the same length, so it is the size of any entry.
            private static int Measure(OSDMap entry) { return System.Text.Encoding.UTF8.GetByteCount(OSDParser.SerializeLLSDXmlString(entry)); }

            private static readonly int IdEntryBytes = Measure(new OSDMap { ["id"] = OSD.FromUUID(UUID.Random()) });
            private static readonly int ManagerEntryBytes = Measure(new OSDMap { ["agent_id"] = OSD.FromUUID(UUID.Random()) });
            private static readonly int BanEntryBytes = Measure(new OSDMap
            {
                ["id"] = OSD.FromUUID(UUID.Random()),
                ["ban_date"] = OSD.FromString("0000-00-00 00:00:00"),
                ["banning_id"] = OSD.FromUUID(UUID.Zero),
                ["last_login_date"] = OSD.FromString(string.Empty),
            });

            public string GetAccess(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                return Run("EstateAccess", httpResponse, () => Access());
            }

            #endregion

            #region EstateChangeInfo

            /// <summary>
            /// <c>POST {cap}</c> (<c>LLEstateInfoModel::commitEstateInfoCapsCoro</c>): the estate's settings as booleans and the sun hour. A field the request leaves out keeps its setting; a field of the
            /// <c>estatechangeinfo</c> flags word that the capability does not carry (deny identified, deny transacted) is kept too. The estate's name is not changed (the message does not change it either), and
            /// <c>override_public_access</c> and <c>block_bots</c> are accepted and not stored (Halcyon has no such setting; the message's flags word has no place for the first and ignores the second). The viewer
            /// reads nothing of the answer.
            /// </summary>
            public Reply ChangeInfo(OSD body)
            {
                if (!m_changes.TryTake(m_agentId, ChangesPerMinute))
                    return Failure(429, "Too many requests");
                if (!Permitted())
                    return Failure(403, "You are not permitted to change the estate.");

                if (!(body is OSDMap map))
                    return Failure(400, "The request is a map of the estate's settings.");

                uint flags = m_estate.GetEstateFlags();
                bool ok = true;
                flags = Bit(map, "is_sun_fixed", SunFixed, flags, ref ok);
                flags = Bit(map, "is_externally_visible", ExternallyVisible, flags, ref ok);
                flags = Bit(map, "allow_direct_teleport", DirectTeleport, flags, ref ok);
                flags = Bit(map, "deny_anonymous", DenyAnonymous, flags, ref ok);
                flags = Bit(map, "deny_age_unverified", DenyAgeUnverified, flags, ref ok);
                flags = Bit(map, "allow_voice_chat", AllowVoice, flags, ref ok);
                flags = Bit(map, "override_environment", AllowEnvironmentOverride, flags, ref ok);

                uint sun = m_estate.GetEstateSunParameter();
                if (map.TryGetValue("sun_hour", out OSD hour) && hour.Type != OSDType.Unknown)
                {
                    // The viewer's encoding: 0 is "use the global time", else the sun's position plus six hours, 6 to 30 (LLEstateInfoModel::getSunHour; EstateManagementModule.GetEstateSunParameter). Anything else
                    // is refused, a number between 0 and 6 included: it would be a sun before the start of the day.
                    if (!TryNumber(hour, out double value) || !(value == 0.0 || (value >= MinSunHour && value <= MaxSunHour)))   // not a number, or outside, fails (NaN fails both)
                        ok = false;
                    else
                        sun = (uint)(int)(value * 1024.0);   // as the viewer's message sends it: (S32)(hour * 1024)
                }

                if (!ok)
                    return Failure(400, "A setting is not of the type or in the range the estate tools send.");

                UUID invoice = map.TryGetValue("invoice", out OSD inv) && inv.Type == OSDType.UUID ? inv.AsUUID() : UUID.Random();
                // The estate tools are sent the estate's info afterwards, as the message does: to the agent's client when it is here (not to a circuit that is gone).
                IClientAPI client = m_scene.GetScenePresence(m_agentId)?.ControllingClient;
                // "Allow parcel environment" is switched first: when it cannot be (no environment state, or the store refused) nothing else is applied and the answer is an error, not success.
                if (!m_estate.ChangeEstateInfo(client, invoice, flags, sun, refuseWhenEnvironmentCannotBeSet: true))
                    return Failure(500, "The parcel environment setting could not be changed here, so nothing was changed.");
                return new Reply { Status = 200, Body = new OSDMap { ["success"] = OSD.FromBoolean(true) } };
            }

            private static uint Bit(OSDMap map, string key, uint bit, uint flags, ref bool ok)
            {
                if (!map.TryGetValue(key, out OSD value) || value.Type == OSDType.Unknown)
                    return flags;
                if (!TryBool(value, out bool on))
                {
                    ok = false;
                    return flags;
                }
                return on ? flags | bit : flags & ~bit;
            }

            public string PostChangeInfo(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                return Run("EstateChangeInfo", httpResponse, () => ChangeInfo(Parse(request)));
            }

            #endregion

            #region DispatchRegionInfo

            /// <summary>
            /// <c>POST {cap}</c> (<c>LLPanelRegionGeneralInfo::sendUpdate</c>): the region tab. <c>sim_access</c> (13, 21, 42) is the maturity, as in the <c>setregioninfo</c> message; <c>allow_land_resell</c> is the
            /// message's "block land resell" turned round; <c>block_parcel_search</c> is a field only the capability carries; <c>block_fly_over</c> is accepted and not stored (Halcyon has no such setting). A field
            /// left out keeps its setting. The agent limit is brought into 0 to 255 and a bonus that is not between 0 and <see cref="EstateManagementModule.MaxObjectBonus"/> is ignored (the message's logic, both ways).
            /// </summary>
            public Reply RegionInfo(OSD body)
            {
                if (!m_changes.TryTake(m_agentId, ChangesPerMinute))
                    return Failure(429, "Too many requests");
                if (!Permitted())
                    return Failure(403, "You are not permitted to change the region.");

                if (!(body is OSDMap map))
                    return Failure(400, "The request is a map of the region's settings.");

                RegionSettings current = m_scene.RegionInfo.RegionSettings;
                bool ok = true;
                bool blockTerraform = Flag(map, "block_terraform", current.BlockTerraform, ref ok);
                bool blockFly = Flag(map, "block_fly", current.BlockFly, ref ok);
                // a field the viewer leaves out is the box as it was shown: ticked only when the switch and the old setting are both on (review of the damage build, L5)
                bool allowDamage = Flag(map, "allow_damage", current.AllowDamage && m_scene.CombatSettings.EntireRegionDamage, ref ok);
                bool allowResell = Flag(map, "allow_land_resell", current.AllowLandResell, ref ok);
                bool restrictPush = Flag(map, "restrict_pushobject", current.RestrictPushing, ref ok);
                bool allowParcelChanges = Flag(map, "allow_parcel_changes", current.AllowLandJoinDivide, ref ok);
                bool? blockSearch = map.TryGetValue("block_parcel_search", out OSD search) && search.Type != OSDType.Unknown
                    ? (TryBool(search, out bool searchValue) ? searchValue : (bool?)BadBool(ref ok))
                    : null;
                // Accepted, checked for its type, and not stored: Halcyon has no setting to keep it in.
                if (map.TryGetValue("block_fly_over", out OSD flyOver) && flyOver.Type != OSDType.Unknown && !TryBool(flyOver, out _))
                    ok = false;

                int agentLimit = current.AgentLimit;
                if (map.TryGetValue("agent_limit", out OSD limit) && limit.Type != OSDType.Unknown)
                {
                    if (!TryNumber(limit, out double limitValue) || double.IsNaN(limitValue))
                        ok = false;
                    else
                        agentLimit = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, limitValue));
                }

                float bonus = (float)current.ObjectBonus;
                if (map.TryGetValue("prim_bonus", out OSD bonusValue) && bonusValue.Type != OSDType.Unknown)
                {
                    if (!TryNumber(bonusValue, out double b))
                        ok = false;
                    else
                        bonus = (float)b;   // an infinite or negative one is for the logic to ignore
                }

                int access = current.Maturity == 0 ? 13 : current.Maturity == 1 ? 21 : 42;
                if (map.TryGetValue("sim_access", out OSD simAccess) && simAccess.Type != OSDType.Unknown)
                {
                    if (!TryNumber(simAccess, out double a) || double.IsNaN(a) || double.IsInfinity(a))
                        ok = false;
                    else
                        access = (int)Math.Max(0, Math.Min(255, a));
                }

                if (!ok)
                    return Failure(400, "A setting is not of the type or in the range the estate tools send.");

                m_estate.SetRegionInfo(blockTerraform, blockFly, allowDamage, !allowResell, agentLimit, bonus, access, restrictPush, allowParcelChanges, blockSearch);
                return new Reply { Status = 200, Body = new OSDMap { ["success"] = OSD.FromBoolean(true) } };
            }

            private static bool Flag(OSDMap map, string key, bool current, ref bool ok)
            {
                if (!map.TryGetValue(key, out OSD value) || value.Type == OSDType.Unknown)
                    return current;
                if (!TryBool(value, out bool on))
                {
                    ok = false;
                    return current;
                }
                return on;
            }

            private static bool? BadBool(ref bool ok)
            {
                ok = false;
                return null;
            }

            public string PostRegionInfo(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                return Run("DispatchRegionInfo", httpResponse, () => RegionInfo(Parse(request)));
            }

            #endregion

            // The LLSD a viewer sends, read with the document guard (depth and node bounds) after the body limit has cut what is read.
            private static OSD Parse(string request)
            {
                return LlsdGuard.TryParse(request, MaxChangeBytes, out OSD parsed, out _) ? parsed : null;
            }

            /// <summary>A boolean as a viewer's checkbox gives it: an LLSD boolean, or an integer (0 is false).</summary>
            private static bool TryBool(OSD value, out bool result)
            {
                result = false;
                switch (value.Type)
                {
                    case OSDType.Boolean:
                        result = value.AsBoolean();
                        return true;
                    case OSDType.Integer:
                        result = value.AsInteger() != 0;
                        return true;
                    default:
                        return false;
                }
            }

            /// <summary>A number as a spinner or a combo gives it: real, integer, or a string of digits (the access combo's value is a string). Not a number, or not a finite one, is false.</summary>
            private static bool TryNumber(OSD value, out double result)
            {
                result = 0;
                switch (value.Type)
                {
                    case OSDType.Real:
                    case OSDType.Integer:
                        result = value.AsReal();
                        return true;
                    case OSDType.String:
                        string text = value.AsString();
                        return text.Length <= 32 && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out result);
                    default:
                        return false;
                }
            }

            private string Run(string capability, OSHttpResponse httpResponse, Func<Reply> action)
            {
                try
                {
                    Reply reply = action();
                    httpResponse.StatusCode = reply.Status;
                    httpResponse.ContentType = "application/llsd+xml";
                    return OSDParser.SerializeLLSDXmlString(reply.Body);
                }
                catch (Exception e)
                {
                    // The type only: the request is not worth logging.
                    m_log.ErrorFormat("[ESTATE CAPS]: {0} for {1} failed ({2})", capability, m_agentId, e.GetType().Name);
                    httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return OSDParser.SerializeLLSDXmlString(new OSDMap { ["error"] = OSD.FromString("The request could not be served") });
                }
            }
        }
    }
}
