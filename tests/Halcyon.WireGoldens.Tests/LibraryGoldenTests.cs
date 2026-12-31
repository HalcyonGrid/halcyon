using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Halcyon.Framework;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// Every value type and shape through every serializing entry point Halcyon has, byte for byte (Golden/library/). Recorded on XmlRpcCore 3.2 before the upgrade to 4.0 and unchanged
    /// since: a failure here means the wire changed. A case the writer cannot write is recorded as the exception it throws.
    /// </summary>
    [TestFixture]
    public class LibraryGoldenTests
    {
        private static readonly Dictionary<string, Func<object>> Cases = ValueCases.All().ToDictionary(c => c.Key, c => c.Value);

        public static IEnumerable<TestCaseData> CaseNames()
        {
            return Cases.Keys.Select(name => new TestCaseData(name).SetName("Value_" + name));
        }

        [SetUp]
        public void SetUp()
        {
            Golden.UseTheProcessCulture();
        }

        private static byte[] Outcome(Func<byte[]> produce)
        {
            try
            {
                return produce();
            }
            catch (Exception e)
            {
                return Encoding.UTF8.GetBytes("EXCEPTION " + e.GetType().FullName + "\n");
            }
        }

        private static string Suffix(byte[] bytes)
        {
            return bytes.Length > 10 && Encoding.UTF8.GetString(bytes, 0, 10) == "EXCEPTION " ? ".error.txt" : ".xml";
        }

        private static void Check(string name, string form, byte[] bytes)
        {
            Golden.CheckBytes("library/" + name + "." + form + Suffix(bytes), bytes);
        }

        [TestCaseSource(nameof(CaseNames))]
        public void ARequestParameterIsWrittenAsRecorded(string name)
        {
            // The text form (XmlRpcWire.Serialize): indented four spaces, declared utf-8.
            byte[] text = Outcome(() => Encoding.UTF8.GetBytes(XmlRpcWire.Serialize(LibraryShim.Request("test.method", Cases[name](), "after"))));
            Check(name, "request-text", text);
        }

        [TestCaseSource(nameof(CaseNames))]
        public void AResponseValueIsWrittenAsRecorded(string name)
        {
            // The bytes a server sends (XmlRpcWire.SerializeToUtf8): no byte-order mark, declared utf-8.
            byte[] sent = Outcome(() => XmlRpcWire.SerializeToUtf8(LibraryShim.Ok(Cases[name]())));
            Check(name, "response-bytes", sent);

            byte[] text = Outcome(() => Encoding.UTF8.GetBytes(XmlRpcWire.Serialize(LibraryShim.Ok(Cases[name]()))));
            Check(name, "response-text", text);
        }

        [Test]
        public void TheBytesAClientSendsAreWrittenAsRecorded()
        {
            // XmlRpcWire.Send: unindented, UTF-8 without a byte-order mark, declared utf-8, Content-Type text/xml.
            using (PeerServer peer = new PeerServer(XmlRpcWire.SerializeToUtf8(LibraryShim.Ok(ValueCases.Struct("ok", "yes")))))
            {
                foreach (string name in Cases.Keys)
                {
                    int before = peer.Calls.Count;
                    byte[] sent = Outcome(() =>
                    {
                        LibraryShim.Request("test.method", Cases[name](), "after").Send(peer.BaseUrl + "/rpc", 10000);
                        Assert.That(peer.Calls.Count, Is.EqualTo(before + 1), name);
                        Assert.That(peer.Calls[before].ContentType, Does.StartWith("text/xml"));
                        Assert.That(peer.Calls[before].Method, Is.EqualTo("POST"));
                        return peer.Calls[before].Body;
                    });
                    Check(name, "request-sent", sent);
                }
            }
        }

        [Test]
        public void AFaultIsWrittenAsRecorded()
        {
            var faults = new Dictionary<string, XmlRpcResponse>
            {
                { "simple", LibraryShim.Fault(-32603, "Internal server error") },
                { "unicode-and-escapes", LibraryShim.Fault(-1, "it broke & burned: <caf\u00e9> \u2603 \U0001F600") },
                { "zero", LibraryShim.Fault(0, "zero") },
                { "int-min", LibraryShim.Fault(int.MinValue, "min") },
                { "empty-text", LibraryShim.Fault(5, "") },
                { "null-text", LibraryShim.Fault(5, null) },
                { "method-not-found", LibraryShim.Fault(XmlRpcErrorCodes.SERVER_ERROR_METHOD, XmlRpcErrorCodes.SERVER_ERROR_METHOD_MSG) },
                { "invalid-params", LibraryShim.Fault(XmlRpcErrorCodes.SERVER_ERROR_PARAMS, XmlRpcErrorCodes.SERVER_ERROR_PARAMS_MSG) },
                { "script-timeout", LibraryShim.Fault(-1, "Script timeout") },
                { "invalid-channel", LibraryShim.Fault(-1, "Invalid channel") },
            };
            foreach (var fault in faults)
            {
                // A fault is a struct of two members; the order Hashtable-built faults give them is not fixed, so the bytes are compared with the members in name order.
                byte[] sent = Outcome(() => Encoding.UTF8.GetBytes(Golden.SortMembers(Encoding.UTF8.GetString(XmlRpcWire.SerializeToUtf8(fault.Value)))));
                Check("fault-" + fault.Key, "response-bytes", sent);
            }
        }

        [Test]
        public void ARequestWithNoParametersAndOtherEnvelopesAreWrittenAsRecorded()
        {
            Check("envelope-no-params", "request-text", Encoding.UTF8.GetBytes(XmlRpcWire.Serialize(LibraryShim.Request("test.none"))));
            Check("envelope-unicode-method-name", "request-text", Encoding.UTF8.GetBytes(XmlRpcWire.Serialize(LibraryShim.Request("t\u00e9st.m&thod", 1))));
            Check("envelope-empty-method-name", "request-text", Outcome(() => Encoding.UTF8.GetBytes(XmlRpcWire.Serialize(LibraryShim.Request("", 1)))));
            Check("envelope-null-method-name", "request-text", Outcome(() => Encoding.UTF8.GetBytes(XmlRpcWire.Serialize(LibraryShim.Request(null, 1)))));
            Check("envelope-null-response-value", "response-bytes", XmlRpcWire.SerializeToUtf8(new XmlRpcResponse()));
            Check("envelope-null-parameter", "request-text", Encoding.UTF8.GetBytes(XmlRpcWire.Serialize(LibraryShim.Request("test.null", new object[] { null }))));
        }

        [Test]
        public void ANumberIsWrittenInTheProcessCultureAsRecorded()
        {
            // Halcyon sets en-US for every process and request thread, so that is what the wire holds; the record below says what a process under another culture would send.
            CultureInfo before = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                byte[] sent = XmlRpcWire.SerializeToUtf8(LibraryShim.Ok(ValueCases.Array(3.25d, -1234567.5d, ValueCases.When, 17)));
                Golden.CheckBytes("library/culture-de-DE.response-bytes.xml", sent);
            }
            finally
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = before;
            }
        }
    }
}
