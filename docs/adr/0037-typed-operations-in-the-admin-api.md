# 0037. Typed operations in the admin API: a route for every operator task, no remote console

- Status: Accepted (2026-11-17, the owner; "I accept ADR 0037"). Built: handoff brief 43 stages 1 to 5 (stage 5, 2026-11-18, removed the passthrough: "Stage 5 as built" at the end)
- Date: 2026-11-17
- Decided by: the owner (the admin API has typed endpoints that do what console commands do, "so that nobody needs the console"; no remote console at the
  end; content is placed by the administrator in one folder and named by file name; a region is taken offline and brought online inside its process; no
  statistics route; no login tiers by god level), in the handoff brief 43 and the amendments to ADR 0019. The details below are the stage 0 worker's, settled
  against an audit of every console command, and accepted by the owner on 2026-11-17.
- Refines: 0019 (Amendments 1 and 2: it supersedes Amendment 1's "stays as an opt-in power tool" and fixes what replaces the passthrough), 0031 (where a route
  lives), 0032 (the scaling position of each family), 0036 (the scopes this record adds are granted through its templates), 0038 (no statistics route)
- Related: 0018, 0020, 0033, handoff briefs 10, 11, 12, 43, 44 and 45; [docs/admin-operations.md](../admin-operations.md), the audit this record rests on

## Context

The admin API (ADR 0019) replaced the remote console and the XML-RPC remote admin with `POST /v1/console/commands` and `GET /v1/console/stream`, because both old
interfaces only ran console commands. A console command line is the wrong interface for an API: it is parsed text, it has process-global state (a "current
region" that one caller's `change region` changes for every other caller), it takes paths on the server's disk, a few of its commands prompt, and one
scope, `console:execute`, is equivalent to every other scope. The owner's decision: the API should have typed endpoints with scopes of their own, calling the
service or module method directly, so that the console is not needed; and, "when all this is said and done, there should be both no remote access to the
console and no need for it" (ADR 0019 Amendment 2).

Stage 0 of brief 43 audited the console. Counted with `help all` on a running process of each kind: the simulator registers 132 commands in grid mode and
135 standalone, the user server 22, the grid server 13 and the messaging server 12 (182 registrations, 148 distinct lines; the brief's 178 and 144 missed the
four topic entries of the `terrain` and `export` commanders). [docs/admin-operations.md](../admin-operations.md) gives every one a verdict. In short: 59 rows
(61 registrations) get a typed route; four are covered by brief 11's account and region-definition routes; two are read from the metrics (ADR 0038); 36
registrations are developer tools or console mechanics that stay at the local terminal; 5 are dead; and 15 rows (40 registrations, many of them OpenSim
features Halcyon does not use: the sun and wind tuning, the tree populator, the XML object formats, the inventory archives) are not relevant and get no
route. **No operator task is left console-only.** What the audit found that shapes the design:

- **A typed route must not inherit the selected region.** With no region selected most commands run on every scene and the archive and XML commands on the first;
  `nuke` and the `blacklist` family ignore the selection and always run on every scene.
- **`remove-region` deletes the region's content**, persisted rows included (`DeleteAllSceneObjects` calls `DeleteSceneObject(sog, false)`, which persists the
  removal; hypothesis H2, settled by reading and not run against MySQL). So the console's way to take a region out of a process destroys it.
- **A `blacklist` entry deletes objects**: `object owner`, `object creator`, `object name` and `user` delete every matching object in every scene as well as adding the entry.
  The entry is saved to `blacklist.txt` in the process's working directory, not under `Util.dataDir()` (AGENTS.md rule 11).
- **Per-copy memory behind a balancer**: `login level|reset|text` and `default regions|logins` (user server) and `enable|disable registration` (grid server) set one
  copy's memory (AGENTS.md rule 13). Only the first is in `docs/scaling.md`. The registration flag also blocks every simulator login request, so a registered region
  that restarts cannot come back while it is off.
- **`restart` and a region's restart countdown both end the whole process** (exit code 63, with every region in it); Halcyon has no per-region restart.
- **Capability paths are bearer secrets** and `show caps`, `show childseeds` and probably `show http-handlers` print them.
- The old XML-RPC remote admin had `Region.Restart`, `SendAlert`, `Shutdown`, `Backup`, `Restore`, `LoadOAR`, `SaveOAR` and `ChangeParcelFlags`; all but the last are the
  same operations as console commands.

## Decision

1. **A typed route calls the underlying service or module method directly, with typed arguments.** Never a console command, never `RunCommand`, never a string
   built from user input and parsed again. The passthrough is the only place in the API that parses a command line. Where the only way to do the work is a
   console handler, the logic is **extracted into a method both call**, in the same commit, with the console's behaviour pinned by a test first
   (`Scene.RestartNow` calls `RunCommand("restart")` today and is the first). A route that calls a `Scene` or `SceneManager` lives in the simulator executable
   (`InWorldz/Halcyon/`), built from the library's pieces, because `Halcyon.AdminApi` references `Halcyon.Framework` only and `Halcyon.Region` does not see it
   (ADR 0031; hypothesis H4 held by reading: the simulator already composes the access groups in `AdminApiStartup`; the compile and test is stage 1's). A route
   that needs only `BaseOpenSimServer` (`process`) lives in the library.
2. **Scopes: one per route, deny by default.** As settled (the audit dropped none, and the owner's `regions:write` question is recorded below):

   | Scope | Allows | Served by |
   | --- | --- | --- |
   | `announce:write` | A general alert to a region's or a process's agents; an alert to one agent | region process |
   | `process:control` | Shutdown and restart of a process, cancelling their countdown | simulator, user server, grid server (restart: simulator only) |
   | `regions:control` | **Lifecycle of a running region**: backup now, take it offline or bring a defined one online in this process, the process's viewer logins on or off | region process |
   | `sessions:write` | Kick an agent from a region, teleport an agent, log an agent off the grid | region process; user server |
   | `moderation:write` | Blacklist entries (adding, removing, clearing); delete every object of an owner (`nuke`) | region process |
   | `content:read` | List the content folder; scan an archive in it (changes nothing) | region process |
   | `content:write` | Load an archive or a terrain from the content folder; save one into it; terrain edits | region process |
   | `estates:read`, `estates:write` | Estates and their regions (stage 3; dropped if stage 3 builds nothing that needs them) | user server (H5) |
   | `grid:write` | The grid's login level and text, default regions and logins, region registration | user server, grid server |
   | `diagnostics:read` | What the `show` commands print, minus secrets (a capability path is never returned): the process's identity and run id, agents, owners, one object, queues, an agent's capability **names**, the blacklist, the registration state, the default lists and the log stream | every API-hosting process |
   | `diagnostics:write` | The process's log level (one route) | every API-hosting process |
   | `jobs:read` | Reading a job and the event stream; cancelling needs the scope that started it | every API-hosting process |

   Brief 11's scopes (`users:read`, `users:write`, `users:godlevel`, `regions:read`, `regions:write`) are not repeated; `GET /v1/running-regions` and
   `GET /v1/process/logins` use `regions:read`, and account statistics `users:read`. **The `regions:control` question.** The owner's example put lifecycle under
   `regions:write`. It is split here so that a token that may edit region definitions (rows in a table) cannot also take a live region away or turn a process's
   logins off. Merging them is one line in this table and in `Scopes.cs`; **the owner decides**.

   **Who gets the scopes: brief 44's templates, not a login table.** A login holds the scopes granted to its account (ADR 0036). Every scope above joins the
   **`administrator`** template by construction (it is every grantable scope at the moment it is applied); the **`observer`** template gains `diagnostics:read` and
   `jobs:read` and **not** `content:read`, which reads every archive an administrator left in the content folder. Because a template is copied, no existing
   account gains a scope when a stage lands: an operator re-applies `administrator` (or grants the scopes one by one); a service token's scopes are fixed
   when it is issued, so the toolkit's existing token gains nothing and its recipe says to make a new one with `announce:write`, `process:control` and
   `diagnostics:read`. The release note and `docs/upgrading.md` say so first. **`console:execute` and `console:read` stay until the last stage and then go** (decision 14):
   they are in no template, an existing grid's god-level-250 accounts hold them from core upgrade 7, and the last stage's upgrade removes the grants.
3. **Route families.** A noun per resource; a verb in a path only for an action with no resource. **A running region is `/v1/running-regions/{id}`, never
   `/v1/regions/{id}`**, so a definition (brief 11, a row) and a running instance (a process's) cannot be confused when a standalone simulator serves both. The
   families and their routes are in [docs/admin-operations.md](../admin-operations.md) ("Route sheet"): `process`, `announce`, running regions, `sessions`,
   `moderation`, `content`, `grid`, `diagnostics` and `jobs`. Account and region-definition routes are brief 11's and are not duplicated; the one account-keyed
   route here, `POST /v1/users/{id}/logoff`, joins brief 11's `users` group (a group is one path segment and a server refuses it given twice). Events, economy,
   abuse reports and the grid-wide announcement are the proposed briefs 5, 7 and 8 of `docs/grid-features.md`, not here; they take their scope names from this
   record and their shape from it.
4. **Every console command ends in the table with a verdict**: a route, covered by brief 11 or 12, read from the metrics, dead, not relevant, or
   console-only with the reason. **Ask "does a Halcyon operator need this?" before "how would its route look?"**: a not-relevant command gets no route and stage 5
   proposes its deletion with the dead ones, each with its doubt written down for the owner. **The bar for console-only** is a developer's tool at a local
   terminal and the console's own mechanics; an operator's task is never console-only. The passthrough is not removed while a row is unclassified.
   *What the audit changed from the brief's proposals*, each in the table with its reason:
   - `show threads` is not relevant (a release build tracks no threads), `show http-handlers` is console-only (and probably prints capability paths): neither gets a route, and
     `GET /v1/process/threads` and `.../http-handlers` are not built.
   - A `POST /v1/process/blacklist` adds the entry and **deletes nothing unless the body says `deleteExisting` and carries `confirm`**; the console's add deletes (finding above) and
     keeps doing so.
   - `create region` was missing from the brief's table; it is the "online" operation (decision 5a). `load-tile` is a field of the terrain load. `saveexplicit`, `loadexplicit` and
     `load filtered` are one route each with explicit fields.
   - The XML object formats (`save xml`, `load xml`, `save|load xml2`, `save prims xml2`), the `export` commander and the inventory archives (`load|save iar`, whose own help says not to
     use them) are **not relevant**; `content` is OAR and terrain. The sun and wind tuning, `tree *`, `trust reload`, `terrain effect`, `terrain stats` (console-only), the messaging
     server's `clear cache` and `register`, and the old XML-RPC `ChangeParcelFlags` are classified in the table with their doubts.
   - `show caps` gets a route returning capability **names**; `show childseeds` stays console-only.
   - `show stats` is "read the metrics" (ADR 0038; brief 45 stage C removed it and `Stats_URI`); `show assets` is the same (`chattel.asset.duration` counts the same events by outcome; brief 45 stage C removed it too); `show queues` keeps its route (brief 45 keeps it,
     though the text under each client is empty today: see `docs/admin-operations.md`).
   - `show password-stats` is one route for the user server and a standalone simulator, scope `users:read`, unless brief 11 adds it first.
5. **Restart and shutdown, honestly.** `POST /v1/process/restart` exits the process with 63 and `POST /v1/process/shutdown` with 64 (the same `Shutdown(int)` the console calls), after
   an optional `delaySeconds` of countdown alerts to every agent of every region in the process (the logic of `Scene.Restart` and the old `Region.Shutdown`'s minute-by-minute
   messages, extracted), cancellable while counting. `Scene.RestartNow` and the console's `restart` call one `RestartProcess()` method (hypothesis H10, stage 1). `202` with a job while
   counting, `200 { exitCode, runId }` when the process starts to stop. The documentation says in so many words that there is **no per-region restart in this route: it ends the
   process with every region in it**, and that under Compose or Kubernetes an exit of 64 is restarted too.
   **5a. A region goes offline and online inside its process.** *Offline*, `DELETE /v1/running-regions/{id}` `{ confirm, delaySeconds?, message?, dryRun? }`: an optional countdown, the
   agents logged out with the message, the region **persisted and waited for**, deregistered from the grid, its scene closed. **Nothing is deleted**; the process keeps running with its other
   regions or none; `dryRun` answers the agent count; a cancellable job. The console's `remove-region` keeps its behaviour (decision 1): only the typed route is non-destructive.
   *Online*, `POST /v1/running-regions` `{ regionId }`: loads a region the process is configured for (its region files, or brief 11's definitions assigned to it), registers it and opens it to
   logins (`404 region_not_found`, `409 region_running`, `409 region_disabled`); the console's `create region <name> <file>` is its free-path form. *Restart* is offline then online in one
   job, **only if H11 holds** (closing and loading a region twenty times in a loop leaks nothing; settled in stage 2), otherwise not built. A region stays offline across a process restart
   through the definition's `enabled` flag (brief 11), which is `regions:write`, so "stop this region until I say" is two calls and `halcyon-admin running-region stop --keep-stopped`
   makes both. The docs say that this, not the supervisor, is how a toolkit stops and starts a region.
6. **Long operations are asynchronous jobs.** A route that can take more than a few seconds answers `202` with `Location: /v1/jobs/{id}` and `{ jobId, state, kind, target }`.
   - **The job resource** (`InWorldz/Halcyon.AdminApi/Jobs/`): `{ jobId, kind, target, state: queued|running|succeeded|failed|cancelled, createdAt, startedAt, finishedAt,
     progress: {done, total, text}?, result?, error: {code, message}? }`. The id carries the process's run tag, so an id from before a restart is `404 job_not_found` with a message
     that says so. `GET /v1/jobs` lists newest first, at most 200; finished jobs are kept `[AdminApi] job_retention_minutes` (60) and at most 500 per process. `DELETE /v1/jobs/{id}`
     cancels where the work can stop (a countdown, a queued job, an archive load between objects) and is `409 not_cancellable` where it cannot.
   - **One heavy job at a time per region** (archive load, terrain load, nuke, offline): a second gets `409 region_busy` with the running job's id.
   - **Progress travels on `GET /v1/events`** (`jobs:read`): server-sent events, `event: job` with the job document, ids `<run>-<n>`, `Last-Event-ID` resume, a gap event, a heartbeat
     every 15 seconds **at which the token is validated again**, at most 16 streams per process. It is the console stream's machinery generalised, not copied. The result is also
     on the job, so a client that never opens the stream polls.
   - **Jobs are per process, in memory.** A region process is not scaled; the user server's operations are short and synchronous; no job lives in a scaled service.
7. **Confirmation for destructive operations is a typed field, never a prompt.** A destructive route needs `"confirm": "<the target's name>"`: the region's name for taking it offline,
   the owner's UUID or `all` for `nuke`, `"load"` for an archive or terrain load into a region that has objects, `"clear"` for clearing the blacklist, the process's name for shutdown
   and restart. Missing: `400 confirmation_required` with `{ "expected": ... }`; wrong: `409 confirmation_mismatch`. It is a guard against the wrong target, not a secret. **Where cheap,
   `"dryRun": true`** answers what the operation would do and does nothing. The list of destructive routes is the table's "destructive" column, and **a test enumerates every
   route marked destructive in the code and fails if one lacks the check.**
8. **Content is a file name in one configured folder.** `[AdminApi] content_directory` (default `<Util.dataDir()>/admin-content`, created at start-up; env
   `HALCYON__ADMINAPI__CONTENT_DIRECTORY`) is the only place a typed content route reads or writes; the administrator puts a file there or collects one by their own means (a shell, a
   volume, `docker cp`) and the API moves no file bytes. A request names a file, `file`, never a path: one segment of letters, digits, `-`, `_` and `.`, not starting with `.`, no `..`,
   no separator of either kind, no drive letter, no trailing dot or space, not a Windows device name, at most 255 characters; anything else is `400 invalid_file_name` before the folder
   is touched, and after joining the route checks that `Path.GetFullPath` of the result is directly inside the folder. Symbolic links in the folder are followed (only someone with the
   server's disk can make one). `GET /v1/process/content` lists the regular files (name, size, modified time); answers and job results name the file, never the folder's absolute path.
   A missing file is `404 file_not_found` before the job starts; a name that is not a regular file is `400`. **A save does not replace a file unless the body says `"overwrite": true`**
   (`409 file_exists`) and writes a temporary file renamed on completion. One process's folder is not another's, and `docs/containers.md` says to mount a volume there. The route and
   the console command call one extracted method that takes a full path; the console keeps passing its own. `load filtered`'s file of UUIDs is a list in the body.
9. **Idempotency.** A `POST` that starts an operation accepts an `Idempotency-Key` header (8 to 64 URL-safe characters); the answer is recorded for 24 hours per (administrator id, route,
   key) and a repeat returns the same answer, the same job id, with `Idempotent-Replay: true`; the same key with a different body is `422 idempotency_key_reused`. The record is in the
   shared store (`SET key value NX PX ttl`, hypothesis H7: not yet run on Valkey and Garnet) or in memory with the memory store. `process` routes also take `"runId"` (from `GET /v1/process`):
   a request for another run is `409 stale_run`, the second guard against a retry that lands on the process a restart started.
10. **Audit lines name the administrator by id**, in the form `[ADMIN-API] user <id> token <tokenId> kind <user|service> op <operation> target <region id or process name> outcome <ok|refused|failed> job <id>`,
    never a free-text field (an alert's message, a kick's reason, a name an operator typed), a password, a token, a hash or a capability path; an exception by type and stack, not by
    message. **The one exception is a content route's file name**, safe because decision 8 has refused any name outside its character set. One helper writes the line, and a test scans the log
    of every route test for each secret and free-text value it sent.
11. **Rate limits** in the shared store (`INCR` with a window), per administrator id and class, over a fixed minute: `rate_limit_read_per_minute` 300, `rate_limit_write_per_minute` 60,
    `rate_limit_destructive_per_minute` 6, `rate_limit_announce_per_minute` 10, each `[AdminApi]`, from 0 (off) to a ceiling. Past the limit `429 too_many_requests` with `Retry-After`. They guard a
    runaway script, not an attack by an administrator; they count the administrator, so a service token and its creator share one budget. A refused request counts nothing.
12. **OpenAPI.** Every route has typed request and response models and is described in `GET /v1/openapi.json` with its one scope, its error responses and, for a destructive route, `confirm`.
    `CoreEndpointTests.EveryRouteOfTheRealServerIsDescribed` gains each group, and a test compares the scope in each route's metadata with the OpenAPI document and the table in
    `docs/admin-api.md`. New error codes: `confirmation_required`, `confirmation_mismatch`, `idempotency_key_reused`, `stale_run`, `region_not_found`, `agent_not_found`, `job_not_found`,
    `not_cancellable`, `region_busy`, `region_running`, `region_disabled`, `file_not_found`, `file_exists`, `invalid_file_name`. A missing scope is the same `403 forbidden` as everywhere, a refused
    token the same `401`.
13. **"All regions" is done by the client, not through the grid.** An operation on every region is one call to each region process, which the client makes (`halcyon-admin --all` over a list of
    API addresses, or the toolkit); one token works on every process when they share a RESP store. **Rejected: a fan-out route on the user server.** It would hold a credential for every region
    process or forward the caller's (both are standing risks), add a hop whose failure modes (one region down, a timeout, a partial result) one route cannot express in one answer, make the user server
    depend on region addresses it does not own, and break the principle that a grid service is stateless and scalable (ADR 0032) by giving it a registry of regions that only a region owns. The
    grid-wide announcement to every online agent is `POST /v1/announce` of the proposed brief 8, a different operation (agents, not regions).
14. **The passthrough: a setting now, removed at the end.** `[AdminApi] console_passthrough` (default `true` as built, env `HALCYON__ADMINAPI__CONSOLE_PASSTHROUGH`) is implemented in stage 1: off,
    neither console route is registered, `GET /v1/capabilities` and the OpenAPI document do not list `console`. **Stage 5 removes the passthrough entirely** and supersedes ADR 0019 Amendment 1's
    "opt-in power tool", in this order: the recipe's test passes with the setting off; the console routes, their code and tests; the setting (one start-up warning for a configuration that still sets
    it); the scopes `console:execute` and `console:read` from `Scopes.cs`, `AccountGrantable`, the framework's `AdminScopes` (where `console:execute` counts as every scope), the docs and the OpenAPI
    document; a core upgrade script (**the next free number** in `database/upgrades/core/`; 0008 at the time of writing, which brief 39 may already hold) deleting both scopes from the account grants
    and from the custom templates' rows (a service token issued with one keeps a scope nothing accepts, and ADR 0036 ignores an unknown stored scope, naming it once in the log); `hc-database`'s
    texts, the ADR 0019 note, `AGENTS.md`, the release notes and `docs/upgrading.md`. It happens only when `docs/admin-operations.md` has no unclassified row, no operator task is console-only,
    the recipe test passes and every row "blocked on scaling" is resolved. The local console of each process is **not** removed: it is the developer's tool at a terminal.
15. **`halcyon-admin` grows with it** (brief 12): each stage adds the subcommands of its families (`process`, `alert`, `running-region list|show|backup|start|stop|restart` with `stop --keep-stopped`,
    `agent`, `blacklist`, `nuke`, `archive`, `terrain`, `grid`, `job`, `events tail`, `log tail`), with `--confirm`, `--dry-run`, `--idempotency-key`, `--wait` and `--all`, and a test comparing the
    CLI's request models with `/v1/openapi.json`. If brief 12 has not landed when a stage runs, the CLI items are reported blocked.

## Per-copy state behind a balancer

Three families set one copy's memory today (the audit's finding 6). A route that did the same would be wrong behind a balancer (AGENTS.md rule 13), so the routes of the **user server** (`login`, `default
regions`, `default logins`) and the **grid server** (`registration`) wait for shared settings: `docs/scaling.md` item 5 (a table or the shared store, read on each use or cached for a stated few seconds, ADR
0032 point 4), done in stage 2 if no other brief has by then, with a two-copy test; otherwise the rows stay "blocked on scaling" and stage 5 does not remove the passthrough for them. The brief's scaling
position per family stands: region-process families act on the process that answers (a region simulator is exempt from the principle, ADR 0029 point 3) and their jobs end with it; user-server and grid-server families are
`scaling: shared-state`; the messaging server and Aperture host no admin API and get none here (the messaging server's two commands are classified not relevant in the table).

## Consequences

- An operator, a website or a script can do every operator task through typed, scoped, audited, confirmed routes; a token that may alert cannot stop the process or load an archive. The toolkit's
  three actions (`alert general`, restart, quit) need `announce:write` and `process:control`, not `console:execute`.
- The console stops being an interface anyone needs; deleting the passthrough removes the one place that parses a command line, and with it the scope equivalent to every scope.
- Several OpenSim-era commands and the code behind them are proposed for deletion (stage 5, each with the owner's say-so and a test of absence): the XML object formats and `export`, the inventory archives, the
  sun, wind and tree modules' commands, `show threads`, the dead handlers, `trust reload`, and the messaging server's two.
- Two console behaviours are named bugs for the owner rather than carried into routes: `remove-region` deleting persisted objects, and `blacklist` adds deleting objects. The typed routes do not have them; the
  console's behaviour changes only if the owner says so.
- Brief 12's CLI and the toolkit recipe change at each stage; `docs/admin-api.md`, `docs/configuration.md` (`[AdminApi]`: `content_directory`, `job_retention_minutes`, the four rate limits,
  `console_passthrough`), `docs/containers.md` (a volume at the content folder; the region stop is the API's), `docs/upgrading.md` and the toolkit recipe follow each stage.
- A scope no route needs is dropped before it ships; a service token carries its scopes for life, so a scope list is expensive to change once tokens carry it: the owner reads the table before stage 1.

## Rejected

- A fan-out route on the user server for "all regions" (decision 13).
- A typed route that builds or parses a command line, takes a server path, an arbitrary configuration key or a free-text command; `config set`, `config get`, `command-script` and `bypass permissions` as routes.
- Upload or download of file bytes through the API (the administrator places files, decision 8).
- Keeping the passthrough as an opt-in after stage 5, or any other remote way into the console (a web terminal, a "run command" job, a stream of command output). `GET /v1/diagnostics/log` is the process's log.
- A per-region restart that ends the process, a typed route that deletes a region's objects to take it out of a process, and a route that sets one copy's memory behind a balancer.
- Login tiers by god level and a scope table by number (ADR 0036).

## Evidence

- Read at `2be90d6a`: `InWorldz/Halcyon/HalcyonSimulator.cs` (`RegisterConsoleCommands` and the handlers), `OpenSimBase.cs` (`RemoveRegion`, `AddPluginCommands`), `OpenSim/Framework/Servers/BaseOpenSimServer.cs` and `MainServer.cs`,
  `OpenSim/Region/Framework/Scenes/SceneManager.cs` (`CurrentOrFirstScene`, `ForEachCurrentScene`, `NukeObjectsOwnedBy`, `BlacklistOperation`) and `Scene.cs` (`DeleteAllSceneObjects`, `DeleteSceneObject`, the blacklist
  file, `RestartNow`), the region modules' registrations, `OpenSim/Grid/UserServer/UserServerCommandModule.cs` and `Modules/UserLoginService.cs`, `OpenSim/Grid/GridServer/Modules/GridServerPlugin.cs` and
  `GridXmlRpcModule.cs`, `OpenSim/Grid/MessagingServer/Main.cs`, `OpenSim/Framework/ThreadTracker.cs`, and `RemoteAdminStartup.cs` as it was before commit `708ccb81`.
- A run on 2026-11-17 (the integration test project's grid on a MySQL container, a throwaway test not committed): `help all` of the simulator standalone (136 lines) and in grid mode (133), the user server (22), the grid
  server (13) and the messaging server (12). The three lines only a standalone simulator has: `create user`, `reset user password`, `show password-stats`.
- Not verified, and said where it matters: H2 by running (settled by reading), H3 (what the toolkit's grid manager calls: not re-read; ADR 0019 records `alert general`, restart and quit), the capability paths in `show http-handlers`,
  H7 to H11 (stages 1 and 2).

## Decisions of 2026-11-17 (the owner, on accepting this record)

These settle the questions the stage 0 audit put to the owner. Where one contradicts a sentence above, this section wins.

1. **`nuke` is per region**, not per process. The route takes a region (as `blacklist` and the content routes do) and deletes that region's objects only; the console's
   per-process behaviour is not carried over.
2. **`regions:control` stays separate from `regions:write`**: access to take a region offline and bring one online is granted on its own.
3. **`remove-region` that destroys a region's content is a bug**, in the console as well as in any route (this reverses the sentence that the console keeps its behaviour). Taking
   a region out of a process leaves its persisted objects, parcels and settings in the database, because **moving a region from one process to another is the basic way to balance
   load** and must not lose the region. Deleting a region's content is a different, explicit, confirmed operation (`nuke`, or deleting the definition with `deleteContent`), never a side
   effect of removing a region from a process. A test moves a region between two processes and finds every object.
4. **Per-copy memory behind a balancer is moved into shared data**, the way the grid's registrations are. The grid server's `enable|disable registration`, the user server's
   `default regions|logins` and the login settings of `set_login_params` stop being one process's memory: they live in the shared data space (the `gridsettings` table of core 13,
   or the shared store for short-lived values, decided in brief 43), so every copy agrees and a restart keeps them. The unauthenticated-by-scope `set_login_params` path goes the way
   the other login writers go: the typed route replaces it, and the god-level-by-password check is removed with it (ADR 0036).
5. **Deleted as not relevant** (as the audit proposed): the XML and XML2 object formats and the `export` commander, `load iar` and `save iar`, the `sun`, `wind` and `tree`
   commands, `trust reload` and `terrain effect`.

## Stage 1 as built (2026-11-17)

Handoff brief 43 stage 1 built the plumbing and the toolkit's operations. Where the build chose something this record left open, or differs from its text:

- **`process_busy` and `request_in_progress` are two codes this record did not list.** A second shutdown or restart while one counts down is `409 process_busy` (the process's own `region_busy`, with the running job's address); a repeat of an `Idempotency-Key` whose first request is still being served is `409 request_in_progress` (the retry should come back in a second and will get the first's answer). A pending key lapses after 60 seconds, so a crashed request does not hold it.
- **The process's name is `simulator-<http port>`, `userserver-<port>` and `gridserver-<port>`**: what `confirm` must be for a shutdown or restart, so a request meant for one region process cannot stop another on the same host.
- **A countdown alerts at the start with the whole time, at each whole minute left, and at 30 and 15 seconds** (`Countdown.Marks`), a simplification of the old region restart's 15-second steps and the old remote admin's minute-by-minute messages; the operator's `message` leads the text.
- **Rate counters use the token store's throttle counters** (`halcyon:throttle:adminrate:<user>:<class>`, `INCR` with a fixed minute), so they are in the shared store with the RESP token store and per process with the memory one, and no new store feature was needed. **Idempotency records** are `halcyon:adminidem:<sha256>` (`SET NX PX`, hypothesis H7 held on Valkey 9.1 and Garnet 2.2.12).
- **Reads count against the read limit and are not audited**; every operation that changes something, and every refusal of one, writes the audit line. A refused request (a bad body, a missing or wrong `confirm`, a replay) counts nothing.
- **`DELETE /v1/jobs/{id}` is `jobs:read` plus the scope that started the job**, decided inside the route, so the route's one scope in the code, the OpenAPI document and the docs is `jobs:read`; a token holding only `jobs:read` gets `403 forbidden` and nothing is cancelled.
- **`console_passthrough` is checked in `AdminApiServer`** (a `console` group is dropped when it is off), so every host honours it with no host code.
- **Reading `GET /v1/running-regions` needs `regions:read`** and a running region's agents `diagnostics:read`, as the route sheet says.

## Stage 2 as built (2026-11-17)

Handoff brief 43 stage 2 built the common operator tasks. Where the build chose something this record left open, or differs from its text:

- **Scopes added** (and only these, each with routes): `regions:control`, `sessions:write`, `moderation:write` and `grid:write`; `administrator` has them by construction and `observer` still has none of them. A service token may now hold up to 32 scopes (it was 16: the grantable list grew to 19). `content:*`, `diagnostics:write` and `estates:*` wait for the stages that use them.
- **A region goes offline and online inside its process** (decision 5a), built and run end to end against the real simulator, grid servers, MySQL and Valkey: a region with objects goes offline (the grid server no longer lists it, the process stays up, **every object is still in the database**), comes back online with its objects, twenty times in one process. Offline is a job: the optional countdown (cancellable), then a point of no return (a cancel after it is `409 job_committed`), then the objects are persisted and **waited for** (a failure fails the job and the region stays up), the agents are logged out with the message, and the simulator's one close path (`HalcyonBase.CloseRegion`) closes the scene, stops its UDP server and releases its modules. The console's `remove-region` uses the same path: **it no longer deletes the region's objects** (the owner's decision 3 of 2026-11-17: it was a bug), and `delete-region` deletes the region file only.
- **H11 (settled by running it twenty times): a region can be closed and loaded again in a running simulator, after four fixes of what a closed region left behind** (the grid services kept the region in their list, so a second registration was refused; the physics job system's 31 worker threads, the texture sender thread, the scene's timing thread and the scripts' HTTP request pools were made for each region and never ended: 35 threads per cycle, now flat at 67 to 69). **It does not fully hold: resident memory still grows by about 8 MB per cycle** (231 MB after the first, 402 MB after the twentieth; the cause is not found: something keeps each closed scene alive). So **no `POST /v1/running-regions/{id}/restart` route is built** (the brief: "only if H11 holds"): a region restart is offline then online by the caller. A simulator still runs **one region at a time** (`CheckRegionsForSanity`), so online refuses a second region with a new error code, `409 too_many_regions`, before it looks anything up, and "two regions in one process, the other stays up" could not be tested.
- **Online reads this process's definitions again** through the loader it started with (`LoadRegionsStartup.LoadDefinitions`; the admin API loader now also reports the ids it skipped as disabled, which is what `409 region_disabled` rests on), and creates the region as start-up does (`LoadRegionsStartup.BringOnline`). A registration that fails while a region is brought online **closes the half-made scene and throws**; it no longer exits the process (it still does at start-up). A process that started with no region has no shared modules yet and `BringOnline` sets them up first: written, **not exercised by a test**.
- **`nuke` is per region** (the owner's decision 1): `POST /v1/running-regions/{id}/nuke {ownerId, confirm, dryRun}`; `confirm` is the canonical text of `ownerId` (a lower-case UUID, or `all`). It is a job, one heavy job per region (`region_busy`), cancellable between objects, and deletes objects only. A dry run needs the `confirm` too and counts.
- **The blacklist differs from the audit's sheet**: adding an entry (`POST /v1/process/blacklist`) **deletes nothing**, and `POST /v1/running-regions/{id}/blacklist:purge {kind, value, confirm: "purge", dryRun}` is the separate, destructive route that deletes what an entry names (the sheet had a `deleteExisting` flag on the add, which would have made the route's destructiveness conditional and broken the rule that a route is marked destructive or is not). Removing an entry is `DELETE /v1/process/blacklist?kind=&value=` (a query, not a body: proxies drop a `DELETE` body), clearing is `POST /v1/process/blacklist:clear {confirm: "clear"}`. The blacklist file is now `blacklist.txt` under `Util.dataDir()` (rule 11), and a write that fails is logged and reported as `persisted: false`, not thrown.
- **The audit line gained `subject <uuid>`**: the agent, owner, entry or account a request acts on, a `Guid` and so never text.
- **Per-copy memory moved into the shared data with no new mechanism** (decision 4 of 2026-11-17): the three settings are rows of the `gridsettings` table of core upgrade 13 (`registration_enabled`, `default_regions`, `default_logins`; no new table, **no new core upgrade**, so 0015 stays free). Registration is read at each simulator login request (no cache); the lists use the login settings' 5-second cache; **no row means the configuration or the file read at start-up**, and a row (an empty list, `false`) is a value. The routes are `GET`/`PUT /v1/grid/login`, `/default-regions`, `/default-logins` (user server) and `/registration` (grid server): `grid:write` writes, `diagnostics:read` reads (the sheet's reads). The XML-RPC method `set_login_params` **is removed** with the typed route (decision 4), as is its god-level-by-password check.
- **`POST /v1/users/{id}/logoff`** (`sessions:write`) is in the user server's `users` group; the console's `logoff-user` and the route both call `UserLoginService.LogOffAccount`.
- **New error code `too_many_regions`.** `grid` is a new group name; the user server and the grid server each serve their own routes in it.
- **`halcyon-admin`** has every command (two new parameter types: a repeatable list and a switch for `--dry-run`); `running-region stop --keep-stopped --definitions-url URL` sets the definition to `enabled: false` at the other address once the stop is accepted.

### Review fixes of stage 2 (2026-11-18)

- **A blacklist name entry** is 3 to 255 characters of plain text (no control, format, zero-width, combining, separator, private-use or unassigned character) and both matchers are ordinal: an invariant-culture `StartsWith` ignores U+200B and U+00AD, so such an entry matched every object (a purge deleted a region, every rez failed). A purge that would delete more than half of the region's objects needs `"confirmMany": true`.
- **Online** is refused with `409 region_registered_elsewhere` while the grid has the region registered to another process's endpoint (the grid server's acceptance of a second registration is not relied on). To move a region: offline in the process that serves it, then online in the other (tested with two real processes).
- **Offline** persists, kicks, persists again (a failure leaves the region up) and closes; the console's `remove-region` takes the same gate as the jobs; the scene's close joins its heartbeat and timing threads (5 s) before the physics is disposed.
- **Memory (H11, the 8 MB per cycle), investigated.** A test holds a `WeakReference` to a closed scene (`ClosedSceneCollectabilityTests`): **it failed, so a closed scene was kept in memory**, by two things now fixed: `SimStatsReporter`'s running `System.Timers.Timer` (never stopped) and `SurroundingRegionManager`'s heartbeat timer and its three HTTP handlers (never removed); the test passes now. **That did not change the process's resident memory** (still about 8 MB per cycle at 20 cycles, with the 256 MB managed heap limit set too): the growth is **native**. A standalone loop of `JoltWorld` create and dispose (no scene) grows the resident set by about **5.1 MB per world** with the managed heap flat at 2.2 MB, `PhysicsSystem.DisposeNative` being called; **it scales with `JoltWorldLimits.MaxBodies` and friends** (131072 bodies by default: about 5 MB per world; with 8192 bodies about 0.25 MB per world), and `MALLOC_MMAP_THRESHOLD_` does not change it. So most of the growth is Jolt's per-world allocation that is not returned (a leak in the native library or its binding, or the allocator keeping it). **Options, not done:** reuse one physics system across region cycles in a process, or size the limits to what a region needs. The rest of the 8 MB (about 3 MB per cycle) is not accounted for.

## Stage 3 as built (2026-11-18)

Handoff brief 43 stage 3 built the content routes, the estates and the CLI commands. Where the build chose something this record left open, or differs from its text:

- **Scopes added** (and only these, each with routes): `content:read`, `content:write`, `estates:read` and `estates:write`; `administrator` has them by construction, `observer` none of them (`content:read` reads every archive left in the folder). A service token may hold up to 32 scopes and the grantable list is now 23. `diagnostics:write` still waits for stage 4.
- **Content is a file name in one folder** (decision 8) as written, with these details: the name is **ASCII** letters, digits, `-`, `_` and `.` (another script's letters, a full-width dot or a zero-width character would make two names that look alike), and a name that is a directory, an empty file or a special file is `400 invalid_file_name`, not listed. A special file is recognised by having no content (a device, a pipe and a socket report no size, and a file is never opened to find out: opening a pipe blocks). The check order of a content request is: body shape, the name's syntax (`400 invalid_file_name`, the folder untouched), the confirmation, the rate limit, and then the folder (`404 file_not_found`, `409 file_exists`). The audit line carries `file <name>` (`OperationSpec.File`).
- **A save is atomic** through `Halcyon.Framework.AtomicFile`: a temporary `.partial-<id>-<name>` next to the name, renamed when the archive or heightmap is complete (a leftover is removed at start-up and never listed). **The console's `save oar` and `terrain save` gained the same** (they truncated the file first), and a save to an extension with no format is an error (it did nothing, silently).
- **`archives:scan` is per region** (`POST /v1/running-regions/{id}/archives:scan`), not `POST /v1/process/archives:scan` as the sheet had it: stage 3 says every route names its region, and a scan needs a scene's serializer. **It changes nothing**: the console's `scan oar` also records the creators in the `asset_creators` table (a hint a filtered load reads), and a read scope must not write, so the typed scan only reports (`{ creators }`) and the console's behaviour is unchanged. The owner may want a way to record them: a scope for it is not built.
- **`archives:load` is always destructive**, into an empty region too (it also replaces terrain and settings): `confirm` is `load`, a dry run (which also needs it) counts what the archive holds and what the region has. A load keeps the region's **no-copy objects** and does not load the archive's own (the console's rule, kept). **The load was restructured so that it can be cancelled safely**: it reads the whole archive and prepares every object before it touches the region, and holds the archive's terrain and region settings (the console's load applied them as it read) until that point of no return; a job cancelled before it, or an archive that cannot be read, leaves the region as it was; after it a cancel is `409 job_committed`. `ArchiveReadRequest.Load` returns the counts the job reports; the console's `DearchiveRegion` is unchanged for its callers.
- **Terrain routes answer at once, not as jobs** (a 256 by 256 heightmap takes milliseconds), refuse with `409 region_busy` while a job holds the region, and the four that replace the terrain are destructive: `terrain:fill` (`confirm` `fill`), `terrain:revert` (`revert`), `terrain:load` (`load`) and, by the archive, `archives:load`. `terrain:load`'s tile is four flat optional fields (`fileWidth`, `fileHeight`, `startX`, `startY`), not a nested object, so that the command line's request model and the API's are the same list. Heights are meters within -10000 and 10000. The operations are methods of `ITerrainModule` the commander also calls; `rescale` of a flat heightmap is now an error (it divided by zero) and its maximum was wrong when the first height was the highest (an `else if`).
- **Estates, H5 held**: the estate data layer (`MySQLEstateStore`, `IEstateDataStore`) moved to `Halcyon.Framework` (namespaces `Halcyon.Data.MySQL`, `Halcyon.Data`) with no behaviour change, so **the user server serves the estates**. Five routes (`estates` group): `GET /v1/estates`, `GET /v1/estates/{id}`, `PUT /v1/estates/{id}/regions/{regionId}`, `PUT /v1/estates/{id}/owner`, `PUT /v1/estates/{id}/managers`. No route creates or deletes an estate or changes its other settings. The store writes one column or one list at a time (never `replace into estate_settings`, which a running region also does with the values it loaded), an owner or manager must be an account, a region must be one the grid knows (a definition or an estate map entry), and a change of owner or manager revokes the accounts' tokens as the in-world editor does. **A running region keeps the estate it loaded** (its owner, its managers, which estate it is in) until it is taken offline and brought online again: the routes never reach into a region process, and say so. New error code `estate_not_found`.
- **No core upgrade** (0015 stays free), no new table.
- **`halcyon-admin`** has `archive list|scan|load|save`, `terrain fill|elevate|lower|multiply|flip|rescale|bake|revert|load|save` and `estate list|show|put-region|set-owner|set-managers`; two new parameter types (a finite decimal number and a content file name, checked before any request).

## Review fixes of stage 3 (2026-11-18)

- **`nuke` and `blacklist:purge` are cancellable between objects**, as decision 6 says (they were started with `cancellable: false`, so `DELETE /v1/jobs/{id}` was `409 not_cancellable`). A cancelled one keeps what it already deleted and leaves the rest; the one-hour rez bar `nuke` (and a `user` purge) sets stays.
- **Estate owner and managers are refused while a region of the estate runs** (`409 estate_region_running`). A region writes `replace into estate_settings` with the values it loaded (and its manager list) at its next in-world estate save, which would silently undo the API's change (a removed compromised owner would return). "Running" is "registered with the grid": the estate map joined to the grid's `regions` table (the user server needs no address of a region). A crashed region stays registered until it is brought online and offline again, so the check errs towards refusing; the operator takes the regions offline, changes the estate and brings them online. The assignment of a region to an estate is not refused (a region never writes the map back).
- **Terrain operations are judged by their result** (the heights left must be finite and within -10000 to 10000, the range recorded for the terrain format's float heights and the viewer), and `terrain:multiply` by 0 and `terrain:rescale` with equal limits are `400` (they flatten the terrain without `confirm`; use `terrain:fill`).
- **An archive is read within bounds** (`[AdminApi] content_max_archive_mb`, default 2048, covers the file's size and the decompressed bytes of all entries; `content_max_entry_mb`, default 256; the console's commands use the defaults), the XML of an archive's objects and region settings refuses a DOCTYPE (`DtdProcessing.Prohibit`, no resolver), and a dry run of a load is charged as a write.
- **The result of a `content.*` job is redacted for a caller without `content:read`** (`JobRoutes.ForCaller`, on the list, a job, a cancel's answer and the event stream): `jobs:read` alone must not show file names or what an archive held.
- **`content_directory` is checked at start-up** (`ContentDirectoryRules`, in `AdminApiSettings.Problems()`): the API does not start when it is, or contains, the configuration or data directory, or holds a `*.ini` file or `blacklist.txt`; the message names the setting and the reason and quotes no content. The folder is per process.
- **A failed load says whether it reached the point of no return** in the job's error code (`load_failed_region_unchanged`, `load_failed_region_may_be_changed`; `JobFailedException` carries a code and a fixed sentence to the job, never an exception's text).

### Owner decisions of 2026-11-18

1. **The XML object formats stay unbuilt** (decision 5 of 2026-11-17 stands): content is an OAR and a heightmap.
2. **The API's scan does not record asset creators**: a read scope must not write. The console's scan still does.
3. **A running region keeps the estate it loaded** until it is taken offline and brought online again: accepted. (This is the region not *seeing* an API change; the region later *writing back* its stale owner and managers is the separate fix above, `409 estate_region_running`.)
4. **The `observer` template holds `content:read` and `estates:read`** (read-only; it still holds no write scope). A caller with `jobs:read` but not `content:read` does not see the results or file names of `content.*` jobs (review fix F6).

## Stage 4 as built (2026-11-18)

*Review 3 (a fresh-context review of this stage) found six things, all fixed on `brief43-s4-fixes`: the level route could hide the audit lines (above, under "The level route is bounded"); real session ids and circuit codes were logged (a source guard, `LogSecretGuardTests`, now fails a log call that names one, and `docs/security.md` says what is true); `GET /v1/users/password-stats` is a rate-limited read with a 5-second cache; `owners` looks up at most 100 names per request (a remote call each on a cache miss: the rest are listed with `(name not looked up)`); the redaction gained `bearer: x`, `Digest` credentials, escaped quotes, cookie-style `sid`, `session` and `circuit` keys, bare `CAPS/`, `/cap/` and `/offline_hook/` paths, and a conservative cut; and `docs/admin-api.md` states what `observer` now sees and what an operator does if that is too much (a custom template without `diagnostics:read`). The template is unchanged.*

Handoff brief 43 stage 4 built the diagnostics. Where the build chose something this record left open, or differs from its text:

- **One scope added, `diagnostics:write`**, for the one route that changes anything (`PUT /v1/diagnostics/log-level`); `administrator` has it by construction and **`observer` does not** (a write). `diagnostics:read` was already in `observer` (decision 2) and is what reads the log, so an observer reads a process's cleaned log and the names of its agents: that is this record's own scope table ("the log stream" under `diagnostics:read`), kept, and a role that should not see the log is a custom template without the scope. A service token may hold up to 32 scopes and the grantable list is now 24.
- **The reads** (all `diagnostics:read`, each JSON, each with a schema test): `GET /v1/running-regions/{id}/owners` (`{owners: [{ownerId, name, objects, prims}], truncated}`, most prims first, at most 1000, `minPrims` 0 to 10000000), `.../objects/{uuid}` (`{id, localId, name, isRoot, position, root}`, new error code `object_not_found`), `.../agents/{agentId}/capabilities` (`{agentId, capabilities: [names]}`: **names, never a path**) and, in the user server's account routes, `GET /v1/users/password-stats` (`users:read`; five counts: Argon2id, legacy-only, unsalted legacy, blocked, total). The agents list carries the region's id. Owners are named from the account's profile and only the name is read: no email, hash or salt reaches an answer.
- **Not built, with the reason**: **no `queues` route and `show queues` becomes dead**: its per-client report (`LLClientView.Report()`) returns an empty string and nothing fills it in, so the command prints headings and no number and a route would return an empty text per agent (stage 5 proposes deleting both; a real report of a client's queue depth, from `OutboundQueueSize` and `UnackedBytes`, is the owner's call, or a metric); **no `threads` route** (`show threads` was deleted on 2026-11-17: a release build had nothing to show, so there is no underlying value to return); **no `stats` route** (replaced by metrics, ADR 0038; brief 45 removed `show stats`); **no `http-handlers` route** (the brief's route sheet listed one; the audit's verdict, kept, is console-only: it prints the capability uploader paths the simulator registers as stream handlers).
- **The log stream** (`GET /v1/diagnostics/log`) reads **the console appender** (the appender the processes' log configuration names `Console`): `AnsiConsoleAppender` has a new `LogLine` event, raised for every line the appender accepts, and the feed subscribes to it. A command's output goes through the console and not an appender, so it is never in the stream: the stream cannot show one caller another's output, which the console stream (it reads the console's whole output event) cannot promise. The numbering, the scrollback of 1000 lines, resume by `Last-Event-ID`, the gap events, the heartbeat that checks the token again, the lifetime cap, the 16-stream cap per process and the 3-stream cap per administrator are the shared event feed's, the machinery the console stream and `GET /v1/events` use. The simulator, the user server and the grid server serve it (the `diagnostics` group); the console's own tests and the passthrough are unchanged.
- **Redaction is the stream's rule, not only a convention** (`LogRedaction`, documented in `docs/admin-api.md`, "Diagnostics"): every line is cut back to the last whitespace before 8 KiB (review 3: a cut inside a long whitespace-free run could leave up to 39 characters of a secret; such a line with no whitespace at all is now replaced whole) and cleaned **before it is numbered and kept**, so a secret is never in the scrollback either; capability paths, tokens, URL credentials, connection strings, the values of secret-named keys, encoded password hashes, secret-sized blobs, emails and private keys become `[redacted: kind]`; a line that cannot be checked in 250 ms is replaced whole (fail closed). It recognises shapes, not secrets, and says what passes (a short password in a sentence, a capability that is a bare UUID, a 32-digit hash with no key in front of it).
- **The level route is bounded**: `DEBUG`, `INFO`, `WARN` or `ERROR`. `ALL` (below `DEBUG`), `FATAL` and `OFF` are `400`, so one request can neither flood the console nor silence it; the console's `set log level` keeps its range. It sets the console appender's threshold (the terminal's, `docker logs`' and the stream's, as the command does), never the log file's. **Review 3 found that this let a `diagnostics:write` holder act without a trace**: the audit line is written at INFO after the change, the container images have no log file, so setting `ERROR` hid the change's own line and every later one. Fixed: the audit logger is exempt from the console appender's threshold (`AnsiConsoleAppender.AlwaysShow`, a `FilterEvent` override that applies the filter chain and not the threshold to the named loggers; the route registers `AdminAudit.LoggerName`), and the level change writes an `outcome started` audit line before it is applied (`OperationSpec.AuditFirst`, `AuditOutcome.Started`). Tests set `ERROR` on a real console appender and assert every audit line still reaches its tap and the stream, and that no other logger is exempt. A write: the write rate class, an audit line (`op diagnostics.log-level.<level>`, the level one of four fixed words).
- **`halcyon-admin`**: `log tail`, `log set-level --level L`, `running-region owners` and `object`, `agent caps`, `user password-stats`; `running-region agents` shows the region. `log tail` prints `time  level  text` cleaned like everything the server sends, with a line break inside an entry shown as a mark so one entry is one line.
- **No core upgrade** (0015 stays free), no new setting, no new table.
- **Tests**: a schema test for each read; the secret scan (a simulator with a seeded agent, capabilities and an account with an email and password hashes, every GET route of the process and the log stream with hostile lines logged before and while it is open; a mutation that returns an email fails it); the authorisation table, derived from route metadata, now holds the diagnostics group (a reader cannot set the level, a level writer cannot read the log, an observer cannot set it); the redaction rule against hostile lines, ordinary lines that must survive and lines built to be slow; and, against the real simulator and user server with Valkey, the real log streamed, the level set, and no token, password or capability path in what was read.

## Stage 5 as built (2026-11-18)

Handoff brief 43 stage 5 removed the passthrough. **The gate held** (decision 14's four conditions, checked row by row before any deletion and recorded in [docs/admin-operations.md](../admin-operations.md), "What stage 5 removed, and the gate"): no row of the audit is unclassified (121 rows, counted by script), no operator task is console-only, the recipe's test passes (`AdminApiToolkitRecipeTests`: `alert general`, restart with exit code 63, and quit with exit code 64, with a service token that holds `announce:write`, `process:control` and `diagnostics:read` and nothing else, against the real simulator, on the process the supervisor starts after the restart too), and no row is "blocked on scaling" (stage 2 built them). Where the build chose something this record left open:

- **What went, in the decision's order**: the console routes and their code (`Halcyon.AdminApi.Consoles`, the group name `console`, the route groups' registration in the simulator, the user server and the grid server) and their tests (`ConsoleRouteTests`, `ConsoleFeedTests`, `ConsolePassthroughSettingTests`, `AdminApiConsoleTests`: two of its tests, an open stream ending with its token and `hc-database` revoking a running process's tokens, are kept and ported to `AdminApiAccessRevocationTests` on `GET /v1/diagnostics/log`); the setting `[AdminApi] console_passthrough` (an `ObsoleteSettings` row: **one warning** in the simulator, the user server and the grid server, which now runs `ObsoleteSettings.Warn` over its environment; no alias); the scopes `console:execute` and `console:read` (from `AdminScopes`, `Scopes`, the templates, the docs and the OpenAPI document); **core upgrade 15, `remove-console-scopes`**, which deletes the two scopes' rows from `adminapi_account_scopes` and `adminapi_role_template_scopes` (upgrade 7, frozen, still grants them, and 15 runs after it in the same run); `hc-database`'s `--access-grant console:execute` is refused like any non-scope; the framework's console hooks that only the passthrough used (`ConsoleBase.AsApiCaller` and `WithoutInput`, `ICommands.RestrictToTerminal`, `CommandForbiddenException` and `ConsoleInputUnavailableException`). `ConsoleRedaction` **stays**: the in-world region console reads the same output event.
- **The viewer's in-world console no longer runs commands** (found by review 4): the `SimConsoleAsync` capability of an estate manager (`RegionConsoleModule`) handed every line to `MainConsole.Instance.RunCommand` once a god-level estate manager sent `set console on` (reachable when `[Permissions] allow_grid_gods` is true, or permissions are bypassed): `config save`, `command-script`, `quit` and the rest, with no scope, audit line or rate limit, which is the remote console under another name. That branch, and the console-output follower that went with it, are removed. The capability answers **`help` and nothing else**, from its own command table; `set console on` and any other line get "Unknown command". `RegionConsoleModuleTests` sends the lines of a god-level estate manager (`set console on`, `config save`, `quit`, a canary command registered on the process console) and asserts that none runs.
- **What happens to a stored token or template that names a removed scope** (the owner asked for this to be defined and tested): it is **read back without the removed names and the rest is kept, with one log line per name per process**, never an error. A token (`TokenRules.DeserializeDocument`, so both stores and every listing see the clean list; a service token made with `console:execute` alone is valid and holds nothing, so `whoami` and logout work and every other route is `403`), a custom template's rows (`MySQLAdminAccess`, so applying it grants the rest and does not report the dropped names as skipped on every apply) and an account's grant row (the login already ignored a name no account may hold, naming it once) are all handled; the upgrade deletes the rows it can, and cannot revoke a token (tokens are in the shared store). Tests: `TokenStoreContract` (both stores), `AdminAccessStorageTests`, `AuthTests`, the upgrade's own (`SchemaUpgraderTests`, `HalcyonDatabaseToolTests`). **No scope of that name can be made again**: a service token, a grant or a template that names one is `400` (`AdminApiNoConsoleTests`).
- **`/v1/console/*` is `404` on every host** that serves an admin API (the simulator, the user server and the grid server, with a token that holds every scope, with a login and with none; the messaging server and Aperture host none, and the instant-message bridge serves only `im`): `AdminApiNoConsoleTests`, and `NoRemoteConsoleTests` for the scopes, the types and the setting. `NoCommandLineTests` no longer has an allowed place: **nothing in the library or the simulator's route groups may name `RunCommand`, `MainConsole` or `Commands.`**.
- **The commands the owner approved deleting** (decision 5 of 2026-11-17) and the dead ones are deleted, each with a test of absence (`RemovedConsoleCommandsTests`): `save xml`, `load xml`, `save xml2`, `load xml2`, `save prims xml2` (and the file forms of the serializer, `SceneManager`'s five methods, `SceneXmlLoader`'s file readers and writers), the `export` commander (and the three serializers only it used), `load iar` and `save iar` (the inventory archiver module and its writer and interface; `InventoryArchiveReadRequest` stays because two integration tests drive inventory writes through it), the `sun`, `wind` and `tree` commands (and the sun's console setter and parser, the wind's handlers; the modules stay), `trust reload` (both processes), `terrain effect` (and the one compiled-in effect, `ChannelDigger`, and the plug-in table), and **`show queues`** (owner, 2026-11-18: `LLClientView.Report()` returns an empty string; `GetQueuesReport` and `Report()` are deleted; `docs/metrics.md` promises no per-client queue figure, which was checked).
- **What the two stage 2 integration tests lost.** Two tests drove the *local* console's `remove-region` through the passthrough (that it keeps every object, and that it shares the offline job's gate). With the route gone no test can reach the console of a running process, so they were deleted; the close path they pin (`HalcyonBase.CloseRegion`) is covered through the offline route.
- **No change to scopes beyond the two**: the scope list is the stage 4 list less those two (22 service-token scopes, 23 with `auth:login`), and `administrator` is every scope an account may hold with no exception to describe.

### For the owner (stage 5)

1. **Confirm the three console-only commands that carry a doubt**: `edit scale` (a cleanup tool for an operator?), `get script status` (a support read of a script's state), `show http-handlers` (prints capability uploader paths). Each stays at the local terminal; none has a route.
2. **`show modules` and the messaging server's `clear cache` and `register`** are classified not relevant and were **not** in the 2026-11-17 list of deletions, so they stay until you say. None was ever remote.
3. **Old tokens.** The website toolkit's token (made with `console:execute`) works for nothing and the toolkit must be given a new one: `docs/upgrading.md` and the recipe say how.
4. **A grid that runs the toolkit against this release needs the recipe applied before the upgrade is rolled out**, because the old token's only scope no longer exists: the toolkit's grid manager has no working path until then.
5. **H3 stays unverified**: that the toolkit's grid manager calls only `Console.Command` with `alert general`, restart and quit was read on 2026-11-12 and not again; if it calls a `Region.*` method, the typed routes the recipe lists (alerts, offline and online, backup, archives) are the replacement.
