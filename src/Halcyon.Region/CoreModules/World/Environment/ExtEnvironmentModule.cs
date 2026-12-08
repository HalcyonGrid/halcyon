// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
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
    /// (<c>EnvironmentSettings</c>) is retired (brief 19) and this module is always on.
    /// </summary>
    public class ExtEnvironmentModule : INonSharedRegionModule, IExtEnvironment
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Group power 46 (<c>GP_LAND_ALLOW_ENVIRONMENT</c> in the viewers): a member of the group that owns a parcel may change its environment.</summary>
        public const ulong LandEnvironmentPower = 1UL << 46;

        private Scene m_scene;
        private EnvironmentState m_state;
        private ScriptEnvironmentThrottle m_throttle;
        private EnvironmentBroadcastGate m_gate;
        private readonly Dictionary<UUID, ILandObject> m_parcelsToTell = new Dictionary<UUID, ILandObject>();

        /// <summary>The shortest time between two tellings of the agents for one scope when scripts change an environment (docs/environment.md "llSetEnvironment"; Halcyon's number, not Second Life's).</summary>
        public const int ScriptBroadcastIntervalMs = 1000;

        /// <summary>
        /// A script (at one scope) that was refused for permission is answered <c>ENV_NO_PERMISSIONS</c> again, without the rule being worked out again, until this long has passed since the check that refused it
        /// (docs/environment.md). The rule can reach the groups service: a refused loop costs one check a second, not one a call. A permission granted in that second is seen by the next check. Halcyon's number.
        /// </summary>
        public const int PermissionRecheckMs = 1000;

        private const int RefusedPruneAbove = 256;
        private readonly Dictionary<(UUID Owner, UUID Script, UUID Scope), long> m_refused = new Dictionary<(UUID Owner, UUID Script, UUID Scope), long>();

        /// <summary>The clock the script limits run on, in milliseconds (a test replaces it); read when the region is added.</summary>
        public Func<long> Clock { get; set; } = () => System.Environment.TickCount64;

        #region INonSharedRegionModule

        public string Name { get { return "ExtEnvironmentModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source)
        {
            // Nothing to read: the extended environment is always on. [Environment] Enabled belonged to the legacy Windlight module, which is removed, and is
            // ignored (ObsoleteSettings tells an operator who still sets it).
        }

        public void AddRegion(Scene scene)
        {
            m_scene = scene;
            Func<long> clock = Clock;
            m_throttle = new ScriptEnvironmentThrottle(clock);
            m_gate = new EnvironmentBroadcastGate(clock, ScriptBroadcastIntervalMs);
            m_state = new EnvironmentState(scene.RegionInfo.RegionID, scene.StorageManager.DataStore, ReadAsset, MayUseAsset);
            // A row stored or removed is a change to the region's map tile (a map service reads the database: the hook runs after the write: handoff brief 123 item M1).
            m_state.Stored = () => scene.MarkMapTileTainted(WorldMapTaintReason.EnvironmentChange);
            if (m_state.Load())
                m_state.ConvertLegacyOnce();
            scene.RegisterModuleInterface<IExtEnvironment>(this);
        }

        public void RegionLoaded(Scene scene)
        {
            scene.EventManager.OnRegisterCaps += OnRegisterCaps;
            scene.EventManager.OnLandObjectRemoved += OnLandObjectRemoved;
            scene.EventManager.OnFrame += FlushBroadcasts;
        }

        public void RemoveRegion(Scene scene)
        {
            scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            scene.EventManager.OnLandObjectRemoved -= OnLandObjectRemoved;
            scene.EventManager.OnFrame -= FlushBroadcasts;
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
            EnvironmentBroadcastGate gate = m_gate;
            if (gate == null)
                return;
            foreach (UUID scope in gate.TakeDue())
            {
                if (scope == UUID.Zero)
                {
                    RegionChanged();
                    continue;
                }

                ILandObject parcel;
                lock (m_parcelsToTell)
                {
                    if (!m_parcelsToTell.TryGetValue(scope, out parcel))
                        continue;
                    m_parcelsToTell.Remove(scope);
                }
                ParcelChanged(parcel);
            }
        }

        public int SetEnvironment(UUID ownerId, UUID scriptId, Vector3 position, IReadOnlyList<object> rules, Func<string, UUID?> resolveTexture, out string reason)
        {
            reason = "the region has no environment to change";
            // RemoveRegion nulls the fields from another thread: read them once.
            Scene scene = m_scene;
            EnvironmentState state = m_state;
            ScriptEnvironmentThrottle throttle = m_throttle;
            if (state == null || scene == null || throttle == null)
                return EnvironmentStatus.NoEnvironment;

            // Where: the region, or the parcel at the position.
            ILandObject parcel = null;
            UUID parcelId = UUID.Zero;
            if (!(position.X == -1 && position.Y == -1))
            {
                parcel = scene.LandChannel.GetLandObject(position.X, position.Y);
                if (parcel == null)
                {
                    reason = "there is no parcel at that position";
                    return EnvironmentStatus.NoEnvironment;
                }
                parcelId = parcel.landData.GlobalID;
            }

            // Who: the script's owner, by the rule a person is held to in the viewer. Before anything is parsed or written, and before the region's throttle: a script that may not change this costs it nothing.
            if (!MayScriptChange(scene, state, ownerId, scriptId, parcel, parcelId))
            {
                reason = "the owner of this script may not change the environment there";
                return EnvironmentStatus.NoPermissions;
            }

            if (!throttle.TryAcquire(ownerId, scriptId))
            {
                reason = "too many calls: wait and try again";
                return EnvironmentStatus.Throttle;
            }

            if (parcel != null && !state.HasOwnEnvironment(parcelId))
            {
                reason = "the parcel has no environment of its own to change";
                return EnvironmentStatus.NoEnvironment;
            }

            int slot = state.SlotAt(position.Z);
            int localId = parcel == null ? -1 : parcel.landData.LocalID;
            EnvironmentUpdate update;
            if (rules == null || rules.Count == 0)
            {
                update = state.ClearScriptOverrides(parcelId, localId, slot);
            }
            else
            {
                ScriptEnvironmentChange change = ScriptEnvironmentRules.Parse(rules, resolveTexture);
                if (change.Status != EnvironmentStatus.Ok)
                {
                    reason = change.Status == EnvironmentStatus.InvalidRule
                        ? "a rule is not one llSetEnvironment takes, or its values are missing or of the wrong type"
                        : "a value is out of its range, or a texture names nothing";
                    return change.Status;
                }
                update = state.ApplyScriptOverrides(parcelId, localId, slot, change);
            }

            if (!update.Ok)
            {
                reason = "the region could not apply the change";
                return EnvironmentStatus.ValidationFail;
            }

            if (update.Changed)
            {
                m_log.DebugFormat("[ENVIRONMENT]: A script of {0} changed the environment of {1} in {2}", ownerId, parcel == null ? "the region" : "a parcel", scene.RegionInfo.RegionName);
                if (parcel != null)
                {
                    lock (m_parcelsToTell)
                        m_parcelsToTell[parcelId] = parcel;
                }
                m_gate.Mark(parcelId);
            }
            reason = null;
            return EnvironmentStatus.Ok;
        }

        public int ReplaceEnvironment(UUID ownerId, UUID scriptId, Vector3 position, string environment, int trackNo, int dayLength, int dayOffset, Func<string, UUID?> findInObject, out string reason, out bool say)
        {
            reason = "the region has no environment to change";
            say = false;
            // RemoveRegion nulls the fields from another thread: read them once.
            Scene scene = m_scene;
            EnvironmentState state = m_state;
            ScriptEnvironmentThrottle throttle = m_throttle;
            if (state == null || scene == null || throttle == null)
                return EnvironmentStatus.NoEnvironment;

            // Where: the region, or the parcel at the position (z is ignored). A position with no parcel is a place the owner may not change.
            ILandObject parcel = null;
            UUID parcelId = UUID.Zero;
            if (!(position.X == -1 && position.Y == -1))
            {
                parcel = scene.LandChannel.GetLandObject(position.X, position.Y);
                if (parcel == null)
                {
                    reason = "there is no parcel at that position";
                    return EnvironmentStatus.NoPermissions;
                }
                parcelId = parcel.landData.GlobalID;
            }

            // Who: before anything is read, looked up or throttled, as llSetEnvironment does.
            if (!MayScriptChange(scene, state, ownerId, scriptId, parcel, parcelId))
            {
                reason = "the owner of this script may not change the environment there";
                return EnvironmentStatus.NoPermissions;
            }

            bool remove = string.IsNullOrEmpty(environment) || (UUID.TryParse(environment, out UUID nothing) && nothing == UUID.Zero);

            // The water and the ground-level track are never removed (the wiki: a refusal for permission, with a message). It takes nothing from the throttle.
            if (remove && (trackNo == 0 || trackNo == 1))
            {
                reason = "the water and the ground track cannot be removed";
                say = true;
                return EnvironmentStatus.NoPermissions;
            }

            if (!throttle.TryAcquire(ownerId, scriptId))
            {
                reason = "too many calls: wait and try again";
                return EnvironmentStatus.Throttle;
            }

            if (trackNo < -1 || trackNo > SettingsAsset.MaxTracks - 1)
            {
                reason = "that track does not exist";
                say = true;
                return EnvironmentStatus.ValidationFail;
            }

            int localId = parcel == null ? -1 : parcel.landData.LocalID;
            EnvironmentUpdate update;
            if (remove)
            {
                update = state.RemoveFromScript(parcelId, localId, trackNo);
            }
            else
            {
                // An item of the script's own prim by name, then by asset id (the owner's right to it is the item's), else a key the owner may name as a viewer's request would.
                UUID? item = findInObject?.Invoke(environment);
                bool inObject = item.HasValue && item.Value != UUID.Zero;
                UUID assetId = inObject ? item.Value : (UUID.TryParse(environment, out UUID key) ? key : UUID.Zero);
                if (assetId == UUID.Zero)
                {
                    reason = "no settings item has that name, and the name is not a key";
                    say = true;
                    return EnvironmentStatus.NoEnvironment;
                }
                update = state.ReplaceFromScript(ownerId, inObject, parcelId, localId, trackNo, assetId, dayLength, dayOffset);
            }

            if (!update.Ok)
            {
                say = true;
                if (update.AssetMissing)
                {
                    reason = "the environment could not be found";
                    return EnvironmentStatus.NoEnvironment;
                }
                reason = update.Status == (int)HttpStatusCode.BadRequest ? "the environment cannot be put there, or a number is out of its range" : "the region could not apply the change";
                return EnvironmentStatus.ValidationFail;
            }

            if (update.Changed)
            {
                m_log.DebugFormat("[ENVIRONMENT]: A script of {0} replaced the environment of {1} in {2}", ownerId, parcel == null ? "the region" : "a parcel", scene.RegionInfo.RegionName);
                if (parcel != null)
                {
                    lock (m_parcelsToTell)
                        m_parcelsToTell[parcelId] = parcel;
                }
                m_gate.Mark(parcelId);
            }
            reason = null;
            return EnvironmentStatus.Ok;
        }

        /// <summary>
        /// May the owner of this script change the environment of the region (<paramref name="parcel"/> null) or the parcel: the rule of a viewer's change (<see cref="EnvironmentPermission"/>), asked at most once a
        /// <see cref="PermissionRecheckMs"/> for a refused owner, script and scope. Shared by <c>llSetEnvironment</c> and <c>llReplaceEnvironment</c>.
        /// </summary>
        private bool MayScriptChange(Scene scene, EnvironmentState state, UUID ownerId, UUID scriptId, ILandObject parcel, UUID parcelId)
        {
            long now = Clock();
            (UUID, UUID, UUID) refusedKey = (ownerId, scriptId, parcelId);
            if (RefusedRecently(refusedKey, now))
                return false;   // not asked again: the answer of a moment ago stands. No lookup, no log line.
            if (EnvironmentPermission.MayChange(scene, state.AllowParcelOverride, ownerId, parcel))
                return true;

            NoteRefused(refusedKey, now);
            m_log.DebugFormat("[ENVIRONMENT]: {0} may not change the environment of {1} in {2} (a script)", ownerId, parcel == null ? "the region" : "a parcel", scene.RegionInfo.RegionName);
            return false;
        }

        /// <summary>Did a check refuse this script at this scope less than <see cref="PermissionRecheckMs"/> ago?</summary>
        private bool RefusedRecently((UUID, UUID, UUID) key, long now)
        {
            lock (m_refused)
                return m_refused.TryGetValue(key, out long last) && now >= last && now - last < PermissionRecheckMs;
        }

        private void NoteRefused((UUID, UUID, UUID) key, long now)
        {
            lock (m_refused)
            {
                if (m_refused.Count >= RefusedPruneAbove)
                {
                    foreach ((UUID Owner, UUID Script, UUID Scope) old in m_refused.Where(p => now < p.Value || now - p.Value >= PermissionRecheckMs).Select(p => p.Key).ToList())
                        m_refused.Remove(old);
                }
                m_refused[key] = now;
            }
        }

        public string ExportRegionEnvironment()
        {
            // An archive holds the day the region keeps, not the layer scripts put on it (docs/environment.md "llSetEnvironment").
            return m_state == null ? null : OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = m_state.Describe(UUID.Zero, -1, withScriptOverrides: false) });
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

        public bool ImportParcelEnvironment(UUID parcelId, int parcelLocalId, string llsdXml)
        {
            Scene scene = m_scene;
            EnvironmentState state = m_state;
            if (state == null || scene == null || parcelId == UUID.Zero || llsdXml == null)
                return false;
            ILandObject parcel = ParcelOf(scene, parcelId);
            if (parcel == null)
                return false;

            EnvironmentUpdate update = state.ApplyTrusted(parcelId, parcelLocalId, -1, llsdXml);
            if (!update.Ok)
            {
                m_log.WarnFormat("[ENVIRONMENT]: A parcel's environment was not applied to {0}: {1}", scene.RegionInfo.RegionName, update.Message);
                return false;
            }
            if (update.Changed)
                ParcelChanged(parcel);
            return true;
        }

        public bool ImportScriptOverrides(UUID parcelId, int parcelLocalId, IReadOnlyList<object> rules)
        {
            Scene scene = m_scene;
            EnvironmentState state = m_state;
            if (state == null || scene == null || rules == null || rules.Count == 0)
                return false;
            ILandObject parcel = null;
            if (parcelId != UUID.Zero && (parcel = ParcelOf(scene, parcelId)) == null)
                return false;

            ScriptEnvironmentChange change = ScriptEnvironmentRules.Parse(rules, null);
            if (change.Status != EnvironmentStatus.Ok)
                return false;
            EnvironmentUpdate update = state.ApplyScriptOverrides(parcelId, parcelLocalId, -1, change);
            if (!update.Ok)
                return false;
            if (update.Changed)
            {
                if (parcel == null)
                    RegionChanged();
                else
                    ParcelChanged(parcel);
            }
            return true;
        }

        private static ILandObject ParcelOf(Scene scene, UUID parcelId)
        {
            foreach (ILandObject parcel in scene.LandChannel.AllParcels())
                if (parcel.landData.GlobalID == parcelId)
                    return parcel;
            return null;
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

        /// <summary>May this agent change that environment? The rule <c>llSetEnvironment</c> applies to a script's owner too (<see cref="EnvironmentPermission"/>).</summary>
        private bool MayChange(ILandObject parcel)
        {
            return EnvironmentPermission.MayChange(m_scene, m_state.AllowParcelOverride, m_agentId, parcel);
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

                OSDMap environment = m_state.Describe(parcelId, localId);

                // A viewer drops an answer whose region_id is not the id of the region it is in, and it learns that id from the RegionHandshake, which it is sent when its circuit opens
                // (a presence is made first: Scene.AddNewClient). A viewer on a fast link asks for the environment as soon as it has its capabilities, before the circuit exists, and an answer
                // that names the region then is thrown away and never asked for again until a RegionInfo arrives: the viewer keeps its built-in sky. A null id is taken
                // (llenvironment.cpp, LLEnvironment::recordEnvironment), so an agent with no presence yet is told none.
                if (m_scene.GetScenePresence(m_agentId) == null)
                    environment["region_id"] = OSD.FromUUID(UUID.Zero);

                return Reply((int)HttpStatusCode.OK, new OSDMap { ["success"] = OSD.FromBoolean(true), ["environment"] = environment });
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
