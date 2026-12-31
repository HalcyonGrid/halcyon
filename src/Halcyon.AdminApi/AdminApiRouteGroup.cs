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
using System.Linq;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi
{
    /// <summary>
    /// One route group a process serves, under <c>/v1/&lt;name&gt;</c> (ADR 0019 point 1). The hosting process passes the
    /// groups it can serve to <see cref="AdminApiServer"/>; <c>GET /v1/capabilities</c> lists them. Nothing is discovered.
    /// </summary>
    public sealed class AdminApiRouteGroup
    {
        /// <summary>The groups ADR 0019 defines. A name outside this list is a programming error.</summary>
        public static readonly IReadOnlyList<string> Names = new[] { "auth", "tokens", "regions", "users", "role-templates", "scopes", "im", "process", "running-regions", "grid", "jobs", "events", "estates", "diagnostics", "names", "sign-up" };

        /// <param name="name">One of <see cref="Names"/>.</param>
        /// <param name="map">Maps the group's routes, relative to <c>/v1/&lt;name&gt;</c>.</param>
        /// <param name="owned">What the group's routes hold for as long as they serve (the log feed), disposed with the server, or when no server takes the group (the API is off); or null. It may be disposed more than once.</param>
        public AdminApiRouteGroup(string name, Action<RouteGroupBuilder> map, IDisposable owned = null)
        {
            if (!Names.Contains(name, StringComparer.Ordinal))
                throw new ArgumentException("\"" + name + "\" is not an admin API route group; the groups are " + String.Join(", ", Names) + ".", nameof(name));

            Name = name;
            Map = map ?? throw new ArgumentNullException(nameof(map));
            Owned = owned;
        }

        public string Name { get; }

        internal Action<RouteGroupBuilder> Map { get; }

        internal IDisposable Owned { get; }
    }
}
