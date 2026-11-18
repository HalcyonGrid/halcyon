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
using Microsoft.AspNetCore.Http;

namespace Halcyon.AdminApi
{
    /// <summary>
    /// The one error shape every route answers with: <c>{ "error": "code", "message": "..." }</c>. The code is stable and
    /// meant for programs; the message is for people and may change. Neither ever carries a token, a password, a hash or an
    /// exception's text.
    /// </summary>
    public sealed record ApiError(string Error, string Message)
    {
        public const string BadRequest = "bad_request";
        public const string Unauthorized = "unauthorized";
        public const string Forbidden = "forbidden";
        public const string NotFound = "not_found";
        public const string MethodNotAllowed = "method_not_allowed";
        public const string PayloadTooLarge = "payload_too_large";
        public const string UnsupportedMediaType = "unsupported_media_type";
        public const string TooManyRequests = "too_many_requests";
        public const string InternalError = "internal_error";
        public const string Unavailable = "unavailable";

        /// <summary>The error for a status code that a route or the framework set without writing a body.</summary>
        public static ApiError ForStatus(int status)
        {
            switch (status)
            {
                case StatusCodes.Status400BadRequest: return new ApiError(BadRequest, "The request is not one this route accepts.");
                case StatusCodes.Status401Unauthorized: return new ApiError(Unauthorized, "A valid bearer token is required.");
                case StatusCodes.Status403Forbidden: return new ApiError(Forbidden, "The token does not allow this.");
                case StatusCodes.Status404NotFound: return new ApiError(NotFound, "There is no such route.");
                case StatusCodes.Status405MethodNotAllowed: return new ApiError(MethodNotAllowed, "The route does not take this method.");
                case StatusCodes.Status413PayloadTooLarge: return new ApiError(PayloadTooLarge, "The request body is too large.");
                case StatusCodes.Status415UnsupportedMediaType: return new ApiError(UnsupportedMediaType, "The request body must be application/json.");
                case StatusCodes.Status429TooManyRequests: return new ApiError(TooManyRequests, "Too many requests; try again later.");
                case StatusCodes.Status500InternalServerError: return new ApiError(InternalError, "The server failed to answer; the error is in its log.");
                case StatusCodes.Status503ServiceUnavailable: return new ApiError(Unavailable, "The service is not available.");
                default: return new ApiError("http_" + status, "The request failed.");
            }
        }
    }

    /// <summary>The answer of <c>GET /v1/health</c>: <c>up</c> or <c>down</c>, and nothing else.</summary>
    public sealed record ApiHealth(string Status)
    {
        public const string Up = "up";
        public const string Down = "down";
    }

    /// <summary>The answer of <c>GET /v1/capabilities</c>: the route groups this process serves (<see cref="AdminApiRouteGroup.Names"/>).</summary>
    public sealed record ApiCapabilities(IReadOnlyList<string> Groups);
}
