using System;
using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.Data;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// What a service tells <see cref="ServiceProgram"/> about itself: its name in configuration and in the log, the file it reads,
    /// how its settings are read from the configuration layers, and what it adds to the host (routes, start-up checks, services).
    /// </summary>
    public sealed class ServiceDefinition<TSettings> where TSettings : ServiceSettings
    {
        /// <param name="section">The configuration section and the settings' <see cref="ServiceSettings.Section"/> (<c>OfflineMessages</c>).</param>
        /// <param name="logTag">The tag every log line of the host carries, upper case (<c>OFFLINE MESSAGES</c>).</param>
        /// <param name="configFileName">The file read from <c>Util.configDir()</c> unless <c>-config=</c> names another (<c>offlinemessages.toml</c>).</param>
        /// <param name="readSettings">Reads the settings from the merged configuration.</param>
        /// <param name="configure">Adds the service's routes and checks to the builder. Runs after the settings are known to be valid.</param>
        public ServiceDefinition(string section, string logTag, string configFileName, Func<IConfigSource, TSettings> readSettings,
            Action<ServiceAppBuilder, TSettings> configure)
        {
            Section = section ?? throw new ArgumentNullException(nameof(section));
            LogTag = logTag ?? throw new ArgumentNullException(nameof(logTag));
            ConfigFileName = configFileName ?? throw new ArgumentNullException(nameof(configFileName));
            ReadSettings = readSettings ?? throw new ArgumentNullException(nameof(readSettings));
            Configure = configure ?? throw new ArgumentNullException(nameof(configure));
            MetricsServiceName = "halcyon-" + section.ToLowerInvariant();
        }

        public string Section { get; }
        public string LogTag { get; }
        public string ConfigFileName { get; }
        public Func<IConfigSource, TSettings> ReadSettings { get; }
        public Action<ServiceAppBuilder, TSettings> Configure { get; }

        /// <summary>
        /// The <c>service.name</c> the service's metrics carry (ADR 0038, docs/metrics.md). By default <c>halcyon-</c> and the section in lower case,
        /// so <c>OfflineMessages</c> is <c>halcyon-offlinemessages</c>; a service sets it only if that is not the name it wants.
        /// </summary>
        public string MetricsServiceName { get; init; }

        /// <summary>The service's own keys the command line may set, beyond <c>listen_address</c>, <c>port</c> and <c>shutdown_drain_seconds</c>. Never a secret.</summary>
        public IReadOnlyList<string> CommandLineKeys { get; init; } = Array.Empty<string>();

        /// <summary>
        /// The service's own keys that hold a secret (a connection string with its password), beyond the host's <c>token</c> and
        /// <c>token_previous</c>: a settings file that sets one stops start-up, naming the key (never the value), and says to use the
        /// environment. Only for a key that a service wants to refuse in a file; none by default.
        /// </summary>
        public IReadOnlyList<string> SecretKeys { get; init; } = Array.Empty<string>();

        /// <summary>
        /// The databases the service opens and the series it reads in each (<see cref="SchemaTarget.Core"/>, <see cref="SchemaTarget.Rdb"/>), from its valid settings; null for a service that opens none.
        /// <see cref="ServiceProgram"/> runs the schema gate over them after the settings are valid and before anything is built or listens (ADR 0047 point 8): a database below the level
        /// the build needs, one with no <c>schema_version</c>, or one made by a newer major stops the start-up with one <c>Fatal</c> line and exit code <b>1</b> (<see cref="ServiceExitCodes.BadConfiguration"/>:
        /// the operator has to run <c>hc-database --upgrade</c>; a restart does not help), not the 3 of a hosted service that fails. A database that cannot be reached is one warning and the start goes on
        /// as it did before the gate. A target with no connection string (a service whose database is optional) is skipped.
        /// </summary>
        public Func<TSettings, IEnumerable<SchemaTarget>> SchemaTargets { get; init; }
    }
}
