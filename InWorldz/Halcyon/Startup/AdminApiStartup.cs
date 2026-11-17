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
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Consoles;
using OpenSim.Framework;
using OpenSim.Framework.Communications;

namespace OpenSim
{
    /// <summary>
    /// Hosts the admin API (ADR 0019, 0031) when <c>[AdminApi] enabled = true</c>; otherwise does nothing. The settings are
    /// checked when the step initializes, so a mistake stops start-up with its reason in the log, and the listener starts
    /// once every step has initialized. Once it exists, its token store backs the permission-change hook and the viewer
    /// login's throttle in this process (<see cref="AdminApiHosting"/>).
    /// </summary>
    public sealed class AdminApiStartup : IStartupStep, IDisposable
    {
        private AdminApiServer m_server;
        private Halcyon.Configuration.IConfig m_security;

        public void Initialize(OpenSimBase openSim)
        {
            m_security = openSim.ConfigSource.Source.Configs["Security"];
            m_server = AdminApiServer.FromConfig(openSim.ConfigSource.Source, RouteGroups(openSim, m_security), () => !openSim.Health.IsShuttingDown);
            AdminApiHosting.Attach(m_server, m_security,
                openSim.ConfigurationSettings.Standalone ? openSim.ConfigurationSettings.StandaloneUserSource : openSim.ConfigurationSettings.CoreConnectionString);
        }

        /// <summary>
        /// The route groups the simulator serves: <c>tokens</c> and <c>console</c> (this process's console) always; <c>auth</c> and the access
        /// routes (role templates, an account's scopes, who holds a scope) in
        /// standalone mode, where the accounts are this process's (in a grid they are the user server's, which serves
        /// <c>auth</c>, and a token from it works here when both share a RESP store).
        /// </summary>
        private static IEnumerable<AdminApiRouteGroup> RouteGroups(OpenSimBase openSim, Halcyon.Configuration.IConfig security)
        {
            List<AdminApiRouteGroup> groups = new List<AdminApiRouteGroup>();
            if (openSim.ConfigurationSettings.Standalone && openSim.CommunicationsManager?.UserAdminService is UserProfileManager users)
            {
                AdminApiSettings settings = AdminApiSettings.FromConfig(openSim.ConfigSource.Source);
                AdminAccounts accounts = AdminAccounts.From(users, AdminApiHosting.EstateRolesFrom(openSim.ConfigurationSettings.StandaloneUserSource),
                    AdminApiHosting.GrantsFrom(openSim.ConfigurationSettings.StandaloneUserSource));
                groups.Add(AuthRoutes.Group(new AdminLogin(accounts, settings, security)));
                groups.AddRange(AdminApiHosting.AccessGroups(accounts, openSim.ConfigurationSettings.StandaloneUserSource, users));
            }
            groups.Add(TokenRoutes.Group());
            if (MainConsole.Instance != null)
                groups.Add(ConsoleRoutes.Group(MainConsole.Instance));
            return groups;
        }

        public void PostInitialize()
        {
            m_server?.Start();
        }

        public void Dispose()
        {
            if (m_server != null)
                AdminApiHosting.Detach(m_security);
            m_server?.Dispose();
            m_server = null;
        }
    }
}
