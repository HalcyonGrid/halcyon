using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Serialization;
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Region.CoreModules.Avatar.InstantMessage
{
    /// <summary>
    /// The legacy offline protocol, the one the website toolkit's offline page speaks and the one <c>OfflineMessageURL</c> keeps (brief 37 decision 23): <c>POST text/xml</c> to
    /// <c>&lt;url&gt;/SaveMessage/</c> with a serialised <see cref="GridInstantMessage"/> and a <c>&lt;boolean&gt;</c> reply, and to <c>&lt;url&gt;/RetrieveMessages/</c> with the agent's id
    /// (<c>&lt;UUID&gt;&lt;Guid&gt;...</c>) and an <c>ArrayOfGridInstantMessage</c> reply. The bytes on the wire are what the module sent through
    /// <c>SynchronousRestObjectPoster</c>; what is new is a timeout (the old call had none, so the .NET default of 100 seconds applied) and that nothing blocks a thread.
    /// </summary>
    internal sealed class LegacyOfflineClient : IDisposable
    {
        private readonly HttpClient m_http;
        private readonly string m_base;

        public LegacyOfflineClient(string url, HttpMessageHandler handler, TimeSpan timeout)
        {
            m_base = url.TrimEnd('/');
            m_http = handler == null
                ? new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                : new HttpClient(handler, false);
            m_http.Timeout = timeout;
        }

        public void Dispose()
        {
            m_http.Dispose();
        }

        private static ByteArrayContent Xml<T>(T value)
        {
            using (MemoryStream buffer = new MemoryStream())
            {
                XmlWriterSettings settings = new XmlWriterSettings { Encoding = Encoding.UTF8 };
                using (XmlWriter writer = XmlWriter.Create(buffer, settings))
                {
                    new XmlSerializer(typeof(T)).Serialize(writer, value);
                    writer.Flush();
                }

                ByteArrayContent content = new ByteArrayContent(buffer.ToArray());
                content.Headers.ContentType = new MediaTypeHeaderValue("text/xml");
                return content;
            }
        }

        /// <summary>
        /// Stores a message; true when the page said <c>&lt;boolean&gt;true&lt;/boolean&gt;</c>. A reply that is not that is false. With <paramref name="ampersandAsEntity"/> (the opt-in
        /// <c>OfflineMessageURLCompat = "toolkit"</c>) the text goes with <c>&amp;</c> written <c>&amp;amp;</c>: the page stores it as text and returns it inside XML unescaped, so it
        /// then reads back as <c>&amp;</c> instead of making its reply not well-formed.
        /// </summary>
        public async Task<bool> SaveAsync(GridInstantMessage im, bool ampersandAsEntity, CancellationToken cancellationToken)
        {
            // What an XML writer cannot write (U+FFFE, U+FFFF, a lone surrogate, most controls) would throw out of the serialiser and the message would not be stored at all.
            string text = XmlSafeText.Clean(im.message);
            string name = XmlSafeText.Clean(im.fromAgentName);
            if (ampersandAsEntity && text.IndexOf('&') >= 0)
                text = text.Replace("&", "&amp;");
            if (!String.Equals(text, im.message ?? String.Empty, StringComparison.Ordinal) || !String.Equals(name, im.fromAgentName ?? String.Empty, StringComparison.Ordinal))
            {
                GridInstantMessage copy = new GridInstantMessage
                {
                    fromAgentID = im.fromAgentID, fromAgentName = name, toAgentID = im.toAgentID, dialog = im.dialog, fromGroup = im.fromGroup,
                    message = text, imSessionID = im.imSessionID, offline = im.offline, Position = im.Position,
                    binaryBucket = im.binaryBucket, ParentEstateID = im.ParentEstateID, RegionID = im.RegionID, timestamp = im.timestamp,
                };
                im = copy;
            }

            using (HttpResponseMessage response = await m_http.PostAsync(m_base + "/SaveMessage/", Xml(im), cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                try
                {
                    using (Stream reply = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                        return (bool)new XmlSerializer(typeof(bool)).Deserialize(reply);
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Fetches an agent's stored messages. <c>Unreadable</c> is true when the reply was not XML the serialiser could read (a bare <c>&amp;</c> in a message makes it so): the page has by then
        /// deleted every row of the agent, so the caller says so.
        /// </summary>
        public async Task<(List<GridInstantMessage> Messages, bool Unreadable)> RetrieveAsync(UUID agent, CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await m_http.PostAsync(m_base + "/RetrieveMessages/", Xml(agent), cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                try
                {
                    using (Stream reply = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                        return ((List<GridInstantMessage>)new XmlSerializer(typeof(List<GridInstantMessage>)).Deserialize(reply), false);
                }
                catch (InvalidOperationException)
                {
                    return (null, true);
                }
            }
        }
    }
}
