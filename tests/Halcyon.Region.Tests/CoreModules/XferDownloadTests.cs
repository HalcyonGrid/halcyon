using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Agent.Xfer;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The region's side of an Xfer download (<see cref="XferModule.XferDownLoad"/>), the path a prim's contents list takes to a viewer that does not use the capability: windows of 8 packets of 1000 bytes,
    /// each acknowledged, the window sent again when no acknowledgement comes. The viewer here is LibreMetaverse's rule (its <c>AssetManager.SendXferPacketHandler</c>): it takes only the packet it expects
    /// next, and for any other acknowledges again the last one it took. What these pin: a file arrives whole, in order and once, with or without lost and reordered packets; a stalled transfer is finished by the
    /// window sent again, never cut short. A viewer test (<c>BigTaskInventoryTests</c>, 2026-11-30) once read the partly filled buffer of an aborted transfer as the file: 13 of 26 items.
    /// </summary>
    [TestFixture]
    public class XferDownloadTests
    {
        /// <summary>Records the packets the region sends; IClientAPI is implemented again so that this class's <c>SendXferPacket</c> is the one the interface calls.</summary>
        private sealed class RecordingClient : MockClientAPI, IClientAPI
        {
            public readonly Queue<(uint Packet, byte[] Data)> Sent = new Queue<(uint, byte[])>();
            public int Aborts;

            public new void SendXferPacket(ulong xferID, uint packet, byte[] data) { Sent.Enqueue((packet, data)); }

            public new void SendAbortXfer(ulong id, int result) { Aborts++; }
        }

        /// <summary>LibreMetaverse's viewer side of one download.</summary>
        private sealed class Viewer
        {
            public uint Expected;
            public byte[] File;
            public int Transferred;
            public bool Complete;

            /// <summary>Takes one packet; returns the packet number to acknowledge.</summary>
            public uint Receive(uint packetField, byte[] data)
            {
                uint number = packetField & 0x0FFFFFFF;
                if (number != Expected)
                    return Expected - 1;   // out of order or again: the last one taken is acknowledged again
                if (number == 0)
                {
                    int size = data[0] + (data[1] << 8) + (data[2] << 16) + (data[3] << 24);
                    File = new byte[size];
                    Buffer.BlockCopy(data, 4, File, 0, data.Length - 4);
                    Transferred += data.Length - 4;
                }
                else
                {
                    Buffer.BlockCopy(data, 0, File, 1000 * (int)number, data.Length);
                    Transferred += data.Length;
                }
                Expected++;
                if ((packetField & 0x80000000) != 0)
                    Complete = true;
                return number;
            }
        }

        // The size of the 26-item contents file of the viewer test: 18 packets, the last one of 903 bytes.
        private static byte[] File(int size = 17903)
        {
            byte[] data = new byte[size];
            new Random(26).NextBytes(data);
            return data;
        }

        /// <summary>Delivers what the region has sent, in order, except what <paramref name="lose"/> says is lost; each acknowledgement goes back at once. Returns true when the region says the transfer is done.</summary>
        private static bool Pump(XferModule.XferDownLoad download, RecordingClient client, Viewer viewer, Func<uint, bool> lose = null)
        {
            bool done = false;
            while (client.Sent.Count > 0)
            {
                (uint packet, byte[] data) = client.Sent.Dequeue();
                if (lose != null && lose(packet & 0x0FFFFFFF))
                    continue;
                uint ack = viewer.Receive(packet, data);
                if (ack != uint.MaxValue && download.AckPacket(ack))
                    done = true;
            }
            return done;
        }

        [Test]
        public void AFileArrivesWholeInOrder()
        {
            byte[] data = File();
            RecordingClient client = new RecordingClient();
            Viewer viewer = new Viewer();
            XferModule.XferDownLoad download = new XferModule.XferDownLoad("inventory_x.tmp", data, 1, client);

            download.StartSend();
            Assert.That(Pump(download, client, viewer), Is.True, "the region counts the transfer done");
            Assert.That(viewer.Complete, Is.True, "the last packet carries the end flag");
            Assert.That(viewer.Transferred, Is.EqualTo(data.Length));
            Assert.That(viewer.File, Is.EqualTo(data));
        }

        [Test]
        public void ALostPacketStallsTheTransferUntilTheWindowIsSentAgainAndThenTheWholeFileArrives()
        {
            byte[] data = File();
            RecordingClient client = new RecordingClient();
            Viewer viewer = new Viewer();
            XferModule.XferDownLoad download = new XferModule.XferDownLoad("inventory_x.tmp", data, 1, client);
            bool lost = false;

            download.StartSend();
            // Packet 9 is lost once: the viewer has 9000 bytes and acknowledges packet 8 again for every later one, which the region does not count.
            Assert.That(Pump(download, client, viewer, n => { if (n == 9 && !lost) { lost = true; return true; } return false; }), Is.False);
            Assert.That(viewer.Transferred, Is.EqualTo(9000), "stalled after packets 0 to 8, as the viewer test's aborted transfer was");

            // The region's timer finds no acknowledgement for 3 s and sends the window again.
            download.ResendCurrentWindow();
            Assert.That(Pump(download, client, viewer), Is.True);
            Assert.That(viewer.File, Is.EqualTo(data), "the whole file, not the first 9000 bytes");
        }

        [Test]
        public void TwoPacketsSwappedCostOneResendAndTheFileArrivesWhole()
        {
            byte[] data = File();
            RecordingClient client = new RecordingClient();
            Viewer viewer = new Viewer();
            XferModule.XferDownLoad download = new XferModule.XferDownLoad("inventory_x.tmp", data, 1, client);

            download.StartSend();
            // The first window, with packets 3 and 4 delivered the other way round (a viewer that handles packets on several threads can see them so).
            List<(uint, byte[])> window = client.Sent.ToList();
            client.Sent.Clear();
            (window[3], window[4]) = (window[4], window[3]);
            foreach ((uint packet, byte[] chunk) in window)
                client.Sent.Enqueue((packet, chunk));
            bool done = Pump(download, client, viewer);
            Assert.That(done, Is.False, "packet 4 came first and was dropped by the viewer, so the transfer waits");

            for (int retry = 0; retry < 8 && !done; retry++)
            {
                download.ResendCurrentWindow();
                done = Pump(download, client, viewer);
            }
            Assert.That(done, Is.True);
            Assert.That(viewer.File, Is.EqualTo(data));
        }

        [Test]
        public void AFileOfAnySizeAroundAPacketOrAWindowArrivesWhole([Values(0, 1, 999, 1000, 1001, 8000, 8001)] int size)
        {
            byte[] data = File(size);
            RecordingClient client = new RecordingClient();
            Viewer viewer = new Viewer();
            XferModule.XferDownLoad download = new XferModule.XferDownLoad("inventory_x.tmp", data, 1, client);

            download.StartSend();
            Assert.That(Pump(download, client, viewer), Is.True);
            Assert.That(viewer.File, Is.EqualTo(data));
        }
    }
}
