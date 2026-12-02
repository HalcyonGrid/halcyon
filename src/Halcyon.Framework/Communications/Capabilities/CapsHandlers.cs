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

using System.Collections;
using System.Collections.Generic;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Framework.Communications.Capabilities
{
    /// <summary>
    /// CapsHandlers is a cap handler container but also takes
    /// care of adding and removing cap handlers to and from the
    /// supplied BaseHttpServer.
    /// </summary>
    public class CapsHandlers
    {
        private Dictionary<string, CapsHandler> m_capsHandlers = new Dictionary<string, CapsHandler>();
        private IHttpServer m_httpListener;

        /// <summary></summary>
        /// CapsHandlers is a cap handler container but also takes
        /// care of adding and removing cap handlers to and from the
        /// supplied BaseHttpServer.
        /// </summary>
        /// <param name="httpListener">base HTTP server</param>
        public CapsHandlers(IHttpServer httpListener)
        {
            m_httpListener = httpListener;
        }

        /// <summary>
        /// Remove the cap handler for a capability.
        /// </summary>
        /// <param name="capsName">name of the capability of the cap
        /// handler to be removed</param>
        public void Remove(string capsName)
        {
            lock (m_capsHandlers)
            {
                var handler = m_capsHandlers[capsName];

                RemoveFromListener(handler);

                m_capsHandlers.Remove(capsName);
            }
        }

        /// <summary>
        /// Takes down every verb a capability answers: its own handler and each one added with <see cref="AddVerb"/>. Each is removed by its own method and path, so nothing is guessed and nothing is left.
        /// </summary>
        private void RemoveFromListener(CapsHandler handler)
        {
            if (handler.HandlerIsExternal)
                return;

            if (handler.RequestHandler != null)
                m_httpListener.RemoveStreamHandler(handler.RequestHandler.HttpMethod, handler.RequestHandler.Path);
            foreach (IRequestHandler extra in handler.AdditionalHandlers)
                m_httpListener.RemoveStreamHandler(extra.HttpMethod, extra.Path);
            handler.AdditionalHandlers.Clear();
        }

        /// <summary>
        /// Registers another verb at the URL of a capability that is already registered (the viewer reads one URL from the seed and uses it for GET and PUT, for example). The handler's path must be the
        /// capability's own and its verb not one it already answers; it goes when the capability does.
        /// </summary>
        public void AddVerb(string capsName, IRequestHandler handler)
        {
            if (handler == null)
                throw new System.ArgumentNullException(nameof(handler));

            lock (m_capsHandlers)
            {
                if (!m_capsHandlers.TryGetValue(capsName, out CapsHandler capability) || capability.HandlerIsExternal || capability.RequestHandler == null)
                    throw new System.ArgumentException("There is no capability of that name served here.", nameof(capsName));
                if (capability.RequestHandler.Path != handler.Path)
                    throw new System.ArgumentException("An additional verb answers at the capability's own URL.", nameof(handler));
                if (capability.RequestHandler.HttpMethod == handler.HttpMethod || capability.AdditionalHandlers.Exists(h => h.HttpMethod == handler.HttpMethod))
                    throw new System.ArgumentException("The capability already answers that verb.", nameof(handler));

                capability.AdditionalHandlers.Add(handler);
                m_httpListener.AddStreamHandler(handler);
            }
        }

        public bool ContainsCap(string cap)
        {
            lock (m_capsHandlers)
                return m_capsHandlers.ContainsKey(cap);
        }

        /// <summary>
        /// The indexer allows us to treat the CapsHandlers object
        /// in an intuitive dictionary like way.
        /// </summary>
        /// <remarks>
        /// The indexer will throw an exception when you try to
        /// retrieve a cap handler for a cap that is not contained in
        /// CapsHandlers.
        /// </remarks>
        public CapsHandler this[string idx]
        {
            get
            {
                lock (m_capsHandlers)
                    return m_capsHandlers[idx];
            }

            set
            {
                lock (m_capsHandlers)
                {
                    if (m_capsHandlers.TryGetValue(idx, out CapsHandler replaced))
                    {
                        RemoveFromListener(replaced);
                        m_capsHandlers.Remove(idx);
                    }
    
                    if (null == value) 
                        return;

                    m_capsHandlers[idx] = value;
                    if (value.RequestHandler != null)
                    {
                        // The capability's name is what its requests are called in the request metric: the path holds the agent's capability ID.
                        Halcyon.Framework.Servers.HttpServer.BaseRequestHandler named = value.RequestHandler as Halcyon.Framework.Servers.HttpServer.BaseRequestHandler;
                        if (named != null && named.MetricsRoute == null)
                            named.MetricsRoute = idx;

                        m_httpListener.AddStreamHandler(value.RequestHandler);
                    }
                }
            }
        }

        /// <summary>
        /// Return the list of cap names for which this CapsHandlers
        /// object contains cap handlers.
        /// </summary>
        public string[] Caps
        {
            get
            {
                lock (m_capsHandlers)
                {
                    string[] __keys = new string[m_capsHandlers.Keys.Count];
                    m_capsHandlers.Keys.CopyTo(__keys, 0);
                    return __keys;
                }
            }
        }

        /// <summary>
        /// Return an LLSD-serializable Hashtable describing the
        /// capabilities and their handler details.
        /// </summary>
        /// <param name="excludeSeed">If true, then exclude the seed cap.</param>
        public Hashtable GetCapsDetails(bool excludeSeed)
        {
            Hashtable caps = new Hashtable();
            string baseUrl = m_httpListener.PublicServerURI;

            lock (m_capsHandlers)
            {
                foreach (string capsName in m_capsHandlers.Keys)
                {
                    if (excludeSeed && "SEED" == capsName)
                        continue;

                    CapsHandler handler = m_capsHandlers[capsName];
                    if (handler.HandlerIsExternal)
                    {
                        caps[capsName] = handler.ExternalHandlerURL;
                    }
                    else
                    {
                        IRequestHandler reqHandler = handler.RequestHandler;
                        caps[capsName] = baseUrl + reqHandler.Path;
                    }

                    
                }
            }

            return caps;
        }
    }
}
