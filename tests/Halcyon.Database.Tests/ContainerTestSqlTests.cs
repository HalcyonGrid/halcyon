using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// The SQL the container tests send to the grid's MySQL names tables and columns that exist in the schema scripts (handoff brief 107, stage 2c: a query for a <c>PCode</c> column of <c>prims</c>, which is a column of
    /// <c>primshapes</c>, failed only when the grid was run). A container test needs Docker and minutes; this needs the schema scripts in the tree. It reads every string literal of a line that starts a SELECT or an UPDATE in
    /// <c>tests/Halcyon.ContainerTests</c> (the pieces of one line joined where a value is put in), takes the tables after FROM, JOIN and UPDATE, and requires every other word that is not an SQL keyword, a function or a string to be a
    /// column of one of those tables in the core database (<c>database/halcyon-core-base.sql</c> and its upgrades) or the region database (<c>halcyon-rdb-base.sql</c> and its upgrades).
    /// </summary>
    [TestFixture]
    public class ContainerTestSqlTests
    {
        private static readonly string[] Keywords =
        {
            "SELECT", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "LIKE", "IS", "NULL", "COUNT", "DISTINCT", "ORDER", "BY", "SET", "UPDATE", "HEX", "AS", "LIMIT", "DESC", "ASC", "GROUP", "ON", "JOIN", "LEFT", "INNER", "BETWEEN", "TRUE", "FALSE",
        };

        private static string Root()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            return directory.FullName;
        }

        // The tables of a database and their columns: the base dump's CREATE TABLE blocks, the upgrades' CREATE TABLE blocks, and their ALTER TABLE ... ADD COLUMN.
        private static Dictionary<string, HashSet<string>> Schema(string root, string baseFile, string upgrades)
        {
            Dictionary<string, HashSet<string>> tables = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            List<string> files = new List<string> { Path.Combine(root, "database", baseFile) };
            files.AddRange(Directory.GetFiles(Path.Combine(root, "database", "upgrades", upgrades), "*.sql").OrderBy(f => f, StringComparer.Ordinal));
            foreach (string file in files)
            {
                string text = File.ReadAllText(file);
                foreach (Match block in Regex.Matches(text, @"CREATE TABLE (?:IF NOT EXISTS )?`(\w+)` \((.*?)\n\)", RegexOptions.Singleline))
                {
                    if (!tables.TryGetValue(block.Groups[1].Value, out HashSet<string> columns))
                        tables[block.Groups[1].Value] = columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (Match column in Regex.Matches(block.Groups[2].Value, @"^\s+`(\w+)`", RegexOptions.Multiline))
                        columns.Add(column.Groups[1].Value);
                }
                foreach (Match add in Regex.Matches(text, @"ALTER TABLE `(\w+)` ADD COLUMN `(\w+)`"))
                    if (tables.TryGetValue(add.Groups[1].Value, out HashSet<string> columns))
                        columns.Add(add.Groups[2].Value);
            }
            return tables;
        }

        /// <summary>What is wrong with one statement: a table or a column no schema has. Empty when it is fine.</summary>
        internal static List<string> Problems(string sql, IReadOnlyList<Dictionary<string, HashSet<string>>> schemas)
        {
            List<string> problems = new List<string>();
            string bare = Regex.Replace(sql, @"'[^']*'", " ");
            // A table of a system schema (information_schema.processlist) is not the grid's.
            bare = Regex.Replace(bare, @"\b(?:information_schema|performance_schema|mysql)\.\w+", " ");
            MatchCollection tableMatches = Regex.Matches(bare, @"\b(?:FROM|JOIN|UPDATE)\s+(\w+)(?:\s+(?:AS\s+)?(?!(?:WHERE|JOIN|ON|SET|LEFT|INNER|ORDER|GROUP|LIMIT)\b)(\w+))?", RegexOptions.IgnoreCase);
            List<string> names = tableMatches.Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            List<string> aliases = tableMatches.Where(m => m.Groups[2].Success).Select(m => m.Groups[2].Value).ToList();
            HashSet<string> columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string table in names)
            {
                Dictionary<string, HashSet<string>> schema = schemas.FirstOrDefault(s => s.ContainsKey(table));
                if (schema == null)
                    problems.Add("no table " + table);
                else
                    columns.UnionWith(schema[table]);
            }

            foreach (Match word in Regex.Matches(bare, @"[A-Za-z_][A-Za-z0-9_]*(?!\w)(?!\s*\()"))
            {
                string w = word.Value;
                if (Keywords.Contains(w, StringComparer.OrdinalIgnoreCase) || names.Contains(w, StringComparer.OrdinalIgnoreCase) || aliases.Contains(w, StringComparer.OrdinalIgnoreCase) || columns.Contains(w))
                    continue;
                // A function (HEX(...), COUNT(*)) is followed by a parenthesis; the pattern leaves it out, but a word glued to one by backtracking is caught here.
                if (bare.Substring(word.Index + w.Length).TrimStart().StartsWith("(", StringComparison.Ordinal))
                    continue;
                problems.Add("no column " + w + " in " + string.Join(", ", names));
            }
            return problems.Distinct().ToList();
        }

        // The statement is its first piece and the pieces that continue it: after a value put in a quoted string (an odd number of quotes so far), or one that starts with a quote, a parenthesis, a comma or a space.
        // A piece that starts with anything else is a message of the assertion, not SQL.
        internal static string Statement(IReadOnlyList<string> pieces)
        {
            string sql = pieces[0];
            for (int i = 1; i < pieces.Count; i++)
            {
                bool insideQuote = sql.Count(c => c == '\'') % 2 == 1;
                bool continues = pieces[i].Length > 0 && ("'),".Contains(pieces[i][0]) || Regex.IsMatch(pieces[i], @"^\s+(AND|OR|ORDER|LIMIT|GROUP|ON|WHERE|AS)\b"));
                if (!insideQuote && !continues)
                    break;
                sql += "?" + pieces[i];
            }
            return sql;
        }

        [Test]
        public void TheCheckerFindsAColumnOfTheWrongTable()
        {
            string root = Root();
            Dictionary<string, HashSet<string>>[] schemas = { Schema(root, "halcyon-rdb-base.sql", "rdb"), Schema(root, "halcyon-core-base.sql", "core") };

            Assert.That(Problems("SELECT COUNT(*) FROM prims WHERE RegionUUID = '?' AND PCode IN (255, 111, 95)", schemas), Is.EqualTo(new[] { "no column PCode in prims" }), "PCode is a column of primshapes");
            Assert.That(Problems("SELECT COUNT(*) FROM primshapes WHERE PCode IN (255, 111, 95) AND UUID IN (SELECT UUID FROM prims WHERE RegionUUID = '?')", schemas), Is.Empty);
            Assert.That(Problems("SELECT nothing FROM nowhere", schemas), Is.Not.Empty);
            Assert.That(Problems("SELECT script_overrides FROM region_environment WHERE region_id = '?'", schemas), Is.Empty, "a column an upgrade added");
        }

        [Test]
        public void EverySelectAndUpdateOfTheContainerTestsNamesTablesAndColumnsTheSchemaHas()
        {
            string root = Root();
            Dictionary<string, HashSet<string>>[] schemas = { Schema(root, "halcyon-rdb-base.sql", "rdb"), Schema(root, "halcyon-core-base.sql", "core") };

            List<string> failures = new List<string>();
            int checkedStatements = 0;
            foreach (string file in Directory.GetFiles(Path.Combine(root, "tests", "Halcyon.ContainerTests"), "*.cs"))
            {
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    List<string> literals = Regex.Matches(lines[i], "\"((?:[^\"\\\\]|\\\\.)*)\"").Select(m => m.Groups[1].Value).ToList();
                    string first = literals.FirstOrDefault(l => Regex.IsMatch(l, @"^(SELECT|UPDATE) "));
                    if (first == null || literals.TakeWhile(l => l != first).Any(l => l == "information_schema"))
                        continue;   // a statement for MySQL's own schema, not the grid's
                    // The pieces of the statement: from the one that starts it to the end of the line, joined where a value is put in.
                    string sql = Statement(literals.SkipWhile(l => l != first).ToList());
                    checkedStatements++;
                    foreach (string problem in Problems(sql, schemas))
                        failures.Add(Path.GetFileName(file) + ":" + (i + 1) + ": " + problem + "   [" + sql.Substring(0, Math.Min(sql.Length, 110)) + "]");
                }
            }

            Assert.That(checkedStatements, Is.GreaterThan(20), "the scan found the container tests' statements");
            Assert.That(failures, Is.Empty);
        }
    }
}
