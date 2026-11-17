using System;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// What the host gives a self-authenticated route to check its credential with: <see cref="TokenGuard.SecretMatches"/> (constant time, so each service does not write
    /// its own), and the host's own refusal counter, which <see cref="ServiceResponses.WriteUnauthorizedAsync"/> feeds, so an operator learns that something is guessing a
    /// secret or that a caller has the wrong one: one warning a minute with a count, the route template, and never the path or the secret.
    /// </summary>
    [TestFixture]
    public class SelfAuthenticationTests
    {
        [TestCase("a-secret-of-some-length-0123456789", "a-secret-of-some-length-0123456789", true)]
        [TestCase("a-secret-of-some-length-0123456789", "a-secret-of-some-length-012345678", false)]
        [TestCase("a-secret-of-some-length-012345678", "a-secret-of-some-length-0123456789", false)]
        [TestCase("A-secret-of-some-length-0123456789", "a-secret-of-some-length-0123456789", false)]
        [TestCase("a-secret-of-some-length-0123456789 ", "a-secret-of-some-length-0123456789", false)]
        [TestCase("", "a-secret-of-some-length-0123456789", false)]
        [TestCase(null, "a-secret-of-some-length-0123456789", false)]
        [TestCase("a-secret-of-some-length-0123456789", "", false)]
        [TestCase("a-secret-of-some-length-0123456789", null, false)]
        [TestCase("", "", false)]
        [TestCase(null, null, false)]
        [TestCase("éé", "éé", true)]
        public void ASecretMatchesOnlyWhenItIsExactlyTheExpectedOneAndAnEmptyExpectedSecretMatchesNothing(string supplied, string expected, bool matches)
        {
            Assert.That(TokenGuard.SecretMatches(supplied, expected), Is.EqualTo(matches));
        }

        [Test]
        public async Task AHookThatBindsATypedBodyBeforeCheckingTheSecretIsCaughtByTheContractAsA400ToAStranger()
        {
            using (ServiceApp app = TestService.Start(builder => TestService.DeclareExemptions(builder, typedBody: true)))
            {
                string url = TestService.BaseUrl(app);
                Uri uri = new Uri(url);

                // The oracle itself: a malformed body with a wrong secret is a 400, a good one a 401.
                RawAnswer malformed = await RawHttp.Send(uri, "POST", "/hook/wrong-secret/save/", "{not json", "Content-Type: application/json");
                RawAnswer wellFormed = await RawHttp.Send(uri, "POST", "/hook/wrong-secret/save/", "{}", "Content-Type: application/json");
                Assert.That(malformed.Status, Is.EqualTo(400), "the endpoint parses before it checks");
                Assert.That(wellFormed.Status, Is.EqualTo(401));

                // And the contract fails on it.
                AssertionException e = await Assert.ThrowsAsync<AssertionException>(async () => await ExemptContract.Assert(url, TestSettings.GoodToken, app.TokenExemptions, new[]
                {
                    new ExemptProbe("GET", "/pages/about"),
                    new ExemptProbe("GET", "/terms"),
                    new ExemptProbe("POST", "/hook/" + TestService.HookSecret + "/save/", 200, "{}", "/hook/" + TestService.HookSecret + "x/save/"),
                }));
                Assert.That(e.Message, Does.Contain("must be refused").And.Contain("a wrong credential"), e.Message);
            }
        }

        [Test]
        public async Task WrongSecretsAreCountedAndLoggedAsOneWarningAMinuteWithTheTemplateAndNeitherThePathNorTheSecret()
        {
            const string guess = "a-guess-of-the-secret-0123456789abcdef";
            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));

                // A caller with the right secret is not a refusal.
                Assert.That((await RawHttp.Send(uri, "POST", "/hook/" + TestService.HookSecret + "/save/", "{}")).Status, Is.EqualTo(200));
                Assert.That(log.Lines(Level.Warn).Where(w => w.Contains("refused")), Is.Empty, log.Text());

                for (int i = 0; i < 5; i++)
                    Assert.That((await RawHttp.Send(uri, "POST", "/hook/" + guess + i + "/save/", "{}")).Status, Is.EqualTo(401));

                string[] warnings = log.Lines(Level.Warn).Where(w => w.Contains("refused")).ToArray();
                Assert.That(warnings, Has.Length.EqualTo(1), "one warning a minute, however many guesses: " + log.Text());
                Assert.That(warnings[0], Does.Contain("/hook/{secret}/save/"), "the route template");
                Assert.That(warnings[0], Does.Contain("POST"));

                string text = log.Text();
                Assert.That(text, Does.Not.Contain(guess), "never the secret that was tried");
                Assert.That(text, Does.Not.Contain(TestService.HookSecret), "nor the right one");
                Assert.That(text, Does.Not.Contain("/hook/a-guess"), "never the path");
            }
        }

        [Test]
        public async Task TheTokensRefusalsAndTheSecretsRefusalsShareOneCounterSoTheLogIsOneLineAMinuteInAll()
        {
            using (LogCapture log = new LogCapture())
            using (ServiceApp app = TestService.Start(TestService.DeclareExemptions))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));

                Assert.That((await RawHttp.Send(uri, "GET", "/test/ok")).Status, Is.EqualTo(401));
                Assert.That((await RawHttp.Send(uri, "POST", "/hook/not-the-secret/save/", "{}")).Status, Is.EqualTo(401));
                Assert.That((await RawHttp.Send(uri, "POST", "/hook/not-the-secret-either/save/", "{}")).Status, Is.EqualTo(401));

                Assert.That(log.Lines(Level.Warn).Count(w => w.Contains("refused")), Is.EqualTo(1), log.Text());
            }
        }
    }
}
