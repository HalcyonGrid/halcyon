using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Messaging;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The one call the bridge makes to the XMPP server (brief 41 decision 7, docs/in-world-messaging.md section 7): exactly one command with the one credential, a name checked before the
    /// call and an answer checked after it (the empty-name trap, the two 200-status strings that mean "pick another"), and no failure that throws or carries the credential or the token.
    /// </summary>
    [TestFixture]
    public class InviteClientTests
    {
        private const string Domain = "im.example.test";

        private static string Created(string username, string landing = null)
        {
            return JsonSerializer.Serialize(new { invite_uri = "xmpp:" + username + "@" + Domain + "?register;preauth=tok3n0123", landing_page = landing ?? "http://phone.example.test/invites/tok3n0123" });
        }

        private static ImBridgeSettings Settings()
        {
            return new ImBridgeSettings { XmppDomain = Domain, XmppAdminApiUrl = "http://ejabberd:5281/", XmppAdminUser = "invites@" + Domain, XmppAdminPassword = "pa55word-of-the-invite-account" };
        }

        [Test]
        public async Task OneCallToTheOneCommandWithTheDedicatedCredentialAndTheNameAndHostAsJson()
        {
            FakeInviteApi handler = new FakeInviteApi { Answer = name => (HttpStatusCode.OK, Created(name)) };
            using InviteClient client = new InviteClient(Settings(), handler);

            InviteResult result = await client.CreateAsync("a-abc12345", CancellationToken.None);

            Assert.That(handler.Calls, Has.Count.EqualTo(1));
            Assert.That(handler.Calls.TryPeek(out var call), Is.True);
            Assert.That(call.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(call.Url, Is.EqualTo("http://ejabberd:5281/api/generate_invite_with_username"));
            Assert.That(call.Authorization, Is.EqualTo("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("invites@" + Domain + ":pa55word-of-the-invite-account"))));
            using (JsonDocument body = JsonDocument.Parse(call.Body))
            {
                Assert.That(body.RootElement.GetProperty("username").GetString(), Is.EqualTo("a-abc12345"));
                Assert.That(body.RootElement.GetProperty("host").GetString(), Is.EqualTo(Domain));
                Assert.That(body.RootElement.EnumerateObject().Count(), Is.EqualTo(2), "nothing else is asked for");
            }

            Assert.That(result.Outcome, Is.EqualTo(InviteOutcome.Created));
            Assert.That(result.Link, Is.EqualTo("http://phone.example.test/invites/tok3n0123"), "the landing page is what a resident opens");
        }

        [Test]
        public async Task TheInviteUriIsTheLinkWhenThereIsNoUsableLandingPage()
        {
            FakeInviteApi handler = new FakeInviteApi { Answer = name => (HttpStatusCode.OK, JsonSerializer.Serialize(new { invite_uri = "xmpp:" + name + "@" + Domain + "?register;preauth=abc", landing_page = "javascript:alert(1)" })) };
            using InviteClient client = new InviteClient(Settings(), handler);

            InviteResult result = await client.CreateAsync("a-abc12345", CancellationToken.None);

            Assert.That(result.Outcome, Is.EqualTo(InviteOutcome.Created));
            Assert.That(result.Link, Is.EqualTo("xmpp:a-abc12345@" + Domain + "?register;preauth=abc"));
        }

        [TestCase("\"reserved\"")]
        [TestCase("\"Username already taken\"")]
        public async Task TheTwoAnswersThatMeanPickAnotherNameAreNameUnavailable(string json)
        {
            FakeInviteApi handler = new FakeInviteApi { Answer = _ => (HttpStatusCode.OK, json) };
            using InviteClient client = new InviteClient(Settings(), handler);

            Assert.That((await client.CreateAsync("a-abc12345", CancellationToken.None)).Outcome, Is.EqualTo(InviteOutcome.NameUnavailable));
        }

        [TestCase("")]
        [TestCase("A-ABC12345")]
        [TestCase("a abc")]
        [TestCase("a-abc@im.example.test")]
        [TestCase("a-abc/../x")]
        [TestCase("-a-abc")]
        [TestCase("a-ébc12345")]
        public async Task ANameThatIsNotTheAllowedSetNeverReachesTheApi(string name)
        {
            FakeInviteApi handler = new FakeInviteApi { Answer = n => (HttpStatusCode.OK, Created(n)) };
            using InviteClient client = new InviteClient(Settings(), handler);

            Assert.That((await client.CreateAsync(name, CancellationToken.None)).Outcome, Is.EqualTo(InviteOutcome.Failed));
            Assert.That(await client.CreateAsync(null, CancellationToken.None), Is.EqualTo(new InviteResult(InviteOutcome.Failed, null)));
            Assert.That(handler.Calls, Is.Empty);
        }

        [Test]
        public async Task ANameOfMoreThan64CharactersNeverReachesTheApiButOneOf64Does()
        {
            FakeInviteApi handler = new FakeInviteApi { Answer = n => (HttpStatusCode.OK, Created(n)) };
            using InviteClient client = new InviteClient(Settings(), handler);

            Assert.That((await client.CreateAsync("a" + new string('b', 64), CancellationToken.None)).Outcome, Is.EqualTo(InviteOutcome.Failed));
            Assert.That(handler.Calls, Is.Empty);
            Assert.That((await client.CreateAsync("a" + new string('b', 63), CancellationToken.None)).Outcome, Is.EqualTo(InviteOutcome.Created));
        }

        [Test]
        public async Task AnInviteForAnotherNameOrNoNameIsFailedSoTheNameLessInviteTrapIsNotFallenInto()
        {
            FakeInviteApi handler = new FakeInviteApi { Answer = _ => (HttpStatusCode.OK, JsonSerializer.Serialize(new { invite_uri = "xmpp:" + Domain + "?register;preauth=abc", landing_page = "http://x.example.test/i/abc" })) };
            using InviteClient client = new InviteClient(Settings(), handler);
            Assert.That((await client.CreateAsync("a-abc12345", CancellationToken.None)).Outcome, Is.EqualTo(InviteOutcome.Failed), "a name-less invite");

            handler.Answer = _ => (HttpStatusCode.OK, Created("a-someoneelse"));
            Assert.That((await client.CreateAsync("a-abc12345", CancellationToken.None)).Outcome, Is.EqualTo(InviteOutcome.Failed), "an invite for another name");
        }

        [TestCase(HttpStatusCode.Unauthorized, "{\"status\":\"error\"}")]
        [TestCase(HttpStatusCode.Forbidden, "{}")]
        [TestCase(HttpStatusCode.InternalServerError, "oops")]
        [TestCase(HttpStatusCode.OK, "not json")]
        [TestCase(HttpStatusCode.OK, "[]")]
        [TestCase(HttpStatusCode.OK, "42")]
        [TestCase(HttpStatusCode.OK, "\"some other string\"")]
        [TestCase(HttpStatusCode.OK, "{\"landing_page\":\"http://x.example.test/i/abc\"}")]
        public async Task EverythingElseIsFailedAndNeverThrows(HttpStatusCode status, string body)
        {
            FakeInviteApi handler = new FakeInviteApi { Answer = _ => (status, body) };
            using InviteClient client = new InviteClient(Settings(), handler);

            Assert.That((await client.CreateAsync("a-abc12345", CancellationToken.None)).Outcome, Is.EqualTo(InviteOutcome.Failed));
        }

        [Test]
        public async Task AServerThatDoesNotAnswerIsFailedAndTheLogHoldsNeitherTheCredentialNorTheTokenNorTheName()
        {
            using (Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture())
            {
                FakeInviteApi handler = new FakeInviteApi { Throw = new HttpRequestException("connection to http://ejabberd:5281 with pa55word-of-the-invite-account failed") };
                using InviteClient client = new InviteClient(Settings(), handler);

                Assert.That((await client.CreateAsync("a-abc12345", CancellationToken.None)).Outcome, Is.EqualTo(InviteOutcome.Failed));

                handler.Throw = null;
                handler.Answer = n => (HttpStatusCode.OK, Created(n));
                await client.CreateAsync("a-abc12345", CancellationToken.None);

                string text = log.Text();
                Assert.That(text, Does.Not.Contain("pa55word").And.Not.Contain("tok3n0123").And.Not.Contain("a-abc12345").And.Not.Contain("invites@"));
                Assert.That(text, Does.Contain("HttpRequestException"), "the type is logged");
            }
        }

        [Test]
        public async Task AnAnswerOverTheSizeLimitIsFailed()
        {
            FakeInviteApi handler = new FakeInviteApi { Answer = _ => (HttpStatusCode.OK, "\"" + new string('x', 200000) + "\"") };
            using InviteClient client = new InviteClient(Settings(), handler);

            Assert.That((await client.CreateAsync("a-abc12345", CancellationToken.None)).Outcome, Is.EqualTo(InviteOutcome.Failed));
        }

        [Test]
        public async Task WithNoApiSetUpItIsNotConfiguredAndMakesNoCall()
        {
            FakeInviteApi handler = new FakeInviteApi { Answer = n => (HttpStatusCode.OK, Created(n)) };
            using InviteClient client = new InviteClient(new ImBridgeSettings { XmppDomain = Domain }, handler);

            Assert.That(client.IsConfigured, Is.False);
            Assert.That((await client.CreateAsync("a-abc12345", CancellationToken.None)).Outcome, Is.EqualTo(InviteOutcome.Failed));
            Assert.That(handler.Calls, Is.Empty);
            using (InviteClient set = new InviteClient(Settings(), handler))
                Assert.That(set.IsConfigured, Is.True);
        }
    }
}
