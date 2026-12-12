# 0051. Getting in: sign-up, terms, password reset, a signed-in built-in browser and two-factor login are each a switch that is off; the login service decides everything, and the grid pages are its web face

- Status: Accepted (2026-12-08; the recommended answers, with the owner's changes to question 3 and to invite codes, recorded under "Questions for the owner")
- Date: 2026-12-08
- Decided by: the owner, on acceptance (handoff brief 123 item C0; the owner's decisions listed under "The owner's decisions" are binding, the design is the worker's)
- Refines: 0033 (baseline point 2.1: self-registration, the terms page; point 4: where an HTTP-facing grid feature lives), 0021 (what else may stand between a right password and a login), 0036 (new scopes, and the second factor at the admin API's login)
- Read with: 0030 (viewer-facing addresses, TLS at a proxy, the regions on a host of their own), 0032 and 0034 (every grid-side service scales; shared state in the shared store, and what one copy does without it), 0035 (text), 0044 (names), 0047 (a minor only adds), 0018 (a grid run with a website toolkit keeps working), 0022 (the target viewers)

## Context

### What 10.1 has today (read at `3e6a089a`)

- **An account is made by an operator.** `POST /v1/users` and `halcyon-admin user create` check the name (`AccountRules`, then `NameGuard.Check` in the set `NameSet.Account`), take a hash slot (`LoginGate`), and call `UserProfileManager.AddUser`, which makes the `users` row, the starting inventory and the default outfit, and records the name's skeleton keys. The user server's console `create user` calls the same `AddUser`. There is no form.
- **A password is reset by an operator** (`PUT /v1/users/{id}/password`: the caller must hold every scope the account holds, and it is refused for an account with a god level). There is no way for a resident.
- **The terms are a page.** The grid pages process serves `/terms`, and `get_grid_info` carries `tos`. Nothing records an acceptance and no login waits for one. `register` and `password` in `[GridInfo]` are sent as written and Halcyon publishes neither.
- **The viewer's login** is `LoginService.XmlRpcLoginMethod` in the user server: the address ban, the viewer blacklist, the hash slot, the throttle (`LoginThrottle`: failures per name and address, per address, and a slowing per name), the password (`UserProfileManager.AuthenticatePassword`), the login level, then the former session is ended, the agent is made and the answer is built (`LoginResponse`). It reads `first`, `last`, `passwd`, `start`, `channel`, `version`, `platform` and `platform_version`. It reads none of `agree_to_tos`, `token`, `mfa_hash`, `mac` and `id0`, and answers none of `openid_url`, `openid_token` and `mfa_hash`. Every refusal but two has the reason `key`.
- **The grid pages process** (`Halcyon.GridPages`, on the service host) is stateless and public: six `GET` paths with no token and no cookie. The service host lets a service declare a route public (`GET` and `HEAD` only) or self-authenticated (a secret in the path); it has no kind of route for a form a stranger posts or for a page behind a cookie.
- **The proxy tier** (ADR 0030) puts the grid pages on the root of the grid's public name, beside `/login` (the user server), `/aperture` and `/inventory`, and the regions on a second name, because a script can serve HTML from a region's address ([security.md](../security.md#the-regions-are-on-a-host-of-their-own)).

### The owner's decisions (binding)

- "Getting in" is in 10.1 and **opt-in per grid**: self-registration, password reset by the resident, terms acceptance, a signed-in built-in browser, and two-factor login with an authenticator app. **Every switch is off by default**, so a grid upgraded to 10.1 behaves as 10.0 did (2026-12-06).
- **Self-registration is a set of modes**, not one on/off switch (the owner's note: "something like an array of enums").
- **Sign-in with an outside account is held** for a custom viewer. The phone bridge is shelved. The owner has preferred to skip email and SMS for grid features.
- **No web admin GUI**: the operator's interface is `halcyon-admin` and the admin API. **Roles are templates** and there are no god-level tiers (ADR 0036).
- **Names**: every path to an account uses the same rules (ADR 0044, accepted on the condition that an existing name is never affected).
- **The grid pages stay the custom process.**
- **The safety rules for the browser session and two-factor login** (the section "The safety rules, one by one" restates each and says how it is met) are requirements, not choices.

### What the viewer does (*Documented*: read in Firestorm's source on its 7.3 line, 2026-12-08; nothing copied, nothing run)

The owner's daily viewer is a 7.2.5 release, which was not read; the build checks each point below in a real viewer.

**What a login request carries that this design reads** (`LLLoginInstance::constructAuthParams`):

| Field | What the viewer puts in it |
| --- | --- |
| `agree_to_tos` | A boolean. False on the first attempt of a login; true once the resident has accepted the terms dialog. |
| `read_critical` | A boolean, the same mechanism for the reason `critical`. Not used here. |
| `token` | A string. Empty, or what the resident typed in the challenge dialog with every whitespace character removed (`handleMFAChallenge`). |
| `mfa_hash` | A string: what the viewer's protected store holds for this grid and this login name, else empty. Sent with every login from that computer. |
| `mac` | The MD5 digest, in hexadecimal, of a machine identifier. |
| `id0` | A serial number made when the viewer starts. |
| `extended_errors` | True: the viewer takes `message_id` and `message_args` in a refusal. |

**What the viewer does with a refusal** (`login` is `"false"`; `LLLoginInstance::handleLoginFailure`, then the start-up state machine):

| In the answer | What happens |
| --- | --- |
| `mfa_hash`, with any reason | Before anything else: the viewer puts it in the request it will send next, empties `token`, and saves or removes it as for a success (below). |
| `reason` = `tos` | The terms dialog opens with `message` (below). **Agree**: `agree_to_tos` becomes true and the viewer logs in again at once; but if the request held a non-empty `token`, it first asks for a new code (`handleTOSResponse`). **Cancel**: the attempt ends. No other message is shown. |
| `reason` = `mfa_challenge` | The challenge dialog opens: the viewer's own text for `message_id`, a text field, and, **only when the viewer is set to remember the user name**, the box "Remember this computer for 30 days." (`showMFAChallange`). `message_id` must be a string the viewer has; the one it has is `LoginFailedAuthenticationMFARequired`. **Continue** with a code: `token` is set and the viewer logs in again. Otherwise the attempt ends. |
| `reason` = `key` | `message` is shown, and **the viewer forgets the stored password**. |
| Any other reason with a `message` or a known `message_id` | The message is shown; nothing else. |

**What the viewer does with a success** (`process_login_success_response`):

| Field | What happens |
| --- | --- |
| `openid_url`, `openid_token` | When `openid_url` is not empty the viewer posts `openid_token` to it (below). |
| `mfa_hash` | `LLLoginInstance::saveMFAHash`: stored in the protected store when it is present, the viewer remembers the user name and the box was ticked; **removed** when the box was shown and left unticked; left as it is when no dialog was shown and the answer holds none. |
| `web_profile_url` | Becomes the grid's web profile address (it matters below). |

**The terms dialog** (`LLFloaterTOS::postBuild`), on a grid that is not Second Life: if `message` contains the characters `http://` anywhere, the dialog's browser **opens the whole message as an address**. Otherwise the message is shown as preformatted text, by building a `data:` address around it without escaping it. The agree box works at once in both cases. An address that begins `https://` does not contain `http://`, so it is shown as text. A viewer built without support for other grids ignores `message` and loads its own fixed terms address.

**The sign-in post** (`LLViewerMedia::openIDSetupCoro`): a `POST` to `openid_url` whose **whole body is the `openid_token` string as it came**, with `Content-Type: application/x-www-form-urlencoded`, from the viewer's own HTTP stack, not from its browser. The viewer reads one `Set-Cookie` header from a successful answer and ignores the body.

**What the viewer does with the cookie:**

- `LLViewerMedia::parseRawCookie` takes the name up to the first `=` and the value up to the first `;`. **With no `;` after the value the cookie is dropped.** Whatever the header said, the viewer uses the path `/` and marks the cookie **HttpOnly and Secure**. **No other attribute is carried**: not `SameSite`, not an expiry.
- `LLViewerMedia::getOpenIDCookie` and `LLPluginClassMedia::setCookie` hand the browser the name, the value, the host of `openid_url` (its authority without a port) and those flags. Whether the browser then treats the cookie as the host's only or also its sub-domains' is inside the browser library and was not read: **this design assumes sub-domains get it.**
- `LLPluginClassMedia::injectOpenIDCookie`, called from `LLViewerMediaImpl::initializePlugin`, gives the cookie to **every new browser instance**: every floater, parcel media, and media on any prim face.
- `LLViewerMedia::setOpenIDCookie` then fetches the grid's web profile address (`getProfileURL`, from the login answer's `web_profile_url` or the grid info's `web_profile_url` or `profileuri`) with the cookie in a `Cookie` header and **with certificate checking switched off** (`getOpenIDCookieCoro`). `LLViewerMedia::getHeaders` and `getHttpHeaders` attach the cookie to two more kinds of request of the viewer's own: the web profile's snapshot upload, and the merchant outbox importer, whose address on a grid that is not Second Life is a host under `lindenlab.com` named after the grid's id. Whether a stock viewer ever makes that last request on a Halcyon grid was not established.
- There is no sign-out in the viewer: nothing tells the server that the session ended, and the cookie lives as long as the viewer runs.
- The viewer writes the address and the token to its own log at debug level (`openIDSetup`).

**The links on the login screen** (`LLGridManager::gridInfoResponderCB`, `FSPanelLogin::onClickNewAccount`, `onClickForgotPassword`): the grid info keys `register` and `password` are the "create account" and "forgot password" links, and both open **in the viewer's built-in browser**, before any login, so with no cookie.

**The challenge dialog's words are the viewer's.** The text for `LoginFailedAuthenticationMFARequired` ends with a line telling the resident to contact Second Life's support address. A server cannot change it.

## Decision

### 1. The login service decides; the grid pages are its web face

1. **Everything that reads or changes an account is done by the login service**, which is the user server: making an account, checking and setting a password, the terms record, invite codes and applications, reset codes, the sign-in token and the browser session, and every part of two-factor login. It already owns the password code (AGENTS.md rule 12), the throttle, the hash gate and the name policy, so nothing is written twice and the two-factor secret has one reader.
2. **Every page a browser sees is served by the grid pages process**: the sign-up form, the reset form, the address the viewer posts its sign-in token to, and the resident's account pages. It parses what strangers send, holds the cookie and the anti-forgery checks, and **holds no database credential for accounts and no key**. For each thing a page needs it asks the login service.
3. **Between them: the account service routes**, a small JSON contract on the user server's own port, under `/account-service/v1/`, `POST` only.
   - The caller sends `Authorization: Bearer` with **a secret of its own**, `[AccountService] token`, compared in fixed time **before the body is read**, with a bound on the body (the pattern of `agent_held`). It is not the grid key (the grid's root secret has no place in the most exposed process), not the region token, and not an admin API token (those are for operators, are rate-limited per administrator, and each route would need a command).
   - The token opens these routes and nothing else. With no token configured the routes do not exist, and every getting-in page says the feature is closed.
   - The contract is versioned from its first release and pinned by golden files (ADR 0029 point 5). Every call has a timeout, and carries the caller's address for the throttles (decision 7).
   - Both ends read the secret from the environment or a `_file` key, never from a settings file: the user server as `[AccountService] token`, the grid pages as `[GridPages] account_service_token`, beside `[GridPages] account_service_url` (the user server's address on the private network). `halcyon-admin grid init` writes it for both. It rotates as the service host's token does (`token_previous`).
4. **The service host gains two kinds of exempt route**, declared in code as the two it has: a **public form** (`GET`, `HEAD` and `POST`; a body of at most 16 KiB, of type `application/x-www-form-urlencoded` only; the form token of decision 4.6 checked before anything else) and a **session route** (the same, behind the browser session of decision 10). The host's rule that a public route takes no `POST` is amended for these two kinds and for nothing else. Each has a contract test every service inherits.
5. **Positions** (AGENTS.md rule 13): the grid pages stay `scaling: stateless`; the user server stays `scaling: shared-state` (decision 17).
6. **Why not the other homes.** A form served by the user server puts an HTML parser for strangers in the process that holds the grid key and the password hashes. The grid pages doing the work themselves would need write access to `users` and the inventory, and the two-factor key. A new process for sign-up alone (ADR 0033 point 4 allowed for one) would be a third party to the same conversation: the pages and the cookie's host are already the grid pages'.

### 2. The switches

All are read by the user server, from `Halcyon.toml` or the environment (`HALCYON__SIGNUP__MODES`), and every one is off unless set. Key names follow the newer sections (`[GridPages]`, `[SharedStore]`): a section in Pascal case, keys in snake case.

| Setting | Default | Values |
| --- | --- | --- |
| `[SignUp] modes` | `[]` (off) | A list of `"invite"`, `"open"`, `"approval"` (decision 4). |
| `[Terms] require` | `[]` (off) | A list of `"signup"`, `"login"` (decision 8). |
| `[PasswordReset] channels` | `[]` (off) | A list; the one value in 10.1 is `"operator_code"` (decision 9). |
| `[WebSession] enabled` | `false` | The signed-in browser: no `openid_url` in a login answer unless true (decision 10). |
| `[TwoFactor] enabled` | `false` | The grid offers two-factor login; each account then chooses (decision 12). |
| `[AccountService] token`, `token_file` | none | The channel of decision 1.3. Without it none of the pages work, whatever the switches say. |

- **A list, because the features are sets of ways, not levels.** An unknown word in a list stops the user server's start-up and names the key (a strict read, ADR 0016 point 3): a typing mistake must not open or close a door silently.
- **Two values can also be changed while the grid runs**, as rows of `gridsettings` set through the admin API, because one is the lever against abuse and the other must be the same on every copy: `signup_modes` and `terms_version`. No row means the configuration (the rule of `login_level`). Every copy reads them through the 5 second cache the login settings use.
- The other settings of each section (limits and lifetimes) are in the decisions below, with their defaults.
- The word is **sign-up**, not registration, in every setting, table and route: in Halcyon "registration" already means a region registering with the grid server and a capability registering with the inventory service. The viewer's own key, `register`, keeps its name.

### 3. Names, and the one way an account is made

1. **One function makes an account**, and the three paths call it: the admin API's route, the console's `create user`, and sign-up. It is what `AccountRoutes.Create` does today, moved into the framework: normalise to NFC, `AccountRules.IsValidFirstName` and `IsValidName`, a single-name account when the last name is left out (stored as `Resident`, with a look-alike of that word refused), the name in use, `NameGuard.Check` (the confusable skeleton and the reserved patterns, by `[NamePolicy]`), the password rule (`AccountRules.IsValidPassword`: 8 to 128 characters, no control character), a hash slot, then `UserProfileManager.AddUser` with its claim of the skeleton keys as the backstop for a race.
2. **Sign-up never asks for the override of a reserved name** (`names:override` is an operator's scope) and never sets an email address, a start region or a god level. A new resident gets what `POST /v1/users` gives with nothing else said: the configured start region, the starting inventory and the default outfit.
3. **Input is forgiven, output is strict** (the owner's rule). The form trims the ends of a name, composes it, and takes a code in any letter case with spaces or dashes anywhere. Every value a page prints is escaped. The server is not narrowed to what a viewer's fields take today.
4. **An existing name is never affected** (ADR 0044's condition): sign-up only ever adds a name, through the same check and the same claim.

### 4. Sign-up: the form and the modes

1. **The modes.** A sign-up succeeds by the first of these that applies:
   - `invite`: the form holds a code that is valid. The account is made at once.
   - `open`: no code is needed. The account is made at once.
   - `approval`: with no valid code, the request becomes an **application** (decision 6), and an operator decides.
   - None applies: the form says sign-up is closed.
   - `"open"` together with `"approval"` stops start-up (one means no approval, the other approval). `["invite", "approval"]` is "a code lets you in at once; without one you ask". `["invite", "open"]` is open, with a code recorded when one is given.
2. **The pages**: `/signup` (the form) and `/signup/status` (an applicant's answer). With `modes` not empty the user server publishes `<[GridPages] public_url>/signup` as the grid info's `register`, unless the operator set `[GridInfo] register` (an explicit key always wins, as for the other pages). With `modes` empty nothing is published and the page says sign-up is closed, as a plain page.
3. **The fields**: first name, last name (may be empty), password twice, the code (when `invite` is a mode), the terms box (when terms are required at sign-up), and the applicant's note (decision 6). Nothing else is collected: no email address, no date of birth, no real name.
4. **What the form answers.** One sentence per class of refusal, and never the value: "That name is not available." for a name in use, a look-alike and a reserved name alike; "That code cannot be used." for a code that is wrong, used up, expired or revoked; the password rule; "Sign-up is busy. Try again later." for a throttle or a full hash gate. A success shows the name as stored and how to log in.
5. **No code is ever in an address.** A code is typed or pasted into the form, so no proxy's access log and no `Referer` holds one.
6. **The form token.** A `GET` of a form sets a random cookie for the pages' host (`__Host-halcyon_form`; `Secure`, `HttpOnly`, `SameSite=Strict`, `Path=/`) and puts in the form an HMAC of that value, the form's name and the hour, under a key derived from the account service token. A `POST` is refused unless the field matches the cookie, and unless `Origin` (and `Sec-Fetch-Site`, when sent) says the same origin. A page on another site cannot read the field and cannot set the cookie. On a plain-HTTP developer grid the cookie has no `__Host-` prefix and no `Secure`.
7. **Every form page** is sent with `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `X-Frame-Options: DENY` and the policy `default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'`. **There is no script on any page of this design.** A `GET` never changes anything and never reads a form field from the query string.

### 5. Invite codes

1. **A code** is 20 characters of Crockford's base 32 (100 random bits from `RandomNumberGenerator`), shown in four groups of five. **It is shown once, when it is made, and stored only as its SHA-256.** Nobody can list codes, only their labels and counts.
2. A code has a number of uses (1 by default; any count, or **unlimited**, owner 2026-12-08: a group invite in the manner of a chat server's), a lifetime, an optional label for the operator, and who made it. **The lifetime** (owner, 2026-12-08) is one week by default and may be chosen when the code is made, from one hour up to no end at all; this holds for every code, an operator's or a resident's. A use is one conditional update (`max_uses` NULL for unlimited, or `uses < max_uses`; not revoked, not ended), so two sign-ups cannot share the last use. Each use is recorded (the invite, the account, the time).
3. **Operators** make, list and revoke codes through the admin API (decision 14).
4. **Residents** may hand out codes only if the grid says so: `[SignUp] resident_invites` is how many unused codes a resident may hold at once (0 by default: none), and `resident_invite_min_account_days` (30) how old the account must be. A resident's codes are single-use, take a lifetime as in 5.2, and are made on the account page (decision 11), after the password is asked again.
5. **Clearing codes** (owner, 2026-12-08): the one who made a code may revoke it, one code at a time (a resident on the account page, after the password is asked again; an operator through the admin API). A grid's administrators act in bulk, through the admin API and `halcyon-admin` (decision 14), on any codes whatever their state, chosen by a filter (made by one account, made before a time, state: live, partly used, used up, expired, revoked, or all): **retire** stops every chosen code that can still be used, partly used ones included; **clear** deletes the chosen codes that can no longer be used, with their use records (who invited whom), at once rather than after `invite_history_days` (owner, 2026-12-08: used codes too, not only unused ones). The maker of a code, and an administrator for any code, may also clear one ended code by its id. A revoked code answers as every other refusal does (5.1).

### 6. The approval queue: an application is not an account

1. **Applying stores no password and makes no account.** The applicant gives a name and, when `[SignUp] ask_note` is true (the default), a note of up to 500 characters for the operator. The name is checked by decision 3's rules at once. The page then shows an **application code** (the format of an invite code, stored as its hash) and says to come back to `/signup/status`.
2. **An operator approves or rejects** through the admin API (decision 14). The list shows the name, the note, the time and the state. The command line cleans the note before printing it, as it does every text from a server.
3. **Approval turns the application code into an invite for that one name.** The applicant returns, gives the code, and sees one of: still waiting; approved, with the rest of the form (the password twice, and the terms box); or not approved (said the same way for a rejected, an expired and an unknown code). The account is then made by decision 3's one function, so the name is checked again at that moment; if it was taken in between, the applicant is told the name is no longer available and applies again.
4. **Limits**: an application waits `[SignUp] application_days` (14), and an approved one may be finished for as long again. At most `applications_pending_max` (500) wait at once; past it the form says applications are closed for now. Two live applications cannot hold the same name or a look-alike (a unique key on the skeleton keys within the applications table). An application is deleted when it is finished, and when it lapses.
5. **Why this shape.** The other way is to make the account at once and hold it blocked. That stores a stranger's password hash, fills `users` (a table a website toolkit reads) with rows for people who may never be let in, and has no way out: an account is only ever soft-deleted, and its name is kept for ever. Here nothing exists until an operator has said yes and the applicant has come back.

### 7. Throttles

Counted by the user server with the counters the login throttle uses (`IThrottleCounters`: the shared store when the grid has one, the process's memory when it has not), in the `throttle` namespace of `SharedKeys`. **The address is the browser's**, sent by the grid pages with each call; the grid pages take it from `X-Forwarded-For` only when the request came from an address in their own new `[GridPages] trusted_proxies` (the rule and the code of `[UserServer] trusted_proxies`).

| What | Limit (default) | Past it |
| --- | --- | --- |
| Sign-up posts from one address, any outcome | 20 an hour | "busy" |
| Accounts made from one address | 3 a day | "busy" |
| Accounts made by sign-up, the whole grid | 30 an hour | "busy"; a brake on a flood from many addresses |
| Applications from one address | 3 a day | "busy" |
| Wrong invite or application codes from one address | 10 an hour | "busy", before the code is looked at |
| Wrong reset attempts, per address and per account | 10 an hour each | "That name and code cannot be used." |
| A password asked again on an account page | The viewer login's own counters for that name and address | As a login: refused |
| Wrong second-factor codes | Decision 12.7 | |

- Every limit is a setting in its section. A throttle is checked **before** a hash is paid for, and a sign-up or a reset takes a slot of the hash gate as an operator's creation does: a flood of forms cannot starve logins.
- **There is no puzzle for a human to solve** (a CAPTCHA) in 10.1: a hosted one sends every applicant's address to a third party, and a home-made one stops nobody. `open` therefore leans on these limits alone, and the guide says so: prefer `invite` or `approval` on a grid the internet can reach.

### 8. Terms

1. **The version is a label the operator sets** when the terms page changes: up to 32 characters of letters, digits, dot, dash and underscore (a date is a good one). It is the row `terms_version` of `gridsettings`, set by `PUT /v1/grid/terms`, with `[Terms] version` as the value while there is no row. **With `require` not empty and no version set, the user server does not start**: an acceptance must name what was accepted.
2. **The record**: one row per account and version, with the time and how it was accepted (sign-up, login or the account page). An earlier version's row is kept: it is the account's history, shown on its account page.
3. **At sign-up** (`"signup"`): the form has a box with a link to the terms page, the account is made only with the box ticked, and the acceptance is recorded with the account.
4. **At login** (`"login"`): an account with no row for the current version is answered `reason` `tos` once its password has passed (decision 13). When the request says `agree_to_tos` is true, the acceptance is recorded **when that login succeeds**, not before: a login that stops at the second factor records nothing.
5. **The `message` of a `tos` answer** is the address of the terms page, so that the viewer's dialog shows the page itself. Because the viewer opens the message as an address only when it contains `http://`, an `https` address is sent with the fragment `#http://` after it (`https://grid.example/terms#http://`): a fragment never reaches a server and changes nothing a browser loads. `[Terms] login_message` replaces the whole message for a grid that wants its own text. (Question 2 offers the owner the plain alternatives.)
6. A viewer that sends `agree_to_tos` true on its first attempt (a script's client, a test client) has accepted: the field is the client's word, as a ticked box is.
7. **The account page** shows what the account accepted and when, and lets a resident accept the current version there (asking for the password, decision 11).
8. An account a website toolkit made has no row, so with `"login"` on it is asked at its next login.

### 9. Password reset by the resident

1. **The one channel in 10.1 is a one-time code an operator issues** (`"operator_code"`). The resident asks the operator by whatever means the grid has (the contact on its help page); the operator checks who is asking in their own way and issues a code; the resident sets a new password with it on `/password-reset`. **The operator never learns the new password**, which is the point of it over `PUT /v1/users/{id}/password`.
2. **Issuing a code is as strong as setting the password**, so it has that route's guards: the scope `users:write`, the caller must hold every scope the account holds, and it is refused for an account with a god level. The answer holds the code once; it is stored as its hash, lasts `[PasswordReset] code_hours` (24; at most 168), and a new code replaces the old one, so an account has at most one.
3. **The form**: the name, the code, the new password twice. Every refusal is one sentence, "That name and code cannot be used.", after the same time whether the name exists or not.
4. **A reset** sets the password through `Halcyon.Security` as every other path does, uses up the code, and then ends what the old password could have opened: the account's remembered computers (decision 12), its browser sessions, its admin API tokens (as the operator's route does), and its web login key (see "Found in passing"). **It does not turn two-factor login off**: a lost authenticator is the operator's other reset.
5. With `channels` not empty the user server publishes `<[GridPages] public_url>/password-reset` as the grid info's `password`, unless the operator set `[GridInfo] password`.
6. **Email** is not a channel in 10.1 (question 1). `channels` is a list so that one can be added without a new switch.

### 10. The browser session

1. **The switch.** With `[WebSession] enabled` a successful login answer carries `openid_url` and `openid_token`. It also needs: the account service channel; `[GridPages] public_url` (the session's host); `https` on that address, or `[WebSession] allow_plain_http = true` for a developer grid; and the two guards of point 8. When any is missing the login answer carries neither field and the user server says why once, by setting name.
2. **The sign-in token** is 32 random bytes, sent as `openid_token` in the form `token=<43 characters>` (the viewer posts the string as the whole body, so the body is a well-formed form). The login service keeps only its SHA-256, with the account and **the login session it was issued to**, for `signin_token_seconds` (120). `openid_url` is `<public_url>/session`.
3. **The exchange.** The grid pages take the post and ask the login service, which reads and deletes the token in one step (so it works once), checks that its login session is still the account's current one, and makes the session. A second post of the same token within its lifetime **ends the session the first post made** and is logged without the token: one of the two posters was not the viewer.
4. **The session** is 32 random bytes in the cookie, kept by the login service as its SHA-256 with the account, the login session and a random anti-forgery value. A session is good while its record exists, it is younger than `[WebSession] max_hours` (12), **and the login session it belongs to is still the account's current, online one** (one read of the `agents` row per page).
5. **What ends it**: the viewer logging out or being logged off (the user server's logoff paths remove it); a new login of the account (the old login session is no longer current); a password change or reset; the operator's block, delete, password set, logoff and two-factor reset; `DELETE /v1/users/{id}/web-sessions`; the "sign out of this browser" button; `max_hours`; and the switch being turned off.
6. **The cookie**: exactly one header, `Set-Cookie: halcyon_session=<value>; Path=/; Secure; HttpOnly; SameSite=Strict`. The attributes are required by the safety rules and by the viewer's parser (a `;` must follow the value). On a plain-HTTP developer grid `Secure` is left out.
   > [!IMPORTANT]
   > As read, the viewer carries **only the name and the value** into its browser, and marks the cookie Secure and HttpOnly itself. So `SameSite` protects only a client that received the header directly, and a plain-HTTP grid's built-in browser may not send the cookie at all. **This design does not rely on `SameSite`**: the anti-forgery token, the origin check and asking again (decision 11) carry the weight. The build tests both points in a real viewer and writes down what it finds.
7. **Where the restricted pages are**: all under `/account` on the host of `openid_url`. With no valid session, whatever the reason, a `GET` answers `200` with a plain page that says to log in with a viewer and open the page in its built-in browser. It is never an error and never a form that asks for a password: there is no web login in this design.
8. **Two guards, because of what the viewer does with the cookie.**
   - **No region may be on the session's host or a sub-domain of it.** A script's HTTP-in handler is given every request header (`UrlModule` copies them all), so a script on such a host would read the cookie with `llGetHTTPHeader`. The user server reads the regions' host names from the grid's own tables (through a bounded cache) and, when one matches, issues no sign-in token and says so once. `grid init` refuses such a pair of names. This tightens the rule in `security.md`, which today allows the regions on a sub-domain of the grid's name.
   - **No web profile address is published while the switch is on.** The viewer sends the cookie to that address with certificate checking off. With a profile address configured, the login answer carries no `openid_url`, and the log names both settings.
9. **The session alone reads little and changes nothing.** A stolen cookie is a leak of one page's worth of facts (decision 11.1) and no more: every change asks again.

   > [!NOTE]
   > **As built (item C4 stage 1, rows 260 to 265).** The login service side of this decision is written: the token, the exchange, the session, the checks and every ending in point 5. Where the build differs from the text above:
   >
   > - The namespace of the used-token marks is `websigninused`, not `websignin-used`: a shared store namespace is letters only (`SharedKeys`), so the four are `websignin`, `websigninused`, `websession` and `websessionof`. The last is keyed by the **account** id (its hash fields are the account's session hashes, each with the login session and the time made), not by the login session, so that one call ends every session of an account (the Admin API route, a password change); a login session may hold at most 8 browser sessions.
   > - A second exchange is made safe without a script: the first `SET NX PX` of the used mark wins; any later post finds the mark taken, deletes it and ends the session it names, and the store opening a session checks its own mark again after writing and ends its session if a replay took the mark in between. Two posts at once leave no session.
   > - The shared store gains a probed feature, "single-use values" (`SET NX PX` and `GETDEL`), probed only when `[WebSession] enabled`, so a grid with the switch off and a strict ACL starts as it did.
   > - The conditions of point 1 and 8 are checked again at the exchange and at each check, and fail closed; a check also ends the session when its login session is no longer current or `max_hours` has passed. The grid's regions' hosts (`serverURI`, `serverIP` and `outside_ip` of the `regions` table) are read through a 60-second cache; a failed read is retried after 10 seconds and says so once in the log.
   > - The name the check returns is the first name alone for a single-name account (an account whose last name is empty or `Resident`).
   > - `session/end` lets a store failure answer an error (the caller must not believe a session ended that did not); the hooks of point 5 never throw into a login or a log-off, and the Admin API route answers `503` with no detail rather than a count that is too low.
   > - The existing log redaction rules already cover the new secret shapes, so none was added; one shape (a bare 43-letter value with no digit in no key) is not caught by the blob rule.

   > [!NOTE]
   > **As built (item C4 stage 2, rows 266 to 268).** The pages' half of this decision is written: `POST /session`, `GET /account` and `POST /account/sign-out`, and the memory of unknown cookies of decision 17. Where the build differs from, or adds to, the text above:
   >
   > - **A fourth kind of exempt route in the host, `Session`** (`TokenExemptionMode.Session`; `GET`, `HEAD` and `POST`): the host checks no credential, a `POST` is bounded as a form's is (one content type, 16 KiB), and the contract proves that a visitor with no cookie, an unknown one or a malformed one is never refused with the host's `401` and gets the same bytes whichever it was. `/session` and `/account/sign-out` take `POST`; `/account` takes `GET` and `HEAD` only.
   > - **`POST /session` has no form token and no origin check of the forms' kind** (the security-review note below: it refuses a request that carries `Origin` or `Sec-Fetch-` instead): the viewer's post has neither `Origin` nor a cookie. The body must be exactly one field `token` of 43 URL-safe characters, else the account service is not asked. The answers say nothing: `400` (a token that cannot be used) or `503` (the account service cannot be asked, or its store is away), no cookie, empty body; a success is `200`, empty body, exactly one `Set-Cookie`.
   > - **The cookie is read only when it is named exactly once and has the shape the login service makes** (43 URL-safe characters); anything else is a visitor with no session and costs no call. `Secure` is left out when `public_url` begins `http://` (an empty `public_url` keeps it).
   > - **Sign-out** checks the origin first (a refusal asks nobody), then the session (no session is the plain page, `200`), then the anti-forgery value (the form holds nothing else; a missing, wrong or repeated field is the one `400` page of the sign-up forms), then calls `session/end`; on success it sends the cookie again empty with `Max-Age=0` and answers `303` to `../account`. If `session/end` cannot be done the page says so (`503`) and does not claim the session ended. A `GET` to `/account/sign-out` is a `303` to `../account` and changes nothing.
   > - **The page shows the name only** (the first name alone for a single-name account) and the sign-out form: the other facts of decision 11.1 (two-factor state, remembered computers, terms, codes) arrive with the stages that make them. No account id, hash, address or email is ever in a page.
   > - **The memory of unknown cookies** is a table of at most 1,024 SHA-256 hashes, each for one second, per copy; only an answer of "no session" is remembered (never "could not ask"), and a full table remembers nothing more until its entries' second is over. A good session is checked on every page.
   > - **Not added:** a limit on made-up *tokens* posted to `/session` (each is one account service call, the token is 256 random bits, and the call is a single read of the store); noted for the security review.

### 11. The account pages, and asking again

1. **What a session may read**: the account's name; whether two-factor login is on, how many recovery codes are left and the list of remembered computers (each one's viewer name, the day it was remembered and the day it was last used); the terms versions accepted and when; the labels, ends and states of the invite codes it made. **Never** a code, a secret, a hash, an address, an email or anything of another account.
2. **Every change is a `POST`** with the session's anti-forgery value in the form (compared in fixed time) and the origin check of decision 4.6, answered with a redirect to a `GET`.
3. **Every change but one asks again.** The exception is "sign out of this browser". Each other form has a password field, and the login service checks it as a login's password, against the login throttle and through the hash gate, so the page is not a new place to guess passwords. When the account has two-factor login on, the forms that change the password or anything about two-factor login also ask for a current code (or a recovery code).

   | Action | Asks for |
   | --- | --- |
   | Change the password | The password; and a code when two-factor login is on |
   | Turn two-factor login on | The password (to see the key), then a code from the new key (to confirm) |
   | Turn two-factor login off; make new recovery codes | The password and a code |
   | Forget one remembered computer, or all | The password |
   | Accept the terms | The password |
   | Make or revoke an invite code | The password |
   | Sign out of this browser | Nothing |

4. **Operator pages: there are none.** If one is ever added it checks the admin API's scopes (ADR 0036) and never a god level.

   > **As built (item C4 stage 3, rows 269 to 274).** The forms that change things are written for the password, the terms and the resident's invitation codes. Where the build differs from, or adds to, the text above:
   >
   > - **Five `POST` paths**, `/account/password`, `/account/terms`, `/account/invites` (make), `/account/invites/revoke` and `/account/invites/clear`, each a `Session` route. A form is handled in one order: the origin (a refusal asks nobody), the session, the anti-forgery value (exactly one, fixed-time), the password typed, what the page can judge itself, and then the account service. A refused change comes back as the account page with one sentence (`200`); a failed origin or anti-forgery check is the one refusal `400`; terms, revoke and clear are answered with a `303`; making a code shows it once, on that answer. (Point 2 says every change is answered with a redirect: a new code and a changed password are the two answers that are a page, because a code is shown once and the password change ends the session the redirect would go to.)
   > - **No call names an account.** `account/terms`, `account/invites` and the new `account/password` take the account from the `session` value in the body, through the same check as `session/check`, and ignore any field that names an account (review M2 of item C1); they are registered only when the browser session is on. A change takes `address` and `password` and checks the password through the login's gate and throttle (`LoginService.CheckAccountPassword`), so a try over a limit, or a full gate, is answered `bad_password` like a wrong one; listing the terms or the codes asks no password.
   > - **A password change ends every browser session of the account, this one too** (point 3 and decision 10.5 say "the other sessions"; the code ends all, which is the conservative reading). The change goes through `UserProfileManager.ResetUserPassword`, the one writer every other path uses, which clears the web login key in the same statement and ends every session of the account; keeping the current session would need a store method in both stores that ends all but one, and a resident who has just changed a password and is shown the page that says so, signed out, loses nothing the viewer does not give back. The page sends the cookie empty with `Max-Age=0`. The owner confirmed this on 2026-12-11: a password change is a full logout, the browser that made it included.
   > - **Not built, because the pieces do not exist yet:** the code of two-factor login on the password change, the forms for two-factor login and for remembered computers.
   > - **Resident invites:** the setting `[SignUp] resident_invites` stays, 0 by default (owner's answer); the codes section and its forms are on the page only while the account service answers `allowed`, and `account/invites` answers `disabled` while the setting is 0. Revoke is offered for a live or partly used code and "remove from list" for one that has ended.
   > - **The guards of decision 10.8:** `grid init` refuses a region address under the public address as well as equal to it; the simulator's start-up warning also fires for a sub-domain; and `UrlModule` removes the pair `halcyon_session` from the `cookie` header an HTTP-in script is given, leaving no header when it was the only cookie (question 4, answered yes).

   > [!NOTE]
   > **As built (item C4, fresh-context security review fixes, 2026-12-11, rows 275 to 283).** A review of the signed-in browser found no way in for a stranger, and these fixes close what it found. They change decisions 10 and 11 as follows:
   >
   > - **`POST /session` refuses a browser** (decision 10, M1). The viewer's HTTP stack sends no `Origin` and no `Sec-Fetch-` header (read from the viewer's source: `Accept`, `Content-Type` and the UDP port header from the application, `Range`, `User-Agent` and, after a redirect, `Referer` from libcurl, and a `Cookie` from an earlier sign-in because the cookie engine is on). A web browser posting a form from another site always sends at least one of the two, so a request carrying either is answered `400`, with no cookie and no call to the account service. `Cookie` and `Referer` are not grounds for refusal. This closes login CSRF: another site making a visitor's browser sign in as the attacker. The earlier statement that `/session` "has no origin check" meant no check of the forms' kind, and is superseded.
   > - **A session knows the password it was made under** (decision 10, M2). The record holds a 16-hex fingerprint of the account's password hash, salt and a fixed marker, never the hash. `session/check` reads the account row and ends the session on a changed fingerprint, a block or a delete, so a password set by any writer (not only the ones that call the end-sessions function) ends the sessions; `session/exchange` refuses a blocked or deleted account. The record format is new in 10.1.0, so it changed in place.
   > - **Replays and ending are tighter** (decision 10, L1, L2, L8). A replay deletes the token before it takes the first post's mark (the review's own suggestion, to read the mark again after winning the take, would not have closed the corner: a third post legitimately wins the take once the replay has deleted the mark while the token is still there); ending all of an account's sessions leaves the account's index key in place; a replay logs one line naming nothing.
   > - **Switching it off cleans up** (decision 10.1, L3). The sessions have a generation: one number in the shared store (`halcyon:websessiongen:0`, its own namespace, one key with no lifetime). A user server that starts with the switch off and a shared store raises it with one `INCR`; one that starts with it on reads it once and keeps it; every session record carries the generation it was made under (JSON key `g`), and a session of another generation is no session and is ended. While the number cannot be read, no session is made or served, and the next call tries again (the simpler of the two choices: a read is retried by the next call, so there is no separate retry task). Nothing scans the keyspace (ADR 0034). The old keys lapse by their own lifetimes. Without a shared store a restart forgets every session. A session is also ended, not hidden, when a region is found on the pages' host.
   > - **The visitor's address reaches the exchange** (decision 10, L6): `session/exchange` takes `address`, counts refused exchanges per address (30 in 10 minutes) in the login throttle's counters, and refuses even a good token over the limit; counters that cannot be read let the exchange go on and say so.
   > - **The password asked again is limited per account, and fails closed** (decision 11, L4, L5). A cap of twice `throttle_viewer_name_failures` on wrong passwords for one account on the page, from all addresses together; and counters that cannot be read refuse the check (the viewer's login keeps failing open, as it did). `throttle_viewer_logins = false` removes both.
   > - **Terms accepted are the terms shown** (decision 11, L7): the form's hidden `terms_version` goes to `account/terms` as `version`, and a mismatch is `stale` before the password is asked.
   > - **Two warnings** (L5, N4): a plain `http://` `account_service_url` at a host that does not look private, and a pages copy that sees private-address visitors with `trusted_proxies` empty. Neither refuses anything.
   > - **The host comparison is normalised** (decision 10.8, N3): lower case, trailing dot, IPv6 brackets and IPv4-mapped addresses are read as a browser reads them.
   > - **Left as a note, not changed**: the cookie header of a browser may carry the cookie twice (such a visitor is the plain page), the operator's own full-document pages on the pages' host get the cookie (operators are trusted), and a cookie holder can read the facts of decision 11.1 plus the invite ids and counts. Whether the viewer sends the cookie to a `<grid id>.lindenlab.com` name on a Halcyon grid, which a marketplace-importer request would do, is on the owner's checklist in `viewer-validation.md`.

### 12. Two-factor login

1. **Two switches.** `[TwoFactor] enabled` lets the grid offer it; each account then turns it on for itself on its account page. An operator cannot turn it on for someone, and in 10.1 a grid cannot require it.
2. **The codes are RFC 6238's, written in-house**: HMAC-SHA-1, six digits, a 30 second step, a 160-bit key: the defaults of the `otpauth` key format, so an authenticator app needs no setting changed. A code is accepted for the current step and the one either side. **A step is accepted once**: the account's last accepted step is stored and raised by one conditional update, so a code cannot be used twice, on one copy or two.
3. **The key is never stored in plain text and only the login service can read it.** It is stored under AES-256-GCM with a random nonce per row and the account's id as the associated data (a row moved to another account does not decrypt), under a key that only the user server is given: `[TwoFactor] secret_key_file`, a file of 32 random bytes written as 64 hexadecimal characters, made by `grid init` for the user server alone. A `key_id` column and `secret_key_previous_file` allow the key to be changed. With `enabled` true and no key the user server does not start. **A row that does not decrypt refuses the login** and says to contact the operator; it never counts as "no second factor".
4. **Turning it on.** After the password, the page shows the key once: as text in groups of four, as an `otpauth://` link, and as a QR code drawn as an inline image if the encoder passes the check in "Consequences" (else text only). The row is written unconfirmed, and **nothing is asked at login until the resident has confirmed with a code from the new key**. Confirming shows the recovery codes.
5. **Recovery codes**: 10, each 16 characters of base 32 (80 bits), shown once, stored as HMAC-SHA-256 under a key derived from the secret key, each used once (a conditional update). One is typed where a code is. Making new ones replaces all of them.
6. **Remembered computers.** After a login that passed with a code, the answer carries `mfa_hash`: 32 random bytes, stored as their SHA-256 with the account, the time, the viewer's name (`channel` and `version`), and an HMAC of the `mac` the viewer sent (an all-zero `mac` is "unknown" and binds nothing). It lasts `[TwoFactor] remember_days`: **30, because the viewer's box says 30 days** (a grid may lower it). A later login that presents it, with the same machine value when one was recorded, is not asked for a code. An account keeps at most 10; the oldest goes. The server cannot see whether the box was ticked, so it issues one after every code and lets it lapse. A login that passed with a recovery code gets none.
7. **Guess limits.** A wrong code is counted per account and address (5 in 15 minutes, then that address is refused a code for that account) and per account (10 in an hour, then **the second factor of that account is locked**: 15 minutes the first time, doubling to a day at most, kept in the account's row so that a restart of the shared store does not forget it). A login from a remembered computer is not affected by the lock. The chance that 10 guesses an hour find one of three good codes in a million is small enough to state: about 1 in 33,000 an hour before the first lock, and far less after it.
8. **The operator's reset**: `DELETE /v1/users/{id}/two-factor` removes the key, the recovery codes and the remembered computers and ends the account's browser sessions and admin tokens, under the guards of a password set (`users:write`, the caller holds every scope the account holds). `DELETE /v1/users/{id}/remembered-computers` forgets the computers only.
9. **Everywhere a password logs in.** An account with two-factor login on is asked for a code at the admin API's login too: `POST /v1/auth/login` takes an optional `code`, and answers `401` with the error `second_factor_required` when it is missing or wrong (after the password has passed, as the viewer is told). A remembered computer does not count there. **A web login key is refused for such an account** ("Found in passing").
10. **What the challenge says** is the viewer's own text, with Second Life's support address in it. The account page and the guide say whom to ask instead.

   > [!NOTE]
   > **As built (item C5 stage 1, 2026-12-11, rows 286 to 292).** The codes, the key at rest and the stored state are written; the login that asks for a code (decision 13), the admin API's `code` (point 9), the account page and the refusal of a web login key (point 9) are later stages. Where the build differs from, or adds to, the text above:
   >
   > - **The guess limits and the lock are in the check itself** (point 7), not in the login that will call it: `AccountTwoFactor.Verify` counts per account and address (5 in 15 minutes) and per account (10 in an hour), locks the second factor in the row (`lock_level`, `locked_until`: 15 minutes, doubling to a day) with one conditional `UPDATE`, and refuses a counter that cannot be read without spending the step. Every caller therefore has the limits, the account service's turn off and new recovery codes included (a code guess there is as good as one at login). The tenth wrong code is answered wrong and sets the lock; the eleventh is `locked`. A right code after a lock ends brings the level back to zero. The lock is not yet bypassed for a remembered computer, because no login honours one yet.
   > - **The key is read from the environment or a file** (point 3): `HALCYON__TWOFACTOR__SECRET_KEY` or `secret_key_file`, and the same pair for the previous key, never a settings file and never both. `grid init` writes it as the environment value `HALCYON__TWOFACTOR__SECRET_KEY` of the user server's secrets file, which Compose and systemd units read, rather than as a separate file; the setting accepts either. The Compose files have **no default** for it, unlike the published throwaway tokens: a default key would seal real data under a published value, and the switch stays off there.
   > - **A row sealed under the previous key is sealed again** under the current key at the account's next right code (best effort). **A recovery code's hash cannot be**, because the code is not kept, so the previous key must stay set until each account has made new recovery codes; the lookup tries the hash under both keys.
   > - **The state is a column, not a decryption.** `Status` reads `confirmed`, so an unreadable key is still "on" for the account page, and every check that has to open the key answers `Unreadable` (the account service says `unavailable`). A begun key asks nothing, as written.
   > - **`account/two-factor` and `account/password`.** The route is registered with the browser session and `[TwoFactor] enabled`; `confirm` asks a code only (the new key proves itself), and `turn_off`, `new_recovery_codes`, `forget` and `forget_all` ask the password first, then (for the first two) a code. `account/password` asks the code after the password and before the hash is paid for, and an account with a begun and unconfirmed key is asked nothing. A `locked` answer carries `retry_after`; `confirm` says `locked` with a fixed quarter of an hour, because it takes no per-address state out of the check. The page that calls these is a later stage.
   > - **The operator's routes exist only on a user server with `[TwoFactor] enabled`** (they need the same key ring and counters as the service). A grid that turns the switch off after residents turned it on has the rows but no route to reset them; turning the switch on again brings them back. Whether the login ignores a confirmed row while the switch is off is for the login stage: **ignoring it would let a password alone in, so it should instead refuse the start or keep honouring the rows.**
   > - **The tables** (point 15, core upgrade 25) use `char(36)` and `char(64)` text columns written out as `utf8mb4_unicode_520_ci` and `varbinary` for the sealed key and nonce. A remembered computer row is made by `RememberComputer` (the `mfa_hash` is 64 hexadecimal characters of 32 random bytes, kept as its SHA-256; the viewer's name is cut to 128 characters; at most 10 per account, oldest dropped) but nothing reads one back yet: that is the login's.

   > **As built (item C5 stage 2, 2026-12-11, rows 295 to 301).** The login that asks for a code (decision 13), the admin API's `code` (point 9), the remembered computers read back, the refusal of a web login key and the operator's reset of every second factor are written. **The owner answered the question stage 1 left open** (2026-12-11): a user server with `[TwoFactor] enabled` off and any confirmed row **does not start**; it says how many accounts have one (never which) and the way out (switch it on again, reset those accounts); unconfirmed rows do not count. Where the build differs from, or adds to, the text above:
   >
   > - **The switch-off refusal is at start-up only** (`TwoFactorSwitch.RefuseStartIfInUse`, after the schema gate, one `COUNT(*)` of confirmed rows, nothing read with the switch on). The login with the switch off does not look at the rows: a user server **copy** started with the switch off while another copy has the switch on, and a resident turning a second factor on through that other copy, would let a password alone in through the first. The upgrade guide and `getting-in.md` say to change the switch on every copy before residents use it; a per-login check was not built, because it would read the table on every login of every grid that never turned the feature on. A database that cannot be read at start-up stops the start too, with a sentence that names the setting and not the failure.
   > - **The way out is `POST /v1/users/two-factor/reset-all`** (`users:write`, audit line `user.two-factor-reset-all`, no per-account id in it) and `halcyon-admin user reset-all-two-factor` (asks, or `--yes`). It walks the **confirmed** rows only (a begun key asks nothing, and is left), applies the single reset's rule to each account (the caller must hold every scope the account holds: a lacking caller **skips and counts** that account), ends the account's browser sessions and admin tokens as the single reset does, and answers `{reset, skipped, failed, sessionsEnded}`. A row whose account no longer exists holds no scope and is removed, since it would otherwise keep the grid from switching the feature off. One account's failure is counted and the rest go on; a list that cannot be read is `503` with nothing changed. The route is served only while the switch is on (it needs the service), which is why the way out is to switch it on first. The route is therefore the operator's only bulk action: there is no `confirm` on the server (an audit line and the command's own question are the guard).
   > - **The order** (decision 13) is built as written: the terms decision (`tos`, or "to be recorded") is made first, the second factor second, and the acceptance is recorded only after the second factor and before the former session is ended. A challenge ends no session, makes no agent and records no acceptance.
   > - **`mfa_hash` is checked before the limits and the code.** A valid value passes at once, and so passes while the account's second factor is locked (stage 1's note that the lock "is not yet bypassed" is now settled: it is, by this order). A value that is not 64 hexadecimal characters is never looked up. A remembered computer that bound no machine value passes with any `mac`; one that bound a machine value needs the same one (the keyed hash is tried under the current and the previous key). The value is **issued at the end of a successful login**, next to the web sign-in token, and not when the code is checked, so a login that failed after the code remembers no computer; a store that fails at that point leaves the login without the value and says so in the log (the type of the failure only). A recovery code and a remembered computer issue none. A row that cannot be opened lets a remembered computer in only if it bound no machine value: every bound value was keyed by the key that cannot be read.
   > - **`mfa_locked` and `mfa_unavailable` carry no `message_id`**, so a viewer that only knows ids shows the plain message; the three refusals and the success with `mfa_hash` are recorded as wire goldens. The viewer's `token` is trimmed; the code's own spaces and dashes are forgiven by the check.
   > - **The admin API login** (point 9) checks the code after the password and the `auth:login` scope, so a code is spent only on a login that would otherwise succeed. The answers the ADR left open: a missing or wrong code is `401` `second_factor_required` (one answer for both, so the response does not say whether a code was close); a refusal by the guess limits is `429` `too_many_requests` with `Retry-After`; a key that cannot be opened, a database or counter that cannot answer, is `503` `unavailable`. The admin login does not honour a remembered computer. `halcyon-admin login` takes `--code-env`/`--code-file`, or asks once at a terminal and resends the same request (the body is patched, so the password is not asked again), never twice.
   > - **A web login key is refused** in `LoginService.AuthenticateUser(profile, key)`: an account with a confirmed second factor, or one whose state cannot be read, gets the ordinary refusal. No other code reads the key (the old web login page only makes one, and a key it makes opens nothing for such an account). The key's stored column is untouched.
   > - **The metrics** gain `second_factor_required`, `second_factor_failed` and `second_factor_locked` for `halcyon.login.attempts`; a key that cannot be opened or a store that cannot answer is `error`, and an account without a second factor counts none of them. No new core upgrade and no new setting: the computers' table already held the hashes.

   > **As built (item C5 stage 3, 2026-12-11, rows 306 to 308).** The resident's account page for two-factor login is written (decisions 11 and 12.4): the forms of the table in decision 11.3 that stage 1 could not build. Where the build differs from, or adds to, the text above:
   >
   > - **No QR code** (the check of "Consequences", made on 2026-12-11): QRCoder 1.9.0 (published 2026-11-19, MIT, its repository `Shane32/QRCoder` not archived and pushed to on 2026-12-10, so it is not dead) depends, for `net6.0` and every later target including `net11.0`, on `System.Drawing.Common` 6.0.0 and, through it, `Microsoft.Win32.SystemEvents` 6.0.0, listed by `dotnet list package --include-transitive` of a scratch project. AGENTS.md rule 8 keeps GDI+ out, so **the library was not added** and the key is shown as text in groups of four and as an `otpauth://totp/<grid>:<name>?secret=<base 32>&issuer=<grid>` link, with the grid's name and the resident's each percent-encoded. A QR code waits for an encoder that brings nothing of the kind (or one written in the repository); the page's policy is unchanged.
   > - **Six `POST` paths** under `/account/two-factor/`: `begin`, `confirm`, `off`, `recovery-codes`, `forget` and `forget-all`, each a `Session` route admitted exactly as the C4 forms are (the one `AccountEndpoints.Admit`: origin, session, one anti-forgery value, no field twice), asking only the password and the code the table of decision 11.3 gives it. **`confirm` asks a code and no password**, as the table and stage 1 say, because nothing is on until a code of the new key proves it. A form lacking a password or a code the page can see is missing is the account page with a sentence and **asks the account service nothing**, so a post carrying the session and the anti-forgery value and nothing typed (the disguised prim) is refused by the page as well as by the service.
   > - **The key is shown once, in the answer to the post that made it** (`200`, `no-store`), with the form that confirms. A `GET`, a reload of the account page, and the account page of a begun key show none. **A reload of the key page is a post again** (a browser may ask to send the form), which asks the password and makes a new key: the begun key is replaced, as stage 1 built it. An unconfirmed key is shown on the account page as "not finished", with a code box for the key the resident already holds and a button to start again.
   > - **The recovery codes are shown once**, on the answer to `confirm` and to `recovery-codes`, in groups of four. A key or recovery code the account service sends is **checked for its shape** before it is printed (a key is 16 to 128 capitals and digits 2 to 7, a recovery code is 16); an answer of another shape is the one "could not be done right now" `503` and is not printed.
   > - **The password form takes the code** and the account service's `code_required`, `bad_code` and `locked` (the wait in minutes) become one sentence each. The code box is on the form only for an account that has it on, or whose state could not be read; the pages never decide that an account has none from an answer that failed.
   > - **The section is the account service's to offer.** The page asks `account/two-factor` for the state on every view (and the computers, when it is on); a `404`, which is what a user server without `[TwoFactor] enabled` answers, is "not on this grid" and leaves the page as it was, silently; any other failure is a one-line note where the section would be, never a form.
   > - **The computers** are listed by the viewer's name and the day each was remembered and last used (the day, not the time of day), with a password box and "Forget" beside each and one form for all. The id in the hidden field is the row's, never the hash.
   > - **No new database change, setting, secret, route or metric** beyond the pages' paths. Not built: a page for the operator (decision 11.4 says there are none), and a QR code (above).

   > **As built (item C5, fresh-context security review fixes, 2026-12-11, rows 309 to 316).** A review of the second factor found no way past it for someone who does not know the password, and these fixes close what it found. They change points 6, 7 and 8 and decision 13 as follows, and the changes win over the text above:
   >
   > - **A switch turned off is watched, not only checked at start-up** (point 8 of stage 2's note, row 309). A user server with `[TwoFactor] enabled` off reads the number of confirmed second factors at start-up and then at most once a minute (cached; `TwoFactorSwitchWatch`). While the number is above zero, or cannot be read, a login of an account **that has a confirmed row** is refused with `mfa_unavailable` (the admin login `503`), and an error line says so once a minute with no account and no connection text. The account's own row is read only while the number is above zero, so a grid that never turned the feature on reads nothing per login. A copy started with the switch off while another copy has it on therefore stops letting a password alone in within a minute, and the start-up refusal stays. **A grid on which residents turned two-factor login on must not be rolled back to 10.0.x**: that release does not know the tables and lets a password alone in (the upgrade guide and `getting-in.md` say so); reset every account first.
   > - **A recovery code goes through a lock** (point 7, row 310). A lock was kept for a resident too, so someone who knew a password could lock the resident out for a day, again and again. A recovery-shaped input now skips the lock and the per-address refusal, is counted when wrong (per address and per account, hourly and daily, as a wrong code), and a right one clears the lock. **The lock level falls one step for each 24 hours since the last lock ended with no wrong code** (computed in the `UPDATE` that sets the next lock, by the database's clock), so a level raised by an old attack does not stay for good.
   > - **The guess budget after this change, with the daily cap (owner's decision, 2026-12-11).** A code is six digits and three steps are accepted, so one guess is right with a chance of about 3 in a million, **and a guess is only possible after the right password** (the code is asked after it). A recovery code is 80 bits, so a guess at one is worth nothing and is counted. Two per-account limits bind, and **either one locks**: ten wrong answers in an hour, and **ten wrong answers in 24 hours however slowly they come** (a second counter, `twofactor:day:<hash of the account>`, a fixed window of 24 hours from the first wrong answer; a wrong code, a wrong recovery code and a wrong remembered-computer value all count; a right answer does not clear it, because it is the last day's wrong answers whoever gave them; the lock clears both counts, as the hour's limit clears its own). Before the cap an attacker who stayed at nine wrong codes in each hour was never locked and had about 216 guesses a day, about 1 in 5 over a year. **Now a patient attacker gets about ten guesses a day**: staying under the cap gives nine a day, and tripping it gives ten and a lock that doubles from 15 minutes to a day while the attack goes on (so a few dozen on the first day, while the lock climbs, then ten about every 24 hours). Ten a day is about 3,650 guesses a year, about **1 chance in 90 a year** (about 1.1 per cent) of continuous attack by someone who already holds the password, against 1 in 5 before. The cap costs a resident who mistypes ten times in a day a 15 minute lock, and a recovery code lifts it. It is not a setting, like the hour's limit.
   > - **A `mfa_hash` that does not fit is a wrong code** (point 6, row 311). The machine value is an MD5 of a hardware address and is guessable by someone who holds a copied `mfa_hash`, so a well-formed value that is not one of the account's, or that is one for another machine, counts against the same per-address and per-account counters and can lock, and is logged once with no value. A right pair counts nothing. A value that is not 64 hexadecimal characters is still never looked up and counts nothing. **An all-zero or missing `mac` binds nothing, so for a viewer that sends one the value is a bearer value**; this is by the viewer's design and is documented.
   > - **Turning it on ends what the account was let in with** (point 4, row 312): confirming ends every other browser session of the account and every admin API token, as a password change does, and the page that shows the recovery codes says it signs the other browsers out. The session that confirmed stays.
   > - **The old `/login` page stores no web login key** for an account with a second factor (point 9, row 313): the page refuses it as a wrong login, so no key is made that a later `web_login_key` login would have to refuse.
   > - **A password change forgets the remembered computers, and the operator's reset logs the viewer off** (points 6 and 8, row 314). A password changed by anyone (the account page, the admin API, the console) removes the account's remembered computers: a copied `mfa_hash` does not survive the password it was made under. The operator's reset also logs the account's viewer session off (best effort), and the answers of the single and the whole reset carry a `note`: **if the password may be known to someone else, set a new password first, then reset**, because once the second factor is gone the password alone logs in.
   > - **Recovery codes that no key can check any more are said so** (point 5, row 315, core upgrade 26). `account_recovery_codes.key_id` (varchar(16), empty by default) keeps the id of the key file a code's hash was made under, written when the codes are made. The status counts a code under a key the server holds (the current one, or the previous one while it is set) as left, and one under another key as lost, and the account page says "N of your recovery codes can no longer be used; make new recovery codes" instead of counting them. A code made before the column has an empty id and is counted as before: it is not known to be lost. The route's `recovery_codes_lost` is present only when above zero, so the answer of a grid whose key was never changed is the one it always was.
   > - **Nothing secret is logged** (row 316): the old web login page's key is no longer written to the log at any level (it was logged for every key, right or wrong), and the debug dump of a body (debug level 5 and above) redacts `token`, `mfa_hash`, `passwd` and `web_login_key` whatever the body's form (XML-RPC, JSON or a form), cutting the sample after redaction so a value that starts inside the sample is hidden too.
   > - **Not changed:** a login that proves a second factor with a recovery code still issues no remembered computer (review L5, accepted).

### 13. The login: the order of checks, and the wire

The order, in `LoginService.XmlRpcLoginMethod`, after what is there today up to the login level:

1. The password (as today). A wrong one is counted and answered as today.
2. **Terms**, when `"login"` is on and the account has not accepted the current version and `agree_to_tos` is not true: answer `tos`. Asked before the second factor so that no code is spent on a login that stops here.
3. **The second factor**, when the account has confirmed one: a valid `mfa_hash`, else a valid `token` (a code, or a recovery code), else answer `mfa_challenge`.
4. Then, and only then: the terms acceptance is recorded, **the former session is ended** (today a right password alone logs the other session off: with a second factor on, a password thief must not be able to do that), the agent is made, and the answer is built.

| Case | `login` | `reason` | Other fields |
| --- | --- | --- | --- |
| Terms not accepted | `false` | `tos` | `message`: decision 8.5 |
| A code is needed, or the one sent is wrong | `false` | `mfa_challenge` | `message_id`: `LoginFailedAuthenticationMFARequired`; `message`: one plain sentence for a viewer that shows it |
| The second factor is locked, or refused for this address | `false` | `mfa_locked` | `message`: wait and try again, with the minutes. Not `key`, so the viewer keeps the stored password |
| The key cannot be read | `false` | `mfa_unavailable` | `message`: contact the grid's operator |
| Success after a code | `true` | | `mfa_hash` |
| Success, browser session on | `true` | | `openid_url`, `openid_token` |

Nothing else in the answer changes, and with every switch off the answer is byte for byte what 10.0 sends: the wire goldens hold that. The login metrics gain the outcomes `terms_required`, `second_factor_required`, `second_factor_failed` and `second_factor_locked`.

### 14. The admin API: routes, scopes and commands

Served by the user server. Each route has a `halcyon-admin` command (the drift test requires it). Two new scopes, `signup:read` and `signup:write`, so that the queue can be given to a moderator without `users:write`; they join the `administrator` template, and `signup:read` joins `observer`. **A new scope reaches no account by itself** (ADR 0036): the upgrade guide says to re-apply the template.

| Route | Scope | Command |
| --- | --- | --- |
| `GET`, `PUT /v1/grid/sign-up` `{ modes }` | `diagnostics:read`, `grid:write` | `grid sign-up`, `grid set-sign-up` |
| `GET`, `PUT /v1/grid/terms` `{ version }` | `diagnostics:read`, `grid:write` | `grid terms`, `grid set-terms` |
| `POST /v1/sign-up/invites`; `GET /v1/sign-up/invites`; `DELETE /v1/sign-up/invites/{id}` | `signup:write`; `signup:read`; `signup:write` | `sign-up invite`, `sign-up invites`, `sign-up revoke-invite` |
| `POST /v1/sign-up/invites/retire` and `POST /v1/sign-up/invites/clear` (bulk, by the filter of 5.5; the answer counts them; `clear` touches only codes that can no longer be used) | `signup:write` | `sign-up retire-invites`, `sign-up clear-invites` |
| `GET /v1/sign-up/applications[/{id}]`; `POST /v1/sign-up/applications/{id}:approve`, `:reject` | `signup:read`; `signup:write` | `sign-up applications`, `sign-up application`, `sign-up approve`, `sign-up reject` |
| `POST`, `DELETE /v1/users/{id}/password-reset-code` | `users:write`, and every scope the account holds | `user reset-code`, `user cancel-reset-code` |
| `GET /v1/users/{id}/terms` | `users:read` | `user terms` |
| `GET /v1/users/{id}/two-factor` (on or off, confirmed when, how many recovery codes and computers: no secret) | `users:read` | `user two-factor` |
| `DELETE /v1/users/{id}/two-factor`; `DELETE /v1/users/{id}/remembered-computers` | `users:write`, and every scope the account holds | `user reset-two-factor`, `user forget-computers` |
| `DELETE /v1/users/{id}/web-sessions` | `sessions:write` | `user end-web-sessions` |
| `POST /v1/auth/login` gains `code` | none | `login` asks for it when told `second_factor_required` |

A code is in an answer exactly once (the invite and the reset code, when made) and the command prints it once; it is never an option value, never logged, and the audit line names the id only.

### 15. The tables

All new, in the core database, by numbered upgrade scripts (the next free numbers when each item is built: 22 onward), `utf8mb4` with `utf8mb4_unicode_520_ci` written out, times as seconds since the epoch, ids as 36 characters, a hash as 64 hexadecimal characters. No existing table gains a column. Every writer names its columns.

| Table | Columns | Key |
| --- | --- | --- |
| `signup_invites` | `id`, `code_hash`, `created_by` (an account, or the nil id for a service token), `created`, `expires`, `max_uses` (NULL: unlimited), `uses`, `revoked` (0 or a time), `label` (64), `for_first`, `for_last` (empty, or the one name an approved application's code may make) | `id`; unique `code_hash` |
| `signup_invite_uses` | `invite_id`, `user_id`, `used` | (`invite_id`, `user_id`) |
| `signup_applications` | `id`, `code_hash`, `first_name`, `last_name`, `key_a`, `key_b` (the name's two skeleton hashes), `note` (text), `applied`, `expires`, `state` (1 waiting, 2 approved, 3 rejected), `decided`, `decided_by` | `id`; unique `code_hash`, `key_a`, `key_b` |
| `account_terms` | `user_id`, `version` (32), `accepted`, `via` (1 sign-up, 2 login, 3 account page) | (`user_id`, `version`) |
| `password_reset_codes` | `user_id`, `code_hash`, `created`, `expires`, `created_by` | `user_id` |
| `account_two_factor` | `user_id`, `secret_cipher`, `secret_nonce`, `key_id`, `created`, `confirmed` (0 or a time), `last_step`, `lock_level`, `locked_until` | `user_id` |
| `account_recovery_codes` | `user_id`, `code_hash`, `created`, `used` (0 or a time) | (`user_id`, `code_hash`) |
| `account_remembered_computers` | `id`, `user_id`, `token_hash`, `machine_hash` (may be empty), `viewer` (128), `created`, `expires`, `last_used` | `id`; unique `token_hash`; index `user_id` |

Two rows join `gridsettings`: `signup_modes` and `terms_version`. The sign-in tokens, the browser sessions and the counters are not tables (decision 17).

### 16. Privacy: what is kept, how long, and how a grid removes it

| Kept | What it holds about a person | Until |
| --- | --- | --- |
| An application | The name asked for, the note, the time. **No address, no password.** | It is finished, or it lapses (14 days, or 14 after approval); a rejected one 7 days |
| An invite and its uses | Who made it, who used it, when: who invited whom | `[SignUp] invite_history_days` (90) after the code ended; `DELETE /v1/sign-up/invites/{id}` at once |
| Terms acceptances | The version and the time, per account | The account is deleted |
| A reset code | Its hash, who issued it | Used, replaced or lapsed (24 hours) |
| The two-factor row and recovery codes | The encrypted key; hashes | Turned off by the resident, reset by the operator, or the account is deleted |
| A remembered computer | The viewer's name, three times, and a keyed hash of the machine value (personal data: said so in the guide) | 30 days, or forgotten by the resident or the operator |
| A browser session, a sign-in token | The account and its login session | Decision 10 |
| Throttle counters | Addresses and names inside key names, in the shared store or memory | Their window: a day at most |

- **Nothing here stores an address in a table**, and the forms collect no email address.
- **Reads ignore a lapsed row**, so nothing depends on a purge (ADR 0033 point 5). Every copy of the user server runs the same sweep each hour; it is idempotent.
- **Deleting an account** (`DELETE /v1/users/{id}`) removes its rows from every table above.
- **Turning a switch off** stops the feature at once and deletes nothing. A grid that wants the data gone turns the switch off and empties that feature's tables; the guide lists them and says that nothing else reads them.
- **The log** holds ids and outcomes: never a name a stranger typed, never a note.

### 17. Scaling, and a grid with no shared store

- **The grid pages keep no state.** The form token is worked out from the cookie and a key every copy has; the session is asked of the login service on each request, with one small bounded memory of **unknown** cookies for one second, so that a flood of made-up cookies costs one question each a second. Any copy answers any request.
- **The user server's new shared state** is in the shared store when the grid has one, behind one new interface with two implementations as the token store has (`IWebSessionStore`: memory and RESP): the sign-in tokens (`halcyon:websignin:<hash>`, read and deleted in one step), the mark of a token already used, the sessions (`halcyon:websession:<hash>`) and each login session's index of its sessions. The counters use the `throttle` namespace. The user server's store user must be allowed the new key patterns; the start-up probe names a refused command family.
- **With no shared store** the user server keeps all of it in its own memory and says so in the line it already logs; the grid then runs one copy of the user server, which is today's rule and not a new one. A restart of that copy signs every built-in browser out until the next login, and empties the counters. The grid pages may still be several copies.
- **Everything that must survive the store is in MySQL**: the two `gridsettings` rows, the lock of a second factor, the last accepted step, the uses of a code. Every such change is one conditional statement, so copies may race.
- **If the store is away**, a login still succeeds, without `openid_url` (the browser is simply not signed in), and a session check answers "no session". The second factor does not depend on the store, except its per-address counter, which then counts per copy.

### 18. Logging and metrics

- **No code, secret, token or password is logged**: not a sign-in token, a session value, an invite, application or reset code, a recovery code, a six-digit code, the two-factor key, an `mfa_hash`, or the account service token. A refusal is logged as a count, an id and an address at most. `LogRedaction` gains the new shapes as a backstop, with a line in its hostile test for each.
- **Failures tell a guesser nothing**: one sentence per class (decisions 4.4, 6.3, 9.3), the same time for a name that exists and one that does not, and the account service answers the grid pages with a class and never a cause.
- **Metrics** (AGENTS.md rule 14): counters by outcome from a fixed list for sign-ups, applications, resets, session exchanges and second-factor checks, in the user server's metrics class, each with its row in `docs/metrics.md`. No id and no address is an attribute.

### 19. A grid with both minors, and a grid with a website toolkit

- **Every switch is off after the upgrade**, so nothing here runs until an operator turns it on (ADR 0047: a minor only adds).
- **Turn a switch on only when every copy of the user server and of the grid pages runs 10.1.** A 10.0.x user server knows no terms and no second factor: a login it answers skips both. A 10.0.x grid pages answers `401` to the new paths. The release notes say this under "While regions of the previous minor still run", and that a user server rolled back to 10.0.x stops asking for the second factor.
- **A peer of the previous minor is answered as before**: the grid pages treat a `404` from the account service as "closed".
- **Regions take no part**, except question 4's one line.
- **A website toolkit keeps working** (ADR 0018, 0033 point 3). It does not know the new tables. An explicit `[GridInfo] register`, `password` or `tos` still wins, so a grid keeps its own pages by leaving these switches off or by setting those keys. An account it makes has no terms row and no second factor. A password it writes straight into `users` does not end a browser session or forget a remembered computer; the guide says so.

### 20. Room for the new-machine notice (not in 10.1)

The notice needs the login to know a machine it has seen. This design makes the login service read `mac`, treat all zeros as unknown, and keep only a keyed hash of it (decision 12.6), and the account page already lists computers. A later release adds a table of machines seen per account and a notice sent through whatever channel the grid then has; nothing built here has to change, and nothing here stores a raw machine value or an address that such a feature would then have to explain.

## The safety rules, one by one

| The rule | How it is met |
| --- | --- |
| Every built-in browser gets the cookie, media on a prim included | Taken as the starting fact. The session alone reads one page of facts and changes nothing (decisions 10.9, 11.1); no region shares the session's host (10.8); every page refuses to be framed and has no script (4.7). |
| Every change through a page is protected against forged requests | Every change is a `POST` carrying an anti-forgery value bound to the session (or, before login, to the form cookie), compared in fixed time, with an origin check; the cookie is set `SameSite=Strict` (4.6, 10.6, 11.2). Because the viewer drops `SameSite`, nothing depends on it. |
| Sensitive actions ask again | Every change but signing out asks for the password, and the two-factor and password forms for a code too (11.3). A click on a disguised prim cannot type a password. |
| The sign-in token is single-use and short-lived, and bound to the login session; the session can be revoked, and logout ends it | 120 seconds, read and deleted in one step, a second use ends the session it made; valid only while its login session is the account's current one; ended by logout and by the list in 10.5. |
| The cookie is scoped to one host; `Secure` and `HttpOnly`; plain HTTP documents that it runs without `Secure` | Every restricted page is under `/account` on the host of `openid_url`; the attributes are set (10.6); the switch needs `https` unless a developer grid says otherwise, and the guide says what a plain-HTTP grid loses. The sub-domain guard covers what the viewer's browser may do with the host (10.8). |
| Outside the viewer, restricted pages are not signed in | There is no web login. With no session a page is a plain `200` that says to open it in the viewer (10.7). |
| No code, secret or token is logged, and failures say nothing that helps a guesser | Decision 18. |

## Threats, and what answers each

| Threat | Answer |
| --- | --- |
| **The unauthenticated form**: floods of accounts, squatting on names, spending the server's hashing time | Off by default; three modes, two of which need an operator's word; limits per address and for the whole grid, checked before a hash; the hash gate; an application holds a name for 14 days at most and a cap bounds the queue (decisions 4, 6, 7). No CAPTCHA: said plainly, with the advice to prefer `invite` or `approval`. |
| The form made to post by another site | The form token and the origin check (4.6). |
| Text a stranger typed, shown to an operator or a resident | Escaped wherever printed; the command line cleans it; never logged (3.3, 6.2, 16). |
| **A disguised prim** showing a signed-in page and steering a click | Nothing changes on a `GET`; every change but sign-out needs a typed password (11.3); a page cannot be framed by another page (4.7). A click can at most sign the browser out. |
| A prim showing **a look-alike of the pages** to collect a password | Not preventable by a server. The account pages and the guide say that the password is only ever asked on the grid's own address, which the viewer's browser floater shows. A residual risk. |
| **The cookie reaching a script** through HTTP-in on the same host or a sub-domain | The host guard (10.8); and question 4's removal of the cookie from what a script is given. |
| The cookie sent by the viewer itself to the web profile address with certificate checks off, or to another host | No web profile address while the switch is on (10.8). What a stolen cookie is worth is one page of facts (11.1). The build captures which requests of a stock viewer carry the cookie. |
| **Token replay**: the sign-in token read from the viewer's debug log or the wire | Single use, 120 seconds, bound to the login session; a second use ends the session (10.3). |
| A session used after logout | The check reads the login session on every page (10.4). |
| **Guessing** a password through a page | The pages ask the login service, which counts the attempt as a login's (11.3). |
| Guessing a six-digit code | Per-address and per-account limits and a lock that doubles; a step is accepted once (12.2, 12.7). |
| Guessing an invite, application or reset code | 100 random bits; a limit on wrong codes per address anyway (5.1, 7). |
| **Enumeration of account names** | The reset form and the login say the same thing in the same time for any name. **Sign-up cannot hide that a name is taken**: it says one sentence for taken, look-alike and reserved alike, and is limited per address. Avatar names are public in the world. |
| Enumeration of invite codes or applications | One sentence for wrong, used, expired and revoked; codes are never listed, only labels (5.1). |
| A thief with the password logging the resident off, or turning the second factor off | The second factor is checked before the former session is ended (13.4); turning it off needs a code (11.3). |
| A thief with the password locking the resident out of the code step | Possible for the lock's length, from a computer that is not remembered; a remembered computer is not affected (12.7). The resident's remedy is a new password. |
| The database read by someone else (a backup, a website, a region's credential) | The two-factor key is encrypted under a key only the user server holds; every code and token is stored as a hash (12.3, 5.1, 10.2). |
| The grid pages process taken over | It holds no account data, no key and no database credential for accounts. Its token opens the account service only, where every change still needs the resident's password and every limit still counts. It could make accounts up to the limits and read what passes through it. |
| A second factor skipped by another door | The admin API's login asks for it too; a web login key is refused for such an account (12.9). |
| Old state after a secret is lost | A key that cannot decrypt refuses the login (12.3); a lost shared store signs browsers out and forgets no lock (17). |

## Alternatives considered and not taken

- **An account made at once and held blocked until approved**: decision 6.5.
- **Sessions checked by the grid pages straight from the shared store.** It saves a call, but a grid with no store would need a second mechanism, and the pages would need the store's credential and a view of login sessions.
- **A second cookie that the pages set themselves** (`__Host-`, `SameSite=Strict`), with the viewer's cookie used only to obtain it. It would make `SameSite` real in the viewer's browser. Each browser instance in the viewer has its own cookie store, so every prim face and floater would need its own exchange and redirect. The anti-forgery value already stops a forged request, so this is not worth its moving parts in 10.1.
- **A web login form** for restricted pages outside the viewer: a new place to guess and to phish passwords, for pages that are meant for the viewer.
- **Email for reset and for confirming a sign-up**: question 1.
- **A library for the codes**: RFC 6238 is some forty lines over `HMACSHA1`, with the RFC's own test values; a dependency would be larger than the code.
- **The viewer's challenge used for sign-in with an outside account**: held by the owner; nothing here uses the challenge for anything but a second factor.

## Consequences

### Compatibility rows (C1 stage 1 wrote 212 to 217, stage 2 wrote 220 and 221 and stage 3 wrote 227 to 232, stage 4 wrote 237 to 242 and the security-review fixes 243 to 245, an avatar standing on a ride took 246 to 248, C3 stage 0 wrote 249 to 251 and C2 (terms) wrote 252 to 259 and C4 stage 1 (the sign-in token and the browser session) wrote 260 to 265 and C4 stage 2 (the viewer's post, the cookie and the first page) wrote 266 to 268 and C4 stage 3 (the forms that change things, asking again, and the guards) wrote 269 to 274 and the C4 security-review fixes wrote 275 to 283 and C5 stage 1 (the codes, the key and the stored state of two-factor login) wrote 286 to 292, riding stage C7 took 293 and 294, and C5 stage 2 (the login itself) wrote 295 to 301, the account-lookup fix (L3) took 302 to 305, and C5 stage 3 (the account page) wrote 306 to 308, and the C5 security-review fixes wrote 309 to 316; the others are provisional numbers, 317 to 322, until their stage writes them; each item takes the next free ones)

The first draft numbered these 216 to 227. The table is written in the order work lands: the scripted land lists took 209 to 211, stage 1 of C1 took 212 to 217, an avatar's own velocity at a crossing took 218 and 219, stage 2 of C1 took 220 and 221, the access rules as data and their move between regions took 222 to 226, and stage 3 of C1 (invitation codes) took 227 to 232, the arrival stage of item A5 took 233 to 236 and stage 4 of C1 (the approval queue) took 237 to 242, so the rest moved. A stage that writes a row takes the next free number at that time and corrects this table.

| # | Row |
| --- | --- |
| 212 | Stored: the `gridsettings` row `signup_modes` (additive; written by C1 stage 1) |
| 213 | Admin API and `halcyon-admin`: `GET` and `PUT /v1/grid/sign-up` and the commands `grid sign-up` and `grid set-sign-up` (additive; written by C1 stage 1) |
| 214 | User server: `POST /account-service/v1/<name>` on its own port, registered only when `[AccountService] token` is set (additive; written by C1 stage 1; later stages add routes under the same prefix and the same row) |
| 215 | Grid pages: `/signup`, a public form that takes `POST` and sets a cookie; the six existing paths are unchanged (additive; written by C1 stage 1) |
| 216 | Configuration: `[SignUp] modes`, `[AccountService] token` and `token_previous`, and `[GridPages] account_service_url`, `account_service_token` and `trusted_proxies` (additive; all off; written by C1 stage 1) |
| 217 | Tooling: `halcyon-admin grid init` writes `ACCOUNT_SERVICE_TOKEN` and sets it on the user server and the grid pages (additive; written by C1 stage 1) |
| 220 | Grid info: `register` is published while `open` is in force and the key is not set (additive; written by C1 stage 2) |
| 221 | Configuration: `[SignUp] posts_per_address_hour`, `accounts_per_address_day` and `accounts_per_hour`, and three counters in the shared store's `throttle` namespace (additive; written by C1 stage 2) |
| 227 | Stored: core upgrade 22, the tables `signup_invites` and `signup_invite_uses` (additive; a website toolkit does not know them; written by C1 stage 3) |
| 228 | Admin API and `halcyon-admin`: the `sign-up` routes (`POST` and `GET /v1/sign-up/invites`, `DELETE /v1/sign-up/invites/{id}`, `POST .../{id}/clear`, `POST .../retire` and `.../clear`), the scopes `signup:read` and `signup:write` and the six `sign-up` commands (additive; written by C1 stage 3) |
| 229 | User server: `signup/create` reads `code` and may answer `bad_code` (additive; written by C1 stage 3; the account service route `account/invites` is written but not registered until the signed-in browser stage wires it, review M2) |
| 230 | Grid pages: the form's `code` field and the sentence for a bad code (additive; written by C1 stage 3) |
| 231 | Configuration: `[SignUp] wrong_codes_per_address_hour`, `resident_invites`, `resident_invite_min_account_days` and `invite_history_days`, and the counter `signup:code:<address>` in the shared store's `throttle` namespace (additive; written by C1 stage 3) |
| 232 | Diagnostics: the log stream redacts an invitation code (additive; written by C1 stage 3) |
| 237 | Stored: core upgrade 23, the table `signup_applications` (additive; a website toolkit does not know it; written by C1 stage 4) |
| 238 | Admin API and `halcyon-admin`: the approval queue routes (`GET /v1/sign-up/applications`, `GET .../{id}`, `POST .../{id}:approve` and `:reject`) and the four commands `sign-up applications`, `application`, `approve` and `reject`, under the scopes of row 228 (additive; written by C1 stage 4) |
| 239 | User server: the account service routes `signup/apply` and `signup/status`; `signup/options` carries `ask_note` while `approval` is a mode; `signup/create` takes the code of an approved application (additive; written by C1 stage 4) |
| 240 | Grid pages: `/signup` holds the form that asks to join while `approval` is a mode, and the new public form `/signup/status` takes `POST` and sets a cookie (additive; written by C1 stage 4) |
| 241 | Configuration: `[SignUp] application_days`, `applications_pending_max`, `applications_per_address_day` and `ask_note`, and the counter `signup:apply:<address>` in the shared store's `throttle` namespace (additive; written by C1 stage 4) |
| 242 | Diagnostics: the metric `halcyon.signup.applications`, and the log stream redacts an application code (additive; written by C1 stage 4) |
| 243 | Configuration: `[SignUp] applications_per_hour` and the counter `signup:apply-grid` in the shared store's `throttle` namespace (additive; written by the C1 security-review fixes) |
| 244 | Admin API and `halcyon-admin`: `POST /v1/sign-up/applications/reject` and `sign-up reject-applications`, and a `detail` field on the audit line of a bulk operation (additive; written by the C1 security-review fixes) |
| 245 | Grid pages: each sign-up form field is bounded before it is forwarded, and a start-up warning for an account service without an `https` `public_url` (changed behaviour, only for a visitor who sends a field no real form holds; written by the C1 security-review fixes) |
| 249 | Login: the user server's old web login page is throttled like a viewer login, before its password is checked, counted by the account and the address, and a try over a limit is answered as a wrong password (changed behaviour; written by C3 stage 0) |
| 250 | Stored: `users.webLoginKey` is set to the nil id by every password change, is read from the column at each `web_login_key` login and is no longer written by a whole-profile save (changed behaviour, deliberately; written by C3 stage 0) |
| 251 | Deprecated in 10.1, removed in 11.0: the web login page and the web login key; a start-up warning where the page is served (written by C3 stage 0) |
| 252 | Login: `login_to_simulator` may answer the reason `tos` and reads `agree_to_tos` (new behaviour, off unless `[Terms] require` holds `"login"`; written by C2) |
| 253 | Stored: core upgrade 24, the table `account_terms` (additive; a website toolkit does not know it; written by C2) |
| 254 | Stored: the `gridsettings` row `terms_version` (additive; written by C2) |
| 255 | Configuration: `[Terms] require`, `version` and `login_message` (additive; off while `require` is empty; written by C2) |
| 256 | Diagnostics: the outcome `terms_required` of `halcyon.login.attempts` and of `halcyon.signup.attempts` (additive; written by C2) |
| 257 | User server: the account service route `terms/current`; `signup/options` carries `terms` and `signup/create` takes `agree_to_terms` and may answer `terms_required`; the route `account/terms` is written by C2 and registered by C4 stage 3 with `account/invites` (row 270) (additive; written by C2) |
| 258 | Grid pages: the terms box on `/signup` and on the form that finishes an approved application (additive; written by C2) |
| 259 | Admin API and `halcyon-admin`: `GET` and `PUT /v1/grid/terms`, `GET /v1/users/{id}/terms` and the commands `grid terms`, `grid set-terms` and `user terms` (additive; written by C2; `grid set-terms` takes `--terms-version`, since `--version` is the program's own) |
| 260 | Login: a success may carry `openid_url` and `openid_token` (additive, off unless `[WebSession] enabled`; written by C4 stage 1) |
| 261 | User server: the account service routes `session/exchange`, `session/check` and `session/end` (additive, only with `[WebSession] enabled`; written by C4 stage 1) |
| 262 | Admin API and `halcyon-admin`: `DELETE /v1/users/{id}/web-sessions` and `user end-web-sessions` (scope `sessions:write`, audit `sessions.web-end`; additive; written by C4 stage 1) |
| 263 | Configuration: `[WebSession] enabled`, `allow_plain_http`, `signin_token_seconds` and `max_hours` (additive; off; written by C4 stage 1) |
| 264 | Shared store: the namespaces `websignin`, `websigninused`, `websession` and `websessionof`, and the probe family "single-use values", probed only when the switch is on (additive; an ACL must allow them; written by C4 stage 1) |
| 265 | Diagnostics: the metric `halcyon.websession.calls`; the existing redaction rules already hide the new secret shapes and the hostile-input tests carry a line for each (additive; written by C4 stage 1) |
| 266 | Grid pages: `POST /session`, `GET /account` and `POST /account/sign-out` (the host's `Session` kind of exempt route; the viewer's post and its answers, the account page, the plain page, sign-out; additive; written by C4 stage 2) |
| 267 | Grid pages: the cookie `halcyon_session` (`Set-Cookie: halcyon_session=<value>; Path=/; Secure; HttpOnly; SameSite=Strict`, the only `Set-Cookie` of the answer; without `Secure` only on an `http` address; additive; written by C4 stage 2) |
| 268 | Grid pages: a one-second memory of unknown cookies, a cost brake and not state (additive; written by C4 stage 2) |
| 269 | Grid pages: the account page's forms that change something, `POST /account/password`, `/account/terms`, `/account/invites`, `/account/invites/revoke` and `/account/invites/clear`, and the page's terms and codes sections (additive; written by C4 stage 3) |
| 270 | User server: the account service routes `account/password`, `account/terms` and `account/invites`, registered with the browser session, taking the resident from the session value and asking the password again through the login's gate and throttle (additive; written by C4 stage 3) |
| 271 | A password changed on the account page clears the web login key and ends every browser session of the account, the one that changed it too (changed behaviour of the new route; written by C4 stage 3) |
| 272 | `grid init` refuses a region address under the public address as well as one equal to it (changed behaviour of a tool; written by C4 stage 3) |
| 273 | Simulator: the start-up warning about a region on the pages' host also fires for a sub-domain (additive; written by C4 stage 3) |
| 274 | LSL: `llGetHTTPHeader(id, "cookie")` no longer holds the pair `halcyon_session` (changed behaviour, deliberately; question 4, answered yes; written by C4 stage 3) |
| 275 | Grid pages: `POST /session` refuses a request that carries an `Origin` or any `Sec-Fetch-` header (changed behaviour of the new route; written by the C4 security-review fixes) |
| 276 | User server: a browser session ends when the account's password changes, and is never made for a blocked or deleted account (changed behaviour of the new routes; written by the C4 security-review fixes) |
| 277 | User server: a start with `[WebSession] enabled` off raises the browser sessions' generation, so a switch turned off and on again brings no session back; a region found on the pages' host ends sessions (changed behaviour; written by the C4 security-review fixes) |
| 278 | User server: a second post of a sign-in token is logged, and the replay path cannot leave a session behind; ending an account's sessions keeps the index key (changed behaviour; written by the C4 security-review fixes) |
| 279 | User server: the password the account page asks again is counted per account, and a throttle that cannot count fails closed (changed behaviour of the new routes; written by the C4 security-review fixes) |
| 280 | Account service: `session/exchange` takes the visitor's address and limits refused exchanges per address (changed contract of the new route; written by the C4 security-review fixes) |
| 281 | Grid pages and account service: accepting the terms names the version that was shown; a changed version answers `stale` (changed contract of the new routes; written by the C4 security-review fixes) |
| 282 | Grid pages: two start-up and run-time warnings about the channel and the proxies (additive; written by the C4 security-review fixes) |
| 283 | User server: the same-host test for the pages' host reads every way of writing a host (changed behaviour; written by the C4 security-review fixes) |
| 286 | Stored: core upgrade 25, the tables `account_two_factor`, `account_recovery_codes` and `account_remembered_computers` (additive; a website toolkit does not know them; written by C5 stage 1) |
| 287 | Configuration: `[TwoFactor] enabled`, `secret_key_file`, `secret_key_previous_file` and `remember_days`, and the environment variables `HALCYON__TWOFACTOR__SECRET_KEY` and `HALCYON__TWOFACTOR__SECRET_KEY_PREVIOUS` (additive; off; with `enabled` and no valid key the user server does not start; written by C5 stage 1) |
| 288 | User server: the account service route `account/two-factor`, and `account/password` asks a code of an account that has two-factor login on (additive; changed contract of the 10.1.0 route for such an account only; written by C5 stage 1) |
| 289 | Admin API and `halcyon-admin`: `GET` and `DELETE /v1/users/{id}/two-factor`, `DELETE /v1/users/{id}/remembered-computers` and the commands `user two-factor`, `user reset-two-factor` and `user forget-computers` (additive; written by C5 stage 1) |
| 290 | Diagnostics: the log stream redacts a two-factor code, a recovery code and the key an authenticator is given (additive; written by C5 stage 1) |
| 291 | Tooling: `grid init` writes `TWO_FACTOR_KEY` and sets it on the user server only; the Compose files carry `HALCYON_TWO_FACTOR_KEY` with no default (additive; written by C5 stage 1) |
| 292 | Shared store: the counters `twofactor:pair:...` and `twofactor:account:...` in the existing `throttle` namespace (additive; written by C5 stage 1) |
| 295 | Login: may answer `mfa_challenge`, `mfa_locked` and `mfa_unavailable`, reads `token`, `mfa_hash` and `mac`, and a success after a code may carry `mfa_hash` (new behaviour, only for an account that turned two-factor login on; written by C5 stage 2) |
| 296 | Login: the terms acceptance is recorded and the former session ended after the second factor, not after the password (changed order, only for an account with two-factor login on; written by C5 stage 2) |
| 297 | Login: a web login key is refused for an account with two-factor login on (changed behaviour, deliberately; written by C5 stage 2) |
| 298 | Admin API and `halcyon-admin`: `code` and `second_factor_required` at `POST /v1/auth/login`, and `halcyon-admin login --code-env`, `--code-file` and the prompt (additive; written by C5 stage 2) |
| 299 | Admin API and `halcyon-admin`: `POST /v1/users/two-factor/reset-all` and `user reset-all-two-factor` (additive; written by C5 stage 2) |
| 300 | User server: with `[TwoFactor] enabled` off and a confirmed second factor in the database it does not start (changed behaviour, only for a grid that turned the switch off after residents turned it on; written by C5 stage 2) |
| 301 | Diagnostics: the outcomes `second_factor_required`, `second_factor_failed` and `second_factor_locked` of `halcyon.login.attempts` (additive; written by C5 stage 2) |
| 306 | Grid pages: the account page's two-factor forms, `POST /account/two-factor/begin`, `confirm`, `off`, `recovery-codes`, `forget` and `forget-all`, and the section that offers them (additive; only with the browser session and `[TwoFactor] enabled`; no QR code; written by C5 stage 3) |
| 307 | Grid pages: the password form carries a code box for an account that has two-factor login on, and answers `code_required`, `bad_code` and `locked` (additive; the user server's half is row 288; written by C5 stage 3) |
| 308 | Grid pages: every account page view asks the account service the state of two-factor login, and a `404` is read as "not on this grid" (additive; one more call per view; written by C5 stage 3) |
| 309 | Login: a user server with `[TwoFactor] enabled` off reads the number of confirmed second factors at start-up and then at most once a minute, and while it is above zero or cannot be read refuses the login (`mfa_unavailable`) and the admin login (`503`) of an account that has one (changed behaviour, only for a grid that turned the switch off after residents turned it on; written by the C5 security-review fixes) |
| 310 | Login: a recovery code is accepted while the second factor is locked and is counted when wrong, the lock level falls one step after each 24 hours without a wrong code, and ten wrong answers in 24 hours lock the account as ten in an hour do, with one more counter, `twofactor:day:<hash of the account>`, in the existing `throttle` namespace (changed behaviour; written by the C5 security-review fixes) |
| 311 | Login: a `mfa_hash` that is not one of the account's computers, or is one for another machine, is counted as a wrong code and logged once with no value (changed behaviour; written by the C5 security-review fixes) |
| 312 | User server and grid pages: turning two-factor login on ends the account's other browser sessions and every admin API token, and the page that shows the recovery codes says so (changed behaviour of the new route; written by the C5 security-review fixes) |
| 313 | Login: the user server's old web login page stores no web login key for an account with a second factor (changed behaviour; written by the C5 security-review fixes) |
| 314 | User server and admin API: a password change forgets the account's remembered computers, the operator's reset also logs the viewer off, and the reset answers carry `note` (changed behaviour; an added field; written by the C5 security-review fixes) |
| 315 | Stored: core upgrade 26, the column `account_recovery_codes.key_id`; the account service's `account/two-factor` status carries `recovery_codes_lost` when it is above zero, and the account page says such codes can no longer be used instead of counting them (additive; written by the C5 security-review fixes) |
| 316 | Diagnostics: no web login key is written to a log, and the debug dump of a request body redacts `token`, `mfa_hash`, `passwd` and `web_login_key` (changed behaviour; written by the C5 security-review fixes) |
| 317 | Grid info: `password` is published when the feature is on and the key is not set (additive; the `register` half was written by C1 stage 2, row 220) |
| 318 | Stored: the core table the later stages add (additive; a website toolkit does not know it; the two tables of the invitation codes are row 227, the table of the approval queue is row 237, the table of terms is row 253 and the three of two-factor login are row 286) |
| 319 | Admin API: the routes the later stages add (the invitation code routes and the scopes `signup:read` and `signup:write` are row 228, the approval queue routes are row 238, the terms routes are row 259, the two-factor routes are row 289 and the reset of every second factor is row 299) (additive) |
| 320 | Grid pages: the later path `/password-reset` (`/signup/status` is row 240, `/session`, `/account` and `/account/sign-out` are row 266 and the account page's forms are row 269) that takes `POST` and sets a cookie (additive) |
| 321 | Configuration: `[PasswordReset]` (additive; off; `[TwoFactor]` is row 287) |
| 322 | Shared store: the key namespaces the later stages add for the user server (additive; an ACL must allow them; the counters of two-factor login are row 292) |

### What the upgrade guide gains

One item under "10.1.0: the items", "Getting in: sign-up, terms, password reset, the signed-in browser and two-factor login are new, and all are off", saying: run the core upgrades; nothing changes until a switch is set; set one only when every user server and grid pages copy runs 10.1; the account service token and the two-factor key are new secrets that `grid init` writes on a new grid and that an existing grid makes by hand (the commands); the new scopes reach nobody until the `administrator` template is applied again; the browser session needs `https`, no region on the pages' name or under it, and no web profile address; what a website toolkit grid should know (decision 19). The release notes get the paragraph of decision 19 under "While regions of the previous minor still run".

### Documents each item keeps in step

`docs/configuration.md` (the new sections), `docs/admin-api.md` and `docs/admin-cli.md` (routes, scopes, commands), `docs/grid-pages.md` (the new paths; "What is not recorded" is no longer "nothing"), `docs/service-host.md` (the two new kinds of route), `docs/security.md` (a chapter for getting in; the regions' host rule tightened), `docs/scaling.md`, `docs/database.md`, `docs/metrics.md`, `docs/grid-features.md` (rows 2, 4 and 9), `docs/viewer-validation.md` (the owner's checks), `docs/setting-up-a-grid.md`, `docs/compatibility.md`, `docs/upgrading.md`, the release notes, and a new `docs/getting-in.md` that an operator reads first.

### Known limits

- **A viewer built without support for other grids shows its own terms page** in the terms dialog, whatever the grid sends. Sign-up's terms box does not have this limit.
- **The challenge dialog names Second Life's support address** (decision 12.10).
- **The "Remember this computer" box appears only when the viewer remembers the user name.**
- **`open` sign-up has no test for a human.**
- **An applicant must come back** to learn the answer: there is no channel to tell them.
- **A browser session lasts at most `max_hours`**; a viewer that stays logged in longer is signed out of the pages until its next login, because a viewer asks for a sign-in token only at login.
- **The QR code** depends on a check at build time: QRCoder (MIT; 1.9.0 published 2026-11-19; its repository is not archived) may be used for its SVG renderer only if adding it brings no `System.Drawing.Common` into the build (AGENTS.md rule 8). If it does, the key is shown as text and a link, and a QR code waits.

### The build

Five items, C1 to C5 of handoff brief 123, each test first, with a fresh-context security review of C1, C3, C4 and C5. C1's first stage builds the account service channel and the public-form route, which C3, C4 and C5's page stand on. C5's login half needs none of the others; its page needs C4.

## Questions for the owner

**Answered by the owner (2026-12-08):** the recommendations, except as follows.

- **Question 3, the old web login page:** the throttle, and clearing the web login key on every password change, land **in 10.1** (not as a 10.0.x patch), together with refusing the key for accounts with two-factor login. The page is **deprecated in 10.1** (the upgrade guide and the release notes say so) and is removed in 11.0.
- **Invite codes** (not one of the questions): a lifetime of one week by default, chosen per code from one hour to none (5.2); a code's maker revokes it one at a time; administrators retire live codes and clear ended ones (used ones included) in bulk (5.5, decision 14); a code may have unlimited uses (5.2).

The questions as put:

1. **Email as a reset channel?** Recommended: **no, not in 10.1.** The addresses in `users` were never verified, so mailing a reset to one is a way to take an account over, and verifying them needs mail too; the only mail settings Halcyon has are the regions' `llEmail` ones. The operator's one-time code needs nothing new. `channels` is a list so that `"email"` can join later.
2. **What the terms dialog is sent on an `https` grid.** The viewer shows the terms page in its dialog only when the message contains `http://`. Recommended: **send the page's address with `#http://` after it** (decision 8.5): the resident sees the real page, and the fragment does nothing anywhere. The alternatives: send plain text (the viewer shows it as one unwrapped block, and drops its line breaks), or require a plain-HTTP address that redirects (the proxy tier publishes no port 80). Also recommended, outside 10.1: offer Firestorm the two small fixes (accept `https://` in the terms dialog; a challenge text for other grids that does not name Second Life's support).
3. **The old web login page.** The user server's `/login` page checks a password with no throttle and hands out a web login key that works as a password for ever ("Found in passing"). Recommended: **throttle it and clear the key on every password change as a 10.0.x patch; refuse the key for accounts with two-factor login in 10.1 (decision 12.9); remove the page and the key in 11.0.** No stock viewer has used them since 2010 (the owner's note of 2026-12-06).
4. **Remove the session cookie from what an HTTP-in script is given?** One line in the region: the pair `halcyon_session=...` is dropped from the `cookie` header before a script sees the headers; other cookies stay. Recommended: **yes**, as a second lock behind the host guard. It changes what `llGetHTTPHeader` returns for that one name, so it is the owner's call (AGENTS.md rule 6).
5. **May a grid let residents hand out invite codes at all?** The design has it as a setting that is 0 by default (decision 5.4). Recommended: **keep it, off.** If the owner would rather not have resident invites in 10.1, the page and the setting drop out of C4 and nothing else changes.

## Found in passing (by reading; none run, none changed)

- **The user server's `/login` page checks passwords with no throttle and no gate.** `LoginService.ProcessHTMLLogin` (`src/Halcyon.Framework/Communications/Services/LoginService.cs` 736 to 834, registered in `UserLoginService.RegisterHandlers`, `src/Halcyon.UserServer/Modules/UserLoginService.cs` 134) calls `AuthenticateUser(user, password)` at line 801 directly: no `ThrottleAttempt`, no `LoginGate`. The proxy tier routes `/login/*` to the user server, so the page is reachable from outside. A 10.0.x patch candidate. **The owner decided (2026-12-08) that it lands in 10.1, not as a 10.0.x patch; built by C3 stage 0 (rows 249 to 251):** the page now takes the gate and the throttle of the viewer's login (the same counters) before the password is checked, counted by the account and the address the HTTP server resolved, and a try over a limit is answered as a wrong password is, after the time of a check.
- **A web login key is a second password that never ends.** The same page stores a key (`StoreWebLoginKey`, line 808) that `login_to_simulator` takes in place of a password (lines 289 and 717 to 730, compared at 992). Nothing clears it after use, it has no time, and `MySQLAdminAccounts.SetPassword` (`src/Halcyon.Framework/Data/MySQL/MySQLAdminAccounts.cs` 373) does not touch the column: a key made before a password reset still logs in after it. **Built by C3 stage 0 (rows 250 and 251):** every writer of a password clears the key in the same statement (the admin API's store and `SetUserPassword`, which the console uses), the login compares the key with the stored column and not with the cached profile it was handed (a forced refresh renews only the session, so the cached copy could hold a key for minutes after a change), and a profile saved whole from an older copy no longer writes the key back. The page and the key are deprecated in 10.1 and removed in 11.0.
- **A right password alone ends the account's live session** (`LoginService.cs` 461 and 464), before anything else is checked. That is today's design; decision 13.4 moves the second factor in front of it.
- **Every refusal but two answers the reason `key`** (`LoginResponse.cs` 212 to 269 and 293 to 301), including "the login server is busy" and "too many attempts". As read, a viewer forgets the stored password on `key`, so a busy server makes residents type their password again. Not changed here.
- **A script's HTTP-in handler is given every request header, `Cookie` included** (`src/Halcyon.Region/CoreModules/Scripting/LSLHttp/UrlModule.cs` 507). Harmless while nothing on a region's host sets a cookie; decision 10.8 and question 4 are about keeping it so.
- **`docs/security.md` allows the regions on a sub-domain of the grid's name** ("The regions are on a host of their own"). For the session cookie that may not be separate enough (decision 10.8).

## Evidence

- Halcyon's code at `3e6a089a`: `LoginService`, `LoginResponse`, `UserLoginService`, `AccountRoutes`, `AccountRules`, `NameGuard`, `LoginThrottle`, `LoginGate`, `MySQLAdminAccounts`, `PasswordVerifier`, `SharedKeys`, `GridPagesService`, `UrlModule`, the proxy table and core upgrades 13 and 20; `docs/grid-pages.md`, `docs/service-host.md`, `docs/security.md`, `docs/configuration.md`.
- Firestorm's source on its 7.3 line, read on 2026-12-08, by the functions named in "What the viewer does". Nothing was run in a viewer.
- RFC 6238 (time-based codes) and RFC 4226 (the key length and the code it builds on).
- The NuGet gallery's page for QRCoder, read on 2026-12-08, for its dates, licence and dependencies.
- No claim is made here about what Second Life's own servers do.
