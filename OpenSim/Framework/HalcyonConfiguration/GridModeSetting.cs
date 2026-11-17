using System;

namespace Halcyon.Configuration
{
    /// <summary>
    /// <c>[Startup] gridmode</c>, which used to choose between a standalone simulator and a grid region. Standalone mode is removed
    /// (ADR 0040), so the simulator is always a grid region: <c>gridmode = true</c> is an obsolete setting (<see cref="ObsoleteSettings"/>),
    /// and <c>gridmode = false</c>, from any layer (a file, the environment, the <c>-gridmode</c> switch), stops start-up with
    /// <see cref="Problem"/> rather than running something other than what the operator asked for. A value that is present and is not
    /// true or false (<c>0</c>, <c>flase</c>, <c>disabled</c>, empty) stops it too: it may have been meant as false, and the simulator
    /// does not guess. An absent key starts a grid region.
    /// </summary>
    public static class GridModeSetting
    {
        /// <summary>The reason start-up stops, or null when the configuration does not ask for, or might ask for, standalone mode.</summary>
        public static string Problem(IConfigSource source)
        {
            IConfig startup = source == null ? null : source.Configs["Startup"];
            if (startup == null || !startup.Contains("gridmode"))
                return null;

            bool value;
            try
            {
                value = startup.GetBoolean("gridmode");
            }
            catch (ArgumentException)
            {
                // The value is not echoed (it is a setting of the simulator's own, but a misplaced secret must not reach the log).
                return "[Startup] gridmode is not true or false, so it cannot be told whether standalone mode is wanted. Standalone mode is removed "
                    + "(ADR 0040): the simulator runs only as a grid region. Remove gridmode from the configuration, the environment and the launch line "
                    + "(or set it to true), and see docs/developing.md to run the grid servers.";
            }

            if (value)
                return null;

            return "[Startup] gridmode = false asks for standalone mode, which is removed (ADR 0040): the simulator runs only as a grid region. "
                + "Run the user, grid and messaging servers and point this region at them (docs/developing.md), and remove gridmode "
                + "from the configuration, the environment and the launch line.";
        }
    }
}
