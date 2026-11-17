using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>The pages and their three sources: a file in the content folder over the built-in default (brief 39 stage 1 item 2).</summary>
    [TestFixture]
    public class PageStoreTests
    {
        private TempFolder m_folder;
        private FakeTime m_time;

        [SetUp]
        public void Make()
        {
            m_folder = new TempFolder();
            m_time = new FakeTime();
        }

        [TearDown]
        public void Remove()
        {
            m_folder.Dispose();
        }

        private GridPagesSettings Settings(Action<GridPagesSettings> tweak = null)
        {
            GridPagesSettings settings = new GridPagesSettings { ContentDir = m_folder.Path, GridName = "Test Grid", Token = "grid-pages-test-token-0123456" };
            tweak?.Invoke(settings);
            return settings;
        }

        private PageStore Store(Action<GridPagesSettings> tweak = null, IReadOnlyList<string> regions = null, bool noDatabase = false)
        {
            Func<CancellationToken, Task<IReadOnlyList<string>>> lister = noDatabase ? null : (_ => Task.FromResult(regions));
            return new PageStore(Settings(tweak), m_time, lister);
        }

        private static async Task<PageContent> Get(PageStore store, string name)
        {
            return await store.GetAsync(name, CancellationToken.None);
        }

        [TestCase("splash")]
        [TestCase("terms")]
        [TestCase("about")]
        [TestCase("help")]
        [TestCase("destinations")]
        public async Task EveryPageHasABuiltInDefaultInTheGridsLayoutWithNoScript(string name)
        {
            PageContent page = await Get(Store(regions: new[] { "Region One" }), name);

            Assert.That(page.Source, Is.EqualTo("default"));
            Assert.That(page.IsBuiltInLayout, Is.True);
            Assert.That(page.Body, Does.StartWith("<!doctype html>"));
            Assert.That(page.Body, Does.Contain("Test Grid"));
            Assert.That(page.Body, Does.Not.Contain("<script").IgnoreCase);
            Assert.That(page.Body, Does.Not.Contain("http://").And.Not.Contain("https://"), "nothing external: no font, image, link or stylesheet");
            Assert.That(page.Body, Does.Contain("prefers-color-scheme"));
            Assert.That(page.UpdatedAt, Is.Null, "a built-in page has no modification time");
            Assert.That(page.Version, Does.Match("^[0-9a-f]{12}$"));
        }

        [Test]
        public async Task TheSplashLinksTheOtherPagesWithRelativeAddresses()
        {
            PageContent splash = await Get(Store(), "splash");

            foreach (string link in new[] { "terms", "about", "help", "status", "destinations" })
                Assert.That(splash.Body, Does.Contain("href=\"" + link + "\""), link);
        }

        [Test]
        public async Task TheDefaultTermsAreAPlaceholderThatSaysSoAndIsNotLegalText()
        {
            PageContent terms = await Get(Store(), "terms");

            Assert.That(terms.Body, Does.Contain("Replace this page"));
            Assert.That(terms.Body, Does.Contain("terms.html"));
            Assert.That(terms.Body, Does.Contain("not legal"));
        }

        [Test]
        public async Task TheDefaultAboutAndHelpSayHowToLogInAndWhereToAskOnlyWhenTheOperatorSaidSo()
        {
            PageContent bare = await Get(Store(), "help");
            PageContent told = await Get(Store(s => { s.LoginUrl = "http://login.example:8002"; s.Contact = "ops@example.org"; }), "help");

            Assert.That(bare.Body, Does.Not.Contain("http://login.example"));
            Assert.That(bare.Body, Does.Not.Contain("ops@example.org"));
            Assert.That(told.Body, Does.Contain("http://login.example:8002"));
            Assert.That(told.Body, Does.Contain("ops@example.org"));
            Assert.That(told.Body, Does.Contain("Firestorm"), "one sentence names the viewer the grid is tested with and links nothing external");
        }

        [Test]
        public async Task AFileReplacesTheDefaultAndAFragmentIsWrappedInTheLayout()
        {
            m_folder.Write("splash.html", "<p>Hello from the file</p>");

            PageContent page = await Get(Store(), "splash");

            Assert.That(page.Source, Is.EqualTo("file"));
            Assert.That(page.IsBuiltInLayout, Is.True);
            Assert.That(page.Body, Does.StartWith("<!doctype html>"));
            Assert.That(page.Body, Does.Contain("<p>Hello from the file</p>"));
            Assert.That(page.UpdatedAt, Is.Not.Null);
        }

        [TestCase("<!doctype html><html><body>Whole page</body></html>")]
        [TestCase("  \n\t<!DOCTYPE html>\n<title>x</title>Whole page")]
        [TestCase("<html><body>Whole page</body></html>")]
        [TestCase("\uFEFF<HTML><body>Whole page</body></HTML>")]
        public async Task AFullDocumentIsServedExactlyAsWritten(string text)
        {
            m_folder.Write("about.html", text);

            PageContent page = await Get(Store(), "about");

            Assert.That(page.IsBuiltInLayout, Is.False);
            Assert.That(page.Body, Is.EqualTo(text.TrimStart('\uFEFF')));
        }

        [Test]
        public async Task AnOversizedFileFallsBackToTheDefaultAndTheLogNamesTheFileNotItsContent()
        {
            m_folder.Write("terms.html", "SECRETCONTENT" + new string('x', 1024 * 1024));

            using (LogCapture log = new LogCapture())
            {
                PageContent page = await Get(Store(), "terms");

                Assert.That(page.Source, Is.EqualTo("default"));
                Assert.That(log.Text(), Does.Contain("terms.html"));
                Assert.That(log.Text(), Does.Not.Contain("SECRETCONTENT"));
            }
        }

        [Test]
        public async Task AFileOfExactlyTheLimitIsStillServed()
        {
            m_folder.Write("help.html", "<p>" + new string('a', 1024 * 1024 - 7) + "</p>");

            Assert.That((await Get(Store(), "help")).Source, Is.EqualTo("file"));
        }

        [Test]
        public async Task AnUnreadableFileFallsBackAndTheLogSaysSoOncePerMinute()
        {
            Directory.CreateDirectory(Path.Combine(m_folder.Path, "splash.html"));
            PageStore store = Store();

            using (LogCapture log = new LogCapture())
            {
                Assert.That((await Get(store, "splash")).Source, Is.EqualTo("default"));
                m_time.Advance(TimeSpan.FromSeconds(15));
                Assert.That((await Get(store, "splash")).Source, Is.EqualTo("default"));
                Assert.That(log.Lines(log4net.Core.Level.Warn).Count(l => l.Contains("splash.html")), Is.EqualTo(1), "reloaded twice, logged once");

                m_time.Advance(TimeSpan.FromSeconds(61));
                await Get(store, "splash");
                Assert.That(log.Lines(log4net.Core.Level.Warn).Count(l => l.Contains("splash.html")), Is.EqualTo(2));
            }
        }

        [Test]
        public async Task AMissingFileIsNormalAndLogsNothing()
        {
            using (LogCapture log = new LogCapture())
            {
                await Get(Store(), "help");

                Assert.That(log.Text(), Is.Empty);
            }
        }

        [Test]
        public async Task OperatorTextIsEscapedWhereTheBuiltInLayoutPrintsIt()
        {
            string nasty = "<script>alert(1)</script> & \"x\" 'y'";
            PageStore store = Store(s => { s.GridName = nasty; s.Contact = nasty; s.LoginUrl = "http://login.example/?a=1&b=<2>"; });

            foreach (string name in new[] { "splash", "about", "help", "terms" })
            {
                PageContent page = await Get(store, name);
                Assert.That(page.Body, Does.Not.Contain("<script>"), name);
                Assert.That(page.Body, Does.Not.Contain("alert(1)</script>"), name);
            }

            Assert.That((await Get(store, "about")).Body, Does.Contain("&lt;script&gt;alert(1)&lt;/script&gt; &amp;"));
        }

        [Test]
        public async Task TheStatusMessageIsPlainTextTrimmedAndCapped()
        {
            m_folder.Write("status-message.txt", "  Maintenance at 20:00 <b>UTC</b>  \n");
            PageContent message = await Get(Store(), "status-message");

            Assert.That(message.Body, Is.EqualTo("Maintenance at 20:00 <b>UTC</b>"), "stored as written: it is escaped where it is printed");
            Assert.That(message.Source, Is.EqualTo("file"));

            m_folder.Write("status-message.txt", new string('m', 5000));
            m_time.Advance(TimeSpan.FromSeconds(11));
            Assert.That((await Get(Store(), "status-message")).Body, Has.Length.EqualTo(1000));
        }

        [Test]
        public async Task ThereIsNoStatusMessageByDefault()
        {
            PageContent message = await Get(Store(), "status-message");

            Assert.That(message.Body, Is.Empty);
            Assert.That(message.Source, Is.EqualTo("default"));
        }

        [TestCase("")]
        [TestCase("x")]
        [TestCase("../splash")]
        [TestCase("splash/../terms")]
        [TestCase("SPLASH")]
        [TestCase("splash.html")]
        [TestCase("/etc/passwd")]
        public async Task ANameThatIsNotOnTheListIsNotAPageAndNothingIsRead(string name)
        {
            m_folder.Write("x.html", "<p>no</p>");
            Assert.That(await Get(Store(), name), Is.Null);
        }

        [Test]
        public async Task ListingGivesTheSixNamesInOrderWithTheirVersions()
        {
            IReadOnlyList<PageContent> pages = await Store(regions: new string[0]).ListAsync(CancellationToken.None);

            Assert.That(pages.Select(p => p.Name), Is.EqualTo(new[] { "splash", "terms", "about", "help", "destinations", "status-message" }));
            Assert.That(pages.Select(p => p.Version), Has.All.Match("^[0-9a-f]{12}$"));
        }

        [Test]
        public async Task TheVersionIsAHashOfTheContentSoTwoCopiesAgreeAndAChangeShowsAtOnce()
        {
            m_folder.Write("terms.html", "<p>Version one</p>");
            string first = (await Get(Store(), "terms")).Version;
            string again = (await Get(Store(), "terms")).Version;

            Assert.That(again, Is.EqualTo(first), "another copy reading the same file has the same version");

            m_folder.Write("terms.html", "<p>Version two</p>");
            Assert.That((await Get(Store(), "terms")).Version, Is.Not.EqualTo(first));
        }

        [Test]
        public async Task AFileIsReadAgainOnlyAfterTheCacheBound()
        {
            PageStore store = Store(s => s.CacheSeconds = 10);
            m_folder.Write("splash.html", "<p>one</p>");
            Assert.That((await Get(store, "splash")).Body, Does.Contain("<p>one</p>"));

            m_folder.Write("splash.html", "<p>two</p>");
            m_time.Advance(TimeSpan.FromSeconds(9));
            Assert.That((await Get(store, "splash")).Body, Does.Contain("<p>one</p>"), "still inside the bound");

            m_time.Advance(TimeSpan.FromSeconds(2));
            Assert.That((await Get(store, "splash")).Body, Does.Contain("<p>two</p>"), "the bound has passed: every copy shows the edit");
        }

        [Test]
        public async Task ACacheOfZeroReadsEveryTime()
        {
            PageStore store = Store(s => s.CacheSeconds = 0);
            m_folder.Write("splash.html", "<p>one</p>");
            await Get(store, "splash");
            m_folder.Write("splash.html", "<p>two</p>");

            Assert.That((await Get(store, "splash")).Body, Does.Contain("<p>two</p>"));
        }

        [Test]
        public void TheMissingTermsFileIsWarnedAboutOnceAtStartUpAndAPresentOneIsNot()
        {
            using (LogCapture log = new LogCapture())
            {
                Store().CheckContentFolder();
                Assert.That(log.Lines(log4net.Core.Level.Warn).Count(l => l.Contains("terms.html")), Is.EqualTo(1));
            }

            m_folder.Write("terms.html", "<p>ours</p>");
            using (LogCapture log = new LogCapture())
            {
                Store().CheckContentFolder();
                Assert.That(log.Text(), Does.Not.Contain("terms.html"));
            }
        }

        // ---- destinations -----------------------------------------------------------------------------------------------------------

        [Test]
        public async Task TheDefaultDestinationsAreTheRegisteredRegionsAsTeleportLinksAndNeverClaimToBeOpen()
        {
            PageContent page = await Get(Store(regions: new[] { "Test Region A", "Region <b>Two</b>" }), "destinations");

            Assert.That(page.Body, Does.Contain("Regions in this grid"));
            Assert.That(page.Body, Does.Contain("registered"));
            Assert.That(page.Body, Does.Contain("may be offline"));
            Assert.That(page.Body.ToLowerInvariant(), Does.Not.Contain("are open").And.Not.Contain("online now"));
            Assert.That(page.Body, Does.Contain("href=\"secondlife://Test%20Region%20A/128/128/25\""));
            Assert.That(page.Body, Does.Contain("Test Region A"));
            Assert.That(page.Body, Does.Not.Contain("<b>Two</b>"), "a region's name is escaped as text");
            Assert.That(page.Body, Does.Contain("secondlife://Region%20%3Cb%3ETwo%3C%2Fb%3E/128/128/25"), "and percent-encoded in the link");
        }

        [Test]
        public async Task TheDefaultListHoldsAtMostAHundredRegions()
        {
            PageContent page = await Get(Store(regions: Enumerable.Range(1, 150).Select(i => "Region " + i).ToArray()), "destinations");

            Assert.That(Count(page.Body, "secondlife://"), Is.EqualTo(100));
        }

        [Test]
        public async Task AnEmptyGridSaysSoAndAnUnreadableDatabaseSaysNothingAboutWhy()
        {
            PageContent empty = await Get(Store(regions: new string[0]), "destinations");
            PageContent none = await Get(Store(noDatabase: true), "destinations");
            PageContent failed = await Get(Store(regions: null), "destinations");

            Assert.That(empty.Body, Does.Contain("No regions are registered yet"));
            foreach (PageContent page in new[] { none, failed })
            {
                Assert.That(page.Body, Does.Contain("not available"));
                Assert.That(page.Body, Does.Not.Contain("secondlife://"));
                Assert.That(page.Body.ToLowerInvariant(), Does.Not.Contain("mysql").And.Not.Contain("connection").And.Not.Contain("exception"));
            }
        }

        [Test]
        public async Task ADestinationsFileReplacesTheListEntirelyAndEveryFieldIsEscaped()
        {
            m_folder.Write("destinations.json",
                "[{\"name\":\"The <i>Plaza</i>\",\"region\":\"Main Plaza\",\"x\":10,\"y\":20.5,\"z\":30,\"description\":\"A & B <script>x</script>\"},{\"name\":\"Defaults\",\"region\":\"Other\"}]");

            PageContent page = await Get(Store(regions: new[] { "Registered Region" }), "destinations");

            Assert.That(page.Source, Is.EqualTo("file"));
            Assert.That(page.Body, Does.Not.Contain("Registered Region"), "the file replaces the list");
            Assert.That(page.Body, Does.Contain("href=\"secondlife://Main%20Plaza/10/20/30\""));
            Assert.That(page.Body, Does.Contain("href=\"secondlife://Other/128/128/25\""));
            Assert.That(page.Body, Does.Contain("The &lt;i&gt;Plaza&lt;/i&gt;"));
            Assert.That(page.Body, Does.Contain("A &amp; B &lt;script&gt;x&lt;/script&gt;"));
            Assert.That(page.Body, Does.Not.Contain("<script>"));
        }

        [TestCase("not json")]
        [TestCase("{}")]
        [TestCase("[1,2]")]
        [TestCase("[{\"name\":\"No region\"}]")]
        [TestCase("[{\"region\":\"No name\"}]")]
        [TestCase("[{\"name\":\"a\",\"region\":\"b\",\"x\":\"ten\"}]")]
        [TestCase("[{\"name\":\"a\",\"region\":\"b\",\"description\":{\"nested\":1}}]")]
        [TestCase("[{\"name\":\"a\",\"region\":\"b\",\"x\":-5}]")]
        public async Task AnInvalidDestinationsFileFallsBackToTheRegionListAndIsLogged(string json)
        {
            m_folder.Write("destinations.json", json);

            using (LogCapture log = new LogCapture())
            {
                PageContent page = await Get(Store(regions: new[] { "Registered Region" }), "destinations");

                Assert.That(page.Source, Is.EqualTo("default"));
                Assert.That(page.Body, Does.Contain("Registered Region"));
                Assert.That(log.Text(), Does.Contain("destinations.json"));
            }
        }

        [Test]
        public async Task ADestinationsFileWithMoreThanTwoHundredEntriesIsRefused()
        {
            string json = "[" + string.Join(",", Enumerable.Range(1, 201).Select(i => "{\"name\":\"n" + i + "\",\"region\":\"r" + i + "\"}")) + "]";
            m_folder.Write("destinations.json", json);
            PageContent refused = await Get(Store(regions: new[] { "Registered Region" }), "destinations");
            Assert.That(refused.Source, Is.EqualTo("default"));

            string fine = "[" + string.Join(",", Enumerable.Range(1, 200).Select(i => "{\"name\":\"n" + i + "\",\"region\":\"r" + i + "\"}")) + "]";
            m_folder.Write("destinations.json", fine);
            m_time.Advance(TimeSpan.FromSeconds(11));
            PageContent accepted = await Get(Store(regions: new[] { "Registered Region" }), "destinations");
            Assert.That(accepted.Source, Is.EqualTo("file"));
            Assert.That(Count(accepted.Body, "secondlife://"), Is.EqualTo(200));
        }

        private static int Count(string text, string find)
        {
            int count = 0;
            for (int at = text.IndexOf(find, StringComparison.Ordinal); at >= 0; at = text.IndexOf(find, at + find.Length, StringComparison.Ordinal))
                count++;
            return count;
        }
    }
}
