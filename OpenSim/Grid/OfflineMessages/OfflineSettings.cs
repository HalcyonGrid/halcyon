using System;
using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.ServiceHost;

namespace Halcyon.OfflineMessages
{
    /// <summary>
    /// What <c>offlinemessages.toml</c> says (brief 37 decision 12), read through Halcyon.Configuration (ADR 0016), so
    /// <c>HALCYON__OFFLINEMESSAGES__TOKEN</c> and the other environment variables override the file. The keys every service has
    /// (<c>listen_address</c>, <c>port</c>, <c>token</c> or <c>token_file</c>, <c>token_previous</c>, <c>shutdown_drain_seconds</c>) come from
    /// <see cref="ServiceSettings"/>. The token is a secret: only the environment or a file it names, never <c>offlinemessages.toml</c>.
    /// There is no <c>enabled</c> key: a grid turns offline messages off by not starting the process.
    /// </summary>
    public sealed class OfflineSettings : ServiceSettings
    {
        public const string SectionName = "OfflineMessages";

        /// <summary>The port regions call. Internal: never published (docs/containers.md).</summary>
        public const int DefaultPort = 8008;

        public OfflineSettings() : base(SectionName, DefaultPort)
        {
        }

        /// <summary>
        /// The MySQL connection string of the grid's core database, where the <c>offlines</c> table is. Opened by the service itself through
        /// MySqlConnector, which connects as utf8mb4 like the shared data layer, and never by <c>ISimpleDB</c>. It carries the database password, so
        /// it is a <b>secret</b> like the token: from the environment or from the file <c>core_connection_string_file</c> names, never from
        /// <c>offlinemessages.toml</c> (<see cref="OfflineService.Definition"/> lists it in <c>SecretKeys</c>).
        /// </summary>
        public string CoreConnectionString { get; set; } = String.Empty;

        // Stage 2 (decision 12). Properties only: they are not read from the configuration yet.
        public int TtlDays { get; set; } = 30;
        public int TtlDaysSystem { get; set; } = 90;
        public int TtlDaysObject { get; set; } = 7;
        public int MaxPerAgent { get; set; } = 200;
        public int MaxPerSenderPerAgent { get; set; } = 20;
        public int MaxPerSenderPerHour { get; set; } = 60;
        public int MaxMessageBytes { get; set; } = 2048;
        public int MaxBucketBytes { get; set; } = 2048;
        public TimeSpan ClaimLease { get; set; } = TimeSpan.FromSeconds(120);
        public int MaxAttempts { get; set; } = 3;
        public int ClaimBatch { get; set; } = 100;
        public TimeSpan PurgeInterval { get; set; } = TimeSpan.FromSeconds(3600);
        public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(10);

        public static OfflineSettings FromConfig(IConfigSource source)
        {
            OfflineSettings settings = new OfflineSettings();
            settings.ReadFrom(source);
            return settings;
        }

        public override void ReadFrom(IConfigSource source)
        {
            base.ReadFrom(source);

            IConfig config = source.Configs[SectionName];
            if (config != null)
                CoreConnectionString = ReadSecret(config, "core_connection_string", CoreConnectionString);
        }

        public override IEnumerable<string> Problems()
        {
            foreach (string problem in base.Problems())
                yield return problem;

            if (String.IsNullOrWhiteSpace(CoreConnectionString))
                yield return "[OfflineMessages] core_connection_string is not set (set " + EnvironmentName("core_connection_string") + ", or core_connection_string_file to a file that holds it).";
        }
    }
}
