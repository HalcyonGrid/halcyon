using Microsoft.Extensions.Logging.Abstractions;

namespace Halcyon.WireCompare
{
    /// <summary>
    /// LibreMetaverse has one static, process-wide logger (<c>LibreMetaverse.Logger</c>), which writes to standard output from a thread of its own. Its decoding errors carry the first bytes of the
    /// packet ("Zerodecoding error ... First 64 bytes: ..."), and a packet's bytes are a capture's content, so the tool gives the library a logger that discards everything, before the library is used.
    /// </summary>
    internal static class QuietLibrary
    {
        private static readonly object Lock = new object();
        private static bool _done;

        public static void Ensure()
        {
            lock (Lock)
            {
                if (_done)
                    return;
                _done = true;
                LibreMetaverse.Logger.SetLoggerFactory(NullLoggerFactory.Instance, "halcyon-wire");
            }
        }
    }
}
