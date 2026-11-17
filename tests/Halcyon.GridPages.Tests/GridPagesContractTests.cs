using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// The grid pages process's wire contract (brief 39 decision 2). The host's health, token, path and exempt-route contracts against the real
    /// service are inherited from <see cref="ServiceContractTests{TSettings}"/>; what is here is the service's own: the public routes and their
    /// headers, the two JSON documents pinned by golden files, and what a stranger cannot make it do.
    /// </summary>
    [TestFixture]
    public class GridPagesContractTests : ServiceContractTests<GridPagesSettings>
    {
        private static readonly string[] HtmlRoutes = { "/splash", "/terms", "/about", "/help", "/destinations", "/status" };

        private static TempFolder s_content;

        [OneTimeSetUp]
        public void MakeContent()
        {
            s_content = new TempFolder();
            s_content.Write("splash.html", "<p>The splash from a file</p>");
            s_content.Write("about.html", "<!doctype html><html><head><title>About</title></head><body><p>An about page written whole</p></body></html>");
            s_content.Write("x", "SECRET-FILE-CONTENT");
            s_content.Write("status-message.txt", "Maintenance <soon>");
        }

        [OneTimeTearDown]
        public void RemoveContent()
        {
            s_content?.Dispose();
        }

        protected override ServiceDefinition<GridPagesSettings> Definition { get { return GridPagesService.CreateDefinition(_ => (null, null)); } }

        protected override string ServiceRoute { get { return "/gridpages/v1/service"; } }

        protected override GridPagesSettings ValidSettings()
        {
            return new GridPagesSettings { Token = "grid-pages-contract-test-token", ContentDir = s_content.Path, GridName = "Contract Grid" };
        }

        protected override IEnumerable<ExemptProbe> ExemptProbes()
        {
            foreach (string route in HtmlRoutes.Concat(new[] { "/gridpages/v1/status", "/gridpages/v1/pages" }))
                yield return new ExemptProbe("GET", route);
        }

        private static async Task<HttpResponseMessage> Get(string url, HttpMethod method = null)
        {
            using (HttpClient client = new HttpClient(new HttpClientHandler { UseCookies = false }))
            using (HttpRequestMessage request = new HttpRequestMessage(method ?? HttpMethod.Get, url))
                return await client.SendAsync(request);
        }

        [Test]
        public async Task EveryPageRouteAnswers200AsHtmlWithNoCookieNoCorsAndTheHardeningHeaders()
        {
            foreach (string route in HtmlRoutes)
            {
                using (HttpResponseMessage response = await Get(BaseUrl + route))
                {
                    Assert.That((int)response.StatusCode, Is.EqualTo(200), route);
                    Assert.That(response.Content.Headers.ContentType.ToString(), Is.EqualTo("text/html; charset=utf-8"), route);
                    Assert.That(Header(response, "X-Content-Type-Options"), Is.EqualTo("nosniff"), route);
                    Assert.That(Header(response, "Cache-Control"), Is.EqualTo(route == "/status" ? "public, max-age=5" : "public, max-age=60"), route);
                    Assert.That(response.Headers.Contains("Set-Cookie"), Is.False, route);
                    Assert.That(response.Headers.Contains("Access-Control-Allow-Origin"), Is.False, route);
                    Assert.That(response.Headers.Location, Is.Null, route);
                    string body = await response.Content.ReadAsStringAsync();
                    if (route != "/about")
                        Assert.That(body, Does.Contain("Contract Grid"), route + " (the about page is the file the fixture wrote whole)");
                }
            }
        }

        [Test]
        public async Task TheBuiltInLayoutCarriesARestrictivePolicyAndAFileWrittenWholeDoesNot()
        {
            using (HttpResponseMessage splash = await Get(BaseUrl + "/splash"))
            {
                Assert.That(Header(splash, "Content-Security-Policy"), Is.EqualTo("default-src 'none'; style-src 'unsafe-inline'; img-src data:"));
                Assert.That(await splash.Content.ReadAsStringAsync(), Does.Contain("The splash from a file"));
            }

            using (HttpResponseMessage about = await Get(BaseUrl + "/about"))
            {
                Assert.That(about.Headers.Contains("Content-Security-Policy"), Is.False, "the operator's own full document is served as written");
                Assert.That(await about.Content.ReadAsStringAsync(), Is.EqualTo("<!doctype html><html><head><title>About</title></head><body><p>An about page written whole</p></body></html>"));
            }
        }

        [Test]
        public async Task HeadAnswersLikeGetAndSendsNoBody()
        {
            foreach (string route in HtmlRoutes.Concat(new[] { "/gridpages/v1/status", "/gridpages/v1/pages" }))
            {
                using (HttpResponseMessage get = await Get(BaseUrl + route))
                using (HttpResponseMessage head = await Get(BaseUrl + route, HttpMethod.Head))
                {
                    Assert.That((int)head.StatusCode, Is.EqualTo(200), route);
                    Assert.That(head.Content.Headers.ContentType.ToString(), Is.EqualTo(get.Content.Headers.ContentType.ToString()), route);
                    Assert.That(await head.Content.ReadAsStringAsync(), Is.Empty, route);
                }
            }
        }

        [Test]
        public async Task NothingARequestSuppliesIsReflectedOrReadAsAFile()
        {
            using (HttpResponseMessage response = await Get(BaseUrl + "/splash?name=%3Cscript%3Ealert(1)%3C/script%3E&file=x"))
            {
                string body = await response.Content.ReadAsStringAsync();
                Assert.That(body, Does.Not.Contain("alert(1)"));
                Assert.That(body, Does.Not.Contain("SECRET-FILE-CONTENT"));
            }
        }

        [Test]
        public async Task APathThatIsNotOneOfTheNamedRoutesIsTheHostsOne401AndNoFileIsRead()
        {
            Uri uri = new Uri(BaseUrl);
            RawAnswer baseline = await RawHttp.Send(uri, "GET", "/nothing/here");

            foreach (string target in new[] { "/splash/../x", "/splash/x", "//splash", "/%2e%2e/x", "/splash%2f..%2fx", "/x", "/" + new string('a', 5000), "/splash.html", "/status-message", "/status-message.txt", "/pages/splash" })
            {
                RawAnswer answer = await RawHttp.Send(uri, "GET", target);
                Assert.That(answer.Status, Is.EqualTo(401), target.Length > 60 ? "a very long path" : target);
                Assert.That(answer.Body, Is.EqualTo(baseline.Body));
                Assert.That(answer.Text, Does.Not.Contain("SECRET-FILE-CONTENT"));
            }
        }

        [Test]
        public async Task OnlyGetAndHeadReachAPublicRoute()
        {
            Uri uri = new Uri(BaseUrl);
            RawAnswer baseline = await RawHttp.Send(uri, "GET", "/nothing/here");

            foreach (string method in new[] { "POST", "PUT", "DELETE", "PATCH", "OPTIONS" })
            {
                RawAnswer answer = await RawHttp.Send(uri, method, "/splash", method == "OPTIONS" ? null : "{}");
                Assert.That(answer.Status, Is.EqualTo(401), method);
                Assert.That(answer.Body, Is.EqualTo(baseline.Body));
            }
        }

        [Test]
        public async Task TheTokenRouteSaysWhoAnswersAndWhichContractItSpeaks()
        {
            using (HttpClient client = new HttpClient())
            {
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ServiceToken);
                string body = await client.GetStringAsync(BaseUrl + ServiceRoute);

                Assert.That(body, Is.EqualTo("{\"service\":\"grid-pages\",\"contract\":1}"));
                GoldenJson.Assert(body, "service");
            }
        }

        [Test]
        public async Task TheStatusDocumentIsTheGoldenShapeAndHasExactlyTheDocumentedFieldsWhenNothingIsCounted()
        {
            using (HttpResponseMessage response = await Get(BaseUrl + "/gridpages/v1/status"))
            {
                Assert.That(response.Content.Headers.ContentType.MediaType, Is.EqualTo("application/json"));
                Assert.That(Header(response, "Cache-Control"), Is.EqualTo("public, max-age=5"));
                Assert.That(Header(response, "X-Content-Type-Options"), Is.EqualTo("nosniff"));

                using (JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
                {
                    Assert.That(json.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "version", "status", "message", "services", "checkedAt" }));
                    Assert.That(json.RootElement.GetProperty("version").GetInt32(), Is.EqualTo(1));
                    Assert.That(json.RootElement.GetProperty("status").GetString(), Is.EqualTo("up"));
                    Assert.That(json.RootElement.GetProperty("message").GetString(), Is.EqualTo("Maintenance <soon>"), "the file's text, as written: JSON carries it as a string");
                    Assert.That(json.RootElement.GetProperty("services").GetArrayLength(), Is.EqualTo(0));
                }
            }
        }

        [Test]
        public async Task ThePagesDocumentListsTheSixNamesWithAVersionAndWhenTheFileChanged()
        {
            string body = await new HttpClient().GetStringAsync(BaseUrl + "/gridpages/v1/pages");

            using (JsonDocument json = JsonDocument.Parse(body))
            {
                Assert.That(json.RootElement.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "version", "pages" }));
                JsonElement pages = json.RootElement.GetProperty("pages");
                Assert.That(pages.EnumerateArray().Select(p => p.GetProperty("name").GetString()), Is.EqualTo(new[] { "splash", "terms", "about", "help", "destinations", "status-message" }));
                foreach (JsonElement page in pages.EnumerateArray())
                {
                    Assert.That(page.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "name", "version", "updatedAt", "source" }));
                    Assert.That(page.GetProperty("version").GetString(), Does.Match("^[0-9a-f]{12}$"));
                }

                JsonElement splash = pages.EnumerateArray().First();
                Assert.That(splash.GetProperty("source").GetString(), Is.EqualTo("file"));
                Assert.That(splash.GetProperty("updatedAt").GetString(), Does.Match("^\\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:\\d\\d(\\.\\d+)?Z$"));
                Assert.That(pages.EnumerateArray().Single(p => p.GetProperty("name").GetString() == "terms").GetProperty("updatedAt").ValueKind, Is.EqualTo(JsonValueKind.Null));
            }

            GoldenJson.Assert(body, "pages");
        }

        [Test]
        public void TheHtmlPathsAreAContractAndAreDeclaredExemptExactlyOnceEach()
        {
            string[] expected = HtmlRoutes.Concat(new[] { "/gridpages/v1/status", "/gridpages/v1/pages" }).OrderBy(p => p).ToArray();

            Assert.That(App.TokenExemptions.Select(r => r.Path).OrderBy(p => p), Is.EqualTo(expected));
            Assert.That(App.TokenExemptions.All(r => !r.IsPrefix && r.Mode == TokenExemptionMode.Public), Is.True, "exact paths, public, and no prefix");
            Assert.That(App.TokenExemptions.All(r => r.Methods.SequenceEqual(new[] { "GET", "HEAD" })), Is.True);
        }

        private static string Header(HttpResponseMessage response, string name)
        {
            return response.Headers.TryGetValues(name, out IEnumerable<string> values) ? String.Join(",", values)
                : response.Content.Headers.TryGetValues(name, out IEnumerable<string> contentValues) ? String.Join(",", contentValues) : null;
        }
    }
}
