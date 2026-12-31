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
using System.Linq;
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

        /// <summary>Whether the engine's region has a prim of this local id that holds the script (local ids are each region's own).</summary>
        private static bool HoldsScript(IScriptEngine engine, uint localId, LibreMetaverse.UUID itemId)
        {
            try
            {
                return engine.World?.SceneGraph.GetPrimByLocalId(localId)?.Inventory.GetInventoryItem(itemId) != null;
            }
            catch (Exception)
            {
                return false;   // an engine whose region is gone holds nothing
            }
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

                // The module is shared by the regions of the process and holds one queue of completed requests, which the first engine's poller reads: the reply goes to the engine of the region the request was
                // made in (a script's object may have crossed since: that region forwards it). A request that names no region (or one that is gone from this process) is offered to each engine in turn, as it always
                // was, until one takes it (the prim is in its scene).
                EventParams reply = new EventParams("http_response", resobj, new DetectParams[0]);
                IScriptEngine[] engines = m_CmdManager.ScriptEngines;
                IScriptEngine own = httpInfo.RegionID == LibreMetaverse.UUID.Zero ? null : engines.FirstOrDefault(e => e.World != null && e.World.RegionInfo.RegionID == httpInfo.RegionID);
                if (own == null)
                {
                    // local ids are each region's own: the region that has a prim of this id holding the requesting script is the one
                    uint localId = httpInfo.LocalID;
                    LibreMetaverse.UUID itemId = httpInfo.ItemID;
                    own = engines.FirstOrDefault(e => HoldsScript(e, localId, itemId));
                }
                if (own != null)
                {
                    own.PostReplyEvent(httpInfo.LocalID, httpInfo.ItemID, reply);
                }
                else
                {
                    foreach (IScriptEngine e in engines)
                    {
                        if (e.PostReplyEvent(httpInfo.LocalID, LibreMetaverse.UUID.Zero, reply))
                            break;
                    }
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
