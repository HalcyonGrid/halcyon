# Account passwords and the login

For grid operators. How Halcyon stores the passwords of accounts, what to set,
and what a website that works with the grid's database has to know. The decision and its reasons are
[ADR 0021](adr/0021-argon2id-password-storage.md).

## What a viewer sends, and why the server hashes that

A stock viewer never sends the password. It sends `$1$` followed by the MD5 of the password in lower-case hex (32
characters), computed on your machine. A web form, or the account tools, may send the password itself in plain text;
the server then takes its MD5 in the same form. That value, `md5(password)`, is **the login secret**: the only thing the
server ever has to work with, and the viewer knows nothing about how the server keeps it.

So the server stores a slow hash **of the login secret**. Anyone who steals a copy of the `users` table has to guess a
password (cheap to try against MD5) and then pay for the slow hash on every guess, which is where
the protection is. Plain-text and `$1$` logins are checked the same way, against the same stored hash.

## How it is stored

Three nullable columns of the `users` table, created by `hc-database --upgrade` ([database.md](database.md)), hold it; the columns that
were there keep their meaning.

| Column | Holds |
| --- | --- |
| `passwordHash2` | The Argon2id hash of the login secret, as a PHC string (`$argon2id$v=19$m=19456,t=2,p=1$salt$hash`). The parameters and a random 16-byte salt travel with each hash. |
| `passwordScheme` | `1` = Argon2id over `md5(password)`. Room for a later scheme. |
| `passwordMarker` | A random 32-character hex placeholder, the same one that is written to `passwordHash` (below). |

`passwordHash` and `passwordSalt` keep meaning what a website expects, for accounts that have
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
placeholder in `passwordHash` and an empty `passwordSalt`. **Nothing in Halcyon writes the old formula.**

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

The `[Security]` section of `Halcyon.toml`, read by the user server (where a grid's logins are checked); a region reads none
of it (ADR 0040). Every key has a default; `bin/Halcyon.sample.toml` has the section commented out.

| Key | Default | What it does |
| --- | --- | --- |
| `argon2_memory_kib` | `19456` | Memory one hash uses, in KiB (19 MiB). Between `8 * argon2_parallelism` and 1048576. |
| `argon2_iterations` | `2` | Passes over that memory, 1 to 64. |
| `argon2_parallelism` | `1` | Lanes, 1 to 16. One is right unless you have measured otherwise. |
| `argon2_max_concurrent` | the processor count | How many hashes may run at once. Each holds `argon2_memory_kib` while it does; the rest wait, so a flood of logins cannot use all the memory. |
| `throttle_viewer_logins` | `true` | Throttle viewer logins, and the old web login page, by account name and by address (below). |
| `throttle_viewer_name_failures`, `throttle_viewer_address_failures` | `20`, `120` | Failed viewer logins as one name from one address, and from one address whatever the name, in the window (below). |
| `throttle_admin_name_failures`, `throttle_admin_address_failures` | `10`, `30` | The same for the admin API's login. |
| `throttle_window_minutes` | `15` | How long a failure counts, for all four limits (1 to 1440). |
| `throttle_slowing_max_seconds` | `3` | The most a failed login's answer is held back (0 to 30; 0 is off). |
| `throttle_password_check_account_failures` | `30` | The most wrong passwords a website's password check takes for one account in an hour, from every address together (1 to 1000000; [the password check of a website](#the-password-check-of-a-website)). |
| `login_max_pending` | eight per processor, at least 4 | Logins checking a password or waiting for a hash slot at once, viewer and admin API together; more are refused at once as busy (below). |
| `login_max_pending_per_address` | `0`: a quarter of `login_max_pending`, at least 2 | How many of those one client address may hold at once; an address over it is refused as busy, taking no slot from anyone else. 1 to `login_max_pending`; equal to it is no per-address limit (below). |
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

The console command `show password-stats` (on the user server) prints how many accounts have
Argon2id, how many have only the old hash (and how many of those have no salt), and how many are blocked. The same
numbers are written to the log at debug level when the server starts. `halcyon-admin` will report them too.

## Do put TLS on the login URL

The login secret is what the viewer sends, so **anyone who can read a login on the network can replay it**: that has always been
true of the viewer protocol and no storage scheme changes it. Serve the login URL over HTTPS (a reverse proxy such as Caddy,
nginx or HAProxy in front of the user server's port, and an `https://` login URI in the viewers) and keep the user server's
plain port off the internet.

**Halcyon terminates no TLS and does no ACME itself** (ADR 0030): a proxy does both, and Halcyon's part is to hand viewers the proxy's address.
Capability URLs are bearer secrets too (the secret is the path: inventory, uploads, the event queue, textures), so they need the same protection, and
every address a viewer is handed has a setting for the proxy's address:

| What the viewer is given | Set | Proxy in front of |
| --- | --- | --- |
| the login URI | the viewer's grid manager entry or login URI (`https://...`) | the user server's port (8002) |
| the region's seed capability (in the login response, a teleport or a crossing: the grid server carries the region's public address), its capabilities and uploads | each region's `[Network] public_url` | that region's `http_listener_port` |
| textures and meshes | each region's `[Startup] aperture_server_url` | Aperture's port (8000), or the balancer in front of several |
| inventory | each region's `[InventoryService] public_url` | the inventory service's viewer port (8004), or its balancer |

**The layout the Compose grid and `grid init` write** is one proxy tier on port 443 with two names, and every row above is a route of it (`https://grid.example.org/login`, `/aperture`, `/inventory`, the grid pages on the
root, and `https://sim.example.org/region-9000` for each region process: [the proxy tier](containers.md#running-with-a-public-hostname-the-proxy-tier-tls), [scaling.md](scaling.md#the-proxy-tier)). The proxy writes no access log, and
what it does log carries no path, query or header, because a capability URL is a bearer secret.

**A path with an encoded separator or dot is refused (400).** The proxy matches a route on the decoded, cleaned path and strips the prefix from the raw one, so `/login/..%2faperture/x` or
`/aperture/%2e%2e/login` is routed by one reading and stripped by the other (a process would be handed a path that still carries the prefix, or one it never expected). Nothing outside the
table is reachable that way, but a process may rely on its prefix having been removed exactly once, so each site's first rule answers 400 to any request whose path (not its query) contains `%2f`,
`%5c` or `%2e` in any case, before any route is tried. No capability, texture, mesh or inventory URL a Halcyon process hands out contains one. The rule is in the generated Caddyfile
(`@encoded_path`) and is tested against the pinned Caddy image.

**What the layout costs.** Two things follow from putting TLS at a proxy in a container of its own, and neither is hidden:

- **The regions see the proxy's address for every caller.** Under TLS every request a region receives from a viewer or from the internet comes from the proxy's edge address, so a script that gates
  on the `x-remote-ip` header of an inbound HTTP request (`llRequestURL`, `llRequestSecureURL`) sees the proxy for everyone and cannot tell callers apart or refuse one. `trusted_proxies` exists only for the user server's logins and admin API ([The caller's address and a load balancer](#the-callers-address-and-a-load-balancer)); a region does
  not read `X-Forwarded-For`. There is no region-side trusted-proxy option (the region taking the caller from the proxy's header when the connection is from a listed proxy) in
  this layout.
- **A compromised proxy container can reach every plain port in the `net` network.** The proxy is on the `edge` network with the `net` container, and the Halcyon processes share that container's
  network namespace and listen on all its interfaces: the admin API, the grid servers and every region's plain port are reachable from the proxy's address, not only the routes of its table.
  The proxy runs read-only with no capability and no admin endpoint, and holds the certificates' keys, but a break-in to it is a foothold on the private network. That is a consequence of the
  separate-container design (the alternative, the proxy inside the namespace, would clash on the ports); do not treat the edge network as trusted, and keep the
  admin API's own authentication strong.

**What the generated proxy sets, and what it leaves to you.** It sets `strict_sni_host` (a request whose `Host` is not the name the client asked for in the TLS handshake is a 421) and a
10-second `read_header` timeout (a client that dribbles its headers cannot hold a connection). It deliberately sets **no request-body limit and no body or write timeout**: a texture, a mesh or an
asset upload on a slow link is legitimate, the capabilities' limits are the processes', and a value that fits one grid would break another. An operator who wants them takes the generated table as
a start and adds `request_body { max_size ... }` inside a site and `read_body`/`write` under `timeouts`, sized to the largest upload the grid allows and the slowest link it serves. It also
sets **no `Strict-Transport-Security` header**: HSTS is per host name and remembered by browsers for its whole lifetime, which would lock out an operator who runs plain `http` on the same name
beside it (a viewer ignores it). An operator whose grid pages are https only adds `header Strict-Transport-Security "max-age=31536000"` to the grid's site; not to the regions' host, whose
content is a resident's.

### The regions are on a host of their own

`llSetContentType` lets a script serve any content type, HTML and JavaScript included, from the address `llRequestSecureURL` returns, which is a region's `[Network] public_url`.
That is a resident's content, and it must not share a **host** with anything that keeps a cookie or a login: the grid's pages, the website toolkit, any page an operator adds.
Cookies are scoped by host and ignore the port, so a separate port is not a separate host; only a separate name is (`grid.example.org` for the grid, `sim.example.org` for the
regions). **The regions' name is neither the pages' name nor under it**: with the browser sign-in on, the viewer hands its browser the session cookie for the pages' host and the design assumes the browser may send it to sub-domains too, so `regions.grid.example.org` beside `grid.example.org` is no longer separate enough (`halcyon-admin grid init` refuses such a pair, the user server issues no sign-in token while a region is on the pages' name or under it, and the simulator warns at start-up). Capabilities on the same host as scripts are harmless: they are bearer URLs and use no cookie. The simulator warns once at start-up when
`[Network] public_url` and `[GridPages] public_url` have the same host or the first is a sub-domain of the second (it names both keys and quotes neither value: it is a warning, because a private or test grid may not care); it cannot
see the website toolkit's address, so this paragraph is where an operator who runs one reads the rule. A path prefix (`https://sim.example.org/east`) keeps the host and is no help here.

Give them all the same scheme: a region whose `[Network] public_url` is `https` while `aperture_server_url` or `[InventoryService] public_url` is not set to
`https` logs one start-up warning naming both, because a viewer would then fetch half of what it needs in the clear. `public_url` unset is what it always was
(`http://host:port`). Other Halcyon processes keep reaching each other at `http://host:port` on the private network, so that traffic (a region to the grid servers,
to another region, to WHIP and MySQL) is a private-network matter, not a public-certificate one: keep those ports off the internet. **Not covered:** the viewer's UDP
circuit (chat, instant messages, movement, object updates) has no encryption in any viewer, and nothing here changes that.

Behind a proxy the user server must be told whose `X-Forwarded-For` to believe, or every login counts under the proxy's address: see
[The caller's address and a load balancer](#the-callers-address-and-a-load-balancer). A certificate, a private key or an ACME account key is never kept in this
repository, a log or a command line; the Compose grid's Caddy keeps its certificates in a named volume.

## Throttled logins

Viewer logins are throttled (`throttle_viewer_logins`, on by default), and so are logins to the admin API
([admin-api.md](admin-api.md)) and the user server's old web login page (below). **Avatar names are public, so no limit may refuse a name: if one did, anyone could stop the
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
- **"The account" is what the user table says it is, and so is a name that is no account.** The table compares the first and the last name, one column at a time, by the collation of the name columns (`utf8mb4_unicode_520_ci`): case, accents and trailing spaces do not matter, so "Grid Owner", "grid  owner" and "Gr\u00edd \u00d6wner" are one account and one count. **A name that is no account is counted by the same rule**: every spelling the table would read as one name shares one counter, so no spelling of a name that is no account's is counted apart while the spellings of an account's are not, and nothing in how a limit or the slowing reaches a name tells a visitor which names are accounts (found by a security review, before it, a name that is no account's was counted by its lower-case spelling, and its accent variants each had a counter of their own). The key is **the database's own weight string** (`WEIGHT_STRING` of the first name and of the last name under that collation), asked **only when the account lookup found none**, so a login that finds its account costs nothing more. Where the store has no such function, or the call fails, the key is an in-process fold (`NameFold`) and the attempt is counted all the same: a failure never leaves an attempt uncounted and never refuses a login that would pass, and the fail-closed rules below are unchanged. The rule covers the viewer login, the sign-in on the grid pages, the old web login page and the admin API login; the account page counts by the account it was given. Only a hash of the account (or of the key), and the address, is kept in the counters.

  **What the in-process fold does not match.** It is a close copy, tested against the database for ASCII, Latin-1 and Latin Extended, Greek, Cyrillic, kana and full-width forms, and it is only the fallback. The differences found: the spacing diacritics as characters of their own (the diaeresis, the acute accent, the Greek tonos and dialytika-tonos), which the collation joins with something the fold keeps apart; the letters Unicode added after version 5.2 (for example `U+037F`, `U+03F3` and `U+0526` to `U+052F`), whose capital and small forms the collation does not fold; and every script the fold has no table for (Armenian, Georgian, Hebrew, Arabic, Indic and the rest, where the collation's own weights apply and the fold only lowercases, decomposes and drops marks). Two spellings the database joins and the fold does not are counted apart **only while the database's key is unavailable**.
- **A name is answered from the name cache only for the account's exact spelling** (found by the same review). The user server's cache of profiles (`[UserServer] profile_cache_seconds`, 0 by default) and a region's matched a name by its trimmed, upper-cased text, which joins spellings the table does not (the whole name in the first name with an empty last name, a leading space, characters that upper-casing equates and the collation keeps apart), so such a spelling was counted as the account and could log in while the cache held the account, and was counted as an unknown name while it did not. A lookup by first and last name now takes the cache's answer only when the two names, composed and with trailing spaces cut, are ordinally equal to the cached account's own; every other spelling, case variants included, asks the database, which decides. What the login throttle counts a name by, and whether a password is checked at all, then never depends on what is cached. A bot's temporary profile and a region's local user (neither is a login's account) are found by name as before.
- Over a limit, the viewer is told "Too many login attempts. Please wait N minutes", whatever the password, so the answer says
  nothing about the account.

| Login | Failures per name and address | Failures per address | Window | Slowing after a name's failures |
| --- | --- | --- | --- | --- |
| Viewer | 20 | 120 | 15 minutes | after 5, plus 0.25 s each, up to 3 s |
| Admin API | 10 | 30 | 15 minutes | after 5, plus 0.25 s each, up to 3 s |

**The old web login page** (the user server's `/?method=login&show_login_form=...`, deprecated in 10.1 and removed in 11.0) is a viewer login for this purpose: its password check goes through the same throttle and the same counters (so a failure there counts against the same name and address as a failure in a viewer), and through the same gate of logins being checked at once, before the password is looked at. It counts the address the HTTP server resolved ([below](#the-callers-address-and-a-load-balancer)), never a header the visitor sends. **A try over a limit is answered as a wrong password is**, after the time of a check, and never "too many attempts": the page's answer must not let a guess be told right, and it has no viewer to show a message to. The key the page hands out, `users.webLoginKey`, is cleared by every password change (the admin API's and the console's), is compared in fixed time with the stored column at each login (never a cached profile's), and the nil id is never a key.

These are the defaults; the four limits, the window and the longest slowing are [Security] settings (the table in
"Settings" above; each is checked at start-up and a value out of range stops it with the key named).

**Behind a reverse proxy or a load balancer** every viewer login reaches the user server from the proxy's address, unless the proxy is
listed in `[UserServer] trusted_proxies`: then the throttle counts the **client's** address, read from `X-Forwarded-For`
([below](#the-callers-address-and-a-load-balancer)), and one client's failures lock out that client and no one else. With no
`trusted_proxies` (the default) no forwarded header is read (a client could write whatever it liked there, so believing one from
anyone would let an attacker pick the address it is counted under), all your users share the proxy's address, the address limit
counts everyone's failures together, and the pair (name, address) is the same for everyone, which means **someone behind the same
proxy can lock any name out for the window**: then either list the proxy, or raise `throttle_viewer_address_failures` and
`throttle_viewer_name_failures` to what a whole grid's typos can reach and rate-limit per client at the proxy, or set
`throttle_viewer_logins = false`. **The admin API's login served by the user server uses the same list**: its throttle counts the client's address through the same
rule (`AuthRoutes.ClientAddress`, `ForwardedAddress.Resolve`), so a proxy in front of the user server's admin API listener must be in
`trusted_proxies` too. (The simulator's and the grid server's admin API listeners have no such setting and count the connection's
own address.) Its limits are the two
`throttle_admin_*` keys.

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
never depend on it) and the log says so; admin API logins are refused. Behind a reverse proxy that is **not** listed in
`trusted_proxies`, and behind any proxy for the admin API's login on a process other than the user server, every login comes from the proxy's address, so the failures of
everyone count together: someone guessing passwords through the proxy can make others wait for the window, and, because the pair
(name, address) is then the same for everyone, *an attacker behind the same proxy can lock the owner out of that name*. That is the
residual of the design behind an unlisted proxy; rate-limit at the proxy as well.

## A lookup that fails is not "no such account"

Every account lookup answers one of three things: **found**, **there is no such account**, or **it could not be asked** (the database down or failing, the user server not answering, a timeout). Code that took the third for the second made three mistakes, and each is closed:

- **A name that could not be looked up is never free.** Sign-up, the console's `create user`, the admin API's creation and `UserProfileManager.AddUser` check that a name is not taken, and a check that cannot be made is a failed creation (nothing is stored), not a free name. The check is not the only guard: the `users` table has `UNIQUE KEY usernames (username, lastname)` on the collation the lookups use (`utf8mb4_unicode_520_ci`), so a second account with the same name, in any case or composition, is refused by the insert too. The unique key does not cover a look-alike (a name that differs only in the characters that look the same; [admin-api.md](admin-api.md#look-alike-names)): that check, the skeleton claim, fails closed on its own. After an insert, the read that confirms the account was stored is the same: if it could not be made the row may exist, so its name stays claimed and the creation is reported as failed (`halcyon-admin names orphans` lists a claim that turns out to have no account).
- **A login whose account could not be looked up is not a wrong password.** The viewer login, the web login page and the web login key answer "The grid could not look up your account just now. Please try again in a moment." and count **nothing** against the address or the name (the throttle above): a database fault must not lock an account out, and it must not be a free guess either, since nothing is checked. The one exception is stated: a failure between the throttle's count of the (account, address) pair, which is taken before the password is checked so that attempts made at once cannot pass together, and the password check leaves that one attempt counted. The failure is logged once, with the type and message of the failure and never a password, a hash or a token.
- **A caller that can act on the difference gets it.** The user server's lookups (`get_user_by_uuid`, `get_user_by_name`, `get_agent_by_uuid`, `get_avatar_picker_avatar`, `update_user_profile`) answer `error_type` `lookup_failed` and its REST `GET /users/<id>` answers 503, never `unknown_user` or 404 for a lookup that failed; the admin API (so `halcyon-admin`) answers 503 for an account lookup that could not be made, and 404 only for an account that is not there; a log-off whose account could not be read is a failed log-off. A region acts on definite answers only: it makes no bot when the name could not be checked, and a cache keeps what a lookup found or what the user service said is not an account, never what a failed lookup returned (item 8 of "Found in review of stage b" above is the object's owner, the same rule). A region of 10.0.x reads `lookup_failed` as it read the old answer.

Where a failed lookup and a missing account lead to the same safe result (a permission check that refuses either way, an add-friend that does nothing for either), the lookup stays the nullable one and is not cached: refusing is the safe direction. [Rows 302, 303, 304, 305](compatibility.md) are the changes.

## Open sign-up

With `open` in force, a stranger can make accounts, so the limits sit before the one expensive step. `signup/create` counts the visitor's address (the TCP peer, or the client a trusted proxy named) and the whole grid in the
`throttle` namespace of the shared store (per process with no store), and refuses before the password is hashed: 20 posts per address per hour, 3 accounts per address per day and 30 accounts per hour in all, each
settable under `[SignUp]` ([getting-in.md](getting-in.md#the-limits-of-open-sign-up)). An account also takes one slot of the login gate's share for the address. If the counters cannot be read the answer is "busy":
the failure is closed, unlike a viewer login, which never depends on the store. The answers are a fixed list that never carries a cause: a taken name, a reserved name and a look-alike of either are all "That name is
not available." An account made this way never carries the reserved-name override, an email address or a chosen id. Nothing typed (a name, a password) is logged: the user server logs the id of the account made, and the
class of a refusal as a counter, `halcyon.signup.attempts` ([metrics.md](metrics.md)).


### The approval queue

An application is **not an account**: it holds a name, the applicant's note and the SHA-256 of an application code, and no password, no email address and no network address; `users` is not touched until an operator has said yes and the applicant has come back and set a password, so a flood of applications fills one small table with a cap (`[SignUp] applications_pending_max`) and not the table a website toolkit reads. The code has the format and the 100 random bits of an invitation code, is shown once and kept only as a hash, and approving turns it into an invitation for that one name through the one function that makes an invitation, so there is no second code to guess. A wrong code at `signup/status` counts in the same `signup:code:<address>` limit as a wrong invitation code and is refused before the table is read; a rejected, a lapsed, a withdrawn and an unknown code are one answer with one body. The note is a stranger's text: it is cut at 500 characters between characters, stored as typed, **never logged**, shown to an operator only through the admin API, and cleaned of control characters, bidirectional overrides and escapes by `halcyon-admin` before it is printed; a tool of your own that prints it must do the same. A decision is one conditional statement, so two operators cannot decide one application two ways. Two live applications cannot hold a name or a look-alike, and the name is checked again when the account is made, so a name taken meanwhile ends the application and says so. The applicant's address is counted (`signup:apply:<address>`, 3 a day) and never stored.

### Invitation codes

A code has 100 random bits (20 characters of Crockford's base 32), so there is nothing to guess; it is shown **once**, when it is made, and only its SHA-256 is stored, so a copy of the database cannot sign anyone up and no list, audit line or log can show one. A typed code is forgiven (any case, spaces and dashes anywhere, `O` read as `0`, `I` and `L` as `1`) and anything that does not normalise to 20 characters is refused without reading the table. With `invite` in force and `open` not, a code that cannot be used is answered `bad_code`, one sentence for a wrong, ended, used-up, revoked or other-name code, and counts against the visitor's address in the key `signup:code:<address>` of the shared store (`[SignUp] wrong_codes_per_address_hour`, default 10 an hour), which is read **before** the table is, so a guesser is stopped without the database being asked. A use is one conditional `UPDATE`, so a code of one use cannot make two accounts, however many race for it. The log stream redacts an invitation code wherever one appears, in the three forms a code takes (grouped, ungrouped, in a URL or a JSON body), and the user server's own log line for a failure names only the type of the exception. The routes that make, list and stop codes are in the `signup:read` and `signup:write` scopes ([admin-api.md](admin-api.md#sign-up-invitation-codes)); a resident's own codes are not served in this release (the account service has no route for them until the signed-in browser stage supplies the resident's session and asks for the password again for a change). A code made for a name serves only that exact name (compared after normalisation, not by the database's collation), a use is taken only after the form's cheap checks and given back only when no account row was made, and a call to the account service without its token gets the server's own `404`.
## The signed-in account page

With `[WebSession] enabled` a resident's built-in browser holds a session cookie, and the pages behind it are the first in Halcyon that change something for a visitor who is not the viewer. The rules, each of which a test pins ([getting-in.md](getting-in.md#the-browser-session), ADR 0051 decisions 10 and 11):

- **The cookie is a session, not a password.** 32 random bytes, stored only as a SHA-256, ended by a log-off, a new login, a password change (by any route: the record holds a fingerprint of the account's password, and the account being blocked or deleted ends it too), `max_hours` or an operator. It is sent by a viewer that marks it `Secure` and `HttpOnly` itself and sends no `SameSite`, so nothing relies on the attribute.
- **Nothing is changed by the cookie alone.** Every form that changes something is a `POST` that must (1) come from the pages' own origin (an `Origin` that is missing, another site's or of another scheme is refused, and so is a `Sec-Fetch-Site` that is not `same-origin`), (2) carry the session's anti-forgery value exactly once (compared in fixed time; the value is in the page and in no cookie), and (3) carry **the resident's password again**. A prim face that shows the page in a frame cannot be used to press a button: the pages refuse to be framed (`X-Frame-Options: DENY`, `frame-ancestors 'none'`), and a click through a disguise still needs a password typed into the page's own field. The one change that asks no password is signing out of this browser.
- **The password is checked as a login's is.** The account service checks it through the login's own gate and throttle: the same counters, by the account and by the address, as the viewer's login, before the password is looked at; a try over a limit is answered as a wrong password is, so a limit cannot be told from a wrong guess, and a right password forgets the failures. A guess on the page and a guess in the viewer add up. A full gate answers `busy` before any hash is made.
- **No call names an account.** The account service's resident routes (`account/password`, `account/terms`, `account/invites`) take the account from the `session` value in the body, and from nothing else: a `user_id` or an `account` in the body is ignored, so the token that opens the channel is not a way to act as a resident.
- **A password change ends what the password opened.** It goes through the one function every other way of setting a password uses: the web login key is cleared in the same statement, every browser session of the account ends (this one too, and the page clears the cookie), the user server's cached copy of the account's profile is updated in place, and a viewer that is logged in stays so.
- **Only the viewer can sign a browser in.** `POST /session` is refused with no cookie, and without the account service being asked, when it carries an `Origin` or any `Sec-Fetch-` header: the viewer's own HTTP stack sends neither and a web browser always sends one of them, so another site cannot make a visitor's browser sign in as someone else. Refused exchanges are counted per address (30 in 10 minutes) and over the limit even a good token is refused; the counters being unreadable does not stop the exchange, and it says so in the log.
- **The sign-in page is the one place a password is typed into a page, and it is guarded as the viewer's login is** (`[WebSession] sign_in_page`, [getting-in.md](getting-in.md#signing-in-on-the-page), [rows 360 to 366](compatibility.md)). The password goes through the login's own gate and throttle (counters shared with the viewer, an unreadable counter refuses the try), a code through the login's own second-factor check; every refusal is one sentence after the time of a check, so a name's existence is not told; the step between a password and a code is single-use, five minutes, three tries, and holds no password; a return path is only ever one of nine fixed pages of the pages' own; a remembered computer is not honoured; the page is closed while `[Security] throttle_viewer_logins` is false. A session made there is of its own kind (its cookie is `__Host-halcyon_session` on an `https` grid), bound to no login session, so a viewer's log-off does not end it (an operator ends it with `halcyon-admin user end-web-sessions`; it is not good while the grid's login level is above the account's); it ends with a password change or reset, an operator's block, delete or reset of two-factor login, `halcyon-admin user end-web-sessions`, "Sign out of this browser", `max_hours`, and the switch being turned off (its own generation, `halcyon:websessiongen:1`). A resident must type the password only where the browser shows the grid's own address; a page on a prim's face can show a copy of the form, which no server rule can stop.
- **Turning the switch off ends the sessions.** The sessions have a generation, one number in the shared store (`halcyon:websessiongen:0`). A user server that starts with `[WebSession] enabled` off and a `[SharedStore]` raises it by one; a session carries the generation it was made under, and one of an earlier generation is no session and is ended at its next check, so turning the switch on again later does not bring old sessions back. While a user server with the switch on cannot read the number, it makes no session and serves none. Set the switch the same on every copy of the user server.
- **The password asked again is limited twice.** Beside the login's own counters by account and address, wrong passwords on the page count against the account alone, from every address together, and at twice `throttle_viewer_name_failures` (40 by default) the account's page checks are refused until the window ends. And where the viewer's login goes on when its counters cannot be read, a password asked on the page is refused: it is a second factor of the signed-in page, not a way in. `throttle_viewer_logins = false` removes both, as it removes the viewer's limits.
- **Accepting terms accepts what was shown.** The form names the version it displayed, and a version that changed meanwhile is `stale` before the password is asked.
- **A script cannot read the cookie.** A region is never on the pages' host or under it (above), and as a second guard the `cookie` header an HTTP-in script is given has the pairs `halcyon_session` and `__Host-halcyon_session` removed (a request with no other cookie has no `cookie` header).
- **Nothing a visitor typed, no password, no code and no session value is logged, put in a URL or an error.** A page repeats no field; a password field is never filled in; a code is shown once, on the answer to the post that made it, and is stored only as its SHA-256.

**Two-factor login (ADR 0051 decisions 12 and 13).** With `[TwoFactor] enabled` an account may turn it on for itself, and **a password alone then never logs into it**.

- **The code is RFC 6238's**, written in this repository (HMAC-SHA-1, six digits, a 30 second step, a 160-bit key, no package): the step before, the current and the next are accepted, and **a step is accepted once**, by one conditional `UPDATE` of the account's last step, so a code cannot be used twice on one copy or on two.
- **The key is never stored.** It is sealed with AES-256-GCM (a random 12 byte nonce per row, the account's id as the associated data, so a row moved to another account does not open) under a 256-bit key that only the user server is given (`[TwoFactor] secret_key_file`). Reading the table gives no key and no code; the key to open it is not in the database or in a backup of it. **A row that cannot be opened is "unavailable", never "no second factor"**: whoever asks a code treats it as a refusal.
- **Recovery codes** are ten, 16 characters of base 32 (80 bits), shown once and stored as an HMAC-SHA-256 under a key derived from the secret key, each used once by one conditional `UPDATE`; making new ones replaces all of them.
- **Guesses are limited where the check is**, so no caller can ask for codes without the limits: five wrong codes from one address for one account in 15 minutes and that address is refused (a right code too); ten wrong in an hour from anywhere, or ten wrong in 24 hours however slowly they come (the daily cap, [row 310](compatibility.md)), and the second factor of the account is locked for 15 minutes, doubling at each lock to a day, **kept in the account's row** so that a restart of the counters or another copy forgets nothing. A counter that cannot be read refuses the check and spends no step.
- **The guess budget, stated.** A code is six digits and three steps are accepted, so a guess is right with a chance of about 3 in a million, and it can only be made after the right password. A recovery code is 80 bits, so guessing one is worth nothing, and a wrong one is counted. **Two per-account limits bind and either locks**: ten wrong answers in an hour, and ten in 24 hours (the daily cap, a second counter whose window is a fixed 24 hours from the first wrong answer; wrong codes, wrong recovery codes and wrong remembered-computer values count; a right answer does not clear it; the lock does). A patient attacker who holds the password therefore gets **about ten guesses a day** (nine just under the cap, or ten and a lock that doubles from 15 minutes to a day), from any number of addresses: about 3,650 a year, **about 1 chance in 90 a year** of continuous attack, where the hour's limit alone left about 216 a day and about 1 in 5. **A recovery code goes through a lock**, counted when wrong, so a lock set by someone who knows the password cannot keep the resident out; **the lock level falls one step for each 24 hours without a wrong code**; **a remembered-computer value that does not fit is counted as a wrong code**, because the machine value (an MD5 of a hardware address) is guessable by someone who holds a copied `mfa_hash`.
- **Nothing is turned on by begin alone.** A begun key asks nothing at login until a code of it has been typed (confirm), so a mistake cannot lock an account out.
- **The password form asks a code** for an account that has it on (`account/password`), after the password and through the same limits, so a stolen session with the password typed cannot change the password. Turning it off and making new recovery codes ask the password and a code.
- **The operator's reset** (`DELETE /v1/users/{id}/two-factor`) needs `users:write` and every scope the account holds, removes the key, the codes and the remembered computers, and ends the account's browser sessions and admin tokens. It also logs the account's viewer session off, and its answer says to **set a new password first, then reset** when the password may be known to someone else, because once the second factor is gone the password alone logs in. It leaves a line in the audit log with the account's id and nothing of a key.
- **The login asks for it after the password and the terms, and changes nothing until it has passed.** The order is the password, the login level, the terms, the second factor, and only then the terms acceptance is recorded, the account's former session ended and the agent made. A challenge (`mfa_challenge`) therefore ends nobody's session: a stolen password cannot log a resident off or make an agent. A key that cannot be opened and a database that cannot answer are `mfa_unavailable`, a refusal, never "no second factor". An account with none, or with a key begun and not confirmed, is answered as before.
- **A remembered computer is a bearer value, bound to the machine it was made on.** The viewer is given 256 random bits (`mfa_hash`) once, after a right code; the database keeps only their SHA-256 and a keyed hash (HMAC under a key derived from the secret key) of the viewer's `mac`, the viewer's name and times. A copy of the value taken from another machine is a challenge, so is one that expired (`remember_days`, 30 at most), was forgotten (a resident or the operator), or belongs to another account; an all-zero or missing `mac` binds nothing, so for such a viewer the value is a plain bearer value for its days (a viewer that sends the all-zero `mac` is told nothing different; this is the viewer's design). A password change forgets every remembered computer of the account, and a value that does not fit counts as a wrong code. The value is checked before the limits and a right one passes while the account's second factor is locked: the lock answers guessing, and 256 bits are not guessed. At most ten computers are kept per account. A value that is not 64 hexadecimal characters is never looked up.
- **The admin API's login checks the code after the password and the `auth:login` scope**, so a code is spent only on a login that would otherwise succeed and nothing is said of a second factor to someone who does not know the password; the limits are the same ones. A remembered computer's value does not count there.
- **A web login key is refused** for an account with a second factor (and when the second factor cannot be looked at). The deprecated web login page ([row 251](compatibility.md)) stores no key for such an account ([row 313](compatibility.md)), so none is made that would have to be refused.
- **Turning it on ends what the account was let in with** ([row 312](compatibility.md)): the other browser sessions and every admin API token of the account end when a key is confirmed, so a session or token taken before the resident asked for more does not outlast it.
- **Switching it off is guarded, at start-up and while it runs.** A user server with `[TwoFactor] enabled` off and any confirmed second factor in the database **does not start**: ignoring the rows would let a password alone into accounts that chose to need more. It says how many accounts, never which, and the way out (`halcyon-admin user reset-all-two-factor` with the switch on, then off). **A watch** covers the rest ([row 309](compatibility.md)): a copy with the switch off reads the number of confirmed rows at start-up and then at most once a minute, and while it is above zero or cannot be read it refuses the viewer login (`mfa_unavailable`) and the admin login (`503`) of an account that has a confirmed row, reading that account's row only while the number is above zero. **A grid on which residents turned a second factor on must not be rolled back to 10.0.x**, which ignores the tables.
- **No code, recovery code, key or hash is logged, put in a URL or an error**, and the log stream's redaction hides the shapes of a typed code, a recovery code, the key an authenticator is given and the grid's own key. A device value (`mfa_hash`) is 64 hexadecimal characters, which the redaction already treats as a hash shape; the login's log lines name the account and the outcome only. **No web login key is logged at any level** ([row 316](compatibility.md)), and the debug dump of a request body (debug level 5 and above) replaces the value of `token`, `mfa_hash`, `passwd` and `web_login_key` with `(redacted)` in an XML-RPC, JSON or form body before it is cut.

- **The account page's two-factor forms** are the other account forms' shape: the origin, the session, one anti-forgery value, the password (and a code where the design says so), then the account service, which finds the resident from the session and never from the body. **Turning it on needs the password before the key is shown**; the page with the key is `no-store`, shows it once and is answered only to a post, so a link, a reload of the page or the account page afterwards shows no key (a reload is a post again and makes a new key). Confirming needs a code of the new key and no password, because nothing is on until it, and a begun key asks nothing at login. **Turning it off, new recovery codes and the password change ask a code**, so a stolen session with the password typed cannot take the protection away; forgetting a computer asks the password. A click on a page disguised on a prim face carries the session and the anti-forgery value but no password and no code, and the page refuses it without asking the account service (a test holds it). A key or a recovery code the account service sends is checked for its shape before it is printed, nothing a resident typed is repeated, and no key, code or recovery code is in a URL, a log line or an error. The list of computers shows the viewer's name and days, never a machine value or a hash. **No QR code**: its encoder (QRCoder) depends on `System.Drawing.Common`, which AGENTS.md rule 8 keeps out, so the key is text and a link.

**What is not here.** An operator cannot turn a second factor on for an account, and a grid cannot require one. A stolen session is worth one page of facts and the forms above, each of which needs the password (and, for an account with two-factor login on, a code). A viewer whose browser sends no `Origin` cannot use the forms (they are refused, by design).

### Password reset by the resident

[ADR 0051](adr/0051-getting-in-the-login-service-decides-and-the-grid-pages-are-its-web-face.md) decision 9; the operator's steps are in [getting-in.md](getting-in.md#password-reset). A code lets someone set an account's password, so **making one is guarded exactly as setting a password is** (`users:write`, every scope the account holds, never for an in-world god account) in the same transaction that stores it, and the code is shown once and kept only as its SHA-256 (it has 100 random bits, so there is nothing to guess). The redeem call is built so that a stranger learns nothing: the new password's rule is decided first from the password alone (a guesser cannot learn a code is right without using it up), every other refusal is one answer after one hash's time and the same bytes, the address's limit is read before the code is compared, the comparison is in fixed time, the use of the code and the write of the password are one transaction (of two calls with one code one wins, a block that lands first wins, and a failure leaves the code and the old password as they were), and nothing a stranger typed is logged. **The guard of making a code is run again when the code is used**: a code records its issuer, and an issuer who is gone, blocked, or no longer holds `users:write` and every scope the account holds now has the code refused and deleted, so waiting does not walk round the take-over rule; a code made by a service token is checked against the scopes the token held, and the one thing not covered is that the token itself may since have been deleted. After a reset nothing the old password opened still works: the account's remembered computers (deleted in the transaction, whatever the two-factor switch says), browser sessions, admin API tokens, web login key and viewer session all end, and two-factor login stays on. Blocking or deleting an account deletes its code, and cancelling a code works with the feature off.

**The page** (`/password-reset` of the grid pages, [rows 323 to 325](compatibility.md)) adds nothing a stranger can learn from. It is the sign-up form's kind of public form: a form token bound to the browser's cookie and to this form only, a post from another site refused, a body bounded at 16 KiB, no script, `Cache-Control: no-store` and a policy that lets the form post to its own site only. **It answers a try in one sentence, "That name and code cannot be used.", and the same page whatever the reason** (an unknown name, a wrong or ended code, a blocked account, a try over a limit), after the user server's one hash's time; a bad new password is the one answer told apart and it is decided from the password alone. **Nothing a visitor typed is echoed**: a refusal shows the form again with nothing filled in, a field past its bound is answered without a call, and no name, code, password or address is logged by the pages (the log names the class of a failure to reach the user server, once a minute). The new password goes from the browser to the pages to the user server over the account service channel and is kept nowhere, so **the operator never sees it** (which is the point of the page over `PUT /v1/users/{id}/password`); put that channel on a private network or `https`, as the sign-up forms ask. A page that is off or cannot ask is one plain "Password reset is closed." page, so it does not say why. The question the page asks to learn the feature is on is an empty `password-reset/redeem` call, which the user server answers before reading anything and does not count as a try, so a stranger who reloads the page cannot use up a name's tries (the limits count wrong codes only), and a stranger who can reach the account service port still needs its token to see even a `400`.

Things to know. **The per-account limit refuses a wrong code only**, so a stranger cannot lock a resident out by typing wrong codes at their name; it counts them and logs a line with the account's id when it is reached. **The per-address limit refuses every try from an address once it has made ten wrong ones in an hour, a right code too**, which bounds the work an address can ask for; a visitor behind an address shared with others (a school, a carrier-grade NAT) can be held off by a neighbour's wrong tries for the rest of the hour, and **behind a reverse proxy that `[GridPages] trusted_proxies` does not name, every visitor is one address, so ten wrong codes from anyone stop the reset for everyone for the hour** (the grid pages warn once at the first private-address visitor: set `trusted_proxies`). **An operator who holds a code can redeem it themselves** and so choose the password; that is no more than `user passwd` gives them. Blocking or deleting an account deletes its pending code.

## The caller's address and a load balancer

Thirty-one handlers of the user server decide by the caller's address: `TrustManager.IsTrustedPeer` against `trustednetworks.txt` (the
regions' and the messaging server's calls: `get_user_by_uuid`, `get_agent_by_uuid`, `get_avatar_appearance`, `register_messageserver`,
the friends calls and the rest). The login's ban check (`bans.txt`), its throttle and the address stored with a session use the same
address. All of them read it from one place, `OSHttpRequest.RemoteIPEndPoint`, which asks `ForwardedAddress.Resolve` once per request.
Behind a layer-7 load balancer (HAProxy, nginx, Caddy, a cloud balancer) every caller, a viewer included, would otherwise arrive from
the balancer's own address, which is a private one the trust list believes, and the trust check would mean "anyone". Two settings are
involved and they do different jobs: **`trustednetworks.txt` still decides who is trusted; `[UserServer] trusted_proxies` decides whose
`X-Forwarded-For` is believed about who called.**

**The rule** (the rightmost-untrusted algorithm):

1. A peer that is **not** in `trusted_proxies` is its own client. The header is **ignored entirely**: a viewer cannot lend itself a
   trusted address by writing `X-Forwarded-For: 10.0.0.5`. With `trusted_proxies` empty (the default) this is the only case, and
   behaviour is exactly what it was before the setting existed.
2. For a peer that is, the lines of `X-Forwarded-For` the listener gives are joined in order and split at commas, and **only the
   rightmost 1,024 characters and 16 entries** (the tail a proxy wrote) are considered: what a client wrote to the left of them,
   however much (17 junk entries, 1,100 characters of padding), is outside the window and never an error, so a client cannot write its
   way to the unknown address and out of `bans.txt` or its own throttle bucket. The entries are **walked from the right**: an entry that is itself a trusted proxy is
   skipped (a chain of balancers) and the first that is not is the client. A proxy appends what it saw to the right of what it
   received, so what a client wrote itself is to the left of the real address and is reached only if every entry to its right is a
   trusted proxy; the entries before the client are never read. (A chain with more than 16 trusted proxies in a row has no client inside the
   window and is unknown.)

   **How many lines the listener gives.** The user server's HTTP listener (the managed `HttpListener`) keeps **only the last** `X-Forwarded-For`
   line of a request and rejects a folded (continued) one: this is verified against the real listener by `UserServerForwardedAddressTests`.
   That is correct for a proxy that appends to the one line (HAProxy `option forwardfor`, nginx `proxy_add_x_forwarded_for`, Caddy) or
   that merges the lines into one. For a proxy that adds a line of its own, last, the last line is its entry: correct. A client's line before
   the proxy's is simply not seen. A chain of proxies that each add a **separate** line leaves the last proxy's line, whose one entry is the
   previous proxy (a listed one), so the result is unknown and refused: it fails closed. A last line that is junk is unknown whatever
   came before. The **admin API's** listener (Kestrel) joins all the lines in order with commas, so the rule above applies to them all.
3. An entry that is not an address (a name, `unknown`, `_hidden`, `127.1`, a form with leading zeros, a zone id, `0.0.0.0`) met on
   the walk makes the header unusable. An entry may carry a port (`192.0.2.1:4000`, `[2001:db8::1]:443`), which is dropped. An IPv4-mapped
   IPv6 address (`::ffff:10.0.0.7`) is the IPv4 address, so the trust list sees the form it knows.
4. **A trusted proxy that gave no usable header** (none, empty, malformed, too long or too many, or only trusted proxies) yields the
   **unknown address** `255.255.255.255`, which no TCP peer has, no header entry can name and `TrustManager` never trusts, **even with a
   `*` line**. The 31 handlers refuse it. The log warns once a minute. The login (which has no trust check) goes ahead; its ban check,
   throttle and stored address see the unknown address, not the proxy's, so every such login shares one throttle bucket (as every login
   behind a proxy does) and a ban on the proxy's own address does not apply to it.

The effective address has port 0 when it came from the header; the stored `agents.agentIP` is its text (core upgrade 11 widened the
column to 45 characters for IPv6).

**The 31 handlers** that decide by the address (every one reads it from the request the dispatcher resolved; `ClientAddressGuardTests`
pins the count and that none reads the peer or the header itself, and `UserServerForwardedAddressTests` calls each of them through a
proxy):

| File (`src/Halcyon.UserServer/Modules/`) | Handlers (XML-RPC methods, also served under their path prefix; REST by path) |
| --- | --- |
| `UserManager.cs` (11) | `get_user_by_name`, `get_user_by_uuid`, `get_avatar_picker_avatar`, `update_user_current_region`, `logout_of_simulator`, `get_agent_by_uuid`, `update_user_profile`, `get_user_preferences`, `save_user_preferences`; REST `GET` `/users/` and `DELETE` `/usersessions/` |
| `UserServerAvatarAppearanceModule.cs` (8) | `get_avatar_appearance`, `get_bot_outfit`, `update_avatar_appearance`, `add_bot_outfit`, `remove_bot_outfit`, `get_bot_outfits_by_owner`, `get_cached_baked_textures`, `set_cached_baked_textures` |
| `MessageServersConnector.cs` (7) | `region_startup`, `region_shutdown`, `agent_location`, `agent_leaving`, `register_messageserver`, `agent_change_region`, `deregister_messageserver` |
| `UserServerFriendsModule.cs` (5) | `add_new_user_friend`, `remove_user_friend`, `update_user_friend_perms`, `get_user_friend_list`; REST `POST` `/get_user_friend_list2/` |

`login_to_simulator` has no trust check (it is the viewer's public method; `check_auth_session`, the region's question about an arriving avatar's session, needs the grid key); the first uses the
address for the ban list, the throttle and the stored address. There is no `set_login_params` method (ADR 0036, ADR 0037): `PUT /v1/grid/login`, with the scope `grid:write`, writes the grid's login level and message of the day into MySQL, `gridsettings`, so every copy of the user server obeys them ([scaling.md](scaling.md)).

**What the header cannot do.** It cannot make a peer that is not a listed proxy anyone but itself. It cannot name a client that the
proxy did not put on the right of the header, unless the proxy passes a client's header through unchanged. It cannot reach a
trust-guarded handler as a trusted address from the outside unless the proxy itself forwards a client-written value as the last entry.

**List the balancer's exact addresses** in `trusted_proxies`, never a network that also holds callers: a region, the messaging server or the
bridge in a listed range would have its direct calls treated as calls through a proxy, with no header, and every trust-guarded handler would
refuse them (the unknown address). The start-up log warns once when a listed range is wider than /8 (IPv4) or /32 (IPv6) (a prefix shorter than that: probably too wide); it
does not refuse.

**Configure the balancer** to **append** to `X-Forwarded-For` (HAProxy `option forwardfor`, nginx `proxy_add_x_forwarded_for`, Caddy's
default, the usual cloud balancers) **or replace** it (HAProxy `http-request set-header X-Forwarded-For %[src]`, nginx
`proxy_set_header X-Forwarded-For $remote_addr`); **never pass a client's header through unchanged**, which lets that client pick its
address. List the balancer's addresses or range (every balancer that can reach the port) in `trusted_proxies`, and **do not publish
the user server's port to anyone but the balancer** (a viewer that reaches the port directly is not a listed proxy, so its header is
ignored, but the layout is simpler to reason about). A call on the internal network from a region or the messaging server need not go
through the balancer: it is a peer that is not a proxy, and `trustednetworks.txt` names it as before. A call that does go through it
(a region pointed at the balancer's address) is trusted only if the address the balancer saw is in `trustednetworks.txt`.

**A layer-4 balancer** that keeps the source address (direct server return, a Kubernetes `externalTrafficPolicy: Local`) needs none of
this and no setting. **The PROXY protocol is not supported** (the user server does not read it); use `X-Forwarded-For` on a layer-7
balancer or a layer-4 one that preserves the address.

**The trust list** compares the address's text with an ordinal `StartsWith` (not culture-sensitive) against `trustednetworks.txt`, and `bans.txt` is read the same way; in both a line starting with `#` is a comment and a blank line is ignored with one warning (a blank line does not ban everybody). The match is by prefix, so `10.0.` also matches
`10.0.100.1`, and an IPv6 peer matches only a line that is a prefix of its text (`::1`, `fe80:`). A list of ranges would be a separate
decision. `trusted_proxies` itself is matched on bits (`10.1.0.0/16` does not match `10.2.0.1`).

**Also changed:** the admin API's login on the user server throttles by this address (the log's refusal lines of the API still print the connection's address). **The unknown address is kept on purpose** (owner decision): a login from a trusted proxy that sent no usable header is not refused, but its ban check, throttle bucket and stored address are the unknown address `255.255.255.255`, never the proxy's, so nothing can reach a trust-guarded handler through it. **Not changed.** Per-call keys in place of IP trust
(the audit's other option: each of the 31 handlers would check the grid keys, and every caller, the regions' `OGS1*` classes and the
messaging server, would send them) were **not done**: they change every caller and the XML-RPC contract.

## Bounding logins checked at once

Checking a password costs an Argon2id hash, and only `argon2_max_concurrent` of them run at once; the others wait, each on a thread
of its own. Without a bound, someone who opens a few hundred connections at once, each logging in as a different name, holds that
many threads blocked and starves the process, which on the user server also serves every viewer. So a process lets at most
`login_max_pending` logins (viewer logins and admin API logins together, because both use the same processors) be counted and
have their password checked at once. Another one is refused at once, **without being counted as a failure**: a viewer is told
"The login server is busy. Please try again in a moment", and the admin API answers `503 unavailable` with `Retry-After: 1`
(after the same one-second floor as every other non-success answer). A slot is held while the login is counted and its password
checked and given back before the answer to a failed login is held back, so waiting for a delay cannot fill the bound.

**One address may hold only a share of the slots** (`login_max_pending_per_address`). A bound on logins at once is a lever: whoever
holds `login_max_pending` of them open makes every other login get "busy" for as long as they keep it up. So one client address
may hold at most its share of the slots, and an address that already holds its share is refused as busy **without taking a slot
from anyone else**: the rest of the grid still gets the other slots, and the lever can only be pulled from enough addresses, or from
behind the same NAT as the people it starves. The rules:

- **The address is the throttle's.** The gate counts the address the login throttle counts, so behind a proxy listed in
  `[UserServer] trusted_proxies` it is the client and never the proxy, and a forwarded header from a peer that is not a trusted
  proxy is never read ([The caller's address and a load balancer](#the-callers-address-and-a-load-balancer)). An IPv6 address counts
  by its **/64** (one subscriber usually holds the whole of one, and a client that rotates its privacy address inside it is still
  one address, which a count by the full address would let it escape), and an IPv4-mapped IPv6 address is the IPv4 address it
  maps. A trusted proxy that names no client gives the one "unknown" address, which is one bucket for all of them, as in the throttle.
- **The default is a quarter of `login_max_pending`, at least 2, and never more than `login_max_pending`** (16 of the default 64 on
  an eight-processor host; 2 of the smallest, 4). A login holds its slot for a password check, about a tenth of a second, not for
  a session, so a household needs two. Four addresses acting together can still fill the default. `0`, or leaving it out, is this
  default and never "no limit"; a value from 1 up to `login_max_pending` is the share; setting it equal to `login_max_pending`
  gives one address the whole gate, which is no per-address limit. A value above `login_max_pending`, or below 0, stops start-up with
  both keys named.
- **A large NAT needs a larger share.** A school, a campus, a convention or a carrier-grade NAT puts many people behind one address, and a
  region restart or an event brings them in together: past the share, their viewers are told the server is busy and
  try again, which they do. Raise `login_max_pending_per_address` (and `login_max_pending` with it) to what such a site's
  simultaneous logins can reach. Behind a proxy that is **not** listed in `trusted_proxies` every login comes from the proxy's address,
  so the whole grid shares one share: list the proxy, as the throttle needs.
- **The answer is the same as for a full gate**: the viewer is told "The login server is busy", the admin API answers `503` with `Retry-After: 1`,
  and neither counts as a failure. It is told apart in the metrics (the outcome `busy_address` of `halcyon.login.attempts`, against
  `busy` for a full gate: [metrics.md](metrics.md); the address is never a label, because addresses are unbounded and personal data)
  and in the log, where the line names the address, **at most one line every 30 seconds** with a count of those refused without one, so a
  flood cannot flood the log. The admin API's own routes that hash a password (creating an account, setting a password) are made by an
  authenticated operator, hold no client address and take a slot from the capacity only.
- **The table is bounded.** An address has an entry only while it holds a slot, and the entry goes with its last slot, so the table is never
  larger than the slots held (`login_max_pending`, at most 100000) however many addresses are made up. The check against the share and
  the taking of the slot are one step under one lock, so two logins from one address cannot both pass at one slot short of its share. A slot is
  given back exactly once on every path: an answer, a refusal, an exception and a cancelled request.
- **Each process counts its own.** The gate protects the threads and memory of one process, so it and its shares are per process, in
  memory, and a grid of several user servers behind a balancer has the share on each (ADR 0032): an address can hold its share on every
  one of them.

What is left: someone with many addresses can still fill the gate (`login_max_pending` in all, from enough addresses), and
someone behind your users' NAT can still use up that NAT's share. They could already make every login wait behind their hashes; this
turns the wait into a quick, honest refusal and keeps the process answering everything else (a viewer already logged in, the
regions). Size `login_max_pending` above the logins you expect to arrive together (an event, a region restart bringing everyone back) and below what the host can hold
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

## The password check of a website

A website may ask the grid whether a resident's name and password are right (`POST /v1/users/credentials:check`, [admin-api.md](admin-api.md#the-password-check), [ADR 0052](adr/0052-a-websites-account-jobs-through-the-admin-api.md) point 4). The route is a way to guess passwords, so what it is allowed to do is narrow, and a leaked token for it is bounded by these rules:

- **The scope is granted one by one.** `users:authenticate` is in no role template, `administrator` included, and `last_holder` does not guard it. Only a website's own account holds it, given on purpose; an administrator cannot check passwords with their own login unless they were given it, and cannot take over an account that holds it (the takeover rule asks the caller to hold what the account holds).
- **The check reads the viewer login's counters and never writes them.** It refuses a name and address, or an address, that is over the viewer login's limit, exactly as a viewer login would, so guesses made in a viewer or on the sign-in page count against the website too. It counts its own tries and failures under counters of its own (the same limits, a purpose of its own), which the viewer login and the sign-in page never read; a right password forgets only the check's own count for that name and address, never the viewer login's. So no token holder, whatever address they name, makes the viewer login or the sign-in page refuse anyone, and a guesser who uses both doors gets at most twice the tries per name and address. The check also takes a slot of the gate of logins being checked and costs the same Argon2id check as a viewer login.
- **A ceiling per account bounds what an invented address cannot.** The address counted is the one the website passes, so a caller that holds the token and invents an address for every call is not stopped by the address counters. `[Security] throttle_password_check_account_failures` (default 30) is the most wrong passwords the check takes for one account in an hour, from every address together; over it the check refuses that account, a right password included, until the hour has passed, with the one answer every refusal has. A right password does not lower it, and the viewer login and the sign-in page never read it: a stranger who uses a website's public form from many addresses can lock a resident out of that website's sign-in for the hour, never out of the viewer. **A leaked token therefore gets at most that many guesses an hour at any one account, and at most `rate_limit_authenticate_per_minute` checks a minute overall** (120 by default, 172,800 a day for one creator, spread over as many accounts as the caller names, an administrator's account included). Those two numbers are the real bounds: an invented address defeats the address counters, and only them. A rate class of `0` turns the check off (`409 password_check_off`) instead of making it unlimited.
- **The address must be the connection's.** A website passes the address of the connection it is serving, as its own trusted proxies give it, and never one taken as it stands from a header the visitor can set, such as `X-Forwarded-For`: a visitor who chooses the address chooses whose counters fill. A website that sends the same address for every resident (its own) puts all of them in one bucket; the API warns about that at most once an hour per token.
- **What is typed is a password.** The check hashes the text it is given into the form a viewer sends before it compares, so the viewer's hashed form (`$1$` and 32 hex digits of an MD5) typed into a form is a wrong password, not a way in with a hash that was read from somewhere; a password that begins with `$1$` works. The sign-in page does the same. A viewer login itself is unchanged.
- **The viewer is never refused because of the check**, and nothing the check counts is seen by it. What the check does share with the viewer is the second factor's counters and lock: a wrong code, which is looked at only after a right password, counts against the account's second factor as a viewer's wrong code does.
- **Every refusal is one body**, `{"result": "refused"}`, after the time of one check: an unknown name, a wrong password, a blocked or deleted account, a try over a limit and a locked second factor are not told apart, so the answer cannot tell a token holder which names exist. A right password is the only thing the route reveals, and only for the resident whose password it is.
- **A password alone is never enough for an account with a second factor**: the route answers `second_factor` and looks at a code only after the password is right, under the viewer's limits and lock.
- **It gives no access**: no token, no session, no scope, and an administrator account is answered like any other with the answer `good` and nothing more.
- **It is counted** in a rate class of its own (`rate_limit_authenticate_per_minute`, 120 per creator and minute, a check counted whatever its answer; `0` turns the check off), audited (`op user.credentials-check`, one outcome word and the account's id, never the name, password, code or address) and measured (`halcyon.credentials.checks`, [metrics.md](metrics.md)). A request is not stored anywhere, and `Idempotency-Key` is ignored. The route's own audit line names no name, password, code or address; the login's shared lines in the log do name the address when a throttle or the gate refuses a try, so a website's account should not hold `diagnostics:read`, which streams them.

**Ending a leaked token.** A leaked token is a password oracle (bounded as above) and, for every `good`, a confirmed password. In this order:

1. Revoke every token of the website's account with `POST /v1/tokens/revoke-all?user=<its account id>` (`tokens:admin`; it ends the service tokens the account made too). That alone does not stop the account logging in again, because its password still works.
2. Take the scope away: on the server run `hc-database --access-remove users:authenticate --account "First Last" ...`; the removal revokes the account's tokens and the API's processes pick it up within about ten seconds. An administrator who does not hold `users:authenticate` cannot remove it, block the account or set its password through the API (the takeover rule), which is on purpose: the scope cannot be lifted off a website by anyone who could not also use it.
3. See that nobody else holds it: `hc-database --access-holders users:authenticate ...` lists the accounts that do, and the website's own account should be the only one.
4. Read that token's audit lines (`op user.credentials-check`, with the token's id) for the outcomes `good`, `good-recovery-code` and `second-factor`. **The residents named by those lines have had their passwords confirmed to whoever held the token, and need a password reset** (a `second-factor` line means the password was right too). A recovery code a `good-recovery-code` line spent is gone: the resident makes new ones.
5. Always change the website account's own password: a token is made by logging in as that account, and the password may have leaked with it.

**Before a rollback to 10.0.x**, end the website's password check the same way: revoke the account's tokens and remove `users:authenticate` with 10.1.0's `hc-database --access-remove`. A 10.0.x user server does not count a scope it does not know in the takeover rule, so while the grant is stored an administrator could take over the website's account.

## What is never logged

No password, login secret, hash, salt or placeholder is written to a log, an exception message or an error response; the tests
scan the log output of a series of logins, failures and upgrades for every one of them. Log lines name accounts and say what
happened ("Stored the Argon2id password hash of ...", "Refusing ...: the account has only a legacy password hash").

**A viewer's session id, secure session id and circuit code are credentials too** (a circuit code with a session id opens a UDP
circuit as that agent; the secure session id signs the agent's other calls), and **no log call names one**: a mismatch is logged
with the agent's id and the fact that it happened ("Agent/Session mismatch for agent ..."), never with either session id, and a
circuit code is not logged at all. They are bare UUIDs and numbers, which the admin API's log stream cannot recognise by shape, so
this is held at the source: `LogSecretGuardTests` reads every log call under `src/` (across lines, to its closing parenthesis) and
fails when one passes an identifier that is a session id, a secure session id or a circuit code. The one exemption is
`imSessionID`, the id of an instant-message conversation (a group chat or a conference: an id every participant already holds, not
a login session). A new log line needing to say "which session" says which agent. The stream's redaction also hides the value of a
key named `session`, `circuit`, `ses` or `sid` as a net, not as the rule.

## Bearer URLs, and where their randomness comes from

A capability URL (the seed, every capability the seed names, the URL an upload is sent to, a script's `llRequestURL` address) is a bearer secret: whoever holds it is the agent as far as that one call goes, so a
URL is a path nobody can guess and it is never logged (`LogSecretGuardTests` holds the identifiers that name one out of log calls; the HTTP server writes a `/CAPS/` path to no log line; the admin API's log stream
redacts the shape as a net).

* **A capability's path** is the agent's capability object path (`UUID.Random()`, which is `Guid.NewGuid()`: 122 random bits from the operating system's generator) with a suffix, or a path of its own made the same way.
* **An upload's URL** is made by one class, `OneShotUploaders` (through `Caps.RegisterUploader`): `/CAPS/UL/` and 128 bits from `RandomNumberGenerator`, independent of the agent's capability path (a leaked upload URL must not
  hand over the agent's capabilities), one post and then gone (a second, or a racing, post gets nothing), removed after ten minutes, at most 32 pending per agent (the oldest is dropped for a new one) and removed with the agent's capabilities.
  Possession of the URL is the whole proof: the handler does not ask who posts.
* **Circuit codes, session ids, tokens, nonces and pairing codes** come from `RandomNumberGenerator` or `UUID.Random()`. `Util.RandomClass` is `Random.Shared`: thread-safe, and for what is no secret (a spawn point,
  where a tree grows, retry jitter); it is predictable and never mints a secret.

`RandomnessGuardTests` holds the last rule at the source: every use of `Util.RandomClass`, `new Random(...)`, `Random.Shared` or `System.Random` under `src/` is on a list with the reason it is not a secret, a new
one fails the build until it is either replaced or listed, and the files that mint capabilities, uploads, sessions, tokens and codes may have none at all.

## The record of what an administrator did

Every admin API operation writes an audit line (`[ADMIN-API] user ... op ... outcome ...`, [admin-api.md](admin-api.md)). In the
container images that line goes to the console appender and nowhere else (there is no log file: the root filesystem is read-only), and
`docker logs`, the terminal and `GET /v1/diagnostics/log` all read that one appender. The appender's level can be raised (the
console's `set log level`, or `PUT /v1/diagnostics/log-level` for `diagnostics:write`), so the audit logger is **exempt from the
console's level**: whatever level is set, every audit line reaches the terminal, `docker logs` and the stream, and a level change
writes its own line (`outcome started`) before it takes effect. A holder of `diagnostics:write` can quieten the log but cannot act
without leaving a line. Only the audit logger is exempt; its lines carry ids, never free text. An operator who ships logs elsewhere
should keep those lines: they are the only record of who changed what.

## A viewer's link request makes links and nothing else

The only way to make a link is the inventory service's link request (`AisService`), which refuses every type but 24 (`AT_LINK`) and 25 (`AT_LINK_FOLDER`) before it does anything else, with one
Debug log line (the agent id and the type). A stock viewer sends only link types 24 and 25 (`link_inventory_array`). The region's UDP `LinkInventoryItem` handler is not answered
([the section below](#legacy-viewer-paths-retired-fewer-ways-to-write-inventory)), because a handler that copies the message's asset type, inventory type and old item id into a new inventory item with **full permissions** (modify, copy, transfer, export),
and puts the id it copied into the item's asset id instead of a pointer to another item, would let a modified viewer make itself an item **of any type naming any asset id it knew**
(a material, an environment settings asset, a texture, a sound, an animation, a notecard, a script, an object, a wearable) and hold it with full permissions, whatever
the real item's owner had marked no-copy, no-modify or no-transfer, and the permission rules that look for "an item of mine that names this asset" (PBR materials,
extended environments, rezzing, dropping an item into an object) would then hold for it. The limit would be knowing the asset id: ids of textures, sounds, animations, materials
and settings are shown to every viewer that sees the thing that uses them; an id of an object, notecard, script or wearable is known only to someone who had, or was
shown, an item that names it. **An item made that way by an earlier release is not found or removed**: a forged item is an ordinary item of that agent. An operator who
suspects one finds it by an item whose asset type is not 24 or 25 but whose asset id is that of a thing the agent never made or was given; there is no automatic scan.
The sweep of the other inventory messages that make or copy an item is in [pbr-materials.md](pbr-materials.md#security).

## Legacy viewer paths retired: fewer ways to write inventory

A legacy message is not answered only where every target viewer's source shows it prefers the modern path ([legacy-viewer-paths.md](legacy-viewer-paths.md)). For the attack surface that matters: **each UDP inventory writer retired is one fewer path by which the region writes inventory beside the inventory service**, and a path that had its own rule to get right. The region does not answer `LinkInventoryItem` (the message the section above describes: nothing can reach that handler, and the inventory service's link request, which makes links only, is the one way to make a link), `RemoveInventoryObjects`, `FetchInventoryDescendents` and `FetchInventory`; and an asset is not read **by its ID** over UDP (`TransferRequest` of source type 2), which was a way to read any asset type but a notecard, a script or an object without an inventory check, **for any agent**: every request is answered with the missing-asset error (Aperture is mandatory and a login without it is refused, so there is no session that needs the path). A forged `LinkInventoryItem` makes nothing (`PbrMaterialInventoryTests`, a canary). **The five writers `UpdateInventoryItem`, `UpdateInventoryFolder`, `RemoveInventoryItem`, `RemoveInventoryFolder` and `PurgeInventoryDescendents` are not answered either** (every target viewer's source shows they are sent only when AIS is unavailable): five more ways to write inventory beside the inventory service are gone, with their handlers, the asset-transaction update that served the UDP item update (`AgentAssetTransactions.RequestUpdateInventoryItem`), and the scene methods only they called; the folder rules, the item rules and the write-failure handling they reached live on in the inventory service (`CheckedInventoryStorage`, `InventoryItemRules`, `AisService`), where their tests are, each shown to fail when its rule is broken ([inventory/udp-writers-migration.md](inventory/udp-writers-migration.md)). One rule of the legacy path is not carried: the UDP purge refused a folder outside the trash and lost and found, and the viewers that use AIS delete folders outside the trash on purpose; what protects an inventory (the owner, the root, the system folders) is the service's. A forged one of the five changes nothing and is answered with one Debug line per type and one alert per circuit (`RetiredInventoryUdpTests`, a canary). **Open on purpose** (the viewers still use them, with the rules unchanged): `CreateInventoryItem`, `CreateInventoryFolder`, `MoveInventoryItem`, `MoveInventoryFolder`, `CopyInventoryItem`, the item and covenant transfers, the task inventory messages, and `RequestImage` for baked textures only (a texture that is no one's bake is answered `ImageNotInDatabase` with no read of the asset store, so the UDP path does not read a texture by its ID; `ServableBakeTests`, `UdpTextureBakesOnlyTests`).

## The server-side permission checks are on unless you turn them off

`[Startup] serverside_object_permissions` **defaults to `true`**. The permissions module is the one gate between a resident and the things only some residents may do: copy, modify and transfer an object, change a
parcel, issue an estate command, and (for `llSetEnvironment` and the `ExtEnvironment` capability) change the region's or a parcel's environment. With the key `false` the module answers yes to every one of them for
every user: **anyone may change the environment, the estate settings, parcels and inventory**. That is the operator's explicit choice and the region logs one warning at start; it is not a default. In 0.9.45 the default is `false`, so a 0.9.45 configuration that leaves the key out grants every permission to everyone.
`bin/Halcyon.sample.toml` sets it `true`, and the Compose grid and `grid init` use it.

## The grid key is the grid's root secret, and there is no default

**The trust model these sections assume.** One grid owner runs every region on a grid. A grid does not accept connections from a third party's grid or from a third party's regions, so **a region on the grid is trusted** and the grid key is the secret that says "this caller is one of ours". The defences below are against anything else that can reach a region's or a server's port: an outside host, a leaked or sniffed key, a misconfigured default. They are not a defence against a region run by someone the owner does not trust. If that ever changes (regions run by other operators), the design in [ADR 0046](adr/0046-requests-between-regions-are-signed.md) is the place to start, and a region's word about its own objects, permissions and attachments would then need confirming; until then those stay trusted.

The flaw: **a region whose configuration never set `[Network] grid_send_key` accepted the header `Authorization: Basic bnVsbDpudWxs` from anyone who could reach its HTTP port**, and the same default was in the user,
grid and messaging servers' files. The key was the literal text `null`, and nothing refused it. Every call another region, the user server or the messaging server makes to a region carries that header
(`Basic base64(key:key)`), so **with the default key anyone who could reach a region's HTTP port could log in as any avatar and rez any object**: `/agent/` (pre-register any avatar's circuit under any session
and kick the avatar who is there, change a neighbour's copy of an agent's position, groups, appearance and attachments), `/object/` and `/object2/` (rez any object with any owner, creator, permissions and scripts, and
**delete any object in the region by id**), `expect_user`, and the neighbour messages (a forged neighbour made the region send **its grid key** to an address the caller chose). **Every earlier release has it, the old
release line included**; it needed a region (or a grid) configured by hand without the key, since the shipped sample set `null` explicitly and the Compose grids and `grid init` set a real key. Five XML-RPC methods
had no key at all: **`grid_instant_message`** (a forged IM from any sender, in any dialog: an offer, a lure, a group notice; dialog 39 made a calling card from the forged sender), **`presence_update_bulk`** and
**`terminate_friend`** (a forged presence, a forged end of a friendship), **`land_data`** (a parcel's metadata by region handle) and `check` (not a method: see the loose ends below). Bodies were read in full before the key was looked at, so a caller without it
could also make a region buffer any amount of memory; a failing XML-RPC call returned the exception's text and stack to the caller; and the key was compared with `==`.

The rule: a process whose key is unset, empty or `null` **does not start** (`[Network] allow_insecure_grid_key = true` is the explicit, warned way to run an insecure throwaway grid); the send and the receive key are each
checked; the key is compared in constant time (`CryptographicOperations.FixedTimeEquals`); **every interregion endpoint checks the key from the headers before it reads the body, and bounds the body** (table in
[configuration.md](configuration.md#what-the-interregion-endpoints-of-a-region-take)); the five XML-RPC methods that had no key, and `expect_user`, need the key in the `Authorization` header and are reachable only at
`/xmlrpc/<method>`; and no remote caller is ever sent an exception's text or a stack trace (the log has it, with the caller's address). XML-RPC with a `DOCTYPE` was checked: it is refused as invalid XML before it is parsed.
**What the key check alone does not do**: the key is a bearer secret that works for every request, travels in clear text over plain HTTP unless a proxy or TLS is in front, and a holder of the
real key can do everything above unless the region's own checks (next section) refuse it. **Rotate the key if a region ran on the default**; if one did, treat what the key could do as done (look for objects rezzed by an owner who was not in the region).

**Further bounds.** (1) A POST of **any path** with an LLSD content type (`application/llsd+xml`, `application/xml+llsd`, `application/llsd+json`) went to the LLSD route, which read the whole body
with no bound and no key check (a 40 MB body to `/agent/x` was read, parsed and answered `200` after about 250 ms, where the same body as `text/html` got `401` at once). An LLSD content type takes the LLSD route
**only for a path an LLSD handler is registered for** (a region has one, `/MAP/MapItems/<handle>`); any other path is handled as if it had no LLSD type (a guarded `/agent/` answers `401` from the headers, an unknown path
the XML-RPC entry's `404`), and the LLSD read is bounded (`BaseHttpServer.MaxLlsdRequestBytes`, 16 KiB on a region). (2) The grid, user and messaging servers read an XML-RPC body of any size, both as a method named
in the body of a POST to `/` and at `/xmlrpc/<method>`; both stop at 1 MiB (`BaseHttpServer.DefaultBodyBytes`) and answer `413` unread. (3) At debug level 5 and above the server read and logged a request's body
before the guard looked at the key (an `expect_user` body carries a key); the dump skips a guarded handler's body, reads at most 64 KiB, and does not throw on a stream that cannot be read twice (debug level 5
answered `500` to every request). (4) A grid key under 16 characters starts the process with a warning (never quoting the key). (5) A region key that begins with `$` is refused: the region expands no `$NAME` in its
configuration, so it would have been sent as that text. (6) The XML-RPC call (`XmlRpcWire.Send`) never follows a redirect, so the key in its `Authorization` header cannot be carried to another host. (7) The grid
server compared a region's registration keys with `==` (constant time) and **wrote the received and the expected keys into its log** when a region failed to register; the line names the region and no key.
A start-up gate that exits on a failed key check cannot be driven from a test, so a source guard (`GridKeyStartupGateGuardTests`) holds each process's start-up to that call.

## What the grid key can still do, and what a region checks itself

The key is mandatory and checked before any body is read, but a holder of the real key could still log in as any avatar, rez any object, delete any object and point a region at an address of
its choosing. The receiving region therefore checks **what it can know for itself** instead of believing a message, so that the key is no licence for those things. **It does not replace the key**:
a region still cannot tell that a message came from the neighbour it names (a signature, ADR 0046, would tell it; that design is shelved, see the trust model above and the note after the questions below); what the checks limit is how much a message is believed once it is accepted.

**The checks, by item.**

1. **An avatar that arrives over the wire must hold the session the user server minted.** `expect_user` and `POST /agent/` ask the user server (`check_auth_session`, carrying the grid key, a 3 s bound) before anything is registered; a confirmed answer is kept for **10 s** keyed by
   avatar and session (`ArrivalSessionCheck`; at most 1024 kept), a refusal is never kept, and an avatar the user server does not confirm, or cannot be asked about, is refused with one fixed text for the viewer
   ("This region could not verify your session. Please log in again.": no name, id or cause; the log has the cause). **A child agent is checked the same way** (it carries the avatar's session; a teleport and a
   neighbour's child agent arrive through the same `POST /agent/`). **An arrival from another region of the same process is not asked about again** (the process is the trust boundary). The user server's
   `check_auth_session` now needs the grid key in the `Authorization` header (checked before its body is read) and is no longer reachable as a method named in a POST to `/`; no sender other than a region's
   session check exists, and the old release line never called it. A session is committed by the login before `expect_user` is sent, so the check sees it. *Cost, measured: see [crossings.md](crossings.md#what-the-region-checks-on-arrival).*
2. **A child agent update's group powers, god level and attachments are not taken on the sender's word.** The group table in an update (`Groups`) is never applied, and neither is the group table in a circuit: the
   region's client has the table its own groups service gave it; the update's **active group** is taken only when the avatar is a member of it there (one re-read of the membership when it is not, for an avatar
   who joined a moment ago), **with the powers the groups service gave**. The update's
   **god level** is kept only for an account the permissions module calls a god, and **at most the level the user server has for the account** (an account it cannot produce gets 0). The **attachments** an update
   carries are built with their part count bounded first (below), their compiled scripts dropped, and each must be an attachment **owned, in every part, by the arriving avatar**; at most 255 are considered.
   **The remote presences** in an update (the regions the avatar already has a child agent in) keep **the grid's** host and ports for each, and one the grid does not know is dropped; and **the release call**
   (the one that tells the departing region the viewer has arrived, and so carries the grid key) goes to the address **this region resolves** for the departing region, never the callback address the departing
   region wrote in its message (a forged address was a way to make a region send its key to any host). There is no `GET /agent/<id>/<handle>/`: it would return a root agent's full data and the caps path of each
   region it was in (a bearer secret) and turned the root agent into a child, and nothing in this repository called it.
3. **`DELETE /object2/<id>/<handle>/` acts only on an object that came in through a create with that nonce.** The receiving region records each create (`PendingCrossingStore`: the region, the nonce, the object id) and
   a delete is honoured for that object and nonce only, once; a delete that names an object the region already had is refused (`403`) and records nothing; a delete for a create that has not arrived records a
   cancel for exactly that object and nonce, and the late create is then refused (`204`), as the sender intends. The store holds **256** records at most (the oldest goes first), **60 s** each, and nothing is added
   for a call that failed its checks (a region of this process, a non-zero nonce and object id). A create whose body is another object than the one in its path is refused.
4. **A neighbour message (heartbeat, up, down) is believed for its region handle only.** The region the message names must be one **the grid server has registered** near this one (one grid query for the draw-distance
   neighbourhood, serialised, answered for every message that arrived before it began; a neighbour that registers and announces itself moments after another lookup is still found), and what the region keeps and
   later POSTs its grid key to is **the grid's record** of it, never the host and ports in the message. A heartbeat from a neighbour already known needs no query; an up message always re-reads the grid (a
   restarted neighbour may have moved); a down message is believed only for a neighbour the region knows (for any other handle there is nothing to forget and it is answered `200`); **a message from a key holder about another region also drops what the region's lookup cache holds for that handle** (the address a call to it would use), so that a region that moved to another process or port is called at its new address from its announcement on, not when the cache's 15 minutes end: a down message drops it for any handle; an up message drops it only after the grid confirmed the region and the message was not a quick repeat of one just handled (a forged up for a handle the grid does not know drops nothing, and costs no question to the grid server); a heartbeat drops it only when the cached address is not the one the neighbour is known at (a steady-state heartbeat leaves the cache alone). A drop costs the next call one question to the grid server, and a heartbeat comes every five minutes. The loss of both the down and the up message leaves the old address until the next heartbeat that finds it different, or the 15 minutes; **a message about the region itself (up, heartbeat or down), and an up
   message or heartbeat about a handle the grid does not know or when the grid cannot be asked, is `403`**. Otherwise a forged message could make the region POST its grid key to an address the caller chose.
5. **A remote object is bounded, stripped and owner-checked.** `/object2/` counts the parts in a pass over the serialised form that **builds nothing** (it reads each field's tag and skips its bytes, and stops as soon as the count passes the bound) and refuses more than **256** (`400`) before the body is deserialised; an attachment the same. What this bounds: the number of parts, and so the memory a body of many small entries could make the region allocate (measured: 300,000 empty child entries, a 600 KB body, allocated 165 MB when the count came after the deserialise, which is some 9 GB for a 32 MiB body, and allocates almost nothing). What it does not bound: the size of each part, which is the body's own limit (32 MiB for `/object2/`, the child agent update's for an attachment).
   **The compiled scripts it carries are dropped**: Phlox has no bytecode verifier (nothing checks that a bytecode is the compilation of its asset, or safe to run), so the receiving region loads each script from its
   asset and compiles it itself, and the senders do not attach bytecode. **The owner must be an account the user service knows, or the group the object is deeded to**, with strict access control on or off
   (`AuthorizeUserObject` does not return early when `[Startup] StrictAccessControl` is off, which is the operator's choice for region and parcel rules and not a reason to take an unknown owner); an object with no
   owner is refused. **`/object/` (an XML object, and "rez this inventory item as an attachment") does not exist**: no sender in this repository uses it, and with the key it would rez any owner, permissions and scripts.

**What stays trusted, honestly.**

- **The key is still a bearer secret** that works for every request, in clear text on plain HTTP, and a holder can still send anything the receiving region cannot check for itself. In particular: **who a message
  is from** (a holder of the key can announce itself as any registered neighbour, make a registered neighbour look down for up to a heartbeat (5 minutes) with a down message, and send an update for any avatar
  who has a child agent here); the **owner, creator and permissions** of an object that crosses are the sender's claim (the region checks that the owner exists, not that the object had those permissions when it
  left; a check against the sender needs a confirmation from the sender, which only an authenticated channel (ADR 0046) would give, and that design is shelved: a region on the grid is trusted); a script's **state** (its variables and position: data for the compiled script, bounded by the VM's
  own limits) crosses as the sender wrote it; the **appearance** of an update (what the viewer draws) and the avatar's **position, velocity and control flags** are the sender's. `DELETE /agent/<id>/<handle>/` closes
  child agents only (a holder of the key cannot kick a root agent: see the loose ends below).
- **That an attachment is one the avatar is wearing is the sender's claim.** The region checks that the item an attachment names is an object in the avatar's own inventory and is not worn already (below), but
  not that the avatar had put that item on: a holder of the key can name any object item of the avatar's (it must be owned in every part by the avatar). Saving that attachment (when the avatar detaches it or logs
  out) writes the object into that item. See the questions below.
- **A script's saved state is checked against the script it runs on, not trusted** (below), but the script is whichever asset the object's inventory item names (the sender's claim, as for the object's owner and permissions).
- **The session check trusts the user server and its key**, and a confirmed session is believed for 10 s: an avatar who logs out and in again within that window is still accepted on the old session in the same
  region (the old session's holder is the same account).
- **Local arrivals (regions of one process) are not checked**, and **the check of a session is not a check of the sender**: the holder of a leaked session id and the key can still arrive as that avatar.

**Questions for the owner** (each with a recommendation; the code takes the safe side).

- *Attachments, "worn".* The inventory check that was asked about here is made (the item is the avatar's own, an object, not worn already: below). Checking that the avatar *wears* the item needs the avatar's stored
  appearance, and a teleport saves the appearance before the attachments have all been written to it (the code says so where it saves it again after the crossing), so the check would drop legitimate attachments.
  **Recommendation: leave it, as a region on the grid is trusted** (the signed message of ADR 0046 is shelved); the remaining forgery is bounded to an object item the avatar owns being overwritten with an object the avatar owns.
- *Permissions of a crossing object.* Making an object carry only the owner and permissions it left with needs the sender's confirmation (a callback or a signed body). **Recommendation: leave it, as a region on the grid is trusted** (the signature of ADR 0046 is shelved, and would cover it if regions were run by other operators): the owner must exist and everything else is the sender's claim.
- *Compiled scripts on the wire.* They are dropped, so a script is compiled on the receiving region the first time it runs there (the compiled cache is shared by asset id afterwards). If that proves too slow for a
  vehicle that crosses into a region it has never been in, **the recommendation is to accept bytecode again only if the trust model changes and the signature of ADR 0046 (shelved) says it came from a region of the grid**, not to add a verifier; on a grid whose regions are all the owner's, the cost is the compile time and nothing more.
- *The `/object/` route.* Removed. If an older release in your grid still sends to it (none of this repository's senders does), restore it only behind the same checks as `/object2/`.

The signed requests that answer "who a message is from" are designed in [ADR 0046](adr/0046-requests-between-regions-are-signed.md) (Proposed and **shelved**: a grid runs only its own regions and accepts no third-party regions, so the grid key is enough; the design is the one to start from if the trust model changes): a secret per region from the grid server, a key per pair of regions, a time and a nonce on every request, and a release in which both the signature and the grid key are accepted.

### Further bounds on the arrival checks

Each bound below is confirmed by a test (red first where a test could fail without the bound, else by a mutant: the commit says which).

1. **`/object2/` accepted an attachment** (an object whose root part is attached), wore it for its owner when the owner was in the region, and wrote it into that avatar's stored appearance; the item an attachment named
   was never checked, and saving or dropping that attachment writes to, or deletes, that inventory item. **Rule:** an attachment on `/object2/` is `400` before it is built into the scene or recorded for a later
   delete, and `Scene.IncomingCreateObject` refuses one too (the in-process path). In a child agent update each attachment's item must be **in the avatar's own inventory, an object (not a link or a notecard), and not
   already worn** (nor named twice in the update), or **that attachment is dropped and the avatar is not**; a temporary attachment (a script's `llAttachToAvatarTemp`) has no item and is not looked up; an inventory
   that cannot be read is a no. Halcyon keeps no inventory in memory (ADR inventory/0002 point 8), so this is one indexed read of the inventory store per attachment, on the `attachments` phase of the arrival
   ([crossings.md](crossings.md#what-else-an-arrival-costs-not-measured-on-a-grid)). The seam `Scene.IncomingAttachmentValidator`, which nothing set, is gone (an abstraction needs two implementations).
2. **The part count did not bound memory.** The count was taken after the deserialiser had built a snapshot for every repeated child entry, so a body of empty entries (two bytes each) allocated about 550 bytes an entry
   (measured: 300,000 entries, 165 MB; a 32 MiB body is some 9 GB). **Rule:** the count is taken on the wire format before anything is built (stated in item 5 above).
3. **The remote presences of an update were an unbounded amplifier.** Each region of the list that was not a known neighbour was one synchronous question to the grid server (3 s when it does not answer) on the handler's
   thread, and an error reply left a negative entry in the lookup cache for 15 minutes that was never pruned. **Rule:** the list is deduplicated, cut to **32** regions (a 512 m draw distance is 24 around), and one update
   may ask the grid server about at most **12** regions it does not already know, in at most **5 s**; the lookup cache holds **512** answers at most (expired ones go first, then the oldest), a found region 15 minutes and a
   real "no such region" answer **60 s** (a found region's answer ends sooner when the region says it is up, alive or down, and when a call to its address is refused at the connection, the cache still holds the address that was refused and the grid gave it more than 5 s ago: the region
   then asks the grid server again (also when nothing was dropped, because a call that was refused at the same moment may already have moved the cache), and the refusal only helps when the old process is gone: in the usual move (`DELETE /v1/running-regions/{id}`) the old process keeps serving its other regions on the same port, so a call there is answered, not refused, and the down and up messages and the five-minute heartbeat do the work), and repeats a call that is safe to repeat once at a different address if the grid gives one; a crossing is never repeated); a grid server that could not be asked is never remembered (a test pins it). *Not done as asked:* preferring the registered-regions snapshot, which covers 512 m of
   this region, where an avatar's presences reach farther, and costs a query to the grid server per update where the lookup cache is free.
4. **The release call depended on the grid at the moment of release.** With the grid server unreachable and the departing region not a known neighbour it was never sent and the departing region rolled the crossing
   back after 10 s with the viewer already here. **Rule:** the departing region is resolved when the avatar arrives (free for a known neighbour, in the background otherwise), the release goes to that record, and if
   nothing could be resolved it is tried again every 2.5 s for 7 s; a region that never resolves is never called.
5. **The session check had no concurrency limit** (every question holds a thread for up to 3 s when the user server is slow). **Rule:** at most **16** run at once and the rest are refused at once. The user server's `check_auth_session` limits its flush of the avatar's cached profile per avatar, so that questions naming a real avatar id with invented sessions are not a profile reload
   each (see the loose ends below).
6. **A failed grid query was repeated by every waiter** (eight waiters: eight queries, each held under the lock for the full timeout), **an up message about a registered neighbour was a grid query and an up event each
   time** (21 messages: 21 queries), and **the region's own handle was tested after the grid was asked**. **Rule:** a failed query answers its waiters and the lookups of the next 2 s "no such region"; an up message about
   a neighbour that announced itself within 5 s is answered as a heartbeat; the own-handle test comes first and a message about the region itself is `403` for up, heartbeat **and down**.
7. **A child agent update naming an active group the avatar is not in re-read the groups database every time, and a failed read failed the whole update.** **Rule:** at most one re-read per avatar per 10 s, and a failure
   keeps the table the client has and does not fail the update. The re-read reads before it clears and readers take the same lock, so a failed read leaves the old table and no
   reader sees an empty one.
8. **An unknown owner was looked up (up to three tries) every time one of their objects arrived.** **Now** an owner the user service says is not an account (the user server's answer `unknown_user`, or no row in a database the region reads itself) is remembered 60 s (1,024 at most); a
   lookup that fails, times out, is answered with an error or could not be made, or an owner who is found, is never remembered. **The outage case:** with the user server down and the owner not in the region's profile
   cache, a crossing of that owner's object is refused (the object goes back, "The object's owner could not be checked just now.") for as long as the lookup fails, and the next crossing after the user server is back is
   checked again at once. Until 10.1.0 a lookup that failed was taken for "not found" and remembered, so the refusal outlasted the outage by up to 60 s ([row 284](compatibility.md)). **Objects of a bot's owner (a profile that exists only in the region the bot lives in) and of an owner loaded from an archive who is not an account of this
   grid cannot cross** (the rule of item 5 above, which the review only made explicit).
9. **A flood of creates or cancels with invented nonces could push an honest crossing's record out of the 256**, so its later cancel was refused and the object duplicated at the destination. **Now** a full store drops
   recorded cancels first (a cancel record never drops a rezzed one) and, for a new create only, the oldest rezzed create; **a create being handled is never dropped**, and when nothing can be dropped the new record is
   refused (a create gets `503`, a cancel `403`: a bounded failure of that request, not of a crossing under way). What remains: a flood of *successful* creates of real objects (an owner the grid knows) can age out the
   rezzed records of honest crossings once every recorded cancel is gone.
10. **A script's saved state was trusted.** The state that crosses with an object was loaded as written: an instruction pointer past the code, a script state the script does not have, a call frame that names no
    function of the script, a queued event with the wrong number of arguments, or a lying memory count. Outside a tick the execution scheduler catches only `VMException`, and the master scheduler **disables the
    script engine of the whole region on any other exception**, so such a state could stop every script in a region (found by reading the scheduler; `FindEvent` with a state number the script does not have throws
    an `IndexOutOfRangeException`, pinned by a test; the scheduler has no test harness of its own); a negative memory count lets a script allocate far past its 128 KiB limit (pinned: `MemoryInfo` takes any count it
    is given); and a call frame allocated an array of the size its function names (a number from the wire) before the locals it carried replaced it (measured: three frames of 5,000,000 locals, 120 MB).
    **Rule:** `RuntimeStateValidator` checks a loaded state against the compiled script before it is used: the instruction pointer and every return address inside the code, the script state and a queued event's
    transition among the script's states, the globals the number the script has, every call frame naming a function of the script (a constant of its pool or one of its events) with its own number of locals, the top
    frame being the top of the call stack, every queued event having as many arguments as its handler takes (in any state that has one), the sizes of the stacks, queue and listens, the run state being one, and the
    memory count being at least what the state holds (recounted from the script, its globals, operands and frames) and at most the script's limit; a state that holds more than a script may is refused. **A state that
    fails is not used: the script starts as a new one**, as for a state that could not be read. Every state the VM writes passes with its memory count unchanged (tested on a finished script, one in the middle of four
    calls and one with queued events). What this does not check: the *types* of values (a wrong type throws inside a tick, where the scheduler stops that one script), and that the state is the one the script would
    have reached (it is the script's own data; the script is whichever asset the object's item names, which is the sender's claim).

## Loose ends of the grid key

Smaller items, each confirmed by a test (red first, except where the entry says it is a mutant or the build).

1. **A request that carries the grid key never follows a redirect.** `HttpWebRequest` follows up to 50 redirects by default; the ten requests of `RegionClient`, the region's heartbeat and neighbour messages
   (`SurroundingRegionManager`) and its wait for a presence (`AvatarRemotePresences`) used it, so a peer or a proxy that answered `302` made the sender call the address named. **What was measured:** on this runtime
   .NET drops the `Authorization` header when the redirect leaves the host and port and keeps it for a redirect to another path of the same host, so the key itself did not reach a second host in the test; the
   *call* did (the second listener was asked), with the other headers (the crossing nonce) and, for the same host, the key. All of them are now made by `GridKeyRequest.Create` (framework), which sets the header
   and never follows a redirect; the XML-RPC call and the bridge's clients already did. `InterregionSendersGuardTests` reads the source and **fails a file that builds a request that can carry the key or a token and does
   not turn redirects off** (the rule itself is tested against offending and sound snippets, and was shown red by a mutant that put the three old files back).
2. **The grid server's old REST registration route decided the key the wrong way round.** `POST /sims/<uuid>` and `POST /regions/<uuid>` are registered on the grid server with no key on the request and nothing in
   this repository sends to them. `GridDBService.CheckReservations` stored a region with no reservation when the supplied key was **not** the grid's, never looked at the supplied key for a reserved point, and answered
   `OK` when the data layer threw; and `GET /sims/<uuid>` answered with the region's stored send key, which is the grid's own `sim_*` key (the one a region registers with through `simulator_login`).
   **Every earlier release has the flaw**; it needed only the grid server's HTTP port. **The routes do not exist**: `GridRestModule`, `GridDBService.CheckReservations` and the reservation lookup are deleted, and the routes answer `404`.
3. **The XML-RPC method `check` does not exist.** A region would answer it, with the grid key, with the handles and ids of every region of its process; no sender exists in `src/`, `tools/`, `tests/`,
   `deploy/` or the docs, and there is no handler, registration or guard-table entry.
4. **`DELETE /agent/<id>/<handle>/` closed any agent, so a holder of the key could kick any avatar.** It is how a region tells a neighbour to drop the child agent it holds for an avatar (`TerminateAllNeighbors` when
   the avatar logs out, and the close when the neighbour leaves the avatar's view). **Rule:** the receiving region closes a *child* agent and answers `403` with the fixed text `false` and changes nothing for a root
   agent (`Scene.IncomingCloseAgentFromRemote`; regions of one process still call `IncomingCloseAgent`, which the process trusts). **A root agent "in transit" is not closed either; no flow needs it**, because a teleport or a
   crossing ends with the *release* call (`DELETE /agent/<id>/<handle>/release/`), a separate action that acts only on an avatar in the region's transit record and closes nothing, and that is unchanged. What still
   holds: a holder of the key can **release** an avatar in transit early (it ends the transit as a destination would), and send a close for a child agent. The kick named in "What stays trusted" above is closed.
5. **No dead code for the removed `/object/` endpoint:** `SendCreateObject(handle, userID, itemID)` and `Scene.IncomingCreateObject(userID, itemID)`, the rez-this-item-as-an-attachment path of the removed `/object/` endpoint (unreachable: not
   implemented over REST, never called), do not exist (verified by the build).
6. **The user server's `check_auth_session` flushed the avatar's cached profile on every mismatch.** A caller with the key naming a real avatar id with invented sessions made a profile reload each (check, flush,
   check again). The flush is taken **once per avatar per 3 s** (`SessionFlushLimiter`: at most 4096 avatars; a full table with no expired entry refuses the flush rather than grow); inside the window a mismatch
   is refused on the first check, with the same answer. Not measured: the flush matters only for a session minted by another copy, which
   [scaling.md](scaling.md) found was the agent cache's fault (the agent cache is off), so a loss from the window is not expected.

## Chat relayed between regions

A region sends the chat of a speaker near a border to the region next door, and takes the chat a neighbour sends it ([crossings.md](crossings.md#chat-across-a-border)). The sender is a region of this grid and
the channel is the existing grid-key channel (ADR 0045 point 8: the trust model is that a region on the grid is trusted and the key says "one of ours"; ADR 0046 stays shelved, so a request is not signed). No new kind of
secret is added. The reason for the limits below is a region that is **wrong** (a bug, a runaway script that shouts in a loop beside a border) and anything else that can reach a region's port, not a hostile region.

**The endpoint.** `POST /chat/` on a region's HTTP port, JSON, one line of chat. **It is there only when `[Chat] relay_across_borders` is `true` (the default)**: switched off, the path answers `404`, which a sender
of this version takes as "no relay there" and leaves that neighbour alone for 60 s (ADR 0047), and a region of the previous minor, which has no such path, answers it the same way. What it accepts, **in this order**:

1. **The grid key, from the headers, before the body is read** (`HttpHandlerGuard`, as every interregion handler): a missing or wrong key is `401` and the body is never read.
2. **A body of at most 16 KiB** (`InterregionBounds.ChatBytes`), refused unread as `413`. A JSON string writes a control character as six bytes, so a text of 4,096 of them would be about 25 KB: **the sender cuts a line's text until its body fits** (from the end, on a character boundary), so a line heard in its own region is not refused next door. The longest an object can say, 1,023 control characters, is about 6.3 KB, within half the bound (`ChatRelayRulesTests` measures it, `ChatRelayBodyFitTests` the cut).
3. **The key again, in the handler** (tests and anything else call the handler directly), the verb (`POST` only: `405`) and the length of the body it was given.
4. **The body is read as JSON** (depth 4; a member of the wrong type, a missing member, a number that is not finite or a nesting too deep is `400`; a member a later minor adds is ignored) and every field held to its bound: the type
   is a whisper, say, shout or the obsolete say (3), never typing, debug, region, owner, direct or broadcast; the channel is not the debug channel; the source is an avatar or an object; **the text is 1 to 4,096 UTF-8 bytes** (a
   script says at most 1,023 UTF-16 units; a count of characters would let a 3-byte character make a text three times the bound), **the name 256 bytes**, the three ids parse, and the position (grid metres) is a finite number in the grid's span.
   **The message carries no range**: the receiving region measures from the position with its **own** `say_distance`, `whisper_distance` and `shout_distance` (and its listens' own), so a sender cannot reach further than the receiver's
   settings allow, whatever it claims. The obsolete say (3) is a say everywhere (the module makes it one before anything sees it), so no sender can use it for an unlimited range.
5. **The message is for a region of this process** (`421` when the target handle is not one of them) and **its sender is a neighbour of that region** by handle: one of the eight around it, never the region itself (`403`).
6. **The sender is a registered region, by handle** (`403` otherwise): a neighbour this region already knows (itself taken from the grid server's record, as for a heartbeat), or else what the grid server's record says
   through `RegisteredRegions`, the grid's own host and ports and never an address from the message. A region that is not yet known costs the grid one query, and **at most 5 such lookups a second** are made (`429` beyond): a
   flood of invented handles costs no more than that. **A known bound, left as it is:** such a lookup is made on the HTTP thread that took the request and waits for the grid server (its own time-out is 5 s), so a grid server that is
   slow holds up to five handler threads at a time for the chat endpoint (behind the key, for adjacent handles only, and never for a neighbour already known).
7. **A rate**: at most **200 messages a second from one neighbour** (and 200 at once), and **400 a second from all neighbours together** (`429` beyond; counted, delivered to nobody). Eight neighbours cannot make a region's viewers more than 400 lines a second.
8. **The claimed position is inside the sender's own square** (8 m of slack for an object just over the line): a neighbour cannot speak from inside this region, and what it can reach is what a speaker at its own border could.

Then the message is delivered **as if it had been spoken at that position** (converted into this region's frame): to the root agents in range (channel 0 only), through `TrySendChatMessage`'s distance rule, and to the region's
listens through `WorldCommModule`, with every listen filter (channel, name, id, text) applying as for chat spoken here. **It is never relayed onward**: a delivered message goes to no other region.

**The sender** keeps one ordered queue of 256 messages for each neighbour in another process and sends them one request at a time. **Each speaker has a bucket**: an object (by its key) 20 lines at once and 10 a second, an
avatar 40 at once and 20 a second (counted once whatever the number of neighbours it reaches; at most 1,024 speakers are tracked, a new one is dropped while all of them are busy), so that one script that shouts in a loop, on any
channel, cannot fill the lane every channel shares. When the queue is full the **oldest object line** is dropped and counted, and an avatar's line only when the queue holds nothing else. A neighbour that answers `404` is not asked
again for 60 s, one that does not answer for 5 s; a message for either is dropped and counted. A message is sent only to a neighbour the region knows is up. A neighbour in **the same process** is not sent anything over the network.

**What a holder of the grid key can still do.** Speak, from a position within 8 m of its own square, under any name and id, to this region's avatars within *this* region's distances, up to 400 lines a second; and make
the region do one grid query for each of five invented handles a second. It cannot reach beyond what its border allows, address another region than this one, be heard in a region it is not next to, move or change anything
but a line of chat, or make the region allocate more than a body of 16 KiB and a message in flight. It can still name any avatar as the speaker: a region is trusted to say who is speaking, as it is for a crossing's
`/agent/` call.

**Nothing of a message is logged**: no text, no name, no id (AGENTS.md rule 14). A refusal is a status and a fixed word; the metrics count, by region, the lines relayed out, relayed in and dropped
([metrics.md](metrics.md)); the debug log says, **once for each 60-second silence of each region and neighbour** (not once for all time), that a neighbour has no relay and for how long it is left alone, with handles and numbers; and each region says **once at start** at information level, when no `[Network] grid_send_key` is set, that chat is not sent to or taken from other processes.

**A land holder can close a parcel to it.** A line that is in range of the border is relayed to the avatars and the scripts' listens on the far side, which is Second Life's default, unless the speaker's parcel has "Avatars on other parcels can see and chat with avatars on this parcel" off: then the region relays nothing an avatar there says, and delivers no relayed avatar line to an avatar there ([crossings.md](crossings.md#what-the-land-holder-decides)). What an object says is not affected. A line relayed to a region is delivered to the listens of the open zone and to the speaker's own objects only, not to the listens on a closed parcel there (ADR 0049 point 9). An operator who does not want any of it sets `[Chat] relay_across_borders = false`.

## The privacy zone between regions (ADR 0049 point 6)

A root region tells its neighbours which privacy zone its avatar is in, in one optional map of the child agent update it already sends them (`parcel_privacy`, in `AgentPosition`: the closed parcel's id when the avatar is in a closed zone, the parcel the avatar is on, the two avatar sound options and the parcel's group). The update arrives on the grid-key channel, inside a body that is already bounded, and the map adds three ids and two one-character options: nothing is added to the route, its checks or its limits.

**What a wrong report can do.** Regions are trusted (ADR 0045 point 8), and a region that reports a wrong zone can only make **a viewer see less of its neighbour**: the zone a child agent holds is used to hide the neighbour's avatars from that viewer, never to show one, and the region that holds an avatar decides alone whether it is sent, by its own zone. **The same holds for the sound options in the report** (ADR 0049 point 7): they are the listener's parcel for a child agent, and the sound rule asks them only to refuse a sound, so a wrong report can only make that viewer hear less of the neighbour's avatars; a speaker's own parcel and its group membership are the receiving region's own, never what a message says. The report cannot make an avatar of the neighbour visible to a viewer it was hidden from by the neighbour's own parcels, and a closed parcel's avatars are never sent out because of what a neighbour says. **A viewer cannot choose its zone**: it is made by the region from where the avatar stands. A report about an avatar that is a root of the receiving region **never changes that root's zone**, which is its own position's: it is dropped, or, when the avatar is on its way out to the region that sent it, kept for the child agent it becomes there. A report for a presence the region does not hold is dropped with the update, as before.

**What is read.** The map is read by key and every value is checked for its form: an id that is not a UUID, a sound option that is not text, a number or a boolean, or a `parcel_privacy` that is not a map is ignored (the viewer reads as open with every sound allowed), and never fails the parse of the update; a key of any other name is skipped, which is also how a region of 10.0.x reads an update that has the map. No value read here is written to the database or logged, and none is sent to a viewer; the zone changes only what the receiving region shows.

## The access copy between regions (ADR 0050 point 4)

A region tells each of its eight neighbours what its entry rules say along their shared edge, so that a neighbour can answer "may this avatar stand there" without asking ([crossings.md](crossings.md#the-copy-moves-adr-0050-point-4)). The channel is the grid-key channel between regions (ADR 0045 point 8: a request is not signed, regions are trusted, one operator runs them all). What the copy holds is sensitive in one way: the ids of the avatars on a parcel's ban and pass lists, on the estate's lists and on the region's blacklist.

**The route.** `PUT /region2/access` (a push, protobuf `AccessCopyMessage`) and `GET /region2/access/<holder handle>/<started>/<sequence>` (the holder's version check), on a region's HTTP port, registered with the neighbour routes and removed with them when the region closes. What each call is checked for, **in this order**:

1. **The grid key, from the headers, before the body is read** (`401`, the body never read; the handlers are binary stream handlers and compare the key themselves, as the `/agent2/` ones do).
2. **A body of at most 1 MiB** (`InterregionBounds.AccessCopyBytes`, the largest snapshot the grid allows is 810,279 bytes: 64 parcels of 300 timed pass entries and 300 bans each), refused unread as `413`. The `GET` carries no body and is held to the control bound.
3. **The body is a snapshot a sound sender writes** (`400`, a fixed word, nothing of the body logged): a direction that is one of the eight, a band that is the band of that direction at a depth of 1 to 64 cells, a parcel index of every cell that is a parcel of the message or none, a ground that is a number, every list a whole number of 16-byte ids, one expiry time to each entry. The path of a check is three numbers and nothing else (`400`).
4. **The sender is one of the eight neighbours of this region, by handle, and the snapshot is of the band that faces this region** (`403`): never this region itself, never one two regions away, never a band for another side.
5. **The sender is a region the grid has registered** (`403`): a neighbour this region already knows, otherwise the grid's record through `RegisteredRegions` (the grid's own host and ports, never an address from the message; the same lookups and the same budget on them as the chat endpoint, `429` when over it).
6. **No more than a burst of 8 calls and 4 a second from one sender** (`429`, a token bucket on a clock a test drives).

Every answer is a status and one fixed word (`OK`, `Older`, `Untrusted`, `Too large`, `Invalid`, `Unknown region`, `Not from there`, `Slow down`, `Error`); a `GET` that says "the same" is `204` and has no body. **An id from a list is never logged and never in an error**: the log lines of the service carry region handles, statuses, counts and the exception's type, and a test (`NothingIsStoredAndNoIdOfAListIsLogged`) fails when a line carries an id the lists held.

**Held in memory, never stored.** The copy of a neighbour is in a table of the region's memory, with the moment it was last confirmed. It is **not** written to the region database, to the shared store or to a file, and is not logged; a region that restarts is sent it again as its neighbours' up messages arrive, and a copy not confirmed for 30 seconds is dropped (the holder asks every 10). A test counts the calls to the region store of both regions while a snapshot is pushed, checked, expired and dropped, and there are none.

**What a wrong or hostile holder of the grid key can do.** Send a region a snapshot of a neighbour's land that is not the neighbour's: the copy of that neighbour is then wrong. The copy is **advisory**, and it decides two things: whether a standing rider rides along with a vehicle, and whether a rider may stay in the strip up to 4 m outside the region that holds it while its ride is on the move towards the line. It never decides whether an avatar enters: the region entered stays the gate with its own lists, so a false "allowed" is refused at the gate when the rider arrives, and a false "refused" only keeps a rider from riding along. **For the strip itself the copy is the only check, within a bound in time:** a rider is kept outside the line by its ride for at most 5 seconds, and for 1 second once the ride has stopped (`RideAlong.OutsideLimit` and `StoppedFor`, ADR 0050, the note of 2026-12-11); after that it is let go and meets the gate as any avatar does. So a stale or false "allowed" in a copy keeps a rider in the strip for at most that long, and what only the gate or the region that holds the ground applies (its agent limit, the parcel's eject, freeze and sensors) is missed for at most that long. A ban, an access list, a group list and the height rule stay enforced during it, through the copy and its 30 seconds of life. A sender can hold at most eight copies of up to 1 MiB in a region (one per neighbour), and cannot make the region read more than 1 MiB for a message or take more than 8 calls at once from it. A snapshot from the region itself, from a region that is not a registered neighbour, or for a side that does not face the receiver is refused, so a neighbour cannot plant a copy for another region's edge.

**A neighbour of the previous minor** has no such route and answers `404`; the region sends it nothing more and holds no copy of it until it comes up again, so a 10.0.x region is sent one push, which it answers `404` for the lack of a handler and does nothing with (the body is at most 1 MiB), and nothing after it.

## The rider query (ADR 0048 point 4)

A region that passed a held rider on keeps a pointer to the region it went to, and a viewer that arrives at it late is sent on to the region that holds the avatar. To find that region it asks, and regions ask each other, on the existing grid-key channel (no request is signed). The reason for the limits below is a region that is wrong, or anything else that can reach a region's port.

**The route.** `GET /agent2/<agent id>/<region handle>/rider/<session id>`, with the header `X-Halcyon-Rider-Hops`. What it checks, **in this order**: the grid key from the headers before anything else (`401`, nothing read or said of the rider; the same comparison as the controls route); the target is a region of this process (`421`, first, as on the other `/agent2/` routes, which look the region up before they read a body); the body bound (`413`, refused unread); the session is a UUID that is not zero and the hop count a number from 0 to 1000 (`400`). The answer is one of four lines (`held`, `passed <handle> <path>`, `none`, `unknown`) and says no more of the avatar than where it is: no position, no name.

**What it asks on.** Only the region its own pointer names, by the grid's record of that handle (`ResolveRegisteredRegion`, never an address from a message), at most 8 regions deep (the count is the sender's word, and a region that is told 8 does not ask on) and for at most 2 seconds in all, whatever a region on the way does: a region that does not answer is `unknown`, which is never read as `none`. What a region reads of an answer is checked (a handle is a number, a path is 1 to 128 letters, digits, underscore and hyphen), and a viewer is sent only to an address the grid records for the handle, with a path from a grid-key answer, so a wrong region can at worst send a viewer to a region of this grid that holds nothing for it (which answers `none`; no root is made there). At most 64 pointers are kept in a region, each lapsing at the time left of the 30 seconds plus 10, so a flood of rides cannot grow it. The relay of the forwarded controls is bounded the same way (8 regions, the controls route's checks at each, the rate of 40 a second for an avatar) and ends at the first answer that is not a taken message.

**Which region the holder asks at the 30 seconds.** The first region left, named by the optional field `FirstRegion` of the held rider entry (`HeldRiderMessage` field 8, a handle, [compatibility.md](compatibility.md) row 189). The field is the sender's word, as the rest of the entry is: it is read as a number, resolved through the grid's record (a handle the grid does not know is no answer, and never an address from a message), and a handle that is the holder's own region is not asked. What a wrong sender gains by it is nothing it did not have: it can already name the holder's session and, by holding the avatar, end it at its own 30 seconds; a region it names answers with the four lines above and only `none`, or a `passed` that names the holder, makes the end certain, and the user server still ends only the session the holder names (one conditional statement). A resident who is live in the first region is protected because that region answers `held`.

## The held session methods (ADR 0048 points 5 and 6)

A region tells the user server which sessions it holds something of (`agent_held`) and that a held session ended (`agent_session_ended`), so that a new login, or the end, can tell every region that holds something of the session. They are two XML-RPC methods of the user server on the existing grid-key channel (no request is signed), and the reason for the limits below is a region that is wrong, or anything else that can reach the user server's port: what a caller can do with them is end a session, so they are as guarded as the other calls that can.

**What each checks, in this order.** `POST /xmlrpc/agent_held` and `POST /xmlrpc/agent_session_ended`, and nowhere else (not as a method named in a body posted to `/`, which the grid-key check cannot see before it reads the body): **the grid key from the headers before the body is read** (`401`, the same comparison as `check_auth_session`; nothing is read or said of the agent); **a body of at most 16 KiB** (`HeldAgentRules.RequestBytes`, refused unread as `413`; a call is a few hundred bytes); the members (`agent_id`, `session_id` UUIDs that are not zero, `region_handle` a number; a fault otherwise, with no value quoted); and **the session is the agent's current one**, read from the database (`stale` otherwise, and nothing is listed or done: a caller that names a session that is not current, an agent whose account is marked offline (for `agent_held`), or an agent that does not exist, changes nothing and learns only that it is not current). **A row that could not be read is a fault, never `stale`** (a region acts on `stale` by ending a live hold and kicking its circuit, which a viewer takes from any region, so a database error must not read as a newer login): the caller learns nothing about the session. `agent_session_ended` marks the agent offline by one statement that names the session (`WHERE UUID = ? AND sessionID = ?`) and does the rest only when a row matched. A message is cut to 256 characters, and goes to a region as the `message` of a `logoff_user`, which a region shows the viewer in a kick; it is never logged.

**What a holder of the grid key can do with them.** List a region for an agent whose current session id it knows (the session ids are known to the regions the agent is in), for at most 60 seconds an entry and 64 entries an agent, which costs the user server a `logoff_user` call to each at the next login: bounded work for the login, done in the background and with at most 8 calls at once. End the current session of an agent whose session id it knows: the agent is marked offline and every listed region is told, which is what that region could already do by sending the user server `logout_of_simulator` (which has no session check at all). A holder of the grid key is trusted with the grid; it cannot end a session whose id it does not know, and cannot list a region for one. The drop that follows carries the session's secure session id, which a region matches, so a drop that comes late ends that session and no newer one.

**In the shared store.** The list is `halcyon:held:<agent id>`, a hash that holds a session id and an end for each region, with a lifetime on the key (always 60 s, the most an entry can have, set at every add), written and read only by the user server. An entry that is not one the user server would write (planted by hand) is skipped, never quoted in a log line, and left for the key's lifetime to take. A user server's Valkey user needs `HSET`, `HGETALL`, `HDEL` and `PEXPIRE` on the key; the start-up probe names the family (hashes) that a refused command belongs to and never a key.

**A user server of 10.0.x** has neither method and no list, so nothing it holds depends on them; a region that calls them gets a fault or a `404`, which it reads as no answer.

## The held avatar route (ADR 0048 point 12)

An avatar on foot whose viewer is late crosses on alone, and the region it left sends the region beyond its entry on the existing grid-key channel (no request is signed). The reason for the limits below is a region that is wrong, or anything else that can reach a region's port: what the route can do is make a held avatar, standing, in a region, for at most 30 seconds, and what it checks is meant to keep that from being more than a crossing's update could do.

**The route.** `POST /agent2/<agent id>/<region handle>/held`, protobuf (`HeldRiderMessage`, no field added). What it checks, **in this order**: the grid key from the headers before anything else (`401`, nothing read or said of the agent: the same comparison as the other `/agent2/` routes, tested with a body that is never sent); the path has exactly the four parts and the action `held` (`400`); the target is a region of this process (`421`); the body bound (`413`, refused unread: the bound is a crossing's update's, `InterregionBounds.HeldAvatarBytes`, because the entry carries the same attachments); then the entry (`400`: it does not read, it names no agent, or the agent is not the path's). Every answer of the route, the refusal of a key included, carries the header `X-Halcyon-Held-Route: 1` and nothing of any agent: it is how a sender that posts an empty probe tells this route from a region of 10.0.x. The older `GET` of the same prefix is unchanged. An error is a fixed word, never anything of the message.

**What the region does with an entry** (`Scene.IncomingHeldAvatar`). It is refused (`200`, `refused`, nothing left behind: a presence the entry made is removed) unless the sender is a region the grid has registered near this one and is not this one, the entry has no seat, no vehicle, an epoch and a chain, the crossing flag and time left, the avatar is not a root here already, there is room under the cap of 64 held avatars, and the acceptance a crossing's update goes through (the region's rules for the avatar, the parcel) accepts it. **The sender's word on the avatar's groups is never applied**: the region reads them from its own service. What a holder of the grid key can do with it is what it can do with a crossing's update: put an avatar of an account it names, whose viewer's circuit it describes, in the region for 30 seconds, standing, unable to be hurt and to be seen only by others. It cannot make a root, set a longer time (the time is read as at most the 30 seconds), or replace an avatar that is a root here (refused). The position and the velocity are the sender's word, as a crossing's update's are.

**A held avatar that names its ride.** The entry's state may now carry the optional fields 45 to 48 of a crossing's update (the ride the avatar stands on, its place on it, its own velocity and the floor's), which a region that sends a rider whose viewer is late along with its ride fills in. What the region does with them is what it does for a crossing's update that names a ride ([ADR 0050 point 6](adr/0050-a-standing-rider-crosses-with-its-ride.md)), and nothing more: it puts the avatar on the ride **only** if the ride is a physical link set that is in its scene, and the place on it within the ride's bounding box widened by 2 m (a place beyond that is not believed and the avatar is kept where the entry says, as before); it lets the avatar stand outside 0 to 256 **only** up to the reach of 4 m and only when the neighbour's copy of the access rules (which the region holds in memory) lets the avatar be there, and puts it back inside otherwise; and the parcel the gate checks is the one at the position it **placed** the avatar at, not the one the entry named. A holder of the grid key therefore cannot put a held avatar anywhere an avatar's own crossing could not put it, and an entry that names no ride, or one the region does not have, is read as it was. The ride's own acceptance is unchanged: the object that carried the avatar arrives through the object route and its checks first, and the entry follows it.

**What the sender asks, and a region of 10.0.x.** The sender first posts an **empty body** to the route, with the grid key, and sends the entry only to a region whose answer carries `X-Halcyon-Held-Route`; a region of 10.0.x does not always answer `404` or `405` (the request falls to its XML-RPC handler, bounded at 1 MiB, and its listener says `100 Continue` before any handler looks), so `Expect: 100-continue` is not relied on, and any other answer, `413` included, is no route for a minute: the entry (an avatar's state, its attachments and its circuit) is never sent to a region that is not known to have the route, and the avatar is kept inside as before. A region that answered is not probed again for ten minutes. An answer that does not come after the entry went out is an unknown outcome, and the region beyond is told to let go with the crossing cancel (the checks above).

## The forwarded controls

During a crossing the viewer keeps sending its `AgentUpdate` to the region it left, which forwards the keys, the facing and the camera to the region entered for the first 5 seconds ([crossings.md](crossings.md#the-controls-follow-the-avatar)). The sender is a region of this grid
and the channel is the existing grid-key channel (ADR 0045 point 8; ADR 0046 stays shelved, a request is not signed). The reason for the limits below is a region that is **wrong**, and anything else that can reach a region's port, not a hostile region.

**The endpoint.** `PUT /agent2/<agent id>/<region handle>/controls`, protobuf (`ControlsForwardMessage`), on the `/agent2/` path of a region's HTTP port. What it accepts, **in this order**:

1. **The grid key, from the headers, before the body is read**: the `/agent2/` handlers are binary stream handlers (`BinaryStreamHandler`), which the server's `HttpHandlerGuard` does not cover (that guard is for the generic handlers, `/agent/` and the chat endpoint), so `DoAgent2Put` compares the key itself, in constant time, before it reads anything else, and answers `401` with the body never read (counted `bad_key`; `AMessageWithNoKeyOrTheWrongKeyIs401AndItsBodyIsNotRead` sends a declared 10 GiB body and no byte of it).
2. **A body of at most 1 KiB** (`InterregionBounds.ControlsBytes`; a message is about 150 bytes, measured by the same test), refused unread as `413`.
3. **The target is a region of this process** (`421` otherwise) and **the body is a message** (`400` when it does not read, fixed word, nothing of the body logged). Only the reading of the body is the sender's fault: an exception this region throws in taking a message that read well is answered `500` (one fixed word, counted `failed`, logged at warning level with the exception's type and the agent's id and nothing of the message).
4. **The sender is a registered neighbour by handle** (`403`): one this region already knows, or what the grid server's record says through `RegisteredRegions` (the grid's own host and ports, never an address from the message; the same lookups and the same bound on them as the chat endpoint), and never the region itself.
5. **The avatar is here and the sender is the avatar's authority sender** (`403`): the presence exists, and the epoch of the message equals the epoch the region holds for it **and** was sent by that very region (`AuthorityRecord`: the handle of the region that sent the crossing is recorded with the epoch, and the epoch with its chain identifier: epochs are compared only within one chain, so a fresh chain after a crossing through a region of the previous minor is not refused by a region that still holds an old record, [crossings.md](crossings.md#what-a-crossing-is-step-by-step)). An older epoch is `409` (stale), a message with epoch 0 is refused (`403`: a region of the previous minor never forwards).
6. **A window of that epoch is open** (`409` otherwise): it opens at the acceptance of the crossing, lasts 5 s, and **closes at the first `AgentUpdate` that comes from the viewer directly** (`409` "direct"; anything forwarded after it is older and is dropped).
7. **The sequence number is higher than the last** (`409` otherwise) and **at most 40 a second** are taken for one avatar (`429`, with a burst of 5).

Then the values are applied as `HandleAgentUpdate` would set them (the keys, the body and head rotation, the camera's axes, far) to a child presence, or through the same code as a viewer's update for a root presence. **The message has no position, velocity or force
and none is read** (`ControlsFollowTheAvatarTests.TheMessageHasNoPositionVelocityOrForceAndIsFarUnderItsBound` fails if a member of that kind is added). Each refusal is counted by reason (`halcyon.region.crossing.controls`, [metrics.md](metrics.md)); the answer is a status and one fixed word, and **nothing of a message is logged** (AGENTS.md rule 14).

**The sender's connection.** Every call a region makes to another region, and every XML-RPC call to a grid service, goes through `GridKeyRequest.Pooled`, one shared `HttpClient` that never follows a redirect (a `3xx` is an answer, `ARedirectIsAnAnswerAndIsNeverFollowedWithTheGridKey`), uses no system proxy and **reuses its connections whatever each call's time-out**: the controls and the crossing calls use it directly, and `GridKeyRequest.Create` and the XML-RPC sender give the other senders a `PooledRequest` with the shape of the `HttpWebRequest` they were written against (a status of 400 or more is a `WebException` carrying the answer; a 3xx is the answer). An `HttpWebRequest` does not do this in a region process: the runtime shares one client between them only while every request has the same redirect, time-out and proxy settings, and a global certificate callback (as a script HTTP module would add) ends sharing altogether, so a crossing opened a TCP connection for each call. The pooled client does not use a certificate callback: a certificate is validated by the runtime's defaults, and an outside request's check is on that request alone (`OutsideCertificateCheck`, next section). **What is not between Halcyon processes does not move:** an XML-RPC call to a URL a script or an operator chose (`llSendRemoteData`, the external groups service, the legacy proxy helper) is `XmlRpcWire.SendOutside`, an `HttpWebRequest` through the default proxy with the strict check of the next section, and the other outside fetches of a region keep their `HttpWebRequest` and that check. `ServicePointManager.DefaultConnectionLimit` (12, set by each process at start-up) governs only the `HttpWebRequest` calls that remain; the pooled calls have no limit, as a region process effectively had none before. `InterregionSendersGuardTests` fails the build when anything in src/ sets the global `ServicePointManager.ServerCertificateValidationCallback`.

**Bounds.** At most 64 forwarding windows open at once on each side of a region (the sender: an avatar over the cap still crosses and is not forwarded, counted `over_cap`; the receiver: a crossing over the cap is taken as a crossing, opens no window and does not acknowledge the epoch, so the region left forwards nothing for it, as for a region of the previous minor). The sender's work is one task for an avatar's window,
off the packet thread, which holds at most one update waiting; a neighbour that does not answer ends the window.

**A neighbour of the previous minor** has no such path (its `/agent2/` handler ignores the action, reads the body as an agent update, fails on the wire type of field 1 and answers `400`; it touches nothing of the avatar), is never sent one (forwarding starts only when the region entered acknowledged the epoch in a response header, which a region of the previous minor does not send), and a `400` or a `404` from this endpoint ends the window
and is never read as "the epoch is unknown" (ADR 0047 point 7). A crossing that touches such a region ends the avatar's epoch chain (both sides of that crossing forget the record, and the next chain has a new identifier).

**What a holder of the grid key can still do.** Steer: send the keys, the facing and the camera of an avatar that crossed from it, and the viewer's game-controller state (optional field 14: S16 axes and U32 masks, at most 6 and 16 values, a mode and a `Packet` number, inside the same 1 KiB bound, the same window, rate and sequence checks, and cut to the ranges of a viewer's own message when it is read), for 5 seconds after the crossing, at most 40 a second, and only while the viewer has not yet reached this region. It cannot move an avatar or give it a velocity or a force, cannot steer
an avatar it did not send, cannot steer one after the viewer's own updates have arrived, cannot go back in time (a lower epoch or sequence is refused), and cannot make the region hold more than 64 windows or read more than 1 KiB for a message. A region is trusted to say which keys the avatar pressed, as it is for a crossing's `/agent2/` call.

## The forwarded script events

What reaches a script after the state of its object was captured for a crossing (an event, the reply to an `llHTTPRequest`, a `dataserver` answer) is sent by the region left to the region entered for 60 s ([crossings.md](crossings.md#what-reaches-a-script-after-its-state-was-taken-is-sent-on)). The sender is a region of this grid and the channel is the existing grid-key channel (ADR 0045 point 8): the limits below are for a region that is **wrong**, and for anything else that can reach a region's port.

**The endpoint.** `PUT /object2/<object id>/<region handle>/scriptevents`, protobuf (`ScriptEventsForwardMessage`), on the `/object2/` path of a region's HTTP port (a binary stream handler, which the server's `HttpHandlerGuard` does not cover, so the handler checks the key itself). What it accepts, **in this order**; the answer is a status and one fixed word and **nothing of a message is ever in an answer or a log** (AGENTS.md rule 14):

1. **The grid key, from the headers, before anything else** (`401`, "Untrusted"; the body is never read: `AMessageWithNoKeyOrTheWrongKeyIs401AndItsBodyIsNotRead`, `ScriptEventsEndpointTests`).
2. **The path** names the one action `scriptevents` (`400` otherwise) and **a region of this process** (`421`).
3. **A body of at most 256 KiB** (`InterregionBounds.ScriptEventsBytes`; a message holds at most 64 events of at most 64 KiB, and a real one is a few hundred bytes), refused unread as `413` (`AMessageOverTheBoundIs413UnreadAndTheKeyIsCheckedFirst`).
4. **A body that reads** (`400`, "malformed"; the shape is checked: one script's item id, 1 to 64 events, each of 1 byte to 64 KiB). An exception that this region throws in taking a message that read well is its own failure, answered `500` and logged at warning level with the exception's type and the object's id and nothing of the message.
5. **A window for that script** (`404`, "unknown": the region took no such crossing, the window is over after 180 s, or the item is not one of a crossed object's scripts) **of that object and that crossing** (`403`, "refused": another object's or another crossing's, `AMessageForAnotherItemsIdIsUnknownAndNothingIsPosted`, `AMessageOfAnotherCrossingOrForAnotherObjectIs403AndTheRightOneStillWorks`). The item id is the message's one script id: a message cannot address a script that has no window, and a script has a window only if it was in an object this region took and acknowledged. A script's window holds up to four crossings at once (a script that crossed in again within the minutes an earlier region forwards for), each with its own sequence; a script that has gone on keeps its window while the region forwards for it, and is answered `404` once the region has no entry for it.
6. **The sequence is higher than the last taken** for the script: an event that is not is skipped (a duplicate, or one that came behind a later one), and a message of no new event is answered `409`; **at most 512 events for a script in a window** (`429`).
7. **Each event is read and checked against the signature of its type before a script sees it**: a type of the supported events, the number and the types of the arguments the type has, no function value (a program's) anywhere, not inside a list, no change of state, at most 32 detected objects. A `timer` and a `control` are refused whoever sends them (the sender never sends either: the state carries the script's timer, and the region entered raises a script's control events itself from the controls it is forwarded). An event that fails is dropped (debug line with the script's id); no answer reports it.

**There is no list of the event types that may be carried, and that is on purpose.** Any event a script can handle (a `money` paid in the region left, a `link_message`, a `touch_start`, an `http_response`, and the rest, except the two above) is carried, because a real one of any of them can reach a script after its state was taken, and the regions of a grid are run by one operator. What guards the endpoint is the grid key: a holder of it can post to a script that crossed in an event of any type that script's signature takes (see below), so the key is to be kept as secret as it is for the rest of the interregion calls.

A region holds at most **1024 windows** at once; over that a crossing is taken and not acknowledged, so nothing is forwarded for it, as for a region of the previous minor. The sender holds at most **256 entries**, 512 events and 64 queued for each, **one message in flight for a script**, and a message of 5 s at most to be answered; a `403`, `404`, `400`, `429`, `5xx`, a closed connection or a time-out ends the entry. Nothing is stored and no metric is added.

**A neighbour of the previous minor** has no `PUT` for `/object2/` (it answers `404`), reads an `/object2/` body as an `ObjectPostMessage` (whose field 1 is bytes: field 1 of the new message is a varint, so it fails on the wire type and touches nothing), and is **never sent** a message: forwarding starts only when the region entered acknowledged the crossing in a response header, which a region of the previous minor does not send ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 7).

**What a holder of the grid key can still do.** Post an event of any type a script handles other than a timer or a control (touches, link messages, a `money` that was never paid, replies of any value its signature allows) to a script of an object that crossed into a region within the last 3 minutes, if it knows the object's id, the script's item id and the crossing's identifier, at most 512 events for a script. It cannot reach a script that did not cross in, cannot make the script change state, run a program of its own, or post a type of event or an argument that no event has, and cannot make the region hold more than 1024 windows or read more than 256 KiB for a message. A region is trusted to say what reached the script, as it is for a crossing's `/object2/` call.

## The cancel and the query of a crossing

A region that accepts a crossing starts to simulate the avatar at once, before the viewer has arrived (the provisional root, [crossings.md](crossings.md#the-provisional-root)). Two calls let the region the avatar left take that back or ask what became of it. The sender is a region of this grid on the existing grid-key channel (ADR 0045 points 6 and 7; a request is not signed), and the reason for the limits below is a region that is **wrong**, and anything else that can reach a region's port.

**The endpoints.** `DELETE` (the cancel) and `GET` (the query) `/agent2/<agent id>/<region handle>/crossing/<sender handle>/<chain>/<epoch>`, on the `/agent2/` path of a region's HTTP port. They carry **no body**: the sender, the chain identifier and the epoch are in the path, because the epoch alone does not say which chain it is of. What they accept, **in this order**:

1. **The grid key, from the headers, before anything else.** Like the forwarded controls' `PUT`, the `/agent2/` handlers are binary stream handlers (`BinaryStreamHandler`), which the server's `HttpHandlerGuard` does not cover, so each compares the key itself, in constant time, and answers `401` with the body never read (counted `refused`; `ACallWithNoKeyOrTheWrongKeyIs401WithNoBodyReadAndNothingChanges` declares a 10 GiB body and sends none).
2. **A body of at most 256 bytes** (`InterregionBounds.CrossingBytes`: there is none to read), refused unread as `413`.
3. **The target is a region of this process** (`421` otherwise) and **the path is exactly this shape** (`400`: seven segments, the three numbers unsigned and in range; nothing of the path is logged but the agent's id).
4. **The sender is a registered neighbour by handle** (`403`): one this region already knows or what the grid server's record says (`RegisteredRegions`, the grid's own host and ports, never an address from the call), and never the region itself. A chain or an epoch of 0 is refused (`403`: a region of the previous minor never sends one).
5. **The sender is the crossing's sender** (`403`). For a crossing this region holds, the epoch and the chain equal the ones it holds for the avatar **and** the sender equals the sender recorded with that epoch (`AuthorityRecord`); another registered region cannot cancel or ask about a crossing it did not send. **Nothing is recorded for a call that fails a check.**

What they do, after the checks: a **cancel** removes the provisional avatar of that crossing and keeps the child agent (answered `removed`); a cancel that comes **before its update** records the chain and the epoch for 60 seconds (a tombstone, keyed by sender, chain and epoch, at most 8 per avatar), so that the late update is refused (`recorded`; `ACancelBeforeItsUpdateRecordsBothChainAndEpochSoTheLateUpdateIsRefusedAndAnotherIsNot`); anything else is left alone and answered `nothing`. **A cancel never takes a root back to a child.** A **query** is answered `provisional` (the crossing was accepted and the viewer has not arrived), `root` (the avatar is a root here, whatever was recorded about the crossing while it was a child), `superseded` (this region took the crossing and the avatar became a root here, and it has gone on since, by a crossing or a teleport, or its presence here has closed: remembered for 60 seconds, at most 256 crossings per region, by avatar, sender, chain and epoch; the region left treats it as `root` and never takes the avatar back) or `unknown` (this region holds no such crossing, never took it, cancelled it or timed it out, and then refuses the viewer's late arrival; a region that took it and restarted has forgotten it and says `unknown` too, the one residual of "never two roots"); it changes nothing. The answer is a status and one fixed word, and nothing of the call is logged (AGENTS.md rule 14). Each is counted by answer (`halcyon.region.crossing.authority_messages`, [metrics.md](metrics.md)).

**The sender.** Both calls go through `GridKeyRequest.Pooled`, like the controls, and **only to a region that said it took the crossing's epoch** (the response header `X-Halcyon-Authority-Epoch`): a region of the previous minor is never sent one. If one were reached by mistake, it answers a `DELETE` with `400` or `404`, and reads the `GET` as its wait for a presence and answers `200` with `True`: none of these is an answer to a cancel or a query, so the sender counts them `unreachable` and asks again, and gives up after 3 tries (`ARegionOfThePreviousMinorAnswers400Or404AndTheSenderReadsNoAnswer`).

**Bounds.** At most **64 provisional avatars** in one region (a crossing over the cap is refused before anything changes, so the region left bounces it, counted `over_cap`); a provisional avatar whose viewer has not arrived **30 seconds** after the acceptance is removed by the region itself, and an acknowledged crossing that runs no avatar here (a seated one, a bot) times out the same way (longer than the region left's whole decision window when the region entered gives no answer); a cancel or a time-out is remembered for 60 seconds, as one of at most 8 tombstones per avatar; a crossing taken is remembered for 60 seconds, as one of at most 256 per region.

**What a holder of the grid key can still do.** Cancel or ask about a crossing **it sent**, only while this region holds it: remove the provisional character of an avatar that crossed from it (the avatar stays a child here, and its viewer's late arrival for that crossing is refused), or learn whether such an avatar is provisional, a root or unknown here. It cannot touch a root, an avatar it did not send, a crossing of another chain or epoch, or make the region hold more than 8 records of a cancel per avatar.

## A user who is not in a group is not a member of it

The permissions module's "is this user in the group?" question was answered **yes** for any user the region had no presence for (no avatar in the region: the offline owner of a script, a user
known only by id), whether or not the groups service had that user in the group. It asked the groups service, and when the answer was "not a member", "no answer" or "no groups module" it reported a member with no
powers, and every check that asks only for membership passed. So a **non-member could act as a group member through anything that runs as an owner who is not in the region**, which is a script owned by an avatar
who is offline or elsewhere: on an object whose group mask allows it, **modify** it, **copy** it (duplicate) and **edit its task inventory** (add, change or remove items and scripts), read and use a **notecard in its
task inventory**, and have the group's share of its permission flags; and on land, a **parcel set to a group** answered the group-member test for the script's owner (llSetPos-style moves onto the land and the
parcel permission test with no power asked). A group member's powers were never granted this way (a check that asks for a power was not affected: no power is held at 0). A second copy of the flaw was in the parcel's
scripted-return rule: for a script deeded to a group on group-owned land, `PERMISSION_RETURN_OBJECTS` was accepted from **any granter with no presence in the region**, because the check looked at the group's list of
roles (the Owners role is always in it), not at who is in the Owners role. Both ask the groups service about that user and fail closed: not in the group, no answer, or no groups module is "not a member", and the "no
group" id is a group nobody is in. A user the region does have is answered from the viewer's own group list, and a member who has not made the group active is handled as any member. **Every earlier release has
the flaw.** It needed a group-shared object (a group set on the object and a group mask that allows the action) or group-set land, and a script run as an owner the region had no avatar for; it gave no power a
group role grants (return, eject, land edit). An operator who suspects abuse looks for objects whose group is set and whose content changed while the owner of the changing script was not in the group; the region keeps
no record of that.

## Scripted giving and ownership transfer: the object is claimed, hidden and looked at again

`llTransferOwnership` with `TRANSFER_FLAG_TAKE` and `llGiveInventory` of an object, and `llDerezObject` with `DEREZ_TO_INVENTORY`, read an object, write it into an inventory and (for a take) remove it from the world. Those steps take time and a script, a viewer or a neighbouring region can act on the object in between. **How it is held**: the take claims the object (`SceneObjectGroup.TryClaim`, the one claim every take, return, delete, wear and `DEREZ_TO_INVENTORY` makes; a second claim fails) and hides it as the viewer's own take does, so while it is claimed the object cannot be attached, linked, delinked, crossed into another region, or have an item added to it or taken out, and no no-copy item is rezzed or given out of it; an object that is being taken is a no-copy object nobody else can pick up. A no-copy item that is leaving an object's contents is a move out the object counts (`TryBeginNoCopyMoveOut`): a claim is refused while one is under way and a move out is refused once the object is claimed, so the item is never in the stored object and out in the world too. A `TransferFence` (owner, group, the effective permissions with the contents', the layout of every part's inventory and its serial) is read before the claim, after it and again after the object is serialised; if the owner changed, the object became an attachment or lost its transfer or copy permission, or its contents changed, the gift is refused and the object is put back, with the scripts that the serialising stopped started again (the same now holds for a viewer's take that fails). `DEREZ_TO_INVENTORY` folds the next-owner permissions before the write and after it and keeps the narrower. **Gift folder names** are cleaned of control and format characters, compared to the reserved names (the root's own, the system folders, `#RLV` and what begins like it) by look-alike skeleton, and the folder argument is held to the same names as a first level of a path, so a script cannot fill a folder a viewer or the region keeps for itself.

**What it does not do.** The refusals are checks, not one lock shared by link, crossing and the claim: a change that lands after the last look of the fence and before the write is not caught. There is no offer for the recipient to accept or decline (Second Life offers); the recipient's only protection is a mute, which a sender sees as `TRANSFER_OK` with nothing delivered, and for a take as a script that goes on running. A script cannot give the object to anyone but its owner unless the owner allowed it (`HAL_PERMISSION_TRANSFER_OWNERSHIP`: the owner's answer to a dialog the region sends and reads itself, before the reply can become chat, [ADR scripting/0006](scripting/adr/0006-transfer-ownership-consent.md)). **The consent is looked at again**: the owner it came from and whether the script still holds it are checked at the entry look, the look before the claim and the look after the serialising (`GiveObjectToAgent`'s `expectedOwner` and `stillConsented`), so a sale or a script reset during the slow part undoes the gift (the object is put back). **The question is throttled**: a request sleeps the script a second, no more than 16 questions wait on one owner (the oldest are dropped), a sale cancels the pending ones and drops the former owner's answer without touching what the new owner granted.

## Outside servers: a fetch that verifies accepts only what the system trusts

A region fetch from a server outside the grid that verifies the server's certificate accepts a certificate only when the system finds no error with it (`SslPolicyErrors.None`: a chain to an authority the system trusts, a matching name, in date). There is no exception: **a self-signed certificate is refused**, as is any other the system does not trust. This holds for a script's `llHTTPRequest` with `HTTP_VERIFY_CERT` TRUE (the default), `llSendRemoteData`, the external groups service, the dynamic texture loaders' image URLs, an archive loaded from a URL, the Vivox and FreeSWITCH voice servers and the concierge broker. **Only `HTTP_VERIFY_CERT` FALSE turns verification off**, for the one request that sets it. An operator whose outside server has a certificate of its own authority adds that authority to the system's trust store; the check is `OutsideCertificateCheck`, and `InterregionSendersGuardTests` fails the build when anything else in src/ sets a request's certificate callback, or the process-wide one. Releases before 10.1.0 accepted a self-signed certificate ([row 171](compatibility.md)). Calls between Halcyon processes use the pooled client of the section above, which has no callback of its own and validates by the runtime's defaults.

## A script that seats an avatar: the avatar's own consent, and a hold that always has a way out (ADR scripting/0008)

`llSitOnLink` moves an avatar, so it asks the avatar. Second Life's condition is an experience the avatar accepted, which Halcyon has none of, so the region requires the permission every target viewer shows as "Force your avatar to sit" (`HAL_PERMISSION_FORCE_SIT`, 0x20000), **granted by the avatar to be seated**: the viewer shows its own question, the region masks the answer by what was asked, and the grant is never implicit (not for an attachment's wearer, not for an avatar seated on the object, not for the owner), never given by anyone else on the avatar's behalf, and never given to a bot (a bot has no viewer to answer). A script holds one granter at a time, so a seat that serves many avatars asks each one in turn, and the permission is held and lost as every runtime permission is (a reset, a change of owner and asking for 0 lose it, and a new request, once answered, replaces it; until it is answered the earlier grant stands). An avatar that the script may not see (a hidden avatar on a closed parcel, [ADR 0049](adr/0049-a-closed-parcel-hides-its-avatars-and-the-avatar-sound-options-are-obeyed.md) point 8) is answered as a key that is not in the region, whatever it granted before it was hidden: the call is not a way to learn that it is there, nor to move it. The parcel's ban and access list still decide whether the avatar may be seated on that land (`SIT_NO_ACCESS`).

The hold that `SIT_FLAG_ALLOW_UNSIT` off puts on an avatar a script seated is **against the avatar's own viewer only**, and has no way to trap a resident: the check is in the viewer's requests to leave (the stand-up control, a sit request elsewhere, the stand after "release keys"), never in the stand itself, so `llUnSit`, a teleport (the avatar's, the estate's, a script's), a log-off, the object being deleted, taken or returned, an ejection and a ban always free it. An avatar that sat by itself is never held. A seat that is a vehicle crossing a border carries the mark, and a region of 10.0.x that rewrites the presence flags drops it, which frees the avatar ([row 200](compatibility.md)). `SIT_FLAG_SCRIPTED_ONLY` keeps a viewer's and a bot's sit off a target; it hides nothing and grants nothing.

## What this does not do

No server-side secret (pepper); no change to the viewer protocol; no throttling of the (unused) LLSD login. (The web login page is throttled and its key cleared by a password change, [row 249](compatibility.md).) The JWT login of the old remote console and remote admin is
removed with the rest of that code (ADR 0019); the admin API's login uses the same verifier.
