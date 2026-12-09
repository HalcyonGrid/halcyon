using System;
using System.Collections;
using System.Linq;
using Halcyon.Configuration;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>The grid pages' three new keys (ADR 0051 decision 1.3 and 7, brief 123 item C1 stage 1): where the account service is, the secret that opens it, and which proxies are believed about the caller.</summary>
    [TestFixture]
    public class GridPagesAccountServiceSettingsTests
    {
        private static GridPagesSettings Read(string toml, Hashtable environment = null)
        {
            IConfigSource source = TomlConfigSource.Parse("[GridPages]\n" + toml, "test");

            // The service's own token is a start-up problem when it is missing, so a settings test supplies one and looks only at the new keys.
            Hashtable all = new Hashtable { ["HALCYON__GRIDPAGES__TOKEN"] = "grid-pages-settings-test-token-01" };
            if (environment != null)
            {
                foreach (DictionaryEntry entry in environment)
                    all[entry.Key] = entry.Value;
            }
            source.Merge(new EnvironmentConfigSource(all));
            return GridPagesSettings.FromConfig(source);
        }

        [Test]
        public void TheDefaultsAreNoAccountServiceAndNoTrustedProxy()
        {
            GridPagesSettings settings = Read(String.Empty);

            Assert.That(settings.AccountServiceUrl, Is.Empty);
            Assert.That(settings.AccountServiceToken, Is.Empty);
            Assert.That(settings.TrustedProxies.Count, Is.EqualTo(0));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void TheAddressTheTokenAndTheProxiesAreRead()
        {
            GridPagesSettings settings = Read("account_service_url = \"http://user-server:8002/\"\ntrusted_proxies = [\"10.0.0.5\", \"10.1.0.0/16\"]\n",
                new Hashtable { ["HALCYON__GRIDPAGES__ACCOUNT_SERVICE_TOKEN"] = "the-account-service-token-0123456789" });

            Assert.That(settings.AccountServiceUrl, Is.EqualTo("http://user-server:8002"), "no trailing slash");
            Assert.That(settings.AccountServiceToken, Is.EqualTo("the-account-service-token-0123456789"));
            Assert.That(settings.TrustedProxies.Count, Is.EqualTo(2));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [TestCase("ftp://user-server")]
        [TestCase("user-server:8002")]
        [TestCase("http://user:pass@user-server:8002")]
        [TestCase("http://user-server:8002/?x=1")]
        [TestCase("http://user-server:8002/#x")]
        public void AnAddressThatIsNotAPlainHttpOrHttpsOneIsAProblemThatNamesTheKeyAndNeverQuotesIt(string url)
        {
            string[] problems = Read("account_service_url = \"" + url + "\"\n").Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("[GridPages] account_service_url"));
            Assert.That(problems[0], Does.Not.Contain("pass"));
        }

        [Test]
        public void ABadTrustedProxyIsAProblemThatNamesTheKey()
        {
            string[] problems = Read("trusted_proxies = [\"10.0.0.5\", \"not-an-address\"]\n").Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("[GridPages] trusted_proxies"));
        }

        [Test]
        public void TheTokenIsASecretOfTheFileOrTheEnvironmentOnly()
        {
            Assert.That(GridPagesService.Definition.SecretKeys, Does.Contain("account_service_token"));
        }

        [Test]
        public void TheTokenMayComeFromAFileAndBothAtOnceIsAProblem()
        {
            string file = System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, "pages-account-service-token-" + Guid.NewGuid().ToString("N"));
            System.IO.File.WriteAllText(file, "the-account-service-token-0123456789\n");
            try
            {
                Assert.That(Read("account_service_token_file = '" + file + "'\n").AccountServiceToken, Is.EqualTo("the-account-service-token-0123456789"));

                string[] both = Read("account_service_token_file = '" + file + "'\n", new Hashtable { ["HALCYON__GRIDPAGES__ACCOUNT_SERVICE_TOKEN"] = "another-token-0123456789" }).Problems().ToArray();
                Assert.That(both.Single(), Does.Contain("account_service_token"));
            }
            finally
            {
                System.IO.File.Delete(file);
            }
        }
    }

    /// <summary>The address a call is counted under is the browser's: from the peer, or from <c>X-Forwarded-For</c> only when the peer is a listed proxy (ADR 0051 decision 7).</summary>
    [TestFixture]
    public class ClientAddressTests
    {
        private static readonly System.Net.IPAddress Peer = System.Net.IPAddress.Parse("198.51.100.20");
        private static readonly System.Net.IPAddress Proxy = System.Net.IPAddress.Parse("10.0.0.5");

        [Test]
        public void WithNoTrustedProxiesTheAddressIsTheTcpPeerWhateverTheHeaderSays()
        {
            Assert.That(ClientAddress.Of(Peer, new[] { "203.0.113.9" }, Halcyon.Framework.TrustedProxies.None), Is.EqualTo("198.51.100.20"), "a client's own header is not believed");
        }

        [Test]
        public void AListedProxyIsBelievedAboutWhoCalled()
        {
            Halcyon.Framework.TrustedProxies proxies = Halcyon.Framework.TrustedProxies.Parse("10.0.0.0/24");

            Assert.That(ClientAddress.Of(Proxy, new[] { "203.0.113.9" }, proxies), Is.EqualTo("203.0.113.9"));
            Assert.That(ClientAddress.Of(Proxy, new[] { "1.2.3.4, 203.0.113.9" }, proxies), Is.EqualTo("203.0.113.9"), "the entry the proxy wrote, not the client's own leading one");
        }

        [Test]
        public void APeerThatIsNotListedForgesNothing()
        {
            Halcyon.Framework.TrustedProxies proxies = Halcyon.Framework.TrustedProxies.Parse("10.0.0.0/24");

            Assert.That(ClientAddress.Of(Peer, new[] { "203.0.113.9" }, proxies), Is.EqualTo("198.51.100.20"), "a direct call to the pages' port with a forged header");
        }

        [Test]
        public void AProxyThatNamedNoClientIsCountedUnderTheOneAddressNoPeerHas()
        {
            Halcyon.Framework.TrustedProxies proxies = Halcyon.Framework.TrustedProxies.Parse("10.0.0.0/24");

            Assert.That(ClientAddress.Of(Proxy, Array.Empty<string>(), proxies), Is.EqualTo("255.255.255.255"));
        }
    }
}
