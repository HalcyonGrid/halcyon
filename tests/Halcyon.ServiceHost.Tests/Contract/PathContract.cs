using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using NUnitAssert = NUnit.Framework.Assert;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>
    /// What an unauthenticated caller can learn about a service's paths: nothing (ADR 0033 point 4, ADR 0028 point 1). The three health
    /// paths are open; every other request, whatever its method and however the path is written, gets the <b>one</b> <c>401</c>, byte for
    /// byte (status, headers and body), so a stranger cannot tell which routes exist, which methods a route takes, or whether a path trick got
    /// anywhere. The requests are written on the wire by hand: an HTTP client normalises the target and would never send <c>%3F</c> or
    /// <c>//</c> as it is.
    /// </summary>
    public static class PathContract
    {
        /// <summary>Methods a route does not take, and the ones a browser or a scanner sends first.</summary>
        private static readonly string[] OtherMethods = { "HEAD", "OPTIONS", "POST", "PUT", "PATCH", "DELETE", "TRACE" };

        /// <summary>
        /// Written one way or another, none of these is one of the three health paths; each decodes to something else. (A NUL, <c>%00</c>, is
        /// refused by Kestrel itself with its own empty <c>400</c> before the pipeline runs; it carries nothing and is not in the list.)
        /// </summary>
        private static readonly string[] NotTheHealthPaths =
        {
            "/nothing/here",
            "/",
            "/health",
            "/health/",
            "/health/live/",
            "/health/live.",
            "/health/live/x",
            "/health/live%3Fx",        // decodes to "/health/live?x": no query string, a path with a ? in it
            "/health/live%3F",
            "/health/ready%3Fx=1",
            "/health/startup%3F%3Ftoken=x",
            "/health/live%2F",
            "/health%2Flive",
            "/health/live%20",
            "/Health/Live",
            "/health/LIVE",
            "/health/READY",
            "//health/live",
            "/health//live",
            "/health/live;x",
            "/health/live%23x",         // "#", which a client would cut as a fragment
            "/health/live%2e",
            "/..%2fhealth/live",
            "/health/live/..%2fx",
            "/test/%2e%2e/health",
        };

        /// <param name="baseUrl">The service's address, <c>http://127.0.0.1:port</c>.</param>
        /// <param name="route">A route of the service that needs the token and answers <c>GET</c> (<c>/offline/v1/status</c>).</param>
        public static async Task AssertEverythingButTheHealthPathsIsRefusedIdentically(string baseUrl, string route)
        {
            Uri uri = new Uri(baseUrl);

            Raw baseline = await Send(uri, "GET", route);
            NUnitAssert.That(baseline.Status, Is.EqualTo(401), "no token on a route of the service");
            Raw baselineHead = await Send(uri, "HEAD", route);
            NUnitAssert.That(baselineHead.Status, Is.EqualTo(401), "HEAD of the same route");

            foreach (string path in NotTheHealthPaths)
            {
                Raw answer = await Send(uri, "GET", path);
                AssertSame(baseline, answer, "GET " + path);

                Raw head = await Send(uri, "HEAD", path);
                AssertSame(baselineHead, head, "HEAD " + path);
            }

            foreach (string method in OtherMethods)
            {
                Raw known = await Send(uri, method, route);
                AssertSame(method == "HEAD" ? baselineHead : baseline, known, method + " " + route);

                Raw unknown = await Send(uri, method, "/nothing/here");
                AssertSame(method == "HEAD" ? baselineHead : baseline, unknown, method + " /nothing/here");
            }

            // The token in the URL, in the userinfo of the target or in a cookie is not a token.
            foreach (string target in new[] { route + "?token=x", route + "?access_token=x", route + "?Authorization=Bearer%20x" })
                AssertSame(baseline, await Send(uri, "GET", target), "GET " + target);
            AssertSame(baseline, await Send(uri, "GET", route, "Cookie: token=x", "X-Forwarded-For: 127.0.0.1", "X-Original-URL: /health/live"), "GET " + route + " with a cookie and forwarding headers");

            // And the three health paths are still open, with or without a query string: the exemption is for exactly those paths.
            foreach (string open in new[] { "/health/live", "/health/startup", "/health/ready", "/health/live?x=1", "/health/ready?token=x" })
            {
                Raw health = await Send(uri, "GET", open);
                NUnitAssert.That(health.Status, Is.AnyOf(200, 503), "GET " + open + " is open");
                NUnitAssert.That(health.Body, Does.StartWith("{\"status\":\"").And.EndWith("\"}"), "GET " + open);
            }
        }

        private static void AssertSame(Raw expected, Raw actual, string what)
        {
            NUnitAssert.That(actual.Status, Is.EqualTo(401), what + " (the answer was: " + actual.Status + " " + actual.Body + ")");
            NUnitAssert.That(actual.Body, Is.EqualTo(expected.Body), what + " got a different body");
            NUnitAssert.That(actual.Headers, Is.EqualTo(expected.Headers), what + " got different headers");
        }

        private sealed class Raw
        {
            public int Status;
            public string Headers;
            public string Body;
        }

        /// <summary>One request, written by hand with the target exactly as given, on a connection of its own.</summary>
        private static async Task<Raw> Send(Uri uri, string method, string target, params string[] headerLines)
        {
            StringBuilder request = new StringBuilder();
            request.Append(method).Append(' ').Append(target).Append(" HTTP/1.1\r\n");
            request.Append("Host: ").Append(uri.Authority).Append("\r\n");
            foreach (string line in headerLines)
                request.Append(line).Append("\r\n");
            request.Append("Connection: close\r\n\r\n");

            using (TcpClient tcp = new TcpClient())
            {
                await tcp.ConnectAsync(uri.Host, uri.Port);
                NetworkStream stream = tcp.GetStream();
                await stream.WriteAsync(Encoding.ASCII.GetBytes(request.ToString()));

                using (MemoryStream all = new MemoryStream())
                {
                    using (System.Threading.CancellationTokenSource timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15)))
                        await stream.CopyToAsync(all, timeout.Token);

                    string text = Encoding.UTF8.GetString(all.ToArray());
                    int split = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    NUnitAssert.That(split, Is.GreaterThan(0), method + " " + target + " got no answer: " + text);

                    string[] lines = text.Substring(0, split).Split("\r\n");
                    int status = int.Parse(lines[0].Split(' ')[1]);

                    // Date differs between answers; Connection is ours.
                    IEnumerable<string> headers = lines.Skip(1)
                        .Where(h => !h.StartsWith("Date:", StringComparison.OrdinalIgnoreCase) && !h.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))
                        .Select(h => { int colon = h.IndexOf(':'); return h.Substring(0, colon).ToLowerInvariant() + ": " + h.Substring(colon + 1).Trim(); })
                        .OrderBy(h => h, StringComparer.Ordinal);

                    return new Raw { Status = status, Headers = String.Join("\n", headers), Body = text.Substring(split + 4) };
                }
            }
        }
    }
}
