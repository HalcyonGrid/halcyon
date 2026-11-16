using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;

namespace InWorldz.Phlox.Engine.Tests
{
    /// <summary>
    /// Reads and writes the tab-separated fixture files of the iwStringCodec tests. Every field is ASCII: a
    /// character outside 0x20..0x7E, and the backslash, is written \uXXXX (UTF-16 code units, so a lone
    /// surrogate and the base4096 alphabet survive any editor). A "-" in an optional column means the
    /// parameter is not passed.
    /// </summary>
    internal static class IwStringCodecFixtureFile
    {
        public static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null);
            return dir.FullName;
        }

        public static string PathOf(string fixture)
        {
            return Path.Combine(RepositoryRoot(), "tests/Halcyon.Scripting.Tests/Fixtures", fixture);
        }

        public static string Escape(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c >= 0x20 && c <= 0x7E && c != '\\')
                    sb.Append(c);
                else
                    sb.Append("\\u").Append(((int)c).ToString("x4"));
            }
            return sb.ToString();
        }

        public static string Unescape(string text)
        {
            if (text.IndexOf('\\') < 0)
                return text;
            var sb = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\\')
                {
                    sb.Append(text[i]);
                    continue;
                }
                if (i + 6 > text.Length || text[i + 1] != 'u')
                    throw new FormatException("bad escape in " + text);
                sb.Append((char)Convert.ToInt32(text.Substring(i + 2, 4), 16));
                i += 5;
            }
            return sb.ToString();
        }

        /// <summary>The lines of a fixture file as unescaped columns; comment and blank lines are skipped.</summary>
        public static IEnumerable<(int Number, string[] Columns)> Lines(string fixture)
        {
            int number = 0;
            foreach (string line in File.ReadAllLines(PathOf(fixture), Encoding.ASCII))
            {
                number++;
                if (line.Length == 0 || line[0] == '#')
                    continue;
                string[] columns = line.Split('\t');
                for (int i = 0; i < columns.Length; i++)
                    columns[i] = Unescape(columns[i]);
                yield return (number, columns);
            }
        }
    }
}
