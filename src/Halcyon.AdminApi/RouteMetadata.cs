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
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Halcyon.AdminApi
{
    /// <summary>
    /// What every admin API route declares for the OpenAPI document (<c>/v1/openapi.json</c>): its error answers in the
    /// <see cref="ApiError"/> shape. A route's success type comes from its typed result (<c>TypedResults</c>).
    /// </summary>
    public static class RouteMetadata
    {
        /// <summary>Declares the <see cref="ApiError"/> answers a route can give: always 500, and the statuses listed.</summary>
        public static RouteHandlerBuilder ProducesApiErrors(this RouteHandlerBuilder route, params int[] statuses)
        {
            if (route == null)
                throw new ArgumentNullException(nameof(route));

            foreach (int status in statuses ?? Array.Empty<int>())
            {
                if (status != StatusCodes.Status500InternalServerError)
                    route.Produces<ApiError>(status, "application/json");
            }

            return route.Produces<ApiError>(StatusCodes.Status500InternalServerError, "application/json");
        }
    }
}
