# The admin API

For grid operators and whoever writes a grid website or a script against Halcyon. The `/v1` HTTP/JSON API that replaced the
remote console, the XML-RPC remote admin and their JWTs, which are removed (decision: [ADR 0019](adr/0019-one-admin-api-opaque-tokens.md); the
assembly: [ADR 0031](adr/0031-admin-api-assembly.md)). Its settings are `[AdminApi]` in [configuration.md](configuration.md#adminapi),
which also says what the RESP server must be. This page grows with the API: setting up a store on each platform and the
examples come with a later stage of the work.

## Concepts

**A token** is 64 characters (base64url) that a client sends in every request as `Authorization: Bearer <token>`, and
**only** there: a request with a token in its URL, in the query string or in a path segment (`DELETE /v1/tokens/<the token>`
when the identifier was meant), is refused (`400`, `token_in_query`), and a valid token found in a URL is revoked, because URLs
end up in proxy and browser logs. At most four token-shaped values of one URL are looked up (and revoked if valid); the rest
are refused with it, so a URL stuffed with tokens costs the server four lookups, not hundreds. The log names a revoked token by
its identifier and the request's method, never its path. A token is shown once, in the answer that issues it; nothing keeps it
(the store keys a hash of it) and no answer, log line or listing ever shows it again. A token's **identifier** (32 hex
characters) is what listings show and what `DELETE /v1/tokens/{id}` takes; it is not a credential.

Two kinds of token come from this API:

- **A login** (`POST /v1/auth/login`): an avatar's name and password, checked as the viewer login checks them
  ([security.md](security.md)). It lapses after `session_idle_minutes` (60) unused, and in any case `session_absolute_hours` (12)
  after the login. Only accounts with at least `admin_min_god_level` (250) may log in.
- **A service token** (`POST /v1/tokens`), for automation such as a grid website: made by someone holding `tokens:admin`, with
  a label, chosen scopes and, if wanted, an absolute expiry; with none it lasts until revoked. It never lapses by idling.

**What a token holds** is fixed when it is issued: its user, its scopes, the god level and estate roles read at that moment.
It is never changed afterwards. When an account's permissions change (its god level, its estate manager roles, its password
reset by an operator) Halcyon **revokes every token of that account**, service tokens it made included, in every process at
once; the next login reads the new permissions. A website that blocks an account by writing the `users` table directly is not
seen by Halcyon: revoke that account's tokens as well (`POST /v1/tokens/revoke-all?user=`).

**If the token store is away when a permission changes**, the revocation is not lost. The change is already made, so the process
that made it records *when* (its own clock) in the core database (table `adminapi_pending_revocations`, core upgrade 4 in
[database.md](database.md); a process with no core database keeps it in memory only, and says so in the log), and writes the
marker as soon as the store answers: it retries every five seconds and once at start-up, so restarting that process in
between loses nothing. The marker is written with the time of the **change**, not the time of the retry, so a login made
after the change but before the retry stays valid, and an older time never lowers a marker already ahead. While the store is
down **no token can be validated at all** (validation reads the token from the store, and every request that needs one gets
`503`), so nothing is accepted with its old permissions in the meantime; the gap that remains is from the store coming back
until the retry lands (seconds), when a token issued before the change is still judged by its old permissions. It relies on
this process's clock agreeing with the store's: the store warns at start-up when they are more than a minute apart, and a
recorded time more than a minute ahead of the store's clock is replaced by the store's own time. The log says, loudly,
when this happens. Each hook call waits at most two seconds for the store; a store that is reachable but not answering is treated as away.

**Refusals say nothing.** Every refused token, whether malformed, unknown, revoked or expired, and a request without one, gets
the same `401` with `WWW-Authenticate: Bearer` and the same body. Every failed login, whether the name does not exist, the
password is wrong, the account is blocked or its god level is too low, gets the same `401 invalid_credentials`, no sooner than a
second after it was sent; **so does every other way a login can fail**: a body it cannot use (`400`), a throttled caller (`429`) and a token store that is down (`503`), each held to the same second (once, not added to the wait of a refused password). A token without the scope a route needs gets `403 forbidden`. While the token store cannot be reached
every request that needs a token is refused with `503 unavailable` (fail closed); viewers and regions are not affected.

**Logins are throttled**, and in a way that a stranger cannot use to lock an account out (avatar names are public).
Before the password is looked at, an address that has failed 10 times in 15 minutes to log in as one name, or 30 times
whatever the name, gets `429` with `Retry-After`, whatever the password: that stops guessing from one address and nobody
else. A successful login forgets that address's count for that name. Separately, the failures against a name **from
anywhere** only *slow* the answer to a failed login (nothing for the first five, then a quarter of a second more for each,
up to three seconds): a correct password is never refused or held back because of what other people did to the name. So an
attacker's failures lock the attacker's address out of that name and nobody else's; the owner, at another address, logs in
as usual. See [security.md](security.md#throttled-logins) for the design, the viewer login (which works the same way) and what
it does not stop: **guessing spread over many addresses is slowed by the delay and by the cost of checking an Argon2id
password, not stopped**, so an administrator's password must be long and not guessable.

A process also bounds how many logins it checks at once (`login_max_pending`, shared with the viewer login): past it a login gets
`503 unavailable` with `Retry-After: 1` at once, without counting as a failure ([security.md](security.md#bounding-logins-checked-at-once)).

The limits are `[Security]` settings (`throttle_admin_name_failures` 10, `throttle_admin_address_failures` 30,
`throttle_window_minutes` 15 and `throttle_slowing_max_seconds` 3; see [configuration.md](configuration.md)), read by the process
that serves the login. **If the API is behind a reverse proxy or a load balancer**, the address Halcyon sees is the proxy's,
for everyone, and it does not read forwarded headers (so a client cannot choose the address it is counted under): everyone
then shares one address and one (name, address) pair, so anyone who can reach the login can lock the administrator's
name out for the window. Until the real client address is read from a configured proxy (handoff brief 35 stage 2), put the
login behind a proxy that rate-limits per client and raise the two limits, or reach the login directly (from the
administrators' network). A service token is not affected by any of this.

## Things to know when changing what runs here

**Synchronous store calls.** Two places call the token store without being able to await: the permission-change hooks
(`PrincipalInvalidation.User`, which runs on whatever thread changed the permission: a region's packet thread for an estate
manager change, the user server's handler for a god-level change or a password reset) and the viewer login's throttle. Each call
waits at most **two seconds** (`BoundedWait`) and treats a store that has not answered as away (the hook records the revocation
and retries, above; the viewer login goes ahead unthrottled). They are not re-architected into awaited calls on purpose: the
code they sit in is synchronous. Also, with an admin API token store in the process, `UserProfileManager.UpdateUserProfile` reads
the account's stored god level before every update (one extra `SELECT` on each login, logoff and agent commit of a user server with
the API on), to tell a god-level change from any other; a process without the API pays nothing.

**For the routes that come next (handoff brief 11 and the console routes).**
- A **service token carries its creator's user id**, with god level 0 and no estate roles. A route that decides by `UserId` (own
  estate, "me") must also check the principal's **kind** (`context.Principal().Kind`), or the website's service token will act
  with the administrator's identity. Decide by scope first; use the user id only for what a login (kind `User`) is allowed to
  mean by it.
- **Audit lines name the administrator**, not the service: a service token's `UserId` is the person who made it. Log the token's
  identifier as well (`TokenId`, never the token) so a line can say which token acted.
- Estate **owner** changes are not hooked (`estate_settings.EstateOwner` is written when a region starts), which is harmless
  while estate roles grant no scope; a route that starts to grant by estate role must hook them first.
- `POST /v1/tokens/revoke-all?user=` writes a marker with no expiry for any id a `tokens:admin` holder names, so such a caller can
  make the store keep one small key per id; they can do worse than that already.

## Scopes

| Scope | Allows |
| --- | --- |
| `console:execute` | Running a console command (`POST /v1/console/commands`). **Arbitrary administration**: anything the console can do, destructive commands included; grant it rarely ([the console](#the-console)) |
| `console:read` | Reading the console's output (`GET /v1/console/stream`) |
| `regions:read`, `regions:write` | Region definitions (a later brief) |
| `users:read`, `users:write` | Accounts (a later brief) |
| `tokens:admin` | Every `/v1/tokens` route: making service tokens, listing and revoking tokens |
| `region:self` | A region process reading its own definition (ADR 0020). Never from a login, never in a service token made here |

Every route names the one scope it needs; a route that names none does not start (deny by default). Logging out and
`whoami` need only a valid token.

### What a login gets

Read top to bottom; the first row that applies wins. This is `Scopes.LoginTable` in
`InWorldz/Halcyon.AdminApi/Auth/Scopes.cs`, and a test holds the two to each other.

| Account | Scopes |
| --- | --- |
| God level below `admin_min_god_level` | none: the login is refused |
| God level 250 or more | `console:execute`, `console:read`, `regions:read`, `regions:write`, `users:read`, `users:write`, `tokens:admin` |
| God level from `admin_min_god_level` to 249 (only when the operator sets the minimum below 250) | `regions:read`, `users:read` |

**Estate roles add no scope.** Owning or managing an estate is a right over that estate, not over the grid, so the estates a
login owns or manages travel in its token (`estateRoles` in `whoami`) for a route that acts on one estate to check, and grant
nothing grid-wide.

### What a service token gets

The scopes asked for, each of which the creator must hold (`403 scope_not_held` otherwise; one scope too many refuses the
lot), from the first seven above (`region:self` is refused). A service token carries **its creator's user id**: revoking
everything of that administrator, or a change to their permissions, ends the service tokens they made too. A service token
holding `tokens:admin` can make service tokens with no more than its own scopes.

## Routes

The OpenAPI document of a process's routes is `GET /v1/openapi.json`; `GET /v1/capabilities` lists the route groups it serves.
Neither needs a token, nor does `GET /v1/health`.

| Route | Needs | What it does |
| --- | --- | --- |
| `POST /v1/auth/login` `{"name": "First Last", "password": "..."}` | nothing | Issues a login token: `{"token", "tokenType": "Bearer", "details": {...}}`. If the account's permissions changed while the token was being issued (an operator changed its god level at that moment), the token would be born revoked, so nothing is issued: `503` with `Retry-After: 1`, and logging in again reads the new permissions |
| `POST /v1/auth/logout` | a token | Revokes the token the request carries |
| `GET /v1/auth/whoami` | a token | What the token holds: `tokenId`, `kind`, `userId`, `userName`, `scopes`, `godLevel`, `estateRoles`, `issuedAt`, `expiresAt`, `idleTimeoutSeconds`, `label`, `origin` |
| `POST /v1/tokens` `{"label": "...", "scopes": [...], "expiresAt": "2027-01-01T00:00:00Z"}` | `tokens:admin` | Makes a service token (`201`, the token shown this once). `expiresAt` at least a minute and at most ten years ahead, or left out |
| `GET /v1/tokens[?user=<id>]` | `tokens:admin` | A user's live tokens (the caller's own by default), oldest first: labels, scopes, expiry, last use (to within a minute). For display: best effort |
| `DELETE /v1/tokens/{id}` | `tokens:admin` | Revokes one token by its identifier; `404` when no live token has it |
| `POST /v1/tokens/revoke-all?user=<id>` | `tokens:admin` | Revokes every token of that user issued until now, service tokens they made included; logins afterwards work |
| `POST /v1/console/commands` `{"command": "alert general Restart in 5 minutes"}` | `console:execute` | Runs one command line on this process's console: `{"status", "output": [lines], "truncated", "message"}` ([below](#the-console)). `409 console_busy` while another command from the API still runs |
| `GET /v1/console/stream` (header `Last-Event-ID` to resume) | `console:read` | This process's console output as server-sent events ([below](#the-console)) |

Which process serves what: the **user server** serves `auth`, `tokens` and `console` (the accounts are there); the **grid
server** and a **grid region** serve `tokens` and `console`; a **standalone simulator** serves `auth`, `tokens` and `console`.
With `token_store = "resp"` shared by all of them, a token from the user server's login works on every process. **The
`console` routes are each process's own**: they run on and read the console of the process that answers, so a client talks to
the region (or server) it means, at that process's `listen` address; no balancer may stand between them.

Every error is `{"error": "code", "message": "..."}`: `invalid_request` (`400`), `token_in_query` (`400`),
`unauthorized` (`401`), `invalid_credentials` (`401`), `forbidden` and `scope_not_held` (`403`), `not_found` (`404`),
`console_busy` (`409`), `too_many_requests` (`429`), `unavailable` (`503`).

## The console

These two routes replaced the remote console (`/StartSession/` and its polling) and the XML-RPC remote admin's
`Console.Command`, both removed with no compatibility shim (ADR 0019 point 8). They are the local console's commands, the same ones an operator types; `help all` lists them.

**A transition bridge, not the end state** ([ADR 0019](adr/0019-one-admin-api-opaque-tokens.md), amendment of 2026-11-16). The
console is a command line for a person at a terminal; an API should offer typed routes, each with its own scope, that do what the
commands do, so that nobody needs the console. These two routes exist because the old remote console and remote admin were
nothing but command runners, and the website toolkit's grid manager uses them for `alert general`, restart and quit. The plan
(handoff brief 43 audits every console command and assigns each a typed route and a scope) is:

- **The typed routes come first, family by family**, each calling the service or module method directly and never building a
  command line, so no command-line injection exists. As they land this page lists them, and the toolkit recipe moves to them.
- **The passthrough then stays as an opt-in power tool** behind `[AdminApi] console_passthrough`. **Until the typed routes cover the
  command set the setting defaults to `true`, as built** (it is not read yet: the routes are served whenever the API is on), so
  the toolkit recipe keeps working; the brief that completes the coverage makes it default to `false`, and says so in the
  release notes. With it off a process does not serve either route (`404`, not listed by `GET /v1/capabilities` or the OpenAPI
  document); the local console is not affected.
- **`console:execute` is arbitrary administration**: a token holding it can run anything the console can, destructive commands
  included, and none of the typed routes' scopes or confirmations apply to it. Grant it rarely, to a person and not to a website's
  service token once the typed routes serve that website. Commands that will have no typed route (developer-only, interactive, or
  too little value) are listed, with the reason, in `docs/admin-operations.md` when brief 43 writes it.

**Running a command** (`POST /v1/console/commands`). The line is run as the console runs a typed line (`RunCommand`: an
abbreviation that fits one command runs it), on a thread of its own, and the answer waits for it, up to 30 seconds. Commands
from the API run **one at a time** on a process: a second one waits up to five seconds for the first, then gets `409
console_busy` with `Retry-After: 1`. (A command typed at the terminal meanwhile is not held back, as it never was.) The answer:

- `status`: `completed` (the line named a command, which ran and returned); `unknown_command` (it named none, or an
  abbreviation that fits several; nothing ran); `needs_input` (the command asked a question, as `create user` without its
  arguments does: the API cannot answer one, so the prompt fails the command instead of waiting for, or taking, what the operator
  types; give every argument on the line, and `message` says what was asked); `failed` (the command threw: `message` names the
  exception's type, the process's log says where, and neither shows its text, which may quote the arguments); `running` (it had
  not returned after 30 seconds and carries on, or the process began stopping, as `quit` makes it: the answer still comes back).
  The console has no exit codes, so this is all it can tell: a command that reports a failure by writing a line reports
  `completed`, and its line says what went wrong.
- `output`: **the lines the command's own work wrote** to the console while it ran, log lines of that work included. They are
  told apart from everything else the process writes at the same time by a scope that follows the command's thread and the work it
  starts (`AsyncLocal`), so a log line of another thread, written meanwhile, does not end up in the answer. **Where the output is
  not complete:** a command that hands work to a thread it did not start (the scene's heartbeat, a timer, a queue that already
  exists), or that keeps working after the answer (`running`), writes those lines to the console only: they are in the stream,
  not in the answer. `quit` is like that: its answer, `running`, holds what it wrote before the process began to stop. At most 10,000 lines or a million characters; `truncated` says when
  there were more.
- `message`: a sentence for people.

The audit line names the administrator **by id**, the kind of token and its identifier, and the command **by its first word
only when that is a command's name** (`"alert"`); never the rest of the line, which can hold a password (`create user`) or a
name. A service token's id is its creator's, so the line names the person who made the token (see above).

**The stream** (`GET /v1/console/stream`) is [server-sent events](https://html.spec.whatwg.org/multipage/server-sent-events.html)
(`text/event-stream`), which a browser's `EventSource` reads (with the token in the `Authorization` header: `EventSource`
cannot set one, so use a fetch-based reader, or `curl -N`):

```
: console stream

id: 5e1f09a2-1041
data: {"line":1041,"text":"[SCENE]: Region Test Region A started"}

event: gap
data: {"missed":250}

: heartbeat
```

- It starts with the **scrollback**, the last 1,000 lines the process wrote (as the removed remote console kept), then each line as it
  is written. Each line's `id` is `<run>-<line>`: `run` tells this run of the process from an earlier one, `line` counts from 1.
- **Resume** with `Last-Event-ID: <id>` (an `EventSource` sends it by itself when it reconnects): the lines after that one. If
  some are no longer kept, or a reader fell more than 1,000 lines behind, an `event: gap` says how many were missed; after
  a restart of the process (an id of another run) it says `{"missed": null}` and the whole scrollback follows.
- A **heartbeat** comment every 15 seconds, and at each one **the token is checked again**: a token that was revoked (one by
  one, or all of a user's by the marker), has expired, or a token store that cannot be reached, **ends the stream** at the next
  heartbeat at the latest; reconnecting with that token gets the usual `401`. The check is a look, not a use (`ITokenStore.PeekAsync`): it
  judges as every request does but does not refresh the token's idle timeout, so an open stream does not keep a login from idling out.
- It ends when the client goes or the process stops. At most 16 streams are open on one process; past that, `503`.
- A line longer than 8,192 characters is cut (`[cut]`).

Every line the process writes to its console is in the stream, which is what an operator at the terminal sees: its log lines
and every command's output, typed or sent through the API.

### What the console can see and do

**`console:execute` is equivalent to every scope, and should rarely be granted.** A console command is whatever an operator at
the terminal can type, so a token that can run commands can read secrets (`config get` of a setting that came from the
environment, such as a database password or the token store's connection), reset any account's password, create accounts, run
command scripts, load and save region archives and stop the process. It could write itself a principal document with every scope
into the token store. Give it to the one service that needs to run commands (the website's grid manager) and to nobody else; the
other scopes are separate only in the routes they open, not in what a holder of `console:execute` can arrange.

**`console:read` needs god level 250, whatever `admin_min_god_level` says.** A login below 250 that an operator lets in gets
`regions:read` and `users:read`, never the console: the stream is the operator's terminal, which shows every command's output and
every log line, and is for administrators. A service token can carry `console:read` only when its creator holds it.

**What the API's output leaves out.** The console's output event (what the stream, its scrollback and a command's answer are made
of) differs from the terminal in two ways:

- The value of a setting whose name contains `password`, `secret`, `token`, `key`, `connection` or `credential` (any case) is
  shown as `[redacted]`, in the output of `config get` and in the echo of `config set`. The terminal shows the value.
- The capability paths that `show caps` prints are shown as `[redacted]`. (`show childseeds` prints no capability today.) The
  "Recreating caps" warning no longer names the old and new paths at all, in the log or anywhere else.

The rule that no secret is written to a log still stands: the redaction is a second barrier for what a command prints on purpose,
not a licence to log a secret.

**What the API refuses.** `config set`, `config save` and `command-script` (and any command that reads a file of command lines)
are for the terminal: sent through `POST /v1/console/commands` they are not run and the answer is `403` with `forbidden_command`.
A command that reads command lines from a file must be marked as such where it is registered
(`ICommands.RestrictToTerminal`), or the API would let its caller run any command through a file.

**A wedged console cannot lock out a restart.** The one-at-a-time rule does not apply to `quit`, `shutdown` and `restart` (the
command's first word, as the console resolves it, abbreviations included): they run at once even while another command from the
API still holds the console, so the website's grid manager can restart a process whose `load oar` never returns. They still need
`console:execute` and are audited like any other command.

**A command line holds no control characters.** A line with any C0 control (including a tab, a line break and escape), C1 control
or DEL is refused with `400`, and nothing runs: a command that echoes an argument (most "not found" notices do) would otherwise
write terminal escape sequences to the operator's terminal and the process's log files.

**Refused attempts are audited, rate limited.** A request to a route that takes a token and is answered `401` (no valid token),
`403` (a token without the scope, or a command only the terminal may run) or `409` (the console is busy) leaves one line in
the log: `Refused 403 on POST /v1/console/commands: user <id>, service token <token id>`; for a `401` the caller's address
instead (there is no identity). The line holds the route's template and never the path, a header, the body or a token. It is
logged once per status, route and caller in ten seconds, and the next line says how many were left out, so a flood of refusals
is not a flood of log lines. A failed login is not part of this: it has its own throttle and log line.
