/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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

using System.Collections.Generic;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Interfaces
{
    public enum HttpRequestConstants
    {
        HTTP_METHOD = 0,
        HTTP_MIMETYPE = 1,
        HTTP_BODY_MAXLENGTH = 2,
        HTTP_VERIFY_CERT = 3,
        HTTP_VERBOSE_THROTTLE = 4,
        HTTP_CUSTOM_HEADER = 5,
        HTTP_PRAGMA_NO_CACHE = 6,
        HTTP_USER_AGENT = 7,
        HTTP_ACCEPT = 8,
        HTTP_EXTENDED_ERROR = 9
    }

    public interface IHttpRequestModule
    {
        int OutstandingRequests { get; }
        float RequestQueueFreeSpacePercentage { get; }

        /// <param name="regionId">The region of the script that asks. The module is shared by the regions of a process and holds one queue of completed requests, so the request says which region's script is waiting for the answer (<see cref="HttpRequestObject.RegionID"/>).</param>
        UUID StartHttpRequest(UUID sogId, uint localID, UUID itemID, string url, string[] parameters, Dictionary<string, string> headers, string body, UUID regionId);

        /// <summary>
        /// As <see cref="StartHttpRequest(UUID, uint, UUID, string, string[], Dictionary{string, string}, string, UUID)"/>, and says whether a throttle refused the request.
        /// </summary>
        /// <param name="throttleNotice">One line naming the limit that was reached when a throttle refused the request and the options list leaves <c>HTTP_VERBOSE_THROTTLE</c> on (its default), for the script's
        /// debug channel; null when the request was not refused by a throttle or the option is off.</param>
        UUID StartHttpRequest(UUID sogId, uint localID, UUID itemID, string url, string[] parameters, Dictionary<string, string> headers, string body, UUID regionId, out string throttleNotice)
        {
            throttleNotice = null;
            return StartHttpRequest(sogId, localID, itemID, url, parameters, headers, body, regionId);
        }

        /// <summary>
        /// A request the script engine found wrong before it could start one (an option with no value, an option that is not a number): the null key, or, when the list asks for <c>HTTP_EXTENDED_ERROR</c>,
        /// a key and an <c>http_response</c> with status 472 and <paramref name="detail"/>.
        /// </summary>
        UUID FailHttpRequest(UUID sogId, uint localID, UUID itemID, string[] parameters, string detail, UUID regionId);

        void StopHttpRequest(uint m_localID, UUID m_itemID);
        IServiceRequest GetNextCompletedRequest();
    }
}
