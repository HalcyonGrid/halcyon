using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.LightShare;
using NUnit.Framework;
using SkiaSharp;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The water normal map of Halcyon's default water is Halcyon's own (handoff brief 100, item 6): a tangent-space normal map of soft overlapping waves, drawn by <see cref="WaterTextures"/> from nothing but
    /// the pixel's position (periodic noise, so it tiles), stored under Halcyon's own id and never under the id a viewer has built in for its default water. The tests check what a viewer's water shader needs of
    /// it (a unit normal in the three colour channels, leaning only a little, the same at the left and right edges and at the top and bottom, so that it repeats without a seam), that the shipped file is what the code
    /// draws and is in the layout a viewer decodes, and pin a hash of the picture so that a change of the generator is deliberate.
    /// </summary>
    [TestFixture]
    public class WaterTexturesTests
    {
        private static string Assets([CallerFilePath] string thisFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", "..", "bin", "assets"));
        }

        private static bool Updating { get { return Environment.GetEnvironmentVariable("HALCYON_UPDATE_ENVIRONMENT_ASSETS") == "1"; } }

        private static string Presets() { return Path.Combine(Assets(), "EnvironmentPresetsAssetSet"); }

        private static string NormalFile() { return Path.Combine(Presets(), "water-normal.j2c"); }

        /// <summary>Halcyon's own id of the water normal map (DefaultEnvironments.WaterNormalMap, the version 5 name <c>texture:water-normal:1</c>); the water settings name it.</summary>
        private const string NormalId = "60c1bc21-3363-5e73-a52b-06e527c48a78";

        /// <summary>The id a viewer has built in for its default water normal map: nothing Halcyon ships may name or store it (ViewerBuiltInTextureIdsTests).</summary>
        private const string ViewerWaterId = "822ded49-9a6c-f61c-cb89-6df54f42cdf4";

        private static string Hash(SKBitmap bitmap) { return Convert.ToHexString(SHA256.HashData(bitmap.Bytes)).ToLowerInvariant(); }

        private static string FileHash(string path) { return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(); }

        /// <summary>The normal a pixel holds, the way a viewer's shader reads it: each channel from 0..255 to -1..1.</summary>
        private static (double X, double Y, double Z) NormalOf(SKColor c)
        {
            return (c.Red / 127.5 - 1, c.Green / 127.5 - 1, c.Blue / 127.5 - 1);
        }

        [Test]
        public void TheNormalMapIsTheSameEveryTimeAStatedSizeAndOpaqueRgb()
        {
            using (SKBitmap a = WaterTextures.NormalMap())
            using (SKBitmap b = WaterTextures.NormalMap())
            {
                Assert.That(a.Bytes, Is.EqualTo(b.Bytes));
                Assert.That(a.Width, Is.EqualTo(256));
                Assert.That(a.Height, Is.EqualTo(256));
                Assert.That(WaterTextures.Size, Is.EqualTo(256));
                Assert.That(a.AlphaType, Is.EqualTo(SKAlphaType.Opaque), "the old file this replaces held three components, red green and blue: a normal map has no alpha");
            }

            Assert.That(WaterTextures.NormalMapFile(), Is.EqualTo(WaterTextures.NormalMapFile()));
        }

        [Test]
        public void EveryPixelIsAUnitNormalThatLeansOnlyALittleSoTheWaterIsCalm()
        {
            using (SKBitmap map = WaterTextures.NormalMap())
            {
                double sumX = 0, sumY = 0, sumSlopeSquares = 0, worstLength = 0, minZ = 1, maxSlope = 0;
                int n = map.Width;
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        var (nx, ny, nz) = NormalOf(map.GetPixel(x, y));
                        worstLength = Math.Max(worstLength, Math.Abs(Math.Sqrt(nx * nx + ny * ny + nz * nz) - 1));
                        minZ = Math.Min(minZ, nz);
                        sumX += nx; sumY += ny;
                        double slope = Math.Sqrt(nx * nx + ny * ny) / nz;   // the rise over the run: the tangent of the angle the surface leans
                        sumSlopeSquares += slope * slope;
                        maxSlope = Math.Max(maxSlope, slope);
                    }

                int pixels = n * n;
                Assert.That(worstLength, Is.LessThan(0.02), "a unit vector, to the accuracy of eight bits a channel");
                Assert.That(minZ, Is.GreaterThan(0.8), "no pixel leans more than about 37 degrees: calm, not choppy");
                Assert.That(Math.Abs(sumX / pixels), Is.LessThan(0.01), "the waves lean as much one way as the other, so the water as a whole is level");
                Assert.That(Math.Abs(sumY / pixels), Is.LessThan(0.01));
                Assert.That(Math.Sqrt(sumSlopeSquares / pixels), Is.InRange(0.10, 0.20), "the typical lean is a few degrees (about 0.15 rise over run)");
                Assert.That(maxSlope, Is.LessThan(0.75));
            }
        }

        [Test]
        public void TheMapTilesWithNoSeamBetweenTheEdgesAndNotTooNoisy()
        {
            using (SKBitmap map = WaterTextures.NormalMap())
            {
                int n = map.Width;
                double seamX = 0, seamY = 0, stepX = 0, stepY = 0;
                for (int i = 0; i < n; i++)
                {
                    seamX += Distance(map.GetPixel(0, i), map.GetPixel(n - 1, i));
                    seamY += Distance(map.GetPixel(i, 0), map.GetPixel(i, n - 1));
                    for (int j = 0; j < n - 1; j++)
                    {
                        stepX += Distance(map.GetPixel(j, i), map.GetPixel(j + 1, i));
                        stepY += Distance(map.GetPixel(i, j), map.GetPixel(i, j + 1));
                    }
                }

                seamX /= n; seamY /= n;
                stepX /= n * (n - 1.0); stepY /= n * (n - 1.0);
                Assert.That(stepX, Is.LessThan(6), "soft waves: neighbouring pixels differ by a few levels in all three channels together (noise would be tens), not at random");
                Assert.That(stepY, Is.LessThan(6));
                Assert.That(seamX, Is.LessThan(stepX * 1.5 + 0.5), "the right edge runs on into the left edge as any two neighbouring columns do");
                Assert.That(seamY, Is.LessThan(stepY * 1.5 + 0.5), "and the bottom into the top");
            }
        }

        private static double Distance(SKColor a, SKColor b)
        {
            return Math.Abs(a.Red - b.Red) + Math.Abs(a.Green - b.Green) + Math.Abs(a.Blue - b.Blue);
        }

        [Test]
        public void TheWavesAreSoftAndOverlappingNotARegularPatternAndNotOneStripe()
        {
            // Overlapping waves of several sizes: the picture has structure at the large scale (a stretch of tens of pixels leans one way) and at the small, and no repeat inside the tile (the left half is not the right half).
            using (SKBitmap map = WaterTextures.NormalMap())
            {
                int n = map.Width;
                double sameHalf = 0, sameQuarter = 0;
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n / 2; x++)
                        sameHalf += Distance(map.GetPixel(x, y), map.GetPixel(x + n / 2, y));
                for (int y = 0; y < n / 2; y++)
                    for (int x = 0; x < n; x++)
                        sameQuarter += Distance(map.GetPixel(x, y), map.GetPixel(x, y + n / 2));

                Assert.That(sameHalf / (n * n / 2.0), Is.GreaterThan(8), "the tile does not repeat itself inside");
                Assert.That(sameQuarter / (n * n / 2.0), Is.GreaterThan(8));

                // Both directions vary: the lean in x and in y each has a spread across the picture.
                double sx = 0, sy = 0;
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                    {
                        var (nx, ny, _) = NormalOf(map.GetPixel(x, y));
                        sx += nx * nx; sy += ny * ny;
                    }

                Assert.That(Math.Sqrt(sx / (n * n)), Is.GreaterThan(0.06));
                Assert.That(Math.Sqrt(sy / (n * n)), Is.GreaterThan(0.06));
            }
        }

        [Test]
        public void TheShippedFileIsWhatTheCodeDrawsAndTheListNamesTheOwnId()
        {
            if (Updating)
                File.WriteAllBytes(NormalFile(), WaterTextures.NormalMapFile());

            using (SKBitmap drawn = WaterTextures.NormalMap())
            using (SKBitmap shipped = J2K.Decode(File.ReadAllBytes(NormalFile())))
            {
                Assert.That(shipped.Width, Is.EqualTo(drawn.Width));
                Assert.That(shipped.Height, Is.EqualTo(drawn.Height));
                for (int y = 0; y < drawn.Height; y++)
                    for (int x = 0; x < drawn.Width; x++)
                    {
                        SKColor a = shipped.GetPixel(x, y), b = drawn.GetPixel(x, y);
                        int worst = Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));
                        Assert.That(worst, Is.LessThanOrEqualTo(1), "(" + x + "," + y + "): HALCYON_UPDATE_ENVIRONMENT_ASSETS=1 rewrites the file; a changed asset needs a new id");
                    }
            }

            ConfigSource list = SectionXmlFile.Read(Path.Combine(Presets(), "EnvironmentPresetsAssetSet.xml"));
            IConfig section = list.Configs.Cast<IConfig>().Single(c => c.GetString("assetID", "") == NormalId);
            Assert.That(section.GetString("name", ""), Is.EqualTo("Halcyon Water Normal Map"));
            Assert.That(section.GetInt("assetType", -1), Is.EqualTo(0), "a texture");
            Assert.That(section.GetString("fileName", ""), Is.EqualTo("water-normal.j2c"));
            Assert.That(DefaultEnvironments.WaterNormalMap.ToString(), Is.EqualTo(NormalId));
        }

        [Test]
        public void NothingIsStoredUnderTheIdAViewerHasBuiltInForItsWater()
        {
            ConfigSource textures = SectionXmlFile.Read(Path.Combine(Assets(), "TexturesAssetSet", "TexturesAssetSet.xml"));
            Assert.That(textures.Configs.Cast<IConfig>().Any(c => c.GetString("assetID", "").Equals(ViewerWaterId, StringComparison.OrdinalIgnoreCase)), Is.False);
            Assert.That(File.Exists(Path.Combine(Assets(), "TexturesAssetSet", ViewerWaterId + ".j2c")), Is.False, "the file is gone");
            Assert.That(DefaultEnvironments.WaterNormalMap.ToString(), Is.Not.EqualTo(ViewerWaterId));
        }

        [Test]
        public void TheShippedFileIsInTheLayoutAViewerReadsAndDecodesAtEveryDiscardLevel()
        {
            // docs/aperture/api.md, "The JPEG 2000 layout a viewer reads": a bare codestream, LRCP, 5 levels, 64 by 64 blocks, 5 layers, three components (as the file it replaces), the 9/7 filter.
            AssertLayout(File.ReadAllBytes(NormalFile()));
            AssertLayout(WaterTextures.NormalMapFile());

            byte[] bytes = File.ReadAllBytes(NormalFile());
            for (int discard = 0; discard <= 5; discard++)
            {
                int expected = Math.Max(1, (256 + (1 << discard) - 1) >> discard);
                Assert.That(J2K.TryDecodeReduced(bytes, discard, out int w, out int h), Is.True, "at discard " + discard);
                Assert.That(w, Is.EqualTo(expected));
                Assert.That(h, Is.EqualTo(expected));
            }
        }

        private static void AssertLayout(byte[] file)
        {
            Assert.That(file[..4], Is.EqualTo(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }), "a bare codestream starts with SOC and SIZ, no JP2 box");
            Assert.That(J2KLayout.TryRead(file, out J2KLayout layout), Is.True);
            Assert.That(layout.Wrapped, Is.False);
            Assert.That(layout.Progression, Is.EqualTo(J2KProgression.LRCP));
            Assert.That(layout.DecompositionLevels, Is.EqualTo(5));
            Assert.That(layout.CodeBlockWidth, Is.EqualTo(64));
            Assert.That(layout.CodeBlockHeight, Is.EqualTo(64));
            Assert.That(layout.Layers, Is.EqualTo(5));
            Assert.That(layout.Components, Is.EqualTo(3));
            Assert.That(layout.Reversible, Is.False);
            Assert.That(layout.Width, Is.EqualTo(256));
            Assert.That(layout.Height, Is.EqualTo(256));
            Assert.That(layout.TileWidth, Is.GreaterThanOrEqualTo(layout.Width), "one tile");
        }

        [Test]
        public void TheShippedImageIsPinnedByHash()
        {
            // The picture uses only addition, subtraction, multiplication, division, square roots and floor, which every machine rounds the same, so the pixels are the same everywhere; the file is pinned by the hash of its
            // bytes (a lossy file's bytes can differ with the encoder's floating point, so a regeneration is compared by decoding, above). A change of the generator changes a hash on purpose: update it, and give the
            // changed asset a new id (an asset store never replaces one).
            using (SKBitmap map = WaterTextures.NormalMap())
                Assert.That(Hash(map), Is.EqualTo(Pinned.Picture), "picture");
            Assert.That(FileHash(NormalFile()), Is.EqualTo(Pinned.File), "file");
        }

        private static class Pinned
        {
            public const string Picture = "8bdc77b63d134f575444259a45938e6e1982808948dc640d3d0136c87835f348";
            public const string File = "a507c3003b2b3b839eed8ed90feb1776b1c0366bf43623a0910c7e8111eded97";
        }
    }
}
