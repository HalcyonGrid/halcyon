# Container images

Halcyon publishes one container image per service, so a grid can be run with Docker Compose (or Kubernetes; no Helm chart is built) instead of from an archive or a package. The decisions are in
[ADR 0028](adr/0028-container-images-health-endpoints-and-kubernetes.md). **Grid mode only**: the simulator runs only as a region of a grid
(there is no standalone mode, ADR 0040), so there is no all-in-one image, and no `.deb`, PPA or installer.

To try them, start with the Compose test grid: [deploy/compose/README.md](../deploy/compose/README.md). To work on the
code with a grid running, the developer grid runs the same grid from your build output:
[developing.md](developing.md).

## The images

Nine are the release images; the tenth, `halcyon-imbridge` (experimental), is built from the same [Dockerfile](../deploy/docker/Dockerfile) by [docker-bake.hcl](../deploy/docker/docker-bake.hcl) but **is not in its default group, so a release does not build or publish it**: build it from source, `docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge` (or `mise run images:build:imbridge`).
All are named `<registry>/halcyon-<name>`, by default `ghcr.io/halcyongrid/halcyon-<name>`.

| Image | Runs | Default port | Reads from `/config` |
| --- | --- | --- | --- |
| `halcyon-simulator` | one region per process (`Halcyon.dll`) | 9000 TCP (HTTP) and UDP (viewers) | `Halcyon.toml`, `Regions/*.toml`, optionally `config/*.toml` |
| `halcyon-userserver` | login and accounts | 8002 | `UserServer_Config.xml`, `Halcyon.toml` |
| `halcyon-gridserver` | the region list | 8001 | `GridServer_Config.xml` |
| `halcyon-messagingserver` | presence and instant messages | 8006 | `MessagingServer_Config.xml` |
| `halcyon-aperture` | textures and meshes for viewers, one per region host | 8000 | `aperture.toml` |
| `halcyon-inventoryserver` | the viewer's inventory capabilities (AISv3), one per grid | 8004 (viewers), 8005 (regions and health; do not publish) | `inventoryserver.toml`, optionally |
| `halcyon-offlinemessages` | instant messages for agents who are not logged in, one per grid or several behind a balancer ([service-host.md](service-host.md)) | 8008 (regions and health; **never publish it**) | `offlinemessages.toml`, optionally |
| `halcyon-gridpages` | the grid's splash, terms, about, help and destination pages and its status, public with no token, one per grid or several behind a balancer ([grid-pages.md](grid-pages.md)) | 8009 (viewers' browsers and health; **publish it, behind a TLS-terminating proxy**) | `gridpages.toml`, optionally, and the page files in `/config/pages` |
| `halcyon-imbridge` (**experimental; not published, build it from source**) | in-world instant messages on a resident's phone, through an XMPP server the grid runs beside it ([in-world-messaging.md](in-world-messaging.md)); one per grid or several behind a balancer, every copy connects as the same component | 8011 (regions and health; **never publish it**) | `imbridge.toml`, optionally |
| `halcyon-tools` | `hc-database` (the entry point) and `halcyon-admin` (`docker run --entrypoint dotnet halcyon-tools /app/halcyon-admin.dll ...`; [admin-cli.md](admin-cli.md)); one-shot commands, not servers | none | none |

Every image has the same base, so a node pulls it once:

- **The base** is Microsoft's ASP.NET Core 11 runtime on Ubuntu, the **chiseled "extra"** variant
  (`mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra`): no shell, package manager, curl or wget, and ICU and
  time zone data included. It is ASP.NET Core and not the plain runtime because Aperture and the admin API
  (in the processes that host it) need it. The build stage is `dotnet/sdk:11.0.101-resolute`, the version in `mise.toml` and `global.json`. Both are pinned by digest in
  the Dockerfile; to move them, look up the new tag on MCR and replace the digests. A new SDK changes all three files, and a new runtime digest changes `deploy/compose/compose.dev.yaml` with the Dockerfile (`RuntimeImageTests`); Dependabot updates none of them.
- **Native libraries load in it.** Jolt Physics, SkiaSharp and SQLite need only `libc`, `libm`, `libdl`, `libpthread`,
  `libstdc++` and `libgcc_s`, which the image has, and a region boots and creates its Jolt scene in it. So the
  chiseled variant is used and the full Ubuntu one is not needed.
- **Framework-dependent, Release, for `linux/amd64` and `linux/arm64`.** Each image is a manifest list of both. The build stage runs on
  the machine doing the build and publishes with `-r linux-x64` or `-r linux-arm64` by the image's platform, so building one for the other
  architecture needs no emulation; the runtime stages only copy files.
- **Layout.** The application is in `/app` and the process runs as the non-root user `app` (UID and GID 1654). Private
  configuration is mounted read-only at **`/config`**, there is one writable volume **`/data`**, and `/tmp`. The images
  are meant to run with a **read-only root filesystem**; the survey below lists everything a process writes.
- **Run-time data** the release archives carry beside the executables is in `/app` (`assets`, `inventory`, `data`
  for the simulator, `inventory` for the user server and the inventory service), as are `Halcyon.sample.toml`, `aperture.sample.toml` and `inventoryserver.sample.toml` (and `offlinemessages.sample.toml` in the offline message service's image).
  Licences are in `/licenses`.
- **Labels:** `org.opencontainers.image.source`, `version`, `revision`, `licenses`. **Tags:** the version and
  `sha-<commit>`, never `latest`; `dev` for a local build.

### Environment

| Variable | In the image | What |
| --- | --- | --- |
| `HALCYON_CONFIG_DIR` | `/config` | Where configuration files are read from (default: the working directory). |
| `HALCYON_DATA_DIR` | `/data` | Where files the process writes go (default: the working directory). |
| `HALCYON_HEALTHCHECK_URL` | `http://127.0.0.1:<port>/health/ready` | What `--health-check` asks; set per image. |
| `HALCYON__SECTION__KEY` | none | Overrides a setting of the simulator, the user server, Aperture, the inventory service or the offline message service ([configuration](configuration.md)); logged by name, never by value. |
| `HALCYON__METRICS__OTLP_ENDPOINT` | none (the Compose files set it) | Where the process pushes its metrics over OTLP; empty means no export. `HALCYON__METRICS__OTLP_PROTOCOL`, `..._EXPORT_INTERVAL_SECONDS` and `..._OTLP_HEADERS` go with it ([metrics](metrics.md); the user, grid and messaging servers read `[Metrics]` from the environment only). |
| `DOTNET_EnableDiagnostics` | `0` | Keeps the runtime from opening its diagnostics sockets in `/tmp`. |

### Signals, shutdown and grace periods

`docker stop` and Kubernetes send SIGTERM. Every Halcyon process handles SIGTERM and SIGINT with the orderly shutdown
of the console's `shutdown` command (a simulator logs its agents out, persists and deregisters), turns `/health/ready`
to 503 first, and exits **0**. The console's `shutdown` (typed at the terminal; the admin API's `POST /v1/process/shutdown` does the same) exits 64, and `restart` exits 63;
a supervisor that restarts on any exit (`restart: unless-stopped`, Kubernetes) restarts all of them.

**Halcyon never starts itself again.** A restart command only makes the process stop cleanly with exit code 63; whatever
launched it has to start it again, and run by hand (`dotnet Halcyon.dll` in a terminal) nothing does. So what the restart
and shutdown commands mean depends on the supervisor:

| Supervisor | Restart command (63) | Shutdown command (64) | How to keep a process stopped |
| --- | --- | --- | --- |
| Compose, `restart: unless-stopped` (this repository's files) | started again | **started again**: it is a restart | `docker compose stop region-a` (SIGTERM, orderly, exit 0); it stays stopped, across a Docker restart too, until `docker compose start` or `up` |
| Kubernetes (a Deployment or StatefulSet; `restartPolicy` can only be `Always`) | started again | **started again**: it is a restart | scale the workload to zero (`kubectl scale ... --replicas=0`); deleting the pod only makes a new one |
| systemd, with the keys `halcyon-admin grid init` writes (`Restart=on-failure`, `SuccessExitStatus=64`) | started again | stays stopped | `systemctl stop`, or the shutdown command |
| By hand, or a supervisor with no restart policy | stays stopped | stays stopped | nothing to do |

Under Compose and Kubernetes, then, **the way to stop a whole process is the supervisor's**, never a command sent to
Halcyon. To stop one region and leave its process running, take it offline through the admin API (`DELETE /v1/running-regions/{id}`,
which deletes nothing; [admin-api.md](admin-api.md#a-region-offline-and-online)) and bring it back the same way.
Compose's `restart: on-failure` is no way out: 64 is a non-zero exit, so it restarts that too, and `on-failure` does not
start a container again after Docker itself restarts (Docker's documentation, "Start containers automatically"), so a host
reboot would leave every region down. The files here keep `unless-stopped` on purpose.

Measured on the Compose test grid: a region with no objects stops in about a second, and a grid server in about 20 ms.
A region with many objects takes as long as it takes to persist them, so the Compose file gives regions 60 seconds
(`HALCYON_REGION_GRACE`) and the other services 30; raise it for a big region. Kubernetes' default of 30 seconds is
enough for an empty region and may not be for a full one.

**A drain window for the grid servers.** A balancer in front of a grid server polls `/health/ready` every few seconds, so for that long after readiness turns 503 it can still
send a request to a process that has already closed its listeners. The user, grid and messaging servers therefore take `shutdown_drain_seconds` (default 0, at most 3600):
after SIGTERM readiness turns 503 **and the process keeps answering** for that many seconds, then stops with exit 0 (the inventory service and the service-host processes
have the same setting). It is `HALCYON__USERSERVER__SHUTDOWN_DRAIN_SECONDS`, `HALCYON__GRIDSERVER__SHUTDOWN_DRAIN_SECONDS` and `HALCYON__MESSAGINGSERVER__SHUTDOWN_DRAIN_SECONDS`
(the user server also reads `[UserServer] shutdown_drain_seconds` from `Halcyon.toml`). **`stop_grace_period` (Kubernetes: `terminationGracePeriodSeconds`) must be longer than
the drain plus the time the process needs to stop**, or the runtime kills the process in the middle of the drain: the Compose files give these services 30 s, so a drain of a few
seconds above the balancer's poll period fits. The Compose test grid sets none (one copy, no balancer); a grid behind a balancer sets it. The simulator has none: a region is not
behind a balancer.

### Logging

Each image replaces the executable's `<assembly>.dll.config` with a container log4net configuration
([`deploy/docker/log4net.*.config`](../deploy/docker)): one console appender to standard output, no file appender, no
colour, `timestamp level logger - message`, at `INFO`. Bare-metal installs keep their own `app.config` and log files.
To see more, mount your own log4net file over `/app/<assembly>.dll.config`, or give the simulator `-logconfig=PATH`.

### Metrics

Every image can push its metrics over OTLP (ADR 0038, [metrics](metrics.md)): set `HALCYON__METRICS__OTLP_ENDPOINT` to a receiver's
base URL. Nothing is served and no port is added, and nothing is written to a volume, so the read-only root filesystem and the
read-only `/config` are unaffected; a receiver that is not there costs a failed export every interval and nothing else. The Compose
files (`deploy/compose/`) set the variable on every Halcyon service, to the Prometheus of their `metrics` profile
(`http://prometheus:9090/api/v1/otlp`); `HALCYON_METRICS_ENDPOINT` replaces the address (set and empty: no export), and for a grid
of your own you set the variable on each container. The profile is off unless asked:

```sh
mise run grid:up:metrics                                                    # the test grid plus Prometheus (9090) and Grafana (3000)
docker compose -f deploy/compose/compose.yaml --profile metrics up --wait   # the same by hand
```

It adds two services, `prometheus` (`prom/prometheus:v3.17.0`, its OTLP receiver on) and `grafana` (`grafana/grafana:13.4.0`, the
starter dashboard `Halcyon overview` provisioned), and two volumes, `prometheus-data` and `grafana-data`. Both images are pinned to a
tag and a digest. `mise run test:containers` brings the profile up and checks that the metrics arrive.

## The health endpoints

Every Halcyon process answers three endpoints on its existing HTTP listener, unauthenticated, `GET` and `HEAD`. They
are a contract that probes and scripts rely on (ADR 0028):

| Path | Healthy when |
| --- | --- |
| `/health/live` | the process is worth keeping: HTTP answers, and (simulator) every region's frame loop has finished a frame within `[Health] heartbeat_stall_seconds` (default 120) |
| `/health/startup` | start-up has finished; **latches**: once 200, always 200. Simulator: every region it is configured for was created and registered with the grid server. Messaging server: it also registered with the user server. Aperture: it is listening. |
| `/health/ready` | start-up has succeeded, the process is not shutting down and (simulator) no region's script engine has ended |

A healthy answer is `200` with exactly

```json
{"status":"Healthy"}
```

and an unhealthy one is `503` with

```json
{"status":"Unhealthy"}
```

both as `application/json`, and nothing else: no check names, secrets, host names or statistics. Which check is failing
is in the log, as one warning per change of state. During shutdown readiness is 503 while liveness stays 200 until the
process exits. **No probe looks at the database, another Halcyon service or WHIP**, so an outage restarts nothing;
start-up order is the job of Compose's `depends_on` and Kubernetes' init containers. The messaging server and Aperture
open their HTTP listener only after what they wait for (the user server; a WHIP server), so until then a probe gets
"connection refused", not 503. The simulator also answers `/simstatus/`, which the grid server calls.

A region's script engine ends only on an error of its own, which the log reports as `CRITICAL ERROR` with the exception; that engine runs no script again. The region still serves avatars, building and chat, so `/health/live` stays 200 and no probe restarts the process. `/health/ready` (which the images' `HEALTHCHECK` asks) turns 503, and a load balancer or Kubernetes Service that routes on readiness takes the region out of service until the operator has acted: either take the region offline and bring it online again, which makes a new engine (`DELETE /v1/running-regions/{id}`, then `POST /v1/running-regions`, [admin-api.md](admin-api.md#typed-operations); address the region's process directly if the balancer no longer does), or restart the process. Both stop the region in the orderly way, which saves the script states that can be saved. If the same error comes back, the log names the exception. A compile cache file that cannot be read does not end the engine: the script is compiled again from its source.

Every image's `HEALTHCHECK` runs the executable's own probe, because the image has no shell or curl:

```sh
dotnet /app/Halcyon.dll --health-check [url]
```

It is handled first in `Main`, reads no configuration and writes no file, asks `HALCYON_HEALTHCHECK_URL` when no URL is
given, times out after 3 seconds, uses no proxy and follows no redirects, accepts only `http` and `https` URLs without
credentials, prints nothing, and exits 0 only on `200`. All nine servers (the four above, Aperture, the inventory service, the offline message service, the grid pages and the instant-message bridge) have it.
`halcyon-tools` is a one-shot tool and has no health check. The `HEALTHCHECK` is `--interval=30s --timeout=5s
--retries=3` with a start period of 30 minutes for the simulator (its first start stores the default assets) and 10
minutes for the others; the Compose file overrides the interval to 5 seconds so that `up --wait` returns promptly.

## The inventory service in a grid

`halcyon-inventoryserver` (ADR inventory/0002, [inventory/api.md](inventory/api.md)) listens on two ports. **8004 is the
viewers'**: it serves capability URLs only and is the one to publish or put behind a proxy; each region's `[InventoryService]
public_url` is the address viewers reach it at. **8005 is the regions'**: the control routes, which carry the shared token,
and the health endpoints (`HALCYON_HEALTHCHECK_URL` points at it). Never publish 8005; nothing outside the grid needs it.
It reads `/config/inventoryserver.toml` and `HALCYON__INVENTORYSERVER__*` variables over it, so the token and the
connection string go in the environment (a Secret in Kubernetes). Its only state of consequence is the registrations, which are in the grid's shared store (the `valkey` service in the Compose grid,
`HALCYON__SHAREDSTORE__CONNECTION`, [configuration.md](configuration.md#sharedstore); with no store they are in the process's memory
and only one copy is right): any copy takes any control call, a restarted copy needs nothing sent to it, and each region sends every live
registration again every minute, which also refills a store that came back empty. Its health looks at nothing outside the process
(a database or a store outage restarts nothing). The regions need `[InventoryService]` `public_url`, `control_url` (one URL: a copy's
internal port, or a balancer's) and `token` (the Compose file sets them with `HALCYON__INVENTORYSERVICE__*`); a region without them
offers no inventory capabilities.
In the Compose grid the service shares the network namespace of the other Halcyon containers, so the regions reach its
internal port on `127.0.0.1:8005`, and the `net` container publishes 8004 on the host like the other viewer-facing ports.

### Several copies behind a balancer

The service is made to run as several copies (ADR 0032, ADR inventory/0003; what an operator configures and the bounds are in
[inventory/scaling.md](inventory/scaling.md)). `deploy/compose/compose.inventory-scale.yaml` is an optional overlay that shows how:

```sh
docker compose -f deploy/compose/compose.yaml -f deploy/compose/compose.inventory-scale.yaml up --wait
```

It does not start `inventoryserver`; it starts `inventoryserver-1` and `inventoryserver-2`, each in a container (and so a network
namespace) of its own, because every other Halcyon container shares the `net` container's, where two copies would both want 8004
and 8005, and `inventory-lb`, HAProxy 3.5 (`haproxy:3.5.0-alpine3.24` pinned by digest), which
takes 8004 from the `net` container's published list and sends each request to the next copy, polling each copy's `/health/ready`
on its internal port every two seconds. Both copies keep the registrations in the one `valkey` service (the overlay gives each
`HALCYON__SHAREDSTORE__CONNECTION` and waits for it to be healthy). The regions are given the balancer's address as `public_url` and,
as `control_url`, the balancer's second front, `http://inventory-lb:8005` (not published: the control routes carry the token), so a
region sends to one URL and any copy takes the call; there is no fan-out and no re-send when a copy restarts. The copies drain for 5 seconds on `docker stop` (`HALCYON__INVENTORYSERVER__SHUTDOWN_DRAIN_SECONDS`). Another
balancer does as well if it sends requests in turn with no affinity and polls the same endpoint. It does not combine with
`compose.dev.yaml`. Ports: `HALCYON_INVENTORY_PORT` (default 8004) is the balancer's published port.

`mise run test:containers` includes `InventoryScaleComposeTests`: MySQL, Valkey, the two copies and the balancer, under a project name of
its own and a shifted port, so it can run beside a grid that holds 8004. The balancer's log is kept free of credentials: the control front does not log at all (its paths carry the token and the agents' secure session ids) and the viewer front logs without the request line (a capability URL is bearer-like), and the test checks that none of them appears in `inventory-lb`'s log; do not add a `log` or `option httplog` to the control front of your own balancer. It also registers a capability through the balancer's
control front, checks that both copies answer it, restarts and empties the Valkey container, and sees the next renewal restore it.

## The offline message service in a grid

`halcyon-offlinemessages` (ADR 0033) is the first process built on
`Halcyon.ServiceHost` ([service-host.md](service-host.md)), and the template for the ones after it. It has **one port, 8008**, which
the regions call and the health endpoints answer on; **never publish it** (the Compose file does not). It reads
`/config/offlinemessages.toml` and `HALCYON__OFFLINEMESSAGES__*` variables over it; the token (`HALCYON_OFFLINE_TOKEN`, the same
secret the regions get as `HALCYON__MESSAGING__OFFLINEMESSAGETOKEN`; the service takes it from the environment or a mounted file named by `token_file`, never from `offlinemessages.toml`) and the core database's connection string are the two settings
it cannot default, and it will not start without them (exit code 1, one fatal log line each). It starts after the schema step and
**no region waits for it**: a region starts without it and its offline message module copes with it being away. A grid that does not want
the feature leaves the service out. It stores the messages for agents who are not logged in and hands them over when they log in (`/offline/v1/`, [offline-messages/api.md](offline-messages/api.md)).

## The grid pages in a grid

`halcyon-gridpages` (ADR 0033) serves the grid's splash, terms of service, about, help and destination
pages and its status on **one port, 8009** ([grid-pages.md](grid-pages.md)). Unlike the other services of ADR 0033 its port **is published**: a viewer's embedded
browser fetches the pages, with no token. On a grid anyone can reach, put a TLS-terminating proxy that rate limits in front of it (the host's own connection cap is
not a rate limit), and set `behind_tls_proxy = true` once you have. It is **stateless**: run as many copies as you like behind a balancer, each with the same settings and the same
content folder. It reads `/config/gridpages.toml` and `HALCYON__GRIDPAGES__*` variables over it, and the page files from `/config/pages`, a read-only mount: edit a file and every copy shows
it within `cache_seconds` (10). The host requires a token (`HALCYON_PAGES_TOKEN`; 24 characters or more, from the environment or a `token_file`), which guards only
`GET /gridpages/v1/service`; the core database's connection string is optional (without it the status has no counts and the destination list says it is not available).
`HALCYON__GRIDPAGES__PUBLIC_URL` is set on the process, on the user server (which publishes `welcome`, `about`, `help`, `tos` and `gridstatus` in `get_grid_info`) and on each
simulator (`destination-guide-url`), all from `HALCYON_PUBLIC_HOST`. Nothing waits for it and it waits only for the schema. A grid that does not want it leaves the service out
and does not set `public_url`; a grid whose pages live elsewhere sets the `[GridInfo]` keys, which win.

## The instant-message bridge and its XMPP server in a grid

> **Experimental, and potentially incomplete.** The phone bridge is built and tested but shelved for later design work: it may change shape, lose pieces or be removed, and a grid should not rely on it yet. Group instant messages and the mirror of in-world messages to the phone are not built; it has not been checked with ejabberd on MySQL, with TLS, on Kubernetes or with a real phone, and it is exclusive with the built-in offline message service.

`halcyon-imbridge` (ADR messaging/0001; "Halcyon.ImBridge" is a working name) is **experimental and not a release artifact**: the published images and the release archives do not include it, and you build it from source with `docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge` (`mise run images:build:imbridge`) before the overlay or a `grid init --im-bridge` project can start it. It is built on `Halcyon.ServiceHost` and has **one port, 8011**, which the regions call (their two
offline URLs, behind a secret in the path) and the health endpoints answer on; **never publish it**. It is **not part of the default grid**: it is the overlay `deploy/compose/compose.phone.yaml`
(`docker compose -f compose.yaml -f compose.phone.yaml up --wait`), because **the bridge and the built-in offline message service are exclusive on a grid** (ADR messaging/0001 Amendment 5: a region cannot use both the service and `OfflineMessageURL`, and the bridge does not chain to the service). The overlay points the regions at the
bridge (`OfflineMessageService` and its token emptied, `OfflineMessageURL` the bridge's) and **does not run the `offlinemessages` service**: it puts that service in a profile nothing enables, so `docker compose -f compose.yaml -f compose.phone.yaml config` has no `offlinemessages` and a project started from both files starts none (`ImBridgeExclusiveComposeTests` checks, with no images). The bridge's upstream is `none`: **an IM for a resident who is not logged in and has no linked phone is not stored** (the sender sees "Message not saved"; one for a linked avatar goes to the phone). A grid that wants offline IMs kept runs its own store that speaks the legacy offline protocol and sets `offline_upstream = "legacy"` and `offline_upstream_url` ([in-world-messaging.md](in-world-messaging.md) 12.4, "Your own store"). The overlay also publishes, **TEST GRID ONLY**, the listener of a stand-in push service on loopback port 5276 (`HALCYON_XMPP_PUSH_TEST_PORT`) for the push test, sets `HALCYON_IMBRIDGE_PRESENCE_POLL_SECONDS` (30) and leaves the ping off (`HALCYON_IMBRIDGE_PING_SECONDS`, 0: only for one copy). It needs a stock XMPP server, which the overlay runs as `ejabberd` (ejabberd 26.09, pinned by digest, released 2026-09-30, GPL-2.0 with the OpenSSL exception): `config/ejabberd/ejabberd.yml` is the configuration (its first lines say what each setting is for), mounted read-only; the container runs with `net.ipv4.tcp_retries2=5`; **no `cap_drop`**
(the Erlang VM of the image does not start without its default capabilities); its client port 5222 and its invite landing page 5280 are published on the loopback address (**TEST GRID ONLY**: the client
listener allows PLAIN without TLS), and its component listener (5275) and HTTP API (5281) are not published. `ejabberd-cleanup` (the same image) calls `delete_old_messages 14` once a day over the
private API with an account that may call only that command. The server's database is Mnesia on the `ejabberd-data` volume; the server on MySQL was **not tried**. The server's log
shows the administrator's and the two API accounts' passwords once, when it first creates its database (`CTL_ON_CREATE` echoes its commands): on a real grid register those accounts by hand
(`ejabberdctl register`) and keep that log out of any shared place. `imbridge` writes nothing (AGENTS.md rule 11), its log is standard output and carries no message body, name, handle, address or
secret, and its health endpoints never look at the XMPP server: stopping `ejabberd` turns nothing unhealthy and restarts nothing (`ImBridgeComposeTests` stops it and checks). Scaling position:
`shared-state` (the table `im_links`; the rate counters in the grid's shared store, which the overlay points the bridge at with `HALCYON__SHAREDSTORE__CONNECTION` (the `valkey` service) **as its own Valkey user `imbridge`**, created by the overlay and limited to the keys `halcyon:imrate:*` and the few commands the counters use, so a compromised bridge cannot read or mint the admin API's tokens; so one bound holds for every copy; with none set they are in each copy's memory); several copies may run, every one connecting to the server as the same component.

## Running with a public hostname: the proxy tier (TLS)

A grid anyone can reach hands viewers `https` addresses, with certificates from an ACME authority, and never a committed one ([ADR 0030](adr/0030-viewer-facing-urls-are-configured-and-tls-terminates-at-a-proxy.md)).
Halcyon does no TLS itself: **one proxy tier, Caddy on port 443,** is in front of every viewer-facing HTTP listener, routed by host and path prefix. The Compose test grid has it as the overlay
`deploy/compose/compose.tls.yaml`; `halcyon-admin grid init --tls caddy` writes the same into a Compose project of your own ([setting-up-a-grid.md](setting-up-a-grid.md)).

```sh
HALCYON_PUBLIC_HOST=grid.example.org HALCYON_REGION_HOST=sim.example.org HALCYON_REGION_IP=203.0.113.10 HALCYON_BIND=0.0.0.0 \
  docker compose -f deploy/compose/compose.yaml -f deploy/compose/compose.tls.yaml up --wait
```

**Two host names, both required, neither derived from the other** (the overlay refuses to start without them): the grid's (`/login`, `/aperture`, `/inventory`, and the grid pages on the root)
and the regions' (`/region-a`, `/region-b`, and `/region-lab-01` on for the map lab: one route per region *process*, named for the process, never for a region, so moving a region between processes changes no route). The regions
have a host of their own because a script can serve HTML from a region's address ([security.md](security.md)). A viewer logs in at `https://grid.example.org/login` (or is given only
`https://grid.example.org`, where `/get_grid_info` is the user server's). The third variable, `HALCYON_REGION_IP`, is where viewers send UDP (the regions' `outside_ip`): an IPv4 address or a DNS name; see "The hairpin" below.

- **DNS records and certificates.** Two A (or AAAA) records, one per name, pointing at the machine that runs the proxy (the regions' UDP ports must be reachable at the same address, or at
  `HALCYON_REGION_IP`). Caddy gets one certificate per name by itself: ACME HTTP-01 or TLS-ALPN-01, which only need **443 reachable from the internet** (no wildcard certificate, so no
  DNS-01 requirement). Set `HALCYON_TLS` to an email address for the ACME account's expiry notices. **Where 443 is not reachable** (a private grid, a host behind a carrier NAT), use DNS-01: build a
  Caddy image with your DNS provider's module and make the table your own from the generated one, with a `tls { dns <provider> ... }` issuer in place of the generated `tls` (the
  provider's credential goes in the container's environment or a Compose secret, never in a file of the repository); or bring a balancer that terminates TLS and run the proxies without certificates ([scaling.md](scaling.md#the-proxy-tier)).
- **State.** Caddy's certificates and its ACME account key are in the **`proxy-data` named volume** (`/data/caddy`), never in the repository, an image, `/config` or a log (AGENTS.md rule 11); the
  container runs read-only with no capability and the admin endpoint off, and **writes no access log** (a capability URL is a bearer secret).
- **The routing table is generated.** `deploy/compose/config/proxy/Caddyfile` is rendered by `Halcyon.GridInit` from the grid's processes, and a test fails if it is edited by hand. To add a
  process, change the generator ([scaling.md](scaling.md#the-proxy-tier) lists the shapes: no affinity, health on `/health/ready`).
- **Caddy is its own container on a fixed-address network.** The Halcyon containers share the `net` container's network namespace and would clash on the ports, so the proxy is on an `edge`
  network (default `172.30.91.0/28`, `net` at `.2`, the proxy at `.3`: `HALCYON_EDGE_*` move them). The user server's `[UserServer] trusted_proxies` is that one proxy address and nothing
  else: **never `127.0.0.1`**, which is every local caller (a trusted proxy that sent no `X-Forwarded-For` is an unknown address), and never a range.
- **What the layout costs.** Every request a region receives from a viewer comes from the proxy's edge address, so a script that gates on the `x-remote-ip` header of an inbound HTTP request
  sees the proxy for every caller; `trusted_proxies` exists only in the user server, and a region has no trusted-proxy option. And a compromised proxy container can reach every
  plain port in the `net` network over the edge network (the admin API and the grid servers listen on all interfaces of that namespace, not only the routes of the table): a consequence of
  the proxy being a container of its own. Both are explained in [security.md](security.md#do-put-tls-on-the-login-url).
- **The hairpin.** Every server-to-server call to a region is `http://<the region's host name>:<port>`. With a public DNS name that call would leave for the public address, which publishes
  no plain port. So under TLS the regions' own host is `127.0.0.1` (the namespace they share), nothing in the grid ever connects to either public name, and the address viewers send UDP to
  is given, as `HALCYON_REGION_IP` (`outside_ip` in the region file: `"$HALCYON_REGION_IP"`). It is **an IPv4 address or a DNS name**: a name is only looked up, never connected to, by each region when it registers with the grid server (at start-up, and when a region is brought online in its process), and must have exactly one IPv4 address, or the region does not start or come online (the message names `outside_ip`, not the name). The grid server and viewers are sent the address, never the name; an IPv6 address is refused (a viewer is told a region's address as four bytes). A name that resolves to a private or loopback address is a warning (split-horizon DNS inside the container). Nothing re-resolves while the region runs.
- **What is published.** 443 (`HALCYON_TLS_PORT` moves the host side, and then puts the port in every address: a test setting, because the ACME authority needs 443 itself) and the regions' UDP ports.
  The plain TCP viewer ports are not published at all.
- **UDP is not covered.** The viewer's UDP circuit (chat, instant messages, movement, object updates) has no encryption in any viewer, and neither does any call from one Halcyon process to
  another. A grid that needs them protected runs them on a private network or a VPN.
- **What Firestorm needs.** Certificates from a public authority: Firestorm rejects a self-signed one. `HALCYON_TLS=internal` (Caddy's own authority) is for the automated tests only; to use it
  with Firestorm, turn on its `NoVerifySSLCert` debug setting, which turns every certificate check off. How Firestorm's per-host connection limits meet two hosts for textures and meshes is
  not known: a headless measurement with a client that limits connections per host shows inventory requests waiting behind textures on the shared host in a burst, and Firestorm itself
  is a manual check in the viewer.
- **It does not combine with** `compose.dev.yaml`, `compose.inventory-scale.yaml` or `compose.aperture-scale.yaml` (those put their own balancers on the ports).

Tested by `TlsComposeTests` (`mise run test:containers:tls`): the overlay brought up in `internal` mode, a login over `https`, every address a viewer is handed under its prefix, the regions on
their own host, a stopped process leaving the rotation, nothing under `/config`.

## The rolling-upgrade test

`mise run test:containers:rolling` runs `RollingUpgradeComposeTests` (`tests/Halcyon.ContainerTests`, category `Rolling`), the release gate of every minor from 10.1 on ([ADR 0047](adr/0047-rolling-upgrades-within-a-major.md) point 6). It checks that the previous release's images keep working on this checkout's Compose files and configuration while the build's images replace them in the order of the promise. It is **not** part of `mise run test:containers` (that task filters the category out) and **not** in CI: it needs the network (the previous images are pulled from GHCR, public, no login; the seed archives come from the previous release's GitHub release through `gh release download`) and takes about half an hour.

- **The previous release** is `HALCYON_PREVIOUS_TAG` (default `10.0.2`; a version, never `latest`), the images `HALCYON_PREVIOUS_REGISTRY` (default `ghcr.io/halcyongrid`). Run it with the newest patch of the previous minor. [`compose.previous.yaml`](../deploy/compose/compose.previous.yaml) is the overlay that puts every grid service, both regions, the two inventory copies and the two schema steps on those images; nothing else in `compose.yaml` changes for it.
- **The build** is `mise run images:build:rolling`: the same bake as `images:build`, under the registry name `halcyon-rolling` (`halcyon-rolling/halcyon-simulator:dev` and so on), so that it never replaces the `ghcr.io/halcyongrid/*:dev` images the other container tests and the grid tasks use.
- **The seed world** is the previous release's own: `artifacts/rolling/<tag>/seed`, fetched and extracted on first use (`HALCYON_ROLLING_SEED_DIR` names a folder that already holds it). A newer build's archives are not promised to load in the older region (ADR 0047 point 3).
- **It does not collide with a developer's grid or another test.** It publishes **no host port**. The project (`halcyon-rolling-<8 hex digits>`) gets a subnet of its own in `10.77.0.0/16`, chosen so that no Docker network uses it; the `net` container (the namespace every Halcyon process shares) has the address `.250` in it, which is the grid's `HALCYON_PUBLIC_HOST`, and the inventory balancer `.251`, which is the inventory service's public URL. The headless viewer on the host reaches the login (`.250:8002`), the regions (`.250:9000`, `9001`, the spare process's `9013`), Aperture and the admin APIs there, so the developer grid (`halcyon-devgrid`, host networking on 8002, 9000 and the rest) is not in the way and does not see the test's ports. The overlay that does this is written by the test into `artifacts/rolling/run-<id>/compose.rolling.yaml` and removed with the grid.
- **The six phases**, each a test of the fixture, run in order on one grid and each skipped with a message when an earlier one failed: (1) the previous release alone with its seed (state made: an inventory folder, an offline message for an account that is not logged in); (2) the build's `hc-database --upgrade` on the core and the region schema while a viewer walks and fetches its inventory; (3) the grid services one at a time to the build, each waiting for `/health/ready`, with one inventory copy new and one old behind the balancer and the viewer's requests reaching both; (4) region A on the build and region B on the previous release, then the checks below; (5) region B moved to a simulator process of the build (`region-spare`: `DELETE /v1/running-regions/{id}` in the old process, the region's definition handed to the new one, which loads it at its start; the order differs from the ADR's because a simulator process with no region definition does not start, so the new process is started after the region is offline and not before), timed against a restart in place of region A (which follows the move and so is also what makes region A forget region B's old address, see the finding below), then the same checks; (6) region B moved back to its process of the previous release and then two services (`inventoryserver-1`, `userserver`) back on the previous images on the schema the build left, a probe of the offline store after each step, then the same checks. The schema step of phase 2 is a no-op while the build has no database script newer than the previous release's (the test prints the schema levels before and after and does not require them to differ); it starts to mean something at the first minor that adds one. The checks: an offline message stored through one region and claimed at a login to the other, both ways; an instant message from one region to the other, both ways; the inventory fetched, made and moved through each region (AIS v3); crossings on foot, flying and, on the seed's ride platform, in the seed's vehicle, both ways where the harness can (each the first of a login session: LibreMetaverse's note in the viewer tests).
- **What it does not do:** it sets no time limit from the phase times it prints (they depend on the machine), and it does not work round a failure: a previous process that does not start, or fails a check, on this checkout's files is the finding the gate exists to make. Its report of the run is in the test output and in `artifacts/rolling/last-run.txt`.
- **A finding of this test, fixed in 10.0.2:** on 10.0.1, phase 6 failed at its first check, "the offline message from region B was not stored". Region B is moved from the build's process (port 9013) back to the previous release's process (port 9001); the grid server's row for it is right at once, but region A kept the address it was last given for B in its remote region cache (`RemoteRegionInfoCache`, found entries for 15 minutes, then never dropped when the neighbour announced itself again), so it kept calling `:9013`: the child-agent update and the close of a viewer's child agent in B were refused, B kept that viewer's presence, and an instant message to the account was delivered to the ghost instead of reaching the offline store. A restart of region A after the move made all six phases pass. 10.0.2 and the build drop the cached address when the neighbour says it is down or up, or when a call to it is refused at the connection, so phase 6 has no restart of region A and is expected to pass.

## Configuration in containers

- **The simulator, the user server, Aperture, the inventory service and the offline message service** read TOML from `/config` and take `HALCYON__SECTION__KEY` variables on
  top, so connection strings, keys and tokens need not be in a file. The Compose grid uses the sample that ships in the
  image as the master file (`-config_master=/app/Halcyon.sample.toml`) and a short `Halcyon.toml` for what differs. The sample sets no address, token or connection string (its examples are comments), so a setting that neither the `Halcyon.toml` nor the environment gives has its documented default: the regions announce no map tile or search address to a viewer unless one is set.
  Region definitions are `/config/Regions/*.toml`; a value that starts with `$` in them is read from that environment
  variable, which is how a region advertises the public host.
- **The user, grid and messaging servers** keep their XML files in this release (ADR 0018), read from `/config`:
  `UserServer_Config.xml`, `GridServer_Config.xml` and `MessagingServer_Config.xml`. A value that starts with `$` in
  them is read from the environment variable of that name, so the connection string and the grid keys can be in a
  Secret (or the container's environment) and not in the file. **A file that holds a secret itself is a secret**: mount
  it as a Compose secret or a Kubernetes Secret, not a plain bind mount or ConfigMap.
- **The test account.** The Compose grids' user server runs a command file at start-up (`[UserServer]
  startup_console_commands_file`, [configuration](configuration.md)): `ensure user Test User ${HALCYON_TEST_PASSWORD} ...`
  at the fixed UUID `5d8a2c10-0000-4000-8000-000000ac0001`, so a grid comes up with one account to log in as and nothing
  has to attach to a console. `ensure user` leaves an existing account alone, so a restart changes nothing. The file makes a second account, **Test Friend**
  (same password, fixed UUID `5d8a2c10-0000-4000-8000-000000ac0002`), and then runs `ensure test-data Test User Test Friend`, which makes the two friends with every right, puts both in the
  group "Halcyon Testers" (Test User founds it; its extra role Tester holds the Invite and Send Notices powers and Test Friend holds it) and gives each account a "Test Kit" inventory folder
  (one item of each kind the library has an asset for, a no-copy, a no-modify and a no-transfer item, a folder three deep and a folder of 200 small items): each part only when it is not there, nothing an
  account owns is changed, and `grid init` renders none of it. The account is dressed in the default
  outfit when it is made (the library's `Initial Outfits/Default`, [inventory/new-accounts.md](inventory/new-accounts.md)), so a viewer that logs in as it
  sees an avatar, not a cloud; an account that exists from before is not dressed. The password defaults to
  `password` (`HALCYON_TEST_PASSWORD`): a test default that must never be used on a grid that is reachable from outside. A grid
  made by `halcyon-admin grid init` has no such account.
- **The test world.** The Compose grids' regions load a ready-made world into themselves once ([the test world](../deploy/compose/README.md#the-test-world)): `compose.yaml` mounts a folder read-only at **`/config/seed`**
  (`artifacts/seed`, where `mise run seed:build` writes `region-a.oar`, `region-b.oar` and the map lab's `lab-NN.oar`, when `HALCYON_SEED_DIR` names it; an empty folder in the repository otherwise, so Docker never creates a
  host folder as root) and sets `HALCYON__STARTUP__SEED_OAR` to the region's archive only when `HALCYON_SEED` is set and not empty (`${HALCYON_SEED:+/config/seed/region-a.oar}`; the mise tasks set it unless
  `HALCYON_SEED=0`). The region, which is the one component that may keep a state of its own (ADR 0032), writes the marker `seed/<region UUID>.done` under **`/data`**, in its own volume: a region that has
  the marker, or has content, is not seeded, and `grid:down -- -v` deletes the marker with the volume ([configuration.md](configuration.md), `seed_oar`). The seed is a Compose test-grid convenience:
  `halcyon-admin grid init --emit compose` renders no seed, no `HALCYON_SEED` and no fixed test account, and a Helm chart would not seed either.
- **The map lab's offline and crashed regions, and the step after readiness.** Two of the lab's regions, `region-lab-09` and `region-lab-0a` ([deploy/compose/maplab/README.md](../deploy/compose/maplab/README.md)), are
  ordinary services that start, seed and report ready like every other, so `docker compose up --wait` is satisfied; **after it**, `mise run grid:up`, `grid:up:metrics` and `grid:dev` run
  `deploy/compose/maplab/take-down.sh`, which stops `region-lab-09` cleanly (SIGTERM: the region closes, deregisters from the grid, exit 0) and kills `region-lab-0a` (SIGKILL: exit 137, its registry row stays), so that
  their neighbours meet an offline and a crashed neighbour whose objects stay in the region database. The step goes **after** the wait because a stopped service would fail `--wait`; both services have
  `restart: "no"` (Docker would start a killed container under `unless-stopped` at once); it is idempotent (a region already down is left alone; `up` starts both again, the marker stops a second seed, the step takes them down
  again; `mise run grid:lab:offline` and `grid:dev:lab:offline` run it by hand); it changes no database and no volume; and the developer grid's `compose.dev.yaml` gives the two no `develop.watch`, so a build does not start
  them. A plain `docker compose up` leaves them up. No health or readiness check knows about any of this (the checks of rule 10 read their own process): the two are ready until the step stops them.
- **Aperture's cache directory and WHIP host** are `HALCYON__ASSETSREAD__CACHEPATH` and `HALCYON__ASSETWHIP1__HOST`
  in the Compose files, not in `aperture.toml`: a path of the container has no place in a file the developer grid also
  runs on the host.
- **Trusted networks.** The servers decide who may call their internal routes from `trustednetworks.txt`. If it is not
  in `/config` the built-in list applies (`127.0.0.1`, `192.168.`, `10.0.` and a few more), which does not cover Docker's
  `172.16.0.0/12` default networks or most pod networks. Where the services talk across such a network, put the
  prefixes (or `*`) in `/config/trustednetworks.txt`. The Compose grid avoids the question: its processes share one
  network namespace and meet on `127.0.0.1`.

## What a process writes (the read-only survey)

The images run with a read-only root filesystem and a read-only `/config`. Everything a process writes is under `/data`,
configurable, or harmless:

| What | Where it goes |
| --- | --- |
| The PID/status file, `<executable>.pid`, which every process writes even without `-pidfile` | `/data` (`HALCYON_DATA_DIR`); `-pidfile=PATH` still names it |
| `trustednetworks.txt`, written with defaults when missing | read from `/config`; when it cannot be written the defaults apply in memory |
| `assets/AssetSets.xml.loaded`, the marker that the default assets were stored | `/data`; without the volume they are stored again at every start |
| Phlox's script states and compile cache, `ScriptEngines/Phlox/` | `/data/ScriptEngines/Phlox/` (script states are state worth keeping: keep the volume; the cache is in a directory per compiler-output version, `cache/v<N>/`, **and its earlier directories, with the flat entries of a 0.9.x install directly under `cache/`, are what saved script states run on: keep the whole volume and never clear the cache**: [phlox architecture](phlox/architecture.md#the-compiler-output-version)) |
| Settings a configuration file lacks, written back with their defaults (region TOML, grid server XML) | not written when the file is read-only; the defaults apply for the run |
| The log files `Halcyon.log`, `UserServer.log` and so on | none: the container log4net configuration has no file appender |
| Crash reports (`save_crashes`, `crash_dir`), off by default | set `crash_dir` under `/data` if you turn them on |
| The admin API's content folder, `[AdminApi] content_directory`: archives and heightmaps an administrator puts there and collects, and what a save through the API wrote | `/data/admin-content`; **a region container's folder is its own**: mount a volume there (or point `HALCYON__ADMINAPI__CONTENT_DIRECTORY` at one) to put an archive in and take one out; a save's temporary files (`.partial-*`) are removed at start-up |
| `terrain.raw` and other files the console commands write beside the process | `/data` (`dataDir()`); OAR and XML saves go where the command names |
| The seed markers of a region, `seed/<region UUID>.done`, written after `[Startup] seed_oar` has loaded its archive into an empty region, and `seed/<region UUID>.land.done`, written after `[Startup] seed_land` has applied the land file | `/data/seed/` (`Util.dataDir()`); it is what stops the seed coming back after the region was cleared, so it lives and dies with the region's volume |
| Aperture's cache of assets it read | `[AssetsRead] CachePath`, `/data/aperture-cache` in the Compose grid |
| The TLS proxy's certificates and ACME account (the `proxy` service of the TLS overlay) | `/data/caddy`, the `proxy-data` volume; its own `/config` and `/tmp` are never written to a place worth keeping |
| The .NET runtime's diagnostics sockets | switched off (`DOTNET_EnableDiagnostics=0`); `/tmp` is writable anyway |

Run a container with `--read-only --tmpfs /tmp`, mount `/config` read-only and `/data` as a volume. Something that is
not in the table and writes elsewhere is a bug: report it.

## Building locally

```sh
mise run images:build                      # every release image, tagged :dev (not the experimental bridge)
mise run images:build:imbridge             # the experimental phone bridge image, by name (not in the release images)
mise run images:build:all                  # both: what mise run test:containers builds
docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-simulator   # one
```

`VERSION=10.0.0 REVISION=$(git rev-parse HEAD) REGISTRY=ghcr.io/me docker buildx bake -f deploy/docker/docker-bake.hcl`
tags the images `ghcr.io/me/halcyon-<name>:10.0.0` and `:sha-<commit>`, and builds the programs in them as version 10.0.0 (a `VERSION` such as `10.0.0-rc.1` is a release candidate: the part after the first hyphen is the prerelease; with no `VERSION` the programs are `10.0.0-dev`). The build stage restores NuGet packages into a
BuildKit cache mount, so a second build restores nothing. A cold build of the first six images took about a minute on the machine this
was measured on. The release workflow (`cd.yaml`) builds and pushes them on a version tag.

**Publishing the images.** The "Publish container images" job of `cd.yaml` logs in to `ghcr.io` as `github.actor` with the run's `GITHUB_TOKEN` and has `packages: write`; the Dockerfile's `org.opencontainers.image.source` label names the repository, which is what links a package that the workflow creates to the repository with write access. Each push is tried up to three times. If a push fails with `403 Forbidden` on all three, the package's own access setting is the cause (it happens to a package that was created before by someone else, for example by a push from a developer's machine, and is not linked to the repository). The owner fixes it once on GitHub, per package (`halcyon-simulator`, `halcyon-userserver`, `halcyon-gridserver`, `halcyon-messagingserver`, `halcyon-aperture`, `halcyon-inventoryserver`, `halcyon-offlinemessages`, `halcyon-gridpages`, `halcyon-tools`):

1. Open the organisation `HalcyonGrid`, then Packages, then the package, then Package settings.
2. Under "Manage Actions access", choose "Add Repository", pick `HalcyonGrid/halcyon` and give it the role Write.
3. Under "Danger Zone" make sure the package's visibility is what you want (a package the workflow creates is private until you change it here), and check that the organisation's Settings, Actions, General, "Workflow permissions" do not forbid the token from writing packages.
4. Re-run the failed job (a tag push publishes the version tag and `sha-<commit>`, and a re-run replaces both: the tags are not "latest", so nothing else moves).

**The release also carries the seed world** (ADR 0047 point 6): the Linux job of `cd.yaml` runs `mise run seed:build` and attaches `halcyon-seed-<version>.tar.gz` to the draft release (and so to `SHA256SUMS`), a folder
`seed/` holding `region-a.oar`, `region-b.oar`, `manifest.json` and the map lab's `lab-NN.oar` and `maplab-manifest.json`, the files the Compose test grid's regions load ([the test world](../deploy/compose/README.md#the-test-world)). The test of a rolling upgrade
seeds the *previous* release's grid with the previous release's own archives (an archive made by a newer build is not promised to load in an older region), so it downloads this file for the version it starts from:
`gh release download v10.0.0 --pattern 'halcyon-seed-*'`, `tar xzf` it, and point `HALCYON_SEED_DIR` at the `seed` folder it makes. It is an input for tests and for trying a release on a Compose grid, not something a
production grid runs.

Sizes of the `:dev` images, uncompressed: simulator 351 MB; user, grid and messaging servers 299 MB each; Aperture 254 MB;
tools 252 MB. About 250 MB of each is the shared base.

To run one by hand:

```sh
docker run --rm --read-only --tmpfs /tmp \
  -v "$PWD/config:/config:ro" -v halcyon-data:/data \
  -e HALCYON__STARTUP__CORE_CONNECTION_STRING='Server=db;Database=halcyon;User ID=halcyon;Password=...' \
  ghcr.io/halcyongrid/halcyon-simulator:dev
```

## Other platforms

The images are built for `linux/amd64` and `linux/arm64`. A release (`cd.yaml`) builds both and pushes one manifest list per image
(`PLATFORMS="linux/amd64,linux/arm64"`); a node pulls the one that matches it. The native libraries have `linux-arm64` builds at
our versions: JoltPhysics.Native 1.4.0 (`libjoltc.so`), SkiaSharp's Linux native assets 4.159.0 (`libSkiaSharp.so`) and SQLite
(`libe_sqlite3.so`); `dotnet publish -r linux-arm64` of the simulator puts all three in the output as aarch64 ELF files. The WHIP server of the
test grid is C++ and builds from source on either.

A local `mise run images:build` builds your machine's own platform and loads it, because docker cannot `--load` a multi-platform image.
To build the other one, name it:

```sh
docker buildx bake -f deploy/docker/docker-bake.hcl --set '*.platform=linux/arm64'   # arm64 on an amd64 machine
```

Building needs no emulation. **Running** an image of the other architecture does: install the emulators once on the host
(`docker run --privileged --rm tonistiigi/binfmt --install arm64`, or your distribution's `qemu-user-static` and `binfmt-support`
package), after which `docker run --platform linux/arm64 ...` works, slowly. Emulation is for checking that an image starts; a region
under it is far too slow to be a grid. To push both platforms yourself, a builder with the `docker-container` driver
(`docker buildx create --use`) and `PLATFORMS=linux/amd64,linux/arm64 ... docker buildx bake --push`.

**What has run on arm64:** the simulator and grid server images were built for `linux/arm64` on an amd64 machine (no emulation) and the
`libjoltc.so` in the simulator image is an aarch64 file. Nothing has been **run** on arm64, emulated or real: the unit tests, the
integration tests and the Compose grid have not, so treat arm64 as built, not yet tested.
