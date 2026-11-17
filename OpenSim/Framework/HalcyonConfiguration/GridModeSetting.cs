using System;

namespace Halcyon.Configuration
{
    /// <summary>
    /// <c>[Startup] gridmode</c>, which used to choose between a standalone simulator and a grid region. Standalone mode is removed
    /// (ADR 0040), so the simulator is always a grid region: <c>gridmode = true</c> is an obsolete setting (<see cref="ObsoleteSettings"/>),
    /// and <c>gridmode = false</c>, from any layer (a file, the environment, the <c>-gridmode</c> switch), stops start-up with
    /// <see cref="Problem"/> rather than running something other than what the operator asked for.
    /// </summary>
    public static class GridModeSetting
    {
        /// <summary>The reason start-up stops, or null when the configuration does not ask for standalone mode. A value that is not a boolean is not a request.</summary>
        public static string Problem(IConfigSource source)
        {
            IConfig startup = source == null ? null : source.Configs["Startup"];
            if (startup == null || !startup.Contains("gridmode"))
                return null;

            if (startup.GetBoolean("gridmode", true))
                return null;

            return "[Startup] gridmode = false asks for standalone mode, which is removed (ADR 0040): the simulator runs only as a grid region. "
                + "Run the user, grid and messaging servers and point this region at them (docs/developing.md), and remove gridmode "
                + "from the configuration, the environment and the launch line.";
        }
    }
}
