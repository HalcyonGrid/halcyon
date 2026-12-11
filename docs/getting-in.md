# Getting in: how a resident gets an account

By default an account is made by an operator (`halcyon-admin user create`). This page is for the operator who lets residents make their own, and for the contributor who works on it
([ADR 0051](adr/0051-getting-in-the-login-service-decides-and-the-grid-pages-are-its-web-face.md)). **Every switch is off until it is set**: a grid that sets nothing behaves as 10.0 did.

## Who does what

- **The user server decides.** Everything about an account (who may sign up, what a name may be, what a password must be) is the user server's. It offers the **account service**, `POST /account-service/v1/<name>`
  on its own port, JSON in and out, and nothing else calls it but the grid pages.
- **The grid pages show.** They serve the pages a browser sees, hold the cookie and the anti-forgery checks, parse what a stranger sends and pass it on. They hold **no database credential** for accounts.

## What is here

| Piece | Where | State |
| --- | --- | --- |
| The channel: `POST /account-service/v1/signup/options` (which modes are in force), `signup/create` (make an account: with `open` in force, or with a valid invitation code, or with the code of an approved application), `signup/apply` and `signup/status` (the approval queue) and `account/invites` (a resident's own codes, for the account page) | user server | Off until `[AccountService] token` is set |
| The sign-up page `/signup`, a public form: the invitation code (when `invite` is a mode), first name, last name, the password twice; with `approval`, the form that asks to join (name and note); and `/signup/status`, the form that asks after an application | grid pages | Says "Sign-up is closed." until a mode is in force |
| The one function that makes an account (`AccountCreation`), called by the admin API's `POST /v1/users`, the console's `create user` and `signup/create` | user server | Always |
| `register` in `get_grid_info` | user server | Published while any sign-up mode is in force (`invite`, `open` or `approval`) and `[GridPages] public_url` is set, unless `[GridInfo]` sets it; the viewer shows it as the sign-up link |
| The modes: `[SignUp] modes`, and the row `signup_modes` | user server | Empty: closed |
| `halcyon-admin grid sign-up` and `grid set-sign-up --mode M ...` | admin API of the user server | `GET` and `PUT /v1/grid/sign-up` |
| The approval queue: `halcyon-admin sign-up applications`, `application`, `approve`, `reject` | admin API of the user server | `signup:read` and `signup:write` (the scopes of the invitation codes); `GET /v1/sign-up/applications[/{id}]`, `POST .../{id}:approve` and `:reject` |
| The terms: `POST /account-service/v1/terms/current` (where they are asked and the version), the check in the login (`reason` `tos`), the box on `/signup`, and `account/terms` (the account page's history and accept) | user server and grid pages | Off until `[Terms] require` is set; `account/terms` is written and not served yet (below) |
| The terms version: `[Terms] version`, and the row `terms_version`; `halcyon-admin grid terms` and `grid set-terms --terms-version VERSION`; `halcyon-admin user terms ID` | admin API of the user server | `GET` and `PUT /v1/grid/terms`, `GET /v1/users/{id}/terms`; table `account_terms` (core upgrade 24) |
| The invitation codes: `halcyon-admin sign-up invite`, `invites`, `revoke-invite`, `clear-invite`, `retire-invites`, `clear-invites` | admin API of the user server | `signup:read` and `signup:write`; tables `signup_invites` and `signup_invite_uses` (core upgrade 22) |
| The browser sign-in: `openid_url` and `openid_token` in the login answer, `session/exchange`, `session/check` and `session/end` of the account service, `[WebSession]`, and `halcyon-admin user end-web-sessions ID` | user server; admin API of the user server | Off until `[WebSession] enabled`; `DELETE /v1/users/{id}/web-sessions` (`sessions:write`); four shared store namespaces (see below) |
| The pages that use it: `POST /session` (the viewer's post, which sets the cookie `halcyon_session`), `GET /account` (the name and the way to sign out, or one plain page) and `POST /account/sign-out` | grid pages | Always registered; signed in only for a login that carried the fields; every other visitor is the plain page |

**Open sign-up.** With `open` in force, `/signup` asks for a first name, a last name (empty means a single-name account) and a password twice, and sends them to the account service, which makes the account. A name is
checked as the admin API checks one (Unicode accepted, a look-alike of a reserved name or of an existing one refused), a password must be 8 to 128 characters, and an account made this way has no email address, no
region of its own and never the reserved-name override, and gets the same inventory and outfit as one an operator makes. The page answers one sentence for each outcome and never says why a name is not available.

### Invitation codes

With `invite` in force, `/signup` also asks for a **code**, and an account is made only with one that works (with `open` in force as well the code is optional, and one that is given is used and recorded when it works).
A code is **20 characters of Crockford's base 32** in four groups of five, for example `7M3K9-Q2W4E-R5T6Y-8P1ZX`: 100 random bits, so there is nothing to guess. The form takes it in any letter case, with spaces or dashes
anywhere, and reads `O` as `0` and `I` and `L` as `1`. **A code is shown once, when it is made, and only its SHA-256 is stored**: no list, log line, audit line or answer but the one that makes it holds a code,
and a copy of the database cannot be used to sign up. Lose the code and make another.

| Choice | Default | Range |
| --- | --- | --- |
| Uses (how many accounts the code may make) | 1 | any count from 1 to 1,000,000, or unlimited (a group invite) |
| Lifetime | one week | from one hour with no upper limit, or no end |
| For a name | any name | one account name (`--for-first`, `--for-last`; a first name alone is a single-name account) |
| Label | none | up to 64 characters, shown in lists, never part of the code |

An operator makes a code with `halcyon-admin sign-up invite --uses 5 --hours 48 --label friends`, which prints it once. `sign-up invites` lists codes by label and count (never the code), and can filter by state
(`live`, `partly_used`, `used_up`, `expired`, `revoked`), by who made them and by when. `sign-up revoke-invite ID` stops one code (accounts it made stay), and `sign-up clear-invite ID` deletes one that has ended.
Two bulk commands act on a filter and say what they did: **`sign-up retire-invites --state S`** stops every chosen code that can still be used, a partly used one too, and **`sign-up clear-invites --state S`** deletes every
chosen code that can no longer be used, with its record of who was invited. A state is required (`all` is a state), so a forgotten filter is never "everything".

**A resident may make codes too, where the operator allows it.** `[SignUp] resident_invites` is how many unused codes one resident may hold at once; the default, 0, means residents make none.
`resident_invite_min_account_days` (default 30) is how old an account must be. A resident's code is always single-use and for no name, with a lifetime the resident chooses from one hour to none, and a resident reaches only the codes it made.
**This release does not serve it yet.** The code that makes, lists, revokes and clears a resident's codes is written and tested, but **no account service route is registered for it**: `account/invites` answers as any path that is not there, whatever the token and however high `resident_invites` is set, and the setting is read and logged at start-up and does nothing else. The route is wired by the signed-in browser stage, which supplies the resident's session and asks for the password again before a change; until then the account service has no way to know who a resident is, and the shared token alone must not stand for any account. A code for a resident to hand out is made, for now, by an operator (`sign-up invite`).

**The limits.** A **wrong code** is one answer ("That invitation code is not valid.") whatever was wrong with it: not a code, nobody made it, used up, expired, revoked or for another name. At most
`[SignUp] wrong_codes_per_address_hour` (default 10) wrong codes an hour from one address are tried; past it the answer is "busy" and **the table of codes is not read**, so guessing is stopped before it costs a
query. A use is taken by one conditional statement of the database, so however many sign-ups race for the last use of a code, exactly one has it; a use whose account could not be made (a name in use, a bad password) is
given back. **A code made for a name serves only that exact name**: compared character for character after the name rules' normalisation (so a composed and a decomposed spelling of the same name are one, and `Jose`, `JOSÉ` and `jose` are three names), never by the database's case-folding. The cheap checks of the form (the rules for a name, the length of the password) come **before** a use is taken, so a post they refuse spends no use and counts no wrong code; a use is given back only when no account row was made, and not when the failure came after the row was stored. Codes that ended are swept away after `[SignUp] invite_history_days` (default 90) days, every hour, by every copy of the user server. A code that is **revoked or has run out never unmakes an account**.

### Approval

With `approval` in force, `/signup` holds a form that **asks to join**: a name and, unless `[SignUp] ask_note` is false, a note of up to 500 characters for the operator. It asks for no password, and **applying makes no account**: the user server checks the name at once by the rules of an account (a name in use, a look-alike and a reserved name are one answer), stores the name, the note and the SHA-256 of an **application code** in the table `signup_applications` (core upgrade 23), and the page shows the code **once**, how many days the application waits and where to come back. Nothing else of the applicant is kept: no password, no email address and no network address, and `users` is not touched. Two live applications cannot hold the same name or a look-alike of it, at most `[SignUp] applications_pending_max` (500) wait at once, and one address may apply `applications_per_address_day` (3) times a day.

An operator sees the queue with `halcyon-admin sign-up applications` (oldest first, the note cleaned of control characters before it is printed), reads one with `sign-up application ID` and answers it with **`sign-up approve ID`** or **`sign-up reject ID`**. Approving turns the application's code into an **invitation for that one name** (one use, `[SignUp] application_days` to finish it), through the one function that makes an invitation, so an ordinary invitation code cannot be used in its place. Doing it twice is safe; a rejected application cannot be approved nor an approved one rejected (409 `application_decided`). A rejected application is kept seven days, its name held, and then removed. **Rejecting also revokes any invitation an approval of that application had made** (an approval that stopped half way leaves a code that works for that name; the rejection ends it, and doing it again mends a stop in between). `sign-up application ID` prints the applicant's note whole (up to 500 characters, with terminal escapes and control characters still replaced); a list cuts it.

**A flood of applications is cleared in one command**: `halcyon-admin sign-up reject-applications --state waiting [--applied-before WHEN] [--applied-after WHEN]` (`POST /v1/sign-up/applications/reject`, `signup:write`) rejects every waiting application the filter names, revokes the invitations they had, and prints how many of each. The state is required and can only be `waiting`: a forgotten filter is refused, never "every application", and an approved application is never turned into a rejected one this way. It works in batches, is safe to repeat and safe on several copies at once, and its audit line names the filter and the counts (`sign-up.applications.reject ... detail state=waiting before=1796000000 rejected=212 revoked=0`), never a name or a note.

The applicant comes back to **`/signup/status`**, gives the code, and sees one of: *still waiting*; *approved*, with the name and the rest of the form (the password twice); or one sentence for everything else, so that a rejected, a lapsed, a withdrawn and an unknown code cannot be told apart. The account is then made by the one function that makes an account, so the name is checked again: **if it was taken in between, the application is over** and the page says the name is no longer available and offers the form to apply again. The application is deleted when the account is made and when it lapses (every user server copy sweeps the lapsed ones every hour, and every read ignores one that lapsed before the sweep reaches it). A wrong code at the status page counts in the same limit as a wrong invitation code (`wrong_codes_per_address_hour`), before the table is read.

With `approval` **and** `invite`, a code lets you in at once and the form for those without one asks them to apply. With `approval` alone, an ordinary invitation code does not work: the operator said yes to one name. `open` and `approval` cannot both be in force.

### Terms

The terms of use are a page (the grid pages' `/terms`, which `get_grid_info` calls `tos`) and, with `[Terms] require` set, a record of who accepted which version of it. **Off by default**: with `require` empty nothing is asked and nothing is recorded, and the login answers byte for byte as it did.

| Setting | Meaning |
| --- | --- |
| `[Terms] require` | Where the terms are asked: `"signup"`, `"login"` or both. Empty (the default) is off. Configuration only: a restart changes it. |
| `[Terms] version` | The version in force while there is no `terms_version` row. A label of 1 to 32 letters, digits, dots, dashes and underscores (a date such as `2026-12-09` is a good one). |
| `halcyon-admin grid set-terms --terms-version VERSION` | Sets the row `terms_version` for every copy of the user server; each follows within 5 seconds. A new version asks every account again. |
| `[Terms] login_message` | The grid's own text for the terms dialog, replacing the page's address (at most 2,000 characters). |

**With `require` not empty and no version in force the user server does not start**: an acceptance must name what was accepted. Set `[Terms] version`, or the row before the first start with a version in the configuration.

**At login** (`"login"`): once the password has passed and the login level lets the account in, an account that has not accepted the current version is answered `login` false with the reason `tos`; the viewer opens its terms dialog with the answer's `message` and, on **Agree**, logs in again with `agree_to_tos` true, which is recorded when that login goes on (`via` 2); **Cancel** ends the attempt. This is asked **before the former session is ended and before any agent is made**, so a login that stops at the dialog changes nothing, and a wrong password with `agree_to_tos` true records nothing. `agree_to_tos` is a boolean on the wire; a string (`true`, `1`, `yes`) or a whole number other than 0 is read as true too, and anything else, or no field, as false. A viewer that sends `agree_to_tos` true on its first attempt has accepted: the field is the client's word, as a ticked box is. The login metrics gain the outcome `terms_required` ([metrics.md](metrics.md)).

**The message** is the terms page's address, so that the dialog shows the page itself: `[GridInfo] tos` when the operator set it, otherwise `[GridPages] public_url` and `/terms`. The viewer opens the message as an address **only when it contains `http://`**, so an `https` address is sent with the fragment `#http://` after it (`https://grid.example/terms#http://`): a fragment never reaches a server and changes nothing a browser loads. With no address at all the message is a plain sentence the viewer shows as text. A viewer built without support for other grids shows its own terms page whatever the grid sends.

**At sign-up** (`"signup"`): `signup/options` carries `terms: true`, the form on `/signup` (and the form that finishes an approved application) has a box with a link to the terms page, and `signup/create` takes `agree_to_terms` (a JSON boolean). Without it the answer is `terms_required`, before any hash is paid for, any use of an invitation code is taken or any account is made; with it the account is made and the acceptance is recorded with it (`via` 1). If the record cannot be written the account stays (the log has its id) and, where the terms are asked at login too, it is asked once more at its first login.

**What is recorded**: the table `account_terms` (core upgrade 24), one row per account and version with the time (the database's clock) and how it was accepted (`sign-up`, `login` or `account-page`). Accepting twice keeps the first time. An earlier version's row stays: it is the account's history. `halcyon-admin user terms ID` shows it. **An account a website toolkit made has no row**, so with `"login"` on it is asked at its next login. A row stays when its account is deleted, since an account is only marked deleted.

**The account page** (the signed-in browser stage) will show the history and let a resident accept the current version, asking for the password. The account service call for it, `account/terms` (`list` and `accept`), is written and tested, but **no route is registered for it**: it takes the resident from a `user_id` the caller supplies, which only the signed-in stage may do, so it answers as any path that is not there, as `account/invites` does.

### The browser session

With `[WebSession] enabled` (off by default) a viewer's login answer carries two more fields, `openid_url` (`<[GridPages] public_url>/session`) and `openid_token` (`token=` and 43 characters, good once and for 120 seconds). A viewer that knows the fields opens the page in its own browser and posts the token; the grid pages hand it to the account service (`session/exchange`), which makes a **browser session**: 32 random bytes, kept only as a SHA-256, good for 12 hours (`max_hours`) and for as long as its login session is the account's current online one. A token works once: a second post of the same token fails and also ends the session the first made. **The pages' half is built** (item C4 stage 2, [rows 266 to 268](compatibility.md)): the viewer posts the token to `/session`, the pages exchange it and set the cookie, and `/account` shows the resident's name and the way to sign out; the forms that change things and ask for the password again, and the terms history, are the next stage.

**What a resident sees.** After a login, the viewer's built-in browser opens `<public_url>/account` signed in: "You are signed in as" the resident's name, and **Sign out of this browser**, which ends the browser session and leaves the viewer logged in. Every other visitor (a browser outside the viewer, a viewer whose login carried no `openid_url`, a session that ended, a cookie that is made up) gets one plain `200` page that says to log in with the viewer and open the page in its built-in browser: never an error, and never a form that asks for a password, because there is no web login. **The cookie** is `halcyon_session`, set only by the pages' `POST /session`, `Secure` and `HttpOnly` and for the pages' host only (`Secure` left out only on a grid whose `public_url` is `http`, which says what that costs below). The viewer carries only its name and value into its browser, not `SameSite`, so signing out and every later change is protected by the page's anti-forgery value, the origin check and the password, not by the attribute. [grid-pages.md](grid-pages.md#the-signed-in-built-in-browser-session-account-and-accountsign-out) has the page by page detail.

**The conditions.** The switch needs the account service token, an `https` `[GridPages] public_url` (`allow_plain_http` allows `http` on a grid that is not on the internet), **no web profile address configured** (a viewer would send the cookie to it with certificate checking off) and **no region on the pages' host name or a sub-domain of it** (a script's HTTP-in handler could then read the cookie). With one missing the login answers as it did, and the user server logs one line that names the setting to change (and logs again only if the problem goes away and comes back). The regions' host names are read from the `regions` table through a 60-second cache; if the table cannot be read the sign-in is held back, which the log says too.

**What ends a session.** The login session ending (a log-off by the viewer, a region, or an operator, a new login of the account, a region's report that the agent is gone); the account's password being reset, set, blocked or deleted; `max_hours`; and an operator: `halcyon-admin user end-web-sessions ID` ends every browser session of an account and prints how many ([admin-cli.md](admin-cli.md)). The metric `halcyon.websession.calls` ([metrics.md](metrics.md)) counts the calls by outcome. Where the sessions are kept, and what an ACL must allow, is in [configuration.md](configuration.md#websession) and [scaling.md](scaling.md).

### The limits of open sign-up

All of them are counted before the password is hashed, in the shared store when the user server has one (so every copy counts together) and in the process otherwise. If the counters cannot be read, sign-up answers
"busy": it fails closed.

| Limit | Key in the `throttle` namespace | Default | Setting |
| --- | --- | --- | --- |
| Posts per address per hour, whatever the outcome | `signup:post:<address>` | 20 | `[SignUp] posts_per_address_hour` |
| Accounts made per address per day | `signup:acct:<address>` | 3 | `[SignUp] accounts_per_address_day` |
| Accounts made by the whole grid per hour | `signup:grid` | 30 | `[SignUp] accounts_per_hour` |
| Applications stored by the whole grid per hour (approval) | `signup:apply-grid` | 30 | `[SignUp] applications_per_hour` |

**Applications are limited on the grid as well as per address** (`applications_per_hour`): the per-address limit counts an IPv6 address by its /64, and a home connection that is given a /56 is 256 of those, each allowed 3 applications a day, so one household could otherwise fill the queue (`applications_pending_max`, 500) within a day with names that are held for 14 days. The grid-wide hour is read after the address's checks and **before the name is checked or anything is read or written**, and an application that is refused for its name does not count. When the queue is being flooded anyway, the levers are, in order: lower `applications_per_hour` (or `applications_per_address_day`) and restart; take `approval` out of the modes with `halcyon-admin grid set-sign-up` (every copy follows within 5 seconds; the form then says it is closed, and existing applications stay); and clear the junk with `sign-up reject-applications --state waiting --applied-after WHEN` (add `--applied-before` to spare the recent legitimate ones), which also frees the names the junk held after the seven days a rejected application is kept. How addresses are counted is deliberately not changed: a /64 is a household's smallest slice, and counting wider would put neighbours behind one address.

An account made through a form also takes one place of the login gate's share for that address, the same share a login attempt uses. Address-based limits count a whole proxy as one address unless
`[GridPages] trusted_proxies` is set.

## Turning it on

1. **A new grid:** `halcyon-admin grid init` writes the secret (`ACCOUNT_SERVICE_TOKEN`) and sets it on the user server and the grid pages, with the user server's private address on the pages. **An existing grid:**
   make 32 or more random characters, set `HALCYON__ACCOUNTSERVICE__TOKEN` on every user server copy and `HALCYON__GRIDPAGES__ACCOUNT_SERVICE_TOKEN` on every grid pages copy to it (the environment, or a file named by
   `token_file` and `account_service_token_file`; **never a settings file**, which stops the start), and set `HALCYON__GRIDPAGES__ACCOUNT_SERVICE_URL` to the user server's **private** address, for example
   `http://userserver:8002`. Restart one copy at a time ([upgrading.md](upgrading.md)).
2. **Choose the ways in** with `halcyon-admin grid set-sign-up --mode invite` (repeat `--mode`; `invite`, `open` and `approval`, never `open` with `approval`), or `[SignUp] modes` in `Halcyon.toml` while you want the setting
   to survive a restart with no row. Every copy follows the row within 5 seconds. `--mode ""` closes sign-up whatever the file says. For `invite` and `approval`, run the database upgrade (core upgrades 22 and 23) first; then make codes
   with `halcyon-admin sign-up invite`, or read the queue with `halcyon-admin sign-up applications`.
3. **Look at it.** `halcyon-admin grid sign-up` shows the modes. `GET /signup` on the grid pages (the grid's `public_url`, `/signup`) shows the closed page, or the form page when a mode is in force.
   The counter `halcyon.signup.attempts` and `halcyon.signup.applications` ([metrics.md](metrics.md)) count attempts and the approval queue's calls by outcome.

4. **Terms, if you want them.** Run the database upgrade (core upgrade 24), set `[Terms] version` (or `halcyon-admin grid set-terms --terms-version 2026-12-09` after the first start with `require` empty), then `[Terms] require = ["login"]` (and `"signup"` for the form's box) and restart one copy at a time. Turn it on only when **every copy of the user server and of the grid pages runs 10.1**: a 10.0.x user server knows no terms, so a login it answers skips them. `halcyon-admin grid terms` shows the version and where they are asked. Test it with a viewer: the dialog shows the page on an `http` grid and, with the fragment, on an `https` one ([viewer-validation.md](viewer-validation.md)).

**Turning it off** is `grid set-sign-up --mode ""`, or removing the token (the account service is then not there at all and the page says closed). The terms are turned off by emptying `[Terms] require` and restarting; the record stays.

## What to know

- **The secret is the one door.** A call to `/account-service/` with no token, a wrong one, another scheme or the header twice gets **the server's own `404`**, the answer of any path that is not there (the same status, body and headers), whatever its body, and the body is not read: the port is the viewers' login port, so a stranger cannot tell by a status that the service is on. The credential is still compared in fixed time and still before the body; the log says, at most once a minute, that a call was refused, never what it held. The channel is for the private
  network: the proxies the grid planner builds route `/login` and `/get_grid_info` to the user server and not `/account-service/`. Keep it that way with a proxy of your own.
- **Rotating the secret** is the service host's procedure ([service-host.md](service-host.md#rotating-the-token)): the new value as `token` and the old as `token_previous` on the user server, the new one on the grid
  pages, then drop `token_previous`. The form tokens are derived from the grid pages' copy of it, so a form open in a browser at the moment of the change is refused once and the visitor reloads.
- **A visitor's address** is the TCP peer, or, behind a proxy, what the proxy wrote: set `[GridPages] trusted_proxies` to the user server's own list (a Compose grid with the Caddy overlay does). Without it every
  visitor behind the proxy counts as the proxy.
- **Nothing a visitor typed is logged, and no secret is.** The user server logs the class of a refusal and a count; the grid pages log the class of a failure to reach it, once a minute.
- **Each form field is bounded before it is forwarded.** The pages take at most 64 characters of a name, 256 of a password or a code and 2,000 of a note; a longer one gets the form's own sentence for that field (and nothing is sent to the account service), never the "not available" page, so a stranger cannot make the pages log a failure to reach it. Real values are far shorter: a name is 32 characters, a password 128.
- **Serve the pages over https.** The form's cookie is the `__Host-` one with `Secure` only when `[GridPages] public_url` is an `https://` address. With `account_service_url` set and no such `public_url`, the pages log one warning at start-up naming the two settings (never their values).
- **Closed is one answer.** The page says the same thing whether sign-up is off, the account service is not configured, not reachable, slow (3 seconds) or answers something unexpected, so a stranger learns nothing of
  which; the log says which.

Settings: [configuration.md](configuration.md#signup-and-accountservice), [configuration.md](configuration.md#terms). The routes: [admin-api.md](admin-api.md), [admin-cli.md](admin-cli.md). The page: [grid-pages.md](grid-pages.md#sign-up-signup).
The host's rules for a public form: [service-host.md](service-host.md#routes-that-need-no-token).
