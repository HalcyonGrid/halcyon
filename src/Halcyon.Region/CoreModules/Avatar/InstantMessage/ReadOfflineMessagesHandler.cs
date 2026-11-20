// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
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

        public void Handle(IHttpServer server, string path, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            if (!m_limiter.TryTake(m_agent, ReadsPerMinute))
            {
                Send(server, httpRequest, httpResponse, 429, new OSDMap { ["error"] = OSD.FromString("Too many requests") });
                return;
            }

            // The claim is a call to the offline message service: it is awaited off the server's thread, and the answer is sent when it is ready.
            m_module.Track(Task.Run(async () => await Answer(server, httpRequest, httpResponse).ConfigureAwait(false)));
        }

        private async Task Answer(IHttpServer server, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            OfflineRead read;
            try
            {
                read = await m_module.ReadAsync(m_agent).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[OFFLINE MESSAGING]: Reading the offline messages of {0} failed: {1}", m_agent, e.GetType().Name);
                Send(server, httpRequest, httpResponse, 500, new OSDMap { ["error"] = OSD.FromString("The messages could not be read") });
                return;
            }

            if (read.Status != 200)
            {
                // Nothing was claimed that this answer carries: the viewer asks the old way.
                m_module.Track(m_module.FinishReadAsync(read, false));
                Send(server, httpRequest, httpResponse, read.Status, new OSDMap { ["error"] = OSD.FromString(read.Status == 429 ? "A read is already in progress" : "Offline messages are not available here now") });
                return;
            }

            // Whether the viewer was sent the answer decides what becomes of the messages in it.
            httpResponse.Completed = written => m_module.Track(m_module.FinishReadAsync(read, written));
            Send(server, httpRequest, httpResponse, 200, read.Body);
        }

        private void Send(IHttpServer server, OSHttpRequest httpRequest, OSHttpResponse httpResponse, int status, OSDMap body)
        {
            httpResponse.StatusCode = status;
            httpResponse.ContentType = "application/llsd+xml";
            server.SendResponse(httpRequest, httpResponse, this, Encoding.UTF8.GetBytes(OSDParser.SerializeLLSDXmlString(body)));
        }
    }
}
