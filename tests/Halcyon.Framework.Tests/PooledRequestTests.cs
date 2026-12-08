using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework.Communications.Clients;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <see cref="PooledRequest"/> stands where the senders had an <see cref="HttpWebRequest"/> (handoff brief 123 item G5), so each thing the senders relied on is held here against a listener on the loopback
    /// address: what is on the wire, what a 3xx and a 4xx are, what a refused connection and a slow answer are, and that the calls to one peer share a connection whatever their time-outs.
    /// </summary>
    [TestFixture]
    public class PooledRequestTests
    {
        private const string Key = "a-real-grid-key-of-some-length";

        /// <summary>A server that answers every request on a connection with <paramref name="reply"/> and keeps the requests it saw and the connections it accepted.</summary>
        private sealed class Peer : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly string _reply;
            private readonly int _delay;
            private int _connections;

            public Peer(string reply, int delayMilliseconds = 0)
            {
                _reply = reply;
                _delay = delayMilliseconds;
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = Task.Run(AcceptAsync);
            }

            public int Port { get; }

            public int Connections => Volatile.Read(ref _connections);

            public string Url(string path = "/x") => "http://127.0.0.1:" + Port + path;

            public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new System.Collections.Concurrent.ConcurrentQueue<string>();

            private async Task AcceptAsync()
            {
                while (true)
                {
                    TcpClient accepted;
                    try { accepted = await _listener.AcceptTcpClientAsync(); } catch (Exception) { return; }
                    Interlocked.Increment(ref _connections);
                    _ = Task.Run(async () =>
                    {
                        using (accepted)
                        using (NetworkStream stream = accepted.GetStream())
                        {
                            byte[] buffer = new byte[8192];
                            string seen = "";
                            while (true)
                            {
                                int read;
                                try { read = await stream.ReadAsync(buffer); } catch (Exception) { return; }
                                if (read == 0)
                                    return;
                                seen += Encoding.UTF8.GetString(buffer, 0, read);
                                int end = seen.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                                if (end < 0)
                                    continue;
                                int length = 0;
                                foreach (string line in seen.Substring(0, end).Split("\r\n"))
                                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                        length = int.Parse(line.Substring(15).Trim());
                                if (Encoding.UTF8.GetByteCount(seen.Substring(end + 4)) < length)
                                    continue;
                                Requests.Enqueue(seen);
                                seen = "";
                                if (_delay > 0)
                                    await Task.Delay(_delay);
                                try { await stream.WriteAsync(Encoding.UTF8.GetBytes(_reply)); } catch (Exception) { return; }
                            }
                        }
                    });
                }
            }

            public void Dispose()
            {
                _listener.Stop();
            }
        }

        private static string Ok(string body = "OK", string headers = "") => "HTTP/1.1 200 OK\r\n" + headers + "Content-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\n\r\n" + body;

        [Test]
        public void ARequestPutsOnTheWireWhatAnHttpWebRequestDid()
        {
            using Peer peer = new Peer(Ok());
            PooledRequest request = GridKeyRequest.Create(peer.Url("/agent/1/"), Key);
            request.Method = "POST";
            request.ContentType = "application/json";
            request.Headers["x-nonce-id"] = "7";
            using (Stream body = request.GetRequestStream())
                body.Write(Encoding.UTF8.GetBytes("{\"a\":1}"));

            using PooledResponse response = request.GetResponse();

            Assert.That(peer.Requests.TryPeek(out string seen), Is.True);
            Assert.That(seen, Does.StartWith("POST /agent/1/ HTTP/1.1\r\n"));
            Assert.That(seen, Does.Contain("Authorization: " + Util.GenerateHttpAuthorization(Key) + "\r\n"));
            Assert.That(seen, Does.Contain("x-nonce-id: 7\r\n"));
            Assert.That(seen, Does.Contain("Content-Type: application/json\r\n"));
            Assert.That(seen, Does.Contain("Content-Length: 7\r\n"));
            Assert.That(seen, Does.Contain("Connection: Keep-Alive\r\n"));
            Assert.That(seen, Does.EndWith("\r\n\r\n{\"a\":1}"));
        }

        [Test]
        public void ADeleteAndAGetCarryNoBodyAndAPostWithoutOneStatesAnEmptyLength()
        {
            using Peer peer = new Peer(Ok());
            foreach (string method in new[] { "DELETE", "GET", "POST" })
            {
                PooledRequest request = new PooledRequest(peer.Url());
                request.Method = method;
                request.GetResponse().Dispose();
            }

            string[] seen = peer.Requests.ToArray();
            Assert.That(seen[0], Does.StartWith("DELETE ").And.Not.Contain("Content-Length"));
            Assert.That(seen[1], Does.StartWith("GET ").And.Not.Contain("Content-Length"));
            Assert.That(seen[2], Does.StartWith("POST ").And.Contain("Content-Length: 0\r\n"));
        }

        [Test]
        public async Task TheAnswerIsReadWholeWithItsStatusHeadersAndContentType()
        {
            using Peer peer = new Peer(Ok("{\"ok\":true}", "Content-Type: application/json\r\nx-epoch: 9\r\n"));

            using PooledResponse response = await new PooledRequest(peer.Url()).GetResponseAsync();

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Headers["x-epoch"], Is.EqualTo("9"));
            Assert.That(response.ContentType, Does.StartWith("application/json"));
            Assert.That(new StreamReader(response.GetResponseStream()).ReadToEnd(), Is.EqualTo("{\"ok\":true}"));
        }

        [Test]
        public void AnAnswerOfFourHundredOrMoreIsAWebExceptionThatCarriesTheAnswer()
        {
            using Peer peer = new Peer("HTTP/1.1 404 Not Found\r\nContent-Length: 3\r\n\r\nnop");

            WebException e = Assert.Throws<WebException>(() => new PooledRequest(peer.Url()).GetResponse());

            Assert.That(e.Status, Is.EqualTo(WebExceptionStatus.ProtocolError));
            PooledResponse answer = e.Response as PooledResponse;
            Assert.That(answer, Is.Not.Null);
            Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(new StreamReader(answer.GetResponseStream()).ReadToEnd(), Is.EqualTo("nop"));
        }

        [Test]
        public void ARedirectIsTheAnswerAndIsNotFollowed()
        {
            using Peer elsewhere = new Peer(Ok());
            using Peer peer = new Peer("HTTP/1.1 302 Found\r\nLocation: " + elsewhere.Url() + "\r\nContent-Length: 0\r\n\r\n");

            using PooledResponse response = new PooledRequest(peer.Url()).GetResponse();

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Found));
            Assert.That(elsewhere.Requests, Is.Empty);
        }

        [Test]
        public void ARefusedConnectionIsAWebExceptionWithTheSocketErrorInsideAndSaysNothingIsAtTheAddress()
        {
            int port;
            using (TcpListener probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }

            WebException e = Assert.Throws<WebException>(() => new PooledRequest("http://127.0.0.1:" + port + "/").GetResponse());

            Assert.That(RegionClient.IsRegionNotAtAddress(e), Is.True);
            Assert.That(e.Status, Is.EqualTo(WebExceptionStatus.ConnectFailure));
        }

        [Test]
        public void AnAnswerThatDoesNotComeInTimeIsATimeout()
        {
            using Peer peer = new Peer(Ok(), delayMilliseconds: 2000);
            PooledRequest request = new PooledRequest(peer.Url());
            request.Timeout = 200;

            WebException e = Assert.Throws<WebException>(() => request.GetResponse());

            Assert.That(e.Status, Is.EqualTo(WebExceptionStatus.Timeout));
        }

        [Test]
        public void AnAsyncCallThatOutlastsItsMillisecondsIsCancelled()
        {
            using Peer peer = new Peer(Ok(), delayMilliseconds: 2000);

            Assert.That(async () => await new PooledRequest(peer.Url()).GetResponseAsync(200), Throws.InstanceOf<OperationCanceledException>());
        }

        [Test]
        public async Task AbortCancelsACallThatIsWaiting()
        {
            using Peer peer = new Peer(Ok(), delayMilliseconds: 2000);
            PooledRequest request = new PooledRequest(peer.Url());

            Task<PooledResponse> waiting = request.GetResponseAsync();
            await Task.Delay(100);
            request.Abort();

            WebException e = await Assert.ThrowsAsync<WebException>(async () => await waiting);
            Assert.That(e.Status, Is.EqualTo(WebExceptionStatus.RequestCanceled));
        }

        [Test]
        public async Task CallsWithDifferentTimeoutsAndMethodsToOnePeerShareOneConnection()
        {
            // An HttpWebRequest shares the runtime's client only while every request has the same time-outs, redirect and proxy settings: these did not.
            using Peer peer = new Peer(Ok());

            foreach ((string method, int timeout) in new[] { ("GET", 10000), ("POST", 15000), ("DELETE", 3000), ("GET", 100000), ("POST", 4000) })
            {
                PooledRequest request = new PooledRequest(peer.Url());
                request.Method = method;
                request.Timeout = timeout;
                request.ReadWriteTimeout = timeout;
                (await request.GetResponseAsync()).Dispose();
            }

            Assert.That(peer.Requests.Count, Is.EqualTo(5));
            Assert.That(peer.Connections, Is.EqualTo(1));
        }

        [Test]
        public void AnAnswerBodyThatStallsTimesOutOnTheSyncPathToo()
        {
            // The headers and part of the body arrive, then nothing: the sync path must stop at Timeout, not wait on the body (a measured 8 s with a Timeout of 1 s).
            using Peer peer = new Peer("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\npartial");
            PooledRequest request = new PooledRequest(peer.Url());
            request.Timeout = 1000;
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            Task<WebException> call = Task.Run(() => Assert.Throws<WebException>(() => request.GetResponse()));

            Assert.That(call.Wait(8000), Is.True, "the call returned");
            Assert.That(call.Result.Status, Is.EqualTo(WebExceptionStatus.Timeout));
            Assert.That(clock.ElapsedMilliseconds, Is.LessThan(4000));
        }

        [Test]
        public async Task AnAnswerBodyThatStallsTimesOutOnTheAsyncPathToo()
        {
            using Peer peer = new Peer("HTTP/1.1 200 OK\r\nContent-Length: 100\r\n\r\npartial");
            PooledRequest request = new PooledRequest(peer.Url());
            request.Timeout = 1000;

            WebException e = await Assert.ThrowsAsync<WebException>(async () => await request.GetResponseAsync());

            Assert.That(e.Status, Is.EqualTo(WebExceptionStatus.Timeout));
        }

        [Test]
        public async Task ADiscardedBodyIsReadButNotKeptAndTheConnectionIsReused()
        {
            using Peer peer = new Peer(Ok(new string('x', 5000)));

            for (int i = 0; i < 2; i++)
            {
                PooledRequest request = new PooledRequest(peer.Url());
                request.DiscardBody = true;
                using PooledResponse response = await request.GetResponseAsync();
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(response.ContentLength, Is.EqualTo(0), "nothing is kept");
            }

            Assert.That(peer.Connections, Is.EqualTo(1), "the body was read to its end, so the connection went back to the pool");
        }

        [Test]
        public async Task ANameOfAnyScriptGoesThroughTheChildAgentCall()
        {
            // The senders wrote the number of characters of the JSON body where its length in bytes was meant. The serializer writes a character outside ASCII as a \u escape, so the two were never different in
            // practice (checked: the body of a name with a diaeresis and kanji is ASCII); the senders write the bytes now, and this holds that a name of any script goes through whole.
            using Peer peer = new Peer(Ok("{\"success\":true,\"reason\":\"\"}"));
            SimpleRegionInfo region = new SimpleRegionInfo(1000, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = (uint)peer.Port };
            LibreMetaverse.UUID agent = LibreMetaverse.UUID.Random();
            AgentCircuitData circuit = new AgentCircuitData { AgentID = agent, FirstName = "Zo\u00eb\u65e5\u672c", LastName = "Resident", CapsPath = "caps", ClientVersion = "test" };

            var (success, _) = await new RegionClient(Key).DoCreateChildAgentCallAsync(region, circuit);

            Assert.That(success, Is.True);
            Assert.That(peer.Requests.TryPeek(out string seen), Is.True);
            string body = seen.Substring(seen.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4);
            Assert.That(body, Does.Contain("Zo\u00eb\u65e5\u672c").Or.Contain("Zo\\u00EB\\u65E5\\u672C"), "the whole body arrived");
            Assert.That(body, Does.EndWith("}"));
            StringAssert.Contains("Content-Length: " + Encoding.UTF8.GetByteCount(body), seen);
        }

        [Test]
        public void TheAddressMustBeAnHttpOne()
        {
            Assert.Throws<UriFormatException>(() => new PooledRequest("ftp://127.0.0.1/x"));
            Assert.Throws<UriFormatException>(() => new PooledRequest("not an address"));
        }
    }
}
