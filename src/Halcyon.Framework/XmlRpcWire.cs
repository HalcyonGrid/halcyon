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
    /// Where XmlRpcCore differs, it is overridden here; <c>XmlRpcWireTests</c> pins each of them.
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
            return SerializeToString(new XmlRpcRequestSerializer(), request);
        }

        /// <summary>As <see cref="Serialize(XmlRpcRequest)"/>, for a response.</summary>
        public static string Serialize(XmlRpcResponse response)
        {
            return SerializeToString(new XmlRpcResponseSerializer(), response);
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
                new XmlRpcResponseSerializer().Serialize(writer, response);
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

        private static string SerializeToString(XmlRpcSerializer serializer, object value)
        {
            StringWriter text = new Utf8DeclaredStringWriter();
            XmlTextWriter writer = new XmlTextWriter(text);
            writer.Formatting = Formatting.Indented;
            writer.Indentation = 4;
            serializer.Serialize(writer, value);
            writer.Flush();
            string result = text.ToString();
            writer.Close();
            return result;
        }

        /// <summary>
        /// Parses a request. Structs come back as <see cref="Hashtable"/> and arrays as <see cref="ArrayList"/>,
        /// as they did from XmlRpcCs; XmlRpcCore returns <c>Dictionary&lt;string, object&gt;</c> and
        /// <c>List&lt;object&gt;</c>.
        /// </summary>
        public static XmlRpcRequest DeserializeRequest(string xml)
        {
            XmlRpcRequest request = (XmlRpcRequest)new XmlRpcRequestDeserializer().Deserialize(xml);

            // A call with no methodName element has a null MethodName in XmlRpcCs, and the HTTP servers answer
            // it with a 404; XmlRpcCore gives it an empty one, which would be looked up as a method.
            if (string.IsNullOrEmpty(request.MethodName) && xml.IndexOf("<methodName", System.StringComparison.Ordinal) < 0)
            {
                request.MethodName = null;
            }

            // ParamsGeneric is a copy on every call, so convert the copy and assign it back.
            IList<object> parameters = request.ParamsGeneric;
            for (int i = 0; i < parameters.Count; i++)
            {
                parameters[i] = ToLegacyTypes(parameters[i]);
            }
            request.ParamsGeneric = parameters;
            return request;
        }

        /// <summary>As <see cref="DeserializeRequest"/>, for a response.</summary>
        public static XmlRpcResponse DeserializeResponse(string xml)
        {
            return ConvertResponse((XmlRpcResponse)new XmlRpcResponseDeserializer().Deserialize(xml));
        }

        /// <summary>As <see cref="DeserializeRequest"/>, for a response.</summary>
        public static XmlRpcResponse DeserializeResponse(TextReader xml)
        {
            return ConvertResponse((XmlRpcResponse)new XmlRpcResponseDeserializer().Deserialize(xml));
        }

        private static XmlRpcResponse ConvertResponse(XmlRpcResponse response)
        {
            // XmlRpcCore reads a fault's code and text back out of a Dictionary<string, object>, so a fault
            // keeps the value it was parsed into.
            if (!response.IsFault)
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
            HttpWebRequest webRequest = (HttpWebRequest)WebRequest.Create(url);
            if (webRequest == null)
            {
                throw new XmlRpcException(XmlRpcErrorCodes.TRANSPORT_ERROR,
                    XmlRpcErrorCodes.TRANSPORT_ERROR_MSG + ": Could not create request with " + url);
            }

            webRequest.Method = "POST";
            webRequest.ContentType = "text/xml";
            webRequest.AllowWriteStreamBuffering = true;
            // Never follow a redirect: the call can carry the grid key in Authorization, and a redirect (from a compromised or misconfigured peer, or a proxy) could name another host.
            webRequest.AllowAutoRedirect = false;
            if (authorization != null)
                webRequest.Headers[HttpRequestHeader.Authorization] = authorization;
            if (timeout > 0)
            {
                webRequest.Timeout = timeout;
            }

            XmlTextWriter writer = new XmlTextWriter(webRequest.GetRequestStream(), new UTF8Encoding(false));
            new XmlRpcRequestSerializer().Serialize(writer, request);
            writer.Flush();
            writer.Close();

            using (HttpWebResponse webResponse = (HttpWebResponse)webRequest.GetResponse())
            using (StreamReader reader = new StreamReader(webResponse.GetResponseStream()))
            {
                return DeserializeResponse(reader);
            }
        }
    }
}
