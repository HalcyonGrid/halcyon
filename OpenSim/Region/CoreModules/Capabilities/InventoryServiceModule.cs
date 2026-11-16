/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Configuration;
using log4net;
using LibreMetaverse;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using Caps = OpenSim.Framework.Communications.Capabilities.Caps;

namespace OpenSim.Region.CoreModules.Capabilities
{
    /// <summary>
    /// Hands the viewer the inventory service's capability URLs and registers each with the service (ADR inventory/0002
    /// points 2, 4 and 5). Each circuit's <c>Caps</c> gets one capability ID covering every name in <see cref="Served"/>;
    /// the service learns it with ADDCAP and forgets it with REMCAP when the circuit closes, through
    /// <see cref="InventoryServiceRegistrar"/>, which never sends on the caller's thread (the deregistration is raised
    /// inside CapabilitiesModule's lock).
    ///
    /// Configured by <c>[InventoryService]</c> in Halcyon.toml: <c>public_url</c>, <c>control_urls</c>, <c>token</c>. The
    /// service is required (the owner's decision on the ADR's question 6): without it the region offers none of these
    /// capabilities and says so at start-up.
    /// </summary>
    public class InventoryServiceModule : INonSharedRegionModule
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const string ConfigSection = "InventoryService";

        /// <summary>
        /// The capabilities the service serves and the region hands out: AISv3 (<c>InventoryAPIv3</c>, <c>LibraryAPIv3</c>),
        /// which a viewer uses as soon as it is offered, and the four fetch capabilities.
        /// </summary>
        public static readonly IReadOnlyList<string> Served = new[]
        {
            "InventoryAPIv3",
            "LibraryAPIv3",
            "FetchInventoryDescendents2",
            "FetchLibDescendents2",
            "FetchInventory2",
            "FetchLib2",
        };

        private Scene m_scene;
        private string m_publicUrl;
        private string[] m_controlUrls;
        private string m_token;
        private InventoryServiceRegistrar m_registrar;

        /// <summary>The capability ID registered for each circuit's Caps.</summary>
        private readonly Dictionary<Caps, UUID> m_capabilities = new Dictionary<Caps, UUID>();

        public string Name { get { return "InventoryServiceModule"; } }

        public Type ReplaceableInterface { get { return null; } }

        /// <summary>Whether the region is configured to use the service.</summary>
        public bool Enabled { get { return m_publicUrl != null; } }

        public void Initialize(IConfigSource source)
        {
            IConfig config = source.Configs[ConfigSection];
            string publicUrl = config?.GetString("public_url", String.Empty) ?? String.Empty;
            string controlUrls = config?.GetString("control_urls", String.Empty) ?? String.Empty;
            string token = config?.GetString("token", String.Empty) ?? String.Empty;

            List<string> controls = new List<string>();
            foreach (string url in controlUrls.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!String.IsNullOrWhiteSpace(url))
                    controls.Add(url.Trim());
            }

            if (String.IsNullOrWhiteSpace(publicUrl) || controls.Count == 0 || String.IsNullOrEmpty(token))
            {
                m_log.Warn("[INVENTORY SERVICE]: [InventoryService] public_url, control_urls and token are not all set. This region offers " +
                    "no inventory capabilities: viewers fetch inventory over UDP, and Firestorm 7 cannot create folders. The inventory " +
                    "service is required; see docs/inventory/api.md.");
                return;
            }

            m_publicUrl = publicUrl.Trim().TrimEnd('/');
            m_controlUrls = controls.ToArray();
            m_token = token;
        }

        public void AddRegion(Scene scene)
        {
            m_scene = scene;
        }

        public void RegionLoaded(Scene scene)
        {
            if (!Enabled)
                return;

            m_registrar = new InventoryServiceRegistrar(m_controlUrls, m_token);
            m_scene.EventManager.OnRegisterCaps += OnRegisterCaps;
            m_scene.EventManager.OnDeregisterCaps += OnDeregisterCaps;
            m_log.InfoFormat("[INVENTORY SERVICE]: {0} hands out the inventory service's capabilities at {1}", scene.RegionInfo.RegionName, m_publicUrl);
        }

        public void RemoveRegion(Scene scene)
        {
            if (m_registrar == null)
                return;

            m_scene.EventManager.OnRegisterCaps -= OnRegisterCaps;
            m_scene.EventManager.OnDeregisterCaps -= OnDeregisterCaps;
            m_registrar.Dispose();
            m_registrar = null;
        }

        public void Close()
        {
        }

        /// <summary>The URL a viewer is given for one of the service's capabilities.</summary>
        public static string CapabilityUrl(string publicUrl, UUID capability, string name)
        {
            return publicUrl + "/CAPS/INV/" + capability + "/" + name;
        }

        private void OnRegisterCaps(UUID agentID, Caps caps)
        {
            UUID capability = UUID.Random();

            // The secure session is the one the agent's circuit carries; the service needs it for an item update that names
            // an upload (ADR inventory/0002 point 9).
            UUID secureSession = UUID.Zero;
            OpenSim.Region.Framework.Connection.AvatarConnection connection = m_scene.ConnectionManager.GetConnection(agentID);
            if (connection != null && connection.CircuitData != null)
                secureSession = connection.CircuitData.SecureSessionID;

            foreach (string name in Served)
                caps.RegisterHandler(name, CapabilityUrl(m_publicUrl, capability, name));

            lock (m_capabilities)
                m_capabilities[caps] = capability;

            m_registrar.Register(capability, agentID, secureSession);
        }

        private void OnDeregisterCaps(UUID agentID, Caps caps)
        {
            UUID capability;
            lock (m_capabilities)
            {
                if (!m_capabilities.TryGetValue(caps, out capability))
                    return;
                m_capabilities.Remove(caps);
            }

            // Queued: this runs inside CapabilitiesModule's lock, and nothing is sent while a lock is held.
            m_registrar.Deregister(capability);
        }
    }
}
