# The Halcyon test grid (Docker Compose)

A complete Halcyon grid on one machine: MySQL, a WHIP asset server, the user, grid and messaging servers, Aperture,
the inventory service, the offline message service, the grid pages and two adjacent regions (`Test Region A` at 1000,1000 and `Test Region B` at 1001,1000), and the **map lab**: more regions, apart from those two, built to exercise map rendering ([maplab/README.md](maplab/README.md)). Two of the lab's regions are taken down on purpose after the grid is ready (`region-lab-09` stopped cleanly, `region-lab-0a` killed): `mise run grid:up` and `grid:dev` run [maplab/take-down.sh](maplab/take-down.sh) after `up --wait`, and a plain `docker compose up` leaves them up. It is for developers and
small test grids. Grid mode only. The images, the health endpoints and everything behind this file are described in
[docs/containers.md](../../docs/containers.md); the decisions are in [ADR 0028](../../docs/adr/0028-container-images-health-endpoints-and-kubernetes.md).

**Every password and key in it is a throwaway**, set by a `${VARIABLE:-default}` and written in this repository.
Do not run a grid anyone else can reach with the defaults.

## Start it

You need Docker with Compose v2 and [mise](https://mise.jdx.dev) (or run the two commands by hand).

```sh
mise run images:build      # docker buildx bake: every image, tagged :dev (a minute or two)
mise run grid:up           # builds the seed world, then docker compose up --wait
```

`grid:up` also builds the [test world](#the-test-world) (a few seconds) and starts the grid with it loaded into both regions. `HALCYON_SEED=0 mise run grid:up` starts a grid with empty regions
instead, and so does `docker compose up` run by hand.

When it is ready it prints the grid URI to use in the viewer (`http://127.0.0.1:8002/` by default). `up --wait` returns only when every service is healthy, which is the test that the grid is ready: the databases are
created, the three grid servers answer, Aperture is up and both regions have registered with the grid server. It took
about a minute from nothing (MySQL initializes, the schemas are loaded, the default assets are stored) and about 35
seconds on a second start, on the machine this was measured on.

```sh
mise run grid:logs         # follow every service's log; add a service name to follow one
mise run grid:down         # stop it, keep its data
mise run grid:down -- -v   # stop it and delete the databases and assets
```

## Log in

The grid comes with one account, **Test User**, password **`password`** (`HALCYON_TEST_PASSWORD` changes it
before the first start), at the fixed UUID `5d8a2c10-0000-4000-8000-000000ac0001`. The user server makes it on every
start if no account has that name (`ensure user` in [config/userserver-startup-commands.txt](config/userserver-startup-commands.txt),
run before the server reports it has started), so it is there when `up --wait` returns.

**The password `password` is a test default and must never be used on a grid that is reachable from outside.** Anyone who knows it can log in
as Test User, and the account owns the test world and is the estate owner. Do not publish the test grid's ports to a network you do not
control, or set `HALCYON_TEST_PASSWORD` to a real password if you must. A grid made by `halcyon-admin grid init` has no Test User
account at all (it renders no seed and no `ensure user` command; [setting-up-a-grid.md](../../docs/setting-up-a-grid.md)).

**Test Friend** (the same password, fixed UUID `5d8a2c10-0000-4000-8000-000000ac0002`) is made beside it, so that chat, IM, give, friend and group checks have someone on the other end: log in
as each in its own viewer. The user server's start-up command file then runs `ensure test-data Test User Test Friend`, which makes, once and only if not there:

- **the friendship**: the two are friends, each with every right over the other (see online, see on the map, edit objects);
- **the group "Halcyon Testers"**, founded by Test User, with the roles Everyone, Owners and **Tester** (the powers Invite and Send Notices on top of Everyone's); both are members, and Test Friend holds Tester;
- **a "Test Kit" folder** in each account's inventory: a notecard, script, gesture, animation, texture, sound, shirt and shape; a no-copy, a no-modify and a no-transfer texture; three folders inside one another (Level 1, Level 2,
  Level 3) with a note in each; and a folder of 200 small items for the big-folder fetch. The items use assets the grid already has (the library's, and the viewer's click sound), because the user server has no
  asset connection: so no landmark, no object and no notecard with an embedded item.

A second run changes nothing, and nothing an account owns is deleted or changed: a kit item you renamed keeps your name, and one you moved out of the kit (to the Trash or elsewhere) stays there. The command is for test grids (a grid made by `halcyon-admin grid init` has none of this), and refuses accounts that do not have the two fixed ids.
The test grid also names itself in `get_grid_info` (`gridname` "Halcyon Test Grid", `gridnick` "halcyon-test", from `[GridInfo]` in `config/simulator/Halcyon.toml`). A viewer stores a grid's information when
the grid is added, so if the splash or the name is missing, refresh the grid in the viewer's grid manager (Firestorm: Preferences > OpenSim, select the grid, Refresh).

More accounts: the user server runs with a terminal, so you can attach to its console and use `create user` (until
`halcyon-admin` does this):

```sh
docker attach halcyon-testgrid-userserver-1
User# create user Another User my-password 1000 1000 me@example.com
```

Detach with **Ctrl-P Ctrl-Q**. (Ctrl-C would stop the server; Ctrl-D closes its input and leaves it running.)

In the viewer (Firestorm, OpenSim version), add a grid with the login URI **`http://127.0.0.1:8002/`**, then log in as
Test User or the account you made. A viewer on the same machine reaches the regions at `127.0.0.1`.

### An account without the system folders

An account can lack the six system folders (Favorites, Current Outfit, My
Outfits, Received Items, Settings, Materials); the login adds them. To get such an account on this grid, make one on the
console as above (say `Old Account`), then delete its six folders in the database before it ever logs in:

```sh
docker compose -f deploy/compose/compose.yaml exec -T -e MYSQL_PWD=halcyon-test-root mysql mysql -uroot halcyon -e \
  "DELETE f FROM inventoryfolders f JOIN users u ON u.UUID = f.agentID WHERE u.username = 'Old' AND u.lastname = 'Account' AND f.type IN (23,46,48,50,56,57)"
```

The first login then logs one warning per folder it created ("Created the missing system folder"), in the user server's log.

## The test world

The release checklist ([docs/viewer-validation.md](../../docs/viewer-validation.md)) needs a world before most of its lines can be tried. The grid
comes with one: each region loads a region archive into itself the first time it starts, so a pass starts at the welcome sign and every pass runs against the same scene. Everything in it is made in this
repository (the layout is C# in [tools/Halcyon.SeedBuilder](../../tools/Halcyon.SeedBuilder), the scripts and the notecard are files in [seed/](seed/)), with the grid's own default textures; it is owned by Test User.

**Where things are** (region A is at 1000,1000 and its east edge is region B's west edge; x is east, y is north, in metres; a new avatar arrives at 128, 128 in region A):

| Station | Where | Checklist line (docs/viewer-validation.md) |
| --- | --- | --- |
| Welcome sign | A 128, 136 (hover text names every station) | the first thing you see |
| Chair, six linked prims with a sit target | A 120, 122 | Sit; link and unlink |
| Hello box (a script that says "Hello" on touch and every 60 seconds); another in B at 40, 122 | A 136, 122 | Scripts run and chat |
| Giver box (a notecard and a full-permission cube; touch gives both) | A 146, 122 | Give; the contents of an object |
| **Contents test box** `Contents test: 100 items`: a purple box holding 100 items, `Item 001 notecard` to `Item 100 notecard`, of seven kinds (85 notecards, five scripts that do nothing, and two each of textures, sounds, animations, gestures and objects; every tenth from the fifth is no-copy, no-mod or no-transfer, and its name says so; one name is 63 characters, one has accents). Hover text says what to do: open Contents (Edit, Content tab) and count: all 100 should list, not only the first 26 ([issue 71](../../docs/issue-triage.md)). The manifest has its item count | A 120, 136 (8 m west of the welcome sign) | Prim contents with many items |
| Teleporter pads (touch shows the map at the other region's landing point: B at 24, 128; A at 128, 128) | A 156, 122 and B 32, 122 | Teleport |
| No-copy cube (hover text says so) | A 110, 122 | Take and rez permissions |
| Border path (flat prims along y = 128, from A's middle over the seam to 96 m into B), a marker post on each side, and **a trench under the crossing** (below) | A 128 to 256 and B 0 to 96; posts at A 248, 146 and B 8, 146 | Cross regions |
| **Crossing bridge**: two identical planks (56 m by 3 m by 0.2 m), one in each region, lying on top of each other across the border, over the same trench; **Region B's is invisible**; a sign and hover text (below) | A plank centred at A 255.99, 122; B plank centred at B 0, 122 (global x 228 to 284 in both); sign at A 244, 110 | Cross regions (the classic region-crossing bridge, to compare with the path) |
| **Ride platform**: a 2 m by 2 m by 0.4 m box that waits non-physical at its home, turns physical when started (a sit, the pie menu's Touch, or `/7062 go`) and runs 60 m east over the border and back at 2 m/s with the owner's `llMoveToTarget` script (`ride-platform`; the description `<speed, travel, round trips>` sets it); a sign beside it says what a good ride looks like | A 226, 104 (30 m west of the border; the far end is B 30); sign at A 221, 107 | A rider, seated or standing, across the border ([docs/crossings.md](../../docs/crossings.md#riding-a-platform-across-a-border), check 62 of [docs/physics-validation.md](../../docs/physics-validation.md)) |
| Shape gallery: one of each primitive type (box, cylinder, prism, sphere, torus, tube, ring) and eight variants with cut, hollow, twist and taper | A 92 to 120, y = 150 and 156 | Rez and edit prims; the mesher and physics shapes |
| Texture wall: ten panels (repeats, offset, rotation, colour, glow, transparency, full bright, mirrored, shiny) | A 150 to 177, y = 164 | Textures |
| Physical objects: a stack of eight boxes of 0.3 m (16 kg each: a walk topples them) and a ball near the build area, a ball 6 m from the border | A 140, 106 and 144, 108; A 250, 144 | Physics; crossing a border |
| Mesh ramp, with a physics shape | A 205, 150 | Rez and edit mesh |
| Build area: flat land at 25 m, 80 m by 80 m, nothing on it | A x 150 to 230, y 20 to 100 | Building from nothing |
| **Flat walk field**: level land at 25 m, 100 m by 52 m, at the east end of B's border path; a labelled row of things to walk into (below). Every object is named `Walk field: ...` and its hover text says `Walk into me:` and what should happen | B x 104 to 204, y 104 to 156 (the START disc at 112, 130) | Walking into things, riding ([docs/physics-validation.md](../../docs/physics-validation.md) checks 17 to 19) |

**The walk field**, west to east (34 objects in 41 prims; x, y in B, the walking line is y = 128, the border path's line):

| Thing | Where | What it is for |
| --- | --- | --- |
| Sign, START disc, avatar pair spot | 108, 142; 112, 130; 112, 124 | where to begin; two avatars walk into each other (check 18) |
| **Bot partner** (a box with the `bot-partner` script; touch it for a dialog, or say the commands on channel 7018) | 107, 124 | a second avatar for check 18: `make` a bot, `walk at me`, `walk through`, `follow me`, `stand`, `remove`. One at a time, removed after 10 minutes without a command |
| Wall (10 m long, 3 m high); corner (two walls that meet) | 124, 140; 124 to 129, 114 to 120 | stopping at a wall, without jitter, into an inside corner (17) |
| Doorways 1.2 m and 0.6 m wide | 136, 146 and 136, 112 | fitting through a door (17) |
| Thin post (0.1 m), post (0.3 m), small cube (0.2 m) | 142, 122 / 126 / 130 | small prims (17) |
| Curb 0.2 m, step 0.4 m, step 0.6 m | 148, 112 / 117 / 122 | step-up: the first two are climbed, the third stops you (16, 17) |
| Five round posts, alternate sides of the line | 152 to 164, y = 126.5 and 129.5 | weaving between cylinders (17) |
| Volume-detect box (a script says in chat who goes in and out); phantom box | 176, 128; 176, 134 | walking through (13, 14, 17) |
| Elevator (non-physical, rises 3 m); slider (non-physical, 6 m east) | 176, 118; 176, 110 | riding: it lifts you, it does not carry you sideways (19) |
| Gentle ramp (the ramp mesh, 10 m long, 0.8 m high, about 5 degrees) | 173 to 183, 150 | walking up and down a slope (16) |
| Fenced pad (a fence 1 m high with one gate 2 m wide in its west side): light ball 0.4 m, wooden ball 1 m, heavy metal ball 2 m, light crate 0.5 m, heavy metal crate 2 m, a stack of four crates 0.8 m | fence 186.8 to 201.2, 123.8 to 136.2; the gate at y 129 to 131 | pushing physical objects; a pushed ball stays on the field (17) |

The land is 25 m with the water at 20 m: a beach in the south-west corner of A, a hill (41 m) in its north-west, a low ridge across the border in the north, a pond and a hill in B. The heights match along
the seam within 10 cm. **The trench:** the border path crosses the border on a bridge over a trench 5 m deep. Its flat floor (at 20 m, the water height) is 16 m along the path, global x 248 to 264, that is A 248 to 256 and B 0 to 8, and 20 m across, y 118 to 138; its north, south and east walls are softened over 3 m (steep on purpose) and its west end is a walk-out ramp 20 m long, at most 0.4 m of rise for each metre. The two tiles that meet at the border are solid prims at the path height with hover text that says so: walk the path and you stay level; fall through at the crossing and you land on the floor, where you can see it. Nothing else of the world is in the trench: the marker posts stand 18 m north of the path, and the physical ball 16 m north of it. The walk field's land is level by construction (the land model returns exactly 25 m inside its rectangle, and a test reads the archive's height field back). The archives carry no parcels (an archive cannot), so About Land shows each region's default parcel.

**The crossing bridge: why two prims.** A prim belongs to the region its centre is in, and a region's physics holds it whole, edge to edge, even where it overhangs the border; but a region knows nothing about the prims of its neighbour, so
an avatar that has crossed is standing on what the *new* region has under it. The classic bridge therefore puts a plank in each region, identical in size, shape and rotation, so that each region has a full surface under the avatar on both sides of the border:
whichever region the avatar is in, the plank of that region is under it, and the crossing (the handover from one region to the other) happens with a collidable surface under the avatar the whole time. Only region A's plank is seen; region B's has alpha 0 and the grid's
transparent texture on every face (a transparent prim still collides). Two prims at one global position would have to be centred exactly on the border, and a prim's position must be inside its own region (A's last centimetre is x = 255.99; B's
west edge, x = 0, is on the border), so B's plank is centred on the border and A's 1 cm west of it: the same volume in global metres to within that centimetre. Each is 56 m long because it has to start and end on land at the path's height: the trench's
floor is x 248 to 264, its walk-out ramp is level with the land 20 m west of the floor (x 228) and its east rim 3 m past it, and a plank centred on the border reaches as far east as west (28 m each side, x 228 to 284). It is 3 m wide at y = 122, inside the trench's
width, 2.5 m south of the border path's tiles (y 126 to 130), so the two crossings can be walked side by side: the grey tiles (each region owns its own, and they meet at the border) and the cedar plank (the other half of which you cannot see).
The hover text on the plank, at the border, says what it is; the sign at 244, 110 names both bridges. Each plank's description names its twin.

**How it works.** `mise run seed:build` writes `artifacts/seed/region-a.oar`, `region-b.oar`, `manifest.json` and the map lab's `lab-NN.oar` and `maplab-manifest.json` (nothing is committed: the archives are build output). The regions mount `artifacts/seed` at
`/config/seed` read-only and are given `[Startup] seed_oar` (`HALCYON__STARTUP__SEED_OAR=/config/seed/region-a.oar`) only when `HALCYON_SEED` is set and not empty; `mise run grid:up`, `grid:up:metrics` and
`grid:dev` set it (and `HALCYON_SEED_DIR` to the archives' folder) unless `HALCYON_SEED=0`, in [seed-switch.sh](seed-switch.sh). A bare `docker compose up` sets neither, mounts the empty folder
[config/seed](config/seed) and starts empty regions. The region loads the archive **once, into an empty region, and never over content**: "empty" is no objects and the terrain a new region is given;
"once" is a marker file, `seed/<region UUID>.done` in the region's `/data` volume, written after the world is in the region's database. So:

- a restart does not load it again, and a region you cleared by hand stays clear;
- a region that has objects (or terrain someone edited) and no marker is left as it is, and says so in its log;
- `mise run grid:down -- -v` deletes the databases and the volumes (the markers too), so the next `grid:up` seeds again;
- an empty grid is `HALCYON_SEED=0 mise run grid:up`; to take the world out of a grid that has it, reset the grid (`grid:down -- -v`) and start it with `HALCYON_SEED=0`.

Test User owns everything and is the estate owner of a new grid (both regions' `master_avatar_uuid` is its fixed UUID). The headless viewer tests build their own scenes in code, except two fixtures that seed a region of their own with the world's archive: `SeededContentsTestBoxTests` asks for the contents test box's items, and `CrossingBridgeTests` starts two regions with both archives and walks both bridges over the border (it fails if an avatar falls at the crossing).

## What is published

On `127.0.0.1` only, unless `HALCYON_BIND=0.0.0.0`:

| Port | What |
| --- | --- |
| 8002 | login (the user server); `HALCYON_LOGIN_PORT` changes the host side |
| 9000 TCP and UDP | Test Region A: HTTP and the viewers' UDP port |
| 9001 TCP and UDP | Test Region B |
| 9002 to 9014 TCP and UDP | the map lab's regions, `region-lab-NN` at 9002 + NN - 1 (`HALCYON_REGION_LAB_NN_PORT` moves the host side) |
| 8000 | Aperture, textures and meshes |
| 8004 | The inventory service's viewer port: the inventory capabilities (AISv3). Its internal port 8005, where the regions register capabilities and the health endpoints are, is not published |
| 8009 | The grid pages: splash, terms, about, help, destinations and status, public with no token ([docs/grid-pages.md](../../docs/grid-pages.md)); `HALCYON_PAGES_PORT` changes the host side. `get_grid_info` points viewers at it, from `HALCYON_PUBLIC_HOST` |

MySQL, WHIP and Valkey are not published, nor is the admin API (below). A region advertises the address in **`HALCYON_PUBLIC_HOST`** (default `127.0.0.1`)
and the same port numbers (the inventory capability URLs it hands out use that address and port 8004), so a viewer on another machine needs `HALCYON_BIND=0.0.0.0` and `HALCYON_PUBLIC_HOST` set
to this machine's address, before you start the grid: the regions register that address in the database when they start.

## The admin API

The [admin API](../../docs/admin-api.md) is on in the user server (port 9701: log in there), Test Region A (9702), Test
Region B (9703) and the map lab's regions (9704 + NN - 1), with its tokens in the `valkey` service, so a token from the user server's login works on both regions'
typed operations (`GET /v1/process`, `POST /v1/process/alerts`, ...; there is no remote console) and a revoke is seen by all three at once. The ports are
**not published**: a container on the Compose network reaches them on the `net` service (`http://net:9701/`), and a port line
on `net` (`"127.0.0.1:9701:9701"`) publishes one to this machine. Without TLS the API is for a test grid only (the processes
say so in their logs). The developer grid (`compose.dev.yaml`) listens on `127.0.0.1:9701` to `9714` and publishes Valkey on
`127.0.0.1:6379` (`HALCYON_DEV_VALKEY_PORT` moves it). Test User has been granted no scope, so it cannot log in to the API (access follows the scopes an account was granted, not its god level;
[admin-api.md](../../docs/admin-api.md#what-a-login-gets)); to give it the `administrator` template, run the schema tool once against the
Compose database (it is the same image and credentials that made the schema):

```sh
docker compose -f deploy/compose/compose.yaml run --rm db-init-core --access-apply administrator --account "Test User" \
  --host mysql --user root --password halcyon-test-root
```

Valkey runs with `--maxmemory-policy noeviction --appendonly yes` and keeps its data in the `valkey-data` volume, so a
restart forgets no revocation ([configuration.md](../../docs/configuration.md), "[SharedStore]").

**The Valkey here is for a test grid only.** Anyone who can write to it can make an administrator token, so it asks for a
password (`--requirepass`), and it is reachable only from the Compose network (its port is not published; the developer grid
publishes it on `127.0.0.1` only). The password is a **throwaway that is in this repository**, like the other test-grid
secrets: `HALCYON_VALKEY_PASSWORD`, default `halcyon-test-valkey`, set in the environment before `up`; the processes' admin API
reads it in `HALCYON__SHAREDSTORE__CONNECTION` (`valkey:6379,password=...`, which is accepted only from the environment).
A real deployment sets its own password, from a secret, keeps `noeviction`, and keeps the server on a private network.

## Metrics (the `metrics` profile)

Off unless asked. `mise run grid:up:metrics` (or `docker compose -f deploy/compose/compose.yaml --profile metrics up --wait`) also starts
Prometheus 3 with its OTLP receiver and Grafana with Prometheus as its data source and one starter dashboard (`Halcyon overview`):
Prometheus on **9090** (`HALCYON_PROMETHEUS_PORT`) and Grafana on **3000** (`HALCYON_GRAFANA_PORT`; user `admin`, a throwaway password,
`HALCYON_GRAFANA_PASSWORD`, default `halcyon-test-grafana`), on `127.0.0.1` unless `HALCYON_BIND`. Every Halcyon service pushes its
metrics to the receiver (`HALCYON__METRICS__OTLP_ENDPOINT`; `HALCYON_METRICS_ENDPOINT=` turns it off); without the profile the push
fails quietly and costs nothing. `mise run grid:down` stops the profile's services too. The catalog, the settings and what each series
means are in [docs/metrics.md](../../docs/metrics.md); the images are pinned to a tag and a digest, and Grafana's first start can take
a couple of minutes on a busy machine (it migrates its database).

## Two copies of the inventory service behind a balancer

An optional overlay runs the inventory service as two copies behind HAProxy, the way a grid that wants it scaled would
(ADR 0032, [docs/inventory/scaling.md](../../docs/inventory/scaling.md)):

```sh
docker compose -f deploy/compose/compose.yaml -f deploy/compose/compose.inventory-scale.yaml up --wait
```

`inventoryserver` is not started; `inventoryserver-1`, `inventoryserver-2` and `inventory-lb` are, and the balancer publishes 8004
(`HALCYON_INVENTORY_PORT` changes the host side). [docs/containers.md](../../docs/containers.md) describes it.

## Behind a TLS proxy, with a public hostname (optional)

By default the grid is plain HTTP on 127.0.0.1: no certificate authority will issue a certificate for that, and Firestorm rejects a self-signed one. With two public DNS names, an
overlay puts **one proxy tier, Caddy on port 443,** in front of every viewer-facing HTTP listener, with automatic certificates (ADR 0030):

```sh
HALCYON_PUBLIC_HOST=grid.example.org HALCYON_REGION_HOST=sim.example.org HALCYON_REGION_IP=203.0.113.10 HALCYON_BIND=0.0.0.0 \
  docker compose -f deploy/compose/compose.yaml -f deploy/compose/compose.tls.yaml up --wait
```

Without the overlay nothing changes. **Two names, both required, neither made from the other** (the overlay will not start without them): the grid's, `HALCYON_PUBLIC_HOST`, and the
regions', `HALCYON_REGION_HOST`. Routes are by host and path prefix:

| Host | Prefix | Listener |
| --- | --- | --- |
| the grid's | `/login` (and `/get_grid_info`) | the user server: the login URI to give a viewer is `https://grid.example.org/login` |
| the grid's | `/aperture`, `/inventory` | Aperture; the inventory service's viewer port |
| the grid's | none | the grid pages |
| the regions' | `/region-a`, `/region-b`, `/region-lab-01` on | one route per region **process**, never per region: moving a region to another process changes no route |

The regions have a host of their own because a script can serve HTML from a region's address, and cookies are scoped by host, not port ([docs/security.md](../../docs/security.md)).

- **DNS records.** Two A (or AAAA) records, one per name, at the machine that runs the proxy. `HALCYON_REGION_IP` is where viewers send UDP (the regions' `outside_ip`): an IPv4 address, the address the
  regions' name resolves to from outside (behind a NAT, the address the router forwards from), or a DNS name that has exactly one IPv4 address (each region looks it up when it registers with the grid server, and does not start otherwise). Open 443 (TCP) and the regions' UDP ports (9000 and 9001) in the firewall.
- **Certificates.** Caddy gets one certificate per name by itself (ACME HTTP-01 or TLS-ALPN-01, which need **443 reachable from the internet**; no wildcard). `HALCYON_TLS` set to an email
  address gives the ACME account a contact for expiry notices. **Where 443 is not reachable**, use DNS-01: a Caddy image with your DNS provider's module, and `tls { dns <provider> ... }`
  in your own copy of the table; the provider's token is a secret that belongs in a file or an environment variable of your own, not in this repository. The certificates and the ACME
  account key are in the `proxy-data` volume and nowhere else: never in the repository, an image, `/config` or a log, and the proxy writes no access log (a capability URL is a bearer secret).
- **The routing table is generated.** `config/proxy/Caddyfile` is written by the same code as `halcyon-admin grid init --tls caddy` (a test fails if it is edited by hand); every process's
  `public_url` is the host and prefix of a route in it.
- **The hairpin.** Server-to-server calls to a region are `http://<its host name>:<port>`; with a public name they would leave for the public address, which publishes no plain port. So the regions'
  own host stays `127.0.0.1` here, nothing in the grid connects to either public name, and `HALCYON_REGION_IP` is where viewers go for UDP (a name there is only looked up, by each region at its registration).
- **What is published.** 443 and the regions' UDP ports; no plain TCP viewer port. The user server believes `X-Forwarded-For` from the proxy's one fixed address on the `edge` network
  (default `172.30.91.0/28`, the proxy at `.3`) and from nothing else.
- **UDP is not covered.** The viewer's circuit (chat, instant messages, movement) is not encrypted in any viewer, and the calls from one Halcyon process to another stay plain HTTP on the
  private network.
- **Firestorm** needs nothing for a real certificate. `HALCYON_TLS=internal` (Caddy's own authority; the automated tests use it) gives a certificate no viewer trusts: Firestorm refuses it unless
  you turn on its `NoVerifySSLCert` debug setting, which turns every certificate check off.
- Variables and the limits (it does not combine with the other overlays): the header of `compose.tls.yaml`. `mise run test:containers:tls` runs `TlsComposeTests` against it
  ([docs/containers.md](../../docs/containers.md#running-with-a-public-hostname-the-proxy-tier-tls) has the rest, [docs/scaling.md](../../docs/scaling.md#the-proxy-tier) the shapes that keep the tier redundant).

## Instant messages on a resident's phone (optional)

> **Experimental, and potentially incomplete.** The phone bridge is built and tested but shelved for later design work: it may change shape, lose pieces or be removed, and a grid should not rely on it yet. Group instant messages and the mirror of in-world messages to the phone are not built, the announcement checks (ejabberd on MySQL, TLS, Kubernetes, a real phone) were not done, and it is exclusive with the built-in offline message service.

The bridge image is not part of `mise run images:build` (it is experimental and not a release image): build it first with `mise run images:build:imbridge` (`docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge`).

An overlay runs an XMPP server (ejabberd) and the instant-message bridge (`halcyon-imbridge`), so a resident can exchange in-world IMs with their avatar from a phone app ([docs/in-world-messaging.md](../../docs/in-world-messaging.md)):

```sh
docker compose -f deploy/compose/compose.yaml -f deploy/compose/compose.phone.yaml up --wait
```

**The bridge and the built-in offline message service are exclusive on a grid** (ADR messaging/0001 Amendment 5): a region cannot use `OfflineMessageService` and `OfflineMessageURL` together, and the bridge does not use the service. With this overlay the regions send their offline IMs to the bridge, and **the `offlinemessages` service is not run** (the overlay puts it in a profile nothing enables; `docker compose -f deploy/compose/compose.yaml -f deploy/compose/compose.phone.yaml config` shows none). The bridge has no offline upstream here (`offline_upstream = "none"`, [config/imbridge/imbridge.toml](config/imbridge/imbridge.toml)), so **an IM for a resident who is not logged in and has no linked phone is not stored**: the sender sees "Message not saved"; one for a linked avatar is sent to the phone. A grid that wants offline IMs kept runs its own store that speaks the legacy offline protocol and sets `offline_upstream = "legacy"` and `offline_upstream_url` (docs/in-world-messaging.md section 12.4, "Your own store"). Every password and key in the overlay is a throwaway for a test grid; the header of [compose.phone.yaml](compose.phone.yaml) lists what is published and what a real grid changes. It does not combine with `compose.dev.yaml`.

## Settings you may change

Set them in the environment or in a `.env` file beside `compose.yaml`.

| Variable | Default | What |
| --- | --- | --- |
| `HALCYON_PUBLIC_HOST` | `127.0.0.1` | The address regions advertise to viewers. With the TLS overlay: the grid's DNS name (required), with `HALCYON_REGION_HOST` and `HALCYON_REGION_IP`, above. |
| `HALCYON_BIND` | `127.0.0.1` | The host address the ports are published on. |
| `HALCYON_LOGIN_PORT` | `8002` | The host port of the login. |
| `HALCYON_APERTURE_PORT`, `HALCYON_INVENTORY_PORT`, `HALCYON_REGION_A_PORT`, `HALCYON_REGION_B_PORT`, `HALCYON_REGION_LAB_NN_PORT` | `8000`, `8004`, `9000`, `9001`, `9002` on | The host port of Aperture, the inventory service's viewer port, the two regions and each map lab region (TCP and UDP). The grid still advertises 9000, 9001 and 8004, so moving them is for a client that is told the ports (the tests that run beside a developer's grid), not for a viewer. |
| `HALCYON_REGISTRY`, `HALCYON_TAG` | `ghcr.io/halcyongrid`, `dev` | Which images to run. |
| `HALCYON_REGION_GRACE` | `60s` | How long a region has to stop before it is killed. |
| `MYSQL_ROOT_PASSWORD`, `HALCYON_DB_PASSWORD` | throwaways | MySQL's root and the account Halcyon runs as. Set before the first `up`: MySQL keeps the first ones in its volume. |
| `HALCYON_TEST_PASSWORD` | `password` | The password of the Test User account. |
| `HALCYON_SEED`, `HALCYON_SEED_DIR` | unset, `./config/seed` | The seed world ([above](#the-test-world)): with `HALCYON_SEED` set and not empty each region loads its archive from `HALCYON_SEED_DIR` (`artifacts/seed`) once. The mise tasks set both unless `HALCYON_SEED=0`; set by hand, anything not empty seeds, `0` included. |
| `HALCYON_GRID_KEY` | a public test string (`halcyon-test-grid-key`) | The key the grid servers and simulators share: **the grid's root secret** (whoever holds it can log in as any avatar and rez any object in any region). The default is for this test grid only; set a long random one (`openssl rand -hex 32`) for anything else. A process with no key, an empty one or `null` does not start. |
| `HALCYON_APERTURE_TOKEN` | a throwaway | The token between the simulators and Aperture. |
| `HALCYON_INVENTORY_TOKEN` | a throwaway | The token between the simulators and the inventory service. |
| `HALCYON_ALLOW_TEST_TOKENS` | `false` | Whether the services waive their token quality check (`allow_test_token`). Off by default: the throwaway tokens above are 24 characters or more and pass the strict check, so the grid starts without the waiver, and a weak token of your own (shorter than 24 characters, or one character repeated) is refused at start-up. Set `true` only for a throwaway that does not pass; a service then logs a warning at every start saying so. Never on a real grid. |
| `HALCYON_OFFLINE_TOKEN` | a throwaway | The token between the simulators and the offline message service (port 8008, internal: not published). |
| `HALCYON_PAGES_TOKEN` | a throwaway | The grid pages process's token, which the service host requires and which guards only `GET /gridpages/v1/service`; the pages themselves are public. |
| `HALCYON_ACCOUNT_SERVICE_TOKEN` | a throwaway | The secret of the account service channel (`POST /account-service/v1/*` on the user server's port, ADR 0051), set on the user server and on the grid pages, which must hold the same value. Sign-up stays off until a mode is set (`halcyon-admin grid set-sign-up`); the channel itself only says which modes are in force. At least 32 characters. |
| `HALCYON_TWO_FACTOR_KEY` | none (empty) | The key that seals the two-factor keys the user server stores (ADR 0051): 64 hexadecimal characters, set on the user server only. It has no default on purpose: two-factor login is off, and the test grid never seals anything under a published key. To try it, set this (`openssl rand -hex 32`) and `HALCYON__TWOFACTOR__ENABLED=true` on the user server; with the switch on and no key the user server does not start. |
| `HALCYON_PAGES_PORT` | `8009` | The host port of the grid pages. The grid still advertises 8009 in `get_grid_info`, so moving it is for a client that is told the port. |

The WHIP server's password is in `config/whip/whip.cfg`; WHIP reads its configuration only from that file.

## How it is put together

- **One network namespace for the Halcyon processes.** The grid servers call a region back at the address it advertises
  to viewers, and a region reaches its Aperture there. With 127.0.0.1 as that address, containers on separate networks
  could not reach each other, so the nine Halcyon containers join the network of one small `net` container (Kubernetes'
  pause container, the same trick a pod uses) and meet on `127.0.0.1`, as the processes of one machine would. `net` is
  also the only door: it publishes the ports above. MySQL, WHIP and Valkey are on the ordinary Compose network and found by name.
- **Start-up order** is `depends_on` with health: MySQL and Valkey (which the user server and the regions wait for: their admin API will not start without its token store), then `db-init-core` and `db-init-rdb` (`hc-database --init
  --if-empty --upgrade-existing`: an empty database is created, one that has tables is upgraded to what the images need, so a volume kept from an older checkout starts), then the user server, the grid server (and WHIP), the
  messaging server, Aperture, the inventory service and the offline message service (each needs only the schema, so Compose starts them with the others), and the two regions (which wait for Aperture and the inventory service and not for the offline service: a region starts without it, and its module copes with it being away). No probe looks at a dependency; the order is Compose's.
- **Read-only root filesystems.** Every Halcyon container runs with `read_only: true`, `/tmp` as a tmpfs, `/config`
  mounted read-only from [config/](config/) and `/data` a named volume. Nothing is written anywhere else.
- **Configuration.** The simulator reads `config/simulator/Halcyon.toml` on top of the sample that ships in the image
  (`-config_master`), and each region is a file in `config/regions/`. Secrets and per-region values are
  `HALCYON__SECTION__KEY` environment variables. The grid servers' XML files stay XML (ADR 0018); a value that starts with
  `$` in them is read from the environment variable of that name, so the connection string and the key are in the
  compose file's environment and not in the XML.
- **The limited MySQL account.** `config/mysql/10-halcyon-user.sh` creates the account Halcyon runs as (`SELECT, INSERT,
  UPDATE, DELETE` on the two databases) the first time MySQL starts. The databases are created by `db-init-*` as root,
  because the core schema's trigger needs `SUPER` ([docs/database.md](../../docs/database.md)).
- **The user server's console** runs with `TERM=dumb`, which gives it the plain line-by-line console: the cursor-moving
  one needs a real terminal at the other end, and a container with nobody attached has none.

## Two Aperture instances behind a load balancer (optional)

`compose.aperture-scale.yaml` is an overlay that is not part of the default grid: a second Aperture (`aperture-2`, port 8007),
an HAProxy (`aperture-balancer`, port 8010) that sends each capability to one instance, and the regions told to hand viewers
the balancer's address, send every control call to both instances and re-send their registrations every 60 seconds
(`HALCYON_APERTURE_RESYNC_SECONDS`). Use both files, the overlay last:

```sh
docker compose -f deploy/compose/compose.yaml -f deploy/compose/compose.aperture-scale.yaml up --wait
```

Its host ports are `HALCYON_APERTURE_LB_PORT` (8010) and `HALCYON_APERTURE_2_PORT` (8007). Why it works, the routing rule and
what a load balancer in front of Aperture must do: [docs/aperture/README.md](../../docs/aperture/README.md#running-several-aperture-instances).
It is for the image-based grid; the developer grid overlay does not combine with it.

## Running it from your build output

To work on the code with a grid running, use the developer grid, an overlay on this file that runs the services from
`artifacts/bin` and restarts them when you build: `mise run grid:dev`, [docs/developing.md](../../docs/developing.md).

## Checking it

`mise run test:containers` builds the images and the seed world, runs this compose file under a project name of its own, checks every
service is healthy, both regions are in the grid database and answer their three health endpoints, makes an account on
the console, logs it in, reads its inventory through the AISv3 capability the login's seed offers on port 8004, stops a region and checks it exited 0 inside its grace period, and takes everything down.
`SeededGridTests` brings the grid up with the seed world and checks the objects in `halcyon_rdb` against `artifacts/seed/manifest.json`, that they are Test User's, that a restart does not load the archive again and
that a region with content and no marker is not seeded over; a grid without it holds no objects.
It needs ports 8000, 8002, 8004 and 9000 to 9014 on 127.0.0.1 free, so stop this grid first.
`ApertureScaleTests` does the same for the two-instance overlay above, in a project of its own with every published port
moved (18000 to 18010, 19000, 19001, 19010 to 19018), so it can run beside a grid you have up.
