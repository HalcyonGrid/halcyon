using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// A scripted phone: the smallest XMPP client the bridge's container test needs, written on the base class library (no package), with no TLS (the test grid's listener
    /// allows PLAIN on loopback and says so). It opens a stream, redeems an invite the way a phone does without being a phone (the two iq stanzas of
    /// docs/in-world-messaging.md section 12.1: <c>preauth</c> and then a plain XEP-0077 registration), logs in with SASL PLAIN, binds a resource, sends chat messages and reads
    /// what arrives. Reads time out, so a test that expects something fails in seconds and a test that expects nothing waits a bounded time. A test class, not a product.
    /// </summary>
    internal sealed class TestPhone : IDisposable
    {
        private const string Streams = "http://etherx.jabber.org/streams";
        private const string Client = "jabber:client";

        private readonly string m_host;
        private readonly int m_port;
        private readonly string m_domain;
        private TcpClient m_tcp;
        private NetworkStream m_net;
        private XmlReader m_reader;

        public TestPhone(string host, int port, string domain)
        {
            m_host = host;
            m_port = port;
            m_domain = domain;
        }

        /// <summary>Stanzas read while waiting for another one, in the order they came.</summary>
        public List<XElement> Unclaimed { get; } = new List<XElement>();

        private void Connect()
        {
            Dispose();
            m_tcp = new TcpClient();
            m_tcp.Connect(m_host, m_port);
            m_net = m_tcp.GetStream();
            m_net.ReadTimeout = 10000;
            m_net.WriteTimeout = 10000;
        }

        /// <summary>Opens (or restarts) the stream and reads the server's header and features.</summary>
        private XElement OpenStream()
        {
            Write("<stream:stream xmlns='" + Client + "' xmlns:stream='" + Streams + "' to='" + m_domain + "' version='1.0'>");
            m_reader = XmlReader.Create(m_net, new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Fragment, DtdProcessing = DtdProcessing.Prohibit, CloseInput = false });
            while (m_reader.Read())
            {
                if (m_reader.NodeType == XmlNodeType.Element)
                    break;
            }
            return ReadStanza();
        }

        private void Write(string xml)
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(xml);
            m_net.Write(bytes, 0, bytes.Length);
            m_net.Flush();
        }

        /// <summary>The next stanza, or null when the stream ended. Throws <see cref="IOException"/> when nothing comes within the read timeout.</summary>
        public XElement ReadStanza()
        {
            while (m_reader.Read())
            {
                if (m_reader.NodeType == XmlNodeType.EndElement && m_reader.Depth == 0)
                    return null;
                if (m_reader.NodeType != XmlNodeType.Element || m_reader.Depth != 1)
                    continue;
                using (XmlReader subtree = m_reader.ReadSubtree())
                    return XElement.Load(subtree);
            }
            return null;
        }

        /// <summary>Redeems an invite without a phone: <c>preauth</c> with the token, then a plain registration of the preselected name with a password of the caller's choosing.</summary>
        public void RegisterWithInvite(string token, string user, string password)
        {
            Connect();
            OpenStream();
            Write("<iq type='set' to='" + m_domain + "' id='pa1'><preauth xmlns='urn:xmpp:pars:0' token='" + token + "'/></iq>");
            XElement preauth = ReadStanza();
            if (preauth == null || (string)preauth.Attribute("type") != "result")
                throw new InvalidOperationException("the invite was not accepted: " + preauth);

            Write("<iq type='set' id='reg1'><query xmlns='jabber:iq:register'><username>" + user + "</username><password>" + password + "</password></query></iq>");
            XElement registered = ReadStanza();
            if (registered == null || (string)registered.Attribute("type") != "result")
                throw new InvalidOperationException("the registration was not accepted: " + registered);
            Dispose();
        }

        /// <summary>A registration with no invite, for the test that shows it is refused. Returns the iq's type (<c>error</c> when refused).</summary>
        public string TryRegisterWithoutInvite(string user, string password)
        {
            Connect();
            OpenStream();
            Write("<iq type='set' id='reg2'><query xmlns='jabber:iq:register'><username>" + user + "</username><password>" + password + "</password></query></iq>");
            XElement answer = ReadStanza();
            Dispose();
            return answer == null ? "closed" : (string)answer.Attribute("type");
        }

        /// <summary>Logs in with SASL PLAIN, binds a resource and announces itself. Throws when the server refuses.</summary>
        public void LogIn(string user, string password)
        {
            Connect();
            OpenStream();
            string plain = Convert.ToBase64String(Encoding.UTF8.GetBytes("\0" + user + "\0" + password));
            Write("<auth xmlns='urn:ietf:params:xml:ns:xmpp-sasl' mechanism='PLAIN'>" + plain + "</auth>");
            XElement outcome = ReadStanza();
            if (outcome == null || outcome.Name.LocalName != "success")
                throw new InvalidOperationException("the login was refused: " + outcome);

            OpenStream();
            Write("<iq type='set' id='bind1'><bind xmlns='urn:ietf:params:xml:ns:xmpp-bind'><resource>test-phone</resource></bind></iq>");
            XElement bound = ReadUntil(e => e.Name.LocalName == "iq" && (string)e.Attribute("id") == "bind1");
            if (bound == null || (string)bound.Attribute("type") != "result")
                throw new InvalidOperationException("the resource was not bound: " + bound);
            Write("<presence/>");
        }

        public void SendChat(string to, string body)
        {
            Write(new XElement(XName.Get("message", Client), new XAttribute("to", to), new XAttribute("type", "chat"), new XElement(XName.Get("body", Client), body)).ToString(SaveOptions.DisableFormatting));
        }

        /// <summary>Turns on stream management (XEP-0198) with resumption, as a phone app does before it enables push. Throws when the server does not say <c>enabled</c>.</summary>
        public void EnableStreamManagement()
        {
            Write("<enable xmlns='urn:xmpp:sm:3' resume='true'/>");
            XElement enabled = ReadUntil(e => e.Name.LocalName == "enabled" || e.Name.LocalName == "failed");
            if (enabled == null || enabled.Name.LocalName != "enabled")
                throw new InvalidOperationException("stream management was not enabled: " + enabled);
        }

        /// <summary>Enables push notifications (XEP-0357) towards <paramref name="pushService"/> with an app's node. Returns the iq's type (<c>result</c> when the server took it).</summary>
        public string EnablePush(string pushService, string node)
        {
            Write("<iq type='set' id='push1'><enable xmlns='urn:xmpp:push:0' jid='" + pushService + "' node='" + node + "'/></iq>");
            XElement answer = ReadUntil(e => e.Name.LocalName == "iq" && (string)e.Attribute("id") == "push1");
            return answer == null ? "none" : (string)answer.Attribute("type");
        }

        /// <summary>A presence stanza to a contact: <c>subscribe</c>, <c>probe</c>, or none for a plain one.</summary>
        public void SendPresence(string to, string type)
        {
            XElement presence = new XElement(XName.Get("presence", Client), new XAttribute("to", to));
            if (type != null)
                presence.SetAttributeValue("type", type);
            Write(presence.ToString(SaveOptions.DisableFormatting));
        }

        public void Send(XElement stanza)
        {
            Write(stanza.ToString(SaveOptions.DisableFormatting));
        }

        /// <summary>Reads until a stanza matches (the others are kept in <see cref="Unclaimed"/>) or the timeout passes; null when none matched.</summary>
        public XElement ReadUntil(Func<XElement, bool> match, TimeSpan? within = null)
        {
            DateTime deadline = DateTime.UtcNow + (within ?? TimeSpan.FromSeconds(10));
            foreach (XElement kept in Unclaimed.ToArray())
            {
                if (match(kept))
                {
                    Unclaimed.Remove(kept);
                    return kept;
                }
            }

            while (DateTime.UtcNow < deadline)
            {
                m_net.ReadTimeout = Math.Max(100, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
                XElement stanza;
                try
                {
                    stanza = ReadStanza();
                }
                catch (IOException)
                {
                    return null;
                }

                if (stanza == null)
                    return null;
                if (match(stanza))
                    return stanza;
                Unclaimed.Add(stanza);
            }

            return null;
        }

        public XElement WaitForChat(TimeSpan? within = null)
        {
            return ReadUntil(e => e.Name.LocalName == "message" && e.Elements().Any(c => c.Name.LocalName == "body"), within);
        }

        public static string BodyOf(XElement message)
        {
            return message?.Elements().FirstOrDefault(c => c.Name.LocalName == "body")?.Value;
        }

        public void Dispose()
        {
            try
            {
                m_tcp?.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
            m_tcp = null;
        }
    }
}
