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

namespace OpenSim
{
    /// <summary>
    /// Hosts the admin API (ADR 0019, 0031) when <c>[AdminApi] enabled = true</c>; otherwise does nothing. The settings are
    /// checked when the step initializes, so a mistake stops start-up with its reason in the log, and the listener starts
    /// once every step has initialized.
    /// </summary>
    public sealed class AdminApiStartup : IStartupStep, IDisposable
    {
        private AdminApiServer m_server;

        public void Initialize(OpenSimBase openSim)
        {
            m_server = AdminApiServer.FromConfig(openSim.ConfigSource.Source, RouteGroups(openSim), () => !openSim.Health.IsShuttingDown);
        }

        /// <summary>The route groups the simulator serves. None until the token store and the console routes exist (brief 10 stages 2 to 4).</summary>
        private static IEnumerable<AdminApiRouteGroup> RouteGroups(OpenSimBase openSim)
        {
            return Array.Empty<AdminApiRouteGroup>();
        }

        public void PostInitialize()
        {
            m_server?.Start();
        }

        public void Dispose()
        {
            m_server?.Dispose();
            m_server = null;
        }
    }
}
