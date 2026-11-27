using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Halcyon serves nothing under an id a viewer has built in (handoff brief 100). A viewer's texture cache is one directory keyed by the id alone, shared by every grid it visits, so a picture a grid
    /// serves under one of those ids sits in a resident's cache and is drawn in the viewer's own default sky, and the ids are not Halcyon's to use. This holds every asset set entry, every shipped settings
    /// asset (the skies and the day cycles, version 1 and 2), the library inventory files and every asset file's name to that, in one place.
    /// </summary>
    [TestFixture]
    public sealed class ViewerBuiltInTextureIdsTests
    {
        /// <summary>
        /// The ids a viewer has built in for its default sky and water textures: the sun, moon, cloud, bloom, rainbow and halo, and the water's normal map. Nothing Halcyon ships may name or be stored under any of them.
        /// **Not on this list on purpose:** <c>5748decc-f629-461c-9a36-a35a221fe21f</c>, the blank texture, which stays: it is LSL's documented <c>TEXTURE_BLANK</c> constant, so a script names it and Halcyon serves it.
        /// </summary>
        private static readonly (string Role, string Id)[] ViewerBuiltIn =
        {
            ("sun", "32bfbcea-24b1-fb9d-1ef9-48a28a63730f"),
            ("moon", "d07f6eed-b96a-47cd-b51d-400ad4a1c428"),
            ("cloud", "1dc1368f-e8fe-f02d-a08d-9d9f11c1af6b"),
            ("bloom", "3c59f7fe-9dc8-47f9-8aaf-a9dd1fbc3bef"),
            ("rainbow", "11b4c57c-56b3-04ed-1f82-2004363882e4"),
            ("halo", "12149143-f599-91a7-77ac-b52a3c0f59cd"),
            ("water normal map", "822ded49-9a6c-f61c-cb89-6df54f42cdf4"),
        };

        private static string RepositoryRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("no repository root (Halcyon.slnx) above the test's folder");
        }

        [Test]
        public void NoShippedAssetSetEntrySettingsAssetOrLibraryFileNamesAnIdAViewerHasBuiltIn()
        {
            string root = RepositoryRoot();
            var text = new[] { "*.xml", "*.llsd", "*.txt", "*.toml", "*.json" };
            List<string> files = new[] { Path.Combine(root, "bin", "assets"), Path.Combine(root, "bin", "inventory") }
                .SelectMany(d => text.SelectMany(pattern => Directory.EnumerateFiles(d, pattern, SearchOption.AllDirectories)))
                .ToList();
            Assert.That(files.Count(f => f.EndsWith(".llsd", StringComparison.Ordinal)), Is.GreaterThanOrEqualTo(11), "the settings assets were read (version 1 and 2)");
            Assert.That(files.Count(f => f.EndsWith("AssetSet.xml", StringComparison.Ordinal)), Is.GreaterThanOrEqualTo(5), "the asset sets were read");

            var found = new List<string>();
            foreach (string file in files)
            {
                string content = File.ReadAllText(file);
                foreach (var (role, id) in ViewerBuiltIn)
                    if (content.Contains(id, StringComparison.OrdinalIgnoreCase))
                        found.Add(Path.GetRelativePath(root, file) + " names the viewer's " + role + " id " + id);
            }

            // A file stored under such an id by its name (an asset file is often named by its id).
            foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "bin", "assets"), "*", SearchOption.AllDirectories))
                foreach (var (role, id) in ViewerBuiltIn)
                    if (Path.GetFileName(file).Contains(id, StringComparison.OrdinalIgnoreCase))
                        found.Add(Path.GetRelativePath(root, file) + " is named for the viewer's " + role + " id " + id);

            Assert.That(found, Is.Empty,
                "Halcyon names and stores its own textures under its own ids only (docs/environment.md, \"The texture ids a sky names\"): a viewer shares one texture cache across grids, keyed by id, so "
                + "art served under an id a viewer has built in would be shown in another grid's default sky, and those ids are not ours to use");
        }

        [Test]
        public void TheGuardsListOfIdsIsSevenDistinctIdsAndLeavesLslsBlankTextureAlone()
        {
            Assert.That(ViewerBuiltIn.Select(v => v.Id).Distinct().Count(), Is.EqualTo(7));
            Assert.That(ViewerBuiltIn.Select(v => v.Id), Does.Not.Contain("5748decc-f629-461c-9a36-a35a221fe21f"), "TEXTURE_BLANK is an LSL constant and is served");
            foreach (var (_, id) in ViewerBuiltIn)
                Assert.That(Guid.TryParse(id, out _), Is.True, id);
        }
    }
}
