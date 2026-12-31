using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Halcyon.Security
{
    /// <summary>A role template: a name and a list of scopes that is copied onto an account when it is applied (ADR 0036 point 2).</summary>
    public sealed record RoleTemplate(string Name, string Description, IReadOnlyList<string> Scopes, bool BuiltIn);

    /// <summary>What applying a template to an account would do (<see cref="AdminScopes.PlanApply"/>): the scopes to grant, the ones already held, and the ones skipped because an account may not hold them (a stored template can name a scope the code no longer knows).</summary>
    public sealed record ApplyPlan(IReadOnlyList<string> ToGrant, IReadOnlyList<string> AlreadyHeld, IReadOnlyList<string> Skipped);

    /// <summary>
    /// The scopes of the admin API (ADR 0019 point 7, ADR 0036) and the two built-in role templates. They are here, in the
    /// framework, and not in <c>Halcyon.AdminApi</c>, because <c>hc-database</c> applies a template without the API's assembly
    /// (ADR 0031, ADR 0036 point 7); <c>Halcyon.AdminApi.Auth.Scopes</c> repeats the names for the routes.
    ///
    /// <para>An account holds the scopes it was granted, and that is all that decides what a login may do: god level plays no
    /// part (ADR 0036 point 1). A role is a template, applied once: changing it changes no account.</para>
    /// </summary>
    public static class AdminScopes
    {
        /// <summary>Logging in with a password. Checked at login and not carried in the token, so no service token can hold it.</summary>
        public const string AuthLogin = "auth:login";

        public const string RegionsRead = "regions:read";
        public const string RegionsWrite = "regions:write";
        public const string UsersRead = "users:read";
        public const string UsersWrite = "users:write";
        public const string TokensAdmin = "tokens:admin";
        public const string AccessRead = "access:read";
        public const string AccessWrite = "access:write";

        /// <summary>The instant-message bridge's links: listing and reading.</summary>
        public const string ImRead = "im:read";

        /// <summary>The instant-message bridge's links: revoking one. No route creates a link.</summary>
        public const string ImWrite = "im:write";

        /// <summary>A general alert to a region's or a process's agents, or to one agent (ADR 0037).</summary>
        public const string AnnounceWrite = "announce:write";

        /// <summary>Shutdown and restart of a process, and cancelling their countdown (ADR 0037).</summary>
        public const string ProcessControl = "process:control";

        /// <summary>What the typed read routes show of a process (its identity and run id, its running regions' agents), never a secret (ADR 0037).</summary>
        public const string DiagnosticsRead = "diagnostics:read";

        /// <summary>Changing the level of the process's console log (<c>PUT /v1/diagnostics/log-level</c>, ADR 0037): a write, so the <c>observer</c> template does not hold it.</summary>
        public const string DiagnosticsWrite = "diagnostics:write";

        /// <summary>Reading a job and the stream of job events (ADR 0037). Cancelling a job needs the scope that started it.</summary>
        public const string JobsRead = "jobs:read";

        /// <summary>The lifecycle of a running region: backup now, take it offline or bring it online in its process, the process's viewer logins on or off (ADR 0037). Separate from <c>regions:write</c> (definitions): a token that may edit a row cannot take a live region away.</summary>
        public const string RegionsControl = "regions:control";

        /// <summary>Kick an agent from a region, teleport one, log one off the grid (ADR 0037).</summary>
        public const string SessionsWrite = "sessions:write";

        /// <summary>Blacklist entries (add, remove, clear, purge what they match) and deleting every object of an owner in one region (<c>nuke</c>) (ADR 0037).</summary>
        public const string ModerationWrite = "moderation:write";

        /// <summary>The grid's login level and message of the day, default regions and logins, and whether regions may register (ADR 0037).</summary>
        public const string GridWrite = "grid:write";

        /// <summary>The content folder's listing and a scan of an archive in it: changes nothing, but reads every archive an administrator left there, so the <c>observer</c> template does not hold it (ADR 0037).</summary>
        public const string ContentRead = "content:read";

        /// <summary>Loading an archive or a terrain from the content folder into a region, saving one into it, and editing a region's terrain (ADR 0037). A load replaces content.</summary>
        public const string ContentWrite = "content:write";

        /// <summary>Looking at estates and the regions in them (ADR 0037).</summary>
        public const string EstatesRead = "estates:read";

        /// <summary>Putting a region in an estate and setting an estate's owner and managers (ADR 0037).</summary>
        public const string EstatesWrite = "estates:write";

        /// <summary>Looking at the reserved name patterns, the report of existing names that look alike or match one, and the display names that look like a given name. Not in the <c>observer</c> template: the list of patterns is not public.</summary>
        public const string NamesRead = "names:read";

        /// <summary>Editing the reserved name patterns and recording the skeletons of the names that exist (the backfill).</summary>
        public const string NamesWrite = "names:write";

        /// <summary>Making an account or a region whose name matches a reserved pattern, by asking for it explicitly: a scope of its own, and its own audit line. It never lets a look-alike of an existing name through.</summary>
        public const string NamesOverride = "names:override";

        /// <summary>Looking at the invitation codes of sign-up by label and count (never a code) (ADR 0051 decision 5). In the <c>observer</c> template.</summary>
        public const string SignUpRead = "signup:read";

        /// <summary>Making, revoking, retiring and clearing invitation codes (ADR 0051 decisions 5 and 14). Making one shows its code once, so this scope is a way in to the grid.</summary>
        public const string SignUpWrite = "signup:write";

        /// <summary>
        /// Checking a resident's password for a website, through the login's own limits (<c>POST /v1/users/credentials:check</c>, ADR 0052 point 4). <b>Granted one by one</b> (<see cref="GrantedOneByOne"/>): in no template, and
        /// <c>last_holder</c> does not guard it. A login that holds it carries it like any scope it was granted.
        /// </summary>
        public const string UsersAuthenticate = "users:authenticate";

        /// <summary>The grid's public figures (<c>GET /v1/grid/counts</c>, ADR 0052 point 6): nothing under it is secret. In <c>administrator</c>, not in <c>observer</c>.</summary>
        public const string GridRead = "grid:read";

        /// <summary>What a region process uses to read its own definition (ADR 0020). Never from a login, never granted to an account, never in a service token made here.</summary>
        public const string RegionSelf = "region:self";

        public const string AdministratorName = "administrator";
        public const string ObserverName = "observer";

        public const int MaxScopeLength = 64;
        public const int MaxTemplateNameLength = 32;
        public const int MinTemplateNameLength = 2;
        public const int MaxDescriptionLength = 200;

        /// <summary>
        /// The two scopes of the remote console, which no longer exists (ADR 0019 Amendment 2, ADR 0037 decision 14). They are not scopes any more: no route asks for
        /// either, no account may hold one and no token may be made with one. A stored token or custom template that still names one is read back <b>without it</b> (the rest of it is
        /// kept), and the name is logged once by whoever read it (<see cref="WithoutRemoved"/> says which). The core upgrade that removed the grants (0015) and this list are the whole story of
        /// what was removed.
        /// </summary>
        public static readonly IReadOnlyList<string> Removed = new[] { "console:execute", "console:read" };

        /// <summary>True for the name of a scope that was removed (<see cref="Removed"/>).</summary>
        public static bool IsRemoved(string scope)
        {
            return scope != null && Removed.Contains(scope, StringComparer.Ordinal);
        }

        /// <summary><paramref name="scopes"/> without the names of removed scopes (<see cref="Removed"/>), in the same order; the same list when it names none.</summary>
        public static IReadOnlyList<string> WithoutRemoved(IReadOnlyList<string> scopes)
        {
            if (scopes == null)
                return Array.Empty<string>();
            return scopes.Any(IsRemoved) ? scopes.Where(s => !IsRemoved(s)).ToArray() : scopes;
        }

        /// <summary>Every scope the code knows.</summary>
        public static readonly IReadOnlyList<string> All = new[]
        {
            AuthLogin, RegionsRead, RegionsWrite, UsersRead, UsersWrite, TokensAdmin, AccessRead, AccessWrite, ImRead, ImWrite,
            AnnounceWrite, ProcessControl, DiagnosticsRead, DiagnosticsWrite, JobsRead, RegionsControl, SessionsWrite, ModerationWrite, GridWrite, ContentRead, ContentWrite, EstatesRead, EstatesWrite, NamesRead, NamesWrite, NamesOverride, SignUpRead, SignUpWrite, UsersAuthenticate, GridRead, RegionSelf,
        };

        /// <summary>The scopes a service token may be given (by someone who holds each of them): <c>auth:login</c> and <c>region:self</c> are not among them.</summary>
        public static readonly IReadOnlyList<string> Grantable = new[]
        {
            RegionsRead, RegionsWrite, UsersRead, UsersWrite, TokensAdmin, AccessRead, AccessWrite, ImRead, ImWrite,
            AnnounceWrite, ProcessControl, DiagnosticsRead, DiagnosticsWrite, JobsRead, RegionsControl, SessionsWrite, ModerationWrite, GridWrite, ContentRead, ContentWrite, EstatesRead, EstatesWrite, NamesRead, NamesWrite, NamesOverride, SignUpRead, SignUpWrite, UsersAuthenticate, GridRead,
        };

        /// <summary>The scopes an account may hold: the service-token scopes and <c>auth:login</c>. Never <c>region:self</c>.</summary>
        public static readonly IReadOnlyList<string> AccountGrantable = new[] { AuthLogin }.Concat(Grantable).ToArray();

        /// <summary>
        /// The scopes that are <b>granted one by one</b> (ADR 0052 point 3): a power that reveals or moves what an administrator's ordinary work does not need, so it is in no template and is
        /// given on purpose, by someone who holds it (<c>PUT /v1/users/{id}/scopes/{scope}</c>) or on the server (<c>hc-database --access-grant</c>). Two rules of ADR 0036 change for these and for nothing else:
        /// <c>administrator</c> leaves them out (<see cref="Administrator"/>), and <c>last_holder</c> does not guard them (<see cref="HasLastHolderGuard"/>), so an operator can take one away in an incident
        /// without first granting it to someone else. Every one is a scope an account may hold (<see cref="AccountGrantable"/>).
        /// </summary>
        public static readonly IReadOnlyList<string> GrantedOneByOne = new[] { UsersAuthenticate };

        /// <summary>
        /// <c>administrator</c>: every scope an account may hold, <b>as defined when it is applied</b>, less the scopes granted one by one (<see cref="GrantedOneByOne"/>): a scope added later is in it
        /// unless it is put on that list.
        /// </summary>
        public static readonly IReadOnlyList<string> Administrator = AccountGrantable.Where(s => !GrantedOneByOne.Contains(s, StringComparer.Ordinal)).ToArray();

        /// <summary><c>observer</c>: logging in, and looking, not changing.</summary>
        public static readonly IReadOnlyList<string> Observer = new[] { AuthLogin, RegionsRead, UsersRead, AccessRead, DiagnosticsRead, JobsRead, ContentRead, EstatesRead, SignUpRead };

        /// <summary>The built-in templates, in code: they cannot be edited or deleted.</summary>
        public static readonly IReadOnlyList<RoleTemplate> BuiltInTemplates = new[]
        {
            new RoleTemplate(AdministratorName, "Every scope an account may hold, as defined when it is applied, less the scopes granted one by one.", Administrator, true),
            new RoleTemplate(ObserverName, "Logging in and looking: regions, users, access, diagnostics, jobs, content, estates and sign-up invitation codes (labels and counts), changing nothing.", Observer, true),
        };

        private static readonly Regex s_templateName = new Regex("^[a-z0-9-]{" + MinTemplateNameLength + "," + MaxTemplateNameLength + "}\\z", RegexOptions.CultureInvariant);

        // What a scope name is made of: lower-case letters, digits, a colon between two words, a dash or an underscore. Safe to log.
        private static readonly Regex s_scopeShape = new Regex("^[a-z0-9_:-]{1," + MaxScopeLength + "}\\z", RegexOptions.CultureInvariant);

        /// <summary>
        /// Applying a template grants each scope on its list that the account does not hold, and nothing else: it never removes one
        /// (there is no "un-apply") and records no membership. A scope an account may not hold, and a scope granted one by one (<see cref="GrantedOneByOne"/>: the routes refuse a template that lists one, so it can be there only by a direct
        /// write to the database), is skipped and reported (<see cref="SkipReason"/>). The result is in scope order.
        /// </summary>
        public static ApplyPlan PlanApply(IEnumerable<string> held, RoleTemplate template)
        {
            HashSet<string> already = new HashSet<string>(held ?? Array.Empty<string>(), StringComparer.Ordinal);
            List<string> toGrant = new List<string>();
            List<string> alreadyHeld = new List<string>();
            List<string> skipped = new List<string>();
            foreach (string scope in template.Scopes.Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal))
            {
                if (!CanBeGrantedByATemplate(scope))
                    skipped.Add(scope);
                else if (already.Contains(scope))
                    alreadyHeld.Add(scope);
                else
                    toGrant.Add(scope);
            }

            return new ApplyPlan(toGrant, alreadyHeld, skipped);
        }

        // ---- the no-escalation rule (ADR 0036 point 4), here so that no route can forget it ----

        /// <summary>
        /// The scopes among <paramref name="wanted"/> that the caller does not hold, in scope order (empty: nothing escalates). Exact, ordinal
        /// comparison: "Regions:Read" is not "regions:read". Every write route asks this first and refuses the whole request (<c>403 forbidden</c>,
        /// nothing changed) when the answer is not empty; the four rules below are this call with the right list.
        /// </summary>
        public static IReadOnlyList<string> Escalates(IEnumerable<string> callerScopes, IEnumerable<string> wanted)
        {
            HashSet<string> held = new HashSet<string>(callerScopes ?? Array.Empty<string>(), StringComparer.Ordinal);
            return (wanted ?? Array.Empty<string>()).Where(s => !held.Contains(s)).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// Applying a template: the caller must hold <b>every scope on its list that an account may hold</b> (not only the ones the account lacks: what the
        /// account already holds is no business of the caller's), or the whole request is refused. A name no account may hold (a stale entry, a scope a
        /// later release dropped) is never granted, only skipped and reported, so it is left out of the check: nobody could hold it, and it would
        /// make the template unusable through the API (ADR 0036, second amendment).
        /// </summary>
        public static IReadOnlyList<string> EscalationByApplying(IEnumerable<string> callerScopes, RoleTemplate template)
        {
            return Escalates(callerScopes, template.Scopes.Where(CanBeHeld));
        }

        /// <summary>
        /// Creating or replacing a custom template: the caller must hold every scope of <b>both</b> the old list (if there was a template) and the new one, so that
        /// someone who could not apply a template cannot change what a better-placed applier will grant, and cannot strip a scope from one. Names no account may hold are left out.
        /// </summary>
        public static IReadOnlyList<string> EscalationByEditingTemplate(IEnumerable<string> callerScopes, IEnumerable<string> oldScopes, IEnumerable<string> newScopes)
        {
            return Escalates(callerScopes, (oldScopes ?? Array.Empty<string>()).Concat(newScopes ?? Array.Empty<string>()).Where(CanBeHeld));
        }

        /// <summary>Deleting a custom template: the caller must hold every scope of its list (names no account may hold are left out).</summary>
        public static IReadOnlyList<string> EscalationByDeletingTemplate(IEnumerable<string> callerScopes, IEnumerable<string> oldScopes)
        {
            return Escalates(callerScopes, (oldScopes ?? Array.Empty<string>()).Where(CanBeHeld));
        }

        /// <summary>Granting one scope: the caller must hold it.</summary>
        public static IReadOnlyList<string> EscalationByGranting(IEnumerable<string> callerScopes, string scope)
        {
            return Escalates(callerScopes, new[] { scope });
        }

        /// <summary>Removing one scope: the caller must hold it (nobody takes away what they could not give).</summary>
        public static IReadOnlyList<string> EscalationByRemoving(IEnumerable<string> callerScopes, string scope)
        {
            return Escalates(callerScopes, new[] { scope });
        }

        /// <summary>Removing every scope of an account: refused whole if the account holds any scope the caller lacks.</summary>
        public static IReadOnlyList<string> EscalationByRemovingAll(IEnumerable<string> callerScopes, IEnumerable<string> targetHolds)
        {
            return Escalates(callerScopes, targetHolds);
        }

        /// <summary>
        /// Setting the password of, blocking, unblocking or deleting an account lets the caller decide who can use it, and so become it (or lock out whoever uses it):
        /// the caller must hold every scope the account holds (that an account may hold; a stray stored name is nobody's), or the request is refused whole.
        /// An account that holds nothing is anyone's to manage with <c>users:write</c>; one that holds <c>auth:login</c> is not a service token's (a service token cannot hold it).
        /// </summary>
        public static IReadOnlyList<string> EscalationByTakingOver(IEnumerable<string> callerScopes, IEnumerable<string> targetHolds)
        {
            return Escalates(callerScopes, (targetHolds ?? Array.Empty<string>()).Where(CanBeHeld));
        }

        public static bool IsKnown(string scope)
        {
            return scope != null && All.Contains(scope, StringComparer.Ordinal);
        }

        /// <summary>
        /// True for a name a stored grant row may be <b>removed</b> by: a scope an account may hold, or the name of a removed scope (<see cref="Removed"/>), so that a stray row written
        /// by an old binary during a rolling upgrade can be cleared one at a time. Never a reason to grant: <see cref="CanBeHeld"/> stays the test for that.
        /// </summary>
        public static bool CanBeRemoved(string scope)
        {
            return CanBeHeld(scope) || IsRemoved(scope);
        }

        /// <summary>True for a scope a template may grant: one an account may hold that is not granted one by one.</summary>
        public static bool CanBeGrantedByATemplate(string scope)
        {
            return CanBeHeld(scope) && !IsGrantedOneByOne(scope);
        }

        /// <summary>Why <see cref="PlanApply"/> skipped a scope, in words for an audit line or a tool's output.</summary>
        public static string SkipReason(string scope)
        {
            return IsGrantedOneByOne(scope) ? "granted one by one, never by a template" : "not a scope an account may hold";
        }

        /// <summary>True for a scope an account may hold (<see cref="AccountGrantable"/>).</summary>
        public static bool CanBeHeld(string scope)
        {
            return scope != null && AccountGrantable.Contains(scope, StringComparer.Ordinal);
        }

        /// <summary>True for a scope granted one by one (<see cref="GrantedOneByOne"/>), spelled exactly.</summary>
        public static bool IsGrantedOneByOne(string scope)
        {
            return scope != null && GrantedOneByOne.Contains(scope, StringComparer.Ordinal);
        }

        /// <summary>
        /// True for a scope <c>last_holder</c> guards (ADR 0036 point 4): one an account may hold that is not granted one by one. A name no account may hold has no holder to protect, and a scope granted one by one
        /// may be taken from its last holder or its last holder blocked (ADR 0052 point 3).
        /// </summary>
        public static bool HasLastHolderGuard(string scope)
        {
            return CanBeHeld(scope) && !IsGrantedOneByOne(scope);
        }

        /// <summary>True when the text has the shape of a scope name, so it is safe to write to a log or an answer; says nothing about whether the code knows it.</summary>
        public static bool LooksLikeAScope(string scope)
        {
            return scope != null && s_scopeShape.IsMatch(scope);
        }

        public static bool IsBuiltIn(string templateName)
        {
            return BuiltInTemplates.Any(t => String.Equals(t.Name, templateName, StringComparison.Ordinal));
        }

        /// <summary>The built-in template with this name, or null.</summary>
        public static RoleTemplate BuiltIn(string templateName)
        {
            return BuiltInTemplates.FirstOrDefault(t => String.Equals(t.Name, templateName, StringComparison.Ordinal));
        }

        /// <summary>A custom template's name: lower-case letters, digits and dashes, 2 to 32 characters, not a built-in's.</summary>
        public static bool IsValidCustomTemplateName(string name)
        {
            return name != null && s_templateName.IsMatch(name) && !IsBuiltIn(name);
        }

        /// <summary>A template name that can be looked up (a built-in's included): the shape only.</summary>
        public static bool HasTemplateNameShape(string name)
        {
            return name != null && s_templateName.IsMatch(name);
        }
    }
}
