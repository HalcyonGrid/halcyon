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

using System;
using System.IO;
using System.Net;
using System.Text;
using System.Xml;
using System.Reflection;
using log4net;
using XmlRpcCore;
using System.IO.Compression;

namespace Halcyon.Framework.Servers.HttpServer
{
    public delegate XmlRpcResponse XmlRpcMethod(XmlRpcRequest request, IPEndPoint client);

    public class XmlRpcStreamHandler : BaseStreamHandler
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private XmlRpcMethod m_xmlrpcMethod;

        public XmlRpcStreamHandler(string httpMethod, string path, XmlRpcMethod xmlrpcMethod) : base(httpMethod, path)
        {
            m_xmlrpcMethod = xmlrpcMethod;
        }
        
        public XmlRpcMethod Method
        {
            get { return m_xmlrpcMethod; }
        }

        /// <summary>The fault text of a method that threw: the same short message for every handler and every exception. The exception goes to the log, never to the caller.</summary>
        public const string InternalErrorFaultString = "Internal error";

        /// <summary>
        /// Decides from the request's headers alone, before the body is read (handoff brief 64 stage a): false answers <c>401</c> and the handler never runs. Null accepts every request.
        /// The interregion handlers use it for the grid key.
        /// </summary>
        public Func<System.Collections.Specialized.NameValueCollection, bool> Authorize { get; set; }

        /// <summary>
        /// The most bytes of body the handler reads, <see cref="BaseHttpServer.DefaultBodyBytes"/> (1 MiB) unless set: the grid, user and messaging servers' methods never take more, and a handler
        /// with no bound let any caller make the process buffer any amount. 0 reads whatever arrives. A request that declares more, or sends more without declaring it,
        /// is answered <c>413</c> without being read to the end. Checked after <see cref="Authorize"/>.
        /// </summary>
        public long MaxRequestBytes { get; set; } = BaseHttpServer.DefaultBodyBytes;

        public override byte[] Handle(string path, Stream request, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            XmlRpcRequest xmlRpcRequest = null;
             XmlRpcResponse xmlRpcResponse = null;
            string requestBody = null;
            byte[] response;

            if (Authorize != null && !Authorize(httpRequest.Headers))
            {
                m_log.WarnFormat("[XMLRPC STREAM HANDLER]: {0} from untrusted peer {1}: refused before its body was read", httpRequest.Url.AbsolutePath, httpRequest.RemoteIPEndPoint);
                httpResponse.StatusCode = 401;
                httpResponse.ContentType = "text/plain";
                return new byte[0];
            }

            if (MaxRequestBytes > 0)
            {
                if (!RestStreamHandler.TryReadBounded(request, httpRequest.ContentLength, MaxRequestBytes, out requestBody))
                {
                    m_log.WarnFormat("[XMLRPC STREAM HANDLER]: {0} from {1}: body over {2} bytes, refused unread", httpRequest.Url.AbsolutePath, httpRequest.RemoteIPEndPoint, MaxRequestBytes);
                    httpResponse.StatusCode = 413;
                    httpResponse.ContentType = "text/plain";
                    return new byte[0];
                }
            }
            else
            {
                Encoding encoding = Encoding.UTF8;
                StreamReader streamReader = new StreamReader(request, encoding);
                requestBody = streamReader.ReadToEnd();
                streamReader.Close();
            }

            try
            {
                xmlRpcRequest = XmlRpcWire.DeserializeRequest(requestBody);
            }
            catch (XmlException e)
            {
                // Never the body: it can carry a key or a password.
                m_log.ErrorFormat("[XMLRPC STREAM HANDLER]: XmlRpc request from {0} failed to deserialize ({1} characters): {2}", httpRequest.RemoteIPEndPoint, requestBody.Length, e.Message);
                xmlRpcRequest = null;
            }

            if (xmlRpcRequest != null)
            {
                string methodName = xmlRpcRequest.MethodName;
                    
                if (methodName != null)
                {
                    xmlRpcRequest.AddParam(httpRequest.RemoteIPEndPoint); // Param[1]
                    xmlRpcRequest.AddParam(httpRequest.Url);              // Param[2]
                    xmlRpcRequest.AddParam(getForwardedFor(httpRequest)); // Param[3]                        
                        
                    try
                    {
                        xmlRpcResponse = m_xmlrpcMethod(xmlRpcRequest, httpRequest.RemoteIPEndPoint);
                    }
                    catch(Exception e)
                    {
                        // The exception, with the caller's address, goes to the log; the caller gets a fixed message and never an exception's text or stack (handoff brief 64 stage a).
                        m_log.ErrorFormat("[XMLRPC STREAM HANDLER]: Requested method [{0}] from {1} threw exception: {2}", methodName, httpRequest.RemoteIPEndPoint.Address, e);

                        // if the registered XmlRpc method threw an exception, we pass a fault-code along
                        xmlRpcResponse = new XmlRpcResponse();

                        // Code probably set in accordance with http://xmlrpc-epi.sourceforge.net/specs/rfc.fault_codes.php
                        xmlRpcResponse.SetFault(-32603, InternalErrorFaultString);
                    }
                }
                else
                {
                    xmlRpcResponse = new XmlRpcResponse();
            
                    // Code set in accordance with http://xmlrpc-epi.sourceforge.net/specs/rfc.fault_codes.php
                    xmlRpcResponse.SetFault(
                        XmlRpcErrorCodes.SERVER_ERROR_METHOD,
                        String.Format("Requested method [{0}] not found", methodName));
                }
            
                response = XmlRpcWire.SerializeToUtf8(xmlRpcResponse);
                httpResponse.ContentType = "text/xml";
            }
            else
            {    
                response = Encoding.UTF8.GetBytes("Not found");
                    
                httpResponse.ContentType = "text/plain";
                httpResponse.StatusCode = 404;
                httpResponse.StatusDescription = "Not Found";
                httpResponse.ProtocolVersion = new System.Version("1.0");
        
                m_log.ErrorFormat(
                    "[XMLRPC STREAM HANDLER]: Handler not found for http request {0} {1}",
                    httpRequest.HttpMethod, httpRequest.Url.PathAndQuery);
            }

            httpResponse.ContentLength64 = response.LongLength;
            httpResponse.ContentEncoding = Encoding.UTF8;                  
            httpResponse.SendChunked = false;

            return (response);
        }

        private static string getForwardedFor(OSHttpRequest httpRequest)
        {
            string xff = "X-Forwarded-For";
            string xfflower = xff.ToLowerInvariant();

            foreach (string s in httpRequest.Headers.AllKeys)
            {
                if ((s != null) && s.Equals(xfflower))
                {
                    xff = xfflower;
                    break;
                }
            }

            return (xff);
        }

    }
}
