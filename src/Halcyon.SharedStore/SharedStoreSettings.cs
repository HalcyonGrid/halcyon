using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Halcyon.Configuration;
using Halcyon.Framework;

namespace Halcyon.SharedStore
{
    /// <summary>
    /// The <c>[SharedStore]</c> section (ADR 0034), read by every process through the layered configuration. Secrets are never
    /// logged: <see cref="Connection"/> may carry a password, so it is accepted only from the environment
    /// (<c>HALCYON__SHAREDSTORE__CONNECTION</c>) or from the file <c>connection_file</c> names, never from a configuration file itself.
    /// </summary>
    public sealed class SharedStoreSettings
    {
        public const string Section = "SharedStore";

        /// <summary>The server, in StackExchange.Redis's form (<c>valkey:6379</c>, <c>valkey:6379,password=...</c>). A secret: never logged.</summary>
        public string Connection { get; set; } = String.Empty;

        /// <summary>A file whose content is <see cref="Connection"/> (a mounted Kubernetes or Compose secret). Relative to the configuration directory.</summary>
        public string ConnectionFile { get; set; } = String.Empty;

        /// <summary>True when <see cref="Connection"/> is exactly what the environment variable sets.</summary>
        internal bool ConnectionFromEnvironment { get; set; }

        /// <summary>Whether a connection or a file is named: every consumer in the process then uses the store.</summary>
        public bool IsConfigured
        {
            get { return !String.IsNullOrWhiteSpace(Connection) || !String.IsNullOrWhiteSpace(ConnectionFile); }
        }

        public static SharedStoreSettings FromConfig(IConfigSource source)
        {
            return FromConfig(source, Environment.GetEnvironmentVariables());
        }

        /// <param name="environment">The process's environment variables, to tell whether the connection came from them.</param>
        public static SharedStoreSettings FromConfig(IConfigSource source, IDictionary environment)
        {
            SharedStoreSettings settings = new SharedStoreSettings();

            IConfig config = source == null ? null : source.Configs[Section];
            if (config == null)
                return settings;

            settings.Connection = config.GetString("connection", settings.Connection);
            settings.ConnectionFile = config.GetString("connection_file", settings.ConnectionFile);

            if (!String.IsNullOrEmpty(settings.Connection) && environment != null)
            {
                IConfig fromEnvironment = new EnvironmentConfigSource(environment).Configs[Section];
                settings.ConnectionFromEnvironment = fromEnvironment != null
                    && String.Equals(fromEnvironment.Get("connection"), settings.Connection, StringComparison.Ordinal);
            }

            return settings;
        }

        /// <summary>A path from the settings, relative to the configuration directory (AGENTS.md rule 11) unless it is absolute.</summary>
        public static string ResolvePath(string path)
        {
            if (String.IsNullOrWhiteSpace(path))
                return path;
            return Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Util.configDir(), path));
        }

        /// <summary>
        /// The connection to use: <see cref="Connection"/>, or the content of <see cref="ConnectionFile"/>. Empty when neither is set.
        /// A secret: the caller must not log it.
        /// </summary>
        /// <exception cref="ConfigException">The file cannot be read. The message names the file, never its content.</exception>
        public string EffectiveConnection()
        {
            if (!String.IsNullOrWhiteSpace(Connection))
                return Connection.Trim();

            if (String.IsNullOrWhiteSpace(ConnectionFile))
                return String.Empty;

            string path = ResolvePath(ConnectionFile);
            try
            {
                return File.ReadAllText(path).Trim();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                throw new ConfigException("[SharedStore] connection_file " + path + " cannot be read (" + e.GetType().Name + ").");
            }
        }

        private static readonly System.Text.RegularExpressions.Regex s_endpoint = new System.Text.RegularExpressions.Regex(
            @"^(\[[0-9A-Fa-f:.]+\]|[A-Za-z0-9._-]+):[0-9]{1,5}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static readonly System.Text.RegularExpressions.Regex s_optionName = new System.Text.RegularExpressions.Regex(
            @"^[A-Za-z][A-Za-z0-9_]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// Whether a connection string is only <c>host:port</c> endpoints and <c>name=value</c> options, which is the one form whose
        /// every printable part is known. Anything else (a URI with a user and a password, <c>user:pw@host</c>, a bare word that is
        /// a password) is refused by the connection with a message that quotes nothing, because it cannot be told from a secret.
        /// </summary>
        internal static bool IsHostsAndOptionsOnly(string connection)
        {
            foreach (string part in connection.Split(','))
            {
                string element = part.Trim();
                if (element.Length == 0)
                    continue;

                int equals = element.IndexOf('=');
                if (equals > 0 ? !s_optionName.IsMatch(element.Substring(0, equals).Trim()) : !s_endpoint.IsMatch(element))
                    return false;
            }
            return true;
        }

        /// <summary>A host that is safe to print: a plain host name, or an IP literal.</summary>
        internal static bool IsPrintableHost(string host)
        {
            return !String.IsNullOrEmpty(host) && host.Length <= 253 && s_endpoint.IsMatch(host + ":0");
        }

        /// <summary>
        /// Whether a connection string holds, or may hold, a secret: a <c>password</c> option, a user or password in a URI or before an
        /// <c>@</c>, or an element that is neither <c>host:port</c> nor <c>name=value</c> (a bare word is read as a host and could be a password).
        /// </summary>
        private static bool CarriesPassword(string connection)
        {
            if (connection.Contains('@') || connection.Contains("://", StringComparison.Ordinal) || !IsHostsAndOptionsOnly(connection))
                return true;

            foreach (string part in connection.Split(','))
            {
                string option = part.Trim();
                if (option.StartsWith("password", StringComparison.OrdinalIgnoreCase) && option.IndexOf('=') > 0)
                    return true;
            }
            return false;
        }

        /// <summary>What stops a process using the store, as sentences for the log; empty when it can. Never contains a secret.</summary>
        public IEnumerable<string> Problems()
        {
            bool inline = !String.IsNullOrWhiteSpace(Connection);
            bool fromFile = !String.IsNullOrWhiteSpace(ConnectionFile);

            if (inline && fromFile)
            {
                yield return "[SharedStore] connection and connection_file are both set; set one.";
                yield break;
            }

            if (inline && !ConnectionFromEnvironment && CarriesPassword(Connection))
            {
                yield return "[SharedStore] connection carries a password, or is not plain host:port endpoints and name=value options, and is in a configuration file. Set it in the environment "
                    + "variable HALCYON__SHAREDSTORE__CONNECTION, or put it in a file of its own and name that file in connection_file.";
            }

            if (fromFile)
            {
                string content = null;
                string readError = null;
                try
                {
                    content = EffectiveConnection();
                }
                catch (ConfigException e)
                {
                    readError = e.Message;
                }

                if (readError != null)
                    yield return readError;
                else if (String.IsNullOrWhiteSpace(content))
                    yield return "[SharedStore] connection_file " + ResolvePath(ConnectionFile) + " is empty.";
            }
        }
    }
}
