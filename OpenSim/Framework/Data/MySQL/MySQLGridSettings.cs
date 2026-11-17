using System;
using System.Collections.Generic;

namespace OpenSim.Data.MySQL
{
    /// <summary>The names of the rows of <c>gridsettings</c> (core upgrade 13).</summary>
    public static class GridSettingNames
    {
        public const string LoginLevel = "login_level";
        public const string LoginMotd = "login_motd";
    }

    /// <summary>The <c>gridsettings</c> table does not exist: the database has not had core upgrade 13 (<c>hc-database --upgrade --type core</c>).</summary>
    public sealed class GridSettingsTableMissingException : Exception
    {
        public GridSettingsTableMissingException()
            : base("The gridsettings table does not exist; run hc-database --upgrade --type core.")
        {
        }
    }

    public class MySQLGridSettings
    {
        /// <summary>For a test double.</summary>
        protected MySQLGridSettings()
        {
        }

        public MySQLGridSettings(string connect)
        {
            throw new NotImplementedException();
        }

        public virtual IReadOnlyDictionary<string, string> Get(params string[] names)
        {
            throw new NotImplementedException();
        }

        public virtual void Set(IReadOnlyDictionary<string, string> values)
        {
            throw new NotImplementedException();
        }
    }
}
