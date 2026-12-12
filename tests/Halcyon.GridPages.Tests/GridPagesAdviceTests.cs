using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// The two pieces of advice the pages give an operator about the account service (reviews L5 and N4 of item C4): a warning, once, when <c>trusted_proxies</c> is empty but a visitor reached the pages from a private address
    /// (every visitor is then counted under the proxy's address, and the limits count a stranger's tries against everyone), and one at start-up when the account service is reached over plain <c>http://</c> at a name that is not
    /// loopback or private (the token, the session values and the passwords cross that channel).
    /// </summary>
    [TestFixture]
    public class GridPagesAdviceTests
    {
        private FakeAccountService m_service;
        private TempFolder m_folder;
        private ServiceApp m_app;
        private string m_url;

        [SetUp]
        public void Make()
        {
            m_service = new FakeAccountService();
            m_folder = new TempFolder();
        }

        [TearDown]
        public async Task Remove()
        {
            m_app?.Dispose();
            await m_service.DisposeAsync();
            m_folder.Dispose();
        }

        private void Start(Action<GridPagesSettings> adjust = null, string accountServiceUrl = null)
        {
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-advice-test-token-0001",
                ContentDir = m_folder.Path,
                GridName = "Advice Grid",
                ListenAddress = "127.0.0.1",
                Port = 0,
                PublicUrl = "https://grid.example",
                AccountServiceUrl = accountServiceUrl ?? m_service.BaseUrl,
                AccountServiceToken = FakeAccountService.Token,
            };
            adjust?.Invoke(settings);
            m_app = ServiceProgram.CreateApp(GridPagesService.CreateDefinition(_ => (null, null)), settings);
            m_app.Start();
            m_url = m_app.Addresses.First().Replace("[::]", "127.0.0.1").TrimEnd('/');
        }

        private async Task PostTheToken()
        {
            using (HttpClient client = new HttpClient())
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_url + "/session") { Content = new StringContent(m_service.NewSignIn(), Encoding.UTF8, "application/x-www-form-urlencoded") })
            {
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-www-form-urlencoded");
                (await client.SendAsync(request)).Dispose();
            }
        }

        // L5: the proxy the pages cannot see

        [Test]
        public async Task AVisitorFromAPrivateAddressWithNoTrustedProxiesIsWarnedAboutOnceAndTheLineNamesNoAddress()
        {
            using Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture();
            Start();

            await PostTheToken();
            await PostTheToken();

            string[] lines = log.Lines(log4net.Core.Level.Warn).Where(l => l.Contains("trusted_proxies")).ToArray();
            Assert.That(lines, Has.Length.EqualTo(1), "once, not for every request");
            Assert.That(lines[0], Does.Contain("[GridPages]").And.Contain("account_service_url"));
            Assert.That(lines[0], Does.Contain("password reset"), "password reset counts by address too (review M1 of item C3): the line names it beside sign-up and login");
            Assert.That(lines[0], Does.Not.Contain("127.0.0.1"), "the key is named, no address of a visitor");
        }

        [Test]
        public async Task WithTrustedProxiesSetOrNoAccountServiceTheAdviceIsNotGiven()
        {
            using Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture();
            Start(settings => settings.TrustedProxies = Halcyon.Framework.TrustedProxies.Parse("127.0.0.1"));
            await PostTheToken();
            m_app.Dispose();
            Start(settings =>
            {
                settings.AccountServiceUrl = String.Empty;
                settings.AccountServiceToken = String.Empty;
            }, accountServiceUrl: String.Empty);
            await PostTheToken();

            Assert.That(log.Lines(log4net.Core.Level.Warn).Count(l => l.Contains("trusted_proxies")), Is.EqualTo(0));
        }

        // N4: the channel in the clear

        [TestCase("http://userserver.example.org:8002", true)]
        [TestCase("http://203.0.113.9:8002", true)]
        [TestCase("http://[2001:db8::7]:8002", true)]
        [TestCase("http://127.0.0.1:8002", false)]
        [TestCase("http://localhost:8002", false)]
        [TestCase("http://[::1]:8002", false)]
        [TestCase("http://10.1.2.3:8002", false)]
        [TestCase("http://172.16.0.4:8002", false)]
        [TestCase("http://192.168.1.2:8002", false)]
        [TestCase("http://169.254.1.1:8002", false)]
        [TestCase("http://[fd12:3456::1]:8002", false)]
        [TestCase("http://userserver:8002", false)]
        [TestCase("http://userserver.internal:8002", false)]
        [TestCase("https://userserver.example.org:8002", false)]
        public void AnHttpAccountServiceAtANameThatIsNotLoopbackOrPrivateIsWarnedAboutAtStartUpAndOnlyThen(string url, bool warns)
        {
            using Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture();

            Start(accountServiceUrl: url);

            string[] lines = log.Lines(log4net.Core.Level.Warn).Where(l => l.Contains("account_service_url") && l.Contains("plain")).ToArray();
            Assert.That(lines, Has.Length.EqualTo(warns ? 1 : 0), url);
            if (warns)
            {
                Assert.That(lines[0], Does.Contain("[GridPages]").And.Contain("https"));
                Assert.That(String.Join("\n", lines), Does.Not.Contain(new Uri(url).Host), "the key is named, never its value");
            }
        }
    }
}
