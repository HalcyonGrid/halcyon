using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Halcyon.Framework;
using NUnit.Framework;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// What the reader does with a DTD, an external entity and an entity expansion (handoff brief 123 D1 part 3, step 2). A document type declaration is refused outright, so no
    /// entity is ever defined, expanded or fetched: no file is read and no address is called. Recorded on XmlRpcCore 3.2 (the readers' <c>DtdProcessing.Prohibit</c> and no resolver);
    /// the library 4.0 must be at least as strict, and the same failure reaches the HTTP servers (they catch <see cref="System.Xml.XmlException"/>).
    /// </summary>
    [TestFixture]
    public class EntityGoldenTests
    {
        private PeerServer m_peer;

        [SetUp]
        public void SetUp()
        {
            Golden.UseTheProcessCulture();
            m_peer = new PeerServer(Encoding.UTF8.GetBytes("<!ENTITY x \"fetched\">"));
        }

        [TearDown]
        public void TearDown()
        {
            m_peer.Dispose();
        }

        private static string Envelope(string doctype, string text)
        {
            return "<?xml version=\"1.0\"?>" + doctype + "<methodCall><methodName>m.n</methodName><params><param><value><string>" + text + "</string></value></param></params></methodCall>";
        }

        private IEnumerable<KeyValuePair<string, string>> Inputs()
        {
            string passwd = "<!DOCTYPE methodCall [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]>";
            yield return new KeyValuePair<string, string>("external-file-entity", Envelope(passwd, "&xxe;"));
            yield return new KeyValuePair<string, string>("external-file-entity-declared-not-used", Envelope(passwd, "plain"));
            yield return new KeyValuePair<string, string>("external-http-entity", Envelope("<!DOCTYPE methodCall [<!ENTITY xxe SYSTEM \"" + m_peer.BaseUrl + "/entity\">]>", "&xxe;"));
            yield return new KeyValuePair<string, string>("external-dtd-subset", Envelope("<!DOCTYPE methodCall SYSTEM \"" + m_peer.BaseUrl + "/evil.dtd\">", "text"));
            yield return new KeyValuePair<string, string>("external-dtd-subset-public", Envelope("<!DOCTYPE methodCall PUBLIC \"-//X//EN\" \"" + m_peer.BaseUrl + "/evil.dtd\">", "text"));
            yield return new KeyValuePair<string, string>("parameter-entity", Envelope("<!DOCTYPE methodCall [<!ENTITY % p SYSTEM \"" + m_peer.BaseUrl + "/p.dtd\"> %p;]>", "text"));
            yield return new KeyValuePair<string, string>("internal-entity", Envelope("<!DOCTYPE methodCall [<!ENTITY a \"hello\">]>", "&a;"));
            yield return new KeyValuePair<string, string>("internal-entity-declared-not-used", Envelope("<!DOCTYPE methodCall [<!ENTITY a \"hello\">]>", "plain"));
            yield return new KeyValuePair<string, string>("empty-doctype", Envelope("<!DOCTYPE methodCall>", "plain"));
            yield return new KeyValuePair<string, string>("doctype-with-attlist", Envelope("<!DOCTYPE methodCall [<!ATTLIST methodCall x CDATA \"y\">]>", "plain"));
            yield return new KeyValuePair<string, string>("billion-laughs", Envelope(
                "<!DOCTYPE methodCall [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\"><!ENTITY c \"&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;\">"
                + "<!ENTITY d \"&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;\"><!ENTITY e \"&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;\"><!ENTITY f \"&e;&e;&e;&e;&e;&e;&e;&e;&e;&e;\">"
                + "<!ENTITY g \"&f;&f;&f;&f;&f;&f;&f;&f;&f;&f;\"><!ENTITY h \"&g;&g;&g;&g;&g;&g;&g;&g;&g;&g;\"><!ENTITY i \"&h;&h;&h;&h;&h;&h;&h;&h;&h;&h;\">]>", "&i;"));
            yield return new KeyValuePair<string, string>("quadratic-blowup", Envelope("<!DOCTYPE methodCall [<!ENTITY a \"" + new string('a', 50000) + "\">]>", string.Concat(System.Linq.Enumerable.Repeat("&a;", 5000))));
            yield return new KeyValuePair<string, string>("recursive-entity", Envelope("<!DOCTYPE methodCall [<!ENTITY a \"&b;\"><!ENTITY b \"&a;\">]>", "&a;"));
            yield return new KeyValuePair<string, string>("doctype-after-root", "<methodCall><methodName>m.n</methodName></methodCall><!DOCTYPE methodCall>");
            yield return new KeyValuePair<string, string>("doctype-inside-string", Envelope("", "<!DOCTYPE x>"));
            yield return new KeyValuePair<string, string>("xinclude", "<methodCall xmlns:xi=\"http://www.w3.org/2001/XInclude\"><methodName>m.n</methodName><params><param><value><xi:include href=\"" + m_peer.BaseUrl + "/inc\" parse=\"text\"/></value></param></params></methodCall>");
            yield return new KeyValuePair<string, string>("schema-location", "<methodCall xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:schemaLocation=\"urn:x " + m_peer.BaseUrl + "/schema.xsd\"><methodName>m.n</methodName></methodCall>");
            yield return new KeyValuePair<string, string>("stylesheet-pi", "<?xml-stylesheet type=\"text/xsl\" href=\"" + m_peer.BaseUrl + "/style.xsl\"?><methodCall><methodName>m.n</methodName></methodCall>");
            yield return new KeyValuePair<string, string>("predefined-entities-only", Envelope("", "&lt;&amp;&gt;&quot;&apos;"));
        }

        [Test]
        public void ADocumentTypeDeclarationIsRefusedAndNothingIsFetched()
        {
            StringBuilder requests = new StringBuilder();
            StringBuilder responses = new StringBuilder();
            foreach (var input in Inputs())
            {
                requests.Append("=== ").Append(input.Key).Append('\n').Append(ParseGoldenTests.Request(input.Value));
                // A response is read from the same readers; the same document, as an answer.
                responses.Append("=== ").Append(input.Key).Append('\n').Append(ParseGoldenTests.Response(input.Value.Replace("methodCall", "methodResponse")));
            }

            Assert.That(m_peer.Calls, Is.Empty, "a reader must never call an address named in a document");
            string all = requests.ToString() + responses.ToString();
            Assert.That(all, Does.Not.Contain("root:"), "a reader must never read a file named in a document");
            Assert.That(all, Does.Not.Contain("hellohello"));
            Assert.That(all, Does.Not.Contain("fetched"));

            Golden.CheckText("parse/entities-request.txt", requests.ToString());
            Golden.CheckText("parse/entities-response.txt", responses.ToString());
        }

        [Test]
        public void EveryDocumentWithADocumentTypeDeclarationIsRefusedWithAnXmlException()
        {
            foreach (var input in Inputs())
            {
                // A declaration after the closing tag of the root is never reached: a request reader stops there (nothing is resolved either way, the recorded text says what each reader makes of it).
                if (input.Key == "doctype-after-root" || !input.Value.Contains("<!DOCTYPE methodCall"))
                {
                    continue;
                }

                Assert.Throws<System.Xml.XmlException>(() => XmlRpcWire.DeserializeRequest(input.Value), input.Key + " as a request");
                Assert.Throws<System.Xml.XmlException>(() => XmlRpcWire.DeserializeResponse(input.Value.Replace("methodCall", "methodResponse")), input.Key + " as a response");
                Assert.Throws<System.Xml.XmlException>(() => XmlRpcWire.DeserializeResponse(new StringReader(input.Value.Replace("methodCall", "methodResponse"))), input.Key + " as a response, from a reader");
            }
        }
    }
}
