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
| The channel: `POST /account-service/v1/signup/options` (which modes are in force), `signup/create` (make an account: with `open` in force, or with a valid invitation code) and `account/invites` (a resident's own codes, for the account page) | user server | Off until `[AccountService] token` is set |
| The sign-up page `/signup`, a public form: the invitation code (when `invite` is a mode), first name, last name, the password twice | grid pages | Says "Sign-up is closed." until a mode is in force |
| The one function that makes an account (`AccountCreation`), called by the admin API's `POST /v1/users`, the console's `create user` and `signup/create` | user server | Always |
| `register` in `get_grid_info` | user server | Published while any sign-up mode is in force (`invite`, `open` or `approval`) and `[GridPages] public_url` is set, unless `[GridInfo]` sets it; the viewer shows it as the sign-up link |
| The modes: `[SignUp] modes`, and the row `signup_modes` | user server | Empty: closed |
| `halcyon-admin grid sign-up` and `grid set-sign-up --mode M ...` | admin API of the user server | `GET` and `PUT /v1/grid/sign-up` |
| The invitation codes: `halcyon-admin sign-up invite`, `invites`, `revoke-invite`, `clear-invite`, `retire-invites`, `clear-invites` | admin API of the user server | `signup:read` and `signup:write`; tables `signup_invites` and `signup_invite_uses` (core upgrade 22) |

**Open sign-up.** With `open` in force, `/signup` asks for a first name, a last name (empty means a single-name account) and a password twice, and sends them to the account service, which makes the account. A name is
checked as the admin API checks one (Unicode accepted, a look-alike of a reserved name or of an existing one refused), a password must be 8 to 128 characters, and an account made this way has no email address, no
region of its own and never the reserved-name override, and gets the same inventory and outfit as one an operator makes. The page answers one sentence for each outcome and never says why a name is not available.
Approval arrives with a later stage; until then `approval` alone leaves the form closed.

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
A resident's account page (a later stage) reaches this through the account service call `account/invites` (`make`, `list`, `revoke`, `clear`).

**The limits.** A **wrong code** is one answer ("That invitation code is not valid.") whatever was wrong with it: not a code, nobody made it, used up, expired, revoked or for another name. At most
`[SignUp] wrong_codes_per_address_hour` (default 10) wrong codes an hour from one address are tried; past it the answer is "busy" and **the table of codes is not read**, so guessing is stopped before it costs a
query. A use is taken by one conditional statement of the database, so however many sign-ups race for the last use of a code, exactly one has it; a use whose account could not be made (a name in use, a bad password) is
given back. Codes that ended are swept away after `[SignUp] invite_history_days` (default 90) days, every hour, by every copy of the user server. A code that is **revoked or has run out never unmakes an account**.

### The limits of open sign-up

All of them are counted before the password is hashed, in the shared store when the user server has one (so every copy counts together) and in the process otherwise. If the counters cannot be read, sign-up answers
"busy": it fails closed.

| Limit | Key in the `throttle` namespace | Default | Setting |
| --- | --- | --- | --- |
| Posts per address per hour, whatever the outcome | `signup:post:<address>` | 20 | `[SignUp] posts_per_address_hour` |
| Accounts made per address per day | `signup:acct:<address>` | 3 | `[SignUp] accounts_per_address_day` |
| Accounts made by the whole grid per hour | `signup:grid` | 30 | `[SignUp] accounts_per_hour` |

An account made through a form also takes one place of the login gate's share for that address, the same share a login attempt uses. Address-based limits count a whole proxy as one address unless
`[GridPages] trusted_proxies` is set.

## Turning it on

1. **A new grid:** `halcyon-admin grid init` writes the secret (`ACCOUNT_SERVICE_TOKEN`) and sets it on the user server and the grid pages, with the user server's private address on the pages. **An existing grid:**
   make 32 or more random characters, set `HALCYON__ACCOUNTSERVICE__TOKEN` on every user server copy and `HALCYON__GRIDPAGES__ACCOUNT_SERVICE_TOKEN` on every grid pages copy to it (the environment, or a file named by
   `token_file` and `account_service_token_file`; **never a settings file**, which stops the start), and set `HALCYON__GRIDPAGES__ACCOUNT_SERVICE_URL` to the user server's **private** address, for example
   `http://userserver:8002`. Restart one copy at a time ([upgrading.md](upgrading.md)).
2. **Choose the ways in** with `halcyon-admin grid set-sign-up --mode invite` (repeat `--mode`; `invite`, `open` and `approval`, never `open` with `approval`), or `[SignUp] modes` in `Halcyon.toml` while you want the setting
   to survive a restart with no row. Every copy follows the row within 5 seconds. `--mode ""` closes sign-up whatever the file says. For `invite`, run the database upgrade (core upgrade 22) first and then make codes
   with `halcyon-admin sign-up invite`.
3. **Look at it.** `halcyon-admin grid sign-up` shows the modes. `GET /signup` on the grid pages (the grid's `public_url`, `/signup`) shows the closed page, or the form page when a mode is in force.
   The counter `halcyon.signup.attempts` ([metrics.md](metrics.md)) counts attempts by outcome.

**Turning it off** is `grid set-sign-up --mode ""`, or removing the token (the account service is then not there at all and the page says closed).

## What to know

- **The secret is the one door.** A call to `/account-service/` with no token, a wrong one, another scheme or the header twice gets the same `401` whatever its body, and the body is not read. The channel is for the private
  network: the proxies the grid planner builds route `/login` and `/get_grid_info` to the user server and not `/account-service/`. Keep it that way with a proxy of your own.
- **Rotating the secret** is the service host's procedure ([service-host.md](service-host.md#rotating-the-token)): the new value as `token` and the old as `token_previous` on the user server, the new one on the grid
  pages, then drop `token_previous`. The form tokens are derived from the grid pages' copy of it, so a form open in a browser at the moment of the change is refused once and the visitor reloads.
- **A visitor's address** is the TCP peer, or, behind a proxy, what the proxy wrote: set `[GridPages] trusted_proxies` to the user server's own list (a Compose grid with the Caddy overlay does). Without it every
  visitor behind the proxy counts as the proxy.
- **Nothing a visitor typed is logged, and no secret is.** The user server logs the class of a refusal and a count; the grid pages log the class of a failure to reach it, once a minute.
- **Closed is one answer.** The page says the same thing whether sign-up is off, the account service is not configured, not reachable, slow (3 seconds) or answers something unexpected, so a stranger learns nothing of
  which; the log says which.

Settings: [configuration.md](configuration.md#signup-and-accountservice). The routes: [admin-api.md](admin-api.md), [admin-cli.md](admin-cli.md). The page: [grid-pages.md](grid-pages.md#sign-up-signup).
The host's rules for a public form: [service-host.md](service-host.md#routes-that-need-no-token).
