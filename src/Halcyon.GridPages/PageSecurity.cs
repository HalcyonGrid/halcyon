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

        /// <summary>The headers of ADR 4.7, set on every page that holds a form or a session: no store, no sniffing, no referrer, no framing, and the policy.</summary>
        public static void Harden(HttpContext context)
        {
            IHeaderDictionary headers = context.Response.Headers;
            headers["Cache-Control"] = "no-store";
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            headers["X-Frame-Options"] = "DENY";
            headers["Content-Security-Policy"] = Policy;
        }

        /// <summary>
        /// A form post from a page of this site. The <c>Origin</c> must be there and be the pages' own: the address in <c>public_url</c> when it is set, otherwise the host the request was addressed to. A
        /// <c>Sec-Fetch-Site</c> header, where the browser sends one, must say <c>same-origin</c>.
        /// </summary>
        public static bool FromThisSite(HttpContext context, GridPagesSettings settings)
        {
            StringValues fetchSite = context.Request.Headers["Sec-Fetch-Site"];
            if (fetchSite.Count > 0 && !(fetchSite.Count == 1 && String.Equals(fetchSite[0], "same-origin", StringComparison.OrdinalIgnoreCase)))
                return false;

            StringValues origins = context.Request.Headers.Origin;
            if (origins.Count != 1 || !Uri.TryCreate(origins[0], UriKind.Absolute, out Uri origin)
                || (origin.Scheme != Uri.UriSchemeHttp && origin.Scheme != Uri.UriSchemeHttps) || origin.AbsolutePath != "/" || origins[0].EndsWith("/", StringComparison.Ordinal))
            {
                return false;
            }

            if (settings.PublicUrl.Length > 0)
            {
                return Uri.TryCreate(settings.PublicUrl, UriKind.Absolute, out Uri own)
                    && String.Equals(own.Scheme, origin.Scheme, StringComparison.OrdinalIgnoreCase)
                    && String.Equals(own.Authority, origin.Authority, StringComparison.OrdinalIgnoreCase);
            }

            return Uri.TryCreate(origin.Scheme + "://" + context.Request.Host.Value, UriKind.Absolute, out Uri addressed)
                && String.Equals(addressed.Authority, origin.Authority, StringComparison.OrdinalIgnoreCase);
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
