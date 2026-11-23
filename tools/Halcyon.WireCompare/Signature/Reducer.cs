using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Capture;
using Halcyon.WireCompare.Lludp;
using LibreMetaverse.Packets;

namespace Halcyon.WireCompare.Signature
{
    internal sealed class ReduceOptions
    {
        public string Scenario { get; init; }

        public string Grid { get; init; }

        public int Run { get; init; }

        /// <summary>The viewer's UDP port (Firestorm's ConnectionPort, default 13000): the side of a datagram using it is the viewer.</summary>
        public int Port { get; init; } = 13000;

        public string HalcyonCommit { get; init; } = "none";

        public string Viewer { get; init; } = "unknown";

        public string Tool { get; init; } = "halcyon-wire";

        public int MaxPackets { get; init; } = Limits.MaxPackets;

        public int MaxAliasSlots { get; init; } = Limits.MaxAliasSlots;

        /// <summary>Which numbers are written as values. The reviewed allowlist; only the tests that check the checks give another.</summary>
        internal NumberPolicy Policy { get; init; } = NumberPolicy.Default;
    }

    /// <summary>
    /// The only path from a capture to a signature (ADR 0041, "Security and privacy" point 3). It reads the datagrams, frames each as an LLUDP packet, and writes only what the closed schema
    /// of <see cref="SignatureFile"/> allows: names LibreMetaverse gave the messages, counts, sizes, times, numbers that are not on the denylist, aliases for ids, and the one chat line kept, a marker.
    /// </summary>
    internal static class Reducer
    {
        /// <summary>The marker channel (ADR 0041 decision 10: the ADR's number plus 7000).</summary>
        public const int MarkerChannel = 7041;

        // The \z and not $: a line ending in a newline is not a marker. Chat bytes are matched as ASCII, so nothing outside it can match.
        private static readonly Regex Marker = new Regex(@"^mark [a-z0-9-]{1,32}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static SignatureFile Reduce(Stream capture, ReduceOptions options)
        {
            ArgumentNullException.ThrowIfNull(capture);
            ArgumentNullException.ThrowIfNull(options);

            SignatureFile file = new SignatureFile();
            ReducerState state = new ReducerState(options.MaxAliasSlots, options.Policy);
            Dictionary<Endpoint, int> circuits = new Dictionary<Endpoint, int>();
            long? start = null;
            int decodeFailures = 0;
            int otherTraffic = 0;
            int overLimit = 0;
            int packets = 0;
            int viewerPort = options.Port;

            CaptureStats stats = CaptureReader.Read(capture, d =>
            {
                bool outbound;
                Endpoint remote;
                if (d.Source.Port == viewerPort && d.Destination.Port != viewerPort)
                {
                    outbound = true;
                    remote = d.Destination;
                }
                else if (d.Destination.Port == viewerPort && d.Source.Port != viewerPort)
                {
                    outbound = false;
                    remote = d.Source;
                }
                else
                {
                    otherTraffic++;
                    return;
                }

                if (packets >= options.MaxPackets)
                {
                    overLimit++;
                    return;
                }

                packets++;
                start ??= d.TimeMicros;
                if (!circuits.TryGetValue(remote, out int circuit))
                {
                    circuit = circuits.Count + 1;
                    circuits[remote] = circuit;
                }

                LludpPacket framed = LludpDecoder.Decode(d.Payload);
                if (framed.Message == null)
                    decodeFailures++;

                PacketRecord record = new PacketRecord
                {
                    T = d.TimeMicros - start.Value,
                    Dir = outbound ? "out" : "in",
                    Circuit = circuit,
                    Sequence = framed.Sequence,
                    Reliable = framed.Reliable,
                    Resent = framed.Resent,
                    Zerocoded = framed.Zerocoded,
                    Acks = framed.AppendedAcks.Length,
                    Size = d.Payload.Length,
                    Name = framed.Name,
                    Number = framed.Message == null ? framed.Number : null,
                };
                record.Acked.AddRange(framed.AppendedAcks);

                MarkerRecord marker = null;
                if (framed.Message != null)
                {
                    if (framed.Message is PacketAckPacket ack && ack.Packets != null)
                    {
                        foreach (PacketAckPacket.PacketsBlock b in ack.Packets)
                            record.Acked.Add(b.ID);
                    }

                    try
                    {
                        ShapeWalker.LearnRoles(framed.Message, outbound, state);
                        ShapeWalker.Walk(framed.Message, circuit, outbound, state, record);
                        if (outbound)
                            marker = MarkerIn(framed.Message, record.T);
                    }
                    catch (Exception e) when (e is InvalidCastException or NullReferenceException or IndexOutOfRangeException or ArgumentException or OverflowException or InvalidOperationException)
                    {
                        // A message the walk cannot read is recorded as one that did not decode: its name is not claimed and nothing of it is kept.
                        decodeFailures++;
                        record.Name = "?";
                        record.Number = framed.Number;
                        record.Shape.Clear();
                        record.Own = null;
                        marker = null;
                    }
                }

                file.Records.Add(record);
                if (marker != null)
                    file.Records.Add(marker);
            }, CaptureLimits.Default);

            state.Aliases.Resolve();

            SignatureHeader h = file.Header;
            h.Scenario = options.Scenario;
            h.Grid = options.Grid;
            h.Run = options.Run;
            h.Tool = options.Tool;
            h.Viewer = options.Viewer;
            h.HalcyonCommit = options.HalcyonCommit;
            file.StartMicros = start;
            h.Date = start.HasValue ? DateOf(start.Value) : "unknown";
            h.Packets = packets;
            h.Skipped = stats.Skipped;
            h.Fragments = stats.Fragments;
            h.DecodeFailures = decodeFailures;
            h.OtherCircuits = Math.Max(0, circuits.Count - 1);
            h.OtherTraffic = otherTraffic;
            h.OverLimit = overLimit;
            return file;
        }

        /// <summary>A marker line: chat from the viewer on the marker channel whose text matches <c>mark [a-z0-9-]{1,32}</c>. Every other chat, on any channel, is only a length.</summary>
        private static MarkerRecord MarkerIn(Packet message, long t)
        {
            if (message is not ChatFromViewerPacket chat || chat.ChatData.Channel != MarkerChannel)
                return null;
            byte[] text = chat.ChatData.Message;
            if (text == null || text.Length == 0 || text.Length > 64)
                return null;

            int length = text.Length;
            while (length > 0 && text[length - 1] == 0)
                length--;
            string line = Encoding.ASCII.GetString(text, 0, length);
            if (!Marker.IsMatch(line))
                return null;
            return new MarkerRecord { T = t, Name = line.Substring("mark ".Length) };
        }

        private static string DateOf(long micros)
        {
            // A crafted capture can carry any 64-bit stamp: outside what a date can hold, the date is unknown.
            long milliseconds = micros / 1000;
            if (milliseconds < 0 || milliseconds > 253_402_300_799_999L)
                return "unknown";
            return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}
