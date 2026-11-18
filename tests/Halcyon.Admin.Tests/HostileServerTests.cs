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

        private sealed class CutShortStream : Stream
        {
            private int m_sent;

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (m_sent > 0)
                    throw new IOException("the connection closed with secret-text in this message");
                m_sent = Math.Min(count, 10);
                for (int i = 0; i < m_sent; i++)
                    buffer[offset + i] = (byte)'{';
                return m_sent;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private sealed class CutShortHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancel)
                => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(new CutShortStream()) });
        }

        [Test]
        public async Task AnAnswerCutShortIsAConnectionErrorNotAStackTrace()
        {
            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", Id }, handler: new CutShortHandler());

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("connection_failed").And.Not.Contain("   at ").And.Not.Contain("secret-text"));
        }

        [Test]
        public async Task AnythingUnforeseenIsOneLineWithTheTypeNameAndNoMessage()
        {
            RecordingHandler handler = new RecordingHandler(_ => throw new InvalidOperationException("secret-text"));
            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", Id }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("InvalidOperationException").And.Not.Contain("secret-text").And.Not.Contain("   at "));
            Assert.That(result.Error.TrimEnd().Split('\n').Length, Is.EqualTo(1));
        }

        [TestCase("{\"id\":\"x\",\"revocation\":5}")]
        [TestCase("{\"id\":\"x\",\"revocation\":{\"a\":1}}")]
        [TestCase("{\"id\":\"x\",\"revocation\":[\"failed\"]}")]
        [TestCase("{\"id\":\"x\",\"revocation\":true}")]
        [TestCase("[]")]
        [TestCase("5")]
        [TestCase("null")]
        [TestCase("{\"id\":\"x\",\"id\":\"y\"}")]
        [TestCase("{\"id\":")]
        public async Task AnAnswerOfTheWrongShapeIsAnHonestBadAnswerAndNeverACrash(string body)
        {
            CliResult result = await Cli.Run(Shell(), new[] { "user", "block", Id }, handler: new RecordingHandler(200, body));

            Assert.That(result.Exit, Is.EqualTo(1), result.Out + result.Error);
            Assert.That(result.Error, Does.Contain("bad_answer").And.Not.Contain("   at "));
        }

        [Test]
        public async Task AFailedRevocationIsStillTheRevocationMessageWhateverElseIsWrongWithTheAnswer()
        {
            CliResult result = await Cli.Run(Shell(), new[] { "user", "block", Id }, handler: new RecordingHandler(200, "{\"revocation\":\"failed\",\"note\":7,\"changed\":\"yes\",\"state\":{\"a\":1}}"));

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("NOT revoked"));
        }

        [TestCase("{\"users\":\"x\",\"next\":null}")]
        [TestCase("{\"users\":{\"a\":1}}")]
        public async Task AListThatIsNotAListIsABadAnswer(string body)
        {
            CliResult result = await Cli.Run(Shell(), new[] { "user", "list" }, handler: new RecordingHandler(200, body));

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("bad_answer"));
        }

        [Test]
        public async Task ATokenAnswerWithTheWrongTypesIsABadAnswer()
        {
            foreach (string body in new[] { "{\"token\":5}", "{\"token\":null}", "{\"token\":[\"a\"]}", "[]" })
            {
                CliResult result = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW" }, handler: new RecordingHandler(200, body));
                Assert.That(result.Exit, Is.EqualTo(1), body);
                Assert.That(result.Error, Does.Contain("bad_answer").And.Not.Contain("   at "), body);
            }
        }

        [Test]
        public async Task ServerTextKeepsNewlinesAndTabsButNeverACarriageReturn()
        {
            CliResult result = await Cli.Run(Shell(), new[] { "region", "by-port", "9000", "--xml" }, handler: new RecordingHandler(200, "<a>\r\n\t<b/>\rEVIL</a>\u001b[2J"));

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out.Replace(Environment.NewLine, "\n"), Is.EqualTo("<a>\n\t<b/>EVIL</a>?[2J\n"));
        }

        [Test]
        public async Task AnIssuedTokenOnATerminalComesWithAHintToKeepItInAFile()
        {
            string[] login = { "login", "--name", "Grid Owner", "--password-env", "PW" };
            RecordingHandler handler = new RecordingHandler(200, Login(Token));

            Assert.That((await Cli.Run(Shell(), login, handler: handler, outputIsTerminal: true)).Error, Does.Contain("--token-out"));
            Assert.That((await Cli.Run(Shell(), login.Append("--json").ToArray(), handler: handler, outputIsTerminal: true)).Error, Does.Contain("--token-out"));
            Assert.That((await Cli.Run(Shell(), login, handler: handler, outputIsTerminal: false)).Error, Does.Not.Contain("--token-out"), "a pipe is a script, which is not nagged");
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
