using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Halcyon.Configuration;
using log4net;
using OpenSim.Framework;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// The configuration layers of a service (ADR 0016): its file, then <c>HALCYON__SECTION__KEY</c> variables over it, then the command
    /// line over that. The file is <c>-config=PATH</c> or <c>Util.configDir()/&lt;name&gt;</c>; a missing file is one warning and the
    /// environment alone is used, as in a container whose secrets are not in a file. The log names each environment variable that took
    /// part and never its value.
    /// </summary>
    public static class ServiceConfiguration
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <param name="args">The command line.</param>
        /// <param name="section">The service's section: <c>-port=</c> and the other keys land in it.</param>
        /// <param name="commandLineKeys">The service's own keys the command line may set.</param>
        /// <param name="configFileName">The file name under <c>Util.configDir()</c>.</param>
        /// <param name="logTag">The tag of the log lines.</param>
        /// <param name="environment">The environment variables, normally <c>Environment.GetEnvironmentVariables()</c>.</param>
        /// <returns>The merged configuration, or null when the file exists and cannot be read (already logged as fatal).</returns>
        /// <param name="secretKeys">The service's own keys that hold a secret (a connection string with a password), beyond the host's
        /// <c>token</c> and <c>token_previous</c>. None of them may be written in the file.</param>
        public static ConfigSource Load(string[] args, string section, IEnumerable<string> commandLineKeys, string configFileName, string logTag,
            IDictionary environment, IEnumerable<string> secretKeys = null)
        {
            ArgvConfigSource argv;
            string configPath;
            try
            {
                argv = new ArgvConfigSource(args);
                argv.AddSwitch("Startup", "config");
                foreach (string key in ServiceSettings.CommonCommandLineKeys.Concat(commandLineKeys ?? Array.Empty<string>()))
                    argv.AddSwitch(section, key);
                configPath = argv.Configs["Startup"].GetString("config", Path.Combine(Util.configDir(), configFileName));
            }
            catch (ArgumentException e)
            {
                m_log.FatalFormat("[{0}]: The command line is not valid: {1}", logTag, e.Message);
                return null;
            }

            ConfigSource config;
            try
            {
                config = ConfigFiles.Open(configPath);
                m_log.InfoFormat("[{0}]: Read {1}", logTag, configPath);
            }
            catch (FileNotFoundException)
            {
                // Everything can come from the environment, as in a container whose secrets are not in a file.
                m_log.WarnFormat("[{0}]: No {1}; using the defaults and the environment", logTag, configPath);
                config = new ConfigSource();
            }
            catch (ConfigException e)
            {
                m_log.FatalFormat("[{0}]: {1} cannot be read: {2}", logTag, configPath, e.Message);
                return null;
            }

            // Before the layers are merged, so that what the file says is what is judged: the environment may set a secret, the file may not.
            if (!SecretsAreOutOfTheFile(config, configPath, section, logTag, ServiceSettings.SecretKeys.Concat(secretKeys ?? Array.Empty<string>())))
                return null;

            // The metrics receiver's token is a secret too: [Metrics] otlp_headers (ADR 0038, docs/metrics.md).
            string headers = OpenSim.Framework.Metrics.MetricsSettings.FileProblem(config, configPath);
            if (headers != null)
            {
                m_log.FatalFormat("[{0}]: {1}", logTag, headers);
                return null;
            }

            config.Merge(new EnvironmentConfigSource(environment));
            foreach (string name in EnvironmentConfigSource.NamesIn(environment).OrderBy(n => n, StringComparer.Ordinal))
                m_log.InfoFormat("[{0}]: Configuration layer: environment variable {1}", logTag, name);

            config.Merge(argv);
            return config;
        }

        /// <summary>
        /// A secret is accepted from the environment, or from a file a <c>key_file</c> names (a mounted Kubernetes or Compose secret), and
        /// never from the settings file: a settings file is copied, committed, backed up and read by whoever can read the directory
        /// (ADR 0016 point 4; the admin API refuses a password in a file the same way). The message names the key and never the value.
        /// An empty value is not a secret, so a sample that ships <c>token = ""</c> is not refused.
        /// </summary>
        private static bool SecretsAreOutOfTheFile(IConfigSource file, string path, string section, string logTag, IEnumerable<string> secretKeys)
        {
            IConfig config = file.Configs[section];
            if (config == null)
                return true;

            bool clean = true;
            foreach (string key in secretKeys)
            {
                if (String.IsNullOrEmpty(config.Get(key)))
                    continue;

                m_log.FatalFormat("[{0}]: {1} sets {2} in [{3}]. A secret is not accepted from a settings file, which is copied, backed up and read by anyone who can "
                    + "read the directory. Set {4} in the environment, or put it in a file of its own (a mounted secret) and name that file with {2}_file.",
                    logTag, path, key, section, EnvironmentConfigSource.VariableName(section, key));
                clean = false;
            }

            return clean;
        }
    }
}
