# Setting up a grid

For grid operators. `halcyon-admin grid init` turns a handful of answers into a working grid: the database and its schemas, a limited database account, the first administrator,
the configuration of every process, the secrets they share (generated, never printed), and, if you ask, a Compose project or systemd units. The decisions are in
[ADR 0020](adr/0020-first-party-grid-setup.md) (point 5), [ADR 0033](adr/0033-halcyon-is-a-complete-grid-without-the-website-toolkit.md) (the processes of a grid) and
[ADR 0034](adr/0034-grid-shared-state-store.md) (the shared store); [admin-cli.md](admin-cli.md) is the client's reference.

> [!TIP]
> For a walk-through, with each way of running a grid and each option on a page of its own, start with the guides: [Setting up a new grid](guides/new-grid/README.md). This page is the reference they link to.

## What you bring

- **A MySQL 8.4 server** that `grid init` can reach, and an account on it that may create databases, create accounts and grant (`root`, for a new server). MariaDB is refused
  ([database.md](database.md)). Halcyon does not run your database: `grid init` creates the schemas and the limited account in the one you have. (A container is three lines:
  `docker run -d --name halcyon-mysql -e MYSQL_ROOT_PASSWORD=... -p 127.0.0.1:3306:3306 mysql:8.4`.)
- **A WHIP asset server** ([the one Halcyon uses](https://github.com/HalcyonGrid/whip-server), its address and password). Halcyon does not run one either ([scaling.md](scaling.md), "WHIP").
- **The processes**: the images of [containers.md](containers.md) (`--emit compose`), or the release archive unpacked on the machine (`--emit systemd`; see "What the archive holds" below).
- `halcyon-admin` itself (`mise run admin -- grid init ...` from a checkout, the release archive, or the `halcyon-tools` image).

## One command

```sh
export HALCYON_INIT_DATABASE_ADMIN_PASSWORD='...'      # the MySQL administrator's password; never stored
export HALCYON_INIT_ADMIN_PASSWORD='...'               # the new administrator's (8 to 128 characters); only its hash is stored
export HALCYON_INIT_WHIP_PASSWORD='...'                # the asset server's; kept in the secret files, because the processes need it

halcyon-admin grid init \
  --database-host db.example.org --whip-host whip.example.org \
  --admin-name "Grid Owner" --grid-name "My Grid" --grid-nick mygrid \
  --public-address grid.example.org --regions 2 \
  --services-database-host db.example.org \
  --emit compose --output /srv/halcyon
```

At a terminal it asks for what is missing (the passwords without echo; the administrator's twice). `--non-interactive` never asks, and a missing answer is an error. Every option is also a variable
`HALCYON_INIT_<NAME>` and a key of an `--answers file.toml` (a flat list of the same names; the file may not hold a secret); the command line wins over the environment over the file. `halcyon-admin grid init --help` lists them all.

| Answer | Option | Default |
| --- | --- | --- |
| Database | `--database-host`, `--database-port`, `--database-admin-user` | `127.0.0.1`, `3306`, `root` |
| Schemas | `--schema`, `--rdb-schema`, `--website-schema` (the website toolkit's, optional) | `halcyon`, `halcyon_rdb`, none |
| Limited account | `--limited-user` (not the administrator), `--limited-user-host` (its password is generated unless `HALCYON_INIT_LIMITED_USER_PASSWORD` is set) | `halcyon`; `127.0.0.1` when the database and the services are all on this machine, otherwise `%` (any host: the summary warns about the host part every run) |
| What the grid's processes use to reach the database | `--services-database-host`, `--services-database-port` (a container cannot reach `127.0.0.1` of its host: `--emit compose` needs this) | the same as `--database-host` |
| The grid | `--grid-name`, `--grid-nick`, `--website-url` (published as the about and register pages; optional), `--currency-symbol` (written to the user server's `currency_symbol` and the regions' `[Economy] CurrencySymbol`; one to 20 characters, not starting with `$`) | `Halcyon Grid`, `halcyon`, none, `hal$` |
| Addresses | `--services-address` (where the regions reach the user, grid and messaging servers), `--public-address` (where viewers reach the regions, Aperture, the inventory service and the grid pages) | `127.0.0.1`, `127.0.0.1` |
| TLS (the proxy tier) | `--tls none`, `caddy` (a Caddy service in the Compose project) or `external` (your own proxy), with `--region-address` (the regions' DNS name: a name of its own, different from `--public-address`), `--region-ip` (where viewers send UDP: an IPv4 address or a DNS name that a region resolves when it registers), `--acme-email` (caddy: the ACME contact) and `--trusted-proxies` (external: the addresses whose `X-Forwarded-For` the user server believes) | `none`: plain HTTP, a port per listener |
| Asset server | `--whip-host`, `--whip-port` | required, `32700` |
| Regions | `--regions`, `--region-base-port` (each region takes the next port, for HTTP and UDP), `--region-location-x`, `--region-location-y`, `--region-name-prefix` | `1`, `9000`, `1000`, `1000`, `<nick> Region` |
| First administrator | `--admin-name "First Last"`, `--admin-email` | required |
| Output directory | `--output` (letters, digits and `. _ - /` only, because the path is written into units installed as root and into commands you paste; absolute for `--emit systemd`; every printed path and name is shell-quoted anyway) | `halcyon-grid` |
| Deployment | `--emit compose`, `--emit systemd`, or both (`--emit helm` needs a Helm chart, which is not built, and is refused with that reason) | none: configuration and secrets only |
| Shared store | `--shared-store none`, `compose` (a Valkey service in the Compose project), or `HOST:PORT` of one you run | `none` |
| Metrics | `--metrics none`, `compose` (Prometheus and Grafana, the Compose profile `metrics`), or the URL of an OTLP receiver | `none` |
| Instant-message bridge | `--im-bridge` with `--xmpp-domain`, `--xmpp-server-host`, `--xmpp-admin-api-url`, `--xmpp-admin-user` | off |
| Images (Compose) | `--image-registry`, `--image-tag` (**required** with `--emit compose`; only a release build of the tool, one published by the release workflow, defaults it to its own version, because a development build's version is a tag no registry has) | `ghcr.io/halcyongrid`, none |
| Units (systemd) | `--install-dir`, `--service-user` | `/opt/halcyon`, `halcyon` |

**The shared store.** A grid that runs more than one copy of any service needs one Valkey or Garnet ([configuration.md](configuration.md#sharedstore), ADR 0034); one copy of everything needs none, and that is the default. Say
`--shared-store compose` (or the address of yours) and the processes that use it, the user server and the inventory service, are configured for it, and so are the tokens of the admin API.

**The instant-message bridge** ([in-world-messaging.md](in-world-messaging.md)) is **experimental, and its image is not published and not in the release archive**: build it from source (`docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge`) before starting a grid made with `--im-bridge`, and tag or push it as `halcyon-imbridge` in the registry the project names (`REGISTRY=ghcr.io/halcyongrid VERSION=<the image tag> docker buildx bake -f deploy/docker/docker-bake.hcl halcyon-imbridge` names it as a project made with the default registry does; **grid init prints a warning saying so when `--emit compose --im-bridge` is used with that default registry** and goes on: it is a warning, not a refusal, and it is not given when you name a registry of your own with `--image-registry`) (for `--emit systemd`, publish it into the install directory with `mise exec -- dotnet publish src/Halcyon.ImBridge/Halcyon.ImBridge.csproj -c Release -r linux-x64 --self-contained true -o <install-dir>`). A grid without `--im-bridge` is complete (the built-in offline message service is the default). It is configured, not its XMPP server: grid init generates the bridge's token, the offline-hook secret and the **component secret** (`XMPP_COMPONENT_SECRET` in
`secrets/secrets.env`) and prints that you must give that secret to your XMPP server as an external component for `avatars.<xmpp domain>`. The server needs a domain and a certificate that grid init cannot choose;
the Compose test grid's `compose.phone.yaml` shows one for a test. **A grid with the bridge has no built-in offline message service** (the two are exclusive: ADR messaging/0001 Amendment 5): `--im-bridge` leaves out the `offlinemessages` service, its token and its configuration, and writes `offline_upstream = "none"`, so an IM for a resident who is not logged in and has no linked phone is not stored. To keep those, run your own store that speaks the legacy offline protocol and set `offline_upstream = "legacy"` and `offline_upstream_url` in `imbridge.toml`.

## What it does, in order

Each step is skipped when it is already done, so the command is safe to repeat. Nothing is written until the first four checks pass.

1. **Checks** the answers, the output directory (writable, not a file), the database administrator's credential (and that the server is MySQL) and whether the limited account already exists. A wrong administrator password ends here with nothing written, not even the output directory.
2. **Writes the secrets**, before the database is touched, so that the limited account's password cannot exist only in memory.
3. **The database**: the two schemas are created and loaded (`hc-database --init --if-empty`, in this process: a schema that already has every table of its dump is left alone; one that has some but not all, a load that stopped half way, is refused before anything is written, and grid init never drops a schema: drop it and run again), whatever upgrade scripts exist are applied (`--upgrade`), the limited account is
   created, and the first administrator is made (below).
4. **Writes the configuration** of every process and, with `--emit`, the units or the Compose project.
5. **Prints** what was done by name, the secrets by name, and the exact commands that go on.

### The limited account, exactly

`SELECT, INSERT, UPDATE, DELETE` on the core schema, on the region schema and, with `--website-schema`, on that one, and **nothing else**: no `CREATE`, `ALTER`, `DROP`, `INDEX`, `TRIGGER`, `EXECUTE`, `FILE`, no `GRANT OPTION`, no global privilege. The
grid runs as it and as no other account (`SHOW GRANTS` shows `USAGE` and the schemas' four). That is what the Compose test grid runs on and what [database.md](database.md) states. The account's host part is `127.0.0.1` when the database and the grid's processes are all on this machine and `%` otherwise (a Compose project's containers connect from the Docker network); `--limited-user-host` says it, and the summary prints it as a warning every run. An account that exists keeps its password: a run never changes one. If it exists and its password is not in `secrets/secrets.env`, the run stops before writing anything and says so (give the password,
or drop the account).

### The first administrator

An account of that name is made through the framework's own user data layer (the same hashing, Argon2id, and fields as the console's `create user` and the API's `POST /v1/users`, and its starting inventory and the default outfit those routes give every new account: [inventory/new-accounts.md](inventory/new-accounts.md); run grid init where the library is, a directory with `inventory/Libraries.xml`, or the account is made undressed and the step says so), and the **`administrator` role
template** is applied to it with the code behind `hc-database --access-apply` ([admin-api.md](admin-api.md#what-a-login-gets)): every scope an account may hold but the ones [granted one by one](admin-api.md#scopes-granted-one-by-one). Nothing else is needed: no process of the grid runs yet, no
token is made, **no bootstrap token file exists** (the owner's decision of 2026-11-17). An account that already has the name is kept (its password is not changed). **If it does not already hold the whole template, giving it the template is refused (exit 2, nothing done) unless you pass `--promote-existing`**, and then
the step is a warning and the summary lists the grants made (the audit lines of `--access-apply`). A core schema that already has accounts, with no `secrets/secrets.env` in the output directory, is also refused (a grid key generated now would
not match the running grid's) unless you pass `--allow-existing-grid`. God level plays no part in the API (ADR 0036) and
grid init leaves it alone. Then you log in:

```sh
halcyon-admin --url http://127.0.0.1:9701 login --name "Grid Owner" --token-out /srv/halcyon/admin.token
halcyon-admin --url http://127.0.0.1:9701 --token-file /srv/halcyon/admin.token token whoami
```

(The user server's admin API is on `127.0.0.1:9701` in both deployments, published on that address only by the Compose project.) The regions' own files are the source of their definitions; to move them into the API
(`region_info_source = "adminapi"`) grid init prints the exact `region create` and `region token` commands, because a `region:self` token needs a running user server.

**TLS: the proxy tier** ([containers.md](containers.md#running-with-a-public-hostname-the-proxy-tier-tls), ADR 0030). Without `--tls` every address a viewer is handed is `http://<public address>:<port>`. With `--tls caddy` or `--tls external`
grid init asks for **both names**: `--public-address` (the grid's: the login at `https://<name>/login`, `/aperture`, `/inventory`, the grid pages on the root) and `--region-address` (the regions': one route per region *process*,
`https://<region name>/region-9000`, never one per region, so moving a region between processes changes no route), and for `--region-ip`, because nothing in the grid ever connects to either name: the regions' own host for server-to-server calls
stays the services' address (the hairpin: a public name's plain port is not published) and viewers' UDP goes to `--region-ip` (the regions' `outside_ip`: an IPv4 address, or a DNS name each region looks up when it registers with the grid server and which must have exactly one IPv4 address; never an IPv6 address). Both names must be DNS names, not addresses, and different, and **the regions' name must not be under the grid's** (`regions.grid.example.org` beside `grid.example.org` is refused: a script can serve HTML from a region's address, and the signed-in browser's session cookie is for the pages' name and may be sent to its sub-domains; a region name that merely ends in the same letters, `xgrid.example.org`, is fine). It writes the `https` `public_url`s with their prefixes, `[UserServer] trusted_proxies`, and the routing table `config/proxy/Caddyfile`, **the same generated table** the Compose test grid uses; it holds no certificate, key or password, but with `--acme-email` it holds that address (the file is mode 0644). The address is the ACME account's contact for expiry notices, not a secret; the Compose overlay's `HALCYON_TLS` (an email address, or `internal`) is likewise visible in `docker inspect` of the proxy container. `caddy` (Compose only) adds the
proxy service on 443, a fixed-address `edge` network (so the user server can trust that one address and no other), the `proxy-data` volume for the certificates and the ACME account, and publishes no plain TCP viewer port; ACME needs 443 reachable from the internet.
`external` publishes the plain ports on this machine only (`HALCYON_PROXY_BIND` in `.env` moves that) for your proxy, and the table is for a Caddy of yours (or the shape for an ingress or a balancer). The summary prints the two DNS records to make. UDP is not covered by TLS.

## What it writes

```
<output>/
  config/<process>/...            each process's own configuration directory (read-only at /config in a container, HALCYON_CONFIG_DIR for a unit)
    userserver/   Halcyon.toml  UserServer_Config.xml          region-9000/  Halcyon.toml  Regions/region.toml  (one directory per region)
    gridserver/   GridServer_Config.xml    messagingserver/  MessagingServer_Config.xml    aperture/  aperture.toml
    inventoryserver/  offlinemessages/  gridpages/  [imbridge/]        (and prometheus/ and grafana/ with --metrics compose, proxy/Caddyfile with --tls)
  secrets/                        mode 0700
    secrets.env                   every secret, by name (mode 0600)
    userserver.env gridserver.env messagingserver.env aperture.env inventoryserver.env offlinemessages.env gridpages.env regions.env [imbridge.env valkey.env grafana.env]
  compose.yaml  .env              --emit compose
  systemd/halcyon-<process>.service  halcyon.target       --emit systemd
```

A process reads only its own secret file, so a leak of one is the leak of what that process holds (the regions share one). The region files carry the first administrator as the owner (`master_avatar_uuid`). The processes are
the ones of the Compose test grid, one each ([containers.md](containers.md)): the user, grid and messaging servers, Aperture, the inventory service, the offline message service, the grid pages, one process per region, and with options the
instant-message bridge, the shared store and the metrics profile.

### Secrets

Generated with `RandomNumberGenerator` (32 random bytes, URL-safe base64, 43 characters) and written only to files of mode 0600 in a directory of mode 0700 (created with that mode, never restricted afterwards). They are **never printed, never
logged, never on a command line** and are listed by name: `GRID_KEY` (the key the user, grid and messaging servers and the regions share), `DATABASE_PASSWORD` (the limited account's), `APERTURE_TOKEN`, `INVENTORY_TOKEN`, `OFFLINE_TOKEN`, `PAGES_TOKEN`, with the options
`SHARED_STORE_PASSWORD`, `IMBRIDGE_TOKEN`, `OFFLINE_HOOK_SECRET`, `XMPP_COMPONENT_SECRET`, `IMBRIDGE_SHARED_STORE_PASSWORD` (the bridge's own user of the store, limited to the keys it uses) and `GRAFANA_ADMIN_PASSWORD`. Supplied secrets (`WHIP_PASSWORD`,
`XMPP_ADMIN_PASSWORD`) are kept with them because the processes need them. **Not stored anywhere:** the database administrator's credential, and the first administrator's password (only its hash is in the database). The configuration files
hold no secret: an XML value that starts with `$` is read from the process's environment, and every other secret setting is an `HALCYON__SECTION__KEY` variable of its secret file. The secret inputs are never option values:
`HALCYON_INIT_DATABASE_ADMIN_PASSWORD`, `HALCYON_INIT_ADMIN_PASSWORD`, `HALCYON_INIT_WHIP_PASSWORD`, `HALCYON_INIT_LIMITED_USER_PASSWORD`, `HALCYON_INIT_XMPP_ADMIN_PASSWORD`,
`HALCYON_INIT_SHARED_STORE_PASSWORD`, each also `--NAME-file` (one line; a group-readable file is warned about), or the prompt.

**Where a secret is visible anyway.** `env_file:` values are in the container's environment and so in `docker inspect` of anyone who can reach the Docker socket (that is root on the machine): the Compose project is for a host whose
Docker administrators you trust, and Kubernetes' Secrets are the alternative. A process's environment is also readable by the same user and by root through `/proc`. **The shared store:** every process that uses it
but the bridge connects as the store's default user, which can read and write the admin API's tokens; only the bridge has a user of its own.

**The database connection is encrypted** when the database is not on this machine: the connection strings the processes are given carry `SslMode=Required`, and so does grid init's own connection (`--database-tls required|preferred|disabled` overrides, and
`hc-database --ssl-mode` is the same option for the schema tool). For a database on `127.0.0.1` the library's default (`Preferred`) applies. A whip:// URL carries the asset server's password, so the password may not contain `@`, `/`, `:`, `?`, `#` or `%`
(it is refused, not escaped). The grid pages' published port speaks plain HTTP: the process keeps its warning about that unless you say a TLS-terminating proxy is in front (`--behind-tls-proxy`).

The Windows build does not set file modes: it says so, and you keep the output directory in a folder only you can read.

## Running a second time

**The grid key** (`HALCYON_GRID_KEY` in `secrets/secrets.env`) is the one secret every process shares, and the grid's root secret: whoever holds it can log in as any avatar and rez any object in any region. `grid init`
generates it at random and gives it to every process (the regions' `grid_send_key` and `grid_recv_key`, the three servers' XML files, and the instant-message bridge's `grid_key`). A process started with no key, an empty one or the
literal `null` refuses to start ([configuration.md](configuration.md#network)); the only way past that is the explicit `allow_insecure_grid_key`, which is for a throwaway grid and logs a warning.

`grid init` is idempotent. With the same answers a second run changes nothing and says what it kept. **It never overwrites a file that exists and differs** unless you pass `--force`, which replaces what differs and keeps the old file as `NAME.bak`
(`NAME.bak.1`, ... if that exists; a secret's backup is as private as the secret). It **never rewrites a secret that is in `secrets/secrets.env`**, with or without `--force`: to change one, delete its line, run again with
`--force`, and restart what uses it. New options add new secrets, **merged**: turning on `--shared-store compose` or `--metrics compose` on a later run appends the store's password to `secrets/secrets.env` and the connection to the user server's and the inventory service's secret files (`MERGED` in the summary, a comment marking what was added), creates the new secret files, and changes no value that was there. The other files (`compose.yaml`, the configuration) are not edited without `--force`: the summary says which were kept, and `--force` brings them up to date (the old ones kept as `.bak`). `--dry-run` prints every step and file and changes nothing: it makes no database
connection and needs no password but the asset server's.

**The output directory is checked before anything is written** (and in a dry run): if it exists it must be owned by you and not writable by its group or by everyone, and no directory below it that a file would go through (`secrets/`, `config/`, a process's directory) may be a symbolic link. Otherwise the run is refused with the path; grid init creates the directory it makes with mode 0755 and `secrets/` with 0700.

A run that stops part way (the database went away) leaves what it did and says so; the same command goes on.

## Starting the grid

**Compose** (`--emit compose`): the project is in the shape of the test grid ([deploy/compose/README.md](../deploy/compose/README.md)): every process in one network namespace and meeting on `127.0.0.1`, a read-only root, no
capabilities, only the viewer-facing ports published (login, Aperture, the inventory viewer port, the grid pages and each region's HTTP and UDP port; the admin API on `127.0.0.1` only).

```sh
cd /srv/halcyon && docker compose up --detach --wait       # returns when every process is healthy
docker compose --profile metrics up --detach --wait        # with --metrics compose
```

It leaves out the test grid's MySQL and WHIP (yours), the seed, the `Test User` account and the `db-init` steps (done by grid init). `--services-address` must be `127.0.0.1` with `--emit compose`. `.env` holds the images and the published ports; `HALCYON_BIND`
is `127.0.0.1` for a grid whose public address is loopback and `0.0.0.0` otherwise (put a firewall or a TLS-terminating proxy in front: [admin-api.md](admin-api.md), [security.md](security.md)).

**systemd** (`--emit systemd`): one unit per process and `halcyon.target`, written to `systemd/`, **not installed and not enabled**:

```sh
sudo cp /srv/halcyon/systemd/*.service /srv/halcyon/systemd/halcyon.target /etc/systemd/system/
sudo systemctl daemon-reload && sudo systemctl start halcyon.target
```

The account `--service-user` must exist and be able to read `<output>/config`; create each process's data directory for it (`sudo install -d -o halcyon <output>/data/<process>`, printed in the next steps), because the unit lets the process write there and nowhere else; the secret files are read by systemd as root. Each unit names `HALCYON_CONFIG_DIR`, `HALCYON_DATA_DIR`,
`EnvironmentFile=` and the executable in `--install-dir`.

**What the archive holds.** The release archive carries the simulator, the user, grid and messaging servers, Aperture, the inventory service, the offline message service, the grid pages, `halcyon-admin` and `hc-database` (`cd.yaml` publishes all ten into one folder; **the experimental instant-message bridge is not in it**, build it from source: [in-world-messaging.md](in-world-messaging.md)
and attaches a `SHA256SUMS` file of the archives to the release: check it with `sha256sum -c SHA256SUMS`; the workflow has not been run).

### What the units let a process do

Every unit is sandboxed: `ProtectSystem=strict` (the whole file system is read-only) with `ReadWritePaths=<output>/data/<process>` as the one place it writes, `ProtectHome=true`, `PrivateTmp=true`, `PrivateDevices=true`,
`ProtectKernelTunables=true`, `ProtectKernelModules=true`, `ProtectControlGroups=true`, `RestrictSUIDSGID=true`, `RestrictNamespaces=true`, `LockPersonality=true`, `NoNewPrivileges=true`, `CapabilityBoundingSet=` and `AmbientCapabilities=` (none),
`RestrictAddressFamilies=AF_INET AF_INET6 AF_UNIX` and `UMask=0077`. **Not** `MemoryDenyWriteExecute`: the .NET JIT needs memory that is writable and then executable. `systemd-analyze security` rates a unit 3.9 (OK) with these and 9.3 (UNSAFE) without
(measured on systemd 259). A grid-server process started under them with the real executable read its configuration, wrote its pid file to its data directory only (mode 0600) and ran as far as connecting to the database; three of the
directives (`PrivateDevices`, `ProtectKernelModules`, `CapabilityBoundingSet=`) need the system manager and could not be run under `systemd-run --user`, where the same process was run without them. Because the release archive's
`.NET` application is not a single-file bundle, nothing is extracted to a home directory and no `DOTNET_BUNDLE_EXTRACT_BASE_DIR` is needed. **The file log** (`UserServer.log` and the like, which the `app.config` writes beside the executable) is not written
under `ProtectSystem=strict`: the console appender goes to the journal (`journalctl -u halcyon-userserver`), which is the log to read.

### Exit codes and the units

A Halcyon process exits **0** after SIGTERM (`systemctl stop`), **63** on the restart command, **64** on the shutdown command and **1** on a start-up problem ([containers.md](containers.md), "Signals, shutdown and grace periods",
[service-host.md](service-host.md), "Exit codes"). Every unit therefore has:

| Key | Value | Why |
| --- | --- | --- |
| `Restart` | `on-failure` | 63 and every crash (a non-zero exit, a signal, a timeout, out of memory) come back |
| `SuccessExitStatus` | `64` | the shutdown command is a clean stop: not restarted, not "failed" |
| `RestartSec`, `RestartSteps`, `RestartMaxDelaySec` | `10`, `5`, `300` | a restart waits 10 s and the wait grows in five steps to 300 s while the process keeps failing (**systemd 254 or later**: an older systemd warns about the last two and restarts every 10 s) |
| `TimeoutStopSec` | `60` for a region, `30` for the others | the grace period the Compose grid uses (a region persists its objects) |
| `StartLimitIntervalSec`, `StartLimitBurst` | `600`, `20` | a start-up problem that repeats ends in "failed" with the log saying why; after you have fixed it, `systemctl reset-failed halcyon-<process>.service` clears the count and `systemctl start` goes on |

**`RestartPreventExitStatus=1` is not used**. It stays down on a start-up problem only if no process exits 1 for anything else, and that is not so: the user, grid and messaging servers and the simulator set the exit
code to 1 "under any circumstance other than an explicit exit" in `Main` and exit 1 when their shutdown throws, and the service host exits 1 for "a stop that fails" as well as for start-up problems. A unit with that line would stay down after a
fault that a restart cures. The start limit does the other job. (A test runs a stub under the generated keys: 63 restarts, 0 and 64 stay stopped, 1 and a kill restart.)

`systemctl stop` is the way to stop a region, and **the shutdown command stops it too** (exit 64 is a clean stop, so the unit stays stopped): unlike under Compose or Kubernetes, where `restart: unless-stopped` and `restartPolicy: Always` restart a
container after any exit ([containers.md](containers.md)).

## What `grid init` does not do

- **Run or install MySQL or WHIP.** They are the operator's; the Compose project does not start them.
- **Run an XMPP server** (ejabberd) for the bridge, or terminate TLS: put a TLS-terminating proxy in front of the published ports on a grid anyone can reach (every process speaks plain HTTP: [service-host.md](service-host.md)).
- **Spread a grid over several machines.** The files assume the processes of the grid meet on `--services-address`; on several machines you edit the addresses and the units by hand.
- **`--emit helm`:** it needs a Helm chart, which is not built. It is refused with that reason.
- **Make the regions' definitions in the API or their `region:self` tokens** (a running user server is needed): it prints the commands.
- **Mint any token:** the first administrator logs in.

## Appendix: what it does by hand

For people who want to understand it, or to do part of it themselves.

1. **The schemas.** `hc-database --init --if-empty --type core --host H --user root --password P --schema halcyon`, the same with `--type rdb --schema halcyon_rdb`, then `hc-database --upgrade --type core ...` and `--type rdb ...`
   ([database.md](database.md)). The tool clears `sql_mode` for its own session (MySQL 8.4 refuses the dumps under its default).
2. **The limited account**, with an account that may grant:
   ```sql
   CREATE USER 'halcyon'@'%' IDENTIFIED BY '...';
   GRANT SELECT, INSERT, UPDATE, DELETE ON `halcyon`.* TO 'halcyon'@'%';
   GRANT SELECT, INSERT, UPDATE, DELETE ON `halcyon\_rdb`.* TO 'halcyon'@'%';
   ```
3. **The first administrator.** Start a user server and `create user Grid Owner <password> 1000 1000 owner@example.org` on its console (or, with a running API, `halcyon-admin user create`), then
   `hc-database --access-apply administrator --account "Grid Owner" --host H --user root --password P`.
4. **The configuration**, one directory per process: copy `bin/Halcyon.sample.toml` to `Halcyon.toml` and set `[Network]`, `[GridInfo]`, `[InventoryService]`, `[Messaging]` and `[GridPages]`; write the three XML files of
   the grid servers ([configuration.md](configuration.md#the-grid-servers)); one `Regions/<name>.toml` per region ("Region files" there); the services' `*.sample.toml` for the rest. Every secret is an environment variable.
5. **The secrets**: a random value for each of `GRID_KEY` and the four service tokens (24 characters or more, not one character repeated), the database password in each connection string.
6. **The processes**, in the order user server, grid server, messaging server, Aperture, inventory service, then the regions (the offline message service and the grid pages wait only for the schema), each with `HALCYON_CONFIG_DIR` and its secrets in
   its environment.
