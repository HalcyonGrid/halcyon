# The grid's pages: splash, terms, about, help, destinations and status

A grid with no website toolkit still has a login-screen splash, terms of service, an about and a help page, a destination list and a grid status. They are
served by one small process, `Halcyon.GridPages` (`src/Halcyon.GridPages/`, ADR 0033 point 4, handoff brief 39; "Halcyon.GridPages" and `[GridPages]`
are working names, written in one constant, `GridPagesService.LogTag`, and the project and executable name). It is built on the shared service host
([service-host.md](service-host.md)), writes nothing to anyone's data, and is **not** a section of the user server. A grid that does not want it does not start it.

**Scaling: `stateless`** (ADR 0032, AGENTS.md rule 13). The process has no state of its own. Content is configuration, a folder every copy mounts, read through
a per-copy cache whose bound is `cache_seconds` (10): an edit is seen by every copy within that time. The status is worked out on request from the
services' own health endpoints and held per copy for at most `status_cache_seconds` (10). There is no timer and no job, so nothing has to run once. Every
address it hands anyone is relative or comes from a configured `public_url`. SIGTERM turns readiness to `503` first. Any number of copies behind a balancer
give the answers one copy would, within those two bounds.

## What a viewer is told, and by whom

A viewer learns the grid's pages from two places, and **nothing in either was built in** before this process:

- **`get_grid_info`**, answered by the user server from `[GridInfo]` (it reports `mode: grid`; a region's own port does not answer it). The keys a viewer reads are `welcome` (the
  login-screen splash), `about`, `help`, `tos` and `gridstatus`. With `[GridPages] public_url` set each of those the grid did not set itself is filled in with
  the process's page; **a key the operator set always wins** ("a URL setting hosts it elsewhere", ADR 0033 point 6), even an empty one. `register` and
  `password` are not published: there are no such pages.
- **`SimulatorFeatures`**, a capability each region offers (`OpenSimExtras`). `destination-guide-url` is `<public_url>/destinations` unless
  `[SimulatorFeatures] DestinationGuideURI` is set.

How the keys and `public_url` are read is in [configuration.md](configuration.md) (`[GridInfo]` and `[GridPages]`). The user server logs one line for each key it
kept ("`[GridInfo] welcome is set, so the grid pages' splash is not published.`"), and with no `public_url` and some page key unset, one warning that names the
setting. **What a viewer does with each address has not been checked in a viewer** (see "Owner viewer checks" in [viewer-validation.md](viewer-validation.md)).

## The routes

Every route but the last is public: no token, no cookie, no CORS header, no redirect, no use of the query string. Only `GET` and `HEAD`. A request never names a file: the names are a
fixed list. Every other path, near these or not, and every other method, is the service host's one `401` (the host exempts exactly the first eight paths below from its region
token, by exact path; "Routes that need no token" in [service-host.md](service-host.md)).

| Path | What | Cache |
| --- | --- | --- |
| `GET /splash`, `/terms`, `/about`, `/help`, `/destinations` | The page, as HTML (`text/html; charset=utf-8`). **These paths are URLs in other people's `[GridInfo]` and keep their names for ever**: a change is a breaking change with a release note. | `public, max-age=60` |
| `GET /status` | The grid status as a short HTML page | `public, max-age=5` |
| `GET /gridpages/v1/status` | The grid status as JSON (below) | `public, max-age=5` |
| `GET /gridpages/v1/pages` | `{"version":1,"pages":[{"name","version","updatedAt","source"}]}` for the six names, in this order: `splash`, `terms`, `about`, `help`, `destinations`, `status-message`. `version` is the first 12 hex digits of the SHA-256 of the page's current body, so two copies reading the same file agree and a change shows at once (a later brief records "accepted version X" with it). `updatedAt` is the file's modification time in UTC, or `null` for a built-in page. `source` is `file` or `default`. | `public, max-age=5` |
| `GET /gridpages/v1/service` | `{"service":"grid-pages","contract":1}`. **The one route behind the region token** (`Authorization: Bearer`), which the host requires of every service. | none |

Every page also carries `X-Content-Type-Options: nosniff`. A page built in the grid's own layout carries `Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; img-src data:`;
a full document the operator wrote is served as written, with no policy. The JSON is versioned from its first release (ADR 0029 point 5); a golden file in
`tests/Halcyon.GridPages.Tests/Contract/` pins each document. The wire paths of the JSON are `/gridpages/v1/...` and not `/v1/...` because the host reserves
`/v1` for the admin API and refuses to exempt it.

There is no `GET /` index: the host's contract proves that `/` needs a token, so the process exempts the named pages only.

## Where a page's content comes from

In this order, for each page: **a file in the content folder, else the built-in default** (a database row, edited through the admin API, is a later stage).
The folder is `content_dir` (the `pages` folder of the configuration directory); read-only is fine (AGENTS.md rule 11). The files are fixed names:

| File | Page |
| --- | --- |
| `splash.html`, `terms.html`, `about.html`, `help.html` | The page of that name |
| `destinations.json` | The destination list (below) |
| `status-message.txt` | One line of plain text shown on the status page and in the JSON `message` ("Maintenance at 20:00"), trimmed and cut at 1000 characters; empty by default. Escaped wherever it is printed. |

An `.html` file whose text starts (after any space or byte order mark) with `<!doctype` or `<html` is **served exactly as written**; anything else is a body
fragment, wrapped in the built-in layout (one small inline stylesheet, light and dark by `prefers-color-scheme`, links to the other pages, **no script, no
external font, image or stylesheet**: the viewer's embedded browser is old). There is no Markdown: a renderer is a library to vet, and plain HTML is what an
operator can write today.

A file is read at most 1 MiB. One that is larger, or cannot be read (a folder in its place, a permission), falls back to the built-in page and is named in the log
**once a minute, by file name, never its content**; a file that is simply missing is normal and logs nothing. Operator content is trusted (they own the grid), but
every text the built-in pages print (the grid's name, the contact, the status message, a region's name, a destination's fields) is escaped, and nothing a request
supplies is reflected or read.

### What the built-in pages say

- **Splash:** the grid's name, a one-paragraph welcome and links to terms, about, help, status and destinations.
- **Terms:** a short, neutral **placeholder**: it opens with a "Replace this page" notice, lists the obvious (no harassment, no illegal content, content you create stays
  yours unless the operator says otherwise) and says it is not legal text. The process logs one warning at start-up naming `terms.html` when there is none.
- **About, help:** the grid's name, how to sign in, the login address when `login_url` is set, which viewers are tested (Firestorm's OpenSim build and Cool VL Viewer, ADR 0022:
  nothing external is linked) and where to ask the operator when `contact` is set.
- **Destinations:** with no `destinations.json`, the **registered regions**, up to 100 in name order, each a `secondlife://Region%20Name/128/128/25` link, under "Regions in this grid" and
  the words "registered" and "may be offline": a region that stops stays in the `regions` table (only a region that moved deletes its row), so the page never says "open". With no
  database set it says the list is not available and gives no reason. A `destinations.json` **replaces the list entirely**:
  `[{"name": "...", "region": "...", "x": 128, "y": 128, "z": 25, "description": "..."}]`, at most 200 entries, `name` (up to 100 characters) and `region` (up to 64) required, the
  coordinates numbers from 0 (default 128, 128, 25), every field a string or a number. A file that is not exactly that is refused as a whole and the registered regions are shown, with one
  line in the log.
- **Status message:** empty.

## The status

`GET /gridpages/v1/status` returns

```json
{"version":1,"status":"up","message":"","services":[{"name":"user","status":"up"}],"regions":{"registered":2},"agents":{"online":1},"checkedAt":"2026-11-16T12:00:00Z"}
```

and nothing else: no host name, no address, no error text, no version of anything. `status` is `up` when every listed service answered, `down` when none did and `degraded`
otherwise; a grid that lists nothing is `up`, which says only that this process is answering. `message` is the status message. `regions` and `agents` are **left out** when
`show_counts` is off, there is no database set, or it could not be read (and nothing says why).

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

Nothing: the process stores nothing, sets no cookie and logs no visitor of a page (the host writes no access log; a proxy in front writes its own). The one thing it logs about a stranger is the host's own: a request it refuses with a `401`, counted, once a minute, with the route template and the remote address. **Terms
acceptance is not recorded and no login is refused until a resident agrees.** `terms` has a `version` in `/gridpages/v1/pages` so that a later change can record "accepted version X" at registration
(ADR 0033 point 2.1) or at login; whether that is wanted, and for whom, is the owner's decision.

## Running it

[configuration.md](configuration.md) has every key (`[GridPages]`); [`bin/gridpages.sample.toml`](../bin/gridpages.sample.toml) is the file; the image is `halcyon-gridpages` and the Compose grid runs one copy
with the content folder mounted read-only ([containers.md](containers.md)). It listens on **8009**, which a grid publishes (the one port a browser needs) behind a TLS-terminating proxy that also does the
rate limiting a public page needs: the host's own connection cap closes the oldest anonymous connection under a flood, and nothing more.

## Tests

`tests/Halcyon.GridPages.Tests/` (settings, the page store and its sources, the status against fake services that answer, answer `503`, hang and are not listening, the wire contract with golden files, and
the host's health, token, path, exempt-route, start-up and process contracts, inherited); `GridPagesCoreTests` in the integration tests (the counts and the region list over MySQL); `GridInfoServiceTests`-style
tests in `tests/Halcyon.Framework.Tests/GridPagesUrlsTests.cs` and `SimulatorFeaturesModuleTests` (the published addresses); the grid end to end in `tests/Halcyon.ContainerTests` and the harness grid in
`tests/Halcyon.ViewerTests`.
