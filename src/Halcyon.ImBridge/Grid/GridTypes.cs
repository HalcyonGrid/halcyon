using System;

namespace Halcyon.ImBridge.Grid
{
    /// <summary>An avatar as the user server names it: the account id and the two name words. The name is a resident's, so it is never logged.</summary>
    internal sealed record AvatarName(Guid Id, string First, string Last)
    {
        public string Full { get { return First + " " + Last; } }
    }

    /// <summary>Where an agent is, as the user server's <c>get_agent_by_uuid</c> says: online or not, and the region handle of the last region.</summary>
    internal sealed record AgentState(bool Online, ulong Handle);

    /// <summary>A region's address as the grid server's <c>simulator_data_request</c> gives it: the host and the HTTP port that serves <c>grid_instant_message</c>.</summary>
    internal sealed record RegionAddress(string Host, int HttpPort);

    /// <summary>An instant message the bridge sends to a viewer (a plain text IM, dialog <c>MessageFromAgent</c>).</summary>
    internal sealed record GridIm(Guid From, string FromName, Guid To, string Text, uint Timestamp);

    internal enum DeliveryResult
    {
        /// <summary>The region accepted it: the viewer has it.</summary>
        Delivered,

        /// <summary>The user server says the agent is not logged in (or there is no such account): nothing was sent to a region.</summary>
        NotOnline,

        /// <summary>The agent is online but no region took the message, or a service did not answer.</summary>
        Failed,
    }

    /// <summary>
    /// A call to the user server, the grid server or a region did not succeed. The message names a kind (<c>timeout</c>, <c>refused</c>, <c>unreachable</c>, <c>bad reply</c>) and
    /// never the address, the body or what the peer said, because a log line made from it must carry no name, no address of a resident and no credential.
    /// </summary>
    internal sealed class GridCallException : Exception
    {
        public GridCallException(string kind) : base(kind)
        {
        }
    }
}
