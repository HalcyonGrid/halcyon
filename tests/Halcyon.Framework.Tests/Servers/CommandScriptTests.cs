using System;
using NUnit.Framework;
using Halcyon.Framework.Servers;

namespace Halcyon.Framework.Tests.Servers
{
    /// <summary>
    /// A line of a console command file may hold ${NAME}, replaced by the environment variable of that name, so the file
    /// need not hold a secret (the Compose grids' test account, ADR 0028).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CommandScriptTests
    {
        private const string Variable = "HALCYON_TEST_COMMAND_SCRIPT_VALUE";

        [TearDown]
        public void Forget()
        {
            Environment.SetEnvironmentVariable(Variable, null);
        }

        [Test]
        public void AReferenceIsReplacedByTheEnvironmentVariable()
        {
            Environment.SetEnvironmentVariable(Variable, "s3cret");

            Assert.That(BaseHalcyonServer.ExpandEnvironment("ensure user Test User ${" + Variable + "} 1000 1000 a@b.c"),
                Is.EqualTo("ensure user Test User s3cret 1000 1000 a@b.c"));
        }

        [Test]
        public void AVariableThatIsNotSetIsLeftAsWritten()
        {
            Assert.That(BaseHalcyonServer.ExpandEnvironment("create user ${" + Variable + "}"), Is.EqualTo("create user ${" + Variable + "}"));
        }

        [Test]
        public void ALineWithNoReferenceIsUnchanged()
        {
            Assert.That(BaseHalcyonServer.ExpandEnvironment("create user Jo Bloggs pw $1 2 3"), Is.EqualTo("create user Jo Bloggs pw $1 2 3"));
        }
    }
}
