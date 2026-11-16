using Halcyon.Configuration;

namespace OpenSim.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// What the [Groups] section says, read in one place for the groups module, group chat and the stub groups module, so
    /// the three agree on which of them runs (brief 38). This is the seam the tests are written against: it still reads the
    /// section as the modules always did (no section, groups off), which the next commit replaces.
    /// </summary>
    internal static class GroupsSettings
    {
        public static bool Enabled(IConfigSource source)
        {
            IConfig groups = source.Configs["Groups"];
            return groups != null && groups.GetBoolean("Enabled", false);
        }

        public static string Module(IConfigSource source)
        {
            IConfig groups = source.Configs["Groups"];
            return groups == null ? "Default" : groups.GetString("Module", "Default");
        }

        public static string Provider(IConfigSource source)
        {
            IConfig groups = source.Configs["Groups"];
            return groups == null ? null : groups.GetString("Provider");
        }

        public static string NativeDbType(IConfigSource source)
        {
            IConfig groups = source.Configs["Groups"];
            return groups == null ? null : groups.GetString("NativeProviderDBType");
        }

        public static string NativeConnectionString(IConfigSource source)
        {
            IConfig groups = source.Configs["Groups"];
            return groups == null ? null : groups.GetString("NativeProviderConnString");
        }

        public static string ConnectionStringSetting(IConfigSource source)
        {
            return "[Groups] NativeProviderConnString";
        }
    }
}
