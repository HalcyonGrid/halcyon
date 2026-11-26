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

        /// <summary>The bloom is the one texture stored in a set that already existed: the viewer's own id for it was shipped (with an older picture) in the texture set.</summary>
        private static string BloomFile() { return Path.Combine(Assets(), "TexturesAssetSet", "IMG_BLOOM1.jp2"); }

        private const string BloomId = "3c59f7fe-9dc8-47f9-8aaf-a9dd1fbc3bef";

        /// <summary>The viewer's constants for its default halo and rainbow (LLSettingsSky); identifiers only, the images are ours.</summary>
        private static readonly (string Name, string Id, string File, Func<SKBitmap> Draw)[] Shipped =
        {
            ("Halcyon Halo", "12149143-f599-91a7-77ac-b52a3c0f59cd", "halo.j2c", SkyTextures.Halo),
            ("Halcyon Rainbow", "11b4c57c-56b3-04ed-1f82-2004363882e4", "rainbow.j2c", SkyTextures.Rainbow),
        };

        /// <summary>The viewer's constant for its default moon (<c>DEFAULT_MOON_ID</c>).</summary>
        private const string MoonId = "d07f6eed-b96a-47cd-b51d-400ad4a1c428";
        private const string MoonFile = "moon.j2c";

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

        private static SKBitmap ShippedMoon() { return J2K.Decode(File.ReadAllBytes(Path.Combine(Presets(), MoonFile))); }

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
                    Assert.That(moon.GetPixel(corner.Item1, corner.Item2).Alpha, Is.EqualTo(0));
                Assert.That(moon.GetPixel(BigX, BigY).Alpha, Is.EqualTo(255));
                Assert.That(moon.GetPixel(SmallX, SmallY).Alpha, Is.EqualTo(255));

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
                        if (moon.GetPixel(x, y).Alpha is > 0 and < 255)
                            partial++;
                Assert.That(partial, Is.InRange(600, 3000));

                // Nothing between them.
                Assert.That(moon.GetPixel(300, 110).Alpha, Is.EqualTo(0));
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
                        File.WriteAllBytes(path, J2K.Encode(drawn, true));
                    SameAsFile(drawn, path);
                }

                IConfig section = list.Configs[texture.Name];
                Assert.That(section, Is.Not.Null, texture.Name);
                Assert.That(section.GetString("assetID", ""), Is.EqualTo(texture.Id), texture.Name + " is stored under the viewer's id for it");
                Assert.That(section.GetInt("assetType", -1), Is.EqualTo(0), "a texture");
                Assert.That(section.GetString("fileName", ""), Is.EqualTo(texture.File));
            }

            IConfig moonSection = list.Configs["Halcyon Moon"];
            Assert.That(moonSection, Is.Not.Null);
            Assert.That(moonSection.GetString("assetID", ""), Is.EqualTo(MoonId), "stored under the viewer's default moon id");
            Assert.That(moonSection.GetInt("assetType", -1), Is.EqualTo(0));
            Assert.That(moonSection.GetString("fileName", ""), Is.EqualTo(MoonFile));

            using (SKBitmap bloom = SkyTextures.Bloom())
            {
                if (Updating)
                    File.WriteAllBytes(BloomFile(), J2K.Encode(bloom, true));
                SameAsFile(bloom, BloomFile());
            }

            IConfig bloomSection = SectionXmlFile.Read(Path.Combine(Assets(), "TexturesAssetSet", "TexturesAssetSet.xml")).Configs.Cast<IConfig>().Single(c => c.GetString("assetID", "") == BloomId);
            Assert.That(bloomSection.GetString("fileName", ""), Is.EqualTo("IMG_BLOOM1.jp2"), "the viewer's bloom id keeps its place in the texture set, now holding Halcyon's own glow");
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
                string file = Path.Combine(Presets(), MoonFile);
                if (Updating)
                    File.WriteAllBytes(file, J2K.Encode(moon, true));

                // The projection uses sine, cosine and arc functions, which machines may round differently in the last place: a level of difference is allowed.
                SameAsFile(moon, file, tolerance: 1);
            }
        }

        [Test]
        public void TheFirstReleasesCloudAndMoonImagesAreReplacedByHalcyonsOwnUnderTheSameIds()
        {
            // The first release's sky and day cycle (frozen in EnvironmentAssetSet) name a cloud picture and a moon picture of no recorded origin by ids that stay; the files under those ids are now
            // Halcyon's own, so that a new grid never holds the old pictures and a stored version 1 environment shows soft clouds and the two moons.
            byte[] cloudNoise = File.ReadAllBytes(Path.Combine(Presets(), "cloud-noise.j2c"));
            byte[] twoMoons = File.ReadAllBytes(Path.Combine(Presets(), MoonFile));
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

            // Version 1 of the default sky still names the cloud id, and the noise under it is seamless.
            Assert.That(File.ReadAllText(Path.Combine(Assets(), "EnvironmentAssetSet", "clear-day-sky.llsd")), Does.Contain("dc4b9f0b-d008-45c6-96a4-01dd947ac621"));
            using (SKBitmap noise = J2K.Decode(File.ReadAllBytes(Path.Combine(Assets(), "TexturesAssetSet", "cloud.jp2"))))
            {
                Assert.That(noise.Width, Is.EqualTo(256));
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

        [Test]
        public void TheShippedImagesArePinnedByHash()
        {
            // Drawn with only addition, subtraction, multiplication, division and square roots (the halo, the rainbow and the bloom), which every machine rounds the same, so the pixels are the same everywhere;
            // the moon is the decoded file. A change of the generator changes the hash on purpose: update it, and give the changed asset a new id (an asset store never replaces one).
            Assert.Multiple(() =>
            {
                using (SKBitmap moon = ShippedMoon())
                    Assert.That(Hash(moon), Is.EqualTo(Pinned.Moon), "moon");
                Assert.That(Hash(SkyTextures.Halo()), Is.EqualTo(Pinned.Halo), "halo");
                Assert.That(Hash(SkyTextures.Rainbow()), Is.EqualTo(Pinned.Rainbow), "rainbow");
                Assert.That(Hash(SkyTextures.Bloom()), Is.EqualTo(Pinned.Bloom), "bloom");
            });
        }

        private static class Pinned
        {
            public const string Moon = "b4253acf36dbe0915e7502e70b52bbf7c89a4e42f4322b72172268756986656c";
            public const string Halo = "7dbd334aeca0adbef40be860483d8ef5326a360dc0ef48c2751f091258c6c36e";
            public const string Rainbow = "a99189009bcb19df55f7c4eaca21c014d7aed9f6cd6fefbb7e3b02b8a94b9f55";
            public const string Bloom = "6776fa97390546a5e2f8b77d446e04f0ebb91d28ab59fd0c0d55bed6f5bd457e";
        }
    }
}
