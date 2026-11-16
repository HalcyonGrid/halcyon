using System;
using System.Collections.Generic;
using Halcyon.Configuration;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// The settings every service built on the host has, read from <c>[Section]</c> (ADR 0016, ADR 0033 point 4):
    /// <c>listen_address</c>, <c>port</c>, <c>token</c> and <c>shutdown_drain_seconds</c>. A service derives from it, reads its own
    /// keys in <see cref="ReadFrom"/> after calling the base, and adds its own sentences to <see cref="Problems"/> after the base's.
    /// Every key has a default, so a service starts with only the keys it cannot default (the token, a connection string).
    /// </summary>
    public abstract class ServiceSettings
    {
        /// <summary>The shortest region token the host accepts. A token is a shared secret, not a name.</summary>
        public const int MinimumTokenLength = 16;

        /// <summary>The keys <see cref="ReadFrom"/> reads that the command line may also set (<c>-port=8008</c>). The token is not one: a command line is visible to every user of the machine.</summary>
        internal static readonly string[] CommonCommandLineKeys = { "listen_address", "port", "shutdown_drain_seconds" };

        /// <param name="section">The configuration section, as the service's docs name it (<c>OfflineMessages</c>).</param>
        /// <param name="defaultPort">The port it listens on when nothing says otherwise.</param>
        protected ServiceSettings(string section, int defaultPort)
        {
            if (String.IsNullOrWhiteSpace(section))
                throw new ArgumentException("A service has a configuration section.", nameof(section));

            Section = section;
            Port = defaultPort;
        }

        public string Section { get; }

        /// <summary>An IP address or host name to listen on, or "*" for every address.</summary>
        public string ListenAddress { get; set; } = "*";

        /// <summary>The port to listen on. 0 means any free port (tests).</summary>
        public int Port { get; set; }

        /// <summary>The region token: every call but the health endpoints must carry it as <c>Authorization: Bearer</c>. Never logged.</summary>
        public string Token { get; set; } = String.Empty;

        /// <summary>
        /// How long the process keeps serving after SIGTERM or SIGINT, with <c>/health/ready</c> already answering 503, before it stops
        /// its listeners: the time a load balancer needs to notice and stop sending it requests (ADR 0032 point 6). Zero, the default,
        /// stops at once: right for one copy, and for a proxy that retries a refused connection on another copy.
        /// </summary>
        public TimeSpan ShutdownDrain { get; set; } = TimeSpan.Zero;

        /// <summary>The environment variable that sets a key of the section: <c>HALCYON__OFFLINEMESSAGES__TOKEN</c> for <c>token</c>.</summary>
        public string EnvironmentName(string key)
        {
            return EnvironmentConfigSource.VariableName(Section, key);
        }

        public virtual void ReadFrom(IConfigSource source)
        {
            IConfig config = source.Configs[Section];
            if (config == null)
                return;

            ListenAddress = config.GetString("listen_address", ListenAddress);
            Port = config.GetInt("port", Port);
            Token = config.GetString("token", Token);
            ShutdownDrain = TimeSpan.FromSeconds(config.GetInt("shutdown_drain_seconds", (int)ShutdownDrain.TotalSeconds));
        }

        /// <summary>
        /// What stops the service starting, as sentences for the log, each naming the setting. Empty when it can start. A sentence never
        /// repeats a secret.
        /// </summary>
        public virtual IEnumerable<string> Problems()
        {
            if (String.IsNullOrWhiteSpace(Token))
            {
                yield return "[" + Section + "] token is not set. Every region's token for this service must match it (set it in the file, or "
                    + EnvironmentName("token") + ").";
            }
            else if (Token.Length < MinimumTokenLength)
            {
                yield return "[" + Section + "] token is shorter than " + MinimumTokenLength + " characters. It is a shared secret: make it long and random ("
                    + EnvironmentName("token") + " sets it from the environment).";
            }

            if (Port < 0 || Port > 65535)
                yield return "[" + Section + "] port " + Port + " is not a port.";

            if (ShutdownDrain < TimeSpan.Zero)
                yield return "[" + Section + "] shutdown_drain_seconds must not be negative.";
        }
    }
}
