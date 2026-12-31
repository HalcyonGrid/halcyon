using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework.Health;
using Halcyon.Region.Framework.Interfaces;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>The health check of a region process's script engines (ADR 0028).</summary>
    public static class ScriptEngineHealth
    {
        /// <summary>Adds the check over the engines <paramref name="engines"/> names at each probe. A null entry is a region with no engine.</summary>
        public static void Register(HealthState health, Func<IEnumerable<IScriptModule>> engines)
        {
            // Readiness only. The region still serves its avatars, building and chat, so no probe is to restart the process; an operator takes the region offline and brings it online again,
            // which makes a new engine, or restarts the process.
            health.AddCheck("region script engine", HealthCheckKind.Ready, () => !engines().Any(engine => engine != null && engine.HasFailed));
        }
    }
}
