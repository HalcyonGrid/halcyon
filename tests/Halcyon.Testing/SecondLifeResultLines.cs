using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LibreMetaverse;

namespace Halcyon.Testing
{
    /// <summary>
    /// One <c>R|id|key=value|...</c> line of a Second Life probe (halcyon-wire lsl-check), as it was kept in a fixture: the case id and its tokens.
    /// </summary>
    public sealed class SecondLifeResultLine
    {
        public string Id { get; }
        public IReadOnlyDictionary<string, string> Tokens { get; }

        public SecondLifeResultLine(string id, IReadOnlyDictionary<string, string> tokens)
        {
            Id = id;
            Tokens = tokens;
        }

        public bool Has(string key) { return Tokens.ContainsKey(key); }

        public string Text(string key) { return Tokens[key]; }

        public float Float(string key) { return float.Parse(Tokens[key], CultureInfo.InvariantCulture); }

        public int Int(string key) { return int.Parse(Tokens[key], CultureInfo.InvariantCulture); }

        /// <summary>A vector token, <c>&lt;x,y,z&gt;</c>.</summary>
        public Vector3 Vector(string key)
        {
            float[] v = Parts(key);
            return new Vector3(v[0], v[1], v[2]);
        }

        /// <summary>A rotation token, <c>&lt;x,y,z,s&gt;</c>.</summary>
        public Quaternion Rotation(string key)
        {
            float[] v = Parts(key);
            return new Quaternion(v[0], v[1], v[2], v[3]);
        }

        private float[] Parts(string key)
        {
            return Tokens[key].Trim('<', '>').Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
        }

        public override string ToString() { return Id; }
    }

    /// <summary>
    /// Reads the fixtures that hold Second Life's probe lines (tests/Fixtures/sl-*.txt): only the <c>R|</c> lines are cases; comments and the other line kinds are skipped.
    /// A fixture records its source (harness, suite, channel, version, date) in its own header.
    /// </summary>
    public static class SecondLifeResultLines
    {
        public static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            if (dir == null)
                throw new InvalidOperationException("The repository root (Halcyon.slnx) was not found above " + AppContext.BaseDirectory);
            return dir.FullName;
        }

        public static List<SecondLifeResultLine> Read(string fixtureFileName)
        {
            string path = Path.Combine(RepositoryRoot(), "tests", "Fixtures", fixtureFileName);
            List<SecondLifeResultLine> lines = new List<SecondLifeResultLine>();
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (!line.StartsWith("R|", StringComparison.Ordinal))
                    continue;
                string[] pieces = line.Split('|');
                Dictionary<string, string> tokens = new Dictionary<string, string>();
                for (int i = 2; i < pieces.Length; i++)
                {
                    int eq = pieces[i].IndexOf('=');
                    if (eq > 0)
                        tokens[pieces[i].Substring(0, eq)] = pieces[i].Substring(eq + 1);
                }
                lines.Add(new SecondLifeResultLine(pieces[1], tokens));
            }
            return lines;
        }

        /// <summary>The lines whose id starts with the prefix (a probe's case group), in file order.</summary>
        public static IEnumerable<SecondLifeResultLine> WithPrefix(string fixtureFileName, string prefix)
        {
            return Read(fixtureFileName).Where(l => l.Id.StartsWith(prefix, StringComparison.Ordinal));
        }
    }
}
