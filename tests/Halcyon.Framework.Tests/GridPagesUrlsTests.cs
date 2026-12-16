using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using Halcyon.Configuration;
using NUnit.Framework;
using Halcyon.Framework.Communications.Services;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The addresses of the grid's own pages that <c>get_grid_info</c> and <c>SimulatorFeatures</c> publish (brief 39 decision 6): filled from
    /// <c>[GridPages] public_url</c>, and an explicit <c>[GridInfo]</c> key always wins.
    /// </summary>
    [TestFixture]
    public class GridPagesUrlsTests
    {
        private static IConfigSource Config(string toml)
        {
            return TomlConfigSource.Parse(toml, "test");
        }

        /// <summary>With neither [GridInfo] nor [Network] there is still a login address: the user server's default, not the old region port.</summary>
        [Test]
        public void WithNoNetworkSectionTheLoginIsTheUserServersDefaultAddress()
        {
            GridInfoService service = new GridInfoService(Config("[Startup]\nphysical_prim = true\n"));

            string reply = service.RestGetGridInfoMethod(null, null, null, null, null);

            Assert.That(reply, Does.Contain("<login>http://127.0.0.1:" + ConfigSettings.DefaultUserServerHttpPort + "/</login>"));
            Assert.That(reply, Does.Not.Contain("127.0.0.1:9000"));
        }

        private static readonly string[] AllFive = { "welcome", "about", "help", "tos", "gridstatus" };

        [Test]
        public void ThePublicUrlGivesTheFiveKeys()
        {
            GridPagesUrls urls = GridPagesUrls.ForGridInfo(Config("[GridPages]\npublic_url = \"http://pages.example:8009\"\n"));

            Assert.That(urls.Added["welcome"], Is.EqualTo("http://pages.example:8009/splash"));
            Assert.That(urls.Added["about"], Is.EqualTo("http://pages.example:8009/about"));
            Assert.That(urls.Added["help"], Is.EqualTo("http://pages.example:8009/help"));
            Assert.That(urls.Added["tos"], Is.EqualTo("http://pages.example:8009/terms"));
            Assert.That(urls.Added["gridstatus"], Is.EqualTo("http://pages.example:8009/status"));
            Assert.That(urls.Added.Keys, Is.EquivalentTo(AllFive));
            Assert.That(urls.Notes, Is.Empty);
            Assert.That(urls.Warnings, Is.Empty);
        }

        [Test]
        public void ATrailingSlashAndAPathPrefixAreKeptTidy()
        {
            Assert.That(GridPagesUrls.ForGridInfo(Config("[GridPages]\npublic_url = \"https://grid.example/pages/\"\n")).Added["welcome"], Is.EqualTo("https://grid.example/pages/splash"));
            Assert.That(GridPagesUrls.ForGridInfo(Config("[GridPages]\npublic_url = \"https://grid.example//\"\n")).Added["help"], Is.EqualTo("https://grid.example/help"));
        }

        [Test]
        public void AnExplicitGridInfoKeyWinsAndTheWinnerIsNamedInTheNotes()
        {
            GridPagesUrls urls = GridPagesUrls.ForGridInfo(Config(
                "[GridInfo]\nwelcome = \"http://toolkit.example/splash\"\n[GridPages]\npublic_url = \"http://pages.example:8009\"\n"));

            Assert.That(urls.Added.ContainsKey("welcome"), Is.False, "the grid's own key is not overwritten");
            Assert.That(urls.Added.Keys, Is.EquivalentTo(new[] { "about", "help", "tos", "gridstatus" }));
            Assert.That(urls.Notes, Has.Count.EqualTo(1));
            Assert.That(urls.Notes[0], Is.EqualTo("[GridInfo] welcome is set, so the grid pages' splash is not published."));
        }

        [Test]
        public void TheKeyMatchIgnoresCaseAndAnEmptyValueStillCountsAsSet()
        {
            GridPagesUrls urls = GridPagesUrls.ForGridInfo(Config("[GridInfo]\nWelcome = \"\"\n[GridPages]\npublic_url = \"http://pages.example\"\n"));

            Assert.That(urls.Added.ContainsKey("welcome"), Is.False);
            Assert.That(urls.Notes, Has.Count.EqualTo(1));
        }

        [Test]
        public void WithNoPublicUrlNothingIsPublishedAndOneWarningNamesTheKey()
        {
            GridPagesUrls urls = GridPagesUrls.ForGridInfo(Config("[GridInfo]\ngridname = \"x\"\n"));

            Assert.That(urls.Added, Is.Empty);
            Assert.That(urls.Warnings, Has.Count.EqualTo(1));
            Assert.That(urls.Warnings[0], Does.Contain("[GridPages] public_url"));
        }

        [Test]
        public void AGridThatSetsAllFiveKeysItselfIsNotWarned()
        {
            string toml = "[GridInfo]\n" + string.Join("", AllFive.Select(k => k + " = \"http://toolkit.example/" + k + "\"\n"));

            GridPagesUrls urls = GridPagesUrls.ForGridInfo(Config(toml));

            Assert.That(urls.Warnings, Is.Empty);
            Assert.That(urls.Added, Is.Empty);
        }

        [TestCase("ftp://pages.example")]
        [TestCase("pages.example")]
        [TestCase("http://user:secret@pages.example")]
        [TestCase("http://pages.example/?a=1")]
        [TestCase("http://pages.example/#x")]
        [TestCase("http://pages.example/a&b")]
        [TestCase("http://pages.example/a b")]
        [TestCase("http://pages.example/<x>")]
        public void AnInvalidPublicUrlPublishesNothingAndTheWarningNeverRepeatsIt(string value)
        {
            GridPagesUrls urls = GridPagesUrls.ForGridInfo(Config("[GridPages]\npublic_url = \"" + value + "\"\n"));

            Assert.That(urls.Added, Is.Empty);
            Assert.That(urls.Warnings, Has.Count.EqualTo(1));
            Assert.That(urls.Warnings[0], Does.Contain("[GridPages] public_url"));
            Assert.That(urls.Warnings[0], Does.Not.Contain("secret"));
            Assert.That(urls.Warnings[0], Does.Not.Contain("pages.example"));
        }

        [Test]
        public void NormalizingRefusesWhatCannotBeAUrlOfTheGrid()
        {
            Assert.That(GridPagesUrls.TryNormalizePublicUrl("http://pages.example:8009/", out string url, out string problem), Is.True, problem);
            Assert.That(url, Is.EqualTo("http://pages.example:8009"));
            Assert.That(GridPagesUrls.TryNormalizePublicUrl("   ", out _, out string blank), Is.False);
            Assert.That(blank, Is.Not.Empty);
            Assert.That(GridPagesUrls.TryNormalizePublicUrl(new string('a', 400), out _, out _), Is.False);
        }

        [Test]
        public void TheDestinationGuideIsThePublicUrlsDestinationsPageUnlessTheOperatorNamedOne()
        {
            Assert.That(GridPagesUrls.DestinationGuide(Config("[GridPages]\npublic_url = \"http://pages.example:8009\"\n"), out string note), Is.EqualTo("http://pages.example:8009/destinations"));
            Assert.That(note, Is.Null);

            string own = GridPagesUrls.DestinationGuide(Config("[SimulatorFeatures]\nDestinationGuideURI = \"http://guide.example/\"\n[GridPages]\npublic_url = \"http://pages.example:8009\"\n"), out note);
            Assert.That(own, Is.Null, "the module keeps the operator's own value; the resolver adds nothing");
            Assert.That(note, Is.EqualTo("[SimulatorFeatures] DestinationGuideURI is set, so the grid pages' destination guide is not published."));

            Assert.That(GridPagesUrls.DestinationGuide(Config("[Startup]\n"), out note), Is.Null);
            Assert.That(note, Is.Null);
        }

        [Test]
        public void TheRestReplyIsWellFormedWhenAValueHoldsAnAmpersandAndIsUnchangedForTheOthers()
        {
            GridInfoService service = new GridInfoService(Config(
                "[GridInfo]\ngridname = \"Tom & Jerry <Grid>\"\nlogin = \"http://login.example:8002/\"\nabout = \"http://about.example/?a=1&b=2\"\n"));

            string reply = service.RestGetGridInfoMethod(null, null, null, null, null);

            XmlDocument document = new XmlDocument();
            document.LoadXml(reply);
            Assert.That(document.SelectSingleNode("/gridinfo/gridname").InnerText, Is.EqualTo("Tom & Jerry <Grid>"));
            Assert.That(document.SelectSingleNode("/gridinfo/about").InnerText, Is.EqualTo("http://about.example/?a=1&b=2"));
            Assert.That(reply, Does.Contain("<login>http://login.example:8002/</login>\n"), "a value with nothing to escape is byte for byte what it was");
            Assert.That(reply, Does.Contain("<mode>grid</mode>\n"));
        }

        [Test]
        public void GetGridInfoCarriesThePageUrlsOnlyForTheKeysTheGridDidNotSet()
        {
            GridInfoService service = new GridInfoService(Config(
                "[GridInfo]\nlogin = \"http://login.example:8002/\"\nhelp = \"http://toolkit.example/help\"\n[GridPages]\npublic_url = \"http://pages.example:8009\"\n"));

            XmlDocument document = new XmlDocument();
            document.LoadXml(service.RestGetGridInfoMethod(null, null, null, null, null));

            Assert.That(document.SelectSingleNode("/gridinfo/welcome").InnerText, Is.EqualTo("http://pages.example:8009/splash"));
            Assert.That(document.SelectSingleNode("/gridinfo/about").InnerText, Is.EqualTo("http://pages.example:8009/about"));
            Assert.That(document.SelectSingleNode("/gridinfo/help").InnerText, Is.EqualTo("http://toolkit.example/help"), "an explicit key wins");
            Assert.That(document.SelectSingleNode("/gridinfo/tos").InnerText, Is.EqualTo("http://pages.example:8009/terms"));
            Assert.That(document.SelectSingleNode("/gridinfo/gridstatus").InnerText, Is.EqualTo("http://pages.example:8009/status"));
            Assert.That(document.SelectSingleNode("/gridinfo/register"), Is.Null, "no registration or password page exists, so none is published");
            Assert.That(document.SelectSingleNode("/gridinfo/password"), Is.Null);
        }

        [Test]
        public void GetGridInfoPublishesNoPageUrlWithoutAPublicUrl()
        {
            GridInfoService service = new GridInfoService(Config("[GridInfo]\nlogin = \"http://login.example:8002/\"\n"));

            XmlDocument document = new XmlDocument();
            document.LoadXml(service.RestGetGridInfoMethod(null, null, null, null, null));

            foreach (string key in AllFive)
                Assert.That(document.SelectSingleNode("/gridinfo/" + key), Is.Null, key);
        }

        // The viewer's "create account" link: register (ADR 0051 decision 4.2, brief 123 item C1 stage 2)

        private static XmlDocument GridInfoOf(string toml, Func<IReadOnlyList<string>> modes = null)
        {
            GridInfoService service = new GridInfoService(Config(toml));
            if (modes != null)
                service.SignUpModes = modes;
            XmlDocument document = new XmlDocument();
            document.LoadXml(service.RestGetGridInfoMethod(null, null, null, null, null));
            return document;
        }

        [TestCase("modes = [\"open\"]")]
        [TestCase("modes = [\"invite\"]")]
        [TestCase("modes = [\"approval\", \"invite\"]")]
        [TestCase("modes = [\"approval\"]")]
        [TestCase("modes = [\"invite\", \"open\"]")]
        public void WithSignUpModesAndAPublicUrlRegisterIsTheSignUpPage(string modes)
        {
            XmlDocument document = GridInfoOf("[SignUp]\n" + modes + "\n[GridPages]\npublic_url = \"https://grid.example/pages/\"\n");

            Assert.That(document.SelectSingleNode("/gridinfo/register").InnerText, Is.EqualTo("https://grid.example/pages/signup"));
        }

        // The viewer's "forgot password" link: password (ADR 0051 decision 9.5, brief 123 item C3 stage 2)

        [TestCase("channels = [\"operator_code\"]")]
        [TestCase("channels = \"operator_code\"")]
        public void WithAChannelAndAPublicUrlPasswordIsThePasswordResetPage(string channels)
        {
            string toml = "[PasswordReset]\n" + channels + "\n[GridPages]\npublic_url = \"https://grid.example/pages/\"\n";

            Assert.That(GridInfoOf(toml).SelectSingleNode("/gridinfo/password").InnerText, Is.EqualTo("https://grid.example/pages/password-reset"));
            GridInfoService service = new GridInfoService(Config(toml));
            Assert.That(((System.Collections.Hashtable)service.XmlRpcGridInfoMethod(null, null).Value)["password"], Is.EqualTo("https://grid.example/pages/password-reset"));
        }

        [Test]
        public void WithNoChannelTheKeyIsAbsentAsToday()
        {
            Assert.That(GridInfoOf("[GridPages]\npublic_url = \"http://pages.example\"\n").SelectSingleNode("/gridinfo/password"), Is.Null);
            Assert.That(GridInfoOf("[PasswordReset]\nchannels = []\n[GridPages]\npublic_url = \"http://pages.example\"\n").SelectSingleNode("/gridinfo/password"), Is.Null);
            Assert.That(GridInfoOf("[PasswordReset]\ncode_hours = 12\n[GridPages]\npublic_url = \"http://pages.example\"\n").SelectSingleNode("/gridinfo/password"), Is.Null);
        }

        [Test]
        public void AnExplicitGridInfoPasswordWinsEvenWhenEmpty()
        {
            Assert.That(GridInfoOf("[GridInfo]\npassword = \"http://toolkit.example/password\"\n[PasswordReset]\nchannels = [\"operator_code\"]\n[GridPages]\npublic_url = \"http://pages.example\"\n")
                .SelectSingleNode("/gridinfo/password").InnerText, Is.EqualTo("http://toolkit.example/password"));
            Assert.That(GridInfoOf("[GridInfo]\npassword = \"\"\n[PasswordReset]\nchannels = [\"operator_code\"]\n[GridPages]\npublic_url = \"http://pages.example\"\n")
                .SelectSingleNode("/gridinfo/password").InnerText, Is.EqualTo(""));

            XmlDocument spelled = GridInfoOf("[GridInfo]\nPassword = \"http://toolkit.example/p\"\n[PasswordReset]\nchannels = [\"operator_code\"]\n[GridPages]\npublic_url = \"http://pages.example\"\n");
            Assert.That(spelled.SelectNodes("/gridinfo/*[translate(name(), 'PASWORD', 'pasword')='password']").Count, Is.EqualTo(1));
        }

        [Test]
        public void WithAChannelAndNoPublicUrlThereIsNoPageToPointAtSoNothingIsPublished()
        {
            Assert.That(GridInfoOf("[PasswordReset]\nchannels = [\"operator_code\"]\n[GridInfo]\nlogin = \"http://login.example/\"\n").SelectSingleNode("/gridinfo/password"), Is.Null);
        }

        [Test]
        public void PublishingPasswordChangesNoOtherKey()
        {
            XmlDocument without = GridInfoOf("[GridPages]\npublic_url = \"http://pages.example:8009\"\n");
            XmlDocument with = GridInfoOf("[PasswordReset]\nchannels = [\"operator_code\"]\n[GridPages]\npublic_url = \"http://pages.example:8009\"\n");

            Assert.That(with.SelectNodes("/gridinfo/*").Cast<XmlNode>().Select(n => n.Name).Except(new[] { "password" }),
                Is.EquivalentTo(without.SelectNodes("/gridinfo/*").Cast<XmlNode>().Select(n => n.Name)));
            Assert.That(GridPagesUrls.ForGridInfo(Config("[PasswordReset]\nchannels = [\"operator_code\"]\n[GridPages]\npublic_url = \"http://pages.example:8009\"\n")).Added.Keys, Is.EquivalentTo(AllFive), "the five page keys are as they were");
        }

        // The resident's account page: account (ADR 0051, the note of 2026-12-15, brief 123 item C6)

        [Test]
        public void WithTheSignInPageOnAndAPublicUrlAccountIsTheAccountPage()
        {
            string toml = "[WebSession]\nenabled = true\nsign_in_page = true\n[GridPages]\npublic_url = \"https://grid.example/pages/\"\n";

            Assert.That(GridInfoOf(toml).SelectSingleNode("/gridinfo/account").InnerText, Is.EqualTo("https://grid.example/pages/account"));
            GridInfoService service = new GridInfoService(Config(toml));
            Assert.That(((System.Collections.Hashtable)service.XmlRpcGridInfoMethod(null, null).Value)["account"], Is.EqualTo("https://grid.example/pages/account"));
        }

        [TestCase("[WebSession]\nenabled = true\n")]
        [TestCase("[WebSession]\nsign_in_page = true\n")]
        [TestCase("[WebSession]\nenabled = true\nsign_in_page = false\n")]
        [TestCase("")]
        public void WithoutBothSwitchesTheKeyIsAbsentAsToday(string web)
        {
            Assert.That(GridInfoOf(web + "[GridPages]\npublic_url = \"http://pages.example\"\n").SelectSingleNode("/gridinfo/account"), Is.Null);
        }

        [Test]
        public void WithBothSwitchesAndNoPublicUrlThereIsNoPageToPointAtSoNothingIsPublished()
        {
            Assert.That(GridInfoOf("[WebSession]\nenabled = true\nsign_in_page = true\n[GridInfo]\nlogin = \"http://login.example/\"\n").SelectSingleNode("/gridinfo/account"), Is.Null);
        }

        [Test]
        public void AnExplicitGridInfoAccountWinsEvenWhenEmptyAndIsNamedInTheNote()
        {
            Assert.That(GridInfoOf("[GridInfo]\naccount = \"http://toolkit.example/me\"\n[WebSession]\nenabled = true\nsign_in_page = true\n[GridPages]\npublic_url = \"http://pages.example\"\n")
                .SelectSingleNode("/gridinfo/account").InnerText, Is.EqualTo("http://toolkit.example/me"));
            Assert.That(GridInfoOf("[GridInfo]\naccount = \"\"\n[WebSession]\nenabled = true\nsign_in_page = true\n[GridPages]\npublic_url = \"http://pages.example\"\n")
                .SelectSingleNode("/gridinfo/account").InnerText, Is.EqualTo(""));
            string address = GridPagesUrls.AccountPage(Config("[GridInfo]\naccount = \"x\"\n[WebSession]\nenabled = true\nsign_in_page = true\n[GridPages]\npublic_url = \"http://pages.example\"\n"), out string note);
            Assert.That(address, Is.Null);
            Assert.That(note, Does.Contain("[GridInfo] account"));
        }

        [Test]
        public void PublishingAccountChangesNoOtherKey()
        {
            XmlDocument without = GridInfoOf("[GridPages]\npublic_url = \"http://pages.example:8009\"\n");
            XmlDocument with = GridInfoOf("[WebSession]\nenabled = true\nsign_in_page = true\n[GridPages]\npublic_url = \"http://pages.example:8009\"\n");

            Assert.That(with.SelectNodes("/gridinfo/*").Cast<XmlNode>().Select(n => n.Name).Except(new[] { "account" }),
                Is.EquivalentTo(without.SelectNodes("/gridinfo/*").Cast<XmlNode>().Select(n => n.Name)));
        }

        // Where the terms dialog of a viewer is pointed (ADR 0051 decision 8.5): the page get_grid_info calls tos.

        [Test]
        public void TheTermsAddressIsThePublicUrlAndTermsAndTheOperatorsOwnTosKeyWins()
        {
            Assert.That(GridPagesUrls.TermsAddress(Config("[GridPages]\npublic_url = \"https://grid.example/pages/\"\n")), Is.EqualTo("https://grid.example/pages/terms"));
            Assert.That(GridPagesUrls.TermsAddress(Config("[GridInfo]\ntos = \"http://toolkit.example/tos\"\n[GridPages]\npublic_url = \"http://pages.example\"\n")), Is.EqualTo("http://toolkit.example/tos"));
            Assert.That(GridPagesUrls.TermsAddress(Config("[GridInfo]\nTOS = \"http://toolkit.example/tos\"\n")), Is.EqualTo("http://toolkit.example/tos"), "a key spelled with capitals is the operator's too");
        }

        [Test]
        public void WithNothingToPointAtTheTermsAddressIsNull()
        {
            Assert.That(GridPagesUrls.TermsAddress(Config("[Startup]\nphysical_prim = true\n")), Is.Null);
            Assert.That(GridPagesUrls.TermsAddress(Config("[GridInfo]\ntos = \"\"\n[GridPages]\npublic_url = \"http://pages.example\"\n")), Is.Null, "an explicit empty tos publishes no page: there is none to open");
            Assert.That(GridPagesUrls.TermsAddress(Config("[GridPages]\npublic_url = \"not a url\"\n")), Is.Null);
        }

        [Test]
        public void AnExplicitGridInfoRegisterWinsEvenWhenEmpty()
        {
            Assert.That(GridInfoOf("[GridInfo]\nregister = \"http://toolkit.example/register\"\n[SignUp]\nmodes = [\"open\"]\n[GridPages]\npublic_url = \"http://pages.example\"\n")
                .SelectSingleNode("/gridinfo/register").InnerText, Is.EqualTo("http://toolkit.example/register"));
            Assert.That(GridInfoOf("[GridInfo]\nregister = \"\"\n[SignUp]\nmodes = [\"open\"]\n[GridPages]\npublic_url = \"http://pages.example\"\n")
                .SelectSingleNode("/gridinfo/register").InnerText, Is.EqualTo(""));

            // A key spelled with a capital is published as written, and still counts as the operator's: no second, lower-case key is added beside it.
            XmlDocument spelled = GridInfoOf("[GridInfo]\nRegister = \"http://toolkit.example/r\"\n[SignUp]\nmodes = [\"open\"]\n[GridPages]\npublic_url = \"http://pages.example\"\n");
            Assert.That(spelled.SelectNodes("/gridinfo/*[translate(name(), 'REGISTER', 'register')='register']").Count, Is.EqualTo(1));
        }

        [Test]
        public void WithNoModesTheKeyIsAbsentAsToday()
        {
            Assert.That(GridInfoOf("[GridPages]\npublic_url = \"http://pages.example\"\n").SelectSingleNode("/gridinfo/register"), Is.Null);
            Assert.That(GridInfoOf("[SignUp]\nmodes = []\n[GridPages]\npublic_url = \"http://pages.example\"\n").SelectSingleNode("/gridinfo/register"), Is.Null);
        }

        [Test]
        public void WithModesAndNoPublicUrlThereIsNoPageToPointAtSoNothingIsPublished()
        {
            Assert.That(GridInfoOf("[SignUp]\nmodes = [\"open\"]\n[GridInfo]\nlogin = \"http://login.example/\"\n").SelectSingleNode("/gridinfo/register"), Is.Null);
        }

        [Test]
        public void TheModesInForceMayChangeWhileTheGridRunsAndRegisterFollowsThem()
        {
            IReadOnlyList<string> modes = new string[0];
            GridInfoService service = new GridInfoService(Config("[GridPages]\npublic_url = \"http://pages.example\"\n")) { SignUpModes = () => modes };

            Assert.That(service.RestGetGridInfoMethod(null, null, null, null, null), Does.Not.Contain("<register>"));

            modes = new[] { "open" };
            Assert.That(service.RestGetGridInfoMethod(null, null, null, null, null), Does.Contain("<register>http://pages.example/signup</register>"));
            Assert.That(((System.Collections.Hashtable)service.XmlRpcGridInfoMethod(null, null).Value)["register"], Is.EqualTo("http://pages.example/signup"));

            modes = new[] { "invite" };
            Assert.That(service.RestGetGridInfoMethod(null, null, null, null, null), Does.Contain("<register>http://pages.example/signup</register>"), "a grid that lets people in by invitation publishes the link too: the form is where the code is typed");

            modes = new string[0];
            Assert.That(service.RestGetGridInfoMethod(null, null, null, null, null), Does.Not.Contain("<register>"), "closing sign-up takes the link away");
        }

        [Test]
        public void TheFiveOtherKeysAreUnchangedWhenSignUpIsOn()
        {
            XmlDocument document = GridInfoOf("[SignUp]\nmodes = [\"open\"]\n[GridPages]\npublic_url = \"http://pages.example:8009\"\n");

            Assert.That(GridPagesUrls.ForGridInfo(Config("[SignUp]\nmodes = [\"open\"]\n[GridPages]\npublic_url = \"http://pages.example:8009\"\n")).Added.Keys, Is.EquivalentTo(AllFive));
            Assert.That(document.SelectSingleNode("/gridinfo/welcome").InnerText, Is.EqualTo("http://pages.example:8009/splash"));
            Assert.That(document.SelectSingleNode("/gridinfo/password"), Is.Null, "no channel, so no password page");
        }

        [Test]
        public void TheXmlRpcReplyCarriesTheSameKeys()
        {
            GridInfoService service = new GridInfoService(Config(
                "[GridInfo]\nlogin = \"http://login.example:8002/\"\n[GridPages]\npublic_url = \"http://pages.example:8009\"\n"));

            System.Collections.Hashtable data = (System.Collections.Hashtable)service.XmlRpcGridInfoMethod(null, null).Value;

            Assert.That(data["welcome"], Is.EqualTo("http://pages.example:8009/splash"));
            Assert.That(data["tos"], Is.EqualTo("http://pages.example:8009/terms"));
            Assert.That(data["gridstatus"], Is.EqualTo("http://pages.example:8009/status"));
        }
    }
}
