using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework.Communications.Clients;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>The caller's side of the rider query (ADR 0048 point 4): the answer is read whole, in however many pieces the other region sends it, and bounded in time and in size.</summary>
    [TestFixture]
    public class RiderQueryClientTests
    {
        private const string Key = "a-real-grid-key-of-some-length";

        /// <summary>A region that answers with the given pieces of a chunked body, a pause between them.</summary>
        private static async Task<(int Status, string Body)> Ask(string[] pieces, int pauseMilliseconds, TimeSpan bound)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                Task server = Task.Run(async () =>
                {
                    using TcpClient accepted = await listener.AcceptTcpClientAsync();
                    using NetworkStream stream = accepted.GetStream();
                    byte[] buffer = new byte[8192];
                    string seen = "";
                    while (!seen.Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        int n = await stream.ReadAsync(buffer);
                        if (n <= 0)
                            return;
                        seen += Encoding.ASCII.GetString(buffer, 0, n);
                    }
                    await Write(stream, "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n");
                    foreach (string piece in pieces)
                    {
                        await Write(stream, piece.Length.ToString("x") + "\r\n" + piece + "\r\n");
                        await Task.Delay(pauseMilliseconds);
                    }
                    await Write(stream, "0\r\n\r\n");
                    await Task.Delay(100);
                });

                SimpleRegionInfo region = new SimpleRegionInfo(1000, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = (uint)port };
                (int, string) answer = await new RegionClient(Key).DoRiderQueryAsync(region, UUID.Random(), UUID.Random(), 1, bound);
                await Task.WhenAny(server, Task.Delay(1000));
                return answer;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static async Task Write(NetworkStream stream, string text)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(text));
            await stream.FlushAsync();
        }

        [Test]
        public async Task AnAnswerThatArrivesInPiecesIsReadWholeNotAsItsFirstPiece()
        {
            (int status, string body) = await Ask(new[] { "passed 10995116", "27776 caps-", "0123abcd" }, 150, TimeSpan.FromSeconds(5));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("passed 1099511627776 caps-0123abcd"), "a piece is not the answer");
        }

        [Test]
        public async Task AnAnswerThatNeverEndsIsCutAtItsBoundAndOneThatStallsIsGivenUpAtTheTime()
        {
            (int status, string body) = await Ask(new[] { new string('x', 600) }, 0, TimeSpan.FromSeconds(5));
            Assert.That(status, Is.EqualTo(200));
            Assert.That(body.Length, Is.LessThanOrEqualTo(256), "only the line is read, never more");

            (status, body) = await Ask(new[] { "pas", "sed 1 caps" }, 1500, TimeSpan.FromMilliseconds(400));
            Assert.That(status, Is.EqualTo(0), "no answer within the bound is no answer");
            Assert.That(body, Is.Null);
        }
    }
}
