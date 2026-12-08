// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The text of a whole-row writer, taken apart for the checks of handoff brief 123 item G4: the table, the columns of its insert list and the value written to each, the columns it updates
    /// when the row exists, and the columns the table has in the schema dump the databases are made from. Compiled into the Framework and the Region tests.
    /// </summary>
    public static class WholeRowStatementText
    {
        private static readonly Regex InsertOrReplace = new Regex(
            @"^\s*(?:insert|replace)\s+into\s+`?(?<table>\w+)`?\s*\((?<columns>[^)]*)\)\s*values\s*\((?<values>.*?)\)\s*(?:on\s+duplicate\s+key\s+update\s+(?<update>.*?))?;?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex UpdatePair = new Regex(@"(?<column>\w+)\s*=\s*VALUES\(\s*(?<same>\w+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>The table a statement writes.</summary>
        public static string Table(string sql)
        {
            return Parse(sql).Groups["table"].Value;
        }

        /// <summary>The columns of the insert list with the value expression written to each, in order.</summary>
        public static List<KeyValuePair<string, string>> Written(string sql)
        {
            Match m = Parse(sql);
            string[] columns = Split(m.Groups["columns"].Value);
            string[] values = Split(m.Groups["values"].Value);
            if (columns.Length != values.Length)
                throw new InvalidOperationException("The statement has " + columns.Length + " columns and " + values.Length + " values: " + sql);
            return columns.Select((c, i) => new KeyValuePair<string, string>(c, values[i])).ToList();
        }

        /// <summary>The columns an existing row has changed, each set to the value the insert would have written to it; an update list that sets a column to anything else throws.</summary>
        public static List<string> Updated(string sql)
        {
            Match m = Parse(sql);
            if (!m.Groups["update"].Success)
                return new List<string>();
            List<string> columns = new List<string>();
            foreach (string part in Split(m.Groups["update"].Value))
            {
                Match pair = UpdatePair.Match(part);
                if (!pair.Success || !string.Equals(pair.Groups["column"].Value, pair.Groups["same"].Value, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("An update that is not column = VALUES(column): " + part);
                columns.Add(pair.Groups["column"].Value);
            }
            return columns;
        }

        private static Match Parse(string sql)
        {
            Match m = InsertOrReplace.Match(sql);
            if (!m.Success)
                throw new InvalidOperationException("Not a statement of the form INSERT INTO t (columns) VALUES (values) [ON DUPLICATE KEY UPDATE ...]: " + sql);
            return m;
        }

        private static string[] Split(string list)
        {
            return list.Split(',').Select(p => p.Trim().Trim('`')).Where(p => p.Length > 0).ToArray();
        }

        /// <summary>The columns of <paramref name="table"/> in a schema dump of the <c>database</c> folder (<c>halcyon-core-base.sql</c> or <c>halcyon-rdb-base.sql</c>).</summary>
        public static List<string> ColumnsOf(string dumpFile, string table)
        {
            string[] lines = File.ReadAllLines(Path.Combine(DatabaseFolder(), dumpFile));
            int start = Array.FindIndex(lines, l => l.StartsWith("CREATE TABLE `" + table + "` (", StringComparison.OrdinalIgnoreCase));
            if (start < 0)
                throw new InvalidOperationException("The table " + table + " is not in " + dumpFile);
            List<string> columns = new List<string>();
            for (int i = start + 1; i < lines.Length && !lines[i].StartsWith(")"); i++)
            {
                Match m = Regex.Match(lines[i], @"^\s+`(?<name>[^`]+)`\s");
                if (m.Success)
                    columns.Add(m.Groups["name"].Value);
            }
            return columns;
        }

        private static string DatabaseFolder()
        {
            string directory = AppContext.BaseDirectory;
            while (directory != null)
            {
                string candidate = Path.Combine(directory, "database", "halcyon-core-base.sql");
                if (File.Exists(candidate))
                    return Path.Combine(directory, "database");
                directory = Path.GetDirectoryName(directory);
            }
            throw new InvalidOperationException("database/halcyon-core-base.sql was not found above " + AppContext.BaseDirectory);
        }

        /// <summary>
        /// The checks every whole-row writer must pass: it names every column of its table that it is not listed as leaving out, updates exactly those but for the key, and writes each column the
        /// value the statement it replaces wrote (<paramref name="old"/>, as it was in 10.0, when there was one). Returns what differs, as text, so a test can say it all at once.
        /// </summary>
        public static List<string> Problems(string sql, string dumpFile, string table, string[] keys, string[] unwritten, string old)
        {
            List<string> problems = new List<string>();
            if (Regex.IsMatch(sql, @"\breplace\b", RegexOptions.IgnoreCase))
                problems.Add("the statement is a REPLACE");
            if (!string.Equals(Table(sql), table, StringComparison.OrdinalIgnoreCase))
                problems.Add("the statement writes " + Table(sql) + ", not " + table);

            List<KeyValuePair<string, string>> written = Written(sql);
            HashSet<string> named = new HashSet<string>(written.Select(w => w.Key), StringComparer.OrdinalIgnoreCase);
            HashSet<string> schema = new HashSet<string>(ColumnsOf(dumpFile, table), StringComparer.OrdinalIgnoreCase);
            HashSet<string> expected = new HashSet<string>(schema.Except(unwritten, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

            foreach (string column in expected.Except(named, StringComparer.OrdinalIgnoreCase))
                problems.Add("the insert list does not name " + column);
            foreach (string column in named.Except(expected, StringComparer.OrdinalIgnoreCase))
                problems.Add("the insert list names " + column + ", which " + (schema.Contains(column) ? "is listed as not written" : "the table does not have"));
            if (written.Count != named.Count)
                problems.Add("a column is named twice");

            List<string> updated = Updated(sql);
            foreach (string column in named.Except(keys, StringComparer.OrdinalIgnoreCase).Except(updated, StringComparer.OrdinalIgnoreCase))
                problems.Add("the update list does not set " + column);
            foreach (string column in updated.Except(named.Except(keys, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase))
                problems.Add("the update list sets " + column + ", which is a key or is not written");
            foreach (string key in keys)
            {
                if (!named.Contains(key))
                    problems.Add("the key " + key + " is not in the insert list");
            }

            if (old != null)
            {
                Dictionary<string, string> before = Written(old).ToDictionary(w => w.Key, w => w.Value, StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, string> w in written)
                {
                    if (!before.TryGetValue(w.Key, out string was))
                        problems.Add("the old statement did not write " + w.Key);
                    else if (!string.Equals(was, w.Value, StringComparison.OrdinalIgnoreCase))
                        problems.Add(w.Key + " was written " + was + " and is written " + w.Value);
                }
                foreach (string column in before.Keys.Except(named, StringComparer.OrdinalIgnoreCase))
                    problems.Add("the old statement wrote " + column + " and this one does not");
            }

            return problems;
        }
    }
}
