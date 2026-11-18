using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>What the tool does with a server that sends what a server should not: a token that is not a token, a body of the wrong shape, a body cut short.</summary>
    [TestFixture]
    public sealed class HostileServerTests
    {
        private static readonly string Token = new string('a', 64);
        private static readonly string Id = "123e4567-e89b-12d3-a456-426614174000";

        private static Dictionary<string, string> Shell() => new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token, ["PW"] = "a-password" };

        private static string Login(string token) => "{\"token\":" + System.Text.Json.JsonSerializer.Serialize(token) + ",\"tokenType\":\"Bearer\",\"details\":{\"tokenId\":\"abc\",\"kind\":\"user\"}}";

        private static void AssertNoControlCharacters(string text)
        {
            foreach (char c in text)
                Assert.That(char.IsControl(c) && c != '\n' && c != '\r', Is.False, "U+" + ((int)c).ToString("X4") + " reached the terminal");
        }

        [TestCase("short")]
        [TestCase("has space in it, long enough to pass a length check")]
        [TestCase("")]
        public async Task ATokenThatIsNotATokenIsNeverPrintedOrWritten(string hostile)
        {
            string dir = Directory.CreateTempSubdirectory("hca").FullName;
            try
            {
                foreach (string[] extra in new[] { Array.Empty<string>(), new[] { "--json" }, new[] { "--token-out", Path.Combine(dir, "t") } })
                {
                    CliResult result = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW" }.Concat(extra).ToArray(), handler: new RecordingHandler(200, Login(hostile)));

                    Assert.That(result.Exit, Is.EqualTo(1), string.Join(" ", extra));
                    Assert.That(result.Out, Is.Empty, "nothing reaches standard output");
                    Assert.That(result.Error, Does.Contain("bad_answer"));
                    AssertNoControlCharacters(result.Out + result.Error);
                    Assert.That(Directory.GetFileSystemEntries(dir), Is.Empty, "nothing is written, and no temporary file is left");
                }
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public async Task ATerminalEscapeSequenceInPlaceOfATokenIsNeverPrinted()
        {
            string hostile = "\u001b]0;pwned\u0007\u001b[2J" + Token;
            Assert.That(hostile, Does.Contain("\u001b"), "the test itself carries the escape");
            CliResult result = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW" }, handler: new RecordingHandler(200, Login(hostile)));

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Out, Is.Empty);
            Assert.That(result.Error, Does.Contain("bad_answer"));
            AssertNoControlCharacters(result.Out + result.Error);
        }

        [Test]
        public async Task ARealLookingTokenStillWorks()
        {
            CliResult result = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW" }, handler: new RecordingHandler(200, Login(Token)));
            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out, Is.EqualTo(Token + Environment.NewLine));
        }
    }
}
