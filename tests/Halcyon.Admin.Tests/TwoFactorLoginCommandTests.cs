using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// <c>halcyon-admin login</c> with two-factor login on (ADR 0051 decisions 12.9 and 14, brief 123 item C5 stage 2): the code is never an option's value (<c>--code-env</c>, <c>--code-file</c> or a prompt without echo), is
    /// sent only when given or asked for, and is asked for when the server answers <c>second_factor_required</c> and there is a terminal to ask at; the login is then sent once more with it, never more than once. And the operator's
    /// <c>user reset-all-two-factor</c>, which asks before anything is sent.
    /// </summary>
    [TestFixture]
    public sealed class TwoFactorLoginCommandTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Answer = "{\"token\":\"" + Token + "\",\"tokenType\":\"Bearer\",\"details\":{\"tokenId\":\"abc\",\"kind\":\"user\",\"scopes\":[\"users:read\"],\"issuedAt\":\"2026-11-17T10:00:00+00:00\",\"expiresAt\":\"2026-11-17T22:00:00+00:00\"}}";
        private const string Required = "{\"error\":\"second_factor_required\",\"message\":\"Give the code from your authenticator, or a recovery code.\"}";

        private static Dictionary<string, string> Shell(params (string, string)[] more)
        {
            Dictionary<string, string> shell = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["PW"] = "a-password" };
            foreach ((string name, string value) in more)
                shell[name] = value;
            return shell;
        }

        private static JsonElement Body(RecordingHandler handler, int index)
        {
            return JsonDocument.Parse(handler.Sent[index].Body).RootElement.Clone();
        }

        [Test]
        public async Task ALoginThatIsNotGivenACodeSendsNoCodePropertyAtAll()
        {
            RecordingHandler handler = new RecordingHandler(200, Answer);

            CliResult result = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(Body(handler, 0).EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "name", "password" }), "an account without a second factor sees the request it always saw");
        }

        [Test]
        public async Task TheCodeFromTheEnvironmentIsSentWithTheLoginAndNothingIsAsked()
        {
            RecordingHandler handler = new RecordingHandler(200, Answer);
            List<string> asked = new List<string>();

            CliResult result = await Cli.Run(Shell(("CODE", "482913")), new[] { "login", "--name", "Grid Owner", "--password-env", "PW", "--code-env", "CODE" }, handler: handler, secrets: prompt => { asked.Add(prompt); return null; });

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent, Has.Count.EqualTo(1));
            Assert.That(Body(handler, 0).GetProperty("code").GetString(), Is.EqualTo("482913"));
            Assert.That(asked, Is.Empty);
            Assert.That(result.Out + result.Error, Does.Not.Contain("482913"));
        }

        [Test]
        public async Task TheCodeCanComeFromAFileAndAnOptionValueIsRefused()
        {
            string file = System.IO.Path.GetTempFileName();
            try
            {
                System.IO.File.WriteAllText(file, "654321\n");
                if (!OperatingSystem.IsWindows())
                    System.IO.File.SetUnixFileMode(file, System.IO.UnixFileMode.UserRead | System.IO.UnixFileMode.UserWrite);
                RecordingHandler handler = new RecordingHandler(200, Answer);

                CliResult viaFile = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW", "--code-file", file }, handler: handler);
                Assert.That(viaFile.Exit, Is.EqualTo(0), viaFile.Error);
                Assert.That(Body(handler, 0).GetProperty("code").GetString(), Is.EqualTo("654321"));

                RecordingHandler never = new RecordingHandler(200, Answer);
                CliResult option = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW", "--code", "482913" }, handler: never);
                Assert.That(option.Exit, Is.EqualTo(2), "a code is never an option's value");
                Assert.That(never.Sent, Is.Empty);
                Assert.That(option.Error, Does.Not.Contain("482913"), "and the error does not repeat it");
            }
            finally
            {
                System.IO.File.Delete(file);
            }
        }

        [Test]
        public async Task WhenToldTheCodeIsRequiredItIsAskedForAndTheLoginIsSentOnceMoreWithIt()
        {
            RecordingHandler handler = new RecordingHandler(request =>
            {
                string body = request.Content.ReadAsStringAsync().Result;
                return body.Contains("\"code\"") ? (200, Answer, (Action<System.Net.Http.HttpResponseMessage>)null) : (401, Required, null);
            });
            List<string> asked = new List<string>();

            CliResult result = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW" }, handler: handler,
                secrets: prompt => { asked.Add(prompt); return prompt.StartsWith("Code", StringComparison.Ordinal) ? "482 913" : null; });

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out, Is.EqualTo(Token + Environment.NewLine));
            Assert.That(handler.Sent, Has.Count.EqualTo(2));
            Assert.That(Body(handler, 1).GetProperty("name").GetString(), Is.EqualTo("Grid Owner"));
            Assert.That(Body(handler, 1).GetProperty("password").GetString(), Is.EqualTo("a-password"));
            Assert.That(Body(handler, 1).GetProperty("code").GetString(), Is.EqualTo("482 913"), "sent as typed: the server forgives spaces");
            Assert.That(asked.Where(p => p.StartsWith("Code", StringComparison.Ordinal)).ToList(), Has.Count.EqualTo(1));
            Assert.That(asked.Any(p => p.StartsWith("Password", StringComparison.Ordinal)), Is.False, "the password was given by the variable and is not asked again");
        }

        [Test]
        public async Task ThePasswordTypedAtTheTerminalIsNotAskedAgainWhenTheCodeIsAskedFor()
        {
            RecordingHandler handler = new RecordingHandler(request =>
                request.Content.ReadAsStringAsync().Result.Contains("\"code\"") ? (200, Answer, (Action<System.Net.Http.HttpResponseMessage>)null) : (401, Required, null));
            List<string> asked = new List<string>();

            CliResult result = await Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701" }, new[] { "login", "--name", "Grid Owner" }, handler: handler,
                secrets: prompt => { asked.Add(prompt); return prompt.StartsWith("Code", StringComparison.Ordinal) ? "482913" : "typed-password"; });

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(asked.Count(p => p.StartsWith("Password", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(Body(handler, 1).GetProperty("password").GetString(), Is.EqualTo("typed-password"));
        }

        [Test]
        public async Task WithNoTerminalToAskAtTheRefusalIsShownAndSaysHowToGiveTheCode()
        {
            RecordingHandler handler = new RecordingHandler(401, Required);

            CliResult result = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(3));
            Assert.That(handler.Sent, Has.Count.EqualTo(1));
            Assert.That(result.Error, Does.Contain("second_factor_required").And.Contain("--code-env").And.Contain("--code-file"));
        }

        [Test]
        public async Task AWrongCodeAtThePromptIsNotAskedForAgain()
        {
            RecordingHandler handler = new RecordingHandler(401, Required);
            int codesAsked = 0;

            CliResult result = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW" }, handler: handler,
                secrets: prompt => { if (prompt.StartsWith("Code", StringComparison.Ordinal)) { codesAsked++; return "000000"; } return null; });

            Assert.That(result.Exit, Is.EqualTo(3));
            Assert.That(handler.Sent, Has.Count.EqualTo(2), "one more, never a loop of guesses");
            Assert.That(codesAsked, Is.EqualTo(1));
            Assert.That(result.Error, Does.Not.Contain("000000"));
        }

        [Test]
        public async Task AnOrdinaryRefusalOfTheLoginIsNotMetWithAPromptForACode()
        {
            RecordingHandler handler = new RecordingHandler(401, "{\"error\":\"invalid_credentials\",\"message\":\"no\"}");
            List<string> asked = new List<string>();

            CliResult result = await Cli.Run(Shell(), new[] { "login", "--name", "Grid Owner", "--password-env", "PW" }, handler: handler, secrets: prompt => { asked.Add(prompt); return "482913"; });

            Assert.That(result.Exit, Is.EqualTo(3));
            Assert.That(handler.Sent, Has.Count.EqualTo(1));
            Assert.That(asked, Is.Empty);
        }

        [Test]
        public async Task TheHelpOfLoginNamesTheCodeOptionsAndNeverAValueOption()
        {
            CliResult help = await Cli.Run(Shell(), new[] { "login", "--help" });

            Assert.That(help.Out, Does.Contain("--code-env").And.Contain("--code-file"));
            Assert.That(help.Out, Does.Not.Contain("--code VALUE").And.Not.Contain("--code TEXT"));
        }

        // The reset of every account's second factor

        [Test]
        public async Task ResetAllAsksBeforeAnythingIsSentAndThenPostsWithNoBodyAndShowsTheCounts()
        {
            Dictionary<string, string> shell = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };
            RecordingHandler handler = new RecordingHandler(200, "{\"reset\":4,\"skipped\":1,\"failed\":0,\"sessionsEnded\":6}");

            CliResult asks = await Cli.Run(shell, new[] { "user", "reset-all-two-factor" }, handler: handler);
            Assert.That(asks.Exit, Is.EqualTo(2), "no terminal: a destructive command needs --yes");
            Assert.That(handler.Sent, Is.Empty);

            CliResult done = await Cli.Run(shell, new[] { "user", "reset-all-two-factor", "--yes" }, handler: handler);

            Assert.That(done.Exit, Is.EqualTo(0), done.Error);
            (string method, string uri, string authorization, _) = handler.Sent.Single();
            Assert.That((method, uri), Is.EqualTo(("POST", "http://127.0.0.1:9701/v1/users/two-factor/reset-all")));
            Assert.That(authorization, Does.StartWith("Bearer "));
            Assert.That(done.Out, Does.Contain("4").And.Contain("skipped"));
        }
    }
}
