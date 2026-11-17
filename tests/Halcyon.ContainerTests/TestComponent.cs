using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// A stand-in for a push service (XEP-0357) that is an XMPP component (XEP-0114): it connects to the test server's component listener for its own domain, does the handshake, and keeps
    /// every stanza the server sends it, answering an <c>iq set</c> with a result so the server sees a working service. Written on the base class library like <see cref="TestPhone"/>. A test class, not a product.
    /// </summary>
    internal sealed class TestComponent : IDisposable
    {
        private const string Streams = "http://etherx.jabber.org/streams";
        private const string Accept = "jabber:component:accept";

        private readonly TcpClient m_tcp = new TcpClient();
        private readonly NetworkStream m_net;
        private readonly XmlReader m_reader;

        public TestComponent(string host, int port, string domain, string secret)
        {
            m_tcp.Connect(host, port);
            m_net = m_tcp.GetStream();
            m_net.ReadTimeout = 10000;
            Write("<stream:stream xmlns='" + Accept + "' xmlns:stream='" + Streams + "' to='" + domain + "'>");
            m_reader = XmlReader.Create(m_net, new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit, CloseInput = false });
            string id = null;
            while (m_reader.Read())
            {
                if (m_reader.NodeType == XmlNodeType.Element)
                {
                    id = m_reader.GetAttribute("id");
                    break;
                }
            }

            if (String.IsNullOrEmpty(id))
                throw new InvalidOperationException("the server sent no stream id");

            // The digest is lower-case hex of SHA-1 over the stream id and the secret (docs/in-world-messaging.md section 12.1).
            Write("<handshake>" + Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(id + secret))).ToLowerInvariant() + "</handshake>");
            XElement answer = ReadStanza();
            if (answer == null || answer.Name.LocalName != "handshake")
                throw new InvalidOperationException("the handshake was refused: " + answer);
        }

        /// <summary>Everything the server sent, in order, as the component read it.</summary>
        public List<XElement> Received { get; } = new List<XElement>();

        private void Write(string xml)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(xml);
            m_net.Write(bytes, 0, bytes.Length);
            m_net.Flush();
        }

        private XElement ReadStanza()
        {
            while (m_reader.Read())
            {
                if (m_reader.NodeType != XmlNodeType.Element || m_reader.Depth != 1)
                    continue;
                using (XmlReader subtree = m_reader.ReadSubtree())
                    return XElement.Load(subtree);
            }

            return null;
        }

        /// <summary>
        /// Reads for up to <paramref name="within"/> and returns the first stanza that matches (an <c>iq set</c> is answered with a result as it arrives); null when none came. A read that
        /// times out leaves the XML reader unusable, so a component waits once: a test that expects nothing uses this last.
        /// </summary>
        public XElement WaitFor(Func<XElement, bool> match, TimeSpan within)
        {
            DateTime deadline = DateTime.UtcNow + within;
            while (DateTime.UtcNow < deadline)
            {
                XElement stanza;
                try
                {
                    m_net.ReadTimeout = Math.Max(100, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
                    stanza = ReadStanza();
                }
                catch (IOException)
                {
                    return null;
                }

                if (stanza == null)
                    return null;
                Received.Add(stanza);
                if (stanza.Name.LocalName == "iq" && (string)stanza.Attribute("type") == "set")
                    Write("<iq type='result' id='" + (string)stanza.Attribute("id") + "' to='" + (string)stanza.Attribute("from") + "' from='" + (string)stanza.Attribute("to") + "'/>");
                if (match(stanza))
                    return stanza;
            }

            return null;
        }

        public void Dispose()
        {
            m_tcp.Dispose();
        }
    }
}
