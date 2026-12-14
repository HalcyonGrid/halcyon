using System;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Halcyon.GridPages
{
    /// <summary>
    /// What every page that takes a form or shows an account has in common (ADR 0051 decisions 4.6, 4.7 and 11.2): the headers of a page that must not be cached, framed or given a script; the check that a post came from this
    /// site; and the address of the visitor, as the pages work it out. Shared by the sign-up forms and the account pages, so that one rule is written once.
    /// </summary>
    internal static class PageSecurity
    {
        /// <summary>The policy of ADR 4.7: nothing loads but the page's own inline style and data images, a form posts only to this site, nothing may frame the page and no base address may be set. No script is allowed anywhere.</summary>
        public const string Policy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";

        /// <summary>
        /// The referrer policy of every form page: <c>same-origin</c>. A browser sends <c>Origin: null</c> on a post whose referrer policy is <c>no-referrer</c>, even to the page's own site (the Fetch standard, "append a request
        /// Origin header", https://fetch.spec.whatwg.org/#append-a-request-origin-header), and <see cref="FromThisSite(HttpContext, GridPagesSettings, string)"/> refuses a null origin, so <c>no-referrer</c> would refuse every real
        /// post. Under <c>same-origin</c> a post to this site carries its real <c>Origin</c>, a post from another site still carries <c>null</c> (and is refused), and no <c>Referer</c> ever goes to another site.
        /// </summary>
        public const string ReferrerPolicy = "same-origin";

        /// <summary>The headers of ADR 4.7, set on every page that holds a form or a session: no store, no sniffing, a referrer only to this site, no framing, and the policy.</summary>
        public static void Harden(HttpContext context)
        {
            IHeaderDictionary headers = context.Response.Headers;
            headers["Cache-Control"] = "no-store";
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = ReferrerPolicy;
            headers["X-Frame-Options"] = "DENY";
            headers["Content-Security-Policy"] = Policy;
        }

        /// <summary>
        /// A form post from a page of this site. The <c>Origin</c> must be there and be the pages' own: the address in <c>public_url</c> when it is set, otherwise the host the request was addressed to. A
        /// <c>Sec-Fetch-Site</c> header, where the browser sends one, must say <c>same-origin</c>. A post that fails is logged for the operator (<see cref="Refused"/>) and the caller answers it with the one sentence.
        /// </summary>
        public static bool FromThisSite(HttpContext context, GridPagesSettings settings, string form)
        {
            string problem = OriginProblem(context, settings);
            if (problem == null)
                return true;

            Refused(settings, form, problem);
            return false;
        }

        /// <summary>The reason code (<see cref="Reasons"/>) the post does not come from this site, or null when it does.</summary>
        internal static string OriginProblem(HttpContext context, GridPagesSettings settings)
        {
            StringValues fetchSite = context.Request.Headers["Sec-Fetch-Site"];
            if (fetchSite.Count > 0 && !(fetchSite.Count == 1 && String.Equals(fetchSite[0], "same-origin", StringComparison.OrdinalIgnoreCase)))
                return "fetch_site_not_same_origin";

            StringValues origins = context.Request.Headers.Origin;
            if (origins.Count == 0)
                return "origin_missing";
            if (origins.Count == 1 && String.Equals(origins[0], "null", StringComparison.Ordinal))
                return "origin_null";
            if (origins.Count != 1 || !Uri.TryCreate(origins[0], UriKind.Absolute, out Uri origin)
                || (origin.Scheme != Uri.UriSchemeHttp && origin.Scheme != Uri.UriSchemeHttps) || origin.AbsolutePath != "/" || origins[0].EndsWith("/", StringComparison.Ordinal))
            {
                return "origin_malformed";
            }

            bool own;
            if (settings.PublicUrl.Length > 0)
            {
                own = Uri.TryCreate(settings.PublicUrl, UriKind.Absolute, out Uri configured)
                    && String.Equals(configured.Scheme, origin.Scheme, StringComparison.OrdinalIgnoreCase)
                    && String.Equals(configured.Authority, origin.Authority, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                own = Uri.TryCreate(origin.Scheme + "://" + context.Request.Host.Value, UriKind.Absolute, out Uri addressed)
                    && String.Equals(addressed.Authority, origin.Authority, StringComparison.OrdinalIgnoreCase);
            }

            return own ? null : "origin_other_site";
        }

        /// <summary>What an operator is told for each reason a form post can be refused. Never a value the visitor sent: the reason says which check failed and what to look at.</summary>
        private static readonly System.Collections.Generic.Dictionary<string, string> Reasons = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["no_form_tokens"] = "the pages have no account service configured, so there is no form token key and no form can be checked",
            ["no_form_cookie"] = "the form cookie was not sent",
            ["form_unreadable"] = "the body could not be read as a form",
            ["form_token_mismatch"] = "the form token field was missing, sent twice or did not match the form cookie",
            ["anti_forgery_mismatch"] = "the anti-forgery field was missing, sent twice or did not match the session's",
            ["field_sent_twice"] = "a field of the form was sent twice",
            ["origin_missing"] = "the Origin header was not sent",
            ["origin_null"] = "the Origin header was the word null, which a browser sends for a post from another site or for a page sent with Referrer-Policy: no-referrer",
            ["origin_malformed"] = "the Origin header was not one http or https origin",
            ["origin_other_site"] = "the Origin header is not this site's address: it must be the address in public_url, or when that is not set the host the pages are reached at (a proxy that rewrites Host needs public_url)",
            ["fetch_site_not_same_origin"] = "the Sec-Fetch-Site header did not say same-origin",
        };

        /// <summary>
        /// Tells the operator, in one line at Info, which check refused a form post (<paramref name="form"/> is the page's own fixed name, <paramref name="reason"/> a key of <see cref="Reasons"/>), never a value the visitor sent.
        /// At most one line a minute for each form and reason, so a flood of refused posts cannot fill the log. The visitor is answered with <see cref="FormRefusal.Sentence"/> whatever the reason (ADR 0051 decision 4.6).
        /// </summary>
        public static void Refused(GridPagesSettings settings, string form, string reason)
        {
            settings.RefusalLog.Info(form + "|" + reason, GridPagesService.LogTag + " [GridPages] A " + form + " form post was refused (" + reason + "): " + Reasons[reason]
                + ". The visitor was shown the one sentence for every refusal. This line is logged at most once a minute for each form and reason.");
        }

        /// <summary>The visitor's address, from the one place the pages work it out (<see cref="ClientAddress"/>).</summary>
        public static string Address(HttpContext context, GridPagesSettings settings)
        {
            AdviseAboutProxies(context, settings);
            return ClientAddress.Of(context.Connection.RemoteIpAddress, context.Request.Headers[Halcyon.Framework.ForwardedAddress.HeaderName].ToArray(), settings.TrustedProxies);
        }

        /// <summary>
        /// Once per process, when the account service is in use, <c>trusted_proxies</c> is empty and a visitor connects from a private address: that is a proxy the pages do not believe, so every visitor is counted under the
        /// proxy's address and the limits that count by address (sign-up, the password asked again, refused exchanges, password reset) count a stranger's tries against everyone (review L5 of item C4, M1 of item C3). Names the key; never an address.
        /// </summary>
        private static void AdviseAboutProxies(HttpContext context, GridPagesSettings settings)
        {
            if (settings.TrustedProxies.Count > 0 || String.IsNullOrEmpty(settings.AccountServiceUrl) || !ChannelAdvice.IsPrivateOrLoopback(context.Connection.RemoteIpAddress))
                return;
            if (System.Threading.Interlocked.Exchange(ref settings.ProxyAdviceGiven, 1) != 0)
                return;

            log4net.LogManager.GetLogger(typeof(PageSecurity)).Warn(GridPagesService.LogTag + " [GridPages] trusted_proxies is not set, but a visitor reached the pages from a private address. "
                + "If a reverse proxy sits in front of the pages, every visitor is counted under the proxy's address, and one visitor's wrong passwords, refused sign-ins and wrong password reset codes count against all of them (and ten wrong password reset codes an hour stop the reset for every visitor). Set trusted_proxies to the proxy's address (account_service_url is set, so the pages count by address).");
        }
    }
}
