using System.IO;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>Exit codes and messages of the paths that end before a server is contacted.</summary>
    [TestFixture]
    public class ProgramTests
    {
        private static int Run(out string output, out string error, params string[] args)
        {
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            int code = Program.Run(args, o, e);
            output = o.ToString();
            error = e.ToString();
            return code;
        }

        [Test]
        public void NoArgumentsPrintsUsageAndExitsOne()
        {
            Assert.That(Run(out string output, out string error), Is.EqualTo(1));
            Assert.That(output, Does.Contain("Options:").And.Contain("--init"));
            Assert.That(error, Is.Empty);
        }

        [Test]
        public void HelpPrintsUsageAndSucceeds()
        {
            Assert.That(Run(out string output, out _, "--help"), Is.EqualTo(0));
            Assert.That(output, Does.Contain("--type"));
        }

        [Test]
        public void InitWithoutATypePrintsUsageAndExitsOne()
        {
            Assert.That(Run(out string output, out _, "--init", "--host=h", "--user=u"), Is.EqualTo(1));
            Assert.That(output, Does.Contain("Options:"));
        }

        [Test]
        public void AnUnknownTypeIsNamedAndExitsOne()
        {
            Assert.That(Run(out _, out string error, "--init", "--type=nope", "--host=h", "--user=u"), Is.EqualTo(1));
            Assert.That(error, Does.Contain("Unknown database type: nope"));
        }

        [Test]
        public void ATypeWithoutAHostOrUserPrintsUsageAndExitsOne()
        {
            Assert.That(Run(out string output, out _, "--init", "--type=core", "--user=u"), Is.EqualTo(1));
            Assert.That(output, Does.Contain("Options:"));
            Assert.That(Run(out output, out _, "--init", "--type=core", "--host=h"), Is.EqualTo(1));
            Assert.That(output, Does.Contain("Options:"));
        }

        [Test]
        public void AnUnknownOptionIsReportedAndExitsOne()
        {
            Assert.That(Run(out _, out string error, "--init", "--bogus"), Is.EqualTo(1));
            Assert.That(error, Does.Contain("Unknown option: --bogus"));
        }

        [Test]
        public void AServerThatCannotBeReachedIsReportedAndExitsOne()
        {
            // Port 1 on the loopback address: nothing listens there.
            Assert.That(Run(out _, out string error, "--init", "--type=core", "--host=127.0.0.1", "--port=1", "--user=u"), Is.EqualTo(1));
            Assert.That(error, Does.StartWith("Unable to connect to the database:"));
        }
    }
}
