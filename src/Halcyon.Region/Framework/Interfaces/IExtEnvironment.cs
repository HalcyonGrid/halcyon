// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using LibreMetaverse;

namespace Halcyon.Region.Framework.Interfaces
{
    /// <summary>
    /// What the rest of the region needs to know of the extended (EEP) environments (handoff brief 16, docs/environment.md): the version a parcel's <c>ParcelProperties</c> carries, so that the
    /// viewers on it ask for the environment again when it changed, and the region's switch for parcel environments. The legacy Windlight capability hands a saved legacy environment
    /// to <see cref="ReplaceRegionFromWindlight"/>, so that an extended viewer sees it.
    /// </summary>
    public interface IExtEnvironment
    {
        /// <summary>The viewers' "unset" (-1) for a parcel with no environment of its own, else the version of the parcel's row.</summary>
        int ParcelEnvironmentVersion(UUID parcelId);

        /// <summary>May a parcel's owner give the parcel an environment of its own (the region's setting; true until an estate manager says otherwise).</summary>
        bool AllowParcelEnvironment { get; }

        /// <summary>
        /// The estate's "Allow parcel environment" checkbox: stored with the region, and the agents told (the region flag in a new <c>RegionInfo</c>, and each parcel's properties, which carry it too). False,
        /// and nothing changed, when it could not be stored.
        /// </summary>
        bool SetAllowParcelEnvironment(bool allow);

        /// <summary>
        /// The region's environment as the legacy <c>EnvironmentSettings</c> capability answers it (LLSD XML, the Windlight shape: the ground-level sky track and the water, a lossy reverse of the
        /// conversion in docs/environment.md), or null when the region has no extended day cycle of its own and the legacy row, if any, is the answer.
        /// </summary>
        string RegionEnvironmentAsLegacy();

        /// <summary>
        /// What <c>llGetEnvironment</c> lists for a position (<c>x</c> and <c>y</c> both -1 is the region; otherwise the parcel there, its own environment where the region allows one, else the region's;
        /// <c>z</c> picks the sky track) at the moment <paramref name="epochSeconds"/>. <see cref="EnvironmentReadStatus.UnknownRule"/> with the rule in <paramref name="badRule"/>, or
        /// <see cref="EnvironmentReadStatus.NoParcel"/> when there is no parcel there.
        /// </summary>
        EnvironmentReadStatus ReadEnvironment(Vector3 position, System.Collections.Generic.IReadOnlyList<int> rules, double epochSeconds, out System.Collections.Generic.List<object> values, out int badRule);

        /// <summary>
        /// <c>llSetEnvironment</c> (docs/environment.md "llSetEnvironment"): the script's owner <paramref name="ownerId"/> changes the environment of the region (<c>x</c> and <c>y</c> both -1) or the parcel at the position;
        /// <c>z</c> picks a sky track, or all of them when it is below zero. Returns the wiki's <c>ENV_*</c> value; when it is not <c>ENV_OK</c>, <paramref name="reason"/> is a fixed phrase for the debug channel that
        /// never echoes the rules. <paramref name="resolveTexture"/> turns the string of a texture rule into an id (null when it names nothing).
        /// </summary>
        int SetEnvironment(UUID ownerId, UUID scriptId, Vector3 position, System.Collections.Generic.IReadOnlyList<object> rules, System.Func<string, UUID?> resolveTexture, out string reason);

        /// <summary>The region's environment for a region archive: LLSD XML <c>{ environment: ... }</c>, the shape the capability answers with; null when there is nothing to write.</summary>
        string ExportRegionEnvironment();

        /// <summary>A region archive's environment is applied as a viewer's request is, checked whole before anything is stored. False, and nothing changed, when it is not acceptable.</summary>
        bool ImportRegionEnvironment(string llsdXml);

        /// <summary>A legacy viewer saved Windlight settings: the region's extended environment becomes their conversion, and the agents are told.</summary>
        void ReplaceRegionFromWindlight(string legacyLlsd);
    }
}

namespace Halcyon.Region.Framework.Interfaces
{
    /// <summary>The outcome of <see cref="IExtEnvironment.ReadEnvironment"/>.</summary>
    public enum EnvironmentReadStatus
    {
        Ok,
        UnknownRule,
        NoParcel,
    }
}
