# The admin API

For grid operators and whoever writes a grid website or a script against Halcyon. The `/v1` HTTP/JSON API. It is the only remote interface: there is no remote console, no XML-RPC remote admin and no JWTs (decision: [ADR 0019](adr/0019-one-admin-api-opaque-tokens.md); the
assembly: [ADR 0031](adr/0031-admin-api-assembly.md)). Its settings are `[AdminApi]` in [configuration.md](configuration.md#adminapi).

The command-line client for all of it is [halcyon-admin](admin-cli.md).

Where to start: [concepts](#concepts) for what a token is; [setting up the token store](#setting-up-the-token-store) (a grid needs
one); [examples](#examples) with `curl` and PowerShell; [troubleshooting](#troubleshooting); the
[operator's checklist](#operators-checklist); [a website through the API](#a-website-through-the-api) for what a website's developer reads first.

## Concepts

**A token** is 64 characters (base64url) that a client sends in every request as `Authorization: Bearer <token>`, and
**only** there: a request with a token in its URL, in the query string or in a path segment (`DELETE /v1/tokens/<the token>`
when the identifier was meant), is refused (`400`, `token_in_query`), and a valid token found in a URL is revoked, because URLs
end up in proxy and browser logs. At most four token-shaped values of one URL are looked up (and revoked if valid); the rest
are refused with it, so a URL stuffed with tokens costs the server four lookups, not hundreds. The log names a revoked token by
its identifier and the request's method, never its path. A token is shown once, in the answer that issues it; nothing keeps it
(the store keys a hash of it) and no answer, log line or listing ever shows it again. A token's **identifier** (32 hex
characters) is what listings show and what `DELETE /v1/tokens/{id}` takes; it is not a credential.

Three kinds of token come from this API (the third, for a region process, is [below](#region-definitions-through-the-api)):

- **A login** (`POST /v1/auth/login`): an avatar's name and password, checked as the viewer login checks them
  ([security.md](security.md)). It lapses after `session_idle_minutes` (60) unused, and in any case `session_absolute_hours` (12)
  after the login. Only an account that holds the scope `auth:login` may log in, and the token holds the scopes the account was
  granted ([what a login gets](#what-a-login-gets)); **god level plays no part**.
- **A service token** (`POST /v1/tokens`), for automation such as a grid website: made by someone holding `tokens:admin`, with
  a label, chosen scopes and, if wanted, an absolute expiry; with none it lasts until revoked. It never lapses by idling.

**What a token holds** is fixed when it is issued: its user, its scopes (for a login, the scopes the account was granted) and the
estate roles read at that moment. It is never changed afterwards. When an account **loses** access (a scope of it is removed, its
estate manager roles change, its password is reset by an operator) Halcyon **revokes every token of that account**, service tokens
it made included, in every process at once; the next login reads the new set. **Adding** a scope revokes nothing: the account logs
in again to use it. A website that blocks an account by writing the `users` table directly is not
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
password is wrong, the account is blocked or does not hold `auth:login`, gets the same `401 invalid_credentials`, no sooner than a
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

A process also bounds how many logins it checks at once (`login_max_pending`, shared with the viewer login): past it, or past the share of it that one client address may hold (`login_max_pending_per_address`, so that one address cannot fill the gate), a login gets
`503 unavailable` with `Retry-After: 1` at once, without counting as a failure ([security.md](security.md#bounding-logins-checked-at-once)).

The limits are `[Security]` settings (`throttle_admin_name_failures` 10, `throttle_admin_address_failures` 30,
`throttle_window_minutes` 15 and `throttle_slowing_max_seconds` 3; see [configuration.md](configuration.md)), read by the process
that serves the login. **If the API is behind a reverse proxy or a load balancer**, the address Halcyon sees is the proxy's,
for everyone, and it does not read forwarded headers (so a client cannot choose the address it is counted under): everyone
then shares one address and one (name, address) pair, so anyone who can reach the login can lock the administrator's
name out for the window. (`[UserServer] trusted_proxies` gives the **viewer** login and the user
server's trust-guarded calls the real client address; the admin API login served by the user server counts it too, through the same list.)
Put the login behind a proxy that rate-limits per client and raise the two limits, or reach the login directly (from the
administrators' network). A service token is not affected by any of this.

## A website through the API

A website beside a grid does its account jobs through this API and needs no database account ([ADR 0052](adr/0052-a-websites-account-jobs-through-the-admin-api.md)). The user server serves every route below, so the website's client points at the user server's admin API address (`GET /v1/capabilities` of a process lists the route groups it serves).

**A dedicated account and its token.** Give the website an account of its own that holds `auth:login`, `tokens:admin` and the scopes its jobs need, log in as it once and make a service token with those scopes ([what a service token gets](#what-a-service-token-gets)); the website keeps the token and never the password. A service token can hold only scopes its creator holds, so the account must hold every scope the token is to have. `users:authenticate` is given to that account on the server with `hc-database --access-grant users:authenticate --account "First Last"`, and it is the only holder ([scopes granted one by one](#scopes-granted-one-by-one)). Use a separate token, with `grid:read` alone, for a public page that shows the counts, so that a leak of it gives away nothing.

**What a website does with the password check** (each point is told in full in [the password check](#the-password-check), and the bounds in [security.md](security.md#the-password-check-of-a-website)):

- **Reach the API over TLS, or over loopback.** The body of the check carries a resident's password and code.
- **Send the connection's address.** The `address` is the address of the connection the website is serving, as its own trusted proxies give it, never a client header such as `X-Forwarded-For` taken as it stands; an IPv4 address with a leading zero in a part (`010.0.0.1`) is `400 invalid_request`.
- **The counters.** The check reads the viewer login's counters and never writes them, counts its own under the same limits, and has a ceiling of wrong passwords per account an hour from every address together (`[Security] throttle_password_check_account_failures`, default 30); over it the account is refused, a right password included. The viewer and the sign-in page are never refused because of the check.
- **Rate class `0` is off.** With `[AdminApi] rate_limit_authenticate_per_minute = 0` the check answers `409 password_check_off`, as it does with `[Security] throttle_viewer_logins` off.
- **The typed password is always a password.** The viewer's hashed form (`$1$` and an MD5) typed into a form is a wrong password; a password that begins with `$1$` works.
- **A code is spent.** A code, a recovery code too, is used up by the check that sees it, and a retry after a lost answer does not get it back (`Idempotency-Key` is not read). A `503` from the second factor comes only after a right password.
- **The website's account should not hold `diagnostics:read`**, because the log stream shows the login's lines, which name the address of a try that a throttle or the gate refuses.

| Job | Route | Scope |
| --- | --- | --- |
| Check a resident's name and password, for a sign-in or before a change | `POST /v1/users/credentials:check` ([the password check](#the-password-check)) | `users:authenticate` |
| Change an account's name, email, home, preferences or partner | `PUT /v1/users/{id}/name`, `/email`, `/home`, `/preferences`; `PUT` and `DELETE /v1/users/{id}/partner` ([changes to an account](#changes-to-an-account), [renaming](#renaming-an-account), [email, home and preferences](#email-home-and-preferences), [partners](#partners)) | `users:write` (`names:override` for a reserved name, `sessions:write` to log an account off before a rename) |
| Fill a form with what an account has | `GET /v1/users/{id}` | `users:read`, which also shows every account's email and last login |
| Show the grid's figures on a home page | `GET /v1/grid/counts` ([the grid's counts](#the-grids-counts)) | `grid:read` |

**The takeover rule.** Every route that changes an account asks the caller to hold every scope the account holds, and a partnership asks it of both accounts. A login holds `auth:login` and a service token never does, so a website's token changes players and **never an account that may log in to the API** (`403`, nothing changed, no scope named). The password check is the one route that answers about such an account, and it gives no access to it ([accounts through the API](#accounts-through-the-api)).

**During an upgrade.** A user server of the previous minor has none of these routes and answers `404`, or `405` where the same path exists for other verbs. A website treats those two as an older copy and does what it did before for that request, and does not remember the answer for long: copies behind one balancer differ until the last is upgraded. `users:authenticate` is granted only after every copy is on the new minor ([upgrading.md](upgrading.md#upgrading-from-100x-to-1010)).

**What a region shows after a change.** Nothing is pushed to a region; a region sees a change when it next reads. Preferences are seen at once, a new home or partner within five minutes, and a name lookup may show the old name until the region replaces its copy; each section above says what it means.

**If the website's token leaks.** Revoke every token of the website's account (`POST /v1/tokens/revoke-all?user=<its account id>`, `tokens:admin`), then take the password check away on the server with `hc-database --access-remove users:authenticate --account "First Last"`, which revokes the account's tokens as any removal does; the steps and the reason are in [security.md](security.md#the-password-check-of-a-website). A website that must go on working makes a new token afterwards, with the scope granted again only if the leak is dealt with.

## Things to know when changing what runs here

**Synchronous store calls.** Two places call the token store without being able to await: the permission-change hooks
(`PrincipalInvalidation.User`, which runs on whatever thread changed the permission: a region's packet thread for an estate
manager change, the user server's handler for a password reset) and the viewer login's throttle. Each call
waits at most **two seconds** (`BoundedWait`) and treats a store that has not answered as away (the hook records the revocation
and retries, above; the viewer login goes ahead unthrottled). They are not re-architected into awaited calls on purpose: the
code they sit in is synchronous. (`UserProfileManager.UpdateUserProfile` does not read the stored god level before an update: a
token's scopes do not depend on it, ADR 0036.)

**For the routes that decide by user id (the accounts, region definitions and typed operations).**
- A **service token carries its creator's user id**, with no estate roles. A route that decides by `UserId` (own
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
| `auth:login` | Logging in with a password (`POST /v1/auth/login`). Checked at login and **not carried in the token**, so `whoami` does not list it and no service token can hold it |
| `regions:read`, `regions:write` | Region definitions ([below](#region-definitions-through-the-api)): reading and searching (read); creating, changing (`enabled` too) and deleting (write). Neither reads nor writes a running region; `GET /v1/running-regions` (what a process runs now, [below](#typed-operations)) is a `regions:read` read |
| `users:read`, `users:write` | Accounts ([below](#accounts-through-the-api)): reading and searching (read); creating, setting a password, changing a name, email, home, preferences or partner ([changes to an account](#changes-to-an-account)), blocking, unblocking and deleting (write). A write on an account that holds scopes also needs those scopes ([the takeover rule](#accounts-through-the-api)) |
| `tokens:admin` | Every `/v1/tokens` route: making service tokens, listing and revoking tokens |
| `access:read`, `access:write` | The access routes ([below](#giving-and-taking-access-through-the-api)): who holds which scope and the role templates (read); creating and deleting templates, and granting, applying and removing scopes (write). A service token can hold them only if its creator does |
| `im:read`, `im:write` | The instant-message bridge's links ([below](#the-instant-message-bridges-links-through-the-api)): listing and reading (read); revoking one (write). Served by the bridge only. **No route creates a link**: a link is made by the resident, in-world |
| `announce:write` | A general alert to a running region's agents or to every region of a process, and an alert to one agent ([below](#typed-operations)). Served by a region process |
| `process:control` | Shutting down and restarting a process, and cancelling the countdown of either ([below](#typed-operations)). Served by every process that hosts the API (the restart by a region process only). **Stops the whole process** |
| `diagnostics:read` | What a process says about itself and its regions, never a secret ([below](#diagnostics)): `GET /v1/process` (its name, version, uptime, run id, its regions and what its exit codes mean), a running region's agents, owners, objects and the **names** of an agent's capabilities, and **the process's log** as server-sent events (`GET /v1/diagnostics/log`, every line cleaned of secrets first). A capability path is never returned. The `observer` template holds it |
| `diagnostics:write` | Setting the level of the process's console log (`PUT /v1/diagnostics/log-level`, [below](#diagnostics)): `DEBUG`, `INFO`, `WARN` or `ERROR` only. A write, so the `observer` template does not hold it. Served by every process that hosts the API |
| `jobs:read` | Reading a job and the stream of job events. Cancelling a job needs the scope that started it as well (the route decides: `jobs:read` alone gets `403`) |
| `regions:control` | The lifecycle of a **running** region ([below](#typed-operations)): backup now, take it offline or bring a defined one online in its process, the process's viewer logins on or off, and the lag-storm lever that stops or starts a region's scripts, collision events and physics ([below](#the-lag-storm-lever)). **Separate from `regions:write`** (a definition is a row; this takes a live region away), so a token that may edit definitions cannot also do this. Served by a region process |
| `sessions:write` | Kick an agent from a region, teleport an agent (a region process), and log an agent off the grid (the user server) |
| `moderation:write` | Blacklist entries (add, remove, clear), deleting the objects that match one, and `nuke` (every object of an owner in one region) ([below](#typed-operations)). Served by a region process. **Deletes content**: grant it rarely |
| `grid:write` | The grid's login level and message of the day, the default region and login lists (the user server), and whether regions may register (the grid server) ([below](#typed-operations)). The values are shared by every copy of the service |
| `content:read` | The listing of the process's content folder and a scan of an archive in it ([below](#content-archives-and-terrain)). Changes nothing, but reads every archive an administrator left in the folder (the `observer` template holds it). Served by a region process |
| `content:write` | Loading an archive or a heightmap from the content folder into a region (**replaces its objects, terrain and settings**), saving one into it, and editing a region's terrain ([below](#content-archives-and-terrain)). Served by a region process. **Replaces content**: grant it rarely |
| `estates:read`, `estates:write` | Estates ([below](#estates)): listing and showing them (read); putting a region in an estate and setting an estate's owner and managers (write). Served by the user server |
| `names:read`, `names:write`, `names:override` | Look-alike names ([below](#look-alike-names)): reading the reserved name patterns, the status counts, the report of names that exist and conflict, the keys that have no owner and the search for display names that look like a name (read); editing the patterns, recording the skeletons of the names that exist and freeing a key that has no owner (write); making an account or a region whose name matches a reserved pattern, by asking for it with `allowReservedName` (override, audited on its own). Served by the user server. **Not in the `observer` template**: the list of patterns is not public. **`names:read` shows account ids and names** (`/conflicts` lists the accounts that look alike with their ids, `/lookalikes` lists display names with the ids of their accounts, `/orphans` the ids of keys' owners) **without `users:read`, by design**: an operator who may read look-alikes sees the names that look alike; the scope model is not changed for it |
| `signup:read`, `signup:write` | The invitation codes of sign-up ([below](#sign-up-invitation-codes)): listing them by label and count, never a code (read; the `observer` template holds it); making a code, which **shows the code once in the answer** and is therefore a way into the grid, revoking one, clearing an ended one and the two bulk actions `retire` and `clear` (write). Served by the user server |
| `users:authenticate` | Checking a resident's password for a website, through the login's own limits ([ADR 0052](adr/0052-a-websites-account-jobs-through-the-admin-api.md)). **Granted one by one**: it is in no role template, `administrator` included, no template can hold it, and `last_holder` does not guard it. It makes the holder an oracle for every account's password, so a website's account is given it on purpose, by someone who holds it or on the server with `hc-database --access-grant users:authenticate` ([below](#scopes-granted-one-by-one)). Served by the user server |
| `grid:read` | The grid's public figures, `GET /v1/grid/counts` ([below](#the-grids-counts)): the agents online, the accounts and the viewer logins of a period. Nothing under it is secret. In `administrator`, not in `observer`. Served by the user server |
| `region:self` | A region process reading the definitions of its own port (`GET /v1/regions/by-port/{port}`, nothing else; ADR 0020). It is the scope of a **region token** made with `POST /v1/regions/{id}/tokens`; never from a login, never in a service token made through `POST /v1/tokens` |

Every route names the one scope it needs; a route that names none does not start (deny by default). Logging out and
`whoami` need only a valid token.

### What a login gets

**An account holds the scopes it was granted, and a login gets exactly those** (less `auth:login`, which is checked and not carried). Nothing is
allowed by default: an account that was granted nothing cannot log in, whatever its god level, which is an in-world power and plays no part here.
**Logging in is a scope of its own, `auth:login`**: an account that does not hold it is refused with the same `401 invalid_credentials` as a wrong
password, whatever else it holds, so access is ended by removing one scope and not all of them, and granting `auth:login` again restores exactly what
the account had. An account that holds `auth:login` and nothing else logs in to a token that can only `whoami` and log out, so **access can be
prepared before it is opened**: grant or apply the scopes, check them, then grant `auth:login`.

**A role is a template.** A role is a name and a list of scopes that is **applied** to an account: applying it grants the account each scope on the
list that it does not already hold, and that is all. The account then holds scopes, not the role. **Changing or deleting a role changes no account**
and revokes no token; adding a scope to a role reaches only the accounts it is applied to afterwards, or again. Applying again never removes a scope,
and there is no un-apply: removing access is removing scopes. Two templates are built into the code (they cannot be edited or deleted); this is
`Scopes.BuiltInTemplates` in `src/Halcyon.AdminApi/Auth/Scopes.cs`, and a test holds the two to each other:

| Template | Scopes |
| --- | --- |
| `administrator` | `auth:login`, `regions:read`, `regions:write`, `users:read`, `users:write`, `tokens:admin`, `access:read`, `access:write`, `im:read`, `im:write`, `announce:write`, `process:control`, `diagnostics:read`, `diagnostics:write`, `jobs:read`, `regions:control`, `sessions:write`, `moderation:write`, `grid:write`, `content:read`, `content:write`, `estates:read`, `estates:write`, `names:read`, `names:write`, `names:override`, `signup:read`, `signup:write`, `grid:read` |
| `observer` | `auth:login`, `regions:read`, `users:read`, `access:read`, `diagnostics:read`, `jobs:read`, `content:read`, `estates:read`, `signup:read` |

`administrator` is every scope an account may hold **as the code defines them at the moment it is applied**, less the scopes granted one by one (`users:authenticate`: [below](#scopes-granted-one-by-one)). **A scope added by a later release reaches nobody until someone applies the template again** (or grants
it): re-apply `administrator` after an upgrade that adds scopes; the release notes say so. (The remote console's two scopes, `console:execute` and `console:read`, are gone with the console: [there is no remote console](#there-is-no-remote-console).)

**Who gets access on the day this lands.** The upgrade (core upgrade 7) granted every scope that existed at that release, `auth:login` and, that once,
the two console scopes (core upgrade 15 deletes those two again), to every account whose god level is 250 or more, so an existing grid's administrators keep what they had (the
default `admin_min_god_level` was 250). An account in a lower band that an operator had let in gets nothing: apply `observer` to it. **A fresh
grid, a website-toolkit grid whose owner registered through the website, and a grid that lost every holder of a scope** give access from the server,
with the database credentials and not through the API or the console:

```sh
hc-database --access-apply administrator --account "Grid Admin" --host HOST --user USER --password PASSWORD
hc-database --access-show --account "Grid Admin" --host HOST --user USER --password PASSWORD     # what it holds
hc-database --access-grant grid:write --account "Grid Admin" ...                                  # one scope
hc-database --access-remove all --account "Former Admin" ...                                     # and revoke its tokens
hc-database --access-holders process:control ...                                               # who holds a scope
```

These commands are not subject to the API's no-escalation rule (the credentials already open everything), and they print what they did. A removal
records the revocation of the account's tokens in the database, and every running API process applies it within about ten seconds.

**Estate roles add no scope.** Owning or managing an estate is a right over that estate, not over the grid, so the estates a
login owns or manages travel in its token (`estateRoles` in `whoami`) for a route that acts on one estate to check, and grant
nothing grid-wide.

### Scopes granted one by one

A scope that can reveal or move what an administrator's ordinary work does not need is **granted one by one**: it is in no role template, and **no template can hold it** (a custom template that lists it is refused with `400 scope_granted_one_by_one`, when it is made or changed; one that lists it anyway, which only a direct write to the database can do, is applied without it, and the answer, the audit line and the output of `hc-database --access-apply` say it was skipped); it is given to an account on purpose, by someone who holds it (`PUT /v1/users/{id}/scopes/{scope}`) or on the server (`hc-database --access-grant`). That is `users:authenticate` (`POST /v1/users/credentials:check`, the password check, which makes its holder an oracle for every account's password). Two rules of the role templates and of `last_holder` change for such a scope, and for nothing else:

- **`administrator` is every scope an account may hold, less these.** Applying `administrator` never grants `users:authenticate`, and a test holds the template to that rule and this page's `administrator` row to the template. An administrator therefore cannot check passwords with their own login unless they were given the scope, and cannot manage an account that holds it (the takeover rule asks for every scope the account holds).
- **`last_holder` does not guard it.** The guard keeps the grid administrable, and no administration needs this scope, so a holder of the scope can take it from its last holder without first granting it to someone else. An administrator who does not hold it cannot remove it, block the account or set its password through the API, because the rules below ask the caller to hold what the account holds; on the server, `hc-database --access-remove users:authenticate --account "First Last"` takes it from any account, and the removal revokes the account's tokens as any removal does. Giving it again is `hc-database --access-grant`. What an operator does when a website's token leaks is in [security.md](security.md#the-password-check-of-a-website).

The recommended set-up is a dedicated account for the website that holds `auth:login`, `tokens:admin` and the scopes its token needs, and that makes the token; it is the only holder of `users:authenticate`. The password check is counted in a rate class of its own, `rate_limit_authenticate_per_minute` ([confirmation, idempotency, rate limits and audit](#confirmation-idempotency-rate-limits-audit)).

### Giving and taking access through the API

The access routes (ADR 0036) let an administrator who holds `access:write` do what `hc-database` does on the server, with the rules the server-side command
does not have:

- **No escalation: you give and take only what you hold.** Before anything is written, the route asks whether the caller holds every scope the request
  would grant or remove, and **refuses the whole request with `403 forbidden` (nothing changed, none of the scopes named in the answer)** when it does not.
  **Applying** a template needs every scope on its list that an account may hold, not only the ones the account lacks (a name no account may hold, such as a scope
  a later release dropped, is never granted: apply skips it, says so in `skipped` and applies the rest); **granting** and **removing** one scope need that scope;
  **removing all** of an account's scopes is refused whole if the account holds one you lack (a stored name an account may not hold grants nothing and is left alone).
  **Creating or replacing a template needs every scope of the old list and of the new one, and deleting one needs its list**, because a template decides what its next
  applier grants: a lower-privileged editor can neither steer a higher-privileged applier nor strip a template it could not use. The built-in templates cannot be changed.
  So `access:write` alone gives you nothing you do not already have: a caller cannot apply `administrator` to itself, or write a template with a scope it
  lacks and apply that. **A login holds `auth:login`** for this rule (its token cannot carry it, but only an account that held it could log in), **a service
  token does not**: a service token can neither grant `auth:login` nor apply a template that lists it (`observer` and `administrator` both do), and one can
  hold `access:read` or `access:write` only if its creator does.
- **A scope never loses its last holder, but for the scopes granted one by one.** A holder is an account that exists, is not blocked and **holds `auth:login`** (an account that cannot log in cannot use
  a scope). A removal that would leave a scope an account may hold with no such account is `409 last_holder` naming the scope, whoever asks (a scope [granted one by one](#scopes-granted-one-by-one) is not guarded); two removals at once
  cannot both pass. Removing `auth:login` from an account makes it stop counting for every other scope it holds, so that is checked too (and `409` names the scope
  that would be left unusable); a removal of several scopes is all or none. So the API can never make
  a scope ungrantable, and the last account that can log in cannot lose `auth:login` this way. `hc-database --access-*` can still fix anything.
- **Removing revokes, adding does not.** A removal that takes something away revokes the account's tokens (service tokens it made included) in every process
  at once (`"revoked": true`, `"revocation": "applied"`); the account logs in again and gets what it still holds. **The answer claims only what happened**: if the
  token store was away the revocation is recorded and applied within seconds (`"revoked": false`, `"revocation": "recorded"`, and until then the old tokens still work),
  if revoking failed it says `"failed"` and its note says to revoke by hand (`POST /v1/tokens/revoke-all`), and a process with no token store says `"no_store"`. A grant revokes nothing: the answer says so, and the account logs in
  again to use the new scope. Creating, replacing or deleting a template revokes nothing and changes no account, which is what "a role is a template" means.
- **The order of the checks.** Malformed input (`400`) is first on every route. Then, for `PUT` and `DELETE /v1/users/{id}/scopes/{scope}`, **escalation (`403`) is
  checked before the account's existence (`404`)**; for `scopes:apply` the template's existence (`404 template_not_found`) comes first (the check needs its list), then
  escalation (`403`), then the account (`404`); for **remove all** the account's existence (`404`) is checked **before** escalation, and for **deleting a template** the
  template's existence (`404`) is checked before escalation, because those checks are made against what the account or template holds. A caller without the scopes can
  therefore learn from remove-all whether an account exists, and from a template delete whether a template exists.
- **A scope is spelled exactly.** `Regions:Read` and `regions:read ` are `400 unknown_scope`, not the scope: the database would otherwise treat them as equal.
- **Every change is one audit line** in the log of the process that served it, in the form the server-side tool writes
  (`[ADMIN API]: user <id> token <tokenId> kind <user|service> op access.grant target <id> scope <scope> via <template|-> outcome granted`), and a refusal
  is a line too. A template's description is not logged, and an account's name never is. For a service token the user is the creator, and the token's
  identifier says which token acted.

To give an account access with the API (`observer` includes `auth:login`, so the account can log in the moment it is applied; to prepare access before opening
it, grant the scopes one by one, or apply a custom template that leaves it out, and grant `auth:login` last):

```sh
BASE=http://127.0.0.1:9701; ID=<the account's id>
curl -sS -X POST $BASE/v1/users/$ID/scopes:apply -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' --data '{"template": "observer"}'
curl -sS $BASE/v1/users/$ID/scopes -H "Authorization: Bearer $TOKEN"                        # check what it holds
curl -sS -X PUT $BASE/v1/users/$ID/scopes/jobs:read -H "Authorization: Bearer $TOKEN"   # one more, if you hold it
curl -sS -X DELETE $BASE/v1/users/$ID/scopes/auth:login -H "Authorization: Bearer $TOKEN"  # close access: its tokens are revoked, the prepared set stays
curl -sS "$BASE/v1/scopes/process:control/holders?limit=50" -H "Authorization: Bearer $TOKEN"   # who holds process:control
```

### Accounts through the API

The account routes ([routes](#routes)) are the Halcyon-side replacement for what a website writes into the `users` table by hand. Creating an account is the console's `create user`
(`UserProfileManager.AddUser`), so the starting inventory, the default outfit ([inventory/new-accounts.md](inventory/new-accounts.md)) and the Argon2id password come from the one implementation. What is different from the console, and why:

- **No god avatar's password.** `PUT .../password` on an account with an in-world god level is `403 forbidden` (the message says so) and writes nothing: a password change is the one write that gives the caller a working login to the account, and `users:write` must not become that for a god. Set it on the server (the console's `reset user password`) until a scope for it exists. Blocking, unblocking and deleting such an account are allowed (they take nothing over).
- **No god level, no scope.** An account is made with neither; god level is an in-world power and is no part of this API (ADR 0036), and access is `/v1/users/{id}/scopes`.
- **No takeover.** Setting the password of, blocking, unblocking or deleting an account lets the caller decide who can use it, so each needs `users:write` **and every scope the account
  holds** (one an account may hold), or the request is `403 forbidden` with nothing changed and no scope named. The check is made in the same transaction as the write, against the grants
  as they are stored, so a scope granted while it runs cannot slip in. It is the same rule as [giving access](#giving-and-taking-access-through-the-api): **a login holds `auth:login`, a service
  token does not**, so a service token with `users:write` (the website's) manages players, who hold no scope, and cannot touch an account that can log in to the API. An account that
  holds nothing is anyone's to manage with `users:write`. A caller that acts on itself needs its own scopes too (a token made before a later grant lacks that grant).
- **Tokens end.** A password change, a block and a delete revoke the account's tokens (service tokens it made included) through the same hook as removing a scope, and the answer says only what is
  true: `"revoked": true` with `"revocation": "applied"`, or `recorded` (the store was away: applied within seconds, the old tokens work until then), `failed` (revoke by hand) or `no_store`. The
  change itself is made either way. Blocking an account that is blocked already changes nothing and revokes again (a block a website wrote does not end tokens). Unblocking revokes nothing.
- **A block never leaves a scope with no holder, but for the scopes granted one by one.** A block or a delete that would leave a scope with no account that exists, is not blocked and holds `auth:login` is `409 last_holder`, naming the scope (a scope [granted one by one](#scopes-granted-one-by-one) is not guarded).
  This closes the gap ADR 0036 documented: the check is made inside the block's own transaction, which takes the same locks as a removal of a scope (the `auth:login` rows, then each scope's
  holders, in the same order), so a block and a removal, or two blocks, at once cannot both pass. Only the API's own writes are covered: a website that writes `users` directly, or
  `hc-database --access-remove`, can still leave a scope with no holder (the tool warns).
- **What a block writes.** An account whose Argon2id hash is its current credential (`passwordHash` still equals `passwordMarker`) is blocked with `passwordHash = 'NoPass'` (the placeholder in `passwordMarker` is kept, so unblocking copies it back and loses
  nothing); an old account with an empty salt and an email of 32 characters or fewer is blocked the website's way, `passwordSalt = email`, which is just as lossless; any other account (an old one, or one whose password a website replaced after the upgrade, which leaves stale Argon2id columns) can only
  be blocked with `NoPass`, which overwrites its only current hash and **clears the stale Argon2id columns**, so unblocking it is `409 password_required` until `PUT .../password` gives it one: a block never brings back a password that was replaced.
  **Residual risk:** an account that a website blocked itself with `NoPass` while stale Argon2id columns exist is still restored by an unblock to the password those columns hold. **A password set on a blocked account keeps it blocked**
  (it is stored for when it is unblocked), so setting a password is never a way to unblock; the console's `reset user password` still does both.
- **A soft delete** blocks the account for good (`NoPass`, no Argon2id hash, no salt), replaces the email with `deleted+<id>@deleted.invalid` (an address that cannot receive mail) and keeps every row and
  the name (so the name stays taken: `409 name_taken` on a new account). An operator can undo it on purpose, with a password and an unblock. (A profile save from a copy read before the delete does not write the old email back.)
- **Names and emails are checked only for new accounts and renames.** First and last names are 1 to 32 characters of letters, marks and digits of any script (and not look-alikes of another account's user name: [Look-alike names](#look-alike-names)); an email is optional, printable ASCII, one `@` and a dotted domain, at most
  250 characters; two accounts may share an email. Accounts that exist already (the website's, the console's) are never checked against these rules, and a rename that keeps a name or changes only its case is not checked either ([changes to an account](#changes-to-an-account)). A start region is in regions, 0 to 1048575
  (default 1000, as the console).
- **Nothing is echoed or logged.** A `400` names the field and what it must be, never the value. An audit line (`op user.create|user.password|user.block|user.unblock|user.delete target <id>
  outcome ...`, in the form of the access routes) names the caller and the account by id, never a name, an email or a password; a request holding a password prints as its type.
- **Hashing is bounded.** Creating an account and setting a password cost one Argon2id hash each and take a slot of the login gate (`[Security] login_max_pending`, shared with the viewer
  login): past it the request is `503` with `Retry-After: 1`. Creating an account holds its slot for the database and inventory work as well, not only the hash.
- **A password set now can become an admin login later (time-of-grant).** A `users:write` holder can set the password of an account that holds no scope; if someone later applies a template to that account
  (`observer`, `administrator`), the holder of `users:write` has a working admin login at that level. Grant access only to accounts whose credentials the grantor controls (an account the grantor made, or whose
  password only its owner knows), and prefer resetting the owner's password after a grant to an account that someone else could have touched.
- **`users:read` shows emails and last login.** Every account's email and `lastLogin` are in the list; the `observer` template includes `users:read`.
- **The profile this process has cached is dropped** after each password change, rename, block, unblock and delete (a region's five-minute copy, or a user server's `profile_cache_seconds`), and a profile save never writes back the email of a soft-deleted account.
- **A caller with `users:write` can learn which account names and ids exist** (`409 name_taken` on create, `404` against `403` on the write routes); `users:read` lists them all, emails included.
  Those are the scopes' purpose; grant them accordingly.
- **Differences from an account the website made.** The same 18 starting folders, types and versions, the same Argon2id-or-legacy password handling. The website also writes an `agents` row and a
  `userpreferences` row (receive IMs by email, **listed in the directory**); an API account gets neither (the simulator writes `agents` at the first login and reads the missing preferences as its
  in-world defaults: email yes, **directory listing no**).

### Changes to an account

The routes that change what an account is, rather than who may log in to it, are served by the user server in the `users` group and follow one set of rules ([ADR 0052](adr/0052-a-websites-account-jobs-through-the-admin-api.md) point 5), so that a website's jobs on an account behave alike. `PUT /v1/users/{id}/name`, `/email`, `/home` and `/preferences`, and `PUT` and `DELETE /v1/users/{id}/partner`, are made so, and so is every route added after them.

- **Scope and rate class.** `users:write`, counted in the `write` rate class. A request whose id or body is malformed counts nothing.
- **The order of the answers.** A malformed id or body is `400 invalid_request` (the message names the field and what it must be, never the value). Then, in the one locked read that `PUT /v1/users/{id}/password` takes, the account's existence (`404 user_not_found`) and [the takeover rule](#accounts-through-the-api) (`403 forbidden`, nothing changed, no scope named), then a soft-deleted account (`409 user_deleted`: undo the delete first, with a password and an unblock). The route's own checks come after those.
- **Who may be changed.** A blocked account may (a block is about logging in), and so may an account with an in-world god level: none of these writes gives the caller a way into the account.
- **After a change.** The profile this process holds is dropped. Another copy of the user server keeps its own for at most `[UserServer] profile_cache_seconds` (0 by default, at most 60). No token, browser session or viewer session is ended: no change here takes access away.
- **A database that cannot be reached** is `503 unavailable` with nothing changed.
- **A `PUT` sets a state.** Repeating it changes nothing more and answers `changed: false`; it needs no `Idempotency-Key`.
- **The audit line** is the form of the account routes (`op`, the account's id as `target`, the outcome): never a name, an address or any value. A route that changes two accounts names the second by its id as `subject`.

#### Renaming an account

A name is checked as a new name is ([Look-alike names](#look-alike-names), [unicode.md](unicode.md#look-alike-names)), except where the name does not change:

- **The same name** is `200 changed: false`, and a name that differs from the stored one only by case is stored as asked with no look-alike or reserved check (no existing name is ever affected).
- **A real rename** is `409 name_taken` when another account has the name by the column's collation (case, accents and width; the unique key on the two name columns settles a race, so of two renames to one name at once one succeeds and the other is `name_taken`), and `409 name_unavailable` when its skeleton is another account's or it matches a reserved pattern, with one message for both. `"allowReservedName": true` lets a reserved pattern through and needs `names:override`, which is judged first (`403` without it, whatever the name, and before the account is looked up); a look-alike of another account's name is never let through.
- **The skeleton keys.** The new name's keys are claimed for the account before the name is written, and a refusal or failure after the claim releases only the keys that request claimed. **The old name's keys stay with the account**: nobody else can take the old name or a look-alike of it, and the account may take it back. A name that looks like the account's own old name is no clash.
- **Logged in.** `409 user_online` when the account's `agents` row says it is online: a logged-in avatar carries the name it logged in with from region to region, so a rename then would split its name until its next login. A website logs the account off first (`POST /v1/users/{id}/logoff`, `sessions:write`), which also clears a row a crashed viewer left online.
- **What a region shows.** `display_names` is not changed: an account with no display name shows the new name, and one with a display name keeps it beside the new legacy name. The display-names capability reads the new name at once (a viewer keeps a name for `[DisplayNames] CacheSeconds`, 600 by default). **A region's name lookups** (a viewer's name request, a script's name of an id, a parcel's owner name) answer from the profile copy the region holds, **whatever its age, with no fixed bound**: the copy is replaced when the account's profile is read again after five minutes, when the avatar leaves, when the region's cache drops it or when the region restarts. A name an avatar logged in with is the one it carries until its next login.

#### Email, home and preferences

- **Email.** The body is the one member `email`: an address, or `null` to clear it. The address follows the rule of a new account's email (`POST /v1/users`): printable ASCII, one `@`, a dotted domain, at most 250 characters. The form of a deleted account's address (`deleted+<id>@deleted.invalid`, in any case, whatever id it holds) is `400`, so that no change makes an account look deleted. Two accounts may share one address. The answer is `200 {changed}` and does not repeat the address; neither does the audit line. **A block the website made by setting the salt to the email is kept**: the salt follows the new address when it fits the salt column (1 to 32 characters), and otherwise the account is blocked the way `POST /v1/users/{id}/block` blocks an account that cannot carry that marker (`NoPass`, with the Argon2id hash that is the current credential kept for the unblock, which then restores the old password). **A blocked account whose only password is a legacy hash cannot be changed to an address that does not fit the salt column (none, or over 32 characters): that is `409 password_would_be_lost`, nothing is changed, and the answer repeats no address.** `NoPass` would overwrite the legacy hash and the password would be gone. Unblock the account first (`POST /v1/users/{id}/unblock`), or set a new password, and then change the address. No region uses an email.
- **Home.** The region is asked of the grid server by id, as the login asks for a home region, **after** the `404`, `403` and `409` of the shared rules and outside the write's locks: `404 region_not_found` when the grid server knows no such region, `503 unavailable` when it does not answer, nothing changed either way. A grid server whose own database fails answers as if it knew no such region, so that failure is `404 region_not_found` too. The position is `x` and `y` from 0 to 256 and `z` from 0 to 10000 metres (an edge is inside); `lookAt` is three finite numbers that are not all zero, default `(1, 0, 0)`, stored as a unit vector. A member left out, a number that is not a number and a value outside its range are `400`. The numbers are kept to six significant digits, which is what the database's `float` columns read back, so the answer, `GET /v1/users/{id}` and a repeat agree. The columns written are the ones an in-world "set home" writes (`homeRegion`, `homeRegionID`, the position and the look-at, in one statement): **the later of the two writes wins**.
- **Preferences.** The body is `imToEmail`, `listedInDirectory` or both (`400` for neither, or for a value that is no boolean). A member left out keeps its stored value; an account with no stored preferences takes the in-world default for it (messages to email on, listing off). The row is read under lock, merged, and written by one upsert that names its columns, so a resident's in-world save is not undone for the member left out. A result equal to what the account already has, with no row stored, is `changed: false` and writes no row.
- **What a region keeps.** A region reads a resident's **home** from its copy of the profile: it sees a new home after the five minutes the copy is kept, or when the resident has left the region and the copy is replaced; while the resident stays in the region the copy may be kept longer. **Preferences** are asked of the user server at each use, so a change is seen at once. **An email** is used by no region. Another copy of the user server keeps its profile for at most `[UserServer] profile_cache_seconds`.

#### Partners

`PUT /v1/users/{id}/partner` with `{"partnerId": "<uuid>"}` records a partnership: it sets each account's partner to the other. **The website collects and keeps each resident's consent**: each says so to the website, signed in, in the website's own way, and the call is the website's statement that both agreed. The grid keeps the partnership and who recorded it (the audit line names the caller, its token and both accounts); it keeps no proof of either resident's consent, and the proof is the website's to keep.

- **One transaction, both rows or neither.** The `auth:login` rows are locked first, as every account write locks them, then **both `users` rows in id order**, whichever of the two the request names first, so that two partnerships made at once cannot cross or wait for each other in a cycle: of A with B and B with C at once, one is made and the other is `409 partner_taken`. A database that fails between the two writes takes both back.
- **The order of the answers** is the shared one, applied to both accounts. `400` when `partnerId` is the account itself, the zero id or no id. `404 user_not_found` when either account is missing, with one answer that does not say which. [The takeover rule](#accounts-through-the-api) on **both** accounts (`403`, nothing changed, no scope named), so a website's service token never partners a player with an account that may log in to the API, from either side. `409 user_deleted` when either is soft-deleted. `409 partner_taken` when either has a partner other than the other, which names neither account.
- **A repeat is not a conflict.** Two accounts already partners answer `200 changed: false` from either side. A pair written by hand with one row pointing at the other and the other's pointing at nobody is completed (`changed: true`). The answer is `200 {changed, partnerId}`, and the audit line is `op user.partner`, the account in the path as `target` and the other as `subject`.

`DELETE /v1/users/{id}/partner` ends a partnership **on the word of one of the two**, which is all ending one needs. It clears the account's partner and, when the partner's row points back, the partner's too, in one transaction with the same locks, and the takeover rule applies to every row it changes. A partner whose row points at someone else is left alone, and a partner that was deleted does not hold the account back: the account is freed to partner again. An account with no partner is `200 changed: false`. **A half pair, one row pointing at the other whose own row points at nobody, is cleared from the side that points**; from the side that points at nobody the call is `changed: false` and leaves the other half pointing back. The answer is `200 {changed, formerPartnerId}` (`null` for none) and the audit line is `op user.partner-end`, the former partner as `subject`. Nothing here ends a token or a session, and both routes are in the `write` rate class.

**What a region keeps.** A region reads the partner from its copy of the profile (partner rez, a parcel's partner access, the estate owner's partner, the profile window). A partner set or ended reaches those checks **within five minutes, or once the account leaves the region it is in**: while the account stays in the region the copy may be kept longer. Another copy of the user server keeps its profile for at most `[UserServer] profile_cache_seconds`. `GET /v1/users/{id}` shows `partnerId` from the database at once.

### Region definitions through the API

A **region definition** is a row of `region_definitions` (core upgrade 8, [database.md](database.md)): what a region process needs to start a region, the attributes of the region XML the website toolkit
serves (`sim_name`, `internal_ip_port`, ...). The routes ([routes](#routes), the `regions` group) create, read, search, update and delete definitions; `GET /v1/regions/by-port/{port}` is how a region
process reads its own. They are **definitions, not running regions**: a region process reads its definition when it starts, so changing or deleting a row changes nothing in a region that is already
running, and nothing here touches a region's content, the grid server's own record of it or an estate. (Taking a running region offline and bringing a defined one online is the `/v1/running-regions` routes,
a process's own, never a row.) Served where `auth` is: the user server alone (ADR 0040: a region serves no accounts). `scaling: shared-state` (rows in the core database, tokens in the shared store): any number of copies serve the same definitions.

- **The fields.** `name` (2 to 32 characters, counted as code points like the grid server's `regions.regionName`, which is `utf8mb4` since core upgrade 19: letters, digits, spaces and punctuation of any plane, an emoji or a character outside the Basic Multilingual Plane included; **no** control, line-separator, format (zero-width,
  bidirectional), private-use, unassigned or non-character code point, no white space at either end, and **not starting with `$`**, which the simulator's configuration reader would replace by the environment variable of
  that name), `locationX` and `locationY`
  (0 to 1048575), `internalAddress` (the address the UDP socket binds; default `0.0.0.0`), `internalPort` (UDP, 1 to 65535), `externalHost` (a name or address viewers and neighbours reach it at; letters, digits and `. - _ :`),
  `httpPort` (the process's `http_listener_port`; default `internalPort`: the one number most grids use for both), `ownerId` (**required**: the account that owns the region, never the nil UUID, `400 owner_required`, and an update cannot take it away; it is **not looked up**, so a region whose owner is not an account fails when its simulator
  starts, not here; a region with no owner would make the simulator look for, or make, an account called Test User with the password `test`), `primLimit` (**the region's prim COUNT limit**: 0 is the default, 45000; 0 to 1000000), `nonphysicalPrimMax` (**the old name of `primLimit`**, the same stored number, a count and not a size in spite of its name; kept for clients written against it and for the website toolkit, whose region XML carries it as `nonphysical_prim_max`. A response gives both, equal. **A request that sends both uses `primLimit`**, even when it is 0), `physicalPrimMax` (a **size**: the largest physical prim in metres on any axis, 0 meaning the process's `[Startup] PhysicalPrimMax`; there is no per-region non-physical size here, which is `[Startup] NonPhysicalPrimMax` or a region file's `max_prim_size`: [viewer-support.md](viewer-support.md#the-size-maximums-and-the-prim-count-limit)), `clampPrimSize`, `allowAlternatePorts`, `product` (0 to 4), `access` (0 or 1), `outsideIp` (empty, an IPv4 address or a DNS name of at most 64 characters, which the region resolves each time it registers with the grid server and which must give exactly one IPv4 address; an IPv6 address is `400`) and `enabled` (default true). `name`, `locationX`, `locationY`, `internalPort` and `externalHost`
  and `ownerId` are required to create; `id` may be given to create and never changes. **Without an `id` the definition gets a random one, which is a new, empty region: a region that already exists in a grid (the website
  toolkit's, or one this grid has run) must be given its existing id, or the region that starts has none of its stored objects, parcels or terrain** (they are filed under the id). The reverse is also true and is by design:
  **deleting a definition and creating one again with the same id re-attaches whatever is stored under that id**, nothing is deleted with the row. There is **no estate and no status**: estates are the region
  database's, and `enabled` is what a status would have been. Unknown fields are `400 bad_request`, `objectCapacity` (which limits nothing) among them. The region XML (`?format=regionxml`) is the toolkit's document byte for byte: it carries the count as `nonphysical_prim_max` and `object_capacity="0"` as the toolkit writes them, and no `prim_limit`; a simulator that reads it takes the count from `nonphysical_prim_max`.
- **Collisions are refused, `409`, and nothing is written.** The database's unique keys decide, so two requests at once cannot both pass: `name_taken` (the name; the collation ignores case and accents), `location_taken`
  (the pair `locationX`, `locationY`), `port_taken` (the pair `externalHost`, `internalPort`: two regions of one host cannot share a UDP port) and `region_exists` (the id). The same `httpPort` is **not** a collision: it
  names the *process*, so a second region of one process is a second row.
- **A process finds its definitions by its HTTP port.** `GET /v1/regions/by-port/{port}` answers `{ "port", "regions": [...] }`, every definition whose `httpPort` is that (`?host=` narrows to one external host, for a grid
  where two hosts use the same port number), **disabled ones included** (each says `enabled`); `404 region_not_found` when nothing is defined. With `?format=regionxml` it answers the website toolkit's document
  (`<Regions><Root><Config sim_UUID="..." .../></Root></Regions>`, `text/xml`, the attributes in the toolkit's order and formats) **for the enabled definitions only**, so a region that still uses the web loader
  (`region_info_source = "webserver"`) can point `regionload_webserver_url` at it and send the token in `regionload_webserver_header` ([below](#how-a-region-process-reads-its-definition)). The document never
  carries a master avatar's names or a password (with an owner the simulator asks for neither). **A stored definition that cannot be served as XML** (no owner, or a name the rules above refuse: a row written by SQL or by an
  older release) is **not served and not skipped**: the port's answer is `409 definition_invalid`, naming the definition's id and what is wrong and never its name, so a process is never started with a region missing; the
  JSON read of the same port still lists it, and `PUT /v1/regions/{id}` fixes it. The other ports are not affected.
- **`enabled` keeps a region offline across a restart.** A process starts only its enabled definitions (`PUT /v1/regions/{id}` `{"enabled": false}` is the whole of "stop this region until I say"; the offline
  route takes a running one down and this keeps it down). A process whose definitions are all disabled starts with no region.
- **`region:self` is one process.** `GET /v1/regions/by-port/{port}` takes `regions:read` (any port, any host) or `region:self`, which reads **only the definitions with the port and the external host its token was made for** (a
  definition of the same port number on another host is not its to read, however `?host=` asks: `403 forbidden`, before anything is read, naming nothing) and no other route. A later definition with the same host and port (a
  second region of the same process) is readable by it. A region token is made with `POST /v1/regions/{id}/tokens` (optional `{"expiresAt": ...}` or `{"expiresInDays": 1 to 3650}`, not both): it needs `tokens:admin` **and**
  that the caller holds `regions:read` (`403 scope_not_held`), since the token reads what `regions:read` already reads. It is a token of kind `region` that holds the single scope `region:self` and nothing else (the store refuses
  any other token that holds it, and a region token that holds anything else or has no port and host), made for the port and host of the definition **as it was when the token was made** (a definition moved to another port or host
  later leaves the token for the old ones: make a new one), shown once. **It does not expire unless asked to** (`expiresInDays` is the way, and the recommendation for a grid that rotates tokens). It is ended by
  `DELETE /v1/tokens/{id}`, by revoking everything of the administrator who made it (`POST /v1/tokens/revoke-all?user=`, or a change to that account's permissions, as for a service token), or by its expiry; **deleting the
  definition does not revoke it** (it stays a valid token that finds no definition for its port). Its own `GET /v1/auth/whoami` shows only its identifier, kind, scope, port and times, **not** the administrator who made it. A
  service token made through `POST /v1/tokens` still cannot hold `region:self`.
- **Names and values are never logged.** An audit line (`op region.create|region.update|region.delete|region.token target <id> ...`, the form of the account and access routes) names the caller and the definition
  by id, and never a name, an address, a limit or a token; a refusal is a line too.
- **What a `regions:write` holder can do.** Define a region at any location with any owner id and any limits: that is the scope's purpose. **It also chooses `externalHost` and `httpPort`, which the grid server, the
  neighbouring regions and viewers contact over HTTP**, so the holder can make them send requests to an address of its choosing (a server-side request forgery of the kind any operator-set URL has): grant `regions:write` as you
  would grant the right to point the grid at other hosts. Starting a region is a process's own decision, so a definition does nothing until a region process whose `http_listener_port` and token match it starts.

#### How a region process reads its definition

`[Startup] region_info_source = "adminapi"` in the region's configuration; the settings, in `[Startup]` (the token from the environment, never a file: `HALCYON__STARTUP__ADMINAPI_TOKEN`; this is a **recommendation, not
enforced**: a token in a settings file is read, and is as secret as the file):

```toml
[Startup]
region_info_source = "adminapi"
adminapi_url = "http://userserver:9701"     # the admin API that serves /v1/regions (the user server's); no credentials in it
# adminapi_token comes from HALCYON__STARTUP__ADMINAPI_TOKEN: the region:self token made for this region
# adminapi_host = "region-a.example.org"      # only when another host uses the same http_listener_port
# adminapi_attempts = 6                       # 1 to 20 requests before giving up

[Network]
http_listener_port = 9000                       # the key the definition is found by (its httpPort)
```

The loader asks `GET {adminapi_url}/v1/regions/by-port/{http_listener_port}` (a path in `adminapi_url`, a reverse proxy's prefix, is kept) and builds **one region for each enabled definition in the answer** (a process runs one; the start-up step refuses more than one).
**The process does not start with a wrong region**: a refused token (`401`), a token made for another port or host (`403`), a port nothing is defined for (`404`), a redirect (never followed: the token would go with it), a
definition this version cannot read, an answer for another port, an enabled definition with **no owner** or a name the rules refuse, a definition whose host is not the `adminapi_host` asked for, a region that `RegionInfo`
builds with anything but what the definition says, and definitions on more than one external host with no `adminapi_host` stop the start, with the reason in the log and the token never in it (a region's name is logged only
when the API would accept it). At most 1 MiB of an answer is read. An `http` address that is not this machine's gets one warning that the token crosses the network in the clear. **An API that is away is asked again** (a connection error, a timeout, `5xx`,
`429`): waits of 1, 2, 4, 8 and 15 seconds, up to `adminapi_attempts` requests, which also covers a grid whose user server is still starting. A disabled definition is skipped with an `Info` line. In a grid the API is the user
server's (the region and the user server share a RESP token store, so a token made on one works on the other).

```sh
# on the administrator's side: define the region, then make the token its process holds
curl -sS -X POST $BASE/v1/regions -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
     --data '{"name": "Welcome Island", "locationX": 1000, "locationY": 1000, "internalPort": 9000, "externalHost": "sim.example.org", "ownerId": "<an account id>"}'
curl -sS -X POST $BASE/v1/regions/<the id>/tokens -H "Authorization: Bearer $TOKEN"      # the token is in the answer, once
curl -sS "$BASE/v1/regions/by-port/9000?format=regionxml" -H "Authorization: Bearer $REGION_TOKEN"   # what the toolkit's loader would get
curl -sS -X PUT $BASE/v1/regions/<the id> -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' --data '{"enabled": false}'   # offline across restarts
```

### The instant-message bridge's links through the API

The bridge (`Halcyon.ImBridge`, [in-world-messaging.md](in-world-messaging.md)) keeps one row per avatar in `im_links`: a **pending** link (an invite was made and has not been used), an **active** one, or a **revoked** one. The `im` group lists and revokes them; it is
served by the bridge process, on the `[AdminApi]` listener the environment turns on for it. **The bridge must share the grid's token store** (`[SharedStore]` set, `token_store` at `auto`): with its default memory store a token made on the user server is unknown to it and every call answers `401`; it logs a warning at start-up when the API is enabled and the store is not set. A token made for it needs `im:read` and, to revoke, `im:write` (`POST /v1/tokens`, as for any service token).

- **No route creates a link.** A resident makes it in-world, by an IM to the service avatar; nothing here does that for them.
- **A revoke is honest about what it does.** The row becomes `revoked` and **stays**: the phone account's name is never reused, and the avatar cannot ask for a new link until an operator deletes that row (`DELETE FROM im_links WHERE avatarId = '...'` on the core database: a
  decision, not a route). Messages in both directions stop with the next one, because each message reads the link. **The phone account is left on the XMPP server** for the operator to remove (`ejabberdctl unregister <account> <domain>`; `account` in the answer is its local part), and the
  phone is not told. A link whose avatar is blocked is revoked by the bridge itself within its sweep interval, with the same state.
- **A malformed id is `400 invalid_request`, an unknown one `404 link_not_found`**, a database failure `503 unavailable` (the answer never carries the driver's text).
- **The audit line** is `[ADMIN API]: user <id> token <id> kind <kind> op im.revoke target <avatar id> scope - via - outcome <revoked | already revoked | refused: not found | failed: <exception type>>`: ids and one word, never a name, a phone account or a message.
- A list shows the `account` of each link, which is a random handle with no relation to the avatar's name; the avatar's name is not in any answer.

### What a service token gets

The scopes asked for (1 to 32), each of which the creator must hold (`403 scope_not_held` otherwise; one scope too many refuses the
lot), from the scopes above other than `auth:login` and `region:self` (those, or any name that is not a scope, are a `400 invalid_request`). A service token carries **its creator's user id**: revoking
everything of that administrator, or a change to their permissions, ends the service tokens they made too. A service token
holding `tokens:admin` can make service tokens with no more than its own scopes.

## Routes

The OpenAPI document of a process's routes is `GET /v1/openapi.json` (each route names its one scope as a `bearer` security requirement, and a destructive route says it needs `confirm`); `GET /v1/capabilities` lists the route groups it serves.
Neither needs a token, nor does `GET /v1/health`.

| Route | Needs | What it does |
| --- | --- | --- |
| `POST /v1/auth/login` `{"name": "First Last", "password": "...", "code": "..."}` | nothing | Issues a login token: `{"token", "tokenType": "Bearer", "details": {...}}`. **`code` is for an account with a second factor** ([getting-in.md](getting-in.md#two-factor-login), ADR 0051 decisions 12 and 14; the **user server**, only with `[TwoFactor] enabled`): a code from the authenticator app, or one of the ten recovery codes (spaces and dashes forgiven). It is checked **after the password and the `auth:login` scope have passed**, so a code is spent only on a login that would otherwise succeed, and nothing is said of a second factor to someone who does not know the password. Missing or wrong: `401` with the error code `second_factor_required` and no token. The limits are the viewer login's (five wrong codes per account and address in 15 minutes, ten per account in an hour, then a lock that doubles from 15 minutes to a day): a refused code is `429 too_many_requests` with `Retry-After`; a key that cannot be opened or a database that cannot answer is `503 unavailable` and says nothing of why. A remembered computer's `mfa_hash` is a viewer's and does not count here (the body is strict: it is a `400` as a member of its own). An account without a second factor ignores `code`. If the account's access changed while the token was being issued (an operator removed a scope at that moment), the token would be born revoked, so nothing is issued: `503` with `Retry-After: 1`, and logging in again reads the new permissions |
| `POST /v1/auth/logout` | a token | Revokes the token the request carries |
| `GET /v1/auth/whoami` | a token | What the token holds: `tokenId`, `kind`, `userId`, `userName`, `scopes`, `estateRoles`, `issuedAt`, `expiresAt`, `idleTimeoutSeconds`, `label`, `origin` |
| `POST /v1/tokens` `{"label": "...", "scopes": [...], "expiresAt": "2027-01-01T00:00:00Z"}` | `tokens:admin` | Makes a service token (`201`, the token shown this once). `expiresAt` at least a minute and at most ten years ahead, or left out |
| `GET /v1/tokens[?user=<id>]` | `tokens:admin` | A user's live tokens (the caller's own by default), oldest first: labels, scopes, expiry, last use (to within a minute). For display: best effort |
| `DELETE /v1/tokens/{id}` | `tokens:admin` | Revokes one token by its identifier; `404` when no live token has it |
| `POST /v1/tokens/revoke-all?user=<id>` | `tokens:admin` | Revokes every token of that user issued until now, service tokens they made included; logins afterwards work |
| `POST /v1/users` `{"firstName": "Jane", "lastName": "Doe", "password": "...", "email": "...", "startRegionX": 1000, "startRegionY": 1000}` | `users:write` | Creates an account with its starting inventory, as the console's `create user` does (`201`, the account as `GET` shows it, `Location`). Names are **Unicode** (1 to 32 characters each, NFC, letters, marks and digits of any script from the UTS 39 identifier profile; no whitespace, no colon, no dot in a first name; the apostrophe, hyphen, underscore and middle dot are allowed; [Look-alike names](#look-alike-names)), **`lastName` may be left out or empty, and then the last name is `Resident` (an absent last name means Resident): a single-name account, which viewers, display names and the LSL name functions show as the first name alone ("jane")**; a `lastName` that is `Resident` in other letters (`resident`, `RESIDENT`) is refused with `400`, and the answer names neither, the password 8 to 128 characters, `email`, `startRegionX` and `startRegionY` are optional. The account holds **no scope and no god level** (there is no field for either). `409 name_taken` when the name is in use (whatever its case, accents and width: the column's collation); **`409 name_unavailable` ("That name cannot be used.") when its skeleton is another account's user name's or it matches a reserved name pattern** (one answer for both: it names neither the rule, the pattern nor the account); `"allowReservedName": true` makes an account whose name matches a pattern (needs `names:override`, `403` without it whatever the name; audited on its own), never a look-alike. When the account is made but its starting inventory cannot be (the inventory store did not complete the write), the answer is still `201` and carries **`"inventory": "pending"`** (the field is absent otherwise): the account exists, its first login builds the inventory, and repeating the request is refused with `name_taken`, correctly |
| `GET /v1/users[?name=&email=&limit=50&offset=0]` | `users:read` | Accounts a page at a time (`limit` 1 to 200, `offset` 0 to 100000, `next` is the next offset or null), by name. `name` is one word (a first or last name beginning with it) or two (a first and a last name beginning with them); `email` is the exact address; with both, both must match. Each: `id`, `firstName`, `lastName`, `name`, `email`, `created`, `lastLogin`, `state` (`active` or `blocked`). Never a password or a hash |
| `GET /v1/users/password-stats` | `users:read` | How many accounts are in each state of the password migration (`show password-stats`): `{argon2id, legacyOnly, unsaltedLegacy, blocked, total}`. Five counts, nothing about any account. The user server. A read of the read rate class (`429` past it); the answer, which is one aggregate over the whole `users` table, is kept for 5 seconds per process (one caller at a time computes it, a failed read is not kept), so it may be up to 5 seconds old. `503` when they cannot be read |
| `GET /v1/users/{id}` | `users:read` | One account, with its `home` (`{regionId, position: {x, y, z}, lookAt: {x, y, z}}`; a zero region id and zero numbers where none is stored), its `partnerId` (or `null`) and its `preferences` (`{imToEmail, listedInDirectory}`, the in-world defaults, messages to email on and listing off, when none are stored). `GET /v1/users` has none of the three. `404 user_not_found` |
| `PUT /v1/users/{id}/password` `{"password": "..."}` | `users:write` | Sets the password (Argon2id), clears the account's web login key (the old web login page's) and revokes the account's tokens. A blocked account stays blocked. The caller must hold every scope the account holds (`403`), and the account must have no in-world god level (`403`, set on the server). Answers `changed`, `state`, `revoked`, `revocation` and `note`: nothing secret |
| `PUT /v1/users/{id}/name` `{"firstName": "Jane", "lastName": "Doe", "allowReservedName": false}` | `users:write` | Renames an account (the **user server**, [below](#changes-to-an-account)): `200 {changed, firstName, lastName, name}`. The names are read as `POST /v1/users` reads them (1 to 32 characters each, NFC, the identifier profile; `lastName` left out or empty is `Resident`; `Resident` in other letters is `400`). The same name is `changed: false`; a change of case alone is stored with no look-alike or reserved check. A real rename is checked as a new name is: `409 name_taken` (the column's collation), `409 name_unavailable` ("That name cannot be used.": another account's skeleton or a reserved pattern, one answer for both), `allowReservedName` needs `names:override` (`403` without it, whatever the name; audited as `user.rename.override-reserved-name`). The old name's skeleton keys stay with the account. `409 user_online` while the account is logged in, `409 user_deleted` for a soft-deleted account, `404 user_not_found`, `403` under [the takeover rule](#accounts-through-the-api). Ends no token. Counted in the write rate class; audited as `user.rename` |
| `PUT /v1/users/{id}/email` `{"email": "jane@example.org"}` | `users:write` | Sets an account's email, or clears it with `{"email": null}` (the **user server**, [below](#changes-to-an-account)): `200 {changed}`; the address is not repeated. The rule of a new account's email (printable ASCII, one `@`, a dotted domain, at most 250 characters) is `400` when broken, and so is the form of a deleted account's address (`deleted+<id>@deleted.invalid`) and an `email` left out or empty. Two accounts may share one address. An account the website blocked by its salt stays blocked, and a change that could not keep it blocked without losing its only (legacy) password is `409 password_would_be_lost`. `409 user_deleted`, `404 user_not_found`, `403` under [the takeover rule](#accounts-through-the-api). Ends no token. Counted in the write rate class; audited as `user.email` |
| `PUT /v1/users/{id}/home` `{"regionId": "<uuid>", "position": {"x": 128, "y": 128, "z": 25}, "lookAt": {"x": 1, "y": 0, "z": 0}}` | `users:write` | Sets an account's home (the **user server**, [below](#changes-to-an-account)): `200 {changed, regionId, position, lookAt}`, the home as stored. The region is asked of the grid server by id, as the login asks for a home region: `404 region_not_found` for one it does not know, `503` while it does not answer. `x` and `y` from 0 to 256, `z` from 0 to 10000; `lookAt` is optional (default 1, 0, 0), finite and not all zero, stored normalised; the numbers are kept to six significant digits. The columns an in-world set home writes are written together; the later of the two wins. `409 user_deleted`, `404 user_not_found`, `403` under [the takeover rule](#accounts-through-the-api). Ends no token. Counted in the write rate class; audited as `user.home` |
| `PUT /v1/users/{id}/preferences` `{"imToEmail": true, "listedInDirectory": false}` | `users:write` | Sets an account's preferences (the **user server**, [below](#changes-to-an-account)): at least one of the two, `400` otherwise; one left out keeps its stored value, or the in-world default (messages to email on, listing off) when the account has no stored preferences. `200 {changed, imToEmail, listedInDirectory}`, both as they are now. `409 user_deleted`, `404 user_not_found`, `403` under [the takeover rule](#accounts-through-the-api). Ends no token. Counted in the write rate class; audited as `user.preferences` |
| `PUT /v1/users/{id}/partner` `{"partnerId": "<uuid>"}` | `users:write` | Records a partnership: the website's statement that both residents agreed (the **user server**, [below](#partners)); sets each account's partner to the other in one transaction, both rows or neither, taking the rows in id order. `200 {changed, partnerId}`; two accounts already partners are `changed: false`, and a pair with one row written is completed. `400` for the account itself or an id that is none, `404 user_not_found` when either account is missing (one answer), `403` under [the takeover rule](#accounts-through-the-api) on either account, `409 user_deleted` when either is deleted, `409 partner_taken` when either has another partner (naming neither). Ends no token. A region sees the partner within five minutes, or once the account leaves the region. Counted in the write rate class; audited as `user.partner` with the second account as `subject` |
| `DELETE /v1/users/{id}/partner` | `users:write` | Ends a partnership on the word of one of the two (the **user server**, [below](#partners)): clears the account's partner and, when the partner's row points back, the partner's too, in one transaction. `200 {changed, formerPartnerId}`; no partner is `changed: false`. `404 user_not_found`, `409 user_deleted` for a soft-deleted account, `403` under [the takeover rule](#accounts-through-the-api) on every row it changes. Ends no token. Counted in the write rate class; audited as `user.partner-end` with the former partner as `subject` |
| `POST /v1/users/{id}/block` | `users:write` | Blocks the account (it cannot log in, to the viewer or the API) and revokes its tokens. `403` as above; `409 last_holder` when the account is the only one that can log in and holds some scope. Safe to repeat (`changed: false`; the tokens are revoked again) |
| `POST /v1/users/{id}/unblock` | `users:write` | Unblocks the account. `403` as above. `409 password_required` when the block cannot be undone because no Argon2id hash is stored (set a password first) |
| `DELETE /v1/users/{id}` | `users:write` | Soft delete: blocked for good, password and email replaced, tokens revoked, every row and the name kept. `403` and `409 last_holder` as for a block |
| `POST /v1/regions` `{"name": "Welcome Island", "locationX": 1000, "locationY": 1000, "internalPort": 9000, "externalHost": "sim.example.org", "ownerId": "<an account id>"}` | `regions:write` | Creates a region definition ([below](#region-definitions-through-the-api); `201`, the definition, `Location`). Optional: `id`, `internalAddress`, `httpPort` (default `internalPort`), the prim limits, `product`, `access`, `outsideIp`, `allowAlternatePorts`, `enabled`, `allowReservedName` (needs `names:override`); **`ownerId` is required** (`400 owner_required`). `409` with `name_taken`, `name_unavailable` (the name looks like another region's or matches a reserved pattern; one fixed message), `location_taken`, `port_taken` or `region_exists` |
| `GET /v1/regions[?name=&limit=50&offset=0]` | `regions:read` | Definitions a page at a time (`limit` 1 to 200, `offset` 0 to 100000, `next` is the next offset or null) by name; `name` is the beginning of a name. Answer `{regions, offset, limit, next}` |
| `GET /v1/regions/by-port/{port}[?host=&format=regionxml]` | `regions:read` or `region:self` | The definitions of the process whose HTTP listener is on the port, disabled ones included (`{port, regions}`); with `format=regionxml` the enabled ones as the website toolkit's region XML (`409 definition_invalid` when a stored one cannot be served). A `region:self` token reads only the definitions of its own port **and host** (`403`). `404 region_not_found` when none |
| `GET /v1/regions/{id}` | `regions:read` | One definition. `404 region_not_found` |
| `PUT /v1/regions/{id}` `{"enabled": false}` | `regions:write` | Changes the fields given and no others (the id never changes); `enabled: false` keeps the region offline across a restart. A running region keeps what it loaded. The name is checked (look-alike, reserved pattern) only when it **changes**: sending the stored name back, or the same name differing only by case (simple, invariant case folding on the NFC forms: "Straße" to "STRASSE" is a different name and is checked), is not a choosing and never refused (the stored name becomes the casing sent), so a definition that already has a look-alike name can still be updated. `404`, and `409` as for create |
| `DELETE /v1/regions/{id}` | `regions:write` | Deletes the definition, the row only (`{id, deleted, note}`). `404 region_not_found` |
| `POST /v1/regions/{id}/tokens` `{"expiresInDays": 90}` or `{"expiresAt": "2027-01-01T00:00:00Z"}` (optional) | `tokens:admin` | Makes the `region:self` token of the definition's process (`201`, shown once; kind `region`, for the definition's `httpPort` and `externalHost`; no expiry unless asked). The caller must also hold `regions:read` (`403 scope_not_held`). `expiresAt` as for a service token, or `expiresInDays` 1 to 3650 |
| `GET /v1/role-templates[?limit=50&offset=0]` | `access:read` | Templates a page at a time (`limit` 1 to 200; `next` is the next offset, or null): the built-ins first, then the custom ones by name. Each: `name`, `description`, `scopes`, `builtIn` (a built-in's scopes as the code has them now) |
| `GET /v1/role-templates/{name}` | `access:read` | One template. `404 template_not_found`, `400 invalid_template_name` |
| `PUT /v1/role-templates/{name}` `{"description": "...", "scopes": [...]}` | `access:write` | Creates (`201`) or replaces (`200`) a custom template: 2 to 32 lower-case letters, digits and dashes, not a built-in's; each scope one an account may hold, spelled exactly (`400 unknown_scope`), and none granted one by one (`400 scope_granted_one_by_one`: no template can hold `users:authenticate`). Changes no account and revokes nothing, but **the caller must hold every scope of the old list (if there was one) and of the new list** (`403`): the template decides what the next applier grants. At most 100 custom templates (`409 too_many_templates`) |
| `DELETE /v1/role-templates/{name}` | `access:write` | Deletes a custom template (a built-in's name is `400 invalid_template_name`); the caller must hold every scope on its list (`403`). Changes no account |
| `GET /v1/users/{id}/terms` | `users:read` | The terms an account accepted ([getting-in.md](getting-in.md#terms)): `{version, acceptedCurrent, accepted: [{version, accepted, via}]}`, newest first: `version` is the one in force (`null` when none is set), `via` is `sign-up`, `login` or `account-page`. Nothing else of the account. `404 user_not_found`, `400` for an id that is not a UUID. An account the website toolkit made has no row and reads as not accepted |
| `GET /v1/users/{id}/two-factor` | `users:read` | Whether an account has two-factor login (the **user server**, only with `[TwoFactor] enabled`; [getting-in.md](getting-in.md#two-factor-login), ADR 0051 decision 12): `{state, confirmed, recoveryCodesLeft, rememberedComputers, lockedUntil}`. `state` is `off`, `pending` (a key was begun and not yet proved with a code: nothing is asked at login) or `on`; `confirmed` and `lockedUntil` are times or `null`. **Never a key, a recovery code, a hash or a code.** `404 user_not_found`, `400` for an id that is not a UUID, `503` when the database cannot be read (nothing of why). A read changes nothing, so nothing is audited |
| `DELETE /v1/users/{id}/two-factor` | `users:write` | Removes an account's two-factor login for a resident who lost the authenticator and every recovery code: the key, the recovery codes and the remembered computers, then ends the account's browser sessions and its admin API tokens and logs its viewer session off (best effort): `{removed, sessionsEnded, revocation, note}` (`revocation` is `applied`, `recorded`, `no_store`, `failed`, or `not_needed` when `removed` is `false`; `note` says to **set a new password first, then reset** when the password may be known to someone else, and is present when `removed` is `true`). **The caller must hold every scope the account holds**, as setting its password does (`403 forbidden`, nothing changed, and none of the scopes named in the answer); an account that holds none is any `users:write` token's to reset. Idempotent: an account with none answers `removed: false` and ends nothing. `404 user_not_found`; `503` when the database cannot be reached, with nothing ended. The audit line is `user.two-factor-reset` and carries the account's id as `subject` and nothing of a key |
| `POST /v1/users/two-factor/reset-all` | `users:write` | Removes the second factor of **every** account that has a confirmed one (the **user server**, only with `[TwoFactor] enabled`), for the operator who is switching two-factor login off: a user server with the switch off and any confirmed second factor does not start ([getting-in.md](getting-in.md#two-factor-login)), so the way out is to switch it on, reset them, and switch it off. Each account is reset as `DELETE /v1/users/{id}/two-factor` resets one (the key, the recovery codes and the remembered computers go; its browser sessions and admin API tokens end), **and the same rule applies to each**: the caller must hold every scope the account holds, and an account the caller cannot reset is **skipped and counted, never silently**. A begun key (not yet proved with a code) is left alone, since it asks nothing at login. The body is empty and there is no `--confirm` on the server (the command asks). Answers `{reset, skipped, failed, sessionsEnded, note}` (`note`: set a new password first for an account whose password may be known to someone else; each reset account's viewer session is logged off, best effort), never which account; an account whose reset failed (the database did not answer for it) is counted in `failed`, its second factor stays, and the others go on; `503` when the list cannot be read, with nothing changed. The audit line is `user.two-factor-reset-all` and names no account; the log says only the counts |
| `POST /v1/users/{id}/password-reset-code` | `users:write` | Makes a **password reset code** for a resident who cannot log in and answers it **once**: `{code, expires}` (the **user server**, only with `[PasswordReset] channels` set; [getting-in.md](getting-in.md#password-reset), ADR 0051 decisions 9 and 14, core upgrade 27). The code is 20 characters of Crockford's base 32 in four groups of five, kept only as its SHA-256 (no read, list, log line or audit line holds it) and **not stored by the idempotency cache**: a repeated request makes another code. One per account: a second call **replaces** the first, which then no longer works. It ends after `[PasswordReset] code_hours` (a day by default), when the account is blocked or deleted, and, when it is used, if you could no longer take the account over by then (you lost `users:write`, or the account gained a scope you lack). The resident gives it with a new password to the grid pages' reset page; the operator never sees the new password. **The same guards as setting a password**: the caller must hold every scope the account holds (`403 forbidden`, nothing stored, none of the scopes named), and an account with an in-world god level is refused (`403`). `404 user_not_found`; **`409 password_reset_off`** when no `[PasswordReset]` channel is configured (nothing stored); `503` when the database cannot be reached. The audit line is `user.password-reset-code`, with the account's id as `subject` and nothing of the code |
| `DELETE /v1/users/{id}/password-reset-code` | `users:write` | Removes the account's password reset code, so that a code the operator gave out can no longer be used: `{removed: bool}` (`false`: the account had none). The same guards and answers as making one, except that it works whether or not a `[PasswordReset]` channel is configured (it only removes). The audit line is `user.password-reset-code-cancel` |
| `DELETE /v1/users/{id}/remembered-computers` | `users:write` | Forgets every computer the account asked the grid to remember, so that its next login from each asks for a code again: `{forgotten: n}`. The second factor, the recovery codes and the sessions are untouched. The same guards as the reset (every scope the account holds; `404`, `503`). The audit line is `user.remembered-computers-forget` |
| `GET /v1/users/{id}/scopes` | `access:read` | The account's scopes, each with `granted`, `grantedBy` and `via` (the template it came from, for people: nothing decides by it). `404 user_not_found` |
| `POST /v1/users/{id}/scopes:apply` `{"template": "observer"}` | `access:write` | Applies a template: answers `granted`, `alreadyHeld` and `skipped` (names no account may hold, which are never granted). Refused whole (`403`) when the caller lacks any scope of the template's list that an account may hold. Safe to repeat |
| `PUT /v1/users/{id}/scopes/{scope}` | `access:write` | Grants one scope the caller holds; idempotent (`changed` says whether it was new). Revokes nothing |
| `DELETE /v1/users/{id}/scopes/{scope}` | `access:write` | Removes one scope the caller holds (or the name of a removed console scope, `console:execute` or `console:read`, which clears a stray grant row an old binary wrote and needs no scope of the caller's) and revokes the account's tokens (`revoked`, and `revocation`: `applied`, `recorded`, `failed`, `no_store` or `not_needed`, [below](#giving-and-taking-access-through-the-api)). `409 last_holder` when no other account that can log in would hold it |
| `DELETE /v1/users/{id}/scopes` | `access:write` | Removes every scope of the account and revokes its tokens; refused whole (`403`) when the account holds a scope the caller lacks, `409 last_holder` when that would leave a scope with no holder |
| `GET /v1/scopes/{scope}/holders[?limit=50&offset=0]` | `access:read` | Who holds a scope, by account id, a page at a time (`limit` 1 to 200; `next` is the next offset, or null). `counts` is false for an account that is blocked, missing or **cannot log in** (does not hold `auth:login`) |
| `GET /v1/im/links[?state=&limit=50&offset=0]` | `im:read` | The links between avatars and phone accounts, a page at a time in avatar-id order (`limit` 1 to 200, `offset` 0 to 100000, `next` is the next offset or null); `state` is `pending`, `active` or `revoked`. Each link: `avatarId`, `account` (the phone account's local part, for removing it on the XMPP server), `state`, `createdAt`, `activatedAt`, `lastUsedAt`, `inviteExpiresAt` (a pending link's) |
| `GET /v1/im/links/{avatarId}` | `im:read` | One link. `400 invalid_request` for an id that is not a UUID, `404 link_not_found` |
| `DELETE /v1/im/links/{avatarId}` | `im:write` | Revokes the link: `{avatarId, state: "revoked", changed, note}`; `changed` is false when it was already revoked. The row stays; the phone account is left on the XMPP server and the phone is not told (`note` says so). `404 link_not_found` |
| `GET /v1/process` | `diagnostics:read` | The process: `name` (what `confirm` must be for a shutdown or restart), `version`, `startedAt`, `uptimeSeconds`, `runId`, `regions` (`id`, `name`; a region process's), `exitCodes` (`restart` 63, only where the process has a restart, `shutdown` 64, `signal` 0) ([below](#typed-operations)) |
| `GET /v1/diagnostics/log` (header `Last-Event-ID` to resume) | `diagnostics:read` | This process's **log** as server-sent events, the process's own log, which is all the removed console stream was legitimately for ([below](#diagnostics)): `id: <run>-<line>`, `data: {"line", "time", "level", "text"}`, the scrollback (the last 1000 lines) first, `event: gap` where lines were missed, a heartbeat comment every 15 seconds at which the token is checked again. **Never a command's output**; every line is cleaned of what looks like a secret first. At most 16 streams per process and 3 per administrator. Served by the simulator, the user server and the grid server |
| `PUT /v1/diagnostics/log-level` `{"level": "INFO"}` | `diagnostics:write` | Sets the level of the console appender (the terminal's and the stream's; not the log file's) to `DEBUG`, `INFO`, `WARN` or `ERROR`: `{"level", "previous"}`. `ALL`, `FATAL` and `OFF` are not set by this route (`400`): one request cannot flood the console or silence it. A write: rate-limited and audited |
| `POST /v1/process/shutdown` `{"confirm": "<name>", "delaySeconds": 0, "message": "...", "runId": "..."}` | `process:control` | Stops the process **with every region in it**, exit code 64: `200 {"exitCode", "runId"}` once it has begun to stop, or `202` with a job while `delaySeconds` of countdown alerts run. Destructive (`confirm`), takes `runId` and an `Idempotency-Key` ([below](#typed-operations)). Under Compose or Kubernetes the supervisor restarts the process on this exit too |
| `POST /v1/process/restart` (the same body) | `process:control` | The same with exit code 63, **the whole process and every region in it: there is no per-region restart here**. A region process only |
| `DELETE /v1/process/shutdown` | `process:control` | Cancels the countdown of a shutdown that has not fired (agents are told it was aborted); `404 job_not_found` when none is counting, and **`409 job_committed`** once the countdown is over and the process is stopping (it is never reported cancelled while the process still stops) |
| `DELETE /v1/process/restart` | `process:control` | The same for a restart |
| `POST /v1/process/alerts` `{"message": "..."}` | `announce:write` | A general alert to every agent of every region this process runs: `{"delivered"}`. A region process only; to alert several processes, call each |
| `GET /v1/running-regions` | `regions:read` | The regions this process is running now: `{regions: [{id, name, locationX, locationY, port, maturity, agentCount}]}`. A running region is never `/v1/regions/{id}`, which is a definition |
| `GET /v1/running-regions/{id}` | `regions:read` | One running region. `404 region_not_found` when this process is not running it |
| `GET /v1/running-regions/{id}/agents` | `diagnostics:read` | The agents in it: `{agents: [{id, name, kind, regionId}]}`, kind `root`, `child` or `bot`. Nothing else: no address, no session, no email, no capability |
| `GET /v1/running-regions/{id}/owners?minPrims=n` | `diagnostics:read` | Who owns objects in it, most prims first: `{owners: [{ownerId, name, objects, prims}], truncated}` (`show owners`). `minPrims` 0 to 10000000 (default 1); at most 1000 owners, `truncated` says if there were more. The name is the account's name, never its email. **Names are looked up for the first 100 owners listed only** (the user service can be a remote call per owner, on the request thread; a profile already in the region's cache costs nothing), within 3 seconds; the rest carry their id and counts and the name `(name not looked up)`, so use `minPrims` to narrow a large list |
| `GET /v1/running-regions/{id}/objects/{uuid}` | `diagnostics:read` | One part of an object, by its UUID (`show object`): `{id, localId, name, isRoot, position: {x, y, z}, root: {id, localId, name, position}}`. `404 object_not_found` when the region has no such part |
| `GET /v1/running-regions/{id}/agents/{agentId}/capabilities` | `diagnostics:read` | The **names** of the capabilities registered for an agent in it (`show caps`): `{agentId, capabilities: ["GetTexture", ...]}`. **Never a path or a URL**: a capability's path is a bearer secret for the agent's session, and `show caps` at the console is the only place it is printed. `404 agent_not_found` |
| `POST /v1/running-regions/{id}/alerts` `{"message": "..."}` | `announce:write` | A general alert to every agent of that region: `{"delivered"}` |
| `POST /v1/running-regions/{id}/agents/{agentId}/alerts` `{"message": "..."}` | `announce:write` | An alert to one agent: `{"delivered": 1}`, or `404 agent_not_found` when it is not a root agent of that region |
| `POST /v1/running-regions/{id}/agents/{agentId}/kick` `{"message": "..."}` | `sessions:write` | Kicks one agent, by id, from that region: it is told (the message, an alert's rules, or the default text) and its circuit is closed: `{"kicked": true}`. `404 agent_not_found` when it is not a root agent there. The audit line carries the agent's id as `subject` and never the message |
| `POST /v1/running-regions/{id}/agents/{agentId}/teleport` `{"regionName": "...", "x": 128, "y": 128, "z": 25}` | `sessions:write` | Force-teleports one agent to a region by name and a position (`x`, `y` 0 to 255, `z` 0 to 4000): the agent is alerted and the teleport is requested: `{"requested": true}`. Whether the destination exists is the grid's answer to the viewer. `404 agent_not_found` |
| `POST /v1/running-regions/{id}/backup` | `regions:control` | Persists every changed object of that region now, as a **job** (`202`; one heavy job per region: a second is `409 region_busy` with the running job's id). The job fails when the objects could not be saved; its result is `{"regionId", "persisted": true}` |
| `GET /v1/running-regions/{id}/debug` | `diagnostics:read` | Whether that region's scripts, script collision events and physics are running: `{"scripting": true, "collisions": true, "physics": true}` (`true` runs, `false` is stopped). `404 region_not_found` |
| `PUT /v1/running-regions/{id}/debug` `{"scripting": false, "collisions": false, "physics": false}` | `regions:control` | **The lag-storm lever** ([below](#the-lag-storm-lever)): stops (`false`) or starts (`true`) any of the three, at least one (a switch left out is not changed; an empty body, a field that is not one of the three and a value that is not a boolean are `400`). Takes effect now, is **not stored** and deletes nothing, so it takes no `confirm`. Answers the new state of all three. Idempotent: the same body gives the same state. Rate class `write`; one audit line, `op regions.debug.scripting-off.physics-off` (the switches given), target the region's id |
| `GET /v1/running-regions/{id}/wind` | `diagnostics:read` | The settings of that region's wind ([below](#the-wind-of-a-region)): `{"plugin": "ZephyrWind", "avgStrength", "varStrength", "avgDirection", "varDirection", "rateChangeAloft", "rateChangeFlutter", "avgWaterStrength", "varWaterStrength"}`, each a number, `null` where the wind model has no such setting. `404 region_not_found`; `409 wind_disabled` when the region's wind module is off |
| `PUT /v1/running-regions/{id}/wind` `{"avgStrength": 8, "avgDirection": 90}` | `regions:control` | Sets the wind objects feel: any of `avgStrength` and `varStrength` (m/s, 0 to 100), `avgDirection` (degrees, -360 to 360), `varDirection` (0 to 360), `rateChangeAloft` and `rateChangeFlutter` (0 to 1000), `avgWaterStrength` and `varWaterStrength` (the sea's currents, m/s, 0 to 50); at least one, one left out is not changed (an empty body, an unknown field, a value out of its range or not a number are `400`; so is a setting the active wind model does not have, which refuses the whole request). Takes effect at the model's next update (`[Wind] wind_update_rate`, about three seconds), is **not stored** and deletes nothing, so it takes no `confirm`. Answers the new settings. Rate class `write`; one audit line, `op regions.wind.avgStrength.avgDirection` (the settings given, never the values), target the region's id |
| `GET /v1/running-regions/{id}/combat` | `diagnostics:read` | The combat settings of that region ([below](#the-combat-settings-of-a-region)): `{"entireRegionDamage", "allowDamage", "allowDamageAdjust", "restrictCombatLog", "restoreHealth", "invulnerabilityTime", "damageThrottle", "healthRegenRate", "deathAction", "damageLimit", "damageAdjustFloor", "damageAdjustCeiling", "healThrottle", "impactDamage"}`; the three bounds that are unset by default are `null` while unset. `404 region_not_found` |
| `PUT /v1/running-regions/{id}/combat` `{"deathAction": 3, "damageLimit": 50, "unset": ["damageAdjustFloor"]}` | `regions:control` | Sets the damage and health rules of the region: any of the two damage switches `entireRegionDamage` and `allowDamage`, the switches `allowDamageAdjust`, `restrictCombatLog`, `restoreHealth` and `impactDamage`, `invulnerabilityTime` (seconds, 0 to 60), `damageThrottle` and `damageLimit` (0 or more; 0 is none), `healthRegenRate` (points a second, 0 to 100), `deathAction` (0 to 3), `damageAdjustFloor` and `damageAdjustCeiling` (any number; the floor must not be above the ceiling, as they stand after the change) and `healThrottle` (0 or more); `unset` names the bounds put back to unset (`damageAdjustFloor`, `damageAdjustCeiling`, `healThrottle`). At least one, one left out is not changed (an empty body, an unknown field, a value out of its range or not of its type, an `unset` of any other name or of a bound that is also given are `400`). **Stored** in the region's `regioncombat` row and **live at once**; when a damage switch changes every viewer in the region is sent the region's flags again; `503 unavailable` when the row could not be stored (nothing changed). Deletes nothing, so it takes no `confirm`. Answers the new settings. Rate class `write`; one audit line, `op regions.combat` and the names of the settings given (never the values), target the region's id |
| `DELETE /v1/running-regions/{id}` `{"confirm": "<the region's name>", "delaySeconds": 0, "message": "...", "dryRun": false}` | `regions:control` | **Takes the region offline inside this process, which stays up, and deletes nothing** ([below](#a-region-offline-and-online)). `202` with a job; `dryRun` answers `{"dryRun": true, "regionName", "agents"}` and does nothing. Destructive (`confirm` is the region's name), cancellable while it counts down |
| `POST /v1/running-regions` `{"regionId": "<uuid>"}` | `regions:control` | **Brings a region this process is configured for online** (its region file or definition) and that is not running, as a job: `404 region_not_found` for one that is not this process's, `409 region_running` for one that is, `409 region_disabled` for a definition whose `enabled` is false (`PUT /v1/regions/{id}` first), `409 too_many_regions` while this process already runs a region (several regions per simulator are not supported yet) |
| `POST /v1/running-regions/{id}/nuke` `{"ownerId": "<uuid>" or "all", "confirm": "<the same>", "dryRun": false}` | `moderation:write` | **Deletes every object of one owner from that one region**, from the region and the database (`all`: every owner's, attachments spared), as a job (one heavy job per region), and bars the owner from rezzing for an hour. `confirm` is the canonical text of `ownerId` (a lower-case UUID, or `all`). `dryRun` answers `{"dryRun": true, "objects", "prims"}` and deletes nothing. It deletes objects, never the region, its parcels or its settings. The job's result is `{"deleted"}`; it can be cancelled between objects (`DELETE /v1/jobs/{id}` with `moderation:write`): **a cancelled nuke keeps what it already deleted** (nothing is restored), leaves the rest, and **the one-hour bar on rezzing that it set stays** |
| `POST /v1/running-regions/{id}/blacklist:purge` `{"kind": "owner", "value": "<uuid>", "confirm": "purge", "dryRun": false, "confirmMany": false}` | `moderation:write` | Deletes the objects one blacklist entry names (`kind` `owner`, `creator`, `name` or `user`) from that one region, as a job; cancellable between objects (what it already deleted stays deleted, and a purge of a `user` entry's one-hour rez bar stays); `dryRun` counts and answers `{"dryRun", "objects", "prims", "total"}` (`total`: the region's objects). **A purge that would delete more than half of the region's objects is `400` until the body says `"confirmMany": true`.** A `name` entry is 3 to 255 characters of plain text (no control, format, zero-width, combining, separator, private-use or unassigned character: an invariant-culture comparison would ignore them and match every name); the match is a case-insensitive ordinal prefix. The entry itself is added by `POST /v1/process/blacklist`, which deletes nothing |
| `GET /v1/process/content` | `content:read` | The content folder's regular files, by name: `{"files": [{"name", "size", "modified"}], "truncated"}` (at most 1000; a directory, an empty file, a name the rules refuse and a save's temporary file are not listed). **Never the folder's path** ([below](#content-archives-and-terrain)) |
| `POST /v1/running-regions/{id}/archives:scan` `{"file": "region.oar"}` | `content:read` | Reads an archive in the content folder and reports who created the assets its objects use, as a **job**: `{"file", "objects", "parts", "items", "creators": [{"id", "assets"}]}`. Changes nothing (the console's scan also records the creators in `asset_creators`) |
| `POST /v1/running-regions/{id}/archives:load` `{"file": "region.oar", "confirm": "load", "dryRun": false, "allowReassign": false, "ignoreErrors": false, "allowedIds": ["<uuid>"]}` | `content:write` | **Loads an archive into that one region, replacing its objects (no-copy ones stay), terrain and settings**, as a job (one heavy job per region; cancellable until the load's point of no return). Destructive (`confirm` is `load`). `dryRun` answers `{"dryRun": true, "file", "archiveObjects", "archiveAssets", "replacesTerrain", "replacesSettings", "regionObjects"}` and changes nothing. `allowedIds` makes a filtered load (and `ignoreErrors` defaults to true, as the console's does). The job's result is `{"file", "objectsInArchive", "objectsLoaded", "assetsRestored", "assetsFailed", "objectsSkippedNoCopy", "objectsAlreadyExisted"}`: `objectsSkippedNoCopy` counts the objects left out because their contents hold an item without the copy permission (**`"allowReassign": true` loads them**, and can duplicate a no-copy object when the archive is not the operator's own), `objectsAlreadyExisted` the objects the region already held; a filtered load or an unreadable group is in neither |
| `POST /v1/running-regions/{id}/archives:save` `{"file": "region.oar", "storeAssets": false, "overwrite": false, "allowedCreators": ["<uuid>"]}` | `content:write` | Saves that one region to an archive in the content folder, as a job (one heavy job per region; cancellable). Written under a temporary name and renamed when complete, so **a failed or cancelled save leaves nothing under the name**. An existing file is `409 file_exists` unless `overwrite` is true. `allowedCreators` makes a portable archive (assets included, only those the listed creators made). The job's result is `{"file", "objects", "assetsFound", "assetsMissing"}` |
| `POST /v1/running-regions/{id}/terrain:fill` `{"value": 21, "confirm": "fill"}` | `content:write` | Sets every height to `value` (meters, -10000 to 10000). **Replaces the terrain**: destructive (`confirm` is `fill`). Answers at once `{"operation", "applied": true}`; `409 region_busy` while a job holds the region |
| `POST /v1/running-regions/{id}/terrain:elevate` `{"amount": 4.5}` | `content:write` | Raises every height by `amount` meters. Answers at once |
| `POST /v1/running-regions/{id}/terrain:lower` `{"amount": 4.5}` | `content:write` | Lowers every height by `amount` meters |
| `POST /v1/running-regions/{id}/terrain:multiply` `{"factor": 2}` | `content:write` | Multiplies every height by `factor`; `0` is `400` (it flattens the terrain: use `terrain:fill`) |
| `POST /v1/running-regions/{id}/terrain:flip` `{"direction": "x"}` | `content:write` | Mirrors the terrain about the `x` or `y` axis |
| `POST /v1/running-regions/{id}/terrain:rescale` `{"min": 0, "max": 100}` | `content:write` | Rescales the heights to fit between `min` and `max`; equal limits are `400` (they flatten the terrain: use `terrain:fill`); a flat terrain has nothing to stretch (`400`) |
| `POST /v1/running-regions/{id}/terrain:bake` | `content:write` | Saves the current terrain as the region's revert map (replacing the old one) |
| `POST /v1/running-regions/{id}/terrain:revert` `{"confirm": "revert"}` | `content:write` | Loads the revert map (what `bake` last saved, or the terrain as it was last loaded) into the terrain. **Replaces the terrain**: destructive (`confirm` is `revert`) |
| `POST /v1/running-regions/{id}/terrain:load` `{"file": "terrain.png", "confirm": "load", "fileWidth": 4, "fileHeight": 4, "startX": 1000, "startY": 1000}` | `content:write` | Loads a heightmap file from the content folder (the extension chooses the format; the file must be the region's size). **Replaces the terrain**: destructive (`confirm` is `load`). The four optional numbers together load one section of a larger file: its size in regions and the region coordinates of its first section (`400` when this region is not inside it) |
| `POST /v1/running-regions/{id}/terrain:save` `{"file": "terrain.png", "overwrite": false}` | `content:write` | Saves the terrain to a heightmap file in the content folder, through a temporary file; an existing file is `409 file_exists` unless `overwrite` is true; an extension with no format is `400` |
| `GET /v1/estates?offset=0&limit=50` | `estates:read` | The estates by id a page at a time: `{"estates": [{"id", "name", "ownerId", "regions"}], "offset", "limit", "next"}` (`limit` 1 to 200, `offset` 0 to 100000, `next` is the next offset or null) |
| `GET /v1/estates/{id}` | `estates:read` | One estate: `{"id", "name", "ownerId", "managers": [uuid], "regions": [uuid]}` (never its other settings). `404 estate_not_found` |
| `GET /v1/names/reserved` | `names:read` | The reserved name patterns (at most 200: plain text with `*` for any run of characters, matched against the case folded, skeletonised name with its combining marks removed) and whether the grid's own name is reserved too (`gridNameReserved`: from `[GridInfo] gridname`, not a row). The list is not public |
| `POST /v1/names/reserved` `{"pattern": "*moderator*"}` | `names:write` | Adds a pattern (`400` unless it is 1 to 64 characters of text with `*`, no white space at an end, no control or invisible character, and at least one character that is not `*`; `409 pattern_exists`, `409 pattern_list_full`). Every process sees it within five seconds without a restart; names that exist are not changed |
| `DELETE /v1/names/reserved/{id}` | `names:write` | Removes a pattern by its id (`404 pattern_not_found`). Every process sees it within five seconds |
| `GET /v1/names/conflicts?set=accounts\|groups\|regions\|estates&cursor=&limit=` | `names:read` | The existing names that conflict, one page of at most 200 names and the `next` cursor: a name another of its set already holds a skeleton key of (`lookalike`, with `otherIds`) or one that matches a reserved pattern (`reserved`). A report: **nothing is changed**. `unrecorded` counts the names of the page with no key recorded (run the backfill); `unrecordedTotal` (the first page only, null after it and for regions and estates) is one count over the **whole set** of the names that hold no key of their own. It lists account and group names and ids: `names:read` shows them without `users:read`, by design |
| `GET /v1/names/status` | `names:read` | How the keys stand, counted over the whole sets and never a page: `{"policy", "sets": [{"set": "accounts", "names", "unrecorded", "orphanKeys"}, {"set": "groups", ...}]}`. `unrecorded` is the names that hold no key of their own (not recorded yet, or every key of the name is another's: a conflict); `orphanKeys` the keys whose owner is gone. Counts only, no name |
| `GET /v1/names/orphans?set=accounts\|groups&cursor=&limit=` | `names:read` | The keys whose owner no longer exists (a crash between recording a key and storing the account or group, or an account the website toolkit deleted: the key reads as a look-alike of a name nobody has), one page of at most 200 in key order and the `next` cursor: `{"orphans": [{"key", "ownerId", "recorded"}], "next"}` (a `key` is the first 32 characters of the key's SHA-256 hash: the whole hash is 64 characters of hex, which looks like an admin API token, and a URL that carries one is refused as `token_in_query`). Only keys older than ten minutes are listed (a creation under way is not an orphan). A read; `names:read` shows the owner ids without `users:read`, by design |
| `DELETE /v1/names/orphans/{set}/{key}` | `names:write` | Frees one orphan key by its key id (`set` is `accounts` or `groups`, `key` the 32 hexadecimal characters `orphans` shows), so the name it blocked can be used again: `{"set", "key", "released": true}`. **Only an orphan is deleted**: a key of an account or group that exists is `404 key_not_found`. The audit line (`names.orphans.release`) names the set, never the key. No name is changed |
| `POST /v1/names/backfill?set=accounts\|groups&cursor=&limit=` | `names:write` | Records the skeleton keys of one page of the accounts or groups that exist (at most 200; repeat with `next` until it is null). Bounded, safe to repeat; the first holder of a key keeps it and an existing conflict is never changed. The user server also does this itself at **every** start, in the background, for the names that hold no key (paged, with a pause between pages) |
| `GET /v1/names/lookalikes?name=&cursor=&limit=` | `names:read` | The display names that look like a name: one page of at most 200 display names after the cursor and the `next` cursor, each with the id of its account (`names:read` shows it without `users:read`, by design). A read, audited by its operation and never its text; it restricts no display name |
| `POST /v1/sign-up/invites` `{"maxUses": 5, "lifetimeHours": 48, "label": "friends", "forFirst": "Alice", "forLast": "Jones"}` | `signup:write` | Makes an invitation code and answers `{id, code, created, expires, maxUses, label, forFirst, forLast}`: **the code is in this answer and nowhere else**, only its SHA-256 is kept. Everything is optional: one use and one week by default; `maxUses` is any count from 1 to 1000000 or `"unlimited": true`; `lifetimeHours` is 1 or more with no upper limit, or `"noExpiry": true` (`expires` is then null); `label` is one line of up to 64 characters; `forFirst` (and `forLast`; a first name alone is a single-name account) makes the code serve only that name. A number given with its "no limit" is `400`. **Not idempotent** (an `Idempotency-Key` is ignored, so no answer holding a code is ever kept for a replay); the audit line (`sign-up.invite.make`) names the operation and never the code, the label or the name |
| `GET /v1/sign-up/invites?state=&createdBy=&createdBefore=&cursor=&limit=` | `signup:read` | The codes, oldest first, **by label and count, never a code or a hash**: `{invites: [{id, label, state, uses, maxUses, created, expires, revoked, createdBy, forFirst, forLast}], next}`. `state` is `live`, `partly_used`, `used_up`, `expired` or `revoked` (default all); `createdBy` is an account id; `createdBefore` an ISO 8601 time; `limit` 1 to 200 (default 50) |
| `DELETE /v1/sign-up/invites/{id}` | `signup:write` | Revokes one code by its id: `{id, state: "revoked"}`. Accounts it already made stay. `409 invite_ended` when it was used up, expired or revoked already, `404 invite_not_found` |
| `POST /v1/sign-up/invites/{id}/clear` | `signup:write` | Deletes one code that can no longer be used, with its record of uses: `{id, cleared: true}`. `409 invite_usable` for a code that can still be used (revoke it first), `404 invite_not_found` |
| `POST /v1/sign-up/invites/retire` `{"state": "live", "createdBy": "<uuid>", "createdBefore": "2026-12-01T00:00:00Z"}` | `signup:write` | Stops every chosen code that can still be used, a partly used one too, and answers `{retired}`. **`state` is required** (`live`, `partly_used`, `used_up`, `expired`, `revoked` or `all`): a filter forgotten is a `400`, never "everything". A code that has ended is left as it was |
| `POST /v1/sign-up/invites/clear` `{"state": "all"}` | `signup:write` | Deletes every chosen code that can no longer be used, with its record of uses, and answers `{cleared, usesRemoved}`. A code that can still be used is never cleared, whatever the filter says. `state` is required
| `GET /v1/sign-up/applications?state=&cursor=&limit=` | `signup:read` | The approval queue ([ADR 0051](adr/0051-getting-in-the-login-service-decides-and-the-grid-pages-are-its-web-face.md) decision 6), oldest first, the applications that have not lapsed: `{applications: [{id, firstName, lastName, note, state, applied, expires, decided, decidedBy}], next}`. A single name has a null `lastName`. `state` is `waiting`, `approved` or `rejected` (default all); `limit` 1 to 200 (default 50). **Never the code the applicant holds nor its hash.** The note is a stranger's text: a tool that prints it cleans it |
| `GET /v1/sign-up/applications/{id}` | `signup:read` | One application, shaped as in the list. `404 application_not_found` for an unknown one or one that lapsed |
| `POST /v1/sign-up/applications/{id}:approve` | `signup:write` | Approves an application: its code becomes an invitation for that one name (one use, `[SignUp] application_days` to finish it), through the one function that makes an invitation, and the applicant, who holds the code, may come back and set a password. Answers `{id, state: "approved"}`. Safe to do twice. `409 application_decided` for one that was rejected, `404 application_not_found`. The audit line (`sign-up.application.approve`) names the operation and the application's id, never the name or the note |
| `POST /v1/sign-up/applications/{id}:reject` | `signup:write` | Rejects an application: `{id, state: "rejected"}`. It is kept seven days, its name held, and then removed. Safe to do twice. `409 application_decided` for one that was approved, `404 application_not_found`. The audit line is `sign-up.application.reject` |
| `POST /v1/sign-up/applications/reject` `{"state": "waiting", "appliedBefore": "2026-12-01T00:00:00Z", "appliedAfter": "2026-11-01T00:00:00Z"}` | `signup:write` | Rejects every waiting application a filter names and revokes any invitation an approval of one had made (an approval that stopped half way leaves one), and answers `{rejected, invitationsRevoked}`. **`state` is required and only `waiting` is accepted** (a missing state, `all`, `approved`, `rejected` or any other word is `400`: forgetting the filter must never mean every application, and a decided application is not undone this way); `appliedBefore` and `appliedAfter` are ISO 8601 times, both exclusive. Each rejected application is kept seven days like a single rejection. Bounded batches, safe to repeat and safe on several copies at once. The audit line (`sign-up.applications.reject`) names the filter and the counts (`detail state=waiting before=<unix seconds> rejected=N revoked=N`), never a name, a note or a code |
| `PUT /v1/estates/{id}/regions/{regionId}` | `estates:write` | **Puts a region in an estate**, replacing the one it was in: `{"estateId", "regionId", "previousEstateId", "revocation"}`. The region must be one the grid knows (a definition, or it has run): `404 region_not_found`. Idempotent |
| `PUT /v1/estates/{id}/owner` `{"ownerId": "<uuid>"}` | `estates:write` | Sets the estate's owner to an account (`404 user_not_found` for one that does not exist). The old and the new owner's admin API tokens are revoked; `revocation` says what happened to them. **`409 estate_region_running` while any region of the estate is registered with the grid** ([below](#estates)). Idempotent |
| `PUT /v1/estates/{id}/managers` `{"managers": ["<uuid>"]}` | `estates:write` | Replaces the estate's list of managers (0 to 100 accounts). The tokens of every manager added or removed are revoked: `{"estateId", "managers", "added", "removed", "revocation"}`. **`409 estate_region_running`** as the owner route. Idempotent |
| `GET /v1/process/blacklist` | `diagnostics:read` | The blacklist this process's regions enforce: `{entries: [{kind, value}]}` |
| `POST /v1/process/blacklist` `{"kind": "owner" , "value": "<uuid>"}` | `moderation:write` | Adds an entry to every region of the process: `owner` (objects of that owner may not be rezzed), `creator` (objects with a part by that creator), `name` (objects whose name starts with the text) or `user` (kicked if present, refused entry). `{"added", "persisted"}` (`persisted` is false when `blacklist.txt` under the data directory could not be written: the entry still holds until the process stops). **Deletes nothing**: the console's add deleted every matching object |
| `DELETE /v1/process/blacklist?kind=owner&value=<uuid>` | `moderation:write` | Removes one entry of that kind and value: `{"removed", "persisted"}` (`persisted` is false when `blacklist.txt` could not be written: the entry is gone from memory all the same) |
| `POST /v1/process/blacklist:clear` `{"confirm": "clear"}` | `moderation:write` | Removes every entry of every kind: it lifts every ban. Destructive (`confirm` is `clear`) |
| `GET /v1/process/logins` | `regions:read` | Whether this process admits viewer logins: `{"enabled"}` |
| `PUT /v1/process/logins` `{"enabled": false}` | `regions:control` | Turns this process's viewer logins on or off (agents already in a region stay); idempotent. **It is this process's memory, not shared data**: a region process is not scaled, and a restart turns logins on again |
| `POST /v1/users/{id}/logoff` `{"message": "..."}` | `sessions:write` | Logs an account off the grid, by account id (the **user server**; it knows where an account is): the region it is in is told, through the grid, to log the agent off (the message, an alert's rules, or a default text) and the agent is marked offline: `{"loggedOff": true}`. `404 user_not_found`; `404 agent_not_found` when the account has no agent record. The audit line carries the account's id as `subject` |
| `DELETE /v1/users/{id}/web-sessions` | `sessions:write` | Ends every browser session of an account (the **user server**; ADR 0051 decision 10, with `[WebSession] enabled`): `{"ended": n}`, `n` being how many were there (0 is a good answer). `400` for an id that is not an account id (none is not an error: an unknown account has no sessions); `503` when the shared store cannot be reached, so a count is never answered that is too low. Setting a password, blocking and deleting an account end the same sessions. The audit line `sessions.web-end` carries the account's id as `subject` and nothing of a session |
| `GET /v1/grid/login` | `diagnostics:read` | The grid's login settings (the **user server**): `{"minLevel", "text"}`. `minLevel` is a god level: an account below it is refused at login (0 admits everyone); `text` is the message of the day. Shared by every copy of the user server ([below](#the-grids-settings)) |
| `PUT /v1/grid/login` `{"minLevel": 100, "text": "Back at six"}` | `grid:write` | Sets one or both, in the shared data: every copy obeys within its cache (5 seconds by default, `[UserServer] login_settings_cache_seconds`); `400` for a negative level or a message over 2048 characters or with a control character; `503` when the database cannot take it, with nothing changed. Idempotent |
| `GET /v1/grid/default-regions` | `diagnostics:read` | Where a returning user is sent when the region they asked for is down: `{"locations": ["Plaza/128/128/25"]}`, from the shared data or, while nothing was set, from `defaultregions.txt` as read at start-up |
| `PUT /v1/grid/default-regions` `{"locations": ["Plaza/128/128/25"]}` | `grid:write` | Replaces the whole list (at most 100 locations of 128 characters, each `Region Name/x/y/z`; an empty list is an empty list) in the shared data. Idempotent |
| `GET /v1/grid/default-logins` | `diagnostics:read` | Where a new account first logs in (`defaultlogins.txt` while nothing was set) |
| `PUT /v1/grid/default-logins` `{"locations": [...]}` | `grid:write` | Replaces that list, as the default regions |
| `GET /v1/grid/sign-up` | `diagnostics:read` | The sign-up modes in force (the **user server**): `{"modes": ["invite"]}`; an empty list means sign-up is closed. From the row `signup_modes` of `gridsettings`, or `[SignUp] modes` while there is no row. Shared by every copy |
| `PUT /v1/grid/sign-up` `{"modes": ["invite", "approval"]}` | `grid:write` | Sets the modes for every copy (ADR 0051 decision 2): any of `invite`, `open` and `approval`, never `open` with `approval` (`400`, nothing stored, the message quotes no word); `[]` closes sign-up whatever the configuration says; no `modes` at all is a `400`, not an empty list. The words are stored in their own order, `invite`, `open`, `approval`. The audit line is `grid.sign-up` and names no mode |
| `GET /v1/grid/terms` | `diagnostics:read` | The terms in force (the **user server**, [getting-in.md](getting-in.md#terms)): `{"version": "2026-12-09", "require": ["login"]}`. `version` is the row `terms_version` of `gridsettings`, or `[Terms] version` while there is no row (`null` when neither); `require` is where the terms are asked as configured (`signup`, `login`, both, or an empty list for off). Shared by every copy |
| `PUT /v1/grid/terms` `{"version": "2026-12-09"}` | `grid:write` | Sets the version for every copy: 1 to 32 letters, digits, dots, dashes and underscores (`400` otherwise, nothing stored, the message quotes nothing; no `version` is a `400`). Each copy follows within 5 seconds, and where the terms are asked at login every account is asked again at its next login. Idempotent. The audit line is `grid.terms` and names no version. It does not turn the terms on: that is `[Terms] require` |
| `GET /v1/grid/counts` | `grid:read` | The grid's public figures (the **user server**, [below](#the-grids-counts)): `{"asOf", "online", "accounts", "logins": {"day", "week", "month"}}`, each window `{"logins", "residents"}`. Kept 60 seconds per process; not audited; `503 unavailable` when the database cannot be read |
| `POST /v1/users/credentials:check` `{"name": "First Last", "password": "...", "code": "...", "address": "203.0.113.9"}` | `users:authenticate` | Checks a resident's password for a website, through the login's own gate and second-factor rule, reading the viewer login's counters and counting its own, with a ceiling of wrong passwords per account (the **user server**, [below](#the-password-check)): `200` `{"result": "good", "userId", "firstName", "lastName"}`, `{"result": "second_factor"}` or `{"result": "refused"}`. `400 invalid_request` for a request that is not one (an unknown member, a value that is no string, an `address` that is missing, not a client's or has a leading zero in a part); a field no resident types (a password over 256 characters, say) is `refused`; `409 password_check_off` when `[Security] throttle_viewer_logins` is off or the `authenticate` rate class is `0`. Not a login: no token, no session, no `lastLogin`. Counted in the `authenticate` rate class |
| `GET /v1/grid/registration` | `diagnostics:read` | Whether regions may register with the grid server (the **grid server**): `{"enabled"}`. Shared by every copy of it |
| `PUT /v1/grid/registration` `{"enabled": false}` | `grid:write` | Turns registration on or off for every copy: the row is read at each registration. **Off, the grid server refuses every simulator login request**, so a registered region that restarts cannot register again either, not only new ones. Idempotent |
| `GET /v1/jobs` | `jobs:read` | This process's jobs, newest first, at most 200: `{jobs: [...]}`. Finished jobs are kept `job_retention_minutes` |
| `GET /v1/jobs/{id}` | `jobs:read` | One job: `jobId`, `kind`, `target`, `state` (`queued`, `running`, `succeeded`, `failed`, `cancelled`), `createdAt`, `startedAt`, `finishedAt`, `progress`, `result`, `error`. `404 job_not_found`, which says so for the id of a job from before the process restarted |
| `DELETE /v1/jobs/{id}` | `jobs:read` | Cancels a job where its work can stop; `409 not_cancellable` where it cannot. **Also needs the scope that started the job** (`403 forbidden` otherwise) |
| `GET /v1/events` (header `Last-Event-ID` to resume) | `jobs:read` | Every job's changes as server-sent events (`event: job`, `data`: the job document) ([below](#typed-operations)) |

Which process serves what: the **user server** serves `auth`, the access routes, the account routes and the region definitions (the groups `role-templates`, `users` (which also holds the log-off), `scopes`, `regions` and `grid` (the login settings and the two location lists); the account
routes and the access routes share the `users` group, which a server takes only once), `tokens` (the accounts and the definitions are there), `process` (shutdown only), `diagnostics`, `jobs` and `events`; the **grid server** serves `tokens`, `process` (shutdown only), `grid` (the registration switch), `diagnostics`, `jobs` and `events`, and a **grid region** serves `tokens`, `process`, `running-regions`, `diagnostics`, `jobs` and `events`. A process with no core database connection serves none of the access, account and region routes. **The instant-message bridge** serves `im` (below) on its own `[AdminApi]` listener, when `HALCYON__ADMINAPI__ENABLED=true` is set for it; it serves no other group.
With `token_store = "resp"` shared by all of them, a token from the user server's login works on every process. **A region process's routes are its own**: they act on the process that answers, so a client talks to
the region it means, at that process's `listen` address; no balancer may stand between them.

Every error is `{"error": "code", "message": "..."}`. The codes: `invalid_request` (`400`: a value the route refuses, such as an
empty or over-long alert or an unknown scope), `invalid_template_name`, `unknown_scope` and `scope_granted_one_by_one` (`400`: a template name that is not 2 to 32 lower-case letters, digits and dashes or is a
built-in's; a scope that is not exactly one an account may hold, `region:self` included; a template that lists a scope granted one by one), `bad_request` (`400`: a body that is not the JSON the route takes, an unknown field included),
`token_in_query` (`400`), `unauthorized` (`401`), `invalid_credentials` (`401`), `forbidden`, `scope_not_held` (`403`), `not_found` (`404`), `template_not_found`, `user_not_found` and `region_not_found` and `link_not_found` (`404`), `method_not_allowed` (`405`), `last_holder`, `too_many_templates`, `name_taken` (an account's, or a region definition's), `password_required`, `password_would_be_lost`, `region_exists`, `location_taken`, `port_taken` and `definition_invalid` (`409`), `owner_required` (`400`), `payload_too_large`
(`413`, a body over 1 MiB), `unsupported_media_type` (`415`, a body that is not `application/json`), `too_many_requests` (`429`),
`internal_error` (`500`) and `unavailable` (`503`). The typed operations add `confirmation_required` (`400`, with `expected`), `confirmation_mismatch`, `stale_run`, `process_busy`, `request_in_progress`, `not_cancellable`, `job_committed`, `region_busy`, `region_running`, `region_disabled`, `too_many_regions`, `region_registered_elsewhere` and `wind_disabled` (`409`), `idempotency_key_reused` (`422`), `region_not_found`, `agent_not_found`, `object_not_found`, `job_not_found`, `estate_not_found` and `file_not_found` (`404`), `estate_region_running` (`409`), `password_reset_off` (`409`, no `[PasswordReset]` channel is configured), `password_check_off` (`409`, `[Security] throttle_viewer_logins` is off, so the password check is off), `file_exists` (`409`) and `invalid_file_name` (`400`).

## Typed operations

Every operator task is a typed route: each calls the service or module method directly with typed arguments, has a scope of its own, and is audited ([ADR 0037](adr/0037-typed-operations-in-the-admin-api.md),
[the audit of every console command](admin-operations.md)). **A typed route never builds, parses or runs a command line**, and takes the region, the agent or the owner by id: never the console's "selected region".
The sets: the process, the alerts, the running regions' agents, the jobs everything long runs as, sessions and moderation, the grid's settings, the content folder, archives and terrain, estates, and the diagnostics (what the `show` commands print as JSON, and the process's log).

**After an upgrade: no account gains new scopes by itself.** A role is a template that is copied onto an account when it is applied, so an account that was given `administrator` before a release added scopes (the typed operations' `announce:write`, `process:control`,
`diagnostics:read`, `diagnostics:write`, `jobs:read`, `regions:control`, `sessions:write`, `moderation:write`, `grid:write`, `content:read`, `content:write`, `estates:read` and `estates:write` were added this way) holds them only when the template is applied again (`POST /v1/users/{id}/scopes:apply` `{"template": "administrator"}`, or `hc-database --access-apply administrator --user "First Last"`), and `observer`
likewise gains `diagnostics:read` and `jobs:read` (not `announce:write`, `process:control` or `diagnostics:write`). A **service token's scopes are fixed when it is made** and cannot be edited: a token made with the scope `console:execute` (which does not exist) works for nothing. Re-apply `administrator` to the account that makes it, log in again, and make a new token with `announce:write`, `process:control` and `diagnostics:read` (the creator must hold each).

**Which process.** These routes act on the process that answers (a region simulator owns its regions and its viewers' circuits; a client addresses the region process it means and no balancer may stand between).
**"Every region" is the client's work: one call to each region process** (`halcyon-admin` does it with `--all`; so can the toolkit). One token works on every process when they share a RESP store.

### Shutting down and restarting a process

`POST /v1/process/shutdown` exits with code 64 and `POST /v1/process/restart` with 63, the same exits the local console's `quit` and `restart` make, **ending the process and every region in it**.
There is no per-region restart in these routes. A supervisor that restarts a process on any exit (Compose `restart: unless-stopped`, Kubernetes) starts it again after a shutdown too: the shutdown route is a stop
only under a supervisor that does not. Both are destructive: the body carries `"confirm": "<the process's name>"` (the `name` of `GET /v1/process`, such as `simulator-pod-1-9000`: the role, the host and the port, so two pods that listen on one port have different names).
**`confirm` is a guard against a slip, not a secret**: anyone who may read the process (`diagnostics:read`) is told the name, and a stop that leaves `confirm` out is answered with what it must be. It stops a script from
stopping the wrong process; it does not authorise anything, the scope `process:control` does. `delaySeconds` (0 to 86400) counts down first as a **job** (`202`, `Location: /v1/jobs/{id}`): every agent of every region is alerted at the start, at each whole minute left and at 30 and 15 seconds,
and the **time left comes first**: `In 2 minutes: <message>` (the message is at most 200 characters, so the whole stays within the 230 an alert may be; the default lead is `This server will restart`). A `message` with no `delaySeconds` is refused (`400`: there is no alert to lead), never dropped in silence, `DELETE /v1/process/restart` (or `/shutdown`, or the job) cancels it and agents are told it was aborted, and a second stop while one counts down is `409 process_busy`.
With no delay the answer is `200 {"exitCode", "runId"}`, sent **before** the process begins to stop. **A cancel and the end of a countdown race, and exactly one wins**: when the countdown ends the job commits to the stop, and from then on a `DELETE` is `409 job_committed` (the job stays `running` while the process stops); a `DELETE` accepted first wins and the stop never happens. Agents are told "aborted" only when somebody cancelled: a process that is itself stopping cancels its countdowns and says nothing.

**`runId`.** `GET /v1/process` gives the run's tag; a stop that names a `runId` which is not the current one is `409 stale_run`: a retry that lands on the process a restart started does not stop it again.

### A region offline and online

These routes (ADR 0037 decision 5a) take a running region **out of its process and bring one back into it**, with the process staying up, and they work the same under every supervisor and need only this
API. **This, not the supervisor, is how a toolkit stops and starts a region**; the supervisor's stop (or `POST /v1/process/shutdown`) is for stopping the whole process.

- **Offline**: `DELETE /v1/running-regions/{id}` with `{"confirm": "<the region's name>"}` (and `delaySeconds`, `message`, `dryRun`). A job: after the countdown (alerts to that region's agents, cancellable with
  `DELETE /v1/jobs/{id}`) the job **commits** (from then on a cancel is `409 job_committed`), persists every changed object **and waits for it** (if that fails the job fails and **the region stays up**: a region is
  never closed over changes the database does not have), logs the agents out with the message, tells the neighbours, deregisters the region from the grid (the grid server no longer lists it and the map shows it down)
  and closes the scene. **It deletes nothing**: the objects, parcels and settings stay in the database, so the region can be brought online again here or in another process. Moving a region from one process to
  another (the way to balance load) is `DELETE` here and `POST /v1/running-regions` there. The console's `remove-region` is the same operation and deletes nothing.
- **Online**: `POST /v1/running-regions` with `{"regionId": "<uuid>"}`. The process reads its region definitions again through the loader it started with (its region files, the web server or the admin API) and loads the
  region: its modules, its registration with the grid, its client stack and its scripts. `404 region_not_found` when no definition for this process has that id, `409 region_running` when it is running, `409 region_disabled`
  for a definition whose `enabled` is false (admin API source only: `PUT /v1/regions/{id}` first), `409 region_registered_elsewhere` while the grid already has the region registered to another process's endpoint (**to move a region: `DELETE` it in the process that serves it, wait for the job, then `POST` here**; the grid server would accept a second registration over the first, so the route asks it first, and a grid that cannot be reached answers "no" and the registration fails the job), `409 too_many_regions` while this process already runs a region (a simulator runs **one region at a time**: this
  is also why there are not two in a process to test with), `503 unavailable` when the definitions cannot be read. A region that is running **elsewhere** is refused by the grid server when this one registers, and the job fails.
  A process that started with no region (every definition disabled) can have one brought online: the route sets up the shared modules that start-up skips for it (written, and not yet exercised by a test).
- **Staying offline across a restart** is the definition's `enabled` flag (`regions:write`, one scope per route): "stop this region until I say" is two calls, `PUT /v1/regions/{id} {"enabled": false}` then the `DELETE`;
  `halcyon-admin running-region stop --keep-stopped` makes both. With region files there is no flag, and an offline region comes back when the process restarts.
- **There is no per-region restart route.** Offline then online works (the integration test does it twenty times in one process, and every object survives each time), but the process's resident memory still grows by about
  8 MB per cycle (most of it is native memory Jolt allocates per physics world and does not return: about 5 MB per world at the default body limits; ADR 0037). A restart of a region is `DELETE` then `POST` by the caller, and the leak is
  the caller's to weigh; a process restart ends it.
- **Backup** (`POST /v1/running-regions/{id}/backup`) persists every changed object now, as a job; **logins** (`PUT /v1/process/logins`) switch the process's viewer logins, agents already in a region staying.
  One lifecycle job runs at a time per region (the same key as `nuke`): a second is `409 region_busy` with the running job's id.
- **Health.** A region process with no running region is **ready and live** (`/health/ready` and `/health/live` answer 200): it can be told to bring one online, and a probe never looks outside its own process. The count of regions that registered (what the startup probe compares with the regions expected) is **not** decremented when a region is taken offline: readiness is about the process, not about its regions, and the startup probe only matters while the process starts.

### The lag-storm lever

`PUT /v1/running-regions/{id}/debug` is the typed form of the local console's `debug scene`: the operator's emergency lever when a region is being brought down by scripts, collision storms or a physics pile-up. It is for one running region, named by id, and it needs `regions:control` (the state is read with `diagnostics:read`).

- **What each switch does.** `scripting: false` stops every script of the region (each is unloaded by the script engine, on its own thread, so they are all stopped shortly after the answer) and no script starts while it is false, whether it is rezzed, edited or sent to the region; `scripting: true` starts them again, each from the state stored with its object, as when the region starts (what a script held in memory since its last stored state is lost). `collisions: false` stops collision events (`collision_start`, `collision`, `collision_end` and the land forms) reaching scripts; the physics scene and the collision sounds are not touched. `physics: false` stops the physics scene stepping: physical objects and avatars' physics freeze where they are until it is true again.
- **It is not stored.** The three are the running scene's state: they change no region setting and no object, so a region that starts again (a process restart, or offline then online) runs everything its settings allow. The estate manager's region-debug tab in the viewer does store them in the region's settings; the route does not touch those, and the two use the same switches in the scene (an estate manager can undo what the route did, and the other way round).
- **No `confirm`.** A route needs `confirm` when it loses data (ADR 0037 decision 7). This one changes no object, script source or setting; a script that is stopped and started again loses only what it held in memory since its last stored state, which is what a region restart loses too. And it is the lever for a lag storm, where a guard in front of it costs the seconds it is for. It is rate-limited as a write and audited like the others.
- The console's `debug scene` stays for a developer at a terminal and calls the same code, so its `collisions` argument does what the route's does.

### The wind of a region

`PUT /v1/running-regions/{id}/wind` is the operator's control of the wind that objects feel (ADR physics/0007 item 6; the wind is controllable by the operator through the CLI and the admin API, and scripted local sources, a fan or a gust, wait). It needs `regions:control` (the settings are read with `diagnostics:read`) and names the region by id.

- **What it sets.** The settings of the region's wind model; the default, Zephyr, has all eight: the strength of the wind and how far it varies (default 1.5 and 0.4 m/s: a wind of 1.0 to 2.0 m/s that moves light and falling objects), the direction and its variation, how fast the wind aloft and its flutter change, and the strength of the sea's currents and its variation (0.2 and 0.2 m/s: 0 to about 0.4). The direction of the currents has no setting: it runs a little north of east on average and swings through most directions. Objects feel the wind through the air model and the currents through the sea ([physics/adr/0007](physics/adr/0007-realistic-physics.md)); the viewer is sent the same field. A wind model of one field (`ConfigurableWind`, `SimpleRandomWind`) has fewer settings, and a request that names one it lacks is `400` and changes nothing.
- **It is not stored.** The settings are the running region's: a region that starts again reads its `[Wind]` keys ([configuration.md](configuration.md)). A change shows at the model's next update, `wind_update_rate` frames later (about three seconds by default).
- **No `confirm`**, because nothing is deleted. A wind of 100 m/s can slide most things in a region, so the strengths are held to 0 to 100 and a gale is the operator's choice.

### The combat settings of a region

`GET` and `PUT /v1/running-regions/{id}/combat` are the operator's control of a region's damage and health rules (ADR scripting/0010, point 13 and the amendments on the settings). The viewer's region console, where Second Life's own tools set these, answers nothing here (there is no remote console), so the route and `halcyon-admin running-region combat` are the way. It needs `regions:control` (the settings are read with `diagnostics:read`) and names the region by id.

- **What it sets.** The two switches that make damage on (it is on where the old region setting `allowDamage`, on in nearly every region, is on and either the region's own switch `entireRegionDamage`, which the estate window's "Allow Damage" sets, or the parcel's own flag is on), Second Life's eight settings (`allowDamageAdjust`, `restrictCombatLog`, `restoreHealth`, `invulnerabilityTime`, `damageThrottle`, `healthRegenRate`, `deathAction` and `damageLimit`) and Halcyon's four (`damageAdjustFloor`, `damageAdjustCeiling`, `healThrottle` and `impactDamage`). A script reads the same names with `llGetEnv` ([lsl-coverage.md](lsl-coverage.md)).
- **It is stored and live.** The change is written to the region's row of `regioncombat` ([database.md](database.md)) and the region's rules read it at their next use, so a region that starts again keeps it. When it cannot be written the answer is `503 unavailable` and nothing has changed. A change of either damage switch sends every viewer in the region the region's flags again, so the damage icon follows.
- **Bounds that can be unset.** `damageAdjustFloor`, `damageAdjustCeiling` and `healThrottle` are unset by default (no bound). A number sets one and its name in `unset` puts it back; both in one request is `400`.
- **No `confirm`**, because nothing is deleted, and the change is not idempotent through a key: the same body twice is the same state, but a retried key would put an old setting back over a newer one.

### Sessions and moderation

`POST .../agents/{agentId}/kick` and `.../teleport` (`sessions:write`) name the region and the agent by id; the console's `kick user` kicked every agent whose name *contained* the words. Only a root agent can be named (a child
agent is the shadow of one elsewhere, a bot is the bot manager's). The audit line carries the agent's id as `subject`, never the message.

**Three routes delete or replace a region's content, all per region, all with `confirm`, a `dryRun` and a job, and nothing else in the API deletes an object** (`nuke` and `blacklist:purge` here, and an archive load, [below](#content-archives-and-terrain), which replaces the region's objects with the archive's):

- `POST /v1/running-regions/{id}/nuke` deletes the objects of one owner (`ownerId`, a UUID, or `all`: every owner's, attachments spared) from that region and its database rows, and bars the owner from rezzing for an hour.
  `confirm` is the canonical text of `ownerId`. The console's `nuke` covers every region of the process; this route is per region.
- `POST /v1/running-regions/{id}/blacklist:purge` deletes the objects one blacklist entry names. **Adding an entry (`POST /v1/process/blacklist`) deletes nothing**: the console's add deletes every matching object; here that
  is the purge, a second, confirmed call. The blacklist is kept in `blacklist.txt` under the data directory (`HALCYON_DATA_DIR`); `persisted` says whether it was written.

### The grid's settings

The `grid` routes (`grid:write`; the reads `diagnostics:read`) change what an operator changes while the grid runs. **Every value is shared**: it is a row of the `gridsettings` table (core upgrade 13, the table the login
level and the message of the day were already in), so every copy of the service behind a balancer agrees and a restart keeps it; **no route sets one copy's memory** (AGENTS.md rule 13). Nothing new was needed: no new table,
no new core upgrade (the `signup_modes` row of 10.1 is one more name in the same table).

| Setting | Row | Read by | Staleness bound |
| --- | --- | --- | --- |
| Login level and message of the day | `login_level`, `login_motd` | every login on the user server | 5 seconds (`[UserServer] login_settings_cache_seconds`, 0 to 60) |
| Default regions and default logins | `default_regions`, `default_logins` (one `Region/x/y/z` per line) | the user server, when it picks where a login goes | the same cache |
| Sign-up modes | `signup_modes` (`invite`, `open`, `approval`, comma separated; an empty row is "off") | the user server's account service, at each `signup/options` call | the same cache |
| Region registration | `registration_enabled` (`true` or `false`) | the grid server, **at each simulator login request** (no cache) | none |

**No row means the configuration** (`default_loginLevel` and the start-up message, `defaultregions.txt` and `defaultlogins.txt` as read at start-up, `allow_region_registration`); a row of 0, an empty list or `false` is a
value and wins over it. If MySQL cannot answer, the last value read stays in force (a closed registration stays closed). **A `registration_enabled` row is `true` or `false`, in any case and trimmed; any other value (a hand-written row) falls back to the configured value, which is `allow_region_registration`, open by default, so a bad row does not close registration**; the grid server logs that every minute while the row stays wrong. Registration is read **per simulator login request, with no cache** (one small read of one row). **Raising the viewer login level (`minLevel`) cannot lock the admin API login**: the admin API's login checks the account's scopes (`auth:login`), not the viewer login level, so an administrator can always log in to undo it; the console (`login reset`) and `hc-database` (`--access-*`, and the `gridsettings` row by hand) can always undo it too. The console's `login level|reset|text`, `default regions|logins [file]` and `enable|disable registration`
write the same rows (the console reads a file on its own machine; the API takes the list in the body and no path). **There is no XML-RPC method `set_login_params`**:
`PUT /v1/grid/login` sets the login level and text, with a scope (ADR 0036, ADR 0037).

### The grid's counts

`GET /v1/grid/counts` (`grid:read`, the user server) answers the figures a website shows on a home page, in one call and without a database account:

```json
{ "asOf": "2026-12-22T10:00:00Z", "online": 42, "accounts": 3121,
  "logins": { "day": { "logins": 310, "residents": 120 }, "week": { "logins": 1900, "residents": 410 }, "month": { "logins": 7100, "residents": 860 } } }
```

- **`online`** is the agents marked online (an index read). It is approximate: a viewer that crashed leaves its row online until the account logs in or off again, and an avatar held in the world while its viewer is late counts.
- **`accounts`** is every account but a soft-deleted one (a blocked account counts).
- **`logins`** are the viewer logins of the last 24 hours, 7 days and 30 days before `asOf`, counted from the login history (`logins`: rows, one per viewer login session; `residents`: distinct accounts). The windows are fixed, so the answer is one shape that can be kept. The history's login time is the user server's local time, so on the night a clock changes an hour may be counted twice or not at all.
- **The answer is kept for 60 seconds per process**, with one caller computing it at a time and a failed read not kept: two of the three figures are scans of whole tables and a public page asks at every visit. `asOf` says when the figures were read. It is a read of the read rate class and is not audited. `503 unavailable` when the database cannot be read. Nothing under `grid:read` is secret, and a website may keep the answer as long as it likes.

`halcyon-admin grid counts` shows it ([ADR 0052](adr/0052-a-websites-account-jobs-through-the-admin-api.md) point 6).

### Content: archives and terrain

A region process serves the content routes (`content:read`, `content:write`); `scaling: per-instance` (a region simulator is exempt from the scaling principle, ADR 0029: its jobs, its folder and its regions are its own, and a client addresses the process it means). **Content is a file name in one folder** (ADR 0037 decision 8): `[AdminApi] content_directory` (default `admin-content` under the data directory,
`HALCYON_DATA_DIR`; created at start-up; [configuration](configuration.md#adminapi)) is **the only place a typed content route reads or writes**. The administrator puts an archive there, or collects one, **by their own
means** (a shell, a volume mount, `docker cp`); the API moves no file bytes, and **one process's folder is not another's** (under containers, mount a volume at it: [containers](containers.md#what-a-process-writes-the-read-only-survey)).
`GET /v1/process/content` lists what is there (name, size, modified time, never the folder's path), so a client can see what the administrator left without a disk of its own.

**A request names a file, `file`, never a path.** The name is one segment of ASCII letters, digits, `-`, `_` and `.`; it does not start or end with a dot, has no `..`, no separator of either kind, no drive letter or
colon, no space, is not a Windows device name (`CON`, `NUL`, `COM1` ... with or without an extension) and is at most 200 characters (a save's temporary name adds 42, and a file system refuses over 255). Anything else is **`400 invalid_file_name`, checked before the folder is touched**,
and the same on every platform; after joining, the route checks that the result is directly inside the folder. **The folder is a place of its own, per process**: the API does not start when `content_directory` is, or contains, the configuration or data directory, or holds a `*.ini` file or `blacklist.txt` (a save with `overwrite` could replace them), and it is not shared with another process. **Symbolic links in the folder are followed**: only someone with the server's disk can make one, and that person
can already reach what it points at; an API caller cannot create one (a save over a link replaces the link and never writes through it). Answers and job results name the file, never the folder's path. A missing file is
`404 file_not_found` (answered before a job starts); a name that is a directory, an empty file or a special file is `400 invalid_file_name`.

**A save never replaces an existing file unless the body says `"overwrite": true`** (`409 file_exists`, the file as it was). It writes a temporary file in the folder (`.partial-<id>-<name>`) and renames it when it is
complete, so **a failed or cancelled save leaves nothing under its name**; a temporary file is never listed and a leftover one is removed at start-up. The console's `save oar` and `terrain save` do the same. Two saves to one name at once: without `overwrite` one wins and the other fails; with it the last rename wins, whole.

**Archive routes are jobs** (`202`, then `GET /v1/jobs/{id}` or the `GET /v1/events` stream): one heavy job per region (`409 region_busy` with the running job's id: an archive load, save or scan, a nuke, a purge, a backup, taking
the region offline). A load reads the **whole archive and prepares every object before it touches the region**: the terrain and settings it carries are held until then and applied with the objects, so **a job
cancelled before that point, or an archive that cannot be read, leaves the region as it was** (the assets the archive carried are already in the asset store, which is content-addressed and harmless). The job's progress is the
objects put in. After the point of no return a `DELETE /v1/jobs/{id}` is `409 job_committed`. **A failed load says whether the region was changed** in its job error: `load_failed_region_unchanged` (it failed while reading: nothing of the region was touched) or `load_failed_region_may_be_changed` (it failed after the point of no return: the terrain and settings may be replaced and the objects not). A load **replaces** the region's objects, terrain and settings: objects that are no-copy stay, and the archive's own no-copy
objects are not loaded (the console's rule). `dryRun` counts what the archive holds without loading it (it reads the whole file on the request, so it takes about as long as reading it, and **is charged to the write rate class**, not the read one). **An archive is bounded**: `[AdminApi] content_max_archive_mb` (the file's size and the bytes of all its entries once decompressed: a gzip bomb) and `content_max_entry_mb` (one entry), both in [configuration](configuration.md#adminapi); over them is `400` before a job starts, or a failed job. The XML of an object or of the region settings in an archive may not carry a DOCTYPE (no entity is expanded or fetched).

**Terrain routes answer at once** and take the region's lock; they are refused with `409 region_busy` while a job holds the region (an archive load replaces the terrain at its point of no return). A changed heightmap is
sent to the region's viewers at once and written to the database with the region's next terrain tick. Heights are meters, within -10000 and 10000: **an operation is judged by its result** (the heights it would leave must be finite and within that range, so an elevate of 2000 on terrain at 9000 is `400` and changes nothing), not only by its operand. `fill`, `revert` and `load` replace the terrain and need `confirm`.

**The XML object formats (`save xml`, `load xml2`), the `export` commander and the inventory archives have no route** (ADR 0037): content is an OAR and a heightmap. The audit line of a content
route carries the file's name (`file <name>`; the one free-form field, safe because the rules above have refused every character outside their set) and never the folder's path.

### Look-alike names

([unicode.md](unicode.md#look-alike-names) has the whole design.) Account names are Unicode, so a name can be made to look like another ("B0b" beside "Bob", a Cyrillic "а" for a Latin "a", a Unicode hyphen for a hyphen-minus). Names that are **unique** (accounts, groups, regions, estates) are unique **by confusable skeleton within their own set** (UTS 39: two names whose skeletons are equal look alike), and the `names` routes are the operator's side of that: the list of **reserved name patterns** (`*halcyon*`, `admin`, ...; seeded by core upgrade 20 and the operator's to change), the report of names that exist already and conflict, the backfill that records the skeletons of the accounts and groups that exist, and a search for the display names that look like a name (display names are **not** held to the rule: many people decorate them with other scripts, so this is how an operator finds who is posing as a name). **A route changes no name and no display name.** Every scan is one page of at most 200 names with the cursor of the next; a refusal of a name is always `409 name_unavailable` with the message "That name cannot be used.", which names neither the rule, the pattern nor the name that matched. `[NamePolicy] Confusables = off | warn | refuse` (default `refuse`) is the grid's switch; the `names:override` scope with `allowReservedName` on `POST /v1/users` and `POST /v1/regions` makes the grid's real staff accounts and regions possible. Served by the user server (`scaling: shared-state`: the tables are in the core database, any copy answers, and a pattern edit is seen by every process within five seconds).

**The profile is wide, the skeleton is not.** An account name may hold every Han ideograph (every `Unified_Ideograph`) and the small and historic kana, so a resident whose name uses a rare character can have it ([unicode.md](unicode.md#the-identifier-profile)). **A rare variant of a taken name is the same name**: `confusables.txt` maps U+20BB7 to U+5409, so 𠮷田 and 吉田 are one name to the grid, and whichever is created second is refused `409 name_unavailable` (180 of the 82,478 characters added have such a prototype). The same holds for a group, a region and an estate. Nothing that exists is changed or re-checked.

**What an operator sees of the keys.** The user server records the keys of the accounts and groups that hold none at every start, in the background (page by page with a pause, and it logs at Info "N of M account names have no key" when it begins and a line when it ends), so a crash halfway, an account made between the upgrade and that task, an account the website toolkit made and a grid that ran in `warn` and moved to `refuse` are all completed by a restart. `GET /v1/names/status` and the first page of `/conflicts` count them for the whole set. A name every key of which another name holds (a look-alike made beside another) stays without a key: that is a conflict, which `/conflicts` lists, and nothing changes it. A key can also lose its owner (a crash between recording the key and storing the account); `GET /v1/names/orphans` lists those and `DELETE /v1/names/orphans/{set}/{key}` frees one (only an orphan: never the key of a name that exists).

**`names:read` shows account names and ids without `users:read`.** `/conflicts` lists the accounts that look alike with their ids, `/lookalikes` lists display names with the ids of their accounts and `/orphans` the ids of the owners of keys. That is intended: an operator who can read look-alikes sees those names. The scope model is not changed for it; a role that must not see account names must not hold `names:read` (the `observer` template does not).

### Sign-up invitation codes

ADR 0051 decisions 5 and 14; [getting-in.md](getting-in.md#invitation-codes) has the whole design. A grid that lets people in by invitation hands out **codes**: 20 characters of Crockford's base 32 (100 random bits) shown in four groups of five (`7M3K9-Q2W4E-R5T6Y-8P1ZX`), typed back in any letter case with spaces or dashes anywhere. A code is shown **once**, in the answer that makes it, and kept only as its SHA-256: no list, log line, audit line or idempotency record holds one, and a copy of the table cannot be used to sign up. A code has a number of uses (one, any count or unlimited) and a lifetime (a week by default, from one hour with no upper limit, or none); it may be for one account name; a use is taken by one conditional statement of the database, so however many sign-ups race for the last use exactly one has it, and a use whose account could not be made is given back. Revoking or retiring a code never touches the accounts it made.

The two bulk actions on codes act on **a filter** (a state, the account that made the codes, a time) and **say what they did** (`retired`; `cleared` and `usesRemoved`): `retire` stops what can still be used, `clear` deletes what can no longer be used, with its record of uses. A bulk action with no `state` is refused. The user server sweeps the codes that ended more than `[SignUp] invite_history_days` (default 90) days ago every hour, on every copy. Served by the user server (`scaling: shared-state`: the tables are in the core database, any copy answers). `halcyon-admin sign-up invite`, `invites`, `revoke-invite`, `clear-invite`, `retire-invites` and `clear-invites` are the commands.

### Estates

The `estates` routes (`estates:read`, `estates:write`) are the minimum ADR 0033 point 2.6 asks for: one operator call that puts a region in an estate, with a way to see the estates and to set an estate's owner and managers.
**The user server serves them** (`scaling: shared-state`, as the user server is: it holds nothing in memory, any copy answers any request; the estate data layer moved to `Halcyon.Framework`, so no running region is needed), over the estate tables in the core database; a column or a list at a time, never the whole estate row,
so a region process that saved the estate's other settings a moment ago is not overwritten. An owner or manager must be an account (`404 user_not_found`), a region must be one the grid knows, and **a change of owner or manager
revokes that account's admin API tokens**, as the in-world editor's does (the answer's `revocation` says whether it was `applied`, `recorded`, `failed` or `no_store`).

**A running region keeps the estate it loaded, and writes it back.** A region process holds its estate's owner and managers in memory and saves **the whole row** (and the manager list) at the next in-world estate change by anyone, so an owner or manager changed behind its back would be silently reverted: a removed compromised owner would return. So **`PUT /v1/estates/{id}/owner` and `/managers` answer `409 estate_region_running` while any region of the estate is registered with the grid** (the estate map joined to the grid's `regions` table, which a region leaves when it is taken offline or shuts down cleanly), and change nothing. Take each region offline first (`DELETE /v1/running-regions/{id}` on its process), change the estate, bring the regions online (`POST /v1/running-regions`): they then load the new owner and managers. A region whose process crashed stays registered (the grid keeps no heartbeat) until it is brought online and offline again, so the check errs towards refusing. The check and the write are not one step: a region that comes online between them loads the old values only if it started in that instant. `PUT .../regions/{regionId}` is not refused (a running region keeps the estate it is in until it is offline and online again, and it does not write the map back). There is no route to create or delete an estate or to change its other settings (access lists, price, flags): those stay in-world.

### Diagnostics

The `show` commands an operator needs are JSON reads under **`diagnostics:read`**, and the process's log is a stream under the same scope; the level of the log is one write under **`diagnostics:write`** (a scope of its own, not in the `observer` template). **No route returns a secret**: not a capability's path (`GET /v1/running-regions/{id}/agents/{agentId}/capabilities`
lists **names** only; a path is a bearer secret for the agent's session, and `show caps` at the console is the one place it is printed), not an email, a password hash or a salt (the owners are listed by name), not a connection string, a token, or anything `config get` shows. A test runs every read of a region process, and its log stream, against a seeded agent, capabilities and account, and fails if any answer
carries one. The reads are in the [route table](#routes): `agents`, `owners`, `objects/{uuid}` and `agents/{agentId}/capabilities` of a running region (a region process), `GET /v1/users/password-stats` (the user server: five counts) and `GET /v1/process`. **There is no `queues` route** (the command's per-client report has been empty for a long time), **no `threads` route** (the command was deleted: a release build had nothing to show) and **no `stats` route**: statistics are read from the metrics backend ([metrics](metrics.md)). `show http-handlers` and `show childseeds` stay at the local console (they print capability paths).

**The log stream** (`GET /v1/diagnostics/log`, the simulator, the user server and the grid server, each about **its own** log: a client addresses the process it means) is the process's log lines as server-sent events: `id: <run>-<line>`, `data: {"line", "time", "level", "text"}`, the last 1000 lines first (or those after `Last-Event-ID`), an `event: gap` where lines were missed, and a heartbeat comment every 15 seconds at which **the token is checked again** (revoked, expired or without the scope, and the stream ends; a reconnect gets the usual `401`). At most **16 streams per process** (`503` past it) and **3 per administrator** (`429`: a login and the service tokens it made count together); a stream lives at most an hour and the client resumes. It is **the log and nothing else**: it reads the console appender (the one the process's log configuration names `Console`), so a command's output, which does not pass through an appender, is never in it, and one caller cannot read another's. The appender's level is the stream's level (**except for the API's own audit lines, which the appender always shows**: see the level route); the log file's is not touched. A process whose log configuration has no such appender answers `503 unavailable`.

**Redaction: the stream cleans every line, before it is kept.** A log is written by every corner of Halcyon and by libraries, and a line can carry what its author never meant it to: a capability URL, a token, a connection string with its password, an exception message that quotes an argument. "Do not log secrets" is the rule for code; this is the rule at the one place the log leaves the process, so that a mistake elsewhere is not a leak through the API. Each line is cut back to the last whitespace before 8 KiB (a line with no whitespace in its first 8 KiB is replaced whole) and then every one of these is replaced by `[redacted: <kind>]`, in this order: a PEM private key block; a **capability path** (everything after `/CAPS/` (or `CAPS/` with no slash before it, as in `path=CAPS/x`), `/cap/`, `/lslhttp/`, `/lslhttps/`, `/offline-hook/` or `/offline_hook/`, also percent-encoded: the viewer's, Aperture's and the inventory service's capabilities, a script's URL, the offline hook's secret); a JSON web token, a `Bearer` credential (`Bearer x`, `bearer: x`), a `Digest` credential (all its `name="value"` pairs) and an `authorization:` header's value; the user and password of a URL (`scheme://user:password@host`); a **connection string** (two or more `key=value;` pairs with connection keys such as `Server`, `Database`, `Uid`, `Pwd`, the whole run, host included); the **value of a secret-named key** (`key=value`, `key: value` or `"key":"value"`, where the name contains `password`, `passwd`, `pwd`, `secret`, `token`, `key`, `credential`, `connection`, `authorization`, `hash`, `salt`, `signature`, `session` or `circuit`, anywhere in it and in any case, or is exactly `ses` or `sid`); a **password hash** in its encoded form (`$argon2id$...`, `$2b$...`, `$6$...`); a **secret-sized blob** (40 or more characters of base64 or base64url that mix letters and digits: an admin API token is 64; or 40 or more hexadecimal digits, a SHA-256 for one); and an **email address**. A line the rule cannot check within 250 ms (a line built to be slow) is replaced whole. The rule is `Halcyon.AdminApi.Diagnostics.LogRedaction` and is tested with hostile lines of every kind.

**What the rule cannot do.** It recognises shapes, not secrets: a short password in a sentence ("the password is hunter2"), a capability that is a bare UUID with no path around it, and a 32-digit hexadecimal hash with no key in front of it (which is what a UUID without dashes looks like) pass. Those are the log statement's to avoid, and the code never logs them (`docs/security.md`); the rule is the net under that, not a replacement. It errs towards redacting too much (`monkey=banana` holds `key`), and the audit lines of the API, which carry only ids, are not touched. **What `observer` now sees** (it holds `diagnostics:read` and `users:read`; the template is unchanged): (1) **the cleaned log** of every process it can reach. The redaction removes secrets by shape; it does not remove what is not secret, so the log still carries **administrators' login addresses** (`Account <id> logged in from <address>` and the refused-login lines), **user ids** and **token ids** (each audit line names who did what: `user <id> token <tokenId>`, where a token id labels a token and is never the token), region names, agents' names and the ids of what they touch, and whatever text a resident or script put into a line that was logged; (2) **resident names**, through `GET /v1/running-regions/{id}/owners` (every owner of objects in a region, by name) and `.../agents` (who is in the region, child agents and bots included); (3) **where an avatar stands**: `GET /v1/running-regions/{id}/objects/{uuid}` returns the position of **any part, attachments included**, so an observer who learns an avatar's attachment id (from the log or the owners list) can read where that avatar is; and (4) the account search and `GET /v1/users/password-stats` (`users:read`): account names and ids and five counts, never a hash. That is watching a grid, which is what the template is for. **If it is too much for a role**, do not edit `observer` (a built-in template cannot be changed, and narrowing it would change what existing observers can do): create a **custom template without `diagnostics:read`** (and without `users:read` if account names are too much), `PUT /v1/role-templates/{name}`, and apply that to the account instead of `observer`; the account then holds exactly the scopes you listed.

**The level** (`PUT /v1/diagnostics/log-level` `{"level": "INFO"}`, answered with `{level, previous}`) is a write: `diagnostics:write`, the write rate limit, an audit line (`op diagnostics.log-level.<level>`; the level is one of four fixed words, nothing the caller typed is logged). **It takes `DEBUG`, `INFO`, `WARN` or `ERROR` and nothing else**: `ALL` (below `DEBUG`), `FATAL` and `OFF` are `400`, so one request can neither flood the console nor silence it; the console's `set log level` keeps the full range. It sets the console appender's threshold, which is the terminal's, `docker logs`' and the stream's, **not the log file's**. **In a container the console is the only log** (the images have no file appender: `deploy/docker/log4net.halcyon.config`), so the route must not be able to hide an audit line there, and it cannot: (1) the appender is told to **show the audit logger's lines whatever its threshold** (`AnsiConsoleAppender.AlwaysShow`; the appender's other filters still apply), so at `ERROR` every `[ADMIN-API] user ...` line still reaches the terminal, `docker logs` and the stream, and every other line is subject to the level as before; and (2) a level change writes **its own audit line before it is applied**, `outcome started`, then the usual line with `outcome ok` (a change that fails or is refused ends with `failed` or `refused`), so the record of the change exists even if something later stops the process logging. A holder of `diagnostics:write` can still silence everything but errors and the audit lines, and can read the log less well, but cannot act without a trace. The console's own `set log level` has the same exemption (it sets the same threshold); a threshold configured in the log configuration file is likewise bypassed by the audit logger only, and a filter in that file (a level-range filter, say) still applies to it.

### The text of an alert

An alert (the three alert routes, and a countdown's message) is **at most 230 characters** (`400` with the limit named, past it: a viewer cuts a longer one) of plain text: a format character (the bidirectional overrides and isolates, zero-width space and joiners, the soft hyphen), a control character (a line break and a tab too), a line or paragraph separator, an unpaired surrogate and a private-use or unassigned code point are refused (`400`) because they would let an alert read other than it is or hide what it says. Letters, marks, digits, punctuation, symbols and emoji are text.

### The password check

`POST /v1/users/credentials:check` (`users:authenticate`, the user server) tells a website whether a resident's name and password are right, so that the website can sign the resident in without keeping a password of its own ([ADR 0052](adr/0052-a-websites-account-jobs-through-the-admin-api.md) point 4). It is **not a login**: it issues no token and no session, writes no `lastLogin` and no login-history row, asks for no terms and honours no remembered computer. `POST /v1/auth/login` stays administrator-only (`auth:login`) and is unchanged.

The request is `{"name", "password", "code", "address"}`:

- **`name`** is read as a person types it (`First Last`, or a single name), by the one reader the grid's other name fields use. Text that is no name at all is answered `refused`, not `400`, so a typo and a wrong name look alike. **`password`** and **`address`** are required strings; **`code`** is a string or left out (empty counts as left out). An unknown member (`firstName` and `lastName` included), a duplicate member, a non-string value or a body that is not a JSON object is `400 invalid_request`. A name part over 64 characters, a password over 256 or a code over 64 is no resident's and is answered `refused` at once. Such a request is counted in the rate class, audited and measured like any well-formed one, and nothing of it is looked up, counted against the login's limits or kept.
- **`address`** is the address of the resident at the website, which the check counts against (the per-address limits). A missing, malformed, unspecified, multicast or broadcast address is `400 invalid_request` before anything is counted or looked up, and so is an IPv4 address with a leading zero in a part (`010.0.0.1`, `1.2.3.04`: some software reads such a part as octal and some as decimal, so there is no such spelling; a part that is a single `0` is fine). The message names the field, never the value. A loopback or private address is accepted (a resident behind a home network, or a test grid, is real). **The caller's own address** (read behind `[UserServer] trusted_proxies` as the admin login's is) is accepted too, and logged as a warning at most once an hour per token: a website that sends its own address as the resident's puts every resident in one bucket of the address counters, which the warning lets an operator notice. The log line names the token, never an address.
- **The address must be the connection's.** Send the address of the connection the website is serving, as the website's own trusted proxies give it, never one taken as it stands from a header the visitor can set (`X-Forwarded-For` and the like): whoever chooses the address chooses whose counters fill. The address counters are only as good as the website's honesty; a caller that invents addresses is stopped by the ceiling per account and the rate class, below.

The answers:

| Answer | Meaning |
| --- | --- |
| `200` `{"result": "good", "userId": "...", "firstName": "...", "lastName": "..."}` | The password is right (and, for an account with a second factor, so is the code). The names are the account's stored names. `"recoveryCode": true` is added when a recovery code was the code and was spent |
| `200` `{"result": "second_factor"}` | The password is right, the account has a confirmed second factor and no code, or a wrong one, was sent. Ask the resident for the code and call again with it |
| `200` `{"result": "refused"}` | Anything else: an unknown name, a wrong password, a blocked or deleted account, an account below the grid's login level, a try the login throttle (the viewer login's counters, read, or the check's own) or the gate of logins being checked refused, an account over the check's ceiling, a second factor locked or refused for the address. **The body is the same bytes for every reason**, and the time of the check is spent for each, so the answer says nothing a guess could use |
| `400 invalid_request` | The request is not one (above) |
| `409 password_check_off` | `[Security] throttle_viewer_logins` is off, or `[AdminApi] rate_limit_authenticate_per_minute` is `0`. The check reads the viewer login's throttle and is bounded by its rate class, and refuses to run without either: with no limit it would be an unlimited way to guess passwords. Answered before the body is read, and says nothing about any account |
| `503 unavailable` | The account lookup, or the account's second factor (its state or its key), could not answer. Never read as `refused` or `good`. A `503` does not promise that nothing was counted: a lookup that failed before the try was counted counts nothing, but the second factor's count for the name and address is raised before its row is read, so a `503` from the second factor can follow a counted wrong code. A `503` from the second factor comes only after a right password. A counter that cannot be read is `refused`, not `503`: the check fails closed |
| `401`, `403`, `429` | The API's own: no or a bad token, a token without `users:authenticate`, the `authenticate` rate class spent (with `Retry-After`) |

How the check runs:

- **One function with the sign-in page.** The check and the sign-in page of the grid pages call the same `LoginService.CheckSignIn`, so they cannot drift apart: the throttle, the gate, the block and level tests and the second-factor test are one piece of code.
- **The viewer login's counters are read, never written.** The check refuses a name and address, or an address, that is over the viewer login's limit ([security.md](security.md#throttled-logins)) as a viewer login would, and adds nothing to those counters, a right password included: nothing a website does makes the viewer login or the sign-in page refuse anyone. It counts its own tries and failures under counters of its own (the same limits, a purpose of its own, kept in the same store), and a right password forgets only its own count for that name and address. A try over any of them is answered `refused` like a wrong password. A wrong password is not held back by slowing: it costs one password check, as everywhere. The check takes a slot of the gate of logins being checked under the resident's address; a full gate is `refused`.
- **The ceiling per account.** `[Security] throttle_password_check_account_failures` (default 30) is the most wrong passwords the check takes for one account in an hour, from every address together. Over it the check refuses that account, a right password included, until the hour has passed, with the same `refused` after the same time as every other refusal. A right password does not lower it, and the viewer login and the sign-in page never read it. A caller that invents an address for every call defeats the address counters, and is bounded by this ceiling for each account and by the rate class overall ([security.md](security.md#the-password-check-of-a-website)).
- **Cost.** A well-formed request costs one password check whatever the answer: an unknown name spends the time of a check, and a refusal that would have read the account reads a row as well, so the time says nothing about which of the two it was. Only a right password reaches the second-factor check. A field over its bound, text that is no name and a full gate are answered at once.
- **What is typed is a password.** The text in `password` is hashed into the form the viewer sends (`$1$` and an MD5) before it is compared, so the viewer's own hashed form typed into a form is a wrong password, and a password that begins with `$1$` works. The sign-in page does the same; a viewer login is unchanged.
- **Two-factor login.** A right password never gives `good` for an account with a confirmed second factor on its own. A code is looked at only after the password is right; a recovery code works with its spaces and dashes forgiven and is spent (the log says so by account id, never the code); the limits and the lock are the viewer login's ([getting-in.md](getting-in.md#two-factor-login)). A remembered computer is neither honoured nor made. **A code, a recovery code too, is spent by the check that sees it**, and a retry after an answer was lost does not get it back: `Idempotency-Key` is not read here, so the website asks the resident for a new code (or the next recovery code) instead of sending the same one again.
- **Administrator accounts are answered like any other** and read against the viewer counters. The check gives no token, no session and no scope, whoever the account is.
- **`Idempotency-Key` is ignored**, and nothing of the request is stored: not in an idempotency record, and the audit line says `op user.credentials-check`, `target` the account's id or `-`, and one `outcome` word (`good`, `good-recovery-code`, `second-factor`, `refused`, `unavailable`); never the name, the password, the code or the address. **The login's own shared lines in the log are not the route's**: a try that a throttle or the gate refuses is logged by the login, and that line names the address. A website's account should therefore not hold `diagnostics:read`, because the log stream shows those lines.
- **Rate class.** The check is counted in the `authenticate` class (`rate_limit_authenticate_per_minute`, 120) whatever its answer, because a stolen token must not be a free way to guess; a request that is malformed counts nothing. A class of `0` is not "no limit" here: it turns the check off (`409 password_check_off`). The check also feeds the metric `halcyon.credentials.checks` ([metrics.md](metrics.md)).

**Reach the API over TLS, or over loopback**: the body carries a resident's password (and a code), which a plain connection across a network shows to anyone on the path. `halcyon-admin` has no command for it: an operator checks no password by hand. What bounds a leaked token and how to end one is in [security.md](security.md#the-password-check-of-a-website).

### Confirmation, idempotency, rate limits, audit

- **`confirm`** is a typed field of the one request, never a prompt and never state held on the server. Missing: `400 confirmation_required` with `expected`; wrong: `409 confirmation_mismatch`. The comparison is exact
  (case, spaces). Every route marked destructive in the code is checked by a test that sends it no `confirm` and a wrong one.
- **`Idempotency-Key`** (8 to 64 characters from letters, digits and `. _ ~ -`) on a `POST` that starts an operation: the answer is kept 24 hours per administrator, route, **process** (its name, or the region's id) and key, so a store shared by several processes never replays one process's answer to another, and a repeat returns the same answer (the same
  job id) with `Idempotent-Replay: true` and runs nothing. The same key with a different body is `422 idempotency_key_reused`; a repeat while the first is still being served is `409 request_in_progress`. A refused or failed request is not kept, so
  it can be retried with the same key. If the operation was done and only its record could not be stored (the shared store went away after the work), the answer is the operation's own with the header `Idempotency-Record: not-stored`, not a `503`: a retry with that key would run again, and the header says so. The record is in the shared store when the token store is (`SET NX PX`; Valkey and Garnet), and in the process's memory with the memory token store, where it is bounded (100000 records: the oldest answered one makes room, a request in progress is never evicted, and with nothing else to evict a new request with a key is `503`, nothing done).
- **Rate limits** per administrator (a service token counts with its creator) and class, over a fixed minute, in the same store: `rate_limit_read_per_minute` 300, `rate_limit_write_per_minute` 60, `rate_limit_destructive_per_minute` 6,
  `rate_limit_announce_per_minute` 10 (an alert reaches every agent: the spam route), `rate_limit_authenticate_per_minute` 120 (the password check of a website: the guessing route, with a budget of its own so that a website's sign-ins and its creator's other operations do not share one), each `0` (no limit) to 100000, except `rate_limit_authenticate_per_minute`, where `0` turns the password check off. Past it `429 too_many_requests` with `Retry-After`. A refused request (`400`, `401`, `403`, a confirmation, an
  idempotency replay) counts nothing; reads are counted and not audited.
- **What is not limited and what is audited.** A refused `confirm` (`400` or `409`), a replay of an `Idempotency-Key` and any other refused request are **audited but not counted against the rate limits**: a loop of wrong confirmations is not slowed (it does nothing), and the audit line says `refused`. An estate manager's in-world **"restart region"** still ends in the same restart: it restarts **the whole process and every region in it** (there is no per-region restart), through the same one restart as the route, with no `confirm`, no rate limit and no typed audit line (the viewer is the interface, and the estate permission is the guard).
- **Who can see who is in a region.** `diagnostics:read` (which the **`observer`** template holds) reads `GET /v1/running-regions/{id}/agents`: the ids, names, kinds (root, child, bot) and region of **every agent of every running region of the process**, child agents and bots included, and `GET /v1/running-regions/{id}/owners`: who owns objects there, by name. That is live presence data about residents. It is a deliberate first version (the owner may narrow it later, for example to a scope of its own); grant `observer` accordingly.
- **Audit.** Every operation writes one line: `[ADMIN-API] user <id> token <tokenId> kind <user|service> op <operation> target <region id or process name> outcome <ok|refused|failed> job <id|->` (an operation that can reduce what is logged, the log level, writes an extra line with `outcome started` first). **The audit logger is exempt from the console's level**: raising it with the level route or the console never hides an audit line. It names the administrator by
  id and carries **no free text**: not an alert's message, a name an operator typed, a token, a password or a capability path. One helper writes it. A bulk operation (`sign-up.applications.reject`) adds `detail <words>`: `key=value` words built by the route from its own constants and counts (a state word, whole numbers, times as seconds since the epoch), checked against a closed set of characters and never from a field an operator typed.

### Jobs and events

**What a caller sees of a job.** The result of a `content.*` job (a scan, a load, a save) names files in the content folder and counts what an archive held, so a caller who holds `jobs:read` but **not `content:read`** gets the job (kind, target, state, progress, error) with its **`result` left out**, on `GET /v1/jobs`, `GET /v1/jobs/{id}`, a cancel's answer and every event of `GET /v1/events`. The `observer` template holds `content:read` and sees them.

A route that can take more than a few seconds answers `202 Accepted` with `Location: /v1/jobs/{id}` and `{jobId, state, kind, target}`; a client polls `GET /v1/jobs/{id}` or watches `GET /v1/events`. A job id is
`<run>-<n>`: the process's run tag and a number, so an id from before a restart is `404 job_not_found` and says the process restarted (**jobs are per process and in its memory**: a restart ends them). Finished jobs are kept
`[AdminApi] job_retention_minutes` (60) and at most 500 per process. `GET /v1/events` is server-sent events: `event: job` with the job document, `id: <run>-<n>`, `Last-Event-ID` to resume, `event: gap` where events were
dropped, a heartbeat comment every 15 seconds **at which the token is checked again** (a revoked or expired token ends the stream), at most 16 streams per process and **at most 3 per administrator** (a login and the service tokens it made count together; a fourth is `429 too_many_requests`; the console stream is held to the same), and **a stream lives at most an hour**: it then ends, and the client reconnects with `Last-Event-ID` and loses nothing the process still keeps. `DELETE /v1/jobs/{id}` cancels a job where its work can
stop (a countdown, a queued job) and needs the scope that started it in addition to `jobs:read`.

## There is no remote console

The admin API has **no console routes**: no `POST /v1/console/commands`, no `GET /v1/console/stream`, no scope that runs a command line. The rule ([ADR 0019](adr/0019-one-admin-api-opaque-tokens.md) Amendment 2,
[ADR 0037](adr/0037-typed-operations-in-the-admin-api.md) decision 14) is that nobody needs the console: every task an operator does has a typed route that calls the service or module method directly, with typed arguments,
a scope of its own, a confirmation where it destroys something, an audit line and a rate limit ([typed operations](#typed-operations); [admin-operations.md](admin-operations.md) is the audit of every console command and
says what replaces it, or why it was deleted). A console command line is the wrong interface for an API: it is parsed text, it has process-global state (the "selected region" one caller changes for every other),
it takes paths on the server's disk, and the one scope that could run it, `console:execute`, was equivalent to every scope (the console can reset any account's password, and that account then logs in with whatever it holds).
So the API has no place that runs a command line, and no scope that makes every other scope's boundary optional. **The scopes `console:execute` and `console:read` do not exist**: a token or template that still names one is read back without it, with one log line. The process's log
is `GET /v1/diagnostics/log` (`diagnostics:read`): the log, cleaned of secrets, and never a command's output. A request for either old path is the ordinary `404` on every process.

The viewer's in-world region console (the `SimConsoleAsync` capability an estate manager has) is not a way in either: it answers `help` and nothing else, and no line a viewer sends reaches the process's console, at any god level.

**The local console stays**, as the developer's tool at a terminal (`[Startup] console`, `local` or `basic`): it is not a way into a running grid, and nothing an operator needs depends on it. What it still has that has no
route, and why (`admin-operations.md` lists each command):

- **Developer-only**: `forcegc`, `force update`, `debug scene|crossings|oars|http|eq|permissions` (`debug scene` has a route as well: [the lag-storm lever](#the-lag-storm-lever)), `bypass permissions` and `force permissions` (a route for either would be a way to disable a region's
  permission checks remotely), `predecode-j2k`, `get script status`, `trace disable all`, `modules list|unload`, `terrain stats|newbrushes`, `show collisions`, `show updates`, `show remotes`, `show http-handlers`,
  `httprequest queuelength|debug`, `config get|set|save` (`config get` reads secrets) and `command-script` (runs any command from a file).
- **Secret-bearing**: `show childseeds` prints capability paths, which are bearer secrets for an avatar's session. (`show caps` has a route that lists the capability **names** only: no route returns a path.)
- **The console's own mechanics, and what only the terminal can do**: `change region`, `help`, the levels `ALL`, `FATAL` and `OFF` of `set log level` (the route takes `DEBUG`, `INFO`, `WARN` and `ERROR`), and the start-up
  command file of the user server (`ensure user`, which the Compose test grid uses; `create user` and `reset user password` have routes).
- **Not relevant, local-only, kept**: the messaging server's `clear cache` and `register` (it hosts no admin API: they are never remote). (`modules list|unload` stay.)

The commands judged not relevant to Halcyon (the XML and XML2 object formats and the `export` commander, `load iar` and `save iar`, the `sun`, `wind` and `tree` commands, `trust reload`,
`terrain effect`, `edit scale` and `show modules`: `edit scale` resized every object of a name in every region with no owner check, and the module list is fixed in the code) and the dead ones (`show queues`, `show threads`, `clear assets`, `trace script`, `Add-InventoryHost`, `modules load`, `test-inventory`) are deleted, each with a test that they are not there.


## Setting up the token store

`[AdminApi] token_store` says where tokens, revocation markers and login-throttle counters live, and the grid's shared store
([configuration.md](configuration.md#sharedstore), ADR 0034, `[SharedStore] connection`) is the server they live on:

- **`auto`** (the default): the shared store when the process has one (`[SharedStore]` names it), this process's memory when it
  does not. The log says which at start-up.
- **`memory`**: inside the process, whatever `[SharedStore]` says. Tokens vanish when it stops, and no other process sees them. It is
  for **a single user server** while you try the API. **It is not for a grid, and not for several
  copies of a service**: a token made by one process is unknown to the next, so an operator who logs in on one copy is refused on
  another, a revoke reaches one copy only, and a service token made on a region is gone at that region's first restart. With no
  `[SharedStore]`, `auto` is this, and the process logs "Token store: in this process" as a reminder.
- **`resp`**: require the shared store, a RESP-compatible server (Valkey, Garnet or Redis) that every process serving the API
  shares; with no `[SharedStore]` the API does not start. This is the setting for a grid. A token made on the user server works on
  every region at once, a revoke is seen by all of them at once, and tokens survive a restart of any Halcyon process. The API uses
  plain commands only (no scripting, no modules), so each server's default configuration works.

A process that is set to `resp` and cannot reach the server **stops its start-up** (the reason is in the log); one that loses
the server later answers `503` to everything that needs a token until it is back, and viewers and regions are not affected
(fail closed).

### What the server must do

The server also holds each user's **not-valid-before marker**, the record of a revoke-all, which has no expiry. If it loses
that key, everything it revoked is valid again. So (details and reasons in
[configuration.md](configuration.md#sharedstore)):

1. **`maxmemory-policy noeviction`** (Valkey's and Redis's default; managed services often change it), or no `maxmemory` at all.
   A full server then refuses writes, which the API reports as `503`, instead of quietly dropping a marker. At start-up the API
   reads the policy and logs a warning when it is another (a server that refuses `CONFIG`, as managed ones do, is not checked).
   Garnet has no eviction of this kind.
2. **Persistence**: keep what it writes across a restart, or a restart from an old snapshot forgets recent revocations (and
   every service token made since). Valkey and Redis: `appendonly yes` and `appendfsync everysec`. Garnet: `--aof`, with
   `--aof-commit-freq` for how often it commits and `--recover` so that a start reads what was saved (check Garnet's
   documentation for your version). The API logs a note at start-up when the server says it keeps none. If the whole store
   is lost, every token is lost with it, which is safe: everyone logs in again, and the website needs a new service token.
3. **A password** (or an ACL user), **a private network**, and **TLS** (`ssl=true` in the connection) when the server is not on
   the same host. Anyone who can write to the server can write a principal document for a token of their own, so access to it
   is as powerful as `tokens:admin`.

### The settings

| Setting | |
| --- | --- |
| `token_store = "resp"` | Environment: `HALCYON__ADMINAPI__TOKEN_STORE=resp`. `auto` (the default) does the same once `[SharedStore]` is set; `resp` also refuses to start without it. |
| `[SharedStore] connection` | The server, as StackExchange.Redis writes a connection: `valkey:6379`, with options after commas: `valkey.internal:6379,password=...,ssl=true`. A connection that **carries a password** is accepted only from the environment, `HALCYON__SHAREDSTORE__CONNECTION`: in a settings file it stops start-up. |
| `[SharedStore] connection_file` | Instead of `connection`: a file whose whole content is the connection, as one line (a mounted Kubernetes or Compose secret, or a file only the service account can read). A relative path is from the configuration directory. Set one of the two, never both. |

`[AdminApi] resp_connection` and `resp_connection_file` are removed (ADR 0034): a configuration that still sets either stops the
API starting, with a message naming `[SharedStore] connection`.

The user and grid servers read `[AdminApi]` from `HALCYON__ADMINAPI__*` environment variables only (so a `Halcyon.toml` shared
with a simulator does not start a second listener); a simulator reads either. Every process that serves the API needs the same
store and its own `listen` address.

```sh
# a process of a grid: environment (the password never in a file of settings)
export HALCYON__ADMINAPI__ENABLED=true
export HALCYON__ADMINAPI__LISTEN='10.0.0.5:9701'
export HALCYON__ADMINAPI__TOKEN_STORE=resp
export HALCYON__SHAREDSTORE__CONNECTION='valkey.internal:6379,password=...'
# or, from a file that holds only the connection:
export HALCYON__SHAREDSTORE__CONNECTION_FILE='/run/secrets/halcyon-store'
```

### Valkey

Valkey (BSD-3-Clause, Linux Foundation) is the recommended server on Linux. Install it from your distribution's packages (apt,
dnf, apk and others) or run the container image. **Valkey is not officially supported on Windows** (its installation page says
so and suggests WSL): on a Windows host use Garnet, or run Valkey in a container or in WSL.

```sh
# a configuration file with the three requirements (keep it readable by the server only)
cat > valkey.conf <<'EOF'
requirepass CHANGE-ME-from-your-secret-store
maxmemory-policy noeviction
appendonly yes
appendfsync everysec
EOF

docker run -d --name halcyon-valkey --restart unless-stopped \
  -v "$PWD/valkey.conf:/etc/valkey/valkey.conf:ro" -v halcyon-valkey-data:/data \
  -p 127.0.0.1:6379:6379 \
  valkey/valkey:9.2 valkey-server /etc/valkey/valkey.conf
```

On a package install the same three lines go in `valkey.conf` (usually `/etc/valkey/valkey.conf`) and `systemctl enable --now
valkey` runs it (the unit's name depends on the distribution). `-p 127.0.0.1:6379:6379` publishes the port to this machine only: for a grid on several hosts bind it to the private
network's address instead, never to every address. The image in the tests is `valkey/valkey:9.2`, pinned by digest in the
Compose file.

### Garnet

Garnet (MIT, Microsoft) is a RESP server written in .NET, and the recommended one on **Windows**; it runs on Linux too. It is
started with command-line switches (or a `garnet.conf` named by `--config-import-path`).

```sh
# Windows or Linux, with the .NET SDK: install the dotnet tool, then run the command it installs (a release download also works)
dotnet tool install -g garnet-server
GarnetServer --port 6379 --bind 127.0.0.1 --auth Password --password CHANGE-ME --aof --aof-commit-freq 1000 --recover
```

```sh
docker run -d --name halcyon-garnet --restart unless-stopped -p 127.0.0.1:6379:6379 \
  ghcr.io/microsoft/garnet:2.2.12 --auth Password --password CHANGE-ME --aof --aof-commit-freq 1000 --recover
```

The image in the tests is `ghcr.io/microsoft/garnet:2.2.12`. Check where your Garnet version writes its AOF and checkpoints
(`--checkpointdir`, `--logdir`) and keep that directory on a volume that survives a restart. **A Windows service:** Garnet's documentation,
gives no recipe for one, so none is given here: run it under the service wrapper you already use for other
programs, and make it start before the Halcyon processes.

### The Compose test grid, and what a real deployment changes

The test grid ([deploy/compose/README.md](../deploy/compose/README.md)) has a `valkey` service: `valkey/valkey:9.2` (pinned by digest),
started with `--requirepass`, `--protected-mode yes`, `--maxmemory-policy noeviction` and `--appendonly yes`, its data in the
`valkey-data` volume, a `valkey-cli ping` healthcheck, and **no published port**. The user server and both regions have the
API on (`*:9701`, `*:9702`, `*:9703`, not published), `token_store = resp`, a `service_healthy` dependency on `valkey`, and
the connection in `HALCYON__SHAREDSTORE__CONNECTION`. Its password is a **throwaway that is in the repository**
(`HALCYON_VALKEY_PASSWORD`, default `halcyon-test-valkey`). The seeded Test User has been granted nothing and cannot log in to the API; the
README has the one command (`hc-database --access-apply administrator`) that changes that. The developer overlay publishes Valkey and the three listeners on `127.0.0.1`.

A real deployment changes:

- **the password**: your own, from a secret, never the test one; into the processes by `HALCYON__SHAREDSTORE__CONNECTION`
  from the secret store or `connection_file`, never in a settings file or an image;
- **the network**: the store on a private network only, with a firewall that admits the Halcyon hosts; TLS (`ssl=true`) when it is
  not on the same host; the admin API listeners on loopback, a private network or behind TLS ([below](#the-listener-and-tls));
- **persistence**: the data volume on storage that you back up and that survives the host, and a check that `appendonly` is on;
- **the image**: a version you choose and pin, and a plan to update it;
- **the account**: one that holds `auth:login` and the scopes it needs (the grid owner's, or better a dedicated administrator account, given
  access with `hc-database --access-apply administrator`) for logging in.

### The listener and TLS

`listen` defaults to `127.0.0.1:9701` (loopback only). Anywhere else, **without TLS the password and every token cross the
network in the clear**, and the process logs a warning at start-up. Either set `tls_certificate` (and `tls_key`, unless the
key is in the certificate's PEM file) so the listener speaks only HTTPS, or keep the listener on loopback or a private network and put a
TLS-terminating reverse proxy in front. A proxy must pass the `Authorization` header and must not balance several processes behind
one address (each region process's routes are its own). Behind a proxy every login comes from the proxy's address; see
[Concepts](#concepts) for what that does to the login throttle.

## Examples

Run these against a process whose API is on: the user server of a grid (`[AdminApi] enabled = true`), or a region for the `tokens` route and the typed operations
(for the Compose grid the address is `http://net:9701` from inside the network, or a published port). The account must hold
`auth:login` ([what a login gets](#what-a-login-gets)).

**Log in** (the token is shown once; a login lasts 60 minutes unused and 12 hours at most):

```sh
read -r -s -p 'Password: ' PW; echo
TOKEN=$(printf '{"name":"Grid Admin","password":"%s"}' "$PW" |
        curl -sS -X POST http://127.0.0.1:9701/v1/auth/login -H 'Content-Type: application/json' --data @- | jq -r .token)
unset PW
```

```powershell
$login = Invoke-RestMethod -Method Post -Uri http://127.0.0.1:9701/v1/auth/login -ContentType 'application/json' `
    -Body (@{ name = 'Grid Admin'; password = (Read-Host 'Password') } | ConvertTo-Json)
$headers = @{ Authorization = "Bearer $($login.token)" }
```

**What the token holds:**

```sh
curl -sS http://127.0.0.1:9701/v1/auth/whoami -H "Authorization: Bearer $TOKEN"
```

```powershell
Invoke-RestMethod -Uri http://127.0.0.1:9701/v1/auth/whoami -Headers $headers
```

**Make a service token** (for a program; here only `diagnostics:read`, to read what a process says about itself, ending a year from now). The token is in the `201` answer, once:

```sh
curl -sS -X POST http://127.0.0.1:9701/v1/tokens -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
     --data '{"label": "monitoring script", "scopes": ["diagnostics:read"], "expiresAt": "2027-11-16T00:00:00Z"}'
```

```powershell
$service = Invoke-RestMethod -Method Post -Uri http://127.0.0.1:9701/v1/tokens -Headers $headers -ContentType 'application/json' `
    -Body (@{ label = 'monitoring script'; scopes = @('diagnostics:read'); expiresAt = '2027-11-16T00:00:00Z' } | ConvertTo-Json)
$service.token; $service.details.tokenId
```

**Read a process, and stop it** (on the process that serves the address; the typed routes of [typed operations](#typed-operations) have the bodies):

```sh
curl -sS http://127.0.0.1:9702/v1/process -H "Authorization: Bearer $SERVICE_TOKEN"        # name, run id, regions: needs diagnostics:read
curl -sS -X POST http://127.0.0.1:9702/v1/process/alerts -H "Authorization: Bearer $SERVICE_TOKEN" \
     -H 'Content-Type: application/json' --data '{"message": "Restart in 5 minutes"}'        # needs announce:write
```

**Follow the process's log** (needs `diagnostics:read`; `-N` stops curl buffering; resume with
`-H 'Last-Event-ID: <the last id>'`):

```sh
curl -sS -N http://127.0.0.1:9702/v1/diagnostics/log -H "Authorization: Bearer $TOKEN"
```

**List and revoke**:

```sh
curl -sS http://127.0.0.1:9701/v1/tokens -H "Authorization: Bearer $TOKEN"                       # your live tokens, never the token itself
curl -sS -X DELETE http://127.0.0.1:9701/v1/tokens/<tokenId> -H "Authorization: Bearer $TOKEN"  # one, by its identifier
curl -sS -X POST "http://127.0.0.1:9701/v1/tokens/revoke-all?user=<account id>" -H "Authorization: Bearer $TOKEN"   # all of an account's
curl -sS -X POST http://127.0.0.1:9701/v1/auth/logout -H "Authorization: Bearer $TOKEN"        # this token
```

```powershell
Invoke-RestMethod -Method Delete -Uri "http://127.0.0.1:9701/v1/tokens/$($service.details.tokenId)" -Headers $headers
Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:9701/v1/tokens/revoke-all?user=$($login.details.userId)" -Headers $headers
```

The next request with a revoked token gets `401`, in every process.

## Troubleshooting

Turn on the process's log (`[ADMIN API]` lines) first: it says why the API did not start, and logs the refusals (one line per
status, route and caller in ten seconds) without ever writing a token, a password or a command line.

| What you see | Why, and what to do |
| --- | --- |
| Nothing listens on the address | `enabled` is false (the log says "Off"), or a start-up problem stopped the whole process (a `[ADMIN API]` fatal line names the setting: the address, a missing certificate, `token_store = "resp"` with no connection, a connection that carries a password in a settings file), or the RESP server could not be reached at start-up. Two processes cannot share an address: each needs its own `listen` |
| `GET /v1/capabilities` does not list a group, or a route is `404` | That process does not serve the group: the messaging server hosts no API; a grid region and the grid server serve no accounts, and **no process serves a console** (a region: `tokens` and the typed operations; the grid server: `tokens`, `console`, `process`, `jobs`, `events`), so `POST /v1/auth/login` goes to the user server |
| **`503` on everything but `/v1/health`, and `/v1/health` says `down`**: the **store is down** | The API fails closed. Check the Valkey or Garnet server and the network to it; the log says "Lost the connection to the RESP token store" and, when it is back, "reachable again". Viewers and regions are not affected. A store that is full under `noeviction` also refuses writes (`503`): raise `maxmemory` or find what filled it |
| `503` with `Retry-After: 1` on a login | This process is already checking its limit of logins (`login_max_pending`), or your address already holds its share of them (`login_max_pending_per_address`), or the account's permissions changed while the token was being issued: try again |
| `503` on `GET /v1/diagnostics/log` or `GET /v1/events` | Sixteen streams are already open on that process; close one |
| **`401` on a token that worked** (it is **revoked**, or has lapsed) | Every refusal looks the same on purpose. Causes: the token was revoked (logout, `DELETE`, a revoke-all); a login passed its idle timeout (60 minutes) or its 12-hour cap; a service token reached its `expiresAt`; the **account lost access** (a scope removed, estate manager roles changed, an operator's password reset), which revokes every token it holds, service tokens it made included; the store lost the data (no persistence) or you changed to another store; the process uses `memory` and restarted; a proxy dropped the `Authorization` header. Make a new token. `401` is never retried by a program |
| `401 invalid_credentials` on a login | The name or password is wrong, the account is blocked, or it does not hold `auth:login`: all the same answer, no sooner than a second after the request |
| `403 forbidden` on `scopes:apply`, a grant or a removal, though the token has `access:write` | The request would grant or remove a scope the caller does not hold (the answer does not say which): the whole request is refused and nothing changed. Check `GET /v1/auth/whoami` against the template's list or the account's scopes. A service token never holds `auth:login`, so it cannot apply `observer` or `administrator` |
| `409 last_holder` | The removal would leave that scope with no account that can use it: no other account holds it that exists, is not blocked and holds `auth:login`. Removing `auth:login` from the only usable holder of a scope is refused for the same reason. Grant it to another account that can log in first, or use `hc-database --access-remove` on the server, which warns and goes ahead. A scope [granted one by one](#scopes-granted-one-by-one) has no last holder to protect and never answers this |
| `409 name_taken` | An account with that first and last name exists (case does not matter), a soft-deleted one included: its name is kept |
| `409 password_required` | The account is blocked in a way that cannot be undone (it has no Argon2id hash: an old account blocked with `NoPass`, or a deleted one). `PUT /v1/users/{id}/password` gives it a password and keeps it blocked; then unblock |
| `403 forbidden` on a password, block, unblock or delete, though the token has `users:write` | The account holds a scope the token does not (the answer does not say which). A service token never holds `auth:login`, so it cannot manage an account that holds it; use a login that holds every scope the account holds |
| `409 location_taken`, `port_taken`, `name_taken` or `region_exists` on a region definition | Another definition has that location, that external host and UDP port, that name (case and accents do not matter) or that id. Nothing was written; `GET /v1/regions?name=` finds the other one. The same `httpPort` is not a collision |
| A region process stops at start with "the admin API refused the token" or "No region definition is for port N" | `region_info_source = "adminapi"`: the `region:self` token ([how a region process reads its definition](#how-a-region-process-reads-its-definition)) is wrong, revoked or for another port (make one with `POST /v1/regions/{id}/tokens`), or no definition has `httpPort` N (`[Network] http_listener_port`). The log says which; the token is never in it. A definition changed to another `httpPort` after the token was made needs a new token |
| `409 definition_invalid` on `GET /v1/regions/by-port/{port}?format=regionxml` | A stored definition of that port cannot be written as region XML: it has no owner or a name the rules refuse (a row written by SQL or by an older release). The message gives its id; `PUT /v1/regions/{id}` with an `ownerId` or a valid `name` fixes it. The JSON read still lists it |
| `400 owner_required` | A region definition needs `ownerId`, an account's id and not the nil UUID, and an update cannot clear it |
| A region process does not start a region though a definition exists | The definition is `enabled: false` (the log has an `Info` line naming it): `PUT /v1/regions/{id}` `{"enabled": true}` and restart the process |
| `409 too_many_templates` | There are 100 custom templates already; delete one. Replacing one that exists is still allowed |
| `400 token_in_query` | A token was in the URL, query or path. It is **revoked** if it was valid. Send it in the `Authorization` header only |
| `403 forbidden` | The token lacks the route's scope. `403 scope_not_held` when making a service token: the creator lacks a scope it asked for. A token made with the scope `console:execute` (which does not exist) holds no scope that works: make a new one |
| **`429` with `Retry-After`** on a login: **throttled** | This address failed 10 times in 15 minutes to log in as one name (`throttle_admin_name_failures`), or 30 times whatever the name (`throttle_admin_address_failures`). The refusal ends with the window, whatever the password. Other addresses are not affected. **Slowing:** separately, after five failures against a name from anywhere, each further failed login is answered a quarter second later, up to three seconds (`throttle_slowing_max_seconds`); a correct password is never held back by it. Behind a reverse proxy everyone shares one address, so one attacker can lock the administrator out for the window: raise the two limits or reach the login directly ([Concepts](#concepts), [security.md](security.md#throttled-logins)) |
| **A stream ends** by itself | It checks the token every 15 seconds, at each heartbeat, and ends when the token was revoked, lapsed, or the store cannot be reached (a reconnect then gets `401` or `503`). It also ends when the process stops, or the client or a proxy drops it (a proxy that buffers or times out an idle response: switch its buffering off; the stream sends `X-Accel-Buffering: no`). A resumed stream sends `Last-Event-ID` and gets what it missed; an `event: gap` says how many lines were lost |
| The log warns "Listening on ... without TLS" | The listener is off loopback with no certificate: set `tls_certificate` or put a TLS proxy in front |
| The log warns the store's `maxmemory-policy` is not `noeviction`, or notes it keeps no append-only file | Fix the server ([the settings above](#what-the-server-must-do)) |
| The log warns the clock is out by more than a minute | The process's clock and the store's differ; tokens are judged by the store's clock, so only the note matters, but fix the time source |
| Tokens vanish at every restart | `token_store` is `memory`, or the store has no persistence |

## Operator's checklist

Before the API is reachable from anywhere but the machine itself:

1. **Decide whether the grid needs it at all.** `enabled` is off by default. A grid whose website drives the grid manager, or an operator who
   wants the typed routes (there is no remote console), turns it on in the processes involved.
2. **Run a store, and it is not the memory store** (a grid): Valkey or Garnet, `noeviction`, persistence on, a password, a private
   network. Back up its data.
3. **Give each process its own `listen`**, on loopback or a private address, and put TLS on the listener or a TLS proxy in front;
   a firewall admits only the hosts that need it. Never publish an admin API port to the internet.
4. **Set `token_store = "resp"` and the connection** in every process that serves the API, the password from the environment or a
   file, never a settings file.
5. **Use a dedicated administrator account** (granted `administrator`, with a long password) for making tokens. Log in, make what you need,
   log out. **Know who holds the powerful scopes**: `GET /v1/scopes/process:control/holders` (it stops processes), `moderation:write` and `content:write` (they delete and replace content), `access:write` and `tokens:admin`.
6. **Make service tokens with the fewest scopes, an expiry, and a label that says what each is for**, and store them as secrets.
   Remember that **`process:control` stops every region of a process**: grant it to one service that needs it, and to nothing else.
   Service tokens carry their creator's user id: a change to that account ends them.
7. **Write down how to revoke**: `DELETE /v1/tokens/{id}` for one, `POST /v1/tokens/revoke-all?user=` for an account (the emergency
   button). A block through the API revokes the account's tokens itself; **revoke by hand an account that a website blocked** by writing the `users` table, which Halcyon does not see.
8. **Rotate** tokens before they expire and when anyone who knew one leaves; test that `401` reaches the program that uses it.
9. **Watch the log** for `[ADMIN API]` warnings (no TLS, eviction policy, no append-only file, clock, lost store connection) and
   for refused attempts.
10. **Test the failure**: stop the store and see `503`; revoke a token and see `401` at once; let a stream run and see it end after
    a revoke within 15 seconds.
11. **A reverse proxy** needs the login throttle's limits raised, or the login reached directly ([Concepts](#concepts)).
