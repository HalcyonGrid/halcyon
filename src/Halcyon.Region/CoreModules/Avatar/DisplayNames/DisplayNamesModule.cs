// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Capabilities;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.CoreModules.Avatar.DisplayNames
{
    /// <summary>
    /// Display names (handoff brief 20 item 1, <c>docs/display-names.md</c>): the capabilities <c>GetDisplayNames</c> and <c>SetDisplayName</c> and the two events a viewer takes a name change from,
    /// <c>SetDisplayNameReply</c> (to the one who asked) and <c>DisplayNameUpdate</c> (to every viewer in the region, the one who changed it among them). A display name is a label beside the legacy
    /// name, which stays the account's identity everywhere on the wire: chat, instant messages and notices still carry the legacy name. With <c>[DisplayNames] Enabled = false</c> neither capability is
    /// offered and the viewer shows legacy names only.
    /// </summary>
    public class DisplayNamesModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>A change request is two names; a body of more than this is refused with 413 unread.</summary>
        private const int MaxSetBytes = 4 * 1024;

        private IConfigSource m_config;
        private DisplayNameSettings m_settings;
        private DisplayNameStore m_store;
        private DisplayNameDirectory m_directory;
        private Scene m_scene;
        private readonly AgentRateLimiter m_lookups = new AgentRateLimiter();
        private readonly AgentRateLimiter m_changes = new AgentRateLimiter();
        private readonly AgentRateLimiter m_searches = new AgentRateLimiter();
        private AvatarPickerSearch m_picker;

        public string Name { get { return "DisplayNamesModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source) { m_config = source; }

        public void AddRegion(Scene scene) { m_scene = scene; }

        public void RegionLoaded(Scene scene)
        {
            m_settings = DisplayNameSettings.FromConfig(m_config);
            if (!m_settings.Enabled)
                return;

            string connection = m_config?.Configs["Startup"]?.GetString("core_connection_string", string.Empty);
            if (string.IsNullOrEmpty(connection))
            {
                m_log.Warn("[DISPLAY NAMES]: [Startup] core_connection_string is not set, so display names are off in this region.");
                return;
            }

            DisplayNameStore store = new DisplayNameStore(new ConnectionFactory("MySQL", connection));

            // A grid whose core database has not had core upgrade 16 has no display names: say so once, here, and offer nothing, instead of answering 500 to every lookup. The table is looked for
            // when the region loads, so run `hc-database --upgrade --type core` before the regions start. A database that cannot be asked now is not taken for one without the table.
            try
            {
                if (!store.TableExists())
                {
                    m_log.Warn("[DISPLAY NAMES]: The core database has no display_names table (core upgrade 16), so display names are off in this region: run hc-database --upgrade --type core, then restart the region.");
                    return;
                }
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[DISPLAY NAMES]: The core database could not be asked whether it has the display_names table ({0}); the capabilities are offered.", e.GetType().Name);
            }

            m_store = store;
            // The avatar picker's search: the legacy half is the user service's own (the AvatarPickerRequest message's, so the two ways agree), the display name half a prefix match on this store.
            m_picker = new AvatarPickerSearch(
                query => scene.SceneGridService.GenerateAgentPickerRequestResponse(UUID.Zero, query)?.Select(a => a.AvatarID).ToList() ?? new List<UUID>(),
                store.FindByDisplayNamePrefix,
                store.Lookup);
            // The region's scripts ask this for display names (llGetDisplayName and llRequestDisplayName), so a script and the capability answer from the same record.
            m_directory = new DisplayNameDirectory(store.Get);
            scene.RegisterModuleInterface(m_directory);
            scene.EventManager.OnRegisterCaps += OnRegisterCaps;
        }

        public void RemoveRegion(Scene scene)
        {
            scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            if (m_directory != null)
                scene.UnregisterModuleInterface(m_directory);
            m_scene = null;
        }

        public void Close() { }

        private void OnRegisterCaps(UUID agentId, Caps caps)
        {
            DisplayNameCaps handler = new DisplayNameCaps(m_scene, m_settings, m_store, agentId, m_lookups, m_changes, m_directory, m_picker, m_searches);
            caps.RegisterHandler("GetDisplayNames", new RestStreamHandler("GET", caps.CapsBase + "/" + UUID.Random(), handler.GetDisplayNames) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });
            caps.RegisterHandler("SetDisplayName", new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), handler.SetDisplayName) { MaxRequestBytes = MaxSetBytes });
            if (m_picker != null)
                caps.RegisterHandler("AvatarPickerSearch", new RestStreamHandler("GET", caps.CapsBase + "/" + UUID.Random(), handler.PickerSearch) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });
        }

        /// <summary>What the two capabilities do for one agent. Public so a test can build one over a scene.</summary>
        public class DisplayNameCaps
        {
            private readonly Scene m_scene;
            private readonly DisplayNameSettings m_settings;
            private readonly DisplayNameStore m_store;
            private readonly UUID m_agentId;
            private readonly AgentRateLimiter m_lookupLimiter;
            private readonly AgentRateLimiter m_changeLimiter;
            private readonly DisplayNameDirectory m_directory;
            private readonly AvatarPickerSearch m_picker;
            private readonly AgentRateLimiter m_searchLimiter;

            /// <summary><c>AvatarPickerSearch</c> requests one agent may make in a minute: a search is a person typing a name and pressing Find.</summary>
            public const int SearchesPerMinute = 20;

            public DisplayNameCaps(Scene scene, DisplayNameSettings settings, DisplayNameStore store, UUID agentId, AgentRateLimiter lookups, AgentRateLimiter changes, DisplayNameDirectory directory = null,
                                   AvatarPickerSearch picker = null, AgentRateLimiter searches = null)
            {
                m_picker = picker;
                m_searchLimiter = searches;
                m_scene = scene;
                m_settings = settings;
                m_store = store;
                m_agentId = agentId;
                m_lookupLimiter = lookups;
                m_changeLimiter = changes;
                m_directory = directory;
            }

            #region GetDisplayNames

            /// <summary>
            /// <c>GET {cap}/?ids={uuid}&amp;ids={uuid}...</c> (<c>LLAvatarNameCache::requestNamesViaCapability</c>): <c>{ agents: [ one map per account ], bad_ids: [ the ids with no account ] }</c>.
            /// More ids than <c>MaxIdsPerLookup</c> is refused whole (400), and an agent that asks too often is told 429: the capability would otherwise be a way to walk the grid's accounts.
            /// The answer says how long a viewer may keep it (<c>Cache-Control: max-age</c>).
            /// </summary>
            public string GetDisplayNames(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    if (!m_lookupLimiter.TryTake(m_agentId, m_settings.LookupsPerMinute))
                    {
                        httpResponse.StatusCode = 429;
                        return Error("Too many requests");
                    }

                    string[] values = httpRequest.QueryString.GetValues("ids") ?? Array.Empty<string>();
                    if (values.Length > m_settings.MaxIdsPerLookup * 2)
                    {
                        httpResponse.StatusCode = (int)HttpStatusCode.BadRequest;
                        return Error("Too many ids");
                    }

                    // An id twice is asked once; one that is not an id is not an account either (it cannot be listed in bad_ids, which holds ids).
                    List<UUID> ids = new List<UUID>(values.Length);
                    HashSet<UUID> seen = new HashSet<UUID>();
                    foreach (string value in values)
                        if (UUID.TryParse(value, out UUID id) && seen.Add(id))
                            ids.Add(id);

                    if (ids.Count > m_settings.MaxIdsPerLookup)
                    {
                        httpResponse.StatusCode = (int)HttpStatusCode.BadRequest;
                        return Error("Too many ids");
                    }

                    Dictionary<UUID, AgentNames> found = m_store.Lookup(ids);
                    OSDArray agents = new OSDArray();
                    OSDArray bad = new OSDArray();
                    foreach (UUID id in ids)
                    {
                        if (id != UUID.Zero && found.TryGetValue(id, out AgentNames names))
                            agents.Add(Describe(names, m_settings));
                        else
                            bad.Add(OSD.FromUUID(id));
                    }

                    httpResponse.ContentType = "application/llsd+xml";
                    httpResponse.AddHeader("Cache-Control", "max-age=" + m_settings.CacheSeconds);
                    return OSDParser.SerializeLLSDXmlString(new OSDMap { ["agents"] = agents, ["bad_ids"] = bad });
                }
                catch (Exception e)
                {
                    // The type only: an id list is not worth logging.
                    m_log.ErrorFormat("[DISPLAY NAMES]: GetDisplayNames for {0} failed ({1})", m_agentId, e.GetType().Name);
                    httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return Error("The names could not be read");
                }
            }

            /// <summary>The map a viewer reads a name from (<c>LLAvatarName::fromLLSD</c>).</summary>
            public static OSDMap Describe(AgentNames names, DisplayNameSettings settings)
            {
                return new OSDMap
                {
                    ["id"] = OSD.FromUUID(names.Id),
                    ["username"] = OSD.FromString(DisplayNameRules.UserName(names.First, names.Last)),
                    ["display_name"] = OSD.FromString(names.EffectiveDisplayName),
                    ["legacy_first_name"] = OSD.FromString(names.First),
                    ["legacy_last_name"] = OSD.FromString(names.Last),
                    ["is_display_name_default"] = OSD.FromBoolean(names.IsDefault),
                    ["display_name_expires"] = OSD.FromDate(Date(names.Now + settings.CacheSeconds)),
                    ["display_name_next_update"] = OSD.FromDate(Date(names.NextChangeAt)),
                };
            }

            private static DateTime Date(long seconds)
            {
                return DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, Math.Min(seconds, 4294967295L))).UtcDateTime;
            }

            #endregion

            #region AvatarPickerSearch

            /// <summary>
            /// <c>GET {cap}/?page_size=100&amp;names=text</c> (<c>LLFloaterAvatarPicker::find</c>, <c>findByNameCoro</c>, <c>processResponse</c>): <c>{ agents: [ the records GetDisplayNames gives ] }</c>, the accounts whose legacy
            /// name or display name starts with the text (<see cref="AvatarPickerSearch"/>). A text with fewer than two letters or digits finds nothing (after it is cleaned as the legacy search cleans it), a text of more
            /// than 64 characters or with a control character is <c>400</c> (the viewer shows its error text for a 400), an agent may search 20 times a minute, then <c>429</c>, and so is a search made while the
            /// process's four display-name queries are all running. Only what <c>GetDisplayNames</c> already gives anyone is in the answer.
            /// </summary>
            public string PickerSearch(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    if (!m_searchLimiter.TryTake(m_agentId, SearchesPerMinute))
                    {
                        httpResponse.StatusCode = 429;
                        return Error("Too many requests");
                    }

                    int.TryParse(httpRequest.QueryString["page_size"], out int pageSize);
                    AvatarPickerSearch.Result result = m_picker.Find(httpRequest.QueryString["names"], pageSize);
                    if (result.Status == 429)
                    {
                        // The display-name queries are all busy (a process-wide cap): try again in a moment.
                        httpResponse.StatusCode = 429;
                        httpResponse.AddHeader("Retry-After", "2");
                        return Error("Too many searches at the moment");
                    }
                    if (result.Status != 200)
                    {
                        httpResponse.StatusCode = result.Status;
                        return Error("That is not a name to search for");
                    }

                    OSDArray agents = new OSDArray();
                    foreach (AgentNames names in result.Agents)
                        agents.Add(Describe(names, m_settings));

                    httpResponse.ContentType = "application/llsd+xml";
                    return OSDParser.SerializeLLSDXmlString(new OSDMap { ["agents"] = agents });
                }
                catch (Exception e)
                {
                    // The type only: the text searched for is not worth logging.
                    m_log.ErrorFormat("[DISPLAY NAMES]: AvatarPickerSearch for {0} failed ({1})", m_agentId, e.GetType().Name);
                    httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return Error("The search could not be made");
                }
            }

            #endregion

            #region SetDisplayName

            /// <summary>The outcome of a change request, as the event the viewer reads it from.</summary>
            public sealed class ChangeResult
            {
                /// <summary>200 on success; 400, 403, 404 or 409 otherwise: the viewer only asks whether it is 200 and, on 409, fetches the name again.</summary>
                public int Status;
                public string Reason;
                /// <summary>The names after the change when it was made, else null.</summary>
                public AgentNames After;
                /// <summary>The viewer's notification of this name (<c>error_tag</c>), when it has one.</summary>
                public string ErrorTag;
                /// <summary>An English text for a failure the viewer has no notification for.</summary>
                public string Description;
                /// <summary>What the name was before, when it was changed.</summary>
                public string Before;
            }

            /// <summary>
            /// <c>POST {cap}</c> with <c>{ display_name: [ old, new ] }</c> (<c>LLViewerDisplayName::set</c>). The HTTP answer is only 200 (or 413/429); the outcome comes as the event
            /// <c>SetDisplayNameReply</c> on the event queue, as the viewer expects (<c>LLSetDisplayNameReply</c>), and a change is announced to the region with <c>DisplayNameUpdate</c>.
            /// </summary>
            public string SetDisplayName(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    if (!m_changeLimiter.TryTake(m_agentId, m_settings.ChangeRequestsPerMinute))
                    {
                        httpResponse.StatusCode = 429;
                        return Error("Too many requests");
                    }

                    string oldName, newName;
                    OSDMap map = OSDParser.DeserializeLLSDXml(request) as OSDMap;
                    OSDArray pair = map != null && map.TryGetValue("display_name", out OSD value) ? value as OSDArray : null;
                    if (pair == null || pair.Count != 2 || pair[0].Type != OSDType.String || pair[1].Type != OSDType.String)
                    {
                        httpResponse.StatusCode = (int)HttpStatusCode.BadRequest;
                        return Error("display_name is an array of the old and the new name");
                    }

                    oldName = pair[0].AsString();
                    newName = pair[1].AsString();

                    ChangeResult result = Change(oldName, newName);
                    SendReply(result);
                    if (result.Status == 200 && result.Before != null)
                        Announce(result);

                    httpResponse.ContentType = "application/llsd+xml";
                    return OSDParser.SerializeLLSDXmlString(new OSDMap());
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[DISPLAY NAMES]: SetDisplayName for {0} failed ({1})", m_agentId, e.GetType().Name);
                    httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return Error("The name could not be changed");
                }
            }

            /// <summary>
            /// Applies the rules to one request: <paramref name="oldName"/> is the name the viewer believes is current (when it is not, 409 and nothing changes), <paramref name="newName"/> the one asked
            /// for. Empty, or the account's own legacy name or user name, is a reset. A change waits for <c>ChangeIntervalDays</c> since the last; a reset never waits and never starts a wait; an
            /// account an operator blocked changes nothing.
            /// </summary>
            public ChangeResult Change(string oldName, string newName)
            {
                if (!m_settings.Enabled)
                    return Failure(403, "Forbidden", "SetDisplayNameFailedGeneric", null);

                ChangeResult refused = CheckName(newName, m_settings, out DisplayNameRules.Verdict verdict, out string name);
                if (refused != null)
                    return refused;

                AgentNames current = m_store.Get(m_agentId);
                if (current == null)
                    return Failure(404, "Not Found", "SetDisplayNameFailedGeneric", null);

                // The viewer says which name it is changing from, so that a change made somewhere else since it last asked is not overwritten blind: it asks again (LLSetDisplayNameReply).
                if (!string.Equals(oldName, current.EffectiveDisplayName, StringComparison.Ordinal))
                    return Failure(409, "Conflict", "SetDisplayNameFailedGeneric", null);

                if (current.IsBlocked)
                    return Failure(403, "Forbidden", "SetDisplayNameBlocked", null);

                bool reset = verdict == DisplayNameRules.Verdict.Reset || DisplayNameRules.IsTheLegacyName(name, current.First, current.Last);
                string before = current.EffectiveDisplayName;

                if (reset)
                {
                    if (current.IsDefault)
                        return Success(current, null);   // nothing to take away

                    if (!m_store.TryReset(m_agentId, current.StoredDisplayName))
                        return Failure(409, "Conflict", "SetDisplayNameFailedGeneric", null);
                }
                else
                {
                    if (string.Equals(name, current.StoredDisplayName, StringComparison.Ordinal))
                        return Success(current, null);   // the same name again: no change, and no wait started

                    if (current.Now < current.NextChangeAt)
                        return Failure(403, "Forbidden", "AgentDisplayNameUpdateThresholdExceeded", null);

                    if (!m_store.TrySet(m_agentId, current.StoredDisplayName, name, m_settings.ChangeIntervalDays * 86400))
                        return Failure(409, "Conflict", "SetDisplayNameFailedGeneric", null);
                }

                // The scripts of this region see the new name at once; another region's scripts within DisplayNameDirectory.Seconds.
                m_directory?.Forget(m_agentId);
                AgentNames after = m_store.Get(m_agentId) ?? current;
                return Success(after, before);
            }

            /// <summary>The refusal for a name that is not allowed, with the viewer's own notification for it; null when the name is allowed (or is a reset).</summary>
            public static ChangeResult CheckName(string requested, DisplayNameSettings settings, out DisplayNameRules.Verdict verdict, out string name)
            {
                verdict = DisplayNameRules.Check(requested, settings.MaxLength, out name);
                switch (verdict)
                {
                    case DisplayNameRules.Verdict.TooLong:
                        return Failure(400, "Bad Request", null, "That name is too long: display names can have a maximum of " + settings.MaxLength + " characters.");
                    case DisplayNameRules.Verdict.InvalidCharacters:
                        return Failure(400, "Bad Request", "AgentDisplayNameSetInvalidUnicode", null);
                    case DisplayNameRules.Verdict.OnlyPunctuation:
                        return Failure(400, "Bad Request", "AgentDisplayNameSetOnlyPunctuation", null);
                    default:
                        return null;
                }
            }

            private static ChangeResult Failure(int status, string reason, string tag, string description)
            {
                return new ChangeResult { Status = status, Reason = reason, ErrorTag = tag, Description = description };
            }

            private static ChangeResult Success(AgentNames after, string before)
            {
                return new ChangeResult { Status = 200, Reason = "OK", After = after, Before = before };
            }

            /// <summary>The event the viewer's reply handler reads: <c>{ status, reason, content }</c>, with the new name or the reason.</summary>
            public static OSD ReplyEvent(ChangeResult result)
            {
                OSDMap content = new OSDMap();
                if (result.Status == 200)
                {
                    content["display_name"] = OSD.FromString(result.After.EffectiveDisplayName);
                }
                else
                {
                    if (result.ErrorTag != null)
                        content["error_tag"] = OSD.FromString(result.ErrorTag);
                    if (result.Description != null)
                        content["error_description"] = new OSDMap { ["en"] = OSD.FromString(result.Description) };
                }

                return EventQueueHelper.BuildEvent("SetDisplayNameReply", new OSDMap
                {
                    ["status"] = OSD.FromInteger(result.Status),
                    ["reason"] = OSD.FromString(result.Reason),
                    ["content"] = content,
                });
            }

            /// <summary>The event that tells a viewer a name changed (<c>LLDisplayNameUpdate</c>): who, what they were called, and their record as <c>GetDisplayNames</c> gives it.</summary>
            public static OSD UpdateEvent(ChangeResult result, DisplayNameSettings settings)
            {
                return EventQueueHelper.BuildEvent("DisplayNameUpdate", new OSDMap
                {
                    ["agent_id"] = OSD.FromUUID(result.After.Id),
                    ["old_display_name"] = OSD.FromString(result.Before),
                    ["agent"] = Describe(result.After, settings),
                });
            }

            private void SendReply(ChangeResult result)
            {
                IEventQueue queue = m_scene.RequestModuleInterface<IEventQueue>();
                if (queue != null)
                    queue.Enqueue(ReplyEvent(result), m_agentId);
            }

            /// <summary>
            /// Tells the viewers in this region (root and child agents: whoever has the avatar in view, and the changing agent's own) that the name changed: the update names the avatar, so a viewer that may not
            /// see it (it is on a closed parcel, ADR 0049 point 2) is not sent it. A friend, or anyone, in another region is not told: its viewer asks again when the name it holds expires (<c>CacheSeconds</c>),
            /// which is the longest a name is out of date there.
            /// </summary>
            internal void Announce(ChangeResult result)
            {
                IEventQueue queue = m_scene.RequestModuleInterface<IEventQueue>();
                if (queue == null)
                    return;

                OSD update = UpdateEvent(result, m_settings);
                ScenePresence changer = m_scene.GetScenePresence(m_agentId);   // none when the agent has left this region meanwhile: there is no zone to hide, and the name is told as it was
                m_scene.ForEachClient(client =>
                {
                    ScenePresence observer = changer == null ? null : m_scene.GetScenePresence(client.AgentId);
                    if (changer == null || observer == null || ParcelPrivacy.MaySee(observer, changer))
                        queue.Enqueue(update, client.AgentId);
                });
            }

            #endregion

            private static string Error(string message)
            {
                return OSDParser.SerializeLLSDXmlString(new OSDMap { ["error"] = OSD.FromString(message) });
            }
        }
    }
}
