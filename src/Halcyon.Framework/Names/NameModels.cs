using System;

namespace Halcyon.Framework.Names
{
    /// <summary>
    /// The sets of names that are unique (handoff brief 62, part B item 4): each is unique <b>by skeleton within its own set</b>, so a group may share a skeleton with a region and an estate with an account.
    /// The numbers are stored (<c>name_skeletons.name_set</c>): never renumber.
    /// </summary>
    public enum NameSet : byte
    {
        /// <summary>An account's name: the user name, <c>first.last</c>, or <c>first</c> for a single-name account. Skeletons are kept in <c>name_skeletons</c>.</summary>
        Account = 1,

        /// <summary>A group's name. Skeletons are kept in <c>name_skeletons</c>.</summary>
        Group = 2,

        /// <summary>A region's name: few enough to compare in memory against the region definitions and the grid server's regions.</summary>
        Region = 3,

        /// <summary>An estate's name: compared in memory against the estates.</summary>
        Estate = 4,
    }

    /// <summary>What the policy found about a name that is about to be chosen.</summary>
    public enum NameVerdict
    {
        /// <summary>Nothing against it (or the policy is off).</summary>
        Allowed,

        /// <summary>Its skeleton is another name's in the same set (or it is too long to take the skeleton of).</summary>
        Lookalike,

        /// <summary>It matches a reserved name pattern.</summary>
        Reserved,
    }

    /// <summary><c>[NamePolicy] Confusables</c>: what a name that looks like another, or matches a reserved pattern, does.</summary>
    public enum ConfusablesMode
    {
        /// <summary>No check, nothing recorded.</summary>
        Off,

        /// <summary>The name is allowed and a line in the log says it was a look-alike or reserved; skeletons are recorded.</summary>
        Warn,

        /// <summary>The name is refused (the default).</summary>
        Refuse,
    }

    /// <summary>A reserved name pattern as stored.</summary>
    public sealed record StoredPattern(long Id, string Pattern, long CreatedUnix, string CreatedBy);

    /// <summary>What <see cref="Halcyon.Data.MySQL.MySQLNameStore.AddPattern"/> did.</summary>
    public enum AddPatternOutcome
    {
        Added,
        Duplicate,
        ListFull,
    }

    /// <summary>One name of a set with the id it belongs to (an account's id, a group's, a region's, an estate's).</summary>
    public sealed record NamedId(string Id, string Name);
}
