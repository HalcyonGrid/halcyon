/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using log4net;
using LibreMetaverse;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework.Interfaces;

namespace Halcyon.Region.CoreModules.Scripting.HttpRequest
{
    public class HttpRequestObject : IServiceRequest
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private bool _finished = false;
        public bool Finished
        {
            get { return _finished; }
        }

        private int _HttpBodyMaxLength = 2048;
        public int HttpBodyMaxLength
        {
            get
            {
                return _HttpBodyMaxLength;
            }
            set
            {
                if ((value > 0) && (value <= 16384))
                    _HttpBodyMaxLength = value;
            }
        }

        // Parameter members and default values
        public string HttpMethod = "GET";
        public string HttpMIMEType = "text/plain;charset=utf-8";
        public int HttpTimeout;
        public bool HttpVerifyCert = true;
        public bool HttpVerboseThrottle = true;

        // Request info
        private UUID _itemID;
        public UUID ItemID
        {
            get { return _itemID; }
            set { _itemID = value; }
        }
        private uint _localID;
        public uint LocalID
        {
            get { return _localID; }
            set { _localID = value; }
        }

        public UUID SogID { get; set; }

        /// <summary>The region of the script that asked: the module is shared by the regions of a process, and the reply goes to that region's script engine (the engine of the region it was started in; a script's object may have crossed since, which the region left forwards).</summary>
        public UUID RegionID { get; set; }

        public DateTime Next;
        public string proxyurl;
        public string proxyexcepts;
        public string OutboundBody;
        private UUID _reqID;
        public UUID ReqID
        {
            get { return _reqID; }
            set { _reqID = value; }
        }


        /// <summary>The media ranges of <c>HTTP_ACCEPT</c>; when there are any, a response of another content type is a 415. Empty: any type is passed back.</summary>
        public List<string> AcceptTypes = new List<string>();

        /// <summary>Where the body was cut, in bytes, when the server sent more than <see cref="HttpBodyMaxLength"/>: the value of <c>HTTP_BODY_TRUNCATED</c> in the metadata of <c>http_response</c>. Null when the body is whole.</summary>
        public int? TruncatedAt;

        public HttpWebRequest Request;
        public string ResponseBody;
        public List<string> ResponseMetadata;
        public Dictionary<string, string> ResponseHeaders;
        public int Status;
        public string Url;

        public ulong RequestDuration {get; set;}

        public bool IsLowPriority { get; set; }

        /// <summary>A request that did not start and is answered at once, with the status and the problem-details body of <c>HTTP_EXTENDED_ERROR</c>.</summary>
        public static HttpRequestObject Failed(UUID reqId, UUID sogId, uint localId, UUID itemId, HttpFailure failure, UUID regionId = default)
        {
            return new HttpRequestObject
            {
                ReqID = reqId,
                SogID = sogId,
                RegionID = regionId,
                LocalID = localId,
                ItemID = itemId,
                Status = failure.Status,
                ResponseBody = HttpRequestOptions.ProblemDetails(failure),
                _finished = true,
            };
        }

        public void Process()
        {
            _finished = false;
            SendRequest();
        }

        // Supports http://httpwg.org/specs/rfc7233.html#byte.ranges
        // e.g. "range: bytes=200-299", or "range: bytes=300-" or "range: bytes=-99,100-199,200-"
        private void AddRequestRanges(string headerValue)
        {
            string temp = headerValue.Trim();
            if (temp.IndexOf("bytes", StringComparison.Ordinal) != 0)
                return;
            temp = temp.Remove(0, 5).Trim();
            if (temp.IndexOf("=", StringComparison.Ordinal) != 0)
                return;
            string remaining = temp.Remove(0, 1).Trim();
            int start, end;
            while (remaining.Length > 0)
            {
                string chunk;
                int pos = remaining.IndexOf(",", StringComparison.Ordinal);
                if (pos > 0)
                {
                    // more than one range
                    chunk = remaining.Substring(0, pos).Trim();
                    remaining = remaining.Remove(0, pos + 1).Trim();
                } else
                {
                    // just this one range
                    chunk = remaining;
                    remaining = String.Empty;
                }

                // chunk has one range in it
                pos = chunk.IndexOf("-", StringComparison.Ordinal);
                if (pos == 0)
                {
                    // no starting value
                    start = 0;
                } else
                {
                    start = Convert.ToInt32(chunk.Substring(0,pos));
                }
                temp = chunk.Substring(pos+1);
                if (temp.Length > 0)
                    end = Convert.ToInt32(temp);
                else // no end value
                    end = int.MaxValue;
                Request.AddRange(start,end);
            }
        }
        /*
         * TODO: More work on the response codes.  Right now
         * returning 200 for success or 499 for exception
         */

        public void SendRequest()
        {
            HttpWebResponse response = null;
            ulong requestStart = Util.GetLongTickCount();

            try
            {
                Request = (HttpWebRequest)WebRequest.Create(Url);
                Request.Method = HttpMethod;
                Request.ContentType = HttpMIMEType;
                Request.Timeout = HttpTimeout;
                Request.ReadWriteTimeout = HttpTimeout;

                // The certificate check is this request's own (handoff brief 123 item G5): with HTTP_VERIFY_CERT TRUE only a certificate the system trusts is accepted, and FALSE is the only way to accept every
                // certificate. It used to be a process-wide callback that read this header, which made every other HttpWebRequest of the region process open a connection of its own. The header still goes to the
                // script's server, as it always did; nothing reads it.
                OutsideCertificateCheck.Apply(Request, HttpVerifyCert);
                if (!HttpVerifyCert)
                {
                    Request.Headers.Add("NoVerifyCert", "true");
                }

                if (!string.IsNullOrEmpty(proxyurl))
                {
                    if (!string.IsNullOrEmpty(proxyexcepts))
                    {
                        string[] elist = proxyexcepts.Split(';');
                        Request.Proxy = new WebProxy(proxyurl, true, elist);
                    }
                    else
                    {
                        Request.Proxy = new WebProxy(proxyurl, true);
                    }
                }

                foreach (KeyValuePair<string, string> entry in ResponseHeaders)
                {
                    // There are some headers (like "user-agent") that cannot be set via the Headers member.
                    // See https://msdn.microsoft.com/en-us/library/system.net.httpwebrequest.headers%28v=vs.110%29.aspx
                    if (entry.Key.ToLowerInvariant().Equals("accept"))
                        Request.Accept = entry.Value;
                    else
                    if (entry.Key.ToLowerInvariant().Equals("content-length"))
                        Request.ContentLength = Convert.ToInt64(entry.Value);
                    else
                    if (entry.Key.ToLowerInvariant().Equals("content-type"))
                        Request.ContentType = entry.Value;
                    else
                    if (entry.Key.ToLowerInvariant().Equals("expect"))
                        Request.Expect = entry.Value;
                    else
                    if (entry.Key.ToLowerInvariant().Equals("host"))
                        Request.Host = entry.Value;
                    else
                    if (entry.Key.ToLowerInvariant().Equals("date"))
                        Request.Date = Convert.ToDateTime(entry.Value);
                    else
                    if (entry.Key.ToLowerInvariant().Equals("if-modified-since"))
                        Request.IfModifiedSince = Convert.ToDateTime(entry.Value);
                    else
                    if (entry.Key.ToLowerInvariant().Equals("range"))
                        AddRequestRanges(entry.Value);
                    else
                    if (entry.Key.ToLowerInvariant().Equals("user-agent"))
                        Request.UserAgent = entry.Value;
                    else
                    if (entry.Key.ToLowerInvariant().Equals("transfer-encoding"))
                    {
                        Request.SendChunked = true;
                        Request.TransferEncoding = entry.Value;
                    }
                    else
                    if (entry.Key.ToLowerInvariant().Equals("connection"))
                    {
                        string tempValue = entry.Value.ToLowerInvariant();
                        int pos = tempValue.IndexOf("keep-alive", StringComparison.Ordinal);
                        if (pos >= 0)
                        {
                            tempValue = tempValue.Remove(pos, 10).Trim();
                            Request.KeepAlive = true;
                        }
                        else
                        {
                            Request.KeepAlive = false;
                        }
                        Request.Connection = tempValue;
                    }
                    else
                        Request.Headers[entry.Key] = entry.Value;
                }

                // Encode outbound data
                if (!String.IsNullOrEmpty(OutboundBody))
                {
                    byte[] data = Encoding.UTF8.GetBytes(OutboundBody);

                    Request.ContentLength = data.Length;
                    using (Stream requestStream = Request.GetRequestStream())
                    {
                        requestStream.Write(data, 0, data.Length);
                        requestStream.Close();
                    }
                }

                response = (HttpWebResponse)Request.GetResponse();
                Status = (int)response.StatusCode;

                if (AcceptTypes.Count > 0 && !HttpRequestOptions.AcceptsContentType(AcceptTypes, response.ContentType))
                {
                    // The script said what it takes (HTTP_ACCEPT), and the server's answer is not that: it is not passed back.
                    Status = 415;
                    ResponseBody = "Unsupported or unknown Content-Type.";
                }
                else
                using (Stream responseStream = response.GetResponseStream())
                {
                    int readSoFar = 0;
                    int count = 0;
                    // One byte more than the limit, to tell a body that is exactly the limit from one that is longer.
                    byte[] buf = new byte[HttpBodyMaxLength + 1];

                    do
                    {
                        count = responseStream.Read(buf, readSoFar, buf.Length - readSoFar);
                        if (count > 0) readSoFar += count;
                    }
                    while (count > 0 && readSoFar < buf.Length);

                    int keep = readSoFar;
                    if (readSoFar > HttpBodyMaxLength)
                    {
                        // Cut at the limit, but not inside a character: back up to the start of the one the limit falls in (a continuation byte is 10xxxxxx), so the text ends whole.
                        keep = HttpBodyMaxLength;
                        while (keep > 0 && (buf[keep] & 0xC0) == 0x80)
                            keep--;
                        TruncatedAt = keep;
                    }

                    // The bytes are UTF-8 text.
                    ResponseBody = Encoding.UTF8.GetString(buf, 0, keep);
                }
            }
            catch (WebException e)
            {
                if (e.Status == WebExceptionStatus.ProtocolError)
                {
                    HttpWebResponse webRsp = (HttpWebResponse)e.Response;
                    Status = (int)webRsp.StatusCode;
                    ResponseBody = webRsp.StatusDescription;
                }
                else
                {
                    Status = (int)OSHttpStatusCode.ClientErrorJoker;
                    ResponseBody = e.Message;
                }
            }
            catch (Exception e)
            {
                Status = (int)OSHttpStatusCode.ClientErrorJoker;
                ResponseBody = e.Message;
                m_log.ErrorFormat("[HTTPREQUEST]: 499 - Exception on httprequest: {0}", e.ToString());
            }
            finally
            {
                if (response != null)
                    response.Close();

                RequestDuration = Util.GetLongTickCount() - requestStart;
            }

            _finished = true;
        }

        public void Stop()
        {
        }
    }
}
