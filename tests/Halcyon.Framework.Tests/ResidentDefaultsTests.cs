using System;
using System.IO;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The defaults a resident sees on a grid that set nothing say Halcyon (ADR 0039, brief 46 stage B): the grid's name, one welcome
    /// text for every login path (the user server's own default is the same constant in code), the login page's title and the
    /// library's name (it is "Library": a viewer translates that exact name, so the brief's "Halcyon Library" was not used). An operator's setting still wins everywhere it did.
    /// </summary>
    [TestFixture]
    [NonParallelizable] // LoginService reads files from the working directory
    public class ResidentDefaultsTests
    {
        private string _directory;
        private string _previous;

        [SetUp]
        public void SetUp()
        {
            _previous = Environment.CurrentDirectory;
            _directory = Path.Combine(Path.GetTempPath(), "halcyon-resident-defaults-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Environment.CurrentDirectory = _directory;
        }

        [TearDown]
        public void TearDown()
        {
            Environment.CurrentDirectory = _previous;
            Directory.Delete(_directory, true);
        }

        /// <summary>The service with nothing to say about itself: it needs a login path and nothing else.</summary>
        private sealed class BareLoginService : LoginService
        {
            public BareLoginService(string welcome) : base(null, null, welcome, null, null) { }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(LibreMetaverse.UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
        }

        /// <summary>
        /// The user server's file as it reads it: every attribute but <c>library_name</c> must be there, or the process asks on a console
        /// that is not there and stops (ConfigurationMember), so a file needs them all. A null <paramref name="libraryName"/> leaves it out.
        /// </summary>
        private static UserConfig UserServerFile(string libraryName)
        {
            return UserServerFile(libraryName, "    currency_symbol=\"hal$\"\n");
        }

        /// <summary><paramref name="currencyLine"/> is the whole attribute line for <c>currency_symbol</c> (or nothing, to leave it out).</summary>
        private static UserConfig UserServerFile(string libraryName, string currencyLine)
        {
            string path = Path.Combine(Environment.CurrentDirectory, "UserServer_Config.xml");
            File.WriteAllText(path, "<Root>\n  <Config\n"
                + "    default_startup_message=\"Welcome somewhere\"\n    default_grid_server=\"http://127.0.0.1:8001/\"\n"
                + "    grid_send_key=\"k\"\n    grid_recv_key=\"k\"\n    default_authentication_server=\"http://127.0.0.1:8002/\"\n"
                + (libraryName == null ? string.Empty : "    library_name=\"" + libraryName + "\"\n")
                + "    library_location=\"./inventory/Libraries.xml\"\n    database_connect=\"\"\n    http_port=\"8002\"\n    http_ssl=\"False\"\n"
                + "    default_X=\"1000\"\n    default_Y=\"1000\"\n    map_server_uri=\"\"\n    profile_server_uri=\"\"\n"
                + "    enable_hg_login=\"False\"\n    default_loginLevel=\"0\"\n" + currencyLine + "  />\n</Root>\n");
            return new UserConfig("USER SERVER", path);
        }

        [Test]
        public void TheDefaultGridIsHalcyon()
        {
            Assert.That(VersionInfo.DefaultGrid, Is.EqualTo("Halcyon"));
        }

        [Test]
        public void TheOneWelcomeTextSaysHalcyon()
        {
            Assert.That(VersionInfo.DefaultWelcomeMessage, Is.EqualTo("Welcome to Halcyon"));
        }

        [Test]
        public void EveryLoginPathStartsFromTheSameWelcomeText()
        {
            Assert.That(new LoginResponse().Message, Is.EqualTo(VersionInfo.DefaultWelcomeMessage), "the response a login builds");
            Assert.That(new BareLoginService(null).GetMessage(), Is.EqualTo(VersionInfo.DefaultWelcomeMessage), "the service with no text given");
            Assert.That(new BareLoginService(string.Empty).GetMessage(), Is.EqualTo(VersionInfo.DefaultWelcomeMessage), "the service with an empty text given");
        }

        [Test]
        public void AnOperatorsWelcomeTextStillWins()
        {
            Assert.That(new BareLoginService("Welcome to Elsewhere").GetMessage(), Is.EqualTo("Welcome to Elsewhere"));
            Assert.That(UserServerFile(null).DefaultStartupMsg, Is.EqualTo("Welcome somewhere"));
        }

        [Test]
        public void TheLoginPageTitleSaysHalcyon()
        {
            string page = new BareLoginService(null).GetDefaultLoginForm();

            Assert.That(page, Does.Contain("<title>Halcyon Login</title>"));
        }

        [Test]
        public void TheUserServersLibraryIsNamedLibraryUnlessTheFileSaysOtherwise()
        {
            Assert.That(UserServerFile(null).LibraryName, Is.EqualTo("Library"), "a viewer translates the name Library; any other name breaks that (the same name as the simulator, the inventory server and the Compose file)");
            Assert.That(UserServerFile("Elsewhere").LibraryName, Is.EqualTo("Elsewhere"), "an operator's name still wins");
        }

        [Test]
        public void TheUserServersCurrencySymbolIsHalUnlessTheFileSaysOtherwise()
        {
            // Brief 53 D1: the login response tells the viewer the grid's symbol (it showed OS$ when none was sent), and the default is the same text the region's messages use.
            Assert.That(ConfigSettings.DefaultCurrencySymbol, Is.EqualTo("hal$"));
            Assert.That(UserServerFile("Library", string.Empty).CurrencySymbol, Is.EqualTo("hal$"), "a file with no currency_symbol");
            Assert.That(UserServerFile("Library", "    currency_symbol=\"Elsewhere$\"\n").CurrencySymbol, Is.EqualTo("Elsewhere$"), "an operator's symbol wins");
            Assert.That(UserServerFile("Library", "    currency_symbol=\"\"\n").CurrencySymbol, Is.EqualTo(string.Empty), "an operator who blanks it sends the viewer none (the old generated files did)");
        }
    }
}
