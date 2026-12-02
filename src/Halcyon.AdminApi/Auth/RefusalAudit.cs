using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.AdminApi.Tokens;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// The audit of refused attempts on the routes that take a token (review of brief 10 stage 4, F9): a request answered
    /// <c>401</c> (no valid token), <c>403</c> (a token without the scope, or a command it may not run) or <c>409</c> (the
    /// console is busy) leaves one line in the log, so an operator sees someone knocking, or a scope that was never granted.
    ///
    /// The line names the status, the method and the <b>route's template</b> (never the path or the query, which may hold a
    /// token), and who: for <c>401</c> the caller's address (there is no identity), for the others the administrator by id and
    /// the token by identifier, as the console's own audit line does. Never a token, a hash, a header or a body.
    ///
    /// It is <b>rate limited</b> so that a flood of refusals cannot flood the log: per status, route and who, one line per
    /// <see cref="Window"/>, and the next line after the window says how many were left out.
    /// </summary>
    internal sealed class RefusalAudit
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>How long after a line the same refusal is counted instead of logged.</summary>
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

        /// <summary>The refusals tracked at once; past it (a flood of different callers) they share one counter.</summary>
        private const int MaxTracked = 512;

        private sealed class Tally
        {
            public long LastLine;
            public int Skipped;
        }

        private readonly object m_lock = new object();
        private readonly Dictionary<string, Tally> m_tallies = new Dictionary<string, Tally>(StringComparer.Ordinal);
        private readonly Func<long> m_now;

        public RefusalAudit(Func<long> now = null)
        {
            m_now = now ?? (() => Environment.TickCount64);
        }

        /// <summary>Called when a request has been answered: logs it when it is a refusal on a route that takes a token.</summary>
        public void Record(HttpContext context)
        {
            try
            {
                RecordRefusal(context);
            }
            catch (Exception)
            {
                // An audit line is never worth failing a request for.
            }
        }

        private void RecordRefusal(HttpContext context)
        {
            int status = context.Response.StatusCode;
            if (status != StatusCodes.Status401Unauthorized && status != StatusCodes.Status403Forbidden && status != StatusCodes.Status409Conflict)
                return;

            Endpoint endpoint = context.GetEndpoint();
            AccessRule rule = endpoint?.Metadata.GetMetadata<AccessRule>();
            if (rule == null || rule.Anonymous)
                return; // not a route of the API, or the login (which counts and logs its own failures)

            string route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? "(a route)";
            PrincipalDocument principal = context.Principal();
            string who = principal != null
                ? "user " + principal.UserId.ToString("D") + ", " + principal.Kind.ToString().ToLowerInvariant() + " token " + principal.TokenId
                : "from " + (context.Connection.RemoteIpAddress?.ToString() ?? "an unknown address");

            int skipped;
            if (!Admit(status + " " + context.Request.Method + " " + route + " " + who, out skipped))
                return;

            m_log.InfoFormat("[ADMIN API]: Refused {0} on {1} {2}: {3}{4}.", status, context.Request.Method, route, who,
                skipped > 0 ? " (" + skipped + " more like it in the last " + (int)Window.TotalSeconds + " seconds were not logged)" : String.Empty);
        }

        /// <summary>Whether a refusal of this kind is logged now; how many were left out since the last line.</summary>
        internal bool Admit(string key, out int skipped)
        {
            long now = m_now();
            skipped = 0;
            lock (m_lock)
            {
                if (m_tallies.Count >= MaxTracked && !m_tallies.ContainsKey(key))
                {
                    foreach (string old in m_tallies.Where(t => now - t.Value.LastLine >= Window.TotalMilliseconds).Select(t => t.Key).ToList())
                        m_tallies.Remove(old);
                    if (m_tallies.Count >= MaxTracked)
                        key = "(many callers)";
                }

                if (!m_tallies.TryGetValue(key, out Tally tally))
                {
                    m_tallies[key] = new Tally { LastLine = now };
                    return true;
                }

                if (now - tally.LastLine < Window.TotalMilliseconds)
                {
                    tally.Skipped++;
                    return false;
                }

                skipped = tally.Skipped;
                tally.Skipped = 0;
                tally.LastLine = now;
                return true;
            }
        }
    }
}
