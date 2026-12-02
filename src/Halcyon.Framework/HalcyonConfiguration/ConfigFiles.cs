using System;
using System.IO;
using System.Reflection;
using log4net;

namespace Halcyon.Configuration
{
    /// <summary>
    /// Opens a configuration file in whichever form it exists (ADR 0016): TOML, or, until 11.0, the INI it replaces,
    /// read by <see cref="LegacyIniConfigSource"/> with a deprecation warning that names the converter.
    /// </summary>
    public static class ConfigFiles
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const string TomlExtension = ".toml";
        public const string LegacyExtension = ".ini";

        /// <summary>Reads one file, by its extension: <c>.ini</c> is the legacy form (with the warning), anything else TOML.
        /// A missing file is a <see cref="FileNotFoundException"/>.</summary>
        public static ConfigSource Open(string path)
        {
            if (string.Equals(Path.GetExtension(path), LegacyExtension, StringComparison.OrdinalIgnoreCase))
            {
                ConfigSource legacy = new LegacyIniConfigSource(path);
                WarnLegacy(path);
                return legacy;
            }
            return new TomlConfigSource(path);
        }

        /// <summary>
        /// Reads <paramref name="tomlPath"/>, or if there is none the INI file of the same name (<c>Halcyon.toml</c>, then
        /// <c>Halcyon.ini</c>). Returns the path that was read in <paramref name="usedPath"/>; null and null when neither exists.
        /// </summary>
        public static ConfigSource OpenWithLegacyFallback(string tomlPath, out string usedPath)
        {
            if (File.Exists(tomlPath))
            {
                usedPath = tomlPath;
                return Open(tomlPath);
            }

            // Named as an INI file and not there: nothing to fall back to.
            if (string.Equals(Path.GetExtension(tomlPath), LegacyExtension, StringComparison.OrdinalIgnoreCase))
            {
                usedPath = null;
                return null;
            }

            string legacyPath = Path.ChangeExtension(tomlPath, LegacyExtension);
            if (File.Exists(legacyPath))
            {
                usedPath = legacyPath;
                return Open(legacyPath);
            }

            usedPath = null;
            return null;
        }

        /// <summary>The same, when the caller only wants the source.</summary>
        public static ConfigSource OpenWithLegacyFallback(string tomlPath)
        {
            string used;
            return OpenWithLegacyFallback(tomlPath, out used);
        }

        /// <summary>The one deprecation line, logged each time a legacy file is read.</summary>
        public static void WarnLegacy(string path)
        {
            m_log.WarnFormat("[CONFIG] {0} is in the old INI format, which is read until Halcyon 11.0 (every 10.x release still reads it). Convert it with: Halcyon --convert-config {0}",
                Path.GetFullPath(path));
        }
    }
}
