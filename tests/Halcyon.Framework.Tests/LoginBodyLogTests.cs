using System.IO;
using System.Text;
using Halcyon.Framework.Servers.HttpServer;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// L7 of the C5 security review: the debug dump of a request body (debug level 5 and above) must not write the credentials of a login into the file log. <c>login_to_simulator</c> is an unguarded handler and carries
    /// <c>passwd</c>, <c>token</c> (a code), <c>mfa_hash</c> (a 30 day pass) and <c>web_login_key</c>; the dump redacts those four whatever the body's shape (XML-RPC, JSON or a form), at both levels.
    /// </summary>
    [TestFixture]
    public sealed class LoginBodyLogTests
    {
        private const string XmlRpc = "<?xml version=\"1.0\"?><methodCall><methodName>login_to_simulator</methodName><params><param><value><struct>"
            + "<member><name>passwd</name><value><string>$1$PASSWORDSECRET</string></value></member>"
            + "<member><name>first</name><value><string>Ann</string></value></member>"
            + "<member><name>token</name><value><string>CODESECRET</string></value></member>"
            + "<member><name>mfa_hash</name><value><string>HASHSECRET</string></value></member>"
            + "<member><name>web_login_key</name><value>KEYSECRET</value></member>"
            + "<member><name>start</name><value><string>last</string></value></member>"
            + "</struct></value></param></params></methodCall>";

        private static string Dump(string body, int level)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            return BaseHttpServer.BodyDumpText(new MemoryStream(bytes), bytes.Length, false, level);
        }

        [TestCase(5)]
        [TestCase(6)]
        public void AnXmlRpcLoginBodyIsDumpedWithoutItsCredentials(int level)
        {
            string text = Dump(XmlRpc, level);

            Assert.That(text, Does.Not.Contain("PASSWORDSECRET").And.Not.Contain("CODESECRET").And.Not.Contain("HASHSECRET").And.Not.Contain("KEYSECRET"));
            if (level > 5)
                Assert.That(text, Does.Contain("passwd"), "the name of the field is still there: the dump shows what was sent, not what it said");
        }

        [Test]
        public void TheRestOfTheBodyIsStillDumpedAtTheFullLevel()
        {
            string text = Dump(XmlRpc, 6);

            Assert.That(text, Does.Contain("Ann").And.Contain("login_to_simulator").And.Contain("<string>last</string>"));
        }

        [Test]
        public void AValueThatStartsInsideTheSampleAndEndsBeyondItIsNotLeftHalfShown()
        {
            // At level 5 only the start of the body is dumped; a secret that begins inside that start must not appear cut off.
            string body = "<member><name>passwd</name><value><string>" + new string('S', 200) + "</string></value></member>";

            string text = Dump(body, 5);

            Assert.That(text, Does.Not.Contain("SSSSS"));
        }

        [Test]
        public void AJsonBodyAndAFormBodyAreRedactedToo()
        {
            string json = Dump("{\"name\":\"Ann\",\"password\":\"x\",\"passwd\":\"PASSWORDSECRET\",\"token\":\"CODESECRET\",\"mfa_hash\":\"HASHSECRET\",\"web_login_key\":\"KEYSECRET\"}", 6);
            string form = Dump("first=Ann&passwd=PASSWORDSECRET&token=CODESECRET&mfa_hash=HASHSECRET&web_login_key=KEYSECRET&start=last", 6);

            foreach (string text in new[] { json, form })
                Assert.That(text, Does.Not.Contain("PASSWORDSECRET").And.Not.Contain("CODESECRET").And.Not.Contain("HASHSECRET").And.Not.Contain("KEYSECRET"));
            Assert.That(form, Does.Contain("start=last").And.Contain("first=Ann"));
        }

        [Test]
        public void ABodyWithNoCredentialsIsUnchanged()
        {
            Assert.That(Dump("<a><b>plain</b></a>", 6), Is.EqualTo("<a><b>plain</b></a>..."));
        }
    }
}
