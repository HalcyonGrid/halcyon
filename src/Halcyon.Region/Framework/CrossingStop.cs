using System.Diagnostics;

namespace Halcyon.Region.Framework
{
    /// <summary>
    /// How long the scripts of a crossed object, or of an attachment crossing with its avatar, had been stopped when the message that carries them was sent, and when the region entered received it:
    /// what that region needs to give a script its timers back (handoff brief 109, docs/crossings.md). The time is a <b>duration</b>, never a clock (no clock agrees between regions): the sender's
    /// milliseconds from the stop to the message being written, plus the region entered's own, from the receipt to the script's load, which <see cref="MillisecondsAt"/> adds. The time the message
    /// takes on the wire is in neither, and is the one part of the stop that is not counted.
    /// </summary>
    public readonly record struct CrossingStop(double SenderMilliseconds, long ReceivedTimestamp)
    {
        /// <summary>
        /// The stop a message carries, or null when it carries none (a message of a region that does not send it) or a value that cannot be a time (not a number, or negative): such a message
        /// behaves as one with no field, as before.
        /// </summary>
        public static CrossingStop? From(double? sent, long receivedTimestamp)
        {
            if (sent is double milliseconds && double.IsFinite(milliseconds) && milliseconds >= 0)
                return new CrossingStop(milliseconds, receivedTimestamp);
            return null;
        }

        /// <summary>The attachment at <paramref name="index"/> of the list the child agent update carries (parallel to its serialised attachments), or null when the update names none for it.</summary>
        public static CrossingStop? From(System.Collections.Generic.IReadOnlyList<double> sent, int index, long receivedTimestamp)
        {
            return sent != null && index >= 0 && index < sent.Count ? From(sent[index], receivedTimestamp) : null;
        }

        /// <summary>The milliseconds the scripts have been stopped at <paramref name="nowTimestamp"/> (<see cref="Stopwatch.GetTimestamp"/>): the sender's and the receiver's.</summary>
        public double MillisecondsAt(long nowTimestamp)
        {
            return SenderMilliseconds + Stopwatch.GetElapsedTime(ReceivedTimestamp, nowTimestamp).TotalMilliseconds;
        }
    }
}
