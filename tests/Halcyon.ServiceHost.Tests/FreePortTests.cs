using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.IntegrationTests;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// <c>ChildProcess.FreeTcpPort</c> asked the operating system for a free port, closed the listener and returned the number, so the next call
    /// could be handed the same one again (an <c>Address already in use</c> in InventoryScaleTests, which asks twice in a row for a viewer
    /// port and an internal port). The helper is shared by every test project that starts processes.
    /// </summary>
    [TestFixture]
    public class FreePortTests
    {
        [Test]
        public void PortsAskedForOneAfterTheOtherAreNeverTheSame()
        {
            int[] ports = Enumerable.Range(0, 400).Select(_ => ChildProcess.FreeTcpPort()).ToArray();

            Assert.That(ports.Distinct().Count(), Is.EqualTo(ports.Length), "the same port was handed out twice");
        }

        [Test]
        public void SeveralPortsAskedForAtOnceAreDistinctAndEveryOneCanBeBoundAfterwards()
        {
            int[] ports = ChildProcess.FreeTcpPorts(40);

            Assert.That(ports, Has.Length.EqualTo(40));
            Assert.That(ports.Distinct().Count(), Is.EqualTo(40));
            foreach (int port in ports)
            {
                TcpListener listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
            }
        }

        [Test]
        public void PortsFromBothCallsNeverCollideWithEachOther()
        {
            int[] all = ChildProcess.FreeTcpPorts(30).Concat(Enumerable.Range(0, 30).Select(_ => ChildProcess.FreeTcpPort())).Concat(ChildProcess.FreeTcpPorts(30)).ToArray();

            Assert.That(all.Distinct().Count(), Is.EqualTo(all.Length));
        }

        [Test]
        public void ZeroPortsIsNone()
        {
            Assert.That(ChildProcess.FreeTcpPorts(0), Is.Empty);
            Assert.Throws<ArgumentOutOfRangeException>(() => ChildProcess.FreeTcpPorts(-1));
        }
    }
}
