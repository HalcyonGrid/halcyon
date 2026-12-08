// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using LibreMetaverse;

namespace Halcyon.Region.Framework.Interfaces
{
    /// <summary>
    /// What the rest of the region needs to know of the extended (EEP) environments (handoff brief 16, docs/environment.md): the version a parcel's <c>ParcelProperties</c> carries, so that the
    /// viewers on it ask for the environment again when it changed, and the region's switch for parcel environments.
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

        /// <summary>
        /// <c>llReplaceEnvironment</c> (docs/environment.md "llReplaceEnvironment"): the script's owner <paramref name="ownerId"/> replaces the environment of the region (<c>x</c> and <c>y</c> both -1) or the parcel at the position with a
        /// settings asset (a sky, a water or a day cycle), on one track (-1 all, 0 the water, 1 to 4 the sky tracks), and sets the day length and offset (-1 leaves one as it is). An empty <paramref name="environment"/> or the null key removes the
        /// environment (all tracks: back to the region's, or to the default day; tracks 2 to 4: that track emptied; the water and the ground track: refused). <paramref name="environment"/> is a name looked up by <paramref name="findInObject"/>
        /// (the settings items of the script's own prim, returning the asset of one the owner may use), else an asset id the owner has a right to name as a viewer would. Returns the wiki's <c>ENV_*</c> value; when it is not <c>ENV_OK</c>,
        /// <paramref name="reason"/> is a fixed phrase and <paramref name="say"/> says whether the debug channel gets it (it never echoes the arguments).
        /// </summary>
        int ReplaceEnvironment(UUID ownerId, UUID scriptId, Vector3 position, string environment, int trackNo, int dayLength, int dayOffset, System.Func<string, UUID?> findInObject, out string reason, out bool say);

        /// <summary>The region's environment for a region archive: LLSD XML <c>{ environment: ... }</c>, the shape the capability answers with; null when there is nothing to write.</summary>
        string ExportRegionEnvironment();

        /// <summary>A region archive's environment is applied as a viewer's request is, checked whole before anything is stored. False, and nothing changed, when it is not acceptable.</summary>
        bool ImportRegionEnvironment(string llsdXml);

        /// <summary>
        /// <b>Trusted: for the start-up step that seeds a region's land (handoff brief 107), called by no capability, script function or admin route</b> (a test holds the surface). A parcel's environment, <c>{ environment: ... }</c> as
        /// <see cref="ImportRegionEnvironment"/> takes it, applied through the store's trusted path and stored as a viewer's is (source 1), checked whole before anything is stored; the agents on the parcel are told. False, and nothing
        /// changed, when the parcel is not in the region (<paramref name="parcelId"/> is its global id, <paramref name="parcelLocalId"/> its local one) or the environment is not acceptable.
        /// </summary>
        bool ImportParcelEnvironment(UUID parcelId, int parcelLocalId, string llsdXml);

        /// <summary>
        /// <b>Trusted, as <see cref="ImportParcelEnvironment"/>.</b> The layer a script puts on an environment (<c>llSetEnvironment</c>'s rules, the list it takes) laid on the region's (<paramref name="parcelId"/> zero) or a parcel's day,
        /// on every track, without the owner, permission and throttle checks of a script: the operator's. Checked whole (a bad rule or an out of range value refuses the list). A parcel with no environment of its own has no day to
        /// layer on, and is refused. False, and nothing changed, when it is not applied.
        /// </summary>
        bool ImportScriptOverrides(UUID parcelId, int parcelLocalId, System.Collections.Generic.IReadOnlyList<object> rules);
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
