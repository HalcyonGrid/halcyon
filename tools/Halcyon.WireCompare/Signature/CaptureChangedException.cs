using System;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>
    /// The two reads of a capture disagree: the file changed while it was reduced (something is still writing to it, or it was replaced). It is not an <see cref="InvalidOperationException"/> on purpose: the walk
    /// of a packet turns that into "a message that did not decode", and this must stop the run. The command line ends it with its own message, never a stack trace, and deletes the partial signature.
    /// </summary>
    internal sealed class CaptureChangedException : Exception
    {
        public CaptureChangedException()
            : base("The two reads of the capture disagree.")
        {
        }
    }
}
