using System;
using System.IO;
using System.Linq;
using Halcyon.StarterOutfit;
using NUnit.Framework;

namespace Halcyon.StarterOutfit.Tests
{
    /// <summary>The command line: it writes the files, checks them, and says what is wrong in words.</summary>
    [TestFixture]
    public class ProgramTests
    {
        private string m_bin;

        [SetUp]
        public void SetUp()
        {
            m_bin = Path.Combine(Path.GetTempPath(), "starter-outfit-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_bin);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_bin))
                Directory.Delete(m_bin, true);
        }

        private int Run(out string output, params string[] args)
        {
            StringWriter writer = new StringWriter();
            int code = Program.Run(args, writer, writer);
            output = writer.ToString();
            return code;
        }

        [Test]
        public void ItWritesEveryFileAndTellsTheHeight()
        {
            int code = Run(out string output, "--parameters", Repo.ParameterFile, "--bin", m_bin);

            Assert.That(code, Is.EqualTo(0), output);
            Assert.That(File.Exists(Path.Combine(m_bin, "assets", "StarterOutfitAssetSet", "starter_shape.dat")), Is.True);
            Assert.That(File.Exists(Path.Combine(m_bin, "assets", "StarterOutfitAssetSet", "starter_shirt.jp2")), Is.True);
            Assert.That(File.Exists(Path.Combine(m_bin, "assets", "StarterOutfitAssetSet", "StarterOutfitAssetSet.xml")), Is.True);
            Assert.That(File.Exists(Path.Combine(m_bin, "inventory", "InitialOutfitsLibrary", "InitialOutfitsLibraryItems.xml")), Is.True);
            Assert.That(output, Does.Match(@"height: 1\.\d\d m"));
        }

        [Test]
        public void ItWritesTheSameBytesTwice()
        {
            Run(out _, "--parameters", Repo.ParameterFile, "--bin", m_bin);
            byte[][] first = Directory.GetFiles(m_bin, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).Select(File.ReadAllBytes).ToArray();
            Run(out _, "--parameters", Repo.ParameterFile, "--bin", m_bin);
            byte[][] second = Directory.GetFiles(m_bin, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).Select(File.ReadAllBytes).ToArray();

            Assert.That(second.Length, Is.EqualTo(first.Length));
            for (int i = 0; i < first.Length; i++)
                Assert.That(second[i], Is.EqualTo(first[i]));
        }

        [Test]
        public void CheckIsQuietWhenTheFilesMatchAndNamesTheOnesThatDoNot()
        {
            Assert.That(Run(out string missing, "--check", "--parameters", Repo.ParameterFile, "--bin", m_bin), Is.EqualTo(1));
            Assert.That(missing, Does.Contain("starter_shape.dat").And.Contain("mise run starter-outfit:build"));

            Run(out _, "--parameters", Repo.ParameterFile, "--bin", m_bin);
            Assert.That(Run(out string fine, "--check", "--parameters", Repo.ParameterFile, "--bin", m_bin), Is.EqualTo(0), fine);

            File.AppendAllText(Path.Combine(m_bin, "assets", "StarterOutfitAssetSet", "starter_hair.dat"), "x");
            Assert.That(Run(out string stale, "--check", "--parameters", Repo.ParameterFile, "--bin", m_bin), Is.EqualTo(1));
            Assert.That(stale, Does.Contain("starter_hair.dat").And.Not.Contain("starter_shape.dat"));
        }

        [Test]
        public void CheckAcceptsATextureWithOtherBytesAndTheSamePixelsButNotOtherPixels()
        {
            Run(out _, "--parameters", Repo.ParameterFile, "--bin", m_bin);
            string shirt = Path.Combine(m_bin, "assets", "StarterOutfitAssetSet", "starter_shirt.jp2");
            byte[] written = File.ReadAllBytes(shirt);

            using (SkiaSharp.SKBitmap decoded = Halcyon.Framework.J2K.Decode(written))
                File.WriteAllBytes(shirt, Halcyon.Framework.J2K.Encode(decoded, true));
            Assert.That(File.ReadAllBytes(shirt), Is.Not.EqualTo(written), "the premise: other bytes");
            Assert.That(Run(out string same, "--check", "--parameters", Repo.ParameterFile, "--bin", m_bin), Is.EqualTo(0), same);

            using (SkiaSharp.SKBitmap other = new SkiaSharp.SKBitmap(512, 512))
            {
                other.Erase(SkiaSharp.SKColors.Gray);
                File.WriteAllBytes(shirt, Halcyon.Framework.J2K.Encode(other, true));
            }

            Assert.That(Run(out string stale, "--check", "--parameters", Repo.ParameterFile, "--bin", m_bin), Is.EqualTo(1));
            Assert.That(stale, Does.Contain("starter_shirt.jp2"));
        }

        [Test]
        public void CheckWritesNothing()
        {
            Run(out _, "--check", "--parameters", Repo.ParameterFile, "--bin", m_bin);

            Assert.That(Directory.GetFiles(m_bin, "*", SearchOption.AllDirectories), Is.Empty);
        }

        [Test]
        public void AParameterFileProblemIsAMessageAndExitOne()
        {
            string bad = Path.Combine(m_bin, "bad.toml");
            File.WriteAllText(bad, Repo.ParameterText.Replace("\nheight_33 = ", "\nheight_33 = 9.0 #"));

            int code = Run(out string output, "--parameters", bad, "--bin", Path.Combine(m_bin, "out"));

            Assert.That(code, Is.EqualTo(1));
            Assert.That(output, Does.Contain("[shape] height_33"));
            Assert.That(Directory.Exists(Path.Combine(m_bin, "out")), Is.False, "nothing is written when the file is wrong");
        }

        [Test]
        public void ABadCommandLineIsUsageAndExitTwo()
        {
            Assert.That(Run(out string output, "--bogus"), Is.EqualTo(2));
            Assert.That(output, Does.Contain("Usage"));
            Assert.That(Run(out _, "--parameters"), Is.EqualTo(2), "an option with no value");
        }

        [Test]
        public void AMissingParameterFileIsAMessage()
        {
            int code = Run(out string output, "--parameters", Path.Combine(m_bin, "none.toml"), "--bin", m_bin);

            Assert.That(code, Is.EqualTo(1));
            Assert.That(output, Does.Contain("none.toml"));
        }
    }
}
