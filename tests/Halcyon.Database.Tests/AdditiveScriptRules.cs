using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Halcyon.Database.Tests
{
    /// <summary>Why a statement of an upgrade script is not one a minor may run on a live grid.</summary>
    public enum ViolationKind
    {
        /// <summary>It drops, renames, retypes, rebuilds, deletes or updates something that exists, or adds a unique key, a foreign key or a trigger: a major's, run with the grid stopped.</summary>
        ChangesExisting,

        /// <summary>It is none of the allowed forms (including a form nobody thought of, and DDL built with CONCAT).</summary>
        NotAllowed,

        /// <summary>The first-line marker of a major's script names a major this build is not, or one that is not above the newest in majors.toml.</summary>
        BadMarker,
    }

    public sealed class Violation
    {
        public Violation(ViolationKind kind, string statement, string reason)
        {
            Kind = kind;
            Statement = statement;
            Reason = reason;
        }

        public ViolationKind Kind { get; }
        public string Statement { get; }
        public string Reason { get; }

        public override string ToString()
        {
            string shown = Statement.Length > 160 ? Statement.Substring(0, 160) + "..." : Statement;
            return Kind + ": " + Reason + " [" + shown + "]";
        }
    }

    /// <summary>
    /// What a script is checked against: the tables and views that exist before it (the base dumps and the earlier scripts), so that a "new" table or view is
    /// new, the product major of the build and the newest major <c>database/upgrades/majors.toml</c> records.
    /// </summary>
    public sealed class ScriptContext
    {
        public ISet<string> ExistingTables { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public ISet<string> ExistingViews { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int ProductMajor { get; init; }
        public int NewestRecordedMajor { get; init; }
    }

    /// <summary>
    /// The rule of ADR 0047 point 2 as a list of what a minor's upgrade script may do (not of what it may not, so a form nobody thought of fails): create a new
    /// table, add a column that is nullable or defaulted with ALGORITHM=INSTANT stated, add a non-unique index with ALGORITHM=INPLACE, LOCK=NONE, create a view no
    /// earlier script created, insert rows with INSERT IGNORE; each guarded by an information_schema lookup and a <c>SET @halcyon_sql := IF(..., '&lt;statement&gt;', 'DO 0')</c>
    /// as every script is written. A second pass names the specific reason when the statement changes something that exists (MODIFY, DROP, a primary key, DELETE ...), because
    /// "not allowed" does not tell an author what to do instead. A script of the next major says so on its first line and is exempt (<see cref="CheckMarker"/>).
    /// </summary>
    public static class AdditiveScriptRules
    {
        public const string Adr = "ADR 0047";

        private static readonly Regex MarkerLine = new Regex(@"^-- halcyon-upgrade: major (\d+)\s*$", RegexOptions.Compiled);

        // What each of these does to a table that exists, anywhere in a script (as a word, so a column named "changed_at" is not "CHANGE").
        private static readonly (Regex Pattern, string Reason)[] ChangesExisting =
        {
            (new Regex(@"\bMODIFY\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "MODIFY changes the type, length, character set, collation, nullability or default of a column that exists"),
            (new Regex(@"\bCHANGE\s+(COLUMN\b|`)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "CHANGE COLUMN renames or retypes a column that exists"),
            (new Regex(@"\bDROP\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "DROP removes something that exists"),
            (new Regex(@"\bRENAME\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "RENAME renames something that exists"),
            (new Regex(@"\bDELETE\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "DELETE removes rows that exist (a backfill or a cleanup is done by the code)"),
            (new Regex(@"\bTRUNCATE\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "TRUNCATE removes rows that exist"),
            (new Regex(@"\bREPLACE\s+INTO\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "REPLACE INTO overwrites rows that exist"),
            (new Regex(@"\bUPDATE\s+`?\w+`?\s+SET\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "UPDATE changes rows that exist (a backfill is done by the code)"),
            (new Regex(@"\bADD\s+PRIMARY\s+KEY\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "ADD PRIMARY KEY rebuilds the table"),
            (new Regex(@"\bADD\s+(UNIQUE|FOREIGN|CONSTRAINT|FULLTEXT|SPATIAL)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "a unique key, a foreign key, a constraint or a full-text or spatial index on a table that exists would make an older writer's statement fail"),
            (new Regex(@"\b(ROW_FORMAT|CONVERT\s+TO|OPTIMIZE|FORCE)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "ROW_FORMAT, CONVERT TO, OPTIMIZE and FORCE rebuild the table"),
            (new Regex(@"\bALTER\s+TABLE\b[^;]*\bENGINE\s*=", RegexOptions.IgnoreCase | RegexOptions.Compiled), "ENGINE= rebuilds the table"),
            (new Regex(@"\bCREATE\s+(DEFINER\s*=\s*\S+\s+)?TRIGGER\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "a trigger on a table that exists would change what an older writer's statement does"),
            (new Regex(@"\bAFTER\s+`|\bFIRST\s*(,|'|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled), "AFTER and FIRST put a column in the middle of the table: a reader by position (the website toolkit's page) moves"),
        };

        private static readonly Regex Concat = new Regex(@"\bCONCAT(_WS)?\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Insert = new Regex(@"^INSERT IGNORE INTO `?\w+`?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Lookup = new Regex(@"^SET @halcyon_(?!sql\b)\w+ := \(SELECT .+ FROM information_schema\.\w+ WHERE .+\)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Choose = new Regex(@"^SET @halcyon_sql := IF\((.*)\)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CreateTable = new Regex(@"^CREATE TABLE IF NOT EXISTS `?(\w+)`?\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex CreateView = new Regex(@"^CREATE (OR REPLACE )?(ALGORITHM\s*=\s*\w+ )?(DEFINER\s*=\s*\S+ )?(SQL SECURITY (DEFINER|INVOKER) )?VIEW `?(\w+)`? AS\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex AlterTable = new Regex(@"^ALTER TABLE `\w+` (.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex AddColumn = new Regex(@"^ADD COLUMN `\w+` (.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex AddIndex = new Regex(@"^ADD (KEY|INDEX) `?\w+`? \(.*\)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Every <c>CREATE TABLE</c> name in a SQL text (a dump or a script).</summary>
        public static IEnumerable<string> TablesCreatedBy(string sql)
        {
            return Regex.Matches(sql, @"CREATE\s+TABLE\s+(IF\s+NOT\s+EXISTS\s+)?`(\w+)`", RegexOptions.IgnoreCase).Select(m => m.Groups[2].Value);
        }

        /// <summary>Every view name a SQL text creates.</summary>
        public static IEnumerable<string> ViewsCreatedBy(string sql)
        {
            return Regex.Matches(sql, @"CREATE\s+(OR\s+REPLACE\s+)?(ALGORITHM\s*=\s*\w+\s+)?(DEFINER\s*=\s*\S+\s+)?(SQL\s+SECURITY\s+\w+\s+)?VIEW\s+`?(\w+)`?", RegexOptions.IgnoreCase).Select(m => m.Groups[5].Value);
        }

        /// <summary>
        /// The first-line marker of a major's script: the major it names, or null when the first line is not a marker. <paramref name="sql"/> is the whole file.
        /// </summary>
        public static int? MarkerOf(string sql)
        {
            string first = sql.TrimStart('﻿').Split('\n')[0].TrimEnd('\r');
            Match match = MarkerLine.Match(first);
            return match.Success ? int.Parse(match.Groups[1].Value) : null;
        }

        /// <summary>
        /// A marker is accepted only when its major is the product major of this build and is above the newest major in majors.toml: a destructive script cannot land in 10.x by being
        /// marked (10 is not above 10's line; 11 is not the product major), and in 11.0's preparation the marked scripts run with the grid stopped.
        /// </summary>
        public static Violation CheckMarker(int marked, ScriptContext context)
        {
            if (marked != context.ProductMajor)
                return new Violation(ViolationKind.BadMarker, "-- halcyon-upgrade: major " + marked, "the marker names major " + marked + ", and this build is major " + context.ProductMajor + ": a script of another major cannot be marked into this one (" + Adr + " point 2)");
            if (marked <= context.NewestRecordedMajor)
                return new Violation(ViolationKind.BadMarker, "-- halcyon-upgrade: major " + marked, "the marker names major " + marked + ", which is not above the newest major in majors.toml (" + context.NewestRecordedMajor + "): that major's line is fixed at its freeze (" + Adr + " point 2)");
            return null;
        }

        /// <summary>
        /// The violations of a script (its whole text, comments included). A script with a valid marker is a major's and has none; a script with a bad marker has the marker's violation
        /// and is then checked like any other.
        /// </summary>
        public static List<Violation> Check(string sql, ScriptContext context)
        {
            List<Violation> violations = new List<Violation>();

            int? marker = MarkerOf(sql);
            if (marker.HasValue)
            {
                Violation bad = CheckMarker(marker.Value, context);
                if (bad == null)
                    return violations;
                violations.Add(bad);
            }

            List<string> statements = SqlScript.Split(sql).Select(Normalize).ToList();

            // The specific reasons first: what a statement changes that exists.
            foreach (string statement in statements)
            {
                if (Insert.IsMatch(statement))
                    continue; // seed rows: their text is data, not DDL

                foreach ((Regex pattern, string reason) in ChangesExisting)
                {
                    if (pattern.IsMatch(statement))
                        violations.Add(new Violation(ViolationKind.ChangesExisting, statement, reason + " (" + Adr + " point 2: a major's, run with the grid stopped)"));
                }
            }

            // Then the list of what is allowed: anything else fails, named or not.
            foreach (string statement in statements)
            {
                string notAllowed = NotAllowed(statement, context);
                if (notAllowed != null)
                    violations.Add(new Violation(ViolationKind.NotAllowed, statement, notAllowed + " (" + Adr + " point 2)"));
            }

            return violations;
        }

        private static string Normalize(string statement)
        {
            return Regex.Replace(statement.Trim(), @"\s+", " ");
        }

        /// <summary>Why a statement is none of the allowed forms, or null when it is one.</summary>
        private static string NotAllowed(string statement, ScriptContext context)
        {
            if (statement.StartsWith("SET @halcyon_", StringComparison.OrdinalIgnoreCase) && Concat.IsMatch(statement))
                return "DDL is not built with CONCAT: write the whole statement as a string literal (a column's own type restated that way is a MODIFY, which is a major's)";

            if (Regex.IsMatch(statement, @"^PREPARE halcyon_stmt FROM @halcyon_sql$", RegexOptions.IgnoreCase)
                || Regex.IsMatch(statement, @"^EXECUTE halcyon_stmt$", RegexOptions.IgnoreCase)
                || Regex.IsMatch(statement, @"^DEALLOCATE PREPARE halcyon_stmt$", RegexOptions.IgnoreCase))
                return null;

            if (Lookup.IsMatch(statement))
                return null;

            Match choose = Choose.Match(statement);
            if (choose.Success)
                return ChooseProblem(choose.Groups[1].Value, context);

            Match table = CreateTable.Match(statement);
            if (table.Success)
                return CreateTableProblem(statement, table.Groups[1].Value, context);

            Match view = CreateView.Match(statement);
            if (view.Success)
            {
                string name = view.Groups[6].Value;
                return context.ExistingViews.Contains(name)
                    ? "the view " + name + " exists: a minor creates new views and does not replace one that an older reader uses"
                    : null;
            }

            if (Insert.IsMatch(statement))
                return null;

            return "not one of the forms a minor's script may use (a new table, a nullable or defaulted column last with ALGORITHM=INSTANT, a non-unique index with ALGORITHM=INPLACE, LOCK=NONE, a new view, INSERT IGNORE), each guarded by an information_schema lookup and PREPARE";
        }

        /// <summary>The argument list of <c>SET @halcyon_sql := IF(cond, a, b)</c>: one of the two is the string 'DO 0' and the other a statement that is one of the allowed ALTERs.</summary>
        private static string ChooseProblem(string arguments, ScriptContext context)
        {
            List<string> parts = SplitTopLevel(arguments, ',');
            if (parts.Count != 3)
                return "the guard is IF(condition, 'statement', 'DO 0') or IF(condition, 'DO 0', 'statement'), each branch one string literal";

            string first = Unquote(parts[1]);
            string second = Unquote(parts[2]);
            if (first == null || second == null)
                return "each branch of the guard is one string literal (nothing is built from a lookup's value)";

            string statement;
            if (first == "DO 0")
                statement = second;
            else if (second == "DO 0")
                statement = first;
            else
                return "one branch of the guard is the string 'DO 0'";

            if (statement == "DO 0")
                return null;

            return AlterProblem(Normalize(statement), context);
        }

        private static string AlterProblem(string statement, ScriptContext context)
        {
            Match alter = AlterTable.Match(statement);
            if (!alter.Success)
                return "the statement a guard runs is an ALTER TABLE of a named table (or 'DO 0'): " + Excerpt(statement);

            List<string> clauses = SplitTopLevel(alter.Groups[1].Value, ',').Select(c => c.Trim()).ToList();
            bool instant = clauses.Any(c => Regex.IsMatch(c, @"^ALGORITHM\s*=\s*INSTANT$", RegexOptions.IgnoreCase));
            bool inplace = clauses.Any(c => Regex.IsMatch(c, @"^ALGORITHM\s*=\s*INPLACE$", RegexOptions.IgnoreCase));
            bool lockNone = clauses.Any(c => Regex.IsMatch(c, @"^LOCK\s*=\s*NONE$", RegexOptions.IgnoreCase));
            List<string> work = clauses.Where(c => !Regex.IsMatch(c, @"^(ALGORITHM|LOCK)\s*=", RegexOptions.IgnoreCase)).ToList();
            if (work.Count == 0)
                return "an ALTER TABLE that changes nothing";

            bool columns = work.All(c => AddColumn.IsMatch(c));
            bool indexes = work.All(c => AddIndex.IsMatch(c));
            if (!columns && !indexes)
                return "an ALTER TABLE of a minor only adds columns, or only adds non-unique indexes (never both in one statement: they need different algorithms): " + Excerpt(statement);

            if (columns)
            {
                if (!instant || inplace)
                    return "ADD COLUMN states ALGORITHM=INSTANT, so that MySQL 8.4 refuses the statement instead of copying the table";
                foreach (string column in work)
                {
                    string definition = AddColumn.Match(column).Groups[1].Value;
                    string problem = ColumnProblem(definition);
                    if (problem != null)
                        return problem + ": " + Excerpt(column);
                }
                return null;
            }

            if (!inplace || !lockNone || instant)
                return "ADD KEY states ALGORITHM=INPLACE, LOCK=NONE, so that MySQL 8.4 refuses the statement instead of locking the table";
            return null;
        }

        private static string ColumnProblem(string definition)
        {
            if (Regex.IsMatch(definition, @"\bAUTO_INCREMENT\b", RegexOptions.IgnoreCase))
                return "a column added to a table that exists is not AUTO_INCREMENT";
            if (Regex.IsMatch(definition, @"\b(AFTER|FIRST)\b", RegexOptions.IgnoreCase))
                return "a column is added last in the table (no AFTER, no FIRST)";
            if (Regex.IsMatch(definition, @"\b(UNIQUE|PRIMARY|REFERENCES|GENERATED)\b|\bAS\s*\(", RegexOptions.IgnoreCase))
                return "a column added to a table that exists carries no key, no reference and is not generated";
            bool notNull = Regex.IsMatch(definition, @"\bNOT\s+NULL\b", RegexOptions.IgnoreCase);
            bool hasDefault = Regex.IsMatch(definition, @"\bDEFAULT\b", RegexOptions.IgnoreCase);
            if (notNull && !hasDefault)
                return "a column added to a table that exists is nullable or has a default (an older writer does not name it)";
            return null;
        }

        private static string CreateTableProblem(string statement, string name, ScriptContext context)
        {
            if (context.ExistingTables.Contains(name))
                return "the table " + name + " exists: CREATE TABLE IF NOT EXISTS of an existing table would do nothing, and a changed definition would never be applied";
            if (Regex.IsMatch(statement, @"\b(FOREIGN\s+KEY|REFERENCES|CONSTRAINT)\b", RegexOptions.IgnoreCase))
                return "a new table has no foreign key (nothing in Halcyon's schema uses one)";
            // The options after the column list's closing bracket, not a column's own character set.
            string options = statement.Substring(statement.LastIndexOf(')') + 1);
            if (!Regex.IsMatch(options, @"\b(CHARSET|CHARACTER\s+SET)\s*=?\s*utf8mb4\b", RegexOptions.IgnoreCase))
                return "a new table is utf8mb4 (AGENTS.md rule 5)";
            if (Regex.IsMatch(options, @"\b(LIKE|AS|SELECT)\b", RegexOptions.IgnoreCase))
                return "a new table is created from its own column list";
            return null;
        }

        private static string Excerpt(string text)
        {
            return text.Length > 120 ? text.Substring(0, 120) + "..." : text;
        }

        /// <summary>The text of a single-quoted SQL string literal, or null when the argument is anything else.</summary>
        private static string Unquote(string argument)
        {
            string trimmed = argument.Trim();
            if (trimmed.Length < 2 || trimmed[0] != '\'' || trimmed[trimmed.Length - 1] != '\'')
                return null;

            StringBuilder text = new StringBuilder();
            for (int i = 1; i < trimmed.Length - 1; i++)
            {
                char c = trimmed[i];
                if (c == '\'')
                {
                    if (i + 1 < trimmed.Length - 1 && trimmed[i + 1] == '\'')
                    {
                        text.Append('\'');
                        i++;
                        continue;
                    }
                    return null; // an unescaped quote inside: more than one literal, or an expression
                }
                if (c == '\\' && i + 1 < trimmed.Length - 1)
                {
                    text.Append(trimmed[++i]);
                    continue;
                }
                text.Append(c);
            }
            return text.ToString();
        }

        /// <summary>Splits on a separator that is outside quotes and brackets.</summary>
        private static List<string> SplitTopLevel(string text, char separator)
        {
            List<string> parts = new List<string>();
            StringBuilder current = new StringBuilder();
            int depth = 0;
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    current.Append(c);
                    if (c == '\\' && quote != '`' && i + 1 < text.Length)
                        current.Append(text[++i]);
                    else if (c == quote)
                    {
                        if (i + 1 < text.Length && text[i + 1] == quote)
                            current.Append(text[++i]);
                        else
                            quote = '\0';
                    }
                    continue;
                }

                if (c == '\'' || c == '"' || c == '`')
                    quote = c;
                else if (c == '(')
                    depth++;
                else if (c == ')')
                    depth--;
                else if (c == separator && depth == 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                    continue;
                }

                current.Append(c);
            }
            parts.Add(current.ToString());
            return parts;
        }
    }
}
