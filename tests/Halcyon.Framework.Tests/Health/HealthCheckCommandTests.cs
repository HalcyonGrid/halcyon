using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;
using Halcyon.Framework.Health;

namespace Halcyon.Framework.Tests.Health
{
    [TestFixture]
    public class HealthCheckCommandTests
    {
        private HttpListener m_listener;
        private string m_url;
        private Func<HttpListenerContext, bool> m_respond;

        [SetUp]
        public void StartListener()
        {
            int port = FreePort();
            m_url = "http://127.0.0.1:" + port + "/";
            m_listener = new HttpListener();
            m_listener.Prefixes.Add(m_url);
            m_listener.Start();
            Thread thread = new Thread(Serve) { IsBackground = true };
            thread.Start();
        }

        [TearDown]
        public void StopListener()
        {
            m_listener.Close();
            Environment.SetEnvironmentVariable(HealthCheckCommand.UrlVariable, null);
        }

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private void Serve()
        {
            while (m_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = m_listener.GetContext(); }
                catch (Exception) { return; }

                try
                {
                    bool answered = m_respond == null || m_respond(context);
                    if (answered)
                        context.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is System.IO.IOException)
                {
                    // The client under test has already gone (a health check that stops reading once it has its answer): an unhandled exception here would crash the whole test host.
                }
            }
        }

        private static void Status(HttpListenerContext context, int code)
        {
            context.Response.StatusCode = code;
            // A 204 has no body: Windows' HttpListener throws ProtocolViolationException on the server thread (crashing the test host) if one is written.
            if (code == 204)
                return;

            byte[] body = Encoding.ASCII.GetBytes("{\"status\":\"x\"}");
            context.Response.OutputStream.Write(body, 0, body.Length);
        }

        [Test]
        public void ARequestIsRecognisedOnlyAsTheFirstArgument()
        {
            Assert.That(HealthCheckCommand.IsRequested(new[] { "--health-check" }), Is.True);
            Assert.That(HealthCheckCommand.IsRequested(new[] { "--health-check", "http://x/" }), Is.True);
            Assert.That(HealthCheckCommand.IsRequested(new[] { "--health-check=http://x/" }), Is.True);
            Assert.That(HealthCheckCommand.IsRequested(new[] { "-health-check" }), Is.True);
            Assert.That(HealthCheckCommand.IsRequested(new[] { "-background=true" }), Is.False);
            Assert.That(HealthCheckCommand.IsRequested(new string[0]), Is.False);
        }

        [Test]
        public void ExitsZeroOn200()
        {
            m_respond = c => { Status(c, 200); return true; };

            Assert.That(HealthCheckCommand.Run(new[] { "--health-check", m_url }), Is.EqualTo(0));
        }

        [Test]
        public void ExitsOneOn503()
        {
            m_respond = c => { Status(c, 503); return true; };

            Assert.That(HealthCheckCommand.Run(new[] { "--health-check", m_url }), Is.EqualTo(1));
        }

        [Test]
        public void ExitsOneOnAnythingButExactly200()
        {
            foreach (int code in new[] { 204, 301, 404, 500 })
            {
                m_respond = c => { Status(c, code); return true; };
                Assert.That(HealthCheckCommand.Run(new[] { "--health-check", m_url }), Is.EqualTo(1), code.ToString());
            }
        }

        [Test]
        public void ExitsOneWhenNothingIsListening()
        {
            string closed = "http://127.0.0.1:" + FreePort() + "/";

            Assert.That(HealthCheckCommand.Run(new[] { "--health-check", closed }), Is.EqualTo(1));
        }

        [Test]
        public void ExitsOneWhenTheServerNeverAnswers()
        {
            ManualResetEvent release = new ManualResetEvent(false);
            m_respond = c => { release.WaitOne(10000); return false; };

            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            bool healthy = HealthCheckCommand.Probe(m_url, TimeSpan.FromMilliseconds(500));
            watch.Stop();
            release.Set();

            Assert.That(healthy, Is.False);
            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)));
        }

        [Test]
        public void ARedirectIsNotFollowed()
        {
            // The target would answer 200: following the redirect would report healthy.
            m_respond = c =>
            {
                if (c.Request.RawUrl == "/elsewhere")
                    Status(c, 200);
                else
                {
                    c.Response.StatusCode = 302;
                    c.Response.RedirectLocation = m_url + "elsewhere";
                }
                return true;
            };

            Assert.That(HealthCheckCommand.Run(new[] { "--health-check", m_url }), Is.EqualTo(1));
        }

        [Test]
        public void NonHttpUrlsAreRejected()
        {
            string file = Path.GetTempFileName();
            try
            {
                Assert.That(HealthCheckCommand.Run(new[] { "--health-check", new Uri(file).AbsoluteUri }), Is.EqualTo(1));
                Assert.That(HealthCheckCommand.Run(new[] { "--health-check", "ftp://127.0.0.1/" }), Is.EqualTo(1));
                Assert.That(HealthCheckCommand.Run(new[] { "--health-check", "not a url" }), Is.EqualTo(1));
                Assert.That(HealthCheckCommand.Run(new[] { "--health-check", "" }), Is.EqualTo(1));
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Test]
        public void UrlsWithCredentialsAreRejectedWithoutBeingRequested()
        {
            int requests = 0;
            m_respond = c => { Interlocked.Increment(ref requests); Status(c, 200); return true; };

            string withCredentials = m_url.Replace("http://", "http://user:secret@");

            Assert.That(HealthCheckCommand.Run(new[] { "--health-check", withCredentials }), Is.EqualTo(1));
            Assert.That(requests, Is.EqualTo(0));
        }

        [Test]
        public void TheDefaultUrlComesFromTheEnvironment()
        {
            m_respond = c => { Status(c, 200); return true; };
            Environment.SetEnvironmentVariable(HealthCheckCommand.UrlVariable, m_url);

            Assert.That(HealthCheckCommand.Run(new[] { "--health-check" }), Is.EqualTo(0));
        }

        [Test]
        public void NoUrlAtAllIsUnhealthy()
        {
            Environment.SetEnvironmentVariable(HealthCheckCommand.UrlVariable, null);

            Assert.That(HealthCheckCommand.Run(new[] { "--health-check" }), Is.EqualTo(1));
        }

        [Test]
        public void NothingIsPrinted()
        {
            m_respond = c => { Status(c, 503); return true; };
            string withCredentials = m_url.Replace("http://", "http://user:secret@");

            TextWriter originalOut = System.Console.Out;
            TextWriter originalError = System.Console.Error;
            StringWriter captured = new StringWriter();
            System.Console.SetOut(captured);
            System.Console.SetError(captured);
            try
            {
                HealthCheckCommand.Run(new[] { "--health-check", m_url });
                HealthCheckCommand.Run(new[] { "--health-check", withCredentials });
                HealthCheckCommand.Run(new[] { "--health-check", "http://127.0.0.1:" + FreePort() + "/" });
            }
            finally
            {
                System.Console.SetOut(originalOut);
                System.Console.SetError(originalError);
            }

            Assert.That(captured.ToString(), Is.Empty);
        }
    }
}
