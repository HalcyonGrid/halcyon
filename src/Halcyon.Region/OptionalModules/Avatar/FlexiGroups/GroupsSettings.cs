using Halcyon.Configuration;

namespace Halcyon.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// What the [Groups] section says, read in one place for the groups module and group chat, so
    /// the two agree on whether groups run (brief 38, decision 2). Groups are on unless <c>Enabled = false</c>, and the
    /// store is the core database, the one string the region needs anyway: nothing has to be configured for groups to work.
    /// </summary>
    internal static class GroupsSettings
    {
        public const string FlexiGroups = "FlexiGroups";
        public const string NativeProvider = "Native";
        public const string XmlRpcProvider = "XmlRpc";
        public const string MySqlType = "MySQL";

        public const string ConnectionStringKey = "[Groups] NativeProviderConnString";
        public const string CoreConnectionStringKey = "[Startup] core_connection_string";

        /// <summary>No [Groups] section, or <c>Enabled</c> unset, means on.</summary>
        public static bool Enabled(IConfigSource source)
        {
            IConfig groups = source.Configs["Groups"];
            return groups == null || groups.GetBoolean("Enabled", true);
        }

        /// <summary>Which groups implementation: <c>FlexiGroups</c> unless the section says otherwise.</summary>
        public static string Module(IConfigSource source)
        {
            return Get(source, "Module", FlexiGroups);
        }

        public static string Provider(IConfigSource source)
        {
            return Get(source, "Provider", NativeProvider);
        }

        public static string NativeDbType(IConfigSource source)
        {
            return Get(source, "NativeProviderDBType", MySqlType);
        }

        /// <summary>The string the Native provider opens: its own setting, or when that is unset or empty the region's core database.</summary>
        public static string NativeConnectionString(IConfigSource source)
        {
            string own = Get(source, "NativeProviderConnString", null);
            if (!string.IsNullOrEmpty(own))
                return own;

            IConfig startup = source.Configs["Startup"];
            return startup == null ? string.Empty : startup.GetString("core_connection_string", string.Empty);
        }

        /// <summary>The setting the string in use came from, for a message to the operator.</summary>
        public static string ConnectionStringSetting(IConfigSource source)
        {
            return string.IsNullOrEmpty(Get(source, "NativeProviderConnString", null)) ? CoreConnectionStringKey : ConnectionStringKey;
        }

        public static bool RunsFlexiGroups(IConfigSource source)
        {
            return Enabled(source) && Module(source) == FlexiGroups;
        }

        public const int DefaultInviteTtlDays = 90;

        /// <summary>Ten years. A longer life is not a usable setting: the database's date arithmetic is NULL beyond its range, and NULL compares as neither old nor new.</summary>
        public const int MaximumDays = 3650;

        /// <summary>How long an invitation to join a group is good for, in days (default 90, the offline queue's); 0 keeps it for ever. Not a number, or below 0: the default.</summary>
        public static int InviteTtlDays(IConfigSource source)
        {
            return Days(source, "InviteTtlDays", DefaultInviteTtlDays);
        }

        /// <summary>
        /// The life of a group notice when a grid sets none: 14 days, the number the viewer's own notices dialog tells every resident ("Notices are kept for
        /// 14 days"). Before 10.0 notices were kept for ever by default.
        /// </summary>
        public const int DefaultNoticeTtlDays = 14;

        /// <summary>
        /// How long a group notice is kept and shown, in days (default 14); 0 keeps it for ever. Not a number, or below 0: the default. A number past
        /// the longest usable life is that life, not the default: this is the one limit whose default deletes, and a long life is the operator saying keep.
        /// </summary>
        public static int NoticeTtlDays(IConfigSource source)
        {
            return Days(source, "NoticeTtlDays", DefaultNoticeTtlDays, true);
        }

        /// <summary>True when the configuration sets a notice life itself (the start-up log says which life is in force and why).</summary>
        public static bool NoticeTtlDaysIsSet(IConfigSource source)
        {
            return Get(source, "NoticeTtlDays", null) != null;
        }

        private static int Days(IConfigSource source, string key, int fallback, bool clampHigh = false)
        {
            string text = Get(source, key, null);
            long days;
            if (text == null || !long.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out days) || days < 0)
                return fallback;
            if (days > MaximumDays)
                return clampHigh ? MaximumDays : fallback;
            return (int)days;
        }

        private static string Get(IConfigSource source, string key, string fallback)
        {
            IConfig groups = source.Configs["Groups"];
            string value = groups == null ? null : groups.GetString(key, null);
            return string.IsNullOrEmpty(value) ? fallback : value;
        }
    }
}
