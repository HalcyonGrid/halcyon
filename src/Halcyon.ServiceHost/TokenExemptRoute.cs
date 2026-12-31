using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.ServiceHost
{
    /// <summary>How an exempt route is protected instead of by the host's token (<see cref="TokenExemptRoute"/>).</summary>
    public enum TokenExemptionMode
    {
        /// <summary>A public page: there is nothing to check, and nothing a caller says changes the answer. Only <c>GET</c> and <c>HEAD</c>.</summary>
        Public,

        /// <summary>
        /// The service's own endpoint checks a credential the host cannot (a shared secret in the path, because the caller cannot send a header). The
        /// endpoint must refuse a missing or wrong credential with <see cref="ServiceResponses.Unauthorized"/>'s bytes, so that it tells a stranger what the host
        /// would have. <c>GET</c>, <c>HEAD</c> and <c>POST</c>.
        /// </summary>
        SelfAuthenticated,

        /// <summary>
        /// A form a stranger posts to (ADR 0051 decision 1.4): a page with no token, and a <c>POST</c> with none. <c>GET</c>, <c>HEAD</c> and <c>POST</c>. The host bounds a <c>POST</c> before the
        /// route reads a byte: one content type (<c>application/x-www-form-urlencoded</c>, any case, with parameters), else <c>415</c>; a body of at most <see cref="TokenExemptRoute.MaximumFormBytes"/>,
        /// else <c>413</c> (a declared length at once, a chunked body when it passes the bound). What the host cannot know is whether the post carries proof that its form was fetched from here (the
        /// service's own form token): the route must refuse one that does not, setting no cookie and echoing nothing, and the shared contract proves that it does.
        /// </summary>
        PublicForm,

        /// <summary>
        /// A page for a visitor who holds a session cookie (ADR 0051 decision 10.7): the cookie is the route's to check, and the host takes and checks no credential. <c>GET</c>, <c>HEAD</c> and <c>POST</c>. What the host
        /// promises is that a visitor with no cookie, an unknown one or a malformed one is <b>never</b> refused with the host's <c>401</c> and never gets an error from the host: the route answers its own plain page
        /// (<c>200</c>), the same bytes whichever of the three it was, and the contract proves it. A <c>POST</c> is bounded exactly as a <see cref="PublicForm"/>'s is (one content type, at most
        /// <see cref="TokenExemptRoute.MaximumFormBytes"/>), and a route that takes one must refuse a post that carries no proof, setting no cookie, echoing nothing and changing nothing.
        /// </summary>
        Session,
    }

    /// <summary>
    /// One route that the host's token guard lets through without <c>Authorization: Bearer</c> (ADR 0033 point 4, docs/service-host.md, "Routes that
    /// need no token"). It exists for two cases only: a public page that a viewer's browser fetches with no token, and a route that the caller cannot put a
    /// header on and that checks a credential of its own. <b>Nothing is exempt unless the service's code declares it</b>, through
    /// <see cref="ServiceAppBuilder.ExemptFromToken"/>: never from configuration, never from a request.
    /// <para>
    /// A route is an exact path or a fixed prefix (which ends in <c>/</c> and is at least one segment), the methods it takes, and a
    /// <see cref="TokenExemptionMode"/>. <b>An exemption follows what the router decided</b>: a request is exempt when routing matched it to an endpoint that the
    /// declaration describes (<see cref="Describes(string, string, string)"/>), whatever case or trailing <c>/</c> the visitor typed, because routing ignores both and
    /// so the exemption cannot be stricter or looser than the route. An exact route describes the endpoint whose route pattern is its path (case ignored, one
    /// trailing <c>/</c> ignored); a prefix describes every endpoint whose route pattern begins with the prefix (<c>/pages/{name}</c> is under <c>/pages/</c>; a
    /// pattern that begins with a parameter, or with a sibling's letters, is not). The method must be one of the route's, exactly and in upper case. On top of that a path
    /// is only ever let through when it is <i>clean</i> (<see cref="IsCleanPath"/>): letters, digits and <c>- . _ ~ /</c> only, no empty segment and no segment of
    /// dots only, so no <c>%</c> escape (a <c>%2F</c> that Kestrel leaves encoded), <c>\</c>, <c>;</c>, control character or non-ASCII letter gets through a prefix, and
    /// nothing that still contains <c>..</c> does. A request that routing did not match to one of the service's own endpoints (a path under a prefix that no endpoint
    /// serves, or a method the endpoint does not take, which routing answers as a <c>405</c> endpoint that is not a route endpoint) is never exempt: it is a <c>401</c>, not a
    /// <c>404</c>, so the answer does not say what is there, unless the service declared that its unknown paths are <c>404</c>
    /// (<see cref="ServiceAppBuilder.AnswerUnknownPaths"/>).
    /// </para>
    /// </summary>
    public sealed class TokenExemptRoute
    {
        /// <summary>The longest path the guard will match; a longer one is not a path of a page or a hook and gets the <c>401</c>.</summary>
        public const int MaximumPathLength = 1024;

        /// <summary>The largest body of a <c>POST</c> to a <see cref="TokenExemptionMode.PublicForm"/> route: 16 KiB. A sign-up form is a few short fields.</summary>
        public const int MaximumFormBytes = 16 * 1024;

        /// <summary>The one content type a <see cref="TokenExemptionMode.PublicForm"/> <c>POST</c> may have (compared without case, parameters such as the charset ignored).</summary>
        public const string FormContentType = "application/x-www-form-urlencoded";

        private static readonly string[] PublicMethods = { "GET", "HEAD" };
        private static readonly string[] SelfAuthenticatedMethods = { "GET", "HEAD", "POST" };

        private readonly string[] m_methods;

        private TokenExemptRoute(string path, bool isPrefix, TokenExemptionMode mode, string[] methods)
        {
            if (!IsCleanPath(path))
                throw new ArgumentException("An exempt route's path is made of letters, digits and - . _ ~ / only, starts with / and has no empty segment and no segment of dots: '" + path + "'.", nameof(path));
            if (path.Length > MaximumPathLength)
                throw new ArgumentException("An exempt route's path is at most " + MaximumPathLength + " characters.", nameof(path));
            if (isPrefix && (path.Length < 2 || path[path.Length - 1] != '/'))
                throw new ArgumentException("An exempt prefix ends with / and has at least one segment ('/pages/'): '" + path + "'.", nameof(path));

            if (methods == null || methods.Length == 0)
                throw new ArgumentException("An exempt route names the methods it takes.", nameof(methods));
            if (!Enum.IsDefined(mode))
                throw new ArgumentOutOfRangeException(nameof(mode));
            string[] offered = mode == TokenExemptionMode.Public ? PublicMethods : SelfAuthenticatedMethods;
            foreach (string method in methods)
            {
                if (Array.IndexOf(offered, method) < 0)
                {
                    throw new ArgumentException("A " + mode + " route takes " + String.Join(", ", offered) + " (upper case) and nothing else, not '" + method + "'.", nameof(methods));
                }
            }
            if (methods.Distinct(StringComparer.Ordinal).Count() != methods.Length)
                throw new ArgumentException("An exempt route names each method once.", nameof(methods));

            Path = path;
            IsPrefix = isPrefix;
            Mode = mode;
            m_methods = (string[])methods.Clone();
        }

        /// <summary>One path (<c>/terms</c>): the endpoint with that route pattern, reached however routing accepts it (<c>/terms/</c> and <c>/Terms</c> are the same route; <c>/terms.</c> and <c>/terms/x</c> are other paths and need the token).</summary>
        public static TokenExemptRoute Exact(string path, TokenExemptionMode mode, params string[] methods)
        {
            return new TokenExemptRoute(path, false, mode, methods);
        }

        /// <summary>Every endpoint whose route pattern begins with a fixed prefix, which ends in <c>/</c> (<c>/pages/</c> describes <c>/pages/{name}</c>, and not <c>/pages</c>, <c>/pagesX</c> or <c>/{name}</c>).</summary>
        public static TokenExemptRoute Prefix(string prefix, TokenExemptionMode mode, params string[] methods)
        {
            return new TokenExemptRoute(prefix, true, mode, methods);
        }

        /// <summary>The exact path, or the prefix.</summary>
        public string Path { get; }

        public bool IsPrefix { get; }

        public TokenExemptionMode Mode { get; }

        public IReadOnlyList<string> Methods { get { return m_methods; } }

        /// <summary>The route as the start-up log writes it: <c>GET,HEAD /pages/*</c>, <c>POST /hook/*</c> or <c>GET /terms</c>. Never a request's path.</summary>
        public string Template
        {
            get { return String.Join(",", m_methods) + " " + Path + (IsPrefix ? "*" : String.Empty); }
        }

        /// <summary>
        /// True when this request is the route's: routing matched it to <paramref name="endpoint"/> (<see cref="Describes(string, string, string)"/> has the rule), the method is one
        /// of the route's and the decoded path is clean.
        /// </summary>
        internal bool Describes(RouteEndpoint endpoint, string method, string decodedPath)
        {
            return endpoint != null && Describes(endpoint.RoutePattern.RawText, method, decodedPath);
        }

        /// <summary>
        /// The rule, on the endpoint's route pattern as the service mapped it (<c>/terms</c>, <c>/pages/{name}</c>, <c>/hook/{secret}/save/</c>). An exact route describes the endpoint whose pattern is its path,
        /// compared without case and without one trailing <c>/</c> (routing accepts both spellings of a request, so a pattern spelled either way is the same route); a prefix describes an endpoint whose pattern begins
        /// with it, without case. The decoded request path is not compared with the declared one at all (that is what the router decided), only checked to be clean (<see cref="IsCleanPath"/>) and the method to be
        /// one of the route's, exactly and in upper case.
        /// </summary>
        internal bool Describes(string endpointPattern, string method, string decodedPath)
        {
            if (String.IsNullOrEmpty(endpointPattern) || Array.IndexOf(m_methods, method) < 0 || !IsCleanPath(decodedPath))
                return false;

            string pattern = endpointPattern[0] == '/' ? endpointPattern : "/" + endpointPattern;
            return IsPrefix
                ? pattern.StartsWith(Path, StringComparison.OrdinalIgnoreCase)
                : String.Equals(WithoutTrailingSlash(pattern), WithoutTrailingSlash(Path), StringComparison.OrdinalIgnoreCase);
        }

        private static string WithoutTrailingSlash(string path)
        {
            return path.Length > 1 && path[path.Length - 1] == '/' ? path.Substring(0, path.Length - 1) : path;
        }

        /// <summary>
        /// True for a path that is only what a page or a hook is called: it starts with <c>/</c>; its characters are letters, digits and <c>- . _ ~ /</c>; no
        /// segment is empty (no <c>//</c>), except that the last may be (a trailing <c>/</c>); and no segment is made of dots only (<c>.</c>, <c>..</c>,
        /// <c>...</c>). A <c>%</c> is not in the set: Kestrel decodes what it may, and leaves <c>%2F</c> and the like encoded in the path, which a handler
        /// that decodes again would turn into a separator.
        /// </summary>
        internal static bool IsCleanPath(string path)
        {
            if (String.IsNullOrEmpty(path) || path[0] != '/' || path.Length > MaximumPathLength)
                return false;

            int segmentStart = 1;
            for (int i = 1; i <= path.Length; i++)
            {
                bool end = i == path.Length;
                char c = end ? '/' : path[i];
                if (c == '/')
                {
                    int length = i - segmentStart;
                    if (length == 0 && !end)
                        return false;
                    if (length > 0 && OnlyDots(path, segmentStart, length))
                        return false;
                    segmentStart = i + 1;
                }
                else if (!IsNameCharacter(c))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool OnlyDots(string path, int start, int length)
        {
            for (int i = start; i < start + length; i++)
            {
                if (path[i] != '.')
                    return false;
            }

            return true;
        }

        private static bool IsNameCharacter(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '.' || c == '_' || c == '~';
        }

        /// <summary>True when some path could match both routes: the same exact path, an exact path under a prefix, or one prefix inside another. Routing ignores case, so this does too.</summary>
        internal bool Overlaps(TokenExemptRoute other)
        {
            return Overlaps(Path, IsPrefix, other.Path, other.IsPrefix);
        }

        internal static bool Overlaps(string a, bool aIsPrefix, string b, bool bIsPrefix)
        {
            if (!aIsPrefix && !bIsPrefix)
                return String.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            if (aIsPrefix && bIsPrefix)
                return a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
            return aIsPrefix ? b.StartsWith(a, StringComparison.OrdinalIgnoreCase) : a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The service declared an exempt route the host refuses (it collides with a health path, the admin API's namespace or another exempt route). A mistake in the service's code, found at start-up.</summary>
    public sealed class TokenExemptionException : InvalidOperationException
    {
        public TokenExemptionException(string message) : base(message)
        {
        }
    }

    /// <summary>The rules for a set of declared exempt routes, checked once when the host is built.</summary>
    internal static class TokenExemptions
    {
        /// <summary>The most routes a service may exempt. A service that needs more is a web site and should not be on this host.</summary>
        public const int MaximumRoutes = 32;

        /// <summary>
        /// What no service may exempt, each as (path, is a prefix): the health namespace (the three probes are open already, and nothing else under
        /// <c>/health</c> may be), the admin API's <c>/v1</c> (its routes are token-protected and must stay so, whichever listener serves them
        /// when it moves) and <c>/admin</c> (the conventional name of a service's operator hooks).
        /// </summary>
        private static readonly (string Path, bool IsPrefix)[] Reserved =
        {
            ("/health", false), ("/health/", true),
            ("/v1", false), ("/v1/", true),
            ("/admin", false), ("/admin/", true),
        };

        /// <exception cref="TokenExemptionException">A route collides with something reserved, or with another exempt route.</exception>
        public static void Validate(IReadOnlyList<TokenExemptRoute> routes)
        {
            if (routes.Count > MaximumRoutes)
                throw new TokenExemptionException("A service exempts at most " + MaximumRoutes + " routes from the token; this one declares " + routes.Count + ".");

            for (int i = 0; i < routes.Count; i++)
            {
                TokenExemptRoute route = routes[i];
                foreach ((string path, bool isPrefix) in Reserved)
                {
                    if (TokenExemptRoute.Overlaps(route.Path, route.IsPrefix, path, isPrefix))
                    {
                        throw new TokenExemptionException("The route " + route.Template + " cannot be exempt from the token: it overlaps " + path
                            + ", which is reserved (the health endpoints, the admin API's /v1, and /admin).");
                    }
                }

                for (int j = i + 1; j < routes.Count; j++)
                {
                    if (route.Overlaps(routes[j]))
                        throw new TokenExemptionException("The exempt routes " + route.Template + " and " + routes[j].Template + " overlap: declare each path once.");
                }
            }
        }

        private static string ModeName(TokenExemptionMode mode)
        {
            switch (mode)
            {
                case TokenExemptionMode.Public: return "public";
                case TokenExemptionMode.PublicForm: return "public form";
                case TokenExemptionMode.Session: return "session";
                default: return "self-authenticated";
            }
        }

        /// <summary>The routes as the start-up log lists them.</summary>
        public static string Describe(IReadOnlyList<TokenExemptRoute> routes)
        {
            return String.Join("; ", routes.Select(route => route.Template + " (" + ModeName(route.Mode) + ")"));
        }
    }
}
