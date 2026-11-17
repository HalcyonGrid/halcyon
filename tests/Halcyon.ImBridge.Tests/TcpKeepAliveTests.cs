using System;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.ImBridge.Xmpp;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// TCP keep-alive on the XMPP stream's socket (brief 41 review fix 1): with the ping off by default nothing else notices a half-open connection (a silent network cut: the server's side keeps
    /// the connection and routes about half the phone's stanzas into it). Keep-alive probes make the kernel give the connection up after the keep-alive time plus interval times retries
    /// (30 + 10 x 3 = 60 seconds), and on Linux the user timeout (the same 60 seconds) covers data sent and never acknowledged. The options are read back from a real socket.
    /// </summary>
    [TestFixture]
    public class TcpKeepAliveTests
    {
        [Test]
        public void TheOptionsAreSetOnARealSocketAndReadBack()
        {
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                TcpKeepAlive.Apply(socket, TimeSpan.FromSeconds(30));

                Assert.That(Convert.ToInt32(socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive)), Is.Not.EqualTo(0));
                Assert.That((int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime), Is.EqualTo(30));
                Assert.That((int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval), Is.EqualTo(10));
                Assert.That((int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount), Is.EqualTo(3));
                if (OperatingSystem.IsLinux())
                    Assert.That((int)socket.GetSocketOption(SocketOptionLevel.Tcp, (SocketOptionName)18), Is.EqualTo(60000), "TCP_USER_TIMEOUT: the keep-alive time plus interval times retries, in milliseconds");
            }
        }

        [Test]
        public void ZeroLeavesTheSocketAsItWas()
        {
            using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                TcpKeepAlive.Apply(socket, TimeSpan.Zero);

                Assert.That(Convert.ToInt32(socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive)), Is.EqualTo(0));
            }
        }

        [Test]
        public void ASocketThatCannotTakeAnOptionDoesNotStopTheConnection()
        {
            Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.Dispose();

            Assert.DoesNotThrow(() => TcpKeepAlive.Apply(socket, TimeSpan.FromSeconds(30)), "an option that cannot be set is not a reason to stay disconnected");
        }

        [Test]
        public async Task ARunningStreamsSocketHasThemSet()
        {
            using (FakeXmppServer server = new FakeXmppServer("component-secret-for-the-tests", "avatars.example.test"))
            {
                ComponentStream stream = new ComponentStream(new ComponentOptions
                {
                    Host = "127.0.0.1", Port = server.Port, Domain = "avatars.example.test", ServerDomain = "example.test", Secret = "component-secret-for-the-tests",
                    TcpKeepAlive = TimeSpan.FromSeconds(30), PingInterval = TimeSpan.Zero,
                }, _ => Task.CompletedTask);
                using (CancellationTokenSource stop = new CancellationTokenSource())
                {
                    Task run = Task.Run(() => stream.RunAsync(stop.Token));
                    try
                    {
                        server.NextAuthenticated(TimeSpan.FromSeconds(10));
                        Socket socket = stream.CurrentSocket;
                        Assert.That(socket, Is.Not.Null);
                        Assert.That((int)socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime), Is.EqualTo(30));
                    }
                    finally
                    {
                        stop.Cancel();
                        await run;
                    }
                }
            }
        }

        [Test]
        public void TheSettingIsThirtyByDefaultZeroIsOffAndAnythingBetweenZeroAndFiveIsRefused()
        {
            Assert.That(new ImBridgeSettings().TcpKeepAliveSeconds, Is.EqualTo(30));

            ImBridgeSettings settings = ImBridgeContractTests.Valid();
            settings.TcpKeepAliveSeconds = 0;
            Assert.That(settings.Problems(), Is.Empty);
            settings.TcpKeepAliveSeconds = 3;
            Assert.That(settings.Problems().ToArray(), Has.Some.Contain("tcp_keepalive_seconds"));
            settings.TcpKeepAliveSeconds = 7200;
            Assert.That(settings.Problems().ToArray(), Has.Some.Contain("tcp_keepalive_seconds"));
            settings.TcpKeepAliveSeconds = 45;
            Assert.That(settings.Problems(), Is.Empty);

            ImBridgeSettings read = ImBridgeSettings.FromConfig(TomlConfigSource.Parse("[ImBridge]\ntcp_keepalive_seconds = 20\n", "imbridge.toml"));
            Assert.That(read.TcpKeepAliveSeconds, Is.EqualTo(20));
        }
    }
}
