// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The region and every copy of the inventory service write the same inventory rows. A write of a whole item or folder from a copy
    /// read earlier (<c>IInventoryStorage.SaveItem</c>, <c>SaveFolder</c>) undid whatever another writer stored in between: a viewer that
    /// saved a new material renamed it through the inventory service while the region pointed it at the upload, and one of the two was
    /// lost. Halcyon's own code changes a stored item or folder only with <c>ModifyItem</c> or <c>ModifyFolder</c>, which read, change
    /// and write in one locked transaction. The whole-row writes stay on the storage interface for tests; nothing under <c>src</c> calls them.
    /// </summary>
    [TestFixture]
    public sealed class InventoryWholeRowWritesTests
    {
        private static string Root()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("The repository root was not found.");
        }

        // A call: the name after a member access. The declarations on the interface and in each store are not calls.
        private static readonly Regex WholeRowCall = new Regex(@"\.\s*(SaveItem|SaveFolder)\s*\(", RegexOptions.Compiled);

        [Test]
        public void NothingUnderSrcWritesAWholeItemOrFolderFromAnEarlierCopy()
        {
            string src = Path.Combine(Root(), "src");
            string[] calls = Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Replace('\\', '/').Contains("/obj/") && !f.Replace('\\', '/').Contains("/bin/"))
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: Path.GetRelativePath(src, f), Line: i + 1, Text: line)))
                .Where(l => !l.Text.TrimStart().StartsWith("//") && WholeRowCall.IsMatch(l.Text))
                .Select(l => l.File + ":" + l.Line + ": " + l.Text.Trim())
                .ToArray();

            Assert.That(calls, Is.Empty, "change a stored item or folder with ModifyItem or ModifyFolder");
        }
    }
}
