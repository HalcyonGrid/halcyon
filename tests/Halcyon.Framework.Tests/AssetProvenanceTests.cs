using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A binary asset enters the repository only with its origin stated (docs/asset-provenance.md, AGENTS.md): this fails when a folder of <c>bin/assets</c> that holds binary files is not named on the
    /// provenance page, so that a new asset set cannot be added without a line saying where its files come from.
    /// </summary>
    [TestFixture]
    public sealed class AssetProvenanceTests
    {
        private static string RepositoryRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("no repository root (Halcyon.slnx) above the test's folder");
        }

        private static bool IsBinary(string file)
        {
            byte[] head = new byte[8192];
            using (FileStream stream = File.OpenRead(file))
            {
                int n = stream.Read(head, 0, head.Length);
                return Array.IndexOf(head, (byte)0, 0, n) >= 0;
            }
        }

        [Test]
        public void EveryAssetFolderThatHoldsBinaryFilesIsNamedOnTheProvenancePage()
        {
            string root = RepositoryRoot();
            string page = File.ReadAllText(Path.Combine(root, "docs", "asset-provenance.md"));

            var folders = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "bin", "assets"), "*", SearchOption.AllDirectories))
                if (IsBinary(file))
                    folders.Add(Path.GetRelativePath(Path.Combine(root, "bin", "assets"), Path.GetDirectoryName(file)).Replace('\\', '/').Split('/')[0]);

            Assert.That(folders, Is.Not.Empty, "the asset folders were read");
            Assert.That(folders.Where(f => !page.Contains(f, StringComparison.Ordinal)).ToList(), Is.Empty,
                "these folders of bin/assets hold binary files and are not named in docs/asset-provenance.md: add the group with its origin (a generator in the repository, or a recorded licence), "
                + "and nothing from Second Life or Linden Lab unless a documented release or permissive licence for that item is cited");
        }

        [Test]
        public void TheProvenancePageStatesTheRuleAndTheAgentBriefCarriesIt()
        {
            string root = RepositoryRoot();
            string page = File.ReadAllText(Path.Combine(root, "docs", "asset-provenance.md"));
            Assert.That(page, Does.Contain("enters the repository only with its origin stated"));
            Assert.That(page, Does.Contain("Linden Lab"));

            string agents = File.ReadAllText(Path.Combine(root, "AGENTS.md"));
            Assert.That(agents, Does.Contain("docs/asset-provenance.md"), "AGENTS.md points at the provenance rule");
        }
    }
}
