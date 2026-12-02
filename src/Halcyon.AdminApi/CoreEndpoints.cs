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
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi
{
    /// <summary>
    /// The two routes every process serves, unauthenticated: <c>GET /v1/health</c> (up or down, nothing more) and
    /// <c>GET /v1/capabilities</c> (the route groups this process serves, so a client knows where to go).
    /// </summary>
    internal static class CoreEndpoints
    {
        public const string Tag = "process";

        public static void Map(IEndpointRouteBuilder app, IReadOnlyList<string> groups, Func<bool> isUp)
        {
            RouteGroupBuilder v1 = app.MapGroup("/" + AdminApiServer.Version).WithTags(Tag);

            v1.MapGet("/health", Results<Ok<ApiHealth>, JsonHttpResult<ApiHealth>> () =>
                {
                    if (IsUp(isUp))
                        return TypedResults.Ok(new ApiHealth(ApiHealth.Up));
                    return TypedResults.Json(new ApiHealth(ApiHealth.Down), statusCode: StatusCodes.Status503ServiceUnavailable);
                })
                .WithName("getHealth")
                .WithSummary("Whether the API is up. Unauthenticated; says nothing else.")
                .Produces<ApiHealth>(StatusCodes.Status503ServiceUnavailable)
                .ProducesApiErrors();

            ApiCapabilities capabilities = new ApiCapabilities(groups);
            v1.MapGet("/capabilities", () => TypedResults.Ok(capabilities))
                .WithName("getCapabilities")
                .WithSummary("The route groups this process serves (auth, tokens, regions, users, process, running-regions, jobs, events, diagnostics, ...). Unauthenticated.")
                .ProducesApiErrors();
        }

        private static bool IsUp(Func<bool> isUp)
        {
            try
            {
                return isUp == null || isUp();
            }
            catch (Exception)
            {
                // A check that cannot answer is a process that is not up.
                return false;
            }
        }
    }
}
