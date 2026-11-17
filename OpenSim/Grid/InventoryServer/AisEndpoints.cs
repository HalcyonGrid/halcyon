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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse.StructuredData;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// AISv3 on the viewer port: <c>/CAPS/INV/{cap}/InventoryAPIv3/...</c> and <c>/CAPS/INV/{cap}/LibraryAPIv3/...</c>, every
    /// method the viewers use (GET, POST, PUT, PATCH, DELETE and the non-standard COPY). The capability names the agent; the
    /// request is answered by <see cref="AisService"/>. A request the store cannot answer within a minute, or whose store
    /// fails, is 503 (ADR inventory/0002 points 10 and 11).
    /// </summary>
    public static class AisEndpoints
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public static readonly string[] Methods = { "GET", "POST", "PUT", "PATCH", "DELETE", "COPY" };

        /// <summary>A request not answered within this is 503 (ADR inventory/0002 point 11).</summary>
        public static TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(60);

        public static void Map(RouteGroupBuilder group, CapabilityRegistry registry, AisService ais)
        {
            foreach (bool library in new[] { false, true })
            {
                string name = library ? ViewerEndpoints.LibraryAisPath : ViewerEndpoints.AisPath;
                bool isLibrary = library;
                Func<HttpContext, Task<IResult>> route = context => Handle(context, registry, ais, isLibrary);
                group.MapMethods("/" + name + "/{**path}", Methods, route);
            }
        }

        private static async Task<IResult> Handle(HttpContext context, CapabilityRegistry registry, AisService ais, bool library)
        {
            (CapabilityGrant grant, IResult refusal) = await ViewerEndpoints.ResolveAsync(context, registry);
            if (grant == null)
                return refusal;

            byte[] bytes;
            using (MemoryStream buffer = new MemoryStream())
            {
                await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
                bytes = buffer.ToArray();
            }

            OSD body = null;
            if (bytes.Length > 0)
            {
                try
                {
                    body = OSDParser.Deserialize(bytes);
                }
                catch (Exception e)
                {
                    return Llsd(AisResult.Error(400, "The body is not LLSD: " + e.Message));
                }
            }

            string path = (string)context.Request.RouteValues["path"] ?? String.Empty;
            AisRequest request = new AisRequest
            {
                Method = context.Request.Method,
                AgentId = grant.AgentId,
                SecureSessionId = grant.SecureSessionId,
                Library = library,
                Path = path.Split('/', StringSplitOptions.RemoveEmptyEntries),
                Query = context.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString()),
                Body = body,
                Destination = context.Request.Headers["Destination"].ToString(),
            };

            Task<AisResult> work = Task.Run(() => ais.Handle(request));
            try
            {
                AisResult result = await work.WaitAsync(RequestTimeout, context.RequestAborted);
                return Llsd(result);
            }
            catch (TimeoutException)
            {
                m_log.WarnFormat("[AIS]: {0} {1} for {2} was not answered within {3} s", request.Method, path, grant.AgentId, RequestTimeout.TotalSeconds);
                _ = work.ContinueWith(t => { var unused = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                return Llsd(AisResult.Error(503, "The inventory store did not answer in time."));
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                // The store failed (it could not be reached, or a read threw): the viewer retries.
                m_log.ErrorFormat("[AIS]: {0} {1} for {2} failed: {3}", request.Method, path, grant.AgentId, e);
                return Llsd(AisResult.Error(503, "The inventory store could not be reached."));
            }
        }

        private static IResult Llsd(AisResult result)
        {
            byte[] bytes = OSDParser.SerializeLLSDXmlBytes(result.Body);
            ReadOnlyMemory<byte> content = ViewerEndpoints.WithoutByteOrderMark(bytes);
            return new LlsdResult(content, result.Status);
        }

        /// <summary>LLSD with a status code: <c>Results.Bytes</c> has no status.</summary>
        private sealed class LlsdResult : IResult
        {
            private readonly ReadOnlyMemory<byte> m_content;
            private readonly int m_status;

            public LlsdResult(ReadOnlyMemory<byte> content, int status)
            {
                m_content = content;
                m_status = status;
            }

            public async Task ExecuteAsync(HttpContext context)
            {
                context.Response.StatusCode = m_status;
                context.Response.ContentType = "application/llsd+xml";
                context.Response.ContentLength = m_content.Length;
                await context.Response.Body.WriteAsync(m_content, context.RequestAborted);
            }
        }
    }
}
