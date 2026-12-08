// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>What a change to an environment came to: the HTTP status the capability answers with, a message for the viewer when it failed, and the environment as it now is.</summary>
    public sealed class EnvironmentUpdate
    {
        public int Status = (int)HttpStatusCode.OK;
        public string Message;
        public OSDMap Environment;
        public bool Changed;

        /// <summary>True when the refusal is that the settings asset could not be found or may not be named (a script's call answers <c>ENV_NO_ENVIRONMENT</c> for it, not <c>ENV_VALIDATION_FAIL</c>).</summary>
        public bool AssetMissing;

        public bool Ok { get { return Status == (int)HttpStatusCode.OK; } }

        public static EnvironmentUpdate Fail(HttpStatusCode status, string message) { return new EnvironmentUpdate { Status = (int)status, Message = message }; }
    }

    /// <summary>
    /// The extended environments of one region and its parcels, and the rules for changing them (handoff brief 16 item 3): every change is checked, stored, and only then visible; the version
    /// of a row rises with each. The HTTP and permission side is the capability's (<see cref="ExtEnvironmentCaps"/>); this class takes a request body already read and answers with the
    /// document a viewer expects (docs/environment.md).
    /// </summary>
    public sealed class EnvironmentState
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The viewers' value for "this parcel has no environment of its own" (<c>UNSET_PARCEL_ENVIRONMENT_VERSION</c>).</summary>
        public const int UnsetVersion = -1;

        private sealed class Entry
        {
            public StoredEnvironment Row;
            public OSDMap Day;   // the parsed day cycle of Row, or null when it has none of its own
            public OSDMap Overrides;      // what scripts set with llSetEnvironment (checked), or null
            public OSDMap Effective;      // the day with the overrides layered on it (a region's: the default day when it has none of its own), or null when there are no overrides
            public string EffectiveText;  // Effective as stored text, for the hash a viewer compares
            public int DayHash;           // the hash a viewer compares, of Row.DayCycle: worked out when the entry is made (a change), never again by a read
            public int EffectiveHash;     // the same for EffectiveText
        }

        // Two locks (docs/environment.md "llSetEnvironment", review). m_lock guards the published state (m_region, m_parcels and the entries in them, which are never changed once published): a reader holds it
        // for a few lookups and never across a store write, a parse or a hash. m_writeLock serialises the changes: a change reads the state it starts from, prepares the new row and entry (the parse, the layering, the
        // serialising and the hash all happen here), writes the store and only then publishes under m_lock, with a check that what it started from is still what is published (Load, a restart's path, is the only
        // other thing that replaces it) and refusing, with nothing published, if it is not. The thread that holds m_writeLock is the only one that changes the state, so it reads it without m_lock.
        private readonly object m_lock = new object();
        private readonly object m_writeLock = new object();
        private readonly UUID m_regionId;
        private readonly IRegionDataStore m_store;
        private readonly Func<UUID, AssetBase> m_readAsset;
        private readonly Func<UUID, UUID, bool> m_mayUseAsset;
        private volatile Entry m_region;
        private volatile Dictionary<UUID, Entry> m_parcels = new Dictionary<UUID, Entry>();

        /// <summary>Called after a row of the region's or a parcel's environment is stored or removed (not when the store failed). Called with the write lock held: it does O(1) work and never waits.</summary>
        public Action Stored { get; set; }

        /// <summary>The default day cycle, parsed once: a region with none of its own answers with it.</summary>
        private static readonly OSDMap DefaultDay = DefaultEnvironments.DefaultDayCycle();
        private static readonly int DefaultDayHash = Hash(SettingsAsset.ToStoredText(DefaultDay));

        /// <param name="mayUseAsset">Whether an agent (first id) may name an asset (second id) when setting an environment, for an asset that is not a default and not already the environment's own; see <see cref="SettingsAssetUse"/>. Null refuses every such asset.</param>
        public EnvironmentState(UUID regionId, IRegionDataStore store, Func<UUID, AssetBase> readAsset, Func<UUID, UUID, bool> mayUseAsset = null)
        {
            m_regionId = regionId;
            m_store = store;
            m_readAsset = readAsset;
            m_mayUseAsset = mayUseAsset;
        }

        /// <summary>Loads what the database holds. False when the tables could not be read (an operator has not run the upgrade): the state is then empty and every write will fail the same way.</summary>
        public bool Load()
        {
            try
            {
                StoredEnvironment region = m_store.LoadRegionExtEnvironment(m_regionId);
                List<StoredEnvironment> parcels = m_store.LoadParcelExtEnvironments(m_regionId);
                // The entries are made before the lock is taken, and the parcels' table is replaced, not cleared: a change that is being written meanwhile sees that what it started from is gone.
                Entry loadedRegion = region == null ? null : Wrap(region, null);
                Dictionary<UUID, Entry> loadedParcels = new Dictionary<UUID, Entry>();
                foreach (StoredEnvironment parcel in parcels)
                    loadedParcels[parcel.ParcelId] = Wrap(parcel, null);
                lock (m_lock)
                {
                    m_region = loadedRegion;
                    m_parcels = loadedParcels;
                }
                return true;
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[ENVIRONMENT]: The extended environments of region {0} could not be read ({1}). Run `hc-database --upgrade --type rdb` on the region database (docs/database.md).", m_regionId, e.GetType().Name);
                return false;
            }
        }

        /// <summary>
        /// The entry for a row: its day cycle parsed and checked (unless <paramref name="previous"/>, the entry the row was made from, holds the same text: then its parsed day is the one, for the change did not touch
        /// the day), the overrides layered on it, and the two hashes. All the work of a change that is not the store's, done before anything is published and never under the readers' lock.
        /// </summary>
        private static Entry Wrap(StoredEnvironment row, Entry previous)
        {
            OSDMap day = null;
            if (row.DayCycle != null)
            {
                if (previous?.Day != null && previous.Row.DayCycle != null && string.Equals(previous.Row.DayCycle, row.DayCycle, StringComparison.Ordinal))
                {
                    day = previous.Day;
                }
                else
                {
                    // What the database holds was checked when it was stored; a row that no longer is (edited by hand) is read as having no day cycle of its own.
                    SettingsCheck check = SettingsAsset.Check(row.DayCycle);
                    if (check.Ok && check.Kind == SettingsKind.DayCycle)
                        day = check.Settings;
                    else
                        row.DayCycle = null;
                }
            }
            Entry entry = new Entry { Row = row, Day = day, DayHash = row.DayCycle == null ? 0 : Hash(row.DayCycle) };

            // What scripts set is layered on the day it is shown with. A row whose overrides are not what a change writes (edited by hand) is read as having none; a parcel with no day of its own has none to layer on.
            if (row.ScriptOverrides != null)
            {
                bool region = row.ParcelId == UUID.Zero;
                OSDMap overrides;
                if (!ScriptEnvironmentRules.TryLoad(row.ScriptOverrides, out overrides) || ScriptEnvironmentRules.IsEmpty(overrides) || (day == null && !region))
                {
                    row.ScriptOverrides = null;
                }
                else
                {
                    entry.Overrides = overrides;
                    entry.Effective = ScriptEnvironmentRules.Apply(day ?? DefaultDay, overrides);
                    entry.EffectiveText = SettingsAsset.ToStoredText(entry.Effective);
                    entry.EffectiveHash = Hash(entry.EffectiveText);
                }
            }
            return entry;
        }

        public bool HasRegionRow { get { lock (m_lock) return m_region != null; } }

        public bool AllowParcelOverride { get { lock (m_lock) return AllowLocked; } }

        private bool AllowLocked { get { return m_region == null || m_region.Row.AllowParcelOverride; } }

        /// <summary>
        /// The estate's "Allow parcel environment" switch (the region flag the viewers read): stored in the region's row, which is made, with no day cycle of its own, when there is none. Changes nothing
        /// else and no version (the day did not change). True when it is as asked (nothing to store, or stored); false, with the old value kept, when the row could not be written.
        /// </summary>
        public bool SetAllowParcelOverride(bool allow)
        {
            lock (m_writeLock)
            {
                if (m_region != null && m_region.Row.AllowParcelOverride == allow)
                    return true;

                StoredEnvironment next = Current(UUID.Zero);
                next.AllowParcelOverride = allow;
                next.RegionId = m_regionId;
                next.ParcelId = UUID.Zero;
                return Store(next, true) == null;
            }
        }

        public int ParcelVersion(UUID parcelId)
        {
            // A region that does not allow parcel environments has none to show: the viewers are told the parcel has none of its own.
            lock (m_lock)
                return AllowLocked && m_parcels.TryGetValue(parcelId, out Entry e) ? e.Row.Version : UnsetVersion;
        }

        /// <summary>The version of the region's environment.</summary>
        public int RegionVersion { get { lock (m_lock) return m_region == null ? 1 : m_region.Row.Version; } }

        #region Script overrides (llSetEnvironment)

        /// <summary>Has the region's or the parcel's environment a day cycle of its own, which <c>llSetEnvironment</c> may change (a region always has one: the default day).</summary>
        public bool HasOwnEnvironment(UUID parcelId)
        {
            lock (m_lock)
                return parcelId == UUID.Zero || (m_parcels.TryGetValue(parcelId, out Entry e) && e.Day != null);
        }

        /// <summary>The slot an altitude picks for <c>llSetEnvironment</c>: -1 (all tracks) below zero, else the sky track 1 to 4 by the region's altitudes.</summary>
        public int SlotAt(double z)
        {
            if (z < 0)
                return -1;
            double[] altitudes;
            lock (m_lock)
                altitudes = m_region == null ? new double[] { 1000, 2000, 3000 } : m_region.Row.Altitudes;
            int track = 1;
            for (int i = 0; i < altitudes.Length && i < 3; i++)
            {
                if (z >= altitudes[i])
                    track = i + 2;
            }
            return track;
        }

        /// <summary>Layers the checked change on the region's or the parcel's day at the slot, stores it and raises the version; nothing stored and <c>Changed</c> false when it leaves the overrides as they were.</summary>
        public EnvironmentUpdate ApplyScriptOverrides(UUID parcelId, int parcelLocalId, int slot, ScriptEnvironmentChange change)
        {
            if (change == null || change.Status != EnvironmentStatus.Ok || slot == 0 || slot > 4)
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "That change is not valid.");

            lock (m_writeLock)
            {
                Entry entry = EntryOf(parcelId);
                if (parcelId != UUID.Zero && (entry == null || entry.Day == null))
                    return EnvironmentUpdate.Fail(HttpStatusCode.NotFound, "That parcel has no environment of its own.");
                return CommitOverrides(parcelId, parcelLocalId, entry, ScriptEnvironmentRules.Merge(entry?.Overrides ?? new OSDMap(), slot, change));
            }
        }

        /// <summary>Removes the script overrides at a slot (a sky track; -1 removes every one, the water's too).</summary>
        public EnvironmentUpdate ClearScriptOverrides(UUID parcelId, int parcelLocalId, int slot)
        {
            if (slot == 0 || slot > 4)
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "That track does not exist.");

            lock (m_writeLock)
            {
                Entry entry = EntryOf(parcelId);
                if (entry == null || entry.Overrides == null)
                    return new EnvironmentUpdate { Changed = false, Environment = DescribeLocked(parcelId, parcelLocalId, true) };
                return CommitOverrides(parcelId, parcelLocalId, entry, ScriptEnvironmentRules.Clear(entry.Overrides, slot));
            }
        }

        private Entry EntryOf(UUID parcelId)
        {
            return parcelId == UUID.Zero ? m_region : (m_parcels.TryGetValue(parcelId, out Entry e) ? e : null);
        }

        /// <summary>Stores the row with the new overrides through the path every change takes, unless they are what the row already holds. Called with the write lock held.</summary>
        private EnvironmentUpdate CommitOverrides(UUID parcelId, int parcelLocalId, Entry entry, OSDMap next)
        {
            bool region = parcelId == UUID.Zero;
            string text = ScriptEnvironmentRules.ToStoredText(next);
            if (text == ScriptEnvironmentRules.ToStoredText(entry?.Overrides))
                return new EnvironmentUpdate { Changed = false, Environment = DescribeLocked(parcelId, parcelLocalId, true) };
            if (text != null && Encoding.UTF8.GetByteCount(text) > SettingsAsset.MaxBytes)
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "The change is too large.");

            StoredEnvironment row = Current(parcelId);
            row.ScriptOverrides = text;
            row.Version = (m_region == null && region ? 1 : Current(parcelId).Version) + 1;
            row.RegionId = m_regionId;
            row.ParcelId = parcelId;

            EnvironmentUpdate stored = Store(row, region);
            if (stored != null)
                return stored;
            return new EnvironmentUpdate { Changed = true, Environment = DescribeLocked(parcelId, parcelLocalId, true) };
        }

        #endregion

        #region Reading

        /// <summary>The <c>environment</c> map of a read: a region's (<paramref name="parcelId"/> zero) or a parcel's, as the viewers' <c>EnvironmentInfo::extract</c> reads it.</summary>
        public OSDMap Describe(UUID parcelId, int parcelLocalId, bool withScriptOverrides = true)
        {
            lock (m_lock)
                return DescribeLocked(parcelId, parcelLocalId, false, withScriptOverrides);
        }

        private OSDMap DescribeLocked(UUID parcelId, int parcelLocalId, bool asChanged = false, bool withScriptOverrides = true)
        {
            bool region = parcelId == UUID.Zero;
            // With the region's switch off a parcel's own environment is hidden, not deleted: switching it back on shows it again. A set or a reset answers with what it did (asChanged): only a god gets that far while the switch is off.
            Entry entry = region ? m_region : ((AllowLocked || asChanged) && m_parcels.TryGetValue(parcelId, out Entry p) ? p : null);
            StoredEnvironment row = entry == null ? DefaultRow(region ? UUID.Zero : parcelId) : entry.Row;
            OSDMap day = entry == null ? null : entry.Day;
            int hash = entry == null ? 0 : entry.DayHash;   // never worked out here: it was, once, when the entry was made
            if (day == null && region)
            {
                day = DefaultDay;
                hash = DefaultDayHash;
            }

            // What scripts set is part of what a viewer is shown (an archive is written without it): the layered day, its hash, and not the asset it was applied from.
            bool layered = withScriptOverrides && entry != null && entry.Effective != null;
            string baseName = string.IsNullOrEmpty(row.DayName) ? day?["name"].AsString() : row.DayName;
            if (layered)
            {
                day = entry.Effective;
                hash = entry.EffectiveHash;
            }

            OSDMap env = new OSDMap
            {
                ["region_id"] = OSD.FromUUID(m_regionId),
                ["parcel_id"] = OSD.FromInteger(region ? -1 : parcelLocalId),
                ["is_default"] = OSD.FromBoolean(entry == null || (row.DayCycle == null && !layered)),
                ["env_version"] = OSD.FromInteger(entry == null && !region ? UnsetVersion : row.Version),
                ["day_length"] = OSD.FromInteger(row.DayLength),
                ["day_offset"] = OSD.FromInteger(row.DayOffset),
                ["flags"] = OSD.FromInteger((int)row.Flags),
            };

            if (region)
                env["track_altitudes"] = new OSDArray { OSD.FromReal(row.Altitudes[0]), OSD.FromReal(row.Altitudes[1]), OSD.FromReal(row.Altitudes[2]) };

            if (day != null)
            {
                env["day_cycle"] = day;
                env["day_hash"] = OSD.FromInteger(hash);
                env["day_names"] = OSD.FromString(baseName);
                UUID asset = row.DayCycle == null && region ? DefaultEnvironments.DayCycleAssetId : row.DayAssetId;
                if (asset != UUID.Zero && !layered)
                    env["day_asset"] = OSD.FromUUID(asset);
            }
            return env;
        }

        private StoredEnvironment DefaultRow(UUID parcelId)
        {
            return new StoredEnvironment { RegionId = m_regionId, ParcelId = parcelId, Version = 1 };
        }

        /// <summary>A small number that changes when the text does (FNV-1a): the viewers compare it to know whether the day cycle they hold is this one.</summary>
        private static int Hash(string text)
        {
            uint h = 2166136261;
            foreach (byte b in Encoding.UTF8.GetBytes(text ?? string.Empty))
                h = (h ^ b) * 16777619;
            return (int)(h & 0x7fffffff);
        }

        #endregion

        #region Changing

        private StoredEnvironment Current(UUID parcelId)
        {
            bool region = parcelId == UUID.Zero;
            Entry entry = region ? m_region : (m_parcels.TryGetValue(parcelId, out Entry p) ? p : null);
            return entry == null ? DefaultRow(parcelId) : entry.Row.Clone();
        }

        /// <summary>The day cycle a change starts from, as a copy to work on: the row's own, else (for a parcel) the region's, else the default. A parcel owner who sets one track keeps the region's others.</summary>
        private OSDMap CurrentDay(UUID parcelId)
        {
            Entry entry = parcelId == UUID.Zero ? m_region : (m_parcels.TryGetValue(parcelId, out Entry p) ? p : null);
            OSDMap day = entry?.Day ?? (parcelId == UUID.Zero ? null : m_region?.Day) ?? DefaultDay;
            return (OSDMap)OSDParser.DeserializeLLSDNotation(SettingsAsset.ToStoredText(day));
        }

        /// <summary>
        /// Applies the body of a <c>PUT</c> an agent made: <c>{ environment: { day_length, day_offset, track_altitudes, day_cycle | day_asset (+ day_name), flags } }</c>. A settings asset it names
        /// must be one the agent may use (<see cref="SettingsAssetUse"/>), or a default, or the asset the environment already has. <paramref name="trackNo"/> is -1 for none. Nothing changes unless
        /// everything in the request is acceptable.
        /// </summary>
        public EnvironmentUpdate Apply(UUID agentId, UUID parcelId, int parcelLocalId, int trackNo, string requestBody)
        {
            return ApplyCore(agentId, false, parcelId, parcelLocalId, trackNo, requestBody);
        }

        /// <summary>The same for a request the operator made (an archive load): any settings asset in the asset store may be named, as the archive's own assets are loaded the same way.</summary>
        public EnvironmentUpdate ApplyTrusted(UUID parcelId, int parcelLocalId, int trackNo, string requestBody)
        {
            return ApplyCore(UUID.Zero, true, parcelId, parcelLocalId, trackNo, requestBody);
        }

        /// <summary>
        /// <c>llReplaceEnvironment</c> (docs/environment.md): the settings asset <paramref name="assetId"/> (a sky, a water or a day cycle) put on the region's (<paramref name="parcelId"/> zero) or a parcel's environment at
        /// <paramref name="trackNo"/> (-1 all, 0 the water, 1 to 4 the sky tracks), with the day length and offset (-1 leaves one as it is), stored as a viewer's change is, but with what scripts layered on it kept. The asset is one the
        /// caller has already decided the script's owner may name (<paramref name="assetAuthorised"/>: an item of the script's own prim), or else one the owner may name as a viewer's request would (<paramref name="ownerId"/>'s inventory).
        /// Nothing stored and <c>Changed</c> false when it leaves the row as it was.
        /// </summary>
        public EnvironmentUpdate ReplaceFromScript(UUID ownerId, bool assetAuthorised, UUID parcelId, int parcelLocalId, int trackNo, UUID assetId, int dayLength, int dayOffset)
        {
            if (trackNo < -1 || trackNo > SettingsAsset.MaxTracks - 1)
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "That track does not exist.");
            if (dayLength != -1 && !SettingsAsset.DayLengthOk(dayLength))
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "The day length must be between 4 hours and 7 days.");

            // An offset is a time of day: a day or more is taken round (86400 and 0 are both UTC), a negative one leaves it.
            ScriptNumbers numbers = new ScriptNumbers { DayLength = dayLength, DayOffset = dayOffset < 0 ? -1 : dayOffset % SettingsAsset.MaxDayOffset };
            OSDMap env = new OSDMap { ["day_asset"] = OSD.FromUUID(assetId) };
            return ApplyEnvironment(ownerId, assetAuthorised, parcelId, parcelLocalId, trackNo, env, numbers);
        }

        /// <summary>
        /// <c>llReplaceEnvironment</c> with no environment: all tracks (-1) put the scope back as a viewer's reset does (a parcel to the region's environment, the region to the default day, and what scripts layered goes with it); a sky
        /// track 2 to 4 is emptied. Nothing stored and <c>Changed</c> false when there is nothing to remove. The water and the ground-level track cannot be removed (the caller refuses before it gets here).
        /// </summary>
        public EnvironmentUpdate RemoveFromScript(UUID parcelId, int parcelLocalId, int trackNo)
        {
            if (trackNo != -1 && (trackNo < 2 || trackNo > SettingsAsset.MaxTracks - 1))
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "That track cannot be removed.");

            bool region = parcelId == UUID.Zero;
            lock (m_writeLock)
            {
                Entry entry = EntryOf(parcelId);
                if (trackNo == -1)
                {
                    if (entry == null || IsDefaultRow(entry.Row, parcelId))
                        return new EnvironmentUpdate { Changed = false, Environment = DescribeLocked(parcelId, parcelLocalId, true) };
                    return Reset(parcelId, parcelLocalId, -1);
                }

                // One sky track above the ground: a parcel with no environment of its own has none to empty.
                if (!region && (entry == null || entry.Day == null))
                    return new EnvironmentUpdate { Changed = false, Environment = DescribeLocked(parcelId, parcelLocalId, true) };

                OSDMap day = CurrentDay(parcelId);
                OSDArray tracks = (OSDArray)day["tracks"];
                OSDMap frames = (OSDMap)day["frames"];
                if (trackNo >= tracks.Count || ((OSDArray)tracks[trackNo]).Count == 0)
                    return new EnvironmentUpdate { Changed = false, Environment = DescribeLocked(parcelId, parcelLocalId, true) };
                tracks[trackNo] = new OSDArray();
                DropUnusedFrames(tracks, frames);

                SettingsCheck whole = SettingsAsset.CheckParsed(day);
                if (!whole.Ok)
                    return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, whole.Error);

                StoredEnvironment next = Current(parcelId);
                next.DayCycle = SettingsAsset.ToStoredText(whole.Settings);
                next.DayAssetId = UUID.Zero;   // no longer the whole of the asset it was applied from
                next.Version = (m_region == null && region ? 1 : Current(parcelId).Version) + 1;
                next.Source = StoredEnvironment.SourceViewer;
                next.RegionId = m_regionId;
                next.ParcelId = parcelId;

                EnvironmentUpdate stored = Store(next, region);
                if (stored != null)
                    return stored;
                return new EnvironmentUpdate { Changed = true, Environment = DescribeLocked(parcelId, parcelLocalId, true) };
            }
        }

        /// <summary>Is the row what a viewer's reset would write: no day of its own, no layer, the default numbers (the estate's parcel switch is not a decision about the environment)?</summary>
        private bool IsDefaultRow(StoredEnvironment row, UUID parcelId)
        {
            StoredEnvironment defaults = DefaultRow(parcelId);
            return row.DayCycle == null && row.ScriptOverrides == null && row.DayAssetId == UUID.Zero && row.DayLength == defaults.DayLength && row.DayOffset == defaults.DayOffset
                && row.Flags == defaults.Flags && row.Altitudes.SequenceEqual(defaults.Altitudes);
        }

        /// <summary>
        /// A region archive's environment entry (the shape a read answers with). An entry that says <c>is_default</c> is a region that had no day cycle of its own, so it is not made an explicit one here: a
        /// region that has one of its own is reset to the default day first, and only the numbers the entry carries (length, offset, altitudes, flags) are applied, and only when they differ from what the
        /// region then has. Anything else is applied as <see cref="ApplyTrusted"/> does. Nothing stored, nothing changed, when the entry is the default and so is the region.
        /// </summary>
        public EnvironmentUpdate ApplyArchiveEntry(string requestBody)
        {
            if (!LlsdGuard.TryParse(requestBody, SettingsAsset.MaxRequestBytes, out OSD parsed, out _))
                return ApplyTrusted(UUID.Zero, -1, -1, requestBody);   // the same refusal, with its message
            OSDMap env = (parsed as OSDMap)?["environment"] as OSDMap;
            if (env == null || !env.TryGetValue("is_default", out OSD isDefault) || !isDefault.AsBoolean())
                return ApplyTrusted(UUID.Zero, -1, -1, requestBody);

            bool changed = false;
            lock (m_writeLock)
            {
                // A load replaces the region's environment: its own day cycle goes, and so does what scripts layered on it, on the default day as on any other (a region with only overrides has no day cycle of its own).
                if (m_region != null && (m_region.Row.DayCycle != null || m_region.Overrides != null))
                {
                    EnvironmentUpdate reset = Reset(UUID.Zero, -1, -1);
                    if (!reset.Ok)
                        return reset;
                    changed = true;
                }
            }

            foreach (string key in new[] { "day_cycle", "day_asset", "day_names", "day_name" })
                env.Remove(key);
            OSDMap carried = new OSDMap();
            lock (m_writeLock)
            {
                StoredEnvironment now = Current(UUID.Zero);
                if (env.TryGetValue("day_length", out OSD length) && length.AsInteger() > 0 && length.AsInteger() != now.DayLength)
                    carried["day_length"] = length;
                if (env.TryGetValue("day_offset", out OSD offset) && offset.AsInteger() > 0 && offset.AsInteger() != now.DayOffset)
                    carried["day_offset"] = offset;
                if (env.TryGetValue("track_altitudes", out OSD alts) && alts is OSDArray list && !(list.Count == 3 && Enumerable.Range(0, 3).All(i => list[i].AsReal() == now.Altitudes[i])))
                    carried["track_altitudes"] = alts;
                if (env.TryGetValue("flags", out OSD flags) && flags.Type != OSDType.Unknown && ((uint)flags.AsInteger() & 0xffff) != now.Flags)
                    carried["flags"] = flags;
            }

            if (carried.Count == 0)
                return new EnvironmentUpdate { Changed = changed, Environment = Describe(UUID.Zero, -1) };

            EnvironmentUpdate applied = ApplyTrusted(UUID.Zero, -1, -1, OSDParser.SerializeLLSDXmlString(new OSDMap { ["environment"] = carried }));
            applied.Changed |= changed;
            return applied;
        }

        private EnvironmentUpdate ApplyCore(UUID agentId, bool trusted, UUID parcelId, int parcelLocalId, int trackNo, string requestBody)
        {
            if (!LlsdGuard.TryParse(requestBody, SettingsAsset.MaxRequestBytes, out OSD parsed, out string guardError))
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, guardError);

            OSDMap env = (parsed as OSDMap)?["environment"] as OSDMap;
            if (env == null)
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "The request holds no environment.");
            return ApplyEnvironment(agentId, trusted, parcelId, parcelLocalId, trackNo, env, null);
        }

        /// <summary>The numbers of a script's <c>llReplaceEnvironment</c>: already range-checked, -1 for "leave it". An offset of 0 is a real offset here (a viewer's request has no way to say it).</summary>
        private sealed class ScriptNumbers
        {
            public int DayLength = -1;
            public int DayOffset = -1;
        }

        /// <summary>
        /// The change a request body or a script's call comes to. A script's (<paramref name="script"/> not null) keeps what scripts layered on the environment, takes its length and offset from the call, and stores
        /// nothing when the row would stay as it is.
        /// </summary>
        private EnvironmentUpdate ApplyEnvironment(UUID agentId, bool trusted, UUID parcelId, int parcelLocalId, int trackNo, OSDMap env, ScriptNumbers script)
        {
            if (trackNo < -1 || trackNo > SettingsAsset.MaxTracks - 1)
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "That track does not exist.");

            // Whether the named asset may be used is decided before the lock: it can read the agent's inventory, which must not hold up readers of the environment.
            bool assetAllowed = true;
            if (!trusted && !(env.TryGetValue("day_cycle", out OSD inlineDay) && inlineDay.Type != OSDType.Unknown)
                && env.TryGetValue("day_asset", out OSD named) && named.Type != OSDType.Unknown)
                assetAllowed = MayUse(agentId, parcelId, named.AsUUID());

            bool region = parcelId == UUID.Zero;
            lock (m_writeLock)
            {
                StoredEnvironment next = Current(parcelId);
                string dayText = null;   // the new day cycle, when this request changes it

                // The day cycle first: it can fail for reasons the numbers cannot.
                if (env.TryGetValue("day_cycle", out OSD inline) && inline.Type != OSDType.Unknown)
                {
                    if (trackNo != -1)
                        return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "A day cycle cannot be applied to one track.");
                    SettingsCheck check = SettingsAsset.CheckParsed(inline);
                    if (!check.Ok)
                        return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, check.Error);
                    if (check.Kind != SettingsKind.DayCycle)
                        return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "That is not a day cycle.");
                    dayText = SettingsAsset.ToStoredText(check.Settings);
                    next.DayAssetId = UUID.Zero;
                    next.DayName = check.Name;
                }
                else if (env.TryGetValue("day_asset", out OSD assetValue) && assetValue.Type != OSDType.Unknown)
                {
                    EnvironmentUpdate failure = ApplyAsset(parcelId, trackNo, env, assetValue, assetAllowed, next, out dayText);
                    if (failure != null)
                        return failure;
                }

                EnvironmentUpdate numbers = ApplyNumbers(env, region, next, script);
                if (numbers != null)
                    return numbers;

                if (dayText != null)
                    next.DayCycle = dayText;
                if (script != null)
                {
                    // A script's replacement leaves the layer llSetEnvironment made where it is (the wiki: "parameter overrides survive replacement"), and a replacement that changes nothing is not a change.
                    StoredEnvironment before = Current(parcelId);
                    if (before.DayCycle == next.DayCycle && before.DayAssetId == next.DayAssetId && before.DayName == next.DayName && before.DayLength == next.DayLength && before.DayOffset == next.DayOffset)
                        return new EnvironmentUpdate { Changed = false, Environment = DescribeLocked(parcelId, parcelLocalId, true) };
                }
                else
                {
                    next.ScriptOverrides = null;   // a person's change is the environment now: what scripts layered on the old one goes
                }
                next.Version = (m_region == null && region ? 1 : Current(parcelId).Version) + 1;
                next.Source = StoredEnvironment.SourceViewer;
                next.RegionId = m_regionId;
                next.ParcelId = parcelId;

                EnvironmentUpdate stored = Store(next, region);
                if (stored != null)
                    return stored;
                return new EnvironmentUpdate { Changed = true, Environment = DescribeLocked(parcelId, parcelLocalId, true) };
            }
        }

        private static EnvironmentUpdate ApplyNumbers(OSDMap env, bool region, StoredEnvironment next, ScriptNumbers script = null)
        {
            if (script != null)
            {
                if (script.DayLength != -1)
                    next.DayLength = script.DayLength;
                if (script.DayOffset >= 0)
                    next.DayOffset = script.DayOffset;
                return null;
            }

            if (env.TryGetValue("day_length", out OSD length) && length.Type != OSDType.Unknown && length.AsInteger() > 0)
            {
                if (!SettingsAsset.DayLengthOk(length.AsInteger()))
                    return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "The day length must be between 4 hours and 7 days.");
                next.DayLength = length.AsInteger();
            }
            if (env.TryGetValue("day_offset", out OSD offset) && offset.Type != OSDType.Unknown && offset.AsInteger() > 0)
            {
                if (!SettingsAsset.DayOffsetOk(offset.AsInteger()))
                    return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "The day offset must be between 0 and 24 hours.");
                next.DayOffset = offset.AsInteger();
            }

            if (region && env.TryGetValue("track_altitudes", out OSD alts) && alts is OSDArray list)
            {
                if (list.Count != 3 || list.Any(a => a.Type != OSDType.Real && a.Type != OSDType.Integer))
                    return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "There must be three track altitudes.");
                double[] values = list.Select(a => a.AsReal()).ToArray();
                if (values.Any(v => double.IsNaN(v) || double.IsInfinity(v) || v <= 0 || v > 10000) || !(values[0] < values[1] && values[1] < values[2]))
                    return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "The track altitudes must rise, between 0 and 10000 metres.");
                next.Altitudes = values;
            }

            // The flags the viewer sends (its item's no-modify and no-transfer bits) are stored and echoed for the viewer's display only: no decision here reads them, and which assets may be used is
            // decided from the agent's inventory (MayUse), never from what the request says about itself.
            if (env.TryGetValue("flags", out OSD flags) && flags.Type != OSDType.Unknown)
                next.Flags = (uint)flags.AsInteger() & 0xffff;
            return null;
        }

        /// <summary>
        /// Halcyon's rule for the asset a set names (docs/environment.md): one of the shipped defaults, or the asset the region's (or the target parcel's) environment already holds, or an asset an
        /// item in the agent's own inventory names that the agent may use (<see cref="SettingsAssetUse"/>). Second Life's rule is not verified.
        /// </summary>
        private bool MayUse(UUID agentId, UUID parcelId, UUID assetId)
        {
            if (assetId == UUID.Zero)
                return true;   // refused as not found, as any other missing asset
            if (DefaultEnvironments.IsDefaultAsset(assetId))
                return true;
            lock (m_lock)
            {
                if (m_region != null && m_region.Row.DayAssetId == assetId)
                    return true;
                if (parcelId != UUID.Zero && m_parcels.TryGetValue(parcelId, out Entry parcel) && parcel.Row.DayAssetId == assetId)
                    return true;
            }
            return m_mayUseAsset != null && agentId != UUID.Zero && m_mayUseAsset(agentId, assetId);
        }

        private EnvironmentUpdate ApplyAsset(UUID parcelId, int trackNo, OSDMap env, OSD assetValue, bool assetAllowed, StoredEnvironment next, out string dayText)
        {
            dayText = null;
            UUID assetId = assetValue.AsUUID();
            // A refusal for an asset the agent may not use says what a missing asset says: it does not tell the agent whether the id exists.
            AssetBase asset = assetId == UUID.Zero || !assetAllowed ? null : m_readAsset(assetId);
            if (asset == null || asset.Type != (sbyte)AssetType.Settings)
            {
                EnvironmentUpdate missing = EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "That settings asset cannot be found.");
                missing.AssetMissing = true;
                return missing;
            }

            SettingsCheck check = SettingsAsset.Check(asset.Data);
            if (!check.Ok)
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, check.Error);

            OSDMap day;
            string error = Combine(CurrentDay(parcelId), check, trackNo, out day);
            if (error != null)
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, error);

            SettingsCheck whole = SettingsAsset.CheckParsed(day);
            if (!whole.Ok)
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, whole.Error);

            dayText = SettingsAsset.ToStoredText(whole.Settings);
            bool wholeDay = trackNo == -1 && check.Kind == SettingsKind.DayCycle;
            next.DayAssetId = wholeDay ? assetId : UUID.Zero;
            string name = env.TryGetValue("day_name", out OSD named) && named.Type == OSDType.String ? SettingsAsset.CleanText(named.AsString(), SettingsAsset.MaxNameLength) : string.Empty;
            next.DayName = name.Length > 0 ? name : (wholeDay ? check.Name : whole.Name);
            return null;
        }

        /// <summary>
        /// A settings asset applied to a day cycle: a day cycle replaces it (or, with a track number, only that track of it); a sky replaces the sky tracks (or the one given), a water the water
        /// track. A sky never goes on the water track nor a water on a sky track. Frames the result no longer uses are dropped.
        /// </summary>
        private static string Combine(OSDMap current, SettingsCheck asset, int trackNo, out OSDMap result)
        {
            result = current;
            OSDArray tracks = (OSDArray)current["tracks"];
            OSDMap frames = (OSDMap)current["frames"];
            while (tracks.Count < SettingsAsset.MaxTracks)
                tracks.Add(new OSDArray());

            switch (asset.Kind)
            {
                case SettingsKind.DayCycle:
                    if (trackNo == -1)
                    {
                        result = asset.Settings;
                        return null;
                    }
                    OSDArray theirTracks = (OSDArray)asset.Settings["tracks"];
                    OSDMap theirFrames = (OSDMap)asset.Settings["frames"];
                    if (trackNo >= theirTracks.Count || ((OSDArray)theirTracks[trackNo]).Count == 0)
                        return "That day cycle has nothing on that track.";
                    tracks[trackNo] = theirTracks[trackNo];
                    foreach (OSD key in (OSDArray)theirTracks[trackNo])
                    {
                        string name = ((OSDMap)key).TryGetValue("key_name", out OSD n) ? n.AsString() : null;
                        if (name != null && theirFrames.TryGetValue(name, out OSD frame))
                            frames[name] = frame;
                    }
                    break;

                case SettingsKind.Sky:
                    if (trackNo == 0)
                        return "A sky cannot be put on the water track.";
                    string skyFrame = FrameName("sky", asset.Settings);
                    frames[skyFrame] = asset.Settings;
                    OSDArray skyKey = new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString(skyFrame) } };
                    if (trackNo == -1)
                    {
                        tracks[1] = skyKey;
                        for (int i = 2; i < tracks.Count; i++)
                            tracks[i] = new OSDArray();
                    }
                    else
                    {
                        tracks[trackNo] = skyKey;
                    }
                    break;

                default:
                    if (trackNo > 0)
                        return "A water cannot be put on a sky track.";
                    string waterFrame = FrameName("water", asset.Settings);
                    frames[waterFrame] = asset.Settings;
                    tracks[0] = new OSDArray { new OSDMap { ["key_keyframe"] = OSD.FromReal(0), ["key_name"] = OSD.FromString(waterFrame) } };
                    break;
            }

            DropUnusedFrames(tracks, frames);

            result = current;
            return null;
        }

        /// <summary>Keeps the frames something refers to.</summary>
        private static void DropUnusedFrames(OSDArray tracks, OSDMap frames)
        {
            HashSet<string> used = new HashSet<string>();
            foreach (OSD track in tracks)
            {
                foreach (OSD key in (OSDArray)track)
                {
                    if (((OSDMap)key).TryGetValue("key_name", out OSD n))
                        used.Add(n.AsString());
                }
            }
            foreach (string name in ((IDictionary<string, OSD>)frames).Keys.Where(k => !used.Contains(k)).ToList())
                frames.Remove(name);
        }

        private static string FrameName(string kind, OSDMap settings)
        {
            return kind + ":" + Hash(SettingsAsset.ToStoredText(settings)).ToString("x8");
        }

        /// <summary>Applies a <c>DELETE</c>: a parcel goes back to the region's environment, the region back to the default day, its lengths and its altitudes.</summary>
        public EnvironmentUpdate Reset(UUID parcelId, int parcelLocalId, int trackNo)
        {
            if (trackNo != -1)
                return EnvironmentUpdate.Fail(HttpStatusCode.BadRequest, "A track cannot be reset on its own.");

            bool region = parcelId == UUID.Zero;
            lock (m_writeLock)
            {
                StoredEnvironment current = Current(parcelId);
                StoredEnvironment next = DefaultRow(parcelId);
                next.AllowParcelOverride = current.AllowParcelOverride;   // an estate setting, not a viewer's environment
                next.Version = (region && m_region == null ? 1 : current.Version) + 1;
                next.Source = StoredEnvironment.SourceViewer;

                EnvironmentUpdate stored = Store(next, region);
                if (stored != null)
                    return stored;
                return new EnvironmentUpdate { Changed = true, Environment = DescribeLocked(parcelId, parcelLocalId, true) };
            }
        }

        /// <summary>
        /// The day cycle in force for the region (<paramref name="parcelId"/> zero) or a parcel, with the day length and offset and the region's track altitudes: a parcel's own where the region
        /// allows parcel environments and it has one, else the region's, else the default day.
        /// </summary>
        public void Resolve(UUID parcelId, out OSDMap day, out int dayLength, out int dayOffset, out double[] altitudes)
        {
            lock (m_lock)
            {
                StoredEnvironment regionRow = m_region?.Row;
                altitudes = regionRow == null ? new double[] { 1000, 2000, 3000 } : (double[])regionRow.Altitudes.Clone();
                if (parcelId != UUID.Zero && AllowLocked && m_parcels.TryGetValue(parcelId, out Entry parcel) && parcel.Day != null)
                {
                    day = parcel.Effective ?? parcel.Day;
                    dayLength = parcel.Row.DayLength;
                    dayOffset = parcel.Row.DayOffset;
                    return;
                }
                day = m_region?.Effective ?? m_region?.Day ?? DefaultDay;
                dayLength = regionRow?.DayLength ?? 14400;
                dayOffset = regionRow?.DayOffset ?? 57600;
            }
        }

        /// <summary>A legacy Windlight viewer saved its settings: the region's environment becomes their conversion. False (nothing changed) when they cannot be converted.</summary>
        public bool ReplaceRegionFromWindlight(string legacyLlsd, byte source)
        {
            WindlightResult converted = WindlightConverter.Convert(legacyLlsd);
            if (!converted.Ok)
            {
                m_log.WarnFormat("[ENVIRONMENT]: The Windlight settings of region {0} were not converted to an extended environment: {1}", m_regionId, converted.Error);
                return false;
            }

            lock (m_writeLock)
            {
                StoredEnvironment next = Current(UUID.Zero);
                next.DayCycle = SettingsAsset.ToStoredText(converted.DayCycle);
                next.DayAssetId = UUID.Zero;
                next.DayName = converted.DayCycle["name"].AsString();
                next.ScriptOverrides = null;
                next.Version = (m_region == null ? 1 : next.Version) + 1;
                next.Source = source;
                next.RegionId = m_regionId;
                next.ParcelId = UUID.Zero;
                if (Store(next, true) != null)
                    return false;
            }

            foreach (string note in converted.Notes)
                m_log.InfoFormat("[ENVIRONMENT]: Windlight settings of region {0}: {1}", m_regionId, note);
            return true;
        }

        /// <summary>
        /// Writes a row and, once it is written, makes it visible. Null on success; otherwise the answer to give (the old row stays). Called with the write lock held and <b>without</b> the readers' lock:
        /// readers go on while the database is written. If what the change was made from is no longer what is published (the state was loaded again meanwhile), the change is refused with 409 and nothing is published.
        /// </summary>
        private EnvironmentUpdate Store(StoredEnvironment next, bool region)
        {
            Entry before = region ? m_region : (m_parcels.TryGetValue(next.ParcelId, out Entry start) ? start : null);
            try
            {
                if (region)
                    m_store.StoreRegionExtEnvironment(next);
                else
                    m_store.StoreParcelExtEnvironment(next);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[ENVIRONMENT]: The extended environment of region {0} could not be stored ({1}). Has `hc-database --upgrade --type rdb` been run on the region database?", m_regionId, e.GetType().Name);
                return EnvironmentUpdate.Fail(HttpStatusCode.InternalServerError, "The region could not store the environment.");
            }

            // The row is in the database, whatever happens to what is published below.
            NotifyStored();

            // The stored row is made visible: its entry is built here, outside the readers' lock, and published under it only if what the change was made from is still what is published.
            Entry entry = Wrap(next, before);
            lock (m_lock)
            {
                Entry published = region ? m_region : (m_parcels.TryGetValue(next.ParcelId, out Entry p) ? p : null);
                if (!ReferenceEquals(published, before))
                {
                    m_log.WarnFormat("[ENVIRONMENT]: The environment of region {0} was replaced while a change was being stored; the change is not shown (the next one is made from what is there now)", m_regionId);
                    return EnvironmentUpdate.Fail(HttpStatusCode.Conflict, "The environment changed while the change was being stored: try again.");
                }
                if (region)
                    m_region = entry;
                else
                    m_parcels[next.ParcelId] = entry;
            }
            return null;
        }

        /// <summary>The parcel is gone: its row goes with it.</summary>
        public void ParcelRemoved(UUID parcelId)
        {
            lock (m_writeLock)
            {
                lock (m_lock)
                {
                    if (!m_parcels.Remove(parcelId))
                        return;
                }
                RemoveStoredParcel(parcelId);
            }
        }

        private void RemoveStoredParcel(UUID parcelId)
        {
            try
            {
                m_store.RemoveParcelExtEnvironment(parcelId);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[ENVIRONMENT]: The environment of parcel {0} could not be removed ({1})", parcelId, e.GetType().Name);
                return;
            }

            NotifyStored();
        }

        /// <summary>Tells <see cref="Stored"/> that a row was stored or removed. A callback that throws changes nothing about the store.</summary>
        private void NotifyStored()
        {
            try
            {
                Stored?.Invoke();
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[ENVIRONMENT]: The hook that follows a stored environment of region {0} failed ({1})", m_regionId, e.GetType().Name);
            }
        }

        /// <summary>
        /// The first time a region starts with a legacy Windlight row and no extended one: converts it once. What makes it once is a row that holds a day cycle or a change (the switch's own row does not count).
        /// </summary>
        public void ConvertLegacyOnce()
        {
            string legacy;
            lock (m_lock)
            {
                // A row the estate switch made (no day cycle of its own, never changed: version 1) is no decision about the environment and does not stop the conversion; any change a viewer made raises the version.
                if (m_region != null && !(m_region.Row.DayCycle == null && m_region.Row.Version <= 1))
                    return;
            }
            try
            {
                legacy = m_store.LoadRegionEnvironmentString(m_regionId);
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[ENVIRONMENT]: The legacy environment of region {0} could not be read ({1})", m_regionId, e.GetType().Name);
                return;
            }

            if (string.IsNullOrWhiteSpace(legacy))
                return;
            if (LlsdGuard.TryParse(legacy, WindlightConverter.MaxLegacyBytes, out OSD parsed, out _) && parsed is OSDArray header && header.Count < 4)
                return;   // what the legacy capability answers when nothing was saved: only the region's header, no settings
            if (ReplaceRegionFromWindlight(legacy, StoredEnvironment.SourceConvertedWindlight))
                m_log.InfoFormat("[ENVIRONMENT]: The Windlight settings of region {0} were converted to an extended environment", m_regionId);
        }

        #endregion
    }
}
