# Working in this repository

Operating brief for coding agents and new contributors. Read this once at the
start of a session; the README covers what Halcyon is and how to run it.

## Build and test

The toolchain is pinned in `mise.toml`. There is no system .NET to rely on.

```sh
mise install            # once
mise run build          # dotnet build Halcyon.slnx
mise run test           # unit tests, no containers
mise run test:coverage      # the unit tests with coverage: Cobertura reports under artifacts/coverage (not in CI)
mise run test:integration   # needs Docker
mise run test:containers    # builds the images and the Compose test grid; needs Docker, takes minutes
mise run grid:dev           # a grid in containers run from your build output; a build restarts what it changed
mise run grid:host -- region-a   # one service on the host under dotnet watch (hot reload) or the debugger
```

[docs/developing.md](docs/developing.md) describes running a grid while you work: the two ways, the ports, logging in
as `Test User`, the debugger, hot reload and resetting.

Use `mise exec -- dotnet ...` for anything else. Build output goes to
`artifacts/`, never next to sources.

## Layout

| Project | Path | Role |
| --- | --- | --- |
| Halcyon.Framework | `OpenSim/Framework/` | Shared by the simulator and the grid servers: core types, config, console, HTTP/XML-RPC, grid-level MySQL data access, inventory storage |
| Halcyon.Region | `OpenSim/Region/` | A region: scene graph, region modules, viewer client stack, region persistence. References Halcyon.Physics |
| Halcyon.Scripting | `InWorldz/InWorldz.Phlox.Engine/` | Hosts the Phlox VM in a region; implements the LSL API |
| Halcyon.Phlox | `InWorldz/Halcyon.Phlox/` | The LSL compiler and VM, imported with its history from the Phlox repository (ADR 0024, 0025). Depends on nothing in Halcyon. Read its [AGENTS.md](InWorldz/Halcyon.Phlox/AGENTS.md) before touching it; its generated parser comes from `grammar/Lsl.g4` via `mise run phlox:grammar` |
| Chattel, Chattel-AssetTools | `InWorldz/Chattel/`, `InWorldz/Chattel-AssetTools/` | Asset storage and upstream pipeline (local disk, WHIP), and image decoding. Imported with its history (ADR 0026); a separate NuGet package with its own version and licence (MIT). Read its [AGENTS.md](InWorldz/Chattel/AGENTS.md) before touching it. Tests in `tests/ChattelTests/`, `tests/Chattel-AssetToolsTests/`, `tests/Chattel.IntegrationTests/` |
| Halcyon.Whip.Client | `InWorldz/Halcyon.Whip.Client/` | The WHIP asset server client Chattel uses. Imported with its history (ADR 0026); a separate NuGet package (Apache-2.0). `mise run pack` packs it with Chattel |
| Halcyon.Aperture | `InWorldz/Halcyon.Aperture/` | Aperture, the separate process (executable `aperture`, one per region server host) that sends textures and meshes to viewers; mandatory (ADR 0027 amendment): the simulator serves none and does not start without `[Startup] aperture_server_caps_token`. It drives Aperture over HTTP (`AssetCapsModule`, with `ApertureControl` sending each verb to every instance and re-syncing them; several instances behind a load balancer that routes by capability: "Running several Aperture instances" in `docs/aperture/README.md`, optional overlay `deploy/compose/compose.aperture-scale.yaml`, `ApertureScaleTests`). Imported from f-stop with its history, ported from Nancy to ASP.NET Core (ADR 0027). Its protocol and differences from the retired C++ server are in `docs/aperture/api.md`; tests in `tests/Halcyon.Aperture.Tests/` (unit and in-process HTTP), plus `ApertureTests` in the integration tests. Tabs, as Chattel |
| Halcyon.AdminApi | `InWorldz/Halcyon.AdminApi/` | The `/v1` admin API (ADR 0019, 0031) that replaced the remote console, the XML-RPC remote admin and the JWT code, which are removed with no compatibility shim (handoff brief 10, done in six stages): its Kestrel listener, `[AdminApi]` settings (`docs/configuration.md`), `{ "error", "message" }` error shape , the token store (`Tokens/`: `ITokenStore`, `MemoryTokenStore`, `RespTokenStore` on the process's `Halcyon.SharedStore` connection; plain commands only, so Valkey and Garnet work in their default configuration) and authentication (`Auth/`: the bearer handler, one scope per route checked at start-up so a route that declares none does not start, the built-in role templates `Scopes.BuiltInTemplates` (an account holds the scopes it was granted, `auth:login` is one of them, god level plays no part: ADR 0036; the data layer is `MySQLAdminAccess` in the framework and `hc-database --access-*` changes it on the server), login, service tokens, the region definition routes (`Regions/`: `RegionRoutes`, the `regions` group served wherever `auth` is through the shared `AdminApiHosting.AccessGroups`: `/v1/regions` create, read, search, update and delete over `region_definitions` (core upgrade 8, `MySQLRegionDefinitions` and `RegionDefinitionRules` in the framework), `by-port/{port}` as JSON or as the website toolkit's region XML (`RegionXml`), and `POST /v1/regions/{id}/tokens`, the `region:self` token of a region process, kind `region` and bound to the definition's `httpPort` in `PrincipalDocument.RegionPort`; a route that takes either `regions:read` or `region:self` uses `RequireAnyScope` and decides what each may see itself; the loader `region_info_source = "adminapi"` is `OpenSim/Framework/RegionLoader/AdminApi/`; definitions only, never a running region: brief 43), the access routes (`Auth/AccessRoutes.cs`, served where the login is: role templates, an account's scopes, who holds a scope; every write asks the framework's `AdminScopes.Escalates` family before any change, a removal goes through `MySQLAdminAccess.RemoveGuarded` and revokes, a login holds `auth:login` for the rule and a service token does not; `console:execute` is equivalent to every scope), the account routes (`Auth/AccountRoutes.cs`, in the same `users` group as the access routes because a server takes a group once: create through `UserProfileManager.AddUser`, read and search, and set a password, block, unblock and soft-delete through `MySQLAdminAccounts` in the framework, each write one transaction that checks `AdminScopes.EscalationByTakingOver` against the grants it locked and, for a block or delete, the last-holder guard; no god level and no scope anywhere in them, ADR 0036), the permission-change hook through `Halcyon.Security.PrincipalInvalidation`, which records a revocation the store cannot take in the core table `adminapi_pending_revocations` (core upgrade 4) and retries it with its original time; the login throttle never lets a stranger lock a name out, `LoginThrottle`/`LoginGate` in Framework) and the console routes (`Consoles/`: `POST /v1/console/commands` with the command's own output captured by an `AsyncLocal` scope and no prompt allowed to read the terminal, and `GET /v1/console/stream`, server-sent events with resume and a token re-check at each heartbeat; [docs/admin-api.md](docs/admin-api.md)). A library hosted by the simulator (`AdminApiStartup`), the user server and the grid server, each passing the route groups it serves; the grid servers read `[AdminApi]` from the environment only (the messaging server hosts none). The console routes are a **transition bridge** (ADR 0019 amendment: typed routes with scopes of their own follow in brief 43, and `[AdminApi] console_passthrough` is not built yet); `console:execute` is equivalent to every scope; secret settings and capability paths are redacted in the console's output event (`ConsoleRedaction`); a command that reads command lines from a file must be registered with `ICommands.RestrictToTerminal`. A grid needs the shared store (`[SharedStore] connection`, Valkey or Garnet; `token_store = "auto"` follows it, `resp` requires it, `memory` forces one process; the Compose test grid has a `valkey` service, test use only); the old `[AdminApi] resp_connection` and `resp_connection_file` are removed and stop the API starting. Documentation to keep in step with any route, scope or setting change: `docs/admin-api.md`, `docs/configuration.md` (`[AdminApi]`) and `docs/website-toolkit/admin-api.md` (the website toolkit's recipe; it must never name the toolkit's product name, domain or download file names). Security-critical: no token, password or hash in any log or exception message. Tests in `tests/Halcyon.AdminApi.Tests/` (settings, in-process HTTP on a free port, the auth routes with accounts in memory and the real password verifier, and one contract suite both token stores pass; the RESP one runs against Valkey and Garnet in containers, category `Integration`; the console routes against a real `CommandConsole`); end to end with the real simulator and Valkey in `tests/Halcyon.IntegrationTests/AdminApiConsoleTests.cs`, the access routes against MySQL with the no-escalation table in `AdminApiAccessRoutesTests` and on the real user server in `AdminApiUserServerAccessTests` |
| Halcyon.SharedStore | `InWorldz/Halcyon.SharedStore/` | The grid's shared state store (ADR 0034, handoff brief 34): the one connection a process makes to Valkey or Garnet, and the plumbing every consumer shares, written once. `SharedStoreSettings` (`[SharedStore] connection`/`connection_file`; a connection that carries a password only from the environment or the file; with neither set every consumer keeps its state in the process, and the process logs it), `SharedStoreConnection` (`Open`, `OpenFromConfig`: parse without ever quoting the string, the start-up probe of every command family the consumers declared in `SharedStoreFeatures`, a warning on an evicting `maxmemory-policy`, the server's clock `ServerNowAsync`, `PEXPIREAT`, a counter in one transaction, `GET` with `PTTL` in one pipeline, `IsAvailable` for logs and never for a health endpoint, and `Guard`, which turns any failure of the client into the one `SharedStoreUnavailableException`, logging the exception's type and never its message), and `SharedKeys` (**every namespace of keys in one file**, ids checked against a rule and a length, values and lifetimes bounded; a consumer adds its namespace there). Concrete, not an interface (rule 2): each consumer brings its own memory implementation behind its own interface (`ITokenStore`, the inventory service's `IRegistrationStore`). References Halcyon.Framework and StackExchange.Redis only; the region does not reference it. Tests in `tests/Halcyon.SharedStore.Tests/` (settings, keys, the exception mapping with a failing `IDatabase`, and the connection against Valkey and Garnet, category `Integration`) |
| Halcyon.Physics | `InWorldz/Halcyon.Physics/` | The Jolt Physics engine, the prim mesher (`Meshing/Meshmerizer/`) and the managed convex decomposer. The only project that references JoltPhysicsSharp. Depends on Halcyon.Framework only; the region references it |
| hc-database | `tools/Halcyon.Database/` | The tool that creates the grid databases from the schema dumps in `database/` (embedded as resources), with the command line of the old `hc-database.exe`. Published for `win-x64` and `linux-x64` in the release archives. `--upgrade` runs the numbered scripts in `database/upgrades/<series>/` that a database has not had (`schema_version`); a table change is the dump, a script and a docs row together. Unit tests in `tests/Halcyon.Database.Tests/`, the tool against MySQL in `HalcyonDatabaseToolTests`; see [docs/database.md](docs/database.md) |
| Phlox tools | `tools/` | `Halcyon.Phlox.CompilerRunner` (command-line compiler) and `phlox-corpus/` (scripts behind the compiler's golden corpus) |
| Halcyon (exe) | `InWorldz/Halcyon/` | The simulator. The composition root |
| Halcyon.UserServer, .GridServer, .MessagingServer (exe) | `OpenSim/Grid/` | Grid services. Depend on Halcyon.Framework only, except the user server, which also references Halcyon.AdminApi and Halcyon.SharedStore: it opens one store connection (`[SharedStore]` from the environment) for the admin API's token store and for the registry of the messaging servers that registered with it (ADR 0034, handoff brief 35 stage 3: `MessageServerRegistry` over `IMessageServerStore`, memory for one copy with no store, `RespMessageServerStore` on `halcyon:msgsrv:<id>` and its index; a lease of 180 s renewed by the messaging server every 60, a cache of 5 s; `docs/scaling.md`). Tests of those in `tests/Halcyon.UserServer.Tests/`, two real copies in `UserServerTwoCopyTests` and `UserServerMessageServerRegistryTests` (integration) |
| Halcyon.InventoryServer (exe) | `OpenSim/Grid/InventoryServer/` | The inventory service (ADR inventory/0002): a grid process (scaling: shared-state, ADR 0034 and ADR inventory/0003 as amended: the capability registrations are in the grid's shared store, `halcyon:invreg:<capability id>`, behind `IRegistrationStore` (memory for one copy with no store, `RespRegistrationStore` on `Halcyon.SharedStore`), with a bounded per-copy cache, `[InventoryServer] registration_cache_seconds`, 5; run several behind a balancer, [docs/inventory/scaling.md](docs/inventory/scaling.md)) that serves the viewer's inventory capabilities (AISv3, `InventoryAPIv3` and `LibraryAPIv3`, and the four fetch capabilities) from the inventory database the regions and the user server also write. ASP.NET Core on two ports: 8004 for viewers (capability URLs only), 8005 for the regions' control routes and the health endpoints. Regions register each agent's capability with the service at one URL, `[InventoryService] control_url` (a copy's internal port or a balancer's: any copy takes any call; `InventoryServiceModule`, `InventoryServiceRegistrar`, `InventoryServiceSettings`, `[InventoryService]` in `Halcyon.toml`; no probe, no per-copy re-send). Its protocol is `docs/inventory/api.md`; sample `bin/inventoryserver.sample.toml`; tests in `tests/Halcyon.InventoryServer.Tests/` (unit and in-process HTTP, over an in-memory store with MySQL's version rules), end to end in `tests/Halcyon.ViewerTests/AisTests.cs`. Every AISv3 write goes through `CheckedInventoryStorage` (folder rules) and `OpenSim.Data.InventoryItemRules`. Depends on Halcyon.Framework and Halcyon.SharedStore |
| Halcyon.ServiceHost | `OpenSim/Grid/ServiceHost/` | The library every grid-side service built after ADR 0033 is made on, and the template for the next one: `ServiceProgram.Run` (the order of `Main`, exit codes 0 to 4), the ADR 0028 health endpoints and the SIGTERM drain, TOML then environment then command-line configuration, the region token (`Authorization: Bearer`, fixed-time, one `401` for every refusal, never in a URL or a log), and, only when a service's code declares it (`ExemptFromToken`: a public page, a route that authenticates itself; nothing is exempt by default, each route an exact path or fixed prefix with its methods, matched on the decoded clean path, everything near it still the one `401`), routes that need no token ("Routes that need no token" in the doc), a catch-all that logs the route template and the exception's type and never a path or a message, the optional admin API hook, and `ConfigureServices`, the seam a service (and later the shared store) adds to. A library with no database access. How to build a service on it: [docs/service-host.md](docs/service-host.md). Tests in `tests/Halcyon.ServiceHost.Tests/`, whose `Contract/` scaffolding (`HealthContract`, `TokenContract`, `PathContract`, `GoldenJson`, `LogCapture`, and the three base classes a service derives from, `ServiceContractTests` (health, token with a rotation, paths), `ServiceStartupContractTests` and `ServiceProcessContractTests`) every service's tests compile in; `Halcyon.ServiceHost.TestService` is a test-only executable that fails on demand |
| Halcyon.OfflineMessages (exe) | `OpenSim/Grid/OfflineMessages/` | The offline message service (ADR 0033, handoff brief 37; "Halcyon.OfflineMessages" is a working name): a grid process on the service host (scaling: shared-state, MySQL; run several behind a balancer) that stores instant messages for agents who are not logged in in the shared `offlines` table (core upgrade 6) and hands them over, claimed then acknowledged, at the next login (`/offline/v1/store`, `claim`, `ack`, `stats`, `status`: [docs/offline-messages/api.md](docs/offline-messages/api.md); ADR offline-messages/0001). One port, 8008, internal (never published); `[OfflineMessages]` in `offlinemessages.toml`, sample `bin/offlinemessages.sample.toml`. The region side is `OfflineMessageModule` (`OpenSim/Region/CoreModules/Avatar/InstantMessage/`: `[Messaging] OfflineMessageService` with `OfflineMessageToken`, the JSON `store`/`claim`/`ack` client, nothing claimed before the agent is a root agent; `OfflineMessageURL` keeps the website toolkit's XML protocol); the sample sets the service's address, so the packaged grid has offline messages with no URL typed. Tests in `tests/Halcyon.OfflineMessages.Tests/` (rules, settings), `OfflineServiceTests` and `OfflineMessagesTwoCopyTests` in the integration tests (over MySQL) |
| Halcyon.GridPages (exe) | `OpenSim/Grid/GridPages/` | The grid's pages (ADR 0033, handoff brief 39; "Halcyon.GridPages" is a working name): a grid process on the service host (scaling: stateless; run several behind a balancer) that serves the splash, terms, about, help and destination pages and the grid status with **no token** (the host exempts exactly eight paths, by exact path, in code: `/splash`, `/terms`, `/about`, `/help`, `/destinations`, `/status`, `/gridpages/v1/status`, `/gridpages/v1/pages`; `/gridpages/v1/service` is the one route behind the region token): [docs/grid-pages.md](docs/grid-pages.md). The HTML paths are URLs in other people's `[GridInfo]` and are contracts. Content is a file in `content_dir` over a built-in default, read through a `cache_seconds` cache; the status polls `status_services` with a 2 second timeout and is held `status_cache_seconds`; its own `/health/*` never look at them (rule 10). `[GridPages] public_url` is read by the user server and each simulator (`GridPagesUrls` in the framework) to publish `welcome`, `about`, `help`, `tos`, `gridstatus` and the destination guide, an explicit `[GridInfo]` key always winning. Port 8009, published behind a proxy. Tests in `tests/Halcyon.GridPages.Tests/`, `GridPagesCoreTests` in the integration tests |
| Halcyon.ImBridge (exe) | `OpenSim/Grid/ImBridge/` | The instant-message bridge (ADR messaging/0001 with Amendment 1, handoff brief 41, session A; "Halcyon.ImBridge" is a working name): a grid process on the service host (scaling: shared-state; MySQL `im_links`, core upgrade 9; every copy connects to the XMPP server as the same component, no lock and no standby) that carries in-world instant messages to a resident's phone through an ejabberd the grid runs beside it, and the phone's text answers back; with pairing (`Messaging/PairingService.cs`: the commands `phone`, `unlink`, `status` and `help` to the service avatar, one `im_links` row per avatar as the claim, an invite for a name the bridge chose through `Messaging/InviteClient.cs`, activation by the first stanza from exactly that account), mute and block both ways with the 60-second account cache, rate limits in the grid's shared store or in memory (`Messaging/Limits.cs`, `IRateCounters` with `SharedRateCounters` and `MemoryRateCounters`; `halcyon:imrate:*`), the two idempotent sweeps (`LinkSweeper.cs`) and the `im` admin route group (`Admin/ImRoutes.cs`: list, read and revoke links with `im:read` and `im:write`, on the bridge's own `[AdminApi]` listener, no route creates a link); the offline-service upstream is a later session. The XEP-0114 component stream is written by hand on sockets and `System.Xml` (`Xmpp/ComponentStream.cs`; no XMPP library, ADR messaging/0001 point 11; the traps are pinned by `ComponentStreamTests` against a fake server that speaks what ejabberd speaks); `Grid/GridClient.cs` is the user server, grid server and region calls as XML-RPC (the region's own delivery rule, made stateless); `Messaging/BridgeMessenger.cs` is both directions of a text IM; `Offline/` are the region's two offline URLs, `POST /offline-hook/{secret}/SaveMessage/` and `/RetrieveMessages/`, on the host's declared self-authenticated prefix (the secret is checked before the body is read; `none`, `legacy` and `service` upstreams: `service` is `store`, and `claim` then `ack` after the reply has been written, through `Offline/OfflineServiceClient.cs`; a phone's message to an avatar who is not online is stored through the same upstream); `Data/ImStore.cs` is its own MySQL access (never `ISimpleDB`; every change to a link is one conditional statement, so any number of copies may race; accounts are read through the view `im_account_state`, core upgrade 10, never `users`, so the bridge holds no grant on password columns; the bridge connects to Valkey as a user of its own limited to `halcyon:imrate:*`); `Messaging/PresenceRelay.cs` is presence for friends (answers to a phone's subscribe and probe, and a poll on every copy that sends only a change against the copy's own last known state, over the view `im_friend_presence`, core upgrade 12). Port 8011, internal. Settings `[ImBridge]` in `imbridge.toml`, sample `bin/imbridge.sample.toml`; every secret from the environment or a `_file` key. The XMPP server is a stock ejabberd, not a Halcyon service: the overlay `deploy/compose/compose.phone.yaml` runs it (pinned by digest) with the bridge; [docs/in-world-messaging.md](docs/in-world-messaging.md). Never log a body, a name, a handle, an address or a secret; a health check never looks at the XMPP server. Tests in `tests/Halcyon.ImBridge.Tests/` (the stream contract, the wire from captured region bytes, the grid calls over a fake grid, both directions of a text IM, the routes and the host's contracts), `ImBridgeComposeTests` in the container tests (a real ejabberd, the invite API, an invite redeemed without a phone, a scripted phone, the access rule) |
| Deploy | `deploy/` | `docker/` (the Dockerfile with one target per image, the bake file, the container log4net configs) and `compose/` (the Compose test grid and the configuration it mounts; `compose.dev.yaml` is the developer-grid overlay that runs it from `artifacts/bin`; `compose.inventory-scale.yaml` runs two copies of the inventory service behind HAProxy). Read [docs/containers.md](docs/containers.md) before changing either; `mise run test:containers` checks them (it needs Docker and takes minutes), including the `metrics` profile (Prometheus and Grafana, off unless asked: [docs/metrics.md](docs/metrics.md)) |
| hc-devgrid | `tools/Halcyon.DevGrid/` | The host side of the developer grid ([docs/developing.md](docs/developing.md)): reads the compose definition as JSON, writes `run/<service>/` (configuration copied, run-time data linked, `.env`) and runs one service on the host under `dotnet watch`. Run by the `grid:*` mise tasks and the `.vscode` launch entries. Tests in `tests/Halcyon.DevGrid.Tests/`; `DeveloperGridTests` in `tests/Halcyon.ContainerTests/` brings the grid up |
| Tests | `OpenSim/Framework/Tests/`, `OpenSim/Region/FrameworkTests/`, `tests/` (Phlox's are `tests/Halcyon.Phlox.Tests/`; LSL API and types `tests/Halcyon.Scripting.Tests/`) | NUnit. `Halcyon.Testing` holds the shared scene stand-ins; `SceneHelper.CreateFullScene` gives a complete scene with no database; `tests/Halcyon.Simulator.Tests/` covers the executable's start-up (launch-line configuration) |
| Headless viewer tests | `tests/Halcyon.ViewerTests/` | A LibreMetaverse `GridClient` logs in to a real grid-mode simulator (MySQL, WHIP, the three grid servers, Aperture, started once per run) and does what a viewer does: `await using var viewer = await ViewerSession.LogIn(ViewerWorld.Current, account)`. Category `Integration`, so `mise run test:integration`. The inventory service runs as two copies behind a round-robin proxy (`RoundRobinProxy`), so every inventory test here is a test of a scaled-out service (ADR 0032). Every new viewer-facing capability or message gets a test here, and a line in [docs/viewer-validation.md](docs/viewer-validation.md); `capability-names.txt` is the committed list of capability names the seed offers (a change is deliberate: `HALCYON_UPDATE_CAPABILITIES=1`). The grid start-up is `TestGrid` in `tests/Halcyon.IntegrationTests`, compiled into both |

Configuration is TOML (ADR 0016), read through `Halcyon.Configuration` (`OpenSim/Framework/HalcyonConfiguration/`):
`IConfigSource`/`IConfig` in the shape the code always used, case-insensitive, typed getters that take native TOML values and
the strings the old format gave. `ConfigurationLoader` layers defaults, the master file, `config/*.toml`, `Halcyon.toml`,
`HALCYON__SECTION__KEY` environment variables and the command line. An old `.ini` is still read, with a warning, by
`LegacyIniConfigSource` for one release; `Halcyon --convert-config <file>` converts it (`docs/configuration-migration.md`).
Sample: `bin/Halcyon.sample.toml`. `tests/Halcyon.Configuration.Tests` pins what nini-core did (its replacement is done).

Namespaces are still `OpenSim.*` and `InWorldz.*`; only assemblies were merged. Phlox's namespace is `Halcyon.Phlox`.
The physics engine is `InWorldz/Halcyon.Physics/` (Jolt Physics, ADR physics/0002), ported
from the PhysX plugin, which is gone. `bin/` holds run-time data (sample config, default assets,
library inventory), not build output; `database/` holds the MySQL schema dumps.

## Rules that are easy to break

1. **No run-time discovery.** Nothing is loaded by name, by scanning a
   directory, or through a plugin framework. A region module runs only if it is
   listed in `InWorldz/Halcyon/Startup/RegionModuleCatalog.cs`. Startup steps
   are an ordered list in `OpenSimBase.RunStartupSteps`.
2. **An abstraction needs two real implementations.** Do not add an interface,
   factory or provider for a thing that has one implementation; construct it.
   Keep an interface where two exist today (region storage: MySQL and null;
   communications: standalone and grid). Physics is Jolt only (ADR
   physics/0003, physics/0004): the region uses `JoltScene`, `JoltPrim` and
   `JoltCharacter` directly. `PhysicsActor` is their shared base, not a seam;
   it holds only what both kinds have.
3. **LibreMetaverse 3 structs are immutable.** `Vector3`, `Quaternion`,
   `Color4` cannot be assigned by component. Write `v = v.WithX(n)`
   (`OpenSim.Framework.VectorExtensions`).
4. **XML-serialized vectors need a surrogate.** `XmlSerializer` silently writes
   a read-only struct as an empty element. Any `Vector3`/`Quaternion` member of
   a type that is XML-serialized must be `[XmlIgnore]` and paired with an
   `XmlVector3`/`XmlQuaternion` property; see `OpenSim/Framework/XmlSurrogates.cs`.
   `XmlSerializationGuardTests` enforces this; add new XML root types to its list.
5. **Stored formats are contracts.** Object XML, Thoosa protobuf, the MySQL
   schema and the XML-RPC messages between simulator and grid servers are read
   by existing grids. Changing them is a migration, not a refactor. Text columns are `utf8mb4` with
   `utf8mb4_unicode_520_ci`, written out; an `ALTER` of one restates both; `TextColumnTests` fails otherwise.
6. **LSL behaviour is a contract.** Scripts in existing grids depend on the
   exact results of `ll*`, `os*`, `iw*` and `bot*` functions, including quirks.
   Change behaviour in `LSLSystemAPI.cs` only on purpose, with a test.
7. **No asset caching in the simulator.** Assets are read and written through
   `OpenSim.Framework.AssetStore` (Chattel). Do not add a cache of assets, or of
   "asset not found", in front of it; see ADR assets/0002.
8. **One JPEG 2000 entry point.** Use `OpenSim.Framework.J2K`. Images are
   SkiaSharp; `System.Drawing.Color`/`Point`/`Rectangle` are fine, GDI+
   (`Bitmap`, `Graphics`) is not available on Linux and must not come back.
9. **Legacy files have mixed line endings and BOMs.** Preserve what a file
   has; do not reformat files you are not otherwise changing.
10. **The health endpoints are a contract, and no probe looks outside its own
    process.** Every Halcyon process answers `/health/live`, `/health/startup` and
    `/health/ready` (GET and HEAD) with `{"status":"Healthy"}` and 200 or
    `{"status":"Unhealthy"}` and 503, as `application/json`, and nothing else. The
    paths and bodies are what operators' probes and Compose and Kubernetes files
    script against (ADR 0028), so changing them is a breaking change. A check
    reads state inside its own process: never the database, another Halcyon
    service or WHIP, so an outage restarts nothing. Checks and the contract are
    in `OpenSim/Framework/Health/`; `/simstatus/` is a different thing (the grid
    server calls it) and stays as it is.
11. **A process writes only under `Util.dataDir()` and reads its configuration through
    `Util.configDir()`.** The container images run with a read-only root filesystem and a
    read-only `/config`; `HALCYON_DATA_DIR` and `HALCYON_CONFIG_DIR` point those two at the
    mounts (ADR 0028). A new file the process creates (a state file, a cache, a marker, a
    dump) goes under `Util.dataDir()`, and a new file it reads as configuration is read from
    `Util.configDir()`. Writing a default back into a configuration file must not be fatal when
    the file cannot be written. `docs/containers.md` lists what is written today.

12. **Passwords go through `Halcyon.Security`, and nothing writes the MD5 formula.** Accounts are stored as Argon2id
    (`users.passwordHash2`) with a random placeholder in `passwordHash` (ADR 0021, [docs/security.md](docs/security.md)). A
    login is checked by `UserProfileManager.AuthenticatePassword` (the one place that reads storage, verifies and writes the
    upgrade; `LoginService` has a verify-only fallback for test doubles with no storage); passwords are set by
    `AddUser` and `ResetUserPassword`. Never log, throw or return a password, login secret, hash, salt or placeholder, and never
    accept a stored hash as a credential. `UpdateUserProfile` does not write the password columns.

13. **Grid-side services scale horizontally** (ADR 0032). Every service other than a region simulator must run as several instances behind a load balancer with no affinity, and the grid behaves the same. So: no state only one instance may hold, shared state in the database or in the grid's shared store (ADR 0034: one Valkey or Garnet through `Halcyon.SharedStore`; a grid that runs more than one copy of any service needs it, one copy of everything needs none, and no readiness probe reads it), a singleton job says how it is shared, a cache has a stated staleness bound that holds across instances, URLs handed to viewers come from a configured public address, SIGTERM drains (rule 10's readiness first). A brief that adds or changes a service states its position in one line: `scaling: stateless`, `scaling: shared-state` or `scaling: per-instance with fan-out`. [docs/scaling.md](docs/scaling.md) is the audit of where each service stands.

14. **A metric is recorded with `System.Diagnostics.Metrics`, in its area's metrics class, and is in the catalog** (ADR 0038,
    [docs/metrics.md](docs/metrics.md)). One class per meter (`RegionMetrics`, `HttpMetrics`, ...), its instruments static fields, its
    meter named in `MetricsExport.HalcyonMeterNames` and its class in `MetricsGuardTests`; no wrapper or interface around `Meter`
    (rule 2). Its row in `docs/metrics.md` is added in the same commit (the guard test fails otherwise). An attribute is a value from
    a short fixed list or the process's regions, **never an ID (other than the region's), a path or free text**: `http.route` is a
    handler's name. Never `Add` per packet or per agent update (keep an `Interlocked` total and publish it through an observable
    counter), and an observable callback reads fields only: no scene graph, no lock the frame loop takes, no database. There is no
    statistics route, console command or JSON: a number is read from the metrics backend.

## Canaries for operator tooling

The website toolkit most grids use reads and writes the database, serves region
XML and launches regions with `--inimaster`/`--inifile` (kept as the old names of `config_master` and `-config`). Canary tests pin each of those
(`tests/Halcyon.IntegrationTests/OperatorTooling/`, `OpenSim/Framework/Tests/RegionLoaderWebServerTests.cs`,
`tests/Halcyon.Simulator.Tests/`); [docs/compatibility.md](docs/compatibility.md) lists them. When
one fails on purpose, update the test, `docs/upgrading.md` and the release notes in the same commit;
if it fails by accident, fix the code, not the test.

## Where decisions live

`docs/adr/` holds the architecture decision records that bind Halcyon as a
whole. A decision that concerns one project, and nobody who does not work on
it, goes in that project's own series, `docs/<project>/adr/` (today `phlox`,
`physics`, `assets`, `inventory` and `thoosa`; add a series when a project
needs its first one). Every series is numbered without gaps. Cite a record
from elsewhere as `ADR physics/0002`; a root record is just `ADR 0008`. Read
the relevant record before changing something structural, and add a new one
when you make a decision someone will later ask "why" about. Anything that
proposes a new process, or moving a job out of the region process, is tested
against ADR 0029 (what runs in the region process, and what may move out): a
capability URL, grid or asset data and not scene data, and its rules for a new
service. Commit messages
say what changed and why; `git log` is the progress log.

## Do not

- Commit to `master`, push, or open pull requests unless asked.
- Run `find`/`rm` from the repository root without excluding `./.claude`
  (agent worktrees live there).
- Delete the untracked `obj/` and `*.csproj.user` leftovers in old directories;
  they belong to the owner's working copy.
