// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// The statement that writes a row a whole row at a time: every column named, in the insert list and in the update list, the key columns
    /// only in the first (handoff brief 123 item G4, ADR 0047).
    /// <code>INSERT INTO t (c1, c2, ...) VALUES (?c1, ?c2, ...) ON DUPLICATE KEY UPDATE c2 = VALUES(c2), ...</code>
    /// Two things a <c>REPLACE INTO</c> does are not wanted. It deletes the row and inserts a new one, so a column the statement does not name
    /// goes back to its default, which includes a column a later minor adds (ADR 0047 point 2: a table written by a <c>REPLACE</c> cannot gain a
    /// column); and a statement with no column list fails as soon as the table gains one. The upsert changes the columns it names and nothing else
    /// of an existing row, and a new row is the same row the <c>REPLACE</c> inserted.
    /// </summary>
    public static class NamedColumnUpsert
    {
        /// <summary>One row, each column's value the parameter of the same name (<c>?Column</c>).</summary>
        public static string Build(string table, IReadOnlyList<string> columns, IReadOnlyCollection<string> keys)
        {
            return Build(table, columns, columns.Select(c => "?" + c).ToArray(), keys);
        }

        /// <summary>One row: <paramref name="values"/> are the value expressions of <paramref name="columns"/>, in the same order.</summary>
        public static string Build(string table, IReadOnlyList<string> columns, IReadOnlyList<string> values, IReadOnlyCollection<string> keys)
        {
            return BuildRows(table, columns, new[] { values }, keys);
        }

        /// <summary>Several rows in one statement: each of <paramref name="rows"/> holds the value expressions of <paramref name="columns"/>, in the same order.</summary>
        public static string BuildRows(string table, IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyCollection<string> keys)
        {
            if (string.IsNullOrWhiteSpace(table))
                throw new ArgumentException("The table has no name.", nameof(table));
            if (columns == null || columns.Count == 0)
                throw new ArgumentException("The statement names no column.", nameof(columns));
            if (rows == null || rows.Count == 0)
                throw new ArgumentException("The statement has no row.", nameof(rows));
            foreach (IReadOnlyList<string> row in rows)
            {
                if (row == null || row.Count != columns.Count)
                    throw new ArgumentException("A row does not have a value for each of the " + columns.Count + " columns.", nameof(rows));
            }
            if (keys == null || keys.Count == 0)
                throw new ArgumentException("The statement names no key column.", nameof(keys));
            foreach (string key in keys)
            {
                if (!columns.Contains(key, StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException("The key column " + key + " is not among the columns written.", nameof(keys));
            }
            if (columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
                throw new ArgumentException("A column is named twice.", nameof(columns));

            string[] updated = columns.Where(c => !keys.Contains(c, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (updated.Length == 0)
                throw new ArgumentException("Every column is a key: the statement would change nothing of an existing row.", nameof(columns));

            return "INSERT INTO " + table + " (" + string.Join(", ", columns) + ") VALUES "
                + string.Join(", ", rows.Select(r => "(" + string.Join(", ", r) + ")"))
                + " ON DUPLICATE KEY UPDATE " + string.Join(", ", updated.Select(c => c + " = VALUES(" + c + ")"));
        }
    }
}
