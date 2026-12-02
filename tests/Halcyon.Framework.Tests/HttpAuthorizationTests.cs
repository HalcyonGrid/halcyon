using System;
using System.Text.RegularExpressions;
using System.Collections;
using System.Collections.Specialized;
using System.IO;
using Halcyon.Simulator.Tests.Metrics;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Handoff brief 64 stage a, item 2: <c>Util.CheckHttpAuthorization</c> is the one gate of every interregion call, and it compared the header with <c>==</c> (a comparison that stops at the first
    /// differing character). It compares the UTF-8 bytes with <c>CryptographicOperations.FixedTimeEquals</c>, and a process with no key refuses everything.
    /// </summary>
    [TestFixture]
    public class HttpAuthorizationTests
    {
        private static NameValueCollection Headers(string name, string value)
        {
            NameValueCollection headers = new NameValueCollection();
            headers.Add(name, value);
            return headers;
        }

        private static Hashtable Table(string name, string value)
        {
            Hashtable headers = new Hashtable();
            headers[name] = value;
            return headers;
        }

        [Test]
        public void TheRightHeaderIsAcceptedInBothOverloads()
        {
            string header = Util.GenerateHttpAuthorization("a-real-grid-key");

            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Headers("Authorization", header)), Is.True);
            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Table("Authorization", header)), Is.True);
        }

        [Test]
        public void TheHeaderNameIsNotCaseSensitive()
        {
            string header = Util.GenerateHttpAuthorization("a-real-grid-key");

            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Headers("authorization", header)), Is.True);
            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Table("AUTHORIZATION", header)), Is.True);
        }

        [Test]
        public void AWrongKeyAMissingHeaderAndNoHeadersAtAllAreRefused()
        {
            string wrong = Util.GenerateHttpAuthorization("another-key");

            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Headers("Authorization", wrong)), Is.False);
            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Table("Authorization", wrong)), Is.False);
            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Headers("Content-Type", "text/xml")), Is.False);
            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", new Hashtable()), Is.False);
        }

        [Test]
        public void AHeaderOfAnotherLengthIsRefusedWithoutAnException()
        {
            string expected = Util.GenerateHttpAuthorization("a-real-grid-key");

            foreach (string given in new[] { "", "Basic", expected.Substring(0, expected.Length - 1), expected + "x", expected + expected, "Basic " + new string('A', 5000) })
            {
                Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Headers("Authorization", given)), Is.False, given.Length + " characters");
                Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Table("Authorization", given)), Is.False);
            }
        }

        [Test]
        public void AHeaderThatDiffersOnlyInTheLastOrTheFirstCharacterIsRefused()
        {
            string expected = Util.GenerateHttpAuthorization("a-real-grid-key");
            char last = expected[expected.Length - 1] == 'A' ? 'B' : 'A';
            string lastDiffers = expected.Substring(0, expected.Length - 1) + last;
            string firstDiffers = "basic" + expected.Substring(5);

            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Headers("Authorization", lastDiffers)), Is.False);
            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Headers("Authorization", firstDiffers)), Is.False);
        }

        [Test]
        public void ANonAsciiHeaderValueIsComparedAsUtf8AndRefused()
        {
            Assert.That(Util.CheckHttpAuthorization("a-real-grid-key", Headers("Authorization", "Basic éé☃")), Is.False);
        }

        [TestCase(null)]
        [TestCase("")]
        public void AProcessWithNoKeyAcceptsNothingNotEvenTheHeaderAnEmptyKeyWouldSend(string expectedKey)
        {
            // "Basic " + base64(":") is what a null or empty key makes; it must not be a way in.
            string header = "Basic " + Convert.ToBase64String(new[] { (byte)':' });

            Assert.That(Util.CheckHttpAuthorization(expectedKey, Headers("Authorization", header)), Is.False);
            Assert.That(Util.CheckHttpAuthorization(expectedKey, Table("Authorization", header)), Is.False);
        }

        [Test]
        public void TheGateComparesWithFixedTimeEquals()
        {
            // The comparison is by behaviour above; this holds the source to the method that makes it constant time, so a later edit cannot go back to ==.
            string source = File.ReadAllText(Path.Combine(MetricsCatalog.RepositoryRoot(), "src", "Halcyon.Framework", "Util.cs"));
            int start = source.IndexOf("public static bool CheckHttpAuthorization(", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThan(0));
            int second = source.IndexOf("CheckHttpAuthorization(string expectedSendKey, Hashtable", StringComparison.Ordinal);
            int end = source.IndexOf("Returns x/y min and max", second, StringComparison.Ordinal);
            string gate = source.Substring(start, end - start);

            Assert.That(gate, Does.Contain("FixedTimeEquals"));
            Assert.That(gate, Does.Not.Contain("== GenerateHttpAuthorization"));
        }

        [TestCase("a-real-grid-key", "a-real-grid-key", true)]
        [TestCase("a-real-grid-key", "a-real-grid-kez", false)]
        [TestCase("a-real-grid-key", "a-real-grid-ke", false)]
        [TestCase("a-real-grid-key", "a-real-grid-keyy", false)]
        [TestCase("a-real-grid-key", "", false)]
        [TestCase("", "", true)]
        [TestCase("k\u00e9y-\u2603", "k\u00e9y-\u2603", true)]
        [TestCase("k\u00e9y-\u2603", "key-\u2603", false)]
        public void TheFixedTimeStringCompareIsAnOrdinaryEquality(string a, string b, bool equal)
        {
            Assert.That(Util.FixedTimeEquals(a, b), Is.EqualTo(equal));
            Assert.That(Util.FixedTimeEquals(b, a), Is.EqualTo(equal));
        }

        [Test]
        public void TheFixedTimeStringCompareFailsClosedOnNull()
        {
            Assert.That(Util.FixedTimeEquals(null, null), Is.False);
            Assert.That(Util.FixedTimeEquals("a", null), Is.False);
            Assert.That(Util.FixedTimeEquals(null, "a"), Is.False);
        }

        [Test]
        public void TheGridServersKeyComparesUseTheFixedTimeHelperAndNeverEquals()
        {
            // Behaviour cannot tell == from a constant-time compare, so the source is held to the helper: the registration keys of a region (sim_recv_key and the stored pair) and the reservation key.
            foreach (string relative in new[] { "GridXmlRpcModule.cs", "GridDBService.cs" })
            {
                string source = File.ReadAllText(Path.Combine(MetricsCatalog.RepositoryRoot(), "src", "Halcyon.GridServer", "Modules", relative));

                Assert.That(Regex.IsMatch(source, @"(regionRecvKey|regionSendKey|gridRecvKey|SimSendKey|SimRecvKey|InnerText)\s*[!=]="), Is.False, relative + " compares a key with == or !=");
            }
        }
    }
}
