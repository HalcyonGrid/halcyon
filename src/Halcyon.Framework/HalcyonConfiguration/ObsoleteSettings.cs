using System;
using System.Reflection;
using log4net;

namespace Halcyon.Configuration
{
    /// <summary>
    /// Settings that used to choose a plug-in DLL or a cache class, and now choose nothing: nothing is loaded by name
    /// any more (and <c>use_aperture_server</c>, which Aperture being mandatory leaves nothing to switch), the settings
    /// of the remote console, the XML-RPC remote admin and the JWT code, which are removed (ADR 0019 point 8), and <c>Stats_URI</c>
    /// (the statistics JSON is removed: ADR 0038 point 8), and the six settings of the region's HTTPS listener (<c>http_listener_ssl</c> and its companions:
    /// the listener is removed, ADR 0030, and <c>[Network] public_url</c> with a proxy replaces it), and the packet header files of
    /// <c>[Statistics.Binary]</c> (retired; the whole section is one warning). A configuration
    /// that still has one keeps working, and gets one warning per key that says so.
    /// </summary>
    public static class ObsoleteSettings
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private const string RemoteConsoleGone =
            "there is no remote console (ADR 0019, ADR 0037); the admin API's typed routes replace it (docs/admin-api.md)";

        private const string JwtGone =
            "JWTs and the XML-RPC remote admin are removed (ADR 0019); the admin API's login and service tokens replace them (docs/admin-api.md)";

        private const string StandaloneGone = "standalone mode is removed (ADR 0040)";

        private const string HttpsListenerGone =
            "the region's HTTPS listener is removed (ADR 0030): it could not work on Linux and failed silently. Set [Network] public_url to the address viewers reach "
            + "the region at (https://..., where a proxy terminates TLS for it) and put a TLS-terminating proxy in front of the region's port; docs/configuration.md and docs/containers.md say how";

        private const string Renamed = "renamed by ADR 0039 (Halcyon names its own code), with no old spelling kept";

        /// <summary>The obsolete settings. A <c>Value</c> of null means any value of the key; otherwise only that value is obsolete.</summary>
        private static readonly (string Section, string Key, string Value, string Reason)[] Settings =
        {
            ("Startup", "AllowScriptCrossing", null, "scripts always cross with their object"),
            ("Startup", "asset_database", null, "assets are always read and written through Chattel (see [Assets])"),
            ("Startup", "AssetCache", null, "the simulator keeps no asset cache"),
            ("Startup", "clientstack_plugin", null, "there is one client stack and it is not loaded by name"),
            ("StandAlone", "inventory_plugin", null, "inventory is always stored in MySQL"),
            ("StandAlone", "userDatabase_plugin", null, "user data is always stored in MySQL"),
            ("StandAlone", "asset_plugin", null, "assets are always read and written through Chattel"),
            ("StandAlone", "accounts_authenticate", null, StandaloneGone + "; the user server checks every login"),
            ("StandAlone", "welcome_message", null, StandaloneGone + "; the login message is the user server's (default_startup_message in UserServer_Config.xml)"),
            ("StandAlone", "inventory_connection_string", null, StandaloneGone + "; the inventory service has its own database settings"),
            ("StandAlone", "user_source", null, StandaloneGone + "; a region reads the friend permissions from [Startup] core_connection_string"),
            ("StandAlone", "asset_source", null, StandaloneGone + "; assets are read and written through Chattel (see [Assets])"),
            ("StandAlone", "map_server_uri", null, StandaloneGone + "; the user server's own configuration (UserServer_Config.xml) has map_server_uri"),
            ("StandAlone", "profile_server_uri", null, StandaloneGone + "; the user server's own configuration (UserServer_Config.xml) has profile_server_uri"),
            ("StandAlone", "dump_assets_to_file", null, StandaloneGone + "; the debugging dump of uploaded assets is removed"),
            ("StandAlone", "default_location_x", null, StandaloneGone + "; a new account's start region is chosen when the account is made on the user server"),
            ("StandAlone", "default_location_y", null, StandaloneGone + "; a new account's start region is chosen when the account is made on the user server"),
            ("Network", "default_location_x", null, StandaloneGone + "; a new account's start region is chosen when the account is made on the user server"),
            ("Network", "default_location_y", null, StandaloneGone + "; a new account's start region is chosen when the account is made on the user server"),
            ("Modules", "UserServices", null, "nothing reads it (the connector it chose is removed with standalone mode, ADR 0040); the user server holds the accounts"),
            ("Inventory", "inventory_plugin", null, "inventory is always stored in MySQL"),
            ("Startup", "storage_plugin", null, "the region always stores in MySQL (ADR 0039); the null store is for tests only"),
            ("SMTP", "internal_object_host", null, "nothing reads it; llEmail always goes through SMTP (ADR 0039)"),
            ("Modules", "Setup_InWorldzChatLogModule", null, Renamed + ": the key is Setup_ChatLogModule"),
            ("Modules", "Setup_InWorldzPhloxEngine", null, Renamed + ": the key is Setup_PhloxEngine"),
            ("Modules", "Setup_InWorldzThoosa", null, Renamed + ": the key is Setup_Thoosa"),
            ("Modules", "Setup_InWorldzVivoxVoice", null, Renamed + ": the key is Setup_VivoxVoice"),
            ("Startup", "gridmode", "true", "the simulator always runs as a grid region (ADR 0040)"),
            ("Startup", "use_aperture_server", null, "Aperture is always used (ADR 0027); set aperture_server_caps_token, and aperture_server_port if it is not 8000"),
            ("Startup", "console", "rest", RemoteConsoleGone + "; the local console is used"),
            ("Network", "console_port", null, RemoteConsoleGone),
            ("Network", "ConsoleAllowedOrigin", null, RemoteConsoleGone + "; [AdminApi] allowed_origins names the origins that may call the API from a browser"),
            ("JWT", "enabled", null, JwtGone),
            ("Startup", "Stats_URI", null, "statistics are exported as metrics over OTLP (ADR 0038, docs/metrics.md); the statistics JSON is no longer served"),
            ("AdminApi", "console_passthrough", null, "there is no remote console (ADR 0019, ADR 0037): the console routes and this switch are removed, and the admin API's typed routes do what an operator needed the console for (docs/admin-api.md)"),
            ("Network", "SSLCertFile", null, JwtGone),
            ("Network", "http_listener_ssl", null, HttpsListenerGone),
            ("Network", "http_listener_sslport", null, HttpsListenerGone),
            ("Network", "http_listener_cn", null, HttpsListenerGone),
            ("Network", "http_listener_ssl_cert", null, HttpsListenerGone),
            ("Network", "http_listener_ssl_passwd", null, HttpsListenerGone),
            ("Network", "https_ssl_protocol", null, HttpsListenerGone),
            ("Economy", "ObjectCapacity", null, "it limited nothing and reported a constant; the economy data and the statistics message now tell the viewer the region's own prim count limit (prim_limit in the region file, 45000 by default)"),
            ("Environment", "Enabled", null,"the legacy Windlight module it switched is removed; the extended environment (EEP) is always on and is not switched by it"),
        };

        /// <summary>
        /// Whole sections that were renamed or removed: one warning for the section, whatever keys it holds, so a stale file is told
        /// that nothing in it is read. (A key-by-key list would miss the keys nobody remembered.)
        /// </summary>
        private static readonly (string Section, string Reason)[] Sections =
        {
            ("InWorldz.Phlox", Renamed + ": the script engine's section is [Phlox], with the same keys"),
            ("InWorldz.Thoosa", Renamed + ": the serialization engine's section is [Thoosa], with the same keys"),
            ("Statistics.Binary", "the packet header files are retired: nothing read them, and no packet logging is left (docs/configuration.md); delete the section, the other [Statistics] keys are unchanged"),
            ("InWorldz.PhysxPhysics", "the PhysX engine's section was a fallback for [Jolt]; the fallback is removed (ADR 0039), so move its keys to [Jolt]"),
        };

        /// <summary>
        /// The region module ids that are full class names (<c>[Modules] Setup_&lt;Id&gt;</c>) and so followed the namespace rename of
        /// ADR 0039: <c>Setup_OpenSim.&lt;suffix&gt;</c> is now <c>Setup_Halcyon.&lt;suffix&gt;</c>. Each is the part after the first namespace segment.
        /// </summary>
        private static readonly string[] ClassNameModuleIds =
        {
            "Region.CoreModules.Agent.SceneView.SceneViewModule",
            "Region.CoreModules.Capabilities.AgentPreferencesModule",
            "Region.CoreModules.Capabilities.AssetCapsModule",
            "Region.CoreModules.Capabilities.AssortedCapsModule",
            "Region.CoreModules.Capabilities.CapabilitiesModule",
            "Region.CoreModules.Capabilities.EventQueueGetModule",
            "Region.CoreModules.Capabilities.InventoryCapsModule",
            "Region.CoreModules.Capabilities.InventoryServiceModule",
            "Region.CoreModules.Capabilities.MeshUploadFlagModule",
            "Region.CoreModules.Capabilities.SeedCapModule",
            "Region.CoreModules.Capabilities.SimulatorFeaturesModule",
            "Region.CoreModules.Capabilities.TaskInventoryCapsModule",
        };

        /// <summary>
        /// Attributes of the grid servers' own files (<c>UserServer_Config.xml</c>, <c>GridServer_Config.xml</c>,
        /// <c>MessagingServer_Config.xml</c>, read by <c>ConfigurationMember</c>) that nothing reads any more.
        /// </summary>
        private static readonly (string Key, string Reason)[] Attributes =
        {
            ("ssl_public_certificate", JwtGone),
            ("ssl_private_certificate", JwtGone),
            ("database_provider", "nothing is loaded by name (ADR 0012): the grid servers use MySQL, and ADR 0039 removed the setting"),
            ("region_comms_provider", "nothing is loaded by name (ADR 0012): nothing read this setting, and ADR 0039 removed it"),
        };

        /// <summary>Logs one warning for each obsolete setting present in <paramref name="source"/>. Returns how many there were.</summary>
        public static int Warn(IConfigSource source)
        {
            int found = 0;
            foreach ((string section, string key, string value, string reason) in Settings)
            {
                IConfig config = source.Configs[section];
                if (config == null || !config.Contains(key))
                    continue;

                if (value == null)
                {
                    found++;
                    m_log.WarnFormat("[CONFIG]: [{0}] {1} is ignored: {2}.", section, key, reason);
                }
                else if (String.Equals(config.GetString(key, String.Empty).Trim(), value, StringComparison.OrdinalIgnoreCase))
                {
                    found++;
                    m_log.WarnFormat("[CONFIG]: [{0}] {1} = \"{2}\" is ignored: {3}.", section, key, value, reason);
                }
            }

            IConfig modules = source.Configs["Modules"];
            if (modules != null)
            {
                foreach (string suffix in ClassNameModuleIds)
                {
                    string oldKey = "Setup_OpenSim." + suffix;
                    if (!modules.Contains(oldKey))
                        continue;

                    found++;
                    m_log.WarnFormat("[CONFIG]: [Modules] {0} is ignored: {1}: the key is Setup_Halcyon.{2}.", oldKey, Renamed, suffix);
                }
            }

            foreach ((string section, string reason) in Sections)
            {
                if (source.Configs[section] == null)
                    continue;

                found++;
                m_log.WarnFormat("[CONFIG]: [{0}] is ignored: {1}.", section, reason);
            }
            return found;
        }

        /// <summary>
        /// Logs one warning for each obsolete attribute that <paramref name="attribute"/> finds in the file
        /// <paramref name="fileName"/> (a lookup that answers null for an attribute the file does not have). Returns how many there were.
        /// </summary>
        public static int WarnAttributes(string fileName, Func<string, string> attribute)
        {
            int found = 0;
            foreach ((string key, string reason) in Attributes)
            {
                if (attribute(key) == null)
                    continue;

                found++;
                m_log.WarnFormat("[CONFIG]: {0}: {1} is ignored: {2}.", fileName, key, reason);
            }
            return found;
        }
    }
}
