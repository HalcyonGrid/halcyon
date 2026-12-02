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
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.SharedStore;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// The capability URLs viewers are given, on the viewer port: <c>/CAPS/INV/{capability}/{name}</c> (ADR inventory/0002
    /// point 2). The capability ID is the secret; it maps to the agent every request acts as. An unknown or expired one is
    /// 404.
    ///
    /// Served: the four fetch capabilities moved from the region, and AISv3 under <see cref="AisPath"/> and
    /// <see cref="LibraryAisPath"/> (<see cref="AisEndpoints"/>).
    /// </summary>
    public static class ViewerEndpoints
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const string BasePath = "/CAPS/INV";

        public const string FetchInventoryDescendents2 = "FetchInventoryDescendents2";
        public const string FetchLibDescendents2 = "FetchLibDescendents2";
        public const string FetchInventory2 = "FetchInventory2";
        public const string FetchLib2 = "FetchLib2";

        /// <summary>Where AISv3 is served for a capability: <c>/CAPS/INV/{cap}/InventoryAPIv3/...</c>.</summary>
        public const string AisPath = "InventoryAPIv3";

        /// <summary>Where the library's AISv3 is served: <c>/CAPS/INV/{cap}/LibraryAPIv3/...</c>.</summary>
        public const string LibraryAisPath = "LibraryAPIv3";

        /// <summary>How long a fetch waits for one of its capability's two slots before it is answered 504, as in the region.</summary>
        public static readonly TimeSpan FetchQueueTimeout = TimeSpan.FromSeconds(60);

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static void Map(IEndpointRouteBuilder app, CapabilityRegistry registry, FetchCapabilities fetch, AisService ais)
        {
            RouteGroupBuilder group = app.MapGroup(BasePath + "/{cap}");
            AisEndpoints.Map(group, registry, ais);

            Func<CapabilityGrant, string, byte[]> descendents = (grant, body) => fetch.FetchInventoryDescendentsRequest(body, grant.AgentId, grant.Failures);
            MapFetch(group, FetchInventoryDescendents2, registry, descendents);
            MapFetch(group, FetchLibDescendents2, registry, descendents);
            MapFetch(group, FetchInventory2, registry, (grant, body) => Utf8.GetBytes(fetch.FetchInventoryRequest(body, grant.AgentId, grant.Failures)));
            MapFetch(group, FetchLib2, registry, (grant, body) => Utf8.GetBytes(fetch.FetchLibraryRequest(body, grant.AgentId)));
        }

        private static void MapFetch(RouteGroupBuilder group, string name, CapabilityRegistry registry, Func<CapabilityGrant, string, byte[]> handler)
        {
            // A Func, not a RequestDelegate, so the IResult it returns is written to the response.
            Func<HttpContext, Task<IResult>> route = context => Fetch(context, registry, handler);
            group.MapPost("/" + name, route);
        }

        /// <summary>
        /// The grant a request's capability names, or the answer to give when there is none: 404 for one that is unknown, expired or not a
        /// UUID, and 503 with Retry-After 5 while the shared store cannot be reached and this copy has nothing cached for it (a 404 would
        /// tell the viewer the capability is gone; a 503 makes its background fetch try again).
        /// </summary>
        internal static async Task<(CapabilityGrant Grant, IResult Refusal)> ResolveAsync(HttpContext context, CapabilityRegistry registry)
        {
            if (!UUID.TryParse((string)context.Request.RouteValues["cap"], out UUID capId))
                return (null, Results.NotFound());

            try
            {
                CapabilityGrant grant = await registry.FindAsync(capId);
                return grant == null ? (null, Results.NotFound()) : (grant, null);
            }
            catch (SharedStoreUnavailableException)
            {
                return (null, StoreOutage.Unavailable(context));
            }
            catch (RegistryBusyException)
            {
                return (null, StoreOutage.Busy(context));
            }
        }

        private static async Task<IResult> Fetch(HttpContext context, CapabilityRegistry registry, Func<CapabilityGrant, string, byte[]> handler)
        {
            (CapabilityGrant grant, IResult refusal) = await ResolveAsync(context, registry);
            if (grant == null)
                return refusal;

            string body;
            using (StreamReader reader = new StreamReader(context.Request.Body, Encoding.UTF8))
                body = await reader.ReadToEndAsync(context.RequestAborted);

            // Two at a time per capability, waiting at most a minute, as the region's per-agent pool did (504 after that).
            if (!await grant.FetchSlots.WaitAsync(FetchQueueTimeout, context.RequestAborted))
            {
                m_log.WarnFormat("[INVENTORY SERVER]: A fetch for {0} waited {1} s for its turn and was not processed", grant.AgentId, FetchQueueTimeout.TotalSeconds);
                return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
            }

            byte[] reply;
            try
            {
                reply = await Task.Run(() => handler(grant, body), context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[INVENTORY SERVER]: A fetch for {0} threw an exception: {1}", grant.AgentId, e);
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            }
            finally
            {
                grant.FetchSlots.Release();
            }

            return Results.Bytes(WithoutByteOrderMark(reply), "application/llsd+xml");
        }

        /// <summary>
        /// The LLSD without a UTF-8 byte-order mark: the region's FetchInventoryDescendents2 sent one, which viewers read
        /// through and LibreMetaverse does not (ADR inventory/0002 point 10). The one difference from the region.
        /// </summary>
        public static ReadOnlyMemory<byte> WithoutByteOrderMark(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return new ReadOnlyMemory<byte>(bytes, 3, bytes.Length - 3);
            return bytes;
        }
    }
}
