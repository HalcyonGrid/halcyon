using System;
using System.Collections;
using System.Collections.Generic;
using Halcyon.Configuration;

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
        public bool IsConfigured { get { throw new NotImplementedException(); } }

        public static SharedStoreSettings FromConfig(IConfigSource source)
        {
            throw new NotImplementedException();
        }

        /// <param name="environment">The process's environment variables, to tell whether the connection came from them.</param>
        public static SharedStoreSettings FromConfig(IConfigSource source, IDictionary environment)
        {
            throw new NotImplementedException();
        }

        /// <summary>A path from the settings, relative to the configuration directory unless it is absolute.</summary>
        public static string ResolvePath(string path)
        {
            throw new NotImplementedException();
        }

        /// <summary>The connection to use. A secret: the caller must not log it.</summary>
        /// <exception cref="ConfigException">The file cannot be read. The message names the file, never its content.</exception>
        public string EffectiveConnection()
        {
            throw new NotImplementedException();
        }

        /// <summary>What stops a process using the store, as sentences for the log; empty when it can. Never contains a secret.</summary>
        public IEnumerable<string> Problems()
        {
            throw new NotImplementedException();
        }
    }
}
