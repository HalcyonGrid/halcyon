using NUnit.Framework;

namespace Halcyon.Scripting.Tests
{
    /// <summary>
    /// What a script's HTTP request says about itself, and how an incoming request tells the viewer's embedded browser (ADR 0039, brief 46
    /// stage B). LSL behaviour is a contract (AGENTS.md rule 6): the old default user agent is gone, <c>[Network] user_agent</c> still
    /// overrides the default, and <c>llSetContentType</c> is honoured only for the viewer's own browser.
    /// </summary>
    [TestFixture]
    public class HttpRequestIdentityTests
    {
        [Test]
        public void TheDefaultUserAgentNamesHalcyonAndItsVersion()
        {
            string agent = Halcyon.Scripting.LSLSystemAPI.DefaultHttpUserAgent();

            Assert.That(agent, Does.Match(@"^Halcyon LSL/\d+\.\d+\.\d+ \(Mozilla Compatible\)$"), "major.minor.patch: the fourth, date field of the old scheme is gone (brief 65 R1)");
            Assert.That(agent, Is.EqualTo("Halcyon LSL/" + Halcyon.VersionInfo.Version + " (Mozilla Compatible)"));
        }

        [Test]
        public void ANetworkUserAgentSettingStillOverridesTheDefault()
        {
            Halcyon.Configuration.ConfigSource config = new Halcyon.Configuration.ConfigSource();
            config.AddConfig("Network").Set("user_agent", "MyGrid/1.0");

            Assert.That(Halcyon.Scripting.LSLSystemAPI.HttpUserAgent(config), Is.EqualTo("MyGrid/1.0"));
            Assert.That(Halcyon.Scripting.LSLSystemAPI.HttpUserAgent(new Halcyon.Configuration.ConfigSource()),
                Is.EqualTo(Halcyon.Scripting.LSLSystemAPI.DefaultHttpUserAgent()));
        }

        /// <summary>
        /// Firestorm and the Cool VL Viewer both build the embedded browser's agent as <c>SecondLife/&lt;version&gt; (&lt;channel&gt;; &lt;skin&gt; skin)</c>
        /// (<c>LLViewerMedia::getCurrentUserAgent</c> in each one's source: Firestorm's master and the Cool VL Viewer 1.32.5.26 release).
        /// </summary>
        [TestCase("SecondLife/7.1.15 (Firestorm-Release; default skin)", true)]
        [TestCase("SecondLife/1.32.5.26 (Cool VL Viewer; default skin)", true)]
        [TestCase("secondlife/anything", true)]
        [TestCase("Mozilla/5.0 (X11; Linux x86_64) Chrome/120.0 Safari/537.36", false)]
        [TestCase("", false)]
        public void OnlyTheViewersOwnBrowserIsTheEmbeddedBrowser(string userAgent, bool expected)
        {
            Assert.That(Halcyon.Scripting.LSLSystemAPI.IsEmbeddedBrowser(userAgent), Is.EqualTo(expected));
        }

        /// <summary>The dead InWorldz viewer's agent is no longer special: it was the one arm that named the old product.</summary>
        [Test]
        public void TheDeadInWorldzViewersAgentIsNotTheEmbeddedBrowserAnyMore()
        {
            string deadViewersAgent = "InWorldz Viewer/1.0";

            Assert.That(Halcyon.Scripting.LSLSystemAPI.IsEmbeddedBrowser(deadViewersAgent), Is.False);
        }
    }
}
