using System;
using System.Collections.Generic;
using ProtoBuf;

namespace Halcyon.Framework.Communications.Messages
{
    /// <summary>
    /// The names two regions agree on for the events that reach a script after its object crossed (handoff brief 109 Part 2, ADR 0045 point 8, ADR 0047 point 7).
    /// </summary>
    public static class ScriptForwarding
    {
        /// <summary>
        /// The response header of the <c>/object2/</c> answer to a crossing's <c>POST</c> in which the region entered says it will take the events forwarded for the object's scripts; its value is the crossing's
        /// identifier (the <c>x-nonce-id</c> of the post). The status and the body of the answer are those of a crossing before this header, so a region of the previous minor, which never sends it, is told apart
        /// from one that does by its absence: nothing is forwarded to it, and what reaches the scripts in the region left is dropped, as it was.
        /// </summary>
        public const string AcknowledgementHeader = "X-Halcyon-Script-Forwarding";

        /// <summary>The last segment of <c>PUT /object2/&lt;object id&gt;/&lt;region handle&gt;/scriptevents</c>: the events and replies that reach a crossed script in the region left, sent to the region entered.</summary>
        public const string ScriptEventsAction = "scriptevents";

        /// <summary>How long the region left forwards for a crossed script: the time an <c>llHTTPRequest</c> is waited for (60 s), the longest a reply addressed to a script can be outstanding.</summary>
        public const int ForwardingSeconds = 60;

        /// <summary>The most events one message carries.</summary>
        public const int MaxEventsPerMessage = 64;

        /// <summary>The most bytes one event takes: an event is its arguments (strings of at most a few KiB) and the detected objects of a touch or a collision; one over this is not sent.</summary>
        public const int MaxEventBytes = 64 * 1024;
    }

    /// <summary>
    /// The body of <c>PUT /object2/&lt;object id&gt;/&lt;region handle&gt;/scriptevents</c> (handoff brief 109 Part 2): the events that reached one script of an object after the object's state was captured, in the order
    /// they reached it, sent by the region left to the region entered. A message holds the events of <b>one script</b> (<see cref="Item"/>) of <b>one crossing</b> (<see cref="Crossing"/>). Fields are added at new numbers and never renumbered.
    /// <para>
    /// <b>Field 1 must never become length-delimited</b>: a region of the previous minor reads <c>/object2/</c> bodies as an <c>ObjectPostMessage</c>, whose field 1 is bytes (and the route has no <c>PUT</c> there).
    /// </para>
    /// </summary>
    [ProtoContract]
    public class ScriptEventsForwardMessage
    {
        /// <summary>The identifier of the crossing: the <c>x-nonce-id</c> the object's post carried and the answer's <see cref="ScriptForwarding.AcknowledgementHeader"/> repeated.</summary>
        [ProtoMember(1)]
        public long Crossing;

        /// <summary>The item id of the script the events are for: the one id this message may address.</summary>
        [ProtoMember(2)]
        public Guid Item;

        [ProtoMember(3)]
        public List<ForwardedScriptEvent> Events;

        static ScriptEventsForwardMessage()
        {
            ProtoBuf.Serializer.PrepareSerializer<ScriptEventsForwardMessage>();
        }
    }

    /// <summary>One event of a <see cref="ScriptEventsForwardMessage"/>: the script engine's own serialization of a posted event (<see cref="Event"/>, opaque here) and its place in the crossing's order.</summary>
    [ProtoContract]
    public class ForwardedScriptEvent
    {
        /// <summary>Counts up from 1 within one crossing of one script: an event that is not higher than the last taken is dropped as older or already taken.</summary>
        [ProtoMember(1)]
        public uint Sequence;

        [ProtoMember(2)]
        public byte[] Event;
    }
}
