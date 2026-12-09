using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Halcyon.Framework.Communications.Services;
using log4net;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// One row of <c>gridsettings</c> read through a short cache, so that every copy of a service agrees on it, it survives a restart, and a route that sets it sets it for every copy (ADR 0037, the owner's
    /// decisions of 2026-11-17: what was one copy's memory moves into the shared data, the way the login level and message of the day did in brief 35). No new mechanism: the table of core upgrade 13.
    /// <list type="bullet">
    /// <item><b>No row is <c>null</c></b>: the caller's configured value applies.</item>
    /// <item><b>A cache of <c>cacheFor</c></b> (a short bound, default 5 seconds; 0 reads every time) on the process's monotonic clock: a change made through another copy is seen within it. The copy that wrote forgets
    /// its own cache at once.</item>
    /// <item><b>MySQL cannot answer</b>: the last value read stays in force (a closed registration stays closed), or, if none was ever read, there is no row as far as this copy knows. One warning for the outage.</item>
    /// </list>
    /// A value is never in a log line.
    /// </summary>
    public sealed class SharedGridSetting
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public static readonly TimeSpan DefaultCacheFor = TimeSpan.FromSeconds(5);

        private readonly MySQLGridSettings m_store;
        private readonly string m_name;
        private readonly TimeSpan m_cacheFor;
        private readonly TimeProvider m_time;
        private readonly object m_lock = new object();
        private string m_value;
        private bool m_haveValue;
        private long m_readAt;
        private int m_generation;
        private bool m_warned;

        public SharedGridSetting(MySQLGridSettings store, string name, TimeSpan cacheFor, TimeProvider time = null)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            if (!GridSettingNames.IsKnown(name))
                throw new ArgumentException("A setting is one of the known names.", nameof(name));
            if (cacheFor < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(cacheFor));
            m_name = name;
            m_cacheFor = cacheFor;
            m_time = time ?? TimeProvider.System;
        }

        /// <summary>How long what was read is used.</summary>
        public TimeSpan CacheFor
        {
            get { return m_cacheFor; }
        }

        /// <summary>The row's text, or null when there is no row (or none could ever be read).</summary>
        public string Value
        {
            get
            {
                int generation;
                long now = m_time.GetTimestamp();
                lock (m_lock)
                {
                    if (m_haveValue && m_cacheFor > TimeSpan.Zero && m_time.GetElapsedTime(m_readAt, now) < m_cacheFor)
                        return m_value;
                    generation = m_generation;
                }

                string read;
                try
                {
                    m_store.Get(m_name).TryGetValue(m_name, out read);
                }
                catch (GridSettingsTableMissingException)
                {
                    // Nothing was ever set in a table that is not there: no row.
                    read = null;
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    lock (m_lock)
                    {
                        if (!m_warned)
                        {
                            m_warned = true;
                            m_log.WarnFormat("[GRID SETTINGS]: The setting {0} cannot be read from the database ({1}); the last value read stays in force.", m_name, e.GetType().Name);
                        }
                        return m_haveValue ? m_value : null;
                    }
                }

                lock (m_lock)
                {
                    m_warned = false;
                    if (generation == m_generation)
                    {
                        m_value = read;
                        m_haveValue = true;
                        m_readAt = now;
                    }
                    return read;
                }
            }
        }

        /// <summary>Writes the row (it replaces any value) and forgets this copy's cache; every other copy sees it within the cache life. Any exception from the database, a missing table included, is thrown and nothing changed.</summary>
        public void Set(string value)
        {
            if (value == null)
                throw new ArgumentNullException(nameof(value));

            try
            {
                m_store.Set(new Dictionary<string, string> { [m_name] = value });
            }
            finally
            {
                lock (m_lock)
                {
                    m_generation++;
                    m_haveValue = false;
                }
            }
        }
    }

    /// <summary>
    /// Whether regions may register with the grid server, shared by every copy of it: the row <c>registration_enabled</c> of <c>gridsettings</c> (<c>true</c> or <c>false</c>, in any case, trimmed), or the configuration
    /// (<c>allow_region_registration</c>) while there is no row. **Off refuses every simulator login request, so a registered region that restarts cannot register again**, not only new ones
    /// (<c>GridXmlRpcModule</c>). A row that is neither word (written by hand) is the configuration (open by default, so it does **not** close registration), with the warning repeated every minute.
    /// </summary>
    public sealed class RegistrationSetting
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(1);

        private readonly SharedGridSetting m_setting;
        private readonly bool m_configured;
        private readonly TimeProvider m_time;
        private long m_warnedAt;
        private bool m_warned;

        public RegistrationSetting(MySQLGridSettings store, bool configured, TimeSpan cacheFor, TimeProvider time = null)
        {
            m_time = time ?? TimeProvider.System;
            m_setting = new SharedGridSetting(store, GridSettingNames.RegistrationEnabled, cacheFor, m_time);
            m_configured = configured;
        }

        public bool Enabled
        {
            get
            {
                string value = m_setting.Value;
                if (value == null)
                    return m_configured;
                string word = value.Trim();
                if (String.Equals(word, "true", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (String.Equals(word, "false", StringComparison.OrdinalIgnoreCase))
                    return false;

                // Not a word: the configured value applies (by default registration is open, so a bad row does not close it), and the log says so every minute for as long as the row stays wrong.
                long now = m_time.GetTimestamp();
                if (!m_warned || m_time.GetElapsedTime(m_warnedAt, now) >= WarnEvery)
                {
                    m_warned = true;
                    m_warnedAt = now;
                    m_log.WarnFormat("[GRID SETTINGS]: The row {0} of gridsettings is neither true nor false, so the configured value (allow_region_registration) applies. Set it with PUT /v1/grid/registration.", GridSettingNames.RegistrationEnabled);
                }
                return m_configured;
            }
        }

        /// <summary>Sets whether regions may register, for every copy.</summary>
        public void Set(bool enabled)
        {
            m_setting.Set(enabled ? "true" : "false");
        }
    }

    /// <summary>
    /// A list of locations (<c>Region/x/y/z</c>) the user server falls back to, shared by every copy: the row <c>default_regions</c> (where a returning user goes when the region they asked for is down) or
    /// <c>default_logins</c> (a new account's first login), one location per line, or the list from the file at start-up while there is no row (<c>defaultregions.txt</c>, <c>defaultlogins.txt</c>).
    /// A row that is present replaces the file: an empty row is an empty list.
    /// </summary>
    public sealed class LocationList
    {
        public const int MaxLocations = 100;
        public const int MaxLocationLength = 128;

        private readonly SharedGridSetting m_setting;
        private readonly IReadOnlyList<string> m_fromFile;

        public LocationList(MySQLGridSettings store, string name, IReadOnlyList<string> fromFile, TimeSpan cacheFor, TimeProvider time = null)
        {
            m_setting = new SharedGridSetting(store, name, cacheFor, time);
            m_fromFile = fromFile ?? Array.Empty<string>();
        }

        /// <summary>Why a location is not one (<c>Region/x/y/z</c>, no control character, at most <see cref="MaxLocationLength"/> characters), or null.</summary>
        public static string Problem(string location)
        {
            if (String.IsNullOrWhiteSpace(location) || location.Length > MaxLocationLength)
                return "a location is 1 to " + MaxLocationLength + " characters";
            foreach (char c in location)
            {
                if (Char.IsControl(c))
                    return "a location has no control character";
            }
            if (!System.Text.RegularExpressions.Regex.IsMatch(location, "^[^&/]+/[0-9]{1,3}/[0-9]{1,3}/[0-9]{1,4}\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                return "a location is a region name, then x, y and z: Region Name/128/128/25";
            return null;
        }

        /// <summary>The list now: the row's lines, or the file's list while there is no row.</summary>
        public IReadOnlyList<string> Current
        {
            get
            {
                string value = m_setting.Value;
                if (value == null)
                    return m_fromFile;
                return value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
        }

        /// <summary>Replaces the list, for every copy. The locations must each pass <see cref="Problem"/> and be at most <see cref="MaxLocations"/>.</summary>
        /// <exception cref="ArgumentException">A location is not acceptable, or there are too many.</exception>
        public void Set(IReadOnlyList<string> locations)
        {
            if (locations == null || locations.Count > MaxLocations)
                throw new ArgumentException("At most " + MaxLocations.ToString(CultureInfo.InvariantCulture) + " locations.", nameof(locations));
            foreach (string location in locations)
            {
                if (Problem(location) != null)
                    throw new ArgumentException("A location is not acceptable.", nameof(locations));
            }

            m_setting.Set(String.Join("\n", locations));
        }
    }

    /// <summary>
    /// The sign-up modes in force, shared by every copy of the user server: the row <c>signup_modes</c> of <c>gridsettings</c> (comma separated words, in the order of <see cref="SignUpModes.All"/>), or
    /// the configuration (<c>[SignUp] modes</c>) while there is no row. **A row replaces the configuration, an empty row is "off"**, and a row someone wrote by hand that is not a set of modes means off too (the safe
    /// side of a mistake is closed), with the warning repeated every minute and never quoting the row. While MySQL cannot answer the last value read stays in force (<see cref="SharedGridSetting"/>).
    /// </summary>
    public sealed class SignUpModesSetting
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(1);

        private readonly SharedGridSetting m_setting;
        private readonly IReadOnlyList<string> m_configured;
        private readonly TimeProvider m_time;
        private long m_warnedAt;
        private bool m_warned;

        public SignUpModesSetting(MySQLGridSettings store, IReadOnlyList<string> configured, TimeSpan cacheFor, TimeProvider time = null)
        {
            m_time = time ?? TimeProvider.System;
            m_setting = new SharedGridSetting(store, GridSettingNames.SignUpModes, cacheFor, m_time);
            m_configured = SignUpModes.Normalise(configured ?? Array.Empty<string>());
        }

        /// <summary>The modes in force now: the row's, or the configured ones while there is no row. Empty means sign-up is closed.</summary>
        public IReadOnlyList<string> Current
        {
            get
            {
                string value = m_setting.Value;
                if (value == null)
                    return m_configured;

                string[] words = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (SignUpModes.Problem(words) == null)
                    return SignUpModes.Normalise(words);

                long now = m_time.GetTimestamp();
                if (!m_warned || m_time.GetElapsedTime(m_warnedAt, now) >= WarnEvery)
                {
                    m_warned = true;
                    m_warnedAt = now;
                    m_log.WarnFormat("[GRID SETTINGS]: The row {0} of gridsettings is not a set of sign-up modes, so sign-up is closed. Set it with PUT /v1/grid/sign-up.", GridSettingNames.SignUpModes);
                }
                return Array.Empty<string>();
            }
        }

        /// <summary>Sets the modes for every copy; an empty list closes sign-up whatever the configuration says. Nothing is stored for a list that is not a set of modes.</summary>
        /// <exception cref="ArgumentException">The words are not a set of modes (<see cref="SignUpModes.Problem"/>).</exception>
        public void Set(IReadOnlyList<string> modes)
        {
            IReadOnlyList<string> normal = SignUpModes.Normalise(modes);
            m_setting.Set(String.Join(",", normal));

            // Read it back at once, so that this copy's cache holds the new value and, should MySQL go away, a closed sign-up stays closed.
            _ = m_setting.Value;
        }
    }

    /// <summary>
    /// The version of the terms in force (ADR 0051 decision 8.1, brief 123 item C2): the row <c>terms_version</c> of <c>gridsettings</c> (set by <c>PUT /v1/grid/terms</c>), or the configuration (<c>[Terms] version</c>)
    /// while there is no row. A row someone wrote by hand that is not a version is ignored (the configured one applies: an unreadable label is no label), with a warning repeated every minute that never quotes it.
    /// While MySQL cannot answer the last value read stays in force, so the terms are not forgotten while the database is away (<see cref="SharedGridSetting"/>). Null when there is no version at all.
    /// </summary>
    public sealed class TermsVersionSetting
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(1);

        private readonly SharedGridSetting m_setting;
        private readonly string m_configured;
        private readonly TimeProvider m_time;
        private long m_warnedAt;
        private bool m_warned;

        public TermsVersionSetting(MySQLGridSettings store, string configured, TimeSpan cacheFor, TimeProvider time = null)
        {
            m_time = time ?? TimeProvider.System;
            m_setting = new SharedGridSetting(store, GridSettingNames.TermsVersion, cacheFor, m_time);
            m_configured = Halcyon.Framework.Communications.Services.TermsRules.IsValidVersion(configured) ? configured : null;
        }

        /// <summary>The version in force now: the row's, or the configured one while there is no (usable) row; null when there is none.</summary>
        public string Current
        {
            get
            {
                string value = m_setting.Value;
                if (value == null)
                    return m_configured;
                if (Halcyon.Framework.Communications.Services.TermsRules.IsValidVersion(value))
                    return value;

                long now = m_time.GetTimestamp();
                if (!m_warned || m_time.GetElapsedTime(m_warnedAt, now) >= WarnEvery)
                {
                    m_warned = true;
                    m_warnedAt = now;
                    m_log.WarnFormat("[GRID SETTINGS]: The row {0} of gridsettings is not a terms version, so the configured version applies. Set it with PUT /v1/grid/terms.", GridSettingNames.TermsVersion);
                }
                return m_configured;
            }
        }

        /// <summary>Sets the version for every copy. Nothing is stored for text that is not a version.</summary>
        /// <exception cref="ArgumentException">The text is not a version (<see cref="Halcyon.Framework.Communications.Services.TermsRules.VersionProblem"/>); the message quotes none of it.</exception>
        public void Set(string version)
        {
            string problem = Halcyon.Framework.Communications.Services.TermsRules.VersionProblem(version);
            if (problem != null)
                throw new ArgumentException(problem, nameof(version));

            m_setting.Set(version);

            // Read it back at once, so that this copy's cache holds the new value and, should MySQL go away, the terms in force stay.
            _ = m_setting.Value;
        }
    }
}
