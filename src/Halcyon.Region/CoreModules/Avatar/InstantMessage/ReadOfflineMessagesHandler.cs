// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;

namespace Halcyon.Region.CoreModules.Avatar.InstantMessage
{
    /// <summary>
    /// <c>ReadOfflineMsgs</c> for one agent (handoff brief 20 session B item 4, <c>docs/offline-messages/viewer-capability.md</c>): <c>GET {cap}</c> answers <c>{ messages: [...] }</c>, the messages stored
    /// for the agent while they were away. The work is the offline module's (<see cref="OfflineMessageModule.ReadAsync"/>: claim from the built-in service, hand over, and <b>acknowledge only what was
    /// delivered</b>); this class is the HTTP side. It is asynchronous, because a claim is a call to another process and no HTTP thread waits for one, and it tells the module whether the answer got out
    /// (<see cref="OSHttpResponse.Completed"/>): the messages the answer carried are deleted at the service only when it was written, and are given back when it was not.
    /// </summary>
    internal sealed class ReadOfflineMessagesHandler : BaseRequestHandler, IAsyncRequestHandler
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Reads one agent may make in a minute: a viewer reads once, at login (a viewer that failed falls back to the UDP request).</summary>
        internal const int ReadsPerMinute = 6;

        private readonly UUID m_agent;
        private readonly OfflineMessageModule m_module;
        private readonly AgentRateLimiter m_limiter;

        public ReadOfflineMessagesHandler(string path, UUID agent, OfflineMessageModule module, AgentRateLimiter limiter)
            : base("GET", path, "ReadOfflineMsgs", "ReadOfflineMsgs")
        {
            m_agent = agent;
            m_module = module;
            m_limiter = limiter;
        }

        public override string ContentType { get { return "application/llsd+xml"; } }

        /// <summary>The answer's bytes (a test seam: the serialiser is the one step that could fail after the claims succeeded).</summary>
        internal Func<OSDMap, byte[]> Serializer { get; set; } = body => Encoding.UTF8.GetBytes(OSDParser.SerializeLLSDXmlString(body));

        /// <summary>How long the viewer waits for the answer before it gives up (<c>HTTP_REQUEST_TIMEOUT_DEFAULT</c>, 30 s in Firestorm's <c>_httpinternal.h</c>): an answer later than that goes to a closed connection.</summary>
        internal TimeSpan ViewerTimeout { get; set; } = TimeSpan.FromSeconds(30);

        public void Handle(IHttpServer server, string path, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (!m_limiter.TryTake(m_agent, ReadsPerMinute))
            {
                SendError(server, httpRequest, httpResponse, 429, "Too many requests");
                return;
            }

            // The claim is a call to the offline message service: it is awaited off the server's thread, and the answer is sent when it is ready.
            long started = Stopwatch.GetTimestamp();
            m_module.Track(Task.Run(async () => await Answer(server, httpRequest, httpResponse, started).ConfigureAwait(false)));
        }

        /// <summary>
        /// Every way out of this ends the read: the guard that keeps a second read for the agent away is freed and the messages the answer carried are given back
        /// (<see cref="OfflineMessageModule.FinishReadAsync"/>, which acts once however often it is called) unless the server reports the answer written. A throw anywhere between the claim and
        /// the write must not leave the guard held for the life of the region.
        /// </summary>
        private async Task Answer(IHttpServer server, OSHttpRequest httpRequest, OSHttpResponse httpResponse, long started)
        {
            OfflineRead read = null;
            try
            {
                try
                {
                    read = await m_module.ReadAsync(m_agent).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[OFFLINE MESSAGING]: Reading the offline messages of {0} failed: {1}", m_agent, e.GetType().Name);
                    SendError(server, httpRequest, httpResponse, 500, "The messages could not be read");
                    return;
                }

                if (read.Status != 200)
                {
                    // Nothing was claimed that this answer carries: the viewer asks the old way.
                    m_module.Track(m_module.FinishReadAsync(read, false));
                    SendError(server, httpRequest, httpResponse, read.Status, read.Status == 429 ? "A read is already in progress" : "Offline messages are not available here now");
                    return;
                }

                // The viewer gives up on a request after its own timeout (30 s): an answer later than that goes to a closed connection and would be taken for written. HttpListener tells a handler
                // nothing about the client's connection, so the clock is what can be checked; the read's own budget keeps this from happening in practice.
                if (Stopwatch.GetElapsedTime(started) >= ViewerTimeout)
                {
                    m_log.WarnFormat("[OFFLINE MESSAGING]: The read for {0} took longer than the viewer waits: the messages are given back, not sent", m_agent);
                    m_module.Track(m_module.FinishReadAsync(read, false));
                    SendBytes(server, httpRequest, httpResponse, 503, Array.Empty<byte>());
                    return;
                }

                byte[] bytes;
                try
                {
                    bytes = Serializer(read.Body);
                }
                catch (Exception e)
                {
                    // The claim is given back and the guard is free: the viewer retries a 500, or asks the old way, and is answered.
                    m_log.ErrorFormat("[OFFLINE MESSAGING]: The answer for {0} could not be written as LLSD: {1}", m_agent, e.GetType().Name);
                    m_module.Track(m_module.FinishReadAsync(read, false));
                    SendBytes(server, httpRequest, httpResponse, 500, Array.Empty<byte>());
                    return;
                }

                // Whether the viewer was sent the answer decides what becomes of the messages in it.
                OfflineRead carried = read;
                httpResponse.Completed = written => m_module.Track(m_module.FinishReadAsync(carried, written));
                SendBytes(server, httpRequest, httpResponse, 200, bytes);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[OFFLINE MESSAGING]: Answering the offline message read of {0} failed: {1}", m_agent, e.GetType().Name);
                if (read != null)
                    m_module.Track(m_module.FinishReadAsync(read, false));   // acts once: a completion that did run has already decided
            }
        }

        private void SendError(IHttpServer server, OSHttpRequest httpRequest, OSHttpResponse httpResponse, int status, string text)
        {
            SendBytes(server, httpRequest, httpResponse, status, Encoding.UTF8.GetBytes(OSDParser.SerializeLLSDXmlString(new OSDMap { ["error"] = OSD.FromString(text) })));
        }

        private void SendBytes(IHttpServer server, OSHttpRequest httpRequest, OSHttpResponse httpResponse, int status, byte[] body)
        {
            httpResponse.StatusCode = status;
            httpResponse.ContentType = "application/llsd+xml";
            server.SendResponse(httpRequest, httpResponse, this, body);
        }
    }
}
