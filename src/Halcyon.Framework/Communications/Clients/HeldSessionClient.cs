using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using LibreMetaverse;
using XmlRpcCore;

namespace Halcyon.Framework.Communications.Clients
{
    /// <summary>
    /// A region's two calls to the user server about a held avatar (ADR 0048 points 5 and 6, A8 stage 4): <c>agent_held</c>, when a region holds an avatar whose viewer is late, and
    /// <c>agent_session_ended</c>, when the region ends the held session. Each carries the grid key in the <c>Authorization</c> header, which the user server checks before it reads the body.
    /// A user server of 10.0.x answers a fault (or a <c>404</c>): that and every other failure to ask is "no answer", never an exception, and the region carries on.
    /// </summary>
    public static class HeldSessionClient
    {
        /// <summary>The longest a call waits (the call is off the frame and off the crossing's path).</summary>
        public const int TimeoutMilliseconds = 3000;

        /// <summary>The longest message <c>agent_session_ended</c> carries; a longer one is cut.</summary>
        public const int MaxMessageCharacters = 256;

        /// <summary>Tells the user server this region holds <paramref name="agent"/> in <paramref name="session"/> for <paramref name="timeLeft"/> more (<c>agent_held</c>).</summary>
        public static HeldListing ReportHeld(string userServerUrl, UUID agent, UUID session, ulong regionHandle, TimeSpan timeLeft, string gridKey, int timeoutMilliseconds = TimeoutMilliseconds)
        {
            Hashtable data = Members(agent, session, regionHandle);
            data["time_left_ms"] = Math.Max(0L, (long)timeLeft.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);

            string answer = Ask("agent_held", userServerUrl, data, gridKey, timeoutMilliseconds);
            if (answer == "ok")
                return HeldListing.Listed;
            return answer == "stale" ? HeldListing.Stale : HeldListing.NoAnswer;
        }

        /// <summary>Tells the user server the held session ended. True when the user server took it (<c>ok</c> or <c>stale</c>: it was not the current session); false for no answer.</summary>
        public static bool ReportSessionEnded(string userServerUrl, UUID agent, UUID session, ulong regionHandle, string message, string gridKey, int timeoutMilliseconds = TimeoutMilliseconds)
        {
            Hashtable data = Members(agent, session, regionHandle);
            string text = message ?? string.Empty;
            data["message"] = text.Length > MaxMessageCharacters ? CutAtACharacter(text, MaxMessageCharacters) : text;

            string answer = Ask("agent_session_ended", userServerUrl, data, gridKey, timeoutMilliseconds);
            return answer == "ok" || answer == "stale";
        }

        private static Hashtable Members(UUID agent, UUID session, ulong regionHandle)
        {
            return new Hashtable
            {
                ["agent_id"] = agent.ToString(),
                ["session_id"] = session.ToString(),
                ["region_handle"] = regionHandle.ToString(CultureInfo.InvariantCulture),
            };
        }

        /// <summary>A cut never leaves half of a surrogate pair at the end.</summary>
        private static string CutAtACharacter(string text, int limit)
        {
            int length = limit;
            if (char.IsHighSurrogate(text[length - 1]))
                length--;
            return text.Substring(0, length);
        }

        /// <summary>The <c>result</c> the user server answered, or null for a fault, a failure to ask, or an answer of another shape.</summary>
        private static string Ask(string method, string userServerUrl, Hashtable data, string gridKey, int timeoutMilliseconds)
        {
            try
            {
                XmlRpcRequest request = new XmlRpcRequest(method, new List<object> { data });
                XmlRpcResponse response = request.SendWithGridKey(Util.XmlRpcRequestURI(userServerUrl, method), timeoutMilliseconds, gridKey);
                if (response == null || response.IsFault)
                    return null;   // a user server of 10.0.x: "method not found"

                Hashtable answer = response.Value as Hashtable;
                return answer != null && answer.ContainsKey("result") ? answer["result"] as string : null;
            }
            catch (Exception)
            {
                // unreachable, a 404 or 401, a body that is not XML-RPC: no answer
                return null;
            }
        }
    }
}
