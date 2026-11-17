namespace Halcyon.Database
{
    /// <summary>The type of operation to be performed.</summary>
    public enum DatabaseOperation
    {
        /// <summary>No operation. The user didn't select an option.</summary>
        None,

        /// <summary>Database initialization.</summary>
        Init,

        /// <summary>Bring a database made by an older version up to date.</summary>
        Upgrade,

        /// <summary>Show or change which scopes an account holds for the admin API (<c>--access-*</c>, ADR 0036), directly in the core database.</summary>
        Access,
    }
}
