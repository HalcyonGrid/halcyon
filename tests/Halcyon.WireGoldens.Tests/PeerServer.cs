using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// A peer on loopback that records what a Halcyon client sends (method, path, Content-Type, Authorization, the body bytes) and answers with bytes the test chose. It is what
    /// the grid servers look like to a region's client code.
    /// </summary>
    internal sealed class PeerServer : IDisposable
    {
        public sealed class Received
        {
            public string Method;
            public string Path;
            public string ContentType;
            public string Authorization;
            public byte[] Body;
        }

        private readonly HttpListener m_listener = new HttpListener();
        private readonly Task m_loop;
        private readonly object m_lock = new object();
        private byte[] m_answer;
        private int m_status = 200;

        public string BaseUrl { get; private set; }
        public System.Collections.Generic.List<Received> Calls { get; } = new System.Collections.Generic.List<Received>();

        public PeerServer(byte[] answer)
        {
            m_answer = answer;
            int port;
            using (TcpListener probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }
            BaseUrl = "http://127.0.0.1:" + port;
            m_listener.Prefixes.Add(BaseUrl + "/");
            m_listener.Start();
            m_loop = Task.Run(Loop);
        }

        public void Answer(byte[] answer, int status = 200)
        {
            lock (m_lock)
            {
                m_answer = answer;
                m_status = status;
            }
        }

        private void Loop()
        {
            while (m_listener.IsListening)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = m_listener.GetContext();
                }
                catch (Exception)
                {
                    return;
                }

                Received call = new Received
                {
                    Method = ctx.Request.HttpMethod,
                    Path = ctx.Request.RawUrl,
                    ContentType = ctx.Request.ContentType,
                    Authorization = ctx.Request.Headers["Authorization"],
                };
                using (MemoryStream copy = new MemoryStream())
                {
                    ctx.Request.InputStream.CopyTo(copy);
                    call.Body = copy.ToArray();
                }

                byte[] answer;
                int status;
                lock (m_lock)
                {
                    Calls.Add(call);
                    answer = m_answer;
                    status = m_status;
                }
                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "text/xml";
                ctx.Response.ContentLength64 = answer.Length;
                ctx.Response.OutputStream.Write(answer, 0, answer.Length);
                ctx.Response.Close();
            }
        }

        public void Dispose()
        {
            m_listener.Stop();
            m_listener.Close();
        }
    }
}
