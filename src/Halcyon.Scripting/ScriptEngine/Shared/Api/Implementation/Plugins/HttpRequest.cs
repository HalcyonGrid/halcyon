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

using System;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.CoreModules.Scripting.HttpRequest;
using Halcyon.Scripting.Shared;
using Halcyon.Scripting.Interfaces;
using Halcyon.Scripting.Shared.Api;

namespace Halcyon.Scripting.Shared.Api.Plugins
{
    public class HttpRequest
    {
        public AsyncCommandManager m_CmdManager;

        public HttpRequest(AsyncCommandManager CmdManager)
        {
            m_CmdManager = CmdManager;
        }

        public void CheckHttpRequests()
        {
            if (m_CmdManager.m_ScriptEngine.World == null)
                return;

            IHttpRequestModule iHttpReq =
                m_CmdManager.m_ScriptEngine.World.RequestModuleInterface<IHttpRequestModule>();

            HttpRequestObject httpInfo = null;

            if (iHttpReq != null)
                httpInfo = (HttpRequestObject)iHttpReq.GetNextCompletedRequest();

            while (httpInfo != null)
            {
                //m_log.Debug("[AsyncLSL]:" + httpInfo.response_body + httpInfo.status);

                // Deliver data to prim's remote_data handler
                //
                // The metadata is [HTTP_BODY_TRUNCATED, the byte where the body was cut] when the server sent more than HTTP_BODY_MAXLENGTH, and empty otherwise.
                object[] metadata = httpInfo.TruncatedAt.HasValue
                    ? new object[] { (int)HttpRequestConstants.HTTP_METHOD /* the constant HTTP_BODY_TRUNCATED, 0 */, httpInfo.TruncatedAt.Value }
                    : new object[0];

                object[] resobj = new object[]
                {
                    httpInfo.ReqID.ToString(),
                    httpInfo.Status,
                    metadata,
                    httpInfo.ResponseBody
                };

                foreach (IScriptEngine e in m_CmdManager.ScriptEngines)
                {
                    if (e.PostObjectEvent(httpInfo.LocalID,
                            new EventParams("http_response",
                            resobj, new DetectParams[0])))
                        break;
                }
                httpInfo = (HttpRequestObject)iHttpReq.GetNextCompletedRequest();
            }
        }

        public void RemoveEvents(uint p, LibreMetaverse.UUID m_itemID)
        {
            //TODO: Does nothing yet. No provisions in http module to remove requests
        }
    }
}
