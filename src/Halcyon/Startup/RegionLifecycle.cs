using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon
{
    /// <summary>What reading this process's region definitions said about one region id.</summary>
    public enum DefinitionLookup
    {
        /// <summary>The definition is this process's and enabled: <see cref="RegionLifecycle.Definition.Region"/> can be loaded.</summary>
        Found,

        /// <summary>No definition for this process has that id.</summary>
        NotThisProcess,

        /// <summary>The definition is this process's and is not <c>enabled</c>: enable it first (<c>PUT /v1/regions/{id}</c>).</summary>
        Disabled,

        /// <summary>The definitions could not be read (the loader has said why in the log).</summary>
        SourceUnavailable,
    }

    /// <summary>
    /// What the running-region lifecycle routes need of the simulator (ADR 0037 decision 5a): to read this process's definitions again, to take a scene out of the process keeping its content, to
    /// load a defined region into it, and the switch for viewer logins. Concrete with delegates (AGENTS.md rule 2): <see cref="ForHalcyon"/> builds the real one, tests build one from fakes.
    /// </summary>
    public sealed class RegionLifecycle
    {
        /// <summary>The answer of <see cref="FindDefinition"/>: what was found, and the region to load when it was <see cref="DefinitionLookup.Found"/>.</summary>
        public sealed record Definition(DefinitionLookup Lookup, RegionInfo Region);

        /// <summary>Reads this process's definitions again and finds one by id. May take a while (the admin API source asks the user server).</summary>
        public Func<Guid, Definition> FindDefinition { get; init; }

        /// <summary>
        /// Whether the grid already has this region registered to an endpoint that is not this process's (asked of the grid server, which accepts a registration over another's today: that is not relied on).
        /// Null: never (a host with no grid). A grid that cannot be reached answers "no", and the registration that follows fails the job.
        /// </summary>
        public Func<RegionInfo, bool> RegisteredElsewhere { get; init; }

        /// <summary>Takes a running scene out of the process. **Keeps its content**: it persists, deregisters from the grid, closes and frees the port; it deletes nothing.</summary>
        public Action<Scene> Offline { get; init; }

        /// <summary>Loads a defined region into the process: its modules, its registration with the grid, its client stack, its scripts. Null when it could not be created.</summary>
        public Func<RegionInfo, Scene> Online { get; init; }

        /// <summary>Whether this process admits viewer logins.</summary>
        public Func<bool> LoginsEnabled { get; init; }

        /// <summary>Turns viewer logins on or off.</summary>
        public Action<bool> SetLogins { get; init; }

        /// <summary>Waits for a time. <see cref="Task.Delay(TimeSpan, CancellationToken)"/> unless a test says otherwise.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (time, cancel) => Task.Delay(time, cancel);

        /// <summary>Only one region lifecycle change runs at a time in a process (the scene lists, the grid registration and the client stack are not for two at once).</summary>
        public SemaphoreSlim Gate { get; init; } = new SemaphoreSlim(1, 1);

        /// <summary>The real one: the simulator's own close path, definitions loader and login switch.</summary>
        public static RegionLifecycle ForHalcyon(HalcyonBase halcyon)
        {
            return new RegionLifecycle
            {
                FindDefinition = id =>
                {
                    Halcyon.ApplicationPlugins.LoadRegions.LoadRegionsStartup.RegionDefinitions definitions = halcyon.RegionLoading.LoadDefinitions();
                    if (definitions.Regions == null)
                        return new Definition(DefinitionLookup.SourceUnavailable, null);
                    RegionInfo found = definitions.Regions.FirstOrDefault(r => r.RegionID.Guid == id);
                    if (found != null)
                        return new Definition(DefinitionLookup.Found, found);
                    return new Definition(definitions.Disabled.Contains(id) ? DefinitionLookup.Disabled : DefinitionLookup.NotThisProcess, null);
                },
                RegisteredElsewhere = region => halcyon.RegionRegisteredElsewhere(region),
                Offline = scene => halcyon.CloseRegion(scene),
                Online = region => halcyon.RegionLoading.BringOnline(region),
                LoginsEnabled = () => halcyon.LoginsEnabled,
                SetLogins = enabled => halcyon.ProcessLogin(enabled),
                Gate = halcyon.RegionLifecycleGate,
            };
        }

        /// <summary>For a host with no real process behind it (tests that only need the scenes): offline closes the scene, nothing can be brought online, logins are a flag.</summary>
        public static RegionLifecycle ForScenes(SceneManager scenes)
        {
            bool logins = true;
            return new RegionLifecycle
            {
                FindDefinition = id => new Definition(DefinitionLookup.NotThisProcess, null),
                Offline = scene => scenes.CloseScene(scene),
                Online = region => null,
                LoginsEnabled = () => logins,
                SetLogins = enabled => logins = enabled,
            };
        }
    }
}
