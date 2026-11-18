using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using log4net;
using Halcyon.Data.MySQL;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// The grid's login level and message of the day (handoff brief 35 stage 4, ADR 0032 point 4): the rows <c>login_level</c> and <c>login_motd</c> of <c>gridsettings</c> (core
    /// upgrade 13), so every copy of the user server obeys the same ones. The one place the user server reads or writes them: the console's <c>login</c> commands, the XML-RPC
    /// method (removed with the typed route, ADR 0037) and the admin API's <c>PUT /v1/grid/login</c> all call <see cref="Update"/>; start-up writes nothing.
    /// <list type="bullet">
    /// <item><b>No row means the configuration</b> (<c>default_loginLevel</c> and the start-up message), as before. A row of 0 means open, whatever the configuration says.</item>
    /// <item><b>A cache of <c>cacheFor</c></b> (5 seconds by default) on this process's monotonic clock, both rows read in one query: closing or opening the grid through any copy
    /// takes effect on every copy within that time. The copy that took the write forgets its own cache at once, and a read that began before a write finished does not install its
    /// older answer.</item>
    /// <item><b>MySQL cannot answer.</b> The last values stay in force, however long (a closed grid stays closed): a login needs the same database for the account anyway. A copy that
    /// has never read them is <b>closed</b> (level <see cref="int.MaxValue"/>: refusing is the safe side of not knowing) and shows the configured message. The database is asked again after
    /// a short gap, not at every login. One warning for the outage and one line when it ends. A table that does not exist (an upgrade not run) is the configuration, because nothing
    /// was ever set in it, with one error a minute that says what to run.</item>
    /// <item><b>A level row that is not a whole number from 0</b> (somebody wrote it by hand) closes the grid, with one warning that names the row and never its value.</item>
    /// </list>
    /// No value (a message, a number) is ever in a log line.
    /// </summary>
    public sealed class LoginSettings
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The longest message of the day, in characters.</summary>
        public const int MaxMessageLength = 2048;

        public static readonly TimeSpan DefaultCacheFor = TimeSpan.FromSeconds(5);

        /// <summary>How long what was read is used: the bound on how late another copy's change can be.</summary>
        public TimeSpan CacheFor
        {
            get { return m_cacheFor; }
        }

        /// <summary>Why a message of the day is not acceptable (too long, or a control character that is not a tab or a line break), or null. Update refuses it and a read does not show it.</summary>
        public static string MessageProblem(string message)
        {
            if (message.Length > MaxMessageLength)
                return "a message is at most " + MaxMessageLength + " characters";
            foreach (char c in message)
            {
                if (Char.IsControl(c) && c != '\t' && c != '\n' && c != '\r')
                    return "a message has no control characters";
            }
            return null;
        }

        private static readonly TimeSpan RetryGap = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan MissingTableGap = TimeSpan.FromMinutes(1);

        private readonly MySQLGridSettings m_store;
        private readonly int m_configuredLevel;
        private readonly string m_configuredMessage;
        private readonly TimeSpan m_cacheFor;
        private readonly TimeProvider m_time;

        private readonly object m_lock = new object();
        private int m_level;
        private string m_message;
        private bool m_haveValues;
        private bool m_fresh;
        private long m_readAt;
        private long m_nextAttemptAt;
        private int m_generation;
        private bool m_inOutage;
        private bool m_warnedUnreadable;
        private bool m_warnedBadMessage;
        private long m_missingTableLoggedAt;
        private bool m_missingTableLogged;

        /// <param name="store">The <c>gridsettings</c> table.</param>
        /// <param name="configuredLevel">The level while there is no row: <c>default_loginLevel</c>.</param>
        /// <param name="configuredMessage">The message while there is no row: the start-up message.</param>
        /// <param name="cacheFor">How long what was read is used before it is read again; zero reads for every login.</param>
        public LoginSettings(MySQLGridSettings store, int configuredLevel, string configuredMessage, TimeSpan cacheFor, TimeProvider time = null)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            if (cacheFor < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(cacheFor));
            m_configuredLevel = configuredLevel;
            m_configuredMessage = configuredMessage ?? String.Empty;
            m_cacheFor = cacheFor;
            m_time = time ?? TimeProvider.System;
            m_level = int.MaxValue;
            m_message = m_configuredMessage;
        }

        /// <summary>The minimum god level an account needs to log in now.</summary>
        public int Level
        {
            get
            {
                Refresh();
                lock (m_lock)
                    return m_level;
            }
        }

        /// <summary>The message of the day now.</summary>
        public string Message
        {
            get
            {
                Refresh();
                lock (m_lock)
                    return m_message;
            }
        }

        /// <summary>
        /// Writes the level, the message or both (the ones that are not null) in one statement, and forgets this copy's cache so it sees them at once; every other copy sees them
        /// within the cache life.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The level is negative.</exception>
        /// <exception cref="ArgumentException">The message is over <see cref="MaxMessageLength"/> characters or has a control character that is not a tab or a line break, or nothing is given.</exception>
        /// <exception cref="Exception">The database could not take it (any exception from it, a missing table as <see cref="GridSettingsTableMissingException"/>); nothing was changed.</exception>
        public void Update(int? level, string message)
        {
            if (level == null && message == null)
                throw new ArgumentException("Give a level, a message or both.");
            if (level != null && level.Value < 0)
                throw new ArgumentOutOfRangeException(nameof(level), "A login level is a whole number from 0.");
            if (message != null && MessageProblem(message) != null)
                throw new ArgumentException("A message is at most " + MaxMessageLength + " characters with no control characters.", nameof(message));

            Dictionary<string, string> rows = new Dictionary<string, string>();
            if (level != null)
                rows[GridSettingNames.LoginLevel] = level.Value.ToString(CultureInfo.InvariantCulture);
            if (message != null)
                rows[GridSettingNames.LoginMotd] = message;

            try
            {
                m_store.Set(rows);

                // Read back what was written: a row that is stored but that no reader finds (a name the reader does not match) must not be reported as a success.
                IReadOnlyDictionary<string, string> stored = m_store.Get(rows.Keys.ToArray());
                foreach (KeyValuePair<string, string> row in rows)
                {
                    if (!stored.TryGetValue(row.Key, out string value) || !String.Equals(value, row.Value, StringComparison.Ordinal))
                        throw new InvalidOperationException("The login settings were written but are not what is read back.");
                }
            }
            finally
            {
                // After the write has finished either way, so a read already under way cannot put its older answer in the cache.
                lock (m_lock)
                {
                    m_generation++;
                    m_fresh = false;
                    m_nextAttemptAt = 0;
                }
            }
        }

        private void Refresh()
        {
            int generation;
            long now = m_time.GetTimestamp();
            lock (m_lock)
            {
                if (m_haveValues && m_fresh && m_time.GetElapsedTime(m_readAt, now) < m_cacheFor)
                    return;
                if (m_inOutage && now < m_nextAttemptAt)
                    return;
                generation = m_generation;
            }

            IReadOnlyDictionary<string, string> rows;
            try
            {
                rows = m_store.Get(GridSettingNames.LoginLevel, GridSettingNames.LoginMotd);
            }
            catch (GridSettingsTableMissingException)
            {
                // Nothing was ever set in a table that is not there: the configuration, and a line that says what to run.
                rows = new Dictionary<string, string>();
                lock (m_lock)
                {
                    if (!m_missingTableLogged || m_time.GetElapsedTime(m_missingTableLoggedAt, now) >= MissingTableGap)
                    {
                        m_missingTableLogged = true;
                        m_missingTableLoggedAt = now;
                        m_log.Error("[LOGIN SETTINGS]: The gridsettings table does not exist, so the login level and message of the day are the configured ones and cannot be changed. "
                            + "Run hc-database --upgrade --type core (core upgrade 13).");
                    }
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                lock (m_lock)
                {
                    // From the end of the failure, not from before the call: a database that takes seconds to fail would otherwise be asked again by the next login.
                    m_nextAttemptAt = m_time.GetTimestamp() + (long)(RetryGap.TotalSeconds * m_time.TimestampFrequency);
                    if (!m_inOutage)
                    {
                        m_inOutage = true;
                        m_log.WarnFormat("[LOGIN SETTINGS]: The login settings cannot be read from the database ({0}). The last values stay in force{1}; the database is asked again every {2} seconds. "
                            + "This is the only warning for this outage.", e.GetType().Name, m_haveValues ? String.Empty : " (none was read yet, so no login is admitted)", (int)RetryGap.TotalSeconds);
                    }
                }
                return;
            }

            int level;
            bool unreadable = false;
            if (rows.TryGetValue(GridSettingNames.LoginLevel, out string levelText))
            {
                // Digits only: "-3", " 5", "1.5", "" and a number that does not fit are all somebody's mistake, and the safe answer to a mistake is closed.
                if (!int.TryParse(levelText, NumberStyles.None, CultureInfo.InvariantCulture, out level))
                {
                    level = int.MaxValue;
                    unreadable = true;
                }
            }
            else
            {
                level = m_configuredLevel;
            }
            string message = rows.TryGetValue(GridSettingNames.LoginMotd, out string motd) ? motd : m_configuredMessage;
            bool badMessage = false;
            if (motd != null && MessageProblem(motd) != null)
            {
                // Written by hand: what Update would have refused is not shown to viewers.
                message = m_configuredMessage;
                badMessage = true;
            }

            lock (m_lock)
            {
                if (generation == m_generation)
                {
                    m_level = level;
                    m_message = message;
                    m_haveValues = true;
                    m_fresh = true;
                    m_readAt = now;
                }
                else if (!m_haveValues)
                {
                    // A write finished while this first read was under way: use what was read (better than refusing the login), but not as fresh, so the next login reads again.
                    m_level = level;
                    m_message = message;
                    m_haveValues = true;
                }

                if (unreadable && !m_warnedUnreadable)
                {
                    m_warnedUnreadable = true;
                    m_log.WarnFormat("[LOGIN SETTINGS]: The row {0} of gridsettings is not a whole number from 0, so no login is admitted until it is set again (login level <n>, or login reset).", GridSettingNames.LoginLevel);
                }
                else if (!unreadable)
                {
                    m_warnedUnreadable = false;
                }

                if (badMessage && !m_warnedBadMessage)
                {
                    m_warnedBadMessage = true;
                    m_log.WarnFormat("[LOGIN SETTINGS]: The row {0} of gridsettings is longer than {1} characters or has a control character, so the configured message is shown instead (login text <text> sets it again).", GridSettingNames.LoginMotd, MaxMessageLength);
                }
                else if (!badMessage)
                {
                    m_warnedBadMessage = false;
                }

                if (m_inOutage)
                {
                    m_inOutage = false;
                    m_log.Info("[LOGIN SETTINGS]: The login settings can be read from the database again.");
                }
            }
        }
    }
}
