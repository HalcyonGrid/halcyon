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

        /// <summary>A legacy viewer saved Windlight settings: the region's extended environment becomes their conversion, and the agents are told.</summary>
        void ReplaceRegionFromWindlight(string legacyLlsd);
    }
}
