using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tomlyn;
using Tomlyn.Model;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// The upgrade scripts as the checks see them: the embedded scripts of both series, the line of each major from <c>database/upgrades/majors.toml</c>
    /// (read from the repository, which is where the coordinator edits it), and for each script the tables and views that existed before it.
    /// </summary>
    public static class UpgradeCatalog
    {
        /// <summary>The repository's <c>database</c> folder, found from the test's own location.</summary>
        public static string DatabaseFolder()
        {
            string directory = AppContext.BaseDirectory;
            while (directory != null)
            {
                string candidate = Path.Combine(directory, "database", "upgrades", "majors.toml");
                if (File.Exists(candidate))
                    return Path.Combine(directory, "database");
                directory = Path.GetDirectoryName(directory);
            }
            throw new InvalidOperationException("database/upgrades/majors.toml was not found above " + AppContext.BaseDirectory);
        }

        /// <summary>One major's line: the highest script of each series that is that major's own.</summary>
        public sealed class MajorLine
        {
            public MajorLine(int major, int core, int rdb)
            {
                Major = major;
                Core = core;
                Rdb = rdb;
            }

            public int Major { get; }
            public int Core { get; }
            public int Rdb { get; }

            public int Of(SchemaKind kind)
            {
                return kind == SchemaKind.Core ? Core : Rdb;
            }
        }

        /// <summary>The lines in <c>majors.toml</c>, lowest major first. A table without both numbers is an error, not a default.</summary>
        public static IReadOnlyList<MajorLine> Majors()
        {
            return ParseMajors(File.ReadAllText(Path.Combine(DatabaseFolder(), "upgrades", "majors.toml")));
        }

        public static IReadOnlyList<MajorLine> ParseMajors(string toml)
        {
            TomlTable model = TomlSerializer.Deserialize<TomlTable>(toml);
            List<MajorLine> lines = new List<MajorLine>();
            foreach (KeyValuePair<string, object> entry in model)
            {
                if (!int.TryParse(entry.Key, out int major) || !(entry.Value is TomlTable table))
                    throw new InvalidOperationException("majors.toml: '" + entry.Key + "' is not a major's table ([10], [11], ...)");
                if (!table.TryGetValue("core", out object core) || !table.TryGetValue("rdb", out object rdb) || !(core is long coreLine) || !(rdb is long rdbLine))
                    throw new InvalidOperationException("majors.toml: [" + major + "] needs core = N and rdb = N");
                lines.Add(new MajorLine(major, (int)coreLine, (int)rdbLine));
            }
            return lines.OrderBy(l => l.Major).ToList();
        }

        public static MajorLine Newest()
        {
            return Majors().Last();
        }

        public static int HighestScript(SchemaKind kind)
        {
            return SchemaUpgrader.Scripts(kind).Max(s => s.Version);
        }

        /// <summary>
        /// The tables and views that existed before a script: those the two base dumps hold and the earlier scripts created, less what the script itself and the later
        /// scripts of its series created (the dumps hold everything up to the highest script, so a script's own table is in them).
        /// </summary>
        public static ScriptContext ContextFor(SchemaKind kind, int version, int productMajor, int newestRecordedMajor)
        {
            HashSet<string> tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> views = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (SchemaKind dump in new[] { SchemaKind.Core, SchemaKind.Region })
            {
                string text = Schemas.Read(dump);
                foreach (string table in AdditiveScriptRules.TablesCreatedBy(text))
                    tables.Add(table);
                foreach (string view in AdditiveScriptRules.ViewsCreatedBy(text))
                    views.Add(view);
            }

            foreach (UpgradeScript script in SchemaUpgrader.Scripts(kind).Where(s => s.Version >= version))
            {
                string text = script.Read();
                foreach (string table in AdditiveScriptRules.TablesCreatedBy(text))
                    tables.Remove(table);
                foreach (string view in AdditiveScriptRules.ViewsCreatedBy(text))
                    views.Remove(view);
            }

            foreach (UpgradeScript script in SchemaUpgrader.Scripts(kind).Where(s => s.Version < version))
            {
                string text = script.Read();
                foreach (string table in AdditiveScriptRules.TablesCreatedBy(text))
                    tables.Add(table);
                foreach (string view in AdditiveScriptRules.ViewsCreatedBy(text))
                    views.Add(view);
            }

            return new ScriptContext { ExistingTables = tables, ExistingViews = views, ProductMajor = productMajor, NewestRecordedMajor = newestRecordedMajor };
        }
    }
}
