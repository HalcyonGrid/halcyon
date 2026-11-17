# 0040. Standalone mode is removed; the simulator runs only as a grid region

- Status: Accepted (the decision is the owner's, 2026-11-13, issue #35; written down 2026-11-17 with handoff brief 47, which implements it)
- Date: 2026-11-13
- Decided by: the owner
- Amends: 0012 (the communications seam, "standalone, grid", has one implementation and goes). Supersedes the part of 0019, 0036 and 0037 that described a standalone simulator serving `auth` and the access routes.

## Context

The simulator has two ways to run, chosen by `[Startup] gridmode` (default `false`; the `-g` and `--gridmode` switches). In standalone mode it is its own user, inventory and grid services: it keeps accounts in a database it opens itself, serves its own login, makes its own `get_grid_info`, and registers `create user`, `reset user password` and `show password-stats` on its console. In grid mode it is a region that reaches the user, grid and messaging servers the way ADR 0029 says a region reaches a service.

Issue #35 asked to remove standalone mode so that the code is only how the system runs in practice. The 2026-11-12 triage recommended keeping it, because an earlier discussion had concluded it was the easy way to try the software. **On 2026-11-13 the owner overruled that and decided to remove it.** The reasons that stand:

- The code should be how grids run. Every container (ADR 0028: images, Compose and Kubernetes are grid only, "standalone gets no image") and every grid the project runs are grid mode. A second way to run keeps a second set of start-up, login, account, inventory and console code alive for a mode nobody ships.
- The tests already boot grid mode: the integration project starts the user, grid and messaging servers as processes and a grid-mode region against them (`GridModeBootTests`), and the headless viewer tests do the same. Only a handful of boot tests and one operator-tooling canary still ran a standalone simulator, for convenience.
- The easy way to try Halcyon is no longer a standalone simulator: the Compose test grid and the developer grid (`mise run grid:up`, `mise run grid:dev`, `docs/developing.md`) bring up a whole grid and a ready account with one command.
- Standalone code is the only reader of several settings that do nothing in a grid (`[StandAlone]` accounts, inventory and asset sources), and every grid server reports `mode: standalone` in `get_grid_info` today because the servers have no `[Startup] gridmode`.
- ADR 0012's rule is that an abstraction needs two implementations. The communications seam had two (standalone and grid); with one left it goes. `CommunicationsManager` stays as the base class of the grid region's communications, the user server's and the test harness's.

## Decision

1. **Grid mode only.** `ConfigSettings.Standalone` and every read of `gridmode` go. `gridmode = false`, from any configuration layer (file, environment or the `-g false` switch), stops start-up with one error that says standalone mode is removed and points at `docs/developing.md`. `gridmode = true` becomes an obsolete setting (it is true by definition) and is warned about once. The `-g` and `--gridmode` switches stay registered so an old launch line still parses.
2. **The standalone code goes.** `CommunicationsLocal`, `LocalUserServices`, `LocalInventoryService`, `LLStandaloneLoginModule` and `LLStandaloneLoginService` with its catalog entry, `LocalUserServicesConnector` with its catalog entry (and `OpenSim/Framework/Services/UserService/` if nothing else uses it), the simulator's `get_grid_info` (the user server serves it), and the console lines `create user`, `reset user password` and `show password-stats` with their handlers (the user server keeps its own). The modules that read `gridmode` take their grid path unconditionally. `GridInfoService` reports `mode: grid` always. `LocalBackEndServices` is **kept and moved** into the OGS1 namespace: a grid region's grid services hold their local region table in one. `CommunicationsManager`, `UserProfileManager` and `GridInfoService` stay.
3. **The simulator's security set-up** (the password verifier, the login throttle and the login gate that start-up configures) is kept only where code that runs in a grid region still calls what it configures.
4. **A region serves `tokens` and `console` through the admin API, and nothing else.** `auth`, the access routes and the `regions` group are the user server's alone. The console routes are not touched by this decision.
5. **Settings.** The library's `LibraryName`, `LibrariesXMLFile` and `AssetSetsXMLFile` move to `[Library]` in the simulator (the inventory service already reads the first two from there), and the `[StandAlone]` keys of the same names are read with one warning when `[Library]` lacks them. `FriendPermissionsModule` falls back to `[Startup] core_connection_string` instead of `[StandAlone] user_source`. Every other `[StandAlone]` key, and `[Network] default_location_x` and `default_location_y`, join the obsolete settings with the reason that standalone mode is removed. `dump_assets_to_file` goes with its code.
6. **No schema change and no data migration.** Nothing in the databases is standalone only; a standalone operator's database is a grid's core database already.
7. **The tests move first.** Every test that boots a standalone simulator boots a grid-mode region against the grid servers, against the code as it is, and passes, before any of the code above is deleted. A test that only proves standalone behaviour is deleted with the code, not before.

## Consequences

- ADR 0012's status line says the communications seam is amended by this record; the seam's example in its Decision stays as written (accepted records are not edited).
- The easy way to try Halcyon is the Compose test grid or the developer grid. There is no single-process mode and none is planned: a service is reached only the way a grid reaches it (ADR 0029, rules for any new service: "no in-process path").
- ADRs 0019, 0036 and 0037 described a standalone simulator serving `auth` and the access routes, and 0037 counted three console lines only a standalone simulator has (`create user`, `reset user password`, `show password-stats`). This record supersedes that part: a region serves `tokens` and `console` only, and the three lines are gone from the region (the user server has its own).
- An operator who ran standalone moves the library settings to `[Library]` and makes accounts on the user server. `gridmode = false` now stops the simulator instead of selecting a mode, so a launch line or file that still says so fails at start-up with the reason rather than running something different.
- What a website toolkit's operator sees through the grid servers is not meant to change: the login, the account tables and the user server's console are the grid's, and the integration canary of the website's account format runs through the grid login only. A simulator's own `get_grid_info` goes (a region's port stops answering it), and `get_grid_info` on the user server reports `mode: grid`.
- `AGENTS.md` rule 2 loses "communications: standalone and grid" from its examples of seams that have two implementations (region storage stays the example).

## Status of the work

Brief 47 does it in three stages: A, the record and the tests moved to grid mode; B, the removal and the settings (with a fresh-context review); C, the docs and the upgrade note. This record is marked Implemented in `docs/adr/README.md` when stage C lands.

## Correction (2026-11-17)

Decision 1 and the Context say the `-g` and `--gridmode` switches stay registered. `-g` was never a registered switch: the simulator registers `--gridmode` (also written `-gridmode`) only, so that is the switch that exists and stays, and `-g` is not recognised. The refusal in decision 1 also covers a `gridmode` value that is present and is not true or false (`0`, a misspelling, an empty value): the simulator cannot tell whether standalone mode was meant, so it stops with a message that says the value is not true or false; an absent key starts a grid region. The text above is left as written.
