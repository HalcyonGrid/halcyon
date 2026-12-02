# Admin operations: every console command, and what replaces it

For grid operators and whoever writes a tool against the [admin API](admin-api.md). The owner's rule is that **nobody needs the console**: the
console's command lines were the only operator interface until the `/v1` API, and the API's `console` routes were a transition bridge that
[ADR 0019](adr/0019-one-admin-api-opaque-tokens.md) (Amendment 2) and [ADR 0037](adr/0037-typed-operations-in-the-admin-api.md) removed at the end (stage 5, 2026-11-18: [there is no remote console](admin-api.md#there-is-no-remote-console)). This page
is the audit that makes that possible: **every command of every process that has a console, with a verdict**. Nothing is dropped silently.

**Status (stage 5, 2026-11-18): the console routes are removed.** The passthrough (`POST /v1/console/commands`, `GET /v1/console/stream`), the scopes `console:execute` and `console:read`, their grants (core upgrade 15) and `[AdminApi] console_passthrough` are gone, and **no operator task is console-only**: the gate in "What stage 5 removed, and the gate" below was checked row by row before anything was deleted. What remains at the local console is the developer's tool at a terminal, listed by reason in "Commands that remain at the local console". The commands the owner approved deleting as not relevant (2026-11-17) and the dead ones are **deleted**, each with a test that it is not there (`RemovedConsoleCommandsTests`); their rows below keep the verdict and say "Deleted". The rest of this page is the audit as stages 0 to 4 left it, with the stage 5 changes marked.

**Status (stage 4).** Stage 4 built the diagnostics: every `show` read an operator needs is a typed JSON route under `diagnostics:read` (rows below, "built, stage 4"), the process's log is `GET /v1/diagnostics/log` and its level `PUT /v1/diagnostics/log-level` (`diagnostics:write`, new), and the user server's `show password-stats` is `GET /v1/users/password-stats`. Two verdicts changed with what the build found: **`show queues` is dead** (its per-client report is empty, so there is nothing to return) and **`show threads` has no route** (it was deleted on 2026-11-17 and a route would have nothing to show). `show http-handlers`, `show childseeds`, `show remotes`, `show collisions` and `show updates` stay console-only, and no route returns a capability path. ADR 0037, "Stage 4 as built", has the rest.

**Status (stage 2).** Stage 2 built the sessions, moderation (`nuke` per region, the blacklist, `blacklist:purge`), region lifecycle (backup, offline, online, logins) and `grid` rows, and moved the per-copy settings into the shared data (ADR 0037, "Stage 2 as built"): every row of those families below is **built** (the route and the scope are as written, except where the ADR names a difference: `nuke` is `POST /v1/running-regions/{id}/nuke`, the blacklist's add deletes nothing and `blacklist:purge` is new, the removal takes a query), and the rows marked "blocked on scaling" are no longer blocked. **Written by stage 0** of handoff brief 43 (docs only). **Stage 1 has built** the process routes (`GET /v1/process`, `POST` and `DELETE` of `/v1/process/shutdown` and `/restart`), the alert routes, `GET /v1/running-regions` with its agents, and the jobs and events they stand on ([admin-api.md](admin-api.md#typed-operations)); every other route below is still a proposal. The routes in the "typed route" column are **proposals** that
stages 1 to 5 build; their scopes are in [ADR 0037](adr/0037-typed-operations-in-the-admin-api.md) (Accepted by the owner, 2026-11-17). Every row was
checked against the code at commit `2be90d6a` (the tip of `modernize/dotnet11` with brief 44 merged); where a row rests on reading and was not run,
or is a guess, it says so ("hypothesis").

## How the commands were counted

Each process was started and asked `help all` on 2026-11-17: the simulator in standalone and in grid mode (a real region on the MySQL container,
every default module), and the user, grid and messaging servers (grid mode, the Compose-like test grid). Aperture, the inventory service, the offline
message service and the grid pages process have **no console** (Aperture's control surface is the `/CAPS/HTT/` routes the region calls with a shared
token, `docs/aperture/api.md`; it is not an operator surface).

| Process | `help all` lines | Registrations | Brief 43's count | Why they differ |
| --- | --- | --- | --- | --- |
| Simulator, grid mode | 133 | 132 | 128 | `help terrain`, `help export`, `terrain` and `export` (the two commanders' topic entries) are registrations the brief did not count; `sun` also puts one pseudo-entry (a help line, not a command) at the top of the tree |
| Simulator, standalone (**this process no longer exists: standalone mode is removed, ADR 0040**) | 136 | 135 | 131 | the same, plus `create user`, `reset user password` and `show password-stats`, which only a standalone simulator registered (**removed with standalone mode, ADR 0040**) |
| User server | 22 | 22 | 22 | none |
| Grid server | 13 | 13 | 13 | none |
| Messaging server | 12 | 12 | 12 | none |
| **Total** | | **182** (with the standalone three) | 178 | **+4**: the commander topic entries |

Revised 2026-11-17 (brief 47, ADR 0040): the standalone simulator is gone, and with it the three lines only it registered; the counts above are the audit as it was made, the simulator now has the grid-mode row's 132 registrations and the user server keeps its own `create user`, `reset user password` and `show password-stats`.

**Distinct command lines: 148** (the brief said about 144; the same +4). The nine base commands and `help` are registered by each of the four
processes, `trust reload` by two, and `create user`, `reset user password` and `show password-stats` by two. This page has one row per distinct
command line, except that a family whose members differ only by a name the code generates is **one row with its rule**: the five `sun` parameters, and
the wind plugins' parameters (12 across `SimpleRandomWind`, `ZephyrWind` and `ConfigurableWind`, with the plugin-selection lines).
Hypothesis H1 of the brief holds: its counts were right to within the four topic entries; the dynamic families are what a default run registers (the
`[Trees]` module is in the default catalog and registers `tree plant` and `tree active` even with `active_trees = false`).

The in-world region console (`RegionConsoleModule`, the viewer's `SimConsoleAsync` capability for estate managers) answers **`help` and nothing else**: a line the
viewer sends is run only against that module's own command table (which holds `help`), never against the process's console, whoever sent it and whatever their god
level (it used to hand every line to the process's console after a god-level estate manager sent `set console on`; review 4 of stage 5 found it and it was removed,
`RegionConsoleModuleTests`). `set console on` and every other line get "Unknown command". It is a viewer feature, outside this page.

## What an operator needs to know about the console

These findings shape the typed routes; each was read in the code.

1. **Process-global "current region".** `change region <name>` sets `SceneManager.CurrentScene`. With none selected, `ForEachCurrentScene` runs a
   command on **every** scene (`backup`, `show users`, `kick user`, `force update`, `alert general`, the `terrain` commands), while
   `CurrentOrFirstScene` silently picks the **first** (`load oar`, `save oar`, the XML commands, `scan oar`, `show users`' bot lookup). Two commands
   ignore the selection altogether: `nuke` and every `blacklist` form always run on **all** scenes, and `saveportable oar` always on the first.
   **Typed routes take an explicit region id**, never the selection, and never "all" unless the route says so in its name.
2. **Content commands take a path on the process's disk**, relative to its working directory or absolute (`load oar x.oar`, `terrain save x.png`,
   `export save` writing under `exports/`). The typed routes take a **file name inside one configured folder** and nothing else (ADR 0037
   decision 8).
3. **`remove-region` and `delete-region` delete the region's objects, and the rows too.** `RemoveRegion` calls `scene.DeleteAllSceneObjects()`, which calls
   `DeleteSceneObject(sog, false)`, which is `DeleteSceneObject(sog, silent: false, fromCrossing: false, persist: true)`, which calls
   `DataStore.RemoveObject` for each persisted object (hypothesis H2, settled by reading; not run against MySQL). So taking a region out of a process
   with the console **destroys its content**. The typed route takes a region offline and deletes nothing.
4. **`blacklist object owner|creator|name` and `blacklist user` delete objects.** `SceneManager.BlacklistOperation` sets `nukeObjects = true` for those
   four and deletes every matching object in every scene (and `blacklist user` also kicks the user); the entry is saved to `blacklist.txt` in the
   process's **working directory** (not `Util.dataDir()`: a read-only container filesystem fails the save; AGENTS.md rule 11), once per process. The
   typed route adds an entry and deletes nothing unless asked to.
5. **`nuke` always covers every scene of the process** (`m_localScenes`), adds the owner to a one-hour "bad user" list so the objects cannot be
   re-rezzed meanwhile, and with `all` skips attachments.
6. **Per-copy memory behind a balancer.** `login level`, `login reset`, `login text`, `default regions` and `default logins` (user server) set fields
   of one copy's login service; `enable registration` and `disable registration` (grid server) set `m_config.AllowRegionRegistration` of one copy. A
   typed route may not set one copy's memory (AGENTS.md rule 13): these wait for shared settings (`docs/scaling.md`, item 5), or include them.
   `docs/scaling.md` records the login level and text; **the default region and login lists and the registration flag are not in it** (findings for
   the owner). `disable registration` is also wider than its help text says: `GridXmlRpcModule` refuses **every** simulator login request while the
   flag is off, so a registered region that restarts cannot come back, not only "new regions".
7. **`restart` ends the whole process with exit code 63** (`Shutdown(63)`), `quit` and `shutdown` with 64, SIGTERM with 0. `Scene.RestartNow()` runs
   `MainConsole.Instance.RunCommand("restart")`, so an estate manager's in-world "restart region" (a countdown ending in `RestartNow`) also ends the
   process and every region in it. Halcyon has no per-region restart today. Under Compose or Kubernetes the exit is restarted whatever its code
   (`docs/containers.md`).
8. **Only `create user` and `reset user password` prompt**; they took their arguments at a prompt, which no API route can answer, so their routes take every field in the request body (the console's route that failed them with `needs_input` is gone). A missing argument of any other
   command is a silent return or a usage line, which a typed route turns into `400`.
9. **Two commands print capability paths**, which are bearer secrets for an avatar's session: `show caps` and `show childseeds` (no remote
   console carries them now; `show caps` has a route that lists the names only). `show http-handlers` prints every registered handler key and the simulator registers capability
   uploader paths as stream handlers (`capsBase + uploaderPath`), so it **probably** prints some too (hypothesis: not run with a viewer logged
   in). No typed route returns a capability path or a handler key.
10. **The login level is a god-level number.** `login level <n>` refuses viewer logins by accounts whose god level is below `n` (`LoginService`,
    `userProfile.GodLevel < m_minLoginLevel`). That is the in-world meaning of god level that ADR 0036 leaves alone; the typed route keeps the
    behaviour and says so. A second, older way to set it existed, the user server's XML-RPC method `set_login_params` (authenticated by an avatar's password and god level 200 or more); **it is removed** (brief 43 stage 2, ADR 0037): `PUT /v1/grid/login` replaces it.
11. **`show threads` prints one line in a release build**: `ThreadTracker` records threads only `#if DEBUG`, so `GetThreadsReport()` answers "Thread
    tracking is only enabled in DEBUG mode." The row is therefore "not relevant". (Revised 2026-11-17: `ThreadTracker`, `GetThreadsReport()` and the command are deleted; no operator reads a thread list from a release build.)

## The rule behind the verdicts

**Ask "does a Halcyon operator need this?" before "how would its route look?"** (ADR 0037 decision 4). Many commands came with the older simulator code Halcyon
grew from and serve a feature, a mode or a workflow Halcyon does not have or want; those are *not relevant*, get no route, and stage 5 deleted
the ones the owner decided against (each carried its doubt). **An operator's task is never console-only**: it has a route, is covered by another
brief, is read from the metrics, or is not relevant and deleted. *Console-only* is only for a **developer's** tool at a local terminal and the
console's own mechanics. The passthrough is not removed (stage 5) while any row is unclassified or any operator task is console-only.

Verdicts used below:

| Verdict | Meaning |
| --- | --- |
| **route** | A typed route of this brief (named in the last column, with its scope) |
| **brief 11** / **brief 12** | Covered by the accounts and region-definition routes (brief 11, built; this page does not duplicate its routes) or by `halcyon-admin` / `grid init` (brief 12) |
| **metrics** | Read from the metrics backend (ADR 0038, brief 45); there is no route |
| **in-world only** | The operation is an in-world estate or god tool and needs no API (no row needed it) |
| **console-only** | A developer's tool or the console's mechanics, with the reason; stays at the local terminal |
| **dead** | Does nothing, or cannot work; stage 5 proposes deleting it |
| **not relevant** | Serves something Halcyon does not have or want, with the reason and the doubt; no route; stage 5 proposes deleting it |

Columns: *destructive* says what is lost; *input* says whether the command prompts or needs arguments the typed route takes in a body. The routes'
request and response fields are in "Route sheet" below.

## Commands of every process

The nine base commands are registered by `BaseHalcyonServer.StartupSpecific` when the process has a console; `help` by `CommandConsole`.

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `quit` | `Shutdown()`: readiness goes unhealthy, `ShutdownSpecific`, then `Environment.Exit(64)` | process | stops the process | none | **route** | `POST /v1/process/shutdown`, `process:control` |
| `shutdown` | the same handler as `quit` | process | stops the process | none | **route** | the same |
| `forcegc [0\|1\|2\|*\|now]` | `GC.Collect` (help text: "testing/dev only") | developer-only | no | optional generation | **console-only**: a developer's tool | none |
| `set log level <level>` | sets the **console appender's** threshold (not the file log); `ALL`...`OFF` | runtime | no | one level | **route (built, stage 4)**: the route sets `DEBUG`, `INFO`, `WARN` or `ERROR` only; `ALL`, `FATAL` and `OFF` stay at the console (one request cannot flood the console or silence it) | `PUT /v1/diagnostics/log-level`, `diagnostics:write` |
| `show info` | prints the version and the startup directory | runtime | no | none | **route** (the directory is a server path and is left out) | `GET /v1/process`, `diagnostics:read` |
| `show stats` | **removed** (brief 45 stage C; it printed `StatsManager`'s report) | runtime | no | none | **metrics**: statistics are exported over OTLP and read from the backend (`docs/metrics.md`); `show stats`, `Stats_URI`, the statistics JSON and `StatsManager` are gone | none |
| `show threads` | lists tracked threads; in a release build only "Thread tracking is only enabled in DEBUG mode." (finding 11) | runtime | no | none | **not relevant**: prints nothing useful outside a DEBUG build; the runtime meter exports thread-pool and thread data. **Deleted 2026-11-17** with `ThreadTracker` | none |
| `show uptime` | the time now, the start time and the elapsed time | runtime | no | none | **route** | `GET /v1/process`, `diagnostics:read` |
| `show version` | prints the version | runtime | no | none | **route** | `GET /v1/process`, `diagnostics:read` |
| `help [<item>]` | prints the command list or one command's help | console mechanics | no | optional | **console-only**: the console's own mechanics | none |

`help export`, `help terrain`, `export` and `terrain` (simulator) are the commanders' topic entries: **console-only**, mechanics of the `terrain` and
`export` commanders below.

**A process with no region (brief 43 note, brief 11 stage 2).** A region process whose definitions are all disabled (`region_info_source = "adminapi"`, or a web server that answers `<Regions/>`) now starts with no region:
`LoadRegionsStartup` returns before the region modules' `PostInitialize`, which assumes a scene (`LoadImageURLModule` threw a `NullReferenceException`, exit 134). **What that proves is only that start-up completes and the
HTTP server answers ("serving 0 region").** Nothing else was looked at: the console commands that use `SceneManager.CurrentScene` or `CurrentOrFirstScene` (`HalcyonSimulator` uses them in 32 places, among them `show users`, `backup`, `edit scale`
and the `debug` commands, and `SceneManager` has 48 more), the region modules that are only set up when a region is created (so brief 43's "online" in such a process must set them up itself), the health checks
and anything that assumes one scene at start-up are a **known gap**, to be settled with brief 43's H11.

## Simulator (a region process)

Registered by `HalcyonSimulator.RegisterConsoleCommands` unless another file is named. Rows use the first words as the registered command.

### Process, region lifecycle and sessions

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `restart` | `Shutdown(63)`: ends the whole process and every region in it; the supervisor starts it again | process | stops every region and the process | none | **route**: honest about being a process restart | `POST /v1/process/restart`, `process:control` |
| `alert general <message>` | sends a general alert to every agent of the **selected region, or of every region** if none is selected | announcement | no | the message | **route** | `POST /v1/process/alerts`, `POST /v1/running-regions/{id}/alerts`, `announce:write` |
| `alert <first> <last> <message>` | sends an alert to the avatar whose first and last name equal the words, in the selected region or every region | announcement | no | names and message | **route** (by agent id) | `POST /v1/running-regions/{id}/agents/{agentId}/alerts`, `announce:write` |
| `kick user <first> <last> [message]` | kicks every agent whose names **contain** the words (case-insensitive substring, in the selected or every region) and closes it on this side | session | ends the session | names, optional message | **route** (by agent id; the substring match is not carried over) | `POST /v1/running-regions/{id}/agents/{agentId}/kick`, `sessions:write` |
| `teleport user <first> <last> regionName x y z` | force-teleports every agent whose names contain the words to a region by name and position (alerts the agent first) | session | no | names, region name, three integers | **route** | `POST /v1/running-regions/{id}/agents/{agentId}/teleport`, `sessions:write` |
| `backup` | `scene.Backup(true)` for the selected or every region: persist changed objects now | region lifecycle | no | none | **route** (a job) | `POST /v1/running-regions/{id}/backup`, `regions:control` |
| `login enable` | `GridService.RegionLoginsEnabled = true` (the process accepts viewer logins) | region lifecycle | no | none | **route** | `PUT /v1/process/logins`, `regions:control` |
| `login disable` | the same flag, false | region lifecycle | refuses new viewer logins | none | **route** | the same |
| `login status` | logs whether logins are enabled | runtime | no | none | **route** | `GET /v1/process/logins`, `regions:read` |
| `create region <name> <file>` | loads a region from a region file (`regionload_regionsdir` or a path) into the running process: `CreateRegion(new RegionInfo(...), true)` | region lifecycle | no | name, a `.toml` or `.xml` file | **route**: this is "online" (a defined region started in this process); the brief's table did not list it | `POST /v1/running-regions`, `regions:control` |
| `remove-region <name>` | `RemoveRegion(scene, false)`: deletes every non-attachment object **and its persisted row** (finding 3), closes the scene | region lifecycle | yes: the region's content | the name | **route**, but not the same operation: the typed route takes the region offline and **deletes nothing**; the console's object deletion gets no route and is a finding for the owner (probably a bug) | `DELETE /v1/running-regions/{id}`, `regions:control` |
| `delete-region <name>` | the same, and then deletes the region's configuration file | region lifecycle | yes: content and the region file | the name | **brief 11**: a region definition is a row (`DELETE /v1/regions/{id}`); the object deletion is finding 3; the file is the operator's file system | brief 11's `/v1/regions` |
| `change region <name>` | selects the console's current region and prompt | console mechanics | no | a name | **console-only**: the console's own state, which no typed route reads | none |

### Moderation

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `nuke ownerUUID \| all` | deletes every object of the owner (or, with `all`, of everyone except attachments) in **every** scene of the process, persisted rows included, with physics paused, and bars the owner for an hour | moderation | yes: the objects | a UUID or `all` | **route** (a job, `confirm`, `dryRun` counts) | `POST /v1/running-regions/{id}/nuke`, `moderation:write` (per region: the owner's decision) |
| `blacklist object owner <uuid\|first last>` | adds an owner to every scene's blacklist (saved to `blacklist.txt`), bars the owner for an hour **and deletes their objects** (finding 4) | moderation | yes: the owner's objects | UUID or name | **route** (adds the entry; deletes only with `deleteExisting`) | `POST /v1/process/blacklist`, `moderation:write` |
| `blacklist object creator <uuid>` | adds a creator; **deletes every object with a part by that creator** | moderation | yes | UUID | **route** (as above) | the same |
| `blacklist object name <partial name>` | adds a name prefix; **deletes every object whose name starts with it** (case-insensitive) | moderation | yes | a name | **route** (as above) | the same |
| `blacklist user <uuid\|first last>` | adds a user: kicks them if present, bars region entry and rezzing, **deletes their objects** | moderation | yes: the user's objects | UUID or name | **route** (as above) | the same |
| `blacklist remove <uuid\|name>` | removes a UUID from the user, owner and creator lists, or a name from the name list | moderation | no | UUID or name | **route** (the kind is explicit) | `DELETE /v1/process/blacklist`, `moderation:write` |
| `blacklist clear` | empties all four lists in every scene | moderation | lifts every ban | none | **route** (`confirm`) | `POST /v1/process/blacklist:clear`, `moderation:write` |
| `blacklist show` | logs each scene's entries (to the log, not the console output) | moderation | no | none | **route** | `GET /v1/process/blacklist`, `diagnostics:read` |

### Content

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `load oar [--allow-reassign] [--ignore-errors] <oar>` | loads an archive into the selected or first region; not a merge: **deletes every existing object except no-copy ones**, replaces terrain and region settings; **an object whose contents hold an item without the copy permission is left out and counted** (the log says how many; `--allow-reassign` loads them, and can duplicate a no-copy object when the archive is not yours) | content | yes: the region's content | a path, two flags | **route** (a job; `confirm`; `dryRun` counts) | `POST /v1/running-regions/{id}/archives:load`, `content:write` |
| `loadexplicit oar <region> <oar>` | the same, for the named region, with no flags | content | yes | region, path | **route** (the same route: the id is explicit) | the same |
| `load filtered <oar> <uuid\|file> [...]` | the same with only objects owned or created by the listed ids, errors ignored; a file holds one UUID per line | content | yes | path and ids or files | **route**: `allowedIds` is a list in the body, no second file | the same |
| `save oar <oar> <store_assets>` | writes the selected or first region to an archive, with or without assets | content | overwrites the file | path, 0 or 1 | **route** (a job; `overwrite` must be said) | `POST /v1/running-regions/{id}/archives:save`, `content:write` |
| `saveexplicit oar <region> <oar> <store_assets>` | the same, for the named region | content | overwrites the file | region, path, 0 or 1 | **route** (the same route) | the same |
| `saveportable oar <oar> [creator uuid ...]` | writes the **first** region to an archive, assets always included, "suitable for export": only assets created by the listed ids (`ArchiveRegion(path, id, creatorIds)`) | content | overwrites the file | path, creators | **route** (`allowedCreators` in the body, the region explicit) | the same |
| `scan oar <oar>` | reads an archive and logs the creators of its assets; changes nothing | content | no | path | **route** (a job; the result lists the creators; built per region, and it does not record them in `asset_creators` as the console's scan does: stage 3) | `POST /v1/running-regions/{id}/archives:scan`, `content:read` |
| `save xml`, `load xml [-newIDs [x y z]]` | the old XML object format: the code itself logs that it is DEPRECATED and may be removed | content | `load` adds objects | path | **not relevant; deleted 2026-11-18** (stage 5): deprecated by its own message; OAR holds what a grid needs. Doubt: none known | none |
| `save xml2`, `load xml2` | the region's objects as XML2, no assets, terrain or parcels | content | `load` adds objects | path | **not relevant; deleted 2026-11-18** (stage 5): OAR is the grid's archive format and carries everything XML2 lacks. The owner decided to delete it (2026-11-17) despite the doubt that a toolkit may use XML2 (H3, not verified) | none |
| `save prims xml2 [<prim name> <file>]` | saves the prims with a name to XML2 (default name `Primitive`) | content | overwrites a file | name, path | **not relevant; deleted 2026-11-18** (stage 5): as `save xml2` | none |
| `export save <region>`, `export save-all` | the `export` commander: writes a region's (or every region's) objects as XML under `exports/<regionId>/` in the working directory | content | overwrites files | a region name | **not relevant; deleted 2026-11-18** (stage 5, with the serializers only it used): a second archive format with no consumer; it also writes under the working directory (AGENTS.md rule 11) | none |
| `load iar <first> <last> <inventory path> [<archive>]` | loads a user inventory archive through the legacy inventory path; its own help says "EXPERIMENTAL, PLEASE DO NOT USE YET"; registered by the first scene only | content | adds items | names, paths | **not relevant; deleted 2026-11-18** (stage 5, the inventory archiver module with it; `InventoryArchiveReadRequest`, which two integration tests drive inventory writes through, was moved into `tests/Halcyon.IntegrationTests` on 2026-11-18): the help says not to use it, and inventory is now the inventory service's. Doubt: an operator may want to copy an inventory; if so it is a new `content` route against the inventory service, not this | none |
| `save iar <first> <last> <inventory path> [<archive>]` | the same, saving | content | overwrites a file | names, paths | **not relevant; deleted 2026-11-18** (stage 5): as `load iar` | none |

The terrain commander (`terrain <name>`): the console runs it in the selected region or in every region (finding 1); the typed routes name the region.

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `terrain load <file>` | loads a heightmap, the extension chooses the loader | content | yes: replaces the terrain | path | **route** (`confirm`) | `POST /v1/running-regions/{id}/terrain:load`, `content:write` |
| `terrain load-tile <file> <w> <h> <x> <y>` | loads one section of a larger heightmap file (the brief did not list it) | content | yes | path and four integers | **route** (a `tile` field of `terrain:load`) | the same |
| `terrain save <file>` | writes the heightmap to a file | content | overwrites the file | path | **route** | `POST .../terrain:save`, `content:write` |
| `terrain fill <value>` | sets every height to a value | content | yes: the terrain | a number | **route** (`confirm`) | `POST .../terrain:fill`, `content:write` |
| `terrain elevate <amount>`, `terrain lower <amount>` | raises or lowers the heightmap | content | edits the terrain | a number | **route** | `POST .../terrain:elevate`, `.../terrain:lower`, `content:write` |
| `terrain multiply <value>` | multiplies every height | content | edits the terrain | a number | **route** | `POST .../terrain:multiply`, `content:write` |
| `terrain flip <x\|y>` | mirrors the heightmap | content | edits the terrain | a direction | **route** | `POST .../terrain:flip`, `content:write` |
| `terrain rescale <min> <max>` | rescales heights between two values | content | edits the terrain | two numbers | **route** | `POST .../terrain:rescale`, `content:write` |
| `terrain bake` | saves the current terrain as the revert map | content | replaces the revert map | none | **route** | `POST .../terrain:bake`, `content:write` |
| `terrain revert` | loads the revert map into the heightmap | content | yes: the terrain | none | **route** (`confirm`) | `POST .../terrain:revert`, `content:write` |
| `terrain stats` | prints the heightmap's minimum, maximum and mean | runtime | no | none | **console-only**: its own help says "for debugging purposes" | none |
| `terrain newbrushes <bool>` | switches the viewer terrain brushes to experimental ones; its help: "a debug setting and may be removed at any time" | developer-only | no | a boolean | **console-only**: a developer's switch | none |
| `terrain effect <name\|list\|reload>` | runs a terrain plugin effect, lists them or reloads the plugins | content | edits the terrain | a name | **not relevant; deleted 2026-11-18** (stage 5, with the one compiled-in effect, `ChannelDigger`, and the plug-in table): the older simulator's terrain plugins (and `reload` loads them at run time, which rule 1 forbids). The owner decided to delete it (2026-11-17) despite the doubt that a grid might script an effect | none |

### Diagnostics and runtime reads

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `show users [full]`, `show users full` | lists agents of the selected or every region with first name, last name, id and kind (root, child, bot); `full` includes bots and children | runtime | no | none | **route (built)**: every agent, with its kind and its region's id | `GET /v1/running-regions/{id}/agents`, `diagnostics:read` |
| `show regions` | one line per region: name, location, port | runtime | no | none | **route** | `GET /v1/running-regions`, `GET /v1/running-regions/{id}`, `regions:read` |
| `show ratings` | one line per region: name and maturity (PG, MATURE, ADULT) | runtime | no | none | **route** (a field of the running region) | the same |
| `show owners [minPrims]` | per owner of objects: object count, prim count, id, name | runtime | no | optional threshold | **route (built, stage 4)**: per region, most prims first, at most 1000 owners | `GET /v1/running-regions/{id}/owners`, `diagnostics:read` |
| `show object <uuid\|localId>` | logs the part's name, id and position (and its root's) | runtime | no | an id | **route (built, stage 4)** (by UUID; a local id is a console convenience) | `GET /v1/running-regions/{id}/objects/{uuid}`, `diagnostics:read` |
| `show queues` | for each client: its packet queue counters (send, in, out, resend, land, wind, cloud, task, texture, asset) as a formatted text | runtime | no | none | **dead; deleted 2026-11-18** (decided in stage 4, the owner confirmed it the same day): the command, `GetQueuesReport` and `LLClientView.Report()` are gone; `docs/metrics.md` promises no per-client queue figure, and a real report is a new metric (`OutboundQueueSize`, `UnackedBytes`: the owner's call). Was: the per-client report is a method that returns an empty string and nothing fills it in (`LLClientView.Report()`), so the command prints each client's name and the column headings and no number, and a route would return an empty text per agent. No route is built; stage 5 proposes deleting the command and `Report()`. If an operator wants a client's queue depth, it is a new, real report (the UDP client has `OutboundQueueSize` and `UnackedBytes`), or a metric, and is the owner's call | none |
| `show caps [agentId]` | prints each agent's registered capabilities with **their paths** (secret) | runtime | no | optional id | **route, names only (built, stage 4)**: no path is ever returned; the console keeps the paths | `GET /v1/running-regions/{id}/agents/{agentId}/capabilities`, `diagnostics:read` |
| `show childseeds [agentId]` | prints each child agent's seed capability **paths** (secret) | developer-only | no | optional id | **console-only**: secret-bearing, and the neighbour hand-off it shows is a developer's concern | none |
| `show assets [reset]` | **removed** (brief 45 stage C; it logged the asset store's counters: reads, not found, writes, already present, and with `reset` zeroed them) | runtime | `reset` zeroed counters | optional word | **metrics**: `chattel.asset.duration` counts the same events by outcome (`found`, `not_found`, `error`; `stored`, `exists`, `error`) and by source; one difference: a read of the null asset ID is not an asset read and is no longer counted | none |
| `show http-handlers` | prints each HTTP server's registered handler keys (XML-RPC, HTTP, LLSD, stream) | developer-only | no | none | **console-only** (confirmed in stage 4: the brief's route sheet listed `GET /v1/process/http-handlers`, and none is built): a developer's view of the route table; it prints the capability uploader paths the simulator registers as stream handlers, which are secrets (finding 9), and the keys are no operator's task | none |
| `show modules` | lists the loaded shared region modules | developer-only | no | none | **Deleted (2026-11-18, the owner)**: the module list is fixed in `RegionModuleCatalog` (rule 1) and `modules list` prints the same; the command, its handler case and the scene's `Show` report are gone, and `modules list` and `modules unload` stay. A test of absence is in `RemovedConsoleCommandsTests` | none |
| `show remotes` | per root agent: its remote presences (region handle, host, state) | developer-only | no | none | **console-only**: a developer's view of the inter-region presence state | none |
| `show collisions` | the physics engine's collision dump | developer-only | no | none | **console-only**: a physics developer's tool | none |
| `show updates [delta\|total]` | logs the objects posting the most updates | developer-only | no | one word | **console-only**: a developer's lag-hunting aid | none |
| `show password-stats` (standalone only) | **removed with standalone mode (ADR 0040)**; it counted accounts by hash kind and blocked ones (ADR 0021) on the simulator; the user server keeps its own line (below) | account | no | none | **removed with standalone mode (ADR 0040)**; the route is the user server's alone (or brief 11 if it adds it first) | `GET /v1/users/password-stats`, `users:read` |
| `httprequest queuelength` | reports the LSL HTTP request queue length | developer-only | no | none | **console-only**: a diagnostic of one scripting module, no operator need known | none |
| `httprequest debug <level>` | switches debug logging of that queue | developer-only | no | a level | **console-only**: a developer's switch | none |

### Accounts (standalone only; removed with standalone mode, ADR 0040)

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `create user [first [last [pass [x y [email]]]]]` | **removed with standalone mode (ADR 0040)**; it was `UserAdminService.AddUser`, prompting for a missing argument, and in grid mode a notice said to use the user server | account | no | prompts | **removed with standalone mode (ADR 0040)**; the user server keeps its own line | `POST /v1/users` (served by the user server) |
| `reset user password [first [last [password]]]` | **removed with standalone mode (ADR 0040)**; it was `ResetUserPassword`, prompting | account | replaces a password | prompts | **removed with standalone mode (ADR 0040)**; the user server keeps its own line | `PUT /v1/users/{id}/password` (served by the user server) |

### Developer-only and runtime switches

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `force update` | schedules a forced full update of every object to every client | developer-only | no | none | **console-only**: a client-sync debugging aid | none |
| `debug scene <scripting> <collisions> <physics>` | turns scripts, collision events and physics off or on in the selected region (`Scene.SetSceneSwitches`; not stored: a region that starts again runs everything its settings allow) | developer-only, and an operator's lag-storm lever | stops scripts and physics (stores nothing; a script that is started again resumes from the state stored with its object) | three booleans | **route (2026-11-18, the owner)**: `PUT /v1/running-regions/{id}/debug` with `{ scripting?, collisions?, physics? }` (`true` runs, at least one given), `GET` the same path for the state (`diagnostics:read`). No `confirm`: it deletes nothing. The local command stays for a developer at a terminal and calls the same `Scene.SetSceneSwitches` | `regions:control` |
| `debug crossings <0\|1>` | region-crossing debug logging | developer-only | no | 0 or 1 | **console-only** | none |
| `debug oars <level>` | archive debug level | developer-only | no | 0 to 255 | **console-only** | none |
| `debug http [level]` | HTTP request logging level 0 to 6 (`MainServer`) | developer-only | no | optional level | **console-only** | none |
| `debug eq [0\|1]` | logs every event queue message to clients | developer-only | no | 0 or 1 | **console-only**: logs avatar traffic | none |
| `debug permissions <true\|false>` | permission-check debug logging | developer-only | no | boolean | **console-only** | none |
| `bypass permissions <true\|false>` | turns every permission check off in the selected region | developer-only | weakens every permission | boolean | **console-only**: it must stay at a local terminal, a typed route for it would be a way to disable a region's permissions remotely | none |
| `force permissions <true\|false>` | with bypass on, forces every check to the value | developer-only | as above | boolean | **console-only**: as `bypass permissions` | none |
| `edit scale <name> <x> <y> <z>` | resized every object whose root part has the name, in the selected or every region | developer-only | edited objects | name, three numbers | **Deleted (2026-11-18, the owner)**: it edited every object of that name in every region with no owner check and could damage content; nothing replaces it. A test of absence is in `RemovedConsoleCommandsTests` | none |
| `predecode-j2k [threads]` | pre-decodes every texture's JPEG 2000 layer data into the decoder's cache | developer-only | no | optional integer | **console-only**: a warm-up aid | none |
| `get script status [itemId]` | prints a script's run state, memory, next wakeup, current event and function | developer-only | no | an id | **console-only**: for script authors. Doubt: an operator's support read; if wanted it is `GET .../scripts/{itemId}` under `diagnostics:read` | none |
| `trace disable all` | stops every script trace | developer-only | no | none | **console-only** | none |
| `modules list` | lists the loaded shared modules | developer-only | no | none | **console-only** | none |
| `modules unload <name>` | unloads a running shared module | developer-only | removes a module's service | a name | **console-only**: a developer's tool | none |
| `config get <section> <field>` | reads a setting from the live configuration (secrets redacted in the API's output only) | developer-only | no | two words | **console-only**: `config get` reads secrets | none |
| `config set <section> <field> <value>` | merges a value into the live configuration (most settings are read at start) | developer-only | no | three words | **console-only** (already `RestrictToTerminal`) | none |
| `config save` | writes the configuration to the ini file path | developer-only | overwrites a file | none | **console-only** (already `RestrictToTerminal`) | none |
| `command-script <file>` | runs the commands in a file | developer-only | anything | a path | **console-only** (already `RestrictToTerminal`): a way to run any command | none |

### Not relevant, and dead

| Command | What it does (from the code) | Verdict | Reason |
| --- | --- | --- | --- |
| `clear assets` | `HandleClearAssets` is an empty method ("NOP") | **dead** | AGENTS.md rule 7: the simulator caches no assets. **Deleted 2026-11-17** (handler and registration) |
| `trace script [itemId]` | `TraceScript` is an empty method | **dead** | does nothing. **Deleted 2026-11-17** (handler and registration; `trace disable all` stays) |
| `Add-InventoryHost <host>` | registered to `RunCommand`, which has no case for it | **dead** | does nothing. **Deleted 2026-11-17** (the registration) |
| `modules load <name>` | prints that modules can no longer be loaded at run time | **dead** | ADR 0012: no run-time loading. **Deleted 2026-11-17** (the registration and the `load` case of `HandleModules`; `modules list` and `modules unload` stay) |
| `trust reload` | re-reads `trustednetworks.txt` (the default list if the file is missing) | **not relevant; deleted 2026-11-18** (stage 5, in both processes; `TrustManager` still reads the file at start) | The list only gates the user server's messaging-server calls (`MessageServersConnector`); a restart rereads it. Doubt: reloading without a restart; with several user server copies it would be per copy |
| `sun`, and `sun year_length\|day_length\|day_night_offset\|update_interval\|day_time_sun_hour_scale` (6 registrations, one row) | prints or sets a sun parameter of the selected region in memory | **not relevant; deleted 2026-11-18** (stage 5: the commands, `SetSunParameter` and the parser only they used; the `[Sun]` keys and the module stay) | The same settings are `[Sun]` keys read at start; a change is lost at restart. The owner decided to delete it (2026-11-17) despite the doubt that an operator may want live tuning of the day length |
| `wind`, `wind base wind_plugin <name>` (3), `wind base wind_update_rate`, and each plugin's parameters (`SimpleRandomWind` 1, `ZephyrWind` 6, `ConfigurableWind` 5): 17 registrations, one row | prints or sets a wind parameter or the active plugin of the selected region in memory | **not relevant; deleted 2026-11-18** (stage 5: the commands and their handlers; the `[Wind]` keys and the module stay) | The same settings are `[Wind]` keys read at start; a change is lost at restart. Deleted by the same decision as `sun`. **Since brief 79c the wind is set again by a route**, `PUT /v1/running-regions/{id}/wind` (`regions:control`, not stored), because objects now feel it |
| `tree plant`, `tree active <bool>` | the optional TreePopulator module: plants trees, or switches its activity (default off) | **not relevant; deleted 2026-11-18** (stage 5: the commands; the optional module stays) | the older simulator's automatic tree growth, off by default; no Halcyon workflow uses it |

## User server

Registered by `UserServerCommandModule` (13) plus the nine base commands and `help`.

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `create user [first [last [pass [x y [email [uuid]]]]]]` | `AddUser` (the starting folders and rows); **prompts** for a missing argument; an existing name is logged as an error | account | no | prompts | **brief 11** | brief 11's `POST /v1/users` |
| `ensure user <first> <last> <pass> <x> <y> <email> [uuid]` | the same, but an existing account is left as it is (for start-up command files: the Compose test grid's account) | account | no | all arguments | **brief 11** and **brief 12** (an idempotent create: `POST /v1/users` with a key, `grid init`) | brief 11's route |
| `ensure test-data <first> <last> <friend first> <friend last>` | **test grids only** (brief 59): makes the two accounts friends with every right, puts both in the group "Halcyon Testers" (the first founds it, the second holds its extra role) and gives each a "Test Kit" inventory folder; every part does nothing when it is already there, and nothing an account owns is changed. **Refused, with nothing made, unless the two accounts have the test accounts' fixed ids** (`5d8a2c10-0000-4000-8000-000000ac0001` and `...ac0002`, which the start-up file gives them); each part runs on its own. Rows are written straight to the friend, group and inventory tables: no route makes any of them | test data | no | all arguments | **stays in the command file** (a test grid's start-up; no route is proposed: an operator of a real grid has no use for it) | none |
| `reset user password [first [last [new password]]]` | `ResetUserPassword`; prompts | account | replaces a password | prompts | **brief 11** | brief 11's `PUT /v1/users/{id}/password` |
| `show password-stats` | counts accounts by hash kind and blocked ones | account | no | none | **route (built, stage 4)** | `GET /v1/users/password-stats`, `users:read` |
| `login level <n>` | sets this copy's minimum **god level** to log in to a viewer (finding 10); `login reset` sets 0 | grid setting | refuses logins below the level | an integer | **route**, built in stage 2 (the setting is a shared row of `gridsettings`) | `PUT /v1/grid/login`, `grid:write` |
| `login reset` | sets the level to 0 | grid setting | no | none | **route**, built in stage 2 | the same |
| `login text <text>` | sets the login welcome text (the console passes only the first word) | grid setting | no | text | **route**, built in stage 2; the route takes the whole text | the same |
| `default regions [file]` | with no file, logs this copy's list of fallback region locations; with a file, **replaces the list from a file on the server's disk**, in memory | grid setting | replaces the list | optional path | **route**, built in stage 2 (a shared row; a typed list, no path) | `GET`, `PUT /v1/grid/default-regions`, `grid:write` (the read `diagnostics:read`) |
| `default logins [file]` | the same for the first-login locations of new accounts | grid setting | replaces the list | optional path | **route**, built in stage 2 | `GET`, `PUT /v1/grid/default-logins`, `grid:write` |
| `logoff-user <first> <last> <message>` | looks the user up, finds the region they are on through the grid server, tells it to log them off and marks the agent offline | session | ends the session | names, message | **route** (by user id; a `users` group route: brief 11's group takes it) | `POST /v1/users/{id}/logoff`, `sessions:write` |
| `test-inventory` | posts `RootFolders` for the last account created in this session to the inventory URL and ignores the answer | developer-only | no | none | **dead**: a probe whose result nothing reads (`m_lastCreatedUser` is empty unless an account was just created). **Deleted 2026-11-17** (the registration, the case and the field) | none |
| `trust reload` | as the simulator's | | | | **not relevant; deleted 2026-11-18** (see above) | none |

## Grid server

Registered by `GridServerPlugin` (3) plus the base commands and `help`.

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `enable registration` | `m_config.AllowRegionRegistration = true` on this copy | grid setting | no | none | **route**, built in stage 2: the flag is the shared row `registration_enabled` | `PUT /v1/grid/registration {enabled}`, `grid:write` |
| `disable registration` | the flag false: `GridXmlRpcModule` then refuses **every** simulator login request, so a registered region that restarts cannot register again (finding 6) | grid setting | blocks regions starting | none | **route**, built in stage 2 | the same |
| `show status` | logs whether registration is enabled | grid setting | no | none | **route** | `GET /v1/grid/registration`, `diagnostics:read` |

## Messaging server

Registered by `Main.cs` (2) plus the base commands and `help`. The messaging server hosts no admin API and gets none from this brief (ADR 0031).

| Command | What it does (from the code) | Class | Destructive | Input | Verdict | Route and scope |
| --- | --- | --- | --- | --- | --- | --- |
| `clear cache` | clears this copy's presence and region cache and prints the number of entries | runtime | forgets cached presence | none | **not relevant; local-only, kept (owner 2026-11-18)**: per copy, no API host, and the presence work (`docs/scaling.md`, item 6) is what changes presence. Doubt: an operator's recovery action; a restart does the same | none |
| `register` | deregisters from and registers with the user server again | runtime | no | none | **not relevant; local-only, kept (owner 2026-11-18)**: as above. Doubt: recovery after a user server restart; if a messaging server does not register again by itself (not checked), the fix is automatic re-registration, not a route | none |

## What the old XML-RPC remote admin had that the console lacks

Deleted by brief 10 stage 5 (`git show 708ccb81^:src/Halcyon/Startup/RemoteAdminStartup.cs`). The toolkit's grid manager used only
`Console.Command` with `alert general`, restart and quit as far as ADR 0019 records (hypothesis H3: that page was read on 2026-11-12 and **not read
again for this page**; if it calls `Region.*`, those routes move up to stage 1).

| Method | What it did | Verdict | Route |
| --- | --- | --- | --- |
| `Region.Restart` | a 30-second countdown on one region, ending in `Scene.RestartNow`, which restarts **the process** | **route** | `POST /v1/process/restart` with `delaySeconds`, and `POST /v1/running-regions/{id}/restart` only if hypothesis H11 holds |
| `Region.SendAlert` | a general alert to one region by name | **route** | `POST /v1/running-regions/{id}/alerts` |
| `Region.Shutdown` | an alert, then an alert each minute and `Shutdown()` (the process) after a delay | **route** | `POST /v1/process/shutdown` with `delaySeconds` |
| `Region.Backup` | `SaveExplicitOar` (an archive, not the console's `backup`) | **route** | `archives:save` |
| `Region.Restore`, `Region.LoadOAR` | `DearchiveRegion` (the same call) | **route** | `archives:load` |
| `Region.SaveOAR` | `ArchiveRegion` | **route** | `archives:save` |
| `Region.ChangeParcelFlags` | set or clear a flag mask on **every parcel** of a region | **not relevant** | no console equivalent, no known caller (H3). Doubt: an emergency region-wide switch for a grid manager; if the owner knows of a use it is one `regions:control` route |

## Gaps in the other direction

There is **no console command for estates** (nothing registers `estate_*`: estate work is in-world or in the database) and **none for a god level**
(`create user` has no level argument and there is no `set god level`). "A typed route per command" gives neither; both are ADR 0033 and brief 11
features, not console parity. Stage 3 built the minimum ADR 0033 point 2.6 names (list and show estates, put a region in an estate, set an owner and
managers), **served by the user server**: `MySQLEstateStore` (the estate data layer) moved from `Halcyon.Region` to `Halcyon.Framework`, which is all hypothesis H5 needed (its
dependencies were already in the framework). `GET /v1/estates`, `GET /v1/estates/{id}`, `PUT /v1/estates/{id}/regions/{regionId}`, `PUT /v1/estates/{id}/owner` and `PUT /v1/estates/{id}/managers`
([admin-api.md](admin-api.md#estates)).

## Route sheet

Every route has one scope, deny by default; destructive ones take `confirm` (ADR 0037 decisions 2 and 7). Region and process routes act on the process
that answers. Fields are request then response. The names are proposals for the owner to read.

**Process** (all hosts, `restart` simulator only)
- `GET /v1/process` (`diagnostics:read`): response `{ name, version, startedAt, uptimeSeconds, runId, regions: [{id, name}] (simulator), exitCodes: {restart: 63, shutdown: 64, signal: 0} }`.
- `POST /v1/process/shutdown`, `POST /v1/process/restart` (`process:control`, destructive): request `{ delaySeconds?, message?, runId?, confirm }`; `202` with a job while counting, or `200 { exitCode, runId }`. `DELETE` on the same path cancels a countdown.
- `PUT /v1/diagnostics/log-level` (`diagnostics:write`): `{ level }` (`DEBUG`, `INFO`, `WARN` or `ERROR`; `ALL`, `FATAL` and `OFF` are not set through the API) answers `{ level, previous }`; `GET /v1/diagnostics/log` (`diagnostics:read`, server-sent events: the log, cleaned of secrets, never a command's output).

**Announce** (simulator, `announce:write`): `POST /v1/process/alerts`, `POST /v1/running-regions/{id}/alerts`, `POST /v1/running-regions/{id}/agents/{agentId}/alerts`, each `{ message }`; response `{ delivered }`.

**Running regions** (simulator): `GET /v1/running-regions`, `GET /v1/running-regions/{id}` (`regions:read`): `{ id, name, locationX, locationY, port, maturity, agentCount, jobs }`. `POST /v1/running-regions/{id}/backup` (a job), `POST /v1/running-regions` `{ regionId }` (online, a job), `DELETE /v1/running-regions/{id}` `{ confirm, delaySeconds?, message?, dryRun? }` (offline, a job, deletes nothing), `POST /v1/running-regions/{id}/restart` (**not built**: H11 does not fully hold, memory grows 8 MB per cycle; ADR 0037 "Stage 2 as built"), `PUT /v1/process/logins` `{ enabled }` (`regions:control`); `GET /v1/process/logins` (`regions:read`).

**The lag-storm lever** (simulator; built in the console leftovers, ADR 0037 "Console leftovers, 2026-11-18"): `PUT /v1/running-regions/{id}/debug` (`regions:control`) `{ scripting?, collisions?, physics? }` (`true` runs, `false` stops; at least one) answers `{ scripting, collisions, physics }`; `GET` the same path (`diagnostics:read`) answers the same. Not stored, no `confirm` (deletes nothing).

**Sessions** (`sessions:write`): `POST /v1/running-regions/{id}/agents/{agentId}/kick` `{ message? }`; `.../teleport` `{ regionName, x, y, z }`; user server `POST /v1/users/{id}/logoff` `{ message }`.

**Moderation** (simulator, `moderation:write`; built in stage 2, ADR 0037 "Stage 2 as built"): `GET /v1/process/blacklist` (`diagnostics:read`) `{ entries: [{kind, value}] }`; `POST /v1/process/blacklist` `{ kind: owner|creator|name|user, value }` (**deletes nothing**); `DELETE /v1/process/blacklist?kind=&value=`; `POST /v1/process/blacklist:clear` `{ confirm: "clear" }`; **per region**: `POST /v1/running-regions/{id}/nuke` `{ ownerId | "all", confirm, dryRun? }` and `POST /v1/running-regions/{id}/blacklist:purge` `{ kind, value, confirm: "purge", dryRun? }` (jobs; a dry run answers `{dryRun, objects, prims}`).

**Content** (simulator; `file` is a name in `[AdminApi] content_directory`, never a path): `GET /v1/process/content` (`content:read`) `{ files: [{name, size, modified}] }`; `POST /v1/running-regions/{id}/archives:scan` `{ file }` (`content:read`, a job, result `{ creators }`; per region, built in stage 3); `POST /v1/running-regions/{id}/archives:load` `{ file, allowReassign?, ignoreErrors?, allowedIds?, confirm, dryRun? }` and `archives:save` `{ file, storeAssets, allowedCreators?, overwrite? }` (`content:write`, jobs); `POST .../terrain:{fill|elevate|lower|multiply|flip|rescale|bake|revert|load|save}` (`content:write`; `load` takes `{ file, tile? }`).

**Grid settings** (`grid:write`; the reads `diagnostics:read`): user server `GET`/`PUT /v1/grid/login` `{ minLevel, text }`, `GET`/`PUT /v1/grid/default-regions` and `/v1/grid/default-logins` `{ locations: [string] }`; grid server `GET`/`PUT /v1/grid/registration` `{ enabled }`. None ships until its state is shared.

**Diagnostics** (`diagnostics:read`; built in stage 4, ADR 0037 "Stage 4 as built"): `GET /v1/running-regions/{id}/agents` `{agents: [{id, name, kind, regionId}]}`, `.../owners?minPrims=` `{owners: [{ownerId, name, objects, prims}], truncated}`, `.../objects/{uuid}` `{id, localId, name, isRoot, position, root}`, `.../agents/{agentId}/capabilities` `{agentId, capabilities: [names]}` (never a path); `GET /v1/users/password-stats` (`users:read`, the user server) `{argon2id, legacyOnly, unsaltedLegacy, blocked, total}`; **no `queues`** (dead), **no `threads`** (deleted) and **no `stats`** (metrics, ADR 0038; brief 45 removes `show stats`). The log: `GET /v1/diagnostics/log` (`diagnostics:read`, server-sent events: the process's log lines, cleaned of secrets at the stream, never a command's output) and `PUT /v1/diagnostics/log-level` (`diagnostics:write`).

**Jobs** (every API host, `jobs:read`; cancelling needs the starting scope): `GET /v1/jobs`, `GET /v1/jobs/{id}`, `DELETE /v1/jobs/{id}`, `GET /v1/events` (server-sent events).

## Tallies

A row is a distinct command line, or a family with its rule (the sun, wind and tree rows, and rows that name two registrations of one thing, such as `show users [full]` and `show users full`). Counted from the tables above by script on 2026-11-18
(stage 5, which also counted that no row is unclassified); the registrations behind the rows are the 182 counted at the start and did not change with a verdict (stage 5 then deleted the ones marked "deleted").

| Verdict | Rows |
| --- | --- |
| **route** (typed here) | 59 |
| **brief 11** (accounts and region definitions; `ensure user` also brief 12) | 4 |
| **metrics** | 2 |
| **in-world only** | 0 |
| **console-only**, by reason: developer-only (including the commands the doubts name), the console's own mechanics (`help`, `change region`) and secret-bearing (`show childseeds`); the four commander topic entries are the same kind and have no row | 30 |
| **dead** (all deleted) | 6 |
| **not relevant** (15 rows deleted in stage 5, in the console leftovers or before (`show modules`, 2026-11-18, is the newest; `edit scale` the one before); the messaging server's two stay at the local terminal, local-only and kept (owner, 2026-11-18); the user server's `trust reload` is the same command as the simulator's, counted in each table) | 17 |
| **removed with standalone mode** (ADR 0040) | 3 |
| **Unclassified** | **0** |
| **Total rows** | 121 |

**No operator task is console-only.** The console-only rows are developer switches and debugging aids, the console's own state and one secret-bearing view; the two doubts the owner may still want to settle (`get script status`, `show http-handlers`) are named in the gate below; the third (`edit scale`) was settled on 2026-11-18 by deleting the command, and `debug scene` was given a typed route (ADR 0037, "Console leftovers, 2026-11-18").

## What stage 5 removed, and the gate

ADR 0037 decision 14 allowed the passthrough to go **only if** four things held. They were checked on 2026-11-18, before the routes were deleted:

1. **No row of this page is unclassified.** Every row of the tables above has a verdict (route, brief 11 or 12, metrics, console-only with its reason, dead, or not relevant with its reason and doubt); the tallies below were counted again by script and add up to the registrations counted at the start.
2. **No operator task is console-only.** The console-only rows were read one by one: they are developer switches and debugging aids, the console's own state and one secret-bearing view (list below). Every task an operator does has a route or is deleted: process control, alerts, region lifecycle, sessions, moderation, content, terrain, the grid's settings, estates, the reads (`show users|regions|ratings|owners|object|caps`, `show info|uptime|version`, `show password-stats`, the log and its level) and the accounts (brief 11). Three console-only rows carried a doubt that an operator might want a route one day and were reported to the owner rather than decided: `edit scale` (resizes every object of a name: a cleanup tool), `get script status` (a support read of a script's state) and `show http-handlers` (kept console-only because it prints capability uploader paths). **The owner settled the first on 2026-11-18: `edit scale` is deleted**, and the same day gave `debug scene` its typed route; the other two stay console-only.
3. **The recipe's test passes** with a service token holding `announce:write`, `process:control` and `diagnostics:read` and no console scope, against the real simulator (`AdminApiToolkitRecipeTests`: `alert general`, restart with exit code 63 and the same token working on the process the supervisor starts, quit with exit code 64).
4. **Every "blocked" row of stage 2 is resolved.** The rows that waited on shared settings (`login level|reset|text`, `default regions|logins`, `enable|disable registration`) were built in stage 2 as rows of `gridsettings` that every copy reads (ADR 0037, "Stage 2 as built"), with two-copy tests; no row of this page says "blocked" any more.

What was removed, in this order so that no step left a half-removed state: (1) the recipe's test; (2) the console routes (`Halcyon.AdminApi.Consoles`, the three route groups' registrations in the simulator, the user server and the grid server, the group name `console`), their tests and `AdminApiConsoleTests`
(its two tests about hc-database and idle logins are ported to `AdminApiAccessRevocationTests` on `diagnostics:read` and `GET /v1/diagnostics/log`); (3) the setting `console_passthrough` (an `ObsoleteSettings` row: one warning in the simulator, the user server and the grid server, no alias); (4) the scopes from `Scopes.cs`, `AdminScopes`
(the framework's), the templates, the docs and the OpenAPI document; (5) core upgrade 15, `remove-console-scopes`, which deletes the grants and the custom templates' rows; a token or template that still names a removed scope is read back without it, with one log line (`AdminScopes.Removed`; `TokenRules` and `MySQLAdminAccess`); (6) the hooks of the console that only the
passthrough used (the API-caller scope, `RestrictToTerminal`, the no-input scope and the exceptions they threw); (7) the docs, `AGENTS.md`, the release notes and [upgrading.md](upgrading.md#the-remote-console-is-removed-handoff-brief-43-stage-5).

Two integration tests of stage 2 drove the **local** console's `remove-region` through the passthrough to show that it no longer deletes a region's objects and that it shares the offline job's gate; with the route gone they have no way to reach the console of a running process, and were deleted. The code they pin (`HalcyonBase.CloseRegion`, one close path for the console and the job) is covered through the offline route by `AdminApiRegionLifecycleTests`.

## Commands that remain at the local console, and why

The local console of each process is the developer's tool at a terminal; nothing remote reaches it and nothing an operator needs depends on it. By reason:

| Reason | Commands |
| --- | --- |
| **Developer-only** | `forcegc`, `force update`, `debug crossings|oars|http|eq|permissions` (`debug scene` stays for a developer at a terminal and has a route as well, below), `bypass permissions`, `force permissions` (a typed route would be a way to disable a region's permission checks remotely), `predecode-j2k`, `get script status` (doubt above), `trace disable all`, `modules list|unload`, `terrain stats`, `terrain newbrushes`, `show collisions`, `show updates`, `show remotes`, `httprequest queuelength|debug`, `config get|set|save` (`config get` reads secrets), `command-script` (runs any command from a file) |
| **Secret-bearing** | `show childseeds` and `show http-handlers` (they print capability paths, which are bearer secrets; `show caps` has a route that returns the capability **names** only) |
| **The console's own mechanics, and what only a terminal can do** | `change region`, `help` and the `terrain`/`export`-style topic entries of the commanders, the levels `ALL`, `FATAL` and `OFF` of `set log level` (the route takes `DEBUG`, `INFO`, `WARN` and `ERROR`: one request cannot flood the console or silence it), `ensure user` for a start-up command file (the Compose test grid's account; `create user` and `reset user password` have routes) |
| **Not relevant, local-only, kept** (owner, 2026-11-18; never remote: the messaging server has no admin API) | the messaging server's `clear cache` and `register` |

**Deleted in stage 5** (the owner's decisions of 2026-11-17 and 2026-11-18, each with a test of absence in `RemovedConsoleCommandsTests`, which starts from the real registrations): `save xml`, `load xml`, `save xml2`, `load xml2`, `save prims xml2`, the `export` commander (`export save`, `export save-all`), `load iar`, `save iar`, `sun` and its five parameters, `wind` and its plugins' parameters, `tree plant`, `tree active`,
`trust reload` (the simulator's and the user server's), `terrain effect`, `edit scale` (2026-11-18, the owner: it resized every object of a name in every region with no owner check; nothing replaces it), `show modules` (2026-11-18, the owner: the module list is fixed in the code and `modules list` prints the same; `modules list` and `modules unload` stay), `show queues` (with `GetQueuesReport` and `LLClientView.Report()`; the metrics catalog ([metrics.md](metrics.md)) promises no queue figure), and `debug packet <level>` (2026-11-22, the owner, with the `[Statistics.Binary]` packet header files: it printed every packet to standard output, past the log's redaction and with no bound; a developer who needs a viewer's traffic compares it with [halcyon-wire](wire-comparison.md), and nothing replaces it in the simulator). Deleted earlier: `clear assets`, `trace script`, `Add-InventoryHost`, `modules load`, `test-inventory`, `show threads`, `show stats`, `show assets`.

