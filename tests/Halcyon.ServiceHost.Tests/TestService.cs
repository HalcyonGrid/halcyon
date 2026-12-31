using System;
using System.Collections;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>The settings of the trivial service these tests host: the common keys and one of its own.</summary>
    public sealed class TestSettings : ServiceSettings
    {
        public const string SectionName = "TestService";
        public const string GoodToken = "test-service-token-0123456789";

        public TestSettings() : base(SectionName, 0)
        {
            ListenAddress = "127.0.0.1";
            Token = GoodToken;
        }

        public string Custom { get; set; } = "default";

        public override void ReadFrom(IConfigSource source)
        {
            base.ReadFrom(source);
            IConfig section = source.Configs[SectionName];
            if (section != null)
                Custom = section.GetString("custom", Custom);
        }
    }

    /// <summary>A database failure whose message holds what a real one holds: the SQL, and the text being stored.</summary>
    internal sealed class FakeDatabaseException : DbException
    {
        public FakeDatabaseException(string message) : base(message)
        {
        }
    }

    /// <summary>A trivial service on the host, in process, on a free port.</summary>
    internal static class TestService
    {
        public const string SecretSql = "INSERT INTO offlines (offlineMessage) VALUES ('the private message text')";

        public static readonly string[] CommandLineKeys = { "custom" };

        /// <summary>The service's routes: one that works, one that needs a body, and one that fails like a database call.</summary>
        public static void MapRoutes(IEndpointRouteBuilder app)
        {
            app.MapGet("/test/ok", () => "ok");
            app.MapPost("/test/echo", async (HttpContext context) =>
            {
                using (System.IO.StreamReader reader = new System.IO.StreamReader(context.Request.Body))
                    return "got " + (await reader.ReadToEndAsync()).Length;
            });
            // A request that honours its cancellation token and would otherwise take half a minute: for the request timeout.
            app.MapGet("/test/slow", async (HttpContext context) =>
            {
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted);
                return "late";
            });
            // A route that legitimately takes longer than request_timeout_seconds (a bulk hand-over) opts out of it, or sets a timeout of its own.
            app.MapGet("/test/long", async (HttpContext context) =>
            {
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2.5), context.RequestAborted);
                return "long";
            }).DisableRequestTimeout();
            app.MapGet("/test/own-timeout", async (HttpContext context) =>
            {
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2.5), context.RequestAborted);
                return "own";
            }).WithRequestTimeout(TimeSpan.FromSeconds(10));
            app.MapGet("/test/items/{id}", (string id) =>
            {
                throw new FakeDatabaseException(SecretSql + " -- for " + id);
#pragma warning disable CS0162
                return "unreachable";
#pragma warning restore CS0162
            });
        }

        /// <summary>The secret in the path of the self-authenticated route, as a bridge's would be: at least 32 URL-safe characters.</summary>
        public const string HookSecret = "hook-secret-0123456789-abcdefghij_KLMN";

        /// <summary>
        /// What the exempting variant of the service declares: a prefix of public pages, one exact public page, and a prefix for a route that
        /// authenticates itself with a secret in the path (the shape of a region's call to <c>OfflineMessageURL</c>, which cannot send a header).
        /// </summary>
        public static TokenExemptRoute[] Exemptions()
        {
            return new[]
            {
                TokenExemptRoute.Prefix("/pages/", TokenExemptionMode.Public, "GET", "HEAD"),
                TokenExemptRoute.Exact("/terms", TokenExemptionMode.Public, "GET", "HEAD"),
                TokenExemptRoute.Prefix("/hook/", TokenExemptionMode.SelfAuthenticated, "POST"),
            };
        }

        /// <summary>Declares <see cref="Exemptions"/> and maps what they serve. Apart from these the service is as it always was: every other path needs the token.</summary>
        public static void DeclareExemptions(ServiceAppBuilder builder)
        {
            DeclareExemptions(builder, typedBody: false);
        }

        /// <param name="typedBody">The WRONG pattern, for a test that the contract catches it: the hook binds a typed body parameter, so the framework parses (and refuses) the body
        /// before the handler has checked the secret, and a malformed body is a 400 to a stranger.</param>
        public static void DeclareExemptions(ServiceAppBuilder builder, bool typedBody)
        {
            builder.ExemptFromToken(Exemptions());
            builder.MapRoutes(app =>
            {
                if (typedBody)
                {
                    app.MapPost("/hook/{secret}/save/", async (HttpContext context, string secret, System.Collections.Generic.Dictionary<string, object> body) =>
                    {
                        if (!TokenGuard.SecretMatches(secret, HookSecret))
                        {
                            await ServiceResponses.WriteUnauthorizedAsync(context);
                            return Results.Empty;
                        }
                        return Results.Text("saved");
                    });
                }

                string[] getAndHead = { "GET", "HEAD" };
                app.MapMethods("/pages/{name}", getAndHead, (string name) =>
                {
                    if (name == "boom")
                        throw new FakeDatabaseException(SecretSql + " -- for " + name);
                    return Results.Text("page " + name);
                });
                // Honours the request timeout like any route that passes RequestAborted on.
                app.MapGet("/pages/slow", async (HttpContext context) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), context.RequestAborted);
                    return "late";
                });
                app.MapMethods("/terms", getAndHead, () => Results.Text("terms"));

                // A self-authenticated route: checks its own secret in constant time, refuses with the host's own 401 bytes, and only then says the connection is a caller's.
                if (!typedBody)
                app.MapPost("/hook/{secret}/save/", async (HttpContext context, string secret) =>
                {
                    // The pattern: the endpoint takes HttpContext, not a typed body parameter (the framework would parse that before this check, and a malformed body
                    // would be a 400 to a stranger who has no secret), compares the secret, and only then reads and parses the body.
                    if (!TokenGuard.SecretMatches(secret, HookSecret))
                    {
                        await ServiceResponses.WriteUnauthorizedAsync(context);
                        return Results.Empty;
                    }
                    context.MarkConnectionAuthenticated();
                    try
                    {
                        using (System.Text.Json.JsonDocument.Parse(await new System.IO.StreamReader(context.Request.Body).ReadToEndAsync()))
                            return Results.Text("saved");
                    }
                    catch (System.Text.Json.JsonException)
                    {
                        return Results.Json(new { error = "bad_request" }, statusCode: 400);
                    }
                });
            });
        }

        /// <summary>What <see cref="DeclareUnknownPaths"/> answers: a plain body that says nothing of the request.</summary>
        public const string NothingHere = "nothing here";

        /// <summary>Declares that a request which matches no endpoint is a <c>404</c> (as the grid pages do), written as plain text.</summary>
        public static void DeclareUnknownPaths(ServiceAppBuilder builder)
        {
            builder.AnswerUnknownPaths(async context =>
            {
                context.Response.ContentType = "text/plain; charset=utf-8";
                context.Response.Headers["Cache-Control"] = "public, max-age=60";
                byte[] body = System.Text.Encoding.UTF8.GetBytes(NothingHere);
                context.Response.ContentLength = body.Length;
                await context.Response.Body.WriteAsync(body);
            });
        }

        /// <summary>The exempt routes of <see cref="DeclareExemptions(ServiceAppBuilder)"/> on a service that also answers unknown paths 404.</summary>
        public static void DeclareExemptionsAndUnknownPaths(ServiceAppBuilder builder)
        {
            DeclareExemptions(builder);
            DeclareUnknownPaths(builder);
        }

        /// <summary>How many posts to the public form carried the token <see cref="FormToken"/>: the route's one "change". A post without it must leave this as it was.</summary>
        public static int FormChanges;

        /// <summary>What a post to the form must carry for the route to do anything. A stand-in for the grid pages' form token.</summary>
        public const string FormToken = "token=good";

        /// <summary>A form a stranger posts to (ADR 0051 decision 1.4): public, <c>GET</c>, <c>HEAD</c> and <c>POST</c>.</summary>
        public static TokenExemptRoute[] FormExemptions()
        {
            return new[] { TokenExemptRoute.Exact("/form", TokenExemptionMode.PublicForm, "GET", "HEAD", "POST") };
        }

        /// <summary>Declares <see cref="FormExemptions"/>: a page, and a post that does something only when its body carries <see cref="FormToken"/> (and says <c>400</c>, changing nothing, otherwise).</summary>
        public static void DeclareForm(ServiceAppBuilder builder)
        {
            builder.ExemptFromToken(FormExemptions());
            builder.MapRoutes(app =>
            {
                app.MapMethods("/form", new[] { "GET", "HEAD" }, () => Results.Text("<form></form>", "text/html"));
                app.MapPost("/form", async (HttpContext context) =>
                {
                    string body;
                    using (System.IO.StreamReader reader = new System.IO.StreamReader(context.Request.Body))
                        body = await reader.ReadToEndAsync();
                    if (body.Split('&').Contains(FormToken))
                    {
                        System.Threading.Interlocked.Increment(ref FormChanges);
                        return Results.Text("done");
                    }
                    return Results.Json(new { error = "refused" }, statusCode: 400);
                });
            });
        }

        /// <summary>How many posts to the session page carried the good cookie and the good anti-forgery value: the route's one "change".</summary>
        public static int SessionChanges;

        /// <summary>The one cookie value the session page knows, and the anti-forgery field a post must carry with it. Stand-ins for the grid pages' session and its anti-forgery value.</summary>
        public const string GoodSession = "good-session-value-0123456789-abcdefghijkl";

        public const string GoodAntiForgery = "anti_forgery=good";

        /// <summary>A page for a visitor who holds a cookie (ADR 0051 decision 10.7): <c>GET</c>, <c>HEAD</c> and <c>POST</c>.</summary>
        public static TokenExemptRoute[] SessionExemptions()
        {
            return new[] { TokenExemptRoute.Exact("/session-page", TokenExemptionMode.Session, "GET", "HEAD", "POST") };
        }

        /// <summary>
        /// Declares <see cref="SessionExemptions"/>: a page that says "signed in" for the good cookie and "open this in your viewer" (<c>200</c>) for any other visitor, and a post that does something only with the good cookie
        /// and the good anti-forgery field (and says <c>400</c>, changing nothing, setting nothing and echoing nothing, otherwise).
        /// </summary>
        public static void DeclareSession(ServiceAppBuilder builder)
        {
            builder.ExemptFromToken(SessionExemptions());
            builder.MapRoutes(app =>
            {
                app.MapMethods("/session-page", new[] { "GET", "HEAD" }, (HttpContext context) =>
                    Results.Text(context.Request.Cookies["halcyon_session"] == GoodSession ? "<p>signed in</p>" : "<p>open this in your viewer</p>", "text/html"));
                app.MapPost("/session-page", async (HttpContext context) =>
                {
                    string body;
                    using (System.IO.StreamReader reader = new System.IO.StreamReader(context.Request.Body))
                        body = await reader.ReadToEndAsync();
                    if (context.Request.Cookies["halcyon_session"] == GoodSession && body.Split('&').Contains(GoodAntiForgery))
                    {
                        System.Threading.Interlocked.Increment(ref SessionChanges);
                        return Results.Text("done");
                    }
                    return Results.Json(new { error = "refused" }, statusCode: 400);
                });
            });
        }

        public static ServiceDefinition<TestSettings> Definition(Action<ServiceAppBuilder> extra = null)
        {
            return new ServiceDefinition<TestSettings>(TestSettings.SectionName, "TEST SERVICE", "testservice.toml",
                source =>
                {
                    TestSettings settings = new TestSettings();
                    settings.ReadFrom(source);
                    return settings;
                },
                (builder, settings) =>
                {
                    builder.MapRoutes(MapRoutes);
                    extra?.Invoke(builder);
                }) { CommandLineKeys = CommandLineKeys };
        }

        public static ServiceApp Start(Action<ServiceAppBuilder> extra = null, Action<TestSettings> adjust = null)
        {
            TestSettings settings = new TestSettings();
            adjust?.Invoke(settings);
            ServiceApp app = ServiceProgram.CreateApp(Definition(extra), settings);
            app.Start();
            return app;
        }

        public static string BaseUrl(ServiceApp app)
        {
            return app.Addresses.First().Replace("[::]", "127.0.0.1").Replace("0.0.0.0", "127.0.0.1");
        }

        public static IDictionary NoEnvironment()
        {
            return new Hashtable();
        }
    }
}
