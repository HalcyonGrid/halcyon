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
        /// <param name="unknownPathsAre404">True for a service that declared <see cref="ServiceAppBuilder.AnswerUnknownPaths"/>: a path that matches no endpoint is then the service's own <c>404</c>, and a path that matches an endpoint, written in any way routing accepts, is still the one <c>401</c>. Which of the lookalikes below match an endpoint is routing's to say, so each of them is
        /// either of the two answers, never anything else (the pages' own tests pin which).</param>
        public static async Task AssertEverythingButTheHealthPathsIsRefusedIdentically(string baseUrl, string route, bool unknownPathsAre404 = false)
        {
            Uri uri = new Uri(baseUrl);

            RawAnswer baseline = await Send(uri, "GET", route);
            NUnitAssert.That(baseline.Status, Is.EqualTo(401), "no token on a route of the service");
            RawAnswer baselineHead = await Send(uri, "HEAD", route);
            NUnitAssert.That(baselineHead.Status, Is.EqualTo(401), "HEAD of the same route");

            RawAnswer missing = null, missingHead = null;
            if (unknownPathsAre404)
            {
                missing = await Send(uri, "GET", "/nothing/here");
                missingHead = await Send(uri, "HEAD", "/nothing/here");
                NUnitAssert.That(missing.Status, Is.EqualTo(404), "a path that matches no endpoint, on a service that says so");
                NUnitAssert.That(missingHead.Status, Is.EqualTo(404));
            }

            foreach (string path in NotTheHealthPaths)
            {
                RawAnswer answer = await Send(uri, "GET", path);
                AssertSame(baseline, answer, "GET " + path, missing);

                RawAnswer head = await Send(uri, "HEAD", path);
                AssertSame(baselineHead, head, "HEAD " + path, missingHead);
            }

            foreach (string method in OtherMethods)
            {
                RawAnswer known = await Send(uri, method, route);
                AssertSame(method == "HEAD" ? baselineHead : baseline, known, method + " " + route);

                RawAnswer unknown = await Send(uri, method, "/nothing/here");
                AssertSame(method == "HEAD" ? baselineHead : baseline, unknown, method + " /nothing/here", method == "HEAD" ? missingHead : missing);
            }

            // The route itself, written as routing accepts it (another case, a trailing /), is the same route: it needs the token, never a 404.
            foreach (string spelling in new[] { route.ToUpperInvariant(), route + "/", route.ToUpperInvariant() + "/" })
            {
                AssertSame(baseline, await Send(uri, "GET", spelling), "GET " + spelling);
                AssertSame(baselineHead, await Send(uri, "HEAD", spelling), "HEAD " + spelling);
            }

            // The token in the URL, in the userinfo of the target or in a cookie is not a token.
            foreach (string target in new[] { route + "?token=x", route + "?access_token=x", route + "?Authorization=Bearer%20x" })
                AssertSame(baseline, await Send(uri, "GET", target), "GET " + target);
            AssertSame(baseline, await Send(uri, "GET", route, "Cookie: token=x", "X-Forwarded-For: 127.0.0.1", "X-Original-URL: /health/live"), "GET " + route + " with a cookie and forwarding headers");

            // And the three health paths are still open, with or without a query string: the exemption is for exactly those paths.
            foreach (string open in new[] { "/health/live", "/health/startup", "/health/ready", "/health/live?x=1", "/health/ready?token=x" })
            {
                RawAnswer health = await Send(uri, "GET", open);
                NUnitAssert.That(health.Status, Is.AnyOf(200, 503), "GET " + open + " is open");
                NUnitAssert.That(health.Body, Does.StartWith("{\"status\":\"").And.EndWith("\"}"), "GET " + open);
            }
        }

        /// <param name="orMissing">The answer to a path that matches no endpoint, when the service gives one that is not the <c>401</c>; an answer equal to it is accepted too.</param>
        private static void AssertSame(RawAnswer expected, RawAnswer actual, string what, RawAnswer orMissing = null)
        {
            if (orMissing != null && actual.Status == orMissing.Status)
            {
                // What the service says in its 404 is its own (the pages' tests pin it); here it is only never a credential's answer.
                NUnitAssert.That(actual.Headers, Does.Not.Contain("set-cookie"), what);
                return;
            }

            NUnitAssert.That(actual.Status, Is.EqualTo(401), what + " (the answer was: " + actual.Status + " " + actual.Body + ")");
            NUnitAssert.That(actual.Body, Is.EqualTo(expected.Body), what + " got a different body");
            NUnitAssert.That(actual.Headers, Is.EqualTo(expected.Headers), what + " got different headers");
        }

        private static Task<RawAnswer> Send(Uri uri, string method, string target, params string[] headerLines)
        {
            return RawHttp.Send(uri, method, target, headerLines);
        }
    }
}
