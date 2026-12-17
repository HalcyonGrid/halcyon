# The grid's pages: splash, terms, about, help, destinations, status, sign-up and the signed-in browser

A grid with no website toolkit still has a login-screen splash, terms of service, an about and a help page, a destination list and a grid status. They are
served by one small process, `Halcyon.GridPages` (`src/Halcyon.GridPages/`, ADR 0033 point 4; its configuration section is `[GridPages]`, its image
`halcyon-gridpages`, and `GridPagesService.LogTag` is the one string that holds its name in a log line). It is built on the shared service host
([service-host.md](service-host.md)), writes nothing to anyone's data, and is **not** a section of the user server. A grid that does not want it does not start it.

**Scaling: `stateless`** (ADR 0032, AGENTS.md rule 13). The process has no state of its own. Content is configuration, a folder every copy mounts, read through
a per-copy cache whose bound is `cache_seconds` (10): an edit is seen by every copy within that time. The status is worked out on request from the
services' own health endpoints and held per copy for at most `status_cache_seconds` (10). There is no timer and no job, so nothing has to run once. Every
address it hands anyone is relative or comes from a configured `public_url`. SIGTERM turns readiness to `503` first. Any number of copies behind a balancer
give the answers one copy would, within those two bounds. **Sign-up is stateless too** (below): the form token is worked out from a cookie and a key every copy shares, so any copy
verifies what any other issued. **So is the signed-in browser** (below): each page asks the login service about the session, and the one thing a copy remembers, for one second, is the hash of a cookie the service has just not known, which is a cost brake and not state a request depends on.

## What a viewer is told, and by whom

A viewer learns the grid's pages from two places, and **neither has a built-in page** without this process:

- **`get_grid_info`**, answered by the user server from `[GridInfo]` (it reports `mode: grid`; a region's own port does not answer it). The keys a viewer reads are `welcome` (the
  login-screen splash), `about`, `help`, `tos` and `gridstatus`. With `[GridPages] public_url` set each of those the grid did not set itself is filled in with
  the process's page; **a key the operator set always wins** ("a URL setting hosts it elsewhere", ADR 0033 point 6), even an empty one. `register` and
  `password` are not published: there are no such pages.
- **`SimulatorFeatures`**, a capability each region offers (`OpenSimExtras`). `destination-guide-url` is `<public_url>/destinations` unless
  `[SimulatorFeatures] DestinationGuideURI` is set.

How the keys and `public_url` are read is in [configuration.md](configuration.md) (`[GridInfo]` and `[GridPages]`). The user server logs one line for each key it
kept ("`[GridInfo] welcome is set, so the grid pages' splash is not published.`"), and with no `public_url` and some page key unset, one warning that names the
setting. **What a viewer does with each address has not been checked in a viewer** (the viewer checks are in [viewer-validation.md](viewer-validation.md)).

## The routes

Six paths are public pages: no token, no cookie, no CORS header, no redirect, no use of the query string. Only `GET` and `HEAD`. (`/signup`, `/signup/status` and `/password-reset` are forms, below.) A request never names a file: the names are a
fixed list. The host exempts exactly these six routes from its region token, **as the router decides**: `/Terms`, `/TERMS/` and `/terms/` reach the terms page as `/terms` does, because routing ignores case and a trailing slash, and a path that is not clean (`//terms`, `/terms;x`, an encoded `?`) is not served ("Routes that need no token" in [service-host.md](service-host.md)). Every other method on these paths is the host's one `401`. The one other route, `/gridpages/v1/service`, needs the token, in every spelling routing accepts.

**An unknown page or file is a `404`** (the owner's decision of 2026-12-16: a `404` for all unknown pages and files; [row 369](compatibility.md)). A request that matches no route (`/favicon.ico`, `/robots.txt`, a mistyped address, any method) is answered by a plain page, `Page not found`, in the layout of the other pages: no token is asked, nothing is logged for it (no line per request, and not the region-token warning, which is for a token that was wrong), and the page says nothing of the request, no path and no query. It carries the security headers of the form pages (`X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: same-origin`, the `no script` policy), no cookie, and `Cache-Control: public, max-age=60` (the same page for everyone), and its links to the six pages climb from the path that was asked for. A path that matches a route which needs the token (`/gridpages/v1/service`) is still the `401`, however it is typed. The pages serve no favicon and no `robots.txt`.

| Path | What | Cache |
| --- | --- | --- |
| `GET /splash`, `/terms`, `/about`, `/help`, `/destinations` | The page, as HTML (`text/html; charset=utf-8`). **These paths are URLs in other people's `[GridInfo]` and keep their names for ever**: a change is a breaking change with a release note. | `public, max-age=60` |
| `GET /status` | The grid status as a short HTML page | `public, max-age=5` |
| `GET /gridpages/v1/service` | `{"service":"grid-pages","contract":1}`. **The one route behind the region token** (`Authorization: Bearer`), which the host requires of every service. | none |

Every page also carries `X-Content-Type-Options: nosniff`. A page built in the grid's own layout carries `Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; img-src data:`;
a full document the operator wrote is served as written, with no policy. The service route's JSON is versioned from its first release (ADR 0029 point 5); a golden file,
`tests/Halcyon.GridPages.Tests/Contract/service.json`, pins it. Its path is `/gridpages/v1/service` and not `/v1/service` because the host reserves `/v1` for the admin API
and refuses to exempt it. No other path of this process speaks JSON.

There is no `GET /` index: the host's contract proves that `/` needs a token, so the process exempts the named pages only.

## Sign-up: `/signup`

The seventh public path is a **form** (an eighth, `/signup/status`, comes with the approval queue and is described at the end of this section), the first one a stranger posts to (ADR 0051, brief 123 item C1; the whole route is described in [getting-in.md](getting-in.md)). The host exempts it as a
`PublicForm` ("Routes that need no token" in [service-host.md](service-host.md)): `GET`, `HEAD` and `POST`, by exact path, and a `POST` is bounded at 16 KiB and must be `application/x-www-form-urlencoded`
before the page sees a byte (`413`, `415`). The six pages above stay exactly as they were. The process **decides nothing about accounts**: it asks the user server's account service
(`POST <account_service_url>/account-service/v1/signup/options`, with `Authorization: Bearer <account_service_token>`) which sign-up modes are in force, and shows what it is told.

- **Closed is one page.** With no `account_service_url` or `account_service_token`, an account service that does not answer within 3 seconds, answers anything but a well-formed `ok` with a list of modes, or says no mode is in force,
  `GET /signup` is `200` with the page "Sign-up is closed." and no cookie. The page is the same whatever the reason, so it does not say which. A call is never retried, and the log says which class of failure it was (a
  timeout, not reachable, a status, an answer it could not read) once a minute, never the secret, the visitor's address or a byte of the answer.
- **The form page** (a mode is in force) sets the form cookie and holds the form token as a hidden field. The cookie is random (32 bytes), for the pages' host only, `HttpOnly` and `SameSite=Strict`; it is named
  `__Host-halcyon_form` and is `Secure` when `public_url` is `https`, and `halcyon_form` with neither on a plain-HTTP grid. With `account_service_url` set and a `public_url` that is not an `https://` address, the process logs one warning at start-up naming the two settings (never their values), since the sign-up cookie then has neither `Secure` nor the `__Host-` prefix. The field is an HMAC of the cookie, the form's name and the hour, under a key derived from
  `account_service_token`: good in the hour it was made and the next, for that form only. The pages keep nothing (AGENTS.md rule 13). Every form page carries `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`,
  `Referrer-Policy: same-origin`, `X-Frame-Options: DENY` and `Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; img-src data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'`, and has no script.
  The form's `action` is relative, so it works wherever a proxy serves the process. The query string is never read.
- **A post is refused unless it proves itself.** One `400` page ("That form could not be checked. Open the page again and try once more."), with no cookie, nothing echoed and no call to the account service, for every one of: a
  missing or foreign `Origin` (a form post always has one; with `public_url` set it must be that address, otherwise the host the request was addressed to), a `Sec-Fetch-Site` that is not `same-origin`, no cookie, no field or more
  than one, a field that is not the one this cookie and this form and this hour give. The cookie of one browser with the field of another is refused, and the field of one form is no good for another.
  **The policy is `same-origin`, not `no-referrer`, on purpose.** A browser sends `Origin: null` on a post whose referrer policy is `no-referrer`, even to the page's own site (the Fetch standard, "append a request Origin header"), and the pages refuse a null `Origin`, so under `no-referrer` no real browser could post any form. Under `same-origin` a post to this site carries its real `Origin`, a post from another site still carries `null` and is refused, and no `Referer` goes to another site; a `Referer` to this site holds a page's path and nothing else (no address of these pages carries a value, and the query string is never read). A test fails if a form page is ever sent with a policy under which a browser posts `Origin: null` to its own site.
- **The operator's log says why.** The visitor is shown the one sentence whatever was wrong; the log (`[GRID PAGES] [GridPages] A sign-up form post was refused (origin_null): ...`, Info) names the form (sign-up, sign-up status, password reset, account, sign-out) and the check that failed: `no_form_tokens` (no account service, so no key), `no_form_cookie`, `form_unreadable`, `form_token_mismatch` (missing, sent twice or not matching the cookie), `anti_forgery_mismatch` (the account forms), `field_sent_twice`, `origin_missing`, `origin_null`, `origin_malformed`, `origin_other_site` (not the address in `public_url`, or the host the pages were reached at when it is unset: the usual cause of every post failing behind a proxy that rewrites `Host`) and `fetch_site_not_same_origin`. It never holds a value the visitor sent, and a form and reason are logged at most once a minute, so a flood fills nothing.
- **The form (open sign-up).** Three fields and the token: `name` (required: one field, below), `password` and `password2` (both `type=password`, `autocomplete="new-password"`), and, when `invite` is the only mode in force, a fourth, `code` (asked for whenever `invite` is a mode and required only when it is the only one; `autocomplete="off"`, never filled in again after a refusal and never put in a URL). A field
  sent twice is the same plain `400` page and nobody is asked. Two passwords that differ are answered by the page itself ("The two passwords are not the same.") with the form again; the only other thing checked here is the **length of each field, before anything is forwarded**: a name over 64 characters, a password or a code over 256 (and, on the apply form, a note over 2,000) gets the form's own sentence for that field (the name, password or code sentence below; "The note is too long: 2,000 characters at most.") and the account service is not asked, so nothing a stranger sends can make the pages log a failure to reach it; the status form's code over 256 is the not-approved sentence. Nothing else is checked
  here. A good post goes to `signup/create` (`POST <account_service_url>/account-service/v1/signup/create`, JSON `address`, `first`, `last`, `password`, no retry, the same 3 seconds) and the answer is one of a fixed
  list, each with one sentence: `created` (a page naming the account as stored, escaped, and saying to log in with the viewer), `closed` ("Sign-up is closed."), `busy` ("Sign-up is busy. Try again later."),
  `name_unavailable` ("That name is not available."), `bad_code` ("That invitation code is not valid."), `bad_first_name` and `bad_last_name` (one sentence between them, about the name), and `bad_password` (the rule, in one sentence). A refusal is `200` with the sentence above the form and **a fresh cookie
  and token**; the names are not filled in again and the password never is. Any other answer, a status but `200`, a timeout or an unreachable service is `503` with "Sign-up is not available right now. Try again
  later.", whatever the cause. The password, a name or a code is never logged.

- **One name field, read as the viewer's login reads it** (ADR 0051 decision 4.3 as amended on 2026-12-16, brief 123 item C7). Every form that asks for an account's name, sign-up and its application form, `/password-reset` and `/account/sign-in`, has one text field, `name` ("Name"), as the viewer's login screen has, and not a first and a last name field; the approved-application form carries the name in one hidden `name` field. What is typed is read by `AccountRules.TryReadTypedName` in the framework (the pages' `NameField` calls it): the text is composed (NFC), trimmed, and a run of white space inside is one space; `First Last` and `First.Last` are two names, split at the first space or dot; **one word is a single-name account**, whose last name is `Resident` (`AccountRules.StoredLastName`, the one place that rule lives, which the login and `SplitUserName` use too); `_` is no separator (Firestorm takes it only for Second Life, and `Jane_Doe` is a name), an `@` anywhere is no name (there is no federation, so nothing from an `@` on is dropped), and a third word, an empty first or last name, a control character and a text of more than 256 characters are no name. A part of more than 64 characters is no name either (the pages' own bound, as before). Whether a name may be made (the character profile, reserved and look-alike names) is the account service's and unchanged. The pages still send `first` and `last` to the account service, so its contract does not change. A text that is no name gets the form's own sentence with nobody asked (sign-up and the application: "The name must be one word, or a first and a last name with a space or a dot between them, each of 1 to 32 letters, marks or digits."; the sign-in page and password reset: their one refusal sentence, as for any wrong name).
- **Links and redirects are right for the page's depth** (brief 123 item C7). The pages write their relative links and form targets from the pages' root (`account/sign-in`, `terms`), and the response climbs from the path **as asked** (`PageLayout.Up`, applied by `PageLayout.Document`): nothing for `/signup`, `../` for `/account/sign-in`, `/signup/status` and for `/signup/`, `../../` for `/account/sign-in/`. The same climb is put in front of every `Location` of a redirect, so a post to `/account/sign-in/` returns to `/account`, not to `/account/account`. A target that already climbs is left alone.
- **The terms box** (ADR 0051 decision 8.3, brief 123 item C2). While `signup/options` says `terms` is true (the user server's `[Terms] require` holds `signup`) the sign-up form, and the form that finishes an approved application, has one more field: a check box `agree_to_terms` (value `1`, never ticked for the visitor) with a label that links to the terms page (`terms`, a sibling of `/signup`; `../terms` from `/signup/status`). A post that has it ticked sends `"agree_to_terms": true` to `signup/create`; one that has not sends nothing, and the account service answers `terms_required`, which shows the form again with one sentence ("To make an account you need to agree to the terms.") and a fresh cookie and token. Only the value `1` the form's own box sends counts as ticked; the field sent twice is the same plain `400` page. Without `terms` in the options the form is the one above and no field is added.

- **Approval** (ADR 0051 decision 6, brief 123 item C1 stage 4). While `approval` is a mode the page holds a second form beside the sign-up form (or alone): `name`, an optional `note` (a `textarea` of at most 500 characters, asked for unless `signup/options` says `ask_note` is false) and a hidden `step` of `apply`; **no password**. It posts to `signup/apply` and the answer is `applied` (a page, never stored and setting no cookie, that shows the **application code once**, how many days the application waits and a link to `signup/status`), or a refusal with its one sentence above the form again: `name_unavailable`, `bad_first_name`, `bad_last_name`, `busy`, `full` ("Applications are closed for now. Try again later.") or `closed`. A code the account service sends that does not have the shape of a code is not shown: the page says it is not available. `/signup/status` is a public form of its own (`GET`, `HEAD`, `POST`, an exact path, a form token of its own: the token of one form proves nothing for another) that asks for the code (`autocomplete="off"`, never filled in, never taken from a query) and asks `signup/status`. Its answers: **waiting** ("Your application is still waiting for an operator."); **not approved**, one sentence for a rejected, a lapsed, a withdrawn and an unknown code alike ("That application code cannot be used."); `busy`; `closed`; and **approved**, which shows the name and the **rest of the sign-up form**: hidden `step` of `finish`, the code, the name, and the password twice, posted to `/signup` with the cookie and token of the sign-up form. That post goes to `signup/create` with the code. A mistyped password shows the approved form again without asking for the code; a name taken since the approval says "That name is no longer available, so the application is over. You can apply again with another name." and shows the apply form; a code that no longer works is the not-approved sentence. The only place a posted value comes back is the hidden fields of the approved form (the code and the name, escaped, to the visitor who posted them); the password never does, and nothing a visitor typed is logged.

The visitor's address, which the account service counts its limits under, is the TCP peer, or the client a proxy in `trusted_proxies` wrote into `X-Forwarded-For` (the same rule as the user server's; a header from anyone else is
not believed, and a listed proxy that named no client counts under `255.255.255.255`).

## Password reset: `/password-reset`

A third public form, on one more exact path, (ADR 0051 decision 9, brief 123 item C3 stage 2; the operator's steps are in [getting-in.md](getting-in.md#password-reset)): where a resident who was given a code by an operator sets a new password. The host exempts it as a `PublicForm`, like `/signup`; the six pages above stay exactly as they were. The process decides nothing about accounts: every answer is the user server's, from `POST <account_service_url>/account-service/v1/password-reset/redeem`.

- **Off is one page.** The user server has no options route for this feature, so the page asks `password-reset/redeem` a question with **no fields**: an answer of `400` (the route is there and does nothing, and does not count the call) is "on"; the server's own `404` (no `[PasswordReset] channels`, so no route) is "off". "Off", no `account_service_url` or `account_service_token`, a timeout, a `401`, a `500` or any other answer: `GET /password-reset` is `200` with "Password reset is closed.", no cookie and no form, the same page whatever the reason. The log names the class of a failure to ask (never the secret or an address) once a minute; a plain `404` is not a failure.
- **The form page** sets the form cookie and holds the form token, as the sign-up form does (the cookie `halcyon_form`, or `__Host-halcyon_form` with `Secure` when `public_url` is `https`; the field is an HMAC of the cookie, **this form's name, `password-reset`**, and the hour, so another form's field is no good here), with the headers of ADR 4.7 and no script. The fields are `name` (one field, as sign-up's), `code`, `password` and `password2` (both `type=password`, `autocomplete="new-password"`). A `POST` that does not prove itself (no cookie or field, a field twice, a field that is not this cookie's and this form's and this hour's, a missing or foreign `Origin`, a `Sec-Fetch-Site` that is not `same-origin`) is the one plain `400` page with nobody asked. A field sent twice is the same.
- **What the page decides itself, before any call**: a name over 64 characters or a code over 256 gets the sentence of a name and code that cannot be used (it cannot be anyone's), a password over 256 the password sentence, and two passwords that differ "The two passwords are not the same." The query string is never read and the form is never filled in again.
- **One sentence for each answer of `redeem`**, each a `200` with the form again, a fresh cookie and token and nothing filled in, except as noted: `refused` ("That name and code cannot be used.": an unknown name, a wrong, ended or missing code, a blocked account, a try over the address's limit and a code whose operator may no longer take the account over alike, so two refused tries are the same page but for the token), `bad_new_password` (the password rule: "The password must be 8 to 128 characters, with no control character."), `busy` ("Password reset is busy. Try again later."), the `404` ("Password reset is closed.", no form), and every other answer, a status but `200`, a word that is not the contract's, a timeout or an unreachable service: `503` "Password reset is not available right now. Try again later.", whatever the cause. `ok` is a `200` page that says the password is changed, to log in with it, and that a code will still be asked for if the account uses two-factor login; it names nobody and sets no cookie. A `POST` is never retried (3 seconds).
- **Nothing a stranger typed is logged, shown again or kept**: not the name, the code, the password or the address. The new password goes to the user server and nowhere else, so the operator never sees it.

## The signed-in built-in browser: `/session`, `/account` and `/account/sign-out`

One more path, `/account/sign-in`, signs a visitor in from any browser ([below](#signing-in-on-the-page-accountsign-in)). Eight more paths are `Session` routes of the host (three below, and the five forms of the account page after them) ("Routes that need no token" in [service-host.md](service-host.md)), by exact path (ADR 0051 decisions 10 and 11, brief 123 item C4 stage 2; [getting-in.md](getting-in.md) says how an operator turns the switch on). They are only ever signed in for a viewer whose login answer carried `openid_url` and `openid_token`, which needs `[WebSession] enabled` on the user server; with the switch off nothing posts to `/session` and every visitor of `/account` is the plain page. A visitor with **no usable cookie is never refused**: the host lets a `GET` through whatever it carries, and the page answers it.

| Path | What |
| --- | --- |
| `POST /session` | What a viewer posts after it logs in (`GET` and `HEAD` are a short page that says to use the viewer). The body is the `openid_token` string as the login answer gave it (`token=` and 43 characters) with the form content type, from the viewer's own HTTP stack: **no `Origin`, no cookie, no form token** (a viewer sends none), so this is the one form that is not checked for the pages' own origin; it is checked the other way round: a request that carries an `Origin` or any `Sec-Fetch-` header is a browser, not the viewer, and is answered `400` with no cookie and without the account service being asked (this stops another site making a visitor's browser post an attacker's token). A refused exchange is counted per visitor address, 30 in 10 minutes. The body must be exactly that, one field `token` of the right shape, or the account service is not asked. The pages send the 43 characters to `session/exchange`, which reads and deletes the token in one step. A session is `200` with **exactly one `Set-Cookie`**; a token that cannot be used (unknown, used, old, its login session over, a body of the wrong shape, no account service configured) is `400`, and an account service that cannot be asked (or says its store is away) is `503`; both with no cookie and **an empty body**, so the answer says nothing to a guesser. |
| `GET /account` (and `HEAD`) | With a session: "You are signed in as" the resident's name (the first name alone for a single-name account), the account's terms, a form to change the password, the resident's invitation codes (only while the account service says residents' codes are served), the sign-out button and a line that says what it does ([the forms](#the-account-pages-forms-that-change-something) are below). With none, whatever the reason: no cookie, a cookie of the wrong shape or named twice, one the account service does not know, an account service that cannot be asked, one page, **`200`**, the same bytes every time: "This page is for residents who are signed in. Log in to the grid with your viewer and open this page in the viewer's built-in browser." It has no form and never asks for a password, whatever the reason: there is no web login. A `HEAD` asks nobody. The query string is never read. |
| `POST /account/sign-out` | "Sign out of this browser": the one change that asks for **no password**. It does nothing unless the post came from this site (`Origin` the pages' own, as for sign-up; a `Sec-Fetch-Site` that is there says `same-origin`) **and** carries the session's anti-forgery value. A post that fails either check is one `400` page ("That form could not be checked. Open the page again and try once more."), sets nothing and asks the account service nothing (the origin is checked first); a post from a visitor with no session is the plain page. A good one calls `session/end`, sends the cookie again empty with `Max-Age=0`, and answers `303` to `../account`, which is now the plain page. If the account service cannot be asked, it is `503` with a sentence and the session is not reported ended. A `GET` to the address changes nothing and is a `303` to `../account`. |

**The cookie.** `Set-Cookie: halcyon_session=<43 characters>; Path=/; Secure; HttpOnly; SameSite=Strict`, as the only `Set-Cookie` header of the answer, and without `Secure` only when `[GridPages] public_url` is an `http://` address. The value is 32 random bytes the login service made; the pages never choose or store it. It is read from the request's `Cookie` header only when it is named exactly once and has the shape the login service makes, so a visitor who sends anything else costs no call. A session the sign-in page made has the name `__Host-halcyon_session` on an `https` grid instead (the same attributes, so the browser takes it only over https, host-only, with `Path=/`); the pages read either name, **the `__Host-` one wins** when a request carries both, and sign-out clears whichever the request had. The viewer's token session is always `halcyon_session`. A viewer reads one `Set-Cookie`, takes the name up to the first `=` and the value up to the first `;` (a cookie with no `;` after its value is dropped, which is why the value is followed by one), uses the path `/`, marks the cookie `Secure` and `HttpOnly` itself and carries **no other attribute**: not `SameSite`. So nothing here relies on `SameSite`; the anti-forgery value, the origin check and, from the next stage, the password do the protecting.

**The anti-forgery value** is the one `session/check` returns with the name: 32 random bytes the login service made for this session, put in the sign-out form as a hidden field `anti_forgery` and compared in fixed time. A page that is not the session's own cannot read it.

**What the page holds.** The resident's name and nothing else the resident did not need to see: no account id, no hash, no address, no email, no session value, no script (`Content-Security-Policy` allows none) and no link that carries a value. Every page of these paths carries `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: same-origin`, `X-Frame-Options: DENY` and the policy of the sign-up forms (decision 4.7); the cookie is for the pages' host only.

**The memory of unknown cookies.** Each page asks the account service, every time, so an ended session is the plain page at once and the pages keep no list of sessions. The one memory is a cost brake: a cookie of the right shape that `session/check` has just answered "no session" for is remembered, as its SHA-256, for **one second**, in a table of at most 1,024 entries (a full table remembers nothing more until its entries' second is over, and the next cookies simply cost a call), so a hundred requests with one made-up cookie cost one call a second. A session that is good is never in it; "could not ask" is never in it; and a copy that has not got an entry just asks.

### The account page's forms that change something

ADR 0051 decision 11, brief 123 item C4 stage 3. Five `POST` paths, each a `Session` route by exact path, all built the same way ([row 269](compatibility.md)):

| Path | What it does | After a good post |
| --- | --- | --- |
| `/account/password` | Changes the password: the password again, the new one twice. | `200`, a page that says the password was changed and that every browser of the account was signed out; the cookie is sent empty with `Max-Age=0` |
| `/account/terms` | Accepts the terms in force (shown only while they are not accepted). | `303` to `../account` |
| `/account/invites` | Makes a code: a lifetime (`1 day`, `1 week`, `30 days`, `No end`) and a label. Only while residents' codes are served. | `200`, the account page with the new code, **shown once** |
| `/account/invites/revoke` | Revokes a live or partly used code, by its id (a hidden field of the form beside it). | `303` to `../../account` |
| `/account/invites/clear` | Removes an ended code from the list. | `303` to `../../account` |

A form is handled in this order, and the first failure ends it:

1. **The origin.** The post must come from this site (the `Origin` is the pages' own, as for sign-up, and a `Sec-Fetch-Site` that is there says `same-origin`). Otherwise the one refusal sentence, `400`, and nothing is asked of anyone.
2. **The session.** The cookie must be a session the account service knows; otherwise the plain page, as for any visitor with no session.
3. **The anti-forgery value.** The form must carry the session's `anti_forgery` exactly once, and it is compared in fixed time. Otherwise the refusal sentence, `400`.
4. **The password.** A form with no password, or an empty one, is the account page again with "Type your password to confirm the change.", `200`, and the account service is not asked.
5. **What the page can judge by itself.** A lifetime that is not `none` or a whole number of hours (1 to 999999), an id that is not an id, two new passwords that differ, a field longer than 1,000 characters: the account page with a sentence, `200`, nobody asked.
6. **The account service**, with the session value, the visitor's address and the password, and **no account id**: it finds the resident from the session and checks the password through the login's throttle (so a try over a limit is "not right, or too many tries" like a wrong one). Its answer is one word of a fixed list and each word has one sentence; the word is never shown. A refused change is the account page with the sentence, `200`; an account service that cannot be asked, or answers with anything not on the list, is one `503` sentence that says to try again and never why.

The page holds every form in the same shape: the hidden `anti_forgery` field and a password field that has no `value` attribute, whatever was typed. A password, a code or a session value is never put in a URL, a log line or an error, and the page repeats no field the visitor typed. A `GET` to a change path changes nothing and is a `303` to the account page. The links on the pages a form answers are relative to the form's own address (`../` for `/account/password`, `../../` for the two code paths), because a proxy may serve the pages under a prefix.

### The account page's two-factor forms

ADR 0051 decisions 11 and 12, brief 123 item C5 stage 3 ([rows 306 to 308](compatibility.md)). The section is on `/account` only when the user server has `[TwoFactor] enabled` (the page asks the account service's `account/two-factor` for the state on every view, and a `404` means "not on this grid": no section, no code box, nothing else on the page changes). Six `POST` paths, each a `Session` route by exact path, admitted exactly as the forms above are (origin, session, one anti-forgery value, in that order) and then asked for what the form needs:

| Path | Needs | After a good post |
| --- | --- | --- |
| `/account/two-factor/begin` | the password | `200`, **the one page that shows the key**: as text in groups of four, as an `otpauth://totp/<grid>:<name>?secret=<base 32>&issuer=<grid>` link (the grid's name and the resident's, each percent-encoded), and the form that confirms. `no-store`; no QR code |
| `/account/two-factor/confirm` | a code of the new key; **no password** (nothing is on until the code proves the key) | `200`, the ten recovery codes, once, in groups of four |
| `/account/two-factor/off` | the password and a code (a recovery code does for a code) | `303` to `../../account` |
| `/account/two-factor/recovery-codes` | the password and a code | `200`, ten new recovery codes, once; the old ones no longer work |
| `/account/two-factor/forget` | the password and one computer's id (a hidden field beside it) | `303` |
| `/account/two-factor/forget-all` | the password | `303` |

**Shown once** means: the key and the recovery codes are in the answer to the post that made them and nowhere else. A `GET` to any path is a `303` to the account page with no key; a reload of the key page is a post again, which asks the password and makes a new key (the old begun key is replaced). A confirm with a wrong code answers the account page with a sentence and leaves it off; the account page then says that turning it on is not finished and offers a code box for the same key (which it cannot show again) and a button to start again with a new one. **The password form** (`/account/password`) gains a "current code" box for an account that has it on, and forwards what was typed; `code_required`, `bad_code` and `locked` (with the wait in minutes) are each one sentence. **The remembered computers** are listed by the viewer's name and the day each was remembered and last used, and nothing else: no time of day, no machine value, no hash. What a resident typed (a password, a code) is never repeated, a key or recovery code the account service sends is checked for its shape before it is printed (a key is 16 to 128 capitals and digits 2 to 7, a recovery code 16), and an answer that is not in the contract is one `503` sentence. A form that is not done for want of a password or a code asks the account service nothing, so the disguised-prim case (a click that carries the session's anti-forgery value and nothing else) is refused by the page and would be by the service.

## Signing in on the page: `/account/sign-in`

One more path is a public form of the host, by exact path (`GET`, `HEAD`, `POST`; "Routes that need no token" in [service-host.md](service-host.md); ADR 0051's second note of 2026-12-15, [rows 360 to 366](compatibility.md); [getting-in.md](getting-in.md#signing-in-on-the-page) says how an operator turns it on and what a resident must know). It is the only place on the pages where a password for the account is typed without a session. It needs `[WebSession] sign_in_page` on the user server; the host cannot know the switch (its exemptions are fixed), so with the switch off, or no account service, the path answers one plain `200` page, "Signing in on this page is closed.", with no form and no cookie.

| What | Detail |
| --- | --- |
| `GET /account/sign-in?next=/page` | The form: the name in one field, password, the hidden return path and the form's cookie and token, as the sign-up form has them. A visitor with a good session of either kind is sent on to the return path at once. |
| `POST /account/sign-in` | The password step. The origin, form token and cookie are checked first (a post that fails changes nothing and asks nobody); then the user server's `session/sign-in`. **Good**: the session cookie is set (the attributes of [the cookie](#the-signed-in-built-in-browser-session-account-and-accountsign-out) above; on an `https` grid its name is `__Host-halcyon_session`, with no `Domain`, and on a plain-`http` grid `halcyon_session`) and the answer is `303` to `../<page>`. **A second factor is needed**: the same path answers a second form that carries a single-use step (a hidden field, never the account) and asks for a code or a recovery code; its post is `session/sign-in-code`, and the form reuses the browser's own form cookie because the step is kept for that browser (the user server is sent the SHA-256 of the cookie with both calls). A name, password or code longer than a resident types is refused here, with the same sentence, and the user server is not asked. **Every other answer is one sentence**, "That name, password or code cannot be used.", and the visitor is never told which part was wrong. |

The return path (`next` on the way in, a hidden field after) is looked up in a fixed list of nine pages (`/splash`, `/terms`, `/about`, `/help`, `/destinations`, `/status`, `/signup`, `/password-reset`, `/account`) and is never used or printed as sent: anything else is `/account`, so no address of another site, no `//`, no scheme and no encoded path is ever followed. The redirect is relative, so it holds behind a proxy. The page carries the sign-up forms' headers (`no-store`, `X-Frame-Options: DENY`, `Referrer-Policy: same-origin`, a policy that allows no script). Nothing a visitor typed is shown again, and a password or a code is in no log line, metric tag or URL.

**The layout's line.** While the user server says the page is on, the six pages, the sign-up pages and the password reset page carry in their layout a "Sign in" link (with the page as the return path) or, with a valid cookie of either kind, "Signed in as" the name and a sign-out button. The pages learn the switch from the user server's `session/options` (it names no one), at most once in 15 seconds for each copy and one question at a time, and **an answer that fails is "off" for those 15 seconds**; with the switch off there is no line, and the page is what it was. A request with a session cookie of the right shape that the one-second memory does not hold costs one session check, at most 50 a second for each copy (past that the line is the "Sign in" link, with no question), and none for a second after one that could not be answered. A page with the line is `Cache-Control: public` and `Vary: Cookie` when it names no one, `no-store` when it does. A request with no cookie costs no session check. This is the one cost of the feature on a grid that has not turned it on: with the account service configured and `[WebSession] enabled` on, each grid pages copy makes the `session/options` call about four times a minute.

**The grid info key.** The user server publishes `account` (`<public_url>/account`) in `get_grid_info` while it is on ([configuration.md](configuration.md#gridinfo)).

## Where a page's content comes from

In this order, for each page: **a file in the content folder, else the built-in default**.
The folder is `content_dir` (the `pages` folder of the configuration directory); read-only is fine (AGENTS.md rule 11). The files are fixed names:

| File | Page |
| --- | --- |
| `splash.html`, `terms.html`, `about.html`, `help.html` | The page of that name |
| `destinations.json` | The destination list (below) |
| `status-message.txt` | One line of plain text shown on the status page ("Maintenance at 20:00"), trimmed and cut at 1000 characters; empty by default. Escaped wherever it is printed. |

An `.html` file whose text starts (after any space or byte order mark) with `<!doctype` or `<html` is **served exactly as written**; anything else is a body
fragment, wrapped in the built-in layout (one small inline stylesheet, light and dark by `prefers-color-scheme`, links to the other pages, **no script, no
external font, image or stylesheet**: the viewer's embedded browser is old). There is no Markdown: a renderer is a library to vet, and plain HTML is what an
operator can write today.

A file is read at most 1 MiB. One that is larger, or cannot be read (a folder in its place, a permission), falls back to the built-in page and is named in the log
**once a minute, by file name, never its content**; a file that is simply missing is normal and logs nothing. Operator content is trusted (they own the grid), but
every text the built-in pages print (the grid's name, the contact, the status message, a region's name, a destination's fields) is escaped, and nothing a request
supplies is reflected or read.

### What the built-in pages say

- **Splash:** the grid's name, a one-paragraph welcome and links to terms, about, help, status and destinations. It shows neither the grid status nor the status message.
- **Terms:** a short, neutral **placeholder**: it opens with a "Replace this page" notice, lists the obvious (no harassment, no illegal content, content you create stays
  yours unless the operator says otherwise) and says it is not legal text. The process logs one warning at start-up naming `terms.html` when there is none.
- **About, help:** the grid's name, how to sign in, the login address when `login_url` is set, which viewers are tested (Firestorm's OpenSim build and Cool VL Viewer, ADR 0022:
  nothing external is linked) and where to ask the operator when `contact` is set.
- **Destinations:** with no `destinations.json`, the **registered regions** (there is no flag that marks a region as a destination: the file is how an operator curates the list), up to 100 in name order, each a `secondlife://Region%20Name/128/128/25` link, under "Regions in this grid" and
  the words "registered" and "may be offline": a region that stops stays in the `regions` table (only a region that moved deletes its row), so the page never says "open". With no
  database set it says the list is not available and gives no reason. A `destinations.json` **replaces the list entirely**:
  `[{"name": "...", "region": "...", "x": 128, "y": 128, "z": 25, "description": "..."}]`, at most 200 entries, `name` (up to 100 characters) and `region` (up to 64) required, the
  coordinates numbers from 0 (default 128, 128, 25), every field a string or a number. A file that is not exactly that is refused as a whole and the registered regions are shown, with one
  line in the log.
- **Status message:** empty.

## The status

`GET /status` is a short HTML page, in the grid's layout, that prints:

- the overall word, `up`, `degraded` or `down`: `up` when every listed service answered, `down` when none did and `degraded` otherwise; a grid that lists nothing is `up`, which says only
  that this process is answering;
- the status message, escaped, when there is one;
- a table of the listed services, each its configured name and `up` or `down`, in the configured order, when any are listed;
- the two counts, "Registered regions" and "Residents online: about", when they are shown;
- the time it was worked out, "Checked at".

Nothing else: no host name, no address, no error text, no version of anything. The two counts are **left out** when `show_counts` is off, there is no database set, or it could not be read
(and nothing says why).

The services checked are a **configured list**, `status_services` (nothing is discovered, AGENTS.md rule 1): each a name and the address of that service's `/health/ready`, as in
the Compose grid. One `GET` each, all at once, with a **2 second timeout**; any failure (a `503`, a refused connection, a timeout, a redirect) is `down` and nothing more. The answer is
held for `status_cache_seconds` per copy, concurrent requests share one poll and a request that is cancelled does not cancel it, so the page cannot be used to flood the services.

`regions.registered` is `SELECT COUNT(*) FROM regions` and `agents.online` is `SELECT COUNT(*) FROM agents WHERE agentOnline = 1`, both read-only and both labelled on the page
as registered and as approximate: a stopped region stays registered, and a viewer that crashes can leave an agent marked online.

**The process's own `/health/*` stay process-internal** (AGENTS.md rule 10, ADR 0028): the grid pages are ready while every service they poll is down. A test pins exactly that. The status is a
public page, not a probe.

## Hosting a page elsewhere

Set the `[GridInfo]` key (`welcome`, `about`, `help`, `tos`, `gridstatus`) in the user server's and the simulators' `Halcyon.toml` to the address of the page on your own web site; it wins over
`public_url` for that one key. The grid pages process need not run at all if you set all five and `[SimulatorFeatures] DestinationGuideURI`. The website toolkit's pages keep working unchanged
(ADR 0033 point 3).

## What is not recorded

Nothing: the process stores nothing, sets no cookie except the forms' own (the sign-up and password reset forms' cookie, which holds nothing but random bytes) and the browser session's (`halcyon_session`, which the login service made, set only by `POST /session`), and logs no visitor of a page (the host writes no access log; a proxy in front writes its own). The one thing it logs about a stranger is the host's own: a request it refuses with a `401`, counted, once a minute, with the route template and the remote address. **Terms
acceptance is not recorded by this process:** the user server records it (`[Terms] require`, [getting-in.md](getting-in.md#terms)), and the page `/terms` is only the text.

## Running it

[configuration.md](configuration.md) has every key (`[GridPages]`); [`bin/gridpages.sample.toml`](../bin/gridpages.sample.toml) is the file; the image is `halcyon-gridpages` and the Compose grid runs one copy
with the content folder mounted read-only ([containers.md](containers.md)). It listens on **8009**, which a grid publishes (the one port a browser needs) behind a TLS-terminating proxy that also does the
rate limiting a public page needs: the host's own connection cap closes the oldest anonymous connection under a flood, and nothing more.

## Tests

`tests/Halcyon.GridPages.Tests/` (settings, the page store and its sources, the status against fake services that answer, answer `503`, hang and are not listening, the wire contract (the six public paths, the golden file of the service route, and the host's `401` for every other path), and
the sign-up page, the password reset page, the form token, the browser session's pages and the memory of unknown cookies, the client of the account service against a fake one, and the host's health, token, path, exempt-route, start-up and process contracts, inherited); `GridPagesCoreTests` in the integration tests (the counts and the region list over MySQL); `GridInfoServiceTests`-style
tests in `tests/Halcyon.Framework.Tests/GridPagesUrlsTests.cs` and `SimulatorFeaturesModuleTests` (the published addresses); the grid end to end in `tests/Halcyon.ContainerTests` and the harness grid in
`tests/Halcyon.ViewerTests`.
