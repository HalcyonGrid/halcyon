using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using NUnit.Framework;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// The golden files (Golden/README.md). A golden holds bytes exactly as they went on the wire. Run with <c>HALCYON_GOLDEN_RECORD=1</c> to write the files from what the code
    /// produces now (do that only on purpose: a golden is a contract, and a changed one is a protocol migration, AGENTS.md rule 5); otherwise a test fails when the bytes differ
    /// or the file is missing.
    /// </summary>
    internal static class Golden
    {
        private static readonly string SourceDirectory = FindSource();
        private static readonly string OutputDirectory = Path.Combine(AppContext.BaseDirectory, "Golden");

        private static string FindSource([CallerFilePath] string here = "")
        {
            return Path.Combine(Path.GetDirectoryName(here), "Golden");
        }

        public static bool Recording
        {
            get { return Environment.GetEnvironmentVariable("HALCYON_GOLDEN_RECORD") == "1"; }
        }

        /// <summary>The culture every Halcyon process runs under (<c>Halcyon.Framework.Culture</c>, BaseHttpServer): the wire is written under it.</summary>
        public static void UseTheProcessCulture()
        {
            System.Threading.Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US", true);
        }

        public static void CheckText(string name, string actual)
        {
            CheckBytes(name, new UTF8Encoding(false).GetBytes(actual));
        }

        public static void CheckBytes(string name, byte[] actual)
        {
            if (Recording)
            {
                string target = Path.Combine(SourceDirectory, name);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.WriteAllBytes(target, actual);
                return;
            }

            string path = Path.Combine(OutputDirectory, name);
            Assert.That(File.Exists(path), Is.True, "No golden file " + name + " (record with HALCYON_GOLDEN_RECORD=1 only on purpose).");
            byte[] expected = File.ReadAllBytes(path);
            // The XML and notation writers indent with the machine's line ending, which no reader minds; the goldens hold LF. On Windows both sides are compared with LF.
            if (Environment.NewLine == "\r\n" && !name.EndsWith(".hex", StringComparison.Ordinal))
            {
                expected = WithLineFeeds(expected);
                actual = WithLineFeeds(actual);
            }

            if (expected.SequenceEqual(actual))
            {
                return;
            }

            int at = 0;
            while (at < expected.Length && at < actual.Length && expected[at] == actual[at])
            {
                at++;
            }

            Encoding utf8 = new UTF8Encoding(false);
            Assert.Fail(name + " differs at byte " + at + " (golden " + expected.Length + " bytes, actual " + actual.Length + ").\nGolden: "
                + Excerpt(utf8, expected, at) + "\nActual: " + Excerpt(utf8, actual, at));
        }

        /// <summary>The same bytes with every CR LF as one LF; a CR alone stays.</summary>
        internal static byte[] WithLineFeeds(byte[] text)
        {
            return text.Where((b, i) => b != '\r' || i + 1 == text.Length || text[i + 1] != '\n').ToArray();
        }

        private static string Excerpt(Encoding utf8, byte[] bytes, int at)
        {
            int from = Math.Max(0, at - 30);
            int count = Math.Min(bytes.Length - from, 90);
            return "..." + utf8.GetString(bytes, from, count).Replace("\n", "\\n").Replace("\r", "\\r") + "...";
        }

        private sealed class Tag
        {
            public string Kind;
            public int Start;
            public int End;
            public System.Collections.Generic.List<Tag> Children = new System.Collections.Generic.List<Tag>();
        }

        /// <summary>
        /// Puts the members of every struct in name order and leaves every other byte as it is (the white space between members stays in its slots). A struct that Halcyon
        /// builds in a Hashtable has the order the Hashtable enumerates, which changes from process to process (the string hash is randomized), so no wire order exists to
        /// record, and XML-RPC gives none meaning. A struct built in an ordered collection is recorded exactly, without this. The writers emit no attributes and escape every
        /// '&lt;' in text, so the tags are found by their text.
        /// </summary>
        public static string SortMembers(string xml)
        {
            Tag root = new Tag { Kind = "root", Start = 0, End = xml.Length };
            System.Collections.Generic.Stack<Tag> open = new System.Collections.Generic.Stack<Tag>();
            open.Push(root);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(xml, "</?(struct|member)>"))
            {
                if (m.Value[1] != '/')
                {
                    Tag tag = new Tag { Kind = m.Groups[1].Value, Start = m.Index };
                    open.Peek().Children.Add(tag);
                    open.Push(tag);
                }
                else
                {
                    Tag tag = open.Pop();
                    Assert.That(tag.Kind, Is.EqualTo(m.Groups[1].Value), "tags do not nest");
                    tag.End = m.Index + m.Length;
                }
            }
            Assert.That(open.Count, Is.EqualTo(1), "unclosed tag");
            return Emit(xml, root);
        }

        private static string Emit(string xml, Tag node)
        {
            System.Collections.Generic.List<Tag> order = node.Children;
            if (node.Kind == "struct")
            {
                order = node.Children.OrderBy(c => NameOf(xml, c), StringComparer.Ordinal).ToList();
            }

            StringBuilder text = new StringBuilder();
            int cursor = node.Start;
            for (int i = 0; i < node.Children.Count; i++)
            {
                text.Append(xml, cursor, node.Children[i].Start - cursor);
                text.Append(Emit(xml, order[i]));
                cursor = node.Children[i].End;
            }
            text.Append(xml, cursor, node.End - cursor);
            return text.ToString();
        }

        private static string NameOf(string xml, Tag member)
        {
            string text = xml.Substring(member.Start, member.End - member.Start);
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(text, "<name>(.*?)</name>|<name />", System.Text.RegularExpressions.RegexOptions.Singleline);
            return m.Success ? m.Groups[1].Value : string.Empty;
        }
    }
}
