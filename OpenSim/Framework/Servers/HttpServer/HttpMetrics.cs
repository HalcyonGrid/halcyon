using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.RegularExpressions;
using log4net;

namespace OpenSim.Framework.Servers.HttpServer
{
    /// <summary>
    /// The older HTTP server's request metric (ADR 0038, docs/metrics.md, the <c>Halcyon.Http</c> meter): the same
    /// <c>http.server.request.duration</c> the ASP.NET Core processes record under their built-in meter, so one dashboard reads both.
    /// <para>
    /// <c>http.route</c> is the handler's name (or the XML-RPC method's), <b>never the request path</b>: a capability URL carries an
    /// agent's capability ID and must not become a label. A handler with no usable name is its type's name; a request no handler took
    /// is <see cref="Unmatched"/>. A request is timed from when the server took it until it starts sending the reply, so a slow
    /// client does not count, and an asynchronous handler (the event queue's long poll) until it answers.
    /// </para>
    /// </summary>
    public static class HttpMetrics
    {
        public const string MeterName = "Halcyon.Http";

        /// <summary><c>http.route</c> of a request no handler took.</summary>
        public const string Unmatched = "_unmatched";

        private static readonly ILog m_log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly Meter Meter = new Meter(MeterName, typeof(HttpMetrics).Assembly.GetName().Version?.ToString());

        /// <summary>Seconds, from 5 ms to 10 s.</summary>
        public static readonly Histogram<double> RequestDuration = Meter.CreateHistogram<double>(
            "http.server.request.duration", "s", "How long the server took to answer a request",
            null, new InstrumentAdvice<double> { HistogramBucketBoundaries = new double[] { 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10 } });

        private static readonly string[] KnownMethods = { "GET", "POST", "PUT", "DELETE", "HEAD", "OPTIONS", "PATCH", "CONNECT", "TRACE" };

        // A name worth using as a label: short, made of name characters, and not holding an ID (the first of those a handler name
        // is likely to carry by mistake is a UUID).
        private static readonly Regex Plain = new Regex("^[A-Za-z][A-Za-z0-9_.:-]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex HoldsAnId = new Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-|[0-9a-fA-F]{16,}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// The status codes <c>http.response.status_code</c> takes by number: the standard ones of the IANA registry that a server can send. A
        /// script can answer with any status (llHTTPResponse), so any other number would be a series of its own.
        /// </summary>
        public static readonly IReadOnlySet<int> StandardStatusCodes = new HashSet<int>
        {
            100, 101, 102, 103,
            200, 201, 202, 203, 204, 205, 206, 207, 208, 226,
            300, 301, 302, 303, 304, 305, 307, 308,
            400, 401, 402, 403, 404, 405, 406, 407, 408, 409, 410, 411, 412, 413, 414, 415, 416, 417, 418, 421, 422, 423, 424, 425, 426, 428, 429, 431, 451,
            500, 501, 502, 503, 504, 505, 506, 507, 508, 510, 511,
        };

        /// <summary>
        /// What <c>http.response.status_code</c> is for a status: the number when it is a standard one, else its class (<c>2xx</c>, <c>4xx</c>, ...)
        /// when it is from 100 to 599, else <c>other</c>. An int or a string: a backend shows both as the label's text.
        /// </summary>
        public static object StatusLabel(int status)
        {
            if (StandardStatusCodes.Contains(status))
                return status;
            if (status >= 100 && status <= 599)
                return (status / 100) + "xx";
            return "other";
        }

        private static int s_complained;

        /// <summary>Takes the time the server started on a request (the clock the duration is measured with).</summary>
        public static long Begin()
        {
            return Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// Records the request. Called once, when the reply is about to be sent. Never throws: a metrics fault must not fail a request.
        /// </summary>
        public static void Record(long startTimestamp, string method, int statusCode, string route)
        {
            if (startTimestamp == 0)
                return;

            try
            {
                double seconds = Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds;
                TagList tags = new TagList
                {
                    { "http.request.method", NormalizeMethod(method) },
                    { "http.response.status_code", StatusLabel(statusCode) },
                    { "http.route", String.IsNullOrEmpty(route) ? Unmatched : route },
                };
                RequestDuration.Record(seconds, tags);
            }
            catch (Exception e)
            {
                if (System.Threading.Interlocked.Exchange(ref s_complained, 1) == 0)
                    m_log.ErrorFormat("[METRICS]: Recording a request failed ({0}).", e.GetType().Name);
            }
        }

        /// <summary>The method as the metric names it: one of the standard ones, or <c>_OTHER</c> (a client can send any word).</summary>
        public static string NormalizeMethod(string method)
        {
            if (method != null)
            {
                foreach (string known in KnownMethods)
                {
                    if (String.Equals(known, method, StringComparison.OrdinalIgnoreCase))
                        return known;
                }
            }

            return "_OTHER";
        }

        /// <summary>
        /// The route of a request taken by a stream handler: the handler's <see cref="BaseRequestHandler.MetricsRoute"/> (a capability's name),
        /// else its name, else its type's name. A name that is long, holds odd characters or holds an ID is not used.
        /// </summary>
        public static string RouteOf(IRequestHandler handler)
        {
            if (handler == null)
                return Unmatched;

            BaseRequestHandler named = handler as BaseRequestHandler;
            if (named != null && IsUsable(named.MetricsRoute))
                return named.MetricsRoute;

            if (IsUsable(handler.Name))
                return handler.Name;

            return TypeName(handler.GetType());
        }

        /// <summary>
        /// The route of a request taken by an LLSD or generic handler, which are registered by path: the registered pattern's first
        /// segment (<c>/MAP/MapItems/1099511628032</c> is <c>MAP</c>), from the pattern the handler was registered under, never from the
        /// request.
        /// </summary>
        public static string RouteOfPattern(string registeredPattern)
        {
            if (String.IsNullOrEmpty(registeredPattern))
                return Unmatched;

            string trimmed = registeredPattern.Trim('/');
            int slash = trimmed.IndexOf('/');
            string first = slash < 0 ? trimmed : trimmed.Substring(0, slash);
            return IsUsable(first) ? first : "root";
        }

        private static bool IsUsable(string name)
        {
            return !String.IsNullOrEmpty(name) && Plain.IsMatch(name) && !HoldsAnId.IsMatch(name);
        }

        private static string TypeName(Type type)
        {
            string name = type.Name;
            int tick = name.IndexOf('`');
            return tick < 0 ? name : name.Substring(0, tick);
        }
    }
}
