using System;

namespace Halcyon.ImBridge.Offline
{
    /// <summary>An instant message as a region's offline module posts it (<c>GridInstantMessage</c>, the XML <c>XmlSerializer</c> writes), reduced to what the bridge reads.</summary>
    internal sealed record SavedIm(Guid FromAgentId, string FromAgentName, Guid ToAgentId, byte Dialog, bool FromGroup, string Message, Guid ImSessionId);

    /// <summary>
    /// Placeholder so the parser tests compile and fail for the right reason (brief 41 stage 1 item 4: tests first). Replaced by the real parser in the next commit.
    /// </summary>
    internal static class GridImXml
    {
        public const int MaxBodyBytes = 65536;

        public static bool TryParse(byte[] body, out SavedIm im)
        {
            throw new NotImplementedException();
        }

        public static byte[] BooleanReply(bool value)
        {
            throw new NotImplementedException();
        }

        public static byte[] EmptyMessageList()
        {
            throw new NotImplementedException();
        }
    }
}
