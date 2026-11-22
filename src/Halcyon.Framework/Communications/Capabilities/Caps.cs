/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using log4net;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Configuration;
using LibreMetaverse.Imaging;
using LibreMetaverse.StructuredData;
using Halcyon.Data;
using Halcyon.Framework.Communications.Cache;

// using Halcyon.Region.Framework.Interfaces;

namespace Halcyon.Framework.Communications.Capabilities
{
    public class Caps
    {
        //private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        // The bounds of capability requests (a capability URL is a resident's own, so a body is bounded before it is read: <c>CapabilityBodyBoundGuardTests</c>).
        // A handler whose real maximum is known names its own; these are for the rest.

        /// <summary>A request that is an LLSD map of a few ids, numbers and short strings (the viewer's asks for an uploader, a home location, a voice account): 16 KiB, far past the real ones.</summary>
        public const int MaxAskBytes = 16 * 1024;

        /// <summary>A request that is a list of ids or a large map (object costs for a selection, the materials a viewer saves, an object's media): 1 MiB. The legacy capabilities' real sizes were never measured, so this is generous.</summary>
        public const int MaxListAskBytes = 1024 * 1024;

        /// <summary>An uploader's bytes, and a request that carries a mesh (<c>NewFileAgentInventory</c>): 32 MiB, well past a texture, sound, animation, script or notecard and a large mesh with its levels of detail.</summary>
        public const int MaxUploadBytes = 32 * 1024 * 1024;

        /// <summary>
        /// This is the uuid portion of every CAPS path.  It is used to make capability urls private to the requester.
        /// </summary>
        private string m_capsObjectPath;
        private CapsHandlers m_capsHandlers;
        private IHttpServer m_httpListener;
        private UUID m_agentID;
        private string m_regionName;

        public string CapsObjectPath 
        { 
            get { return m_capsObjectPath; } 
        }

        public string CapsBase
        {
            get { return ("/CAPS/" + CapsObjectPath); }
        }

        public UUID AgentID
        {
            get { return m_agentID; }
        }

        public string RegionName
        {
            get { return m_regionName; }
        }

        public string HostName
        {
            get { return m_httpListener.FullHostName; }
        }

        public uint Port
        {
            get { return m_httpListener.Port; }
        }

        public IHttpServer HttpListener
        {
            get { return m_httpListener; }
        }
        
        public CapsHandlers CapsHandlers
        {
            get { return m_capsHandlers; }
        }

        private readonly TimeProvider m_time;
        private readonly DateTimeOffset m_createdAt;
        private int m_seedFetched;

        public Caps(IHttpServer httpServer, string capsPath, UUID agent, string regionName, TimeProvider time = null)
        {
            m_capsObjectPath = capsPath;
            m_httpListener = httpServer;
            m_agentID = agent;
            m_regionName = regionName;
            m_capsHandlers = new CapsHandlers(httpServer);
            m_time = time ?? TimeProvider.System;
            m_createdAt = m_time.GetUtcNow();
        }

        /// <summary>How long ago these capabilities were made: the agent's login, or its arrival in the region.</summary>
        public TimeSpan Age
        {
            get { return m_time.GetUtcNow() - m_createdAt; }
        }

        /// <summary>True once the viewer has asked the seed capability for its capability list: from then on it has the list, so what it offers is what it uses.</summary>
        public bool SeedFetched
        {
            get { return Volatile.Read(ref m_seedFetched) != 0; }
        }

        /// <summary>Records that the viewer has fetched the seed capability's list.</summary>
        public void MarkSeedFetched()
        {
            Volatile.Write(ref m_seedFetched, 1);
        }

        /// <summary>
        /// Register a handler.  This allows modules to register handlers.
        /// </summary>
        /// <param name="capName"></param>
        /// <param name="handler"></param>
        public void RegisterHandler(string capName, IRequestHandler handler)
        {
            m_capsHandlers[capName] = new CapsHandler(capName, handler, false);
            //m_log.DebugFormat("[CAPS]: Registering handler for \"{0}\": path {1}", capName, handler.Path);
        }

        /// <summary>
        /// Register another verb at the URL of a capability registered with <see cref="RegisterHandler(string, IRequestHandler)"/> (a viewer that reads one URL from the seed and uses it for a GET and a PUT).
        /// <see cref="DeregisterHandler"/> and <see cref="DeregisterHandlers"/> remove it with the capability: a handler added straight to <see cref="HttpListener"/> would be left behind.
        /// </summary>
        public void RegisterAdditionalVerb(string capName, IRequestHandler handler)
        {
            m_capsHandlers.AddVerb(capName, handler);
        }

        /// <summary>
        /// Register an external handler. The service for this capability is somewhere else
        /// given by the URL.
        /// </summary>
        /// <param name="capsName"></param>
        /// <param name="url"></param>
        public void RegisterHandler(string capsName, string url)
        {
            m_capsHandlers[capsName] = new CapsHandler(capsName, url, false);
        }

        /// <summary>
        /// Registers an external handler that also can respond to pause and resume commands
        /// </summary>
        /// <param name="capsName"></param>
        /// <param name="url"></param>
        /// <param name="pauseTrafficHandler"></param>
        /// <param name="resumeTrafficHandler"></param>
        public void RegisterHandler(string capsName, string url, Action pauseTrafficHandler, 
            Action resumeTrafficHandler, Action<int> setMaxBandwidthHandler)
        {
            var handler = new CapsHandler(capsName, url, true);
            handler.PauseTrafficHandler = pauseTrafficHandler;
            handler.ResumeTrafficHandler = resumeTrafficHandler;
            handler.MaxBandwidthHandler = setMaxBandwidthHandler;

            m_capsHandlers[capsName] = handler;
        }

        /// <summary>
        /// Remove a named caps handler
        /// </summary>
        /// <param name="capsname"></param>
        public void DeregisterHandler(string capsname)
        {
            if (m_capsHandlers.ContainsCap(capsname))
                m_capsHandlers.Remove(capsname);

            //m_log.DebugFormat("[CAPS]: Deregistering handler for {0}", capName);
        }

        /// <summary>
        /// Gives the viewer a one-shot URL to send an upload to: <paramref name="accept"/> gets the posted bytes, once, and returns the answer. The URL is unguessable, not derived from this
        /// capability path, removed after its post or after ten minutes, and removed with the agent's capabilities (see <see cref="OneShotUploaders"/>). Returns the full URL; never log it.
        /// </summary>
        public string RegisterUploader(Func<byte[], string> accept, int maxRequestBytes = 0)
        {
            return m_httpListener.PublicServerURI + OneShotUploaders.Shared.Register(m_httpListener, m_agentID, accept, maxRequestBytes);
        }

        /// <summary>As <see cref="RegisterUploader"/>, for an upload whose answer also says the HTTP status (503 for "not now": the ticket is spent all the same).</summary>
        public string RegisterUploaderWithStatus(Func<byte[], (string Body, int Status)> accept, int maxRequestBytes = 0)
        {
            return m_httpListener.PublicServerURI + OneShotUploaders.Shared.RegisterWithStatus(m_httpListener, m_agentID, accept, maxRequestBytes);
        }

        /// <summary>
        /// Remove all CAPS service handlers.
        ///
        /// </summary>
        /// <param name="httpListener"></param>
        /// <param name="path"></param>
        /// <param name="restMethod"></param>
        public void DeregisterHandlers()
        {
            OneShotUploaders.Shared.CancelAgent(m_agentID);

            if (m_capsHandlers != null)
            {
                foreach (string capsName in m_capsHandlers.Caps)
                {
                    m_capsHandlers.Remove(capsName);
                }
            }
        }


        public void PauseTraffic()
        {
            foreach (string capsName in m_capsHandlers.Caps)
            {
                var handler = m_capsHandlers[capsName];
                handler.PauseTraffic();
            }
        }

        public void ResumeTraffic()
        {
            foreach (string capsName in m_capsHandlers.Caps)
            {
                var handler = m_capsHandlers[capsName];
                handler.ResumeTraffic();
            }
        }

        public void SetMaxBandwidth(int bwMax)
        {
            foreach (string capsName in m_capsHandlers.Caps)
            {
                var handler = m_capsHandlers[capsName];
                handler.SetMaxBandwidth(bwMax);
            }
        }
    }
}
