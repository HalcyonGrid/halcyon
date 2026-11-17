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
        /// <summary>The shortest region token the host accepts. A token is a shared secret, not a name: 24 random characters is well beyond guessing.</summary>
        public const int MinimumTokenLength = 24;

        /// <summary>The longest: a header is not the place for more, and a file that was pointed at by mistake (a certificate, a log) is caught.</summary>
        public const int MaximumTokenLength = 512;

        /// <summary>The most a secret file may hold, in bytes (4 KB, far more than a token and its newline): a longer one is a problem, and is never read past this.</summary>
        public const int MaximumSecretFileBytes = 4096;

        /// <summary>The keys <see cref="ReadFrom"/> reads that the command line may also set (<c>-port=8008</c>). The token is not one: a command line is visible to every user of the machine.</summary>
        internal static readonly string[] CommonCommandLineKeys = { "listen_address", "port", "shutdown_drain_seconds", "shutdown_timeout_seconds", "hosted_service_stop_timeout_seconds" };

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
        /// <c>allow_test_token</c>: this grid's token is a published throwaway (the Compose test grid's). The length and repetition checks are
        /// waived (whitespace never is) and every start-up logs a warning that says so. Off by default; a real grid never sets it. The library
        /// knows no token: the setting is how a grid says it has one, so no secret is written into the code.
        /// </summary>
        public bool AllowTestToken { get; set; }

        /// <summary>
        /// <c>behind_tls_proxy</c>: the operator states that a TLS-terminating proxy or a private network fronts this service, so the
        /// plain-HTTP warning at start-up is not logged (one information line records the acknowledgement). Off by default.
        /// </summary>
        public bool BehindTlsProxy { get; set; }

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

        /// <summary>
        /// How long the stop waits for requests still in flight once the drain is over (<c>shutdown_timeout_seconds</c>), before it cuts them
        /// off. Kestrel stops accepting at once and lets a request finish; one that never does must not hold the process until its supervisor
        /// kills it. 10 s. The worst case of a stop is <c>shutdown_drain_seconds + shutdown_timeout_seconds</c> plus a second or two to exit, and
        /// the container's <c>stop_grace_period</c> must be longer than that (docs/service-host.md).
        /// </summary>
        public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>
        /// The budget each hosted service the service added (the shared store that flushes and closes its connection) has to stop in
        /// (<c>hosted_service_stop_timeout_seconds</c>), <b>separate from</b> <see cref="ShutdownTimeout"/>: when a request never ends, Kestrel uses
        /// all of its own, and a hosted service stopped after that would otherwise be handed a token that is already cancelled. Each hook of each
        /// hosted service (<c>StoppingAsync</c>, <c>StopAsync</c>, <c>StoppedAsync</c>) gets a token of its own that is cancelled after this long;
        /// a stop that has not ended a little after that is abandoned and reported as a timeout. 10 s, from 1 to 120.
        /// </summary>
        public TimeSpan HostedServiceStopTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>Seconds beyond drain and stop timeouts that a process needs to log, release and exit; the margin a grace period should keep.</summary>
        public const int StopMarginSeconds = 5;

        /// <summary>The longest drain accepted: five minutes is longer than any balancer's health interval and short enough that a typo (a value in milliseconds) is caught.</summary>
        public const int MaximumDrainSeconds = 300;

        /// <summary>The most bytes of request headers Kestrel reads (<c>max_request_header_bytes</c>); more is a <c>431</c> from Kestrel itself. Kestrel's own default, 32 KiB.</summary>
        public int MaxRequestHeaderBytes { get; set; } = 32768;

        /// <summary>How long a client has to send the whole header block (<c>request_header_timeout_seconds</c>); a slow-loris holds a connection no longer. 30 s.</summary>
        public TimeSpan RequestHeaderTimeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// How long a request may take before its <c>HttpContext.RequestAborted</c> is cancelled and a <c>504</c> is written if nothing was
        /// (<c>request_timeout_seconds</c>); a route must honour the token for this to end it. Zero is off. 60 s.
        /// </summary>
        public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(60);

        /// <summary>How long an idle keep-alive connection is kept open (<c>keep_alive_timeout_seconds</c>). 120 s, a little under a balancer's usual 130 to 350.</summary>
        public TimeSpan KeepAliveTimeout { get; set; } = TimeSpan.FromSeconds(120);

        /// <summary>The most connections open at once (<c>max_concurrent_connections</c>); Kestrel closes a connection over the limit at once. Zero is no limit. 1000.</summary>
        public int MaxConcurrentConnections { get; set; } = 1000;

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
            AllowTestToken = ReadBool(config, "allow_test_token", AllowTestToken);
            BehindTlsProxy = ReadBool(config, "behind_tls_proxy", BehindTlsProxy);
            Token = ReadSecret(config, "token", Token);
            PreviousToken = ReadSecret(config, "token_previous", PreviousToken);
            ShutdownDrain = TimeSpan.FromSeconds(ReadInt(config, "shutdown_drain_seconds", (int)ShutdownDrain.TotalSeconds));
            ShutdownTimeout = TimeSpan.FromSeconds(ReadInt(config, "shutdown_timeout_seconds", (int)ShutdownTimeout.TotalSeconds));
            HostedServiceStopTimeout = TimeSpan.FromSeconds(ReadInt(config, "hosted_service_stop_timeout_seconds", (int)HostedServiceStopTimeout.TotalSeconds));
            MaxRequestHeaderBytes = ReadInt(config, "max_request_header_bytes", MaxRequestHeaderBytes);
            RequestHeaderTimeout = TimeSpan.FromSeconds(ReadInt(config, "request_header_timeout_seconds", (int)RequestHeaderTimeout.TotalSeconds));
            RequestTimeout = TimeSpan.FromSeconds(ReadInt(config, "request_timeout_seconds", (int)RequestTimeout.TotalSeconds));
            KeepAliveTimeout = TimeSpan.FromSeconds(ReadInt(config, "keep_alive_timeout_seconds", (int)KeepAliveTimeout.TotalSeconds));
            MaxConcurrentConnections = ReadInt(config, "max_concurrent_connections", MaxConcurrentConnections);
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

        /// <summary>A boolean, read strictly like <see cref="ReadInt"/>: <c>true</c> or <c>false</c>, anything else is a problem that names the key.</summary>
        protected bool ReadBool(IConfig config, string key, bool current)
        {
            string text = config.Get(key);
            if (String.IsNullOrWhiteSpace(text))
                return current;

            bool value;
            if (Boolean.TryParse(text.Trim(), out value))
                return value;

            m_readProblems.Add("[" + Section + "] " + key + " must be true or false; fix it or remove it.");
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
                string content = ReadAtMost(path, MaximumSecretFileBytes, out bool tooLong).TrimEnd('\r', '\n');
                if (tooLong)
                {
                    m_readProblems.Add("[" + Section + "] " + fileKey + " " + path + " is larger than " + MaximumSecretFileBytes + " bytes. Is it the right file? "
                        + "A secret file holds only the secret.");
                    return String.Empty;
                }

                if (content.Length == 0)
                {
                    // Not "no secret": the operator named a file, so a secret is expected. An empty optional one would otherwise be read as
                    // "no rotation" and the regions that still send the old token would be refused with nothing to say why.
                    m_readProblems.Add("[" + Section + "] " + fileKey + " " + path + " is empty. Put the secret in it, or remove " + fileKey + ".");
                    return String.Empty;
                }

                return content;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                m_readProblems.Add("[" + Section + "] " + fileKey + " " + path + " cannot be read (" + e.GetType().Name + ").");
                return String.Empty;
            }
        }

        /// <summary>
        /// The text of a file, reading at most <paramref name="limit"/> bytes: <paramref name="tooLong"/> says there was more. A device that
        /// never ends (<c>/dev/zero</c>) or a file that was pointed at by mistake is stopped at the bound, not read into memory whole.
        /// A byte order mark is honoured (UTF-8, UTF-16), as <c>File.ReadAllText</c> does.
        /// </summary>
        private static string ReadAtMost(string path, int limit, out bool tooLong)
        {
            byte[] buffer = new byte[limit + 1];
            int length = 0;
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.None))
            {
                int read;
                while (length < buffer.Length && (read = stream.Read(buffer, length, buffer.Length - length)) > 0)
                    length += read;
            }

            tooLong = length > limit;
            if (tooLong)
                return String.Empty;

            using (StreamReader reader = new StreamReader(new MemoryStream(buffer, 0, length), System.Text.Encoding.UTF8, true))
                return reader.ReadToEnd();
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

            if (ShutdownDrain < TimeSpan.Zero || ShutdownDrain > TimeSpan.FromSeconds(MaximumDrainSeconds))
                yield return "[" + Section + "] shutdown_drain_seconds must be from 0 to " + MaximumDrainSeconds + ".";

            if (ShutdownTimeout < TimeSpan.FromSeconds(1) || ShutdownTimeout > TimeSpan.FromSeconds(120))
                yield return "[" + Section + "] shutdown_timeout_seconds must be from 1 to 120.";

            if (HostedServiceStopTimeout < TimeSpan.FromSeconds(1) || HostedServiceStopTimeout > TimeSpan.FromSeconds(120))
                yield return "[" + Section + "] hosted_service_stop_timeout_seconds must be from 1 to 120.";

            if (MaxRequestHeaderBytes < 1024 || MaxRequestHeaderBytes > 1048576)
                yield return "[" + Section + "] max_request_header_bytes must be from 1024 to 1048576.";

            if (RequestHeaderTimeout < TimeSpan.FromSeconds(1) || RequestHeaderTimeout > TimeSpan.FromHours(1))
                yield return "[" + Section + "] request_header_timeout_seconds must be from 1 to 3600.";

            if (RequestTimeout < TimeSpan.Zero || RequestTimeout > TimeSpan.FromHours(1))
                yield return "[" + Section + "] request_timeout_seconds must be from 0 (off) to 3600.";

            if (KeepAliveTimeout < TimeSpan.FromSeconds(1) || KeepAliveTimeout > TimeSpan.FromHours(1))
                yield return "[" + Section + "] keep_alive_timeout_seconds must be from 1 to 3600.";

            if (MaxConcurrentConnections < 0 || MaxConcurrentConnections > 100000)
                yield return "[" + Section + "] max_concurrent_connections must be from 0 (no limit) to 100000.";
        }

        private static bool IsOneCharacterRepeated(string value)
        {
            foreach (char c in value)
            {
                if (c != value[0])
                    return false;
            }
            return true;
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
            else
            {
                // Never waived: a space or a newline in a token is a mistake that no header carries (the trailing newline of a file is stripped
                // before this, so what is left is one an environment variable or a file's middle holds), and the token would never match.
                foreach (char c in value)
                {
                    if (Char.IsWhiteSpace(c) || Char.IsControl(c))
                    {
                        yield return "[" + Section + "] " + key + " contains a space or control character (a newline from echo or an editor, a tab). "
                            + "A token has none: a file's trailing newline is stripped, an environment variable's is not.";
                        yield break;
                    }
                }

                if (value.Length > MaximumTokenLength)
                {
                    yield return "[" + Section + "] " + key + " is longer than " + MaximumTokenLength + " characters. Is it the right file?";
                }
                else if (!AllowTestToken && value.Length < MinimumTokenLength)
                {
                    yield return "[" + Section + "] " + key + " is shorter than " + MinimumTokenLength + " characters. It is a shared secret: make it long and random ("
                        + EnvironmentName(key) + " sets it from the environment).";
                }
                else if (!AllowTestToken && IsOneCharacterRepeated(value))
                {
                    yield return "[" + Section + "] " + key + " is one character repeated. It is a shared secret: make it long and random.";
                }
            }
        }
    }
}
