// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>
    /// The throttle on <c>llSetEnvironment</c> (<c>ENV_THROTTLE</c>, the wiki's "the scripts have exceeded the throttle"): a token bucket for each script and one for the whole region, so that no script and no crowd of
    /// scripts can make the region write a row and tell its agents at the speed a script loops. The numbers are Halcyon's own (docs/environment.md); the clock is a parameter so a test does not wait.
    /// </summary>
    public sealed class ScriptEnvironmentThrottle
    {
        public ScriptEnvironmentThrottle(Func<long> nowMilliseconds, int scriptBurst = 10, double scriptPerSecond = 2, int regionBurst = 40, double regionPerSecond = 10)
        {
            throw new NotImplementedException();
        }

        /// <summary>How many scripts have a bucket now (a test reads it to see that full ones are forgotten).</summary>
        public int TrackedScripts { get { throw new NotImplementedException(); } }

        /// <summary>Takes one call for the script from its bucket and the region's. False (and nothing taken from either) when either is empty.</summary>
        public bool TryAcquire(UUID script)
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>
    /// Merges the "tell the agents" of script changes: a scope (the region, or a parcel's id) that changed is told once, at the next call after its interval is up, however many changes there were in
    /// between; the first change after a quiet spell is told at once. Pure of the clock (a parameter) and of what telling means.
    /// </summary>
    public sealed class EnvironmentBroadcastGate
    {
        public EnvironmentBroadcastGate(Func<long> nowMilliseconds, int intervalMilliseconds)
        {
            throw new NotImplementedException();
        }

        public int TrackedScopes { get { throw new NotImplementedException(); } }

        public void Mark(UUID scope)
        {
            throw new NotImplementedException();
        }

        /// <summary>The scopes that changed and may be told now; each is returned once and starts its interval.</summary>
        public List<UUID> TakeDue()
        {
            throw new NotImplementedException();
        }
    }
}
