# Architecture

How Halcyon is put together, written from the code (the branch `modernize/dotnet11`). It says what exists and where;
[`docs/adr/`](adr/README.md) says why. Method names are given instead of line numbers, so a reference survives edits.

## The processes

A grid is these programs, each started on its own, plus two things Halcyon does not build.

| Process | Built from | What it is |
| --- | --- | --- |
| **Simulator** (`Halcyon`) | [`src/Halcyon/`](../src/Halcyon/) | Runs one or more regions: the scene, physics, scripts, the viewer connection. One per region server host, or several. |
| **User server** (`Halcyon.UserServer`) | [`src/Halcyon.UserServer/`](../src/Halcyon.UserServer/) | Viewer login, user profiles and agents, friends, appearance. |
| **Grid server** (`Halcyon.GridServer`) | [`src/Halcyon.GridServer/`](../src/Halcyon.GridServer/) | The list of regions and where they are; neighbour and map queries. |
| **Messaging server** (`Halcyon.MessagingServer`) | [`src/Halcyon.MessagingServer/`](../src/Halcyon.MessagingServer/) | Presence only: it holds who is online and answers a handful of XML-RPC calls. **It carries no instant messages**: the sender's region delivers an IM itself (the user server's agent lookup, the grid server's region lookup, `grid_instant_message` to the recipient's region) and, for an avatar who is not logged in, hands it to the offline module ([in-world-messaging.md](in-world-messaging.md) section 2). |
| **Aperture** (`aperture`) | [`src/Halcyon.Aperture/`](../src/Halcyon.Aperture/) | Sends textures and meshes to viewers over HTTP. Mandatory: the simulator serves none. One per region server host, or several behind a load balancer that routes by capability (stateful per instance; see [aperture/README.md](aperture/README.md#running-several-aperture-instances)). |
| **Inventory service** (`Halcyon.InventoryServer`) | [`src/Halcyon.InventoryServer/`](../src/Halcyon.InventoryServer/) | The viewer's inventory capabilities: AISv3 (`InventoryAPIv3`, `LibraryAPIv3`) and the four fetch capabilities. One per grid, or several behind a balancer ([inventory/scaling.md](inventory/scaling.md)): its capability registrations are in the grid's shared store (ADR 0034), sent by each region to one URL; reads and writes the inventory tables the regions and the user server also write. Ports 8004 (viewers) and 8005 (regions, health). ADR inventory/0002; protocol in [inventory/api.md](inventory/api.md). |
| **Offline message service** (`Halcyon.OfflineMessages`) | [`src/Halcyon.OfflineMessages/`](../src/Halcyon.OfflineMessages/) | Instant messages for agents who are not logged in (ADR 0033, brief 37). The first process built on the shared service host, [`src/Halcyon.ServiceHost/`](../src/Halcyon.ServiceHost/) (`Halcyon.ServiceHost`, a library: health endpoints, the shutdown drain, TOML and environment configuration, the region token; [service-host.md](service-host.md)). Scaling position `shared-state` (MySQL). One port, 8008, internal. It stores a message in the shared `offlines` table (core upgrade 6) and hands it over claimed, then acknowledged (`store`, `claim`, `ack`, `stats`, `status` under `/offline/v1/`: [offline-messages/api.md](offline-messages/api.md), [ADR offline-messages/0001](offline-messages/adr/0001-offline-messages-service-and-storage.md)); the region's `OfflineMessageModule` speaks it (`[Messaging] OfflineMessageService` and `OfflineMessageToken`, set for the packaged grid by the sample and the Compose files) and keeps the website toolkit's XML protocol for `OfflineMessageURL`. |
| **Grid pages** (`Halcyon.GridPages`) | [`src/Halcyon.GridPages/`](../src/Halcyon.GridPages/) | The grid's splash, terms of service, about, help and destination pages and its status, served to viewers and browsers with no token (ADR 0033, brief 39). Stateless; port 8009, which a grid publishes behind a proxy. [grid-pages.md](grid-pages.md). |
| **MySQL** | not built here | The core database (users, inventory, grid, economy) and a region database per simulator. Schema in [`database/`](../database/), created by `hc-database` ([database.md](database.md)). |
| **WHIP server** | not built here | The asset store. A simulator can use local disk instead, for development. |

The three grid servers are configured by XML files of their own (`UserServer_Config.xml` and so on) and the simulator by
`Halcyon.toml` ([configuration.md](configuration.md)). Defaults for the ports are in
[`ConfigSettings.cs`](../src/Halcyon.Framework/ConfigSettings.cs): grid server 8001, user server 8002, messaging server 8006,
a region's HTTP listener 9000; Aperture's own default is 8000, the inventory service's are 8004 (viewers) and 8005 (regions, health), and the offline message service's is 8008 (regions, health; never published) and the grid pages' is 8009 (viewers' browsers; published behind a proxy).
Every process can export metrics over OTLP, to a receiver of the operator's choosing (`[Metrics] otlp_endpoint`, off by default; ADR 0038,
[metrics.md](metrics.md)); nothing is scraped and no process serves a metrics page. The simulator exports, per region, frame time, time
dilation, agents, objects, active scripts, UDP packets and unacknowledged bytes, plus script compile time and runtime errors, asset read
and write time (Chattel) and HTTP request time; the user server exports logins by outcome, their duration and
logouts; Aperture exports its requests and the bytes it sent; every process exports the runtime's meters, and the ASP.NET Core ones
(Aperture, the inventory service, the services on the service host, the admin API listener) the hosting and Kestrel meters, whose
`http.server.request.duration` is the same instrument the older HTTP server of the simulator and the grid servers records. Every series
carries `service.name`, `service.version` and a per-process `service.instance.id`, so several instances behind a balancer are several
series that the backend adds up. The viewer's statistics bar is separate and unchanged.

The admin API (ADR 0019), when a process enables it, has a listener of its own, `127.0.0.1:9701` by default (`[AdminApi]`,
[configuration.md](configuration.md#adminapi), usage in [admin-api.md](admin-api.md)). It is the only way to administer a
process from elsewhere: the remote console, the XML-RPC remote admin (`/xmlrpc/RemoteAdmin`) and the user server's JWTs are
removed (ADR 0019 point 8). The simulator, the user server and the grid server host it; the messaging server does not, and is
administered at its console. Each process serves the route groups for what it owns (`GET /v1/capabilities`): the user server
`auth` and `tokens` (and the account, access and region-definition routes); the grid server and a region `tokens` and the typed operations (`process`, `jobs`, `events`, `diagnostics`, and a region's `running-regions`), which act on the process that answers. The bearer tokens are kept in a store (`token_store`): in the
process, or, for a grid, in a Valkey or Garnet server that every hosting process shares, so a login on the user server works on every
region and a revoke is seen by all at once. **There is no remote console** (ADR 0019 Amendment 3): every operator task has a typed route with a scope of its own (ADR 0037, [admin-operations.md](admin-operations.md)), and the console of a process is its developer's terminal. The website toolkit's grid manager reaches a region through three of them
([website-toolkit/admin-api.md](website-toolkit/admin-api.md)).

### Who talks to whom

| From → to | Protocol | What for |
| --- | --- | --- |
| Viewer → user server | XML-RPC over HTTP (`login_to_simulator`) | Login, answered by the user server (a region only receives the viewer afterwards, through `expect_user`). |
| User server → simulator | XML-RPC (`expect_user`, `logoff_user`), registered by `LLProxyLoginModule` on the region's HTTP server | Tells the region a viewer is coming and with which circuit code; later logs it off. |
| Viewer ↔ simulator | The Linden UDP protocol, one socket per region (`LLUDPServer`); HTTP capabilities under `/CAPS/` on the region's HTTP server | The world: movement, objects, chat, inventory, uploads. |
| Viewer → Aperture | HTTP, with a per-avatar capability URL (on a load balancer's address when `aperture_server_url` is set) | Texture and mesh download. |
| Simulator → Aperture | HTTP (`/CAPS/HTT/ADDCAP/`, `REMCAP`, `PAUSE`, `RESUME`, `LIMIT`, with a shared token), from `AssetCapsModule` | Tells it which capabilities to serve, and pauses them around a region crossing. With several instances (`aperture_server_control_urls`) every verb goes to all of them, and the region re-sends its registrations every 60 seconds so a restarted instance catches up. The simulator does not start without `[Startup] aperture_server_caps_token`. |
| Viewer → inventory service | HTTP, with a per-agent capability URL (`/CAPS/INV/{cap}/...`) | Inventory fetches and AISv3: folders, links, items, the current outfit, the library. |
| Simulator → inventory service | HTTP (`/CAPS/INV/ADDCAP/`, `REMCAP`, with a shared token), from `InventoryServiceModule` | Tells the service which capability belongs to which agent, to the one URL `[InventoryService] control_url` (a copy, or a balancer in front of several: any copy takes any call); renewed every 60 seconds, which also repairs a failed call and a store that came back empty. No probe, no per-copy re-send (ADR 0034). |
| Simulator → grid server | XML-RPC (`simulator_login`, `simulator_data_request`, `map_block`, `search_for_region_by_name`, ...), from `OGS1GridServices` | Register the region, find neighbours, map data. Regions also call each other's `land_data` (and the region keeps a `check` handler that nothing in this repository calls); both need the grid key. |
| Simulator → user server | XML-RPC and REST (`get_user_by_uuid`, `update_user_current_region`, `logout_of_simulator`, `/users/`, ...), from `OGS1UserServices` and `OGS1UserDataPlugin` | Profiles, agents, appearance. |
| Simulator, user server → messaging server | XML-RPC (`login_to_simulator`, `logout_of_simulator`, `agent_location`, `region_startup`, `region_shutdown`, `get_presence_info_bulk`, ...) | Presence and message routing. |
| Region → region | REST under `/agent/<id>/` and `/region/<id>/` on the neighbour's HTTP server, from `RegionClient` | Region crossings, teleports, estate updates between simulators. |
| Simulator, grid servers, inventory service → MySQL | MySQL | Region and estate stores (`storage_connection_string`, `estate_connection_string`); inventory straight from the core database (`core_connection_string`, `MySqlInventoryPlugin`); the grid servers' own tables. |
| Simulator → MySQL, for groups | MySQL, the `osgroup*` and `osrole` tables in the core database (`[Startup] core_connection_string`, no setting needed) | Groups run **in the simulator**, as the FlexiGroups region module: every simulator reads and writes the group tables directly, so any number of regions agree, and no grid process is added (ADR 0033 point 4). Group chat is fanned out by the sender's region, one instant message through the message transfer module for each online member in another process. The inventory service reads `osgroupmembership` (one primary key lookup, never cached) to check an item's group. [groups.md](groups.md). |
| Operator, website → admin API | HTTP and JSON under `/v1`, on each hosting process's own `[AdminApi]` listener (default `127.0.0.1:9701`), with a bearer token | Administration: `POST /v1/auth/login`, service tokens, and the typed operations (process control, alerts, regions, sessions, content, grid settings, accounts and access; there is no remote console). Plain HTTP unless the listener has a certificate or a proxy terminates TLS. |
| Simulator, user server, grid server, inventory service → shared store | RESP (StackExchange.Redis) to Valkey or Garnet, when `[SharedStore]` names one (ADR 0034); each consumer keeps its state in the process when it does not | The admin API's tokens, revocation markers and login-throttle counters, shared by every hosting process, which fail closed when the store is away (viewers and regions are unaffected); the inventory service's capability registrations, which a copy serves from a short cache and answers `503` for when the store is away and it has nothing cached. A grid that runs more than one copy of any service needs one. |
| Simulator, Aperture → WHIP | The WHIP protocol over TCP, through Chattel and `Halcyon.Whip.Client` | Assets. Or local disk, through the same Chattel interface. |

The simulator always runs as a region of a grid: `CommunicationsStartup` builds `CommunicationsOGS1`, the XML-RPC client side of the
rows above, and there is no other mode (standalone mode, with its `CommunicationsLocal`, was removed by ADR 0040). `CommunicationsManager`
stays as the base class of the region's communications, the user server's and the test harness's.

## Scaling

The principle (ADR 0032, the owner's decision of 2026-11-16): **every grid-side service other than a region simulator runs as several instances of the same service behind a load balancer, and the grid behaves the same.** A region is exempt, because one process owns one region.

What that asks of a service, in short: any instance answers any request, so no state lives in one instance only; shared state is in MySQL or in the grid's shared store (one Valkey or Garnet, ADR 0034: a grid that runs more than one copy of any service needs one, and a single copy of everything needs none); a job that must run once says how instances share it; a cache has a stated bound on how stale a viewer can see it, one that holds across instances; the URLs a viewer is handed come from a configured public address; SIGTERM turns readiness to 503, drains and exits 0 (ADR 0028), and the health endpoints are what a balancer polls. A service that is inherently per-instance (Aperture) either has its owner send every control call to every instance and send it again on a schedule and when an instance appears, or is routed by a consistent hash of the capability ID.

Where each process stands is in [scaling.md](scaling.md) (the inventory service is the first made to run as several copies, [inventory/scaling.md](inventory/scaling.md); its registrations are in the grid's shared store, [ADR 0034](adr/0034-grid-shared-state-store.md)), which has, for every non-region process, the state it holds, what breaks with two copies behind a round-robin balancer, and the work to fix it. A balancer is not part of the minimum grid: the default Compose grid runs one copy of everything, and the overlays that run two copies behind a balancer are [containers.md](containers.md)'s subject. Every brief that adds or changes a service says `scaling: stateless`, `scaling: shared-state` or `scaling: per-instance with fan-out`.

## The assemblies and which way they depend

Arrows read "references". Nothing references upward.

| Assembly | References | Notes |
| --- | --- | --- |
| `Halcyon.Phlox` | nothing | The LSL compiler and VM. Namespace `Halcyon.Phlox`. |
| `Halcyon.Whip.Client` | nothing | The WHIP client. A NuGet package of its own. |
| `Chattel` | `Halcyon.Whip.Client` | Asset storage and the upstream pipeline. A NuGet package. |
| `Chattel-AssetTools` | `Chattel` | A NuGet package; nothing in Halcyon references it (its tests do). |
| `Halcyon.Framework` | `Chattel` | Core types, configuration, the HTTP server and XML-RPC, console, grid-level data access, inventory storage. Used by every process. |
| `Halcyon.Physics` | `Halcyon.Framework` | Jolt Physics, the mesher, the decomposer. The only project that references JoltPhysicsSharp. |
| `Halcyon.Region` | `Halcyon.Framework`, `Halcyon.Physics` | The scene graph, region modules, the viewer client stack, region persistence. **Region references Physics; Physics does not reference Region.** |
| `Halcyon.Scripting` | `Halcyon.Phlox`, `Halcyon.Region` | Hosts Phlox in a region and implements the LSL API (`LSLSystemAPI.cs`). |
| `Halcyon` (simulator exe) | `Halcyon.Scripting`, `Halcyon.Region`, `Halcyon.Physics`, `Halcyon.AdminApi` | The composition root: `Application`, `HalcyonBase`, the start-up steps, `RegionModuleCatalog`. The only place that knows every module. |
| `Halcyon.AdminApi` | `Halcyon.Framework`, `Halcyon.SharedStore` | The `/v1` admin API (ADR 0019, 0031): its Kestrel listener, settings and error shape; the token store (`Tokens/`: `ITokenStore`, in this process or on a RESP server); the route groups: `auth` (login, logout, whoami), `tokens` (service tokens, revoke) and `console` (run a command, stream the output). A library the simulator, the user server and the grid server host. |
| `Halcyon.SharedStore` | `Halcyon.Framework` | The grid's one connection to Valkey or Garnet and the plumbing every consumer shares (ADR 0034). The admin API and the inventory service reference it; the region does not. |
| `Halcyon.UserServer`, `.GridServer`, `.MessagingServer` | `Halcyon.Framework`; the user and grid servers also `Halcyon.AdminApi` | Three executables, no reference to the region or the simulator. |
| `aperture` | `Chattel`, `Halcyon.Whip.Client` | Own executable; shares no code with the simulator beyond the configuration layer and the health-endpoint files, compiled in as links. |
| `hc-database` | nothing in Halcyon | [`tools/Halcyon.Database/`](../tools/Halcyon.Database/). |

The namespaces are `Halcyon.*` (ADR 0039, brief 46 stage C; ADR 0012 had merged only the assemblies); the directories still carry the old names until stage D moves them to `src/`. Physics has its own record,
[`docs/physics/adr/`](physics/adr/README.md), and the list to check it in a viewer, [physics-validation.md](physics-validation.md).

## How the simulator starts

`Application.Main` in [`Application.cs`](../src/Halcyon/Application.cs), then the constructors, then `Startup()`.

1. **`Main`.** Two one-off commands return before anything starts: `--health-check` (a container probe, ADR 0028) and
   `--convert-config` ([configuration-migration.md](configuration-migration.md)). Then: the unhandled-exception hook,
   `CreateArgumentSource(args)` (the command line as a configuration layer), the PID file, log4net, culture. With
   `[Startup] background = true` it creates `HalcyonBackground`, otherwise `HalcyonSimulator`; either way `Startup()` runs,
   and a foreground simulator then loops on `MainConsole.Instance.Prompt()` on the main thread.
2. **Constructors.** `HalcyonBase` calls `ConfigurationLoader.LoadConfigSettings`: the layers (built-in defaults, master
   file, `config/*.toml`, `Halcyon.toml`, `HALCYON__` environment, command line) are merged and `ReadConfigSettings` fills
   `ConfigSettings` and `NetworkServersInfo`, warning once for each obsolete key. `HalcyonSimulator` reads the console type
   and starts the `Util.FireAndForget` thread pools. `AddHealthChecks` registers the liveness and start-up checks.
3. **`Startup()` → `StartupSpecific()`**, a chain of overrides that each do their part and call `base`:
   `HalcyonSimulator` makes the console and registers its commands, then calls `HalcyonBase`, which calls
   `RegionApplicationBase`, which: creates the **storage manager** (`CreateStorageManager`: the MySQL region and estate
   stores; the null store is the tests' alone, passed by their scene helper), the client stack manager, runs `Initialize()` (connects the
   asset store, `AssetStore.FromConfig`, and loads the default asset set the first time), starts the **region HTTP server**
   on `http_listener_port` with the health endpoints. The simulator does no TLS: a proxy in front terminates it, and `[Network] public_url`
   is the address viewers are handed (ADR 0030).
4. **Back in `HalcyonBase.StartupSpecific`**: statistics, the `ModuleLoader` (for the old-style modules), then
   **`RunStartupSteps`**, then `PostInitialize` on each step, then region logins are enabled and console commands added.
5. **The steps** ([`src/Halcyon/Startup/`](../src/Halcyon/Startup/), `IStartupStep`), in the fixed order of
   `RunStartupSteps`. Each has `Initialize(HalcyonBase)`, and all of them are initialized before any is post-initialized:

   | Step | `Initialize` | `PostInitialize` |
   | --- | --- | --- |
   | `RegionModulesStartup` | Registers `IRegionModulesController`; reads `[Modules]`; creates every shared module in the catalog that is not disabled and calls its `Initialize`. | Calls `PostInitialize` on the shared modules. |
   | `CommunicationsStartup` | Builds the library folder and the communications manager (`CommunicationsOGS1`, above) and registers `IUserService`. | Subscribes to region creation. |
   | `LoadRegionsStartup` | Registers `IRegionCreator`. | **Creates the regions**: loads the definitions (`region_info_source`: `Regions/*.toml` or `*.xml`, the web server, or `adminapi`: the process's enabled definitions from the admin API, [admin-api.md](admin-api.md#how-a-region-process-reads-its-definition)), checks them against each other, `ExpectRegions`, then `HalcyonBase.CreateRegion` for each; `ModuleLoader.PostInitialize`; tells the neighbours the regions are up. A process with no enabled definition starts with no region and does none of this. |
   | `AdminApiStartup` | Reads `[AdminApi]`; when enabled, checks it (a problem stops start-up), opens the token store (an unreachable RESP server stops start-up) and builds the listener. | Starts the listener. |
   | `ChatLogFileBackend` | Registers the chat log backend. | none |

6. **`CreateRegion`** (`HalcyonBase.CreateRegion` and `SetupScene`), once per region, in this order: the UDP client
   server for the region's port; the master avatar; `CreateScene` (the `Scene`); the world map; a `JoltScene` with the
   terrain and water level; the old-style modules, then the shared ones, then `RegionModulesStartup.AddRegionToModules`
   (the new-style ones, next section); a check that a permissions module loaded; `scene.SetModuleInterfaces`; land
   objects from storage; **`scene.Start()`** (the heartbeat threads); prims from storage; `RegisterRegionWithGrid`;
   `CreateScriptInstances`; the scene is added to the `SceneManager`; the UDP server starts listening. A failure to
   register with the grid ends the process with exit code 1.

Shutdown (`BaseHalcyonServer.Shutdown`, from the console, SIGTERM or SIGINT) turns readiness unhealthy first; then
`HalcyonBase.ShutdownSpecific` stops the admin API's listener and closes the scene manager, which shuts each scene down (and removes it from its region
modules), and the process exits with 0 after SIGTERM or SIGINT, 64 for an explicit shutdown, 63 for the console's restart.

## How a region module attaches to a scene, and how to add one

A **region module** is a class that adds behaviour to a region: chat, terrain, capabilities, the script engine itself.
There are three interfaces ([`src/Halcyon.Region/Framework/Interfaces/`](../src/Halcyon.Region/Framework/Interfaces/)):

- `INonSharedRegionModule`: one instance per region. The usual kind.
- `ISharedRegionModule`: one instance for the whole simulator, added to every region; it also has `PostInitialize`.
- `IRegionModule`: the older interface (`Initialize(Scene, config)`), for modules not yet converted. Listed apart in the
  catalog and created by `ModuleLoader`.

`IRegionModuleBase` (the first two) is `Name`, `ReplaceableInterface`, `Initialize(IConfigSource)`, `AddRegion(Scene)`,
`RegionLoaded(Scene)`, `RemoveRegion(Scene)` and `Close`.

**Nothing is discovered.** A module runs only if [`RegionModuleCatalog`](../src/Halcyon/Startup/RegionModuleCatalog.cs)
lists it (AGENTS.md, rule 1). The order of events for a new-style module:

1. `Initialize(config)`: once at start-up for a shared module; once per region, just before `AddRegion`, for a non-shared
   one. Read configuration here; do not touch the scene.
2. `AddRegion(scene)`: the module is handed the scene. Register what the module offers, with
   `scene.RegisterModuleInterface<T>(this)`, and subscribe to `scene.EventManager`. The controller then records the module
   in `scene.AddRegionModule(Name, module)`.
3. `RegionLoaded(scene)`: called on every module only after **all** modules have had `AddRegion`. This is where to ask for
   another module's interface (`scene.RequestModuleInterface<T>()`), because during `AddRegion` it may not exist yet.
4. `PostInitialize()`, shared modules only, once, after the regions exist.
5. `RemoveRegion(scene)` and `Close()` at shutdown.

`ReplaceableInterface` lets a module stand in for another: it is skipped if a module that registered that interface is
already in the scene, and otherwise loaded after the others (the deferred lists in `AddRegionToModules`).

An operator controls a module with `[Modules] Setup_<Id>`: `"disabled"`, or `"<port>/<class>"` (the port is passed to a
constructor that takes a `uint`). `<Id>` is the first argument of the catalog entry.

**To add a module:**

1. Write the class in `Halcyon.Region` (or `Halcyon.Scripting`, which references it) implementing one of the interfaces.
2. Add a `new RegionModuleEntry("<Id>", typeof(...))` to `RegionModules` in `RegionModuleCatalog.cs` (or the type to
   `LegacyRegionModules` for an `IRegionModule`).
3. Run `mise run test`. `RegionModuleCatalogTests` in [`tests/Halcyon.Simulator.Tests/`](../tests/Halcyon.Simulator.Tests/)
   fails for a public concrete module class in those two assemblies that is not in the catalog or in the test's own,
   commented exclusion list; that is what stops a module being silently never loaded.
4. If it needs a setting, document it in [configuration.md](configuration.md) and `bin/Halcyon.sample.toml`.

## The threads that matter

Threads started with `Watchdog.StartThread` ([`Watchdog.cs`](../src/Halcyon.Framework/Watchdog.cs)) are watched: each calls
`Watchdog.UpdateThread()` regularly and one that stops is reported.

| Thread | Per | Where | What it does |
| --- | --- | --- | --- |
| **Main** | process | `Application.Main` | A foreground simulator blocks here on the console prompt. |
| **Scene heartbeat** (`Heartbeat for region X`) | region | `Scene.Update` | The frame loop: scheduled object updates, `llTarget` checks, avatar updates, coarse locations, events, terrain, land, storage backup. Waits for the timing thread each frame. Its last-frame time is the **liveness health check** (`Scene.HeartbeatAge`, `[Health] heartbeat_stall_seconds`). |
| **Scene timing** (`Timing for heartbeat`) | region | `Scene.DoTiming` | Sleeps one frame length and signals the heartbeat; highest priority, so the frame rate does not depend on how long a frame took. |
| **Backup** | region, on demand | `Scene.UpdateStorageBackup` | Writes changed objects to the region store, from a pool of up to four threads shared by all regions (`Scene Backup`), or a `BackupWriter` thread. |
| **Physics heartbeat** and **Physics timing** | region | `JoltScene.Heartbeat`, `JoltScene.DoTiming` | The Jolt simulation thread and its timer. **All changes to the physics world go through a command queue:** any thread calls `QueueCommand` (a lock-free queue); the physics heartbeat drains it with `ProcessQueueCommands` before each `Simulate`, so Jolt is only ever touched from this one thread. What the engine changes reaches the scene through events its actors raise (for example `RequestPhysicsTerseUpdate`). |
| **Script engine** (`MasterScheduler`) | region | `Halcyon.Scripting` | One thread that ticks the `ExecutionScheduler` (each ready script gets a time slice of VM instructions) and the script loader. The engine is a non-shared region module, so there is one per region. |
| **Script state** (`StateManager`) | region | `StateManager.WorkLoop` | Schedules the saving of script state into the region's objects. |
| **UDP receive** | region | `UdpServerBase.AsyncBeginReceive` | Socket receive callbacks (`BeginReceiveFrom`); each hands the datagram to `LLUDPServer.PacketReceived`, which decodes it and adds it to a queue. |
| **Incoming and outgoing packets** | region | `LLUDPServer.IncomingPacketHandler`, `OutgoingPacketHandler` | Dispatch what the receive callbacks queued (`IncomingPacketHandler`); and, per client, send what the throttles allow, resend what was not acknowledged, and send acknowledgements. |
| **`Util.FireAndForget` pools** | process | `Util`, `WorkPool` | Two pools, `Default` (20 threads) and `LongIO` (16), for work that must not block a frame, for example finishing a viewer's `UseCircuitCode` handshake. |
| **HTTP** | per listener | `BaseHttpServer` | An `HttpListener` with its own `WorkPool` of 2 to 64 threads; request handlers, including capabilities, run there. |

A rule that follows: code on the scene heartbeat must not wait for a network call, MySQL or the physics thread; it queues
a command or uses `FireAndForget`.
