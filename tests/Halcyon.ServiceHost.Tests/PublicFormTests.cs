using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The third kind of exempt route (ADR 0051 decision 1.4, brief 123 item C1 stage 1): <see cref="TokenExemptionMode.PublicForm"/>, a form a stranger posts to. <c>GET</c>, <c>HEAD</c> and <c>POST</c> reach the
    /// route; the host bounds the body at 16 KiB and takes one content type before the route reads a byte; and everything near the path is still the one <c>401</c>. The form token itself is the service's
    /// to check (the grid pages do): what the host proves is that a post carrying none changes nothing, through the contract every service inherits.
    /// </summary>
    [TestFixture]
    public class PublicFormTests
    {
        private const string FormType = "application/x-www-form-urlencoded";

        [SetUp]
        public void ResetTheCounter()
        {
            TestService.FormChanges = 0;
        }

        private static StringContent Form(string body, string mediaType = FormType)
        {
            return new StringContent(body, Encoding.UTF8, mediaType);
        }

        // What a declaration may say

        [Test]
        public void APublicFormTakesGetHeadAndPostAndNothingElseAndAPublicPageStillTakesNoPost()
        {
            Assert.That(TokenExemptRoute.Exact("/form", TokenExemptionMode.PublicForm, "GET", "HEAD", "POST").Methods, Is.EqualTo(new[] { "GET", "HEAD", "POST" }));
            Assert.That(TokenExemptRoute.Prefix("/forms/", TokenExemptionMode.PublicForm, "POST").Template, Is.EqualTo("POST /forms/*"));

            foreach (string method in new[] { "PUT", "PATCH", "DELETE", "OPTIONS", "TRACE", "get", "" })
                Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/form", TokenExemptionMode.PublicForm, method), method);
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/form", TokenExemptionMode.Public, "GET", "POST"), "the rule that a public page takes no POST stands for every other kind");
            Assert.Throws<ArgumentException>(() => TokenExemptRoute.Exact("/form", TokenExemptionMode.PublicForm, "POST", "POST"));
        }

        [Test]
        public void TheBoundIs16KiB()
        {
            Assert.That(TokenExemptRoute.MaximumFormBytes, Is.EqualTo(16 * 1024));
        }

        [TestCase("/health/live", false)]
        [TestCase("/health/", true)]
        [TestCase("/v1", false)]
        [TestCase("/v1/", true)]
        [TestCase("/admin", false)]
        [TestCase("/admin/", true)]
        public void AFormThatOverlapsAReservedNameStillStopsTheService(string path, bool prefix)
        {
            TokenExemptRoute route = prefix
                ? TokenExemptRoute.Prefix(path, TokenExemptionMode.PublicForm, "GET", "POST")
                : TokenExemptRoute.Exact(path, TokenExemptionMode.PublicForm, "GET", "POST");

            TokenExemptionException e = Assert.Throws<TokenExemptionException>(() => TestService.Start(builder => builder.ExemptFromToken(route)));
            Assert.That(e.Message, Does.Contain("reserved"));
        }

        [Test]
        public void AFormAndAPublicPageThatCouldMatchOnePathAreRefused()
        {
            Assert.Throws<TokenExemptionException>(() => TestService.Start(builder => builder.ExemptFromToken(
                TokenExemptRoute.Exact("/form", TokenExemptionMode.PublicForm, "GET", "POST"), TokenExemptRoute.Exact("/FORM", TokenExemptionMode.Public, "GET"))));
        }

        [Test]
        public void TheStartUpLogNamesAFormAsAForm()
        {
            Assert.That(TokenExemptions.Describe(TestService.FormExemptions()), Is.EqualTo("GET,HEAD,POST /form (public form)"));
        }

        // What reaches the route

        [Test]
        public async Task GetHeadAndAPostWithTheFormContentTypeReachTheRouteWithNoToken()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareForm))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            {
                string url = TestService.BaseUrl(app) + "/form";

                using (HttpResponseMessage get = await client.GetAsync(url))
                    Assert.That((int)get.StatusCode, Is.EqualTo(200));
                using (HttpResponseMessage head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url)))
                    Assert.That((int)head.StatusCode, Is.EqualTo(200));
                using (HttpResponseMessage post = await client.PostAsync(url, Form(TestService.FormToken)))
                {
                    Assert.That((int)post.StatusCode, Is.EqualTo(200));
                    Assert.That(await post.Content.ReadAsStringAsync(), Is.EqualTo("done"));
                }
                Assert.That(TestService.FormChanges, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task TheFormContentTypeMayCarryACharsetAndIsReadInAnyCase()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareForm))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            {
                string url = TestService.BaseUrl(app) + "/form";
                foreach (string type in new[] { "application/x-www-form-urlencoded; charset=UTF-8", "Application/X-WWW-Form-Urlencoded", "application/x-www-form-urlencoded;charset=utf-8" })
                {
                    using (StringContent content = new StringContent(TestService.FormToken))
                    {
                        content.Headers.Remove("Content-Type");
                        content.Headers.TryAddWithoutValidation("Content-Type", type);
                        using (HttpResponseMessage post = await client.PostAsync(url, content))
                            Assert.That((int)post.StatusCode, Is.EqualTo(200), type);
                    }
                }
                Assert.That(TestService.FormChanges, Is.EqualTo(3));
            }
        }

        [Test]
        public async Task ABodyOfExactly16KiBIsReadAndOneByteMoreIs413WithTheRouteNeverRun()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareForm))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                int bound = TokenExemptRoute.MaximumFormBytes;
                string filler = "&pad=" + new string('x', bound - TestService.FormToken.Length - 5);
                string atTheBound = TestService.FormToken + filler;
                Assert.That(Encoding.UTF8.GetByteCount(atTheBound), Is.EqualTo(bound));

                RawAnswer fits = await RawHttp.Send(uri, "POST", "/form", atTheBound, "Content-Type: " + FormType);
                RawAnswer over = await RawHttp.Send(uri, "POST", "/form", atTheBound + "x", "Content-Type: " + FormType);

                Assert.That(fits.Status, Is.EqualTo(200));
                Assert.That(over.Status, Is.EqualTo(413));
                Assert.That(over.Body, Is.EqualTo("{\"error\":\"too_large\"}"));
                Assert.That(TestService.FormChanges, Is.EqualTo(1), "the over-long post was refused before the route read it");
            }
        }

        [Test]
        public async Task AChunkedBodyThatTurnsOutToBeOverTheBoundIs413TooAndTheRouteDoesNothing()
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareForm))
            using (HttpClient client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
            {
                // No Content-Length: the body is sent in chunks, so the host cannot see its size from the headers.
                string body = TestService.FormToken + "&pad=" + new string('x', 3 * TokenExemptRoute.MaximumFormBytes);
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, TestService.BaseUrl(app) + "/form") { Content = new ChunkedContent(body) })
                using (HttpResponseMessage answer = await client.SendAsync(request))
                    Assert.That((int)answer.StatusCode, Is.EqualTo(413));
                Assert.That(TestService.FormChanges, Is.EqualTo(0));
            }
        }

        [TestCase("application/json")]
        [TestCase("text/plain")]
        [TestCase("multipart/form-data; boundary=x")]
        [TestCase("application/x-www-form-urlencodedx")]
        [TestCase("")]
        public async Task APostWhoseContentTypeIsNotTheFormOneIs415AndNeverReachesTheRoute(string type)
        {
            using (ServiceApp app = TestService.Start(TestService.DeclareForm))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                string[] headers = type.Length == 0 ? Array.Empty<string>() : new[] { "Content-Type: " + type };

                RawAnswer answer = await RawHttp.Send(uri, "POST", "/form", TestService.FormToken, headers);

                Assert.That(answer.Status, Is.EqualTo(415));
                Assert.That(TestService.FormChanges, Is.EqualTo(0));
            }
        }

        [Test]
        public async Task ThePostRulesAreOnlyForAFormAGetWithAnyTypeAndThePublicPagesAreAsTheyWere()
        {
            using (ServiceApp app = TestService.Start(builder =>
            {
                TestService.DeclareExemptions(builder);
            }))
            {
                Uri uri = new Uri(TestService.BaseUrl(app));
                RawAnswer baseline = await RawHttp.Send(uri, "GET", "/nothing/here");

                RawAnswer post = await RawHttp.Send(uri, "POST", "/terms", "x=1", "Content-Type: " + FormType);

                Assert.That(post.Status, Is.EqualTo(401), "a public page still takes no POST");
                Assert.That(post.Body, Is.EqualTo(baseline.Body));
            }
        }

        // Everything near the path is the one 401, and a form post with no token changes nothing: the contract every service inherits

        private sealed class ChunkedContent : HttpContent
        {
            private readonly byte[] m_bytes;

            public ChunkedContent(string body)
            {
                m_bytes = Encoding.UTF8.GetBytes(body);
                Headers.TryAddWithoutValidation("Content-Type", FormType);
            }

            protected override Task SerializeToStreamAsync(System.IO.Stream stream, System.Net.TransportContext context)
            {
                return stream.WriteAsync(m_bytes, 0, m_bytes.Length);
            }

            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }
        }
    }

    /// <summary>The contract every service gets, run on a test service that declares a public form: the near-misses, the other methods, and what a post with no form token does.</summary>
    public class PublicFormHttpContractTests : ServiceContractTests<TestSettings>
    {
        protected override ServiceDefinition<TestSettings> Definition { get { return TestService.Definition(TestService.DeclareForm); } }

        protected override string ServiceRoute { get { return "/test/ok"; } }

        protected override TestSettings ValidSettings()
        {
            return new TestSettings();
        }

        protected override IEnumerable<ExemptProbe> ExemptProbes()
        {
            return new[]
            {
                new ExemptProbe("GET", "/form"),
                new ExemptProbe("HEAD", "/form"),
                new ExemptProbe("POST", "/form", 200, TestService.FormToken) { ContentType = "application/x-www-form-urlencoded" },
                new ExemptProbe("POST", "/form", 400, "x=1") { ContentType = "application/x-www-form-urlencoded", NoTokenFormBody = "x=1", NoTokenFormStatus = 400 },
            };
        }
    }
}
