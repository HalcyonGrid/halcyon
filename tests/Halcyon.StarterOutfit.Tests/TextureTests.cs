using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.StarterOutfit;
using NUnit.Framework;
using SkiaSharp;

namespace Halcyon.StarterOutfit.Tests
{
    /// <summary>
    /// The two clothing textures decoded as a viewer would (the one JPEG 2000 entry point): the right size, opaque, not blank, with a weave, with the trim where the
    /// parameters put it. Whether they sit right on the avatar needs a viewer (docs/starter-outfit.md).
    /// </summary>
    [TestFixture]
    public class TextureTests
    {
        private static readonly AvatarModel Model = AvatarModel.Load();
        private static readonly OutfitSettings Settings = OutfitSettings.Load(Repo.ParameterFile, Model);
        private static readonly IReadOnlyList<OutfitFile> Files = OutfitBuilder.Textures(Settings);

        private static SKBitmap Decode(IReadOnlyList<OutfitFile> files, string name)
        {
            return J2K.Decode(files.Single(f => f.Path.EndsWith("/" + name, StringComparison.Ordinal)).Bytes);
        }

        private static SKBitmap Shirt => Decode(Files, "starter_shirt.jp2");
        private static SKBitmap Pants => Decode(Files, "starter_pants.jp2");

        private static double Luma(SKColor c) => 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;

        private static (double r, double g, double b) Mean(SKBitmap bitmap, int x0, int y0, int w, int h)
        {
            double r = 0, g = 0, b = 0;
            for (int y = y0; y < y0 + h; y++)
            {
                for (int x = x0; x < x0 + w; x++)
                {
                    SKColor c = bitmap.GetPixel(x, y);
                    r += c.Red;
                    g += c.Green;
                    b += c.Blue;
                }
            }

            double n = w * h;
            return (r / n, g / n, b / n);
        }

        private static IEnumerable<(int x, int y)> Pixels(SKBitmap bitmap, int x0, int y0, int w, int h)
        {
            for (int y = y0; y < y0 + h; y++)
            {
                for (int x = x0; x < x0 + w; x++)
                    yield return (x, y);
            }
        }

        private static int Near(SKBitmap bitmap, Rgb colour, int x0, int y0, int w, int h, int tolerance = 28)
        {
            return Pixels(bitmap, x0, y0, w, h).Count(p =>
            {
                SKColor c = bitmap.GetPixel(p.x, p.y);
                return Math.Abs(c.Red - colour.R) <= tolerance && Math.Abs(c.Green - colour.G) <= tolerance && Math.Abs(c.Blue - colour.B) <= tolerance;
            });
        }

        [Test]
        public void BothTexturesAreFiveHundredTwelveSquareAndOpaque()
        {
            foreach (SKBitmap bitmap in new[] { Shirt, Pants })
            {
                Assert.That(bitmap.Width, Is.EqualTo(512));
                Assert.That(bitmap.Height, Is.EqualTo(512));

                // No alpha problem: either the image has no alpha channel or every pixel is fully opaque (a clothing layer with holes in it would show the skin through).
                if (bitmap.AlphaType != SKAlphaType.Opaque)
                    Assert.That(Pixels(bitmap, 0, 0, 512, 512).All(p => bitmap.GetPixel(p.x, p.y).Alpha == 255), Is.True, "every pixel is opaque");
            }
        }

        [Test]
        public void NeitherTextureIsBlankAndEachHasItsMainColour()
        {
            (SKBitmap bitmap, Rgb main)[] cases = { (Shirt, Settings.ShirtTexture.Main), (Pants, Settings.PantsTexture.Main) };
            foreach ((SKBitmap bitmap, Rgb main) in cases)
            {
                double[] lumas = Pixels(bitmap, 0, 0, 512, 512).Select(p => Luma(bitmap.GetPixel(p.x, p.y))).ToArray();
                double mean = lumas.Average();
                double deviation = Math.Sqrt(lumas.Select(l => (l - mean) * (l - mean)).Average());
                int colours = Pixels(bitmap, 0, 0, 512, 512).Select(p => bitmap.GetPixel(p.x, p.y)).Distinct().Count();

                Assert.That(deviation, Is.GreaterThan(3.0), "pattern variance (standard deviation of the brightness, of 255)");
                Assert.That(colours, Is.GreaterThan(200), "many distinct colours, not a flat fill or a two-tone");

                (double r, double g, double b) = Mean(bitmap, 0, 0, 512, 512);
                Assert.That(r, Is.EqualTo(main.R).Within(16), "average red is the main colour's");
                Assert.That(g, Is.EqualTo(main.G).Within(16), "average green");
                Assert.That(b, Is.EqualTo(main.B).Within(16), "average blue");
            }
        }

        [Test]
        public void TheClothShowsAWeaveAtTheThreadScale()
        {
            // In a plain patch of cloth (the middle of the front torso, the middle of a trouser leg) neighbouring pixels differ at the thread scale.
            foreach (SKBitmap bitmap in new[] { Shirt, Pants })
            {
                double sum = 0;
                int n = 0;
                foreach ((int x, int y) in Pixels(bitmap, 90, 120, 60, 60))
                {
                    sum += Math.Abs(Luma(bitmap.GetPixel(x, y)) - Luma(bitmap.GetPixel(x + 1, y)));
                    n++;
                }

                Assert.That(sum / n, Is.GreaterThan(0.8), "mean brightness step between neighbouring pixels");
            }
        }

        [Test]
        public void TheShirtHasItsTrimAtTheCuffsAndTheCollar()
        {
            SKBitmap shirt = Shirt;
            Rgb trim = Settings.ShirtTexture.Trim;

            // The arms are the bottom 192 rows of the layout; the collars are the top rows around the front neck (x about 130) and the back neck (x about 389).
            Assert.That(Near(shirt, trim, 0, 316, 512, 196), Is.GreaterThan(1500), "cuff bands on both arms");
            Assert.That(Near(shirt, trim, 40, 0, 180, 50) + Near(shirt, trim, 300, 0, 180, 50), Is.GreaterThan(400), "collar bands at both necks");
            Assert.That(Near(shirt, trim, 40, 150, 180, 100), Is.EqualTo(0), "no trim colour in the plain cloth of the torso");
        }

        [Test]
        public void TheCuffMovesWithTheSleeveLength()
        {
            string longer = Repo.ParameterText;
            Assert.That(longer, Does.Contain("sleeve_length_800 = 0.9"));
            string shorter = longer.Replace("sleeve_length_800 = 0.9", "sleeve_length_800 = 0.6");
            IReadOnlyList<OutfitFile> shortFiles = OutfitBuilder.Textures(OutfitSettings.Parse(shorter, Model));

            double Centroid(SKBitmap bitmap)
            {
                List<(int x, int y)> hits = Pixels(bitmap, 0, 316, 512, 196).Where(p =>
                {
                    SKColor c = bitmap.GetPixel(p.x, p.y);
                    Rgb t = Settings.ShirtTexture.Trim;
                    return Math.Abs(c.Red - t.R) <= 28 && Math.Abs(c.Green - t.G) <= 28 && Math.Abs(c.Blue - t.B) <= 28;
                }).ToList();
                return hits.Average(p => p.x);
            }

            double longX = Centroid(Shirt);
            double shortX = Centroid(Decode(shortFiles, "starter_shirt.jp2"));
            Assert.That(longX - shortX, Is.GreaterThan(60), "the cuff of a 0.9 sleeve is further along the arm than the cuff of a 0.6 sleeve");
        }

        [Test]
        public void TheTrousersHaveAWaistbandAndAHemInTheStitchColour()
        {
            SKBitmap pants = Pants;
            Rgb stitch = Settings.PantsTexture.Stitch;

            Assert.That(Near(pants, stitch, 0, 0, 440, 60), Is.GreaterThan(400), "stitching at the waistband");
            Assert.That(Near(pants, stitch, 0, 380, 440, 132), Is.GreaterThan(400), "stitching at the hem");
            Assert.That(Near(pants, stitch, 20, 150, 400, 150), Is.EqualTo(0), "none in the plain cloth of the legs");
        }

        [Test]
        public void TheWaistbandMovesWithTheWaistHeight()
        {
            string text = Repo.ParameterText;
            Assert.That(text, Does.Contain("waist_height_814 = 0.7"));
            IReadOnlyList<OutfitFile> low = OutfitBuilder.Textures(OutfitSettings.Parse(text.Replace("waist_height_814 = 0.7", "waist_height_814 = 0.45"), Model));

            double Top(SKBitmap bitmap)
            {
                Rgb s = Settings.PantsTexture.Stitch;
                return Pixels(bitmap, 0, 0, 440, 120).Where(p =>
                {
                    SKColor c = bitmap.GetPixel(p.x, p.y);
                    return Math.Abs(c.Red - s.R) <= 28 && Math.Abs(c.Green - s.G) <= 28 && Math.Abs(c.Blue - s.B) <= 28;
                }).Min(p => p.y);
            }

            Assert.That(Top(Decode(low, "starter_pants.jp2")), Is.GreaterThan(Top(Pants) + 5), "a lower waist puts the waistband lower in the layout");
        }

        [Test]
        public void TheFilesAreSmallEnoughToCheckIn()
        {
            foreach (OutfitFile file in Files)
                Assert.That(file.Bytes.Length, Is.LessThan(450 * 1024), file.Path);
        }

        [Test]
        public void ARegenerationWritesTheSameBytes()
        {
            IReadOnlyList<OutfitFile> again = OutfitBuilder.Textures(Settings);

            for (int i = 0; i < Files.Count; i++)
                Assert.That(again[i].Bytes, Is.EqualTo(Files[i].Bytes), Files[i].Path);
        }

        /// <summary>
        /// A viewer's JPEG 2000 reader opens a bare codestream and nothing else (its OpenJPEG wrapper creates a raw codestream decoder, so a JP2 file does not decode and the texture shows as the grey placeholder):
        /// the textures are written, and checked in, as a bare codestream, LRCP, 5 levels, 64 by 64 blocks, 5 layers, the irreversible 9/7 (docs/aperture/api.md, "The JPEG 2000 layout a viewer reads").
        /// </summary>
        private static void AssertViewerLayout(byte[] bytes, string what)
        {
            Assert.That(bytes[..4], Is.EqualTo(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }), what + ": bare codestream");
            Assert.That(J2KLayout.TryRead(bytes, out J2KLayout layout), Is.True, what);
            Assert.That(layout.Wrapped, Is.False, what);
            Assert.That(layout.Progression, Is.EqualTo(J2KProgression.LRCP), what);
            Assert.That(layout.DecompositionLevels, Is.EqualTo(5), what);
            Assert.That(layout.CodeBlockWidth, Is.EqualTo(64), what);
            Assert.That(layout.CodeBlockHeight, Is.EqualTo(64), what);
            Assert.That(layout.Layers, Is.EqualTo(5), what);
            Assert.That(layout.Components, Is.EqualTo(3), what + ": opaque");
            Assert.That(layout.Reversible, Is.False, what);
            Assert.That(layout.Width, Is.EqualTo(512), what);
            Assert.That(layout.Height, Is.EqualTo(512), what);
            for (int discard = 0; discard <= 5; discard++)
            {
                Assert.That(J2K.TryDecodeReduced(bytes, discard, out int w, out int h), Is.True, what + " at discard " + discard);
                Assert.That(w, Is.EqualTo(512 >> discard), what + " at discard " + discard);
                Assert.That(h, Is.EqualTo(512 >> discard), what + " at discard " + discard);
            }
        }

        [Test]
        public void TheGeneratedTexturesAreInTheLayoutAViewerReads()
        {
            foreach (OutfitFile file in Files)
                AssertViewerLayout(file.Bytes, file.Path);
        }

        [Test]
        public void TheCheckedInTexturesAreInTheLayoutAViewerReadsToo()
        {
            foreach (string name in new[] { "starter_shirt.jp2", "starter_pants.jp2" })
                AssertViewerLayout(System.IO.File.ReadAllBytes(Repo.FromRoot("bin", "assets", "StarterOutfitAssetSet", name)), name);
        }
    }
}
