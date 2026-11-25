using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MySqlConnector;

namespace Halcyon.Database
{
    /// <summary>
    /// Tables of the base schema that a database holds under a name that differs only in letter case. A dump made on a Windows server carries lower-case
    /// table names (<c>loginhistory</c>); a Linux server whose <c>lower_case_table_names</c> is 0 (its default) compares table names case-sensitively, so
    /// to it those are other tables than the <c>LoginHistory</c> the scripts name. The detection is a function of two lists of names; the tool only reports
    /// and prints the statement that fixes it, it never renames anything (docs/database.md, "Table names and letter case").
    /// </summary>
    public static class TableNameCase
    {
        /// <summary>A table found under <see cref="Found"/> that the base schema spells <see cref="Expected"/>.</summary>
        public sealed class CaseTwin
        {
            public string Found { get; }
            public string Expected { get; }

            public CaseTwin(string found, string expected)
            {
                Found = found;
                Expected = expected;
            }
        }

        private static readonly Regex CreateTable = new Regex("^CREATE TABLE (?:IF NOT EXISTS )?`([^`]+)`", RegexOptions.Multiline | RegexOptions.Compiled);

        /// <summary>The names of the tables a schema dump creates, in the dump's spelling.</summary>
        public static IReadOnlyList<string> BaseSchemaTables(SchemaKind kind)
        {
            return CreateTable.Matches(Schemas.Read(kind)).Select(m => m.Groups[1].Value).ToList();
        }

        /// <summary>
        /// Every expected table that is absent under its exact name and present under a name that differs only in letter case (one entry for each such name;
        /// a table present under its exact name is never reported, whatever else is there, and a table absent under every spelling is not this problem).
        /// The letters are compared ordinally, never by culture.
        /// </summary>
        public static IReadOnlyList<CaseTwin> Find(IEnumerable<string> expected, IEnumerable<string> actual)
        {
            HashSet<string> exact = new HashSet<string>(actual, StringComparer.Ordinal);
            List<CaseTwin> twins = new List<CaseTwin>();

            foreach (string name in expected.Distinct(StringComparer.Ordinal))
            {
                if (exact.Contains(name))
                    continue;

                foreach (string found in exact.Where(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a, StringComparer.Ordinal))
                    twins.Add(new CaseTwin(found, name));
            }

            return twins;
        }

        /// <summary>
        /// One <c>RENAME TABLE</c> statement for all the twins, qualified by the schema so that it is valid wherever it is pasted. Two spellings of one table cannot both
        /// become its name, so the statement renames one of them (the first in ordinal order) and leaves the other alone.
        /// </summary>
        public static string RenameStatement(string schema, IEnumerable<CaseTwin> twins)
        {
            IEnumerable<string> pairs = twins
                .GroupBy(t => t.Expected, StringComparer.Ordinal)
                .Select(g => g.OrderBy(t => t.Found, StringComparer.Ordinal).First())
                .Select(t => SchemaInstaller.Quote(schema) + "." + SchemaInstaller.Quote(t.Found) + " TO " + SchemaInstaller.Quote(schema) + "." + SchemaInstaller.Quote(t.Expected));

            return "RENAME TABLE " + string.Join(", ", pairs) + ";";
        }

        /// <summary>What the operator reads when the check stops the upgrade before any script has run.</summary>
        public static string Message(string schema, IReadOnlyList<CaseTwin> twins, int lowerCaseTableNames)
        {
            string nl = "\n";
            return "The database '" + schema + "' holds " + (twins.Count == 1 ? "a table" : twins.Count + " tables") + " of the base schema under a name that differs from the base schema's only in letter case:" + nl
                + string.Concat(twins.Select(t => "    found '" + t.Found + "', expected '" + t.Expected + "'" + nl))
                + "This server compares table names case-sensitively when lower_case_table_names is 0, and its value is " + lowerCaseTableNames + ": it treats each of these as another table than the one the upgrade scripts name, "
                + "so the upgrade would stop at the first script that names one. A dump made on a Windows server, which keeps table names in lower case, is the usual cause." + nl
                + "Nothing was changed, and hc-database does not rename tables. After a backup, rename them yourself with this one statement, then run the upgrade again:" + nl
                + "    " + RenameStatement(schema, twins) + nl
                + "The other way out is a server whose data directory was initialised with lower_case_table_names=1, which cannot be changed on an existing server (docs/database.md, Table names and letter case).";
        }

        /// <summary>
        /// Reads the schema's table names and, on a server that compares them case-sensitively, returns the message of <see cref="Message"/> when a table of the base schema of
        /// one of the kinds is only present under another letter case; null when there is nothing to say. Reads only: it changes nothing. A server that compares names
        /// case-insensitively (<c>lower_case_table_names</c> 1 or 2) finds the base schema's names whatever the case, so the check does not apply to it.
        /// </summary>
        public static string Check(MySqlConnection connection, string schema, IEnumerable<SchemaKind> kinds)
        {
            int setting = LowerCaseTableNames(connection);
            if (setting != 0)
                return null;

            IReadOnlyList<string> actual = TableNames(connection, schema);
            IEnumerable<string> expected = kinds.SelectMany(BaseSchemaTables);
            IReadOnlyList<CaseTwin> twins = Find(expected, actual);

            return twins.Count == 0 ? null : Message(schema, twins, setting);
        }

        /// <summary>The server's <c>lower_case_table_names</c>.</summary>
        public static int LowerCaseTableNames(MySqlConnection connection)
        {
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT @@lower_case_table_names";
                return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>The tables and views of the schema, as the server stores their names.</summary>
        public static IReadOnlyList<string> TableNames(MySqlConnection connection, string schema)
        {
            List<string> names = new List<string>();
            using (MySqlCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT table_name FROM information_schema.tables WHERE table_schema = @schema";
                command.Parameters.AddWithValue("@schema", schema);
                using (MySqlDataReader reader = command.ExecuteReader())
                {
                    while (reader.Read())
                        names.Add(reader.GetString(0));
                }
            }
            return names;
        }
    }
}
