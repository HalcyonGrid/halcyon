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
 *     * Neither the name of the OpenSimulator Project nor the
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

using System.IO;
using System.Text;

namespace Halcyon.Framework.Servers.HttpServer
{
    public class RestStreamHandler : BaseStreamHandler
    {
        private RestMethod m_restMethod;

        public RestMethod Method
        {
            get { return m_restMethod; }
        }

        /// <summary>
        /// The most bytes of request body this handler reads; 0 (the default) reads whatever arrives, as every handler always has. A request that declares more, or that sends more than
        /// this without declaring it, is answered <c>413</c> without being read to the end. Set it on handlers that take a resident's document (the environment and settings capabilities do).
        /// </summary>
        public long MaxRequestBytes { get; set; }

        /// <summary>
        /// The bound for a capability handler that answers a <c>GET</c> (or any verb a viewer sends with no body) and reads nothing of it: no viewer's request has a body, so 1 KiB is far past any honest
        /// one, and a hostile body is <c>413</c>, unread, before the handler's own rate limit is ever asked.
        /// </summary>
        public const long BodylessRequestBytes = 1024;

        public RestStreamHandler(string httpMethod, string path, RestMethod restMethod)
            : this(httpMethod, path, restMethod, null, null) {}

        public RestStreamHandler(string httpMethod, string path, RestMethod restMethod, string name, string description)
            : base(httpMethod, path, name, description)
        {
            m_restMethod = restMethod;
        }

        /// <summary>
        /// Reads a request body as UTF-8 text, at most <paramref name="maxBytes"/> bytes of it. False, with nothing read past the limit, when the body declares (<paramref name="declaredLength"/>, -1 when
        /// it does not say) or turns out to have more.
        /// </summary>
        public static bool TryReadBounded(Stream stream, long declaredLength, long maxBytes, out string text)
        {
            text = null;
            if (!BinaryStreamHandler.TryReadBounded(stream, declaredLength, maxBytes, out byte[] data))
                return false;

            // As a StreamReader reads it: a byte order mark is not text.
            text = Encoding.UTF8.GetString(data, 0, data.Length).TrimStart('\uFEFF');
            return true;
        }

        public override byte[] Handle(string path, Stream request, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            string requestBody;
            if (MaxRequestBytes > 0)
            {
                if (!TryReadBounded(request, httpRequest.ContentLength, MaxRequestBytes, out requestBody))
                {
                    httpResponse.StatusCode = 413;
                    return new byte[0];
                }
            }
            else
            {
                StreamReader streamReader = new StreamReader(request, Encoding.UTF8);
                requestBody = streamReader.ReadToEnd();
                streamReader.Close();
            }

            string param = GetParam(path);
            string responseString = m_restMethod(requestBody, path, param, httpRequest, httpResponse);

            return Encoding.UTF8.GetBytes(responseString);
        }
    }
}
