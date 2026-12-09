using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Grid
{
    /// <summary>The grid's login level (a god level: an account below it cannot log in to a viewer) and message of the day.</summary>
    public sealed record LoginSettingsModel(int MinLevel, string Text);

    /// <summary>The body of <c>PUT /v1/grid/login</c>: one or both of the two settings.</summary>
    public sealed record LoginSettingsRequest(int? MinLevel, string Text);

    /// <summary>A list of <c>Region/x/y/z</c> locations (the default regions and the default logins).</summary>
    public sealed record LocationsModel(IReadOnlyList<string> Locations);

    /// <summary>Whether regions may register with the grid server.</summary>
    public sealed record RegistrationModel(bool Enabled);

    /// <summary>The sign-up modes in force (ADR 0051 decision 2): any of <c>invite</c>, <c>open</c> and <c>approval</c> (never <c>open</c> with <c>approval</c>); an empty list means sign-up is closed.</summary>
    public sealed record SignUpModel(IReadOnlyList<string> Modes);

    /// <summary>
    /// The terms version in force (ADR 0051 decision 8.1): <see cref="Version"/> is the label of the terms (null when there is none) and <see cref="Require"/> says where they are asked, as configured (<c>signup</c>, <c>login</c>;
    /// empty when they are not asked). The version is the one setting here that changes while the grid runs.
    /// </summary>
    public sealed record TermsModel(string Version, IReadOnlyList<string> Require);

    /// <summary>The body of <c>PUT /v1/grid/terms</c>.</summary>
    public sealed record TermsRequest(string Version);

    /// <summary>
    /// What the user server gives the <c>grid</c> routes for the login settings. Concrete with delegates (AGENTS.md rule 2): the library cannot see the user server's login service.
    /// <see cref="Update"/> throws <see cref="ArgumentException"/> (and so <see cref="ArgumentOutOfRangeException"/>) for a value that is not acceptable and any other exception when the database cannot take it; nothing is then changed.
    /// </summary>
    public sealed class LoginSettingsControl
    {
        public Func<LoginSettingsModel> Read { get; init; }

        public Action<int?, string> Update { get; init; }
    }

    /// <summary>
    /// What the user server gives the routes of one location list (the default regions, the default logins). <see cref="Set"/> throws <see cref="ArgumentException"/> for a location that is not
    /// acceptable and any other exception when the database cannot take it.
    /// </summary>
    public sealed class LocationListControl
    {
        public Func<IReadOnlyList<string>> Read { get; init; }

        public Action<IReadOnlyList<string>> Set { get; init; }
    }

    /// <summary>
    /// What the user server gives the sign-up routes: the modes in force and a way to set them. <see cref="Set"/> throws <see cref="ArgumentException"/> for words that are not a set of modes and any other
    /// exception when the database cannot take them; nothing is then changed.
    /// </summary>
    public sealed class SignUpControl
    {
        public Func<IReadOnlyList<string>> Read { get; init; }

        public Action<IReadOnlyList<string>> Set { get; init; }
    }

    /// <summary>
    /// What the user server gives the terms routes: the version in force with where the terms are asked, and a way to set the version. <see cref="Set"/> throws <see cref="ArgumentException"/> for text that is not a version and
    /// any other exception when the database cannot take it; nothing is then changed.
    /// </summary>
    public sealed class TermsControl
    {
        public Func<TermsModel> Read { get; init; }

        public Action<string> Set { get; init; }
    }

    /// <summary>
    /// The <c>grid</c> routes (ADR 0037, brief 43 stage 2; <c>grid:write</c>, the reads <c>diagnostics:read</c>): the grid's settings an operator changes while it runs. **Every value is shared**: it is a row of
    /// <c>gridsettings</c> (core upgrade 13), so every copy of the service behind a balancer agrees, within the settings' short cache, and a restart keeps it; no route sets one copy's memory (AGENTS.md rule 13).
    /// The user server serves the login settings and the two location lists, the grid server the registration switch; both serve a group named <c>grid</c>, with different routes.
    /// </summary>
    public static class GridRoutes
    {
        public const string Tag = "grid";

        /// <summary>The <c>grid</c> group of the user server: the login settings, the two location lists, the sign-up modes and the terms version.</summary>
        public static AdminApiRouteGroup UserServerGroup(string processName, LoginSettingsControl login, LocationListControl defaultRegions, LocationListControl defaultLogins, SignUpControl signUp, TermsControl terms)
        {
            if (login == null || defaultRegions == null || defaultLogins == null || signUp == null || terms == null)
                throw new ArgumentException("The user server's grid routes need the five settings.");
            return Group(processName, login, defaultRegions, defaultLogins, null, null, signUp, terms);
        }

        /// <summary>The <c>grid</c> group of the grid server: the registration switch.</summary>
        public static AdminApiRouteGroup GridServerGroup(string processName, Func<bool> enabled, Action<bool> set)
        {
            if (enabled == null || set == null)
                throw new ArgumentException("The grid server's grid routes need the registration switch.");
            return Group(processName, null, null, null, enabled, set, null, null);
        }

        /// <summary>
        /// The <c>grid</c> group with the routes of whichever settings are given (a group is one path segment, and the two processes each serve their own routes in it): the user server gives the login settings and
        /// the lists, the grid server the registration switch. A test that describes every route gives them all.
        /// </summary>
        public static AdminApiRouteGroup Group(string processName, LoginSettingsControl login, LocationListControl defaultRegions, LocationListControl defaultLogins, Func<bool> registrationEnabled, Action<bool> setRegistration, SignUpControl signUp, TermsControl terms = null)
        {
            if (String.IsNullOrEmpty(processName))
                throw new ArgumentException("A process has a name.", nameof(processName));

            return new AdminApiRouteGroup("grid", group =>
            {
                group.WithTags(Tag);
                if (login != null)
                    MapLogin(group, processName, login, defaultRegions, defaultLogins);
                if (signUp != null)
                    MapSignUp(group, processName, signUp);
                if (terms != null)
                    MapTerms(group, processName, terms);
                if (registrationEnabled != null && setRegistration != null)
                    MapRegistration(group, processName, registrationEnabled, setRegistration);
            });
        }

        private static void MapLogin(RouteGroupBuilder group, string processName, LoginSettingsControl login, LocationListControl defaultRegions, LocationListControl defaultLogins)
        {
            {

                group.MapGet("/login", (HttpContext context, AdminOperations ops) => ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(login.Read()))))
                    .RequireScope(Scopes.DiagnosticsRead)
                    .WithName("getGridLogin")
                    .WithSummary("The grid's login settings: minLevel (the god level an account needs to log in to a viewer; 0 admits everyone) and text (the message of the day). Shared by every copy of the user server.")
                    .Produces<LoginSettingsModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPut("/login", (LoginSettingsRequest body, HttpContext context, AdminOperations ops) =>
                    {
                        if (body == null || (body.MinLevel == null && body.Text == null))
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("Give minLevel, text or both."));
                        if (body.MinLevel < 0)
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("minLevel is a whole number from 0."));
                        return Write(ops, context, "grid.login", processName, body, () =>
                        {
                            login.Update(body.MinLevel, body.Text);
                            return login.Read();
                        });
                    })
                    .RequireScope(Scopes.GridWrite)
                    .WithName("setGridLogin")
                    .WithSummary("Sets the grid's login level, its message of the day or both, in the shared data: every copy of the user server obeys them within its cache (5 seconds by default). minLevel is a god level: an account below it is refused at login (0 reopens the grid). Idempotent.")
                    .Produces<LoginSettingsModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                MapList(group, processName, "default-regions", "grid.default-regions", "DefaultRegions", defaultRegions,
                    "Where a returning user is sent when the region they asked for is down");
                MapList(group, processName, "default-logins", "grid.default-logins", "DefaultLogins", defaultLogins,
                    "Where a new account first logs in");
            }
        }

        private static void MapSignUp(RouteGroupBuilder group, string processName, SignUpControl control)
        {
            group.MapGet("/sign-up", (HttpContext context, AdminOperations ops) => ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(new SignUpModel(control.Read())))))
                .RequireScope(Scopes.DiagnosticsRead)
                .WithName("getGridSignUp")
                .WithSummary("The sign-up modes in force: invite, open, approval, or none (an empty list: sign-up is closed). From the shared data, or from the configuration while nothing was set. Shared by every copy of the user server.")
                .Produces<SignUpModel>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/sign-up", (SignUpModel body, HttpContext context, AdminOperations ops) =>
                {
                    if (body?.Modes == null)
                        return Task.FromResult<IResult>(OperationErrors.BadRequest("Give modes: a list of invite, open and approval (it may be empty, which closes sign-up)."));
                    return Write(ops, context, "grid.sign-up", processName, body, () =>
                    {
                        control.Set(body.Modes.ToList());
                        return new SignUpModel(control.Read());
                    });
                })
                .RequireScope(Scopes.GridWrite)
                .WithName("setGridSignUp")
                .WithSummary("Sets the sign-up modes in the shared data, for every copy of the user server: any of invite, open and approval (open and approval cannot both be in force); an empty list closes sign-up whatever the configuration says. Idempotent.")
                .Produces<SignUpModel>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static void MapTerms(RouteGroupBuilder group, string processName, TermsControl control)
        {
            group.MapGet("/terms", (HttpContext context, AdminOperations ops) => ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(control.Read()))))
                .RequireScope(Scopes.DiagnosticsRead)
                .WithName("getGridTerms")
                .WithSummary("The version of the terms in force (null when none is set) and where they are asked, as configured: signup, login, both, or neither (an empty list). The version is from the shared data, or from the configuration while nothing was set. Shared by every copy of the user server.")
                .Produces<TermsModel>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/terms", (TermsRequest body, HttpContext context, AdminOperations ops) =>
                {
                    if (body?.Version == null)
                        return Task.FromResult<IResult>(OperationErrors.BadRequest("Give version: a label of 1 to 32 letters, digits, dots, dashes and underscores (a date is a good one)."));
                    return Write(ops, context, "grid.terms", processName, body, () =>
                    {
                        control.Set(body.Version);
                        return control.Read();
                    });
                })
                .RequireScope(Scopes.GridWrite)
                .WithName("setGridTerms")
                .WithSummary("Sets the version of the terms, in the shared data, for every copy of the user server: 1 to 32 letters, digits, dots, dashes and underscores. A new version asks every account again at its next login (where the terms are asked at login). Idempotent.")
                .Produces<TermsModel>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static void MapList(RouteGroupBuilder group, string processName, string path, string op, string name, LocationListControl control, string what)
        {
            group.MapGet("/" + path, (HttpContext context, AdminOperations ops) => ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(new LocationsModel(control.Read())))))
                .RequireScope(Scopes.DiagnosticsRead)
                .WithName("get" + name)
                .WithSummary(what + ": the list of locations (Region Name/x/y/z), from the shared data, or from the file read at start-up while nothing was set. Shared by every copy of the user server.")
                .Produces<LocationsModel>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/" + path, (LocationsModel body, HttpContext context, AdminOperations ops) =>
                {
                    if (body?.Locations == null)
                        return Task.FromResult<IResult>(OperationErrors.BadRequest("Give locations: a list of Region Name/x/y/z (it may be empty)."));
                    return Write(ops, context, op, processName, body, () =>
                    {
                        control.Set(body.Locations.ToList());
                        return new LocationsModel(control.Read());
                    });
                })
                .RequireScope(Scopes.GridWrite)
                .WithName("set" + name)
                .WithSummary(what + ": replaces the whole list (at most 100 locations, each Region Name/x/y/z) in the shared data; an empty list is an empty list. Idempotent.")
                .Produces<LocationsModel>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static void MapRegistration(RouteGroupBuilder group, string processName, Func<bool> enabled, Action<bool> set)
        {
            {
                group.MapGet("/registration", (HttpContext context, AdminOperations ops) => ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(new RegistrationModel(enabled())))))
                    .RequireScope(Scopes.DiagnosticsRead)
                    .WithName("getGridRegistration")
                    .WithSummary("Whether regions may register with the grid server. Shared by every copy of it. Off, a registered region that restarts cannot register again either.")
                    .Produces<RegistrationModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPut("/registration", (RegistrationModel body, HttpContext context, AdminOperations ops) =>
                    {
                        if (body == null)
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: enabled (true or false)."));
                        return Write(ops, context, "grid.registration", processName, body, () =>
                        {
                            set(body.Enabled);
                            return new RegistrationModel(enabled());
                        });
                    })
                    .RequireScope(Scopes.GridWrite)
                    .WithName("setGridRegistration")
                    .WithSummary("Turns region registration on or off in the shared data, for every copy of the grid server. Off, the grid server refuses every simulator login request, so a registered region that restarts cannot register again. Idempotent.")
                    .Produces<RegistrationModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
            }
        }

        /// <summary>One setting write: through the shared path (rate limit, audit; nothing of the value is logged), the answer the setting reads back, and a value that is not acceptable as <c>400</c>, a database that cannot take it as <c>503</c>.</summary>
        private static Task<IResult> Write<T>(AdminOperations ops, HttpContext context, string op, string target, object body, Func<T> write)
        {
            return ops.RunAsync(context, new OperationSpec(op, target, RateClass.Write, Idempotent: false), body, () =>
            {
                try
                {
                    return Task.FromResult(OperationOutcome.Ok(write()));
                }
                catch (ArgumentException)
                {
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.InvalidRequest, "A value is not acceptable (a location is Region Name/x/y/z, a message is at most 2048 characters without control characters, the sign-up modes are invite, open and approval, never open with approval, a terms version is 1 to 32 letters, digits, dots, dashes and underscores)."));
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable,
                        "The setting could not be stored (" + e.GetType().Name + "): nothing was changed. If the database has not had core upgrade 13, run hc-database --upgrade --type core."));
                }
            });
        }
    }
}
