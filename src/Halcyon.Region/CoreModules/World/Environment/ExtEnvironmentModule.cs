// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Net;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>
    /// The <c>ExtEnvironment</c> capability: the region's and its parcels' extended (EEP) environments, read, set and reset by the viewers (handoff brief 16 item 3, docs/environment.md).
    /// A region's environment is changed by an estate manager; a parcel's by the parcel's owner (or a member of its group with the land-environment power, or an estate manager) when the
    /// region allows parcel environments. Everyone in the region may read them. A change is stored before it is seen, and then the agents are told: the region's change by a
    /// <c>RegionInfo</c> message to everyone (a viewer asks for the region's environment again when it gets one), a parcel's by <c>ParcelProperties</c> with the new version to the agents on it.
    /// A region with a legacy Windlight row and no extended one has it converted once at start (<see cref="WindlightConverter"/>); the legacy capability
    /// (<see cref="EnvironmentModule"/>) goes on working beside this one until it is retired.
    /// </summary>
    public class ExtEnvironmentModule : INonSharedRegionModule, IExtEnvironment
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Group power 46 (<c>GP_LAND_ALLOW_ENVIRONMENT</c> in the viewers): a member of the group that owns a parcel may change its environment.</summary>
        public const ulong LandEnvironmentPower = 1UL << 46;

        private Scene m_scene;
        private EnvironmentState m_state;
        private bool m_enabled = true;

        /// <summary>The clock the script limits run on, in milliseconds (a test replaces it); read when the region is added.</summary>
        public Func<long> Clock { get; set; } = () => System.Environment.TickCount64;

        #region INonSharedRegionModule

        public string Name { get { return "ExtEnvironmentModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source)
        {
            IConfig config = source.Configs["Environment"];
            if (config != null)
                m_enabled = config.GetBoolean("Enabled", true);
        }

        public void AddRegion(Scene scene)
        {
            if (!m_enabled)
                return;

            m_scene = scene;
            m_state = new EnvironmentState(scene.RegionInfo.RegionID, scene.StorageManager.DataStore, ReadAsset, MayUseAsset);
            if (m_state.Load())
                m_state.ConvertLegacyOnce();
            scene.RegisterModuleInterface<IExtEnvironment>(this);
        }

        public void RegionLoaded(Scene scene)
        {
            if (!m_enabled)
                return;

            scene.EventManager.OnRegisterCaps += OnRegisterCaps;
            scene.EventManager.OnLandObjectRemoved += OnLandObjectRemoved;
        }

        public void RemoveRegion(Scene scene)
        {
            if (!m_enabled)
                return;

            scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            scene.EventManager.OnLandObjectRemoved -= OnLandObjectRemoved;
            m_scene = null;
        }

        public void Close() { }

        #endregion

        #region IExtEnvironment

        public int ParcelEnvironmentVersion(UUID parcelId)
        {
            return m_state == null ? EnvironmentState.UnsetVersion : m_state.ParcelVersion(parcelId);
        }

        public bool AllowParcelEnvironment { get { return m_state != null && m_state.AllowParcelOverride; } }

        public bool SetAllowParcelEnvironment(bool allow)
        {
            Scene scene = m_scene;
            if (m_state == null || scene == null)
                return false;
            if (m_state.AllowParcelOverride == allow)
                return true;
            if (!m_state.SetAllowParcelOverride(allow))
                return false;

            m_log.InfoFormat("[ENVIRONMENT]: Parcel environments are now {0} in {1}", allow ? "allowed" : "not allowed", scene.RegionInfo.RegionName);
            RegionChanged();
            foreach (ILandObject parcel in scene.LandChannel.AllParcels())
                ParcelChanged(parcel);
            return true;
        }

        public EnvironmentReadStatus ReadEnvironment(Vector3 position, IReadOnlyList<int> rules, double epochSeconds, out List<object> values, out int badRule)
        {
            values = new List<object>();
            badRule = 0;
            // RemoveRegion nulls the field from another thread: read it once.
            Scene scene = m_scene;
            if (m_state == null || scene == null)
                return EnvironmentReadStatus.NoParcel;

            UUID parcelId = UUID.Zero;
            if (!(position.X == -1 && position.Y == -1))
            {
                ILandObject parcel = scene.LandChannel.GetLandObject(position.X, position.Y);
                if (parcel == null)
                    return EnvironmentReadStatus.NoParcel;
                parcelId = parcel.landData.GlobalID;
            }

            m_state.Resolve(parcelId, out OSDMap day, out int length, out int offset, out double[] altitudes);
            return EnvironmentValues.TryRead(day, length, offset, altitudes, position.Z, epochSeconds, rules, out values, out badRule) ? EnvironmentReadStatus.Ok : EnvironmentReadStatus.UnknownRule;
        }

        /// <summary>Tells the agents of the script changes that are due (once an interval for each scope); called every frame.</summary>
        public void FlushBroadcasts()
        {
            throw new NotImplementedException();
        }

        public int SetEnvironment(UUID ownerId, UUID scriptId, Vector3 position, IReadOnlyList<object> rules, Func<string, UUID?> resolveTexture, out string reason)
        {
            throw new NotImplementedException();
        }

        public string ExportRegionEnvironment()
        {
            return m_state == null ? null : OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = m_state.Describe(UUID.Zero, -1) });
        }

        public bool ImportRegionEnvironment(string llsdXml)
        {
            if (m_state == null)
                return false;

            EnvironmentUpdate update = m_state.ApplyArchiveEntry(llsdXml);
            if (!update.Ok)
            {
                m_log.WarnFormat("[ENVIRONMENT]: The environment of an archive was not applied to {0}: {1}", m_scene?.RegionInfo.RegionName, update.Message);
                return false;
            }
            if (update.Changed)
                RegionChanged();
            return true;
        }

        public string RegionEnvironmentAsLegacy()
        {
            return m_state?.RegionAsLegacy();
        }

        public void ReplaceRegionFromWindlight(string legacyLlsd)
        {
            if (m_state != null && m_state.ReplaceRegionFromWindlight(legacyLlsd, StoredEnvironment.SourceViewer))
                RegionChanged();
        }

        #endregion

        private AssetBase ReadAsset(UUID id)
        {
            try
            {
                return m_scene.CommsManager.AssetCache.GetAsset(id, AssetRequestInfo.GenericNetRequest());
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[ENVIRONMENT]: Settings asset {0} could not be read ({1})", id, e.GetType().Name);
                return null;
            }
        }

        private bool MayUseAsset(UUID agentId, UUID assetId)
        {
            Scene scene = m_scene;
            return scene != null && scene.AgentMayUseSettingsAsset(agentId, assetId);
        }

        private void OnLandObjectRemoved(UUID globalId)
        {
            m_state?.ParcelRemoved(globalId);
        }

        private void OnRegisterCaps(UUID agentId, Caps caps)
        {
            if (m_state == null)
                return;
            RegisterCaps(m_scene, m_state, this, agentId, caps);
        }

        /// <summary>Registers the capability for one agent: one URL, three verbs. Public so a test can do it with a scene and a Caps.</summary>
        public static void RegisterCaps(Scene scene, EnvironmentState state, ExtEnvironmentModule module, UUID agentId, Caps caps)
        {
            ExtEnvironmentCaps handler = new ExtEnvironmentCaps(scene, state, module, agentId);
            string path = caps.CapsBase + "/" + UUID.Random();

            // The capability's name is what the seed answer lists; the other two verbs share the URL (RegisterAdditionalVerb: they are removed with the capability).
            // A body bigger than a request may be is refused with 413 before it is read to the end.
            caps.RegisterHandler("ExtEnvironment", new RestStreamHandler("GET", path, handler.Get) { MaxRequestBytes = SettingsAsset.MaxRequestBytes });
            caps.RegisterAdditionalVerb("ExtEnvironment", new RestStreamHandler("PUT", path, handler.Put) { MaxRequestBytes = SettingsAsset.MaxRequestBytes });
            caps.RegisterAdditionalVerb("ExtEnvironment", new RestStreamHandler("DELETE", path, handler.Delete) { MaxRequestBytes = SettingsAsset.MaxRequestBytes });
        }

        /// <summary>The agents are told the region's environment changed.</summary>
        internal void RegionChanged()
        {
            Scene scene = m_scene;
            IEstateModule estate = scene?.RequestModuleInterface<IEstateModule>();
            if (estate != null)
                estate.sendRegionInfoPacketToAll();
        }

        /// <summary>The agents on the parcel are told its environment changed (a new version in their <c>ParcelProperties</c>).</summary>
        internal static void ParcelChanged(ILandObject parcel)
        {
            parcel.sendLandUpdateToAvatarsOverParcel();
        }
    }

    /// <summary>What a capability call came to: the HTTP status and the LLSD body to answer with.</summary>
    public readonly struct CapsAnswer
    {
        public readonly int Status;
        public readonly string Body;

        public CapsAnswer(int status, string body)
        {
            Status = status;
            Body = body;
        }
    }

    /// <summary>What <see cref="ExtEnvironmentModule"/> does for one agent. The decisions (<see cref="Read"/>, <see cref="Set"/>, <see cref="Reset"/>) take the query and the body and answer a status and a body, so a test can drive them without HTTP; the three handlers are only the plumbing.</summary>
    public class ExtEnvironmentCaps
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private readonly Scene m_scene;
        private readonly EnvironmentState m_state;
        private readonly ExtEnvironmentModule m_module;
        private readonly UUID m_agentId;

        public ExtEnvironmentCaps(Scene scene, EnvironmentState state, ExtEnvironmentModule module, UUID agentId)
        {
            m_scene = scene;
            m_state = state;
            m_module = module;
            m_agentId = agentId;
        }

        private static CapsAnswer Reply(int status, OSDMap body)
        {
            return new CapsAnswer(status, OSDParser.SerializeLLSDXmlString(body));
        }

        private static CapsAnswer Refuse(HttpStatusCode status, string message)
        {
            // Nothing of the request is echoed: the message is ours.
            return Reply((int)status, new OSDMap { ["success"] = OSD.FromBoolean(false), ["message"] = OSD.FromString(message) });
        }

        /// <summary>Where a request points: the region (<c>parcelId</c> zero, no parcel), or a parcel by its local id. False with the answer to give.</summary>
        private bool Resolve(NameValueCollection query, out UUID parcelId, out int localId, out int trackNo, out ILandObject parcel, out CapsAnswer refusal)
        {
            parcelId = UUID.Zero;
            localId = -1;
            trackNo = -1;
            parcel = null;
            refusal = default;

            string track = query["trackno"];
            if (!string.IsNullOrEmpty(track) && !int.TryParse(track, out trackNo))
            {
                refusal = Refuse(HttpStatusCode.BadRequest, "That track does not exist.");
                return false;
            }

            string parcelText = query["parcelid"];
            if (string.IsNullOrEmpty(parcelText))
                return true;

            if (!int.TryParse(parcelText, out localId) || localId <= 0)
            {
                refusal = Refuse(HttpStatusCode.BadRequest, "That parcel does not exist.");
                return false;
            }

            parcel = m_scene.LandChannel.GetLandObject(localId);
            if (parcel == null)
            {
                refusal = Refuse(HttpStatusCode.NotFound, "That parcel does not exist.");
                return false;
            }
            parcelId = parcel.landData.GlobalID;
            return true;
        }

        /// <summary>
        /// May this agent change that environment? A region's: an estate manager (the estate owner, a god). A parcel's: a god always, as the viewers have it
        /// (<c>LLEnvironment::canAgentUpdateParcelEnvironment</c>); anyone else only while the region allows parcel environments, and then the parcel's owner, a member of the
        /// owning group with the land-environment power, or an estate manager.
        /// </summary>
        private bool MayChange(ILandObject parcel)
        {
            if (parcel == null)
                return m_scene.Permissions.CanIssueEstateCommand(m_agentId, false);
            if (m_scene.Permissions.HasGodLevel(m_agentId, true))
                return true;
            if (!m_state.AllowParcelOverride)
                return false;
            return m_scene.Permissions.CanEditParcel(m_agentId, parcel, (GroupPowers)ExtEnvironmentModule.LandEnvironmentPower);
        }

        private CapsAnswer Denied(ILandObject parcel)
        {
            m_log.InfoFormat("[ENVIRONMENT]: {0} may not change the environment of {1} in {2}", m_agentId, parcel == null ? "the region" : "a parcel", m_scene.RegionInfo.RegionName);
            if (parcel != null && !m_state.AllowParcelOverride)
                return Refuse(HttpStatusCode.Forbidden, "This region does not allow parcel environments.");
            return Refuse(HttpStatusCode.Forbidden, parcel == null ? "Insufficient estate permissions." : "You may not change the environment of this parcel.");
        }

        /// <summary>Everyone may read: a region's environment, or a parcel's.</summary>
        public CapsAnswer Read(NameValueCollection query)
        {
            try
            {
                if (!Resolve(query, out UUID parcelId, out int localId, out _, out _, out CapsAnswer refusal))
                    return refusal;

                return Reply((int)HttpStatusCode.OK, new OSDMap { ["success"] = OSD.FromBoolean(true), ["environment"] = m_state.Describe(parcelId, localId) });
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[ENVIRONMENT]: Reading an environment for {0} failed ({1})", m_agentId, e.GetType().Name);
                return Refuse(HttpStatusCode.InternalServerError, "The environment could not be read.");
            }
        }

        public CapsAnswer Set(NameValueCollection query, string body)
        {
            try
            {
                if (!Resolve(query, out UUID parcelId, out int localId, out int trackNo, out ILandObject parcel, out CapsAnswer refusal))
                    return refusal;
                if (!MayChange(parcel))
                    return Denied(parcel);

                return Finish(m_state.Apply(m_agentId, parcelId, localId, trackNo, body), parcel);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[ENVIRONMENT]: Setting an environment for {0} failed ({1})", m_agentId, e.GetType().Name);
                return Refuse(HttpStatusCode.InternalServerError, "The environment could not be set.");
            }
        }

        public CapsAnswer Reset(NameValueCollection query)
        {
            try
            {
                if (!Resolve(query, out UUID parcelId, out int localId, out int trackNo, out ILandObject parcel, out CapsAnswer refusal))
                    return refusal;
                if (!MayChange(parcel))
                    return Denied(parcel);

                return Finish(m_state.Reset(parcelId, localId, trackNo), parcel);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[ENVIRONMENT]: Resetting an environment for {0} failed ({1})", m_agentId, e.GetType().Name);
                return Refuse(HttpStatusCode.InternalServerError, "The environment could not be reset.");
            }
        }

        private CapsAnswer Finish(EnvironmentUpdate update, ILandObject parcel)
        {
            if (!update.Ok)
                return Refuse((HttpStatusCode)update.Status, update.Message);

            m_log.InfoFormat("[ENVIRONMENT]: {0} changed the environment of {1} in {2}", m_agentId, parcel == null ? "the region" : "a parcel", m_scene.RegionInfo.RegionName);
            if (parcel == null)
                m_module.RegionChanged();
            else
                ExtEnvironmentModule.ParcelChanged(parcel);

            return Reply((int)HttpStatusCode.OK, new OSDMap { ["success"] = OSD.FromBoolean(true), ["environment"] = update.Environment });
        }

        private static string Send(OSHttpResponse response, CapsAnswer answer)
        {
            response.StatusCode = answer.Status;
            response.ContentType = "application/llsd+xml";
            return answer.Body;
        }

        public string Get(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            return Send(httpResponse, Read(httpRequest.QueryString));
        }

        public string Put(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            return Send(httpResponse, Set(httpRequest.QueryString, request));
        }

        public string Delete(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            return Send(httpResponse, Reset(httpRequest.QueryString));
        }
    }
}
