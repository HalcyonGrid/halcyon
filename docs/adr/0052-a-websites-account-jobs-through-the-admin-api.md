# 0052. A website's account jobs through the admin API: a password check that goes through the login's own limits, account changes under the takeover rule, and the grid's counts, all served by the user server

- Status: Accepted (2026-12-22; the six questions answered by the owner the same day: the recommendations). Amended before release (2026-12-23, the owner, after the security review): the check reads the viewer login's counters and writes only its own, it has a ceiling of wrong passwords per account of its own, a rate class of `0` turns the check off, and the typed password is always a password
- Date: 2026-12-22
- Decided by: the owner for the policy (a website reaches through the API what it can, not through the database; the password check answers for an account that may log in to the API, under the viewer login's throttle, which it reads and never writes, a ceiling per account of its own and the viewer login's two-factor rule, and gives no access to it; these routes are served by the user server alone, with nothing changed on the region side; a schema change, if any, is additive); the design below is the worker's, for the owner's acceptance
- Refines: 0036 (decision 2: the `administrator` template is every scope an account may hold **except a scope granted one by one**; decision 4: such a scope is exempt from `last_holder`), 0044 (a rename is checked as a new name is, and the old name's keys stay with the account)
- Read with: 0019 (one admin API, service tokens), 0037 (the typed operations' one path: rate limits, `Idempotency-Key`, the audit line), 0047 (a minor only adds), 0051 (the sign-in page's password and second-factor checks, which the password check shares), 0032 (scaling), 0033 (a complete grid on its own)

## Context

A website beside a grid does some account jobs by writing Halcyon's tables, because the admin API has no route for them:

- **Checking a resident's password**: its own sign-in, the old password before a change, a marketplace's check of a buyer. `POST /v1/auth/login` issues a token only to an account that holds `auth:login`, so it is no way to check a resident's password, and a website that reads `users.passwordHash2` and verifies the Argon2id hash itself does so outside every limit the grid puts on guessing.
- **Changing an account**: its name, its email, its home, its preferences (instant messages to email, listing in the directory) and its partner.
- **Counting**: residents online, accounts in all, logins in a period, the numbers a website's home page shows.

What the API has for accounts is in [admin-api.md](../admin-api.md#accounts-through-the-api): creating an account, reading and searching, setting a password, blocking, unblocking and soft-deleting, each write one transaction in `MySQLAdminAccounts` that checks the takeover rule (`AdminScopes.EscalationByTakingOver`: the caller holds every scope the account holds) against the grants it locked. A service token never holds `auth:login`, so a website's token manages players and cannot touch an account that can log in to the API.

The grid pages' sign-in page (ADR 0051) already checks a resident's password from a web form: `WebSignInService.SignIn` asks `LoginService.CheckSignInPassword` (the viewer login's gate, `LoginGate`, and its throttle, `LoginThrottle.Viewer`, with the same counters by account and by address; every refusal after the time of one password check), reads the account again from storage, refuses a blocked or deleted account and a login the grid's level refuses, and asks `LoginService.SecondFactorForSignIn`; a code is checked by `AccountTwoFactor.Verify`, whose counters and lock are the viewer login's. The password check of this record is that path with an API in front of it.

This record designs those three jobs, and it fixes the rules that every route a website uses follows, so that a route added later for another job (estates, groups, land, inventory, money) is made the same way and nothing here has to be undone for it.

## Decision

### 1. Where the routes live, and what they touch

**The user server serves every route of this record**, in the admin API route groups it already serves (`users` and `grid`). It owns every table they touch: `users`, `userpreferences`, `agents`, `LoginHistory` and `name_skeletons` in the core database. No route reaches into another service's tables: the one fact from elsewhere, where a home region is, is asked of the grid server by the call the login already makes for a home region (`RegionProfileService.RequestSimProfileData` by region id). **Nothing changes on the region side**, and no message between processes changes.

**No schema change.** Every column exists (`users.partner`, the home columns, `email`, the name columns; `userpreferences`; `agents.agentOnline` with its index `online`); logins in a period are counted from `LoginHistory`, one row per viewer login session, written by the user server at each login, with an index on `login_time`; the skeleton keys are in `name_skeletons`. The rolling-upgrade test needs nothing new for this record.

`scaling: shared-state` (as the user server is): every value is in the core database or the shared store, any copy answers any request, and the one cache (the counts, point 6) has a stated bound.

### 2. The rules every website route follows

These hold for the routes of this record and for every route added later for a website's job.

1. **A route belongs to the service that owns its data**, the one writer of the tables behind it. When a table moves to another service, the route moves with it and keeps its path; which process serves a route group is in [admin-api.md](../admin-api.md#routes) and in each process's `GET /v1/capabilities`.
2. **Paths.** An attribute of a thing is set with `PUT /v1/<things>/{id}/<attribute>` and cleared with `DELETE` on the same path; an action that is no attribute is `POST /v1/<things>/<noun>:<verb>` (as `scopes:apply` and `blacklist:purge`). A path takes an id, never a name.
3. **Scopes.** A route group's ordinary pair is `<group>:read` and `<group>:write`, the group being the path's first segment. A power that the group's write must not imply has a name of its own (`names:override`, `users:authenticate`). A scope that can reveal or move what an administrator's ordinary work does not need is **granted one by one** (point 3).
4. **The takeover rule on every route that changes an account**: the caller must hold every scope the account holds that an account may hold, checked in the write's own transaction against the grants it locked, after the `auth:login` rows are taken (the order every account write takes). A route that changes two accounts applies it to each. A login holds `auth:login` for the rule and a service token does not, so a website's token changes players and never an account that can log in to the API. The one exception is a route that answers about an account and gives no access to it: the password check (point 4).
5. **Idempotency.** A `PUT` or `DELETE` sets a state: repeating it changes nothing more and answers `changed: false`. A `POST` that creates or moves something takes an `Idempotency-Key` ([admin-api.md](../admin-api.md#confirmation-idempotency-rate-limits-audit)); where a repeat would do harm (a payment, a delivery) the key is required, and when the route is served by several copies of a service the key is kept with the data it protects, in the owning service's database, because the per-process record of the API does not hold across copies. **A route whose request or answer carries a secret ignores the key and stores nothing of the request.**
6. **Audit.** Every write, and every password check, writes one line in the form of the account routes (`[ADMIN-API] user <id> token <tokenId> kind <user|service> op <operation> target <account id> outcome <...>`): ids and words from a closed set, never a name, an email, a password, a code or an address. Reads are counted against the read rate limit and not audited.
7. **Answers.** A success answers `changed` and the state after the change. A refusal is `{error, message}` with a fixed message that names the field and what it must be, never the value. A conflict with stored state is `409`.
8. **Data a running region holds.** Data a running region holds in memory and writes back is changed through that region or refused while it runs (the estate routes' rule). Data a region only reads from a copy is written by its owning service, and the route states how long a region may keep the old value.
9. **Callers of an older process.** A website treats `404` and `405` from a route as a user server of the previous minor (ADR 0047 point 3) and does what it did before; it does not keep that answer for long, because during a rolling upgrade copies behind one balancer differ.

### 3. Two new scopes, and scopes granted one by one

- **`users:authenticate`**: `POST /v1/users/credentials:check` (point 4). **Granted one by one**: it is in no role template, `administrator` included. A website's account must be given it on purpose, by someone who holds it (`PUT /v1/users/{id}/scopes/users:authenticate`) or on the server (`hc-database --access-grant users:authenticate`), the way the first holder gets it.
- **`grid:read`**: `GET /v1/grid/counts` (point 6): the grid's public figures. Nothing under it is secret; a read added to it later must be as public. It is in `administrator` by that template's definition and not in `observer`.

**A scope granted one by one** is in a list in the framework beside `AdminScopes.AccountGrantable` (one name: `users:authenticate`). Two rules of ADR 0036 change for it, and for nothing else:

1. **`administrator` is every scope an account may hold, less the scopes granted one by one** (ADR 0036 decision 2). Applying `administrator` never grants `users:authenticate`; a test holds the template to that rule, and `docs/admin-api.md`'s template row to the template.
2. **`last_holder` does not guard it** (ADR 0036 decision 4). `last_holder` keeps the grid administrable; no administration needs this scope, and an operator must be able to take it away in an incident (a website's token leaked) without first granting it to someone else. Removing it from its last holder, or blocking that holder, is allowed and revokes as any removal does; giving it again is `hc-database --access-grant`.

A login carries `users:authenticate` like any scope it was granted, so an administrator who holds it can check passwords with their own login. The recommended set-up is **a dedicated account for the website** that holds `auth:login`, `tokens:admin` and the scopes the website's token needs, and makes that token; it is the only holder of `users:authenticate`.

**A rate class of its own.** The password check is counted in `RateClass.Authenticate`, `[AdminApi] rate_limit_authenticate_per_minute` (default **120**, at most 100000; `0` turns the password check off, answered `409 password_check_off`, because with no limit the check would be unlimited), per administrator as every class is (a service token counts with its creator), so a website's sign-ins and its creator's other operations do not share a budget. A check counts whatever its result; a malformed request counts nothing.

### 4. The password check

`POST /v1/users/credentials:check`, scope `users:authenticate`, rate class `Authenticate`.

```json
{ "name": "Jane Doe", "password": "...", "code": "123456", "address": "203.0.113.7" }
```

`name` is the text the visitor typed, read by the rule the viewer login and the grid pages read it by (`AccountRules.TryReadTypedName`: composed, trimmed, split at the first space or dot, one word a single-name account), so a website asks for the name in one field, as the viewer does, and every way in reads a name the same way; `code` is optional; `address` is the visitor's address as the website saw it, and is required.

| Answer | When |
| --- | --- |
| `200 {"result": "good", "userId", "firstName", "lastName"}` | The password is the account's, within every limit, the account may log in, and its second factor (if it has one) was given and is right. The names are as stored. `"recoveryCode": true` is added when the second factor was a recovery code (the resident should make new ones). |
| `200 {"result": "second_factor"}` | The password is right and the account has a confirmed second factor, and `code` is missing or wrong (a wrong code is counted). |
| `200 {"result": "refused"}` | Every other outcome about the account: no such name, a wrong password, a blocked or deleted account, a login the grid's level refuses, a try a throttle refuses, an account over the check's ceiling, a full gate, counters that cannot be read, a second factor locked by too many wrong codes, a field longer than any resident types, a `name` that the rule reads as no name. **One answer, one shape.** |
| `400 invalid_request` | A body the route cannot use: not JSON, a member it does not know, `name`, `password` or `address` missing or not a string, an `address` that is no IP address, or one no visitor has (unspecified, multicast or broadcast). The message names the field, never the value. Nothing is counted or looked up. |
| `409 password_check_off` | The viewer login's throttle is off (`[Security] throttle_viewer_logins = false`), or the rate class is `0`: with no limit the check would be unlimited, so it is off, as the sign-in page is. Answered before the body is read; it says nothing about any account. |
| `503 unavailable` | The account could not be looked up (the database did not answer), or the account's second factor could not be read; after the time of a password check, and nothing about the account is said. The token store being away is the API's usual `503`. |
| `401`, `403`, `429` | The API's own: a token refused, a token without `users:authenticate`, the caller past its rate class (`Retry-After`). None of them is about the account. |

**The path.** The route and the sign-in page call **one function**, made of the steps of `WebSignInService.SignIn` and placed beside `LoginService` in the framework: `CheckSignInPassword` (the gate, the viewer throttle, the password), the account read again from storage, `IsBlockedOrDeleted`, `LoginLevelAllows`, `SecondFactorForSignIn`; the route then checks `code` with `AccountTwoFactor.Verify`. A fix to one is a fix to both.

**The throttle.** The check reads the viewer login's counters (`LoginThrottle.Viewer`, `[Security] throttle_viewer_*`) and never writes them. It refuses a name and address, or an address, that is over the viewer login's limit, as a viewer login would refuse it. It counts its own tries and failures under counters of its own, with the same limits and a purpose of its own, which it reads beside the viewer login's and which the viewer login and the sign-in page never read. So guesses through a website add up with a viewer login's whenever the check decides, and no website, nor a stolen token that names a resident's real address, can make the viewer login refuse anyone. A guesser gets at most twice the tries per name and address across the two doors. A right password forgets the check's own failures for that name and address, never the viewer login's. The gate's slot is taken under the visitor's address, so one address cannot fill the gate. A wrong password is counted and its answer is not held back by the name's slowing, as on the sign-in page: a caller who holds the token can ask in parallel, so a held-back answer would not bound it; the ceiling and the rate class do.

**The ceiling.** At most `[Security] throttle_password_check_account_failures` wrong passwords (default **30**, 1 to 1000000) per account in an hour, from every address together, through this check only. Over it the check refuses that account, right password or not, until the hour has passed, with the one `refused`; a right password does not lower it. The viewer login and the sign-in page never read it. A stranger using a website's public form from many addresses can lock a resident out of that website's sign-in for the hour, never out of the viewer. A stolen token gets at most that many guesses an hour at any one account, an administrator's included.

**What is typed is a password.** The check, and the sign-in page with it, treat the text in `password` as a password always: it is hashed into the form the viewer sends before it is compared, so the viewer's own hashed form (`$1$` and an MD5) typed into a form is a wrong password, and a password that begins with `$1$` works.

**The single refusal** is the table's `refused`: a blocked or deleted account is refused as a wrong password is, and so is every limit. `second_factor` is told only to a caller who gave the right password.

**The timing.** Every well-formed request about an account takes the time of one password check, refused or not: an unknown name spends the time of a check (`SpendTheTimeOfACheck`), a refusal also spends the read of an account row, so that it costs what the read a right password makes costs, and only a right password goes on to read the second-factor state and to check a code. Two answers are fast on purpose and say nothing about an account: a field past its bound (256 characters of the typed name or 64 of a name part, 256 of a password, 64 of a code: the sign-in page's bounds), a `name` the rule reads as no name, and a full gate.

**Two-factor login.** An account with a confirmed second factor is never `good` on its password alone. `code` takes a code from the authenticator app or a recovery code (spaces and dashes forgiven); it is checked only after a right password, so a code is never spent on a check that would fail, and the counters, the limits and the lock are the viewer login's (five wrong codes per account and address in 15 minutes, ten per account in an hour, then a lock that doubles from 15 minutes to a day). A remembered computer is not honoured and none is made. A website that asks the code on a second page sends the password again with it, as the viewer does; no state is kept on the server between the two.

**Administrator accounts.** The check answers for an account that may log in to the API exactly as for any other, under the viewer login's throttle, the check's ceiling and the viewer login's two-factor rule, and gives no access to it: no token, no session, no scope. It reads the viewer login's counters, not the admin login's: it is the password a viewer login of that account already checks.

**The visitor's address.**

- **Missing or malformed**: `400`, before anything is counted or looked up. A website always knows the address of the request it is serving; an answer that says so at once is better than a shared bucket that fills.
- **Unspecified, multicast or broadcast**: `400`, as malformed: no visitor has one.
- **Loopback and private addresses** are accepted (a website on the operator's network, a test grid).
- **The website's own address** (the address the request came from, as the API sees it behind `[UserServer] trusted_proxies`): accepted and counted, and the log says so at most once an hour per token (by its identifier), because every visitor then shares one count: a stranger can lock any resident out of that website's sign-in for the window (not out of the viewer, where the resident has an address of their own).
- **What the address cannot do**: the per-address limits are only as good as the website's honesty. A caller that holds the token and invents addresses is bounded by the ceiling for each account and by the rate class, the gate and the cost of an Argon2id check overall, not by the address counters. The address a website sends is the address of the connection it is serving, as its own trusted proxies give it, never one from a header the visitor sets: a visitor who chooses the address chooses whose counters fill. That is the price of a password check for a website, and the reason the scope is granted one by one.

**The audit line**: `op user.credentials-check`, outcome `good`, `good-recovery-code`, `second-factor`, `refused` or `unavailable`, and `target` the account's id when the name resolved to one (`-` otherwise). No name, password, code or address. A recovery code spent is also logged by id, as the sign-in page logs it. The outcome is counted in a metric of the login meter, `halcyon.credentials.checks` (`halcyon.outcome`: `good`, `second_factor`, `refused`, `unavailable`), with its row in `docs/metrics.md`.

**What it does not do**: it does not count as a login (no `lastLogin`, no `LoginHistory` row, no session), it does not ask the terms, and it ignores an `Idempotency-Key` (rule 2.5: the request holds a password).

### 5. Account changes

All five are `users:write`, rate class `Write`, in the `users` group, and share these rules:

- **The takeover rule** (rule 2.4) on the account, and for a partner on both accounts. `403 forbidden`, nothing changed, no scope named. The order of the checks is the one `PUT /v1/users/{id}/password` has: malformed input (`400`), the account's existence (`404 user_not_found`), then the takeover rule, in the one locked read.
- **A soft-deleted account changes nothing**: `409 user_deleted` (undo the delete first, with a password and an unblock). A blocked account may be changed: a block is about logging in.
- **An account with an in-world god level** may be changed: none of these writes gives the caller a way into the account (only a password does, and `PUT .../password` refuses a god avatar).
- **The profile this process holds is dropped** after the change (`UserProfileManager.ForgetProfile`), as the account routes do; another copy of the user server keeps its copy for at most `[UserServer] profile_cache_seconds` (0 by default, at most 60).
- **Tokens, browser sessions and the viewer session are not ended**: no change here takes access away.
- `503 unavailable` when the database cannot be reached, nothing changed.

#### Name: `PUT /v1/users/{id}/name`

```json
{ "firstName": "Jane", "lastName": "Doe", "allowReservedName": false }
```

- **The rules of a new account's name** ([admin-api.md](../admin-api.md#routes), `POST /v1/users`; ADR 0044): 1 to 32 characters each, NFC, from the identifier profile; `lastName` left out or empty is `Resident` (a single-name account), and `Resident` in other letters is `400`.
- **The same name is not checked** (ADR 0044's acceptance): a name equal to the stored one is `200 changed: false`; a name that differs only by case is stored as asked, with no look-alike or reserved-pattern check, as a region's re-case is.
- **A real rename is checked as a new name is**: `409 name_taken` when another account has the name by the column's collation (the unique key `usernames` backs that against a race), `409 name_unavailable` ("That name cannot be used.") when its skeleton is another account's or it matches a reserved pattern, one message for both. `allowReservedName` needs `names:override` (`403` without it, whatever the name, judged first) and has its own audit line, `user.rename.override-reserved-name`, as creation has.
- **The skeleton keys**: the new name's keys are claimed for the account before the write (`NameGuard.Admit`, as creation claims them), and a refusal or failure after the claim releases **only the keys this request claimed** (a release by key, beside the release by owner that a failed creation uses). **The old name's keys stay with the account**: nobody else can take the old name or a look-alike of it, and the account may take it back. No existing name is affected (ADR 0044's condition).
- **Refused while the account is logged in**: `409 user_online` when its `agents` row says online. A logged-in avatar carries the name it logged in with from region to region, so a rename while it is in the world would split its name for everyone around it until its next login. A website logs the account off first (`POST /v1/users/{id}/logoff`, `sessions:write`), which also clears a row a crashed viewer left online. A login that started before the rename and ends after it carries the old name for that session.
- `200 {changed, firstName, lastName, name}`. Audit `op user.rename`.
- **Display names**: nothing in `display_names` changes. An account with no display name shows the new name; one with a display name keeps it, beside the new legacy name.

#### Email: `PUT /v1/users/{id}/email`

`{"email": "jane@example.org"}`, or `{"email": null}` to clear it. The rule of a new account's email: printable ASCII, one `@`, a dotted domain, at most 250 characters; two accounts may share one; the form of a deleted account's address (`deleted+<id>@deleted.invalid`) is `400`. `200 {changed}` (the address is not repeated). Audit `op user.email`. A grid has no reset of a password by email, so an email is no way into an account; the takeover rule applies all the same.

#### Home: `PUT /v1/users/{id}/home`

```json
{ "regionId": "<uuid>", "position": { "x": 128, "y": 128, "z": 25 }, "lookAt": { "x": 1, "y": 0, "z": 0 } }
```

The region is looked up through the grid server by id, as the login looks up a home region; one the grid does not know is `404 region_not_found`. `x` and `y` from 0 to 256, `z` from 0 to 10000 metres; `lookAt` is optional (default `(1, 0, 0)`), finite and not zero, and stored normalised. The write is the home columns together (`UserProfileFields.Home`: the region's handle and id, the position, the look-at), the same columns an in-world "set home" writes; the later of the two wins. `200 {changed, regionId, position, lookAt}`. Audit `op user.home`.

#### Preferences: `PUT /v1/users/{id}/preferences`

`{"imToEmail": true, "listedInDirectory": false}`, at least one of the two; one left out is kept as stored, or, with no `userpreferences` row, takes the in-world default (instant messages to email on, listing off, `UserPreferencesData.GetDefaultPreferences`). One upsert that names its columns. `200 {changed, imToEmail, listedInDirectory}`. Audit `op user.preferences`.

#### Partner: `PUT` and `DELETE /v1/users/{id}/partner`

**Both accounts agree, and the website has collected the agreement**: each resident has said so to the website, signed in, in the website's own way. `PUT /v1/users/{id}/partner` `{"partnerId": "<uuid>"}` is the website's statement that both agreed, and the route records it: it sets each account's `users.partner` to the other, and the audit line names the caller, its token and both accounts. **The proof of each resident's consent is the website's to keep**; the grid keeps the partnership and who recorded it.

What the route checks, in one transaction (the `auth:login` rows, then both `users` rows `FOR UPDATE` in id order, so two partnerships at once cannot cross):

- `partnerId` is another account (`400` for the account itself or a malformed id); both exist (`404 user_not_found`, without saying which); neither is soft-deleted (`409 user_deleted`);
- the takeover rule on **both** accounts (`403`);
- each account has no partner, or already has the other: `409 partner_taken` when either has someone else (naming neither). Two accounts already partnered with each other answer `200 changed: false`; an account whose row points at the other while the other's points at nobody (a row a website wrote) is completed.

`DELETE /v1/users/{id}/partner` ends a partnership **on the word of one of the two**, which is all ending one needs: it clears the account's `partner` and, when the partner's row points back, the partner's too, in one transaction with the same locks and the takeover rule on both rows it changes. No partner is `200 changed: false`. `200 {changed, partnerId}` for `PUT`, `200 {changed, formerPartnerId}` for `DELETE`. Audit `op user.partner` and `op user.partner-end`, the second account's id as the line's `subject`.

#### Reading what these routes set

`GET /v1/users/{id}` (`users:read`) gains three members: `home` (`{regionId, position, lookAt}`), `partnerId` (or `null`) and `preferences` (`{imToEmail, listedInDirectory}`, the defaults when no row is stored), so that a website shows a form without reading the database. The list of `GET /v1/users` is unchanged.

### 6. Counts: `GET /v1/grid/counts`

Scope `grid:read`, rate class `Read`, not audited.

```json
{ "asOf": "2026-12-22T10:00:00Z", "online": 42, "accounts": 3121,
  "logins": { "day": { "logins": 310, "residents": 120 }, "week": { "logins": 1900, "residents": 410 }, "month": { "logins": 7100, "residents": 860 } } }
```

- **`online`**: `agents` rows with `agentOnline = 1` (an index read). It is approximate, as the grid pages' status says: a viewer that crashed leaves its row online until the account logs in or off again, and an avatar held in the world while its viewer is late (ADR 0048) counts.
- **`accounts`**: every account but a soft-deleted one (blocked accounts count).
- **`logins`**: the viewer logins of the last 24 hours, 7 days and 30 days before `asOf`, counted from `LoginHistory` (`logins`: rows; `residents`: distinct accounts). Fixed windows, so the answer is one shape that caches. `LoginHistory.login_time` is the user server's local time (the writer converts with `Util.UnixToLocalDateTime`), so the windows are converted the same way, and an hour may be counted twice or not at all on the night a clock changes.
- **Cached for 60 seconds per process**, one caller computing at a time, a failed read not kept (as `GET /v1/users/password-stats`): a public home page is asked by every visitor, and two of the three figures are scans of whole tables. `asOf` says when the figures were read. The answer may be shown to anyone; a website may keep it as long as it likes.
- `503 unavailable` when the database cannot be read.

### 7. What a running region holds, and how a change reaches it

Nothing here pushes a change to a region; a region sees a change when it next reads.

| Data | What a region holds | How a change reaches it |
| --- | --- | --- |
| A resident's own name, on their avatar (name tag, chat, instant messages) | The name the avatar logged in with, carried with the agent from region to region | At the next login. A rename while logged in is refused (point 5), so this applies only to a row a crashed viewer left online |
| The name a region answers for an id (a viewer's name request over UDP, a script's name of an id, a parcel's owner name) | Its profile copy (`UserProfileManager`, `UserDataCaching.Region`). A profile read goes back to the user server after five minutes, but **a name lookup answers from any copy the region still holds, whatever its age**, and the copy of an avatar present in the region is kept unrefreshed while it stays | When the copy is replaced: a profile read after five minutes, the avatar leaving and five minutes passing, the region's cache of 250 profiles dropping it, or the region restarting. **The worst case has no fixed bound** (question 2) |
| Names in the display-names capability (`GetDisplayNames`) | Nothing: the region reads `users` at each request | At once; a viewer keeps a name for `[DisplayNames] CacheSeconds` (600 by default) |
| Partner (the profile window; partner rez, a parcel's partner access, the estate owner's partner) | The profile copy | Up to five minutes, or while the account in question is present in that region (question 3) |
| Home (teleport home) | The profile copy of the resident | Up to five minutes, or while the resident stays in the region they are in; the login reads the home from the user server |
| Preferences | Nothing: a region asks the user server at each use (`get_user_preferences`) | At once |
| Email | A resident's email is used by no region | Nothing to reach |
| Counts | Nothing | Nothing to reach |

A user server copy other than the one that made the change keeps its own profile copy for at most `[UserServer] profile_cache_seconds`; with it above 0, the old name can still log in on that copy within that time, and a password check there can resolve it.

### 8. During a rolling upgrade

The user servers are upgraded before the regions (ADR 0047 point 1); while some copies are of the previous minor, a request a balancer sends to one of them finds no route: `404`, or `405` where the older copy has a route on the same path for other verbs (`POST /v1/users/credentials:check` against its `/v1/users/{id}`). A website applies rule 2.9: it falls back to what it did before for that request. **The operator grants `users:authenticate` and makes the website's token after every copy is upgraded**: a previous-minor copy's access routes refuse the scope's name (`400 unknown_scope`), and its `hc-database` does not know it. After a rollback, a grant that names the new scope is skipped by a previous-minor copy at login with one log line (ADR 0036 decision 1), and a token that names it carries a scope no route of that copy asks for; nothing else is stored that an older process reads differently.

### 9. Why this fits a 10.x minor

Every change adds: new routes, two new scopes, one new setting with a default, one new metric, three new members of an answer (ADR 0047 point 3: answers are read by name). No table, column, index or stored format changes; no message between processes changes. The two refinements of ADR 0036 apply to the new scope alone, so no existing account, template or guard behaves differently. The one shared function (point 4) changes no behaviour of the sign-in page.

## Alternatives considered and not taken

- **The name in two members, `firstName` and `lastName`, as `POST /v1/users` takes it.** Each website would split what its visitor typed in its own way, and a name typed as `Jane.Doe` or as one word could be read differently than the viewer reads it. One `name` read by the framework's rule is read as the viewer and the grid pages read it. The routes that choose a name (`POST /v1/users`, the rename) keep two members: there the caller says exactly what the parts are.
- **A step token for the second factor, as the sign-in page has.** The page binds its step to the browser's cookie, which the server can see through the pages; through a website it can see nothing of the browser, and a step bound to the token proves nothing the token does not. The one-request form is the viewer's and the admin login's.
- **Answering the throttle with `429` and the lock with its own code.** It would tell a caller apart a wrong password and a limit on a name; the sign-in page gives one answer, and so does this.
- **The admin login's counters for an administrator's account.** The viewer login already checks that account's password with the viewer counters; a second set would let guesses be split between the two.
- **Counting a missing or malformed address under a shared `unknown` address** (as the account service's session exchange does). A website always has the address; a `400` tells its developer at once instead of silently sharing one bucket.
- **Refusing the website's own address.** It would break a grid where the website, the browser and the user server share one host (a developer's machine); a warning in the log says it.
- **Writing the viewer login's counters from the check.** A token holder who names a resident's real address could then make the viewer login refuse that resident (twenty calls in fifteen minutes), and a website knows its visitors' addresses.
- **A ceiling per account shared with the viewer login.** A stranger using a website's public form from many addresses could then lock a resident out of the viewer; the ceiling of this record locks out of that website's sign-in only.
- **No ceiling per account.** A stolen token that invents an address for every call would be bounded only by the rate class: 172,800 guesses a day at one account.
- **Putting `users:authenticate` in `administrator`.** Every administrator's login would be a password oracle over every account, other administrators' included.
- **A scope that a login never carries** (as `auth:login` is not carried). It would be a second kind of special scope; a dedicated account for the website gives the same separation with the rules that exist.
- **Counts under `users:read`.** A token kept by a website's public pages would then read every account's email; a narrow scope keeps such a token harmless.
- **Logins in a period by `users.lastLogin`.** It counts accounts whose last login is in the period, which undercounts any window that does not end now; `LoginHistory` has every session.
- **Releasing the old name's keys on a rename.** The old name would be free at once for someone else to take, while viewers and friends still know the resident by it.
- **A partnership recorded in two calls, one per resident.** The token holder can make both calls, so it proves nothing more, and it needs pending state between them.
- **Pushing a rename to the regions.** It needs a region-side change, which this record does not make (question 2).

## Consequences

- A website checks passwords, changes accounts and reads the counts without reading or writing Halcyon's tables, and needs no database account for those jobs.
- The check reads the viewer login's counters and writes its own; nothing a website does makes the viewer login refuse a resident. A leaked website token is a password oracle bounded by the ceiling for each account (30 wrong passwords an hour by default), by `rate_limit_authenticate_per_minute` overall (at 120 a minute, 172,800 checks a day for one creator) and by two-factor login, which an administrator's account should have; the operator ends it by revoking the token or removing `users:authenticate` from its account.
- The `administrator` template is every scope an account may hold but the scopes granted one by one; `docs/admin-api.md` and the test that holds the template say which scope it leaves out and why.
- A rename while the resident is online is refused; a website logs the account off first.
- Regions show an old name in name lookups, and keep an old partner and home, for as long as their copies last (point 7); a rename's worst case in a region has no fixed bound until a region-side change gives one.
- An account keeps the keys of every name it has had, so `GET /v1/names/status` and the conflict report count them as the account's.
- The grid pages' status keeps its own two counts; they are not changed by this record.
- Docs to keep in step: `docs/admin-api.md` (the scopes, the template row, the route table, "Accounts through the API"), `docs/admin-cli.md` (a command for each route but the password check, which `CommandTable.NoCommand` lists: an operator checks no password by hand), `docs/configuration.md` (`rate_limit_authenticate_per_minute`, `throttle_password_check_account_failures`), `docs/security.md` (the password check), `docs/getting-in.md` (the counters the check shares), `docs/unicode.md` (a rename is now a path that chooses a name), `docs/grid-features.md` (partners, row 20, and the counts), `docs/metrics.md`, `docs/compatibility.md`, the release notes and `docs/upgrading.md`.

## Questions for the owner

**Answered by the owner (2026-12-22):** the recommendations, all six.

The questions as put:

1. **Refuse a rename while the account is logged in** (`409 user_online`; the website logs it off first)? Recommendation: yes. Without it the resident's avatar keeps the old name until the next login while the profile and the display-names capability show the new one.
2. **Accept, for this minor, that a region's name lookups can show an old name with no fixed bound** (point 7), the display-names capability being fresh within `CacheSeconds`? Recommendation: accept for 10.1, and put a region-side change in a later minor: name lookups that honour the five-minute age of the copy they read (a small change), which bounds the staleness at five minutes and needs no new message.
3. **Accept that a partner set or ended reaches a region's permission checks (partner rez, a parcel's partner access, the estate owner's partner) within five minutes, or when the account leaves the region it is in?** Recommendation: accept; it is the bound a write straight into the database has, and the docs say it.
4. **Keep the old name's skeleton keys with the account for good** after a rename? Recommendation: yes; freeing them would let someone take the old name while others still know the resident by it. A route to free one on purpose can come later if a grid needs it.
5. **`users:authenticate` granted one by one: in no template and not guarded by `last_holder`**, with a dedicated account for the website? Recommendation: yes; the exemption from `last_holder` is what lets an operator take the scope away in an incident.
6. **The website's own address passed as the visitor's: accept it with a warning in the log** rather than refuse it? Recommendation: accept and warn; refusing breaks a single-host grid, and the cost of a website that does it falls on that website's own sign-in.

## Evidence

Read in the code of 10.1.0 as it was before these routes:

- `src/Halcyon.UserServer/Modules/WebSession/WebSignInService.cs` (the sign-in page's checks, the bounds, the read of a row spent on a refusal), `src/Halcyon.Framework/Communications/Services/LoginService.cs` (`CheckSignInPassword`, `CheckPassword`, `LoginLevelAllows`, `SecondFactorForSignIn`), `src/Halcyon.Framework/Communications/Services/SignInChecks.cs` (the result enums), `src/Halcyon.Framework/Security/LoginThrottle.cs` (`Viewer`, `AddressPart`, `ThrottleLimits`), `src/Halcyon.AdminApi/Auth/AdminLogin.cs` (the admin login's own counters and its second-factor check).
- `src/Halcyon.AdminApi/Auth/AccountRoutes.cs`, `src/Halcyon.Framework/Data/MySQL/MySQLAdminAccounts.cs` (the locked read, the takeover rule), `src/Halcyon.Framework/Security/AdminScopes.cs` (`EscalationByTakingOver`, the templates), `src/Halcyon.AdminApi/Operations/AdminOperations.cs` and `ProcessNames.cs` (rate classes; the idempotency record is per process).
- `src/Halcyon.Framework/Communications/UserProfileManager.cs` (`TryGetUserProfile`, `Key2Names` with no age check outside the user server, `MakeLocalUser` and `UnmakeLocalUser`, `ForgetProfile`), `src/Halcyon.Framework/Communications/UserDataCaching.cs` (five minutes in a region, 0 to 60 seconds in the user server), `src/Halcyon.Framework/UserProfileFields.cs` and `src/Halcyon.UserServer/Modules/UserManager.cs` (a region's profile update names its columns; the partner is written by no profile update), `src/Halcyon.Framework/Data/MySQL/MySQLUserData.cs` (`UpdateUserColumns`, `SaveUserPreferences`, `LoginHistory`'s writer).
- `src/Halcyon.Region/Framework/Scenes/Scene.cs` (teleport home and set home from the profile copy, `IsEstateOwnerPartner`, preferences asked of the user server), `src/Halcyon.Region/CoreModules/World/Permissions/PermissionsModule.cs` and `World/Land/LandObject.cs` (partner checks), `src/Halcyon.Region/CoreModules/Avatar/DisplayNames/DisplayNameStore.cs` (reads `users` at each request), `src/Halcyon.Region/Communications/OGS1/OGS1UserDataPlugin.cs` (`get_user_preferences` at each use), `src/Halcyon.GridPages/CoreReader.cs` (the status page's approximate online count).
- `src/Halcyon.Framework/Names/NameGuard.cs` (`Check`, `Admit`, `Release` by owner), `database/halcyon-core-base.sql` (`users` with the unique key `usernames`, `userpreferences`, `agents` with its index `online`, `LoginHistory` with `IDX_LOGINTIME`, `name_skeletons`).
- [admin-api.md](../admin-api.md), [getting-in.md](../getting-in.md), [compatibility.md](../compatibility.md), [grid-features.md](../grid-features.md), ADRs 0019, 0036, 0037, 0044, 0047 and 0051.
