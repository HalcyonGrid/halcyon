// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Net;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using log4net;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;

namespace Halcyon.Scripting.LslSyntax
{
    /// <summary>
    /// The capabilities <c>LSLSyntax</c> and <c>ScriptDefinitions</c> and the simulator feature <c>LSLSyntaxId</c> (handoff brief 20 session C item 7, <c>docs/script-editor-syntax.md</c>): the script
    /// editor's keyword and tooltip file, generated from Phlox's tables (<see cref="LslSyntaxDocument"/>). A viewer asks the region for the file when the id in the simulator features is one it has no copy of,
    /// and keeps the copy per id, so the file is fetched once per change of Phlox's tables and not once per login. The answer is the cached text: no work per request.
    /// </summary>
    public class LslSyntaxModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private Scene m_scene;
        private readonly AgentRateLimiter m_limiter = new AgentRateLimiter();

        public string Name { get { return "LslSyntaxModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        public void Initialize(IConfigSource source) { }

        public void AddRegion(Scene scene) { m_scene = scene; }

        public void RegionLoaded(Scene scene)
        {
            // The id is the viewer's key for its copy: it must change with the file and with nothing else. The shared simulator features module keeps one map for every region of the process.
            LslSyntaxDocument document = LslSyntaxDocument.Current;
            scene.RequestModuleInterface<ISimulatorFeaturesModule>()?.AddFeature("LSLSyntaxId", OSD.FromUUID(document.SyntaxId));
            scene.EventManager.OnRegisterCaps += OnRegisterCaps;
        }

        public void RemoveRegion(Scene scene)
        {
            scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            m_scene = null;
        }

        public void Close() { }

        private void OnRegisterCaps(UUID agentId, Caps caps)
        {
            LslSyntaxCaps handler = new LslSyntaxCaps(agentId, m_limiter, LslSyntaxDocument.Current);
            caps.RegisterHandler("LSLSyntax", new RestStreamHandler("GET", caps.CapsBase + "/" + UUID.Random(), handler.GetSyntax) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });
            caps.RegisterHandler("ScriptDefinitions", new RestStreamHandler("GET", caps.CapsBase + "/" + UUID.Random(), handler.GetDefinitions) { MaxRequestBytes = RestStreamHandler.BodylessRequestBytes });
        }

        /// <summary>What the two capabilities do for one agent. Public so a test can build one.</summary>
        public sealed class LslSyntaxCaps
        {
            /// <summary>Requests of each agent a minute, for both capabilities together: the viewer asks once per new id; the file is a few hundred kilobytes.</summary>
            public const int RequestsPerMinute = 10;

            public sealed class Reply
            {
                public int Status;
                public string Body;
            }

            private readonly UUID m_agentId;
            private readonly AgentRateLimiter m_limiter;
            private readonly LslSyntaxDocument m_document;

            public LslSyntaxCaps(UUID agentId, AgentRateLimiter limiter, LslSyntaxDocument document)
            {
                m_agentId = agentId;
                m_limiter = limiter;
                m_document = document;
            }

            private Reply Answer(string body)
            {
                if (!m_limiter.TryTake(m_agentId, RequestsPerMinute))
                    return new Reply { Status = 429, Body = "<llsd><map><key>error</key><string>Too many requests</string></map></llsd>" };
                return new Reply { Status = 200, Body = body };
            }

            /// <summary><c>GET {LSLSyntax}</c>: the keywords file itself (<c>LLSyntaxDefCache::fetchKeywordsFileCoro</c>).</summary>
            public Reply Syntax() { return Answer(m_document.KeywordsXml); }

            /// <summary><c>GET {ScriptDefinitions}</c>: <c>{ files: { "lsl_keywords.xml": the file } }</c> (<c>fetchKeywordsDefsCoro</c>), which the viewer prefers when both are offered.</summary>
            public Reply Definitions() { return Answer(m_document.DefinitionsXml); }

            public string GetSyntax(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse) { return Send(Syntax(), httpResponse); }

            public string GetDefinitions(string request, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse) { return Send(Definitions(), httpResponse); }

            private static string Send(Reply reply, OSHttpResponse httpResponse)
            {
                httpResponse.StatusCode = reply.Status;
                httpResponse.ContentType = "application/llsd+xml";
                return reply.Body;
            }
        }
    }
}
