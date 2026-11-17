using System;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Halcyon.ImBridge.Xmpp
{
    /// <summary>
    /// The stanzas the bridge writes and reads, and the rules of docs/in-world-messaging.md section 12.1 that are about their shape. A stanza the bridge writes is an
    /// <see cref="XElement"/> with <b>no namespace</b>: it inherits <c>jabber:component:accept</c> from the stream header, so it carries no explicit <c>xmlns</c> (a stanza
    /// written with <c>xmlns='jabber:client'</c> is bounced by Prosody and a stanza in any other namespace is bounced by ejabberd). A child in another namespace (a ping) names
    /// it itself. Every address the bridge builds is lowercase, because ejabberd keeps the case of a local part as sent and Prosody lowercases it. Text is cleaned of
    /// characters XML cannot carry before it is put in a stanza, because <c>XmlWriter</c> throws on them and an in-world IM can hold a bell character.
    /// </summary>
    internal static class Stanzas
    {
        /// <summary>The namespace stanzas arrive in (the stream header's default namespace).</summary>
        public static readonly XNamespace Component = XNamespace.Get("jabber:component:accept");

        public static readonly XNamespace PingNamespace = XNamespace.Get("urn:xmpp:ping");
        public static readonly XNamespace StanzaErrors = XNamespace.Get("urn:ietf:params:xml:ns:xmpp-stanzas");
        public static readonly XNamespace OutOfBand = XNamespace.Get("jabber:x:oob");

        /// <summary>The text with every character XML 1.0 cannot carry removed (controls other than tab, line feed and carriage return, lone surrogates, U+FFFE and U+FFFF).</summary>
        public static string Clean(string text)
        {
            if (String.IsNullOrEmpty(text))
                return String.Empty;

            StringBuilder clean = null;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool valid;
                bool pair = false;
                if (Char.IsHighSurrogate(c))
                {
                    pair = i + 1 < text.Length && Char.IsLowSurrogate(text[i + 1]);
                    valid = pair;
                }
                else
                {
                    valid = XmlConvert.IsXmlChar(c) && c != '￾' && c != '￿';
                }

                if (!valid)
                {
                    if (clean == null)
                        clean = new StringBuilder(text, 0, i, text.Length);
                    continue;
                }

                clean?.Append(c);
                if (pair)
                {
                    i++;
                    clean?.Append(text[i]);
                }
            }

            return clean == null ? text : clean.ToString();
        }

        /// <summary>A chat message from <paramref name="from"/> to <paramref name="to"/> (both lowercased; a full address keeps its resource as sent), with the text cleaned.</summary>
        public static XElement Message(string from, string to, string body, string type = "chat")
        {
            return new XElement("message",
                new XAttribute("from", Lower(from)),
                new XAttribute("to", Lower(to)),
                new XAttribute("type", type),
                new XElement("body", Clean(body)));
        }

        /// <summary>A presence from <paramref name="from"/> to <paramref name="to"/>: no type is "available"; <c>unavailable</c>, <c>subscribed</c> and the others are named.</summary>
        public static XElement Presence(string from, string to, string type = null)
        {
            XElement presence = new XElement("presence", new XAttribute("from", Lower(from)), new XAttribute("to", Lower(to)));
            if (type != null)
                presence.SetAttributeValue("type", type);
            return presence;
        }

        /// <summary>The answer to an <c>iq get</c> or <c>set</c>: <c>type='result'</c> with the same id, sent back where it came from, with no payload.</summary>
        public static XElement IqResult(XElement request)
        {
            return new XElement("iq",
                new XAttribute("type", "result"),
                new XAttribute("id", (string)request.Attribute("id") ?? String.Empty),
                Reverse(request));
        }

        /// <summary>The answer to an <c>iq</c> the bridge does not implement: <c>service-unavailable</c>, as the servers expect of a component (no iq may go unanswered).</summary>
        public static XElement IqServiceUnavailable(XElement request)
        {
            return new XElement("iq",
                new XAttribute("type", "error"),
                new XAttribute("id", (string)request.Attribute("id") ?? String.Empty),
                Reverse(request),
                new XElement("error", new XAttribute("type", "cancel"), new XElement(StanzaErrors + "service-unavailable")));
        }

        /// <summary>A XEP-0199 ping from the component to the server's own domain.</summary>
        public static XElement Ping(string id, string from, string to)
        {
            return new XElement("iq",
                new XAttribute("type", "get"),
                new XAttribute("id", id),
                new XAttribute("from", Lower(from)),
                new XAttribute("to", Lower(to)),
                new XElement(PingNamespace + "ping"));
        }

        private static object[] Reverse(XElement request)
        {
            string from = (string)request.Attribute("from");
            string to = (string)request.Attribute("to");
            return new object[]
            {
                to == null ? null : new XAttribute("from", to),
                from == null ? null : new XAttribute("to", from),
            };
        }

        /// <summary>The type attribute, empty when absent.</summary>
        public static string TypeOf(XElement stanza)
        {
            return (string)stanza.Attribute("type") ?? String.Empty;
        }

        /// <summary>The text of the stanza's <c>body</c>, or null when it has none.</summary>
        public static string BodyOf(XElement stanza)
        {
            XElement body = stanza.Element(Component + "body");
            return body?.Value;
        }

        public static string Lower(string address)
        {
            return (address ?? String.Empty).ToLowerInvariant();
        }

        /// <summary>The bare address of a JID: the part before the first slash, lowercased. A full address with a resource, and an upper-case one, both reduce to it.</summary>
        public static string Bare(string jid)
        {
            if (String.IsNullOrEmpty(jid))
                return String.Empty;
            int slash = jid.IndexOf('/');
            return (slash < 0 ? jid : jid.Substring(0, slash)).ToLowerInvariant();
        }

        /// <summary>The local part of a bare or full address, lowercased ("" when there is no <c>@</c>).</summary>
        public static string LocalOf(string jid)
        {
            string bare = Bare(jid);
            int at = bare.IndexOf('@');
            return at < 0 ? String.Empty : bare.Substring(0, at);
        }

        /// <summary>The domain of a bare or full address, lowercased.</summary>
        public static string DomainOf(string jid)
        {
            string bare = Bare(jid);
            int at = bare.IndexOf('@');
            return at < 0 ? bare : bare.Substring(at + 1);
        }
    }
}
