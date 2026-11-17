using System;
using System.IO;
using System.Net;
using NUnit.Framework;

namespace OpenSim.Framework.Tests
{
    /// <summary>
    /// What "trusted" means for the 31 trust-guarded user server handlers (brief 35 stage 2): the list and its text prefix matching are
    /// unchanged, and the one new rule is that the unknown address (a trusted proxy that sent no usable <c>X-Forwarded-For</c>) is never trusted.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class TrustManagerTests
    {
        private string _dir;
        private string _previous;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "trustmgr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _previous = Environment.GetEnvironmentVariable("HALCYON_CONFIG_DIR");
            Environment.SetEnvironmentVariable("HALCYON_CONFIG_DIR", _dir);
        }

        [TearDown]
        public void TearDown()
        {
            Environment.SetEnvironmentVariable("HALCYON_CONFIG_DIR", _previous);
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private TrustManager WithList(params string[] lines)
        {
            File.WriteAllLines(Path.Combine(_dir, "trustednetworks.txt"), lines);
            return new TrustManager();
        }

        private static IPEndPoint At(string address)
        {
            return new IPEndPoint(IPAddress.Parse(address), 0);
        }

        [Test]
        public void TheDefaultsAreTheSameAsBefore()
        {
            TrustManager trust = new TrustManager();

            Assert.That(trust.IsTrustedPeer(At("127.0.0.1")), Is.True);
            Assert.That(trust.IsTrustedPeer(At("192.168.4.4")), Is.True);
            Assert.That(trust.IsTrustedPeer(At("10.0.0.7")), Is.True);
            Assert.That(trust.IsTrustedPeer(At("203.0.113.9")), Is.False);
        }

        [Test]
        public void ThePrefixMatchingIsAsItWas_TenDotZeroDotAlsoMatchesTenDotZeroDotOneHundred()
        {
            TrustManager trust = new TrustManager();

            Assert.That(trust.IsTrustedPeer(At("10.0.100.1")), Is.True, "documented: the list is text prefixes, not ranges");
        }

        [Test]
        public void TheUnknownAddressIsNeverTrusted_NotByTheDefaultsNotByAPrefixNotByTheWildcard()
        {
            IPEndPoint unknown = new IPEndPoint(ForwardedAddress.Unknown, 0);

            Assert.That(new TrustManager().IsTrustedPeer(unknown), Is.False, "defaults");
            Assert.That(WithList("255.").IsTrustedPeer(unknown), Is.False, "a prefix that would match its text");
            Assert.That(WithList("*").IsTrustedPeer(unknown), Is.False, "the wildcard trusts every address, and the unknown one is none");
            Assert.That(WithList("*").IsTrustedPeer(At("203.0.113.9")), Is.True, "the wildcard still trusts a real one");
        }

        [Test]
        public void ACommentLineIsNotATrustedPrefixAndABlankLineTrustsNobody()
        {
            // Review F5: a line starting with '#' is a comment; a blank line is ignored (and warned of once), never a prefix that every address starts with.
            TrustManager trust = WithList("# the regions", "", "   ", "10.0.0.", "#192.168.");

            Assert.That(trust.IsTrustedPeer(At("10.0.0.7")), Is.True);
            Assert.That(trust.IsTrustedPeer(At("192.168.1.1")), Is.False, "a commented line trusts nothing");
            Assert.That(trust.IsTrustedPeer(At("203.0.113.9")), Is.False, "a blank line trusts nobody");
            Assert.That(trust.IsTrustedPeer("#"), Is.False);
        }

        [Test]
        public void PrefixesAreMatchedOrdinally_NotByCulture()
        {
            // Culture-sensitive comparison ignores zero-width and other ignorable characters: a prefix with one in it must not match the address without.
            TrustManager trust = WithList("10.0.0.\u200B");

            Assert.That(trust.IsTrustedPeer("10.0.0.7"), Is.False);
            Assert.That(trust.IsTrustedPeer("10.0.0.\u200B7"), Is.True);
        }

        [Test]
        public void TheStringFormOfTheUnknownAddressIsNotTrustedEither()
        {
            Assert.That(WithList("*").IsTrustedPeer(ForwardedAddress.Unknown.ToString()), Is.False);
            Assert.That(WithList("255.").IsTrustedPeer(ForwardedAddress.Unknown.ToString()), Is.False);
        }
    }
}
