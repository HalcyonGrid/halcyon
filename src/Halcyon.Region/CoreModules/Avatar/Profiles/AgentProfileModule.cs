// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Data.SimpleDB;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.CoreModules.Avatar.Profiles
{
    /// <summary>
    /// The capabilities <c>AgentProfile</c> and <c>UploadAgentProfileImage</c> (handoff brief 20 item 2, <c>docs/profiles.md</c>): how the current viewers read and write a profile instead of the
    /// <c>AvatarProperties*</c> messages and the web profile. They stand on the same logic as the UDP messages (<see cref="AvatarProfilesModule"/>: the same <c>UserService</c>, the same cleaning and
    /// bounds in <see cref="AvatarProfileRules"/>) and the same tables (<see cref="ProfileStore"/>), so a profile reads alike whichever way it was asked or written. The UDP messages stay.
    /// With <c>[AgentProfile] Enabled = false</c> neither capability is offered and a viewer falls back to them.
    /// </summary>
    public class AgentProfileModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The most bytes of a <c>PUT</c> body: two texts of 65000 bytes (4 bytes each as XML escapes might make 6 times that) and some fields.</summary>
        private const int MaxPutBytes = 1024 * 1024;

        /// <summary>The request for an uploader is a map of one string: a body of more than this is refused with 413 unread.</summary>
        private const int MaxAskBytes = 4 * 1024;

        private IConfigSource m_config;
        private AgentProfileSettings m_settings;
        private ProfileStore m_store;
        private Scene m_scene;
        private readonly AgentRateLimiter m_reads = new AgentRateLimiter();
        private readonly AgentRateLimiter m_writes = new AgentRateLimiter();
        private readonly AgentRateLimiter m_uploads = new AgentRateLimiter(TimeProvider.System, TimeSpan.FromHours(1));
        private readonly object m_writeLock = new object();

        public string Name { get { return "AgentProfileModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source) { m_config = source; }

        public void AddRegion(Scene scene) { m_scene = scene; }

        public void RegionLoaded(Scene scene)
        {
            m_settings = AgentProfileSettings.FromConfig(m_config);
            if (!m_settings.Enabled)
                return;

            string connection = m_config?.Configs["Startup"]?.GetString("core_connection_string", string.Empty);
            if (string.IsNullOrEmpty(connection))
            {
                m_log.Warn("[AGENT PROFILE]: [Startup] core_connection_string is not set, so the AgentProfile capabilities are off in this region.");
                return;
            }

            m_store = new ProfileStore(new ConnectionFactory("MySQL", connection));
            ProfileImageDecodeGate.Shared.Configure(m_settings.MaxConcurrentImageDecodes);
            scene.EventManager.OnRegisterCaps += OnRegisterCaps;
        }

        public void RemoveRegion(Scene scene)
        {
            scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            m_scene = null;
        }

        public void Close() { }

        private void OnRegisterCaps(UUID agentId, Caps caps)
        {
            AgentProfileCaps handler = new AgentProfileCaps(m_scene, m_settings, m_store, agentId, caps, m_reads, m_writes, m_uploads, m_writeLock);
            RestStreamHandler get = new RestStreamHandler("GET", caps.CapsBase + "/" + UUID.Random(), handler.GetProfile) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes };
            caps.RegisterHandler("AgentProfile", get);

            // The same capability URL takes a PUT for a change: the viewer reads one URL from the seed and uses it for both (put_avatar_properties_coro).
            caps.RegisterAdditionalVerb("AgentProfile", new RestStreamHandler("PUT", get.Path, handler.PutProfile) { MaxRequestBytes = MaxPutBytes });
            caps.RegisterHandler("UploadAgentProfileImage", new RestStreamHandler("POST", caps.CapsBase + "/" + UUID.Random(), handler.RequestImageUpload) { MaxRequestBytes = MaxAskBytes });
        }

        /// <summary>What the two capabilities do for one agent. Public so a test can build one over a scene.</summary>
        public class AgentProfileCaps
        {
            private readonly Scene m_scene;
            private readonly AgentProfileSettings m_settings;
            private readonly ProfileStore m_store;
            private readonly UUID m_agentId;
            private readonly Caps m_caps;
            private readonly AgentRateLimiter m_readLimiter, m_writeLimiter, m_uploadLimiter;
            private readonly object m_writeLock;

            public AgentProfileCaps(Scene scene, AgentProfileSettings settings, ProfileStore store, UUID agentId, Caps caps, AgentRateLimiter reads, AgentRateLimiter writes, AgentRateLimiter uploads, object writeLock)
            {
                m_scene = scene;
                m_settings = settings;
                m_store = store;
                m_agentId = agentId;
                m_caps = caps;
                m_readLimiter = reads;
                m_writeLimiter = writes;
                m_uploadLimiter = uploads;
                m_writeLock = writeLock;
            }

            #region Reading

            /// <summary>
            /// <c>GET {cap}/{avatar id}</c> (<c>LLAvatarPropertiesProcessor::requestAvatarPropertiesCoro</c>): the profile of any avatar, which is public as it is by UDP, with the one private part, the note the
            /// asking agent keeps about that avatar, taken from the asking agent's own row. Nothing of the account that is not on a profile (email, flags, login times, home) is in it.
            /// </summary>
            public string GetProfile(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    if (!m_readLimiter.TryTake(m_agentId, m_settings.ReadsPerMinute))
                    {
                        httpResponse.StatusCode = 429;
                        return Error("Too many requests");
                    }

                    if (!TryAvatarId(param, out UUID avatarId))
                    {
                        httpResponse.StatusCode = (int)HttpStatusCode.BadRequest;
                        return Error("The path ends with an avatar id");
                    }

                    UserProfileData profile = m_scene.CommsManager.UserService.GetUserProfile(avatarId);
                    if (profile == null)
                    {
                        httpResponse.StatusCode = (int)HttpStatusCode.NotFound;
                        return Error("No such avatar");
                    }

                    httpResponse.ContentType = "application/llsd+xml";
                    return OSDParser.SerializeLLSDXmlString(Describe(profile, m_store.GetNotes(m_agentId, avatarId), Groups(avatarId), m_store.GetPicks(avatarId)));
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[AGENT PROFILE]: A profile read by {0} failed ({1})", m_agentId, e.GetType().Name);
                    httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return Error("The profile could not be read");
                }
            }

            /// <summary>The groups a profile lists: the ones the member chose to list, and all of an agent's own (as the UDP <c>AvatarGroupsReply</c> does: <c>SendAvatarGroupsReply</c>).</summary>
            private List<GroupMembershipData> Groups(UUID avatarId)
            {
                List<GroupMembershipData> shown = new List<GroupMembershipData>();
                IGroupsModule groups = m_scene.RequestModuleInterface<IGroupsModule>();
                if (groups == null)
                    return shown;

                GroupMembershipData[] memberships = groups.GetMembershipData(avatarId);
                if (memberships != null)
                    foreach (GroupMembershipData membership in memberships)
                        if (membership.ListInProfile || avatarId == m_agentId)
                            shown.Add(membership);
                return shown;
            }

            /// <summary>
            /// The map the viewer reads (<c>requestAvatarPropertiesCoro</c>): <c>id</c>, <c>sl_image_id</c>, <c>fl_image_id</c>, <c>partner_id</c>, <c>sl_about_text</c>, <c>fl_about_text</c>, <c>member_since</c> (a date),
            /// <c>notes</c>, <c>allow_publish</c> (always true: Halcyon's people search lists every account), the account type (<c>charter_member</c>, or <c>caption</c> for an account with a custom type,
            /// as <see cref="AvatarProfileRules"/> gives the UDP reply), <c>groups</c> and <c>picks</c>. Not given, so the viewer's own default stands: <c>online</c> (the viewer says "undefined" for a
            /// stranger), <c>hide_age</c> (the viewer hides its checkbox when the field is missing), <c>identified</c> and <c>transacted</c>.
            /// </summary>
            public static OSDMap Describe(UserProfileData profile, string notes, IEnumerable<GroupMembershipData> groups, IEnumerable<KeyValuePair<UUID, string>> picks)
            {
                OSDMap map = new OSDMap
                {
                    ["id"] = OSD.FromUUID(profile.ID),
                    ["sl_image_id"] = OSD.FromUUID(profile.Image),
                    ["fl_image_id"] = OSD.FromUUID(profile.FirstLifeImage),
                    ["partner_id"] = OSD.FromUUID(profile.Partner),
                    ["sl_about_text"] = OSD.FromString(profile.AboutText ?? string.Empty),
                    ["fl_about_text"] = OSD.FromString(profile.FirstLifeAboutText ?? string.Empty),
                    ["member_since"] = OSD.FromDate(DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, profile.Created)).UtcDateTime),
                    ["notes"] = OSD.FromString(notes ?? string.Empty),
                    ["allow_publish"] = OSD.FromBoolean(true),
                };

                if (AvatarProfileRules.TryGetCaption(profile, out string caption, out int charterMember))
                    map["caption"] = OSD.FromString(caption);
                else
                    map["charter_member"] = OSD.FromInteger(charterMember);

                OSDArray groupList = new OSDArray();
                foreach (GroupMembershipData group in groups)
                    groupList.Add(new OSDMap { ["id"] = OSD.FromUUID(group.GroupID), ["name"] = OSD.FromString(group.GroupName ?? string.Empty), ["image_id"] = OSD.FromUUID(group.GroupPicture) });
                map["groups"] = groupList;

                OSDArray pickList = new OSDArray();
                foreach (KeyValuePair<UUID, string> pick in picks)
                    pickList.Add(new OSDMap { ["id"] = OSD.FromUUID(pick.Key), ["name"] = OSD.FromString(pick.Value ?? string.Empty) });
                map["picks"] = pickList;

                return map;
            }

            #endregion

            #region Writing

            /// <summary>The keys of a <c>PUT</c> the region keeps, and the two it accepts and does not (<c>allow_publish</c>, <c>hide_age</c>).</summary>
            private static readonly HashSet<string> OwnKeys = new HashSet<string> { "sl_about_text", "fl_about_text", "sl_image_id", "fl_image_id", "allow_publish", "hide_age", "notes" };

            /// <summary>
            /// <c>PUT {cap}/{avatar id}</c> with a map of the fields to change (<c>put_avatar_properties_coro</c>, <c>saveAgentUserInfoCoro</c>: one field at a time from the viewer). The agent may change its own
            /// <c>sl_about_text</c>, <c>fl_about_text</c>, <c>sl_image_id</c> and <c>fl_image_id</c> (the null id removes a picture), and keep a <c>notes</c> text about any avatar (the viewer puts it to the
            /// <b>other</b> avatar's URL); a request that names another avatar's profile with any other field is refused whole (403) and changes nothing. Every field is checked before any is applied: a text must
            /// be a string, is cleaned and bounded as the UDP path's is (<see cref="AvatarProfileRules"/>) and refused, not cut, when too long (400); an image must be a UUID. <c>allow_publish</c> and
            /// <c>hide_age</c> are accepted and not stored (see docs/profiles.md).
            /// </summary>
            public string PutProfile(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    if (!m_writeLimiter.TryTake(m_agentId, m_settings.WritesPerMinute))
                    {
                        httpResponse.StatusCode = 429;
                        return Error("Too many requests");
                    }

                    if (!TryAvatarId(param, out UUID target))
                    {
                        httpResponse.StatusCode = (int)HttpStatusCode.BadRequest;
                        return Error("The path ends with an avatar id");
                    }

                    OSDMap body = OSDParser.DeserializeLLSDXml(request) as OSDMap;
                    if (body == null)
                    {
                        httpResponse.StatusCode = (int)HttpStatusCode.BadRequest;
                        return Error("The body is a map");
                    }

                    ChangeResult result = Change(target, body);
                    httpResponse.StatusCode = result.Status;
                    httpResponse.ContentType = "application/llsd+xml";
                    return result.Status == 200 ? OSDParser.SerializeLLSDXmlString(new OSDMap()) : Error(result.Message);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[AGENT PROFILE]: A profile change by {0} failed ({1})", m_agentId, e.GetType().Name);
                    httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return Error("The profile could not be changed");
                }
            }

            public sealed class ChangeResult
            {
                public int Status = 200;
                public string Message;
            }

            /// <summary>The rules of <see cref="PutProfile"/>, away from the HTTP plumbing.</summary>
            public ChangeResult Change(UUID target, OSDMap body)
            {
                bool own = target == m_agentId;

                bool anyKnown = false;
                foreach (string key in body.Keys)
                {
                    if (!OwnKeys.Contains(key))
                        continue;   // a field the region does not know is not an error: a newer viewer may send more
                    anyKnown = true;
                    if (!own && key != "notes")
                        return new ChangeResult { Status = 403, Message = "Only the avatar's own profile may be changed" };
                }

                if (!anyKnown)
                    return new ChangeResult { Status = 400, Message = "Nothing to change" };

                string slAbout = null, flAbout = null, notes = null;
                UUID? slImage = null, flImage = null;

                if (body.TryGetValue("sl_about_text", out OSD value) && !TryText(value, AvatarProfileRules.MaxAboutBytes, out slAbout))
                    return new ChangeResult { Status = 400, Message = "sl_about_text is a text of at most " + AvatarProfileRules.MaxAboutBytes + " bytes" };
                if (body.TryGetValue("fl_about_text", out value) && !TryText(value, AvatarProfileRules.MaxAboutBytes, out flAbout))
                    return new ChangeResult { Status = 400, Message = "fl_about_text is a text of at most " + AvatarProfileRules.MaxAboutBytes + " bytes" };
                if (body.TryGetValue("notes", out value) && !TryText(value, m_settings.NotesMaxBytes, out notes))
                    return new ChangeResult { Status = 400, Message = "notes is a text of at most " + m_settings.NotesMaxBytes + " bytes" };
                if (body.TryGetValue("sl_image_id", out value))
                {
                    if (!TryImage(value, out UUID id))
                        return new ChangeResult { Status = 400, Message = "sl_image_id is an id" };
                    slImage = id;
                }
                if (body.TryGetValue("fl_image_id", out value))
                {
                    if (!TryImage(value, out UUID id))
                        return new ChangeResult { Status = 400, Message = "fl_image_id is an id" };
                    flImage = id;
                }

                // Everything that can be refused is checked before anything is written, so a refusal leaves nothing behind: the note's target must be an account (a note for an id that is nobody
                // would be a row nothing ever reads) and, for a note that is a new row, the owner must have room.
                bool writesNote = notes != null;
                if (writesNote && m_scene.CommsManager.UserService.GetUserProfile(target) == null)
                    return new ChangeResult { Status = 404, Message = "No such avatar" };
                if (writesNote && notes.TrimEnd().Length > 0 && m_store.WouldExceedNoteLimit(m_agentId, target, m_settings.MaxNotesPerAgent))
                    return new ChangeResult { Status = 409, Message = "Too many notes: delete one first" };

                // The profile first (a 404 there ends the request), then the note.
                if (own && (slAbout != null || flAbout != null || slImage.HasValue || flImage.HasValue))
                {
                    if (!UpdateProfile(slAbout, flAbout, slImage, flImage))
                        return new ChangeResult { Status = 404, Message = "No such avatar" };
                }

                if (writesNote)
                {
                    // The limit was checked above; the store checks it again in the one statement that writes, for a region that wrote at the same moment.
                    if (!m_store.SetNotes(m_agentId, target, notes, m_settings.MaxNotesPerAgent))
                        return new ChangeResult { Status = 409, Message = "Too many notes: delete one first" };
                }

                return new ChangeResult();
            }

            /// <summary>Changes the fields of the agent's own profile that are given, through the same user service the UDP update uses; false when the account cannot be found.</summary>
            private bool UpdateProfile(string slAbout, string flAbout, UUID? slImage, UUID? flImage)
            {
                lock (m_writeLock)
                {
                    UserProfileData profile = m_scene.CommsManager.UserService.GetUserProfile(m_agentId);
                    if (profile == null)
                        return false;

                    UserProfileFields changed = UserProfileFields.None;
                    if (slAbout != null)
                    {
                        profile.AboutText = slAbout;
                        changed |= UserProfileFields.AboutText;
                    }
                    if (flAbout != null)
                    {
                        profile.FirstLifeAboutText = flAbout;
                        changed |= UserProfileFields.FirstLifeAboutText;
                    }
                    if (slImage.HasValue)
                    {
                        profile.Image = slImage.Value;
                        changed |= UserProfileFields.Image;
                    }
                    if (flImage.HasValue)
                    {
                        profile.FirstLifeImage = flImage.Value;
                        changed |= UserProfileFields.FirstLifeImage;
                    }

                    return m_scene.CommsManager.UserService.UpdateUserProfile(profile, changed);
                }
            }

            private static bool TryText(OSD value, int maxBytes, out string clean)
            {
                clean = null;
                return value is OSDString text && AvatarProfileRules.TryCleanText(text.AsString(), maxBytes, out clean);
            }

            /// <summary>An image is a UUID value, or a string that is one; the null id is allowed (it removes the picture). Anything else is refused: a string that is not an id must not read as the null id.</summary>
            private static bool TryImage(OSD value, out UUID id)
            {
                id = UUID.Zero;
                if (value == null)
                    return false;

                switch (value.Type)
                {
                    case OSDType.UUID:
                        id = value.AsUUID();
                        return true;
                    case OSDType.String:
                        return UUID.TryParse(value.AsString(), out id);
                    case OSDType.Unknown:
                        return true;   // the viewer's null id is an empty <uuid/>, which some readers leave undefined
                    default:
                        return false;
                }
            }

            #endregion

            #region The picture

            /// <summary>
            /// <c>POST {cap}</c> with <c>{ "profile-image-asset": "sl_image_id" | "fl_image_id" }</c> (<c>post_profile_image</c>): answers <c>{ uploader: URL, state: "upload" }</c>. The viewer then posts the
            /// JPEG 2000 bytes to the uploader once (a URL of random bits, not derived from the capability's, used once, expiring: <see cref="Caps.RegisterUploader"/>, never logged) and reads
            /// <c>{ state: "complete", new_asset: id }</c>. The picture is stored as a <b>new</b> texture asset with an id the region makes (the viewer names no id, so no asset of anyone else can be
            /// replaced), created by the agent, after <see cref="ProfileImageRules"/>; and the agent's own profile is made to name it, which is what the viewer expects of the server.
            /// A ticket is limited to <c>ImageUploadsPerHour</c> an hour: every picture is an asset kept for ever.
            /// </summary>
            public string RequestImageUpload(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                try
                {
                    OSDMap map = OSDParser.DeserializeLLSDXml(request) as OSDMap;
                    string field = map != null && map.TryGetValue("profile-image-asset", out OSD value) && value is OSDString text ? text.AsString() : null;
                    if (field != "sl_image_id" && field != "fl_image_id")
                    {
                        httpResponse.StatusCode = (int)HttpStatusCode.BadRequest;
                        return Error("profile-image-asset is sl_image_id or fl_image_id");
                    }

                    if (!m_uploadLimiter.TryTake(m_agentId, m_settings.ImageUploadsPerHour))
                    {
                        httpResponse.StatusCode = 429;
                        return Error("Too many uploads");
                    }

                    ImageUploader uploader = new ImageUploader(this, field == "sl_image_id");
                    httpResponse.ContentType = "application/llsd+xml";
                    return OSDParser.SerializeLLSDXmlString(new OSDMap
                    {
                        ["uploader"] = OSD.FromString(m_caps.RegisterUploaderWithStatus(uploader.Upload, m_settings.MaxImageBytes)),
                        ["state"] = OSD.FromString("upload"),
                    });
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[AGENT PROFILE]: A profile picture request by {0} failed ({1})", m_agentId, e.GetType().Name);
                    httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return Error("The upload could not be set up");
                }
            }

            /// <summary>
            /// Checks, stores and applies a picture: the new asset's id, or null with the reason (in words that name nothing of the upload; <see cref="ProfileImageRules.BusyReason"/> when the process is decoding
            /// as many pictures as it allows). What is stored is the bare codestream <see cref="ProfileImageRules"/> found, never the bytes as sent.
            /// </summary>
            public UUID? StoreImage(byte[] data, bool secondLife, out string reason)
            {
                if (!ProfileImageRules.TryCheck(data, m_settings.MaxImageBytes, m_settings.MaxImageDimension, out byte[] codestream, out reason))
                    return null;

                UUID assetId = UUID.Random();   // never the viewer's: an upload cannot replace an asset
                // An asset records no creator (the AssetBase constructor ignores one), so the description says who uploaded it: an id, for the operator who has to find out.
                AssetBase asset = new AssetBase(assetId, "Profile picture", (sbyte)AssetType.Texture, m_agentId.ToString())
                {
                    Description = "Profile picture uploaded by " + m_agentId,
                    Data = codestream,
                    Local = false,
                    Temporary = false,
                };
                m_scene.CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
                m_log.InfoFormat("[AGENT PROFILE]: {0} stored profile picture asset {1}", m_agentId, assetId);

                if (!UpdateProfile(null, null, secondLife ? assetId : (UUID?)null, secondLife ? (UUID?)null : assetId))
                {
                    reason = "the profile could not be changed";
                    return null;
                }

                reason = null;
                return assetId;
            }

            /// <summary>
            /// What the one-shot uploader answers for the bytes posted to it: <c>state: complete</c> with the new asset (200), <c>state: error</c> for a picture that is refused (200, the viewer reads the state and asks
            /// for a new ticket) and, when the process is already decoding as many pictures as <c>MaxConcurrentImageDecodes</c> allows, <c>state: error</c> with <b>503</b>. The ticket is spent in every case.
            /// </summary>
            public (string Body, int Status) AcceptUpload(byte[] data, bool secondLife)
            {
                try
                {
                    UUID? id = StoreImage(data, secondLife, out string reason);
                    if (id.HasValue)
                        return (OSDParser.SerializeLLSDXmlString(new OSDMap { ["state"] = OSD.FromString("complete"), ["new_asset"] = OSD.FromUUID(id.Value) }), 200);

                    return (OSDParser.SerializeLLSDXmlString(new OSDMap { ["state"] = OSD.FromString("error"), ["message"] = OSD.FromString(reason ?? "failed") }),
                        reason == ProfileImageRules.BusyReason ? (int)HttpStatusCode.ServiceUnavailable : 200);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[AGENT PROFILE]: A profile picture upload by {0} failed ({1})", m_agentId, e.GetType().Name);
                    return (OSDParser.SerializeLLSDXmlString(new OSDMap { ["state"] = OSD.FromString("error"), ["message"] = OSD.FromString("failed") }), 200);
                }
            }

            /// <summary>One upload: takes the picture's bytes once. Anything but a stored picture the profile now names is <c>state: error</c>.</summary>
            private sealed class ImageUploader
            {
                private readonly AgentProfileCaps m_owner;
                private readonly bool m_secondLife;

                public ImageUploader(AgentProfileCaps owner, bool secondLife)
                {
                    m_owner = owner;
                    m_secondLife = secondLife;
                }

                public (string Body, int Status) Upload(byte[] data)
                {
                    return m_owner.AcceptUpload(data, m_secondLife);
                }
            }

            #endregion

            /// <summary>The last segment of what follows the capability's path, as an id.</summary>
            private static bool TryAvatarId(string param, out UUID id)
            {
                id = UUID.Zero;
                if (string.IsNullOrEmpty(param))
                    return false;

                int cut = param.IndexOf('?');
                string segment = (cut >= 0 ? param.Substring(0, cut) : param).Trim('/');
                return UUID.TryParse(segment, out id) && id != UUID.Zero;
            }

            private static string Error(string message)
            {
                return OSDParser.SerializeLLSDXmlString(new OSDMap { ["error"] = OSD.FromString(message) });
            }
        }
    }
}
