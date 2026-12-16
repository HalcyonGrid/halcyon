using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using log4net;
using Microsoft.Extensions.DependencyInjection;

namespace Halcyon.GridPages
{
    /// <summary>
    /// The grid pages process on <see cref="ServiceProgram"/> (brief 39, ADR 0033 point 4). Scaling position: <b>stateless</b>. The process has no state of its
    /// own: content is configuration (a folder every copy mounts), read through a per-copy cache whose bound is <c>cache_seconds</c> (10), so an edit is seen by
    /// every copy within that time; the status is worked out on request from the services' own health endpoints and held per copy for at most
    /// <c>status_cache_seconds</c> (10); there is no timer and no job, so nothing has to run once; every address it hands out comes from a configured
    /// <c>public_url</c> or is relative; SIGTERM turns readiness to 503 first (the host). Any number of copies behind a balancer give the answers one copy would,
    /// within those two bounds (ADR 0032, AGENTS.md rule 13).
    /// <para>
    /// The routes are public: the host's token guard exempts exactly the routes declared below, as the router decides (another case or a trailing slash reaches the same endpoint), for <c>GET</c> and <c>HEAD</c> (and <c>/signup</c>, <c>/signup/status</c>, <c>/password-reset</c> and <c>/account/sign-in</c>, the public forms, for <c>POST</c> too),
    /// answers a path that matches no route with the pages' own <c>404</c> (<see cref="NotFoundPage"/>), and answers its one <c>401</c> to every other request. <see cref="LogTag"/> is the one string that holds the name in a log line.
    /// </para>
    /// </summary>
    public static class GridPagesService
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(GridPagesService));

        /// <summary>The wire contract's version (<c>/gridpages/v1/service</c>), a contract from its first release (ADR 0029 point 5).</summary>
        public const int Contract = 1;

        /// <summary>What a log line of this process starts with.</summary>
        public const string LogTag = "[GRID PAGES]";

        public static readonly ServiceDefinition<GridPagesSettings> Definition = CreateDefinition(OpenCore);

        /// <summary>
        /// The definition, with the source of the two things that come from the core database (the registered regions and the counts) given by <paramref name="core"/>:
        /// the real one reads MySQL, a test's is a stand-in. <c>null</c>, or a pair of nulls, means no database.
        /// </summary>
        internal static ServiceDefinition<GridPagesSettings> CreateDefinition(
            Func<GridPagesSettings, (Func<CancellationToken, Task<IReadOnlyList<string>>> Regions, Func<CancellationToken, Task<CoreCounts>> Counts)> core)
        {
            return new ServiceDefinition<GridPagesSettings>(
                GridPagesSettings.SectionName, "GRID PAGES", "gridpages.toml", GridPagesSettings.FromConfig, (builder, settings) => Configure(builder, settings, core))
            {
                // The connection string holds the database password: accepted from the environment or a _file key, refused in the settings file like the token.
                SecretKeys = new[] { "core_connection_string", "account_service_token" },
                // The core series, when the pages read the core database at all (no connection string means no database); before the service listens (ADR 0047 point 8).
                SchemaTargets = settings => new[] { Halcyon.Data.SchemaTarget.Core(settings.CoreConnectionString) },
            };
        }

        private static (Func<CancellationToken, Task<IReadOnlyList<string>>> Regions, Func<CancellationToken, Task<CoreCounts>> Counts) OpenCore(GridPagesSettings settings)
        {
            if (String.IsNullOrWhiteSpace(settings.CoreConnectionString))
                return (null, null);

            CoreReader reader = new CoreReader(settings.CoreConnectionString, TimeProvider.System);
            return (reader.RegisteredRegionsAsync, reader.CountsAsync);
        }

        private static void Configure(
            ServiceAppBuilder builder,
            GridPagesSettings settings,
            Func<GridPagesSettings, (Func<CancellationToken, Task<IReadOnlyList<string>>> Regions, Func<CancellationToken, Task<CoreCounts>> Counts)> core)
        {
            (Func<CancellationToken, Task<IReadOnlyList<string>>> regions, Func<CancellationToken, Task<CoreCounts>> counts) = core != null ? core(settings) : (null, null);

            PageStore pages = new PageStore(settings, TimeProvider.System, regions);
            StatusService status = new StatusService(settings, pages, TimeProvider.System, counts);

            foreach (string problem in settings.StatusServiceProblems)
                Log.Warn(LogTag + " " + problem);
            Log.Info(LogTag + " Pages are read from " + settings.ContentDir + "; the status polls " + settings.StatusServices.Count + " service(s)"
                + (counts != null && settings.ShowCounts ? " and shows counts from the database." : "."));
            if (String.IsNullOrEmpty(settings.PublicUrl))
                Log.Info(LogTag + " [GridPages] public_url is not set here; set it (and in the user server and each simulator) to publish these pages in get_grid_info.");
            pages.CheckContentFolder();

            // Public, GET and HEAD, each for the endpoint mapped at that exact path: the viewer's embedded browser has no token. Another case or a trailing slash is the same endpoint to the router, so it is exempt too; any other endpoint is the host's one 401.
            builder.ExemptFromToken(
                GridPagesEndpoints.HtmlPaths
                    .Select(path => TokenExemptRoute.Exact(path, TokenExemptionMode.Public, "GET", "HEAD"))
                    .ToArray());

            // The grid's public web face: a browser asks for pages and files that are not here (/favicon.ico, /robots.txt, a typo). A request that matches no endpoint is a plain 404 page with no token asked
            // and nothing logged; a path that matches an endpoint that needs the token (the service route) is still the host's 401, in every spelling.
            builder.AnswerUnknownPaths(context => NotFoundPage.Write(context, settings));

            // Sign-up (ADR 0051): a form a stranger posts to, by exact path. The host bounds its POST (16 KiB, one content type); the page checks the form token. Both need the account service token:
            // without it the page says "closed" and every post is refused.
            builder.ExemptFromToken(TokenExemptRoute.Exact(SignUpEndpoints.Path, TokenExemptionMode.PublicForm, "GET", "HEAD", "POST"));
            builder.ExemptFromToken(TokenExemptRoute.Exact(SignUpEndpoints.StatusPath, TokenExemptionMode.PublicForm, "GET", "HEAD", "POST"));
            // Password reset (ADR 0051 decision 9): the same kind of form. Without the account service token the page says "closed" and every post is refused; off on the user server (no route there) it says the same.
            builder.ExemptFromToken(TokenExemptRoute.Exact(PasswordResetEndpoints.Path, TokenExemptionMode.PublicForm, "GET", "HEAD", "POST"));
            // The sign-in page (ADR 0051, the note of 2026-12-15): the same kind of form. While the user server says it is off, or when there is no account service token, it is the closed page and every post is refused.
            builder.ExemptFromToken(TokenExemptRoute.Exact(SignInEndpoints.Path, TokenExemptionMode.PublicForm, "GET", "HEAD", "POST"));
            // The browser session (ADR 0051 decisions 10 and 11): pages for a visitor who holds a cookie. The viewer posts its sign-in token to /session; /account and /account/sign-out answer a visitor with no usable cookie with the
            // plain page, never the host's 401. The host bounds a POST (one content type, 16 KiB) and the routes check the rest.
            builder.ExemptFromToken(TokenExemptRoute.Exact(SessionEndpoints.SessionPath, TokenExemptionMode.Session, "GET", "HEAD", "POST"));
            builder.ExemptFromToken(TokenExemptRoute.Exact(SessionEndpoints.AccountPath, TokenExemptionMode.Session, "GET", "HEAD"));
            builder.ExemptFromToken(TokenExemptRoute.Exact(SessionEndpoints.SignOutPath, TokenExemptionMode.Session, "GET", "HEAD", "POST"));
            // The forms of the account page that change something (decision 11): the same kind, each POST by exact path; a GET to one only sends the visitor to /account.
            foreach (string path in AccountEndpoints.ChangePaths)
                builder.ExemptFromToken(TokenExemptRoute.Exact(path, TokenExemptionMode.Session, "GET", "HEAD", "POST"));
            // The two-factor forms of the account page (decision 12): the same kind, under /account/two-factor/.
            foreach (string path in TwoFactorEndpoints.Paths)
                builder.ExemptFromToken(TokenExemptRoute.Exact(path, TokenExemptionMode.Session, "GET", "HEAD", "POST"));
            AccountServiceClient accountService = new AccountServiceClient(settings.AccountServiceUrl, settings.AccountServiceToken);
            FormTokens formTokens = String.IsNullOrEmpty(settings.AccountServiceToken) ? null : new FormTokens(settings.AccountServiceToken, TimeProvider.System);
            Log.Info(LogTag + (accountService.Configured
                ? " Sign-up asks the account service; the page shows it open only when the account service says a mode is in force."
                : " [GridPages] account_service_url and account_service_token are not both set: the sign-up page says sign-up is closed."));

            if (!String.IsNullOrEmpty(settings.AccountServiceUrl) && !settings.PublicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                // Review N6: the form's cookie is the __Host- one (and its token is bound to it) only when the pages know they are served over https. The keys are named, never what they are set to.
                Log.Warn(LogTag + " [GridPages] account_service_url is set but public_url is not an https:// address: the sign-up form's cookie is then sent without the Secure attribute and without the __Host- prefix (and, when public_url is an http:// address, the browser session's cookie is sent without Secure too). Serve the pages over https and set public_url to that address.");
            }

            if (ChannelAdvice.IsPlainHttpToAPublicLookingHost(settings.AccountServiceUrl))
            {
                // Review N4: the channel carries the bearer token, the sessions' values, passwords and new passwords. It belongs on a private network; the key is named, never its value.
                Log.Warn(LogTag + " [GridPages] account_service_url is a plain http:// address at a host that does not look private. The channel carries the account service token, the browser sessions' values and the residents' passwords, so use https:// or keep it on a private network.");
            }

            // The one small memory of the pages (decision 17): a cost brake for made-up cookies, not state any request depends on.
            UnknownSessions unknownSessions = new UnknownSessions(TimeProvider.System);

            // The sign-in line of the layout (the sign-in page's switch, kept for fifteen seconds, and the session check of a request that has a cookie).
            AccountBar accountBar = new AccountBar(accountService, unknownSessions, TimeProvider.System);

            builder.ConfigureServices(services =>
            {
                services.AddSingleton(status);
                services.AddSingleton(accountBar);
            });
            builder.MapRoutes(app =>
            {
                GridPagesEndpoints.Map(app, settings, pages, status);
                SignUpEndpoints.Map(app, settings, accountService, formTokens);
                PasswordResetEndpoints.Map(app, settings, accountService, formTokens);
                SessionEndpoints.Map(app, settings, accountService, unknownSessions);
                SignInEndpoints.Map(app, settings, accountService, formTokens, unknownSessions);
            });
        }
    }
}
