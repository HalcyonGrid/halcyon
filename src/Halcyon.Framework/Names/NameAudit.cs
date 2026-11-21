using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;

namespace Halcyon.Framework.Names
{
    /// <summary>One page of the backfill: how many names were looked at, how many keys were written, and where the next page starts (null: that was the last).</summary>
    public sealed record BackfillPage(int Scanned, int Written, string Next);

    /// <summary>An existing name that conflicts: <see cref="Kind"/> is <c>lookalike</c> (another owner of the set holds one of its keys: <see cref="OtherIds"/>) or <c>reserved</c> (it matches a pattern).</summary>
    public sealed record NameConflict(string Id, string Name, string Kind, IReadOnlyList<string> OtherIds);

    /// <summary>One page of the conflict report. <see cref="Unrecorded"/> counts the names of the page that have no key recorded at all: the table is not filled yet (run the backfill).</summary>
    public sealed record ConflictPage(IReadOnlyList<NameConflict> Items, int Scanned, int Unrecorded, string Next);

    /// <summary>One page of the search for display names that look like a name.</summary>
    public sealed record LookalikePage(IReadOnlyList<NamedId> Matches, int Scanned, string Next);

    /// <summary>
    /// The operator's tools over names that exist already (handoff brief 62, part B items 5 and 6): <see cref="Backfill"/> records the skeleton keys of the accounts and the groups there are,
    /// <see cref="Conflicts"/> lists the existing names that look like another of their set or match a reserved pattern, and <see cref="DisplayNameLookalikes"/> finds the display names that look like a given name.
    /// <b>No name is ever changed</b>: a backfill writes only the table of keys, with <c>INSERT IGNORE</c> (the first holder of a key keeps it), and the others are reports. Every call is one bounded page
    /// (at most <see cref="PageLimit"/> names, so at most that many indexed lookups) and returns the cursor of the next, so no call scans a table; they read, whatever <c>[NamePolicy] Confusables</c> is.
    /// </summary>
    public sealed class NameAudit
    {
        /// <summary>The most names one call looks at.</summary>
        public const int PageLimit = 200;

        private readonly MySQLNameStore m_store;
        private readonly NameGuard m_guard;

        public NameAudit(MySQLNameStore store, NameGuard guard)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            m_guard = guard ?? throw new ArgumentNullException(nameof(guard));
        }

        private static int Clamp(int limit)
        {
            return Math.Max(1, Math.Min(limit, PageLimit));
        }

        private static bool Fits(string name)
        {
            return !string.IsNullOrEmpty(name) && name.Length <= ConfusableSkeleton.MaxInputLength;
        }

        /// <summary>The names of an account or group set after a cursor, as id and the name the set compares (an account's user name).</summary>
        private IReadOnlyList<NamedId> Page(NameSet set, string after, int limit)
        {
            switch (set)
            {
                case NameSet.Account:
                    return m_store.AccountsAfter(after, limit).Select(a => new NamedId(a.Id, AccountRules.CanonicalUserName(a.FirstName, a.LastName))).ToList();
                case NameSet.Group:
                    return m_store.GroupsAfter(after, limit);
                default:
                    throw new ArgumentOutOfRangeException(nameof(set), "Accounts and groups are paged from the table; regions and estates are compared whole.");
            }
        }

        /// <summary>
        /// Records the keys of one page of the accounts or groups after <paramref name="after"/> (null: from the start). The first holder of a key keeps it; a name whose keys another already holds is
        /// left out and is what <see cref="Conflicts"/> reports. Idempotent: a second run writes nothing.
        /// </summary>
        public BackfillPage Backfill(NameSet set, string after, int limit)
        {
            limit = Clamp(limit);
            IReadOnlyList<NamedId> rows = Page(set, after, limit);
            List<KeyValuePair<string, string[]>> owners = rows.Where(r => Fits(r.Name)).Select(r => new KeyValuePair<string, string[]>(r.Id, ConfusableSkeleton.Keys(r.Name))).ToList();
            int written = m_store.Seed(set, owners);
            return new BackfillPage(rows.Count, written, rows.Count == limit ? rows[rows.Count - 1].Id : null);
        }

        /// <summary>The most pages the start-up backfill reads (200 names each: 20 million names), so a loop that never ends cannot hold the process.</summary>
        public const int MaxStartupPages = 100000;

        /// <summary>
        /// What the user server does once at start-up (handoff brief 62, part B item 6): when no key of the set is recorded at all (a database that has just had core upgrade 20), records the keys of every account or group
        /// there is, page by page. A set that has keys is left alone, so a restart does not scan the table: <c>halcyon-admin names backfill</c> records the accounts the website toolkit made since. Returns how many names
        /// were scanned and how many keys written.
        /// </summary>
        public (int Scanned, int Written) BackfillWhenEmpty(NameSet set)
        {
            if (m_store.HasKeys(set))
                return (0, 0);

            int scanned = 0;
            int written = 0;
            string after = null;
            for (int pages = 0; pages < MaxStartupPages; pages++)
            {
                BackfillPage page = Backfill(set, after, PageLimit);
                scanned += page.Scanned;
                written += page.Written;
                after = page.Next;
                if (after == null)
                    break;
            }

            return (scanned, written);
        }

        /// <summary>One page of the existing names that conflict: within the set (a name another owner's keys already cover) and with a reserved pattern. A name may be both and then appears twice.</summary>
        public ConflictPage Conflicts(NameSet set, string after, int limit)
        {
            limit = Clamp(limit);
            return set == NameSet.Region || set == NameSet.Estate ? WholeSetConflicts(set, after, limit) : TableConflicts(set, after, limit);
        }

        private ConflictPage TableConflicts(NameSet set, string after, int limit)
        {
            IReadOnlyList<NamedId> rows = Page(set, after, limit);
            List<NameConflict> items = new List<NameConflict>();
            int unrecorded = 0;
            foreach (NamedId row in rows)
            {
                if (!Fits(row.Name))
                    continue;

                IReadOnlyList<string> holders = m_store.OwnersOf(set, ConfusableSkeleton.Keys(row.Name));
                if (holders.Count == 0)
                    unrecorded++;
                string[] others = holders.Where(h => !string.Equals(h, row.Id, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (others.Length > 0)
                    items.Add(new NameConflict(row.Id, row.Name, "lookalike", others));
                if (m_guard.IsReserved(row.Name, true))
                    items.Add(new NameConflict(row.Id, row.Name, "reserved", Array.Empty<string>()));
            }

            return new ConflictPage(items, rows.Count, unrecorded, rows.Count == limit ? rows[rows.Count - 1].Id : null);
        }

        // A region or an estate set is few names: compare them whole, once per call (at most MySQLNameStore.MaxSetNames), and return the page of ids after the cursor.
        private ConflictPage WholeSetConflicts(NameSet set, string after, int limit)
        {
            IReadOnlyList<NamedId> all = set == NameSet.Region ? m_store.RegionNames() : m_store.EstateNames();
            List<NamedId> names = all.Where(n => Fits(n.Name)).Distinct().ToList();

            Dictionary<string, HashSet<string>> byKey = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (NamedId n in names)
            {
                foreach (string key in ConfusableSkeleton.Keys(n.Name))
                {
                    if (!byKey.TryGetValue(key, out HashSet<string> ids))
                        byKey[key] = ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    ids.Add(n.Id);
                }
            }

            List<string> pageIds = names.Select(n => n.Id).Distinct(StringComparer.OrdinalIgnoreCase).Where(id => after == null || string.CompareOrdinal(id, after) > 0)
                .OrderBy(id => id, StringComparer.Ordinal).Take(limit).ToList();
            HashSet<string> inPage = new HashSet<string>(pageIds, StringComparer.OrdinalIgnoreCase);

            List<NameConflict> items = new List<NameConflict>();
            foreach (NamedId n in names.Where(n => inPage.Contains(n.Id)).OrderBy(n => n.Id, StringComparer.Ordinal))
            {
                string[] others = ConfusableSkeleton.Keys(n.Name).SelectMany(k => byKey[k]).Where(id => !string.Equals(id, n.Id, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (others.Length > 0)
                    items.Add(new NameConflict(n.Id, n.Name, "lookalike", others));
                if (m_guard.IsReserved(n.Name, true))
                    items.Add(new NameConflict(n.Id, n.Name, "reserved", Array.Empty<string>()));
            }

            return new ConflictPage(items, pageIds.Count, 0, pageIds.Count == limit ? pageIds[pageIds.Count - 1] : null);
        }

        /// <summary>One page of the display names (after the account id <paramref name="after"/>) that look like <paramref name="name"/>. A read: it restricts no display name.</summary>
        /// <exception cref="ArgumentException">The name is empty or too long to take the skeleton of.</exception>
        public LookalikePage DisplayNameLookalikes(string name, string after, int limit)
        {
            if (!Fits(name))
                throw new ArgumentException("Give a name of at most " + ConfusableSkeleton.MaxInputLength + " characters.", nameof(name));

            limit = Clamp(limit);
            IReadOnlyList<NamedId> rows = m_store.DisplayNamesAfter(after, limit);
            string[] keys = ConfusableSkeleton.Keys(name);
            List<NamedId> matches = rows.Where(r => Fits(r.Name) && ConfusableSkeleton.AreAlike(keys, ConfusableSkeleton.Keys(r.Name))).ToList();
            return new LookalikePage(matches, rows.Count, rows.Count == limit ? rows[rows.Count - 1].Id : null);
        }
    }
}
