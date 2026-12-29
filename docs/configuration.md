# Configuration reference

Every setting the code reads, with the value it uses when the setting is absent and what it does. It is checked against
[`bin/Halcyon.sample.toml`](../bin/Halcyon.sample.toml) and
[`bin/aperture.sample.toml`](../bin/aperture.sample.toml); the inventory service has [its own section](#the-inventory-service). Where the two disagree, the code is the truth and the
[last section](#the-sample-and-the-code) lists the differences.

## How a setting is found

`Halcyon.toml` is TOML: text in `"quotes"`, numbers and `true`/`false` without, `#` for comments, `[Section]` headers.
Section and key names are not case-sensitive. A value is looked up in layers, each overriding the one before
(`ConfigurationLoader`, ADR 0016):

1. the defaults built into the program (the "default" column below is what applies when no layer sets it);
2. the master file, `config_master`;
3. the files in `config/`, `*.toml` in name order;
4. the main file, `Halcyon.toml` (or what `config_file` or `-config` names);
5. environment variables `HALCYON__<SECTION>__<KEY>` (two underscores between the parts), for example
   `HALCYON__STARTUP__CORE_CONNECTION_STRING`. Typed like the file: `true`, `42`, `1.5` are read as such. The log
   names the variable, never the value, so a secret can go here;
6. the command line: these `[Startup]` switches, written `-name=value` or `-name value`: `-gridmode` (accepted so that an old launch line parses; see `gridmode` below), `-config` (or
   `-config_file`), `-config_master`, `-config_directory`, `-background`, `-console`, `-gui`, `-save_crashes`, `-crash_dir`,
   `-pidfile`, `-logconfig`, and the old names `-inifile`, `-inimaster`, `-inidirectory`. Nothing else can be set there.

The sample, `bin/Halcyon.sample.toml`, is made to be the master file of layer 2 (the container images carry it as `/app/Halcyon.sample.toml`, and the Compose grid and the grids `halcyon-admin grid init` writes name it with `-config_master`): every example in it (a host, a URL, a connection string, a token, a name) is a comment, so that as a master file it gives each setting the default in the tables below. The few settings it does set are the ones whose default column says "the sample" (`startup_console_commands_file`, `shutdown_console_commands_file`, `OfflineMessageModule`, `OfflineMessageService`, `XmlRpcDebugEnabled`).

A boolean may be written `true`/`false` (or, in a file that is still INI or on the command line, `yes`/`no`/`on`/`off`).
A number that does not parse is reported and the default used. A `Halcyon.ini` is read with a warning through all of 10.x and is removed in 11.0:
[configuration-migration.md](configuration-migration.md) explains the conversion (`Halcyon --convert-config`) and
the keys that differ.

## Files and switches

| What | Setting or switch | Default |
| --- | --- | --- |
| The main file | `-config=PATH` (or `-config_file`), or `[Startup] config_file` (old: `-inifile`) | `Halcyon.toml`, or `Halcyon.ini` beside it |
| The master file | `-config_master=PATH`, or `config_master` (old: `-inimaster`) | none |
| The drop-in directory | `-config_directory=DIR`, or `config_directory` (old: `-inidirectory`) | `config` |
| Log configuration | `-logconfig=PATH` (switch only) | the built-in log4net setup |
| PID file | `-pidfile=PATH` (switch only; `[Startup] PIDFile` in a file does the same) | none |
| The old physics switch | `-physics=...` | ignored with a warning |

Region definitions are not in `Halcyon.toml`. They are `Regions/*.toml` (or the older `*.xml`), one region each, read by
`RegionLoaderFileSystem`, or XML from a web server (see [Region files](#region-files)).

## [Startup]

How the process starts and the settings that belong to no one module.

| Key | Default | What it does |
| --- | --- | --- |
| `gridmode` | none | **Removed** (ADR 0040): the simulator always runs as a region of a grid and connects to the user, grid and messaging servers. `true` is ignored with one warning. `false`, or any value that is not `true` or `false` (`0`, a misspelling, empty), from the file, the environment (`HALCYON__STARTUP__GRIDMODE`) or the `-gridmode` switch, **stops start-up** with exit code 1 and a message that says why; an absent key starts normally. |
| `config_file` | `Halcyon.toml` | The main configuration file, relative to the working directory. The command line spelling is `-config`. Old names: `inifile`. |
| `config_master` | none | A master file read first (a path; a URL is not accepted). Old name: `inimaster`. |
| `config_directory` | `config` | A directory whose `*.toml` files are read in name order after the master file. Old name: `inidirectory`. |
| `background` | `false` | Run without a console prompt (service mode). Command line: `-background`. |
| `console` | `local` | `local` is display-only; `basic` has a command prompt. `rest`, the remote console, does not exist (ADR 0019): the value gets one warning and the local console; the [admin API](admin-api.md)'s typed routes do what an operator needs ([there is no remote console](admin-api.md#there-is-no-remote-console)). |
| `gui` | `false` | Driven by an external GUI: a command console without a prompt. Command line only. |
| `startup_console_commands_file` | none (the built-in default is empty; the sample sets `startup_commands.txt`) | A file of console commands to run once start-up has finished; a missing file is skipped. A `${NAME}` in a line is replaced by the environment variable of that name (so a command need not hold a secret), and only a command's first two words are logged. |
| `shutdown_console_commands_file` | none (the built-in default is empty; the sample sets `shutdown_commands.txt`) | Console commands to run at shutdown. |
| `seed_oar` | none (off) | A region archive (OAR) this process loads into its region **once**, when the region is empty: for a test grid that comes with a world (the Compose grid, [containers.md](containers.md)). A relative path is read from the configuration directory (`HALCYON_CONFIG_DIR`). It runs at start-up, after the region has loaded its content and before the process reports it has started. "Empty" is no objects and the terrain a new region is given; a region with objects, or with terrain somebody has changed, is left exactly as it is, and nothing is ever deleted for the seed. "Once" is a marker file, `seed/<region UUID>.done` under `HALCYON_DATA_DIR`, written after the objects and the terrain are in the region's database, so the seed does not come back after the region has been cleared, and a seed that failed (no file, not an archive, the database refusing) is logged once, names the file and the reason, writes no marker and leaves the region running; the next start tries again. The archive is loaded with owner reassignment on, as `load oar --allow-reassign` does: an owner or creator the grid does not know becomes the estate owner, and no-copy objects in the archive are loaded (a load without reassignment leaves them out). An archive carries no parcels, so the region's land is untouched. Not set on a production grid. Set in a process that runs more than one region the process refuses to start, naming the key (one archive cannot seed two regions). A region brought online later through the admin API is not seeded. |
| `seed_land` | none (off) | A JSON file of the region's **land**, applied **once** at start-up right after `seed_oar` (an archive carries no parcels): the parcels (their cells, owners, a parcel deeded to a group), the environment of each, the layer scripts put on the region's or a parcel's environment, and the switch "parcels may override". A relative path is read from the configuration directory. The same two conditions as `seed_oar`: the marker `seed/<region UUID>.land.done` under `HALCYON_DATA_DIR` (written last, after everything is applied) and a region whose land is still the one a new region has (one parcel over every cell); land that has been changed is left exactly as it is. The file is read whole and checked before the region is touched (at most 16 MiB, JSON nested at most 16 deep, at most 4096 parcels, 4096 rectangles for a parcel, every cell in exactly one parcel, every environment and override accepted by a scratch environment store); a file that is not acceptable, or an apply that fails, is logged once with the reason, writes no marker, puts a new region's land back if it had been replaced, and leaves the region running; the next start tries again. Environments are stored as a viewer's are (source 1). Not set on a production grid; set in a process that runs more than one region the process refuses to start. [environment.md](environment.md#a-regions-land-from-a-file) has the format. |
| `timer_Script` | `disabled` | A file of console commands to run every 20 minutes; `disabled` turns it off. |
| `PIDFile` | none | Path of a PID file to write once running. (The `-pidfile` switch does the same and also records the state.) |
| `LogFile` | none | Overrides the file the log4net file appender writes to. |
| `save_crashes` | `false` | Write an unhandled exception, with a copy of the configuration file, to `crash_dir`. |
| `crash_dir` | `crashes` | Where crash reports go when `save_crashes` is on. |
| `region_info_source` | `filesystem` | `filesystem` reads region definitions from `regionload_regionsdir`; `webserver` fetches them from `regionload_webserver_url`; `adminapi` asks the admin API for the definitions of this process's `[Network] http_listener_port` (`adminapi_url`, `adminapi_token`: [admin-api.md](admin-api.md#how-a-region-process-reads-its-definition)). |
| `adminapi_url` | none | `region_info_source = "adminapi"`: the admin API that serves `/v1/regions` (the user server's), such as `http://userserver:9701`. No credentials in it. Required with `adminapi`. |
| `adminapi_token` | none | `region_info_source = "adminapi"`: the `region:self` token made for this region (`POST /v1/regions/{id}/tokens`). A secret: give it in the environment, `HALCYON__STARTUP__ADMINAPI_TOKEN`, never in a file. Required with `adminapi`. |
| `adminapi_host` | none | `region_info_source = "adminapi"`: the definition's `externalHost`, only needed when another host uses the same `http_listener_port` (without it the loader refuses definitions on more than one host). |
| `adminapi_attempts` | `6` | `region_info_source = "adminapi"`: requests before giving up on an API that is away or answers `5xx` (1 to 20); the waits double from 1 second to a cap of 15. A refused token or an unknown port is never retried. |
| `regionload_webserver_header` | none | One header line, `Name: value`, sent with the request to `regionload_webserver_url` (for example `Authorization: Bearer <a region:self token>`, to read the admin API's `GET /v1/regions/by-port/{port}?format=regionxml`). A secret: give it in the environment, `HALCYON__STARTUP__REGIONLOAD_WEBSERVER_HEADER`, never in a file. A value that is not one header line stops the load. |
| `regionload_regionsdir` | `Regions` | Directory of region definitions (`*.toml`, or the older `*.xml`). |
| `regionload_webserver_url` | none | URL that returns the region definitions as XML (`<Regions><Root><Config .../>`). Required when `region_info_source = "webserver"`. |
| `storage_connection_string` | none | MySQL connection string of the region database: prims, terrain, parcels, region settings. **Required**: a region with none stops at start-up (exit code 1) and says so. |
| `estate_connection_string` | the `storage_connection_string` | MySQL connection string for estate data. |
| `core_connection_string` | none | MySQL connection string of the core database: inventory, the admin API's grants and revocations, and the friend permissions module's writes (it is also what that module uses when there is no `[UserService] ConnectionString`). |
| `physical_prim` | `true` | Allow prims to be physical. |
| `see_into_this_sim_from_neighbor` | `true` | Let avatars in neighbouring regions see into this one. |
| `MaxRootAgents` | `100` | The most avatars a region admits at once. |
| `NonPhysicalPrimMax` | `256` | Maximum **size** in metres on any axis of a non-physical prim, for every region of the process. A region file's own `max_prim_size` replaces it where above 0; a value of 0 or less here means 256. It is not the number of prims a region holds (that is the region file's `prim_limit`). Announced to viewers per region as `OpenSimExtras.MaxPrimScale`: [Prim limits](viewer-support.md#prim-limits-per-region). |
| `PhysicalPrimMax` | `10` | Maximum **size** in metres on any axis of a physical prim. A region file's own `physical_prim_max` replaces it where above 0; a value of 0 or less here means 10. Announced per region as `OpenSimExtras.MaxPhysPrimScale` (a viewer's edit tool does not read it). |
| `ClampPrimSize` | `false` | Clamp prims to the size maximums (also on for a region whose file sets `clamp_prim_size`). The sample notes this is not applied consistently. |
| `MinimumTimeBeforePersistenceConsidered` | `60` | Seconds a changed object waits before the next backup sweep considers it. |
| `MaximumTimeBeforePersistenceConsidered` | `600` | Seconds after which a changed object is written in the next sweep whatever else is happening. |
| `StrictAccessControl` | `true` | `false` skips the region access check (`Scene.AuthorizeUserInRegion`) for agents and for objects entering the region. Leave it `true`. |
| `enableflyslow` | `false` | Allow the slower flying speed some viewers can select. |
| `enableprejump` | `false` | Allow the viewer's pre-jump animation. |
| `DefaultScriptEngine` | `Phlox` | The name of the script engine the scene starts scripts with. Phlox is the only engine. |
| `serverside_object_permissions` | `true` | Enforce permissions on the server (copy, modify, transfer, who may change the region or a parcel, the estate settings, inventory). **The default is `true`**: a configuration that never sets the key enforces them. With `false` the server carries out no checks at all, by the operator's explicit choice, so that anyone may change the region environment, estate settings, parcels and inventory, and the region logs one warning at start. |
| `propagate_permissions` | `true` | Propagate permission restrictions down through an object's contents. |
| `allow_grid_gods` | `false` | Let grid gods bypass permission checks. |
| `permissionmodules` | `DefaultPermissionsModule` | Which permissions module runs; the default is the only one. |
| `HttpProxy` | none | A proxy `llHTTPRequest` and dynamic textures go through. |
| `HttpProxyExceptions` | none | Regular expressions, separated by `;`, of URLs that bypass `HttpProxy`. |
| `aperture_server_port` | `8000` | Aperture's port, which the simulator reaches at the region's host name. It must be Aperture's `[Server] Port`. |
| `aperture_server_caps_token` | none: **required** | The token sent with every control request to [Aperture](aperture/README.md); must equal Aperture's `[Server] AdminToken`. Aperture is mandatory (it sends every texture and mesh; the simulator serves none), so the simulator does not start without this setting and says so in its log. |
| `aperture_server_url` | the region's host name and `aperture_server_port` | The public base URL viewers are handed for textures, meshes and assets: the capability URL is `{aperture_server_url}/CAPS/HTT/{capability}`. Set it to a load balancer's address when you run [several Aperture instances](aperture/README.md#running-several-aperture-instances). An absolute `http` or `https` URL with no query, fragment or user name (a trailing slash is dropped); anything else stops the simulator at start-up with a message that names the setting. This is Aperture's half of [`[Network] public_url`](#network) (ADR 0030): behind a proxy that terminates TLS it is `https://...`, and when its scheme differs from `[Network] public_url`'s (an unset one counts as `http`) the region logs one start-up warning naming both. |
| `aperture_server_control_urls` | the one Aperture on the region's host (`http://{region host}:{aperture_server_port}`) | The base address of every Aperture instance, as a list (`["http://10.0.0.5:8000", "http://10.0.0.6:8000"]`) or one string with commas. The simulator sends every control verb (`ADDCAP`, `REMCAP`, `PAUSE`, `RESUME`) to all of them, directly and never through a load balancer; an avatar's capability is offered when at least one acknowledges `ADDCAP`. Validated like `aperture_server_url`. Each instance's `[Server] AdminToken` must be `aperture_server_caps_token`. |
| `aperture_server_resync_seconds` | `60` | How often the simulator re-sends each registered avatar's capability and pause state to every Aperture instance, so a restarted instance serves the avatars who are logged in again. `0` turns it off. A whole number from 0 to 86400. |
| `rdb_connection_template` | none | Connection string for the region database used by places search and parcel lookups; the server part is filled in for each host in the core `RdbHosts` table. With no row in `RdbHosts` the template is not used: places search and parcel lookups read the region's own region database, the `storage_connection_string`, so a grid with one region database needs neither the table nor the template. A grid with several region databases lists the host of each in `RdbHosts` (its `host_name` column) and gives the template. |
| `rdb_connection_template_debug` | none | As above, used instead when debugging search. |
| `emailmodule` | `DefaultEmailModule` | Which email module sends `llEmail` mail. |
| `getemailmodule` | `DefaultGetEmailModule` | Which module receives mail for `llGetNextEmail`. |
| `XmlRpcRouterModule` | `XmlRpcRouterModule` | Which XML-RPC router module `llRemoteData` and `llOpenRemoteDataChannel` use. |
| `XmlRpcHubURI` | none | The hub URI the grid XML-RPC router module sends to. |

## [Network]

Where this simulator listens and where the grid is.

| Key | Default | What it does |
| --- | --- | --- |
| `hostname` | this machine's address | The host name or address viewers and other simulators use to reach this simulator. Also `NetworkServersInfo.HostName`. |
| `http_listener_port` | `9000` | The port of the region HTTP server: capabilities, region-to-region REST, XML-RPC from the grid servers. **On Windows** the process needs permission to listen on it: run it as an administrator, or once, as an administrator, `netsh http add urlacl url=http://+:9000/ user=DOMAIN\user` (the port you set, the account that runs the region). Without it the region stops at start with "Access is denied" and prints this command. |
| `public_url` | none: `http://{hostname}:{http_listener_port}` | The address **viewers** are handed for everything this region serves itself: every capability in the seed response, the upload URLs, and the seed capability of this region in a crossing out of it. **A region's public address travels through the grid** (ADR 0030): the region sends it to the grid server as `public_uri` when it registers, the grid server stores it in the `regions.serverURI` column and returns it with every region it describes, so the seed capability in the **login response** and the seed of a **teleport destination or a neighbour** (any region other than this one) are that region's public address too. A region that sets none, or a region or grid server that does not know the field, gives `http://host:port` there; a `public_uri` that is not a valid public address is dropped by whoever reads it. Written `scheme://host[:port][/prefix]` (a single trailing slash is dropped), for example `https://sim.example.org:9443` or `https://sim.example.org/east` where a proxy terminates TLS for this port or routes the prefix to this process (ADR 0030): an absolute `http` or `https` address, no user name or password, no query or fragment, a host name or IP address in plain ASCII, a port from 1 to 65535, and an optional path prefix of one or more segments of letters, digits, `-`, `.`, `_` and `~` (no empty segment, no `.` or `..`, no percent-encoding), at most 255 characters in all. **The proxy strips the prefix** before it forwards, so this process sees the paths it always sees and knows nothing of the prefix; it only puts the prefix in front of every path it hands a viewer. **Put the regions on a host of their own**: a script can serve any content type, HTML included, from `llRequestSecureURL`'s address, and cookies ignore the port, so a region on the host of the grid's pages (or of any page that keeps a cookie or a login) puts residents' content beside them; the simulator logs one start-up warning, naming both keys and quoting neither value, when this key and `[GridPages] public_url` have the same host ([security.md](security.md#the-regions-are-on-a-host-of-their-own)). A value that is not one stops the simulator at start-up with a message that names the setting (the value is never quoted). It may name another scheme and port than the ones this process listens on: for example because a proxy on 443 forwards to this process on another port. **Unset, every address is the plain `http://{hostname}:{http_listener_port}` one.** It changes nothing server to server: other Halcyon processes (the grid servers, other regions) still reach this one at `http://{hostname}:{http_listener_port}`, which the operator keeps reachable on a private network. With an `https` value `llRequestSecureURL` is granted, on this address under `/lslhttps/`; without one it answers `URL_REQUEST_DENIED`. `llRequestURL` does not depend on this key. **`/lslhttps/` is also reachable on the plain port**, like every capability URL (the key in the path is the secret): a script that must be called only over TLS needs the proxy to be the only way to the port. The simulator does no TLS and no ACME itself: the `http_listener_ssl` settings are not read (see below). |
| `grid_server_url` | `http://127.0.0.1:8001` | The grid server. |
| `grid_send_key` | **none: required** | **The grid key, the grid's root secret.** The key this simulator sends to the grid server and in the `Authorization` header of every call to another region, and the key it requires on every call another region, the user server, the messaging server or the instant-message bridge makes to it (`Authorization: Basic base64(key:key)`, compared in constant time, checked before the body is read). Whoever holds it can log in as any avatar and rez any object in this region, so give it a long random secret (`halcyon-admin grid init` writes one; or `openssl rand -hex 32`) and give the same one to every process of the grid. **A simulator whose `grid_send_key` is unset, empty or the literal `null` does not start** (one fatal line naming the setting). Must match the grid server's `sim_recv_key`. Environment: `HALCYON__NETWORK__GRID_SEND_KEY` (the Compose files set it from `HALCYON_GRID_KEY`). |
| `grid_recv_key` | **none: required** | The key the simulator expects from the grid server, checked on its own: it must match the grid server's `sim_send_key` (the same value in the usual one-key grid). Unset, empty or `null` stops the start-up exactly as `grid_send_key` does. Environment: `HALCYON__NETWORK__GRID_RECV_KEY`. |
| `allow_insecure_grid_key` | `false` | **Only for a deliberately insecure setup**, such as a throwaway grid on one machine nobody else can reach: with `true` a simulator starts with `grid_send_key` and `grid_recv_key` set to the literal `null`, after **one warning** at start-up that says anyone who can reach its HTTP port can log in as any avatar and rez any object. A key that is not set at all is still refused. Prefer a real key to this: every shipped Compose file, the developer grid and `grid init` already have one. |
| `user_server_url` | `http://127.0.0.1:8002` | The user server. |
| `user_send_key` | none | The key this simulator sends to the messaging server's `get_presence_info_bulk`. Optional: nothing checks it. Set it to the grid key. |
| `user_recv_key` | none | The key it expects from the user server. Optional, as above. |
| `messaging_server_url` | `http://127.0.0.1:8006` | The messaging server; it uses the user server's keys. |
| `asset_server_url` | none | The WHIP server, `whip://password@host:32700`. Leave unset and set `[Assets] LocalStoragePath` to keep assets on local disk (development). |
| `shard` | `Production` | The value of `X-SecondLife-Shard` sent by `llHTTPRequest`, and of `llGetEnv("shard")`, which is `Halcyon` when it is unset. |
| `user_agent` | not sent | The `User-Agent` `llHTTPRequest` sends. |
| `remoteDataPort` | `0` | Port of a separate XML-RPC server for `llRemoteData` requests, started when the XML-RPC module is enabled. |
| `proxy_url` | none | URL of a port proxy to register each region's port with. |
| `proxy_offset` | `0` | The port offset the proxy applies. |

## [Library]

The library folder every user sees, and the default asset sets (the inventory service reads the first two keys from the same section of its own
file). A file that has one of these three keys in `[StandAlone]` (where 0.9.45 kept them) is read, with one warning per key that names the right place,
and if `[Library]` also has the key (the sample, which is the master file in the containers, does) the `[StandAlone]` one is ignored with a warning.

| Key | Default | What it does |
| --- | --- | --- |
| `LibraryName` | `Library` | The name of the library folder every user sees (other values cause translation problems in viewers). |
| `LibrariesXMLFile` | `./inventory/Libraries.xml` | The library inventory definition. |
| `AssetSetsXMLFile` | `./assets/AssetSets.xml` | The default asset sets to load into an empty asset store. |
| `default_outfit` | `Initial Outfits/Default` | The library folder (a path below the library root, 1 to 4 names separated by `/`) a **new account** is dressed in when it is made: its wearables are copied into the account's inventory, linked from Current Outfit and My Outfits, and stored as its appearance. Read by the **user server** (and by `grid init` for the first administrator, from `HALCYON__LIBRARY__DEFAULT_OUTFIT`). `""` dresses no one (a new account starts with the empty appearance, a cloud in a viewer until something is worn). A bad path stops start-up naming the key; a folder that is not in the library is one warning per new account and an undressed account. Existing accounts are never touched. What an outfit folder is: [inventory/new-accounts.md](inventory/new-accounts.md). |

The rest of the `[StandAlone]` section does not exist (ADR 0040: there is no standalone mode) and is ignored with one warning per key (see "Settings that are read
and ignored" below); a file that has any `[StandAlone]` key also gets one error-level line at start-up saying that standalone mode does not exist and that the
process starts as a region of a grid.

## [Assets]

Local storage beside the asset server (Chattel). The simulator keeps no asset cache of its own (AGENTS.md, rule 7).

| Key | Default | What it does |
| --- | --- | --- |
| `LocalStoragePath` | none | A folder in which Chattel keeps a permanent copy of every asset it reads or writes, and serves reads from it. With no `asset_server_url`, the only store. |
| `WriteCacheFile` | none | With local storage on, a file that journals writes not yet confirmed by the asset server so they are re-sent after a crash. |
| `WriteCacheRecordCount` | `0` | How many records that journal holds. |
| `NotSentToAssetServer` | none | Opt-in. A comma-separated list of filters; an asset matching any one is kept in local storage and **not sent to the asset server**. A filter is `local` or `temporary` (the asset's flag of that name) or both joined by `+` (`local+temporary`: both flags). Needs `LocalStoragePath` (the simulator refuses to start without it). With no asset server it is ignored. Read the warning below before using it. |

**Warning for `NotSentToAssetServer`.** An asset kept off the asset server exists only in this simulator's local storage: another region server, Aperture and the asset server itself will not have it, and losing the local storage loses it. These are the assets the simulator writes with the flags set (found in the code): *baked textures* (the baked-texture upload capability) are `local` and **not** `temporary`, and the baked-texture cache hands them to other regions and Aperture through the asset server, so `local` alone would leave avatars unbaked for everyone on another host: do not use `local` by itself. *Scripted dynamic textures* are `temporary` and not `local`, and Aperture serves them from the asset server, so `temporary` alone would stop them showing from another host. *Viewer uploads* get whatever `store_local` and `temp_file` the viewer asked for (temporary uploads, snapshots and the like). A generated test animation (`local` and `temporary`) is the only asset with both flags. So `local+temporary` is the narrowest useful filter, and `temporary` the next; both leave baked textures alone.

## [Communications]

| Key | Default | What it does |
| --- | --- | --- |
| `InterregionComms` | `RESTComms` | `RESTComms` for communication between all regions; `LocalComms` for only those on the same simulator. |

## [Modules]

Which region modules run. For each catalog entry `Setup_<Id>`: `disabled`, or `<port>/<class>` (see [architecture.md](architecture.md)).

| Key | Default | What it does |
| --- | --- | --- |
| `Setup_<Id>` | none | `<Id>` is the module's name in `RegionModuleCatalog`. `disabled` stops it loading. |

## [Inventory]

| Key | Default | What it does |
| --- | --- | --- |
| `inventory_connection_string` | `legacy_inventory_source` | MySQL connection string for inventory. |
| `legacy_inventory_source` | the `core_connection_string` | Where inventory lives when `inventory_connection_string` is not set. The notecard record's two tables (core upgrade 14, [database.md](database.md)) must be in this database. |
| `notecard_max_bytes` | `262144` (256 KiB) | The largest notecard asset a save may store, in bytes (a bound of 71680 to 16777216; the largest text a notecard may hold is 64 KiB). A save over it is refused and the viewer is told; nothing is stored. A legacy notecard over it is not bridged (its embedded items cannot be copied out). A value outside the bound is not used: the default is, and the region logs one warning. [inventory/notecards.md](inventory/notecards.md). |
| `notecard_max_embedded_items` | `256` | How many items embedded in a notecard a save checks (0 to 4096; the first ones in the notecard, the rest are kept in the text and cannot be copied out). `0` accepts none. A value outside the bound is not used: the default is, and the region logs one warning. |

## [InventoryService]

The inventory service (`Halcyon.InventoryServer`, ADR inventory/0002) serves the viewer's inventory capabilities; the region
hands viewers its URLs and registers each agent's capability with it. The service is required: a region without all three keys
(`public_url`, `control_url`, `token`) offers no inventory capabilities and logs an error at start-up (there is no UDP inventory fetch, so no viewer can then read its inventory). The service's own file, `inventoryserver.toml`, is described in
`bin/inventoryserver.sample.toml`; the protocol in [inventory/api.md](inventory/api.md).

| Key | Default | What it does |
| --- | --- | --- |
| `public_url` | none | The service's viewer port as viewers reach it, for example `http://inventory.example.org:8004` (`https://...` where a proxy terminates TLS for it, ADR 0030). It may be a balancer's. Keep its scheme the same as `[Network] public_url`: when they differ the region logs one start-up warning naming both. |
| `control_url` | none | **One** URL: the internal port of a copy of the service, or a balancer's address for it, for example `http://10.0.0.5:8005`. The registrations are in the grid's [shared store](#sharedstore), so any copy takes any call and nothing lists the copies; a service that failed is skipped for 30 seconds and then sent every live registration again at once (a registration made during an outage works within about 31 seconds of the service answering), the renewal runs every 60 seconds, and a lost `REMCAP` is ended by the 180-second lease. The region logs one warning for plain `http` to a host that is not this machine (the token travels in the path of every call); the value may carry a path prefix but no user name, password, query or fragment. `control_urls`, a list of every copy, is not read: a region that sets it logs one warning and offers no inventory capabilities. [inventory/scaling.md](inventory/scaling.md). |
| `token` | none | The token sent with every control call; must equal the service's `[InventoryServer] token`. |

## [Security]

How account passwords are stored and checked (ADR 0021; the full account is [security.md](security.md)). Read by the user server.
A region reads none of it (ADR 0040).

| Key | Default | What it does |
| --- | --- | --- |
| `argon2_memory_kib` | `19456` | Memory one Argon2id hash uses, in KiB. |
| `argon2_iterations` | `2` | Passes over that memory. |
| `argon2_parallelism` | `1` | Lanes. |
| `argon2_max_concurrent` | the processor count | Hashes that may run at once. |
| `throttle_viewer_logins` | `true` | Throttle viewer logins, and the user server's old web login page (deprecated in 10.1), by the same counters; see [security.md](security.md#throttled-logins). `false` also removes the limit, and the refusal when the counters cannot be read, on the password the signed-in account page asks again. |
| `throttle_viewer_name_failures` | `20` | Failed viewer logins as one name from one address in the window, before that address is refused that name. 1 to 1000000. Twice this number is also the most wrong passwords the signed-in account page takes for one account, from every address together, in the window ([security.md](security.md#the-signed-in-account-page)). |
| `throttle_viewer_address_failures` | `120` | Failed viewer logins from one address, whatever the name, in the window, before that address is refused. |
| `throttle_password_check_account_failures` | `30` | The most wrong passwords a website's password check (`POST /v1/users/credentials:check`) takes for one account, from every address together, in one hour (the window is an hour whatever `throttle_window_minutes` is). Over it the check refuses that account, a right password included, until the hour has passed. A right password does not lower it, and viewer logins and the sign-in page never read it. 1 to 1000000. See [security.md](security.md#the-password-check-of-a-website). |
| `throttle_admin_name_failures` | `10` | The same two limits for logins to the admin API (read by every process that hosts the login: the user server). |
| `throttle_admin_address_failures` | `30` | |
| `throttle_window_minutes` | `15` | How long a failure counts, for all four limits. 1 to 1440. |
| `login_max_pending` | eight per processor (at least 4) | How many logins, viewer and admin API together, may be checking a password or waiting for a hash slot at once in this process. A login past it is refused at once (a viewer is told the login server is busy; the admin API answers `503` with `Retry-After: 1`) and is not counted as a failure. 1 to 100000. See [security.md](security.md#bounding-logins-checked-at-once). |
| `login_max_pending_per_address` | `0` (a quarter of `login_max_pending`, at least 2) | How many of those slots one client address may hold at once, so that one address cannot make every other login busy. An address that holds its share is refused at once like a full gate (and counted as `busy_address` in the login metric), without taking a slot from anyone else. The address is the one the login throttle counts (the client behind a trusted proxy; an IPv6 address by its /64). 0 is the default, never "no limit"; 1 to `login_max_pending` otherwise (equal to it is no per-address limit); a value above `login_max_pending` stops start-up. Raise it, with `login_max_pending`, for a site with many people behind one address. Each process counts its own. See [security.md](security.md#bounding-logins-checked-at-once). |
| `throttle_slowing_max_seconds` | `3` | The longest the answer to a failed login is held back as failures against its name pile up (a slowing, never a refusal). 0 to 30; 0 switches it off. |
| `legacy_password_hashes` | `allow` | `deny` refuses accounts that still have only the old MD5 hash until their password is reset. |

## [UserServer]

Read by the user server only (ADR 0028).

| Key | Default | What it does |
| --- | --- | --- |
| `startup_console_commands_file` | none | A file of console commands the user server runs once its modules have registered them and before it reports it has started: `ensure user <first> <last> <pass> <x> <y> <email> [<uuid>]` makes an account if no account has that name and leaves an existing one alone. The Compose grids make their test account this way. `${NAME}` in a line is replaced by the environment variable of that name. A different key from `[Startup]`'s, because the simulator reads the same `Halcyon.toml`. |
| `profile_cache_seconds` | `0` | How long the user server may serve a profile, a name or a name lookup from memory without reading MySQL again, from 0 to 60 (more stops the start-up). `0` keeps none: every read is from the database, so every copy of the user server sees a change at once, which is what a grid with more than one copy needs (ADR 0032). A value above 0 lowers the load on the database and means a profile field, a name or a god level changed by another copy or by the website toolkit shows up on every copy at most that many seconds late. A session is never kept, whatever this is set to. Environment: `HALCYON__USERSERVER__PROFILE_CACHE_SECONDS`. |
| `login_settings_cache_seconds` | `5` | How long a copy of the user server uses the login level and the message of the day it read before it reads them again, from 0 to 60 (outside that stops the start-up; 0 reads them for every login). They are rows of the table `gridsettings` (core upgrade 13), so every copy obeys the same ones, and this is the **bound**: closing, opening or re-wording the grid through any copy takes effect on every copy within this many seconds (the copy that took the change sees it at once). **While there is no row** the level is `default_loginLevel` of `UserServer_Config.xml` and the message is `default_startup_message`; a stored level of 0 means open whatever `default_loginLevel` says. The console's `login level`, `login reset` and `login text` and the admin API's `PUT /v1/grid/login` write the rows; start-up writes nothing, so a restart never reopens a closed grid. If MySQL cannot answer, the last values stay in force; a copy that has not yet read any refuses every login. A database that has not had core upgrade 13 uses the configured values and logs one error a minute saying to run `hc-database --upgrade --type core`. Environment: `HALCYON__USERSERVER__LOGIN_SETTINGS_CACHE_SECONDS`. |
| `shutdown_drain_seconds` | `0` | How long the user server keeps serving after a stop (SIGTERM or SIGINT, or the console's `quit`) has turned `/health/ready` to 503, before it stops, from 0 to 3600 (outside that, or not a whole number, stops the start-up). With `0` it stops at once. A balancer that polls readiness every few seconds still sends requests to a process for a few seconds after readiness turns 503; set this a little above the balancer's poll period (a few seconds) and the stop costs it no failed request. **The container's stop grace period must be longer** (Compose `stop_grace_period`, Kubernetes `terminationGracePeriodSeconds`), or the runtime kills the process in the middle of the drain; the Compose files give the grid servers 30 s. The grid server and the messaging server read the same key from the environment only: `HALCYON__GRIDSERVER__SHUTDOWN_DRAIN_SECONDS` and `HALCYON__MESSAGINGSERVER__SHUTDOWN_DRAIN_SECONDS`. The simulator has none (a region is not behind a balancer). Environment: `HALCYON__USERSERVER__SHUTDOWN_DRAIN_SECONDS`. |
| `message_server_lease_seconds` | `180` | How long a messaging server's registration lives without being renewed, from 5 to 3600 (outside that stops the start-up). A messaging server registers with the user server when it starts and **every 60 seconds** after, so the default is three renewals' worth: a messaging server that stops (or is cut off) is forgotten after this long, and one that is only slow is not. A lease under 90 seconds can drop a running messaging server between its renewals, and the start-up log warns. The same lease applies with and without a shared store. Environment: `HALCYON__USERSERVER__MESSAGE_SERVER_LEASE_SECONDS`. |
| `message_server_cache_seconds` | `5` | How long a copy of the user server uses the list of registered messaging servers it read before it reads it again, from 0 to 60 (outside that stops the start-up; 0 reads it for every notice). It is the **bound** with several copies: a messaging server that registers, renews or deregisters through any copy is known to every copy within this many seconds (the copy that took the call knows at once). With no `[SharedStore]` the list is in the process and this only costs a read of memory. Environment: `HALCYON__USERSERVER__MESSAGE_SERVER_CACHE_SECONDS`. |
| `trusted_proxies` | none | The addresses of the load balancers or reverse proxies in front of the user server's port that may tell it who really called, in `X-Forwarded-For`: IP addresses and CIDR ranges, a TOML array (`["10.1.0.0/16", "192.0.2.10"]`) or text separated by commas or spaces. **Empty (the default) means no header is ever believed**, and every caller is the TCP peer. A call from a peer **not** in the list has its header ignored entirely. A call from a listed one has the address of the client read from the header, walking from the right and skipping entries that are listed too (a chain of proxies); that address is the one the 31 trusted-network checks (`trustednetworks.txt`), the ban list (`bans.txt`), the login throttle and the address stored with a session use. A proxy that sends no usable header (missing, malformed in the rightmost 16 entries or 1,024 characters it looks at, or only proxies; what a client wrote to the left of that is ignored; the user server's listener keeps only the last header line) is treated as an unknown address that the trusted-network checks always refuse (and the log says so once a minute). A balancer must **append** to the header or **replace** it, never pass a client's own through; [security.md](security.md#the-callers-address-and-a-load-balancer) has the rest. **List the balancer's exact addresses, never a network that also holds callers** (regions, the messaging server, the bridge): their direct calls would be taken for calls through a proxy, with no header, and refused; the start-up log warns once when a listed range is wider than /8 (IPv4) or /32 (IPv6) and does not refuse. An entry that is not an address or a range, or a range of prefix length 0, stops the start-up with the setting named. Environment: `HALCYON__USERSERVER__TRUSTED_PROXIES`. |

## [SignUp] and [AccountService]

Read by the user server (ADR 0051, [getting-in.md](getting-in.md)). **Everything is off unless it is set**: a grid that sets neither section has no sign-up and none of the routes below.

| Key | Default | What it does |
| --- | --- | --- |
| `[SignUp] modes` | none (sign-up is closed) | Which ways in are open, as a TOML array of words (or one text with commas): `invite` (a code from an operator opens an account), `open` (anyone may) and `approval` (an operator approves each request). `invite` may be combined with either of the others; **`open` with `approval` stops the start**, as does any other word, and the message names `[SignUp] modes` and quotes nothing. An empty list is the default: closed. This is the value **while no row exists**: the row `signup_modes` of `gridsettings` (the words, comma separated; an empty row means off) replaces it for every copy, and `halcyon-admin grid set-sign-up` (`PUT /v1/grid/sign-up`) writes it without a restart. A row that someone wrote by hand that is not a set of modes means closed, with a warning a minute that never quotes it. It is read through the same cache as the login level (`[UserServer] login_settings_cache_seconds`, 5). |
| `[SignUp] posts_per_address_hour` | 20 | Open sign-up: how many posts to `signup/create` one visitor's address may make in an hour, whatever the outcome. 1 to 1,000,000; anything else stops the start with a message that names the key. Counted in the shared store when there is one. |
| `[SignUp] accounts_per_address_day` | 3 | Open sign-up: how many accounts one address may make in 24 hours. Same range and rule. |
| `[SignUp] accounts_per_hour` | 30 | Open sign-up: how many accounts the whole grid takes in an hour through `signup/create`. Same range and rule. |
| `[SignUp] wrong_codes_per_address_hour` | 10 | Invitation codes: how many wrong codes one visitor's address may try in an hour (any code that cannot be used counts: not a code, nobody made it, used up, expired, revoked, for another name). Past it the answer is "busy" **before the table of codes is read**. 1 to 1,000,000. Counted in the shared store when there is one (key `signup:code:<address>`). |
| `[SignUp] resident_invites` | 0 | How many unused invitation codes one resident may hold at once; **0 (the default) means residents make none**. 0 to 1000. A code that is used, revoked or has ended frees its place. Made on the signed-in account page (`[WebSession] enabled`); with the browser sign-in off the setting does nothing and the start-up log line says so. |
| `[SignUp] resident_invite_min_account_days` | 30 | How old an account must be, in days, before it may make a code. 0 to 3650. |
| `[SignUp] application_days` | 14 | Approval: how long an application waits for an operator, and how long an approved one may be finished (the lifetime of the invitation that approving makes). 1 to 3650. |
| `[SignUp] applications_pending_max` | 500 | Approval: how many applications may wait at once; past it the form says "Applications are closed for now." (and `signup/apply` answers `full`). 1 to 1,000,000. |
| `[SignUp] applications_per_address_day` | 3 | Approval: how many applications one visitor's address may make in 24 hours; only a stored application counts. 1 to 1,000,000. Counted in the shared store when there is one (key `signup:apply:<address>`). |
| `[SignUp] applications_per_hour` | 30 | Approval: how many applications the whole grid stores in an hour, a brake on a flood from many addresses (the per-address limit counts an IPv6 /64, so a /56 is 256 addresses); only a stored application counts, and it is read before the name is checked or anything is written. 1 to 1,000,000. Counted in the shared store when there is one (key `signup:apply-grid`, 1 hour), else in the process. Past it the form says sign-up is busy. |
| `[SignUp] ask_note` | true | Approval: whether the form asks the applicant for a note for the operator (up to 500 characters, stored as typed, never logged). With false the field is not on the page and a note sent anyway is dropped. |
| `[SignUp] invite_history_days` | 90 | How long an ended invitation code and its record of who was invited are kept; the user server sweeps older ones every hour, on every copy. 1 to 3650. |
| `[AccountService] token` | none (the routes are not there) | The secret of the account service channel: `POST /account-service/v1/...` on the user server's own port, called by the grid pages. **From the environment only** (`HALCYON__ACCOUNTSERVICE__TOKEN`) **or a file** (`token_file`; a relative path is relative to the configuration directory; one trailing newline is not part of it): a `token` in `Halcyon.toml` stops the start and the message names the key, never the value. At least 32 characters (`halcyon-admin grid init` makes 43). Both `token` and `token_file`, or a `token_file` that cannot be read or is empty, stops the start. With no token no route is registered and every path under `/account-service/` is the server's own `404`. The grid pages' `[GridPages] account_service_token` must be the same value. |
| `[AccountService] token_previous`, `token_previous_file` | none | The secret being rotated out, from the same two sources: both are accepted while a rotation is open (the procedure is the service host's, [service-host.md](service-host.md#rotating-the-token): set the new one on the user server with the old one as `token_previous`, then on the grid pages, then drop `token_previous`). Setting it without `token`, or equal to `token`, stops the start. |

## [Terms]

Whether and where the terms of use are asked, and which version is in force ([getting-in.md](getting-in.md#terms)). Read by the user server only, at start: a change needs a restart (the version can also be set while running, through the row `terms_version`).

| Key | Default | What it does |
| --- | --- | --- |
| `[Terms] require` | none (off) | Where the terms are asked, as a TOML array of words (or one text with commas): `signup` (the form on `/signup` and `signup/create` ask for agreement) and `login` (an account that has not accepted the current version is answered `tos` at login). Empty is off: nothing is asked or recorded and the login answers as it did. **Any other word stops the start**; the message names `[Terms] require` and quotes nothing. Configuration only. |
| `[Terms] version` | none | The version in force while there is no `terms_version` row in `gridsettings` (`halcyon-admin grid set-terms` writes it without a restart). 1 to 32 letters, digits, dots, dashes and underscores. **`require` not empty with no version from either place stops the start.** |
| `[Terms] login_message` | none | The text of the viewer's terms dialog, replacing the terms page's address. Up to 2,000 characters, no control characters except newline and tab; anything else stops the start with a message that names the key. |

## [WebSession]

The sign-in token a viewer's login answer may carry and the browser session it is exchanged for ([getting-in.md](getting-in.md#the-browser-session), ADR 0051 decision 10). A stock Firestorm does not hand the cookie to its built-in browser on a Halcyon grid, so with it the account pages show the plain page ([getting-in.md](getting-in.md#the-browser-session)). Read by the user server only, at start: a change needs a restart. A value that is not a number, or is out of its range, stops the start with a message that names the key and never the value.

| Key | Default | What it does |
| --- | --- | --- |
| `[WebSession] enabled` | `false` | The switch. On, a successful login answer carries `openid_url` (`<[GridPages] public_url>/session`) and `openid_token`, **when every condition holds**: `[AccountService] token` is set, `[GridPages] public_url` is an `https` address (or `allow_plain_http` is true), no web profile address is configured (`profile_server_uri` in `UserServer_Config.xml`, or `[GridInfo] web_profile_url` or `profileuri`), and no region is registered on the pages' host name or a sub-domain of it. A missing condition does not stop the start: the login answers as it did and **one line** in the log names the setting to change, said again only if the problem goes away and returns. |
| `[WebSession] sign_in_page` | `false` | The switch of the sign-in page of the grid pages, `/account/sign-in` ([getting-in.md](getting-in.md#signing-in-on-the-page), [rows 360 to 366](compatibility.md)): a form that signs a resident in from any browser, with a second form for a code where the account has two-factor login. It does something only while `enabled` is true **and its conditions hold, and while `[Security] throttle_viewer_logins` is true** (the page counts its tries in that throttle); a value that is not true or false stops the start naming this key and never the value. While it is on the layout of the pages shows "Sign in" or "Signed in as", `get_grid_info` carries `account` (`<[GridPages] public_url>/account`, unless `[GridInfo] account` is set, which wins even when empty) and a session the page makes is of its own kind, which a viewer's log-off does not end (its cookie is `__Host-halcyon_session` on an `https` grid). While it is off the pages are what they were except for the plain "closed" page at `/account/sign-in`, the question the pages ask the user server about once in fifteen seconds and a layout line that shows nothing ([getting-in.md](getting-in.md#signing-in-on-the-page)). |
| `[WebSession] allow_plain_http` | `false` | Lets an `http` `[GridPages] public_url` carry the sign-in, for a grid that is not on the internet (a development grid). |
| `[WebSession] signin_token_seconds` | `120` | How long a sign-in token is good, 10 to 600. |
| `[WebSession] max_hours` | `12` | How long a browser session is good, 1 to 168 hours, whatever else holds. |

The tokens and the sessions are kept in the grid's shared store when there is one (the four namespaces `websignin`, `websigninused`, `websession` and `websessionof` of [`[SharedStore]`](#sharedstore), and `websigninstep` with `sign_in_page`; a user server's ACL must allow `SET NX PX`, `GETDEL`, hashes and those key patterns, checked at start-up only while the switch is on), and in the process otherwise, which is right for one copy only. Only the SHA-256 of a token or a session is ever stored. A further key, `halcyon:websessiongen:0` (namespace `websessiongen`), holds the sessions' generation, one number with no lifetime: a user server that starts with the switch **off** raises it with one `INCR`, and one that starts with it on reads it once and keeps it, so a session made before the switch was turned off is no session when it is turned on again. A user server's ACL therefore needs `GET` and `INCR` on that key even while the switch is off; with `sign_in_page` on the same applies to a second key, `halcyon:websessiongen:1`, the generation of the page sessions, and a sixth namespace, `websigninstep` (`halcyon:websigninstep:` and 64 hex characters), holds the single-use step between a right password and a code, taken by `GETDEL`, for five minutes; where it does not allow it the start logs one warning and goes on. Set the switch the same on every user server copy. With no shared store the process's memory is empty at every start and nothing needs doing.

## [TwoFactor]

Two-factor login: the key that seals what the user server stores, and how long a computer is remembered ([getting-in.md](getting-in.md#two-factor-login), ADR 0051 decision 12). Read by the user server only, at start: a change needs a restart. A problem **stops the start** with a message that names the key and never what was in it.

| Key | Default | What it does |
| --- | --- | --- |
| `[TwoFactor] enabled` | `false` | The switch. On, the user server offers two-factor login: each account then turns it on for itself (an operator cannot turn it on for someone, and in this release a grid cannot require it), `account/two-factor` of the account service is served with the browser session, `account/password` asks an account that has it on for a code, the viewer's login and the admin API's login ask such an account for a code (**a password alone never logs into it**), and the admin API serves `GET` and `DELETE /v1/users/{id}/two-factor`, `POST /v1/users/two-factor/reset-all` and `DELETE /v1/users/{id}/remembered-computers`. **With it on and no valid key the user server does not start.** **With it off and any account that has a confirmed second factor the user server does not start either**, and says how many accounts (never which): switch it on again, run `halcyon-admin user reset-all-two-factor`, then switch it off ([getting-in.md](getting-in.md#two-factor-login)). Anything but `true` or `false` stops the start. |
| `secret_key_file` (or the environment variable `HALCYON__TWOFACTOR__SECRET_KEY`) | none | The key that seals every account's two-factor key at rest (AES-256-GCM): **a file of 64 hexadecimal characters**, 256 bits, with at most a trailing newline (`openssl rand -hex 32`, or the `TWO_FACTOR_KEY` that `halcyon-admin grid init` writes). Never in a settings file (**a key set there stops the start**), only in the environment or in a file the setting names; both at once stop the start. A relative path is read from the configuration directory. Only the user server gets it. **Keep a copy where the database's backups are not**: without it every account's second factor is unreadable, and a login for such an account is refused (never read as "no second factor"); the way out is the operator's reset, one account at a time. |
| `secret_key_previous_file` (or `HALCYON__TWOFACTOR__SECRET_KEY_PREVIOUS`) | none | The key being changed away from: rows sealed under it are read, and sealed again under the current key at each account's next right code. Changing the key is: put the old key here and the new one in `secret_key_file`, restart every copy, and **keep the old one until every account has made new recovery codes** (a recovery code's hash cannot be sealed again without the code; the hash under the old key is still looked for while it is set). Setting it without a current key, or equal to it, stops the start. |
| `[TwoFactor] remember_days` | `30` | How long a computer is remembered after a login that passed with a code, 0 to 30 (the viewer's own box says 30 days). 0 remembers none. Anything else stops the start. |

The guess limits are not settings: five wrong codes from one address for one account in 15 minutes refuse that address, and ten wrong codes for one account in an hour from anywhere, or ten in 24 hours however slowly, lock its second factor (15 minutes, doubling at each lock up to a day, kept in the account's row so that every copy sees it and a restart of the shared store does not forget it). They are counted with the login's other counters in the shared store's `throttle` namespace (`twofactor:pair:...`, `twofactor:account:...` and `twofactor:day:...`, keyed by a hash of the account), and in the process with no shared store.

## [PasswordReset]

Password reset by the resident (ADR 0051 decision 9, [getting-in.md](getting-in.md#password-reset)). **Off unless `channels` names one.** Read by the user server only, at start: a change needs a restart. A problem **stops the start** with a message that names the key and never what was typed.

| Key | Default | What it does |
| --- | --- | --- |
| `[PasswordReset] channels` | none (off) | The ways a resident may get a new password, as a TOML array of words (or one text with commas). The one channel there is is `operator_code`: an operator makes a code (`halcyon-admin user reset-code`) and gives it to the resident, who enters it with a new password. **Any other word stops the start**; the message names `[PasswordReset] channels` and quotes nothing. Empty is off: the account service has no `password-reset/redeem` route (a call gets the server's own `404`), and the admin API's `POST /v1/users/{id}/password-reset-code` answers `409 password_reset_off` and stores nothing (`DELETE` still works, so that a code left from a time it was on can be removed, and no code is redeemed while it is off). There is no email and no text message channel. |
| `[PasswordReset] code_hours` | `24` | How long a code lasts from the moment it is made, 1 to 168 hours. A value outside it stops the start. |
| `[PasswordReset] attempts_per_address_hour` | `10` | Wrong tries from one address (the address the grid pages send, the browser's) in an hour before every try from it is refused, even with a right code, until the hour ends. 1 to 1,000,000. |
| `[PasswordReset] attempts_per_account_hour` | `10` | Wrong tries at one account's name in an hour, from every address together, after which the user server writes one line in its log with the account's id (so that you see someone guessing). It refuses nothing: **a wrong code is refused anyway and the right code always works**, so a stranger cannot lock a resident out. An unknown name is counted the same way (so the counters tell a stranger nothing), and making or cancelling the account's code clears the count. 1 to 1,000,000. |

With `channels` set and `[GridPages] public_url` set, the user server also publishes `password` in `get_grid_info` (`<public_url>/password-reset`, [`[GridInfo]`](#gridinfo)), and the grid pages' `/password-reset` form works; the grid pages need no setting of their own for it beyond the account service's two (`[GridPages] account_service_url` and `account_service_token`). With `channels` empty the form says "Password reset is closed." and no key is published.

Both limits are checked **before the code is compared**, are counted with the login's other counters in the shared store's `throttle` namespace (`pwreset:addr:...` and `pwreset:acct:...`), and count wrong tries only: a right code counts against neither. The code itself is kept only as its SHA-256 in the table `password_reset_codes` (core upgrade 27), and the user server removes the ended ones hourly.

## [Health]

The health endpoints (ADR 0028).

| Key | Default | What it does |
| --- | --- | --- |
| `heartbeat_stall_seconds` | `120` | A region whose frame loop has not finished a frame for this long makes the liveness check fail. |

## [Metrics]

Metrics exported over OTLP (ADR 0038); the catalog, the resource attributes and how to point Prometheus or a Collector at Halcyon are in
[metrics.md](metrics.md). Export is off unless `otlp_endpoint` is set. The same four keys in every process. The simulator, the inventory
service, Aperture and the services on the service host read them from their configuration file and the environment; the user, grid and
messaging servers read **the environment only** (`HALCYON__METRICS__OTLP_ENDPOINT` and so on), as `[AdminApi]`. The SDK's own `OTEL_*`
variables are ignored.

| Key | Default | What it does |
| --- | --- | --- |
| `otlp_endpoint` | none | The receiver's base URL, for example `http://prometheus:9090/api/v1/otlp` or `http://collector:4318`. Empty: no export. |
| `otlp_protocol` | `http/protobuf` | `http/protobuf` or `grpc`. |
| `export_interval_seconds` | `15` | How often metrics are sent, 1 to 3600. |
| `otlp_headers` | none | `key=value,key=value`, for a receiver that wants a token. **A secret: the environment only** (`HALCYON__METRICS__OTLP_HEADERS`); a value in a settings file stops the process at start-up. Never logged. |

## [MapNotices]

Tells a map tile service what changed in a region ([map-change-notices.md](map-change-notices.md)). Read by the simulator. **Off unless `base_url` and a key are both set**; with only one of them the region logs one line that names the missing setting and sends nothing. The key is a secret: set it in the environment (`HALCYON__MAPNOTICES__KEY`) or in `key_file`; the command line sets no such key, and it is never logged.

| Key | Default | What it does |
| --- | --- | --- |
| `base_url` | none | The map service's address, `http` or `https`, with no user name, password, query or fragment, for example `https://maps.example.net`. A path prefix is kept. A certificate the system does not trust (a self-signed one included) is refused. |
| `key` | none | The key the service wants in the `Authorization` header, sent as it is (no `Bearer`): printable ASCII with no space, at most 512 characters. **A secret: the environment** (`HALCYON__MAPNOTICES__KEY`). Setting both `key` and `key_file` is a problem and turns the module off. |
| `key_file` | none | Instead of `key`: a file whose whole content is the key (a mounted secret), at most 4 KiB. Relative to the configuration directory. |
| `debounce_seconds` | `30` | The window in which a region collects changes into one notice, 1 to 3600. |
| `timeout_seconds` | `120` | How long one request may take, 5 to 600 (the service finishes the work before it answers). A request that runs out is unreachable and is tried again. |
| `stop_timeout_seconds` | `5` | How long a region's stop notice may take at shutdown or when the admin API takes the region offline, 1 to 60. The only wait of a shutdown. |
| `rules_refresh_seconds` | `600` | How often the service's rules are read again, 30 to 86400. They are also read when the region comes online. |

A value outside its range is brought into it. A `base_url` that is not an address, or a key that cannot be a header, turns the module off with one line at error that names the key and never quotes the value.

## [AdminApi]

The admin API (ADR 0019, 0031): one HTTP/JSON API under `/v1`, on a Kestrel listener of its own. Read by the simulator
from its configuration, and by the user and grid servers **from the environment only** (`HALCYON__ADMINAPI__ENABLED=true`
and so on), so that a `Halcyon.toml` shared with a simulator does not start a second listener on the same address. Every
process that enables it needs its own `listen` address. When it is enabled, a problem in this section stops start-up with
the reason in the log. Every process that serves it answers, without a credential, `GET /v1/health` (`{"status":"up"}`, or
503 and `down` while it shuts down or cannot reach its token store), `GET /v1/capabilities` (the route groups it serves) and `GET /v1/openapi.json` (the
OpenAPI document of its routes); every error is `{"error": "code", "message": "..."}`. The container health endpoints
(`/health/live` and the others, ADR 0028) stay on the process's main HTTP listener and are not part of this API.

| Key | Default | What it does |
| --- | --- | --- |
| `enabled` | `false` | Serve the API. |
| `listen` | `127.0.0.1:9701` | Where: `host:port`, an IPv6 address in brackets (`[::1]:9701`), or `*:9701` for every address, which a container needs (`HALCYON__ADMINAPI__LISTEN=*:9701`). Off loopback without TLS it logs a warning: passwords and tokens would cross the network in the clear unless a proxy in front terminates TLS. |
| `tls_certificate` | none | A PEM certificate file (with its chain). Set, the listener speaks only HTTPS. Relative to the configuration directory. |
| `tls_key` | none | Its private key, an unencrypted PEM file. Leave it out when the key is in the certificate's file. |
| `allowed_origins` | none | The web origins (`https://host[:port]`) whose pages may call the API from a browser (CORS); a list, or one string with commas. `*` is refused. None: no cross-origin calls. |
| `token_store` | `auto` | Where tokens are kept: `auto` (the default: the grid's shared store when [`[SharedStore]`](#sharedstore) names one, this process's memory when it does not, and the log says which), `memory` (force this process only, for development; tokens vanish on restart and no other process sees them) or `resp` (require the shared store: with no `[SharedStore]` the API does not start). Each server's default configuration works: the store needs no scripting and no modules. With the shared store, a server that cannot be reached at start-up stops start-up; one that goes away later makes every admin request fail (fail closed) until it is back, and does not affect viewers or regions. **A `[SharedStore]` set for the whole grid** (for example `HALCYON__SHAREDSTORE__CONNECTION` in every service's environment, as the inventory service needs it) **also moves the admin API's tokens and login throttle into the store for every process that hosts the API, and an unreachable store then stops each of them at start-up**; `token_store = "memory"` on a process opts it out. |
| `resp_connection`, `resp_connection_file` | removed | The connection is [`[SharedStore]`](#sharedstore) `connection` and `connection_file` (ADR 0034), the same for every service in the grid. A configuration that sets either **stops the API starting**, with a message naming the right key, so that nobody believes tokens are in Valkey while they are in memory. |
| `session_idle_minutes` | `60` | A login's token lapses after this long unused. |
| `session_absolute_hours` | `12` | A login's token lapses this long after it was issued, used or not. |
| `console_passthrough` | removed | The switch for the console routes, which are removed with the remote console (ADR 0019 Amendment 2, ADR 0037 decision 14): [there is no remote console](admin-api.md#there-is-no-remote-console), and every operator task has a typed route. A configuration that still sets it (from the file or `HALCYON__ADMINAPI__CONSOLE_PASSTHROUGH`) **starts, with one warning** naming it, until 11.0; there is no alias and no replacement setting. |
| `content_directory` | `admin-content` | The one folder the content routes (archives and terrain, [admin-api.md](admin-api.md#content-archives-and-terrain)) read and write, in a **region process**; a relative path is under the data directory (`HALCYON_DATA_DIR`), created at start-up. The administrator places files there and collects them by their own means; a request names a file in it and never a path. Environment `HALCYON__ADMINAPI__CONTENT_DIRECTORY`. One process's folder is not another's: mount a volume at it in a container. **The API does not start** (the log names the setting) when it is, or contains, the configuration or data directory, or when it holds a `*.ini` file or `blacklist.txt`: give it a folder of its own. |
| `content_max_archive_mb` | `2048` | The most an archive in the content folder may be, in MiB: the file's size and the bytes of all its entries together once decompressed (a gzip bomb); 1 to 1048576. A larger archive is `400` before a job starts (or a failed job, if it is the entries that add up). Environment `HALCYON__ADMINAPI__CONTENT_MAX_ARCHIVE_MB`. |
| `content_max_entry_mb` | `256` | The most one entry of an archive (one object, one asset, the terrain) may hold, in MiB; at most `content_max_archive_mb`. |
| `job_retention_minutes` | `60` | How long a finished job (a restart countdown, an archive load) is kept for `GET /v1/jobs`: 1 to 10080. At most 500 jobs are kept per process. Jobs are in the process's memory and end with it. |
| `rate_limit_read_per_minute` | `300` | Requests per administrator (a service token counts with its creator) per fixed minute for reads of the typed operations; `0` is no limit, the most is 100000. Past it `429` with `Retry-After`. Counted in the shared store with the RESP token store, per process with the memory one. A refused request counts nothing. |
| `rate_limit_write_per_minute` | `60` | The same for operations that change something (cancelling a job, regions, sessions, moderation). |
| `rate_limit_destructive_per_minute` | `6` | The same for destructive operations (a process shutdown or restart). |
| `rate_limit_announce_per_minute` | `10` | The same for alerts, which reach every agent. |
| `rate_limit_authenticate_per_minute` | `120` | The same for the password check of a website (`POST /v1/users/credentials:check`, scope `users:authenticate`): a budget of its own, so a website's sign-ins and its creator's other operations do not share one. `0` turns the password check off (`409 password_check_off`), because with no limit it would be an unlimited way to guess passwords; the most is 100000. A check counts whatever its result. |

## [SharedStore]

The grid's shared state store (ADR 0034): one Valkey or Garnet server (Valkey 9.1 and Garnet 2.2.12 are the supported ones; plain
commands only, so each in its default configuration) that the services of a grid share. The admin API's tokens, revocation markers and
login-throttle counters are in it, the inventory service keeps its capability registrations in it (`halcyon:invreg:<capability id>`), and
with `[WebSession] enabled` the user server keeps the sign-in tokens and the browser sessions in it (`halcyon:websignin:`, `halcyon:websigninused:`, `halcyon:websession:` and `halcyon:websessionof:`, each followed by 64 lowercase hex characters of a SHA-256 or an account id: [scaling.md](scaling.md); and the one key `halcyon:websessiongen:0`, the sessions' generation, which a user server starting with the switch off raises), and the user server keeps the registry of messaging servers in it (`halcyon:msgsrv:<id>` and its index `halcyon:msgsrvidx:0`, which hold each
messaging server's address and its two keys, so a login handled by any copy reaches every messaging server: [scaling.md](scaling.md)), and the list of the regions that hold something of a session whose viewer is late (`halcyon:held:<agent id>`, a hash of region handle to session and end, so a login handled by any copy reaches them all: [crossings.md](crossings.md#the-user-server-keeps-where-a-session-is-held-adr-0048-points-5-and-6); the user server's Valkey user must be allowed `HSET`, `HGETALL` and `HDEL` on it).
Every process reads the section through the layered configuration (the user and grid servers, which read no `Halcyon.toml`, from the
environment: `HALCYON__SHAREDSTORE__CONNECTION`). A process opens **one** connection and every consumer in it uses that.

| Key | Default | What it does |
| --- | --- | --- |
| `connection` | none | The server, as StackExchange.Redis writes it (`valkey:6379`, or `valkey:6379,password=...,ssl=true`). **One that carries a password is accepted only from the environment**, `HALCYON__SHAREDSTORE__CONNECTION`, or from `connection_file`: in a configuration file it stops start-up. Never logged; the log names the host and port only. |
| `connection_file` | none | Instead of `connection`: a file whose whole content is the connection, as one line (a mounted Kubernetes or Compose secret). Relative to the configuration directory. Setting both is a problem. |

**The rule: a grid that runs more than one copy of any service needs one Valkey or Garnet.** A single copy of everything needs none: with
neither key set, every consumer in the process keeps its state in the process, and the process logs one line saying so ("no shared
store: tokens and registrations are kept in this process; run one copy"). Nothing can see another copy, so nothing refuses to start
without the store; the documentation and the Compose files carry the rule. If `connection` or `connection_file` is set, every
consumer in the process uses the store, and no other setting selects it (`[AdminApi] token_store` can force `memory` for
development, or require the store).

At start-up the process connects, checks that the server answers every command the consumers use (a refusal, from an ACL or a command
filter, is a start-up error that names the command family and never a key), and reads the server's clock. A server that cannot be
reached stops start-up. One that goes away later makes the consumers answer as their own documentation says (the admin API refuses
every request that needs a token; the health endpoints stay as they are, ADR 0028).

The server holds state that must not silently go missing. So:

- **It must not evict keys.** Keep `maxmemory-policy noeviction` (Valkey's and Redis's default; managed services often change it), or
  set no `maxmemory`. A full server then refuses writes, which the consumers report as unavailable, instead of quietly dropping a user's
  **not-valid-before marker** (the record of a revoke-all, which has no expiry: lose it and the tokens it revoked are valid again) or a
  registration. At start-up the process reads the policy (`CONFIG GET`, on a short connection of its own) and logs a **warning** when it
  is an evicting one (`allkeys-*` or `volatile-*`); a server that refuses `CONFIG`, as managed ones often do, or does not say, as Garnet 2.2.12
  does not for `maxmemory-policy`, is not checked and gives no warning.
- **Keep what it writes across a restart.** A restart from a snapshot older than a revoke-all forgets the revocation. Use the
  append-only file (`appendonly yes`, `appendfsync everysec`) on Valkey and Redis, or `--aof` on Garnet; the process logs a note when
  the server says it keeps none.
- **Protect it.** Anyone who can write to it can write a principal document for an admin token of their own, and the inventory
  registrations hold a viewer's secure session id (a credential-grade value, never logged): give it a password or an ACL user (in
  `connection`, from the environment, or in `connection_file`), keep it on a private network, and use TLS (`ssl=true`) when it is not on
  the same host.
- Every time the tokens are judged by (issue, cap, last use, a revocation) is the **server's clock** (`TIME`), so the processes' own
  clocks do not matter to them; a process warns at start-up when its clock is more than a minute off the server's.

What each consumer loses if the store loses everything: **tokens** (every admin session ends and every service token is gone; a lost
not-valid-before marker can un-revoke the tokens issued before it, which is why eviction and a stale snapshot matter) and
**registrations** (they heal within one renewal, 60 seconds, as each region sends its live capabilities again) and the **registry of
messaging servers** (the list is empty until each messaging server registers again, within 60 seconds; meanwhile no presence notice is
sent, which is best effort; a user server copy keeps using the last list it read for at most the lease, 180 seconds, while the store is
away, and refuses a registration it cannot keep, so the messaging server tries again a minute later; login, session checks and the
health endpoints do not touch the store). The registry's values are **credentials**: the keys the user server and a messaging server
send each other. They are never logged, and the bridge's own Valkey user (limited to `halcyon:imrate:*` and `halcyon:probe:*`) cannot
read them; keep that user as it is.
How to run Valkey or Garnet and an operator's checklist: [admin-api.md](admin-api.md#setting-up-the-token-store).

## [Chat]

| Key | Default | What it does |
| --- | --- | --- |
| `enabled` | `true` | The chat module. |
| `say_distance` | `30` | Metres ordinary chat travels. |
| `shout_distance` | `100` | Metres a shout travels. |
| `whisper_distance` | `10` | Metres a whisper travels. |
| `relay_across_borders` | `true` | Chat crosses the border to the regions next to this one: a whisper, say or shout, from an avatar or an object, on any channel but the debug channel, is sent to each of the eight neighbours whose square is within the distance above of the speaker, and delivered there to the avatars in range (channel 0) and to the scripts' listens (every channel). `false` sends nothing, takes nothing (the endpoint `/chat/` is not there: a neighbour that asks is answered `404`), and the listens of a region do not hear a neighbouring region of the same process. See the note below. |

The three distances also decide what reaches a neighbouring region: a message goes to a neighbour only when the neighbour's square is within the distance of the speaker, measured in the plane, and **only ever to the eight regions around the speaker's**, never further, however large the distance. The receiving region applies **its own** distances to its own avatars and listens (a message carries no range). Sending to and taking from a neighbour **in another process** needs the grid key (`[Network] grid_send_key`, which every region has: the request carries it, and the endpoint is not there without one); the listens of the other regions of **the same process** hearing a line do not depend on it, only on this switch. Chat is relayed to a neighbour in **another process** over the grid-key channel ([security.md](security.md#chat-relayed-between-regions-handoff-brief-110)); to a neighbour in the **same** process it was always heard by the avatars, and its listens now hear it too. **Until a land holder can say otherwise per parcel (a later 10.x), a land holder cannot stop chat leaving a parcel at a region border**: it crosses wherever the speaker is within range, which is Second Life's default. [crossings.md](crossings.md#chat-across-a-border) has the rest.

## [Messaging]

Which region module handles each kind of message. Setting a name other than the default disables the stock module so another can take over.

| Key | Default | What it does |
| --- | --- | --- |
| `InstantMessageModule` | `InstantMessageModule` | The instant message module. |
| `MessageTransferModule` | `MessageTransferModule` | Carries instant messages between regions. |
| `InventoryTransferModule` | `InventoryTransferModule` | Inventory offers between users. |
| `LureModule` | `LureModule` | Teleport offers. |
| `PresenceModule` | `PresenceModule` | Presence reporting to the messaging server. |
| `OfflineMessageModule` | `None` (the sample sets `OfflineMessageModule`) | `None` disables offline messages. With the module on, **exactly one** of `OfflineMessageService` and `OfflineMessageURL` must be set. |
| `OfflineMessageService` | none (`http://127.0.0.1:8008` in the sample) | The base address of the built-in offline message service ([offline-messages/api.md](offline-messages/api.md)); the region calls JSON `store`, `claim` and `ack` under `/offline/v1/` with `Authorization: Bearer`. The packaged grid has it set (the sample), so a grid built from the sample and the Compose files has offline messages with no URL typed; a hand-written configuration with **neither** key stays off and the log says so once. Several copies: the address of the balancer. |
| `OfflineMessageToken` | none | The service's token, **a secret**: set it in the environment (`HALCYON__MESSAGING__OFFLINEMESSAGETOKEN`) or a `Halcyon.toml` of your own. `OfflineMessageService` without it: the module is off and one error names this key. Never logged, never in a URL. |
| `OfflineMessageTimeoutSeconds` | `5` | How long a call to the service may take. A `store` is not retried (it is not idempotent), so a store that is slower than this tells the sender "Message not saved" and the row may still have been written. |
| `OfflineMessageRootWaitSeconds` | `60` | How long a login waits for the avatar to become a root agent before it gives up asking for its messages. Nothing is claimed or fetched in the meantime so a login that never arrives loses nothing. |
| `OfflineMessageReadBudgetSeconds` | `8` | How long the claims of one `ReadOfflineMsgs` (the capability current viewers read their offline messages with, offered only with `OfflineMessageService`) may take **together**, 2 to 30. The viewer gives up on that request after 30 seconds ([offline-messages/viewer-capability.md](offline-messages/viewer-capability.md)), so a read that runs longer answers to nobody; no claim runs past the budget and none is started with less than a quarter of it left, and what is left waiting is delivered over UDP, the path a viewer without the capability uses, after the answer. A value outside 2 to 30 is brought into it. |
| `OfflineMessageURL` | none | **The website toolkit's page, its XML protocol kept** (a service of your own may speak it too). **Setting it together with `OfflineMessageService` is a conflict**: the module does not run and one error names both keys; to use the page, set `OfflineMessageService = ""` in your own `Halcyon.toml` (the sample sets it). The region POSTs each undeliverable message as XML (a `GridInstantMessage`) to `<url>/SaveMessage/`, asks for an agent's messages with a POST of the agent id to `<url>/RetrieveMessages/` at login, and expects a boolean in reply to a save. Nothing in this repository serves it; the website toolkit's offline page does. The message's `binaryBucket` is sent as base64 text, from 28 characters for a group invitation to a few hundred for a group notice with an attachment, so the service's column has to hold that: `offlines.binaryBucket` is `text` from `hc-database` core upgrade 2 (a `varchar(45)` refuses a group notice). A group notice stored this way carries only the notice id in its bucket; the notice is rebuilt from the `osgroupnotice` table when the message is replayed. **Warning:** the toolkit's page returns a stored message with a bare `&` unescaped, which makes the reply malformed XML; the region then drops the retrieval and the toolkit deletes every offline message of that agent. A group notice whose text has a `&` takes that path (its text is in the posted message), as does any ordinary IM with one ([compatibility.md](compatibility.md)). |
| `OfflineMessageURLCompat` | none | `"toolkit"` writes `&` as `&amp;` in the message the region posts to `OfflineMessageURL`: the page stores the text and returns it unescaped inside XML, so a bare `&` makes its reply not well-formed and the region drops (and the page has deleted) the agent's queue; with this, the text reads back as `&`. It costs a service that stores text correctly a visible `&amp;`. The legacy calls have a 15-second timeout, and the legacy fetch waits for the root agent first. |
| `MuteListModule` | `None` | `None` disables mute lists. |
| `MuteListDBType` | none | Database type for the mute list. |
| `MuteListConnString` | none | Connection string for the mute list. |
| `Debug` | `0` | Debug level of message transfer. |

## [Profile]

| Key | Default | What it does |
| --- | --- | --- |
| `ProfileConnString` | none | Connection string of the profile database that avatar currency and profile modules read. |

## [UserService]

| Key | Default | What it does |
| --- | --- | --- |
| `ConnectionString` | none | Connection string for the user service base class. |

## [SMTP]

Mail for `llEmail`.

| Key | Default | What it does |
| --- | --- | --- |
| `enabled` | `false` | Send and receive script email. While it is `false` the region does neither, whatever the other keys say. |
| `SMTP_SERVER_HOSTNAME` | none | The mail server. |
| `SMTP_SERVER_PORT` | `25` | Its port. |
| `SMTP_SERVER_LOGIN` | none | Its login. |
| `SMTP_SERVER_PASSWORD` | none | Its password. |
| `host_domain_header_from` | none | The domain used in the `From` header. |
| `inbound` | `true` | Accept inbound mail for objects. A grid that only sends sets it to `false`. |
| `inbound_storage_connection` | none | Connection string for the store of inbound mail. Needed while `enabled` and `inbound` are `true`. |

## [ClientStack.LindenUDP]

The viewer UDP connection. Throttle rates are bytes per second; the sample does not mention this section.

| Key | Default | What it does |
| --- | --- | --- |
| `async_packet_handling` | `true` | Handle incoming packets on a separate thread. |
| `client_socket_rcvbuf_size` | `0` | Receive buffer size of the UDP socket; 0 leaves the system default. |
| `scene_throttle_max_bps` | `0` | Cap on a region's total outgoing rate; 0 is no cap. |
| `PrimUpdatesPerCallback` | `20` | Prim updates sent per outgoing-packet round. |
| `TextureSendLimit` | `20` | Textures sent at once per client. |
| `DefaultRTO` | `0` | Initial retransmission timeout in ms; 0 uses the built-in value. |
| `MaxRTO` | `0` | Maximum retransmission timeout in ms; 0 uses the built-in value. |
| `resend_default` | `12500` | Drip rate for resent packets. |
| `land_default` | `12500` | Terrain packets. |
| `wind_default` | `2500` | Wind packets. |
| `cloud_default` | `2500` | Cloud packets. |
| `task_default` | `38750` | Task (object) packets. |
| `texture_default` | `38750` | Texture packets. |
| `asset_default` | `17500` | Asset packets. |
| `state_default` | `31000` | State packets. |
| `resend_limit` | `12500` | Maximum burst for resent packets. |
| `land_limit` | `1400` | Maximum burst for terrain packets. |
| `wind_limit` | `1400` | Wind. |
| `cloud_limit` | `1400` | Cloud. |
| `task_limit` | `1400` | Task. |
| `texture_limit` | `1400` | Texture. |
| `asset_limit` | `1400` | Asset. |
| `state_limit` | `1400` | State. |

## [LLClient]

| Key | Default | What it does |
| --- | --- | --- |
| `FullUpdatesPerPacket` | `56` | Full prim updates sent in one packet. |

## [PacketPool]

| Key | Default | What it does |
| --- | --- | --- |
| `RecyclePackets` | `true` | Reuse packet objects instead of allocating. |
| `RecycleDataBlocks` | `true` | Reuse packet data blocks. |

## [SceneView]

| Key | Default | What it does |
| --- | --- | --- |
| `UseCulling` | `true` | Cull what a viewer cannot see when deciding which updates to send. |

The objects a viewer is shown are sent in three bands, each nearest first: attachments and objects with a sitting avatar, then objects in front of the camera, then the rest. An object is in front of the camera when its bounding sphere (the centre of its bounding box and half the box's diagonal) holds the camera, or when the angle between the camera's at-axis and the direction to the box's centre, less the angle the sphere covers as seen from the camera, is at most 60 degrees. A viewer that has sent no camera direction yet has every object in front, so the order is distance alone. The order never withholds an object: what is sent is what the draw distance and the parcel rules select, and the viewer's queue keeps the order it was sent in. The 60 degrees is fixed and has no setting.

## [Cloud]

| Key | Default | What it does |
| --- | --- | --- |
| `enabled` | `false` | Generate classic particle clouds above the region. |
| `density` | `0.5` | Cloud cover, 0.0 to 1.0. |
| `cloud_update_rate` | `1000` | Update interval of the `llCloud` data. |

## [Sun]

Commented out in the sample under `#[Sun]`.

| Key | Default | What it does |
| --- | --- | --- |
| `mode` | `SL` | How the sun is computed. |
| `day_length` | `4` | Wall clock hours in a simulated day; 24 is real time. |
| `year_length` | `60` | Days in a year. |
| `day_night_offset` | `0.5` | Day to night ratio. (The sample's example, 0.45, differs from the default.) |
| `day_time_sun_hour_scale` | `0.5` | Scale applied to daytime sun hours. |
| `latitude` | `41.29` | Latitude used for the sun's path. |
| `longitude` | `-73.53` | Longitude. |
| `update_interval` | `100` | A sun update goes out every this many frames; lower is smoother and costs more network. |

## [Wind]

| Key | Default | What it does |
| --- | --- | --- |
| `enabled` | `true` | The wind module. |
| `wind_plugin` | `ZephyrWind` | Which wind model: `ZephyrWind`, `ConfigurableWind` or `SimpleRandomWind`. |
| `wind_update_rate` | `150` | How often wind updates, in frames (about 50 a second). |
| `strength`, `avg_strength`, `avg_direction`, `var_strength`, `var_direction`, `rate_change`, `rate_change_aloft`, `rate_change_flutter` | per model | Parameters of the chosen model; `strength` is read by `SimpleRandomWind` (`ZephyrWind` and `ConfigurableWind` read `avg_strength`), the others by `ConfigurableWind` and `ZephyrWind` (`rate_change_*` by `ZephyrWind` only). Defaults: `SimpleRandomWind` strength 1 (each component is -1 to 1 times it, so at most 1.42 m/s); `ConfigurableWind` **avg_strength 1.5, var_strength 0.4** (the same as `ZephyrWind`: it was 5 and 5, up to 11.7 m/s, before its field reached the objects), avg_direction 0, var_direction 30, rate_change 1; `ZephyrWind` **avg_strength 1.5, var_strength 0.4** (a wind of 1.0 to 2.0 m/s: it moves light and falling objects, see [upgrading](upgrading.md)), avg_direction 0, var_direction 30, rate_change_aloft 1, rate_change_flutter 64. |
| `avg_water_strength`, `var_water_strength` | `0.2`, `0.2` | `ZephyrWind` only: the speed of the sea's currents in m/s, a mean and a variation (the current is `avg + var x` an offset of at most about 1, so 0 to about 0.4 m/s by default). They were fixed at 1 and 2 (0 to 3 m/s); objects in the sea drift with them. The direction of the current has no setting: it runs a little north of east on average and swings through most directions. A value set here is kept. |

## [Trees]

| Key | Default | What it does |
| --- | --- | --- |
| `active_trees` | `false` | Let the tree module grow, seed and kill trees. |
| `tree_density` | `50` | Tree population density. |

## [Environment]

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | none | **Ignored**: the legacy Windlight module this switched does not exist, and the key is ignored, whatever its value: the environment (EEP) is always on and nothing switches it. A configuration that still sets it starts normally with one warning that names it. |

## [MediaOnAPrim]

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `true` | Media on a prim. |

## [Mesh]

| Key | Default | What it does |
| --- | --- | --- |
| `AllowMeshUpload` | `true` | Let users upload mesh (the capability flag). On when the key, or the whole `[Mesh]` section, is absent; `false` leaves out the `MeshUploadFlag` capability and announces `MeshUploadEnabled` as false. Takes effect at the region's start. |

## [RenderMaterials]

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `true` | Render materials (normal and specular maps). |
| `DebugEnabled` | `false` | Log material traffic. |

## [SimulatorFeatures]

What the simulator tells viewers it supports (the `SimulatorFeatures` capability). Besides the keys below, each region announces its own prim size limits (`MinPrimScale`, `MaxPrimScale`, `MaxPhysPrimScale`) and its currency symbol (`currency`), read from the region when a viewer asks: see [Prim limits](viewer-support.md#prim-limits-per-region) and [The currency symbol](#the-currency-symbol).

| Key | Default | What it does |
| --- | --- | --- |
| `MeshEnabled` | `true` | Mesh objects allowed. Mesh upload is announced only when `[Mesh] AllowMeshUpload` is also on, since that is what registers the upload capability. |
| `PhysicsMaterialsEnabled` | `true` | Physics materials allowed (read with the same default as `MeshEnabled`). |
| `RenderMaterialsCapability` | `1.0` | Version of the render materials capability. Announced only while `[RenderMaterials] Enabled` is not `false`. |
| `MaxMaterialsPerTransaction` | `50` | Materials per update. Announced with the key above. |
| `DynamicPathfindingEnabled` | `false` | Advertise dynamic pathfinding. |
| `ExportSupported` | `true` | Whether the grid supports **exporting objects** and so lets a creator allow others to export theirs (the viewer's Export checkbox). Sent as `OpenSimExtras.ExportSupported`, always with a value. **Set `false` to override it for the whole process** (every region of it; set it in each simulator's configuration, or `HALCYON__SIMULATORFEATURES__EXPORTSUPPORTED=false`): the Export checkbox disappears and a viewer lets a user export only what they own and created, as in Second Life. The permission bit itself is stored and kept either way, and the server cannot stop a viewer that ignores the key. What it does and does not change, for creators and for content protection: [Export permission and `ExportSupported`](viewer-support.md#export-permission-and-exportsupported). |
| `SearchServerURI` | none | The search server (`search-server-url` in the OpenSimExtras). |
| `DestinationGuideURI` | none | The page of the viewer's Destination Guide (`destination-guide-url`). |
| `MapImageServerURI` | none | The map image server. |
| `SitTargetCompatibilityMode` | `SecondLife` | Sit-target offset calculation: `SecondLife` (as Second Life Server 18.11.09) or `Legacy` (Halcyon's own calculation). |

## [AnimatedObjects]

Animated mesh ([animated-mesh.md](animated-mesh.md)): the limits the region announces in `SimulatorFeatures` (`AnimatedObjects`) and holds objects to. Absent, every key has its default.

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `true` | Animated mesh at all. `false` leaves `AnimatedObjects` out of `SimulatorFeatures`, refuses the mark and runs no object animation. |
| `MaxTriangles` | `100000` | The triangle budget of one animated object, announced as `AnimatedObjectMaxTris`. The region refuses one that is certainly over it by its stored vertex counts; the viewer counts exactly. |
| `MaxAgentAttachments` | `2` | How many animated objects an avatar may wear and run (0 to 38), announced as `MaxAgentAnimatedObjectAttachments`. A worn animated object attached after the limit was reached is worn but is refused its animations. |
| `MaxRunningObjects` | `100` | How many animated objects may have an animation running at once in the region. |
| `MaxAnimationsPerPrim` | `16` | How many animations may run on one prim (1 to 64). |
| `UpdateIntervalMs` | `250` | The shortest time between two `ObjectAnimation` messages for one prim (10 to 10000); changes inside it are merged. |
| `MaxMessagesPerViewerPerInterval` | `32` | The most `ObjectAnimation` messages one viewer is sent in one interval (1 to 1000). A linkset of many prims that all change waits its turn over the following intervals, in order, rather than being sent at once or dropped. |

## [PbrMaterials]

PBR (glTF) materials ([pbr-materials.md](pbr-materials.md#limits-and-where-they-are-set)): the limits a region holds `ModifyMaterialParams` requests and override messages to. Absent, every key has its default. There is no `Enabled` key: a grid does not switch PBR off (ADR 0042).

| Key | Default | What it does |
| --- | --- | --- |
| `MaxUpdatesPerRequest` | `255` | The most entries one `ModifyMaterialParams` request may carry (1 to 255, the viewer's own batch size). A request with more is refused whole with `400`; nothing in it is applied. |
| `UpdatesPerAgentPerMinute` | `2000` | The most entries one agent may send in a minute, counted per entry and every request at least one (1 to 1000000), then `429` for the whole request and nothing applied. |
| `UpdateIntervalMs` | `250` | The shortest time between two override messages for one prim (10 to 10000), read by the override messages; changes inside it are merged: a prim is told to a viewer at most once an interval. |
| `MaxMessagesPerViewerPerInterval` | `32` | The most override messages one viewer is sent in one interval (1 to 1000); the prims over it wait their turn, in order, in the next intervals. The first message a viewer gets for a prim it is sent for the first time is not counted. |

## [DisplayNames]

Display names ([display-names.md](display-names.md)): the rules a grid holds a resident's name change to. Absent, every key has its default. The names are stored in the core database (`[Startup] core_connection_string`, core upgrade 16).

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `true` | Display names at all. `false` offers neither `GetDisplayNames` nor `SetDisplayName`, which is how a viewer learns the grid has none: every name is the legacy name and the name-change dialog says it could not set one. |
| `ChangeIntervalDays` | `7` | Days a resident waits between two changes of display name (0 to 364; 0 is no wait). Second Life's is 7 (Recalled). A reset to the legacy name never waits. |
| `MaxLength` | `31` | The most characters in a display name (1 to 31: the viewer refuses a longer one before it asks). |
| `CacheSeconds` | `600` | How long a viewer may keep a name it was told (60 to 86400), sent as `Cache-Control: max-age`. A viewer in another region learns of a change when it expires, so this is the longest a name is out of date there. |
| `MaxIdsPerLookup` | `100` | The most distinct agent ids one `GetDisplayNames` request may ask about (1 to 200); more is refused whole with `400`. The viewer sends about 90 at most. |
| `LookupsPerMinute` | `120` | `GetDisplayNames` requests one agent may make in a minute (1 to 6000), then `429`. |
| `ChangeRequestsPerMinute` | `6` | `SetDisplayName` requests one agent may make in a minute (1 to 600), good or bad, then `429`. |

## [AgentProfile]

The `AgentProfile` and `UploadAgentProfileImage` capabilities ([profiles.md](profiles.md)). Absent, every key has its default. They read and write the core database (`[Startup] core_connection_string`); no schema change.

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `true` | The two capabilities at all. `false` offers neither: a viewer falls back to the UDP profile messages and the generic messages for picks and notes, which are always served. |
| `MaxImageBytes` | `524288` | The largest profile picture upload, in bytes (16 KiB to 4 MiB). The viewer sends at most 256 by 256 pixels, a few tens of kilobytes. A larger body is refused with `413` before it is read to the end. |
| `MaxImageDimension` | `512` | The longest side of a profile picture in pixels (64 to 2048), read from the codestream's header before anything is decoded. The viewer sends at most 256 (`LLProfileImagePicker::notify`, `MAX_DIM`). |
| `MaxConcurrentImageDecodes` | `2` | How many picture decodes may run at once in the whole process (1 to 16): decoding is CPU-bound and what is decoded is a stranger's upload. A decode that gets no slot within a second is answered `503` (the ticket is spent) and a decode that runs over three seconds is cancelled and refused. |
| `NotesMaxBytes` | `4096` | The most bytes (UTF-8) of a private note (64 to 65530). Halcyon's choice: the viewer's own note field takes 65530 (`max_length` in `panel_profile_notes.xml`), so a longer note is refused with `400`. |
| `MaxNotesPerAgent` | `1000` | The most notes one agent keeps (1 to 100000). A note for an avatar the agent has no note about yet is `409` past this; changing a note, or deleting one with an empty text, never is. A note about an id that is no account is `404`. |
| `ReadsPerMinute` | `120` | Profiles one agent may read in a minute (1 to 6000), then `429`. |
| `WritesPerMinute` | `30` | Profile changes one agent may make in a minute (1 to 600), then `429`. |
| `ImageUploadsPerHour` | `20` | Picture uploads (tickets for one) one agent may ask for in an hour (1 to 600), then `429`: every picture is an asset kept for ever. |

## [Friends]

Friendship offers and the `AcceptFriendship` and `DeclineFriendship` capabilities ([invitations.md](invitations.md)). Absent, every key has its default. The offers are kept in the core database (`[Startup] core_connection_string`, core upgrade 17).

| Key | Default | What it does |
| --- | --- | --- |
| `OfferTtlDays` | `30` | How long a friendship offer stays good (1 to 365 days). After that an accept or a decline finds no offer. Chosen, not measured. |
| `MaxOffersPerAgent` | `200` | The most offers one account may have waiting, and the most one recipient may hold (1 to 1000); the oldest goes when a new one arrives. |
| `RequestsPerMinute` | `60` | Calls one agent may make to `AcceptFriendship` and `DeclineFriendship` in a minute (1 to 600), then `429`. |
| `OffersPerMinute` | `10` | Friendship offers one agent may make in a minute (1 to 600); the next is neither recorded nor sent and the sender is told. Counted per region process, in memory. An offer to an id that is no account is not recorded either ([invitations.md](invitations.md)). |

## [AvatarFactory]

| Key | Default | What it does |
| --- | --- | --- |
| `EnableCachedBakedTextures` | `true` | Honour the viewer's cached baked texture requests. |
| `EnableCOFSync` | none | **Ignored**: there is no current-outfit sync (it followed the UDP `LinkInventoryItem` and `RemoveInventoryItem` messages, which are not supported), and the key is ignored. Viewers keep the current outfit folder through AISv3. |

## [BotSettings]

| Key | Default | What it does |
| --- | --- | --- |
| `MaximumNumberOfBots` | `40` | Most bots a region may have. |
| `MaxLandImpactAllowedByBotOutfitAttachments` | `5000` | Land impact a bot's attachments may total. It bounds the whole outfit, not one object: `botSetOutfit` refuses an avatar whose attachments together reach it, `botOutfitAdd` refuses an object that would take the outfit's total to it, and a bot is not made, or changed to an outfit, whose attachments together reach it. |
| `MaximumNumberOfBotOutfitAttachments` | `38` | Most attachments a saved outfit may hold, and a bot may wear (38 is what an avatar can wear). `botOutfitAdd` refuses a new attachment at the limit (replacing one of the same name adds none), and a bot is not made, or changed to an outfit, that holds more. |
| `MaximumNumberOfBotOutfits` | `40` | Most saved bot outfits one owner may have. Saving an outfit under a new name (`botSetOutfit`, `botOutfitSaveAs`) is refused at the limit and says so on the debug channel; saving over an outfit that exists, and `botOutfitAdd` to one, are not limited. A grid that already has owners over the limit keeps their outfits and lets them overwrite them, but not add more. The limit is held by the store, in the write: it counts the owner's outfits and writes under one lock of the owner's in the database, so scripts that start together, in one region or in several, cannot overshoot it (a name that differs only in case or accents is the same outfit). A region sends the setting to the user server with each save; a region of an older version sends none, and its saves are not limited by the user server. When the outfits cannot be listed the early check refuses. |

## [Thoosa]

| Key | Default | What it does |
| --- | --- | --- |
| `enable_serialization_engine` | `true` | The Thoosa object serialization module. |

## [Economy]

The in-world economy (`AvatarCurrency`). Prices are in the grid's currency units.

**With no `[Economy]` section the grid has no economy, and the simulator starts.** Every key below takes its default (an empty section gives the same result), nothing is charged (`PriceUpload` is `0` and a `PriceGroupCreate` of `-1` is free), there is no economy database so every balance reads `0` and no transaction is recorded, and the log says once at Info `[CURRENCY] No economy is configured`. The prices the viewer shows beside the tools are the defaults in the table, not charges. Without `EconomyConnString` (and with no `[Profile] ProfileConnString` to fall back on) the module keeps no balances in the same way.

| Key | Default | What it does |
| --- | --- | --- |
| `EconomyConnString` | none | MySQL connection string of the economy tables (`economy_transaction`, `economy_totals`). |
| `CurrencySymbol` | `hal$` | The symbol shown beside amounts in the region's messages and announced to viewers as `OpenSimExtras.currency` (the viewer then shows it in place of its own `OS$` for every price in world). **The user server's `currency_symbol` must say the same**: [The currency symbol](#the-currency-symbol). Environment: `HALCYON__ECONOMY__CURRENCYSYMBOL`. |
| `CurrencyAccount` | `efbfe4e6-95c2-4af3-9d27-25a35c2fd575` | The account that receives fees (uploads, a classified, the creation of a group) and pays refunds: **its avatar UUID (preferred) or its name**. **It must be an account that exists** (a row of `users`): a fee is a transfer to it, and a transfer to or from an id that is no account is refused. **A value that parses as a UUID is the id, always**: it is never looked up by name, even if an account has that text for its name. Anything else is the account's **name as the grid shows it** (`First Last`, `first.last`, or `First` alone for a single-name account; any Unicode name an account can have, composed or decomposed: it is matched by the name columns' collation as a login is, so it ignores case and accents, and a spelling that differs from the stored name only in those finds the account), and **it is resolved once, when the region process starts, to the account's id** (never per payment; an account made after the start is found at the next start). **If no account has that name, or more than one does** (with the stock schema that cannot happen: `users` has a unique key on the first and last name under the same collation, so the database refuses a second account whose name differs only in case or accents; a database that lost the key could show it, and the module refuses then too), the module logs one Error that names `[Economy] CurrencyAccount` and the value, **cannot charge**, and refuses every priced upload, group creation and classified exactly as it does when the fee account does not exist (never delivered free); it never falls back to the default id. To read the account again after fixing it, restart the region process (a lookup that failed because the database was unreachable is tried again when the next region of the process loads). **To re-use an account your economy already has** (a grid whose money is run some other way, for example by a website that pays into and out of `economy_transaction` itself, with a bank or system account in `users`): set this key to that account's UUID, or to its name, and set nothing else; Halcyon then charges fees to it and refunds from it, and the rows it writes are the same two per transfer that website already reads. **Nobody creates the default id** (`halcyon-admin grid init` makes the first administrator and writes no `[Economy]` settings but the currency symbol), so a grid that sets a price above 0 (`PriceUpload`, `PriceGroupCreate`, a classified's price) and leaves this key alone refuses every priced upload, group creation and classified (the viewer is told the charge could not be made). Make an account for it, or name the one you have, and put its id or name here. |
| `MinDebugMoney` | `Int32.MinValue` | **For test grids only: it lets an account overdraw.** An account's balance is read as at least this number, at every payment: **a floor above 0 is not spent**, because the balance is read as the floor again after each payment, so every account can pay without limit, as often as it likes (it makes money out of nothing); a floor of 0 or below lets nobody pay what the account does not hold. A grid with real balances never sets it. |
| `PriceUpload` | `0` | Fee to upload textures, animations and so on. |
| `PriceGroupCreate` | `-1` | Fee to create a group. Zero and below (the default, `-1`, included) mean free; only a value above 0 charges, and with no money anywhere in the grid yet nobody can then create a group. |
| `PriceEnergyUnit` | `100` | Price of an energy unit. |
| `PriceObjectClaim` | `10` | Fee to claim an object. |
| `PricePublicObjectDecay` | `4` | Fee when a public object decays. |
| `PricePublicObjectDelete` | `4` | Fee when a public object is deleted. |
| `PriceParcelClaim` | `1` | Fee to claim a parcel. |
| `PriceParcelClaimFactor` | `1` | Multiplier on the parcel claim price. |
| `PriceRentLight` | `5` | Fee to rent a light. |
| `TeleportMinPrice` | `2` | Cheapest teleport. |
| `TeleportPriceExponent` | `2` | Exponent of the distance-based teleport price. |
| `EnergyEfficiency` | `1` | Efficiency factor of the energy cost. |
| `PriceObjectRent` | `1` | Rent of an object. |
| `PriceObjectScaleFactor` | `10` | Scale factor of object rent. |
| `PriceParcelRent` | `1` | Rent of a parcel. |

### The currency symbol

A grid has one currency symbol, **`hal$` unless the operator sets another**, and two processes say it, each with its own setting because they cannot see each other's (there is no network call for it):

| Where | Setting | What it shows |
| --- | --- | --- |
| The user server | `currency_symbol` in `UserServer_Config.xml` (default `hal$`) | The login response's `currency`: the viewer's login screen and balance before it enters a region |
| Every region | `[Economy] CurrencySymbol` (default `hal$`) | The region's messages ("You paid hal$10."), the classified-advertisement alerts, and `OpenSimExtras.currency` in `SimulatorFeatures`, which the viewer shows in place of its own `OS$` once it is in a region |

**A grid that sets its own symbol sets both to the same text**, or the login screen and the world disagree. `halcyon-admin grid init --currency-symbol <text>` (default `hal$`, one to 20 characters, not starting with `$`) writes the one answer to both files, and the Compose test grid's files carry `hal$` in both. An empty `currency_symbol` sends the viewer no symbol, so it shows `OS$`. A value in an `*_Config.xml` file that starts with `$` is read as the name of an environment variable, so a symbol cannot start with one there. Scripts that print a symbol themselves are not affected.

## [Groups]

Groups, by the FlexiGroups module. **No setting is needed**: with no `[Groups]` section groups are on, and their data is in the core database (`[Startup] core_connection_string`), the same database the region already needs. A group database that cannot be opened when the region starts stops the region, with one line that names the setting and the cause (and never the connection string): `Groups are enabled but the group database cannot be opened`. Set `Enabled = false` to run without groups. After start-up, a database that goes away is logged at Error once a minute, and creating a group, inviting, accepting an invitation, joining and sending a notice tell the resident "Groups are temporarily unavailable. Please try again later."; a read (the group list, a profile, the notices) simply shows nothing until the database is back.

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `true` | `false` turns groups off. |
| `Module` | `FlexiGroups` | `FlexiGroups` is the only groups module. Any other value (the stub module's `Default` included, which does not exist) logs an error and turns groups off. |
| `Provider` | `Native` | Where group data lives: `Native` (MySQL) or `XmlRpc`. Any other value stops the region. |
| `XmlRpcServiceURL` | none | The XML-RPC groups service (provider `XmlRpc`). |
| `XmlRpcDisableKeepAlive` | `false` | Do not reuse connections to that service. |
| `XmlRpcServiceReadKey` | none | Key for read requests. |
| `XmlRpcServiceWriteKey` | none | Key for write requests. |
| `NativeProviderDBType` | `MySQL` | Database type for provider `Native`; `MySQL` is the only one, any other value stops the region. |
| `NativeProviderConnString` | the core database | Its connection string. Unset or empty means `[Startup] core_connection_string`. |
| `InviteTtlDays` | `90` | How long an invitation to join a group is good for, from the time it was sent (the same 90 days as the offline queue's system messages). An invitation older than this cannot be accepted ("This invitation has expired."), cannot be used to join, and is deleted: by the answer, and by a purge every region runs once at start-up and then daily (the same statement from any number of regions is safe). `0` keeps invitations for ever; a value that is negative, above 3650 (ten years) or unreadable means 90. |
| `NoticeTtlDays` | `14` | How long a group notice is kept and shown, from when it was sent: 14 days is what the viewer's own notices dialog tells residents. `0` keeps notices for ever (a grid that kept them before 10.0 sets `0` or a larger value to keep them: see [upgrading.md](upgrading.md)). Above `0`, the notice list and a notice's detail ignore older notices and the same daily purge deletes them (the item a deleted notice carried stays in the group's inventory). A value that is negative or unreadable means the default, `14`; a value above 3650 (ten years) means 3650. A group also keeps at most 200 notices in all (the oldest goes when the 201st is added). The purge runs at start-up and then daily and deletes 500 rows at a time; the start-up log says which life is in force and whether it is the default, and the purge logs how many rows it removed. Notice ages are the database's clock. |
| `XmlRpcDebugEnabled` | `true` with a `[Groups]` section, `false` without (the sample sets `false`) | Log group traffic on the console (chatty). |
| `XmlRpcNoticesEnabled` | `true` | Group notices. |
| `XmlRpcMessagingEnabled` | `true` | Group chat. |

## [NamePolicy]

The look-alike policy of names that are unique ([unicode.md](unicode.md#look-alike-names)): accounts, groups, regions and estates are each unique **by confusable skeleton** within their own set, and a reserved name pattern (the operator's list: `halcyon-admin names reserved-list`) stops whole families of names. Read by the user server and the simulator from `Halcyon.toml`, and by the grid server from the environment (`HALCYON__NAMEPOLICY__CONFUSABLES`). Absent, the default applies.

| Key | Default | What it does |
| --- | --- | --- |
| `Confusables` | `refuse` | `off`: no check and nothing recorded (and no read of the name tables). `warn`: a name that looks like another of its set or matches a reserved pattern is **allowed**, one line says which set and which id, and the skeleton is recorded where it can be. `refuse`: such a name is refused (accounts and regions: `409 name_unavailable`; a group: "That group name cannot be used."), with one neutral message that names neither the rule, the pattern nor the other name. Anything else is read as `refuse` with one warning. A region definition read at start-up, a region registering with the grid server and an estate made when its region first starts only ever warn. Needs core upgrade 20 (the tables): without it, account and group creation fail until it is run or this is `off`. The grid's own name (`[GridInfo] gridname`) is always one of the reserved patterns. |

**`[GridInfo] gridname` is reserved as the pattern `*gridname*`** (read from this section by the same processes), so a short grid name refuses every name that contains it: a grid called "Ark" refuses Clark and Parker. Each process logs one Warn line at start-up when the grid name is shorter than 5 characters (and `Confusables` is not `off`); [unicode.md](unicode.md#the-reserved-name-patterns) says more.

## [GridInfo]

Published to viewers by the `get_grid_info` request. Every key in the section is sent, so any extra key you add (`login`, `welcome`, `economy`, `about`, `register`, `help`, `password`, ...) becomes part of the grid info.

**Case of the keys.** A viewer reads the keys in lower case (`login`, `gridname`, ...). The configuration ignores case when it looks a key up, but an environment variable's name is upper case, so `HALCYON__GRIDINFO__LOGIN` would make a key spelled `LOGIN`. The rule: **a key written entirely in upper case is published in lower case** (so `HALCYON__GRIDINFO__LOGIN` reaches a viewer as `login`, and every variable you set for a key in this table works); a key with any lower-case letter is published exactly as written. An environment value replaces the file's for the same key, whatever the case of either.

| Key | Default | What it does |
| --- | --- | --- |
| `gridname` | `Halcyon` | The grid's long name. It is also reserved as the name pattern `*gridname*` ([NamePolicy](#namepolicy)): a name shorter than 5 characters logs a warning at start-up, because it refuses every name that contains it. |
| `gridnick` | `Halcyon` | Its short name. |
| `gridmanagement` | `Halcyon` | The grid management name. |
| `platform` | `1` when the software is Halcyon, otherwise none | The platform identifier. |
| `login` | none | The login (user server) URI. Also sent in the SimulatorFeatures OpenSimExtras as `GridURL`, with `gridname` as `GridName` and `gridnick` as `GridNick`. |
| `economy` | none | The economy helper URI. Also sent in the OpenSimExtras as `currency-base-uri`. |
| `welcome`, `about`, `help`, `tos`, `gridstatus` | from `[GridPages] public_url` when that is set, else none | The address of the splash (the viewer's login-screen page), about, help, terms-of-service and grid-status pages. **Each one you do not set here is filled in from `[GridPages] public_url`** (`<public_url>/splash`, `/about`, `/help`, `/terms`, `/status`); **a key you set always wins**, even with an empty value, which is how a grid that keeps its pages on its own web site (the website toolkit's) says so. The user server logs one line for each key it kept. See [grid-pages.md](grid-pages.md). |
| `register` | from `[GridPages] public_url` while a sign-up mode is in force, else none | The viewer's "create account" link. While `[SignUp] modes` (or the admin API's row) is not empty and `public_url` is set it is `<public_url>/signup`, followed through every change of the modes with no restart ([getting-in.md](getting-in.md#what-is-here)). **A key you set always wins**, even with an empty value. |
| `password` | from `[GridPages] public_url` while `[PasswordReset] channels` is not empty, else none | The viewer's "forgot password" link: `<public_url>/password-reset`, the grid pages' form where a resident enters the code an operator gave them ([getting-in.md](getting-in.md#password-reset), ADR 0051 decision 9.5, row 324). Decided at start, since the channels are configuration only. **A key you set always wins**, even with an empty value, in any letter case; the user server logs one line for it. |
| `account` | none | The address of the account page. With `[WebSession] enabled`, `[WebSession] sign_in_page` and `[GridPages] public_url` all set the user server publishes `<public_url>/account` for it when you set nothing; a key you set always wins, even an empty one. No viewer reads it today. |
| `slurl_base` | (empty) | Base URL of the map and teleport link provider; the region name and X, Y, Z are appended. Unset, the link in an inventory offer is the location alone, with no host (HalcyonGrid/halcyon#139). |

## [GridPages]

The grid pages process (`Halcyon.GridPages`, ADR 0033) serves the splash, terms of service, about, help and
destination pages and the grid status to viewers and browsers with no token: [grid-pages.md](grid-pages.md). Two places read this section.

**`public_url`, in the user server's and each simulator's `Halcyon.toml`** (or `HALCYON__GRIDPAGES__PUBLIC_URL`, which the user server reads too): the address viewers
reach the process at, or the balancer in front of it (ADR 0032), as `http` or `https` with no query, no fragment and no credentials and at most 255 characters
(a path prefix is allowed; a trailing slash is dropped). A bad one publishes nothing and is one warning that names the key and never repeats the value. With it set:

- the user server's `get_grid_info` carries `welcome`, `about`, `help`, `tos` and `gridstatus` for each of those keys `[GridInfo]` does not set (the table above), `register` while sign-up is on, `password` while `[PasswordReset] channels` is not empty and `account` while `[WebSession] sign_in_page` is on (the same rule), and
- each simulator's `SimulatorFeatures` carries `destination-guide-url` = `<public_url>/destinations` unless `[SimulatorFeatures] DestinationGuideURI` is set.

Unset, nothing is published, and a grid that set none of the five `[GridInfo]` keys gets one warning at start-up that names `[GridPages] public_url`.
The REST `get_grid_info` reply escapes `&`, `<` and `>` in its values.

**The process's own `gridpages.toml`** ([`bin/gridpages.sample.toml`](../bin/gridpages.sample.toml); `-config=PATH`, default `Util.configDir()`; then `HALCYON__GRIDPAGES__KEY`
variables, then the command line; the layers and the common keys are the service host's, [service-host.md](service-host.md)). There is no `enabled` key: a grid turns the pages
off by not starting the process. A number is read strictly and has a range.

| Key | Default | What it does |
| --- | --- | --- |
| `listen_address`, `port`, `token`, `token_file`, `allow_test_token`, `behind_tls_proxy`, `token_previous`, `shutdown_drain_seconds`, and the limits | as the [offline message service](#the-offline-message-service), except `port` is **`8009`** | The host's keys. The token is required by the host and checked only on `GET /gridpages/v1/service`; every page is public. The port is the one a proxy publishes. |
| `public_url` | none | The address viewers reach the process at (the text the user server and simulators publish). Checked here as above; the pages' own links are relative, so they work wherever a proxy serves the process. |
| `grid_name` | `[GridInfo] gridname` if the file has one, else "this grid" | What the built-in pages call the grid. |
| `contact` | none | Shown on the about and help pages when set. |
| `login_url` | none | The login address, shown on the about and help pages when set. Same checks as `public_url`. |
| `account_service_url` | none | Where the user server's account service is: its own address on the private network (`http://userserver:8002`, or `http://127.0.0.1:8002` where the two share a host or a network namespace, as on the Compose grids; **never the public address**), an `http` or `https` address with no credentials, query or fragment (a trailing slash is dropped). A bad one stops the start with a message that names the key and does not repeat the value. Unset, the sign-up page says sign-up is closed and no call is made. |
| `account_service_token`, `account_service_token_file` | none | The account service's secret (the user server's `[AccountService] token`), from the environment or the file the other key names, **never from `gridpages.toml`**, as the pages' own token. Also the key the sign-up form tokens are derived from, so every copy of the pages must have the same one. Unset, the sign-up page says sign-up is closed. |
| `trusted_proxies` | none | The proxies whose `X-Forwarded-For` is believed about who a visitor is, as an array or a comma list of addresses and CIDR ranges (as the user server's `[UserServer] trusted_proxies`). The address is what the account service counts its limits under: set it to the user server's list when a proxy is in front of the pages, or every visitor counts as the proxy. A bad entry stops the start and the message does not repeat it. |
| `content_dir` | the `pages` folder of the configuration directory | Where `splash.html`, `terms.html`, `about.html`, `help.html`, `destinations.json` and `status-message.txt` are read from. Read-only is fine; a relative path is relative to the configuration directory. A page with no file is the built-in default. |
| `cache_seconds` | `10` | How long one copy keeps a page it has read (0 to 3600; 0 reads every time): an edit is seen by every copy within this time. |
| `status_services` | none | The services the status polls: `name=address` pairs, the address the service's `/health/ready`, as a TOML array of strings or one text with commas (an address cannot hold a comma). A name is letters, digits, dot, dash or underscore, once each; an address has no credentials. A bad entry is skipped with one warning that names the key and the entry's number and never the entry. |
| `status_cache_seconds` | `10` | How long one copy keeps the status it worked out (1 to 3600). Each listed service gets one GET per copy per this time, with a 2 second timeout. |
| `show_counts` | `true` | Show how many regions are registered and how many agents are marked online. Needs `core_connection_string`. |
| `core_connection_string`, `core_connection_string_file` | none | The MySQL connection string of the core database, optional: the process reads `regions` and `agents` with it (two counts and the registered regions' names), read-only, and a grid that sets none has neither. No `CharSet=`. **A secret**: from `HALCYON__GRIDPAGES__CORE_CONNECTION_STRING` or the file the `_file` key names, never from `gridpages.toml`. Give it an account that can only read. |

## [Concierge]

The concierge region module: greets avatars and reports visitors.

| Key | Default | What it does |
| --- | --- | --- |
| `enabled` | `false` | Turn it on. |
| `whoami` | `conferencier` | The name the concierge speaks as. |
| `concierge_channel` | `42` | The channel it listens on. |
| `welcomes` | none | A directory of welcome texts. |
| `announce_entering` | `{0} enters {1} (now {2} visitors in this region)` | What is said when someone arrives. |
| `announce_leaving` | `{0} leaves {1} (back to {2} visitors in this region)` | When they leave. |
| `regions` | none | The regions it serves. |
| `password` | none | The XML-RPC password for its commands. |
| `broker` | none | A URL that is told the visitor lists. |
| `broker_timeout` | `300` | Seconds between updates to the broker. |

## [VivoxVoice]

Vivox voice (needs an account with Vivox).

| Key | Default | What it does |
| --- | --- | --- |
| `enabled` | `false` | Turn on voice. |
| `vivox_server` | none | Vivox's server. |
| `vivox_sip_uri` | none | The SIP URI. |
| `vivox_admin_user` | none | The admin user. |
| `vivox_admin_password` | none | Its password. |
| `vivox_channel_distance_model` | `2` | Attenuation: 0 none, 1 inverse, 2 linear, 3 exponent. |
| `vivox_channel_roll_off` | `2.0` | Volume roll-off, 1.0 to 4.0. |
| `vivox_channel_max_range` | `80` | Distance at which a channel is silent, 0 to 160. |
| `vivox_channel_mode` | `open` | `open`, `lecture`, `presentation` or `auditorium`. |
| `vivox_channel_type` | `positional` | Spatial (`positional`) or not (`channel`). |
| `vivox_channel_clamping_distance` | `10` | Distance before attenuation applies, 0 to 160. |
| `forced_channel_name` | none | A channel every region of this instance uses. |
| `dump_xml` | `false` | Log Vivox's XML. |

## [FreeSwitchVoice]

| Key | Default | What it does |
| --- | --- | --- |
| `enabled` | `false` | FreeSWITCH voice. |
| `account_service` | none | The account service URL. |

## [AvatarRemoteCommands]

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `false` | Serve `/avatarremotecommand` on the region HTTP port for avatar commands. |

## [ChatFilterModule]

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `false` | Filter chat. |

## [ChatLogModule]

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `false` | Log chat. |
| `Backend` | none | `FileBackend` is the only one. |
| `File` | `Chat.log` | The file `FileBackend` writes. |

## [GuestModule]

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `false` | Guest logins. |
| `GuestRegionName` | none | The region guests are limited to. |
| `ViewerString` | none | Only viewers whose version contains this are admitted as guests. |

## [HttpRequest]

Where `llHTTPRequest` may not go.

| Key | Default | What it does |
| --- | --- | --- |
| `HostBlacklist` | none | Host names, separated by commas. |
| `PortBlacklist` | none | Ports, separated by commas. |
| `HostnameAndPortBlacklist` | none | `host:port` pairs, separated by commas. |

## [Phlox]

The script engine (ADR 0039). The section's old name is not read (the simulator warns once about it; the list is in [configuration-migration.md](configuration-migration.md#upgrading-to-the-halcyon-names)).

| Key | Default | What it does |
| --- | --- | --- |
| `Enabled` | `true` | Run scripts. |
| `ScriptDelayFactor` | `1.0` | Multiplier on the delays scripts incur (`llSleep`-style function delays). |
| `MinTimerInterval` | `0.01` | The shortest interval `llSetTimerEvent` honours, in seconds. |
| `AutomaticLinkPermission` | `false` | Grant link permission automatically. |
| `NotecardLineReadCharsMax` | `255` | Characters `llGetNotecardLine` returns. |
| `AllowGodFunctions` | `false` | Allow the god-mode functions `llSetObjectPermMask`, `llSetInventoryPermMask` and `llGodLikeRezObject`. **Leave it off unless you mean it.** They change permissions without the owner's say-so and rez any object asset by its id; a script may call them only when this is `true` and the prim's owner is a god: `[Startup] allow_grid_gods` is on and the owner's account has a god level of 200 or more. That is checked on every call, for whoever owns the prim at that moment (a prim given or sold to a non-god stops working at once; a prim deeded to a group never works), and it does not depend on `serverside_object_permissions`: with the permissions module bypassing every check, an owner without a god level is still refused. The simulator **does not start** with this `true` and `serverside_object_permissions` off, because the functions assume a grid that enforces permissions. A god level taken away stops the functions at the next call: a region that holds a god's profile reads it again from the user server first, so the delay is the user server's own `[UserServer] profile_cache_seconds` (0 by default, at most 60), not the region's five minutes. A level granted shows up when the region's cached profile expires, at most five minutes later. The prim's owner is the god, so a god should not run another person's script in a prim they own. `llGodLikeRezObject` rezzes the asset's object with the name and description it has (as Second Life does), owned by the prim's owner; an asset that holds several objects is refused with a message on the debug channel. With it off, or when the owner is not a god, the functions do nothing and say nothing. |

## [Jolt]

The physics engine (ADR physics/0002). The PhysX engine's old section is not read (ADR 0039); the simulator warns once if a file still has it.

| Key | Default | What it does |
| --- | --- | --- |
| `use_ccd` | `true` | Continuous collision detection. |
| `gravity` | `-9.8` | Gravity, m/s². |
| `throw_on_sdk_error` | `false` | Throw rather than log engine errors. |
| `instrument_meshing` | `false` | Time the mesher. |
| `max_bodies` | the engine's limit | Most bodies. |
| `max_body_pairs` | the engine's limit | Most body pairs. |
| `max_contact_constraints` | the engine's limit | Most contact constraints. |
| `penetration_slop` | the engine's value | Allowed penetration before correction. |
| `use_visual_debugger` | `false` | Start Jolt's visual debugger. |

## Settings that are read and ignored

Ignored settings do no harm and are not an error, except where noted.

| Setting | What happens |
| --- | --- |
| `[Startup] physics`, `meshing` | One warning at start-up; Jolt and Meshmerizer are the only choices (ADR physics/0003). |
| `[Startup] AllowScriptCrossing` | One warning at start-up, whatever the value. Scripts always cross with their object. |
| `[Startup] use_aperture_server` | One warning at start-up, whatever the value. Aperture is always used now (ADR 0027, amendment of 2026-11-16); `false` no longer makes the simulator serve textures and meshes itself. Delete the line, and set `aperture_server_caps_token`. The key is ignored with this warning until 11.0 (through all of 10.x). |
| `[Startup] asset_database`, `AssetCache`, `clientstack_plugin`; `[StandAlone] inventory_plugin`, `userDatabase_plugin`, `asset_plugin`; `[Inventory] inventory_plugin` | One warning each at start-up; they used to name DLLs or caches and select nothing now. |
| `[Startup] console = "rest"`; `[Network] console_port`, `ConsoleAllowedOrigin`; `[JWT] enabled` | One warning each when the simulator or the user server starts. They configured the remote console and the user server's JWT issuing, which are removed with the XML-RPC remote admin (ADR 0019, breaking, no compatibility shim); the [admin API](admin-api.md) replaces them: `POST /v1/auth/login` or a service token, and the typed routes for the operator's tasks ([there is no remote console](admin-api.md#there-is-no-remote-console)). `"rest"` gets the local console. The keys are not read at all in the release after this one. |
| `ssl_public_certificate`, `ssl_private_certificate` in `UserServer_Config.xml`, `GridServer_Config.xml` and `MessagingServer_Config.xml` | One warning each when a grid server reads its file, naming the file. They were the JWT signing and verifying certificates. Delete them. |
| `[Startup] Stats_URI` | Ignored with one warning until 11.0 (ADR 0038). It named a path at which the simulator served its statistics as JSON; there is no such JSON, no path made from the simulator's secret and no console `show stats`. Statistics are exported as metrics over OTLP (`[Metrics] otlp_endpoint`, [metrics.md](metrics.md)). |
| `[Statistics.Binary]` (the whole section: `enabled`, `collect_packet_headers`, `packet_headers_period_seconds`, `region_stats_period_seconds`, `stats_dir`) | Ignored with one warning for the section, however many keys it holds (no compatibility alias). It wrote each packet's time, circuit code, type and size to binary files that nothing read; there is no writer and no console `debug packet`. Delete the section; the rest of `[Statistics]` is read as usual. |
| `[Network] SSLCertFile` | Ignored with one warning until 11.0. It verified the remote console's and remote admin's JWTs, which are removed (ADR 0019). |
| `[Network] http_listener_ssl`, `http_listener_sslport`, `http_listener_cn`, `http_listener_ssl_cert`, `http_listener_ssl_passwd`, `https_ssl_protocol` | Ignored with one warning each (ADR 0030, breaking, no compatibility shim; no value is quoted: one is a password). They configured a second, HTTPS listener in the region, which cannot work on Linux (the handshake fails and nothing is logged: the managed `HttpListener` there cannot be given a certificate), and which on Windows needed a certificate bound with `netsh http add sslcert`. **The simulator does no TLS itself.** Put a TLS-terminating proxy in front of the region's `http_listener_port` and set `[Network] public_url` to the address viewers reach it at (`https://...`); Caddy does this, with certificates from an ACME authority, in the Compose grid. `--convert-config` leaves these six lines out of its output, commented, with a note. The keys are not read at all from 11.0. |
| `[Economy] ObjectCapacity` | One warning at start-up, whatever the value, and no error. It limited nothing and the economy data message reported it as a constant. The economy data message and the region statistics message tell the viewer the region's own prim count limit (the region file's `prim_limit`, 45000 by default), so a 15000 region reports 15000. Delete the line. |
| `[AdminApi] console_passthrough` | One warning when the simulator, the user server or the grid server starts, whatever the value, and no error. **Ignored** (ADR 0037 decision 14): there are no console routes for it to switch, so it switches nothing; delete the line. |
| `[AdminApi] admin_min_god_level` | One warning when the API's process starts, whatever the value, and no error. **Ignored** (ADR 0036): who may use the admin API follows the scopes an account was granted, and god level plays no part. Core upgrade 7 grants every scope to every account of god level 250 or more; give an account in a lower band access with `hc-database --access-apply observer --account "First Last"` ([admin-api.md](admin-api.md#what-a-login-gets)). |
| `[Network] inventory_server_url`, `secure_inventory_server`, `use_https` | Ignored: nothing reads them. `remoting_listener_port` is read: its value goes to the grid server as the region's `remoting_port`. |
| `[Startup] gridmode = true` | One warning at start-up (ADR 0040): the simulator always runs as a grid region. `gridmode = false`, or a value that is not true or false, is not ignored: it stops start-up with exit code 1 and the reason. |
| `[StandAlone] accounts_authenticate`, `welcome_message`, `inventory_connection_string`, `user_source`, `asset_source`, `map_server_uri`, `profile_server_uri`, `dump_assets_to_file`; `[StandAlone] default_location_x`, `default_location_y` and `[Network] default_location_x`, `default_location_y`; `[Modules] UserServices` (any value: the module it chose does not exist) | One warning each at start-up: there is no standalone mode (ADR 0040) and nothing reads them. The user server holds the accounts, their start region and the login message; a region reads the friend permissions from `[Startup] core_connection_string`; nothing implements `dump_assets_to_file`. A configuration with any `[StandAlone]` key also gets one error-level line saying that standalone mode does not exist and the process starts as a region of a grid. |
| `[StandAlone] LibraryName`, `LibrariesXMLFile`, `AssetSetsXMLFile` | **Read**, with one warning each that names `[Library]`, when `[Library]` lacks the key; ignored with a warning when it has it. Move them to `[Library]`. |
| The sections and keys renamed by ADR 0039: the script engine's and the serialization engine's old sections, the PhysX engine's old section (a fallback for `[Jolt]`), the four `[Modules] Setup_` keys of modules whose names carried the old product's name, `[Startup] storage_plugin` (the region always stores in MySQL), `[SMTP] internal_object_host` (nothing read it), and `database_provider` and `region_comms_provider` in the grid servers' files | One warning each when the simulator or the grid server starts (one per section, whatever it holds). Nothing in them is read: the new section and key names, and the old ones, are in [configuration-migration.md](configuration-migration.md#upgrading-to-the-halcyon-names). |

## Region files

One region per file, in `Regions/` (`regionload_regionsdir`). A TOML file has one `[Region]` table with these keys; the
older XML form has the same names as attributes of `<Config>`. Defaults apply to a key that is absent.

| Key | Default | What it does |
| --- | --- | --- |
| `sim_UUID` | a new random UUID | The region's ID. Keep it: it is the key of the region's rows in the database. |
| `sim_name` | `Halcyon Test` | Its name. |
| `sim_location_x`, `sim_location_y` | `1000`, `1000` | Its place on the grid map, in regions. |
| `internal_ip_address` | `0.0.0.0` | The address its UDP socket binds to. |
| `internal_ip_port` | `9000` | The UDP port viewers connect to. |
| `allow_alternate_ports` | `false` | Take the next free UDP port when this one is in use. |
| `external_host_name` | `127.0.0.1` | The host name viewers and neighbours use to reach it. |
| `outside_ip` | none | The address viewers send UDP to, when it differs from `external_host_name`: **an IPv4 address or a DNS name**. A name is resolved by the region, once each time it registers with the grid server (at start-up, and when the region is brought online inside its process), and the grid server, neighbours and viewers are only ever sent the address it gave: a viewer is told a region's address as four bytes, so only an IPv4 address can reach it. The name must resolve to **exactly one IPv4 address** (IPv6 records beside it are ignored; none, or two, and the region does not start or come online, with a message that names the key and not the value). Nothing resolves it again while the region runs: an address that changes ends every viewer's circuit anyway, and the region picks it up at its next registration. A name that resolves to a private, loopback, link-local or carrier-grade NAT address is a warning, once for each registration (split-horizon DNS in a container looks like that). The value is checked at start-up whichever form it takes: an IPv6 address, a port, a URL or a name with spaces stops the simulator. Never a viewer-facing URL: that is `[Network] public_url`. |
| `master_avatar_uuid`, `master_avatar_first`, `master_avatar_last`, `master_avatar_pass` | none, `Test`, `User`, `test` | The region's master avatar; the password is used only when no `master_avatar_uuid` is given. |
| `prim_limit` | absent (the default count, 45000) | **The region's prim COUNT limit**: the most prims the region holds, of which a parcel has its share of the region's area (`PrimLimit`). Absent or 0 falls back to `nonphysical_prim_max`, then to the default, 45000; a scenic region (`region_product` 3) is held to 5000. It is the same number the viewer is told as the region's maximum number of tasks (the statistics message's and the economy data message's object capacity). The loader writes nothing for it into a region file that lacks it, and `grid init` and the Compose test grid write none. |
| `nonphysical_prim_max` | absent | **The legacy name of `prim_limit`, a prim COUNT and not a size in spite of the name.** Read as the count when `prim_limit` is absent or 0, silently, with no warning: existing region definitions, the website toolkit's included (`nonphysical_prim_max="15000"`), and the admin API's region XML write it, and an operator cannot change what the toolkit writes. A file or definition that has both uses `prim_limit`. Not written into a file that lacks it. |
| `max_prim_size` | `0` | The largest **size** in metres on any axis of a non-physical prim in this region. 0 or absent: `[Startup] NonPhysicalPrimMax` (256). Announced to viewers as `MaxPrimScale`. It does not depend on `prim_limit`. |
| `physical_prim_max` | `0` | The largest **size** in metres on any axis of a physical prim in this region. 0 or absent: `[Startup] PhysicalPrimMax` (10). Announced to viewers as `MaxPhysPrimScale`. It does not depend on `prim_limit`. |
| `clamp_prim_size` | `false` | Clamp prims to the size maximums in this region. |
| `region_product` | `0` | Region type: 1 full, 2 ocean or strait, 3 scenic, 4 plus. |
| `region_access` | `0` | 0 anyone, 1 only Plus users. |

A region that sets none of these has the defaults above, which is why the first start writes `Regions/default.toml`.
When the definitions come from a web server, the document is `<Regions><Root><Config sim_UUID="..." .../></Root></Regions>`
(see [compatibility.md](compatibility.md)); attributes the simulator does not know are ignored, so a definition that still says `object_capacity` (which limits nothing) loads.

## mysql_connection.toml

The grid servers' and the simulator's database tools can read their connection from a `[MySql]` table in
`mysql_connection.toml` (a sectionless `mysql_connection.ini` is read when there is no `.toml`): `hostname`,
`database`, `username`, `password`, `pooling` and `port`, all text, all absent by default. The connection string settings above
are preferred.

## Aperture

Aperture reads `aperture.toml` (`-config=PATH`, default beside the executable; an `aperture.ini` is read when there is none).
Its sections are `[Server]` (`Address`, `Port`, `AdminToken`, `MaxSendBytesPerSecond`, `AllowedAssetTypes`), `[Cache]`
(`NegativeCacheItemLifetimeSeconds`) and `[AssetsRead]` (`CachePath`, `Servers`, and one table per WHIP server with `Type`,
`Host`, `Port`, default 32700, and `Password`). Each key, its default and its meaning are in
[aperture/README.md](aperture/README.md); the file is [`bin/aperture.sample.toml`](../bin/aperture.sample.toml).

## The inventory service

The inventory service (`Halcyon.InventoryServer`, ADR inventory/0002) reads `inventoryserver.toml` (`-config=PATH`, default
`Util.configDir()`; a missing file is a warning, since everything can come from the environment). `HALCYON__SECTION__KEY`
variables override the file, which is where the token and the connection string belong in a container (for example
`HALCYON__INVENTORYSERVER__TOKEN`). The file is [`bin/inventoryserver.sample.toml`](../bin/inventoryserver.sample.toml); the
regions' side is [`[InventoryService]`](#inventoryservice) above and the protocol is [inventory/api.md](inventory/api.md).

`[InventoryServer]`:

| Key | Default | What it does |
| --- | --- | --- |
| `listen_address` | `*` | The address both ports bind to; `*` is every address. |
| `viewer_port` | `8004` | The port viewers reach; it serves capability URLs only. The one to publish. Each region's `[InventoryService] public_url` names it. |
| `internal_port` | `8005` | The port regions reach (the control routes, which carry the token) and the health endpoints. Never publish it. Must differ from `viewer_port`. |
| `token` | none | The token every region sends to register and remove capabilities; equal to each region's `[InventoryService] token`. Required; the service does not start without it. |
| `lease_seconds` | `180` | How long a registration lives after the region last renewed it (regions renew every 60 seconds); bounds how long a crashed region's capabilities keep working. It is the registration's lifetime in the shared store; more than 400 days is a start-up problem. |
| `registration_cache_seconds` | `5` | How long a copy keeps a registration it read from the [shared store](#sharedstore) before it reads it again: **the longest a removal made through another copy can go unseen** (a registration made through another copy is seen within 1 second whatever this is). `0` turns the cache off (every request reads the store); more than `30` is a start-up problem. Only matters with several copies. [inventory/scaling.md](inventory/scaling.md). |
| `inventory_connection_string` | none | The MySQL connection string of the inventory database (the regions' `[Inventory] inventory_connection_string`, or their `core_connection_string`). Required. |
| `core_connection_string` | the inventory string | The core database, where regions store each avatar's attachments and the groups' membership; AISv3 reads `avatarattachments` to refuse a permission change on a worn item and `osgroupmembership` to check an item's group (a primary key lookup, never cached). It must reach both tables, and `SELECT` on them is all it needs for this. |
| `[SharedStore] connection` | none | Where the registrations are kept: the grid's Valkey or Garnet (`valkey:6379`; a password only from `HALCYON__SHAREDSTORE__CONNECTION` or a `connection_file`). **A grid that runs more than one copy of the service needs it**; with none set the registrations are kept in this process (one copy only) and the log says so. See [`[SharedStore]`](#sharedstore). |
| `ais_max_objects` | `20000` | The most folders, items and links one AISv3 fetch answers; a bigger one is `403` and the viewer asks again with less depth. |

`[Library]`:

| Key | Default | What it does |
| --- | --- | --- |
| `LibrariesXMLFile` | `./inventory/Libraries.xml` | The library inventory definition, relative to the working directory; the same files as the simulator and the user server read, so the three agree on the library's IDs. |
| `LibraryName` | `Library` | The library folder's name. |

## The offline message service

The offline message service (`Halcyon.OfflineMessages`, ADR 0033) is built on the
shared service host ([service-host.md](service-host.md)) and reads `offlinemessages.toml` (`-config=PATH`, default
`Util.configDir()`; a missing file is one warning, since everything can come from the environment). The layers are the file, then
`HALCYON__OFFLINEMESSAGES__KEY` variables, then the command line (`-port=`, `-listen_address=`, `-shutdown_drain_seconds=`; the token
never, since a process listing shows a command line). The file is [`bin/offlinemessages.sample.toml`](../bin/offlinemessages.sample.toml).
There is **no `enabled` key**: a grid turns the feature off by not starting the process. Every problem is a fatal log line naming the
setting and the exit code is 1. A number is read strictly and has a range: a mistyped one is a start-up problem naming the key. What the limits and lifetimes mean for a message is in [offline-messages/api.md](offline-messages/api.md).

`[OfflineMessages]`:

| Key | Default | What it does |
| --- | --- | --- |
| `listen_address` | `*` | The address it binds to; `*` is every address. |
| `port` | `8008` | The port the regions call and the health endpoints answer on. Internal: never publish it. |
| `token` | none | The token every region sends as `Authorization: Bearer`; equal to each region's `[Messaging] OfflineMessageToken`. Required, 24 to 512 characters, no spaces, not one character repeated; the service does not start without it. **A secret: accepted only from the environment (`HALCYON__OFFLINEMESSAGES__TOKEN`) or from `token_file`; a `token` written in `offlinemessages.toml` stops start-up** (exit 1, the message names the key, never the value). Never logged, never in a URL. |
| `token_file` | none | Instead of `token`: the path of a file that holds only the token (a mounted Kubernetes or Compose secret). Read once; the trailing newline is stripped; a relative path is relative to the configuration directory. |
| `allow_test_token` | `false` | The token is a published throwaway (the Compose test grid's): accept a token shorter than 24 characters or one character repeated, and log a warning at every start that says so. A real grid never sets it. The Compose files set it from `HALCYON_ALLOW_TEST_TOKENS` (default `false`: the Compose test token, 26 characters, passes the strict check). |
| `behind_tls_proxy` | `false` | You state that a TLS-terminating proxy or a private network fronts this service (a Compose network the port is not published from, a Kubernetes `NetworkPolicy`, a load balancer). The one warning at start-up that the token and every message cross the network in the clear is then not logged; an information line records the setting. It does not change what the service does. The Compose files set it `true` for the test grid. |
| `token_previous`, `token_previous_file` | none | The token a rotation replaces, accepted beside `token` until it is removed (the same two sources). See "Rotating the token" in [service-host.md](service-host.md). |
| `core_connection_string`, `core_connection_string_file` | none | The MySQL connection string of the core database (where `offlines` is), no `CharSet=` (the service connects as utf8mb4 like the shared data layer). Required. **A secret** (it holds the database password): from `HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING` or from the file `core_connection_string_file` names (a mounted secret, read once, trailing newline stripped), **never from `offlinemessages.toml`**: a line that sets it there stops start-up (exit 1) naming the key and never the value, as a `token` there does. |
| `shutdown_drain_seconds` | `0` | How long it keeps serving after SIGTERM with readiness already `503`, before the listeners stop: a few seconds more than the balancer's poll interval when there are several copies. 0 to 300. A second SIGTERM during the drain is ignored. |
| `shutdown_timeout_seconds` | `10` | How long the stop waits for requests in flight once the drain is over, before it cuts them off (1 to 120). Drain plus this plus `hosted_service_stop_timeout_seconds` plus 5 s is the least a container's `stop_grace_period` may be. |
| `hosted_service_stop_timeout_seconds` | `10` | How long each hosted service the service added (the shared store closing its connection) has to stop, a budget of its own, separate from `shutdown_timeout_seconds`: a request that never ends cannot leave the store a cancelled token. A stop that overruns it is abandoned, reported as a timeout, and is exit code 1 (1 to 120). The least a container's `stop_grace_period` may be is drain plus `shutdown_timeout_seconds` plus this plus 5 s. |
| `behind_tls_proxy` | `false` | See [The common settings](#the-offline-message-service) above and `docs/service-host.md`: you state that a TLS-terminating proxy or a private network fronts the service, and the start-up warning about plain HTTP is not logged. |
| `ttl_days`, `ttl_days_system`, `ttl_days_object` | `30`, `90`, `7` | Days a message is kept (1 to 3650): a plain message; a friend offer or answer, an inventory offer or answer, a group invitation or notice (also the life of a row the website toolkit wrote, counted from its own timestamp); a message from an object. The expiry is written when the message is stored, by the database's clock. |
| `max_per_agent`, `max_per_sender_per_agent`, `max_per_sender_per_hour` | `200`, `20`, `60` | The most messages waiting for one recipient (claimed ones count; at the cap a plain message, a notice or a system message first removes an unclaimed plain message, then an object message, and the system class (offers, invitations, notices) may hold only half of it); the most one sender may have waiting for one recipient; the most store attempts one sender may make in a fixed one-hour window, refused ones included (a region's own messages, such as "your object was returned", have no such limit). |
| `max_message_bytes`, `max_bucket_bytes` | `2048`, `2048` | The most UTF-8 bytes of text (a viewer sends at most 1024; the headroom is a notice's `Subject|Message`) and of the decoded binary bucket. Over it the store is refused `too_large`. |
| `claim_lease_seconds`, `max_attempts`, `claim_batch` | `120`, `3`, `100` | How long a region holds a claim before the rows are claimed again; how many times a message is handed out (**every claim counts one attempt**, whether the lease lapses, the region reports it failed or the region dies) before it is no longer claimed and waits to expire; the most messages one claim returns (an acknowledgement names at most this many ids in each list). |
| `purge_interval_seconds` | `3600` | How often each copy removes expired messages (with up to 10% jitter; the first pass is one interval after start-up). Safe on every copy. |
| `command_timeout_seconds` | `10` | The timeout of every statement the service runs (1 to 300). |
| `max_request_header_bytes`, `request_header_timeout_seconds`, `request_timeout_seconds`, `keep_alive_timeout_seconds`, `max_concurrent_connections` | `32768`, `30`, `60`, `120`, `1000` | Limits on what a caller can hold open or send; each is bounded, a number that is not a whole number stops start-up, and what each does is in [service-host.md](service-host.md) ("Limits"). |

## The instant-message bridge

> **Experimental, and potentially incomplete.** The phone bridge is built and tested but shelved for later design work: it may change shape, lose pieces or be removed, and a grid should not rely on it yet. Group instant messages and the mirror of in-world messages to the phone are not built; it has not been checked with ejabberd on MySQL, with TLS, on Kubernetes or with a real phone, and it is exclusive with the built-in offline message service.

The instant-message bridge (`Halcyon.ImBridge`, [ADR messaging/0001](messaging/adr/0001-instant-messages-through-an-xmpp-server-and-a-halcyon-bridge.md); the names are provisional)
is **experimental, not in the release archives or the published images, and built from source** (`docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge`; [in-world-messaging.md](in-world-messaging.md)). It is built on the shared service host ([service-host.md](service-host.md)) and reads `imbridge.toml` (`-config=PATH`, default `Util.configDir()`), then `HALCYON__IMBRIDGE__KEY`
variables, then the command line. The file is [`bin/imbridge.sample.toml`](../bin/imbridge.sample.toml). There is **no `enabled` key**: a grid turns the feature off by not
starting the process. The host's keys (`listen_address`, `port`, `token`, `token_file`, `token_previous`, `allow_test_token`, `behind_tls_proxy`, `shutdown_drain_seconds`,
the limits) are as for the offline message service above. What the process does and how to run it is [in-world-messaging.md](in-world-messaging.md).
**Every secret is accepted only from the environment or from the file its `_file` key names, never from `imbridge.toml`.**

`[ImBridge]`:

| Key | Default | What it does |
| --- | --- | --- |
| `port` | `8011` | The port the regions call (the offline URLs), the operator routes and the health endpoints answer on. Internal: never publish it. |
| `public_url` | none | The bridge's own address as the grid names it. For the log; nothing hands it to a viewer. |
| `core_connection_string`, `core_connection_string_file` | none | The MySQL connection string of the core database (`im_links`, `mutelist`, the views `im_account_state` and `im_friend_presence`). Required. **A secret.** Give it its own account: `SELECT` on the views `im_account_state` (core upgrade 10) and `im_friend_presence` (core upgrade 12) and on `mutelist`, `SELECT, INSERT, UPDATE, DELETE` on `im_links`, **nothing on `users`** ([in-world-messaging.md](in-world-messaging.md)). |
| `offline_secret`, `offline_secret_file` | none | The secret path segment of the regions' `OfflineMessageURL`, `http://<bridge>:8011/offline-hook/<secret>`: 32 or more characters of `A-Z a-z 0-9 - . _ ~`. Required. **A secret.** |
| `grid_key`, `grid_key_file` | none | The grid key (the regions' `[Network] grid_send_key`): sent as `Authorization: Basic base64(key:key)` with every instant message the bridge hands a region (`grid_instant_message`), which a region refuses without it. Required: without it every region would answer the bridge `401` and no message from a phone would be delivered in-world, so the bridge does not start. **A secret** (`HALCYON__IMBRIDGE__GRID_KEY`). |
| `offline_upstream`, `offline_upstream_url` | `none` | What happens to an offline message the bridge does not take. **The bridge and the built-in offline message service are exclusive on a grid** (a grid runs one or the other; ADR messaging/0001 Amendment 5): the bridge never calls the service, and what a grid with the bridge gets for offline IMs is only what this upstream gives it. `none`: the bridge answers for itself (`true` only for an IM it sent to a phone; an empty list for a retrieval; a phone's message to an avatar who is not online is answered "not online"), so **an IM for a resident who is not logged in and has no linked phone is not stored**. `legacy`: a store that speaks the legacy offline protocol at `offline_upstream_url` (the website toolkit's page, or one of your own: [in-world-messaging.md](in-world-messaging.md) 12.4, "Your own store"); the same bytes are passed on, its answer is the answer, and a phone's message to an avatar who is not online is stored through it, from the linked avatar. **`service` is not a value**: a file that says it stops the bridge at start-up with one error naming the key and the allowed values; there is no alias, and no `offline_upstream_token`. |
| `service_avatar_id` | none | The account of the service avatar, an ordinary account that never logs in. Required. |
| `xmpp_domain`, `xmpp_component_domain` | none, `avatars.` and `xmpp_domain` | The phone accounts' domain, and the domain the component answers for (`first.last@avatars.<domain>` is an avatar). Required: `xmpp_domain`. |
| `xmpp_server_host`, `xmpp_component_port` | none, `5275` | The XMPP server on the private network and its component listener (`ejabberd_service`, plain TCP with a shared secret: never reachable from outside). Required: the host. |
| `xmpp_component_secret`, `xmpp_component_secret_file` | none | The component listener's secret for `xmpp_component_domain`. Required. **A secret.** |
| `xmpp_admin_api_url`, `xmpp_admin_user`, `xmpp_admin_password`, `xmpp_admin_password_file` | none | The server's private HTTP API and the dedicated account that may call only the invite command, used by the `phone` command. Set all three or none (with none, `phone` answers that pairing is not set up). The password is **a secret**. |
| `user_server_url`, `grid_server_url` | none | The user server and the grid server, called the way a region calls them. Required. The user server must trust this process's address (`trustednetworks.txt`). |
| `invite_ttl_seconds` | `600` | How long a pairing invite lives (60 to 86400); a pending link is kept for two minutes more and then swept. |
| `rate_per_minute`, `rate_per_day`, `new_recipients_per_hour`, `phone_commands_per_hour` | `20`, `300`, `5`, `3` | Limits per linked account (and per avatar for `phone`). Counted in the grid's shared store when `[SharedStore]` names one (one bound for every copy), otherwise in memory per copy: with several copies the bound is then the limit times the number of copies. A counter that cannot be read refuses. |
| `pairing_flood_per_hour` | `60` | The most `phone` commands that make an invite an hour from one source address (what the bridge sees of the caller of `SaveMessage`: the region's, or a proxy's, in which case it is one limit for the grid). A coarse backstop: the limit per avatar is three `phone` commands an hour. 1 to 100000. |
| `command_rate_per_minute` | `20` | Words to the service avatar (`status`, `unlink`, `help`, anything else) an avatar may send a minute; the rest get no reply. 1 to 10000. |
| `inbound_rate_per_pair_per_minute`, `inbound_rate_per_recipient_per_minute` | `30`, `120` | IMs for a linked phone a minute from one sender, and from all senders together; the excess is dropped silently and counted in one log line a minute. |
| `sweep_interval_seconds` | `60` | How often each copy removes expired pending links and revokes the links of blocked or missing accounts (5 to 86400). Idempotent: any number of copies may run it. |
| `presence_poll_seconds`, `presence_requests_per_minute` | `30`, `120` | How often each copy asks which friends of linked residents are online and tells the phones what changed against its own last known state (5 to 3600; `0` turns presence off), and the presence requests (a `subscribe` or a `probe`) one phone account may make a minute (the rest are ignored). Needs the view `im_friend_presence` (core upgrade 12). |
| `account_state_cache_seconds` | `60` | How long a blocked-or-not answer is kept (0 to 3600): the longest a blocked avatar keeps sending, whatever the number of copies. |
| `reconnect_min_seconds`, `reconnect_max_seconds` | `1`, `30` | The wait after a lost XMPP stream starts at the first and doubles up to the second (jittered, and reset by a connection that delivered something). |
| `[SharedStore] connection` | none | Where the rate counters are kept: the grid's Valkey or Garnet (a password only from `HALCYON__SHAREDSTORE__CONNECTION` or a `connection_file`), keys `halcyon:imrate:*` with a lifetime each. **The bridge must connect as a Valkey user of its own, limited to `halcyon:imrate:*` and the probe keys and a handful of commands, never the default user** (that user can mint admin tokens; the Compose overlay shows the rules, `user=imbridge`); **a grid that runs more than one copy of the bridge should set it**, and it is also what lets the bridge's `im` admin routes accept a token made elsewhere; with none the counters are in each copy's memory and the log says so. A configured store that cannot be reached at start-up stops the start. See [`[SharedStore]`](#sharedstore). |
| `tcp_keepalive_seconds` | `30` | TCP keep-alive on the XMPP stream's socket (5 to 3600; `0` turns it off): probes after this many seconds of silence, every 10 s, three times (and `TCP_USER_TIMEOUT` on Linux, best effort), so a half-open connection is dropped and made again after about 60 s with the default. What notices a silent cut by default, since the ping is off (docs/in-world-messaging.md 12.4; unmeasured through the real network path). |
| `ping_interval_seconds`, `ping_timeout_seconds` | `0`, `5` | Every interval the stream pings the server's own domain and drops the connection if no answer comes within the timeout. **Off by default, and only for exactly one copy of the bridge**: the server routes the answer, like every stanza for the component's domain, to one of the connected copies at random, so with N copies the answer reaches the one that asked with probability 1/N and the others drop a healthy connection and lose what is in flight (measured with two copies, docs/in-world-messaging.md 12.4). |

## The grid servers

The user, grid and messaging servers are configured by `UserServer_Config.xml`, `GridServer_Config.xml` and
`MessagingServer_Config.xml`, read at start-up and asked for interactively when absent; their keys (`http_port`,
`database_connect`, the server URLs and keys) are `ConfigurationMember` options in `UserConfig.cs`, `GridConfig.cs` and
`MessageServerConfig.cs` in [`src/Halcyon.Framework/`](../src/Halcyon.Framework/). The user server also reads `[Startup]
core_connection_string` and `[Inventory]` from `Halcyon.toml`. These files stay XML (ADR 0018). The user and grid servers
read [`[AdminApi]`](#adminapi) from `HALCYON__ADMINAPI__*` environment variables only. All three read `shutdown_drain_seconds` (the time they keep serving after readiness
turns 503 on a stop, default 0): the user server as `[UserServer]` ([above](#userserver)), the grid server and the messaging server from the environment only,
`HALCYON__GRIDSERVER__SHUTDOWN_DRAIN_SECONDS` and `HALCYON__MESSAGINGSERVER__SHUTDOWN_DRAIN_SECONDS`.

**`currency_symbol`** (user server only, default `hal$`) is the symbol the login response tells the viewer to show; the regions' `[Economy] CurrencySymbol` must say the same ([The currency symbol](#the-currency-symbol)).

**The keys.** The three files hold the grid's root secret, and **a server whose key is empty, the literal `null` or a `$NAME` that no environment variable resolved does not start**: one fatal line names
the file and each attribute at fault and says how to make a key. Each key is checked on its own. The user server checks `grid_send_key` and `grid_recv_key`; the grid server checks `asset_send_key`,
`asset_recv_key`, `user_send_key`, `user_recv_key`, `sim_send_key` and `sim_recv_key` (`sim_recv_key` is the one a region registers with); the messaging server checks `user_send_key`, `user_recv_key`,
`grid_send_key` and `grid_recv_key`. The attribute `allow_insecure_grid_key="true"` (default `false`) lets one start on the literal `null` after one warning, for a deliberately insecure setup; a key that is not
set, or a `$NAME` that resolved to nothing, is refused even then. The Compose files and `grid init` write `$HALCYON_GRID_KEY`.

### What the interregion endpoints of a region take

A region's HTTP port is open to every process of the grid (and, unless you firewall it, more). Every call another region, the user server, the messaging server or the instant-message bridge makes to it must carry
`Authorization: Basic base64(key:key)` with the grid key, which the region checks **from the headers, before it reads the body**: no or a wrong key is `401`, and a body longer than the bound is `413`, unread. The
bounds were chosen from the sizes measured by `InterregionBodySizeTests` (a linkset of 256 prims with a full texture entry, media, a particle system and six inventory items per prim; an avatar with 38
attachments of 40 prims each, 42 groups, 20 wearable layers and 253 visual parameters; a script is counted at 128 KiB, the VM's 64 KiB memory limit with its bytecode, and every group and every attachment a full linkset data store of 262,145 bytes, [ADR scripting/0003](scripting/adr/0003-linkset-data.md)), each with at least a factor of two to spare:

| Endpoint | Methods | Bound | The largest body measured |
| --- | --- | --- | --- |
| `/agent/{id}/{handle}/` | `POST` (an agent circuit), `PUT`, `DELETE` (`GET` and `/object/` are gone: handoff brief 64 stage b) | 64 MiB (32 MiB before linkset data) | 26.6 MB (a `PUT` with 38 attachments, each with a full linkset data store); a `POST` with a full appearance is 444 bytes |
| `/agent2/{id}/{handle}/` | `PUT`, `GET` | 64 MiB (`PUT`; 32 MiB before linkset data) | 23.6 MB (protobuf, 38 attachments, each with a full linkset data store) |
| `/agent2/{id}/{handle}/controls` | `PUT` | 1 KiB (`InterregionBounds.ControlsBytes`) | about 150 bytes (protobuf: the keys, the facing, the camera, the epoch and a sequence number; no position, velocity or force) |
| `/agent2/{id}/{handle}/crossing/{sender}/{chain}/{epoch}` | `DELETE` (the cancel), `GET` (the query) | 256 bytes (`InterregionBounds.CrossingBytes`): neither carries a body | none: everything is in the path (about 100 bytes) |
| `/object2/{id}/{handle}/` | `POST`, `DELETE` | 32 MiB (`POST`); at most 256 parts, counted on the wire format before anything is built; an attachment is `400`; `503` when 256 creates are already being handled | 14.2 MB (256 prims, 100 scripts, a full linkset data store, protobuf) |
| `/region2/heartbeat`, `/region2/regionup`, `/region2/regiondown` | `POST` | 16 KiB | a few hundred bytes (a region info) |
| `/region2/access` | `PUT` (a push), `GET` (the holder's version check, a path of three numbers, no body) | 1 MiB (`InterregionBounds.AccessCopyBytes`) for the `PUT`; the answer to a `GET` and a push are held to it by the sender | 810,279 bytes for the most the grid allows (64 parcels of 300 timed pass entries and 300 bans each); an edge of one parcel is 378 bytes and a corner 64 (protobuf: the band's cells and ground, the parcels and the estate's lists, ids as one block of 16 bytes each) |
| `/plus/claim_parcel`, `/plus/abandon_parcel` | `POST` | 16 KiB | two ids |
| XML-RPC `expect_user`, `grid_instant_message`, `presence_update_bulk`, `terminate_friend`, `land_data`, `gridwide_host_ban`, `logoff_user` | `POST` at `/xmlrpc/<method>` | 1 MiB | `expect_user` 16 KB; `grid_instant_message` 6.7 KB; `presence_update_bulk` for 500 friends 129 KB |
| A POST to `/` that names its XML-RPC method in the body (`llRemoteData`, the concierge) | `POST` | 1 MiB | |
| A POST with an LLSD content type (`application/llsd+xml`, `application/xml+llsd`, `application/llsd+json`) to a path an LLSD handler is registered for (`/MAP/MapItems/<handle>`, whose handler never reads the body) | `POST` | 16 KiB | a few bytes; any other path with an LLSD content type is answered as one without, by the HTTP handler's guard or the XML-RPC entry |

A grid, user or messaging server, which has no interregion bounds of its own, reads at most 1 MiB for a body-dispatched XML-RPC call, an XML-RPC call at `/xmlrpc/<method>`, or an LLSD call (`BaseHttpServer.DefaultBodyBytes`); the biggest message those servers' own senders make is a few KiB (one avatar's or region's record).

`expect_user`, `grid_instant_message`, `presence_update_bulk`, `terminate_friend`, `land_data` and `gridwide_host_ban` **have no key of their own** (`expect_user` has its key in its second parameter, which is
checked, in constant time) and are reachable **only** at `/xmlrpc/<method>`, not as a method named in the body of a POST to `/`, which cannot be checked before the body is read. `logoff_user` is checked by the agent's
secure session id or the region secret, and bounded; it is also reachable as a method named in the body of a POST to `/`, by design (it has its own check and takes no grid key, so the user server's call needs no header). A call that makes a handler throw is answered with the fixed fault `Internal error` (XML-RPC) or `Error`; the exception goes to the log with the caller's
address, never to the caller. A bound is a ceiling for a sound sender and not a quota: raise one only with a measurement (`InterregionBounds` in `src/Halcyon.Region/CoreModules/ServiceConnectors/Interregion/`).

The receiving region also **believes less of a body that passes**: the arriving avatar's session is verified with the user server, a neighbour message is believed for its region handle only (the grid server's record of the neighbour is what is kept), a remote object is refused over 256 parts or without an owner the user service knows, and the compiled scripts, group powers and callback address in a message are never used ([security.md](security.md#what-the-grid-key-can-still-do-and-what-a-region-checks-itself)). None of these can be switched off.

## The sample and the code

**In the sample and read by no code**

- **Not in `bin/Halcyon.sample.toml`** (nothing reads them, so a file that carries them loads with no warning):
  the whole `[WorldMap]` section (`WorldMapModule`, `RegionMapTileExportFilename`, `DrawPrimOnMapTile`, `TextureOnMapTile`,
  `MinimumTaintedMapTileWaitTime`, `MaximumTaintedMapTileWaitTime`: the world map module reads no configuration); `[Startup] DrawPrimOnMapTile`, `TextureOnMapTile`;
  `[Messaging] MuteListURL`; `[Economy] CurrencyServer`, `LandServer`, `EconomyBaseAccount`.
- The keys under "Settings that are read and ignored" above (the sample carries none of the `[StandAlone]` ones).

**Read by the code and absent from the sample**

- Whole sections: `[ClientStack.LindenUDP]` (the throttle rates and UDP tuning), `[Concierge]`,
  `[PacketPool]`, `[LLClient]`, `[SceneView]`, `[MediaOnAPrim]`, `[RenderMaterials]`,
  `[AvatarFactory]`, `[BotSettings]` (a commented block now), `[FreeSwitchVoice]`, `[Thoosa]`, `[UserService]`, `[Health]`.
- Individual keys: in `[Startup]` `background`, `DefaultScriptEngine`, `emailmodule`, `getemailmodule`,
  `enableflyslow`, `enableprejump`, `estate_connection_string`, `gui`, `LogFile`, `MaxRootAgents`, `propagate_permissions`,
  `rdb_connection_template_debug`, `regionload_regionsdir`, `see_into_this_sim_from_neighbor`, `XmlRpcHubURI`,
  `XmlRpcRouterModule` (and `config_file`, `config_master` and `config_directory`); in `[Network]` `proxy_url`,
  `proxy_offset`, `remoteDataPort`; in `[Economy]` the prices not shown
  there; in `[Messaging]` `Debug`, `InventoryTransferModule`, `LureModule`, `PresenceModule`, `MuteListDBType`,
  `MuteListConnString`; in `[SimulatorFeatures]` five keys; `[Groups] XmlRpcNoticesEnabled`, `XmlRpcMessagingEnabled`;
  `[SMTP] inbound`, `inbound_storage_connection`; `[GridInfo] gridmanagement`, `platform`; `[VivoxVoice] dump_xml`;
  `[Inventory] legacy_inventory_source`; `[Modules] UserServices`.
- Settings a sample comment describes but gets wrong: `[Sun]` is given as `#[Sun]`, a comment, so its keys read as
  part of `[VivoxVoice]` to a TOML parser; and its `day_night_offset = 0.45` example differs from the code's default, 0.5.

**Worth a look**

- The `[Network]` keys `inventory_server_url`, `secure_inventory_server` and `use_https` are ignored.
