/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.IO;
using System.Reflection;
using System.Threading;
using log4net;
using Halcyon.Configuration;
using Halcyon.Framework;

namespace Halcyon
{
    public class ConfigurationLoader
    {
        protected ConfigSettings m_configSettings;
        protected HalcyonConfigSource m_config;
        protected NetworkServersInfo m_networkServersInfo;

        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public ConfigurationLoader()
        {
        }

        public HalcyonConfigSource LoadConfigSettings(IConfigSource configSource, out ConfigSettings configSettings,
                                                      out NetworkServersInfo networkInfo)
        {
            m_configSettings = configSettings = new ConfigSettings();
            m_networkServersInfo = networkInfo = new NetworkServersInfo();
            bool configFileExists = false;

            IConfig startupConfig = configSource.Configs["Startup"];

            // The layers, lowest to highest (ADR 0016): the built-in defaults, the master file, config/*.toml,
            // Halcyon.toml, the environment, the command line. Each is logged by name here, never by value.
            string configFileName = SettingWithOldName(startupConfig, "config_file", "inifile", "Halcyon.toml");
            ApplicationBase.iniFilePath = Path.Combine(Util.configDir(), configFileName);

            string masterFileName = SettingWithOldName(startupConfig, "config_master", "inimaster", String.Empty);
            string masterfilePath = Path.Combine(Util.configDir(), masterFileName);

            string configDirName = Path.Combine(Util.configDir(),
                SettingWithOldName(startupConfig, "config_directory", "inidirectory", "config"));

            m_config = new HalcyonConfigSource();
            m_config.Source = new ConfigSource();
            m_config.Source.Merge(DefaultConfig());

            m_log.Info("[CONFIG] Reading configuration settings");
            m_log.Info("[CONFIG] Layer: built-in defaults");

            if (!String.IsNullOrEmpty(masterFileName)) // If a master file name is given ...
            {
                if (Uri.TryCreate(masterFileName, UriKind.Absolute, out Uri masterUri) && masterUri.Scheme == Uri.UriSchemeHttp)
                {
                    m_log.FatalFormat("[CONFIG] Reading the master configuration from {0} is no longer supported: configuration is no longer fetched over HTTP. Save it as a file and name that instead.", masterFileName);
                    Environment.Exit(1);
                }

                if (!ReadConfig("master file", masterfilePath, m_config))
                {
                    m_log.FatalFormat("[CONFIG] Could not open master config file {0}", masterfilePath);
                }
            }

            if (Directory.Exists(configDirName))
            {
                m_log.InfoFormat("[CONFIG] Searching folder {0} for configuration files", configDirName);
                string[] fileEntries = Directory.GetFiles(configDirName);
                Array.Sort(fileEntries, StringComparer.OrdinalIgnoreCase);
                foreach (string filePath in fileEntries)
                {
                    string extension = Path.GetExtension(filePath).ToLowerInvariant();
                    if (extension == ConfigFiles.TomlExtension)
                    {
                        ReadConfig("drop-in file", filePath, m_config);
                    }
                    else if (extension == ConfigFiles.LegacyExtension
                             && !File.Exists(Path.ChangeExtension(filePath, ConfigFiles.TomlExtension)))
                    {
                        // The old form, for one release, unless the converted file is there.
                        ReadConfig("drop-in file", filePath, m_config);
                    }
                }
            }

            // The main file: Halcyon.toml (or whatever -config names), or for one release the Halcyon.ini beside it.
            configFileExists = ReadConfig("main file", ApplicationBase.iniFilePath, m_config);

            if (!configFileExists)
            {
                m_log.FatalFormat("[CONFIG] Could not load any configuration");
                m_log.FatalFormat("[CONFIG] Tried to load {0}", Path.GetFullPath(ApplicationBase.iniFilePath));

                string sampleName = Path.GetFileNameWithoutExtension(ApplicationBase.iniFilePath) + ".sample.toml";

                m_log.FatalFormat("[CONFIG] Did you copy the {0} file to {1}?", sampleName, ApplicationBase.iniFilePath);
                Environment.Exit(1);
            }

            // A file that was read in the old form is saved, if the operator asks, as the new one.
            if (String.Equals(Path.GetExtension(ApplicationBase.iniFilePath), ConfigFiles.LegacyExtension, StringComparison.OrdinalIgnoreCase))
                ApplicationBase.iniFilePath = Path.ChangeExtension(ApplicationBase.iniFilePath, ConfigFiles.TomlExtension);

            EnvironmentConfigSource environment = new EnvironmentConfigSource();
            m_config.Source.Merge(environment);
            foreach (string name in EnvironmentConfigSource.NamesIn(Environment.GetEnvironmentVariables()))
                m_log.InfoFormat("[CONFIG] Layer: environment variable {0}", name);

            m_log.Info("[CONFIG] Layer: command line");
            m_config.Source.Merge(configSource);

            ReadConfigSettings();

            return m_config;
        }

        /// <summary>
        /// A setting that was renamed (ADR 0016): the new name, then the old one, then the default. The old
        /// name still works, with one informational line, because launch scripts use it.
        /// </summary>
        private static string SettingWithOldName(IConfig startupConfig, string name, string oldName, string defaultValue)
        {
            if (startupConfig.Contains(name))
                return startupConfig.GetString(name, defaultValue);

            // -config is the command-line spelling of config_file.
            if (name == "config_file" && startupConfig.Contains("config"))
                return startupConfig.GetString("config", defaultValue);

            if (startupConfig.Contains(oldName))
            {
                m_log.InfoFormat("[CONFIG] -{0} is the old name of -{1}; both work", oldName, name);
                return startupConfig.GetString(oldName, defaultValue);
            }

            return defaultValue;
        }

        /// <summary>
        /// Reads one configuration file into the running configuration: TOML, or an INI file for one release
        /// (an explicit name ending in .ini, or the .ini beside a .toml that is not there).
        /// </summary>
        /// <param name="layer">What the file is, for the log</param>
        /// <param name="path">Full path to the file</param>
        /// <param name="m_config">The current configuration source</param>
        /// <returns>True if a file was found and read</returns>
        private bool ReadConfig(string layer, string path, HalcyonConfigSource m_config)
        {
            ConfigSource file;
            string usedPath;
            try
            {
                file = ConfigFiles.OpenWithLegacyFallback(path, out usedPath);
            }
            catch (ConfigException e)
            {
                m_log.FatalFormat("[CONFIG] {0}", e.Message);
                Environment.Exit(1);
                return false;
            }

            if (file == null)
                return false;

            m_log.InfoFormat("[CONFIG] Layer: {0} {1}", layer, Path.GetFullPath(usedPath));

            // The metrics receiver's token is a secret: the environment may set it, a file may not (ADR 0038).
            string headersInFile = Halcyon.Framework.Metrics.MetricsSettings.FileProblem(file, Path.GetFullPath(usedPath));
            if (headersInFile != null)
            {
                m_log.FatalFormat("[CONFIG] {0}", headersInFile);
                Environment.Exit(1);
                return false;
            }

            // Later layers replace earlier keys.
            m_config.Source.Merge(file);
            return true;
        }

        /// <summary>
        /// Setup a default config values in case they aren't present in the ini file
        /// </summary>
        /// <returns></returns>
        public static IConfigSource DefaultConfig()
        {
            IConfigSource defaultConfig = new ConfigSource();

            {
                IConfig config = defaultConfig.Configs["Startup"];

                if (null == config)
                    config = defaultConfig.AddConfig("Startup");

                config.Set("region_info_source", "filesystem");

                config.Set("physical_prim", true);
                config.Set("see_into_this_sim_from_neighbor", true);
                config.Set("serverside_object_permissions", true);
                config.Set("storage_prim_inventories", true);
                config.Set("startup_console_commands_file", String.Empty);
                config.Set("shutdown_console_commands_file", String.Empty);
                config.Set("DefaultScriptEngine", "Phlox");
                // life doesn't really work without this
                config.Set("EventQueue", true);
            }

            {
                IConfig config = defaultConfig.Configs["Network"];

                if (null == config)
                    config = defaultConfig.AddConfig("Network");

                config.Set("http_listener_port", ConfigSettings.DefaultRegionHttpPort);
                config.Set("remoting_listener_port", ConfigSettings.DefaultRegionRemotingPort);
                config.Set("grid_server_url", "http://127.0.0.1:" + ConfigSettings.DefaultGridServerHttpPort.ToString());
                // No key has a default: the literal "null" used to be both the default and a value nothing refused (handoff brief 64). A region with no
                // grid_send_key or grid_recv_key does not start (CheckGridKeys), so a configuration that never set one is found at start-up.
                config.Set("user_server_url", "http://127.0.0.1:" + ConfigSettings.DefaultUserServerHttpPort.ToString());
            }

            return defaultConfig;
        }

        /// <summary>
        /// The grid keys of <c>[Network]</c> (handoff brief 64 stage a): false, after one fatal line that names each setting at fault and how to make a key, when <c>grid_send_key</c> or
        /// <c>grid_recv_key</c> is unset, empty or the literal <c>null</c> and <c>allow_insecure_grid_key</c> is not true; with the opt-in and a default key, true after one warning.
        /// A region whose keys fail never starts: <see cref="HalcyonBase"/> runs this right after the configuration is read, before an HTTP port is opened.
        /// </summary>
        public bool CheckGridKeys(IConfigSource source)
        {
            GridKeyCheck check = GridKeySettings.CheckRegion(source);
            if (check.Problem != null)
            {
                m_log.FatalFormat("[CONFIG] {0}", check.Problem);
                return false;
            }

            if (check.Warning != null)
                m_log.WarnFormat("[CONFIG] {0}", check.Warning);
            return true;
        }

        /// <summary>
        /// A key of <c>[Library]</c> (the name and files of the library every region shows, ADR 0040), the same section and names the inventory
        /// service reads. The key's old place, <c>[StandAlone]</c>, is read when <c>[Library]</c> lacks it, with one warning that names the
        /// new place; then the default.
        /// </summary>
        private string LibrarySetting(string key, string defaultValue)
        {
            IConfig library = m_config.Source.Configs["Library"];
            IConfig old = m_config.Source.Configs["StandAlone"];
            if (library != null && library.Contains(key))
            {
                // The shipped sample is the master file under an operator's own, and has [Library]: an old key in the operator's file loses to it.
                if (old != null && old.Contains(key))
                    m_log.WarnFormat("[CONFIG]: [StandAlone] {0} is ignored because [Library] {0} takes precedence (standalone mode is removed, ADR 0040).", key);
                return library.GetString(key);
            }

            if (old != null && old.Contains(key))
            {
                m_log.WarnFormat("[CONFIG]: [StandAlone] {0} is read for now: move it to [Library] {0} (standalone mode is removed, ADR 0040).", key);
                return old.GetString(key);
            }

            return defaultValue;
        }

        protected virtual void ReadConfigSettings()
        {
            IConfig startupConfig = m_config.Source.Configs["Startup"];
            IConfig inventoryConfig = m_config.Source.Configs["Inventory"];
            string modeProblem = GridModeSetting.Problem(m_config.Source);
            if (modeProblem != null)
            {
                m_log.FatalFormat("[CONFIG] {0}", modeProblem);
                Environment.Exit(1);
            }

            IConfig standalone = m_config.Source.Configs["StandAlone"];
            if (standalone != null && standalone.GetKeys().Length > 0)
            {
                // An old standalone file has no gridmode key (false was the default), so nothing above stopped it: it starts as a region of a grid.
                m_log.Error("[CONFIG]: This configuration has a [StandAlone] section, but standalone mode is removed (ADR 0040): this process starts as a region of a grid, "
                    + "and needs the grid servers (docs/developing.md). Each [StandAlone] key is read or ignored as the warnings below say.");
            }

            ObsoleteSettings.Warn(m_config.Source);
            if (startupConfig != null)
            {
                // Jolt is the only physics engine and Meshmerizer the only mesher (ADR
                // physics/0003); the settings that chose them are read only to say so.
                if (startupConfig.Contains("physics"))
                    m_log.WarnFormat("[CONFIG]: [Startup] physics = {0} is ignored: Jolt is the only physics engine.", startupConfig.GetString("physics"));
                if (startupConfig.Contains("meshing"))
                    m_log.WarnFormat("[CONFIG]: [Startup] meshing = {0} is ignored: Meshmerizer is the only mesher.", startupConfig.GetString("meshing"));
                m_configSettings.PhysicalPrim = startupConfig.GetBoolean("physical_prim", true);

                m_configSettings.See_into_region_from_neighbor = startupConfig.GetBoolean("see_into_this_sim_from_neighbor", true);

                m_configSettings.StorageConnectionString 
                    = startupConfig.GetString("storage_connection_string");
                m_configSettings.EstateConnectionString 
                    = startupConfig.GetString("estate_connection_string", m_configSettings.StorageConnectionString);
            }

            m_configSettings.LibraryName = LibrarySetting("LibraryName", "Library");
            m_configSettings.LibrariesXMLFile = LibrarySetting("LibrariesXMLFile", string.Format(".{0}inventory{0}Libraries.xml", Path.DirectorySeparatorChar));
            m_configSettings.AssetSetsXMLFile = LibrarySetting("AssetSetsXMLFile", string.Format(".{0}assets{0}AssetSets.xml", Path.DirectorySeparatorChar));

            string publicUrlProblem = PublicUrlSetting.Problem(m_config.Source);
            if (publicUrlProblem != null)
            {
                m_log.FatalFormat("[CONFIG] {0}", publicUrlProblem);
                Environment.Exit(1);
            }

            // Regions are on a host of their own (ADR 0030 decision 9): once, at start-up, a warning and not an error.
            string sameHost = PublicUrlSetting.SameHostWarning(m_config.Source);
            if (sameHost != null)
                m_log.WarnFormat("[CONFIG] {0}", sameHost);

            m_networkServersInfo.loadFromConfiguration(m_config.Source);

            m_configSettings.CoreConnectionString = startupConfig.GetString("core_connection_string");

            if (inventoryConfig != null)
            {
                // Everything has defaults
                m_configSettings.InventorySource = inventoryConfig.GetString("legacy_inventory_source", m_configSettings.CoreConnectionString);
                m_configSettings.InventorySource = inventoryConfig.GetString("inventory_connection_string", m_configSettings.InventorySource);
            }
            else
            {
                m_log.Warn("[INVENTORY] New style inventory configuration information not found");
            }

            // The per-grid limits of the notecard record: a value out of bounds is not used, and the log says so.
            m_configSettings.NotecardLimits = Halcyon.Data.NotecardLimits.Read(m_config.Source);
            foreach (string warning in m_configSettings.NotecardLimits.Warnings)
                m_log.WarnFormat("[CONFIG]: {0}", warning);

            m_configSettings.SettingsFile = m_config.Source.Configs;
        }
    }
}
