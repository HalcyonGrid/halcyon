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
using System.Threading.Tasks;
using Halcyon.SharedStore;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// The control protocol, version 1, on the internal port (ADR inventory/0002 point 4): Aperture's ADDCAP and REMCAP with
    /// the shared token, plus the agent and the secure session on ADDCAP. Every route is a GET. Documented in
    /// docs/inventory/api.md. An incompatible change adds a route and keeps this one for a release. Any copy takes any call: it
    /// writes or deletes the registration in the store (ADR 0034) and answers 200, or 503 with Retry-After 5 while the store cannot
    /// be reached (nothing is kept by this copy alone; the region's next renewal repairs it).
    /// </summary>
    internal static class ControlEndpoints
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const string BasePath = "/CAPS/INV";

        /// <summary>What TEST answers: the protocol version.</summary>
        public const string TestReply = "OK 1";

        public static void Map(IEndpointRouteBuilder app, CapabilityRegistry registry, string token)
        {
            RouteGroupBuilder group = app.MapGroup(BasePath);

            group.MapGet("/TEST", () => Results.Text(TestReply));

            // Registers or renews. 200 also when already registered; 400 for a wrong token or a piece that is not a UUID.
            // The route values are read by name, so the configured token is never confused with the one in the path.
            group.MapGet("/ADDCAP/{token}/{cap}/{agent}/{session}", async (HttpContext context) =>
            {
                UUID capId, agentId, sessionId;
                if (!TokenMatches(context, token)
                    || !UUID.TryParse((string)context.Request.RouteValues["cap"], out capId)
                    || !UUID.TryParse((string)context.Request.RouteValues["agent"], out agentId)
                    || !UUID.TryParse((string)context.Request.RouteValues["session"], out sessionId)
                    || capId == UUID.Zero || agentId == UUID.Zero)
                {
                    return Refused(context);
                }

                try
                {
                    await registry.AddAsync(capId, agentId, sessionId);
                }
                catch (SharedStoreUnavailableException)
                {
                    return StoreOutage.Unavailable(context);
                }
                return Results.Ok();
            });

            // Removes. 200 also when not registered.
            group.MapGet("/REMCAP/{token}/{cap}", async (HttpContext context) =>
            {
                UUID capId;
                if (!TokenMatches(context, token) || !UUID.TryParse((string)context.Request.RouteValues["cap"], out capId))
                    return Refused(context);

                try
                {
                    await registry.RemoveAsync(capId);
                }
                catch (SharedStoreUnavailableException)
                {
                    return StoreOutage.Unavailable(context);
                }
                return Results.Ok();
            });
        }

        private static bool TokenMatches(HttpContext context, string token)
        {
            // Compared exactly, as in Aperture.
            return String.Equals((string)context.Request.RouteValues["token"], token, StringComparison.Ordinal);
        }

        private static IResult Refused(HttpContext context)
        {
            // Never the path: it carries the token.
            m_log.WarnFormat("[INVENTORY SERVER]: Refused a control call from {0}: a wrong token or a malformed ID", context.Connection.RemoteIpAddress);
            return Results.BadRequest();
        }
    }
}
