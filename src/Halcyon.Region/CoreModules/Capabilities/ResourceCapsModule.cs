// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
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

namespace Halcyon.Region.CoreModules.Capabilities
{
    /// <summary>
    /// The capabilities <c>AttachmentResources</c> and <c>LandResources</c> (handoff brief 20 session C item 6, <c>docs/estate-capabilities.md</c>): the lists behind the viewer's "My Scripts" panel, the
    /// "Wearing" panel's temporary attachments and the land's "Script Limits" floater. <b>Halcyon answers what it knows and nothing it does not</b>: which attachments the agent wears, and which scripted
    /// objects stand on a parcel (with their names, owners and positions), but no memory or URL numbers (the script engine can report a script's memory only through a scheduler request that waits
    /// up to ten seconds, which a list of objects cannot afford) and no summary: a field Halcyon has no number for is left out (the viewer reads a missing one as zero, so each row shows 0 KB and 0 URLs and the totals line is blank: <c>docs/estate-capabilities.md</c> says so).
    /// </summary>
    public class ResourceCapsModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The land request is a map of one id: a body of more than this is refused with 413 unread.</summary>
        private const int MaxLandRequestBytes = 1024;

        private Scene m_scene;
        private readonly AgentRateLimiter m_reads = new AgentRateLimiter();

        public string Name { get { return "ResourceCapsModule"; } }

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
            if (scene == null)
                return;

            string landPath = caps.CapsBase + "/" + UUID.Random();
            ResourceCaps handler = new ResourceCaps(scene, agentId, m_reads, caps.HttpListener.PublicServerURI + landPath);

            caps.RegisterHandler("AttachmentResources", new RestStreamHandler("GET", caps.CapsBase + "/" + UUID.Random(), handler.GetAttachments) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });

            // The viewer posts the parcel to the capability and is answered with two more URLs, which it reads with GET: the summary and the details. They are the capability's own URL, so they go with it
            // when the agent's capabilities are removed (RegisterAdditionalVerb), and are never a path another agent could guess.
            caps.RegisterHandler("LandResources", new RestStreamHandler("POST", landPath, handler.PostLand) { MaxRequestBytes = MaxLandRequestBytes });
            caps.RegisterAdditionalVerb("LandResources", new RestStreamHandler("GET", landPath, handler.GetLand) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });
        }

        /// <summary>What the two capabilities do for one agent. Public so a test can build one over a scene.</summary>
        public sealed class ResourceCaps
        {
            /// <summary>The most objects the details of one parcel list.</summary>
            public const int MaxObjects = 2000;

            /// <summary>The most attachments listed (an avatar wears at most 55 points and a point holds several).</summary>
            public const int MaxAttachments = 255;

            /// <summary>Requests of each kind one agent may make in a minute: the floaters ask when they open and when "Refresh" is pressed.</summary>
            public const int ReadsPerMinute = 30;

            /// <summary>The longest a name is sent, in characters (an object's name is 63 characters in the viewer).</summary>
            public const int MaxNameLength = 255;

            public sealed class Reply
            {
                public int Status;
                public OSD Body;
            }

            private readonly Scene m_scene;
            private readonly UUID m_agentId;
            private readonly AgentRateLimiter m_reads;
            private readonly string m_landUrl;

            public ResourceCaps(Scene scene, UUID agentId, AgentRateLimiter reads, string landUrl)
            {
                m_scene = scene;
                m_agentId = agentId;
                m_reads = reads;
                m_landUrl = landUrl;
            }

            private static Reply Failure(int status, string message)
            {
                return new Reply { Status = status, Body = new OSDMap { ["error"] = OSD.FromString(message) } };
            }

            private static string Clean(string name)
            {
                string text = XmlSafeText.Clean(name ?? string.Empty);
                return text.Length > MaxNameLength ? text.Substring(0, MaxNameLength) : text;
            }

            #region AttachmentResources

            // The viewer's own names for the attachment points (strings.xml "Avatar Skeleton"; the panel turns the name into text with LLTrans::getString). The HUD points have none there: a HUD
            // attachment is listed with no location, which the panel reads as blank.
            private static readonly string[] s_points =
            {
                null, "Chest", "Skull", "Left Shoulder", "Right Shoulder", "Left Hand", "Right Hand", "Left Foot", "Right Foot", "Spine", "Pelvis",
                "Mouth", "Chin", "Left Ear", "Right Ear", "Left Eyeball", "Right Eyeball", "Nose", "R Upper Arm", "R Forearm", "L Upper Arm",
                "L Forearm", "Right Hip", "R Upper Leg", "R Lower Leg", "Left Hip", "L Upper Leg", "L Lower Leg", "Stomach", "Left Pec", "Right Pec",
                null, null, null, null, null, null, null, null,
                "Neck", "Avatar Center", "Left Ring Finger", "Right Ring Finger", "Tail Base", "Tail Tip", "Left Wing", "Right Wing", "Jaw", "Alt Left Ear",
                "Alt Right Ear", "Alt Left Eye", "Alt Right Eye", "Tongue", "Groin", "Left Hind Foot", "Right Hind Foot",
            };

            /// <summary>The viewer's name of an attachment point, or null when it has none (a HUD point, or a number that is not a point).</summary>
            public static string PointName(byte point)
            {
                return point < s_points.Length ? s_points[point] : null;
            }

            /// <summary>
            /// <c>GET {cap}</c> (<c>LLFloaterMyScripts::setAttachmentDetails</c>, <c>LLPanelWearing::setAttachmentDetails</c>): <c>{ attachments: [ { location, objects: [ { id, name, resources: { } } ] } ] }</c>,
            /// the agent's own attachments (a root agent in this region; none otherwise), grouped by attachment point. <c>resources</c> is empty: no memory or URL number is made up, and there is no <c>summary</c>.
            /// </summary>
            public Reply Attachments()
            {
                if (!m_reads.TryTake(m_agentId, ReadsPerMinute))
                    return Failure(429, "Too many requests");

                OSDArray points = new OSDArray();
                ScenePresence presence = m_scene.GetScenePresence(m_agentId);
                if (presence != null && !presence.IsChildAgent)
                {
                    SortedDictionary<byte, OSDArray> byPoint = new SortedDictionary<byte, OSDArray>();
                    int count = 0;
                    foreach (SceneObjectGroup group in presence.GetAttachments())
                    {
                        if (group == null || group.RootPart == null)
                            continue;
                        if (count++ >= MaxAttachments)
                            break;

                        if (!byPoint.TryGetValue(group.AttachmentPoint, out OSDArray objects))
                            byPoint[group.AttachmentPoint] = objects = new OSDArray();
                        objects.Add(new OSDMap
                        {
                            ["id"] = OSD.FromUUID(group.UUID),
                            ["name"] = OSD.FromString(Clean(group.RootPart.Name)),
                            ["resources"] = new OSDMap(),
                        });
                    }

                    foreach (KeyValuePair<byte, OSDArray> point in byPoint)
                    {
                        OSDMap entry = new OSDMap { ["objects"] = point.Value };
                        string name = PointName(point.Key);
                        if (name != null)
                            entry["location"] = OSD.FromString(name);
                        points.Add(entry);
                    }
                }

                return new Reply { Status = 200, Body = new OSDMap { ["attachments"] = points } };
            }

            public string GetAttachments(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                return Run("AttachmentResources", httpResponse, () => Attachments());
            }

            #endregion

            #region LandResources

            private const string SummaryKind = "summary", DetailsKind = "details";

            /// <summary>The one text of the <c>404</c>: a parcel that is not in this region, a point outside it, and a parcel the agent may not list.</summary>
            private const string NoSuchParcel = "There is no such parcel for you in this region.";

            /// <summary>
            /// The parcel the viewer names: its global id, or the "fake" id the viewer is given for a place it was told about by location (<c>Util.BuildFakeParcelID</c>, which names the region and the point),
            /// when that is a point of this region. Null when there is none here.
            /// </summary>
            private ILandObject FindParcel(UUID id)
            {
                if (id == UUID.Zero || m_scene.LandChannel == null)
                    return null;

                foreach (ILandObject parcel in m_scene.LandChannel.AllParcels())
                    if (parcel.landData.GlobalID == id)
                        return parcel;

                // A point is two sixteen bit numbers: any agent may name one outside the region, and the land module throws (and warns) for it, so it is a parcel that is not here and nothing more.
                Util.ParseFakeParcelID(id, out ulong handle, out uint x, out uint y);
                if (handle != m_scene.RegionInfo.RegionHandle || x >= Constants.RegionSize || y >= Constants.RegionSize)
                    return null;
                return m_scene.LandChannel.GetLandObject((int)x, (int)y);
            }

            /// <summary>The parcel's script lists are for the ones who may see the parcel's objects: the test the <c>ParcelObjectOwnersRequest</c> message uses (<c>LandObject.sendLandObjectOwners</c>).</summary>
            private bool MayList(ILandObject parcel)
            {
                return m_scene.Permissions.CanEditParcel(m_agentId, parcel, GroupPowers.LandOptions);
            }

            /// <summary>
            /// The parcel the agent may list, or null: a parcel that is not here and one the agent may not list are the same answer (a <c>404</c>), so the answer says nothing about a parcel the agent may not see.
            /// </summary>
            private ILandObject FindListableParcel(UUID id)
            {
                ILandObject parcel = FindParcel(id);
                return parcel != null && MayList(parcel) ? parcel : null;
            }

            /// <summary>
            /// <c>POST {cap}</c> with <c>{ parcel_id }</c> (<c>LLPanelScriptLimitsRegionMemory::getLandScriptResourcesCoro</c>): <c>{ ScriptResourceSummary: url, ScriptResourceDetails: url }</c>. A parcel that is not here, a point outside the region and a parcel the agent
            /// may not list are all the same <c>404</c>, so the answer says nothing about a parcel the agent may not see.
            /// </summary>
            public Reply Land(OSD body)
            {
                if (!m_reads.TryTake(m_agentId, ReadsPerMinute))
                    return Failure(429, "Too many requests");

                if (!(body is OSDMap map) || !map.TryGetValue("parcel_id", out OSD id) || id.Type != OSDType.UUID)
                    return Failure(400, "The request is a map with the parcel_id.");

                if (FindListableParcel(id.AsUUID()) == null)
                    return Failure(404, NoSuchParcel);

                string parcelId = id.AsUUID().ToString();
                return new Reply
                {
                    Status = 200,
                    Body = new OSDMap
                    {
                        ["ScriptResourceSummary"] = OSD.FromString(m_landUrl + "/" + SummaryKind + "/" + parcelId),
                        ["ScriptResourceDetails"] = OSD.FromString(m_landUrl + "/" + DetailsKind + "/" + parcelId),
                    },
                };
            }

            /// <summary>
            /// <c>GET {cap}/summary/{parcel}</c>: an empty map. The viewer reads <c>summary.used</c> and <c>summary.available</c> (memory and URLs): Halcyon has no budget of either for a parcel and no cheap
            /// count of what is used, so it sends neither (the viewer logs that the summary has no memory and URL information and leaves the totals line blank; each row shows 0 KB and 0 URLs), and the floater's "Refresh" is enabled by the answer.
            /// <c>GET {cap}/details/{parcel}</c>: <c>{ parcels: [ { id, local_id, name, owner_id, is_group_owned, objects: [ { id, name, owner_id, is_group_owned, location, resources: { } } ] } ] }</c>,
            /// the scripted objects over the parcel (the set the parcel's land impact is counted from), at most <see cref="MaxObjects"/>.
            /// </summary>
            public Reply LandGet(string path)
            {
                if (!m_reads.TryTake(m_agentId, ReadsPerMinute))
                    return Failure(429, "Too many requests");

                string[] parts = (path ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !UUID.TryParse(parts[parts.Length - 1], out UUID id))
                    return Failure(404, "Not found");
                string kind = parts[parts.Length - 2];

                ILandObject parcel = FindListableParcel(id);
                if (parcel == null)
                    return Failure(404, NoSuchParcel);

                if (kind == SummaryKind)
                    return new Reply { Status = 200, Body = new OSDMap() };
                if (kind != DetailsKind)
                    return Failure(404, "Not found");

                OSDArray objects = new OSDArray();
                foreach (SceneObjectGroup group in parcel.GetScriptedPrimsOver())
                {
                    if (objects.Count >= MaxObjects)
                        break;
                    if (group == null || group.RootPart == null)
                        continue;
                    Vector3 position = group.AbsolutePosition;
                    objects.Add(new OSDMap
                    {
                        ["id"] = OSD.FromUUID(group.UUID),
                        ["name"] = OSD.FromString(Clean(group.RootPart.Name)),
                        ["owner_id"] = OSD.FromUUID(group.OwnerID),
                        ["is_group_owned"] = OSD.FromBoolean(group.OwnerID == group.GroupID && group.GroupID != UUID.Zero),
                        ["location"] = new OSDArray { OSD.FromReal(position.X), OSD.FromReal(position.Y), OSD.FromReal(position.Z) },
                        ["resources"] = new OSDMap(),
                    });
                }

                OSDMap entry = new OSDMap
                {
                    ["id"] = OSD.FromUUID(parcel.landData.GlobalID),
                    ["local_id"] = OSD.FromInteger(parcel.landData.LocalID),
                    ["name"] = OSD.FromString(Clean(parcel.landData.Name)),
                    ["owner_id"] = OSD.FromUUID(parcel.landData.OwnerID),
                    ["is_group_owned"] = OSD.FromBoolean(parcel.landData.IsGroupOwned),
                    ["objects"] = objects,
                };
                return new Reply { Status = 200, Body = new OSDMap { ["parcels"] = new OSDArray { entry } } };
            }

            public string PostLand(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                return Run("LandResources", httpResponse, () => Land(LlsdGuard.TryParse(request, MaxLandRequestBytes, out OSD parsed, out _) ? parsed : null));
            }

            public string GetLand(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                return Run("LandResources", httpResponse, () => LandGet(path));
            }

            #endregion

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
                    // The type only: names and ids are not worth logging.
                    m_log.ErrorFormat("[RESOURCE CAPS]: {0} for {1} failed ({2})", capability, m_agentId, e.GetType().Name);
                    httpResponse.StatusCode = (int)HttpStatusCode.InternalServerError;
                    return OSDParser.SerializeLLSDXmlString(new OSDMap { ["error"] = OSD.FromString("The request could not be served") });
                }
            }
        }
    }
}
