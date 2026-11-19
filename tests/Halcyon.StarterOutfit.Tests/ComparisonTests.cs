using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Framework;
using Halcyon.StarterOutfit;
using NUnit.Framework;
using SkiaSharp;

namespace Halcyon.StarterOutfit.Tests
{
    /// <summary>
    /// How the checked-in files are compared with a regeneration, portably: text byte for byte (and never with a carriage return, which a CRLF checkout on Windows would add), the JPEG 2000 textures by
    /// their decoded pixels (the encoder's bytes may differ across platforms and CoreJ2K versions; what a viewer shows may not).
    /// </summary>
    [TestFixture]
    public class ComparisonTests
    {
        private static readonly AvatarModel Model = AvatarModel.Load();
        private static readonly OutfitSettings Settings = OutfitSettings.Load(Repo.ParameterFile, Model);
        private static readonly IReadOnlyList<OutfitFile> Everything = OutfitBuilder.Build(Settings);

        private static OutfitFile Shirt => Everything.Single(f => f.Path.EndsWith("starter_shirt.jp2", StringComparison.Ordinal));

        private static OutfitFile Text => Everything.Single(f => f.Path.EndsWith("starter_hair.dat", StringComparison.Ordinal));

        [Test]
        public void IdenticalBytesAreTheSame()
        {
            Assert.That(OutfitCompare.Difference(Shirt, Shirt.Bytes), Is.Null);
            Assert.That(OutfitCompare.Difference(Text, Text.Bytes), Is.Null);
        }

        [Test]
        public void TextMustMatchByteForByteAndACarriageReturnIsADifference()
        {
            byte[] crlf = System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(Text.Bytes).Replace("\n", "\r\n"));

            Assert.That(OutfitCompare.Difference(Text, crlf), Is.Not.Null);
            Assert.That(OutfitCompare.Difference(Text, Text.Bytes.Concat(new byte[] { (byte)'x' }).ToArray()), Is.Not.Null);
        }

        [Test]
        public void ATextureWithOtherBytesButTheSamePixelsIsTheSame()
        {
            // The same picture stored losslessly: different bytes (another encoder, another platform), the same pixels.
            using SKBitmap decoded = J2K.Decode(Shirt.Bytes);
            byte[] other = J2K.Encode(decoded, true);
            Assert.That(other, Is.Not.EqualTo(Shirt.Bytes), "the premise: the bytes differ");

            Assert.That(OutfitCompare.Difference(Shirt, other), Is.Null);
        }

        [Test]
        public void ATextureWithADifferentColourOrAPatchOfOtherPixelsIsADifference()
        {
            using SKBitmap decoded = J2K.Decode(Shirt.Bytes);

            // One level lighter everywhere (the smallest colour change a parameter file edit makes): over the mean bound.
            using (SKBitmap lighter = new SKBitmap(decoded.Width, decoded.Height))
            {
                for (int y = 0; y < decoded.Height; y++)
                {
                    for (int x = 0; x < decoded.Width; x++)
                    {
                        SKColor c = decoded.GetPixel(x, y);
                        lighter.SetPixel(x, y, new SKColor((byte)Math.Min(255, c.Red + 1), (byte)Math.Min(255, c.Green + 1), (byte)Math.Min(255, c.Blue + 1), 255));
                    }
                }

                Assert.That(OutfitCompare.Difference(Shirt, J2K.Encode(lighter, true)), Is.Not.Null, "a colour one level lighter everywhere");
            }

            // A small patch of other pixels, far over the per-pixel bound.
            using (SKBitmap patched = decoded.Copy())
            {
                for (int y = 400; y < 420; y++)
                {
                    for (int x = 100; x < 140; x++)
                        patched.SetPixel(x, y, new SKColor(255, 0, 255, 255));
                }

                Assert.That(OutfitCompare.Difference(Shirt, J2K.Encode(patched, true)), Is.Not.Null, "a patch of other pixels");
            }
        }

        [Test]
        public void ATextureOfAnotherSizeOrThatIsNotAPictureIsADifferenceNotACrash()
        {
            using SKBitmap small = new SKBitmap(64, 64);
            small.Erase(SKColors.Gray);

            Assert.That(OutfitCompare.Difference(Shirt, J2K.Encode(small, true)), Does.Contain("size"));
            Assert.That(OutfitCompare.Difference(Shirt, new byte[] { 1, 2, 3 }), Is.Not.Null);
            Assert.That(OutfitCompare.Difference(Shirt, Array.Empty<byte>()), Is.Not.Null);
        }

        /// <summary>The generated text files a CRLF checkout would damage: everything the generator writes except the textures, and the parameter file it reads.</summary>
        private static IEnumerable<string> GeneratedTextFiles(string bin, string parameterFile)
        {
            foreach (OutfitFile file in Everything.Where(f => !f.Path.EndsWith(".jp2", StringComparison.Ordinal)))
                yield return Path.Combine(bin, file.Path.Replace('/', Path.DirectorySeparatorChar));
            yield return parameterFile;
        }

        private static List<string> WithCarriageReturns(IEnumerable<string> files)
        {
            return files.Where(f => File.ReadAllBytes(f).Contains((byte)'\r')).ToList();
        }

        [Test]
        public void TheCheckerFindsACarriageReturn()
        {
            string dir = Path.Combine(Path.GetTempPath(), "starter-outfit-cr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string clean = Path.Combine(dir, "clean.dat");
                string dirty = Path.Combine(dir, "dirty.dat");
                File.WriteAllText(clean, "a\nb\n");
                File.WriteAllText(dirty, "a\r\nb\r\n");

                Assert.That(WithCarriageReturns(new[] { clean, dirty }), Is.EqualTo(new[] { dirty }));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public void NoGeneratedTextFileInTheTreeHasACarriageReturn()
        {
            List<string> bad = WithCarriageReturns(GeneratedTextFiles(Repo.Bin, Repo.ParameterFile));

            Assert.That(bad, Is.Empty, "These generated files have CR (CRLF) line endings, which a regeneration does not write: a checkout converted them. "
                + "The repository's .gitattributes marks them eol=lf; a clone made before that rule, or a tool that ignores it, needs: git add --renormalize . and a fresh checkout. Files: " + string.Join(", ", bad));
        }

        [Test]
        public void GitattributesPinsTheGeneratedFilesToLfAndTheTexturesToBinary()
        {
            string[] lines = File.ReadAllLines(Repo.FromRoot(".gitattributes")).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal)).ToArray();

            Assert.That(lines.Any(l => l.StartsWith("bin/assets/StarterOutfitAssetSet/", StringComparison.Ordinal) && l.Contains("eol=lf")), Is.True, "asset set text files: eol=lf");
            Assert.That(lines.Any(l => l.StartsWith("bin/assets/StarterOutfitAssetSet/", StringComparison.Ordinal) && l.Contains(".jp2") && l.Contains("-text")), Is.True, "textures: -text");
            Assert.That(lines.Any(l => l.StartsWith("bin/inventory/InitialOutfitsLibrary/", StringComparison.Ordinal) && l.Contains("eol=lf")), Is.True, "library XML: eol=lf");
            Assert.That(lines.Any(l => l.StartsWith("deploy/starter-outfit/", StringComparison.Ordinal) && l.Contains("eol=lf")), Is.True, "the parameter file: eol=lf");
        }
    }
}
