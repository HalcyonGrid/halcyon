using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// What Halcyon makes of the bytes it reads (Golden/parse/): the .NET type of every value a handler will cast, for the messages the writers produce (the library goldens read back)
    /// and for the odd input a viewer, another grid or an attacker can send, with the exception a malformed one throws (the HTTP servers catch exactly that to answer a bad request).
    /// </summary>
    [TestFixture]
    public class ParseGoldenTests
    {
        [SetUp]
        public void SetUp()
        {
            Golden.UseTheProcessCulture();
        }

        public static string Describe(Func<string> read)
        {
            try
            {
                return read();
            }
            catch (System.Xml.XmlException)
            {
                // The HTTP servers catch exactly this to answer a bad request with a 404.
                return "REJECTED as bad XML (an XmlException)\n";
            }
            catch (Exception)
            {
                // Any other failure takes the path of an unexpected one; which exception it is does not matter (XmlRpcCore 4 wraps them all).
                return "REJECTED (not an XmlException)\n";
            }
        }

        public static string Request(string xml)
        {
            return Describe(() =>
            {
                XmlRpcRequest request = XmlRpcWire.DeserializeRequest(xml);
                StringBuilder text = new StringBuilder();
                text.Append("method: ").Append(request.MethodName == null ? "null" : "\"" + request.MethodName + "\"").Append('\n');
                IList parameters = LibraryShim.Params(request);
                text.Append("params: ").Append(parameters.Count).Append('\n');
                foreach (object parameter in parameters)
                {
                    text.Append(Dump.Of(parameter));
                }
                return text.ToString();
            });
        }

        public static string Response(string xml)
        {
            return Describe(() =>
            {
                XmlRpcResponse response = XmlRpcWire.DeserializeResponse(xml);
                StringBuilder text = new StringBuilder();
                text.Append("fault: ").Append(response.IsFault).Append('\n');
                if (response.IsFault)
                {
                    // The code and text are read for the log; a fault that is not a struct of an int faultCode and a string faultString threw when they were asked for (XmlRpcCore 3)
                    // and gives 0 and null now (XmlRpcCore 4), so only a well-formed fault is asked.
                    IDictionary<string, object> fault = response.Value as IDictionary<string, object>;
                    bool wellFormed = fault != null && fault.TryGetValue("faultCode", out object code) && code is int && fault.TryGetValue("faultString", out object message) && message is string;
                    if (wellFormed)
                    {
                        text.Append("faultCode: ").Append(response.FaultCode).Append('\n');
                        text.Append("faultString: ").Append(response.FaultString == null ? "null" : "\"" + response.FaultString + "\"").Append('\n');
                    }
                    else
                    {
                        text.Append("fault is not a struct of an int faultCode and a string faultString\n");
                    }
                }
                text.Append(Dump.Of(response.Value));
                return text.ToString();
            });
        }

        internal static string Call(string valueXml)
        {
            return "<?xml version=\"1.0\"?><methodCall><methodName>m.n</methodName><params><param><value>" + valueXml + "</value></param></params></methodCall>";
        }

        internal static string Answer(string valueXml)
        {
            return "<?xml version=\"1.0\"?><methodResponse><params><param><value>" + valueXml + "</value></param></params></methodResponse>";
        }

        private static string Member(string name, string valueXml)
        {
            return "<member><name>" + name + "</name><value>" + valueXml + "</value></member>";
        }

        internal static string Nest(int depth)
        {
            StringBuilder xml = new StringBuilder();
            for (int i = 0; i < depth; i++)
            {
                xml.Append("<array><data><value>");
            }
            xml.Append("<i4>1</i4>");
            for (int i = 0; i < depth; i++)
            {
                xml.Append("</value></data></array>");
            }
            return xml.ToString();
        }

        internal static string Wide(int count)
        {
            StringBuilder xml = new StringBuilder("<array><data>");
            for (int i = 0; i < count; i++)
            {
                xml.Append("<value><i4>").Append(i).Append("</i4></value>");
            }
            return xml.Append("</data></array>").ToString();
        }

        /// <summary>Every request and response the writers produce, read back: the round trip of the library goldens.</summary>
        [Test]
        public void TheLibraryGoldensReadBackAsRecorded()
        {
            string directory = Path.Combine(AppContext.BaseDirectory, "Golden", "library");
            StringBuilder requests = new StringBuilder();
            StringBuilder responses = new StringBuilder();
            foreach (string file in Directory.GetFiles(directory, "*.request-sent.xml").Where(f => !IsKnownReadDifference(f)).OrderBy(f => f, StringComparer.Ordinal))
            {
                requests.Append("=== ").Append(Path.GetFileName(file)).Append('\n').Append(Request(File.ReadAllText(file, new UTF8Encoding(false))));
            }
            foreach (string file in Directory.GetFiles(directory, "*.response-bytes.xml").Where(f => !IsKnownReadDifference(f)).OrderBy(f => f, StringComparer.Ordinal))
            {
                responses.Append("=== ").Append(Path.GetFileName(file)).Append('\n').Append(Response(File.ReadAllText(file, new UTF8Encoding(false))));
            }
            Golden.CheckText("parse/library-requests.txt", requests.ToString());
            Golden.CheckText("parse/library-responses.txt", responses.ToString());
        }

        /// <summary>
        /// Inputs XmlRpcCore 3 mis-read, so no behaviour of it is recorded: an empty struct or array inside an array lost the whole array (the value came back as an empty struct), and a struct with
        /// two members of one name, or with an empty name after another member, was refused. The writers produce the first in <c>array-of-structs</c> and the second in <c>struct-names-need-escaping</c>.
        /// </summary>
        private static bool IsKnownReadDifference(string file)
        {
            string name = Path.GetFileName(file);
            return name.StartsWith("array-of-structs.", StringComparison.Ordinal) || name.StartsWith("struct-names-need-escaping.", StringComparison.Ordinal);
        }

        private static IEnumerable<KeyValuePair<string, string>> ValueInputs()
        {
            // untyped and empty values
            yield return Pair("untyped-text", "plain text");
            yield return Pair("untyped-empty", "");
            yield return Pair("untyped-whitespace", "   ");
            yield return Pair("untyped-with-newlines", "\n  text  \n");
            yield return Pair("string-empty-element", "<string/>");
            yield return Pair("string-empty-pair", "<string></string>");
            yield return Pair("string-whitespace-kept", "<string>  a  b  </string>");
            yield return Pair("string-entities", "<string>&amp;&lt;&gt;&quot;&apos;&#65;&#x1F600;</string>");
            yield return Pair("string-cdata", "<string><![CDATA[<raw> & text]]></string>");
            yield return Pair("string-comment-inside", "<string>a<!-- c -->b</string>");
            yield return Pair("string-processing-instruction", "<string>a<?pi x?>b</string>");
            yield return Pair("string-unicode", "<string>caf\u00e9 \u2603 \U0001F600</string>");
            yield return Pair("string-crlf", "<string>a\r\nb\rc\nd</string>");
            yield return Pair("string-two-strings", "<string>a</string><string>b</string>");
            yield return Pair("string-text-around-tag", "before<string>a</string>after");
            yield return Pair("value-nil", "<nil/>");
            yield return Pair("value-unknown-type-i8", "<i8>5</i8>");
            yield return Pair("value-unknown-type-long", "<long>5</long>");
            yield return Pair("value-unknown-type-float", "<float>1.5</float>");
            yield return Pair("value-unknown-element", "<foo>bar</foo>");

            // numbers
            yield return Pair("i4", "<i4>5</i4>");
            yield return Pair("int", "<int>6</int>");
            yield return Pair("i4-negative", "<i4>-12</i4>");
            yield return Pair("i4-plus", "<i4>+12</i4>");
            yield return Pair("i4-padded", "<i4> 7 </i4>");
            yield return Pair("i4-empty", "<i4></i4>");
            yield return Pair("i4-empty-element", "<i4/>");
            yield return Pair("i4-text", "<i4>abc</i4>");
            yield return Pair("i4-fraction", "<i4>1.5</i4>");
            yield return Pair("i4-overflow", "<i4>2147483648</i4>");
            yield return Pair("i4-max", "<i4>2147483647</i4>");
            yield return Pair("i4-min", "<i4>-2147483648</i4>");
            yield return Pair("i4-leading-zeros", "<i4>007</i4>");
            yield return Pair("i4-hex", "<i4>0x10</i4>");
            yield return Pair("double", "<double>3.25</double>");
            yield return Pair("double-exponent", "<double>1e3</double>");
            yield return Pair("double-negative", "<double>-0.5</double>");
            yield return Pair("double-integer-text", "<double>12</double>");
            yield return Pair("double-comma", "<double>3,25</double>");
            yield return Pair("double-text", "<double>abc</double>");
            yield return Pair("double-empty", "<double></double>");
            yield return Pair("double-nan", "<double>NaN</double>");
            yield return Pair("double-infinity", "<double>Infinity</double>");
            yield return Pair("double-padded", "<double> 2.5 </double>");
            yield return Pair("boolean-1", "<boolean>1</boolean>");
            yield return Pair("boolean-0", "<boolean>0</boolean>");
            yield return Pair("boolean-true", "<boolean>true</boolean>");
            yield return Pair("boolean-2", "<boolean>2</boolean>");
            yield return Pair("boolean-padded", "<boolean> 1 </boolean>");
            yield return Pair("boolean-empty", "<boolean></boolean>");
            yield return Pair("boolean-text", "<boolean>yes</boolean>");

            // dates
            yield return Pair("date", "<dateTime.iso8601>20240309T07:05:03</dateTime.iso8601>");
            yield return Pair("date-dashes", "<dateTime.iso8601>2024-03-09T07:05:03</dateTime.iso8601>");
            yield return Pair("date-zone", "<dateTime.iso8601>20240309T07:05:03Z</dateTime.iso8601>");
            yield return Pair("date-no-colons", "<dateTime.iso8601>20240309T070503</dateTime.iso8601>");
            yield return Pair("date-padded", "<dateTime.iso8601> 20240309T07:05:03 </dateTime.iso8601>");
            yield return Pair("date-empty", "<dateTime.iso8601></dateTime.iso8601>");
            yield return Pair("date-text", "<dateTime.iso8601>yesterday</dateTime.iso8601>");
            yield return Pair("date-milliseconds", "<dateTime.iso8601>20240309T07:05:03.123</dateTime.iso8601>");
            yield return Pair("date-invalid-day", "<dateTime.iso8601>20240230T07:05:03</dateTime.iso8601>");

            // base64
            yield return Pair("base64", "<base64>AAEC+v8=</base64>");
            yield return Pair("base64-empty", "<base64></base64>");
            yield return Pair("base64-empty-element", "<base64/>");
            yield return Pair("base64-whitespace", "<base64>AAEC\n+v8=\n</base64>");
            yield return Pair("base64-no-padding", "<base64>AAEC+v8</base64>");
            yield return Pair("base64-invalid", "<base64>***</base64>");
            yield return Pair("base64-url-alphabet", "<base64>AAEC-v8=</base64>");

            // arrays
            yield return Pair("array-empty-data", "<array><data/></array>");
            yield return Pair("array-empty-data-pair", "<array><data></data></array>");
            yield return Pair("array-empty-element", "<array/>");
            yield return Pair("array-no-data", "<array></array>");
            yield return Pair("array-values", "<array><data><value><i4>1</i4></value><value><string>two</string></value><value>three</value><value/></data></array>");
            yield return Pair("array-nested", "<array><data><value><array><data><value><i4>1</i4></value></data></array></value><value><array><data/></array></value></data></array>");
            yield return Pair("array-value-without-wrapper", "<array><data><i4>1</i4></data></array>");

            // structs
            yield return Pair("struct-empty-element", "<struct/>");
            yield return Pair("struct-empty-pair", "<struct></struct>");
            yield return Pair("struct-members", "<struct>" + Member("s", "<string>x</string>") + Member("i", "<i4>5</i4>") + Member("u", "untyped") + "</struct>");
            yield return Pair("struct-empty-name", "<struct>" + Member("", "<i4>1</i4>") + "</struct>");
            yield return Pair("struct-name-with-spaces", "<struct>" + Member(" padded ", "<i4>1</i4>") + "</struct>");
            yield return Pair("struct-name-unicode", "<struct>" + Member("caf\u00e9", "<i4>1</i4>") + "</struct>");
            yield return Pair("struct-name-entities", "<struct>" + Member("a&amp;b", "<i4>1</i4>") + "</struct>");
            yield return Pair("struct-member-without-name", "<struct><member><value><i4>1</i4></value></member></struct>");
            yield return Pair("struct-member-without-value", "<struct><member><name>a</name></member></struct>");
            yield return Pair("struct-member-empty-value", "<struct><member><name>a</name><value/></member></struct>");
            yield return Pair("struct-value-before-name", "<struct><member><value><i4>1</i4></value><name>a</name></member></struct>");
            yield return Pair("struct-nested", "<struct>" + Member("o", "<struct>" + Member("i", "<array><data><value><i4>1</i4></value></data></array>") + "</struct>") + "</struct>");
            yield return Pair("struct-extra-member-element", "<struct><member><name>a</name><value><i4>1</i4></value><extra>x</extra></member></struct>");

            // size and shape limits
            // Nesting of 100, 200, 1000 and 3000 arrays was read by XmlRpcCore 3 (recorded there, and removed from the goldens when XmlRpcCore 4 came: it refuses a document more than
            // 128 elements deep, a hardening of its own that no message Halcyon or a viewer sends comes near). KnownDifferencesTests pins the new limit.
            yield return Pair("wide-1000", Wide(1000));
            yield return Pair("string-2-million-characters", "<string>" + new string('x', 2000000) + "</string>");
        }

        private static KeyValuePair<string, string> Pair(string name, string value)
        {
            return new KeyValuePair<string, string>(name, value);
        }

        [Test]
        public void ValuesInARequestAreReadAsRecorded()
        {
            StringBuilder text = new StringBuilder();
            foreach (var input in ValueInputs())
            {
                text.Append("=== ").Append(input.Key).Append('\n').Append(Request(Call(input.Value)));
            }
            Golden.CheckText("parse/edge-values-request.txt", text.ToString());
        }

        [Test]
        public void ValuesInAResponseAreReadAsRecorded()
        {
            StringBuilder text = new StringBuilder();
            foreach (var input in ValueInputs())
            {
                text.Append("=== ").Append(input.Key).Append('\n').Append(Response(Answer(input.Value)));
            }
            Golden.CheckText("parse/edge-values-response.txt", text.ToString());
        }

        private static IEnumerable<KeyValuePair<string, string>> DocumentInputs()
        {
            const string Param = "<params><param><value><i4>1</i4></value></param></params>";
            yield return Pair("not-xml", "not xml");
            yield return Pair("empty", "");
            yield return Pair("whitespace", "  \n ");
            yield return Pair("declaration-only", "<?xml version=\"1.0\"?>");
            yield return Pair("truncated", "<methodCall><methodName>x</methodName><params><param><value><i4>1</i4></value></methodCall>");
            yield return Pair("truncated-in-tag", "<methodCall><methodName>x</meth");
            yield return Pair("unclosed-root", "<methodCall><methodName>x</methodName>" + Param);
            yield return Pair("trailing-content", "<methodCall><methodName>x</methodName>" + Param + "</methodCall><extra/>");
            yield return Pair("trailing-text", "<methodCall><methodName>x</methodName>" + Param + "</methodCall>trailing");
            yield return Pair("no-method-name", "<methodCall>" + Param + "</methodCall>");
            yield return Pair("empty-method-name", "<methodCall><methodName></methodName>" + Param + "</methodCall>");
            yield return Pair("empty-method-name-element", "<methodCall><methodName/>" + Param + "</methodCall>");
            yield return Pair("method-name-padded", "<methodCall><methodName> a.b </methodName>" + Param + "</methodCall>");
            yield return Pair("method-name-unicode", "<methodCall><methodName>caf\u00e9.m</methodName>" + Param + "</methodCall>");
            yield return Pair("method-name-after-params", "<methodCall>" + Param + "<methodName>late</methodName></methodCall>");
            yield return Pair("no-params-element", "<methodCall><methodName>x</methodName></methodCall>");
            yield return Pair("empty-params", "<methodCall><methodName>x</methodName><params/></methodCall>");
            yield return Pair("empty-param", "<methodCall><methodName>x</methodName><params><param/></params></methodCall>");
            yield return Pair("two-params", "<methodCall><methodName>x</methodName><params><param><value><i4>1</i4></value></param><param><value>two</value></param></params></methodCall>");
            yield return Pair("param-without-value", "<methodCall><methodName>x</methodName><params><param><i4>1</i4></param></params></methodCall>");
            yield return Pair("two-methodcalls", "<methodCall><methodName>x</methodName>" + Param + "</methodCall><methodCall><methodName>y</methodName>" + Param + "</methodCall>");
            yield return Pair("response-given-to-request-reader", "<methodResponse>" + Param + "</methodResponse>");
            yield return Pair("request-given-to-response-reader", "<methodCall><methodName>x</methodName>" + Param + "</methodCall>");
            yield return Pair("wrong-root", "<html><body>hi</body></html>");
            yield return Pair("namespaced", "<m:methodCall xmlns:m=\"urn:x\"><m:methodName>x</m:methodName></m:methodCall>");
            yield return Pair("default-namespace", "<methodCall xmlns=\"urn:x\"><methodName>x</methodName>" + Param + "</methodCall>");
            yield return Pair("uppercase-tags", "<METHODCALL><METHODNAME>x</METHODNAME></METHODCALL>");
            yield return Pair("comments-and-whitespace", "<?xml version=\"1.0\"?>\n<!-- c -->\n<methodCall>\n <!-- c --><methodName>x</methodName>\n <params>\n  <param>\n   <value>\n    <i4>1</i4>\n   </value>\n  </param>\n </params>\n</methodCall>\n");
            yield return Pair("bom-first", "\ufeff<methodCall><methodName>x</methodName>" + Param + "</methodCall>");
            yield return Pair("declared-utf-16", "<?xml version=\"1.0\" encoding=\"utf-16\"?><methodCall><methodName>x</methodName>" + Param + "</methodCall>");
            yield return Pair("declared-iso-8859-1", "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><methodCall><methodName>x</methodName>" + Param + "</methodCall>");
            yield return Pair("declared-unknown-encoding", "<?xml version=\"1.0\" encoding=\"nonsense\"?><methodCall><methodName>x</methodName>" + Param + "</methodCall>");
            yield return Pair("declared-xml-1-1", "<?xml version=\"1.1\"?><methodCall><methodName>x</methodName>" + Param + "</methodCall>");
            yield return Pair("control-character-in-text", "<methodCall><methodName>x</methodName><params><param><value><string>a\u0001b</string></value></param></params></methodCall>");
            yield return Pair("character-reference-to-control", "<methodCall><methodName>x</methodName><params><param><value><string>a&#1;b</string></value></param></params></methodCall>");
            yield return Pair("undefined-entity", "<methodCall><methodName>x</methodName><params><param><value><string>a&nope;b</string></value></param></params></methodCall>");
            yield return Pair("unescaped-ampersand", "<methodCall><methodName>x</methodName><params><param><value><string>a & b</string></value></param></params></methodCall>");
            yield return Pair("lone-surrogate-reference", "<methodCall><methodName>x</methodName><params><param><value><string>&#xD800;</string></value></param></params></methodCall>");
            yield return Pair("attributes-ignored", "<methodCall a=\"b\"><methodName c=\"d\">x</methodName><params><param><value e=\"f\"><i4 g=\"h\">1</i4></value></param></params></methodCall>");
        }

        [Test]
        public void DocumentsAreReadAsRecordedByTheRequestReader()
        {
            StringBuilder text = new StringBuilder();
            foreach (var input in DocumentInputs())
            {
                text.Append("=== ").Append(input.Key).Append('\n').Append(Request(input.Value));
            }
            Golden.CheckText("parse/edge-documents-request.txt", text.ToString());
        }

        [Test]
        public void DocumentsAreReadAsRecordedByTheResponseReader()
        {
            StringBuilder text = new StringBuilder();
            foreach (var input in DocumentInputs())
            {
                text.Append("=== ").Append(input.Key).Append('\n').Append(Response(input.Value));
            }
            Golden.CheckText("parse/edge-documents-response.txt", text.ToString());
        }

        [Test]
        public void ResponsesAreReadAsRecorded()
        {
            string fault = "<methodResponse><fault><value><struct>" + Member("faultCode", "<i4>-32603</i4>") + Member("faultString", "<string>it broke &amp; burned</string>") + "</struct></value></fault></methodResponse>";
            var inputs = new List<KeyValuePair<string, string>>
            {
                Pair("fault", fault),
                Pair("fault-members-reversed", "<methodResponse><fault><value><struct>" + Member("faultString", "<string>s</string>") + Member("faultCode", "<i4>7</i4>") + "</struct></value></fault></methodResponse>"),
                Pair("fault-code-as-string", "<methodResponse><fault><value><struct>" + Member("faultCode", "<string>7</string>") + Member("faultString", "<string>s</string>") + "</struct></value></fault></methodResponse>"),
                Pair("fault-code-int-tag", "<methodResponse><fault><value><struct>" + Member("faultCode", "<int>7</int>") + Member("faultString", "<string>s</string>") + "</struct></value></fault></methodResponse>"),
                Pair("fault-without-code", "<methodResponse><fault><value><struct>" + Member("faultString", "<string>s</string>") + "</struct></value></fault></methodResponse>"),
                Pair("fault-without-string", "<methodResponse><fault><value><struct>" + Member("faultCode", "<i4>7</i4>") + "</struct></value></fault></methodResponse>"),
                Pair("fault-code-untyped", "<methodResponse><fault><value><struct>" + Member("faultCode", "7") + Member("faultString", "s") + "</struct></value></fault></methodResponse>"),
                Pair("fault-not-a-struct", "<methodResponse><fault><value><string>boom</string></value></fault></methodResponse>"),
                Pair("fault-empty-struct", "<methodResponse><fault><value><struct/></value></fault></methodResponse>"),
                Pair("fault-with-extra-members", "<methodResponse><fault><value><struct>" + Member("faultCode", "<i4>1</i4>") + Member("faultString", "<string>s</string>") + Member("extra", "<i4>2</i4>") + "</struct></value></fault></methodResponse>"),
                Pair("fault-unicode", "<methodResponse><fault><value><struct>" + Member("faultCode", "<i4>1</i4>") + Member("faultString", "<string>caf\u00e9 \u2603</string>") + "</struct></value></fault></methodResponse>"),
                Pair("empty-response", "<methodResponse/>"),
                Pair("empty-params", "<methodResponse><params/></methodResponse>"),
                Pair("empty-param", "<methodResponse><params><param/></params></methodResponse>"),
                Pair("two-params", "<methodResponse><params><param><value><i4>1</i4></value></param><param><value><i4>2</i4></value></param></params></methodResponse>"),
                Pair("struct-answer", "<methodResponse><params><param><value><struct>" + Member("ok", "<string>yes</string>") + "</struct></value></param></params></methodResponse>"),
            };
            StringBuilder text = new StringBuilder();
            foreach (var input in inputs)
            {
                text.Append("=== ").Append(input.Key).Append('\n').Append(Response(input.Value));
            }
            Golden.CheckText("parse/edge-responses.txt", text.ToString());

            // The text reader overload (XmlRpcWire.Send reads the HTTP answer through it).
            string viaReader = Describe(() =>
            {
                XmlRpcResponse response = XmlRpcWire.DeserializeResponse(new StringReader(fault));
                return "fault: " + response.IsFault + "\n" + Dump.Of(response.Value);
            });
            Golden.CheckText("parse/response-through-a-text-reader.txt", viaReader);
        }
    }
}
