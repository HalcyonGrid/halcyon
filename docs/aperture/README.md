# Aperture

Aperture is the HTTP server that sends textures and meshes to viewers. Each region server host runs one, on port 8000 by
default. The simulator tells it which capabilities (one per avatar) to serve, pauses and resumes them around a region
crossing and applies the viewer's bandwidth slider; Aperture reads the assets through [Chattel](../../InWorldz/Chattel/README.md)
from your WHIP server and sends them, with HTTP ranges, at the speed the slider allows.

It is part of Halcyon: `InWorldz/Halcyon.Aperture`, producing an executable called `aperture`, versioned and shipped with
Halcyon, one process per region server host. It replaces the C++ Aperture (`HalcyonGrid/aperture`), which is retired
([ADR 0027](../adr/0027-aperture-in-csharp-from-f-stop.md)); it was imported from the C# re-implementation
[f-stop](https://github.com/kf6kjg/f-stop), with its history. The wire protocol is unchanged, so an unmodified simulator
works with it. [api.md](api.md) is the protocol, and lists the few places it differs from the C++ server.

## Where it runs

On every host that runs region simulators. The simulator contacts Aperture at *its own region's host name* and Aperture's
port (`caps.HostName` and `aperture_server_port`), and viewers are handed URLs on that host, so a viewer must be able to
reach the port (open it in the host's firewall) and the simulator must be able to reach it too. One Aperture serves all the
regions of the host.

It needs the shared ASP.NET Core runtime of .NET 11 (the same one the simulator needs). It reads from WHIP and, if you
ask, keeps what it has read in a folder.

## Starting it

```sh
dotnet aperture.dll -config=/path/to/aperture.toml     # or ./aperture, the executable beside it
```

The files are beside `Halcyon.dll` in a release (and in `artifacts/bin/Halcyon/debug/` in a build). Switches:

| Switch | Meaning |
| --- | --- |
| `-config=PATH` | The configuration file. Default: `aperture.toml` beside the executable (the old name, `-inifile`, still works, and an `aperture.ini` is read when there is no `aperture.toml`; convert it with `Halcyon --convert-config aperture.ini`). |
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
| `Type` | | `WHIP`. (`CF`, Cloud Files, is no longer supported: such a section is skipped with a warning.) |
| `Host` | | The WHIP server's host name or IP address. |
| `Port` | `32700` | Its port. |
| `Password` | `changeme` | Its password. |

## Moving from the C++ Aperture

Replace `aperture.exe` with the `aperture` of this release and keep its place and its port. **For this release only**, if
there is no `aperture.toml` and an `aperture.cfg` is beside the executable, Aperture reads the old file and logs a warning
that tells you to move to the new one. Do the move; the next release will not read `aperture.cfg`.

| `aperture.cfg` | `aperture.toml` |
| --- | --- |
| `http_listen_port = 8000` | `[Server] Port = 8000` |
| `caps_token = 2960079` | `[Server] AdminToken = "2960079"` |
| `whip_url = whip://PASSWORD@HOST:32700` | `[AssetsRead] Servers = "AssetWHIP1"`, and a section `[AssetWHIP1]` with `Type = "WHIP"`, `Host = "HOST"`, `Port = 32700`, `Password = "PASSWORD"` |
| `cache_size = N` (bytes, in memory) | no equivalent: Aperture has no memory cache. `[AssetsRead] CachePath` keeps what it reads in a folder on disk, which is not limited in size. The old setting is read and ignored, with a warning. |
| `debug = true` | the log level: edit `app.config`'s log4net `root` level to `DEBUG`, or pass `-logconfig`. (The old file's `debug` still works while the old file is read.) |
| `enable_whip`, `enable_cloudfiles`, `cf_*` | Cloud Files is gone. Assets must be on WHIP. These keys are ignored, with one warning that lists them. |

A grid that kept its assets in Rackspace Cloud Files and served them through Aperture has to move them to WHIP first.
No known grid does.

## Pointing the simulator at it

In the simulator's `Halcyon.toml`, `[Startup]`:

```toml
[Startup]
aperture_server_port = 8000                  # the Port in aperture.toml; 8000 when left out
aperture_server_caps_token = "2960079"       # the AdminToken in aperture.toml; required
```

Aperture is mandatory (ADR 0027, amendment of 2026-11-16): the simulator serves no textures or meshes itself, and does
not start when `aperture_server_caps_token` is not set. The old `use_aperture_server` switch is gone; a file that still
has it starts, with a warning that the key is ignored. If Aperture is down when an avatar arrives, the simulator logs it
and the avatar gets no `GetTexture`, `GetMesh` or `ViewerAsset` capability (there is no fallback).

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
