# Aperture

Aperture is the HTTP server that sends textures and meshes to viewers. Each region server host runs one, on port 8000 by default. The simulator tells it which capabilities (one per avatar) to serve, and pauses and resumes them around a region crossing; Aperture reads the assets through [Chattel](../../src/Chattel/README.md) from your WHIP server and sends them, with HTTP ranges, as fast as the network allows, or within the one limit you give it ([below](#limiting-what-it-sends)). The viewer's bandwidth setting does not slow it: that setting is for the viewer's UDP circuit ([ADR aperture/0001](adr/0001-downloads-share-one-limit-per-process-not-the-viewers-setting.md)).

It is part of Halcyon: `src/Halcyon.Aperture`, producing an executable called `aperture`, versioned and shipped with
Halcyon, one process per region server host. The C++ Aperture (`HalcyonGrid/aperture`) is retired
([ADR 0027](../adr/0027-aperture-in-csharp-from-f-stop.md)); this one comes from the C# re-implementation
[f-stop](https://github.com/kf6kjg/f-stop), with its history. The wire protocol is the C++ server's, so an unmodified simulator
works with it. [api.md](api.md) is the protocol, and lists the few places it differs from the C++ server.

## Where it runs

On every host that runs region simulators. The simulator contacts Aperture at *its own region's host name* and Aperture's
port (`caps.HostName` and `aperture_server_port`), and viewers are handed URLs on that host, so a viewer must be able to
reach the port (open it in the host's firewall) and the simulator must be able to reach it too. One Aperture serves all the
regions of the host. A grid that needs more than one can run several behind a load balancer
([below](#running-several-aperture-instances)).

It needs the shared ASP.NET Core runtime of .NET 11 (the same one the simulator needs). It reads from WHIP and, if you
ask, keeps what it has read in a folder.

## Starting it

```sh
dotnet aperture.dll -config=/path/to/aperture.toml     # or ./aperture, the executable beside it
```

The files are beside `Halcyon.dll` in a release (and in `artifacts/bin/Halcyon/debug/` in a build). Switches:

| Switch | Meaning |
| --- | --- |
| `-config=PATH` | The configuration file. Default: `aperture.toml` beside the executable (the old name, `-inifile`, is accepted, and an `aperture.ini` is read when there is no `aperture.toml`; convert it with `Halcyon --convert-config aperture.ini`). |
| `-logconfig=PATH` | A log4net configuration file in place of the built-in one (log to the console and to `aperture.log` beside the executable). |
| `-pidfile=PATH` | Where to write the process ID and state, as the simulator's switch does. |

Aperture stops on Ctrl-C and on SIGTERM. If the WHIP server is not up when it starts, it says so and tries again every five
seconds until it is.

## Configuration: aperture.toml

Copy `bin/aperture.sample.toml` to `aperture.toml` and edit it. The format is TOML, as `Halcyon.toml`'s is ([moving from INI](../configuration-migration.md)): text in quotes, numbers and `true`/`false` without.

### [Server]

| Key | Default | Meaning |
| --- | --- | --- |
| `Address` | `*` | The address to listen on: an IP address (IPv4 or IPv6), a host name, or `*` for every address. |
| `Port` | `8000` | The port. The simulator's `aperture_server_port` must match. |
| `AdminToken` | none: **required** | The token the simulator sends with every control request. It must be the simulator's `aperture_server_caps_token`. Anyone who knows it can change what Aperture serves. Aperture will not start without one. |
| `MaxSendBytesPerSecond` | `0`: no limit | The most this process sends to all viewers together, in bytes per second, shared equally between the viewers sending ([below](#limiting-what-it-sends)). `0`, or leaving it out, is no limit. A value that is not a whole number of 0 or more stops Aperture at start-up with a message that names the setting. |
| `AllowedAssetTypes` | `0, 1, 3, 5, 13, 20, 21, 49, 56, 57, 58, 59` | The asset types Aperture will send: texture, sound, landmark, clothing, body part, animation, gesture, mesh, settings, material and glTF (what viewers fetch through `ViewerAsset`, see [api.md](api.md)). `12` and `18` (TGA images) and `19` (JPEG images) can be added; listing fewer narrows it (`0, 49` is the old texture-and-mesh Aperture). Scripts, notecards and the other types whose access needs an inventory permission check are never sent, whatever is listed. |

### [Cache]

| Key | Default | Meaning |
| --- | --- | --- |
| `NegativeCacheItemLifetimeSeconds` | `120` | How long an asset found to be of a type that is not sent is remembered, so that asking again does not read it again. `0` turns this off. |

### [AssetsRead]

| Key | Default | Meaning |
| --- | --- | --- |
| `CachePath` | empty: no cache | A folder where assets read from the asset servers are kept, so the next request is served from disk. Created if needed. It is not limited in size. With a `CachePath` and no servers, Aperture serves what is in the folder (useful for tests). |
| `Servers` | empty | Names of the sections that describe asset servers. `A, B` tries A, then B if A does not have the asset; `A & B` asks both at once. |

Each server is a section of its own, named in `Servers`:

| Key | Default | Meaning |
| --- | --- | --- |
| `Type` | | `WHIP`. (`CF`, Cloud Files, is not supported: such a section is skipped with a warning.) |
| `Host` | | The WHIP server's host name or IP address. |
| `Port` | `32700` | Its port. |
| `Password` | `changeme` | Its password. |

## Limiting what it sends

With no limit, Aperture writes each reply straight out and TCP paces it: a viewer on a slow connection slows only its own downloads. Most grids want no limit. Two want one:

- **A grid hosted on a home connection**, or any connection whose upload is small: downloads after a teleport into a busy region can fill the upload and crowd out the live UDP traffic of the regions on the same connection (movement, chat, object updates). Set `MaxSendBytesPerSecond` **below the upload speed**, leaving room for that live traffic. For example, on a 40 Mbit/s upload (5,000,000 bytes per second) with regions on the same line, 2,500,000 leaves half for the regions.
- **A busy event on a limited connection**: with a limit, one arrival cannot take everything; each viewer sending at the moment gets a fair share.
- **Not too small.** A viewer gives up on a request after about 60 s and asks again from the start, so a limit that leaves each viewer sending less than its open requests need in that time makes downloads fail. Keep each viewer's share at a few hundred kilobytes a second or more.

```toml
[Server]
MaxSendBytesPerSecond = 2500000     # bytes per second for this process; 0 or left out: no limit
```

How it is shared: round-robin between the capabilities (one per avatar) that are sending at that moment, so each viewer gets an equal share; within a viewer's share, its oldest reply goes first, so a reply waits only for the bytes of that viewer's replies that came before it, and a large texture is not held back by the small meshes the viewer asks for after it. A viewer that cannot take its share leaves it to the others, so the whole limit is used whenever there is something to send. Replies go out in pieces of at most 16 KiB, in turn. A viewer that stops reading holds up only its own reply, and one that disconnects gives its turn back at once. Sharing cannot shorten the total: a region's downloads still take the bytes to send divided by the limit.

**The limit is per Aperture process.** With several instances behind a balancer, each has its own, and the grid sends up to the limit times the number of instances; divide what the connection can spare between them.

The control routes `LIMIT` and `ADDCAP`'s bandwidth are checked and answered with `200` or `400` and change nothing: a region of the previous minor sends them during a rolling upgrade. Both are removed in 11.0 ([api.md](api.md#control-routes)).

## Moving from the C++ Aperture

Replace `aperture.exe` with the `aperture` of this release and keep its place and its port. **Until 11.0** (every 10.x release does this), if
there is no `aperture.toml` and an `aperture.cfg` is beside the executable, Aperture reads the old file and logs a warning
that tells you to move to the new one. Do the move; 11.0 will not read `aperture.cfg`.

| `aperture.cfg` | `aperture.toml` |
| --- | --- |
| `http_listen_port = 8000` | `[Server] Port = 8000` |
| `caps_token = 2960079` | `[Server] AdminToken = "2960079"` |
| `whip_url = whip://PASSWORD@HOST:32700` | `[AssetsRead] Servers = "AssetWHIP1"`, and a section `[AssetWHIP1]` with `Type = "WHIP"`, `Host = "HOST"`, `Port = 32700`, `Password = "PASSWORD"` |
| `cache_size = N` (bytes, in memory) | no equivalent: Aperture has no memory cache. `[AssetsRead] CachePath` keeps what it reads in a folder on disk, which is not limited in size. The old setting is read and ignored, with a warning. |
| `debug = true` | the log level: edit `app.config`'s log4net `root` level to `DEBUG`, or pass `-logconfig`. (The old file's `debug` still works while the old file is read.) |
| `enable_whip`, `enable_cloudfiles`, `cf_*` | Cloud Files is not supported. Assets must be on WHIP. These keys are ignored, with one warning that lists them. |

A grid that kept its assets in Rackspace Cloud Files and served them through Aperture has to move them to WHIP first.
No known grid does.

## Pointing the simulator at it

In the simulator's `Halcyon.toml`, `[Startup]`:

```toml
[Startup]
aperture_server_port = 8000                  # the Port in aperture.toml; 8000 when left out
aperture_server_caps_token = "2960079"       # the AdminToken in aperture.toml; required
```

Aperture is mandatory (ADR 0027): the simulator serves no textures or meshes itself, and does
not start when `aperture_server_caps_token` is not set. A `use_aperture_server` setting is ignored, with a warning. If no Aperture answers when an avatar arrives, the simulator tries
for about two seconds (a few tries with a short pause between them), then logs an error and **refuses the login** with the
message "This grid's asset service is unavailable. Please try again later." (ADR 0027: there is no
degraded login and no UDP asset fallback; start Aperture and the next login works).

The simulator also re-sends what it has told Aperture (every registered avatar's capability and pause state) every 60 seconds (`aperture_server_resync_seconds`), so an Aperture that was restarted serves the avatars who are logged in again within a minute, instead of answering 404 to their textures until they log out and in.

## Running several Aperture instances

One Aperture is enough for most grids. A region server host with many avatars, or a grid that wants a spare, can run
several instances behind a load balancer (HAProxy, nginx, a cloud load balancer). Nothing changes unless you ask: with
none of the settings below the simulator talks to the one Aperture on its own host, exactly as before.

### What is stateful

Aperture keeps, per capability and in memory, whether it is registered and whether it is **paused** (held during a region crossing), and, with a [send limit](#limiting-what-it-sends), the turns of the replies waiting to send. It keeps nothing else: assets come from WHIP or the disk cache, which any instance can read. So an instance that restarts forgets every capability, and an instance knows only the capabilities the simulator has told it about. Scaling out therefore needs three things, the three settings in the simulator's `[Startup]` ([configuration.md](../configuration.md)):

```toml
[Startup]
aperture_server_url = "https://assets.example.com"        # what viewers are handed; default: this host and aperture_server_port
aperture_server_control_urls = ["http://10.0.0.5:8000", "http://10.0.0.6:8000"]   # every instance; default: the one on this host
aperture_server_resync_seconds = 60                       # how often the region re-sends its capabilities; 0 = never
```

1. **`aperture_server_url`** is the public base URL in the capability URLs viewers receive: the load balancer's address.
   The capability URL is always `{aperture_server_url}/CAPS/HTT/{capability}`. A trailing slash on the setting is
   dropped; it must be an absolute `http` or `https` URL with no query, fragment or user name, or the simulator does not
   start. Left out, it is `http://{region host}:{aperture_server_port}`, as before.
2. **`aperture_server_control_urls`** lists the base address of **every** instance (a TOML list, or one string with
   commas; the same validation). The simulator sends each control verb (`ADDCAP`, `REMCAP`, `PAUSE`, `RESUME`) to
   all of them, directly and never through the load balancer. At login a capability is offered to the viewer when at
   least one instance acknowledged `ADDCAP`; an instance that failed is logged (one line per instance per 30 seconds,
   never the token) and brought up to date by the re-sync. `PAUSE`, `RESUME` and `REMCAP` are queued and sent in
   the background, in order, so the scene never waits for an instance. Left out, the list is the one Aperture on the
   region's host.
3. **`aperture_server_resync_seconds`** (default 60, `0` = off) makes the simulator re-send, to every instance, `ADDCAP`
   for each avatar it has registered, and `PAUSE` if the avatar is paused. `ADDCAP` is idempotent, so an instance that has everything is
   unchanged; one that was restarted learns the capabilities within one interval. A capability the simulator has
   removed is never re-sent: removal and re-sync go through the same ordered queue per capability. The pass walks the
   avatars four at a time and never overlaps itself, so a region with hundreds of avatars sends a steady trickle, not
   a burst, and an instance that is down costs one timeout and is then skipped for 15 seconds.

The instances need not be on the simulator's host (the control URLs are real addresses). All of them must have the
`AdminToken` the simulator is configured with and read assets from the same WHIP servers. An avatar's capability is
registered with the instances listed when the avatar logs in, so after adding an instance to the list restart the
simulator (avatars already logged in will not be re-registered with the new one).

### The routing rule

**The load balancer must send every request for one capability to the same instance.** Each instance shares its own [send limit](#limiting-what-it-sends) between the avatars sending through it; an avatar whose requests spread over the instances would take a share of each, more than the others get. The rule is *a consistent hash of the capability in the URL path, `/CAPS/HTT/{capability}`, and not of the
query*, which carries the asset ID and differs on every request. Three things to get right:

- Hash the **path without the query**. A balancer that hashes the whole URI spreads one avatar over every instance.
- Hash the capability and **not the slash after it**: Firestorm sends `/CAPS/HTT/{capability}/?texture_id=...` and Cool VL
  Viewer sends `/CAPS/HTT/{capability}?texture_id=...`.
- Use a **consistent** hash, so that when an instance leaves or joins only its share of the capabilities moves. A
  capability that moves is not lost: every instance has every capability (the simulator sends each verb to all of them),
  so the instance it moves to serves it.

HAProxy, which the overlay below uses:

```text
backend aperture
    balance hash path,field(4,/)
    hash-type consistent
    option httpchk
    http-check send meth GET uri /health/ready
    http-check expect status 200
    default-server check inter 2s fall 2 rise 2
    server aperture1 10.0.0.5:8000
    server aperture2 10.0.0.6:8000
```

`path` is the path without the query and `field(4,/)` its fourth `/`-separated piece, the capability, with or without the
trailing slash. (HAProxy's plain `balance uri` also leaves the query out, but it hashes the trailing slash, which sends the
two spellings of one capability to different instances; this was checked, see the ADR 0027 amendment.) With another
balancer, use its consistent hash on the capability piece of the path, and test it: send requests for one capability with
different queries and check that the same instance answers each (`ApertureScaleTests` does this, below). A viewer sends
nothing else that identifies it, so there is no session or cookie to keep.

### Health checking

Poll **`GET /health/ready`** on each instance's own port. It is the endpoint every Halcyon process has
([containers.md](../containers.md)): `200` with `{"status":"Healthy"}` once the instance is listening and not shutting
down, `503` while it stops. It looks at nothing outside the process, so a WHIP outage does not take instances out of
rotation. Take an instance out after a couple of failures and put it back after a couple of good answers. A restarted
instance is ready before the simulator has re-registered its avatars, and answers `404` for them until the next re-sync
(at most `aperture_server_resync_seconds`; a viewer retries a failed request). `/CAPS/HTT/TEST` (answers `OK`) also
works as a plain liveness probe.

### Trying it in Compose

`deploy/compose/compose.aperture-scale.yaml` is an optional overlay on the Compose test grid: a second Aperture
(`aperture-2`, port 8007), an HAProxy (`aperture-balancer`, port 8010) in front of both, and the regions configured with
the three settings. It is not part of the default grid:

```sh
docker compose -f deploy/compose/compose.yaml -f deploy/compose/compose.aperture-scale.yaml up --wait
```

The balancer adds an `X-Aperture-Instance` header (`aperture1` or `aperture2`) to every answer, so you can see where a
request went, and answers `/lb-health` itself (200 while an instance is up). `mise run test:containers` includes
`ApertureScaleTests`, which brings the overlay up under a project name of its own with every host port moved, and proves
that one capability's requests (with and without the slash, other assets, ranges) always reach one instance while other
capabilities reach the other; that a viewer's Range request works through the balancer; and that with a capability's
instance stopped the other serves it, and after the instance is started again (knowing nothing) the re-sync gives it the
capability back.

## Running it as a service

Aperture is an ordinary console program that logs to the console and to `aperture.log`, and stops on SIGTERM.

**Linux (systemd).** Save as `/etc/systemd/system/halcyon-aperture.service`, adjusting the paths and user, then
`systemctl enable --now halcyon-aperture`:

```ini
[Unit]
Description=Halcyon Aperture (textures and meshes)
After=network.target

[Service]
User=halcyon
WorkingDirectory=/opt/halcyon
ExecStart=/opt/halcyon/aperture -config=/opt/halcyon/aperture.toml
Restart=on-failure

[Install]
WantedBy=multi-user.target
```

Put it after your WHIP server if they share a host (`After=whip.service`); it will wait for WHIP anyway.

**Windows.** Aperture does not host itself as a Windows service (it has not been run on Windows on this branch yet), so run
it from the Task Scheduler: a task with the trigger *At startup*, the action `aperture.exe -config=C:\Halcyon\aperture.toml`
with *Start in* set to the Halcyon folder, run whether or not a user is logged on, with *Restart on failure* ticked.

## Logs

`aperture.log` beside the executable (50 MB, rolled once), and the console. At `INFO` it says what it read, what it listens
on, and every problem with a request (`WARN`): a wrong token, an unknown capability, a request for the wrong kind of asset,
a malformed range.
