using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Halcyon.Configuration;
using OpenSim.Framework;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// The settings every service built on the host has, read from <c>[Section]</c> (ADR 0016, ADR 0033 point 4):
    /// <c>listen_address</c>, <c>port</c>, <c>token</c> (or <c>token_file</c>), <c>token_previous</c> (or <c>token_previous_file</c>) and
    /// <c>shutdown_drain_seconds</c>. A service derives from it, reads its own keys in <see cref="ReadFrom"/> after calling the base, and adds
    /// its own sentences to <see cref="Problems"/> after the base's. Every key has a default, so a service starts with only the keys it
    /// cannot default (the token, a connection string).
    /// </summary>
    public abstract class ServiceSettings
    {
        /// <summary>The shortest region token the host accepts. A token is a shared secret, not a name.</summary>
        public const int MinimumTokenLength = 16;

        /// <summary>The keys <see cref="ReadFrom"/> reads that the command line may also set (<c>-port=8008</c>). The token is not one: a command line is visible to every user of the machine.</summary>
        internal static readonly string[] CommonCommandLineKeys = { "listen_address", "port", "shutdown_drain_seconds" };

        /// <summary>The keys that hold a secret, which a settings file may not set (<see cref="ServiceConfiguration"/>): the environment, or a <c>_file</c> key, does.</summary>
        internal static readonly string[] SecretKeys = { "token", "token_previous" };

        private readonly List<string> m_readProblems = new List<string>();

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
        /// The token that was the main one before a rotation, still accepted until it is removed, or empty (the usual case). Never logged.
        /// </summary>
        public string PreviousToken { get; set; } = String.Empty;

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
            m_readProblems.Clear();

            IConfig config = source.Configs[Section];
            if (config == null)
                return;

            ListenAddress = config.GetString("listen_address", ListenAddress);
            Port = ReadInt(config, "port", Port);
            Token = ReadSecret(config, "token", Token);
            PreviousToken = ReadSecret(config, "token_previous", PreviousToken);
            ShutdownDrain = TimeSpan.FromSeconds(ReadInt(config, "shutdown_drain_seconds", (int)ShutdownDrain.TotalSeconds));
        }

        /// <summary>
        /// A whole number, read strictly (ADR 0016 point 3): a value that is not one is a <see cref="Problems"/> sentence that names the key and
        /// never the value, and the current value stands. <c>IConfig.GetInt</c> would log a warning and use the default, which for a port
        /// means listening where nobody asked and for a drain means none. An empty value is not set (an empty environment variable, a template
        /// that left a gap). A service reads its own numbers through this too.
        /// </summary>
        protected int ReadInt(IConfig config, string key, int current)
        {
            string text = config.Get(key);
            if (String.IsNullOrWhiteSpace(text))
                return current;

            int value;
            if (Int32.TryParse(text.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
                return value;

            m_readProblems.Add("[" + Section + "] " + key + " is not a whole number (for example " + current + ") or is too large; fix it or remove it.");
            return current;
        }

        /// <summary>
        /// A secret that may come from a file: <c>key</c> (the environment) or <c>key_file</c> (the path of a file whose content is the secret:
        /// a mounted Kubernetes or Compose secret), read once, with the trailing newline an editor or <c>echo</c> adds stripped. A file that
        /// cannot be read, or both keys set, is a <see cref="Problems"/> sentence that names the key and the file and never a value.
        /// A path is relative to the configuration directory (AGENTS.md rule 11) unless it is absolute.
        /// </summary>
        protected string ReadSecret(IConfig config, string key, string current)
        {
            string value = config.GetString(key, current) ?? String.Empty;
            string fileKey = key + "_file";
            string file = config.GetString(fileKey, String.Empty);
            if (String.IsNullOrWhiteSpace(file))
                return value;

            if (!String.IsNullOrEmpty(value))
            {
                m_readProblems.Add("[" + Section + "] " + key + " and " + fileKey + " are both set; set one.");
                return value;
            }

            string path = Path.IsPathRooted(file) ? file : Path.GetFullPath(Path.Combine(Util.configDir(), file));
            try
            {
                return File.ReadAllText(path).TrimEnd('\r', '\n');
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                m_readProblems.Add("[" + Section + "] " + fileKey + " " + path + " cannot be read (" + e.GetType().Name + ").");
                return String.Empty;
            }
        }

        /// <summary>
        /// What stops the service starting, as sentences for the log, each naming the setting. Empty when it can start. A sentence never
        /// repeats a secret.
        /// </summary>
        public virtual IEnumerable<string> Problems()
        {
            foreach (string problem in m_readProblems)
                yield return problem;

            foreach (string problem in TokenProblems("token", Token, required: true))
                yield return problem;

            if (!String.IsNullOrEmpty(PreviousToken))
            {
                foreach (string problem in TokenProblems("token_previous", PreviousToken, required: false))
                    yield return problem;

                if (String.Equals(PreviousToken, Token, StringComparison.Ordinal))
                    yield return "[" + Section + "] token_previous is the same as token; a rotation has two different tokens. Remove token_previous once every region sends the new one.";
            }

            if (Port < 0 || Port > 65535)
                yield return "[" + Section + "] port " + Port + " is not a port.";

            if (ShutdownDrain < TimeSpan.Zero)
                yield return "[" + Section + "] shutdown_drain_seconds must not be negative.";
        }

        private IEnumerable<string> TokenProblems(string key, string value, bool required)
        {
            if (String.IsNullOrWhiteSpace(value))
            {
                if (required)
                {
                    yield return "[" + Section + "] " + key + " is not set. Every region's token for this service must match it (set "
                        + EnvironmentName(key) + ", or " + key + "_file to a file that holds it).";
                }
            }
            else if (value.Length < MinimumTokenLength)
            {
                yield return "[" + Section + "] " + key + " is shorter than " + MinimumTokenLength + " characters. It is a shared secret: make it long and random ("
                    + EnvironmentName(key) + " sets it from the environment).";
            }
        }
    }
}
