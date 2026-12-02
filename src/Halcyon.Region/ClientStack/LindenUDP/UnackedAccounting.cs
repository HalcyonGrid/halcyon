using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.ClientStack.LindenUDP
{
    /// <summary>
    /// The unacknowledged-bytes accounting of one reliable packet (ADR 0038, <see cref="RegionMetrics"/>): what is added when it first goes
    /// out and what an acknowledgement takes off again. The one rule, in one place, so the two always agree.
    /// </summary>
    internal static class UnackedAccounting
    {
        /// <summary>
        /// A packet was sent. Counted once, the first time (a resend adds nothing), and the size that was counted is kept on the packet:
        /// <c>SendPacketFinal</c> appends pending acknowledgements to a resend too and sets <see cref="OutgoingPacket.DataSize"/> to the new
        /// length, so that is no longer the size that was added by the time the packet is acknowledged.
        /// </summary>
        public static void Sent(RegionMeasurements total, ref int clientBytes, OutgoingPacket packet, bool isReliable, bool isResend)
        {
            if (isReliable && !isResend)
            {
                packet.UnackedCounted = packet.DataSize;
                RegionMeasurements.AddUnacked(total, ref clientBytes, packet.UnackedCounted);
            }
        }

        /// <summary>A packet was acknowledged: exactly what was counted for it comes off, and only once.</summary>
        public static void Acked(RegionMeasurements total, ref int clientBytes, OutgoingPacket packet)
        {
            int counted = System.Threading.Interlocked.Exchange(ref packet.UnackedCounted, 0);
            if (counted != 0)
                RegionMeasurements.AddUnacked(total, ref clientBytes, -counted);
        }
    }
}
