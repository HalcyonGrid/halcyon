using System.Reflection;
using log4net;

namespace Halcyon.Configuration
{
    /// <summary>
    /// Settings that used to choose a plug-in DLL or a cache class, and now choose nothing: nothing is loaded by name
    /// any more (and <c>use_aperture_server</c>, which Aperture being mandatory leaves nothing to switch). A configuration that still has one keeps working, and gets one warning per key that says so.
    /// (<c>[Startup] storage_plugin</c> is not here: it is live, and still takes the old DLL names.)
    /// </summary>
    public static class ObsoleteSettings
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly (string Section, string Key, string Reason)[] Settings =
        {
            ("Startup", "asset_database", "assets are always read and written through Chattel (see [Assets])"),
            ("Startup", "AssetCache", "the simulator keeps no asset cache"),
            ("Startup", "clientstack_plugin", "there is one client stack and it is not loaded by name"),
            ("StandAlone", "inventory_plugin", "inventory is always stored in MySQL"),
            ("StandAlone", "userDatabase_plugin", "user data is always stored in MySQL"),
            ("StandAlone", "asset_plugin", "assets are always read and written through Chattel"),
            ("Inventory", "inventory_plugin", "inventory is always stored in MySQL"),
            ("Startup", "use_aperture_server", "Aperture is always used (ADR 0027); set aperture_server_caps_token, and aperture_server_port if it is not 8000"),
        };

        /// <summary>Logs one warning for each obsolete setting present in <paramref name="source"/>. Returns how many there were.</summary>
        public static int Warn(IConfigSource source)
        {
            int found = 0;
            foreach ((string section, string key, string reason) in Settings)
            {
                IConfig config = source.Configs[section];
                if (config == null || !config.Contains(key))
                    continue;

                found++;
                m_log.WarnFormat("[CONFIG]: [{0}] {1} is ignored: {2}.", section, key, reason);
            }
            return found;
        }
    }
}
