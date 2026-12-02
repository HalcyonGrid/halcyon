using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace Halcyon.Testing
{
    /// <summary>
    /// Free TCP ports for tests. <c>mise run test</c> runs the test projects as parallel processes, so a test that binds a number it
    /// chose itself (9000, 9201 ...) collides with another project's test that chose the same one ("Address already in use").
    /// A test that listens asks for a port here instead and binds it at once.
    /// </summary>
    public static class TestPorts
    {
        private static readonly object s_gate = new object();
        private static readonly HashSet<int> s_handedOut = new HashSet<int>();

        /// <summary>
        /// A TCP port that was free on every local address when it was chosen and that this process has not handed out before. It is free
        /// only until something takes it, which is why a caller that must succeed binds it in a retry loop (<see cref="SceneHelper"/> does),
        /// and why this is a number from the operating system (the ephemeral range, which differs from one request to the next) and never
        /// one a test picked.
        /// </summary>
        public static ushort Free()
        {
            lock (s_gate)
            {
                for (int attempt = 0; attempt < 100; attempt++)
                {
                    // Any, not loopback: an HttpListener on "http://+:port/" binds every address.
                    TcpListener probe = new TcpListener(IPAddress.Any, 0);
                    probe.Start();
                    int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                    probe.Stop();

                    if (s_handedOut.Add(port))
                        return (ushort)port;
                }
            }

            throw new InvalidOperationException("No free TCP port could be found.");
        }
    }
}
