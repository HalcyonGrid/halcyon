using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Region.CoreModules.Scripting.HttpRequest;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The options of <c>llHTTPRequest</c> that handoff brief 123 item B1 adds to the HTTP module: <c>HTTP_ACCEPT</c>, <c>HTTP_USER_AGENT</c>, <c>HTTP_EXTENDED_ERROR</c> (a failed request answered by an
    /// <c>http_response</c> with a status and a JSON body, where it used to return the null key) and the truncation point of <c>HTTP_BODY_TRUNCATED</c>. The parser is a pure function of the parameter list; the
    /// response rules run against a listener on the loopback address.
    /// </summary>
    [TestFixture]
    public class HttpRequestOptionsTests
    {
        private const int Method = 0, MimeType = 1, BodyMaxLength = 2, VerifyCert = 3, CustomHeader = 5, PragmaNoCache = 6, UserAgent = 7, Accept = 8, ExtendedError = 9;

        private static HttpRequestOptions Parse(Dictionary<string, string> headers, params object[] parms)
        {
            string[] strings = Array.ConvertAll(parms, p => Convert.ToString(p, System.Globalization.CultureInfo.InvariantCulture));
            return HttpRequestOptions.Parse(strings, headers);
        }

        // ---- the options that were there before: unchanged

        [Test]
        public void TheOptionsOfBeforeAreReadAsTheyWere()
        {
            Dictionary<string, string> headers = new Dictionary<string, string>();
            HttpRequestOptions o = Parse(headers, Method, "POST", MimeType, "application/json", BodyMaxLength, 4096, VerifyCert, 0, CustomHeader, "X-Thing", "1", CustomHeader, "X-Thing", "2");

            Assert.That(o.Failure, Is.Null);
            Assert.That(o.Method, Is.EqualTo("POST"));
            Assert.That(o.MimeType, Is.EqualTo("application/json"));
            Assert.That(o.BodyMaxLength, Is.EqualTo(4096));
            Assert.That(o.VerifyCert, Is.False);
            Assert.That(headers["X-Thing"], Is.EqualTo("1, 2"), "a repeated header adds after a comma and a space");
        }

        [Test]
        public void AHeaderTheScriptMayNotSetIsLeftOutAndIsNotAnErrorUnlessTheExtendedErrorIsOn()
        {
            Dictionary<string, string> headers = new Dictionary<string, string>();
            HttpRequestOptions o = Parse(headers, CustomHeader, "Content-Type", "text/html", CustomHeader, "X-SecondLife-Owner-Name", "me", CustomHeader, "X-Ok", "yes");
            Assert.That(o.Failure, Is.Null);
            Assert.That(headers.Keys, Is.EquivalentTo(new[] { "X-Ok" }));

            HttpRequestOptions extended = Parse(new Dictionary<string, string>(), ExtendedError, 1, CustomHeader, "Content-Type", "text/html");
            Assert.That(extended.Failure, Is.Not.Null);
            Assert.That(extended.Failure.Status, Is.EqualTo(473));
        }

        [Test]
        public void AnUnknownOptionOrAMissingValueFailsTheRequestAsItDid()
        {
            Assert.That(Parse(new Dictionary<string, string>(), 99, "x").Failure.Status, Is.EqualTo(472));
            Assert.That(Parse(new Dictionary<string, string>(), Method).Failure.Status, Is.EqualTo(472), "a key without its value");
            Assert.That(Parse(new Dictionary<string, string>(), CustomHeader, "only-a-name").Failure.Status, Is.EqualTo(472));
            Assert.That(Parse(new Dictionary<string, string>(), BodyMaxLength, "many").Failure.Status, Is.EqualTo(472), "it used to throw out of the call");
        }

        [Test]
        public void TheNoCachePragmaIsSetAndClearedAndNeverThrowsForAHeaderThatIsThere()
        {
            Dictionary<string, string> headers = new Dictionary<string, string> { { "Pragma", "other" } };
            Assert.That(Parse(headers, PragmaNoCache, 1).Failure, Is.Null);
            Assert.That(headers["Pragma"], Is.EqualTo("no-cache"));
            Assert.That(Parse(headers, PragmaNoCache, 0).Failure, Is.Null);
            Assert.That(headers.ContainsKey("Pragma"), Is.False);
        }

        // ---- HTTP_ACCEPT

        [Test]
        public void TheAcceptTypesAreKeptInOrderAndSentAsOneAcceptHeader()
        {
            Dictionary<string, string> headers = new Dictionary<string, string>();
            HttpRequestOptions o = Parse(headers, Accept, "application/json", Accept, "text/plain;charset=utf-8", Accept, "text/*;q=0.5");

            Assert.That(o.Failure, Is.Null);
            Assert.That(o.Accept, Is.EqualTo(new[] { "application/json", "text/plain;charset=utf-8", "text/*;q=0.5" }));
            Assert.That(headers["Accept"], Is.EqualTo("application/json, text/plain;charset=utf-8, text/*;q=0.5"));
        }

        [TestCase("")]
        [TestCase("json")]
        [TestCase("text/")]
        [TestCase("/plain")]
        [TestCase("text/plain\r\nX-Evil: 1")]
        [TestCase("text/plain, text/html")]
        [TestCase("text/pl ain")]
        public void AnAcceptThatIsNotAMediaRangeFailsTheRequestWithTheMimeTypeError(string value)
        {
            HttpRequestOptions o = Parse(new Dictionary<string, string>(), Accept, value);

            Assert.That(o.Failure, Is.Not.Null);
            Assert.That(o.Failure.Status, Is.EqualTo(415));
        }

        [TestCase("*/*", "text/html", true)]
        [TestCase("text/*", "text/html; charset=utf-8", true)]
        [TestCase("text/*", "application/json", false)]
        [TestCase("application/json", "APPLICATION/JSON; charset=utf-8", true)]
        [TestCase("application/json", "application/xml", false)]
        [TestCase("application/json", "", false)]
        [TestCase("application/json", null, false)]
        public void TheResponseTypeMustBeOneTheScriptAccepted(string accepted, string responseType, bool expected)
        {
            Assert.That(HttpRequestOptions.AcceptsContentType(new List<string> { accepted }, responseType), Is.EqualTo(expected));
        }

        // ---- HTTP_USER_AGENT

        [Test]
        public void TheUserAgentIsAddedAfterTheOneTheRegionSends()
        {
            Dictionary<string, string> headers = new Dictionary<string, string> { { "User-Agent", "Halcyon LSL/10.1.0 (Mozilla Compatible)" } };
            Assert.That(Parse(headers, UserAgent, "My-Script/1.0").Failure, Is.Null);
            Assert.That(headers["User-Agent"], Is.EqualTo("Halcyon LSL/10.1.0 (Mozilla Compatible) My-Script/1.0"));

            Assert.That(Parse(headers, UserAgent, "").Failure, Is.Null);
            Assert.That(headers["User-Agent"], Is.EqualTo("Halcyon LSL/10.1.0 (Mozilla Compatible) My-Script/1.0"), "an empty one adds nothing");
        }

        [Test]
        public void ASpaceIsFineAndAControlCharacterOrAnOverlongAgentIsAParameterError()
        {
            Dictionary<string, string> headers = new Dictionary<string, string>();
            Assert.That(Parse(headers, UserAgent, "My Script (Mozilla Compatible)").Failure, Is.Null, "forgiving of a space; the header does not need a hyphen");
            Assert.That(headers["User-Agent"], Is.EqualTo("My Script (Mozilla Compatible)"), "with no agent of the region's before it, the script's is the whole");

            Assert.That(Parse(new Dictionary<string, string>(), UserAgent, "a\r\nX-Evil: 1").Failure.Status, Is.EqualTo(472));
            Assert.That(Parse(new Dictionary<string, string>(), UserAgent, new string('x', 4097)).Failure.Status, Is.EqualTo(472));
            Assert.That(Parse(new Dictionary<string, string>(), UserAgent, new string('x', 4096)).Failure, Is.Null);
        }

        // ---- HTTP_EXTENDED_ERROR

        [Test]
        public void TheExtendedErrorFlagIsFoundWhereverItIsInTheListAndOnlyOnWhenNotZero()
        {
            Assert.That(HttpRequestOptions.ExtendedErrorRequested(new[] { "9", "1" }), Is.True);
            Assert.That(HttpRequestOptions.ExtendedErrorRequested(new[] { "5", "X-Nine", "9", "9", "1" }), Is.True, "a 9 that is a header's value is not a key; the one after it is");
            Assert.That(HttpRequestOptions.ExtendedErrorRequested(new[] { "5", "9", "1", "0", "GET" }), Is.False, "nor is a header's value");
            Assert.That(HttpRequestOptions.ExtendedErrorRequested(new[] { "9", "0" }), Is.False);
            Assert.That(HttpRequestOptions.ExtendedErrorRequested(new[] { "9" }), Is.False);
            Assert.That(HttpRequestOptions.ExtendedErrorRequested(new string[0]), Is.False);
            Assert.That(HttpRequestOptions.ExtendedErrorRequested(null), Is.False);
        }

        [Test]
        public void AFailureReadsAfterTheFlagIsStillFoundAndTheBodyIsAProblemDetailsDocument()
        {
            HttpRequestOptions o = Parse(new Dictionary<string, string>(), 99, "x", ExtendedError, 1);

            Assert.That(o.ExtendedError, Is.True, "the flag is read although a parameter before it failed");
            Assert.That(o.Failure.Status, Is.EqualTo(472));

            using (JsonDocument body = JsonDocument.Parse(HttpRequestOptions.ProblemDetails(o.Failure)))
            {
                Assert.That(body.RootElement.GetProperty("status").GetInt32(), Is.EqualTo(472));
                Assert.That(body.RootElement.GetProperty("title").GetString(), Is.Not.Empty);
                Assert.That(body.RootElement.GetProperty("detail").GetString(), Is.Not.Empty);
                Assert.That(body.RootElement.GetProperty("type").GetString(), Is.EqualTo("about:blank"));
            }
        }

        [Test]
        public void AFailedRequestIsACompletedRequestWithTheStatusAndTheBody()
        {
            UUID id = UUID.Random(), group = UUID.Random(), item = UUID.Random();
            HttpRequestObject failed = HttpRequestObject.Failed(id, group, 7, item, new HttpFailure(420, "Throttled", "too many requests"));

            Assert.That(failed.Finished, Is.True);
            Assert.That(failed.ReqID, Is.EqualTo(id));
            Assert.That(failed.LocalID, Is.EqualTo(7u));
            Assert.That(failed.ItemID, Is.EqualTo(item));
            Assert.That(failed.SogID, Is.EqualTo(group));
            Assert.That(failed.Status, Is.EqualTo(420));
            Assert.That(failed.TruncatedAt, Is.Null);
            using (JsonDocument body = JsonDocument.Parse(failed.ResponseBody))
                Assert.That(body.RootElement.GetProperty("title").GetString(), Is.EqualTo("Throttled"));
        }

        // ---- the response, against a listener

        private static HttpRequestObject Ask(Func<HttpListenerContext, Task> serve, Action<HttpRequestObject> configure, out string seenAccept, out string seenAgent)
        {
            string accept = null, agent = null;
            using (HttpListener listener = new HttpListener())
            {
                int port;
                using (System.Net.Sockets.TcpListener probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
                {
                    probe.Start();
                    port = ((IPEndPoint)probe.LocalEndpoint).Port;
                    probe.Stop();
                }
                listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                listener.Start();
                Task served = Task.Run(async () =>
                {
                    HttpListenerContext context = await listener.GetContextAsync();
                    accept = context.Request.Headers["Accept"];
                    agent = context.Request.UserAgent;
                    await serve(context);
                    context.Response.Close();
                });

                HttpRequestObject request = new HttpRequestObject { Url = "http://127.0.0.1:" + port + "/", ResponseHeaders = new Dictionary<string, string>(), HttpTimeout = 10000 };
                configure(request);
                request.Process();
                served.Wait(10000);
                seenAccept = accept;
                seenAgent = agent;
                return request;
            }
        }

        private static Func<HttpListenerContext, Task> Reply(string contentType, string body)
        {
            return async context =>
            {
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                context.Response.ContentType = contentType;
                context.Response.ContentLength64 = bytes.Length;
                await context.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
            };
        }

        [Test]
        public void ARequestAnswersWithTheTypeItAcceptedAndSendsItsAcceptAndAgent()
        {
            HttpRequestObject r = Ask(Reply("application/json; charset=utf-8", "{\"a\":1}"), request =>
            {
                request.AcceptTypes = new List<string> { "application/json" };
                request.ResponseHeaders["Accept"] = "application/json";
                request.ResponseHeaders["User-Agent"] = "Halcyon LSL/x My-Script/1.0";
            }, out string accept, out string agent);

            Assert.That(r.Status, Is.EqualTo(200));
            Assert.That(r.ResponseBody, Is.EqualTo("{\"a\":1}"));
            Assert.That(accept, Is.EqualTo("application/json"));
            Assert.That(agent, Is.EqualTo("Halcyon LSL/x My-Script/1.0"));
        }

        [Test]
        public void ATypeTheScriptDidNotAcceptIsA415AndTheServersBodyIsNotPassedBack()
        {
            HttpRequestObject r = Ask(Reply("image/png", "binary"), request => request.AcceptTypes = new List<string> { "text/*" }, out _, out _);

            Assert.That(r.Status, Is.EqualTo(415));
            Assert.That(r.ResponseBody, Does.Not.Contain("binary"));
            Assert.That(r.ResponseBody, Is.Not.Empty);
        }

        [Test]
        public void WithNoAcceptListAnyTypeIsPassedBackAsItAlwaysWas()
        {
            HttpRequestObject r = Ask(Reply("image/png", "binary"), request => { }, out _, out _);

            Assert.That(r.Status, Is.EqualTo(200));
            Assert.That(r.ResponseBody, Is.EqualTo("binary"));
        }

        [Test]
        public void ABodyCutAtTheLimitSaysWhereAndAWholeBodyDoesNot()
        {
            HttpRequestObject whole = Ask(Reply("text/plain", new string('a', 100)), request => request.HttpBodyMaxLength = 100, out _, out _);
            Assert.That(whole.ResponseBody, Has.Length.EqualTo(100));
            Assert.That(whole.TruncatedAt, Is.Null, "exactly the limit is not a cut");

            HttpRequestObject cut = Ask(Reply("text/plain", new string('a', 101)), request => request.HttpBodyMaxLength = 100, out _, out _);
            Assert.That(cut.ResponseBody, Has.Length.EqualTo(100));
            Assert.That(cut.TruncatedAt, Is.EqualTo(100));
        }

        [Test]
        public void ABodyIsNeverCutInsideACharacter()
        {
            // 99 ASCII bytes and then a three-byte character: the limit of 100 bytes falls inside it, so the cut is before it, at 99.
            string body = new string('a', 99) + "€" + "tail";
            HttpRequestObject cut = Ask(Reply("text/plain; charset=utf-8", body), request => request.HttpBodyMaxLength = 100, out _, out _);

            Assert.That(cut.TruncatedAt, Is.EqualTo(99));
            Assert.That(cut.ResponseBody, Is.EqualTo(new string('a', 99)));
            Assert.That(cut.ResponseBody, Does.Not.Contain("�"));
        }
    }
}
