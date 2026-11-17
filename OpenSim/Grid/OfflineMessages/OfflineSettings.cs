using System;
using System.Collections.Generic;
using Halcyon.Configuration;
using Halcyon.ServiceHost;

namespace Halcyon.OfflineMessages
{
    /// <summary>
    /// What <c>offlinemessages.toml</c> says (brief 37 decision 12), read through Halcyon.Configuration (ADR 0016), so
    /// <c>HALCYON__OFFLINEMESSAGES__TOKEN</c> and the other environment variables override the file. The keys every service has
    /// (<c>listen_address</c>, <c>port</c>, <c>token</c> or <c>token_file</c>, <c>token_previous</c>, <c>shutdown_drain_seconds</c>,
    /// <c>behind_tls_proxy</c>) come from <see cref="ServiceSettings"/>. The token and the connection string are secrets: only the
    /// environment or a file they name, never <c>offlinemessages.toml</c>. There is no <c>enabled</c> key: a grid turns offline messages off by
    /// not starting the process. Every number is read strictly (a mistyped one is a start-up problem naming the key) and has a range.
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

        /// <summary>Days a plain message (<c>MessageFromAgent</c>) is kept (<c>ttl_days</c>, 30).</summary>
        public int TtlDays { get; set; } = 30;

        /// <summary>Days a friend offer or answer, an inventory offer or answer, a group invitation or a notice is kept (<c>ttl_days_system</c>, 90); also the life of a row the toolkit wrote.</summary>
        public int TtlDaysSystem { get; set; } = 90;

        /// <summary>Days a message from an object is kept (<c>ttl_days_object</c>, 7).</summary>
        public int TtlDaysObject { get; set; } = 7;

        /// <summary>The most messages held for one recipient, claimed ones included (<c>max_per_agent</c>, 200).</summary>
        public int MaxPerAgent { get; set; } = 200;

        /// <summary>The most messages one sender may have held for one recipient (<c>max_per_sender_per_agent</c>, 20).</summary>
        public int MaxPerSenderPerAgent { get; set; } = 20;

        /// <summary>The most store attempts one sender may make in a fixed one-hour window, refused ones included (<c>max_per_sender_per_hour</c>, 60).</summary>
        public int MaxPerSenderPerHour { get; set; } = 60;

        /// <summary>The most UTF-8 bytes of message text (<c>max_message_bytes</c>, 2048): a viewer sends at most 1024, the headroom is for a notice's <c>Subject|Message</c>.</summary>
        public int MaxMessageBytes { get; set; } = 2048;

        /// <summary>The most bytes of the decoded binary bucket (<c>max_bucket_bytes</c>, 2048).</summary>
        public int MaxBucketBytes { get; set; } = 2048;

        /// <summary>How long a region holds a claim (<c>claim_lease_seconds</c>, 120): past it the rows are claimed again, at no cost in attempts.</summary>
        public TimeSpan ClaimLease { get; set; } = TimeSpan.FromSeconds(120);

        /// <summary>How many times a hand-over may be reported failed before the message is no longer claimed (<c>max_attempts</c>, 3).</summary>
        public int MaxAttempts { get; set; } = 3;

        /// <summary>The most messages one claim returns (<c>claim_batch</c>, 100).</summary>
        public int ClaimBatch { get; set; } = 100;

        /// <summary>How often each copy removes expired messages (<c>purge_interval_seconds</c>, 3600), with jitter.</summary>
        public TimeSpan PurgeInterval { get; set; } = TimeSpan.FromSeconds(3600);

        /// <summary>The timeout of every statement the service runs (<c>command_timeout_seconds</c>, 10).</summary>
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
            if (config == null)
                return;

            CoreConnectionString = ReadSecret(config, "core_connection_string", CoreConnectionString);
            TtlDays = ReadInt(config, "ttl_days", TtlDays);
            TtlDaysSystem = ReadInt(config, "ttl_days_system", TtlDaysSystem);
            TtlDaysObject = ReadInt(config, "ttl_days_object", TtlDaysObject);
            MaxPerAgent = ReadInt(config, "max_per_agent", MaxPerAgent);
            MaxPerSenderPerAgent = ReadInt(config, "max_per_sender_per_agent", MaxPerSenderPerAgent);
            MaxPerSenderPerHour = ReadInt(config, "max_per_sender_per_hour", MaxPerSenderPerHour);
            MaxMessageBytes = ReadInt(config, "max_message_bytes", MaxMessageBytes);
            MaxBucketBytes = ReadInt(config, "max_bucket_bytes", MaxBucketBytes);
            ClaimLease = TimeSpan.FromSeconds(ReadInt(config, "claim_lease_seconds", (int)ClaimLease.TotalSeconds));
            MaxAttempts = ReadInt(config, "max_attempts", MaxAttempts);
            ClaimBatch = ReadInt(config, "claim_batch", ClaimBatch);
            PurgeInterval = TimeSpan.FromSeconds(ReadInt(config, "purge_interval_seconds", (int)PurgeInterval.TotalSeconds));
            CommandTimeout = TimeSpan.FromSeconds(ReadInt(config, "command_timeout_seconds", (int)CommandTimeout.TotalSeconds));
        }

        public override IEnumerable<string> Problems()
        {
            foreach (string problem in base.Problems())
                yield return problem;

            if (String.IsNullOrWhiteSpace(CoreConnectionString))
                yield return "[OfflineMessages] core_connection_string is not set (set " + EnvironmentName("core_connection_string") + ", or core_connection_string_file to a file that holds it).";

            if (!String.IsNullOrWhiteSpace(CoreConnectionString) && !IsAConnectionString(CoreConnectionString))
                yield return "[OfflineMessages] core_connection_string is not a valid MySQL connection string (key=value pairs separated by semicolons).";

            foreach (string problem in Range("ttl_days", TtlDays, 1, 3650))
                yield return problem;
            foreach (string problem in Range("ttl_days_system", TtlDaysSystem, 1, 3650))
                yield return problem;
            foreach (string problem in Range("ttl_days_object", TtlDaysObject, 1, 3650))
                yield return problem;
            foreach (string problem in Range("max_per_agent", MaxPerAgent, 1, 100000))
                yield return problem;
            foreach (string problem in Range("max_per_sender_per_agent", MaxPerSenderPerAgent, 1, 100000))
                yield return problem;
            foreach (string problem in Range("max_per_sender_per_hour", MaxPerSenderPerHour, 1, 100000))
                yield return problem;
            foreach (string problem in Range("max_message_bytes", MaxMessageBytes, 1, 65536))
                yield return problem;
            foreach (string problem in Range("max_bucket_bytes", MaxBucketBytes, 0, 65536))
                yield return problem;
            foreach (string problem in Range("claim_lease_seconds", (int)ClaimLease.TotalSeconds, 1, 3600))
                yield return problem;
            foreach (string problem in Range("max_attempts", MaxAttempts, 1, 100))
                yield return problem;
            foreach (string problem in Range("claim_batch", ClaimBatch, 1, 1000))
                yield return problem;
            foreach (string problem in Range("purge_interval_seconds", (int)PurgeInterval.TotalSeconds, 1, 86400))
                yield return problem;
            foreach (string problem in Range("command_timeout_seconds", (int)CommandTimeout.TotalSeconds, 1, 300))
                yield return problem;
        }

        /// <summary>Whether MySqlConnector can read it. The builder's own message quotes the text it did not understand, so it is not repeated.</summary>
        private static bool IsAConnectionString(string text)
        {
            try
            {
                new MySqlConnector.MySqlConnectionStringBuilder(text);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static IEnumerable<string> Range(string key, int value, int minimum, int maximum)
        {
            if (value < minimum || value > maximum)
                yield return "[" + SectionName + "] " + key + " must be from " + minimum + " to " + maximum + ".";
        }
    }
}
