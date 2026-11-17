using System;
using System.Collections.Generic;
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
            if (!Read(body, false, out OfflineIm whole))
                return false;
            im = new SavedIm(whole.FromAgentId, whole.FromAgentName, whole.ToAgentId, whole.Dialog, whole.FromGroup, whole.Message, whole.ImSessionId);
            return true;
        }

        /// <summary>
        /// Reads a <c>GridInstantMessage</c> with every field, to pass it on whole (the offline service's <c>store</c>). The four fields <see cref="TryParse"/> needs are required; the others
        /// default when they are absent, and one that is present and malformed (a timestamp that is not a number, a bucket that is not base64) refuses the whole message instead of
        /// storing a guess. A position that is not finite is zero: the service's JSON cannot carry it. Never throws.
        /// </summary>
        public static bool TryParseFull(byte[] body, out OfflineIm im)
        {
            return Read(body, true, out im);
        }

        /// <summary>Reads the agent of a <c>RetrieveMessages</c> body, <c>&lt;UUID&gt;&lt;Guid&gt;id&lt;/Guid&gt;&lt;/UUID&gt;</c> as the region's serialiser writes it. False for anything else, and for the zero id.</summary>
        public static bool TryParseRetrieve(byte[] body, out Guid agent)
        {
            agent = Guid.Empty;
            if (!TryDecode(body, out string text))
                return false;

            try
            {
                using (XmlReader reader = XmlReader.Create(new StringReader(text), ReaderSettings()))
                {
                    if (!reader.Read() || reader.NodeType == XmlNodeType.XmlDeclaration && !reader.Read())
                        return false;
                    if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "UUID" || reader.NamespaceURI.Length != 0 || reader.IsEmptyElement)
                        return false;

                    reader.Read();
                    Guid found = Guid.Empty;
                    while (!reader.EOF && reader.NodeType != XmlNodeType.EndElement)
                    {
                        if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Guid")
                        {
                            if (!Guid.TryParse(reader.ReadElementContentAsString(), out found))
                                return false;
                        }
                        else if (reader.NodeType == XmlNodeType.Element)
                        {
                            reader.Skip();
                        }
                        else
                        {
                            reader.Read();
                        }
                    }

                    if (found == Guid.Empty)
                        return false;
                    agent = found;
                    return true;
                }
            }
            catch (Exception e) when (e is XmlException || e is FormatException || e is InvalidOperationException)
            {
                agent = Guid.Empty;
                return false;
            }
        }

        private static XmlReaderSettings ReaderSettings()
        {
            return new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                IgnoreWhitespace = true,
                MaxCharactersInDocument = MaxBodyBytes,
            };
        }

        /// <summary>Strict UTF-8, the byte order mark a region writes dropped; false for an empty or oversized body.</summary>
        private static bool TryDecode(byte[] body, out string text)
        {
            text = null;
            if (body == null || body.Length == 0 || body.Length > MaxBodyBytes)
                return false;

            try
            {
                text = new UTF8Encoding(false, true).GetString(body);
            }
            catch (ArgumentException)
            {
                return false;
            }

            // A region's bytes start with a byte order mark; decoded to text it is the character U+FEFF, which a reader on text does not accept.
            if (text.Length > 0 && text[0] == '\uFEFF')
                text = text.Substring(1);
            return true;
        }

        private static bool Read(byte[] body, bool full, out OfflineIm im)
        {
            im = null;
            if (!TryDecode(body, out string text))
                return false;

            Guid from = Guid.Empty, to = Guid.Empty, session = Guid.Empty, region = Guid.Empty;
            string name = String.Empty, message = null, dialogText = null, groupText = null, offlineText = null, estateText = null, timestampText = null;
            byte[] bucket = Array.Empty<byte>();
            float x = 0, y = 0, z = 0;
            try
            {
                using (XmlReader reader = XmlReader.Create(new StringReader(text), ReaderSettings()))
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
                            case "offline" when full:
                                offlineText = reader.ReadElementContentAsString();
                                break;
                            case "binaryBucket" when full:
                                string base64 = reader.ReadElementContentAsString().Trim();
                                bucket = base64.Length == 0 ? Array.Empty<byte>() : Convert.FromBase64String(base64);
                                break;
                            case "ParentEstateID" when full:
                                estateText = reader.ReadElementContentAsString();
                                break;
                            case "RegionID" when full:
                                if (!Guid.TryParse(reader.ReadElementContentAsString(), out region))
                                    return false;
                                break;
                            case "timestamp" when full:
                                timestampText = reader.ReadElementContentAsString();
                                break;
                            case "Position" when full:
                                if (!ReadPosition(reader, out x, out y, out z))
                                    return false;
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

            byte offline = 0;
            uint estate = 0, timestamp = 0;
            if (full)
            {
                if (offlineText != null && !Byte.TryParse(offlineText, NumberStyles.None, CultureInfo.InvariantCulture, out offline))
                    return false;
                if (estateText != null && !UInt32.TryParse(estateText, NumberStyles.None, CultureInfo.InvariantCulture, out estate))
                    return false;
                if (timestampText != null && !UInt32.TryParse(timestampText, NumberStyles.None, CultureInfo.InvariantCulture, out timestamp))
                    return false;
            }

            bool fromGroup = String.Equals(groupText, "true", StringComparison.OrdinalIgnoreCase);
            im = new OfflineIm(from, Stanzas.Clean(name), to, dialog, fromGroup, Stanzas.Clean(message), session, offline, bucket, estate, region, timestamp, x, y, z);
            return true;
        }

        /// <summary>The <c>Position</c> element's <c>X</c>, <c>Y</c> and <c>Z</c>; a number that does not read is a refusal, one that is not finite is zero.</summary>
        private static bool ReadPosition(XmlReader reader, out float x, out float y, out float z)
        {
            x = y = z = 0;
            if (reader.IsEmptyElement)
            {
                reader.Read();
                return true;
            }

            using (XmlReader inner = reader.ReadSubtree())
            {
                inner.Read();
                inner.Read();
                while (!inner.EOF && inner.NodeType != XmlNodeType.EndElement)
                {
                    if (inner.NodeType != XmlNodeType.Element)
                    {
                        inner.Read();
                        continue;
                    }

                    string which = inner.LocalName;
                    string value = inner.ReadElementContentAsString();
                    if (which != "X" && which != "Y" && which != "Z")
                        continue;
                    if (!Single.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                        return false;
                    if (Single.IsNaN(number) || Single.IsInfinity(number))
                        number = 0;
                    if (which == "X")
                        x = number;
                    else if (which == "Y")
                        y = number;
                    else
                        z = number;
                }
            }

            reader.Read();
            return true;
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

        /// <summary>
        /// The reply to <c>RetrieveMessages</c>: an <c>ArrayOfGridInstantMessage</c> of the messages, element for element what the module's <c>XmlSerializer</c> reads back, built with
        /// <c>XmlWriter</c>. A text or a name holds no character XML cannot carry (they are dropped, so one odd message does not lose the list).
        /// </summary>
        public static byte[] MessageList(IEnumerable<OfflineIm> messages)
        {
            return Write(writer =>
            {
                writer.WriteStartElement("ArrayOfGridInstantMessage");
                writer.WriteAttributeString("xmlns", "xsi", null, "http://www.w3.org/2001/XMLSchema-instance");
                writer.WriteAttributeString("xmlns", "xsd", null, "http://www.w3.org/2001/XMLSchema");
                foreach (OfflineIm im in messages)
                    WriteMessage(writer, im, false);
                writer.WriteEndElement();
            });
        }

        /// <summary>
        /// A <c>SaveMessage</c> body as the region's offline client writes it (a <c>GridInstantMessage</c>, UTF-8 with a byte order mark, the declaration and the namespace
        /// declarations <c>XmlSerializer</c> writes), for the toolkit's page. With <paramref name="ampersandAsEntity"/> every <c>&amp;</c> in the text is written <c>&amp;amp;</c> first, which is
        /// the region's own <c>OfflineMessageURLCompat = "toolkit"</c> rule: the page stores the text as it was parsed and joins it into its reply unescaped, so a bare <c>&amp;</c> would make that reply
        /// unreadable and the page would delete the agent's whole queue.
        /// </summary>
        public static byte[] SaveBody(OfflineIm im, bool ampersandAsEntity)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                using (XmlWriter writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(true), Indent = false }))
                {
                    writer.WriteStartDocument();
                    WriteMessage(writer, im, ampersandAsEntity, true);
                    writer.WriteEndDocument();
                }

                return stream.ToArray();
            }
        }

        /// <summary>Reads the toolkit page's answer to a <c>SaveMessage</c>: a <c>boolean</c> element. False (and <paramref name="value"/> false) for anything else.</summary>
        public static bool TryReadBooleanReply(byte[] body, out bool value)
        {
            value = false;
            if (!TryDecode(body, out string text))
                return false;

            try
            {
                using (XmlReader reader = XmlReader.Create(new StringReader(text), ReaderSettings()))
                {
                    if (!reader.Read() || reader.NodeType == XmlNodeType.XmlDeclaration && !reader.Read())
                        return false;
                    if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "boolean" || reader.NamespaceURI.Length != 0)
                        return false;
                    value = XmlConvert.ToBoolean(reader.ReadElementContentAsString().Trim());
                    return true;
                }
            }
            catch (Exception e) when (e is XmlException || e is FormatException || e is InvalidOperationException)
            {
                value = false;
                return false;
            }
        }

        private static void WriteMessage(XmlWriter writer, OfflineIm im, bool ampersandAsEntity, bool root = false)
        {
            writer.WriteStartElement("GridInstantMessage");
            if (root)
            {
                writer.WriteAttributeString("xmlns", "xsi", null, "http://www.w3.org/2001/XMLSchema-instance");
                writer.WriteAttributeString("xmlns", "xsd", null, "http://www.w3.org/2001/XMLSchema");
            }

            string text = Stanzas.Clean(im.Message);
            if (ampersandAsEntity)
                text = text.Replace("&", "&amp;", StringComparison.Ordinal);

            writer.WriteElementString("fromAgentID", im.FromAgentId.ToString("D"));
            writer.WriteElementString("fromAgentName", Stanzas.Clean(im.FromAgentName));
            writer.WriteElementString("toAgentID", im.ToAgentId.ToString("D"));
            writer.WriteElementString("dialog", im.Dialog.ToString(CultureInfo.InvariantCulture));
            writer.WriteElementString("fromGroup", im.FromGroup ? "true" : "false");
            writer.WriteElementString("message", text);
            writer.WriteElementString("imSessionID", im.ImSessionId.ToString("D"));
            writer.WriteElementString("offline", im.Offline.ToString(CultureInfo.InvariantCulture));
            writer.WriteElementString("binaryBucket", Convert.ToBase64String(im.BinaryBucket ?? Array.Empty<byte>()));
            writer.WriteElementString("ParentEstateID", im.ParentEstateId.ToString(CultureInfo.InvariantCulture));
            writer.WriteElementString("RegionID", im.RegionId.ToString("D"));
            writer.WriteElementString("timestamp", im.Timestamp.ToString(CultureInfo.InvariantCulture));
            writer.WriteStartElement("Position");
            writer.WriteElementString("X", XmlConvert.ToString(Finite(im.X)));
            writer.WriteElementString("Y", XmlConvert.ToString(Finite(im.Y)));
            writer.WriteElementString("Z", XmlConvert.ToString(Finite(im.Z)));
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        private static float Finite(float value)
        {
            return Single.IsNaN(value) || Single.IsInfinity(value) ? 0f : value;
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
