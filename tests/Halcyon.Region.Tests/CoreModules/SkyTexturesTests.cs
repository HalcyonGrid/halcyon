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
    /// The sky textures a viewer asks for by ids of its own are Halcyon's: the halo, the rainbow and the star bloom are drawn by <see cref="SkyTextures"/> from nothing but the pixel's position, so they
    /// carry no licence; the moon image is two orthographic views (the near side and the far side) of NASA's public-domain CGI Moon Kit colour map, projected by <see cref="SkyTextures.TwoMoons"/>
    /// (docs/asset-provenance.md says where it comes from and under which terms). The tests check what the viewer's shaders need of each, that the shipped files are what the code draws, and pin a hash of
    /// each image so that a change of the generator is deliberate.
    /// </summary>
    [TestFixture]
    public class SkyTexturesTests
    {
        private static string Assets([CallerFilePath] string thisFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", "..", "bin", "assets"));
        }

        private static bool Updating { get { return Environment.GetEnvironmentVariable("HALCYON_UPDATE_ENVIRONMENT_ASSETS") == "1"; } }

        private static string Presets() { return Path.Combine(Assets(), "EnvironmentPresetsAssetSet"); }

        private static string BloomFile() { return Path.Combine(Presets(), "bloom.j2c"); }

        /// <summary>Halcyon's own ids of the star bloom, the halo and the rainbow (DefaultEnvironments); the skies name them.</summary>
        private const string BloomId = "22b8a443-20a6-52e1-9c6e-3b6ee897e5eb";

        /// <summary>The halo and the rainbow, under Halcyon's own ids. Lossless, so the decoded file is the drawn picture.</summary>
        private static readonly (string Name, string Id, string File, Func<SKBitmap> Draw, Func<byte[]> Encode)[] Shipped =
        {
            ("Halcyon Sky Halo", "6b75aad1-9104-5419-9b0e-5dfb90faa342", "halo.j2c", SkyTextures.Halo, SkyTextures.HaloFile),
            ("Halcyon Sky Rainbow", "fe784f4a-c6c3-57bf-933c-d5668547eb84", "rainbow.j2c", SkyTextures.Rainbow, SkyTextures.RainbowFile),
        };

        /// <summary>Halcyon's own moon id (DefaultEnvironments.MoonTexture): the two-disc moon is stored in the texture set as moon.jp2 (a bare codestream, as every texture here).</summary>
        private const string MoonId = "ec4b9f0b-d008-45c6-96a4-01dd947ac621";
        private static string MoonPath() { return Path.Combine(Assets(), "TexturesAssetSet", "moon.jp2"); }

        /// <summary>
        /// The source map: NASA Scientific Visualization Studio, CGI Moon Kit (ID 4720), lroc_color_2k.jpg (2048x1024, the 2025 colour map, equirectangular, centred on 0 degrees longitude), which is not in the
        /// repository. Download it from https://svs.gsfc.nasa.gov/vis/a000000/a004700/a004720/lroc_color_2k.jpg and run <see cref="TheMoonFileIsWhatTheProjectionOfTheNasaMapGives"/> with HALCYON_MOON_MAP
        /// set to its path (and HALCYON_UPDATE_ENVIRONMENT_ASSETS=1 to rewrite the shipped file); without the variable that test is skipped.
        /// </summary>
        private const string MoonMapSha256 = "f7130a1822681fa7512d7dcfd40db8c10b9ba4f06777910348698260ed7a2170";
        private const long MoonMapBytes = 457942;

        private static string Hash(SKBitmap bitmap)
        {
            return Convert.ToHexString(SHA256.HashData(bitmap.Bytes)).ToLowerInvariant();
        }

        /// <summary>The viewer's texture coordinate v of an image row: row 0 is the top of the picture, which a viewer maps to v = 1.</summary>
        private static double V(SKBitmap b, int row) { return 1.0 - (row + 0.5) / b.Height; }

        private static int RowOf(SKBitmap b, double v) { return Math.Max(0, Math.Min(b.Height - 1, (int)Math.Round((1.0 - v) * b.Height - 0.5))); }

        private static double Lum(SKColor c) { return (0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue) / 255.0; }

        [Test]
        public void EveryDrawnTextureIsTheSameEveryTimeAndAStatedSize()
        {
            foreach (var draw in new Func<SKBitmap>[] { SkyTextures.Halo, SkyTextures.Rainbow, SkyTextures.Bloom })
            {
                using (SKBitmap a = draw())
                using (SKBitmap b = draw())
                {
                    Assert.That(a.Bytes, Is.EqualTo(b.Bytes));
                    Assert.That(a.Width, Is.EqualTo(256));
                    Assert.That(a.Height, Is.EqualTo(256));
                    Assert.That(a.AlphaType, Is.EqualTo(SKAlphaType.Unpremul), "straight alpha, so a pixel of no coverage keeps its colour");
                }
            }
        }

        private static SKBitmap ShippedMoon() { return J2K.Decode(File.ReadAllBytes(MoonPath())); }

        // The layout the owner asked for: one image, a large disc low on the left and a small one high on the right, on nothing.
        private const int MoonSize = 512, BigX = 200, BigY = 312, BigRadius = 180, SmallX = 420, SmallY = 92, SmallRadius = 77;

        [Test]
        public void TheMoonImageHoldsTwoDiscsOnNothingALargeOneAndASmallOne()
        {
            // moonF.glsl discards a pixel whose alpha is at most 2/255, multiplies the rest by the moon's brightness and blends by alpha: so outside the discs the alpha is 0 and inside it is 1, with a soft edge.
            using (SKBitmap moon = ShippedMoon())
            {
                Assert.That(moon.Width, Is.EqualTo(MoonSize));
                Assert.That(moon.Height, Is.EqualTo(MoonSize));
                foreach (var corner in new[] { (0, 0), (MoonSize - 1, 0), (0, MoonSize - 1), (MoonSize - 1, MoonSize - 1) })
                    Assert.That(moon.GetPixel(corner.Item1, corner.Item2).Alpha, Is.LessThanOrEqualTo(2), "the file is the 9/7 at a fine step, so a clear pixel may be a level or two off; the shader discards 2/255 and less");
                Assert.That(moon.GetPixel(BigX, BigY).Alpha, Is.GreaterThanOrEqualTo(253));
                Assert.That(moon.GetPixel(SmallX, SmallY).Alpha, Is.GreaterThanOrEqualTo(253));

                // The bounding box of each disc: a pixel within the small disc's reach is the small one's, any other the large one's (they do not touch).
                int[] box = { MoonSize, MoonSize, -1, -1, MoonSize, MoonSize, -1, -1 };
                int bigOpaque = 0, smallOpaque = 0;
                for (int y = 0; y < MoonSize; y++)
                    for (int x = 0; x < MoonSize; x++)
                    {
                        if (moon.GetPixel(x, y).Alpha < 128)
                            continue;
                        bool big = (x - SmallX) * (x - SmallX) + (y - SmallY) * (y - SmallY) > (SmallRadius + 3) * (SmallRadius + 3);
                        int o = big ? 0 : 4;
                        box[o] = Math.Min(box[o], x); box[o + 1] = Math.Min(box[o + 1], y); box[o + 2] = Math.Max(box[o + 2], x); box[o + 3] = Math.Max(box[o + 3], y);
                        if (big) bigOpaque++; else smallOpaque++;
                    }

                Assert.That(box[2] - box[0] + 1, Is.EqualTo(2 * BigRadius).Within(2), "the large disc is about 70 percent of the width");
                Assert.That(box[3] - box[1] + 1, Is.EqualTo(2 * BigRadius).Within(2));
                Assert.That((box[0] + box[2]) / 2.0, Is.EqualTo(BigX).Within(1.5));
                Assert.That((box[1] + box[3]) / 2.0, Is.EqualTo(BigY).Within(1.5), "low");
                Assert.That(box[6] - box[4] + 1, Is.EqualTo(2 * SmallRadius).Within(2), "the small one about 30 percent");
                Assert.That(box[7] - box[5] + 1, Is.EqualTo(2 * SmallRadius).Within(2));
                Assert.That((box[4] + box[6]) / 2.0, Is.EqualTo(SmallX).Within(1.5), "to the right");
                Assert.That((box[5] + box[7]) / 2.0, Is.EqualTo(SmallY).Within(1.5), "and high");
                Assert.That(bigOpaque, Is.EqualTo(Math.PI * BigRadius * BigRadius).Within(0.02 * Math.PI * BigRadius * BigRadius), "round");
                Assert.That(smallOpaque, Is.EqualTo(Math.PI * SmallRadius * SmallRadius).Within(0.03 * Math.PI * SmallRadius * SmallRadius), "round");

                // A soft edge: pixels of partial coverage in a ring one or two pixels wide, around both.
                int partial = 0;
                for (int y = 0; y < MoonSize; y++)
                    for (int x = 0; x < MoonSize; x++)
                        if (moon.GetPixel(x, y).Alpha is > 4 and < 251)
                            partial++;
                Assert.That(partial, Is.InRange(600, 3000));

                // Nothing between them.
                Assert.That(moon.GetPixel(300, 110).Alpha, Is.LessThanOrEqualTo(2));
            }
        }

        [Test]
        public void TheLargeMoonIsTheNearSideAndTheSmallOneTheFarSideBothShadedLikeSpheres()
        {
            using (SKBitmap moon = ShippedMoon())
            {
                (double Mean, double Deviation) Stats(int cx, int cy, int radius, double from, double to)
                {
                    double sum = 0, squares = 0; int count = 0;
                    for (int y = cy - radius; y <= cy + radius; y++)
                        for (int x = cx - radius; x <= cx + radius; x++)
                        {
                            double r = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / radius;
                            if (r < from || r > to)
                                continue;
                            double l = Lum(moon.GetPixel(x, y));
                            sum += l; squares += l * l; count++;
                        }
                    double mean = sum / count;
                    return (mean, Math.Sqrt(Math.Max(0, squares / count - mean * mean)));
                }

                var near = Stats(BigX, BigY, BigRadius, 0, 0.9);
                var far = Stats(SmallX, SmallY, SmallRadius, 0, 0.9);
                Assert.That(near.Mean, Is.InRange(0.35, 0.9), "a pale grey, not black");
                Assert.That(far.Mean, Is.InRange(0.35, 0.95));
                Assert.That(near.Deviation, Is.GreaterThan(0.04), "the maria and the craters make the surface vary");
                Assert.That(far.Deviation, Is.GreaterThan(0.015));

                // The near side has the dark seas (the maria); the far side has almost none and is lighter.
                Assert.That(far.Mean - near.Mean, Is.GreaterThan(0.02), "the far side is the lighter, the near side the darker");

                // Limb darkening: the rim of each disc is darker than the middle.
                Assert.That(Stats(BigX, BigY, BigRadius, 0.88, 0.97).Mean, Is.LessThan(near.Mean * 0.93));
                Assert.That(Stats(SmallX, SmallY, SmallRadius, 0.88, 0.97).Mean, Is.LessThan(far.Mean * 0.93));
            }
        }

        [Test]
        public void TheHaloIsARingOfLightAtTwentyTwoDegreesAndNothingNearTheSunOrAcrossTheSky()
        {
            // skyF.glsl reads halo_map at (0, v), v = sqrt(1 - d * d), d the cosine of the angle to the sun clamped to 0.1 .. 1: v is the sine of the angle, so a 22 degree ring is at v = 0.375.
            // The colour is added to the sky, so the picture is black where there is no halo, and a pixel for the whole of the far sky (d <= 0.1 reads v = 0.995).
            using (SKBitmap halo = SkyTextures.Halo())
            {
                double peak = 0; int peakRow = 0;
                for (int y = 0; y < halo.Height; y++)
                {
                    double l = Lum(halo.GetPixel(0, y));
                    if (l > peak) { peak = l; peakRow = y; }
                }

                Assert.That(V(halo, peakRow), Is.EqualTo(Math.Sin(22 * Math.PI / 180)).Within(0.02), "a ring at 22 degrees");
                Assert.That(peak, Is.InRange(0.6, 1.0), "bright enough to see, not past the colour range");

                for (int y = 0; y < halo.Height; y++)
                {
                    double v = V(halo, y);
                    if (v < 0.2 || v > 0.6)
                        Assert.That(Lum(halo.GetPixel(0, y)), Is.LessThan(0.01), "black at v " + v);
                }

                Assert.That(Lum(halo.GetPixel(0, RowOf(halo, 0.995))), Is.EqualTo(0));

                // The column the viewer reads is the same as every other column, and the ring is tinted: red on the side nearer the sun, blue on the far side.
                for (int y = 0; y < halo.Height; y += 5)
                    Assert.That(halo.GetPixel(200, y), Is.EqualTo(halo.GetPixel(0, y)));
                SKColor near = halo.GetPixel(0, RowOf(halo, 0.34));
                SKColor far = halo.GetPixel(0, RowOf(halo, 0.41));
                Assert.That(near.Red, Is.GreaterThan(near.Blue));
                Assert.That(far.Blue, Is.GreaterThan(far.Red));
                Assert.That(halo.GetPixel(0, peakRow).Alpha, Is.GreaterThan(200), "alpha follows the ring");
            }
        }

        [Test]
        public void TheRainbowHasItsColoursWhereTheViewersShaderLooksAndIsBlackOutsideThem()
        {
            // skyF.glsl: the bow is at texture coordinate v from 0.175 (outer edge, red) to 0.25 (inner edge, violet), a faint interior above, and nothing below 0.175.
            using (SKBitmap bow = SkyTextures.Rainbow())
            {
                SKColor At(double v) { return bow.GetPixel(10, RowOf(bow, v)); }

                SKColor red = At(0.182), green = At(0.2125), violet = At(0.245);
                Assert.That(red.Red, Is.GreaterThan(red.Green).And.GreaterThan(red.Blue));
                Assert.That(red.Red, Is.GreaterThan(80));
                Assert.That(green.Green, Is.GreaterThan(green.Red).And.GreaterThan(green.Blue));
                Assert.That(green.Green, Is.GreaterThan(150));
                Assert.That(violet.Blue, Is.GreaterThan(violet.Green).And.GreaterThan(violet.Red));
                Assert.That(violet.Blue, Is.GreaterThan(80));

                for (double v = 0.0; v < 0.16; v += 0.01)
                    Assert.That(Lum(At(v)), Is.LessThan(0.01), "outside the bow at " + v);
                for (double v = 0.30; v < 1.0; v += 0.02)
                    Assert.That(Lum(At(v)), Is.LessThan(0.2), "the interior is a faint light at " + v);
                Assert.That(Lum(At(0.30)), Is.GreaterThan(Lum(At(0.9))), "the faint light fades away from the bow");
                Assert.That(Lum(At(0.9)), Is.LessThan(0.01));

                for (int y = 0; y < bow.Height; y += 5)
                    Assert.That(bow.GetPixel(250, y), Is.EqualTo(bow.GetPixel(10, y)), "it does not vary with the droplet size the shader reads along x");
            }
        }

        [Test]
        public void TheBloomIsAWhiteGlowThatFallsOffSoftlyToNothingAtTheEdge()
        {
            // The star program draws it with alpha added to what is behind (LLDrawPoolWLSky::renderStarsDeferred): white, with the glow in the alpha, and clamped, so the edge must be clear.
            using (SKBitmap bloom = SkyTextures.Bloom())
            {
                int n = bloom.Width, mid = n / 2;
                Assert.That(bloom.GetPixel(mid, mid).Alpha, Is.GreaterThanOrEqualTo(250));
                int last = 256;
                for (int x = mid; x < n; x++)
                {
                    int a = bloom.GetPixel(x, mid).Alpha;
                    Assert.That(a, Is.LessThanOrEqualTo(last), "falls off, never rises, at x " + x);
                    last = a;
                }

                Assert.That(bloom.GetPixel(n - 1, mid).Alpha, Is.EqualTo(0));
                Assert.That(bloom.GetPixel(mid, 0).Alpha, Is.EqualTo(0));
                Assert.That(bloom.GetPixel(0, 0).Alpha, Is.EqualTo(0));
                Assert.That(bloom.GetPixel(mid + 40, mid).Alpha, Is.InRange(120, 240), "a wide soft shoulder");
                Assert.That(bloom.GetPixel(mid + 90, mid).Alpha, Is.InRange(1, 100), "a long soft tail");
                Assert.That(bloom.GetPixel(mid + 30, mid + 30).Alpha, Is.EqualTo(bloom.GetPixel(mid - 31, mid - 31).Alpha).And.EqualTo(bloom.GetPixel(mid + 30, mid - 31).Alpha), "round");
                for (int y = 0; y < n; y += 11)
                    for (int x = 0; x < n; x += 7)
                    {
                        SKColor c = bloom.GetPixel(x, y);
                        if (c.Alpha >= 128)
                            Assert.That(new[] { c.Red, c.Green, c.Blue }, Is.All.GreaterThanOrEqualTo((byte)250), "white");
                    }
            }
        }

        [Test]
        public void TheShippedFilesAreWhatTheCodeDrawsAndTheListNamesTheViewersIds()
        {
            ConfigSource list = SectionXmlFile.Read(Path.Combine(Presets(), "EnvironmentPresetsAssetSet.xml"));
            foreach (var texture in Shipped)
            {
                string path = Path.Combine(Presets(), texture.File);
                using (SKBitmap drawn = texture.Draw())
                {
                    if (Updating)
                        File.WriteAllBytes(path, texture.Encode());
                    SameAsFile(drawn, path);
                }

                IConfig section = list.Configs[texture.Name];
                Assert.That(section, Is.Not.Null, texture.Name);
                Assert.That(section.GetString("assetID", ""), Is.EqualTo(texture.Id), texture.Name + " is stored under Halcyon's own id");
                Assert.That(section.GetInt("assetType", -1), Is.EqualTo(0), "a texture");
                Assert.That(section.GetString("fileName", ""), Is.EqualTo(texture.File));
            }

            IConfig moonSection = SectionXmlFile.Read(Path.Combine(Assets(), "TexturesAssetSet", "TexturesAssetSet.xml")).Configs.Cast<IConfig>().Single(c => c.GetString("assetID", "") == MoonId);
            Assert.That(moonSection.GetInt("assetType", -1), Is.EqualTo(0));
            Assert.That(moonSection.GetString("fileName", ""), Is.EqualTo("moon.jp2"), "the moon is stored in the texture set under Halcyon's own id");

            using (SKBitmap bloom = SkyTextures.Bloom())
            {
                if (Updating)
                    File.WriteAllBytes(BloomFile(), SkyTextures.BloomFile());
                SameAsFile(bloom, BloomFile(), tolerance: 1);
            }

            IConfig bloomSection = list.Configs.Cast<IConfig>().Single(c => c.GetString("assetID", "") == BloomId);
            Assert.That(bloomSection.GetString("fileName", ""), Is.EqualTo("bloom.j2c"), "the star bloom is stored in the presets set under Halcyon's own id");
            Assert.That(bloomSection.GetInt("assetType", -1), Is.EqualTo(0), "a texture");
        }

        private static void SameAsFile(SKBitmap drawn, string path, int tolerance = 0)
        {
            using (SKBitmap shipped = J2K.Decode(File.ReadAllBytes(path)))
            {
                Assert.That(shipped.Width, Is.EqualTo(drawn.Width), path);
                Assert.That(shipped.Height, Is.EqualTo(drawn.Height), path);
                for (int y = 0; y < drawn.Height; y++)
                    for (int x = 0; x < drawn.Width; x++)
                    {
                        SKColor a = shipped.GetPixel(x, y), b = drawn.GetPixel(x, y);
                        int worst = Math.Max(Math.Max(Math.Abs(a.Red - b.Red), Math.Abs(a.Green - b.Green)), Math.Max(Math.Abs(a.Blue - b.Blue), Math.Abs(a.Alpha - b.Alpha)));
                        Assert.That(worst, Is.LessThanOrEqualTo(tolerance), path + " (" + x + "," + y + "): HALCYON_UPDATE_ENVIRONMENT_ASSETS=1 rewrites the file; a changed asset needs a new id");
                    }
            }
        }

        [Test]
        public void TheMoonFileIsWhatTheProjectionOfTheNasaMapGives()
        {
            string path = Environment.GetEnvironmentVariable("HALCYON_MOON_MAP");
            if (string.IsNullOrEmpty(path))
                Assert.Ignore("HALCYON_MOON_MAP names the downloaded NASA map (see MoonMapSha256's comment); without it the shipped file is checked only for its layout and its hash");

            byte[] map = File.ReadAllBytes(path);
            Assert.That(map.Length, Is.EqualTo(MoonMapBytes), "the source file");
            Assert.That(Convert.ToHexString(SHA256.HashData(map)).ToLowerInvariant(), Is.EqualTo(MoonMapSha256), "the source file");

            using (SKBitmap source = SKBitmap.Decode(map))
            using (SKBitmap moon = SkyTextures.TwoMoons(source))
            {
                Assert.That(source.Width, Is.EqualTo(2048));
                Assert.That(source.Height, Is.EqualTo(1024));
                string file = MoonPath();
                if (Updating)
                    File.WriteAllBytes(file, SkyTextures.MoonFile(moon));

                // The file is the irreversible 9/7 at a fine step (within 4 levels of the drawn image), and the projection uses sine, cosine and arc functions, which machines may round differently in the last place.
                SameAsFile(moon, file, tolerance: 6);
                AssertViewerLayout(File.ReadAllBytes(file), 4, reversible: false, "the file written from the map");
                AssertViewerLayout(SkyTextures.MoonFile(moon), 4, reversible: false, "a regeneration from the map");
            }
        }

        [Test]
        public void TheFirstReleasesCloudAndMoonImagesAreReplacedByHalcyonsOwnUnderTheSameIds()
        {
            // The first release's sky and day cycle (a grid that stored them keeps them, and they named it) name a cloud picture and a moon picture of no recorded origin by ids that stay; the files under those ids are now
            // Halcyon's own, so that a new grid never holds the old pictures and a stored version 1 environment shows soft clouds and the two moons.
            if (Updating)
            {
                foreach (string set in new[] { "TexturesAssetSet", "HalcyonAssetSet" })
                    File.Copy(Path.Combine(Presets(), "cloud-noise.j2c"), Path.Combine(Assets(), set, "cloud.jp2"), true);
                File.Copy(MoonPath(), Path.Combine(Assets(), "HalcyonAssetSet", "moon.jp2"), true);
            }

            byte[] cloudNoise = File.ReadAllBytes(Path.Combine(Presets(), "cloud-noise.j2c"));
            byte[] twoMoons = File.ReadAllBytes(MoonPath());
            foreach (string set in new[] { "TexturesAssetSet", "HalcyonAssetSet" })
            {
                Assert.That(File.ReadAllBytes(Path.Combine(Assets(), set, "cloud.jp2")), Is.EqualTo(cloudNoise), set + "/cloud.jp2 is the generated noise");
                Assert.That(File.ReadAllBytes(Path.Combine(Assets(), set, "moon.jp2")), Is.EqualTo(twoMoons), set + "/moon.jp2 is the generated moon image");
            }

            // The ids stay as they were shipped and still name those files.
            ConfigSource textures = SectionXmlFile.Read(Path.Combine(Assets(), "TexturesAssetSet", "TexturesAssetSet.xml"));
            IConfig cloud = textures.Configs.Cast<IConfig>().Single(c => c.GetString("assetID", "") == "dc4b9f0b-d008-45c6-96a4-01dd947ac621");
            IConfig moon = textures.Configs.Cast<IConfig>().Single(c => c.GetString("assetID", "") == "ec4b9f0b-d008-45c6-96a4-01dd947ac621");
            Assert.That(cloud.GetString("fileName", ""), Is.EqualTo("cloud.jp2"));
            Assert.That(moon.GetString("fileName", ""), Is.EqualTo("moon.jp2"));

            // The noise under the first release's cloud id is seamless (a grid that stored the first release's skies still names that id).
            using (SKBitmap noise = J2K.Decode(File.ReadAllBytes(Path.Combine(Assets(), "TexturesAssetSet", "cloud.jp2"))))
            {
                Assert.That(noise.Width, Is.EqualTo(512));
                double seam = 0, step = 0;
                for (int y = 0; y < noise.Height; y++)
                {
                    seam += Math.Abs(noise.GetPixel(0, y).Red - noise.GetPixel(noise.Width - 1, y).Red);
                    for (int x = 0; x < noise.Width - 1; x++)
                        step += Math.Abs(noise.GetPixel(x, y).Red - noise.GetPixel(x + 1, y).Red);
                }

                double seamStep = seam / noise.Height, usualStep = step / (noise.Height * (noise.Width - 1.0));
                Assert.That(seamStep, Is.LessThan(usualStep * 2), "no hard edge where the picture wraps (the picture of one cloud had a step of half the range there)");
            }
        }

        /// <summary>
        /// What a viewer's decoder needs (docs/aperture/api.md, "The JPEG 2000 layout a viewer reads"): a bare codestream (its OpenJPEG wrapper opens a raw codestream decoder, so a JP2 file does not decode and the
        /// texture stays the grey placeholder), LRCP, 5 decomposition levels, 64 by 64 code blocks, 5 quality layers, the alpha as the fourth component, and the filter the content calls for.
        /// </summary>
        private static void AssertViewerLayout(byte[] file, int components, bool reversible, string what)
        {
            Assert.That(file[..4], Is.EqualTo(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }), what + ": a bare codestream starts with SOC and SIZ, no JP2 box");
            Assert.That(J2KLayout.TryRead(file, out J2KLayout layout), Is.True, what);
            Assert.That(layout.Wrapped, Is.False, what);
            Assert.That(layout.Progression, Is.EqualTo(J2KProgression.LRCP), what);
            Assert.That(layout.DecompositionLevels, Is.EqualTo(5), what);
            Assert.That(layout.CodeBlockWidth, Is.EqualTo(64), what);
            Assert.That(layout.CodeBlockHeight, Is.EqualTo(64), what);
            Assert.That(layout.Layers, Is.EqualTo(5), what);
            Assert.That(layout.Components, Is.EqualTo(components), what);
            Assert.That(layout.Reversible, Is.EqualTo(reversible), what);
            Assert.That(layout.TileWidth, Is.GreaterThanOrEqualTo(layout.Width), what + ": one tile");
        }

        [Test]
        public void EveryShippedSkyTextureIsInTheLayoutAViewerReads()
        {
            // What each holds, and whether it is the reversible filter: the halo and the rainbow are lossless, the rest are 9/7. The cloud noise is opaque (three components), the others have an alpha.
            var files = new (string Path, int Components, bool Reversible, int Size)[]
            {
                (Path.Combine(Presets(), "halo.j2c"), 4, true, 256),
                (Path.Combine(Presets(), "rainbow.j2c"), 4, true, 256),
                (Path.Combine(Presets(), "cloud-noise.j2c"), 3, false, 512),
                (BloomFile(), 4, false, 256),
                (Path.Combine(Assets(), "TexturesAssetSet", "cloud.jp2"), 3, false, 512),
                (Path.Combine(Assets(), "TexturesAssetSet", "moon.jp2"), 4, false, 512),
                (Path.Combine(Assets(), "HalcyonAssetSet", "cloud.jp2"), 3, false, 512),
                (Path.Combine(Assets(), "HalcyonAssetSet", "moon.jp2"), 4, false, 512),
            };

            foreach (var f in files)
            {
                byte[] bytes = File.ReadAllBytes(f.Path);
                string name = Path.GetFileName(f.Path);
                AssertViewerLayout(bytes, f.Components, f.Reversible, name);
                Assert.That(J2KLayout.TryRead(bytes, out J2KLayout layout), Is.True);
                Assert.That(layout.Width, Is.EqualTo(f.Size), name);
                Assert.That(layout.Height, Is.EqualTo(f.Size), name);

                // It decodes whole, to the size it declares.
                using (SKBitmap decoded = J2K.Decode(bytes))
                {
                    Assert.That(decoded.Width, Is.EqualTo(f.Size), name);
                    Assert.That(decoded.Height, Is.EqualTo(f.Size), name);
                }

                // The viewer asks for a discard level 0 to 5 (the decoder's reduce factor): every one decodes, to the size halved that many times (rounded up). Each is a decode of the whole file at that resolution.
                for (int discard = 0; discard <= 5; discard++)
                {
                    int expected = Math.Max(1, (f.Size + (1 << discard) - 1) >> discard);
                    Assert.That(J2K.TryDecodeReduced(bytes, discard, out int w, out int h), Is.True, name + " at discard " + discard);
                    Assert.That(w, Is.EqualTo(expected), name + " at discard " + discard);
                    Assert.That(h, Is.EqualTo(expected), name + " at discard " + discard);
                }
            }
        }

        [Test]
        public void TheEncodedFilesAreTheSameEveryTime()
        {
            Assert.That(SkyTextures.HaloFile(), Is.EqualTo(SkyTextures.HaloFile()));
            Assert.That(SkyTextures.RainbowFile(), Is.EqualTo(SkyTextures.RainbowFile()));
            Assert.That(SkyTextures.BloomFile(), Is.EqualTo(SkyTextures.BloomFile()));
            Assert.That(SkyTextures.CloudNoiseFile(), Is.EqualTo(SkyTextures.CloudNoiseFile()));

            // The moon from the shipped file's own pixels (the map is not in the repository): the same bytes twice.
            using (SKBitmap moon = ShippedMoon())
                Assert.That(SkyTextures.MoonFile(moon), Is.EqualTo(SkyTextures.MoonFile(moon)));
        }

        [Test]
        public void TheEncodedFilesAreInTheViewersLayoutToo()
        {
            AssertViewerLayout(SkyTextures.HaloFile(), 4, reversible: true, "halo");
            AssertViewerLayout(SkyTextures.RainbowFile(), 4, reversible: true, "rainbow");
            AssertViewerLayout(SkyTextures.BloomFile(), 4, reversible: false, "bloom");
            AssertViewerLayout(SkyTextures.CloudNoiseFile(), 3, reversible: false, "cloud noise");
            using (SKBitmap moon = ShippedMoon())
                AssertViewerLayout(SkyTextures.MoonFile(moon), 4, reversible: false, "moon");
        }

        #region How much the cloud noise repeats

        /// <summary>
        /// The first generator (brief 90), kept here as the yardstick: periodic value noise with a cubic ease and the one-round hash <see cref="SkyTextures.Lattice"/>, five octaves of 8 to 128 cells over 256 texels, each weighted
        /// 0.55 of the one below, scaled to a standard deviation of 0.17 around one half. The weights and cell counts are the old generator's own; a test below checks that this copy reproduces its numbers.
        /// </summary>
        private static double[,] FirstGeneratorsCloud()
        {
            const int n = 256;
            int[] cells = { 8, 16, 32, 64, 128 };
            double[,] value = new double[n, n];
            double sum = 0, squares = 0;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    double v = 0, weight = 1, total = 0;
                    for (int octave = 0; octave < cells.Length; octave++)
                    {
                        v += weight * FirstPeriodic(x * cells[octave] / (double)n, y * cells[octave] / (double)n, cells[octave], (uint)octave);
                        total += weight;
                        weight *= 0.55;
                    }

                    v /= total;
                    value[y, x] = v;
                    sum += v;
                    squares += v * v;
                }

            double mean = sum / (n * n), deviation = Math.Sqrt(Math.Max(1e-12, squares / (n * n) - mean * mean));
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                    value[y, x] = Math.Round(Math.Max(0, Math.Min(1, 0.5 + (value[y, x] - mean) / deviation * 0.17)) * 255) / 255;
            return value;
        }

        private static double FirstPeriodic(double x, double y, int period, uint seed)
        {
            double Ease(double t) { return t * t * (3 - 2 * t); }
            double Mix(double a, double b, double t) { return a + (b - a) * t; }
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            double fx = Ease(x - x0), fy = Ease(y - y0);
            int xa = SkyTextures.Wrap(x0, period), xb = SkyTextures.Wrap(x0 + 1, period), ya = SkyTextures.Wrap(y0, period), yb = SkyTextures.Wrap(y0 + 1, period);
            return Mix(Mix(SkyTextures.Lattice(xa, ya, seed), SkyTextures.Lattice(xb, ya, seed), fx), Mix(SkyTextures.Lattice(xa, yb, seed), SkyTextures.Lattice(xb, yb, seed), fx), fy);
        }

        private static double[,] RedOf(SKBitmap bitmap)
        {
            double[,] red = new double[bitmap.Height, bitmap.Width];
            for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++)
                    red[y, x] = bitmap.GetPixel(x, y).Red / 255.0;
            return red;
        }

        /// <summary>
        /// The visible repetition of a tiled texture, measured: how well the texture matches a copy of itself moved by a whole number of <c>1/divisions</c> of its width and height (circular autocorrelation, 1 for the
        /// texture itself and about 0 for unrelated patterns), as the root mean square over every such shift but none. A texture whose lattice or one dominant size of feature repeats shows high values at the half, quarter
        /// and eighth tile; a noise whose features are independent of each other shows only the chance agreement of a few hundred features.
        /// </summary>
        private static double RepeatAtShiftsOfATile(double[,] red, int divisions)
        {
            int n = red.GetLength(0);
            double mean = 0;
            foreach (double v in red)
                mean += v;
            mean /= n * n;
            double variance = 0;
            foreach (double v in red)
                variance += (v - mean) * (v - mean);

            double squares = 0;
            int count = 0;
            for (int j = 0; j < divisions; j++)
                for (int i = 0; i < divisions; i++)
                {
                    if (i == 0 && j == 0)
                        continue;
                    int dx = i * n / divisions, dy = j * n / divisions;
                    double covariance = 0;
                    for (int y = 0; y < n; y++)
                        for (int x = 0; x < n; x++)
                            covariance += (red[y, x] - mean) * (red[(y + dy) % n, (x + dx) % n] - mean);
                    double r = covariance / variance;
                    squares += r * r;
                    count++;
                }

            return Math.Sqrt(squares / count);
        }

        [Test]
        public void TheFirstGeneratorsYardstickIsTheFirstGeneratorsTexture()
        {
            // Its numbers, from the generator as shipped in brief 90 (the file that a grid of the first build stored: 256 by 256, red channel).
            double[,] first = FirstGeneratorsCloud();
            double mean = 0, squares = 0;
            foreach (double v in first)
            {
                mean += v;
                squares += v * v;
            }

            mean /= first.Length;
            Assert.That(mean, Is.EqualTo(0.5).Within(0.01));
            Assert.That(Math.Sqrt(squares / first.Length - mean * mean), Is.EqualTo(0.17).Within(0.005));
            Assert.That(RepeatAtShiftsOfATile(first, 2), Is.EqualTo(0.194).Within(0.005), "the first generator at the half tile");
            Assert.That(RepeatAtShiftsOfATile(first, 4), Is.EqualTo(0.123).Within(0.005), "at the quarter tile");
            Assert.That(RepeatAtShiftsOfATile(first, 8), Is.EqualTo(0.094).Within(0.005), "at the eighth tile");
        }

        [Test]
        public void TheCloudNoiseRepeatsAtLeastTwoAndAHalfTimesLessThanTheFirstGeneratorsAtTheHalfAndAQuarterTile()
        {
            // The owner saw the same blobs recur across the sky (brief 102): the viewer tiles the texture about fifteen times over the dome at the detail scale, so what the tile repeats shows. The first generator's
            // lattice rows were alike (a weak hash), which put a cross of bright spots at every eighth of the tile, and its largest features were strong. Measured at the shifts of 1/2, 1/4 and 1/8 of the tile.
            double[,] first = FirstGeneratorsCloud();
            using (SKBitmap bitmap = SkyTextures.CloudNoise())
            {
                double[,] now = RedOf(bitmap);
                double firstHalf = RepeatAtShiftsOfATile(first, 2), nowHalf = RepeatAtShiftsOfATile(now, 2);
                double firstQuarter = RepeatAtShiftsOfATile(first, 4), nowQuarter = RepeatAtShiftsOfATile(now, 4);
                double firstEighth = RepeatAtShiftsOfATile(first, 8), nowEighth = RepeatAtShiftsOfATile(now, 8);
                TestContext.Out.WriteLine("repeat (rms autocorrelation at shifts of a tile) half {0:F3} -> {1:F3}, quarter {2:F3} -> {3:F3}, eighth {4:F3} -> {5:F3}", firstHalf, nowHalf, firstQuarter, nowQuarter, firstEighth, nowEighth);

                Assert.That(nowHalf, Is.LessThanOrEqualTo(firstHalf / 2.5), "at the half tile");
                Assert.That(nowQuarter, Is.LessThanOrEqualTo(firstQuarter / 1.8), "at the quarter tile");
                Assert.That(nowEighth, Is.LessThanOrEqualTo(firstEighth * 0.75), "at the eighth tile");
                Assert.That(nowHalf, Is.LessThan(0.08), "an absolute ceiling at the half tile");
                Assert.That(nowQuarter, Is.LessThan(0.08), "and at the quarter tile");
            }
        }

        [Test]
        public void TheCloudNoiseSpansSixToEightOctavesAndNoOneSizeOfFeatureDominates()
        {
            // The share of the texture's variance at each size of feature (the power spectrum in octave bands of spatial frequency): spread over the scales from two cells across to over a hundred, where the first
            // generator had nearly half of it in one band.
            double Peak(double[,] red, out double[] bands)
            {
                int n = red.GetLength(0);
                double[] re = new double[n * n], im = new double[n * n];
                double mean = 0;
                foreach (double v in red)
                    mean += v;
                mean /= n * n;
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++)
                        re[y * n + x] = red[y, x] - mean;
                Fft2(re, im, n);
                bands = new double[9];
                double total = 0;
                for (int ky = 0; ky < n; ky++)
                    for (int kx = 0; kx < n; kx++)
                    {
                        if (kx == 0 && ky == 0)
                            continue;
                        double fx = kx > n / 2 ? kx - n : kx, fy = ky > n / 2 ? ky - n : ky;
                        double power = re[ky * n + kx] * re[ky * n + kx] + im[ky * n + kx] * im[ky * n + kx];
                        int band = Math.Min(8, (int)Math.Floor(Math.Log2(Math.Sqrt(fx * fx + fy * fy))));
                        bands[band] += power;
                        total += power;
                    }

                for (int b = 0; b < bands.Length; b++)
                    bands[b] /= total;
                return bands.Max();
            }

            double firstPeak = Peak(FirstGeneratorsCloud(), out double[] firstBands);
            using (SKBitmap bitmap = SkyTextures.CloudNoise())
            {
                double nowPeak = Peak(RedOf(bitmap), out double[] nowBands);
                TestContext.Out.WriteLine("share of the variance in the busiest octave band: {0:F2} -> {1:F2}; bands (1-2, 2-4, ... cycles per tile) now: {2}", firstPeak, nowPeak, string.Join(" ", nowBands.Select(b => b.ToString("F2"))));
                Assert.That(firstPeak, Is.GreaterThan(0.4), "the first generator: one band held about 44 percent");
                Assert.That(nowPeak, Is.LessThan(0.33));

                // Features from half the tile (a band of 1 to 2 cycles per tile) to a few texels (the last band) are all present.
                Assert.That(nowBands.Count(b => b > 0.02), Is.GreaterThanOrEqualTo(6), "six or more octaves each with its own share");
                Assert.That(nowBands[1], Is.GreaterThan(0.03), "the half-tile and quarter-tile features exist, faintly");
                Assert.That(nowBands[1], Is.LessThan(0.35));
            }
        }

        /// <summary>An in-place radix-2 two-dimensional FFT of an n by n array (n a power of two): rows, then columns.</summary>
        private static void Fft2(double[] re, double[] im, int n)
        {
            double[] rowRe = new double[n], rowIm = new double[n];
            for (int pass = 0; pass < 2; pass++)
            {
                for (int a = 0; a < n; a++)
                {
                    for (int b = 0; b < n; b++)
                    {
                        int index = pass == 0 ? a * n + b : b * n + a;
                        rowRe[b] = re[index];
                        rowIm[b] = im[index];
                    }

                    Fft(rowRe, rowIm);
                    for (int b = 0; b < n; b++)
                    {
                        int index = pass == 0 ? a * n + b : b * n + a;
                        re[index] = rowRe[b];
                        im[index] = rowIm[b];
                    }
                }
            }
        }

        private static void Fft(double[] re, double[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1)
                    j ^= bit;
                j ^= bit;
                if (i < j)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }

            for (int length = 2; length <= n; length <<= 1)
            {
                double angle = -2 * Math.PI / length;
                for (int i = 0; i < n; i += length)
                    for (int k = 0; k < length / 2; k++)
                    {
                        double wr = Math.Cos(angle * k), wi = Math.Sin(angle * k);
                        int u = i + k, v = i + k + length / 2;
                        double tr = re[v] * wr - im[v] * wi, ti = re[v] * wi + im[v] * wr;
                        re[v] = re[u] - tr;
                        im[v] = im[u] - ti;
                        re[u] += tr;
                        im[u] += ti;
                    }
            }
        }

        [Test]
        public void TheCloudNoiseHasABroadHistogramSoTheShadersThresholdsAreSoft()
        {
            // The shader adds two samples, multiplies the sum around its middle by ten and clamps it: a cloud goes from clear to solid over a tenth of a unit of the sum. With a spread of 0.10 per sample a quarter
            // of the sky is in that gradual range; with the first generator's 0.17 it was about a seventh.
            double[,] first = FirstGeneratorsCloud();
            using (SKBitmap bitmap = SkyTextures.CloudNoise())
            {
                double[,] now = RedOf(bitmap);
                double Gradual(double[,] red)
                {
                    int n = red.GetLength(0), gradual = 0, total = 0;
                    for (int y = 0; y < n; y++)
                        for (int x = 0; x < n; x++)
                        {
                            // the sample at this texel and the one a sixteenth of the tile away stand for the shader's two samples
                            double sum = (red[y, x] - 0.5) + (red[(y + 5 * n / 16) % n, (x + 7 * n / 16) % n] - 0.5);
                            total++;
                            if (sum > 0 && sum < 0.1)
                                gradual++;
                        }

                    return gradual / (double)total;
                }

                double firstGradual = Gradual(first), nowGradual = Gradual(now);
                TestContext.Out.WriteLine("share of the sky in the gradual part of the shader's ramp: {0:F2} -> {1:F2}", firstGradual, nowGradual);
                Assert.That(nowGradual, Is.GreaterThan(firstGradual * 1.5));
                Assert.That(nowGradual, Is.GreaterThan(0.22));

                // A flat-topped histogram, not a bell and not a pile at either end: the four tenths from 0.3 to 0.7 each hold a good share, and nothing is clipped.
                int[] tenths = new int[10];
                int clipped = 0;
                foreach (double v in now)
                {
                    tenths[Math.Min(9, (int)(v * 10))]++;
                    if (v <= 0 || v >= 1)
                        clipped++;
                }

                for (int i = 3; i < 7; i++)
                    Assert.That(tenths[i] / (double)now.Length, Is.InRange(0.10, 0.32), "the tenth from " + i / 10.0);
                Assert.That(clipped, Is.EqualTo(0));
            }
        }

        #endregion

        private static string FileHash(string path) { return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(); }

        [Test]
        public void TheShippedImagesArePinnedByHash()
        {
            // The drawn pictures use only addition, subtraction, multiplication, division and square roots, which every machine rounds the same, so the pixels are the same everywhere; the files are pinned by the hash
            // of their bytes (a lossy file's bytes can differ with the encoder's floating point, so a regeneration is compared by decoding, above). A change of the generator changes a hash on purpose: update it, and give the
            // changed asset a new id (an asset store never replaces one).
            Assert.Multiple(() =>
            {
                Assert.That(FileHash(MoonPath()), Is.EqualTo(Pinned.MoonFile), "moon file");
                Assert.That(FileHash(Path.Combine(Presets(), "halo.j2c")), Is.EqualTo(Pinned.HaloFile), "halo file");
                Assert.That(FileHash(Path.Combine(Presets(), "rainbow.j2c")), Is.EqualTo(Pinned.RainbowFile), "rainbow file");
                Assert.That(FileHash(BloomFile()), Is.EqualTo(Pinned.BloomFile), "bloom file");
                Assert.That(FileHash(Path.Combine(Presets(), "cloud-noise.j2c")), Is.EqualTo(Pinned.CloudFile), "cloud noise file");
                Assert.That(Hash(SkyTextures.Halo()), Is.EqualTo(Pinned.Halo), "halo");
                Assert.That(Hash(SkyTextures.Rainbow()), Is.EqualTo(Pinned.Rainbow), "rainbow");
                Assert.That(Hash(SkyTextures.Bloom()), Is.EqualTo(Pinned.Bloom), "bloom");
                using (SKBitmap cloud = SkyTextures.CloudNoise())
                    Assert.That(Hash(cloud), Is.EqualTo(Pinned.Cloud), "cloud noise");
            });
        }

        private static class Pinned
        {
            public const string MoonFile = "463c899ef7f6ecae83a7bc78a5fba62adab2b7756960018a85a09aaf0e1fa5b4";
            public const string HaloFile = "408ff1751397d3feb261e8f9bd7c4921d74e6e32b6ce8d0f3cf4997730e58c35";
            public const string RainbowFile = "afcb257b6f4c3fe73e14a1ca717d5b7d6f10f7bf31545d411df47498552f5c82";
            public const string BloomFile = "8a587ec594bf07fcd75badd322e6e221919cc7ddc4f76c051600d95a9b4134e9";
            public const string CloudFile = "5a704705ef879017b590c97dd609858a646925b7ccb962770d30d9a86006dc46";
            public const string Halo = "7dbd334aeca0adbef40be860483d8ef5326a360dc0ef48c2751f091258c6c36e";
            public const string Rainbow = "a99189009bcb19df55f7c4eaca21c014d7aed9f6cd6fefbb7e3b02b8a94b9f55";
            public const string Bloom = "6776fa97390546a5e2f8b77d446e04f0ebb91d28ab59fd0c0d55bed6f5bd457e";
            public const string Cloud = "4fb0198836f67e69b4cd1b94fb0c1a30b615f879487f83323e383e8f1faa3d25";
        }
    }
}
