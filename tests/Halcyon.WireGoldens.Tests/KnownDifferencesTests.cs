using System;
using System.Collections;
using System.Xml;
using Halcyon.Framework;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// What XmlRpcCore 4 reads differently from XmlRpcCore 3, none of it on any message Halcyon or a viewer sends, kept out of the goldens (which were recorded on 3) and pinned here so
    /// that a later library cannot change them unnoticed. Each is also in Golden/README.md.
    /// </summary>
    [TestFixture]
    public class KnownDifferencesTests
    {
        [Test]
        public void ADocumentMoreThan128ElementsDeepIsRefusedAndOneBelowThatIsRead()
        {
            // XmlRpcCore 3 read 3000 nested arrays (12000 elements deep); 4 refuses a document deeper than XmlRpcOptions.MaxDepth, 128 elements.
            XmlRpcRequest ok = XmlRpcWire.DeserializeRequest(ParseGoldenTests.Call(ParseGoldenTests.Nest(30)));
            ArrayList level = (ArrayList)ok.Params[0];
            int depth = 1;
            while (level[0] is ArrayList inner)
            {
                level = inner;
                depth++;
            }
            Assert.That(depth, Is.EqualTo(30));
            Assert.That(level[0], Is.EqualTo(1));

            Exception refused = Assert.Catch(() => XmlRpcWire.DeserializeRequest(ParseGoldenTests.Call(ParseGoldenTests.Nest(100))));
            Assert.That(refused, Is.InstanceOf<XmlRpcException>(), "the HTTP servers do not catch this one: the request is not answered with a 404, as it would be for bad XML");
        }

        [Test]
        public void AFaultThatIsNotAStructOfAnIntCodeAndAStringTextHasNoCodeAndNoText()
        {
            // XmlRpcCore 3 threw when the code or the text of such a fault was asked for; 4 gives 0 and null.
            XmlRpcResponse response = XmlRpcWire.DeserializeResponse("<?xml version=\"1.0\"?><methodResponse><fault><value><string>x</string></value></fault></methodResponse>");
            Assert.That(response.IsFault, Is.True);
            Assert.That(response.FaultCode, Is.EqualTo(0));
            Assert.That(response.FaultString, Is.Null);
        }

        [Test]
        public void AStructWithTwoMembersOfOneNameKeepsTheLast()
        {
            // XmlRpcCore 3 refused it (and a struct with an empty name after another member); 4 keeps the last of two members of one name. ParseGoldenTests leaves the inputs out.
            XmlRpcRequest request = XmlRpcWire.DeserializeRequest(ParseGoldenTests.Call("<struct><member><name>a</name><value><i4>1</i4></value></member><member><name>a</name><value><i4>2</i4></value></member></struct>"));
            Assert.That(((Hashtable)request.Params[0])["a"], Is.EqualTo(2));
        }

        [Test]
        public void ADocumentOverTenMillionCharactersIsRefused()
        {
            // XmlRpcCore 3 read up to 50 million characters (its reader's own limit is 10 million, but 3 does not enforce it); 4 refuses more than XmlRpcOptions.MaxCharactersInDocument (10 MiB of
            // characters). A message that long is not a grid-internal one: the character limit could only refuse a message of fewer than 100000 nodes averaging over about 100 characters a node.
            string big = ParseGoldenTests.Call("<string>" + new string('x', 11 * 1024 * 1024) + "</string>");
            Assert.That(() => XmlRpcWire.DeserializeRequest(big), Throws.InstanceOf<XmlException>().Or.InstanceOf<XmlRpcException>());
        }

        [Test]
        public void ADocumentOverOneHundredThousandNodesIsRead()
        {
            // XmlRpcCore 3 refused any document of more than 100000 XML nodes (its reader's MaxNodeCount, the one of its three reader limits it enforced) with an XmlException ("too many nodes"),
            // so the 60000-value array below, about 300000 nodes though under 1 MiB, was an EXCEPTION System.Xml.XmlException in the read golden recorded on 3 (the input "wide-60000",
            // removed from parse/edge-values-*.txt by commit 08552838; see its diff). 4 has no node limit: the document is read, and only the 10 MiB character limit bounds it.
            string document = ParseGoldenTests.Call(ParseGoldenTests.Wide(60000));
            Assert.That(document.Length, Is.LessThan(10 * 1024 * 1024));
            XmlRpcRequest request = XmlRpcWire.DeserializeRequest(document);
            ArrayList items = (ArrayList)request.Params[0];
            Assert.That(items.Count, Is.EqualTo(60000));
            Assert.That(items[59999], Is.EqualTo(59999));
        }
    }
}
