using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>The command line without a server: help, usage errors and their exit code, exactly what is sent, and what is printed.</summary>
    [TestFixture]
    public sealed class CommandLineTests
    {
        private static readonly string Token = new string('a', 64);
        private static readonly string Id = "123e4567-e89b-12d3-a456-426614174000";

        private static Dictionary<string, string> Shell() => new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };

        [Test]
        public async Task NoArgumentsPrintsTheHelpAndIsAUsageError()
        {
            CliResult result = await Cli.Run();
            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(result.Error, Does.Contain("Command groups"));
            Assert.That(result.Out, Is.Empty);
        }

        [Test]
        public async Task HelpAtEveryLevelNamesWhatIsBelowIt()
        {
            CliResult top = await Cli.Run("--help");
            Assert.That(top.Exit, Is.EqualTo(0));
            foreach ((string group, _) in CommandTable.Groups)
                Assert.That(top.Out, Does.Contain(group));
            Assert.That(top.Out, Does.Contain("login").And.Contain("Exit codes"));

            CliResult user = await Cli.Run("user", "--help");
            Assert.That(user.Exit, Is.EqualTo(0));
            Assert.That(user.Out, Does.Contain("create").And.Contain("passwd").And.Contain("delete"));

            CliResult create = await Cli.Run("user", "create", "--help");
            Assert.That(create.Exit, Is.EqualTo(0));
            Assert.That(create.Out, Does.Contain("--password-env").And.Contain("POST /v1/users").And.Contain("users:write"));

            Assert.That((await Cli.Run("-h")).Exit, Is.EqualTo(0));
            Assert.That((await Cli.Run("--version")).Out, Does.StartWith("halcyon-admin "));
        }

        [Test]
        public async Task EveryCommandHasHelpThatNamesItsRoute()
        {
            foreach (CommandSpec command in CommandTable.All)
            {
                string[] args = (command.Group == null ? new[] { command.Verb } : new[] { command.Group, command.Verb }).Concat(new[] { "--help" }).ToArray();
                CliResult result = await Cli.Run(args);
                Assert.That(result.Exit, Is.EqualTo(0), command.Name);
                Assert.That(result.Out, Does.Contain(command.Method + " " + command.Route), command.Name);
            }
        }

        [TestCase("frobnicate")]
        [TestCase("user frobnicate")]
        [TestCase("user list --frobnicate 1")]
        [TestCase("user show")]
        [TestCase("user show 123e4567-e89b-12d3-a456-426614174000 extra")]
        [TestCase("user list --limit 0")]
        [TestCase("user list --limit 201")]
        [TestCase("user list --limit")]
        [TestCase("user list --limit 5 --limit 6")]
        [TestCase("user list --output yaml")]
        [TestCase("user list --json --output table")]
        [TestCase("user list --timeout 0")]
        [TestCase("region update 123e4567-e89b-12d3-a456-426614174000")]
        [TestCase("region create --name X")]
        [TestCase("region update 123e4567-e89b-12d3-a456-426614174000 --enabled maybe")]
        [TestCase("token create --label x")]
        public async Task AWrongCommandLineExitsWith2AndSendsNothing(string line)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");
            CliResult result = await Cli.Run(Shell(), line.Split(' '), handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2), result.Error);
            Assert.That(handler.Sent, Is.Empty);
            Assert.That(result.Error, Does.StartWith("halcyon-admin: "));
        }

        [Test]
        public async Task ArgumentsCannotReachAnotherRouteParameterOrProperty()
        {
            foreach (string[] args in new[]
            {
                new[] { "access", "grant", Id, "users:read/../../x" },
                new[] { "access", "grant", Id, "Users:Read" },
                new[] { "access", "remove", Id, "users:read\n" },
                new[] { "role-template", "show", "a/b" },
                new[] { "role-template", "show", "ADMINISTRATOR" },
                new[] { "token", "revoke", Token },
                new[] { "token", "revoke", "../" },
                new[] { "region", "by-port", "90 00" },
                new[] { "region", "by-port", "9000", "--host", "a&format=x" },
                new[] { "im", "show", "not-a-uuid" },
            })
            {
                RecordingHandler handler = new RecordingHandler(200, "{}");
                CliResult result = await Cli.Run(Shell(), args, handler: handler);
                Assert.That(result.Exit, Is.EqualTo(2), string.Join(" ", args) + " -> " + result.Out);
                Assert.That(handler.Sent, Is.Empty, string.Join(" ", args));
                Assert.That(result.Error, Does.Not.Contain(Token), "a token given as an identifier is not echoed");
            }
        }

        [Test]
        public async Task AnAccountNameThatLooksLikeAPathOrAQueryOnlyEverReachesTheSearchAsAnEscapedValue()
        {
            foreach (string typed in new[] { "../tokens", Id + "/password", Id + "?x=1", "a&limit=1", "x#y" })
            {
                RecordingHandler handler = new RecordingHandler(200, "{\"users\":[],\"offset\":0,\"limit\":200,\"next\":null}");
                CliResult result = await Cli.Run(Shell(), new[] { "user", "show", typed }, handler: handler);

                Assert.That(result.Exit, Is.EqualTo(1), typed);
                Assert.That(handler.Sent, Has.Count.EqualTo(1), typed);
                Uri sent = new Uri(handler.Sent[0].Uri);
                Assert.That(sent.AbsolutePath, Is.EqualTo("/v1/users"), typed);
                Assert.That(sent.Query.TrimStart('?').Split('&').Select(p => p.Split('=')[0]), Is.EqualTo(new[] { "name", "limit", "offset" }), typed + ": it adds no parameter");
                Assert.That(handler.Sent[0].Method, Is.EqualTo("GET"));
            }
        }

        [Test]
        public async Task AQueryValueIsEscapedAndANameCannotAddAParameter()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"users\":[],\"offset\":0,\"limit\":50,\"next\":null}");
            CliResult result = await Cli.Run(Shell(), new[] { "user", "list", "--name", "a&limit=1 b" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/users?name=a%26limit%3D1%20b"));
        }

        [Test]
        public async Task ABodyIsWrittenByAJsonWriterSoAQuoteStaysInItsValue()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"id\":\"" + Id + "\",\"name\":\"x\"}");
            Dictionary<string, string> shell = Shell();
            shell["PW"] = "pass\"word\\with\nodd";
            CliResult result = await Cli.Run(shell, new[] { "user", "create", "--first", "Jane\",\"x\":\"y", "--last", "Doe", "--password-env", "PW", "--start-region-x", "1000" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            using System.Text.Json.JsonDocument body = System.Text.Json.JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "firstName", "lastName", "password", "startRegionX" }));
            Assert.That(body.RootElement.GetProperty("firstName").GetString(), Is.EqualTo("Jane\",\"x\":\"y"));
            Assert.That(body.RootElement.GetProperty("password").GetString(), Is.EqualTo("pass\"word\\with\nodd"));
            Assert.That(body.RootElement.GetProperty("startRegionX").GetInt32(), Is.EqualTo(1000));
        }

        [Test]
        public async Task ARequestCarriesTheTokenInTheHeaderAndOnlyToRoutesThatNeedOne()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"status\":\"up\"}");
            Assert.That((await Cli.Run(Shell(), new[] { "health" }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That(handler.Sent.Single().Authorization, Is.Null, "health needs no token and gets none");

            handler = new RecordingHandler(200, "{\"tokenId\":\"x\",\"revoked\":true}");
            Assert.That((await Cli.Run(Shell(), new[] { "logout" }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That(handler.Sent.Single().Authorization, Is.EqualTo("Bearer " + Token));
            Assert.That(handler.Sent.Single().Uri, Does.Not.Contain(Token));
        }

        [Test]
        public async Task ATokenOnTheCommandLineWarnsOnceAndWorks()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"tokenId\":\"x\",\"revoked\":true}");
            CliResult result = await Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701" }, new[] { "logout", "--token", Token }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0));
            Assert.That(result.Error.Split("warning:").Length - 1, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("process list").And.Not.Contain(Token));
            Assert.That(result.Out, Does.Not.Contain(Token));
        }

        [Test]
        public async Task ATokenFileIsReadAndAGroupReadableOneIsWarnedAbout()
        {
            string dir = Directory.CreateTempSubdirectory("hca").FullName;
            try
            {
                string file = Path.Combine(dir, "token");
                File.WriteAllText(file, Token + "\n");
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);

                RecordingHandler handler = new RecordingHandler(200, "{\"tokenId\":\"x\",\"revoked\":true}");
                CliResult result = await Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701" }, new[] { "logout", "--token-file", file }, handler: handler);

                Assert.That(result.Exit, Is.EqualTo(0), result.Error);
                Assert.That(handler.Sent.Single().Authorization, Is.EqualTo("Bearer " + Token));
                Assert.That(result.Error, Does.Not.Contain(Token));

                if (!OperatingSystem.IsWindows())
                {
                    // A token file that group or others can read is refused: the token is as good as published.
                    foreach (UnixFileMode loose in new[] { UnixFileMode.GroupRead, UnixFileMode.OtherRead, UnixFileMode.GroupWrite, UnixFileMode.OtherExecute })
                    {
                        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | loose);
                        RecordingHandler none = new RecordingHandler(200, "{}");
                        foreach (Dictionary<string, string> shell in new[]
                        {
                            new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701" },
                            new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN_FILE"] = file },
                        })
                        {
                            CliResult refused = await Cli.Run(shell, shell.ContainsKey("HALCYON_ADMIN_TOKEN_FILE") ? new[] { "logout" } : new[] { "logout", "--token-file", file }, handler: none);
                            Assert.That(refused.Exit, Is.EqualTo(2), loose.ToString());
                            Assert.That(refused.Error, Does.Contain("chmod 600").And.Not.Contain(Token));
                        }
                        Assert.That(none.Sent, Is.Empty, "nothing is sent with a token that anyone could have read");
                    }
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                Dictionary<string, string> both = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701" };
                Assert.That((await Cli.Run(both, new[] { "logout", "--token-file", file, "--token", Token })).Exit, Is.EqualTo(2));
                Assert.That((await Cli.Run(both, new[] { "logout", "--token-file", Path.Combine(dir, "nothing") })).Exit, Is.EqualTo(2));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public async Task ATokenFromTheEnvironmentFileOrAPromptIsUsedInThatOrderAndNoTokenIsAUsageError()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"tokenId\":\"x\",\"revoked\":true}");
            Dictionary<string, string> none = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701" };

            CliResult missing = await Cli.Run(none, new[] { "logout" }, handler: handler);
            Assert.That(missing.Exit, Is.EqualTo(2));
            Assert.That(missing.Error, Does.Contain("HALCYON_ADMIN_TOKEN"));
            Assert.That(handler.Sent, Is.Empty);

            CliResult prompted = await Cli.Run(none, new[] { "logout" }, secrets: prompt => prompt == "Token: " ? Token : null, handler: handler);
            Assert.That(prompted.Exit, Is.EqualTo(0));
            Assert.That(handler.Sent.Single().Authorization, Is.EqualTo("Bearer " + Token));

            CliResult shaped = await Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_TOKEN"] = "bad token\r\nX-Evil: 1" }, new[] { "logout" }, handler: handler);
            Assert.That(shaped.Exit, Is.EqualTo(2));
            Assert.That(shaped.Error, Does.Not.Contain("Evil"));
        }

        [TestCase(401, 3)]
        [TestCase(403, 3)]
        [TestCase(400, 1)]
        [TestCase(404, 1)]
        [TestCase(409, 1)]
        [TestCase(500, 1)]
        [TestCase(503, 1)]
        public async Task AnErrorOfTheApiIsPrintedWithItsCodeAndMapsToAnExitCode(int status, int exit)
        {
            RecordingHandler handler = new RecordingHandler(status, "{\"error\":\"some_code\",\"message\":\"Something happened.\"}");
            CliResult table = await Cli.Run(Shell(), new[] { "user", "show", Id }, handler: handler);

            Assert.That(table.Exit, Is.EqualTo(exit));
            Assert.That(table.Out, Is.Empty);
            Assert.That(table.Error, Is.EqualTo("halcyon-admin: some_code: Something happened. (HTTP " + status + ")" + Environment.NewLine));

            CliResult json = await Cli.Run(Shell(), new[] { "user", "show", Id, "--output", "json" }, handler: handler);
            Assert.That(json.Exit, Is.EqualTo(exit));
            using System.Text.Json.JsonDocument error = System.Text.Json.JsonDocument.Parse(json.Error);
            Assert.That(error.RootElement.GetProperty("error").GetString(), Is.EqualTo("some_code"));
            Assert.That(error.RootElement.GetProperty("message").GetString(), Is.EqualTo("Something happened."));
        }

        [Test]
        public async Task AnAnswerThatIsNotTheApisErrorShapeIsStillReportedByStatus()
        {
            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", Id }, handler: new RecordingHandler(502, "<html>Bad gateway</html>"));

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("http_502").And.Not.Contain("<html>"));
        }

        [Test]
        public async Task AServerMessageCannotCarryControlCharactersToTheTerminal()
        {
            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", Id },
                handler: new RecordingHandler(400, "{\"error\":\"bad\\u001b[2J\",\"message\":\"line\\nbreak \\u001b]0;pwned\\u0007 \\u202Eevil\"}"));

            foreach (char bad in new[] { '\u001b', '\u0007', '\u202E' })
                Assert.That(result.Error.IndexOf(bad), Is.EqualTo(-1), "U+" + (int)bad);
            Assert.That(result.Error.TrimEnd().Split('\n').Length, Is.EqualTo(1));
        }

        [Test]
        public async Task AnUnreachableServerIsAnErrorThatNamesTheAddressAndNoSecret()
        {
            RecordingHandler handler = new RecordingHandler(_ => throw new HttpRequestException("refused", new System.Net.Sockets.SocketException(111)));
            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", Id }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("connection_failed").And.Contain("127.0.0.1:9701").And.Not.Contain(Token));
        }

        [Test]
        public async Task ARedirectIsNeverFollowed()
        {
            RecordingHandler handler = new RecordingHandler(_ => (302, "", r => r.Headers.Location = new Uri("http://evil.example/steal")));
            CliResult result = await Cli.Run(Shell(), new[] { "user", "show", Id }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("unexpected_redirect"));
            Assert.That(handler.Sent, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task AnAddressWithCredentialsOrAQueryIsRefusedAndAPlainHttpAddressOffHostWarns()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"status\":\"up\"}");
            Assert.That((await Cli.Run(null, new[] { "health", "--url", "http://user:secret@127.0.0.1:9701" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(null, new[] { "health", "--url", "http://127.0.0.1:9701/?a=1" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(null, new[] { "health", "--url", "ftp://127.0.0.1" }, handler: handler)).Exit, Is.EqualTo(2));
            CliResult refused = await Cli.Run(null, new[] { "health", "--url", "http://user:secret@127.0.0.1:9701" }, handler: handler);
            Assert.That(refused.Error, Does.Not.Contain("secret"));

            CliResult plain = await Cli.Run(null, new[] { "health", "--url", "http://grid.example.org:9701/api" }, handler: handler);
            Assert.That(plain.Exit, Is.EqualTo(0));
            Assert.That(plain.Error, Does.Contain("plain http"));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://grid.example.org:9701/api/v1/health"), "a path in the address (a reverse proxy's prefix) is kept");
        }

        [Test]
        public async Task AReadIsRetriedWhenTheServerAsksAndAWriteIsNot()
        {
            int calls = 0;
            RecordingHandler read = new RecordingHandler(_ => ++calls == 1 ? (503, "{\"error\":\"unavailable\",\"message\":\"later\"}", r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1))) : (200, "{\"users\":[],\"offset\":0,\"limit\":50,\"next\":null}", null));
            Assert.That((await Cli.Run(Shell(), new[] { "user", "list" }, handler: read)).Exit, Is.EqualTo(0));
            Assert.That(read.Sent, Has.Count.EqualTo(2));

            RecordingHandler write = new RecordingHandler(_ => (503, "{\"error\":\"unavailable\",\"message\":\"later\"}", r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1))));
            CliResult result = await Cli.Run(Shell(), new[] { "user", "block", Id }, handler: write);
            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(write.Sent, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ADestructiveCommandNeedsYesOrAnAnswerAtATerminal()
        {
            string answer = "{\"id\":\"" + Id + "\",\"changed\":true,\"state\":\"blocked\",\"revoked\":true,\"revocation\":\"applied\",\"note\":\"n\"}";
            RecordingHandler handler = new RecordingHandler(200, answer);

            Assert.That((await Cli.Run(Shell(), new[] { "user", "delete", Id }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That(handler.Sent, Is.Empty, "no terminal and no --yes");

            Assert.That((await Cli.Run(Shell(), new[] { "user", "delete", Id }, input: "no\n", terminal: true, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That(handler.Sent, Is.Empty);

            Assert.That((await Cli.Run(Shell(), new[] { "user", "delete", Id }, input: "yes\n", terminal: true, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That(handler.Sent, Has.Count.EqualTo(1));

            Assert.That((await Cli.Run(Shell(), new[] { "user", "delete", Id, "--yes" }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That(handler.Sent, Has.Count.EqualTo(2));
        }

        [TestCase("applied", 0, null)]
        [TestCase("not_needed", 0, null)]
        [TestCase("recorded", 0, "recorded and applied within seconds")]
        [TestCase("no_store", 0, "no token store")]
        [TestCase("failed", 1, "NOT revoked")]
        public async Task TheHonestOutcomeIsShownAndAFailedRevocationIsAnError(string revocation, int exit, string note)
        {
            string answer = "{\"id\":\"" + Id + "\",\"changed\":true,\"state\":\"blocked\",\"revoked\":" + (revocation == "applied" ? "true" : "false") + ",\"revocation\":\"" + revocation + "\",\"note\":\"The server's note.\"}";
            CliResult result = await Cli.Run(Shell(), new[] { "user", "block", Id }, handler: new RecordingHandler(200, answer));

            Assert.That(result.Exit, Is.EqualTo(exit));
            Assert.That(result.Out, Does.Contain("revocation").And.Contain(revocation).And.Contain("The server's note."));
            if (note != null)
                Assert.That(result.Error, Does.Contain(note));
        }

        [Test]
        public async Task JsonOutputIsTheServersAnswerAndTableOutputIsAlignedColumns()
        {
            string answer = "{\"users\":[{\"id\":\"" + Id + "\",\"name\":\"Jane Doe\",\"email\":\"j@example.org\",\"state\":\"active\",\"lastLogin\":null},{\"id\":\"" + Guid.Empty + "\",\"name\":\"A B\",\"email\":null,\"state\":\"blocked\",\"lastLogin\":\"2026-11-17T10:00:00+00:00\"}],\"offset\":0,\"limit\":2,\"next\":2}";
            RecordingHandler handler = new RecordingHandler(200, answer);

            CliResult json = await Cli.Run(Shell(), new[] { "user", "list", "--json" }, handler: handler);
            using (System.Text.Json.JsonDocument parsed = json.Json())
                Assert.That(parsed.RootElement.GetProperty("users").GetArrayLength(), Is.EqualTo(2));

            CliResult table = await Cli.Run(Shell(), new[] { "user", "list" }, handler: handler);
            string[] lines = table.Out.TrimEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            Assert.That(lines[0], Does.StartWith("id").And.Contain("name").And.Contain("email"));
            Assert.That(lines[1], Does.Contain("Jane Doe").And.Contain("j@example.org"));
            Assert.That(lines[2], Does.Contain("blocked").And.Contain("-"));
            Assert.That(lines[1].IndexOf("Jane Doe", StringComparison.Ordinal), Is.EqualTo(lines[2].IndexOf("A B", StringComparison.Ordinal)), "columns line up");
            Assert.That(lines.Last(), Does.Contain("--offset 2"), "the next page is offered");
        }

        [Test]
        public async Task PasswordsComeFromAVariableAFileOrAPromptAndAreNeverPrinted()
        {
            string dir = Directory.CreateTempSubdirectory("hca").FullName;
            try
            {
                string file = Path.Combine(dir, "pw");
                File.WriteAllText(file, "from-a-file-pw\n");
                string answer = "{\"id\":\"" + Id + "\",\"name\":\"Jane Doe\"}";
                Dictionary<string, string> shell = Shell();
                shell["PW"] = "from-the-env-pw";

                foreach ((string[] extra, Func<string, string> secrets, string expected) in new (string[], Func<string, string>, string)[]
                {
                    (new[] { "--password-env", "PW" }, null, "from-the-env-pw"),
                    (new[] { "--password-file", file }, null, "from-a-file-pw"),
                    (Array.Empty<string>(), prompt => "typed-pw", "typed-pw"),
                })
                {
                    RecordingHandler handler = new RecordingHandler(201, answer);
                    CliResult result = await Cli.Run(shell, new[] { "user", "create", "--first", "Jane", "--last", "Doe" }.Concat(extra).ToArray(), secrets: secrets, handler: handler);

                    Assert.That(result.Exit, Is.EqualTo(0), result.Error);
                    Assert.That(handler.Sent.Single().Body, Does.Contain("\"password\":\"" + expected + "\""));
                    Assert.That(handler.Sent.Single().Uri, Does.Not.Contain(expected));
                    Assert.That(result.Out + result.Error, Does.Not.Contain(expected));
                }

                Assert.That((await Cli.Run(shell, new[] { "user", "create", "--first", "Jane", "--last", "Doe" })).Exit, Is.EqualTo(2), "no terminal, no variable, no file");
                Assert.That((await Cli.Run(shell, new[] { "user", "create", "--first", "Jane", "--last", "Doe", "--password-env", "PW", "--password-file", file })).Exit, Is.EqualTo(2));
                Assert.That((await Cli.Run(shell, new[] { "user", "create", "--first", "Jane", "--last", "Doe", "--password-env", "NOPE" })).Exit, Is.EqualTo(2));

                int asked = 0;
                CliResult mismatch = await Cli.Run(shell, new[] { "user", "create", "--first", "Jane", "--last", "Doe" }, secrets: _ => asked++ == 0 ? "one-entry" : "other-entry", handler: new RecordingHandler(201, answer));
                Assert.That(mismatch.Exit, Is.EqualTo(2));
                Assert.That(mismatch.Error, Does.Not.Contain("one-entry").And.Not.Contain("other-entry"));

                Assert.That((await Cli.Run(shell, new[] { "user", "create", "--first", "Jane", "--last", "Doe", "--password", "oops" })).Exit, Is.EqualTo(2), "there is no option that takes a password on the command line");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public async Task ALoginPrintsTheBareTokenAndASavedTokenGoesToAFileOnly()
        {
            string answer = "{\"token\":\"" + Token + "\",\"tokenType\":\"Bearer\",\"details\":{\"tokenId\":\"abc\",\"kind\":\"user\",\"scopes\":[\"users:read\"],\"issuedAt\":\"2026-11-17T10:00:00+00:00\",\"expiresAt\":\"2026-11-17T22:00:00+00:00\"}}";
            Dictionary<string, string> shell = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["PW"] = "a-password" };
            string dir = Directory.CreateTempSubdirectory("hca").FullName;
            try
            {
                CliResult bare = await Cli.Run(shell, new[] { "login", "--name", "Grid Owner", "--password-env", "PW" }, handler: new RecordingHandler(200, answer));
                Assert.That(bare.Exit, Is.EqualTo(0));
                Assert.That(bare.Out, Is.EqualTo(Token + Environment.NewLine), "standard output is the token and nothing else");
                Assert.That(bare.Error, Does.Contain("shown once").And.Contain("users:read").And.Not.Contain(Token));

                string file = Path.Combine(dir, "token");
                RecordingHandler handler = new RecordingHandler(200, answer);
                CliResult saved = await Cli.Run(shell, new[] { "login", "--name", "Grid Owner", "--password-env", "PW", "--token-out", file }, handler: handler);
                Assert.That(saved.Exit, Is.EqualTo(0), saved.Error);
                Assert.That(saved.Out, Is.Empty);
                Assert.That(saved.Error, Does.Not.Contain(Token));
                Assert.That(File.ReadAllText(file), Is.EqualTo(Token + "\n"));
                if (!OperatingSystem.IsWindows())
                    Assert.That(File.GetUnixFileMode(file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
                Assert.That(Directory.GetFiles(dir).Length, Is.EqualTo(1), "no temporary file is left");

                handler = new RecordingHandler(200, answer);
                CliResult again = await Cli.Run(shell, new[] { "login", "--name", "Grid Owner", "--password-env", "PW", "--token-out", file }, handler: handler);
                Assert.That(again.Exit, Is.EqualTo(2), "an existing file is not replaced without --force");
                Assert.That(handler.Sent, Is.Empty, "and nothing is sent, so no token is issued that cannot be kept");

                CliResult forced = await Cli.Run(shell, new[] { "login", "--name", "Grid Owner", "--password-env", "PW", "--token-out", file, "--force" }, handler: new RecordingHandler(200, answer));
                Assert.That(forced.Exit, Is.EqualTo(0));

                CliResult json = await Cli.Run(shell, new[] { "login", "--name", "Grid Owner", "--password-env", "PW", "--token-out", Path.Combine(dir, "other"), "--json" }, handler: new RecordingHandler(200, answer));
                Assert.That(json.Out, Does.Not.Contain(Token));

                CliResult failed = await Cli.Run(shell, new[] { "login", "--name", "Grid Owner", "--password-env", "PW", "--token-out", Path.Combine(dir, "third") },
                    handler: new RecordingHandler(401, "{\"error\":\"invalid_credentials\",\"message\":\"no\"}"));
                Assert.That(failed.Exit, Is.EqualTo(3));
                Assert.That(Directory.GetFiles(dir).Select(Path.GetFileName), Is.EquivalentTo(new[] { "token", "other" }), "a failed request leaves no file behind");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Test]
        public async Task RegionByPortCanPrintTheToolkitsXmlAsItIs()
        {
            string xml = "<Regions>\n  <Root><Config sim_name=\"A\"/></Root>\n</Regions>";
            RecordingHandler handler = new RecordingHandler(200, xml);
            CliResult result = await Cli.Run(Shell(), new[] { "region", "by-port", "9000", "--xml", "--host", "sim.example.org" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/regions/by-port/9000?host=sim.example.org&format=regionxml"));
            Assert.That(result.Out.Replace("\r\n", "\n"), Is.EqualTo(xml + "\n"));
        }

        [Test]
        public async Task ScopesAreRepeatedOrCommaSeparatedAndASecondTokenOptionOfTheSameNameIsRefused()
        {
            RecordingHandler handler = new RecordingHandler(201, "{\"token\":\"" + Token + "\",\"tokenType\":\"Bearer\",\"details\":{\"tokenId\":\"a\"}}");
            CliResult result = await Cli.Run(Shell(), new[] { "token", "create", "--label", "site", "--scope", "users:read", "--scope", "users:write,regions:read", "--expires-at", "2027-01-01" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            using System.Text.Json.JsonDocument body = System.Text.Json.JsonDocument.Parse(handler.Sent.Single().Body);
            Assert.That(body.RootElement.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "users:read", "users:write", "regions:read" }));
            Assert.That(body.RootElement.GetProperty("expiresAt").GetString(), Is.EqualTo("2027-01-01T00:00:00Z"));
        }

        [Test]
        public async Task AGrantUsesAColonInThePathAndAnApplyNamesItsTemplateInTheBody()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"userId\":\"" + Id + "\",\"scope\":\"users:read\",\"changed\":true,\"revoked\":false,\"revocation\":\"not_needed\",\"note\":\"n\"}");
            Assert.That((await Cli.Run(Shell(), new[] { "access", "grant", Id.ToUpperInvariant(), "users:read" }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That(handler.Sent.Single().Method, Is.EqualTo("PUT"));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/users/" + Id + "/scopes/users:read"));

            handler = new RecordingHandler(200, "{\"userId\":\"" + Id + "\",\"template\":\"observer\",\"granted\":[],\"alreadyHeld\":[],\"skipped\":[],\"note\":\"n\"}");
            Assert.That((await Cli.Run(Shell(), new[] { "access", "apply", Id, "--template", "observer" }, handler: handler)).Exit, Is.EqualTo(0));
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/users/" + Id + "/scopes:apply"));
            Assert.That(handler.Sent.Single().Body, Is.EqualTo("{\"template\":\"observer\"}"));
        }
    }
}
