// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// No code of Halcyon writes a whole row with a <c>REPLACE INTO</c> or an insert that names no columns (handoff brief 123 item G4, ADR 0047 point 2). A <c>REPLACE</c> deletes the row and inserts it
    /// again, so it resets every column it does not name, a column a later minor adds included; an insert with no column list fails the moment its table gains a column. Either one stops a table from
    /// ever gaining a column, so a writer says <c>INSERT INTO t (c1, c2) VALUES (...) ON DUPLICATE KEY UPDATE c2 = VALUES(c2)</c> (<c>NamedColumnUpsert</c> builds it). The scan reads every C# file under <c>src</c>
    /// and <c>tools</c>: SQL is read across string concatenations (<c>"insert into t " + "values"</c>), a variable in the middle of a statement stands for a name, and a comment is not code.
    /// </summary>
    [TestFixture]
    public sealed class WholeRowWritersGuardTests
    {
        /// <summary>
        /// The one place a REPLACE is allowed, and why. <c>StateManager</c> keeps a script's state in <c>StateData</c>, a SQLite file of the region process alone (not a table of the shared databases, so no
        /// other version of Halcyon writes it, and no later minor adds a column to it by a script), and writes it with SQLite's <c>INSERT OR REPLACE</c>, which MySQL does not accept at all.
        /// </summary>
        private static readonly string[] AllowedReplace = { "Halcyon.Scripting/StateManager.cs" };

        private static readonly Regex Replace = new Regex(@"\bREPLACE\s+INTO\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // INSERT [IGNORE] INTO <table> followed by VALUES, SET or SELECT instead of a column list in parentheses. The table is a name, a name in backticks, or a variable (<name>).
        private static readonly Regex ColumnLess = new Regex(
            @"\bINSERT\s+(?:IGNORE\s+)?(?:INTO\s+)?(?:`?<[\w.\[\]]+>`?|`[\w.]+`|[\w.]+)\s*(?:VALUES?|SET|SELECT|WITH)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static string Root()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("The repository root was not found.");
        }

        /// <summary>The code of a file as one string: comment lines gone, a variable inside a string made a name in angle brackets, the pieces of a concatenated string joined.</summary>
        internal static string Code(IEnumerable<string> lines)
        {
            string text = string.Join("\n", lines.Select(l => l.TrimStart().StartsWith("//") ? string.Empty : l));
            text = Regex.Replace(text, "\"\\s*\\+\\s*([\\w.\\[\\]]+)\\s*\\+\\s*\"", "<$1>");
            return Regex.Replace(text, "\"\\s*\\+\\s*\"", string.Empty);
        }

        internal static IEnumerable<string> Offences(string code)
        {
            foreach (Match m in Replace.Matches(code))
                yield return "REPLACE INTO: " + Snippet(code, m);
            foreach (Match m in ColumnLess.Matches(code))
                yield return "an insert with no column list: " + Snippet(code, m);
        }

        private static string Snippet(string code, Match m)
        {
            string text = code.Substring(Math.Max(0, m.Index - 10), Math.Min(code.Length - Math.Max(0, m.Index - 10), m.Length + 60));
            return Regex.Replace(text, @"\s+", " ").Trim();
        }

        private static IEnumerable<string> SourceFiles()
        {
            string root = Root();
            foreach (string folder in new[] { "src", "tools" })
            {
                foreach (string file in Directory.GetFiles(Path.Combine(root, folder), "*.cs", SearchOption.AllDirectories))
                {
                    string path = file.Replace('\\', '/');
                    if (!path.Contains("/obj/") && !path.Contains("/bin/"))
                        yield return file;
                }
            }
        }

        [Test]
        public void NoCodeWritesARowWithAReplaceOrWithAnInsertThatNamesNoColumns()
        {
            string root = Root();
            List<string> offences = new List<string>();
            foreach (string file in SourceFiles())
            {
                string relative = Path.GetRelativePath(Path.Combine(root, "src"), file).Replace('\\', '/');
                if (AllowedReplace.Contains(relative))
                    continue;
                offences.AddRange(Offences(Code(File.ReadAllLines(file))).Select(o => relative + ": " + o));
            }

            Assert.That(offences, Is.Empty,
                "write the row with INSERT INTO t (columns) VALUES (...) ON DUPLICATE KEY UPDATE column = VALUES(column), ... (NamedColumnUpsert.Build); ADR 0047 point 2");
        }

        [Test]
        public void EveryAllowedReplaceIsStillThere()
        {
            string src = Path.Combine(Root(), "src");
            foreach (string allowed in AllowedReplace)
            {
                string code = Code(File.ReadAllLines(Path.Combine(src, allowed)));
                Assert.That(Replace.IsMatch(code), Is.True, allowed + " no longer has a REPLACE INTO: take it off the list");
            }
        }

        [TestCase("REPLACE INTO land (UUID) values (?UUID)", true)]
        [TestCase("replace into land (UUID) values (?UUID)", true)]
        [TestCase("\"REPLACE into telehubs (RegionID) VALUES (?r)\"", true)]
        [TestCase("\"REPLACE INTO \" + \"avatarappearance (owner)\"", true)]
        [TestCase("sql += \"REPLACE INTO \";", true)]
        [TestCase("INSERT OR REPLACE INTO StateData(item_id) VALUES(@id)", true)]
        [TestCase("INSERT INTO land VALUES (1, 2)", true)]
        [TestCase("insert into estate_map values (?RegionID, ?EstateID)", true)]
        [TestCase("INSERT INTO land SET Name = 'x'", true)]
        [TestCase("INSERT IGNORE INTO land SELECT * FROM other", true)]
        [TestCase("INSERT INTO `land` VALUES (1)", true)]
        [TestCase("\"INSERT INTO \" + \"land \" + \"VALUES (1)\"", true)]
        [TestCase("\"insert into \" + table + \" values (1)\"", true)]
        [TestCase("\"INSERT INTO `\" + m_userFriendsTableName + \"` VALUES (1)\"", true)]
        [TestCase("INSERT INTO land (UUID) values (?UUID)", false)]
        [TestCase("INSERT INTO land(UUID) values (?UUID)", false)]
        [TestCase("INSERT INTO land (UUID) VALUES (?UUID) ON DUPLICATE KEY UPDATE UUID = VALUES(UUID)", false)]
        [TestCase("INSERT IGNORE INTO osgroup (GroupID) SELECT ?g FROM DUAL", false)]
        [TestCase("\"insert into \" + table + \" (EstateID, uuid) values ( ?EstateID, ?uuid )\"", false)]
        [TestCase("\"INSERT INTO `\" + m_userFriendsTableName + \"` \" + \"(`ownerID`,`friendID`) \" + \"VALUES (?o, ?f)\"", false)]
        [TestCase("\"INSERT INTO \" + ASSET_CREATORS + \" (assetId,creatorId) VALUES (?assetId,?creatorId)\"", false)]
        [TestCase("\"INSERT INTO t \" + \"(a, b) \" + \"VALUES (1, 2)\"", false)]
        [TestCase("// REPLACE INTO land is what 10.0 sent", false)]
        [TestCase("/// A region of 10.0.x writes insert into land values (...)", false)]
        [TestCase("The REPLACE of the row, and an insert that is reported", false)]
        public void TheScanFindsAReplaceAndAColumnLessInsertAndNothingElse(string source, bool offence)
        {
            List<string> found = Offences(Code(source.Split('\n'))).ToList();

            Assert.That(found.Any(), Is.EqualTo(offence), string.Join("; ", found));
        }
    }
}
