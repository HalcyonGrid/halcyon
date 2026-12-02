using System;
using System.Collections;
using System.Text;
using System.Text.RegularExpressions;
using XmlRpcCore;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.XmlRpc
{
    /// <summary>
    /// Pins the XML-RPC text Halcyon puts on the wire. The messages between the simulator and
    /// the grid servers, and the viewer login reply, are read by servers and viewers that are
    /// not upgraded together with this process, so the library behind them may change but the
    /// bytes may not. If one of these fails, the wire format changed: stop and treat it as a
    /// protocol migration (AGENTS.md rule 5).
    /// </summary>
    [TestFixture]
    public class XmlRpcWireTests
    {
        private static readonly DateTime When = new DateTime(2024, 3, 9, 7, 5, 3, DateTimeKind.Utc);

        // Whitespace between elements is not significant to XML-RPC; text inside <string> and <base64> is.
        private static string Compact(string xml)
        {
            return Regex.Replace(xml, @">\s+<", "><").Trim();
        }

        private static Hashtable Nested()
        {
            Hashtable inner = new Hashtable();
            inner["name"] = "Test & <Resident>";
            ArrayList list = new ArrayList();
            list.Add(1);
            list.Add("two");
            list.Add(false);
            inner["list"] = list;
            return inner;
        }

        private static XmlRpcRequest AllTypesRequest()
        {
            Hashtable h = new Hashtable();
            h["s"] = "text";
            h["i"] = 42;
            h["neg"] = -7;
            h["b"] = true;
            h["d"] = 3.25d;
            h["t"] = When;
            h["bin"] = new byte[] { 0, 1, 2, 250, 255 };
            h["nested"] = Nested();

            ArrayList parms = new ArrayList();
            parms.Add(h);
            parms.Add("plain string");
            parms.Add(17);
            parms.Add(false);

            XmlRpcRequest request = new XmlRpcRequest("grid.test_method", parms);
            return request;
        }

        // Hashtable enumerates in an order that changes from run to run, so the exact-text tests give
        // every struct a single member; the round-trip tests below cover multi-member structs.
        private static Hashtable One(string key, object value)
        {
            Hashtable h = new Hashtable();
            h[key] = value;
            return h;
        }

        private static ArrayList ExactParams()
        {
            ArrayList list = new ArrayList();
            list.Add(1);
            list.Add("two");
            list.Add(false);

            ArrayList parms = new ArrayList();
            parms.Add(One("s", "text"));
            parms.Add(One("i", 42));
            parms.Add(One("neg", -7));
            parms.Add(One("b", true));
            parms.Add(One("d", 3.25d));
            parms.Add(One("t", When));
            parms.Add(One("bin", new byte[] { 0, 1, 2, 250, 255 }));
            parms.Add(One("name", "Test & <Resident>"));
            parms.Add(One("nested", One("list", list)));
            parms.Add("plain string");
            parms.Add(17);
            parms.Add(false);
            return parms;
        }

        [Test]
        public void RequestWithEveryValueTypeSerializesToTheExpectedXml()
        {
            string xml = Compact(XmlRpcWire.Serialize(new XmlRpcRequest("grid.test_method", ExactParams())));
            Assert.That(xml, Is.EqualTo(EXPECTED_REQUEST));
        }

        [Test]
        public void ResponseWithEveryValueTypeSerializesToTheExpectedXml()
        {
            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = ExactParams();
            string xml = Compact(XmlRpcWire.Serialize(response));
            Assert.That(xml, Is.EqualTo(EXPECTED_RESPONSE));
        }

        [Test]
        public void ResponseBytesAreUtf8AndDeclareUtf8()
        {
            // A viewer's expat refuses UTF-8 bytes declared utf-16.
            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = One("name", "caf\u00e9");
            byte[] bytes = XmlRpcWire.SerializeToUtf8(response);
            Assert.That(bytes[0], Is.EqualTo((byte)'<'), "no byte-order mark");
            string xml = Encoding.UTF8.GetString(bytes);
            Assert.That(xml, Does.StartWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>"));
            Assert.That(xml, Does.Contain("caf\u00e9"));
            Assert.That(((Hashtable)XmlRpcWire.DeserializeResponse(xml).Value)["name"], Is.EqualTo("caf\u00e9"));
        }

        [Test]
        public void FaultResponseSerializesToTheExpectedXml()
        {
            XmlRpcResponse response = new XmlRpcResponse();
            response.SetFault(-32603, "it broke & burned");
            string xml = Compact(XmlRpcWire.Serialize(response));
            Assert.That(xml, Is.AnyOf(
                FAULT_HEAD + FAULT_STRING + FAULT_CODE + FAULT_TAIL,
                FAULT_HEAD + FAULT_CODE + FAULT_STRING + FAULT_TAIL));
        }

        [Test]
        public void RequestRoundTripsEveryValueType()
        {
            string xml = XmlRpcWire.Serialize(AllTypesRequest());
            XmlRpcRequest back = XmlRpcWire.DeserializeRequest(xml);

            Assert.That(back.MethodName, Is.EqualTo("grid.test_method"));
            Assert.That(back.ParamsGeneric.Count, Is.EqualTo(4));
            Hashtable h = (Hashtable)back.ParamsGeneric[0];
            Assert.That(h["s"], Is.EqualTo("text"));
            Assert.That(h["i"], Is.EqualTo(42));
            Assert.That(h["neg"], Is.EqualTo(-7));
            Assert.That(h["b"], Is.EqualTo(true));
            Assert.That(h["d"], Is.EqualTo(3.25d));
            Assert.That(h["t"], Is.EqualTo(When));
            Assert.That((byte[])h["bin"], Is.EqualTo(new byte[] { 0, 1, 2, 250, 255 }));
            Hashtable nested = (Hashtable)h["nested"];
            Assert.That(nested["name"], Is.EqualTo("Test & <Resident>"));
            ArrayList list = (ArrayList)nested["list"];
            Assert.That(list.Count, Is.EqualTo(3));
            Assert.That(list[0], Is.EqualTo(1));
            Assert.That(list[1], Is.EqualTo("two"));
            Assert.That(list[2], Is.EqualTo(false));
            Assert.That(back.ParamsGeneric[1], Is.EqualTo("plain string"));
            Assert.That(back.ParamsGeneric[2], Is.EqualTo(17));
            Assert.That(back.ParamsGeneric[3], Is.EqualTo(false));
        }

        [Test]
        public void ResponseRoundTripsEveryValueType()
        {
            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = AllTypesRequest().ParamsGeneric[0];
            string xml = XmlRpcWire.Serialize(response);
            XmlRpcResponse back = XmlRpcWire.DeserializeResponse(xml);

            Assert.That(back.IsFault, Is.False);
            Hashtable h = (Hashtable)back.Value;
            Assert.That(h["s"], Is.EqualTo("text"));
            Assert.That(h["t"], Is.EqualTo(When));
            Assert.That((byte[])h["bin"], Is.EqualTo(new byte[] { 0, 1, 2, 250, 255 }));
            Assert.That(((Hashtable)h["nested"])["name"], Is.EqualTo("Test & <Resident>"));
        }

        [Test]
        public void ResponseKeepsNonAsciiCharactersAsTheyAre()
        {
            // The server side serializes to a string and the caller encodes it as UTF-8.
            XmlRpcResponse response = new XmlRpcResponse();
            response.Value = One("name", "caf\u00e9 \u2603 \U0001F600");
            string xml = Compact(XmlRpcWire.Serialize(response));
            Assert.That(xml, Does.Contain("<string>caf\u00e9 \u2603 \U0001F600</string>"));
            XmlRpcResponse back = XmlRpcWire.DeserializeResponse(xml);
            Assert.That(((Hashtable)back.Value)["name"], Is.EqualTo("caf\u00e9 \u2603 \U0001F600"));
        }

        [Test]
        public void RequestWithoutAMethodNameHasANullMethodName()
        {
            // BaseHttpServer answers a null name with a 404. XmlRpcCs gave null for a missing element and for
            // an empty one; XmlRpcCore gives "" for a missing one.
            XmlRpcRequest none = XmlRpcWire.DeserializeRequest(
                "<methodCall><params><param><value><i4>1</i4></value></param></params></methodCall>");
            Assert.That(none.MethodName, Is.Null);
            Assert.That(none.ParamsGeneric[0], Is.EqualTo(1));

            XmlRpcRequest empty = XmlRpcWire.DeserializeRequest(
                "<methodCall><methodName></methodName><params/></methodCall>");
            Assert.That(empty.MethodName, Is.Null);
        }

        [Test]
        public void MalformedXmlThrowsXmlException()
        {
            // BaseHttpServer and XmlRpcStreamHandler catch exactly this to answer a bad request.
            Assert.Throws<System.Xml.XmlException>(() => XmlRpcWire.DeserializeRequest("not xml"));
            Assert.Throws<System.Xml.XmlException>(() => XmlRpcWire.DeserializeRequest(
                "<methodCall><methodName>x</methodName><params><param><value><i4>1</i4></value></methodCall>"));
        }

        [Test]
        public void FaultRoundTrips()
        {
            XmlRpcResponse response = new XmlRpcResponse();
            response.SetFault(-32603, "it broke & burned");
            XmlRpcResponse back = XmlRpcWire.DeserializeResponse(XmlRpcWire.Serialize(response));

            Assert.That(back.IsFault, Is.True);
            Assert.That(back.FaultCode, Is.EqualTo(-32603));
            Assert.That(back.FaultString, Is.EqualTo("it broke & burned"));
        }

        [Test]
        public void ViewersRequestWithoutTypeTagsReadsAsString()
        {
            // The XML-RPC spec says a <value> with no type element is a string; viewers' login
            // requests rely on it.
            string xml = "<?xml version=\"1.0\"?><methodCall><methodName>login_to_simulator</methodName><params><param><value><struct>" +
                "<member><name>first</name><value>Test</value></member>" +
                "<member><name>last</name><value><string>Resident</string></value></member>" +
                "<member><name>n</name><value><i4>5</i4></value></member>" +
                "<member><name>m</name><value><int>6</int></value></member>" +
                "</struct></value></param></params></methodCall>";
            XmlRpcRequest request = XmlRpcWire.DeserializeRequest(xml);
            Hashtable h = (Hashtable)request.ParamsGeneric[0];
            Assert.That(request.MethodName, Is.EqualTo("login_to_simulator"));
            Assert.That(h["first"], Is.EqualTo("Test"));
            Assert.That(h["last"], Is.EqualTo("Resident"));
            Assert.That(h["n"], Is.EqualTo(5));
            Assert.That(h["m"], Is.EqualTo(6));
        }

        [Test]
        public void SendPostsTheRequestAsTextXmlAndReadsTheResponse()
        {
            int port;
            using (System.Net.Sockets.TcpListener probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }

            string httpMethod = null, contentType = null, body = null, path = null;
            byte[] rawBody = null;
            using (System.Net.HttpListener listener = new System.Net.HttpListener())
            {
                listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                listener.Start();
                System.Threading.Tasks.Task server = System.Threading.Tasks.Task.Run(() =>
                {
                    System.Net.HttpListenerContext ctx = listener.GetContext();
                    httpMethod = ctx.Request.HttpMethod;
                    contentType = ctx.Request.ContentType;
                    path = ctx.Request.RawUrl;
                    using (System.IO.MemoryStream copy = new System.IO.MemoryStream())
                    {
                        ctx.Request.InputStream.CopyTo(copy);
                        rawBody = copy.ToArray();
                    }
                    body = Encoding.UTF8.GetString(rawBody);
                    XmlRpcResponse reply = new XmlRpcResponse();
                    reply.Value = One("ok", "yes");
                    byte[] bytes = Encoding.UTF8.GetBytes(XmlRpcWire.Serialize(reply));
                    ctx.Response.ContentType = "text/xml";
                    ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    ctx.Response.Close();
                });

                ArrayList sendParams = ExactParams();
                sendParams.Add("caf\u00e9 \u2603 \U0001F600");
                XmlRpcRequest request = new XmlRpcRequest("grid.test_method", sendParams);
                XmlRpcResponse response = request.Send("http://127.0.0.1:" + port + "/rpc", 10000);
                Assert.That(server.Wait(10000), Is.True);
                listener.Stop();

                Assert.That(response.IsFault, Is.False);
                Assert.That(((Hashtable)response.Value)["ok"], Is.EqualTo("yes"));
            }

            Assert.That(httpMethod, Is.EqualTo("POST"));
            Assert.That(path, Is.EqualTo("/rpc"));
            Assert.That(contentType, Does.StartWith("text/xml"));
            // The request is UTF-8 bytes (no byte-order mark) and says so: a character outside ASCII arrives as itself,
            // not as a literal '?' (XmlRpcCs sent every such UTF-16 code unit as '?').
            string expected = EXPECTED_REQUEST
                .Replace("</params>", "<param><value><string>caf\u00e9 \u2603 \U0001F600</string></value></param></params>");
            Assert.That(Compact(body), Is.EqualTo(expected));
            Assert.That(rawBody[0], Is.EqualTo((byte)'<'), "no byte-order mark");
        }

        // ---- the exact text, as produced by XmlRpcCs 2.1.1.2 (XmlRpcCore) ----


        private const string EXPECTED_REQUEST =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><methodCall><methodName>grid.test_method</methodName><params>"
            + "<param><value><struct>"
            + "<member><name>s</name><value><string>text</string></value></member></struct></value></param>"
            + "<param><value><struct>"
            + "<member><name>i</name><value><i4>42</i4></value></member></struct></value></param>"
            + "<param><value><struct>"
            + "<member><name>neg</name><value><i4>-7</i4></value></member></struct></value></param>"
            + "<param><value><struct>"
            + "<member><name>b</name><value><boolean>1</boolean></value></member></struct></value></param>"
            + "<param><value><struct>"
            + "<member><name>d</name><value><double>3.25</double></value></member></struct></value></param>"
            + "<param><value><struct>"
            + "<member><name>t</name><value><dateTime.iso8601>20240309T07:05:03</dateTime.iso8601></value></member></struct></value></param>"
            + "<param><value><struct>"
            + "<member><name>bin</name><value><base64>AAEC+v8=</base64></value></member></struct></value></param>"
            + "<param><value><struct>"
            + "<member><name>name</name><value><string>Test &amp; &lt;Resident&gt;</string></value></member></struct></value></param>"
            + "<param><value><struct>"
            + "<member><name>nested</name><value><struct>"
            + "<member><name>list</name><value><array><data><value><i4>1</i4></value><value><string>two</string></value><value><boolean>0</boolean></value></data></array></value></member></struct></value></member></struct></value></param>"
            + "<param><value><string>plain string</string></value></param>"
            + "<param><value><i4>17</i4></value></param>"
            + "<param><value><boolean>0</boolean></value></param></params></methodCall>";
        private const string EXPECTED_RESPONSE =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><methodResponse><params>"
            + "<param><value><array><data><value><struct>"
            + "<member><name>s</name><value><string>text</string></value></member></struct></value><value><struct>"
            + "<member><name>i</name><value><i4>42</i4></value></member></struct></value><value><struct>"
            + "<member><name>neg</name><value><i4>-7</i4></value></member></struct></value><value><struct>"
            + "<member><name>b</name><value><boolean>1</boolean></value></member></struct></value><value><struct>"
            + "<member><name>d</name><value><double>3.25</double></value></member></struct></value><value><struct>"
            + "<member><name>t</name><value><dateTime.iso8601>20240309T07:05:03</dateTime.iso8601></value></member></struct></value><value><struct>"
            + "<member><name>bin</name><value><base64>AAEC+v8=</base64></value></member></struct></value><value><struct>"
            + "<member><name>name</name><value><string>Test &amp; &lt;Resident&gt;</string></value></member></struct></value><value><struct>"
            + "<member><name>nested</name><value><struct>"
            + "<member><name>list</name><value><array><data><value><i4>1</i4></value><value><string>two</string></value><value><boolean>0</boolean></value></data></array></value></member></struct></value></member></struct></value><value><string>plain string</string></value><value><i4>17</i4></value><value><boolean>0</boolean></value></data></array></value></param></params></methodResponse>";
        // A fault is a struct of two members; their order is not significant and Hashtable gives no fixed one.
        private const string FAULT_HEAD =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><methodResponse><fault><value><struct>";
        private const string FAULT_STRING =
            "<member><name>faultString</name><value><string>it broke &amp; burned</string></value></member>";
        private const string FAULT_CODE =
            "<member><name>faultCode</name><value><i4>-32603</i4></value></member>";
        private const string FAULT_TAIL = "</struct></value></fault></methodResponse>";
    }
}
