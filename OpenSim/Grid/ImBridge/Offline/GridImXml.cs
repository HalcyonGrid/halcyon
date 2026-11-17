using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using Halcyon.ImBridge.Xmpp;

namespace Halcyon.ImBridge.Offline
{
    /// <summary>An instant message as a region's offline module posts it (<c>GridInstantMessage</c>, the XML <c>XmlSerializer</c> writes), reduced to what the bridge reads.</summary>
    internal sealed record SavedIm(Guid FromAgentId, string FromAgentName, Guid ToAgentId, byte Dialog, bool FromGroup, string Message, Guid ImSessionId);

    /// <summary>
    /// The wire of the region's two offline URLs (docs/in-world-messaging.md section 12; the fixtures in the tests are the exact bytes the region's offline client writes). A
    /// request body is read with <c>DtdProcessing.Prohibit</c>, no resolver, a size limit and a strict UTF-8 decode, field by field with a reader (never <c>XmlSerializer</c>, never
    /// a tree of the whole document), and a body that is not exactly what a region writes is refused, never half-read. The replies are what the module reads back with
    /// <c>XmlSerializer</c> (a <c>boolean</c>, a list of messages), built with <c>XmlWriter</c> and never by joining strings.
    /// </summary>
    internal static class GridImXml
    {
        /// <summary>The largest body read (64 KiB: a viewer sends at most 1024 bytes of text, so a body this size is not an IM).</summary>
        public const int MaxBodyBytes = 65536;

        /// <summary>
        /// Reads a <c>GridInstantMessage</c>. False for anything that is not one: a size over the limit, bytes that are not UTF-8, a document type declaration, ill-formed XML, another
        /// root, a missing or malformed <c>fromAgentID</c>, <c>toAgentID</c>, <c>dialog</c> or <c>message</c>. Never throws.
        /// </summary>
        public static bool TryParse(byte[] body, out SavedIm im)
        {
            im = null;
            if (body == null || body.Length == 0 || body.Length > MaxBodyBytes)
                return false;

            string text;
            try
            {
                text = new UTF8Encoding(false, true).GetString(body);
            }
            catch (ArgumentException)
            {
                return false;
            }

            // A region's bytes start with a byte order mark; decoded to text it is the character U+FEFF, which a reader on text does not accept.
            if (text.Length > 0 && text[0] == '﻿')
                text = text.Substring(1);

            XmlReaderSettings settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                IgnoreWhitespace = true,
                MaxCharactersInDocument = MaxBodyBytes,
            };

            Guid from = Guid.Empty, to = Guid.Empty, session = Guid.Empty;
            string name = String.Empty, message = null, dialogText = null, groupText = null;
            try
            {
                using (XmlReader reader = XmlReader.Create(new StringReader(text), settings))
                {
                    if (!reader.Read() || reader.NodeType == XmlNodeType.XmlDeclaration && !reader.Read())
                        return false;
                    if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "GridInstantMessage" || reader.NamespaceURI.Length != 0)
                        return false;

                    bool empty = reader.IsEmptyElement;
                    reader.Read();
                    while (!empty && !reader.EOF && reader.NodeType != XmlNodeType.EndElement)
                    {
                        if (reader.NodeType != XmlNodeType.Element)
                        {
                            reader.Read();
                            continue;
                        }

                        switch (reader.LocalName)
                        {
                            case "fromAgentID":
                                if (!Guid.TryParse(reader.ReadElementContentAsString(), out from))
                                    return false;
                                break;
                            case "toAgentID":
                                if (!Guid.TryParse(reader.ReadElementContentAsString(), out to))
                                    return false;
                                break;
                            case "imSessionID":
                                if (!Guid.TryParse(reader.ReadElementContentAsString(), out session))
                                    return false;
                                break;
                            case "fromAgentName":
                                name = reader.ReadElementContentAsString();
                                break;
                            case "message":
                                message = reader.ReadElementContentAsString();
                                break;
                            case "dialog":
                                dialogText = reader.ReadElementContentAsString();
                                break;
                            case "fromGroup":
                                groupText = reader.ReadElementContentAsString();
                                break;
                            default:
                                reader.Skip();
                                break;
                        }
                    }

                    // Whatever follows the root is not read; a second root would have been the reader's error on the next call, and nothing here reads on.
                }
            }
            catch (Exception e) when (e is XmlException || e is FormatException || e is InvalidOperationException)
            {
                return false;
            }

            if (from == Guid.Empty || to == Guid.Empty || message == null)
                return false;
            if (!Byte.TryParse(dialogText, NumberStyles.None, CultureInfo.InvariantCulture, out byte dialog))
                return false;

            bool fromGroup = String.Equals(groupText, "true", StringComparison.OrdinalIgnoreCase);
            im = new SavedIm(from, Stanzas.Clean(name), to, dialog, fromGroup, Stanzas.Clean(message), session);
            return true;
        }

        public static bool TryParseFull(byte[] body, out OfflineIm im)
        {
            throw new NotImplementedException();
        }

        public static bool TryParseRetrieve(byte[] body, out Guid agent)
        {
            throw new NotImplementedException();
        }

        public static byte[] MessageList(System.Collections.Generic.IEnumerable<OfflineIm> messages)
        {
            throw new NotImplementedException();
        }

        public static byte[] SaveBody(OfflineIm im, bool ampersandAsEntity)
        {
            throw new NotImplementedException();
        }

        public static bool TryReadBooleanReply(byte[] body, out bool value)
        {
            throw new NotImplementedException();
        }

        /// <summary>The reply to <c>SaveMessage</c>: <c>&lt;boolean&gt;true&lt;/boolean&gt;</c> or <c>false</c>, as the module's <c>XmlSerializer(typeof(bool))</c> reads it.</summary>
        public static byte[] BooleanReply(bool value)
        {
            return Write(writer => writer.WriteElementString("boolean", value ? "true" : "false"));
        }

        /// <summary>The reply to <c>RetrieveMessages</c> when there is nothing to hand over: the empty list the module's <c>XmlSerializer</c> reads as no messages.</summary>
        public static byte[] EmptyMessageList()
        {
            return Write(writer => writer.WriteElementString("ArrayOfGridInstantMessage", String.Empty));
        }

        private static byte[] Write(Action<XmlWriter> body)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                using (XmlWriter writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false }))
                {
                    writer.WriteStartDocument();
                    body(writer);
                    writer.WriteEndDocument();
                }
                return stream.ToArray();
            }
        }
    }
}
