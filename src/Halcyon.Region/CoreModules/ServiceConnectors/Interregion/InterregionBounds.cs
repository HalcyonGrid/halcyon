using System;
using System.IO;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Region.CoreModules.ServiceConnectors.Interregion
{
    /// <summary>
    /// The one way a region registers an XML-RPC method that another region or a grid server calls (handoff brief 64 stage a): at <c>/xmlrpc/&lt;method&gt;</c>, behind
    /// <c>Authorization: Basic base64(key:key)</c> with the grid key, checked from the headers before the body is read, and with the body bounded at
    /// <see cref="InterregionBounds.XmlRpcControlBytes"/>. It is registered as this stream handler <b>only</b>: the body-dispatched table (a POST to <c>/</c> that names the method inside
    /// the body) cannot see a header before it has read the body, so a guarded method is not in it. The senders are <see cref="Halcyon.Framework.XmlRpcWire.SendWithGridKey"/> calls.
    /// </summary>
    public static class InterregionXmlRpc
    {
        public static XmlRpcStreamHandler Handler(string methodName, XmlRpcMethod method, string gridKey)
        {
            return new XmlRpcStreamHandler("POST", Halcyon.Framework.Util.XmlRpcRequestPrefix(methodName), method)
            {
                Authorize = headers => Halcyon.Framework.Util.CheckHttpAuthorization(gridKey, headers),
                MaxRequestBytes = InterregionBounds.XmlRpcControlBytes,
            };
        }
    }

    /// <summary>
    /// The most bytes of request body each interregion handler reads (handoff brief 64 stage a). A request that declares more, or sends more without declaring it, is answered
    /// <c>413</c> without being read to the end; the key is checked first, so only a holder of the grid key ever gets a body read at all, and then at most this much.
    /// Each bound is at least twice the largest body <c>InterregionBodySizeTests</c> measures for a real avatar and a real object at the grid's own ceilings (256 prims, 38 attachments,
    /// 42 groups): the numbers are in docs/security.md and docs/configuration.md. A bound is a ceiling for a sound sender, not a quota: raise one only with a measurement.
    /// </summary>
    public static class InterregionBounds
    {
        /// <summary>What a script's state and bytecode are allowed to add to a body in the size test: the LSL memory limit is 64 KiB, and the bytecode is smaller than the state.</summary>
        public const int ScriptAllowanceBytes = 128 * 1024;

        /// <summary>The control messages of the REST side: a neighbour's region info (heartbeat, up, down: LLSD binary, a few hundred bytes), the Plus claim and abandon (a JSON pair of ids).</summary>
        public const long ControlBytes = 16 * 1024;

        /// <summary>
        /// The LLSD handler of the region (<c>/MAP/MapItems/&lt;handle&gt;</c>, the remote map-item request): its handler never looks at the body, and nothing in this repository sends one; the bound is the
        /// control-message bound, a ceiling for a sound sender and no more.
        /// </summary>
        public const long LlsdBytes = ControlBytes;

        /// <summary>The XML-RPC calls of the region: <c>expect_user</c> (an agent circuit with its appearance), <c>logoff_user</c>, <c>grid_instant_message</c>, <c>presence_update_bulk</c>, <c>terminate_friend</c>, <c>land_data</c>, <c>check</c>.</summary>
        public const long XmlRpcControlBytes = 1024 * 1024;

        /// <summary>
        /// <c>/agent/</c> (POST: an agent circuit; PUT: an agent's data with its attachments), JSON. 64 MiB since linkset data (handoff brief 105 batch S2-1, ADR scripting/0003 point 11): 38 attachments
        /// that each hold a full store (262,145 bytes, base64 in JSON) make 26.6 MB, which no longer keeps the factor of two at 32 MiB.
        /// </summary>
        public const long AgentBytes = 64L * 1024 * 1024;

        /// <summary><c>/agent2/</c> PUT: an agent's data with its attachments, protobuf. 64 MiB for the same reason as <see cref="AgentBytes"/> (23.6 MB with 38 full stores).</summary>
        public const long Agent2Bytes = 64L * 1024 * 1024;

        /// <summary>
        /// <c>POST /agent2/&lt;agent id&gt;/&lt;region handle&gt;/held</c> (ADR 0048 point 12): the entry of an avatar on foot whose viewer is late, protobuf: an agent's data with its attachments, as <see cref="Agent2Bytes"/> bounds it, and
        /// the instant messages kept for the viewer (at most 50). Refused unread as <c>413</c> when more.
        /// </summary>
        public const long HeldAvatarBytes = Agent2Bytes;

        /// <summary><c>/object2/</c> POST: a scene object group, protobuf.</summary>
        public const long Object2Bytes = 32L * 1024 * 1024;

        /// <summary>
        /// <c>/chat/</c> POST (handoff brief 110): one line of chat relayed to a neighbouring region, JSON. The longest text the endpoint takes is <c>ChatRelayRules.TextBytes</c> (4,096 UTF-8 bytes, over the
        /// 1,023 characters a script or a viewer can say) and the longest name <c>ChatRelayRules.NameBytes</c>; a JSON string escapes a control character as six bytes, so the sender cuts a text until its body fits, and the
        /// longest body of an object's line (1,023 control characters) is about 6.3 KB (<c>ChatRelayRulesTests</c> measures it). 16 KiB keeps the factor of two.
        /// </summary>
        public const long ChatBytes = 16 * 1024;

        /// <summary>
        /// <c>PUT /agent2/&lt;agent id&gt;/&lt;region handle&gt;/controls</c> (handoff brief 63c-2, ADR 0045 point 7): one forwarded <c>AgentUpdate</c>, protobuf, about 150 bytes (<c>ControlsFollowTheAvatarTests</c>
        /// measures it). 1 KiB is the ADR's number; refused unread as <c>413</c> when more.
        /// </summary>
        public const long ControlsBytes = 1024;

        /// <summary>
        /// <c>PUT /object2/&lt;object id&gt;/&lt;region handle&gt;/scriptevents</c> (handoff brief 109 Part 2): the events that reached one script after its object crossed, protobuf, at most 64 events of at most 64 KiB each
        /// (<c>ScriptForwarding</c>), and in practice a few hundred bytes (a touch with its detected object, a reply of a few KiB). 256 KiB: a sender stops filling a message at 192 KiB, so the bound is never what a sound sender
        /// reaches. Refused unread as <c>413</c> when more.
        /// </summary>
        public const long ScriptEventsBytes = 256 * 1024;

        /// <summary>
        /// <c>DELETE</c> and <c>GET /agent2/&lt;agent id&gt;/&lt;region handle&gt;/crossing/&lt;sender&gt;/&lt;chain&gt;/&lt;epoch&gt;</c> (handoff brief 63c-3, ADR 0045 points 6 and 7): a cancel and a query carry everything in the
        /// path and nothing in a body. A body of more than this is refused unread as <c>413</c>.
        /// </summary>
        public const long CrossingBytes = 256;

        /// <summary>
        /// <c>PUT /region2/access</c> (handoff brief 63d-c stage C3, ADR 0050 point 4): one neighbour's snapshot of the access data of the strip of land that faces this region, protobuf, and the answer to the holder's
        /// <c>GET /region2/access/&lt;holder&gt;/&lt;started&gt;/&lt;sequence&gt;</c> when its copy is not the current one. 1 MiB: the worst case the grid allows is 64 parcels of 300 timed pass entries and 300 bans
        /// (<c>AccessCopyMessageTests</c> measures it at 0.8 MiB), and the estate's lists are on top. A sender whose snapshot is over it does not send it (that neighbour has no copy of it, and it is logged once); a body
        /// over it is refused unread as <c>413</c>. The version check carries no body and is bounded by <see cref="CrossingBytes"/>.
        /// </summary>
        public const long AccessCopyBytes = 1024 * 1024;

        /// <summary>
        /// Reads a stream handler's body, at most <paramref name="maxBytes"/>: false (and the handler answers <c>413</c>) when it declares more or turns out to have more.
        /// Called after the key is checked.
        /// </summary>
        public static bool TryRead(Stream request, OSHttpRequest httpRequest, long maxBytes, out byte[] data)
        {
            return BinaryStreamHandler.TryReadBounded(request, httpRequest?.ContentLength ?? -1, maxBytes, out data);
        }
    }
}
