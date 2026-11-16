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
        public static ConfigSource Load(string[] args, string section, IEnumerable<string> commandLineKeys, string configFileName, string logTag,
            IDictionary environment)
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

            config.Merge(new EnvironmentConfigSource(environment));
            foreach (string name in EnvironmentConfigSource.NamesIn(environment).OrderBy(n => n, StringComparer.Ordinal))
                m_log.InfoFormat("[{0}]: Configuration layer: environment variable {1}", logTag, name);

            config.Merge(argv);
            return config;
        }
    }
}
