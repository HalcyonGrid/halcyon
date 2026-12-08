using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Xml;
using XmlRpcCore;

namespace Halcyon.Framework
{
    /// <summary>
    /// The standard XML-RPC error codes. XmlRpcCs had these as XmlRpcErrorCodes; XmlRpcCore does not.
    /// </summary>
    public static class XmlRpcErrorCodes
    {
        public const int PARSE_ERROR_MALFORMED = -32700;
        public const string PARSE_ERROR_MALFORMED_MSG = "Parse Error, not well formed";
        public const int PARSE_ERROR_ENCODING = -32701;
        public const string PARSE_ERROR_ENCODING_MSG = "Parse Error, unsupported encoding";
        public const int SERVER_ERROR_METHOD = -32601;
        public const string SERVER_ERROR_METHOD_MSG = "Server Error, requested method not found";
        public const int SERVER_ERROR_PARAMS = -32602;
        public const string SERVER_ERROR_PARAMS_MSG = "Server Error, invalid method parameters";
        public const int APPLICATION_ERROR = -32500;
        public const string APPLICATION_ERROR_MSG = "Application Error";
        public const int TRANSPORT_ERROR = -32300;
        public const string TRANSPORT_ERROR_MSG = "Transport Layer Error";
    }

    /// <summary>
    /// Halcyon's XML-RPC wire layer over XmlRpcCore: the text it writes, the HTTP it sends and the .NET types
    /// it hands back are exactly what XmlRpcCs produced, because the grid servers, the viewers and the
    /// operators' tools do not change when this process does (AGENTS.md rule 5), and the handlers cast
    /// what they receive to <see cref="Hashtable"/> and <see cref="ArrayList"/>.
    /// Where XmlRpcCore differs, it is overridden here; <c>XmlRpcWireTests</c> pins each of them, and the golden
    /// files of <c>Halcyon.WireGoldens.Tests</c> hold the bytes themselves (recorded on XmlRpcCore 3.2, which wrote
    /// the same bytes as 4.0 does once the values are turned into the types it knows: see <see cref="ToWriterTypes"/>).
    /// </summary>
    public static class XmlRpcWire
    {
        /// <summary>
        /// The text of a request: indented four spaces and declared <c>encoding="utf-8"</c>. It is a .NET string,
        /// and the declaration says how it is to be encoded: UTF-8, which is what every Halcyon process reads
        /// (XmlRpcCs declared utf-16 and callers encoded it as UTF-8 anyway: a declaration that was untrue).
        /// </summary>
        public static string Serialize(XmlRpcRequest request)
        {
            return SerializeToString(writer => WriteRequest(writer, request));
        }

        /// <summary>As <see cref="Serialize(XmlRpcRequest)"/>, for a response.</summary>
        public static string Serialize(XmlRpcResponse response)
        {
            return SerializeToString(writer => WriteResponse(writer, response));
        }

        /// <summary>
        /// A response as the bytes a server sends: the same text as <see cref="Serialize(XmlRpcResponse)"/>, but
        /// encoded UTF-8 (no byte-order mark) and declared <c>encoding="utf-8"</c>. A strict parser (the viewers'
        /// expat) rejects UTF-8 bytes that say they are UTF-16 ("encoding specified in XML declaration is
        /// incorrect"), which is a failed login; the string form declares utf-8 as well, so no form says otherwise.
        /// </summary>
        public static byte[] SerializeToUtf8(XmlRpcResponse response)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                XmlTextWriter writer = new XmlTextWriter(stream, new UTF8Encoding(false));
                writer.Formatting = Formatting.Indented;
                writer.Indentation = 4;
                WriteResponse(writer, response);
                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>
        /// A request as the bytes a client sends (<see cref="Send(XmlRpcRequest, string, int)"/>): unindented, UTF-8 without a byte-order mark and declared <c>encoding="utf-8"</c>.
        /// </summary>
        public static byte[] SerializeRequestToUtf8(XmlRpcRequest request)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                XmlTextWriter writer = new XmlTextWriter(stream, new UTF8Encoding(false));
                WriteRequest(writer, request);
                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>
        /// A StringWriter whose <see cref="Encoding"/> is UTF-8, which is what an XmlTextWriter over a TextWriter
        /// writes into the XML declaration (a StringWriter says utf-16).
        /// </summary>
        private sealed class Utf8DeclaredStringWriter : StringWriter
        {
            public override Encoding Encoding { get; } = new UTF8Encoding(false);
        }

        private static string SerializeToString(System.Action<XmlWriter> write)
        {
            StringWriter text = new Utf8DeclaredStringWriter();
            XmlTextWriter writer = new XmlTextWriter(text);
            writer.Formatting = Formatting.Indented;
            writer.Indentation = 4;
            write(writer);
            writer.Flush();
            string result = text.ToString();
            writer.Close();
            return result;
        }

        /// <summary>
        /// The envelope of a call. XmlRpcCore 4 has no request serializer (3 had one); this is its 3 envelope, written with the library's own
        /// <see cref="XmlRpcSerializer.SerializeObject"/> for the values.
        /// </summary>
        private static void WriteRequest(XmlWriter output, XmlRpcRequest request)
        {
            // Converted first, so a value that cannot be written fails before the first byte does (a Send then has opened nothing).
            List<object> parameters = new List<object>(request.Params.Count);
            foreach (object parameter in request.Params)
            {
                parameters.Add(ToWriterTypes(parameter));
            }

            output.WriteStartDocument();
            output.WriteStartElement(XmlRpcXmlTokens.METHOD_CALL);
            output.WriteElementString(XmlRpcXmlTokens.METHOD_NAME, request.MethodName);
            output.WriteStartElement(XmlRpcXmlTokens.PARAMS);
            foreach (object parameter in parameters)
            {
                output.WriteStartElement(XmlRpcXmlTokens.PARAM);
                output.WriteStartElement(XmlRpcXmlTokens.VALUE);
                XmlRpcSerializer.SerializeObject(output, parameter);
                output.WriteEndElement();
                output.WriteEndElement();
            }

            output.WriteEndElement();
            output.WriteEndElement();
        }

        private static void WriteResponse(XmlWriter output, XmlRpcResponse response)
        {
            XmlRpcResponse toWrite = new XmlRpcResponse { IsFault = response.IsFault, FaultCode = response.FaultCode, FaultString = response.FaultString };
            if (response.IsFault)
            {
                // A fault is its code and its text, whatever the Value holds.
                toWrite.Value = new Dictionary<string, object>
                {
                    { XmlRpcXmlTokens.FAULT_CODE, response.FaultCode },
                    { XmlRpcXmlTokens.FAULT_STRING, response.FaultString },
                };
            }
            else
            {
                toWrite.Value = ToWriterTypes(response.Value);
            }

            new XmlRpcResponseSerializer().Serialize(output, toWrite);
        }

        /// <summary>
        /// Turns a value into what <see cref="XmlRpcSerializer.SerializeObject"/> of XmlRpcCore 4 writes as XmlRpcCore 3 did: 3 wrote the types XML-RPC has, any
        /// <see cref="IList"/> as an array and any <see cref="IDictionary"/> as a struct (in the order it enumerates, with the keys as strings: another key type is an
        /// <see cref="InvalidCastException"/>), and every other type as an empty value, where 4 would write its text as a string (a Guid, a long, a float, an enum, a char: the callers
        /// convert those to text themselves, and a sender that forgot has always put an empty value on the wire).
        /// </summary>
        private static object ToWriterTypes(object value)
        {
            switch (value)
            {
                case null:
                case byte[] _:
                case string _:
                case int _:
                case DateTime _:
                case double _:
                case bool _:
                    return value;
                case IList<object> typedList:
                {
                    List<object> items = new List<object>(typedList.Count);
                    foreach (object item in typedList)
                    {
                        items.Add(ToWriterTypes(item));
                    }
                    return items;
                }
                case IList list:
                {
                    List<object> items = new List<object>(list.Count);
                    foreach (object item in list)
                    {
                        items.Add(ToWriterTypes(item));
                    }
                    return items;
                }
                case IDictionary<string, object> typedMembers:
                {
                    // A Dictionary enumerates in insertion order while nothing is removed from it, which is how the members are kept in the order the source had.
                    Dictionary<string, object> members = new Dictionary<string, object>(typedMembers.Count);
                    foreach (KeyValuePair<string, object> member in typedMembers)
                    {
                        members[member.Key] = ToWriterTypes(member.Value);
                    }
                    return members;
                }
                case IDictionary table:
                {
                    Dictionary<string, object> members = new Dictionary<string, object>(table.Count);
                    foreach (object key in table.Keys)
                    {
                        members[(string)key] = ToWriterTypes(table[key]);
                    }
                    return members;
                }
                default:
                    return null;
            }
        }

        /// <summary>
        /// Parses a request. Structs come back as <see cref="Hashtable"/> and arrays as <see cref="ArrayList"/>,
        /// as they did from XmlRpcCs; XmlRpcCore returns <c>Dictionary&lt;string, object&gt;</c> and
        /// <c>List&lt;object&gt;</c>.
        /// </summary>
        public static XmlRpcRequest DeserializeRequest(string xml)
        {
            XmlRpcRequest request = (XmlRpcRequest)Read(() => new XmlRpcRequestDeserializer().Deserialize(xml));

            // A call with no methodName element has a null MethodName in XmlRpcCs, and the HTTP servers answer
            // it with a 404; XmlRpcCore gives it an empty one, which would be looked up as a method.
            if (string.IsNullOrEmpty(request.MethodName) && xml.IndexOf("<methodName", System.StringComparison.Ordinal) < 0)
            {
                request.MethodName = null;
            }

            IList<object> parameters = request.Params;
            for (int i = 0; i < parameters.Count; i++)
            {
                parameters[i] = ToLegacyTypes(parameters[i]);
            }
            return request;
        }

        /// <summary>As <see cref="DeserializeRequest"/>, for a response.</summary>
        public static XmlRpcResponse DeserializeResponse(string xml)
        {
            return ConvertResponse((XmlRpcResponse)Read(() => new XmlRpcResponseDeserializer().Deserialize(xml)));
        }

        /// <summary>As <see cref="DeserializeRequest"/>, for a response.</summary>
        public static XmlRpcResponse DeserializeResponse(TextReader xml)
        {
            return ConvertResponse((XmlRpcResponse)Read(() => new XmlRpcResponseDeserializer().Deserialize(xml)));
        }

        /// <summary>
        /// XmlRpcCore 4 wraps whatever its reader throws in an <see cref="XmlRpcException"/> and keeps no more of an <see cref="XmlException"/> than its message (and type name, in
        /// <see cref="Exception.Data"/>). The HTTP servers answer a request that is not well-formed XML (a refused document type declaration included) with a 404 because
        /// they catch an <see cref="XmlException"/>, as they did with XmlRpcCore 3, which let it through: so an <see cref="XmlException"/> is rethrown as one.
        /// </summary>
        private static object Read(Func<object> read)
        {
            try
            {
                return read();
            }
            catch (XmlRpcException e) when (e.Data["InnerExceptionType"] as string == typeof(XmlException).FullName)
            {
                throw new XmlException(e.Data["InnerExceptionMessage"] as string ?? e.Message, e);
            }
        }

        private static XmlRpcResponse ConvertResponse(XmlRpcResponse response)
        {
            // A fault keeps the value it was parsed into (a Dictionary<string, object>, as XmlRpcCore 3 had it); XmlRpcCore 4 does not fill the code and the text in from it. One that is
            // not a struct of an int faultCode and a string faultString has 0 and null (XmlRpcCore 3 threw when they were asked for).
            if (response.IsFault)
            {
                if (response.Value is IDictionary<string, object> fault
                    && fault.TryGetValue(XmlRpcXmlTokens.FAULT_CODE, out object code) && code is int faultCode
                    && fault.TryGetValue(XmlRpcXmlTokens.FAULT_STRING, out object text) && text is string faultString)
                {
                    response.FaultCode = faultCode;
                    response.FaultString = faultString;
                }
            }
            else
            {
                response.Value = ToLegacyTypes(response.Value);
            }
            return response;
        }

        private static object ToLegacyTypes(object value)
        {
            if (value is IDictionary<string, object> members)
            {
                Hashtable table = new Hashtable(members.Count);
                foreach (KeyValuePair<string, object> member in members)
                {
                    table[member.Key] = ToLegacyTypes(member.Value);
                }
                return table;
            }

            if (value is IList<object> items)
            {
                ArrayList list = new ArrayList(items.Count);
                foreach (object item in items)
                {
                    list.Add(ToLegacyTypes(item));
                }
                return list;
            }

            return value;
        }

        /// <summary>
        /// POSTs the request as text/xml to <paramref name="url"/> and returns the parsed response, as
        /// XmlRpcCs's <c>XmlRpcRequest.Send</c> did: the same text (unindented), the same exceptions
        /// (<see cref="WebException"/> for a timeout or an HTTP error status). XmlRpcCore's own transport
        /// (<c>HttpClient.PostAsXmlRpcAsync</c>) indents the body and throws other exceptions. The body is UTF-8
        /// (no byte-order mark) and declared utf-8: a character outside ASCII arrives as itself (XmlRpcCs wrote
        /// every one as a literal '?', so an accented avatar name or instant message was damaged on the way to
        /// the user, grid and messaging servers, which all read UTF-8).
        /// </summary>
        /// <param name="timeout">Milliseconds; zero or less means the framework default.</param>
        public static XmlRpcResponse Send(this XmlRpcRequest request, string url, int timeout = 0)
        {
            return Send(request, url, timeout, null);
        }

        /// <summary>
        /// As <see cref="Send(XmlRpcRequest, string, int)"/>, for a URL that is <b>not a Halcyon process</b>: the one a script chose (<c>llSendRemoteData</c>), the external groups service, the legacy proxy helper. It is
        /// made as it always was: an <see cref="HttpWebRequest"/> through the system's default proxy, with the certificate check of an outside request (<see cref="OutsideCertificateCheck"/>: only a certificate the system trusts is
        /// accepted, a self-signed one is not), and no redirect followed. A call between Halcyon processes is <see cref="Send(XmlRpcRequest, string, int)"/> and shares connections (handoff brief 123 item G5); an outside call does not move.
        /// <c>InterregionSendersGuardTests</c> holds the outside callers to this method.
        /// </summary>
        public static XmlRpcResponse SendOutside(this XmlRpcRequest request, string url, int timeout = 0)
        {
            HttpWebRequest webRequest = (HttpWebRequest)WebRequest.Create(url);
            if (webRequest == null)
            {
                throw new XmlRpcException(XmlRpcErrorCodes.TRANSPORT_ERROR,
                    XmlRpcErrorCodes.TRANSPORT_ERROR_MSG + ": Could not create request with " + url);
            }

            webRequest.Method = "POST";
            webRequest.ContentType = "text/xml";
            webRequest.AllowWriteStreamBuffering = true;
            // Never follow a redirect, as every XML-RPC call of the framework.
            webRequest.AllowAutoRedirect = false;
            OutsideCertificateCheck.Apply(webRequest);
            if (timeout > 0)
            {
                webRequest.Timeout = timeout;
            }

            byte[] body = SerializeRequestToUtf8(request);

            using (Stream requestStream = webRequest.GetRequestStream())
            {
                requestStream.Write(body, 0, body.Length);
            }

            using (HttpWebResponse webResponse = (HttpWebResponse)webRequest.GetResponse())
            using (StreamReader reader = new StreamReader(webResponse.GetResponseStream()))
            {
                return DeserializeResponse(reader);
            }
        }

        /// <summary>
        /// As <see cref="Send(XmlRpcRequest, string, int)"/>, for a call to a region's interregion XML-RPC handler: the request carries <c>Authorization: Basic base64(key:key)</c>
        /// (<see cref="Util.GenerateHttpAuthorization"/>), which the receiving region checks before it reads the body (handoff brief 64 stage a).
        /// </summary>
        /// <param name="gridKey">The sender's <c>grid_send_key</c>; null or empty sends no header.</param>
        public static XmlRpcResponse SendWithGridKey(this XmlRpcRequest request, string url, int timeout, string gridKey)
        {
            return Send(request, url, timeout, string.IsNullOrEmpty(gridKey) ? null : Util.GenerateHttpAuthorization(gridKey));
        }

        private static XmlRpcResponse Send(XmlRpcRequest request, string url, int timeout, string authorization)
        {
            // Sent through the shared pooled client (GridKeyRequest.Pooled), which never follows a redirect: the call can carry the grid key in Authorization, and a redirect (from a compromised or misconfigured
            // peer, or a proxy) could name another host. Calls to one peer share a connection whatever their time-outs (handoff brief 123 item G5).
            PooledRequest webRequest = new PooledRequest(url);
            webRequest.Method = "POST";
            webRequest.ContentType = "text/xml";
            if (authorization != null)
                webRequest.Headers[HttpRequestHeader.Authorization] = authorization;
            if (timeout > 0)
            {
                webRequest.Timeout = timeout;
            }

            // Written before the connection is used, so a value that cannot be written fails with nothing sent.
            byte[] body = SerializeRequestToUtf8(request);

            using (Stream requestStream = webRequest.GetRequestStream())
            {
                requestStream.Write(body, 0, body.Length);
            }

            using (PooledResponse webResponse = webRequest.GetResponse())
            using (StreamReader reader = new StreamReader(webResponse.GetResponseStream()))
            {
                return DeserializeResponse(reader);
            }
        }
    }
}
