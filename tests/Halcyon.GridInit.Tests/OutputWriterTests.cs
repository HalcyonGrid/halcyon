using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.GridInit.Tests
{
    [TestFixture]
    public class OutputWriterTests
    {
        private string m_dir;

        [SetUp]
        public void MakeDirectory()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-gridinit-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void RemoveDirectory()
        {
            if (Directory.Exists(m_dir))
            {
                foreach (string file in Directory.EnumerateFiles(m_dir, "*", SearchOption.AllDirectories))
                {
                    try { File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch (Exception) { }
                }
                Directory.Delete(m_dir, true);
            }
        }

        private static List<PlannedFile> Files(string config = "[Region]\nname = \"A\"\n", string secret = "TOKEN=abc123\n") => new List<PlannedFile>
        {
            new PlannedFile { Path = "config/a/Halcyon.toml", Content = config },
            new PlannedFile { Path = "secrets/a.env", Content = secret, Secret = true },
        };

        private static bool Unix => !OperatingSystem.IsWindows();

        [Test]
        public void ASecretFileIsCreatedWithMode0600InADirectoryOf0700AndAConfigurationFileIsReadable()
        {
            Assume.That(Unix);
            IReadOnlyList<FileResult> results = new OutputWriter(m_dir, force: false, dryRun: false).Write(Files());

            Assert.That(results.Select(r => r.Outcome), Has.All.EqualTo(FileOutcome.Created));
            Assert.That(File.GetUnixFileMode(Path.Combine(m_dir, "secrets", "a.env")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(File.GetUnixFileMode(Path.Combine(m_dir, "secrets")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
            Assert.That(File.GetUnixFileMode(Path.Combine(m_dir, "config", "a", "Halcyon.toml")).HasFlag(UnixFileMode.OtherRead), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(m_dir, "secrets", "a.env")), Is.EqualTo("TOKEN=abc123\n"));
        }

        [Test]
        public void ASecretFileIsNeverReadableForAMomentEvenWithAnOpenUmask()
        {
            Assume.That(Unix);
            // The file is created with 0600, so the umask cannot widen it; the check is that nothing else is ever left behind.
            new OutputWriter(m_dir, false, false).Write(Files());

            Assert.That(Directory.EnumerateFiles(m_dir, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".tmp", StringComparison.Ordinal)), Is.Empty, "no temporary file is left");
            foreach (string file in Directory.EnumerateFiles(Path.Combine(m_dir, "secrets")))
                Assert.That(File.GetUnixFileMode(file) & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite), Is.EqualTo((UnixFileMode)0));
        }

        [Test]
        public void ASecondRunWithTheSameInputsChangesNothing()
        {
            OutputWriter writer = new OutputWriter(m_dir, false, false);
            writer.Write(Files());
            DateTime before = File.GetLastWriteTimeUtc(Path.Combine(m_dir, "config", "a", "Halcyon.toml"));
            System.Threading.Thread.Sleep(20);

            IReadOnlyList<FileResult> second = new OutputWriter(m_dir, false, false).Write(Files());

            Assert.That(second.Select(r => r.Outcome), Has.All.EqualTo(FileOutcome.Unchanged));
            Assert.That(File.GetLastWriteTimeUtc(Path.Combine(m_dir, "config", "a", "Halcyon.toml")), Is.EqualTo(before));
            Assert.That(Directory.EnumerateFiles(m_dir, "*.bak*", SearchOption.AllDirectories), Is.Empty);
        }

        [Test]
        public void AFileThatDiffersIsKeptWithoutForceAndNothingIsTouched()
        {
            new OutputWriter(m_dir, false, false).Write(Files());
            File.WriteAllText(Path.Combine(m_dir, "config", "a", "Halcyon.toml"), "# edited by the operator\n");

            IReadOnlyList<FileResult> results = new OutputWriter(m_dir, false, false).Write(Files(config: "[Region]\nname = \"B\"\n"));

            Assert.That(results[0].Outcome, Is.EqualTo(FileOutcome.Kept));
            Assert.That(File.ReadAllText(Path.Combine(m_dir, "config", "a", "Halcyon.toml")), Is.EqualTo("# edited by the operator\n"));
            Assert.That(Directory.EnumerateFiles(m_dir, "*.bak*", SearchOption.AllDirectories), Is.Empty);
        }

        [Test]
        public void ForceReplacesWhatDiffersAndKeepsTheOldOneAsBakAndASecondForceKeepsBothBackups()
        {
            new OutputWriter(m_dir, false, false).Write(Files());
            string path = Path.Combine(m_dir, "config", "a", "Halcyon.toml");

            IReadOnlyList<FileResult> first = new OutputWriter(m_dir, true, false).Write(Files(config: "version two\n"));
            IReadOnlyList<FileResult> second = new OutputWriter(m_dir, true, false).Write(Files(config: "version three\n"));

            Assert.That(first[0].Outcome, Is.EqualTo(FileOutcome.Replaced));
            Assert.That(first[0].Backup, Is.EqualTo("config/a/Halcyon.toml.bak"));
            Assert.That(second[0].Backup, Is.EqualTo("config/a/Halcyon.toml.bak.1"));
            Assert.That(File.ReadAllText(path), Is.EqualTo("version three\n"));
            Assert.That(File.ReadAllText(path + ".bak"), Is.EqualTo("[Region]\nname = \"A\"\n"));
            Assert.That(File.ReadAllText(path + ".bak.1"), Is.EqualTo("version two\n"));
            Assert.That(first[1].Outcome, Is.EqualTo(FileOutcome.Unchanged), "force replaces only what differs");
        }

        [Test]
        public void ASecretEnvironmentFileGainsMissingVariablesAndNeverChangesOneItHas()
        {
            Assume.That(Unix);
            PlannedFile first = new PlannedFile { Path = "secrets/a.env", Secret = true, Content = "# h\nA=1\nB=2\n" };
            new OutputWriter(m_dir, false, false).Write(new[] { first });

            IReadOnlyList<FileResult> results = new OutputWriter(m_dir, false, false).Write(new[] { new PlannedFile { Path = "secrets/a.env", Secret = true, Content = "# h\nA=changed\nB=2\nC=3\n" } });

            string path = Path.Combine(m_dir, "secrets", "a.env");
            Assert.That(results[0].Outcome, Is.EqualTo(FileOutcome.Merged));
            Assert.That(results[0].Note, Is.EqualTo("added C"));
            Dictionary<string, string> now = EnvFile.Parse(File.ReadAllText(path));
            Assert.That(now["A"], Is.EqualTo("1"), "an existing value is never changed");
            Assert.That(now["C"], Is.EqualTo("3"));
            Assert.That(File.GetUnixFileMode(path), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(Directory.EnumerateFiles(m_dir, "*.bak*", SearchOption.AllDirectories), Is.Empty);

            // Nothing missing and a value that differs: kept, as before. With --force the whole file is replaced and the old one kept.
            Assert.That(new OutputWriter(m_dir, false, false).Write(new[] { new PlannedFile { Path = "secrets/a.env", Secret = true, Content = "A=9\nB=2\nC=3\n" } })[0].Outcome, Is.EqualTo(FileOutcome.Kept));
            Assert.That(new OutputWriter(m_dir, true, false).Write(new[] { new PlannedFile { Path = "secrets/a.env", Secret = true, Content = "A=9\nB=2\nC=3\n" } })[0].Outcome, Is.EqualTo(FileOutcome.Replaced));
        }

        [Test]
        public void ABackupOfASecretIsAsPrivateAsTheSecret()
        {
            Assume.That(Unix);
            new OutputWriter(m_dir, false, false).Write(Files());

            IReadOnlyList<FileResult> results = new OutputWriter(m_dir, true, false).Write(Files(secret: "TOKEN=other\n"));

            Assert.That(results[1].Backup, Is.EqualTo("secrets/a.env.bak"));
            Assert.That(File.GetUnixFileMode(Path.Combine(m_dir, "secrets", "a.env.bak")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(File.GetUnixFileMode(Path.Combine(m_dir, "secrets", "a.env")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        }

        [Test]
        public void ASecretFileThatWasMadeReadableIsPutBackToMode0600EvenWhenItsContentIsRight()
        {
            Assume.That(Unix);
            new OutputWriter(m_dir, false, false).Write(Files());
            string secret = Path.Combine(m_dir, "secrets", "a.env");
            File.SetUnixFileMode(secret, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            IReadOnlyList<FileResult> results = new OutputWriter(m_dir, false, false).Write(Files());

            Assert.That(results[1].Outcome, Is.EqualTo(FileOutcome.Unchanged));
            Assert.That(results[1].Note, Is.EqualTo("mode corrected to 0600"));
            Assert.That(File.GetUnixFileMode(secret), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        }

        [Test]
        public void ADryRunWritesNothingNotEvenTheDirectoryAndSaysWhatItWould()
        {
            IReadOnlyList<FileResult> results = new OutputWriter(m_dir, false, true).Write(Files());

            Assert.That(results.Select(r => r.Outcome), Has.All.EqualTo(FileOutcome.WouldCreate));
            Assert.That(Directory.Exists(m_dir), Is.False);
        }

        [Test]
        public void ADryRunOverExistingFilesChangesNothingAndReportsThatTheyExist()
        {
            new OutputWriter(m_dir, false, false).Write(Files());
            string path = Path.Combine(m_dir, "config", "a", "Halcyon.toml");
            File.WriteAllText(path, "edited\n");

            IReadOnlyList<FileResult> results = new OutputWriter(m_dir, true, true).Write(Files(config: "new\n"));

            Assert.That(results.Select(r => r.Outcome), Has.All.EqualTo(FileOutcome.Exists));
            Assert.That(File.ReadAllText(path), Is.EqualTo("edited\n"));
            Assert.That(Directory.EnumerateFiles(m_dir, "*.bak*", SearchOption.AllDirectories), Is.Empty);
        }

        [Test]
        public void AFileInPlaceOfTheOutputDirectoryIsFoundBeforeAnythingIsWritten()
        {
            File.WriteAllText(m_dir, "i am a file");

            IReadOnlyList<string> problems = new OutputWriter(m_dir, false, false).Preflight(Files());

            Assert.That(problems, Has.Count.EqualTo(1));
            Assert.That(problems[0], Does.Contain("is a file, not a directory"));
            File.Delete(m_dir);
        }

        [Test]
        public void ASymbolicLinkInPlaceOfAnOutputSubdirectoryIsRefusedBeforeAnythingIsWritten()
        {
            Assume.That(Unix);
            string elsewhere = Path.Combine(Path.GetTempPath(), "halcyon-elsewhere-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(elsewhere);
            try
            {
                Directory.CreateDirectory(m_dir);
                File.SetUnixFileMode(m_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                Directory.CreateSymbolicLink(Path.Combine(m_dir, "secrets"), elsewhere);

                IReadOnlyList<string> problems = new OutputWriter(m_dir, false, false).Preflight(Files());
                Assert.That(problems, Has.Some.Contains("is a symbolic link"));
                Assert.That(problems.First(), Does.Contain(Path.Combine(m_dir, "secrets")));
                Assert.That(Directory.EnumerateFileSystemEntries(elsewhere), Is.Empty);
                Assert.That(new OutputWriter(m_dir, false, true).Preflight(Files()), Has.Some.Contains("is a symbolic link"), "a dry run says so too");

                // A link deeper down (config/a) is found as well.
                File.Delete(Path.Combine(m_dir, "secrets"));
                Directory.CreateDirectory(Path.Combine(m_dir, "config"));
                Directory.CreateSymbolicLink(Path.Combine(m_dir, "config", "a"), elsewhere);
                Assert.That(new OutputWriter(m_dir, false, false).Preflight(Files()), Has.Some.Contains("is a symbolic link"));
            }
            finally
            {
                Directory.Delete(elsewhere, true);
            }
        }

        [TestCase(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)]
        [TestCase(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute)]
        public void AnOutputDirectoryThatGroupOrEveryoneCanWriteToIsRefused(UnixFileMode mode)
        {
            Assume.That(Unix);
            Directory.CreateDirectory(m_dir);
            File.SetUnixFileMode(m_dir, mode);

            Assert.That(new OutputWriter(m_dir, false, false).Preflight(Files()), Has.Some.Contains("can be written to by its group or by everyone"));

            File.SetUnixFileMode(m_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            Assert.That(new OutputWriter(m_dir, false, false).Preflight(Files()), Is.Empty, "0750 is fine");
        }

        [Test]
        public void AnOutputDirectoryAnotherUserOwnsIsRefusedAndOneTheWriterMadeIsNot()
        {
            Assume.That(Unix && OperatingSystem.IsLinux() && Environment.UserName != "root");
            Assert.That(new OutputWriter("/usr", false, false).Preflight(Files()), Has.Some.Contains("is not owned by you"));

            new OutputWriter(m_dir, false, false).Write(Files());
            Assert.That(new OutputWriter(m_dir, false, false).Preflight(Files()), Is.Empty, "a directory the writer made passes whatever the umask: it is not group-writable");
        }

        [Test]
        public void ADirectoryThatCannotBeWrittenToIsFoundByThePreflightAndLeavesNothingBehind()
        {
            Assume.That(Unix && Environment.UserName != "root");
            Directory.CreateDirectory(m_dir);
            File.SetUnixFileMode(m_dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                IReadOnlyList<string> problems = new OutputWriter(m_dir, false, false).Preflight(Files());

                Assert.That(problems, Has.Count.EqualTo(1));
                Assert.That(problems[0], Does.Contain("Nothing can be written under"));
                Assert.That(Directory.EnumerateFileSystemEntries(m_dir), Is.Empty);
            }
            finally
            {
                File.SetUnixFileMode(m_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        [TestCase("../outside.txt")]
        [TestCase("/etc/passwd")]
        [TestCase("a/../../b")]
        [TestCase("a\\b")]
        [TestCase("")]
        public void APathThatLeavesTheOutputDirectoryIsRefused(string path)
        {
            IReadOnlyList<string> problems = new OutputWriter(m_dir, false, false).Preflight(new[] { new PlannedFile { Path = path, Content = "x" } });

            Assert.That(problems, Has.Count.EqualTo(1));
            Assert.Throws<ArgumentException>(() => new OutputWriter(m_dir, false, false).Write(new[] { new PlannedFile { Path = path, Content = "x" } }));
        }

        [Test]
        public void ASymbolicLinkInPlaceOfAFileIsNeverWrittenThroughAndForceReplacesTheLinkNotItsTarget()
        {
            Assume.That(Unix);
            Directory.CreateDirectory(Path.Combine(m_dir, "config", "a"));
            string victim = Path.Combine(m_dir, "victim.txt");
            File.WriteAllText(victim, "keep me");
            string link = Path.Combine(m_dir, "config", "a", "Halcyon.toml");
            File.CreateSymbolicLink(link, victim);

            IReadOnlyList<FileResult> kept = new OutputWriter(m_dir, false, false).Write(Files());
            Assert.That(kept[0].Outcome, Is.EqualTo(FileOutcome.Kept));
            Assert.That(File.ReadAllText(victim), Is.EqualTo("keep me"));

            IReadOnlyList<FileResult> replaced = new OutputWriter(m_dir, true, false).Write(Files());
            Assert.That(replaced[0].Outcome, Is.EqualTo(FileOutcome.Replaced));
            Assert.That(File.ReadAllText(victim), Is.EqualTo("keep me"), "the target of the link is untouched");
            Assert.That(new FileInfo(link).LinkTarget, Is.Null, "the link was replaced by a file");
            Assert.That(File.ReadAllText(link), Is.EqualTo("[Region]\nname = \"A\"\n"));
        }

        [Test]
        public void ACreateOnlyFileIsNeverReplacedEvenWithForce()
        {
            PlannedFile file = new PlannedFile { Path = "config/notes.txt", Content = "first", CreateOnly = true };
            new OutputWriter(m_dir, false, false).Write(new[] { file });

            IReadOnlyList<FileResult> results = new OutputWriter(m_dir, true, false).Write(new[] { new PlannedFile { Path = "config/notes.txt", Content = "second", CreateOnly = true } });

            Assert.That(results[0].Outcome, Is.EqualTo(FileOutcome.Kept));
            Assert.That(File.ReadAllText(Path.Combine(m_dir, "config", "notes.txt")), Is.EqualTo("first"));
        }

        [Test]
        public void TheResultsNameFilesAndOutcomesAndNeverContent()
        {
            IReadOnlyList<FileResult> results = new OutputWriter(m_dir, false, false).Write(Files(secret: "TOKEN=very-secret-value\n"));

            foreach (FileResult result in results)
            {
                Assert.That(result.Path + result.Note + result.Backup + result.Outcome, Does.Not.Contain("very-secret-value"));
            }
        }
    }
}
