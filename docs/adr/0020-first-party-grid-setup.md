# 0020. Grid setup becomes first-party: accounts, regions and a bootstrap command

- Status: Accepted (design decided; implementation is handoff briefs 11 and 12). Point 1's deferral of a stronger password hash is lifted by 0021.
- Date: 2026-11-12

## Context

Most Halcyon grids are set up with a community website toolkit (ADR 0018). Reading it showed what it supplies because Halcyon does not: it creates accounts by inserting `users` rows itself, with the password formula and the starting inventory folders reimplemented in VB; it serves each region its definition from a website table over HTTP (`RegXML.aspx`); and its setup guide has the operator find and replace about a dozen `%Tag%` placeholders across several files, run `hc-database`, create a limited database user by hand and write a launch line per region.

The owner decided (2026-11-12) that Halcyon should provide these directly, on top of the single admin API of ADR 0019, so that a grid can be set up and run without any website, and a website becomes an optional front end instead of a necessity.

## Decision

1. **Account API** (`/v1/users`, scopes `users:read` and `users:write`): create an account, read and search accounts, set a password, block and unblock, set a god level, soft-delete. Creation goes through the simulator's existing user-creation code (the same path as the console `create user` command), so the starting inventory and appearance come from one implementation, not a copy in each website. Passwords keep the existing scheme for now (ADR 0018); a stronger algorithm that verifies old hashes and upgrades on login is a separate, later decision and is not part of this work. Blocking uses the existing account-state markers and also writes the token not-valid-before marker (ADR 0019), so a blocked administrator is cut off at once.
2. **Region provisioning** (`/v1/regions`, scopes `regions:read` and `regions:write`): create, read, update and delete **region definitions**, stored in a new, additive table `region_definitions` in the grid database (id, name, location, internal and external address and port, owner, estate, limits, status, timestamps; no existing table changes). A new region-info source, `region_info_source = "adminapi"`, lets a region process fetch its own definition by port using a token with scope `region:self`. The filesystem (TOML, and XML) and web-server (XML) sources of ADR 0016 and 0018 remain. The process that owns the data serves the routes: the user server in grid mode, the simulator in standalone.
3. **Starting and stopping region processes is not Halcyon's job** (not part of this work). Operators use systemd, Windows services or containers. The API can ask a running region to shut down or alert through its console route; the bootstrap command (below) emits example service definitions.
4. **One command line tool, `halcyon-admin`**, cross-platform, shipped in the release archives, which is both the client for the API and the bootstrap tool. It shares its database code with `hc-database` (ADR 0018), which remains under that name with the same command line. Commands: `grid init`, `user create|passwd|block|unblock|list`, `region create|list|show|update|delete`, `token create|list|revoke|revoke-all`, `console run`. API commands take a URL and a token (flags, environment variables `HALCYON_ADMIN_URL` and `HALCYON_ADMIN_TOKEN`, or a token file); the ones that must work before any process exists (`grid init`, and `region create` or `user create` with `--direct`) talk to the database.
5. **`halcyon-admin grid init`** turns a handful of answers into a working grid: it creates the database and schema (the `hc-database` library, which also handles the MySQL 8.4 `sql_mode` caveat), creates the limited database user with the grants the toolkit's guide lists, writes `Halcyon.toml` and a `Region.toml` template filled in from the answers (grid name and nick, website URL, database and services addresses, WHIP address and password), creates the first administrator account and a service token for it, and prints the next steps with exact commands. It can emit example systemd units or a compose file. It is idempotent, has `--dry-run`, never overwrites a file without `--force`, takes secrets from the environment or files rather than flags where possible, and never logs them.
6. **Order of dependencies:** the bootstrap command needs the database tool (brief 05), the TOML configuration (brief 07), the admin API and tokens (brief 10), and accounts and regions (brief 11), in that order. The upgrade guide for toolkit-managed grids (brief 09 part 2) is written last and describes all of it.

## Consequences

- A grid operator can create a working grid from a terminal in minutes, and the website toolkits that exist can stop duplicating server logic and call the API instead, which also removes their need to insert into `users` directly.
- Halcyon takes on responsibility for correctness of account creation and region definitions, which until now was spread across websites. It also takes the support burden when a command fails.
- The stronger-password-hash decision is deferred on purpose and recorded as open.
- Region processes started by a supervisor need a `region:self` token in their environment or configuration; the bootstrap command generates them.

## Evidence

- The website toolkit (read 2026-11-12): `Register.aspx.vb` (account insert, password formula), `RegXML.aspx.vb` and the `regionxml` table (region definitions served to regions), `HalcyonGridSetup.txt` (the tag-replacement table, `hc-database` command, grants, launch line).
- The owner's decision of 2026-11-12 to supply these directly and to unify the administration interfaces.
- The existing `create user` console command (`OpenSim/Grid/UserServer/UserServerCommandModule.cs`, `InWorldz/Halcyon/HalcyonSimulator.cs`), `RegionLoaderWebServer`.
- Related: 0016, 0018, 0019, briefs 05, 07, 10, 11 and 12.

## Note (2026-11-17, handoff brief 11 stage 1: the account API)

Point 1 is built (`/v1/users`, [admin-api.md](../admin-api.md#accounts-through-the-api)) with two changes that later decisions made: **no god level goes through any account route** (god level is an in-world power and is
no part of the admin API, ADR 0036), and **passwords are Argon2id** (ADR 0021), set through the same `UserProfileManager` the console uses. Setting a password, blocking, unblocking and deleting an account
need every scope the account holds, as granting does (ADR 0036 point 4, third amendment). Points 2 to 6 are unchanged.

## Note (2026-11-17, handoff brief 11 stage 2: the region definitions)

Point 2 is built ([admin-api.md](../admin-api.md#region-definitions-through-the-api), core upgrade 8), with these settled where the decision was silent:

- **A definition names its process by the HTTP listener port** (`httpPort`, the `http_listener_port` of the process), and a process finds its definitions by it: `by-port/{port}` answers a **list**, so a second region in one process is a row. The UDP
  port is what is unique, with the external host. There is **no estate** (estates are the region database's and out of scope here) and **no status**: `enabled` is what it would have been for, and keeps a region offline across a restart (brief 43).
- **`region:self` is a token of kind `region` bound to one port.** It is made with `POST /v1/regions/{id}/tokens` (scope `tokens:admin`, and the maker must hold `regions:read`, since the token reads what that scope reads) and carries the port of the definition
  as it was then; `by-port` compares it with the port asked for. The decision said the scope existed and that no login or service token made through `POST /v1/tokens` may hold it; it did not say how a region process gets one, and brief 12's
  `halcyon-admin` needs a route to call. It is not a general capability: it reads definitions of one port, and no other route accepts it.
- **The loader refuses to start a process with a wrong region** (a refused token, an unknown port, an unreadable definition, an answer for another port, definitions on several hosts without `adminapi_host`) and **asks again, with a bounded back-off, only
  when the API is away** (connection error, timeout, `5xx`, `429`).
- **The website toolkit's region XML is served by the same route** (`?format=regionxml`), the enabled definitions only, so a toolkit grid can move the definitions to Halcyon before it moves the loader; the web loader gained an optional header for the token.

## Note (2026-11-17, handoff brief 12 stage 1: the client)

Point 4's client half is built as `halcyon-admin` ([admin-cli.md](../admin-cli.md)), with the commands of the routes that exist, and four changes that later decisions made: **no `user godlevel`**
(god level is no part of the API, ADR 0036), **no `console run`** (the console routes are removed by brief 43, ADR 0019 Amendment 2 and ADR 0037), **`access` and `role-template`** commands
for ADR 0036's routes, and **`im list|show|revoke`** for the instant-message bridge's links. It is an API client only: it has no `--direct` database mode, which belongs to `grid init`
(stage 2). The command line is parsed by a small hand-written parser rather than System.CommandLine (see the document). `grid init`, point 5, is unchanged and not yet built.

## Note (2026-11-17, handoff brief 12 stage 2: `grid init`)

Point 5 is built ([setting-up-a-grid.md](../setting-up-a-grid.md)), with these changes from the text above that later decisions made, and these settled where it was silent:

- **No service token and no bootstrap token file.** The first administrator is made through the framework's user data layer and given the `administrator` role template through the access data layer (`MySQLAdminAccess`, the library behind `hc-database --access-apply`), in direct database mode; the operator then
  runs `halcyon-admin login`. (The one-time token file the API would have consumed at first start, and a service token made at init time, are dropped: a file consumed at start has no safe single consumer once a grid runs several processes, and ADR 0036 makes a login all the first administrator needs.) A `region:self` token needs a
  running user server, so `grid init` prints the `region create` and `region token` commands instead of running them.
- **No standalone and no Test User** (ADR 0040): it builds a grid and grid-mode regions, and a production grid has no account but the first administrator.
- **The database and the WHIP server are the operator's.** `grid init` connects to a MySQL 8.4 it is given and creates the schemas and the limited account in it (SELECT, INSERT, UPDATE and DELETE on the schemas and nothing else); the Compose project it writes does not run MySQL or WHIP.
- **Secrets** are generated with `RandomNumberGenerator`, written only to files of mode 0600 in a directory of mode 0700, one file per process, never printed or logged or put on a command line, and listed by name; no option takes a secret as its value. A secret that exists is never rewritten.
- **The processes are data**, derived from the Compose files: a new process is one more entry in `GridPlanner.Services`, which renders both the Compose project and the systemd units.
- **`--emit helm` is not built** and is refused with its reason; it waits for the Helm chart (brief 26 stage 4).

