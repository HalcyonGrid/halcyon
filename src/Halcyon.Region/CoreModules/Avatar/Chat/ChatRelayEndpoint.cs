using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using log4net;

namespace Halcyon.Region.CoreModules.Avatar.Chat
{
    /// <summary>
    /// The receiving side of chat relayed from a neighbouring region (handoff brief 110 part 2): <c>POST /chat/</c> on the grid-key channel between regions, with every check of ADR 0045 point 8, in order.
    /// <list type="number">
    /// <item>The grid key is compared from the headers before the body is read (the server's <see cref="Halcyon.Framework.Servers.HttpServer.HttpHandlerGuard"/> does it; <c>401</c>).</item>
    /// <item>The body is bounded by <see cref="InterregionBounds.ChatBytes"/>, refused unread as <c>413</c> (the guard again).</item>
    /// <item>The handler checks the key again itself (<c>401</c>: tests and anything else call it directly), and the length of the body it was given (<c>413</c>).</item>
    /// <item>The body is read as JSON and held to its bounds (<c>400</c>): the text in UTF-8 bytes, the name, the ids, a position that is a number, a type that carries.</item>
    /// <item>The message is for one of this process's regions (<c>421</c> when it is not) and names a <b>sender that is a neighbour of that region</b>, by handle (<c>403</c> when it is the region itself or not adjacent).</item>
    /// <item>The sender is a <b>registered</b> region: a neighbour this region already knows (itself taken from the grid's record), otherwise the grid's record through <see cref="RegisteredRegions"/>, and a handle
    /// the grid does not know is refused (<c>403</c>). Lookups of senders not yet known are limited to <see cref="ChatRelayRules.UnknownSenderLookupsPerSecond"/> a second (<c>429</c>).</item>
    /// <item>No more than <see cref="ChatRelayRules.InboundPerSecond"/> messages a second from one sender, and <see cref="ChatRelayRules.InboundTotalPerSecond"/> from all senders together (<c>429</c>).</item>
    /// <item>The speaker's claimed position is inside the sender's own square (plus <see cref="ChatRelayRules.SenderSlackMetres"/>): a neighbour cannot speak from inside this region (<c>403</c>).</item>
    /// </list>
    /// Then the message is delivered as if it had been spoken at that position, by this region's own distance rules; the message carries no range, and is never relayed onward. Every refusal is a fixed word and
    /// a status; nothing of the message is echoed or logged (AGENTS.md rule 14: counts and handles only).
    /// </summary>
    public sealed class ChatRelayEndpoint
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const string Path = "/chat/";

        private readonly string _gridKey;
        private readonly Func<ulong, Scene> _sceneOf;
        private readonly Action<Scene, ChatRelayMessage> _deliver;
        private readonly Func<long> _nowMilliseconds;
        private readonly Dictionary<(ulong Target, ulong Sender), Bucket> _senders = new Dictionary<(ulong, ulong), Bucket>();
        private readonly Dictionary<ulong, Bucket> _totals = new Dictionary<ulong, Bucket>();
        private readonly Bucket _lookups;
        private readonly double _inboundPerSecond;
        private readonly double _inboundBurst;

        /// <param name="sceneOf">The region of this process with a handle, or null.</param>
        /// <param name="deliver">Delivers an accepted message to the region's avatars and listens.</param>
        /// <param name="nowMilliseconds">The clock (tests).</param>
        /// <param name="inboundPerSecond">The most messages a second from one neighbour, and <paramref name="inboundBurst"/> at once: <see cref="ChatRelayRules"/> unless a measurement says otherwise.</param>
        public ChatRelayEndpoint(string gridKey, Func<ulong, Scene> sceneOf, Action<Scene, ChatRelayMessage> deliver, Func<long> nowMilliseconds = null,
            double inboundPerSecond = ChatRelayRules.InboundPerSecond, double inboundBurst = ChatRelayRules.InboundBurst)
        {
            _inboundPerSecond = inboundPerSecond;
            _inboundBurst = inboundBurst;
            _gridKey = gridKey;
            _sceneOf = sceneOf;
            _deliver = deliver;
            _nowMilliseconds = nowMilliseconds ?? (() => Environment.TickCount64);
            _lookups = new Bucket(ChatRelayRules.UnknownSenderLookupsPerSecond, ChatRelayRules.UnknownSenderLookupsPerSecond, _nowMilliseconds());
        }

        /// <summary>The handler the HTTP server calls (its guard has already checked the key and the length from the headers).</summary>
        public Hashtable Handle(Hashtable request)
        {
            Hashtable headers = request["headers"] as Hashtable;
            if (headers == null || !Util.CheckHttpAuthorization(_gridKey, headers))
                return Reply(401, "Untrusted");

            if (!string.Equals(request["http-method"] as string, "POST", StringComparison.Ordinal))
                return Reply(405, "Not allowed");

            string body = request["body"] as string;
            if (body == null)
                return Reply(400, "Invalid");
            if (Encoding.UTF8.GetByteCount(body) > InterregionBounds.ChatBytes)
                return Reply(413, "Too large");

            ChatRelayMessage message = ChatRelayMessage.Parse(body);
            if (message == null || message.Problem() != null)
                return Refused(null, 400, "Invalid");

            Scene target = _sceneOf(message.TargetRegion);
            if (target == null)
                return Reply(421, "Not here");

            // Everything from here on counts, on the region it was meant for.
            ulong sender = message.SenderRegion;
            Utils.LongToUInts(sender, out uint senderX, out uint senderY);
            uint senderLocX = senderX / Constants.RegionSize, senderLocY = senderY / Constants.RegionSize;
            if (sender == target.RegionInfo.RegionHandle || !ChatRelayRules.AreNeighbours(target.RegionInfo.RegionLocX, target.RegionInfo.RegionLocY, senderLocX, senderLocY))
                return Refused(target, 403, "Unknown region");

            if (!Registered(target, sender))
                return Refused(target, 403, "Unknown region");

            if (!Admit(target.RegionInfo.RegionHandle, sender))
                return Refused(target, 429, "Slow down");

            if (!Within(message.X, senderX) || !Within(message.Y, senderY))
                return Refused(target, 403, "Not from there");

            try
            {
                _deliver(target, message);
            }
            catch (Exception e)
            {
                // The type of the fault and the region it was for: never the message, and the sender is told nothing of the fault.
                m_log.WarnFormat("[CHAT RELAY]: Delivering a message from region {0} to region {1} failed ({2})", sender, target.RegionInfo.RegionHandle, e.GetType().Name);
                return Refused(target, 500, "Error");
            }

            target.StatsReporter?.Measurements.ChatWasRelayedIn();
            return Reply(200, "OK");
        }

        private static bool Within(double claimed, uint sendersEdge)
        {
            return claimed >= sendersEdge - ChatRelayRules.SenderSlackMetres && claimed <= sendersEdge + Constants.RegionSize + ChatRelayRules.SenderSlackMetres;
        }

        /// <summary>The sender is a region the grid has registered, near this one: a neighbour already known, or one the grid's record names.</summary>
        private bool Registered(Scene target, ulong sender)
        {
            SurroundingRegionManager neighbours = target.SurroundingRegions;
            if (neighbours == null)
                return false;
            if (neighbours.GetKnownNeighborByHandle(sender) != null)
                return true;

            lock (_lookups)
            {
                if (!_lookups.TryTake(_nowMilliseconds()))
                    return false;
            }
            RegisteredRegions registered = neighbours.Registered;
            return registered != null && registered.Resolve(sender, registered.Now()) != null;
        }

        private bool Admit(ulong target, ulong sender)
        {
            lock (_senders)
            {
                long now = _nowMilliseconds();
                // only adjacent registered regions get here: at most eight senders a region, so these tables stay as small
                if (!_senders.TryGetValue((target, sender), out Bucket bucket))
                    _senders[(target, sender)] = bucket = new Bucket(_inboundBurst, _inboundPerSecond, now);
                if (!bucket.TryTake(now))
                    return false;

                if (!_totals.TryGetValue(target, out Bucket total))
                    _totals[target] = total = new Bucket(_inboundBurst * 2, _inboundPerSecond * 2, now);
                return total.TryTake(now);
            }
        }

        private static Hashtable Refused(Scene target, int status, string word)
        {
            target?.StatsReporter?.Measurements.ChatWasDropped();
            return Reply(status, word);
        }

        private static Hashtable Reply(int status, string word)
        {
            return new Hashtable { { "int_response_code", status }, { "str_response_string", word }, { "content_type", "text/plain" } };
        }

        /// <summary>A token bucket: <paramref name="capacity"/> at once, <paramref name="perSecond"/> more every second.</summary>
        private sealed class Bucket
        {
            private readonly double _capacity;
            private readonly double _perSecond;
            private double _tokens;
            private long _at;

            public Bucket(double capacity, double perSecond, long now)
            {
                _capacity = capacity;
                _perSecond = perSecond;
                _tokens = capacity;
                _at = now;
            }

            public bool TryTake(long now)
            {
                if (now > _at)
                {
                    _tokens = Math.Min(_capacity, _tokens + (now - _at) * _perSecond / 1000.0);
                    _at = now;
                }
                if (_tokens < 1.0)
                    return false;
                _tokens -= 1.0;
                return true;
            }
        }
    }
}
