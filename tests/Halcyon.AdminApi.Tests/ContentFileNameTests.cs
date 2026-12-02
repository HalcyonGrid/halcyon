using System;
using System.IO;
using System.Linq;
using Halcyon.AdminApi.Content;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// ADR 0037 decision 8: a content request names a file, never a path. One segment of ASCII letters, digits, <c>-</c>, <c>_</c> and <c>.</c>; not starting with a dot; no <c>..</c>; no separator of
    /// either kind, drive letter or alternate stream; no trailing dot or space; not a Windows device name (with or without an extension); at most 255 characters. The rules are the same on every
    /// platform, checked before the folder is touched.
    /// </summary>
    [TestFixture]
    public sealed class ContentFileNameTests
    {
        [TestCase("region.oar")]
        [TestCase("a")]
        [TestCase("My-Region_1.tar.gz")]
        [TestCase("terrain.r32")]
        [TestCase("A.B")]
        [TestCase("1")]
        [TestCase("a-b_c.d.e")]
        [TestCase("COM10.oar")]
        [TestCase("CONSOLE.oar")]
        [TestCase("nullable.oar")]
        [TestCase("auxiliary")]
        public void AGoodNameIsAccepted(string name)
        {
            Assert.That(ContentFileName.Problem(name), Is.Null, name);
        }

        [Test]
        public void ANameOf200CharactersIsAcceptedAndOneOf201IsNot()
        {
            Assert.That(ContentFileName.Problem(new string('a', 200)), Is.Null);
            Assert.That(ContentFileName.Problem(new string('a', 201)), Is.Not.Null);
        }

        [Test]
        public void ANameThatIsAcceptedCanBeSavedBecauseItsTemporaryNameFitsTheFileSystemsLimitOf255()
        {
            // The temporary file is named .partial-<32 hex>-<name>: 42 characters more than the name.
            string name = new string('a', ContentFileName.MaxLength);
            string temporary = Path.GetFileName(Halcyon.Framework.AtomicFile.TemporaryPathFor(Path.Combine(Path.GetTempPath(), name)));
            Assert.That(temporary.Length, Is.LessThanOrEqualTo(255));
            string dir = Path.Combine(Path.GetTempPath(), "halcyon-long-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, temporary), "x");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" ")]
        [TestCase(".")]
        [TestCase("..")]
        [TestCase(".hidden")]
        [TestCase(".partial-0000-x.oar")]
        [TestCase("../a.oar")]
        [TestCase("..\\a.oar")]
        [TestCase("a/b.oar")]
        [TestCase("a\\b.oar")]
        [TestCase("/etc/passwd")]
        [TestCase("\\\\server\\share\\a.oar")]
        [TestCase("C:a.oar")]
        [TestCase("C:\\a.oar")]
        [TestCase("c:/a.oar")]
        [TestCase("a.oar:stream")]
        [TestCase("a..b.oar")]
        [TestCase("a.oar.")]
        [TestCase("a.oar ")]
        [TestCase(" a.oar")]
        [TestCase("a b.oar")]
        [TestCase("a\nb.oar")]
        [TestCase("a\rb.oar")]
        [TestCase("a\tb.oar")]
        [TestCase("a\0b.oar")]
        [TestCase("a.oar\n")]
        [TestCase("\0")]
        [TestCase("%2e%2e")]
        [TestCase("a*b.oar")]
        [TestCase("a?b.oar")]
        [TestCase("a<b.oar")]
        [TestCase("a|b.oar")]
        [TestCase("a\"b.oar")]
        [TestCase("a$b.oar")]
        [TestCase("~a.oar")]
        [TestCase("\u00e9.oar")]
        [TestCase("a\u200b.oar")]
        [TestCase("\uff0e\uff0e")]
        [TestCase("a\u2024.oar")]
        [TestCase("CON")]
        [TestCase("con")]
        [TestCase("Con.oar")]
        [TestCase("NUL")]
        [TestCase("nul.txt")]
        [TestCase("AUX")]
        [TestCase("aux.oar")]
        [TestCase("PRN")]
        [TestCase("prn.tar.gz")]
        [TestCase("COM1")]
        [TestCase("com9.oar")]
        [TestCase("COM0")]
        [TestCase("LPT1")]
        [TestCase("lpt9.png")]
        public void ABadNameIsRefused(string name)
        {
            Assert.That(ContentFileName.Problem(name), Is.Not.Null, name == null ? "null" : name.Replace("\0", "\\0").Replace("\n", "\\n"));
        }

        [Test]
        public void TheProblemNeverQuotesTheNameItRefused()
        {
            // A refused name is the caller's text: the answer says why, never echoes it (a log or a page could show it).
            Assert.That(ContentFileName.Problem("evil\nforged line.oar"), Does.Not.Contain("evil"));
        }

        [Test]
        public void TheTemporaryFilesOfASaveAreNamedByOneRuleAndNoValidNameCanBeOne()
        {
            Assert.That(ContentFileName.Problem(ContentFolder.TemporaryPrefix + "x"), Is.Not.Null);
            Assert.That(ContentFileName.IsTemporary(ContentFolder.TemporaryPrefix + Guid.NewGuid() + "-x.oar"), Is.True);
            Assert.That(ContentFileName.IsTemporary("x.oar"), Is.False);
        }
    }

    [TestFixture]
    public sealed class ContentFolderTests
    {
        private string m_dir;

        [SetUp]
        public void SetUp()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-content-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        [Test]
        public void TheFolderIsCreatedWhenMissingAndAStaleTemporaryFileIsRemovedAtStartUp()
        {
            Directory.CreateDirectory(m_dir);
            string stale = Path.Combine(m_dir, ContentFolder.TemporaryPrefix + Guid.NewGuid().ToString("N") + "-region.oar");
            File.WriteAllText(stale, "half a save");
            string keep = Path.Combine(m_dir, "keep.oar");
            File.WriteAllText(keep, "x");

            ContentFolder created = new ContentFolder(Path.Combine(m_dir, "sub", "deeper"));
            Assert.That(Directory.Exists(Path.Combine(m_dir, "sub", "deeper")), Is.True, "created when missing");
            Assert.That(created.List().Files, Is.Empty);

            ContentFolder again = new ContentFolder(m_dir);
            Assert.That(File.Exists(stale), Is.False, "a leftover temporary file is removed at start-up");
            Assert.That(File.Exists(keep), Is.True);
            Assert.That(again.List().Files.Select(f => f.Name), Is.EqualTo(new[] { "keep.oar" }));
        }

        [Test]
        public void TheListingHasNameSizeAndTimeOfRegularFilesOnlyAndNeverTheFolder()
        {
            ContentFolder folder = new ContentFolder(m_dir);
            File.WriteAllText(Path.Combine(m_dir, "b.oar"), "12345");
            File.WriteAllText(Path.Combine(m_dir, "a.r32"), "1");
            File.WriteAllText(Path.Combine(m_dir, "empty.oar"), "");
            File.WriteAllText(Path.Combine(m_dir, ".hidden"), "x");
            File.WriteAllText(Path.Combine(m_dir, "has space.oar"), "x");
            File.WriteAllText(Path.Combine(m_dir, ContentFolder.TemporaryPrefix + "1-x.oar"), "x");
            Directory.CreateDirectory(Path.Combine(m_dir, "dir.oar"));

            ContentList list = folder.List();

            Assert.That(list.Files.Select(f => (f.Name, f.Size)), Is.EqualTo(new[] { ("a.r32", 1L), ("b.oar", 5L) }), "sorted by name; no directory, no empty file, no name the rules refuse, no temporary file");
            Assert.That(list.Files[0].Modified, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromMinutes(1)));
            Assert.That(list.Truncated, Is.False);
            Assert.That(System.Text.Json.JsonSerializer.Serialize(list), Does.Not.Contain(Path.GetFileName(m_dir)), "the answer names files and never the folder's path");
        }

        [Test]
        public void TheListingStopsAtItsCapAndSaysSo()
        {
            ContentFolder folder = new ContentFolder(m_dir);
            for (int i = 0; i < ContentFolder.MaxListed + 3; i++)
                File.WriteAllText(Path.Combine(m_dir, "f" + i.ToString("D5") + ".oar"), "x");

            ContentList list = folder.List();

            Assert.That(list.Files.Count, Is.EqualTo(ContentFolder.MaxListed));
            Assert.That(list.Truncated, Is.True);
        }

        [Test]
        public void ResolvingARegularFileGivesItsFullPathInsideTheFolder()
        {
            ContentFolder folder = new ContentFolder(m_dir);
            File.WriteAllText(Path.Combine(m_dir, "region.oar"), "x");

            ContentResolution found = folder.ResolveExisting("region.oar");

            Assert.That(found.Status, Is.EqualTo(ContentStatus.Ok));
            Assert.That(found.FullPath, Is.EqualTo(Path.Combine(Path.GetFullPath(m_dir), "region.oar")));
            Assert.That(folder.ResolveExisting("missing.oar").Status, Is.EqualTo(ContentStatus.NotFound));
            Assert.That(folder.ResolveExisting("../escape.oar").Status, Is.EqualTo(ContentStatus.InvalidName));
            Directory.CreateDirectory(Path.Combine(m_dir, "adir"));
            Assert.That(folder.ResolveExisting("adir").Status, Is.EqualTo(ContentStatus.InvalidName), "a directory is not a regular file");
            File.WriteAllText(Path.Combine(m_dir, "zero.oar"), "");
            Assert.That(folder.ResolveExisting("zero.oar").Status, Is.EqualTo(ContentStatus.InvalidName), "an empty file is not an archive or a terrain: nothing to read");
        }

        [Test]
        public void ResolvingATargetToSaveIsRefusedWhenItExistsUnlessOverwriteAndNeverForADirectory()
        {
            ContentFolder folder = new ContentFolder(m_dir);
            File.WriteAllText(Path.Combine(m_dir, "taken.oar"), "old");
            Directory.CreateDirectory(Path.Combine(m_dir, "adir"));

            Assert.That(folder.ResolveTarget("new.oar", overwrite: false).Status, Is.EqualTo(ContentStatus.Ok));
            Assert.That(folder.ResolveTarget("taken.oar", overwrite: false).Status, Is.EqualTo(ContentStatus.Exists));
            Assert.That(folder.ResolveTarget("taken.oar", overwrite: true).Status, Is.EqualTo(ContentStatus.Ok));
            Assert.That(folder.ResolveTarget("adir", overwrite: true).Status, Is.EqualTo(ContentStatus.InvalidName), "never over a directory");
            Assert.That(folder.ResolveTarget("a/b.oar", overwrite: true).Status, Is.EqualTo(ContentStatus.InvalidName));
            Assert.That(File.ReadAllText(Path.Combine(m_dir, "taken.oar")), Is.EqualTo("old"), "resolving changes nothing");
        }

        [Test]
        public void ATemporaryPathIsInTheFolderAndKeepsTheNameForTheLoadersByExtension()
        {
            ContentFolder folder = new ContentFolder(m_dir);

            string temp = folder.TemporaryPathFor("terrain.png");

            Assert.That(Path.GetDirectoryName(temp), Is.EqualTo(Path.GetFullPath(m_dir)));
            Assert.That(Path.GetFileName(temp), Does.StartWith(ContentFolder.TemporaryPrefix).And.EndWith("-terrain.png"));
            Assert.That(ContentFileName.IsTemporary(Path.GetFileName(temp)), Is.True);
        }

        [Test]
        public void ASymbolicLinkInTheFolderIsFollowedAndAReplaceReplacesTheLinkNotTheTarget()
        {
            if (OperatingSystem.IsWindows())
                Assert.Ignore("Creating a symbolic link needs a privilege on Windows.");

            string outside = Path.Combine(Path.GetTempPath(), "halcyon-outside-" + Guid.NewGuid().ToString("N") + ".oar");
            File.WriteAllText(outside, "target");
            try
            {
                ContentFolder folder = new ContentFolder(m_dir);
                File.CreateSymbolicLink(Path.Combine(m_dir, "link.oar"), outside);

                Assert.That(folder.ResolveExisting("link.oar").Status, Is.EqualTo(ContentStatus.Ok), "a link made by someone with the server's disk is followed");
                Assert.That(folder.List().Files.Select(f => f.Name), Does.Contain("link.oar"));

                string temp = folder.TemporaryPathFor("link.oar");
                File.WriteAllText(temp, "new");
                folder.Publish(temp, Path.Combine(Path.GetFullPath(m_dir), "link.oar"), overwrite: true);

                Assert.That(File.ReadAllText(outside), Is.EqualTo("target"), "the save replaced the link and never wrote through it");
                Assert.That(File.ReadAllText(Path.Combine(m_dir, "link.oar")), Is.EqualTo("new"));
            }
            finally
            {
                File.Delete(outside);
            }
        }

        [Test]
        public void PublishingWithoutOverwriteNeverReplacesAndLeavesNoTemporaryFile()
        {
            ContentFolder folder = new ContentFolder(m_dir);
            string target = Path.Combine(Path.GetFullPath(m_dir), "taken.oar");
            File.WriteAllText(target, "old");
            string temp = folder.TemporaryPathFor("taken.oar");
            File.WriteAllText(temp, "new");

            Assert.Throws<IOException>(() => folder.Publish(temp, target, overwrite: false));

            Assert.That(File.ReadAllText(target), Is.EqualTo("old"), "the first file is as it was");
            Assert.That(File.Exists(temp), Is.False, "the temporary file is removed when it cannot be published");
        }
    }
}
