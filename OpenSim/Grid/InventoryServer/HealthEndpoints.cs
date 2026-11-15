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

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using OpenSim.Framework.Health;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// /health/live, /health/startup and /health/ready on the internal port: the same paths, status codes, content type
    /// and bodies as every other Halcyon process (<see cref="HealthResponse"/>, ADR 0028, AGENTS.md rule 10), GET and HEAD.
    /// No check looks at MySQL: an outage of the database must restart nothing (ADR inventory/0002 point 11).
    /// </summary>
    internal static class HealthEndpoints
    {
        public static void Map(IEndpointRouteBuilder app, HealthState health)
        {
            Map(app, HealthResponse.LivePath, HealthCheckKind.Live, health);
            Map(app, HealthResponse.StartupPath, HealthCheckKind.Startup, health);
            Map(app, HealthResponse.ReadyPath, HealthCheckKind.Ready, health);
        }

        private static void Map(IEndpointRouteBuilder app, string path, HealthCheckKind kind, HealthState health)
        {
            app.MapMethods(path, new[] { HttpMethods.Get, HttpMethods.Head }, async (HttpContext context) =>
            {
                bool healthy = health.Evaluate(kind);
                byte[] body = HealthResponse.Body(healthy);

                context.Response.StatusCode = HealthResponse.StatusCode(healthy);
                context.Response.ContentType = HealthResponse.ContentType;
                context.Response.ContentLength = body.Length;

                if (!HttpMethods.IsHead(context.Request.Method))
                    await context.Response.Body.WriteAsync(body);
            });
        }
    }
}
