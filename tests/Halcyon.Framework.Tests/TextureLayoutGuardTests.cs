using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// A viewer's JPEG 2000 reader opens a bare codestream and nothing else (its OpenJPEG wrapper creates a raw codestream decoder), so a texture stored as a JP2 file stays the viewer's grey placeholder.
    /// Every texture file Halcyon ships under <c>bin/assets</c> must therefore be a bare codestream, with no exemption: the eight files imported in 2015 that were JP2 files (five under Avatar/Newruth,
    /// peaches.jp2 twice and TexturesAssetSet/default_alpha.jp2) were stripped to the payload of their <c>jp2c</c> box on 2026-11-27, which changes no pixel (docs/asset-provenance.md). A new file that is
    /// wrapped fails this test; write it with <see cref="J2K.Encode(SkiaSharp.SKBitmap, bool)"/>.
    /// </summary>
    [TestFixture]
    public sealed class TextureLayoutGuardTests
    {
        /// <summary>The files that were JP2 files until 2026-11-27: the guard must read each one (a file whose layout cannot be read is skipped above), and each is a bare codestream now.</summary>
        private static readonly string[] StrippedImports =
        {
            "Avatar/Newruth/eyes.j2c",
            "Avatar/Newruth/female body.j2c",
            "Avatar/Newruth/female bottom.j2c",
            "Avatar/Newruth/female face.j2c",
            "Avatar/Newruth/open sim hair base.j2c",
            "HalcyonAssetSet/peaches.jp2",
            "TexturesAssetSet/default_alpha.jp2",
            "TexturesAssetSet/peaches.jp2",
        };

        private static string AssetsRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return Path.Combine(dir ?? throw new InvalidOperationException("no repository root above the test's folder"), "bin", "assets");
        }

        [Test]
        public void EveryTextureFileIsABareCodestream()
        {
            string root = AssetsRoot();
            var wrapped = new SortedSet<string>(StringComparer.Ordinal);
            var readFiles = new HashSet<string>(StringComparer.Ordinal);
            int read = 0;
            foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                string extension = Path.GetExtension(file).ToLowerInvariant();
                if (extension != ".jp2" && extension != ".j2c" && extension != ".texture")
                    continue;
                if (!J2KLayout.TryRead(File.ReadAllBytes(file), out J2KLayout layout))
                    continue;
                read++;
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                readFiles.Add(relative);
                if (layout.Wrapped)
                    wrapped.Add(relative);
            }

            Assert.That(read, Is.GreaterThan(150), "the texture files were read");
            Assert.That(StrippedImports.Except(readFiles).ToList(), Is.Empty, "the guard reads the layout of every stripped import");
            Assert.That(wrapped, Is.Empty,
                "these textures are JP2 files, which a viewer cannot decode: write them as a bare codestream (Halcyon.Framework.J2K.Encode; an imported file: the payload of its jp2c box)");
        }
    }
}
