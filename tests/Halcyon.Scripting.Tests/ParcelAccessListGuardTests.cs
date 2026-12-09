using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// The guard of handoff brief 123 item L1. <c>LibreMetaverse.ParcelAccessEntry</c> is a struct with no <c>Equals</c> of its own, so <c>List.Contains</c>, <c>Remove</c> and <c>IndexOf</c> on a parcel's access list
    /// compare the agent, the time and the list kind together: a probe with the default time never finds an entry that has one, which is why a scripted ban did nothing. An entry is found by its agent and its list
    /// through the helpers of <c>LandData</c> (<c>IsOnAccessList</c>, <c>SetAccessEntry</c>, <c>RemoveAccessEntry</c>, ...), and nowhere else is the access list asked by struct equality. A call this scan cannot see
    /// (a copy of the list in a local variable) is a review's to catch; the scan holds the sites that were.
    /// </summary>
    [TestFixture]
    public class ParcelAccessListGuardTests
    {
        private static readonly Regex StructEquality = new Regex(@"ParcelAccessList\s*\.\s*(Contains|Remove|IndexOf|LastIndexOf|Equals)\s*\(", RegexOptions.Compiled);

        private static string RepositoryRoot()
        {
            DirectoryInfo dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Halcyon.slnx")))
                dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "the repository root (Halcyon.slnx) is above the test directory");
            return dir.FullName;
        }

        [Test]
        public void NoCodeAsksAParcelAccessListByStructEquality()
        {
            string src = Path.Combine(RepositoryRoot(), "src");
            List<string> sites = new List<string>();
            foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                    continue;
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    int comment = line.IndexOf("//", StringComparison.Ordinal);
                    if (comment >= 0)
                        line = line.Substring(0, comment);
                    if (StructEquality.IsMatch(line))
                        sites.Add(Path.GetRelativePath(src, file) + ":" + (i + 1) + ": " + lines[i].Trim());
                }
            }

            Assert.That(sites, Is.Empty, "ParcelAccessEntry is a struct with no Equals of its own: find an entry by its agent and its list kind (LandData.IsOnAccessList and the other helpers)");
        }
    }
}
