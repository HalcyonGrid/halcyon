using System.Net;
using System.Net.Sockets;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The one member of the integration tests' <c>ChildProcess</c> that the viewer tests' login translator, compiled into this project, uses: a free loopback TCP port. (The real class starts child
    /// processes and is not needed here.)
    /// </summary>
    internal static class ChildProcess
    {
        public static int FreeTcpPort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            try
            {
                return ((IPEndPoint)probe.LocalEndpoint).Port;
            }
            finally
            {
                probe.Stop();
            }
        }
    }
}
