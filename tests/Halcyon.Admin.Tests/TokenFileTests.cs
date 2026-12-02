using System;
using System.IO;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>The file a token is written to (review item 3): the file made before the request is the file written, never one found again by its name.</summary>
    [TestFixture]
    public sealed class TokenFileTests
    {
        private static readonly string Token = new string('t', 64);
        private string m_dir;

        [SetUp]
        public void MakeDirectory()
        {
            m_dir = Directory.CreateTempSubdirectory("hca").FullName;
        }

        [TearDown]
        public void RemoveDirectory()
        {
            Directory.Delete(m_dir, true);
        }

        [Test]
        public void TheTokenIsWrittenThroughTheHandleReservedBeforeTheRequest()
        {
            string path = Path.Combine(m_dir, "token");
            using (TokenFile file = TokenFile.Reserve(path, force: false))
                file.Complete(Token);

            Assert.That(File.ReadAllText(path), Is.EqualTo(Token + "\n"));
            if (!OperatingSystem.IsWindows())
                Assert.That(File.GetUnixFileMode(path), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(Directory.GetFileSystemEntries(m_dir), Has.Length.EqualTo(1));
        }

        [Test]
        public void ATemporaryFileReplacedByASymlinkBetweenReserveAndCompleteIsNotWrittenThrough()
        {
            Assume.That(OperatingSystem.IsWindows(), Is.False, "a file that is open with no sharing cannot be replaced on Windows");
            string victim = Path.Combine(m_dir, "victim");
            File.WriteAllText(victim, "precious");
            string path = Path.Combine(m_dir, "token");

            using (TokenFile file = TokenFile.Reserve(path, force: false))
            {
                File.Delete(file.TemporaryPath);
                File.CreateSymbolicLink(file.TemporaryPath, victim);

                Assert.Throws<IOException>(() => file.Complete(Token));
            }

            Assert.That(File.ReadAllText(victim), Is.EqualTo("precious"), "the token did not go through the link");
            Assert.That(File.Exists(path), Is.False, "and no file was put in the token's place");
            Assert.That(Directory.GetFileSystemEntries(m_dir), Is.EqualTo(new[] { victim }), "the link is removed, the victim stays");
        }

        [Test]
        public void AReservationThatWasNotCompletedLeavesNothingAndCannotBeCompletedLater()
        {
            string path = Path.Combine(m_dir, "token");
            TokenFile file = TokenFile.Reserve(path, force: false);
            file.Dispose();

            Assert.That(Directory.GetFileSystemEntries(m_dir), Is.Empty);
            Assert.Throws<ObjectDisposedException>(() => file.Complete(Token));
            Assert.That(Directory.GetFileSystemEntries(m_dir), Is.Empty);
        }
    }
}
