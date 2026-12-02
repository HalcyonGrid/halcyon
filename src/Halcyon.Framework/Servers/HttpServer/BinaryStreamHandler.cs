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
    public delegate string BinaryMethod(byte[] data, string path, string param);
    public delegate string BinaryStreamMethod(Stream data, string path, string param, OSHttpRequest httpRequest, OSHttpResponse httpResponse);

    /// <summary>A handler of a body that also says the HTTP status to answer with (200 when it does not matter).</summary>
    public delegate (string Body, int Status) BinaryStatusMethod(byte[] data, string path, string param);

    public class BinaryStreamHandler : BaseStreamHandler
    {
        private BinaryMethod m_method;
        private BinaryStatusMethod m_statusMethod;
        private BinaryStreamMethod m_streamMethod;

        /// <summary>
        /// The most bytes of body a <see cref="BinaryMethod"/> handler reads; 0 (the default) reads whatever arrives. A request that declares more, or sends more than this without declaring it, is
        /// answered <c>413</c> without being read to the end. Set on handlers that take a resident's upload.
        /// </summary>
        public long MaxRequestBytes { get; set; }

        public BinaryStreamHandler(string httpMethod, string path, BinaryMethod binaryMethod)
            : this(httpMethod, path, binaryMethod, null, null) {}

        public BinaryStreamHandler(string httpMethod, string path, BinaryStreamMethod binaryMethod)
            : this(httpMethod, path, binaryMethod, null, null) { }

        public BinaryStreamHandler(string httpMethod, string path, BinaryMethod binaryMethod, string name, string description)
            : base(httpMethod, path, name, description)
        {
            m_method = binaryMethod;
        }

        public BinaryStreamHandler(string httpMethod, string path, BinaryStreamMethod binaryMethod, string name, string description)
            : base(httpMethod, path, name, description)
        {
            m_streamMethod = binaryMethod;
        }

        /// <summary>A handler of a (bounded, see <see cref="MaxRequestBytes"/>) body that chooses the status it answers with: a refusal the client should retry later is 503, not 200.</summary>
        public BinaryStreamHandler(string httpMethod, string path, BinaryStatusMethod statusMethod)
            : base(httpMethod, path, null, null)
        {
            m_statusMethod = statusMethod;
        }

        public override byte[] Handle(string path, Stream request, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            string param = GetParam(path);
            string responseString;

            if (m_method != null || m_statusMethod != null)
            {
                byte[] data;
                if (MaxRequestBytes > 0)
                {
                    if (!TryReadBounded(request, httpRequest?.ContentLength ?? -1, MaxRequestBytes, out data))
                    {
                        httpResponse.StatusCode = 413;
                        return new byte[0];
                    }
                }
                else
                {
                    data = ReadFully(request);
                }
                if (m_statusMethod != null)
                {
                    (string body, int status) = m_statusMethod(data, path, param);
                    if (status != 200 && httpResponse != null)
                        httpResponse.StatusCode = status;
                    responseString = body;
                }
                else
                {
                    responseString = m_method(data, path, param);
                }
            }
            else
            {
                responseString = m_streamMethod(request, path, param, httpRequest, httpResponse);
            }

            return Encoding.UTF8.GetBytes(responseString);
        }

        /// <summary>Reads at most <paramref name="maxBytes"/> bytes. False, having read no more than a chunk past the limit, when the body declares (<paramref name="declaredLength"/>, -1 for not said) or turns out to have more.</summary>
        public static bool TryReadBounded(Stream stream, long declaredLength, long maxBytes, out byte[] data)
        {
            data = null;
            if (declaredLength > maxBytes)
                return false;

            byte[] chunk = new byte[8192];
            using (MemoryStream buffer = new MemoryStream())
            {
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (buffer.Length + read > maxBytes)
                        return false;
                    buffer.Write(chunk, 0, read);
                }
                data = buffer.ToArray();
                return true;
            }
        }

        private static byte[] ReadFully(Stream stream)
        {
            byte[] buffer = new byte[1024];
            using (MemoryStream ms = new MemoryStream(1024*256))
            {
                while (true)
                {
                    int read = stream.Read(buffer, 0, buffer.Length);

                    if (read <= 0)
                    {
                        return ms.ToArray();
                    }

                    ms.Write(buffer, 0, read);
                }
            }
        }
    }
}
