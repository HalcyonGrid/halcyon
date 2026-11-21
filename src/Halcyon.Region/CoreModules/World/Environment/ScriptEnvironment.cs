// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>What <c>llSetEnvironment</c> returns (the Second Life LSL wiki's <c>ENV_*</c> values: Documented there, not measured here).</summary>
    public static class EnvironmentStatus
    {
        public const int Ok = 1;
        public const int NoEnvironment = -3;
        public const int InvalidRule = -5;
        public const int ValidationFail = -6;
        public const int Throttle = -8;
        public const int NoPermissions = -9;
    }

    /// <summary>The outcome of <see cref="ScriptEnvironmentRules.Parse"/>: a status, and when it is <see cref="EnvironmentStatus.Ok"/> the sky and water keys the rules set (the settings keys, checked and clamped).</summary>
    public sealed class ScriptEnvironmentChange
    {
        public int Status = EnvironmentStatus.Ok;
        public OSDMap Sky = new OSDMap();
        public OSDMap Water = new OSDMap();

        public bool Empty { get { return Sky.Count == 0 && Water.Count == 0; } }
    }

    /// <summary>
    /// Who may change an environment, the rule the <c>ExtEnvironment</c> capability and <c>llSetEnvironment</c> share (docs/environment.md "Permissions"). Pure of any request: it asks the scene's permissions
    /// and the region's parcel switch.
    /// </summary>
    public static class EnvironmentPermission
    {
        public static bool MayChange(Scene scene, bool allowParcelOverride, UUID user, ILandObject parcel)
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>The rules of <c>llSetEnvironment</c> (docs/environment.md "llSetEnvironment"): a rule list checked and turned into sky and water settings keys, and the overrides layered on a day cycle.</summary>
    public static class ScriptEnvironmentRules
    {
        public static ScriptEnvironmentChange Parse(IReadOnlyList<object> rules, Func<string, UUID?> resolveTexture)
        {
            throw new NotImplementedException();
        }

        /// <summary>The overrides document after a change has been merged in at a slot (-1 all tracks, 1 to 4 a sky track).</summary>
        public static OSDMap Merge(OSDMap current, int slot, ScriptEnvironmentChange change)
        {
            throw new NotImplementedException();
        }

        /// <summary>The overrides document with one slot cleared (a sky track), or everything (-1).</summary>
        public static OSDMap Clear(OSDMap current, int slot)
        {
            throw new NotImplementedException();
        }

        public static bool IsEmpty(OSDMap overrides)
        {
            throw new NotImplementedException();
        }

        /// <summary>The day cycle as the overrides leave it: a copy, the original is not touched.</summary>
        public static OSDMap Apply(OSDMap day, OSDMap overrides)
        {
            throw new NotImplementedException();
        }

        /// <summary>The overrides as stored text, or null when there are none.</summary>
        public static string ToStoredText(OSDMap overrides)
        {
            throw new NotImplementedException();
        }

        /// <summary>Reads stored text back, checking it as it was checked when it was made. False (nothing kept) when it is not what a change of this class writes.</summary>
        public static bool TryLoad(string text, out OSDMap overrides)
        {
            throw new NotImplementedException();
        }
    }
}
