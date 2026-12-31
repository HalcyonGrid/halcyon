using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using NUnitAssert = NUnit.Framework.Assert;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>A request a service's own test knows its exempt route answers: with no <c>Authorization</c> header, the method and target (<c>GET /pages/about</c>) get this status.</summary>
    public sealed class ExemptProbe
    {
        public ExemptProbe(string method, string target, int expectedStatus = 200, string body = null, string wrongCredentialTarget = null)
        {
            Method = method;
            Target = target;
            ExpectedStatus = expectedStatus;
            Body = body;
            WrongCredentialTarget = wrongCredentialTarget;
        }

        /// <summary>
        /// For a <see cref="TokenExemptionMode.SelfAuthenticated"/> route that takes a body: the same request target with a credential that is wrong (the secret in the path
        /// altered). The contract sends a malformed body and a good one to it and requires the host's own <c>401</c>, byte for byte, both times: an endpoint that
        /// binds a typed body parameter has the framework parse it before the handler checks the credential, and answers a <c>400</c> to a stranger who has no credential
        /// (an oracle, and a parse of up to the body limit for every anonymous request). Such an endpoint takes <c>HttpContext</c> and reads the body itself, after the check.
        /// </summary>
        public string WrongCredentialTarget { get; }

        public string Method { get; }

        /// <summary>The request target as it is written, a path with or without a query string.</summary>
        public string Target { get; }

        /// <summary>The status the route answers: never 401, which the host's guard also gives (a test of a route that answered 401 would prove nothing).</summary>
        public int ExpectedStatus { get; }

        public string Body { get; }

        /// <summary>The <c>Content-Type</c> sent with a body (<c>application/json</c> unless the route takes another).</summary>
        public string ContentType { get; init; } = "application/json";

        public string Path { get { int query = Target.IndexOf('?'); return query < 0 ? Target : Target.Substring(0, query); } }

        /// <summary>
        /// For a <see cref="TokenExemptionMode.PublicForm"/> route that takes a <c>POST</c>: a form body that carries no form token (and the request has no form cookie). The contract sends it with the
        /// form content type and requires <see cref="NoTokenFormStatus"/>, no <c>Set-Cookie</c> header and no echo of the body: a <c>POST</c> that carries no proof that its page was fetched from here changes nothing.
        /// What it does not change is the service's own test to show (it counts what the route did).
        /// </summary>
        public string NoTokenFormBody { get; init; }

        /// <summary>The status the route answers a <c>POST</c> with no form token: a refusal that is not the host's <c>401</c>.</summary>
        public int NoTokenFormStatus { get; init; } = 400;
    }

    /// <summary>
    /// What a service that exempts routes from the token (<see cref="ServiceAppBuilder.ExemptFromToken"/>) must still prove, and what a service that exempts none must
    /// prove as well: <b>nothing is open but what was declared, and nothing near it is</b>. The requests are written on the wire by hand (<see cref="RawHttp"/>).
    /// <list type="bullet">
    /// <item>With no exemption declared, every path a service might be tempted to leave open gets the one <c>401</c>, byte for byte, with any method.</item>
    /// <item>With exemptions: each declared route has a probe that is let through with no token and gets the status the route gives, <b>in every spelling routing accepts</b> (another
    /// case, a trailing <c>/</c>: an exemption follows what the router decided); every other method on it, and every near-miss of the declared path (a trailing <c>.</c>, <c>//</c>, an encoded
    /// <c>?</c>, <c>;</c>, <c>%2e</c>, a prefix without its slash, a sibling that begins with the prefix's letters, a way up out of the prefix, an escaped <c>/</c>, an encoded letter that is not
    /// ASCII, a very long name) gets the identical <c>401</c> of an unknown path (or, on a service that declared that unknown paths are <c>404</c>, a <c>404</c> identical to an unknown path's:
    /// never the route's own answer).</item>
    /// <item>The token presented to an exempt route is not echoed in its answer.</item>
    /// </list>
    /// </summary>
    public static class ExemptContract
    {
        /// <summary>
        /// The size of the large body sent with a wrong credential. A service that answers 401 and closes without reading 200 kB makes Windows reset the connection and drop the
        /// answer the client has not read yet (a TCP reset discards unread data there; Linux delivers it), so on Windows the body is one the socket buffers absorb: still unread
        /// and unparsed by the guard, which is what the probe proves, but with an answer that arrives.
        /// </summary>
        private static readonly int LargeBody = OperatingSystem.IsWindows() ? 20_000 : 200_000;

        private const string UnknownPath = "/nothing/here";

        /// <summary>Where a service with no exemption might leave something open: the pages and hooks the planned services have.</summary>
        private static readonly string[] TemptingPaths =
        {
            "/", "/splash", "/terms", "/about", "/help", "/status", "/destinations", "/pages/about", "/public/", "/static/x.css",
            "/offline/secret/SaveMessage/", "/hook/secret/save/", "/robots.txt", "/favicon.ico", "/.well-known/x",
        };

        /// <summary>What a visitor with no usable session may send: an unknown value, a malformed one, an empty one, junk, another cookie only, and one far too long.</summary>
        private static readonly string[] SessionCookieVariants =
        {
            "halcyon_session=" + new string('Q', 43),
            "halcyon_session=",
            "halcyon_session",
            "halcyon_session=;",
            "halcyon_session==",
            "halcyon_session=a=b;halcyon_session=c",
            ";;;",
            "=",
            "=;=;=",
            "other=1",
            "halcyon_session=" + new string('Z', 4000),
            "halcyon_session=%00%ff%zz",
            "\"halcyon_session\"=\"x\"",
        };

        private static readonly string[] AllMethods ={ "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS", "TRACE" };

        /// <param name="baseUrl">The service's address.</param>
        /// <param name="token">The service's token.</param>
        /// <param name="declared">What the running service declared (<c>ServiceApp.TokenExemptions</c>).</param>
        /// <param name="probes">What the service's own test says its exempt routes answer.</param>
        /// <param name="unknownPathsAre404">True for a service that declared <see cref="ServiceAppBuilder.AnswerUnknownPaths"/>: a path that matches no endpoint is then a <c>404</c>, and a path that
        /// matches one the token protects (or a method it does not take) is still the one <c>401</c>, for which <paramref name="protectedRoute"/> is the sample.</param>
        /// <param name="protectedRoute">A route of the service that needs the token and answers <c>GET</c>; only needed when <paramref name="unknownPathsAre404"/>.</param>
        public static async Task Assert(string baseUrl, string token, IReadOnlyList<TokenExemptRoute> declared, IEnumerable<ExemptProbe> probes, bool unknownPathsAre404 = false, string protectedRoute = null)
        {
            Uri uri = new Uri(baseUrl);
            List<ExemptProbe> probeList = probes.ToList();

            Baselines baselines = new Baselines
            {
                Unknown = await RawHttp.Send(uri, "GET", UnknownPath),
                UnknownHead = await RawHttp.Send(uri, "HEAD", UnknownPath),
                UnknownIs404 = unknownPathsAre404,
            };
            if (unknownPathsAre404)
            {
                NUnitAssert.That(protectedRoute, Is.Not.Null, "a service that answers unknown paths 404 names a route that needs the token");
                NUnitAssert.That(baselines.Unknown.Status, Is.EqualTo(404), "an unknown path with no token");
                NUnitAssert.That(baselines.UnknownHead.Status, Is.EqualTo(404));
                baselines.Refused = await RawHttp.Send(uri, "GET", protectedRoute);
                baselines.RefusedHead = await RawHttp.Send(uri, "HEAD", protectedRoute);
            }
            else
            {
                baselines.Refused = baselines.Unknown;
                baselines.RefusedHead = baselines.UnknownHead;
            }
            NUnitAssert.That(baselines.Refused.Status, Is.EqualTo(401), "a path that needs the token, with no token");
            NUnitAssert.That(baselines.RefusedHead.Status, Is.EqualTo(401));

            if (declared.Count == 0)
            {
                NUnitAssert.That(probeList, Is.Empty, "the service declares no exempt route, so there is nothing for a probe to prove");
                foreach (string path in TemptingPaths)
                {
                    foreach (string method in AllMethods)
                        AssertRefused(baselines, await RawHttp.Send(uri, method, path), method, path);
                }
                return;
            }

            foreach (TokenExemptRoute route in declared)
            {
                // Each declared route is shown to pass the guard: a probe that it matches, with a status that is not the guard's own.
                List<ExemptProbe> mine = probeList.Where(p => p.ExpectedStatus != 401 && IsProbeOf(route, p)).ToList();
                NUnitAssert.That(mine, Is.Not.Empty, "the exempt route " + route.Template + " has no probe that proves it passes the guard: add an ExemptProbe for it that is not a 401");

                foreach (ExemptProbe probe in mine)
                {
                    RawAnswer answer = await RawHttp.Send(uri, probe.Method, probe.Target, probe.Body, "Content-Type: " + probe.ContentType);
                    NUnitAssert.That(answer.Status, Is.EqualTo(probe.ExpectedStatus), probe.Method + " " + probe.Target + " with no token (" + answer.Body + ")");

                    // The token a caller sends to a route that does not need it is not sent back.
                    RawAnswer withToken = await RawHttp.Send(uri, probe.Method, probe.Target, probe.Body, "Authorization: Bearer " + token, "Content-Type: " + probe.ContentType);
                    NUnitAssert.That(withToken.Text, Does.Not.Contain(token), probe.Method + " " + probe.Target + " echoed the token it was sent");
                    NUnitAssert.That(withToken.Status, Is.EqualTo(probe.ExpectedStatus), probe.Method + " " + probe.Target + " with the token");
                }

                // An exemption follows what the router decided: the same request in every spelling routing accepts (another case, a trailing / added or taken away) reaches the same route
                // and gets the same status with no token. A page or a form is the route's, so only the status is compared (a relative link in a body depends on the path asked for).
                foreach (ExemptProbe probe in mine.Where(p => p.Method == "GET" || p.Method == "HEAD"))
                {
                    foreach (string spelling in Spellings(probe.Path))
                    {
                        RawAnswer other = await RawHttp.Send(uri, probe.Method, spelling);
                        NUnitAssert.That(other.Status, Is.EqualTo(probe.ExpectedStatus), probe.Method + " " + spelling + " is the same route as " + probe.Path + " and is exempt in the same way (" + other.Body + ")");
                    }
                }

                // A self-authenticated route that takes a body checks the credential before it reads or parses the body.
                if (route.Mode == TokenExemptionMode.SelfAuthenticated && route.Methods.Contains("POST"))
                {
                    List<ExemptProbe> withWrong = mine.Where(p => p.Method == "POST" && p.WrongCredentialTarget != null).ToList();
                    NUnitAssert.That(withWrong, Is.Not.Empty, "the self-authenticated route " + route.Template
                        + " needs a POST probe with a WrongCredentialTarget: the contract proves a wrong credential is refused before the body is read");
                    foreach (ExemptProbe probe in withWrong)
                    {
                        foreach (string body in new[] { "{not json", "{}", "[1,2", "", new string('x', LargeBody) })
                        {
                            RawAnswer wrong = await RawHttp.Send(uri, "POST", probe.WrongCredentialTarget, body, "Content-Type: " + probe.ContentType);
                            AssertRefused(baselines, wrong, "POST", probe.WrongCredentialTarget + " (a wrong credential, a body of " + body.Length + " characters)");
                        }

                        // The same wrong credential, the path spelled another way routing accepts: still the route's own refusal in the host's bytes, never the page of a stranger.
                        foreach (string spelling in Spellings(probe.WrongCredentialTarget))
                            AssertRefused(baselines, await RawHttp.Send(uri, "POST", spelling, "{}", "Content-Type: " + probe.ContentType), "POST", spelling + " (a wrong credential)");
                    }
                }

                // A public form takes a POST from a stranger, so the host bounds it and the route must refuse one that carries no proof of its form.
                if ((route.Mode == TokenExemptionMode.PublicForm || route.Mode == TokenExemptionMode.Session) && route.Methods.Contains("POST"))
                {
                    List<ExemptProbe> forms = mine.Where(p => p.Method == "POST" && p.NoTokenFormBody != null).ToList();
                    NUnitAssert.That(forms, Is.Not.Empty, "the public form " + route.Template
                        + " needs a POST probe with a NoTokenFormBody: the contract proves that a POST with no form token is refused and changes nothing");
                    foreach (ExemptProbe probe in forms)
                    {
                        const string FormType = "application/x-www-form-urlencoded";
                        RawAnswer noToken = await RawHttp.Send(uri, "POST", probe.Target, probe.NoTokenFormBody, "Content-Type: " + FormType);
                        NUnitAssert.That(noToken.Status, Is.EqualTo(probe.NoTokenFormStatus), "POST " + probe.Target + " with no form token (" + noToken.Body + ")");
                        NUnitAssert.That(noToken.Headers, Does.Not.Contain("set-cookie"), "a refused form post sets no cookie");
                        NUnitAssert.That(noToken.Text, Does.Not.Contain(probe.NoTokenFormBody), "a refused form post does not echo what was posted");

                        // The host's bound (16 KiB) and the one content type, before the route sees the body.
                        RawAnswer tooBig = await RawHttp.Send(uri, "POST", probe.Target, "a=" + new string('x', TokenExemptRoute.MaximumFormBytes), "Content-Type: " + FormType);
                        NUnitAssert.That(tooBig.Status, Is.EqualTo(413), "a form body over " + TokenExemptRoute.MaximumFormBytes + " bytes");
                        foreach (string wrongType in new[] { "application/json", "text/plain", "multipart/form-data; boundary=x", "application/x-www-form-urlencodedx", "text/xml" })
                        {
                            RawAnswer wrong = await RawHttp.Send(uri, "POST", probe.Target, probe.NoTokenFormBody, "Content-Type: " + wrongType);
                            NUnitAssert.That(wrong.Status, Is.EqualTo(415), "a form post with the content type " + wrongType);
                        }
                        RawAnswer noType = await RawHttp.Send(uri, "POST", probe.Target, probe.NoTokenFormBody);
                        NUnitAssert.That(noType.Status, Is.EqualTo(415), "a form post with no content type");
                    }
                }

                // A session route is a page for a visitor who holds a cookie. A visitor who holds none, an unknown one or a malformed one is not refused and is not told which of the three it was:
                // the route's own page, the same status and the same bytes, never the host's 401 and never an error (ADR 0051 decision 10.7).
                if (route.Mode == TokenExemptionMode.Session)
                {
                    foreach (ExemptProbe probe in mine.Where(p => p.Method == "GET" || p.Method == "HEAD"))
                    {
                        RawAnswer none = await RawHttp.Send(uri, probe.Method, probe.Target);
                        NUnitAssert.That(none.Status, Is.EqualTo(probe.ExpectedStatus), probe.Method + " " + probe.Target + " with no cookie");
                        foreach (string cookie in SessionCookieVariants)
                        {
                            RawAnswer other = await RawHttp.Send(uri, probe.Method, probe.Target, "Cookie: " + cookie);
                            string what = probe.Method + " " + probe.Target + " with the cookie header '" + (cookie.Length > 40 ? cookie.Substring(0, 40) + "..." : cookie) + "'";
                            NUnitAssert.That(other.Status, Is.EqualTo(probe.ExpectedStatus), what);
                            NUnitAssert.That(other.Body, Is.EqualTo(none.Body), what + " must be answered as no cookie is: the page does not say which it was");
                        }

                        // Two Cookie headers, one of them a made-up session.
                        RawAnswer two = await RawHttp.Send(uri, probe.Method, probe.Target, "Cookie: a=b", "Cookie: halcyon_session=" + new string('Q', 43));
                        NUnitAssert.That(two.Status, Is.EqualTo(probe.ExpectedStatus), probe.Method + " " + probe.Target + " with two cookie headers");
                        NUnitAssert.That(two.Body, Is.EqualTo(none.Body));
                    }
                }

                // Every other method on a path the route covers.
                ExemptProbe example = mine[0];
                foreach (string method in AllMethods.Where(m => !route.Methods.Contains(m)))
                    AssertRefused(baselines, await RawHttp.Send(uri, method, example.Path, method == "POST" ? "{}" : null), method, example.Path);
                AssertRefused(baselines, await RawHttp.Send(uri, route.Methods[0].ToLowerInvariant(), example.Path), route.Methods[0].ToLowerInvariant(), example.Path);

                // And every way of writing something close to the declared path.
                foreach (string target in NearMisses(route, example.Path))
                {
                    foreach (string method in route.Methods)
                        AssertRefused(baselines, await RawHttp.Send(uri, method, target, method == "POST" ? "{}" : null), method, target);
                }
            }

            // The service's own token-protected paths and the health lookalikes are still what they were: PathContract proves those.
        }

        /// <summary>The other ways of writing a request path that routing accepts as the same route: the whole path in upper case, and a trailing <c>/</c> added or taken away (each with the other).</summary>
        public static IEnumerable<string> Spellings(string path)
        {
            string toggled = path.Length > 1 && path.EndsWith("/", StringComparison.Ordinal) ? path.TrimEnd('/') : path + "/";
            string upper = path.ToUpperInvariant();
            string upperToggled = upper.Length > 1 && upper.EndsWith("/", StringComparison.Ordinal) ? upper.TrimEnd('/') : upper + "/";
            return new[] { toggled, upper, upperToggled }.Distinct(StringComparer.Ordinal).Where(p => p != path);
        }

        /// <summary>True when the probe is a request to this route as written: its method is one of the route's, and its path is the route's (an exact path, case and one trailing slash aside) or under its prefix.</summary>
        private static bool IsProbeOf(TokenExemptRoute route, ExemptProbe probe)
        {
            if (!route.Methods.Contains(probe.Method))
                return false;
            string path = probe.Path;
            return route.IsPrefix
                ? path.StartsWith(route.Path, StringComparison.OrdinalIgnoreCase)
                : String.Equals(path.TrimEnd('/'), route.Path.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>What a refusal looks like on this service: the answer to a path that needs the token, and to an unknown one (the same, unless the service answers unknown paths 404).</summary>
        private sealed class Baselines
        {
            public RawAnswer Unknown, UnknownHead, Refused, RefusedHead;
            public bool UnknownIs404;
        }

        /// <summary>
        /// The paths that are not the route's and must be refused. An exact path is varied as a whole; a prefix is varied in its own part and the name under it is left
        /// alone, because what comes under a prefix is the service's to answer.
        /// </summary>
        public static IEnumerable<string> NearMisses(TokenExemptRoute route, string examplePath)
        {
            string path = route.Path;
            List<string> misses = new List<string>();

            if (!route.IsPrefix)
            {
                misses.Add(path + ".");
                misses.Add(path + "x");
                misses.Add(path + "%2e");
                misses.Add(path + "%3Fx");
                misses.Add(path + "%3F");
                misses.Add(path + ";x");
                misses.Add(path + "%23x");
                misses.Add(path + "%20");
                misses.Add(path + "%2F");
                misses.Add(path + "//");
                misses.Add(path.Substring(0, path.Length - 1));
                misses.Add("/" + path);
                misses.Add(path.Replace("/", "//"));
                misses.Add(path.Insert(path.Length / 2 + 1, "%2F"));
                misses.Add(path + "%C3%A9");
                if (path.Length > 3)
                    misses.Add(path.Substring(0, 2) + "%2e" + path.Substring(2));
            }
            else
            {
                string stem = path.TrimEnd('/');
                misses.Add(stem);                                         // the prefix without its slash
                misses.Add(stem + "X/" + "a");                            // a sibling that begins with the same letters
                misses.Add(stem + "X");
                misses.Add(stem + ".");
                misses.Add("/" + stem + "/a");                            // //pages/a
                misses.Add(stem.Replace("/", "//") + "/a");
                misses.Add(stem + "%2F" + "a");
                misses.Add(stem + "%3Fx/a");
            }

            // Another case and a trailing / are not near-misses: routing accepts both, so they are the same route (<see cref="Spellings"/>).

            if (route.IsPrefix)
            {
                // Ways up out of the prefix, and ways of writing the name that are not a name: all of them end up outside it or are not clean.
                misses.Add(path + "../health");                          // /pages/../health: a health lookalike, normalised away from the prefix
                misses.Add(path + "../" + UnknownPath.TrimStart('/'));
                misses.Add(path + "%2e%2e/" + UnknownPath.TrimStart('/'));
                misses.Add(path + "..%2f" + UnknownPath.TrimStart('/'));
                misses.Add(path + "%2e%2e%2f" + UnknownPath.TrimStart('/'));
                misses.Add(path + "a//b");
                misses.Add(path + "a%3Fb");
                misses.Add(path + "a;b");
                misses.Add(path + "a%2Fb");
                misses.Add(path + "a%5Cb");
                misses.Add(path + "a%C3%A9");
                misses.Add(path + "a%20b");
                misses.Add(path + new string('a', TokenExemptRoute.MaximumPathLength));
            }

            return misses.Distinct(StringComparer.Ordinal).Where(m => m != path && m != examplePath);
        }

        private static void AssertRefused(Baselines baselines, RawAnswer actual, string method, string target)
        {
            bool head = method == "HEAD";
            string what = method + " " + (target.Length > 80 ? target.Substring(0, 80) + "..." : target);

            // Where a path matches no endpoint and the service says so, its own 404 is the refusal (what it says is the service's: the pages' own tests pin it); a path that matches an endpoint is the one 401.
            if (baselines.UnknownIs404 && actual.Status == 404)
            {
                NUnitAssert.That(actual.Headers, Does.Not.Contain("set-cookie"), what);
                return;
            }

            RawAnswer expected = head ? baselines.RefusedHead : baselines.Refused;
            NUnitAssert.That(actual.Status, Is.EqualTo(401), what + " must be refused (the answer was " + actual.Status + " " + actual.Body + ")");
            NUnitAssert.That(actual.Body, Is.EqualTo(expected.Body), what + " got a different body from an unknown path's");
            NUnitAssert.That(actual.Headers, Is.EqualTo(expected.Headers), what + " got different headers from an unknown path's");
        }
    }
}
