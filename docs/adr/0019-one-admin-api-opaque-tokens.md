# 0019. One admin API with opaque tokens in a RESP-compatible store

- Status: **Amendment 3 (2026-11-18): the console routes are removed** (the text below that serves them is history). Implemented through handoff brief 10 stage 6 (2026-11-16; see the stage 6 note at the end), and amended the same day by the owner: point 1's `console` group is a transition bridge and handoff brief 43 adds typed routes. Accepted 2026-11-12 (design decided and the token-store approach proven by a spike)
- Date: 2026-11-12
- Supersedes: 0006

## Context

A running Halcyon process can be administered through two overlapping interfaces, both authenticated with JWTs or passwords:

- **Remote console**: `OpenSim/Framework/Console/RemoteConsole.cs`, HTTP at `/StartSession/`, `/SessionCommand/`, `/ReadResponses/<id>/` (polling) and `/CloseSession/`, with a user name and password or a JWT, and a CORS allow-list.
- **Remote admin**: `OpenSim/Framework/RemoteAdmin/RemoteAdmin.cs`, XML-RPC at `/xmlrpc/RemoteAdmin` with `Session.Login` (an **operating-system user name and password**), `Session.LoginWithToken` (a JWT with scope `remote-admin`), `Session.Logout` and `Console.Command`, which runs any console command.
- **JWT issuing**: the user server (`OpenSim/Grid/UserServer/Modules/JWTAuthenticator.cs`) issues JWTs for avatars whose god level is at least 250, for scopes `remote-console` and `remote-admin`, signed with a certificate (`SSLCertFile`); the processes verify them with a hand-written implementation (`OpenSim/Framework/JWT/`, ADR 0006).

The website toolkit's grid manager page uses the second interface: it logs in to `/xmlrpc/RemoteAdmin` and sends `Console.Command` (`alert general …`, restarts, quit) to region processes (ADR 0018). Both interfaces do the same job, run console commands, and neither can do the things a grid website actually needs: create an account, define a region, block a user.

The owner dislikes JWTs, for the reasons that matter in practice here: a JWT cannot be revoked before it expires, its permissions are frozen at the moment it was issued, and it was implemented by hand. Region servers are separate processes, so revoking someone's access has to take effect in all of them at once.

## Decision

1. **One administration API replaces both interfaces.** HTTP with JSON bodies, versioned under `/v1`, described by an OpenAPI document served by the process. It is built on ASP.NET Core minimal APIs and Kestrel (part of the shared framework, so no new package) on its own listener with its own port and optional TLS (certificate configured in the new configuration layer, ADR 0016). Each process serves the routes for the data it owns and lists them at `GET /v1/capabilities`. Initial route groups: `auth`, `tokens`, `console` (`POST` a command and get its output; `GET` a server-sent-events stream of console output, replacing polling), `regions` and `users` (briefs 10 and 11).
2. **Opaque tokens.** A token is 256 random bits, base64url, shown once when created. Nothing stores the token itself: the store key is its SHA-256 hash, so a leaked store does not leak usable tokens. The value under that key is a JSON **principal document**, denormalized and fully hydrated: user id and name, kind (`user`, `service` or `region`), the flat set of scopes, god level, estate roles, issued-at, absolute expiry, label and origin. Validating a request is one read.
3. **Time to live and real-time revocation.** Tokens expire by TTL in the store, **sliding** (default 1 hour idle for user logins, refreshed on use), with an absolute cap stored in the document (default 12 hours; service tokens configurable). Revoking one token is deleting its key. **Revoking everything a principal holds** writes a "not valid before" timestamp at `halcyon:notbefore:<userId>`; validation reads the token and that key together and rejects a document issued earlier. That is atomic, constant-time, needs no index of a user's tokens and no server-side scripting, and takes effect in every process at once. Blocking an account, changing a god level or an estate role writes the same marker, so the next login re-hydrates permissions from the database. Tokens are never patched in place.
4. **The store is any RESP-compatible server**, behind an `ITokenStore` interface with two implementations (ADR 0012's rule that an abstraction needs two): `RespTokenStore` on StackExchange.Redis, and `MemoryTokenStore` for a single process (the default for standalone; tokens vanish on restart; it cannot be shared, so a grid with several processes must configure a RESP server). **Recommended servers:** Valkey (BSD-3-Clause, Linux Foundation) on Linux, Garnet (MIT, Microsoft, written in .NET, runs on Windows) on Windows; Redis also works. No server-side scripting and no JSON module are required, so the default configuration of each works.
5. **Fail closed.** If the store cannot be reached, admin requests are refused. Viewer login and region operation do not use these tokens and are unaffected.
6. **Logging in and service tokens.** `POST /v1/auth/login` takes an avatar name and password, checks them with the password verifier of ADR 0021 (Argon2id, with upgrade of legacy hashes), requires a god level at or above a configured minimum for admin scopes, and rate-limits attempts (counters with TTL in the store). Automation, the website toolkit included, uses **service tokens** with chosen scopes, created by an administrator with `POST /v1/tokens` or the command line tool (ADR 0020), instead of a stored operating-system password.
7. **Scopes (initial):** `console:execute`, `console:read`, `regions:read`, `regions:write`, `users:read`, `users:write`, `tokens:admin`, and `region:self` (what a region process uses to read its own definition, ADR 0020).
8. **Removed, with no compatibility shim** (breaking changes are allowed, ADR 0018): the remote console HTTP interface, the XML-RPC remote admin, OS-user login, all JWT code (`InWorldz.JWT`, `OpenSim/Framework/JWT`, `JWTUserAuthenticationGateway`, `JWTAuthenticator`) and the signing use of `SSLCertFile`. The interactive local console is unchanged. The upgrade guide lists the replacement call for each removed one.

## Consequences

- Grid deployments gain one small service to run (Valkey or Garnet). Standalone and development need nothing.
- Revocation is immediate and global; permissions are re-read from the database whenever they could have changed. The cost is a forced re-login after a permission change, which is acceptable for administrators.
- Every grid manager built against the XML-RPC interface, that toolkit's included, must be changed. The documentation and the CLI make that a small edit.
- The simulator gains a second HTTP stack (Kestrel) beside the old `BaseHttpServer` that serves viewers. It carries only this API; the old server stays for viewers.
- Security properties to test: expired, revoked, not-valid-before and wrong-scope tokens are refused; tokens never appear in logs; stored keys are hashes; login attempts are throttled; TLS is available.

## Evidence

- Spike, 2026-11-12 (throwaway console program, StackExchange.Redis against Valkey 7.2 and Garnet 2.2.11 in containers): setting a JSON document with a TTL, sliding refresh keeping it alive past its first TTL, expiry after idle, and deletion all worked on both. Lua scripting, which an earlier draft used for revoke-all, **is disabled in Garnet's default configuration**, which is why revocation uses the not-valid-before marker instead. Valkey: 0.12 ms per sequential read, about 327,000 pipelined reads per second on the development machine.
- Package and project checks on 2026-11-12: Garnet (microsoft/garnet, MIT, pushed 2026-11-12, NuGet 0.5.3 for the embedded server); Valkey (valkey-io/valkey, BSD-3-Clause, pushed 2026-11-12); StackExchange.Redis 3.4.35; Testcontainers.Redis 4.16.0 (used with the Valkey image).
- The files named in the Context; the toolkit's `Administration/GridManager.aspx.vb` (read 2026-11-12) for the XML-RPC use.
- Related: 0006 (superseded), 0012, 0015 (Testcontainers), 0016, 0018, 0020, briefs 10 and 11.

## Implementation note (2026-11-16, handoff brief 10 stage 2; confirmed by the owner 2026-11-18)

Building the store showed that point 3's single read needs the user id before the document is read: the marker key
`halcyon:notbefore:<userId>` cannot be named from a hash. So **a token is 64 base64url characters, the 16 bytes of its
user's id followed by the 256 random bits of point 2**. The id is not a secret (anyone holding the token can use it
anyway, and avatar ids are public in the world); the hash is still over the whole token, so changing the id part finds
nothing, and a document whose user differs from the token's is refused. The alternative, a token of random bits only,
costs a second read for the marker, in order, which is as safe; the owner may prefer it.

Also decided in the implementation (`InWorldz/Halcyon.AdminApi/Tokens/`): a token's public identifier, which listings
show and `DELETE /v1/tokens/{id}` takes, is derived from the token with its own prefix, so it is neither the hash nor a
way to it, and a record `halcyon:tokenid:<id>` holds the hash so a token can be revoked by identifier. Issue times and
markers use the RESP server's clock (`TIME`), so processes whose clocks differ agree; a revocation's marker is one
millisecond after that clock, so a token issued in the same millisecond is refused too. The sliding lifetime and a
token's last use are written back at most once a minute (a sixtieth of the idle timeout), not on every request.
Validated against Valkey 9.1 and Garnet 2.2.12 in their default configurations.

## Implementation note (2026-11-16, after the review of stage 2)

A fresh-context review of the store found five things, fixed before stage 3 built on it. **The marker only moves forward**: a
revoke-all compares and sets it with `WATCH` (a transaction condition, no scripting; Valkey and Garnet both take it), so two
revocations at once, or one after the server's clock stepped back, cannot write an older marker over a newer one. **A login
fixes its issue time before it reads the account**: the store's clock (`NowAsync`) is read first and becomes the token's issue
time (`NewPrincipal.HydratedAt`), so a permission change that writes the marker while the account is being read refuses the
token. **Every time is the server's**: validation reads `TIME` in the same pipeline as its `MGET`, and the sliding expiry is an
absolute `PEXPIREAT` on that clock, so the processes' own clocks no longer touch a token's cap or its refresh (the note above
said they agreed only on issue times and markers). **A throttle counter is created with its expiry in one transaction**, and a
counter found without one is dropped. **The server must not lose a marker**: it must not evict keys (`maxmemory-policy
noeviction`) and should keep an append-only file; the API warns at start-up when the server says otherwise, and
`docs/configuration.md` says so.

## Implementation note (2026-11-16, handoff brief 10 stage 3; confirmed by the owner 2026-11-18)

Decided in building authentication and authorisation (`InWorldz/Halcyon.AdminApi/Auth/`, [docs/admin-api.md](../admin-api.md)):

- **A service token carries its creator's user id**, not one of its own. So revoking everything of that administrator, and
  every permission change of theirs (which writes their marker), ends the service tokens they made; the cost is that an
  administrator who leaves takes the website's token with them, which is the safer failure.
- **The login scope table** (point 7 gave the scopes, not who gets them): god level 250 or more gets every administrative scope;
  from `admin_min_god_level` to 249, possible only when an operator lowers the minimum, only `regions:read` and `users:read`
  (not `console:read`: the console is for administrators, review of stage 4, F1). **Estate roles grant no scope**: they travel in the token for a route that acts on one estate to check.
  `region:self` never comes from a login or a service token made here.
- **A service token can be given only scopes its creator holds**, and the creator's token is checked again after the new one
  exists, so a revocation in between leaves nothing behind.
- **Every route declares its access** (one scope, any token, or none) and the server does not start if one does not.
- **One answer for every refusal**: one `401` for every refused token, one `401 invalid_credentials` for every failed login,
  no sooner than a second after the request. A token in a URL is refused and, if valid, revoked.
- **Logins are throttled** in the token store, and **no limit may refuse a name** (avatar names are public, so that would let
  anyone lock the owner out; review F1). Failures per name and address, counted before the password is checked and forgotten on a
  success, and failures per address, checked first, refuse (10 and 30 in 15 minutes for the API; 20 and 120 for viewers, which
  fail open when the store is away); the throttle counts the account a name resolves to, not its spelling. A name's failures
  from anywhere only *slow* the answer to a failed login (bounded, up to three seconds) and never refuse or delay a correct
  password. Distributed guessing is slowed, not stopped: the Argon2id cost is the brake. Behind a reverse proxy everyone shares
  the proxy's address (no forwarded header is trusted) until the real client address is read (brief 35 stage 2). The limits
  are `[Security]` settings, and the logins being checked at once are bounded (`login_max_pending`).
- **The permission-change hook** writes the marker after a god-level change, an estate manager change and an operator's
  password reset. Blocking has no code path in Halcyon (the website toolkit writes the `users` table), so it cannot fire for
  it; the docs tell operators to revoke by hand. A process whose API is off has no store and writes no marker. **A revocation the store
  cannot take** (it is away) is recorded with the time of the change in the core database and written with that time once the store
  answers, and at the next start (review F4): while the store is down no token can be validated at all.

## Implementation note (2026-11-16, handoff brief 10 stage 4; confirmed by the owner 2026-11-18)

The console routes (`InWorldz/Halcyon.AdminApi/Consoles/`, [docs/admin-api.md](../admin-api.md#the-console)), served by the
simulator, the user server and the grid server, each for its own console:

- **Per-command output by correlation, not by refactor.** A command's answer holds the lines written, through the console's
  output event, by the thread it runs on and the work that thread starts (an `AsyncLocal` scope); lines of other threads are not
  in it. Work handed to a thread the command did not start, or done after the answer, reaches the stream only. To make the event
  carry every line, the plain console (`TERM=dumb`) now raises it, and so do `Notice`, `Warn` and the like, which bypassed it.
- **The console has no exit codes**, so the status is what it can tell: `completed`, `unknown_command` (`RunCommand` now says
  whether the line named a command), `needs_input`, `failed` or `running`.
- **No prompt reads the terminal for the API.** A command that asks a question fails with `needs_input` instead, so an API call
  can neither hang on standard input nor take what the operator types.
- **One API command at a time per process** (`409 console_busy` after five seconds), waited for up to 30 seconds; the local
  console is not held back, as the XML-RPC remote admin did not hold it back either.
- **The stream re-checks its token at every heartbeat** (15 seconds), so a revocation ends it within that time, and the check
  judges as the ordinary validation does but does not slide the idle timeout (`PeekAsync`, review F4; a store that cannot be
  reached ends it too: fail closed). Resume uses `Last-Event-ID` against the
  1,000-line scrollback; ids carry a per-run tag, so an id from before a restart is recognised as such.
- **Nothing logs a command line**: the audit line has the user id, the token's identifier and the command's first word when that
  is a command's name. A failed command's exception is logged by type and stack, without its message.
- **The listener stops gracefully** (five seconds): a `quit` sent through the API gets its answer, and open streams end, before
  the process exits.

## Implementation note (2026-11-16, handoff brief 10 stage 5; confirmed by the owner 2026-11-18)

Point 8 is done. Deleted: the remote console (`RemoteConsole`, the `"rest"` console type and `[Network] console_port`), the
XML-RPC remote admin (`RemoteAdmin`, the simulator's `RemoteAdminStartup` and the grid servers' `*.Shutdown` calls), the
operating-system login (`Util.AuthenticateAsSystemUser`, which had always refused), every JWT class (`InWorldz.JWT`,
`JWTUserAuthenticationGateway`, the user server's `JWTAuthenticator` and its `[JWT] enabled`), the grid servers'
`ssl_public_certificate` and `ssl_private_certificate`, the documents under `doc/` and the LitJson package, whose last users
they were. The local console is unchanged. Nothing else used the JWT code (Aperture's control token, the inventory and offline
services' token and the viewer capabilities are their own).

- **The removed settings are ignored with one warning each for one release**, as other removed keys are (`ObsoleteSettings`; the
  grid servers' two attributes through `ConfigurationMember`). `[Startup] console = "rest"` gets the local console.
- **`[Network] SSLCertFile` is still read.** Point 8 removes its signing use; its other use, standing in for an empty
  `http_listener_ssl_cert`, stays, so it gets no warning. That value is not used by the HTTPS server today (it looks its
  certificate up by `http_listener_cn`), so the key does nothing in practice; removing it is a decision for whoever revisits HTTPS.
- **The messaging server has no remote administration now**: it does not host the admin API, and its XML-RPC
  `MessagingService.Shutdown` is gone. SIGTERM and its console stop it.
- **No `[RemoteAdmin]` section was ever read** by Halcyon (none in its history), so there is no such key to ignore.

## Amendment (2026-11-16, the owner): the console routes are a transition bridge; the end state is typed routes

Point 1 listed `console` among the first route groups, as the replacement for the remote console and the XML-RPC remote admin,
and stage 4 built it (`POST /v1/console/commands`, `GET /v1/console/stream`). Both old interfaces did one thing: they ran
console commands. The owner's point is that a console command line is the wrong interface for an API: nobody should need the
console, so the admin API should have **typed endpoints that do what the console commands do**. The passthrough was the quickest
way to replace what the old interfaces offered, and the toolkit's grid manager needs only that (`alert general`, restart, quit);
it is not where the API ends. Points 1 to 8 stand; this amendment says what the `console` group is for, and what replaces it.

1. **The console routes are a transition bridge.** The end state is a typed route, with its own scope, for every operation an
   operator performs: a lifecycle call for a region, an announcement, an estate setting, a content import and export, a diagnostic
   read. Each route calls the service or module method that does the work, with typed arguments and a typed answer; none builds a
   command line and none runs `RunCommand`. The passthrough is the only part of the API that parses a command line. Handoff brief 43
   audits every console command of every process, classifies it, and assigns it a route, a scope, a request and a response (its
   table is `docs/admin-operations.md`); the scope list of point 7 grows with it, in the names that brief fixes.
2. **The passthrough stays, as an opt-in power tool, behind a setting that defaults off once the typed routes cover the command
   set.** The key is `[AdminApi] console_passthrough` (a boolean, beside `enabled` and `token_store`; read where the other
   `[AdminApi]` keys are, so a grid server and a user server read it from the environment, `HALCYON__ADMINAPI__CONSOLE_PASSTHROUGH`).
   Off, a process serves neither console route: they are not registered, `GET /v1/capabilities` does not list `console`, the OpenAPI
   document does not describe them, and a request gets the ordinary `404`. The key does not touch the local interactive console, which
   is unchanged. **Until brief 43's routes exist the key defaults to `true`, as built**, so the toolkit's recipe, which sends `alert
   general`, restart and quit through `POST /v1/console/commands`, keeps working while nothing else is available to it. **The brief
   that completes the coverage flips the default to `false`** and says so in the release notes and `docs/upgrading.md`: a grid that
   still wants the passthrough then sets the key, deliberately. The default never flips earlier than that, so no operator loses a
   route that has no replacement.
3. **`console:execute` is arbitrary administration** and is documented as such: a token holding it can run anything the console
   can, including commands that no typed route offers and commands that destroy data, and the typed routes' scopes and
   confirmations do not apply to it. It should be granted rarely, to a person at a terminal and not to a website's service token
   once the typed routes serve that website. The login scope table still gives it to god level 250 and above; brief 43 reconsiders
   that with its audit. `console:read` has a smaller reach (it reads what the process writes to its console, which may name
   avatars and addresses) and goes with the setting.
4. **The toolkit's recipe moves to the typed routes** when they exist: `docs/website-toolkit/admin-api.md` (handoff brief 10 stage 6
   and brief 09 part 2) is written for the passthrough and updated, by brief 43, to the typed announce and region-lifecycle calls,
   with service tokens holding `announce:write` and `regions:write` and not `console:execute`.
5. **What stays console-only** is decided command by command in brief 43 and written down in `docs/admin-operations.md` and
   `docs/admin-api.md`, each with its reason (developer-only, interactive, or too little value for a route). Nothing is dropped
   silently: a command with no route is listed as one.

Not changed: tokens, revocation, the store, the login, the refusal rules, the audit rule (the administrator named by id, never the
command line's arguments) and the removal of the old interfaces (point 8).

## Amendment 2 (2026-11-16, the owner): no remote console at the end; access is by granted scopes

Amendment 1 said the console passthrough "stays, as an opt-in power tool". The owner has since decided otherwise: "When all this is said and
done there should be both no remote access to the console and no need for it." This amendment supersedes Amendment 1's point 2 (the passthrough
as an opt-in tool) and its use of `console:execute` as a scope that stays.

1. **The passthrough is removed at the end, not switched off.** The brief that completes the typed routes (handoff brief 43, its last stage)
   removes both console routes, the scopes `console:execute` and `console:read`, their grants, and the `[AdminApi] console_passthrough`
   setting. No operator task is left console-only: a command with no typed route is either given one or deleted (many came with the
   OpenSim code and may not be relevant to Halcyon). Until then the routes are served as built, and `console_passthrough` is a transition
   switch with the default `true` that exists only so the website toolkit's recipe keeps working while the typed routes arrive; it is
   never a long-lived option.
2. **Access follows granted scopes, not god level** (handoff brief 44, ADR 0036): an account holds the scopes it was granted, applied from
   role templates (a template is a list that is copied onto the account; changing a template changes no account). God level goes back to
   being an in-world power only. This supersedes "The login scope table" (the god level 250 and `admin_min_god_level` tiers, and the
   rule that `console:read` needs god level 250) once brief 44 is built; the scope names of point 7 grow with brief 43.
3. **A region is stopped and started inside its process** (brief 43, with brief 11's region definitions carrying an `enabled` flag), so the
   API needs no supervisor credentials and behaves the same under every orchestrator.

Not changed: tokens, the store, revocation, the throttle, the refusal rules and the audit rule.

## Review fixes to the console routes (2026-11-16, handoff brief 10 stage 4 review; confirmed by the owner 2026-11-18)

- **`console:execute` is equivalent to every scope**, as the console is the operator's terminal; it should rarely be granted
  ([docs/admin-api.md](../admin-api.md#what-the-console-can-see-and-do)). `console:read` needs god level 250 whatever
  `admin_min_god_level` says.
- **The API's output is redacted, the terminal's is not**: values of settings whose names say they are secrets, and capability
  paths, are replaced in the console's output event. `config set`, `config save` and `command-script` are refused to API callers
  (`403 forbidden_command`).

## Implementation note (2026-11-16, handoff brief 10 stage 6, documentation): Implemented

Stages 1 to 6 of brief 10 are done, and points 1 to 8 stand as written, as amended above. Stage 6 wrote the documentation and
changed no product code:

- [docs/admin-api.md](../admin-api.md): concepts, the scopes, the routes, the console, how to set up the token store (Valkey and
  Garnet, `noeviction`, persistence, passwords from the environment or a file, the Compose test grid's `valkey` service and what a
  real deployment changes, and why the `memory` store is for a single instance only), `curl` and PowerShell examples,
  troubleshooting and an operator's checklist.
- [docs/website-toolkit/admin-api.md](../website-toolkit/admin-api.md): the recipe for the website toolkit's grid manager, the
  replacement point 6 and the Consequences promised: its three actions as one `POST /v1/console/commands` each, to the region's own
  admin API address, with a service token holding only `console:execute`; its lifetime and rotation; revocation; the old-to-new
  call table; a VB.NET client.
- `README.md`, `AGENTS.md`, `docs/architecture.md`, `docs/scaling.md`, `docs/compatibility.md` (row 11) say the same.

Every setting name, route, scope, status code and default in those documents was checked against the code. What is **not** done
and is recorded where it belongs: the typed routes and the `[AdminApi] console_passthrough` setting that the amendment plans (brief 43;
until then the passthrough is always on, `console:execute` equals every scope, and the website's token must be re-issued with narrower
scopes when the typed routes exist); the real client address behind a proxy for the login throttle (brief 35 stage 2); the move
of the store's connection settings to `[SharedStore]` (brief 34); and the decisions the stage 5 note leaves to the owner
(`[Network] SSLCertFile`, a console group on the messaging server).

## Note (2026-11-16, handoff brief 44): who gets which scope is now ADR 0036

[ADR 0036](0036-admin-api-access-by-granted-scopes.md) replaces "The login scope table" of the stage 3 note above and the rule that `console:read` needs god level 250
(review of stage 4): an account holds the scopes it was granted (applied from role templates, which are copies, so editing a template changes no account), logging in is
the scope `auth:login`, the token no longer carries a god level, and `[AdminApi] admin_min_god_level` is gone. The rest of the stage 3 note stands: a service token carries its
creator's user id and only scopes its creator holds, every route declares its access, every refusal is one answer, and logins are throttled.

## Amendment 3 (2026-11-17, handoff brief 41): the `im` route group and the scopes `im:read` and `im:write`

Point 7's list of scopes gains `im:read` and `im:write`, and point 1's list of route groups gains `im`: the instant-message bridge (ADR messaging/0001) serves it on its own `[AdminApi]` listener, with `GET /v1/im/links`, `GET /v1/im/links/{avatarId}` (`im:read`) and
`DELETE /v1/im/links/{avatarId}` (`im:write`). Both scopes may be held by a service token and by an account, and the `administrator` role template (every scope an account may hold, as defined when it is applied, except the console's) includes them from the release that adds them,
which reaches an account only when the template is applied again; `observer` does not. The no-escalation rules are the existing ones and need no change: a scope is a name the caller must hold to hand it on. **No route creates a link**; a revoke keeps the row and leaves the phone
account on the XMPP server, and its answer says so. Nothing else in this record changes.

## Note (2026-11-17, handoff brief 34): the store is the grid's, in `[SharedStore]`

The RESP store this record introduced is now a component of the whole grid ([ADR 0034](0034-grid-shared-state-store.md)): its connection plumbing (the parse, the start-up probe of every command family, the eviction warning, the server's clock, the one exception for any client failure, and never logging a connection string) is the project `Halcyon.SharedStore`, which the token store sits on, and the inventory service keeps its capability registrations in the same server. The settings moved with it: `[AdminApi] resp_connection` and `resp_connection_file` are **removed** (a configuration that still sets either stops the API starting, with a message naming `[SharedStore] connection`) and the connection is `[SharedStore] connection` or `connection_file`, with a password accepted only from the environment or the file. `[AdminApi] token_store` has three values: `auto` (the default: follow `[SharedStore]`), `memory` (force it) and `resp` (require it). The token store's behaviour (documents, the not-valid-before marker, the throttle, fail closed, the server's clock) is unchanged and the contract suite passes on memory, Valkey and Garnet as before.

## Amendment 3 (2026-11-18, handoff brief 43 stage 5): the console routes are removed

Amendment 2 decided it; stage 5 of handoff brief 43 did it, after checking that no operator task was console-only ([ADR 0037](0037-typed-operations-in-the-admin-api.md), "Stage 5 as built"; [docs/admin-operations.md](../admin-operations.md)). **`POST /v1/console/commands` and `GET /v1/console/stream` are gone on every process, the scopes `console:execute` and `console:read` no longer exist, and `[AdminApi] console_passthrough` is ignored with one warning for one release.** This supersedes everything above that says the routes are served, that `console_passthrough` switches them, that `console:execute` is equivalent to every scope and should rarely be granted, that the console stream is the operator's terminal, and the "Review fixes to the console routes" (they fixed what is deleted); those paragraphs stay as the record of what was built and why it was removed. Points 1 to 8 stand otherwise.

- **Core upgrade 15** deletes the grants and the custom templates' rows of both scopes (core upgrade 7, which granted them once to every account of god level 250 or more, is frozen). A token or a template that still names one is read back without it, with one log line.
- The website toolkit's recipe is three typed calls with `announce:write`, `process:control` and `diagnostics:read`; its old token must be replaced ([docs/website-toolkit/admin-api.md](../website-toolkit/admin-api.md), [docs/upgrading.md](../upgrading.md#the-remote-console-is-removed-handoff-brief-43-stage-5)).
- The local console of each process is unchanged: it is the developer's tool at a terminal, and nothing remote reaches it.
