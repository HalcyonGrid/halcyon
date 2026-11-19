# 0036. Admin API access by granted scopes and role templates, not god levels

- Status: Accepted (2026-11-18, the owner, including the stage B amendment and the later amendments recorded below)
- Date: 2026-11-16
- Decided by: the owner ("I've never been a big fan of levels", and the template model below); the details were the worker's and the owner accepted them on 2026-11-18, with the amendments below
- Refines: 0019 (supersedes "The login scope table" of its stage 3 note and the god-level rule for `console:read` in its stage 4 review note), 0031 (the data layer is in `Halcyon.Framework`, so the library and `hc-database` both reach it)
- Related: 0021 (the login verifier), 0032 (scaling), 0035 (utf8mb4), handoff briefs 10, 11, 12, 43 and 44

## Context

Until now an account's **god level** was the only thing that decided what an admin API login could do: 250 or more got every administrative scope, and
`[AdminApi] admin_min_god_level` up to 249 got two read scopes. God level is an in-world power (god mode in the viewer, permission bypass); admin API scopes are
operator powers. Tying them meant that an in-world moderator promoted to god mode could shut processes down, and that a website operator who never enters the
world needed an avatar with god powers. A number can only rank; it cannot say "may kick and alert, may not load region archives", which is what the typed
routes of brief 43 need. The token also carried the god level, and the user server read the stored god level before every profile update (one `SELECT` per
login, logoff and agent commit) only to tell a god-level change from any other and revoke the account's tokens.

## Decision

1. **An account holds a set of granted scopes, and a login gets that set.** Deny by default: an account with no grant cannot log in. God level plays no part in the
   admin API: not in logging in, not in a login's scopes, not in any route's check.
   **Logging in is a scope of its own, `auth:login`**, so that an account's access is ended by removing one scope and not all of them. `POST /v1/auth/login` refuses
   an account that does not hold it, **whatever else it holds**, with the same `401 invalid_credentials` in the same second as every other refusal, and only after
   the password has been checked (nothing about an account is decided for someone who does not know its password). `auth:login` is checked at login and is **not
   carried in the token** (no route needs it): `whoami` does not list it, and a service token cannot be given it. The scopes an account may hold
   (`Scopes.AccountGrantable`) are the service-token scopes (`Scopes.Grantable`) plus `auth:login`; neither holds `region:self`, which a login never gets. An account
   holding `auth:login` and nothing else logs in to a token that can only `whoami` and log out, so **access can be prepared before it is opened**: grant or apply
   the scopes, check them, then grant `auth:login`; closing access is removing `auth:login`, which leaves the prepared set for next time. A granted scope the code no longer knows
   is ignored at login and named once in the log (only if its name is made of the characters a scope name has).
2. **A role is a template, not a definition.** A role is a name and a list of scopes that is **applied** to an account: applying it grants the account each scope
   on the list that it does not already hold, and that is all. The account then holds scopes, not the role. **Editing or deleting a role changes no account** and
   revokes no token; there are no holders to find, to revoke or to keep consistent. Re-applying a role after it gained a scope grants the new scope; it never
   removes one, and there is no "un-apply": removing access is removing scopes. This is the owner's point: **editing a role must not silently change who can do
   what.** A role that was a definition (a login reads its role's list) makes every edit a change of access for people who are not named in it, needs a check
   against every holder, and makes "who may do this" depend on a table that more than the account's own row decides.
   - **Two built-in templates, in code**, not editable or deletable. `administrator`: every scope an account may hold **as the code defines them at the moment
     it is applied**, `auth:login` included, **except `console:execute` and `console:read`** (ADR 0019 Amendment 2: the console routes are removed at the end of
     brief 43; until then those two scopes are granted one by one, deliberately, by someone who holds them). `observer`: `auth:login`, `regions:read`,
     `users:read` and `access:read`.
   - **Custom templates** are rows: a name (lower-case letters, digits and `-`, 2 to 32 characters, not a built-in's), a description and a list of scopes, each one an
     account may hold. A stored template naming a scope the code no longer knows keeps it in the row and skips it when applied, saying so in the answer.
   - A scope the code adds later reaches no account by itself: it reaches an account only when someone grants it or re-applies a template, and the release notes of
     the change that adds a scope say so.
3. **Storage** (the core database, beside `users`; core upgrade 7, in `database/halcyon-core-base.sql` too; utf8mb4 with `utf8mb4_unicode_520_ci`, ADR 0035):
   `adminapi_account_scopes (userId, scope, granted, grantedBy, via NULL; primary key userId and scope)`, the account's grants, where `via` is the template that
   granted the scope (or null) and is **informational only, never read by a check**; `adminapi_role_templates (name, description, created, updated)` and
   `adminapi_role_template_scopes (template, scope)`, custom templates only. The data layer is `OpenSim.Data.MySQL.MySQLAdminAccess` in `Halcyon.Framework`, with
   no join to `users` (the columns differ in character set: two statements, and a literal list, instead).
4. **No escalation: the service-token rule, applied to grants.** A caller may grant a scope (alone or by applying a template) only if they hold it, and may remove
   one only if they hold it. Applying a template grants what the caller holds and **refuses the whole request** (`403 forbidden`, nothing granted) if the template
   lists one they do not. Editing or creating a template grants nothing itself, but it decides what the next applier grants, so it needs `access:write` **and every scope of the old and the new list** (the second amendment of stage B reverses "needs only `access:write`"). **No scope may be left with no holder**: a removal (of one
   scope, or of every scope of an account) that would leave a scope an account may hold held by no account is refused, `409 last_holder`, whoever asks, and the
   check is made with the holders' rows locked, so two removals at once cannot both pass. A blocked account (the website's two markers, `PasswordVerifier.IsBlocked`)
   and an account that no longer exists are not holders. ~~Whether a holder can log in is not part of it: a holder without `auth:login` is a holder~~ (overruled by the
   second amendment of stage B: **a holder is an account that exists, is not blocked and holds `auth:login`**), and
   `auth:login` is a scope like the others, so the last account that holds it cannot lose it. The API can therefore never make a scope ungrantable.
5. **Removing access revokes tokens; adding does not.** Removing a scope of an account revokes its tokens through `PrincipalInvalidation.User` (with the
   pending-revocation path for a token store that is away), never by patching a token; the next login reads the new set. That ends the service tokens the account
   made, as ADR 0019 designed. A grant revokes nothing: existing tokens keep the scopes they were issued with and the account logs in again to use the new one.
6. **No `last_administrator` and no role membership**: `last_holder` is the general guard.
7. **Bootstrap and upgrade.** The upgrade script grants every scope that exists at the time (the literal list in the script, `auth:login` and, this once,
   `console:execute` and `console:read` included, `via = 'administrator'`, `grantedBy` the nil UUID) to every account with god level 250 or more, so an existing
   grid's administrators keep their access on the day it lands; accounts in a band an operator lowered `admin_min_god_level` to get nothing (the upgrade
   guide says to apply `observer`). Server-side, by someone with the database credentials and not through the console, `hc-database` has direct-database commands
   to apply a template, grant, remove and show: the way in for a fresh grid, for a website-toolkit grid whose owner registered through the website (the toolkit
   writes god level 250 to `users` and never a grant), for a grid that lost every holder of a scope outside the API, and for re-applying `administrator` after
   an upgrade that added scopes. Whoever has the database credentials already has everything, so these commands are **not** subject to decision 4's checks (a
   removal that leaves a scope with no holder prints a warning), but they log what they did, and a removal revokes: the tool has no token store connection of its
   own (and a standalone simulator's store is in its memory), so it **records the revocation in `adminapi_pending_revocations` (core upgrade 4), and every process
   that hosts the API now collects recorded revocations on a timer** (every ten seconds, and at start-up as before), writing the marker with the time recorded.
8. **What goes**: `[AdminApi] admin_min_god_level` (a configuration that still sets it gets one start-up warning, no error), `Scopes.AdministratorGodLevel`,
   `Scopes.ForLogin`, `Scopes.LoginTable` (replaced by the table of built-in templates, held to `docs/admin-api.md` by a test), `PrincipalDocument.GodLevel` and
   `godLevel` in `whoami` (an API change; a token issued earlier with the field is still read), and the god-level `SELECT` of
   `UserProfileManager.UpdateUserProfile` with its revocation (tokens no longer depend on god level, and a profile update costs one query fewer). Estate roles are
   untouched: they travel in the token and grant no scope. An operator's password reset still revokes.
9. **Routes** (stage B of the brief): `GET`, `PUT` and `DELETE /v1/role-templates[/{name}]`, `GET /v1/users/{id}/scopes`, `POST /v1/users/{id}/scopes:apply`,
   `PUT` and `DELETE /v1/users/{id}/scopes/{scope}`, `DELETE /v1/users/{id}/scopes` and `GET /v1/scopes/{scope}/holders`, guarded by two new scopes,
   `access:read` and `access:write` (both in `administrator`, `access:read` in `observer`), with the error codes `template_not_found`, `invalid_template_name`,
   `unknown_scope` and `last_holder`.
10. **Audit**: one line per change in the form ADR 0019 fixed (`op access.grant target <userId> scope <scope> via <template> outcome ...`); `hc-database` logs
    each change in the same shape with the operator `database`. Scope and template names are safe to log; a template's description is not logged.

## Amendment (2026-11-16, after the fresh-context review of session A)

- **`console:execute` is equivalent to every scope.** The user server's console can reset any account's password, and that account then logs in
  with whatever it holds, so whoever holds `console:execute` can arrange to hold anything. **Granting it grants everything**, and that is why the
  `administrator` template leaves it out, on purpose: it is granted one account at a time, deliberately, by someone who holds it (and who must
  hold it: no escalation). `console:read` is a smaller power (it reads what the process writes) and goes the same way.
- **The no-escalation rule is in the framework** so that no route can forget it: `AdminScopes.Escalates(callerScopes, wanted)` returns the scopes the
  caller lacks, and four uses fix the list: **applying** a template needs every scope the template lists (`template.Scopes`, not only the ones the
  account lacks), **granting** and **removing** one scope need the caller to hold it, and **removing all** of an account's scopes is refused whole if
  the account holds any scope the caller lacks. Exact, ordinal comparison.
- **A scope is spelled exactly.** The scope columns are `utf8mb4_unicode_520_ci`, which ignores case and trailing spaces, so a loose spelling would
  match the real name. `MySQLAdminAccess` refuses (an `ArgumentException`) any scope string that is not exactly one an account may hold, compares scope
  names with a binary collation, validates the length of a grant's `via` before the insert (an ignored truncation is not "already held"), and a grant
  for an account that does not exist stores nothing.
- **`last_holder` is not atomic against a concurrent block** of the other holder: two requests that remove one holder's scope and block the other can
  both pass, because blocking writes `users` and not the grants rows the removal locks. Brief 11's block route needs its own check. **It counts only accounts
  in the `users` table of the connection's schema** (the core database the process is configured with): an account in another database is not a holder.
- **Upgrade 7 does not end tokens issued before it.** They carry the scopes they were issued with and live up to the session cap (12 hours for a
  login; a service token until revoked): after running the script restart the token store or revoke everything (`POST /v1/tokens/revoke-all`, or the
  `hc-database --access-remove` of an account), so that every account logs in again and reads the new rules.

## Amendment (stage B: the routes)

Decision 9's routes are built, in three route groups because their paths are three (`role-templates`, `users` for `/v1/users/{id}/scopes...`, and `scopes`), served
wherever `POST /v1/auth/login` is (the user server, a standalone simulator) when the process has a core database connection. What the worker settled where the
brief was silent, for the owner to accept:

- **What "the caller holds" means.** A token carries the scopes it was issued with, and `auth:login` is never one of them. A **login** holds `auth:login` for the
  no-escalation rule: the token exists only because its account held it, and removing it revokes the account's tokens. A **service token does not**, since none can
  (decision 1). So a service token can neither grant `auth:login` nor apply a template that lists it, and that includes both built-in templates: the website's
  service token cannot hand out access; a person with a login does (or `hc-database`). A service token can hold `access:read` and `access:write` only if its creator
  does (the existing service-token rule, now with these two scopes in `Scopes.Grantable`).
- **Order of checks** (made exact by the second amendment, below). A scope that is not exactly spelled, or that no account may hold, is `400 unknown_scope` and
  nothing is stored; an account that disappears between the check and the write is `404`.
- **The check and the grant use one read.** Applying reads the template once and uses that list for the check and for the grant, so a template replaced in
  between cannot give more than was checked; removing all removes exactly the scopes it checked (a scope granted in between stays).
- **A stored name an account may not hold** (a stray row, or a template naming a scope the code later dropped) grants nothing and is not a scope the caller could
  hold: removing all leaves such a row alone (`hc-database --access-remove all` takes it). ~~A template that lists one cannot be applied through the API~~
  (reversed by the second amendment: apply skips the name, reports it and applies the rest).
- **Idempotence.** Granting what is held, or removing what is not, is `200` with `changed: false` and revokes nothing. Applying is safe to repeat.
- **Replacing a template** ~~needs `access:write` only and reads no scope of the caller's~~ (reversed by the second amendment: it needs every scope of the old and the new
  list). The answer is `201` on create and `200` on replace.
- **The holders list** is by account id (no name lookup: the account routes of brief 11 give names), paged by `limit` (1 to 200, default 50) and `offset`, and says
  per holder whether it counts for `last_holder`.
- **Brief 11 shares the `users` group name.** The group is one path segment and a server refuses a group given twice, so when brief 11 adds `/v1/users` it adds its
  routes to this group (or the access routes move into its group); nothing else changes.

## Second amendment (stage B, after its fresh-context review)

The review found no direct escalation; these are the decisions it led to (the owner's coordinator, 2026-11-17), and where one overrules an earlier line the line is
struck through above.

- **Editing and deleting a custom template need the scopes it lists.** A caller must hold every scope (that an account may hold) of the **old** list and of the **new**
  list to create-or-replace, and of the old list to delete: a lower-privileged editor must not steer what a higher-privileged applier grants, nor strip a template it
  could not use. (`AdminScopes.EscalationByEditingTemplate`, `EscalationByDeletingTemplate`.) The built-ins stay immutable. The old list is read before the write; two
  editors racing can still change a list between that read and the write, which only a person holding both lists can do.
- **A name no account may hold is never part of the escalation check of an apply.** Apply grants only what an account may hold and reports the rest in `skipped`, so
  nothing is asked of the caller for a name that cannot be granted (`console:*` after brief 43 removes them, a stale entry). A template that lists one is applied
  without it. (This reverses the stage B choice that such a template could not be applied through the API.)
- **A holder is an account that exists, is not blocked and holds `auth:login`** (it cannot use a scope it cannot log in to use). This overrules session A's definition
  (point 4 above, and decision 5 of its report). The consequence for the guard: removing `auth:login` from an account also makes it stop counting as a holder of every
  other scope it holds, so `RemoveGuarded` checks each of those too (`409 last_holder` names the scope that would be left without a usable holder). All the checks are
  made first, against the state as it is, and then the deletes: a refusal removes nothing. Every guarded removal takes its locks in one order (the `auth:login` rows,
  then each scope's holders, by user id), so two of them at once wait for each other. `HoldersOf`'s `counts`, `CountHolders` and `hc-database`'s last-holder warning use
  the same rule.
- **What the answer says about revocation is true.** `PrincipalInvalidation.User` now says what happened (`RevocationOutcome`): `applied` (the marker is in the token
  store: `revoked: true`), `recorded` (the store was away: recorded and retried within seconds, the old tokens work until then), `failed` (the invalidator threw: logged,
  and the answer's note says the tokens are still valid and how to revoke them), `no_store` (this process has none). `revoked` is true only for `applied`; the new
  `revocation` field carries the rest, and `not_needed` when nothing was removed.
- **The audit line is safe for stored data.** A scope or template name that came from a stored row is written only if it has the shape of one
  (`AdminScopes.LooksLikeAScope`, `HasTemplateNameShape`), else as a placeholder: a newline in a row cannot forge a line. A skipped name is audited as a placeholder too.
- **The order of the checks, exactly.** Malformed ids, names and scopes are `400` first, everywhere. Then, per route:
  - `PUT` and `DELETE /v1/users/{id}/scopes/{scope}`: **escalation (`403`) before the account's existence (`404 user_not_found`)**; nothing is read before the check.
  - `POST /v1/users/{id}/scopes:apply`: the template's existence (`404 template_not_found`) comes first, because the check needs its list; then **escalation (`403`), then the
    account's existence (`404 user_not_found`)**.
  - `DELETE /v1/users/{id}/scopes` (remove all): **the account's existence (`404`) before escalation (`403`)**, because the check is made against what the account holds.
  - `DELETE /v1/role-templates/{name}`: **the template's existence (`404`) before escalation (`403`)**, for the same reason.
  - `PUT /v1/role-templates/{name}`: escalation (`403`) needs the old list if there is one, so it reads it; a template that does not exist is created (`201`), never `404`.
  So a caller can learn whether an account exists from remove-all, and whether a template exists from delete, without holding the scopes; the other routes say `403` first.
- **Storage hardening.** `Grant` and `PutTemplate` run again on a deadlock (as `RemoveGuarded` does). The template list is paged (`limit` 1 to 200, default 50, built-ins
  first) and there are at most 100 custom templates (`409 too_many_templates`; two creations at once may overshoot by one each). The exact-spelling comparison of a scope
  keeps the index on `scope` (`scope = ? AND BINARY scope = BINARY ?`: the plain equality seeks, the binary one filters), a test checks the plan, and a stray row
  spelled differently is still not a holder.

## Consequences

- A grid's operators decide who may administer it, separately from who is a god in the world. Brief 43's typed routes get scopes that mean what they say.
- A scaled grid needs nothing new: grants are rows in the core database, read at each login by whichever process serves it, and a removal writes the shared
  token store's marker, so every copy sees it at once. No per-copy state.
- **The upgrade copies console access once.** An existing grid's god-level-250 accounts keep `console:execute` and `console:read` (nothing the toolkit does today
  stops working before the typed routes exist); the `administrator` template does not grant them, and brief 43's last stage deletes both scopes and their grants.
- **A website-toolkit grid made after this change has an owner who cannot log in to the API** until `administrator` is applied to it with `hc-database` (the
  toolkit's recipe gains that step). A grid made before it has nothing to do: the upgrade did it.
- **A scope added later reaches nobody until re-applied**; that is the cost of "a role is a template" and the point of it.
- The upgrade grants every scope to every god level 250 and above, which on a toolkit grid may include accounts the website promoted for in-world reasons.
- `hc-database` now references `Halcyon.Framework` (it carried `MySqlConnector` alone).
- Rejected: god level as an input to anything in the API, or levels by another name (a numeric rank, a template that implies another, inheritance); role
  membership; per-estate or per-region grants (estate roles already travel in the token and a scope is grid-wide); a grant of `region:self`; grants or templates in a
  configuration file (copies would differ); a token that carries `auth:login`.

## Evidence

- Read at `044d633c`: `InWorldz/Halcyon.AdminApi/Auth/` (`Scopes.cs`, `AdminLogin.cs`), `OpenSim/Framework/Security/PrincipalInvalidation.cs`,
  `UserProfileManager.UpdateUserProfile`, `tests/Halcyon.IntegrationTests/OperatorTooling/WebsiteAccountTests.cs` (the toolkit registers the owner with god
  level 250 by writing `users`), `database/upgrades/core/`.
- ADR 0019 Amendment 2 (the owner, 2026-11-16: no remote console at the end; access follows granted scopes).

## Third amendment (handoff brief 11 stage 1: the account routes)

- **The block gap is closed for the API's own writes.** `MySQLAdminAccounts.Block` and `SoftDelete` (`POST /v1/users/{id}/block`, `DELETE /v1/users/{id}`) refuse `409 last_holder` when the account is the only holder that counts of a scope, and make
  that check inside the transaction that writes the block: it takes the `auth:login` rows, then the holders of each scope the account holds, in the order `RemoveGuarded` takes them, so a block and a removal (or two blocks) at once wait for
  each other (the integration tests run both races and fail without the locks). What stays open: a block written straight into `users` (the website toolkit), and `hc-database --access-remove`, which warns.
- **No takeover through an account route.** Setting the password of, blocking, unblocking or deleting an account needs `users:write` and every scope the account holds that an account may hold
  (`AdminScopes.EscalationByTakingOver`, the check of decision 4 applied to the routes that let a caller decide who can use an account). The check is made against the grants as the same transaction locked them, so a grant that arrives meanwhile cannot slip in.
  A login holds `auth:login`, a service token does not, so the website's service token manages players (who hold no scope) and cannot touch an account that can log in. Creating an account grants it no scope.
- **There is no `users:godlevel` and no god-level route**: the brief's earlier text is superseded. God level stays out of the admin API, in requests and answers.
- Each of those writes that ends a credential (a password change, a block, a delete) revokes the account's tokens and reports `revocation` as the access routes do.

## Fourth amendment (handoff brief 11, after the fresh-context review of the account routes)

- **A block never resurrects a replaced password.** `NoPass` is the lossless block only when the Argon2id hash is the account's current credential (`passwordHash` equals `passwordMarker`); otherwise the block
  clears the stale Argon2id columns (or uses the website's salt marker when that loses nothing), so an unblock cannot copy an old marker back. **Residual risk:** an account a website blocked itself with `NoPass`
  while stale Argon2id columns exist is still restored to the password they hold by an unblock.
- **`users:write` does not set a god avatar's password.** The account's god level is read in the same locked read as its grants; a password change for one is `403 forbidden` (managed on the server) until a
  scope for in-world god powers exists (`users:godlevel` was proposed and is not built). Block, unblock and delete stay allowed. The takeover check itself is `EscalationByTakingOver`, tested directly against storage
  for a caller lacking `users:write` (which the HTTP route's own scope check hides), and against a grant arriving while it runs.
- **Every account write takes the `auth:login` rows first**, as every guarded removal does, so two writes cannot wait for each other in a cycle.
- **Time-of-grant takeover, stated:** a `users:write` holder can set the password of a grant-less account and a later template application gives that holder a working admin login. Grant access only to accounts whose
  credentials the grantor controls. `users:read` lists emails and last login, and `observer` includes it.

## Note (2026-11-18, handoff brief 43 stage 5): the console scopes are gone

`console:execute` and `console:read`, which this record keeps out of `administrator` and says to grant one by one, no longer exist: the remote console was removed ([ADR 0019](0019-one-admin-api-opaque-tokens.md) Amendment 3, [ADR 0037](0037-typed-operations-in-the-admin-api.md) "Stage 5 as built"). Core upgrade 15 deletes the grants core upgrade 7 made; a stored token, template or grant that names either is read without it, with one log line. Everything above about those two scopes (the template exceptions, the equivalence to every scope, the copy at the upgrade) is history. `administrator` is every scope an account may hold, with no exception.
