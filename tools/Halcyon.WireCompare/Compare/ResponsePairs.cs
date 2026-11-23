using System.Collections.Generic;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>A request the viewer or the region sends and the message that answers it.</summary>
    internal sealed class ResponsePair
    {
        public ResponsePair(string request, bool requestOut, string response)
        {
            Request = request;
            RequestOut = requestOut;
            Response = response;
        }

        public string Request { get; }

        /// <summary>True when the viewer sends the request (<c>out</c>) and the region answers; false when the region asks and the viewer answers.</summary>
        public bool RequestOut { get; }

        public string Response { get; }

        public string Label => Request + " -> " + Response + (RequestOut ? string.Empty : " (asked by the region)");
    }

    /// <summary>
    /// The request and response pairs whose timing is compared: messages of LibreMetaverse's definitions that a region answers with one named message. The i-th request of a circuit is paired with the i-th
    /// response after it. A test holds every name to the library's message classes. Pairs that travel on the event queue (a teleport's finish, a capability's reply) are not here: this is the UDP side.
    /// </summary>
    internal static class ResponsePairs
    {
        public static IReadOnlyList<ResponsePair> All { get; } = new[]
        {
            new ResponsePair("StartPingCheck", true, "CompletePingCheck"),
            new ResponsePair("StartPingCheck", false, "CompletePingCheck"),
            new ResponsePair("CompleteAgentMovement", true, "AgentMovementComplete"),
            new ResponsePair("RegionHandshake", false, "RegionHandshakeReply"),
            new ResponsePair("AgentWearablesRequest", true, "AgentWearablesUpdate"),
            new ResponsePair("AgentDataUpdateRequest", true, "AgentDataUpdate"),
            new ResponsePair("MoneyBalanceRequest", true, "MoneyBalanceReply"),
            new ResponsePair("UUIDNameRequest", true, "UUIDNameReply"),
            new ResponsePair("AvatarPropertiesRequest", true, "AvatarPropertiesReply"),
            new ResponsePair("MapBlockRequest", true, "MapBlockReply"),
            new ResponsePair("RequestRegionInfo", true, "RegionInfo"),
            new ResponsePair("ParcelPropertiesRequest", true, "ParcelProperties"),
            new ResponsePair("LogoutRequest", true, "LogoutReply"),
            new ResponsePair("ChatFromViewer", true, "ChatFromSimulator"),
            new ResponsePair("AgentRequestSit", true, "AvatarSitResponse"),
            new ResponsePair("ObjectSelect", true, "ObjectProperties"),
            new ResponsePair("TeleportLocationRequest", true, "TeleportLocal"),
            new ResponsePair("AgentAnimation", true, "AvatarAnimation"),
        };
    }
}
