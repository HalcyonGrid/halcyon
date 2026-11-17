# Account passwords and the login

For grid operators. How Halcyon stores the passwords of accounts, what changed from earlier versions, what to set,
and what a website that works with the grid's database has to know. The decision and its reasons are
[ADR 0021](adr/0021-argon2id-password-storage.md).

## What a viewer sends, and why the server hashes that

A stock viewer never sends the password. It sends `$1$` followed by the MD5 of the password in lower-case hex (32
characters), computed on your machine. A web form, or the account tools, may send the password itself in plain text;
the server then takes its MD5 in the same form. That value, `md5(password)`, is **the login secret**: the only thing the
server ever has to work with, and the viewer knows nothing about how the server keeps it.

So the server stores a slow hash **of the login secret**. Anyone who steals a copy of the `users` table has to guess a
password (cheap to try against MD5, as it always was) and then pay for the slow hash on every guess, which is where
the protection is. Plain-text and `$1$` logins are checked the same way, against the same stored hash.

## How it is stored

Three nullable columns were added to the `users` table (`hc-database --upgrade`, [database.md](database.md)); nothing that
was there changed.

| Column | Holds |
| --- | --- |
| `passwordHash2` | The Argon2id hash of the login secret, as a PHC string (`$argon2id$v=19$m=19456,t=2,p=1$salt$hash`). The parameters and a random 16-byte salt travel with each hash. |
| `passwordScheme` | `1` = Argon2id over `md5(password)`. Room for a later scheme. |
| `passwordMarker` | A random 32-character hex placeholder, the same one that is written to `passwordHash` (below). |

`passwordHash` and `passwordSalt` stay as they were, and keep meaning what a website expects, for accounts that have
not logged in since the upgrade: `passwordHash = md5(md5(password) + ":" + passwordSalt)`.

**On the first successful login with the old hash**, the server stores the Argon2id hash and overwrites `passwordHash`
with the random placeholder, and records the same placeholder in `passwordMarker`, in **one SQL statement** that only matches while
`passwordHash` is still the old hash it just checked (a website's reset in between is not overwritten). The placeholder is not
derived from the password and cannot be used to log in; it is 32 characters long so that a website's
`Length(passwordHash) > 31` test, which finds real accounts, stays true.

Every login is checked in this order:

1. **Blocked accounts.** `passwordHash = 'NoPass'`, or `passwordSalt` equal to the account's email (the two markers the website
   toolkit uses to disable an account), refuse the login whatever is sent, including after an upgrade.
2. **Argon2id.** If the account has `passwordHash2` **and `passwordHash` still equals `passwordMarker`**, the password is checked
   against the Argon2id hash and nothing else. If the stored parameters are below the configured ones the hash is replaced
   by a stronger one.
3. **The old hash.** Otherwise the account is checked against the old formula, `md5(secret + ":" + salt)`, and on success upgraded
   as above. If `passwordHash` differs from `passwordMarker`, a program outside Halcyon wrote a new hash (a website's password
   reset), so this applies even to an account that had been upgraded: the reset takes effect at the next login, the stale
   Argon2id hash is replaced, and two different passwords are never valid at once. The password columns are read from the database
   on every login, never from a cache.

Accounts created with `create user`, and passwords set with `reset user password`, get Argon2id from the start, with a
placeholder in `passwordHash` and an empty `passwordSalt`. **Nothing in Halcyon writes the old formula any more.**

**Migration is by login and never in bulk**, because only someone who logs in reveals the secret. An account that never logs in
stays on MD5 until you decide otherwise (`legacy_password_hashes`, below).

### Accounts the original software stored as a bare `md5(password)`

The original software's oldest accounts stored `md5(password)` itself, with no salt, and accepted the stored hash as the login
secret. Halcyon **does not**: the only legacy form it checks is `md5(secret + ":" + salt)`, which is what a website toolkit writes
(with an empty salt) and what a salted account has. Accepting the bare form would make the stored hash a credential, for
every website account too, because the two cannot be told apart. So **no stored value is ever a credential**: someone who reads the
`users` table cannot log in with what they read, whatever state the account is in.

The price falls on an account that really does store a bare `md5(password)`, if a grid has one: its owner is refused, even with the
right password, until an operator runs `reset user password` for them. Nothing is written to such an account by a failed login.

## Settings

The `[Security]` section of `Halcyon.toml`, read by the user server (where a grid's logins are checked) and by the simulator
(standalone mode). Every key has a default; `bin/Halcyon.sample.toml` has the section commented out.

| Key | Default | What it does |
| --- | --- | --- |
| `argon2_memory_kib` | `19456` | Memory one hash uses, in KiB (19 MiB). Between `8 * argon2_parallelism` and 1048576. |
| `argon2_iterations` | `2` | Passes over that memory, 1 to 64. |
| `argon2_parallelism` | `1` | Lanes, 1 to 16. One is right unless you have measured otherwise. |
| `argon2_max_concurrent` | the processor count | How many hashes may run at once. Each holds `argon2_memory_kib` while it does; the rest wait, so a flood of logins cannot use all the memory. |
| `throttle_viewer_logins` | `true` | Throttle viewer logins by account name and by address (below). |
| `throttle_viewer_name_failures`, `throttle_viewer_address_failures` | `20`, `120` | Failed viewer logins as one name from one address, and from one address whatever the name, in the window (below). |
| `throttle_admin_name_failures`, `throttle_admin_address_failures` | `10`, `30` | The same for the admin API's login. |
| `throttle_window_minutes` | `15` | How long a failure counts, for all four limits (1 to 1440). |
| `throttle_slowing_max_seconds` | `3` | The most a failed login's answer is held back (0 to 30; 0 is off). |
| `login_max_pending` | eight per processor, at least 4 | Logins checking a password or waiting for a hash slot at once, viewer and admin API together; more are refused at once as busy (below). |
| `legacy_password_hashes` | `"allow"` | `"allow"`: accounts with only the old hash can log in, and are upgraded by doing so. `"deny"`: they are refused, with "Your password must be reset" for someone who gave the right password and the ordinary "could not authenticate" for anyone else, until their password is reset **by the operator** (`reset user password`; see below). Accounts that already have an Argon2id hash are not affected. |

The defaults are OWASP's minimum recommendation and cost about 100 ms and 19 MiB per login on a development machine.
To spend more, raise `argon2_memory_kib` or `argon2_iterations` (for example 65536 and 3 is about 470 ms); restart the user
server. **Each account is moved to the new cost at its next login**, because the parameters are stored with the hash; nothing
else has to be done and nothing breaks if you lower them again (a stronger stored hash is kept). Size
`argon2_max_concurrent` so that `argon2_max_concurrent * argon2_memory_kib` is memory you can spare, and remember the time
a login waits when every slot is busy.

A login for a name that does not exist, and for a blocked account, does the same work as a real one, so the time a login takes
does not say whether a name is in use. (A wrong password for an account that has only the old hash, a malformed `$1$` value, and a request with no password also cost one Argon2id check. A login with the right password for such an account does not wait for one before the upgrade; that is the only difference, and it requires knowing the password.)

## Seeing where the migration stands

The console command `show password-stats` (on the user server, and on the simulator in standalone mode) prints how many accounts have
Argon2id, how many have only the old hash (and how many of those have no salt), and how many are blocked. The same
numbers are written to the log at debug level when the server starts. `halcyon-admin` will report them too.

## Do put TLS on the login URL

The login secret is what the viewer sends, so **anyone who can read a login on the network can replay it**: that has always been
true of the viewer protocol and no storage scheme changes it. Serve the login URL over HTTPS (a reverse proxy such as Caddy,
nginx or HAProxy in front of the user server's port, and an `https://` login URI in the viewers) and keep the user server's
plain port off the internet.

## Throttled logins

Viewer logins are throttled (`throttle_viewer_logins`, on by default), and so are logins to the admin API
([admin-api.md](admin-api.md)). **Avatar names are public, so no limit may refuse a name: if one did, anyone could stop the
owner of "Grid Owner" logging in by failing a few logins for that name.** The design is:

- **A name and an address, together, are refused after too many failures.** An attempt is counted against the pair (the
  account the name resolves to, and the address it comes from; an IPv6 address by its /64) **before**
  the password is checked, so attempts made at once cannot pass the limit together, and the count is forgotten when the
  password turns out right. What stays is the pair's failures. Over the limit, that address gets no more tries at that name
  until the window ends, **whatever the password**, so a guess cannot be told right. Every other address is untouched: an
  attacker's failures lock the attacker's address out of the name, never the owner's.
- **An address is refused after too many failures whatever the name** (checked first), so one address cannot guess at
  every account. A successful login costs its address nothing, so a household, an event or a reverse proxy that every viewer
  comes through is not locked out by people logging in.
- **A name's failures from anywhere only slow the answer to a failed login**: nothing for the first five, then a quarter of a
  second more for each, up to three seconds. The correct password is never refused or held back by this (it is applied
  to failures, and a success forgets nothing of it).
- **"The account" is what the user table says it is.** The table compares names by its collation, which ignores case and
  accents (MySQL's `utf8_general_ci`), so "Grid Owner", "grid  owner" and "Gr\u00edd \u00d6wner" are one account and one count (the user table's name columns keep `utf8_general_ci` on purpose, when resident text became `utf8mb4_unicode_520_ci`: the login lookup and this rule depend on it, brief 42); a
  name that is no account is counted by its trimmed, case-folded spelling. Only a hash of the account (or spelling), and the
  address, is kept in the counters.
- Over a limit, the viewer is told "Too many login attempts. Please wait N minutes", whatever the password, so the answer says
  nothing about the account.

| Login | Failures per name and address | Failures per address | Window | Slowing after a name's failures |
| --- | --- | --- | --- | --- |
| Viewer | 20 | 120 | 15 minutes | after 5, plus 0.25 s each, up to 3 s |
| Admin API | 10 | 30 | 15 minutes | after 5, plus 0.25 s each, up to 3 s |

These are the defaults; the four limits, the window and the longest slowing are [Security] settings (the table in
"Settings" above; each is checked at start-up and a value out of range stops it with the key named).

**Behind a reverse proxy or a load balancer** every login reaches Halcyon from the proxy's address, and Halcyon does **not**
read `X-Forwarded-For` or any other forwarded header (a client could write whatever it liked there, so trusting one without
knowing the proxy would let an attacker pick the address it is counted under). So all your users share one address: the
address limit then counts everyone's failures together, and the pair (name, address) is the same for everyone, which means
**someone behind the same proxy can lock any name out for the window**, which is the lockout the design above prevents
everywhere else. Until the real client address is read from a configured proxy (handoff brief 35 stage 2), either raise
`throttle_viewer_address_failures` and `throttle_viewer_name_failures` (and the admin pair) to what a whole grid's typos
can reach and rate-limit per client at the proxy, or set `throttle_viewer_logins = false` and rely on the proxy. The admin API's
login is behind the same proxy if it has one: its limits are the two `throttle_admin_*` keys.

**What this does not stop.** Guessing a password from many addresses at once (a botnet) is *slowed*, by the delay and by
the cost of every Argon2id check, but not stopped: each address still gets its own tries, and no per-name refusal is
allowed to stop the rest, because that is exactly the lockout above. The brake is the cost of a guess and the strength of the
password; give administrators long ones, and rate-limit and monitor at the proxy as well. The refused logins are in the log.

**The calls to the counters are synchronous and bounded.** The viewer login runs on its request thread, so each call to a shared
counter store waits at most two seconds; a store that is reachable but not answering is treated like one that is down (the
login goes ahead unthrottled, and the log says so), so "viewer logins never depend on the store" holds for a store that hangs
as well as for one that is gone. The admin API's login awaits the store and fails closed (`503`).

The counters are kept in the process, or, when the process hosts the admin API with a RESP token store, in that store, so
every process of a grid counts together. If that store cannot be reached, viewer logins go ahead unthrottled (viewer logins
never depend on it) and the log says so; admin API logins are refused. Behind a reverse proxy every login comes from the
proxy's address, so the failures of everyone count together: someone guessing passwords through the proxy can make others
wait for the window, and, because the pair (name, address) is then the same for everyone, *an attacker behind the same proxy
can lock the owner out of that name*. Until the real client address is read (handoff brief 35 stage 2) this is the
residual of the design behind a proxy; rate-limit at the proxy as well.

## Bounding logins checked at once

Checking a password costs an Argon2id hash, and only `argon2_max_concurrent` of them run at once; the others wait, each on a thread
of its own. Without a bound, someone who opens a few hundred connections at once, each logging in as a different name, holds that
many threads blocked and starves the process, which on the user server also serves every viewer. So a process lets at most
`login_max_pending` logins (viewer logins and admin API logins together, because both use the same processors) be counted and
have their password checked at once. Another one is refused at once, **without being counted as a failure**: a viewer is told
"The login server is busy. Please try again in a moment", and the admin API answers `503 unavailable` with `Retry-After: 1`
(after the same one-second floor as every other non-success answer). A slot is held while the login is counted and its password
checked and given back before the answer to a failed login is held back, so waiting for a delay cannot fill the bound.

The residual is the same as for any bound: someone who can hold `login_max_pending` logins open at once can make everyone else
get "busy" while they keep it up. They could already make every login wait behind their hashes; this turns the wait into a
quick, honest refusal and keeps the process answering everything else (a viewer already logged in, the regions). Size it above
the logins you expect to arrive together (an event, a region restart bringing everyone back) and below what the host can hold
blocked.

## If a website works with your grid

Websites that **write** password hashes keep working: registration (a new row with the old formula) and a password reset (a new
hash and salt) are honoured at the next login, and a reset replaces whatever Argon2id hash the account had. Blocking and
unblocking an account with `passwordSalt = email`, and the `NoPass` marker, work before and after an account is upgraded.

With `legacy_password_hashes = "deny"` a website's reset or registration cannot log anyone in, because what it writes is a legacy hash: the person is refused until an operator sets the password with `reset user password` (or the account API, later). Under `"deny"`, and also with the default, a reset by the website of an account that was already upgraded puts it back to the old hash, to be upgraded again at the next login.

Websites that **verify** a password themselves with the old formula stop working for an account that has been upgraded:
its `passwordHash` is a random placeholder. That is on purpose: the old hash is exactly what is being retired. A site that
needs to check a password should ask the account API (ADR 0020, not part of this release yet) or send the login to the grid.
The same goes for a script that reads `passwordHash` to compare with a hash it computed.

## What is never logged

No password, login secret, hash, salt or placeholder is written to a log, an exception message or an error response; the tests
scan the log output of a series of logins, failures and upgrades for every one of them. Log lines name accounts and say what
happened ("Stored the Argon2id password hash of ...", "Refusing ...: the account has only a legacy password hash").

## What this does not do

No server-side secret (pepper); no change to the viewer protocol; no change to the web-login key (`WebLoginKey`); no throttling of the
HTML web-login form or of the (unused) LLSD login. The JWT login of the old remote console and remote admin is
removed with the rest of that code (ADR 0019); the admin API's login uses the same verifier.
