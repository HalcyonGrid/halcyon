using Halcyon.Admin;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>The password check of a website (ADR 0052 point 4) has no <c>halcyon-admin</c> command: an operator checks no password by hand. The drift test of <see cref="CommandTable"/> holds the rest.</summary>
    [TestFixture]
    public sealed class CredentialsCheckNoCommandTests
    {
        [Test]
        public void TheRouteIsInNoCommandWithTheReasonAndIsNoCommand()
        {
            Assert.That(CommandTable.NoCommand, Does.ContainKey("POST /v1/users/credentials:check"));
            Assert.That(CommandTable.NoCommand["POST /v1/users/credentials:check"], Is.EqualTo("an operator checks no password by hand"));
            Assert.That(CommandTable.All, Has.None.Matches<CommandSpec>(c => c.Route == "/v1/users/credentials:check"));
        }
    }
}
