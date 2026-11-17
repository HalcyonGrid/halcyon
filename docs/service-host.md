# Building a grid-side service on Halcyon.ServiceHost

`OpenSim/Grid/ServiceHost/` (`Halcyon.ServiceHost`, a library, not a process) carries what every grid-side service built after ADR 0033
repeats, so that a new service is its routes, its settings and its data and nothing else. It is the template for every one of them. The
first service built on it is `Halcyon.OfflineMessages` (`OpenSim/Grid/OfflineMessages/`, brief 37; its own pages come in `docs/offline-messages/`);
read its `Program.cs` and `OfflineService.cs` beside this page.

"Halcyon.ServiceHost" is the working name ADR 0033 gave the library; it is concrete code with no interface (AGENTS.md rule 2: it has one
implementation, and the second user is the next service). It references `Halcyon.Framework` (configuration, the health classes) and
`Halcyon.AdminApi` (the hook below), and nothing else. **It opens no database**: a service opens its own MySQL connection from its own
connection-string setting (and, for the same reason as the offline service, never through `ISimpleDB`, which forces `SET NAMES utf8`).

The inventory service (`Halcyon.InventoryServer`) predates the library and has its own copy of most of this. It is **not** migrated yet
(briefs 34 and 36 are editing it); moving it onto the library is a follow-up for after they have merged.

## What the host does for every service

| | |
| --- | --- |
| `Main` | `ServiceProgram.Run(args, definition)`: `--health-check` first (the executable is its own container probe, ADR 0028), log4net, the configuration layers, the settings, `Problems()`, the routes, listen, wait for SIGTERM, drain, stop. |
| Exit codes | `0` after a clean stop. `1` for a configuration file that cannot be read, any `Problems()` sentence (each logged as `Fatal`), an admin API that is enabled and cannot start, and a **stop that fails** (a hosted service throws from `StopAsync`: ADR 0028 point 5). `2` when it cannot listen: the port is taken or not allowed, the `listen_address` is a name that does not resolve, or the admin API cannot listen where it was told to. `3` for any other failure while starting: a hosted service added through `ConfigureServices` throws from `StartAsync` (whatever the exception type: the shared store that will not connect, a probe of the database), or the container cannot be built. `4` when a thread that is not serving a request (a timer, a reconnect loop, a hosted service's own thread) throws and nothing catches it. Every one is a `Fatal` line with the exception's **type** and where it came from and never its message, because a database or connection error carries SQL, values and host names; nothing is ever a runtime abort (`134`) with a dump. A supervisor restarts on any non-zero code (Compose `restart: on-failure`, Kubernetes); the code is for the operator reading `docker ps`. |
| Configuration | `-config=PATH`, else `<Util.configDir()>/<definition.ConfigFileName>`; then `HALCYON__SECTION__KEY` variables over it; then the command line over that (`-port=`, `-listen_address=`, `-shutdown_drain_seconds=`, plus the keys the definition lists; **never the token**, which a process listing would show). The settings file may not hold a secret ("Secrets" below). No file is one warning and the environment alone is used. The log names each environment variable that took part, never its value. A TOML syntax error (an unquoted `token = abc-def`, a connection string without its quotes) is one `Fatal` line with the file, the line and the key name, and a fixed hint that text goes in quotes: never the text of the line, which may be the secret (the message of the parser, which quotes the tokens it did not understand, is dropped). |
| Common settings | `[Section] listen_address` (`"*"`), `port` (the service's default), `token` (required), `token_file`, `token_previous`, `token_previous_file`, `shutdown_drain_seconds` (0). Every key but the token has a default; `Problems()` names the setting and never repeats a secret. **A number is read strictly** (ADR 0016 point 3): `port = abc`, `shutdown_drain_seconds = 1.5` or a value too large is a start-up problem (`Fatal`, exit 1) that names the key, not a warning with the default used (which would listen where nobody asked, or drain for no time); an empty value is "not set". A service reads its own numbers with `ReadInt(config, key, default)` in `ReadFrom`, not `GetInt`. |
| Token quality | A token is **24 to 512 characters, with no space, tab, newline or other control character, and not one character repeated** (`aaaa...`); `Problems()` names the key and what is wrong and never repeats the value. The trailing newline of a `token_file` is stripped first (an editor, `echo`, a `\r\n` file); a newline in an environment variable is not, and is refused, because the token would never match: Kestrel trims a header, so a token with a trailing space or newline used to start the service and then refuse every region with no reason given. `token_previous` is held to the same bar. **The test grid's throwaway token** (`halcyon-test-offline-token` in the Compose files, which is published in the repository) passes the bar, and is recognised without the library knowing it: the Compose files set `allow_test_token = true` (`HALCYON_ALLOW_TEST_TOKENS`, default `true`, `false` on a real grid), which logs **one warning at every start** that the token may be a published test token and waives the length and repetition checks (never the whitespace one), so a short or repeated token is accepted for a test and nowhere else. No secret is written into the library; a real grid leaves the setting off, and a service started on a weak token then refuses to start. |
| Secrets | **A secret is accepted from the environment or from a file a `<key>_file` key names, and never from the settings file.** `HALCYON__<SECTION>__TOKEN` is the container way; `token_file = "/run/secrets/..."` is a mounted Kubernetes or Compose secret: a file that holds only the token, read **once** at start-up, its trailing newline (`echo`, an editor, `\r\n`) stripped, a relative path relative to the configuration directory (AGENTS.md rule 11), the same pattern as the admin API's `resp_connection_file`. A `token` or `token_previous` written in the TOML file stops start-up (exit 1) with one `Fatal` line that names the key and the file and says where the secret belongs, never the value; an empty `token = ""` is not a secret and is not refused. Setting both `token` and `token_file` is a problem ("set one"); a file that cannot be read is a problem naming the file and the exception type. The command line never takes the token (a process listing shows it). A service that has another secret (a connection string with its password) lists its key in `ServiceDefinition.SecretKeys` to have it refused in the file the same way. |
| Health | `/health/live`, `/health/startup`, `/health/ready`, GET and HEAD, the contract of ADR 0028 and AGENTS.md rule 10. Start-up completes when the host listens and every `AddStartupCheck` flag the service added is set; readiness is 503 from the moment SIGTERM arrives. No check looks at MySQL or another service. |
| Shutdown | SIGTERM or SIGINT: readiness 503 first, then the service keeps answering for `shutdown_drain_seconds` (the time a balancer needs to notice, ADR 0032 point 6; 0 to 300, default 0), then the listeners stop and wait up to `shutdown_timeout_seconds` (1 to 120, default 10) for requests in flight, which are cut off when it ends, and the exit code is 0. **A second SIGTERM or SIGINT is ignored**: it is logged as "already stopping: ignored" and does not start the stop again, abort the drain or shorten it (cutting the drain short would send traffic to a stopped copy, and a supervisor that signals twice would otherwise defeat it); `SIGKILL` ends a stop at once. **The worst case of a stop** is `shutdown_drain_seconds + shutdown_timeout_seconds` plus a second or two to log and exit (the log says the sum, plus a margin of 5 s, when a drain starts), and the container's `stop_grace_period` (Compose) or `terminationGracePeriodSeconds` (Kubernetes) must be **longer** than that or the runtime sends SIGKILL (exit 137) in the middle of it. The Compose file's 30 s covers the defaults (0 + 10) and a drain up to about 14 s; a service whose copies sit behind a balancer with a longer poll raises both, and a test (`ServiceListsTests`) keeps the Compose grace above the worst case of the defaults. The hosted services a service added stop in the reverse order of their start, **after** the listeners have stopped and the requests in flight have ended or been cut off, so a store connection added through `ConfigureServices` is still open while a request in flight uses it and is released after it (the host's own disposal follows `Stop()`). |
| Limits | Settable per service, with defaults that suit an internal service behind a token (none is Kestrel's "unlimited"): `max_request_header_bytes` (32768, from 1024 to 1048576; over it Kestrel answers `431` itself), `request_header_timeout_seconds` (30, from 1 to 3600: how long a client has to send the headers, so a half-sent request holds a connection no longer), `request_timeout_seconds` (60, from 0 to 3600, 0 is off: after this long `HttpContext.RequestAborted` is cancelled and a `504` is written if nothing was; **a route must pass `RequestAborted` to what it awaits** for this to end it, a synchronous call is not interrupted; the clock starts after the token guard, so a stranger's request is refused at once and never has one), `keep_alive_timeout_seconds` (120, from 1 to 3600: an idle connection is closed after this; keep it under the balancer's idle timeout, or the balancer reuses a connection the service has closed), `max_concurrent_connections` (1000, from 0 to 100000, 0 is no limit: Kestrel closes a connection over the limit at once, so a balancer retries on another copy; size it for the regions and balancers that call, not for the internet). The body limit is the builder's `MaxRequestBodyBytes` (1 MiB). The slow-body rate limit is Kestrel's default (240 bytes a second after a 5 second grace). |
| Region token | Every path except the three health paths needs `Authorization: Bearer <token>`, **including paths that do not exist** (an unauthenticated caller cannot tell which routes there are). Compared by SHA-256 digest with `CryptographicOperations.FixedTimeEquals`, so the comparison does not short-circuit on length. No header, a wrong token, another scheme, an empty value and the header twice all get the same `401`, headers and bytes, and so does every path that is not exactly one of the three health paths as routing decodes it: `/health/live%3Fx` is the path `/health/live?x` (no query string, a `?` in the path) and is refused, not a `404`; `//`, a trailing `/` or `.`, other case, `;`, `%2F` and the rest likewise, for every method (`PathContract`) (`ServiceResponses.Unauthorized`, `WWW-Authenticate: Bearer`). One token per service: a leak of one opens one. The token is never in a URL (a proxy's access log would hold it) and never in the log. Refusals are logged as one warning a minute with a count, the route template and the remote address, so an operator learns that a region has the wrong token. |
| Plain HTTP | The host speaks plain HTTP and has **no TLS option**: Halcyon terminates no TLS itself, a proxy in front does (ADR 0030, when it lands, and the proxy design of the public-URL work). So the token and every message cross the network in the clear unless the network under them is private. When `listen_address` is not loopback (`"*"`, the default, included) the host logs **one warning at start-up** saying so, in the words of the admin API's (`docs/configuration.md`), and names the three remedies: a private network that only the regions and the grid can reach (a Compose network the port is not published from, a Kubernetes cluster network a `NetworkPolicy` closes, a firewall), a TLS-terminating proxy in front (a load balancer, an ingress; it holds the certificate and speaks plain HTTP to the copies behind it, which is also how several copies are balanced, ADR 0032), or `listen_address = "127.0.0.1"` for a service on the same machine as its callers. The warning cannot be switched off: a container that listens on every address is behind exactly the remedy it asks for, and the line says so once per start, not once per request. Never publish a service's port to the internet. |
| No leaks | Kestrel with no logging providers but log4net. An unhandled exception becomes a fixed `500` (`{"error":"internal_error"}`) and one `Error` line with the exception's **type**, the top stack frame's method, the HTTP method, the **route template** and the remote address. Never a path, header, query string, body or exception message (a `MySqlException` carries SQL and the values being stored). A body over `MaxRequestBodyBytes` (1 MiB unless the service sets it) is `413` before the route runs. |
| Admin API | Optional: `builder.AdminApi(groups)`, below. |

## Thread-pool starvation

Kestrel runs every request on the .NET thread pool, and so does the liveness endpoint, the callback that turns readiness to `503` on SIGTERM
(`ShutdownSignals` runs it on the pool) and the rest of the host. A route that **blocks** a pool thread (a synchronous MySQL call, `.Result` or
`.Wait()` on a task, `Thread.Sleep`, a lock held across a network call) takes the thread for as long as the call lasts. Under a burst the pool is
out of threads, it adds new ones slowly (about one or two a second once past its minimum), requests queue, and `/health/live` queues behind them:
the probe times out and the supervisor **restarts a healthy container in the middle of a burst**, which drops the requests in flight and turns a
slow database into an outage. The signature is liveness failures and slow answers with a low CPU and no error in the log. It was **not reproduced**
in the host's own probe (300 requests each holding a pool thread for 20 s on a 32-core machine left liveness answering in 17 ms or less, because the
pool had threads to give); it needs a small machine, a low minimum or a long block, so it is a rule for service authors and not a tested limit.
The drain itself does not depend on the pool: the main thread waits on an event and sleeps.

For the author of a service: **no blocking call on a request thread**. Use the asynchronous MySQL API (`OpenAsync`, `ExecuteReaderAsync`, with the
request's `CancellationToken`), never `.Result` or `.Wait()`, no `Thread.Sleep` (use `Task.Delay`), no lock held across an `await` or a call, a
timeout on every call out (a region's call to a service, a query), and pass `HttpContext.RequestAborted` to what a route awaits so that
`request_timeout_seconds` can end it.

For an operator who sees it: lower `max_concurrent_connections` so that a burst is refused (and retried on another copy by the balancer) instead of
queued; set `request_timeout_seconds` so a stuck call is cancelled and answered `504`; run more copies behind the balancer (ADR 0032) so each
sees less; give the probe room (Compose `healthcheck.retries`, Kubernetes `failureThreshold` and `timeoutSeconds` on the liveness probe) so a
brief stall is not a restart; look at the thread pool's queue length with `dotnet-counters` to confirm it. Raising the pool's minimum
(`ThreadPool.SetMinThreads` in the service's start-up, or `System.Threading.ThreadPool.MinThreads` in the runtime configuration) is a last resort
for a service author, because it hides a blocking call and does not remove it.

## Rotating the token

The region token is a shared secret, and a secret is changed from time to time and at once when it may have leaked. A service accepts **two**
tokens during a rotation, `token` and the optional `token_previous`, from the same two sources as the main one (`token_previous` in the
environment, `HALCYON__<SECTION>__TOKEN_PREVIOUS`, or `token_previous_file`, the path of a file that holds it). Either one passes; a third gets
the same `401` as no token at all, byte for byte. The procedure never has a gap, and the order of the restarts does not matter:

1. Make the new token (long, random, 24 characters or more).
2. On every copy of the service set the **new** token as `token` and the **old** one as `token_previous`, and restart them (in any order, one at
   a time behind a balancer). From here a copy takes both. The log says, once at start-up, that a previous token is accepted and a rotation is open.
3. On every region set the new token (`[Messaging] OfflineMessageToken` for the offline service, and so on) and restart them in any order. A
   region still on the old token keeps working, and so does one on the new one.
4. When no region sends the old token any more, remove `token_previous` from every copy and restart them. The old token is refused from then on.

If the old token leaked, do step 4 as soon as step 3 is done, not later: while `token_previous` is set, whoever holds the old token can still
call the service. Setting it equal to `token` is a start-up error, and so is a previous token that is too weak to be a token. Neither token is
ever written to the log, and a refusal is the same whichever of the two was close.

## Building a service

```csharp
// Program.cs
public static class Program
{
    public static int Main(string[] args) => ServiceProgram.Run(args, OfflineService.Definition);
}

// The settings: the common keys come from the base class.
public sealed class MySettings : ServiceSettings
{
    public const string SectionName = "MyService";
    public MySettings() : base(SectionName, defaultPort: 8009) { }

    public string CoreConnectionString { get; set; } = "";

    public static MySettings FromConfig(IConfigSource source)
    {
        MySettings settings = new MySettings();
        settings.ReadFrom(source);
        return settings;
    }

    public override void ReadFrom(IConfigSource source)
    {
        base.ReadFrom(source);
        IConfig section = source.Configs[SectionName];
        if (section != null)
            CoreConnectionString = section.GetString("core_connection_string", CoreConnectionString);
    }

    public override IEnumerable<string> Problems()
    {
        foreach (string problem in base.Problems())
            yield return problem;
        if (string.IsNullOrWhiteSpace(CoreConnectionString))
            yield return "[MyService] core_connection_string is not set (or set " + EnvironmentName("core_connection_string") + ").";
    }
}

// The definition: names, the file, how settings are read, what the service adds.
public static readonly ServiceDefinition<MySettings> Definition = new ServiceDefinition<MySettings>(
    section: "MyService", logTag: "MY SERVICE", configFileName: "myservice.toml",
    readSettings: MySettings.FromConfig,
    configure: (builder, settings) =>
    {
        builder.MapRoutes(app => app.MapGet("/my/v1/status", () => Results.Json(new { service = "my-service", contract = 1 })));
    });
```

`builder` (a `ServiceAppBuilder`) offers:

- `MapRoutes(Action<IEndpointRouteBuilder>)`: the service's routes; they are behind the token already. Use typed `System.Text.Json`
  results; build no XML or JSON by joining strings.
- `AddStartupCheck(name)`: a `HealthFlag` that holds `/health/startup` and readiness back until the service has done its own in-process
  set-up. Not a check of the database (rule 10: an outage restarts nothing).
- `MaxRequestBodyBytes`: the body limit.
- `ConfigureServices(Action<IServiceCollection>)`: **the seam**. The host does not provide what a service needs beyond the above; the
  service adds it here. The settings object is registered under its own type and `HealthState` as itself, so a route can take either as
  a parameter.
- `AdminApi(groups)`: below.

### The shared store (brief 34)

`Halcyon.SharedStore` (a Valkey or Garnet connection, ADR 0032) does not exist yet, and the host does not reference it or stub it. When
it exists the connection is added through the same seam, in the service's own `configure`, with nothing in the host changing:

```csharp
builder.ConfigureServices(services => services.AddSharedStore(builder.Settings /* or its own [SharedStore] section */));
```

A service that works without it (the offline service does) never calls that line, and a grid with no store configured starts it as it
does today. Anything the store needs at start-up that is not a probe (see rule 10) goes in an `AddStartupCheck` flag the service sets
itself.

**The store connects in a hosted service, and the host maps its failure.** What the store opens when the process starts is an
`IHostedService` added in that same seam (`services.AddHostedService<...>()`), not a second start-up path. If its `StartAsync` throws, **whatever
the type** (a `RedisConnectionException`, a `SocketException`, an `IOException`), the host logs one `Fatal` line with the hosted service's name and
the exception's type and where it came from, never its message, and exits with **3**; it is never mistaken for "cannot listen" (2) because the host
wraps each hosted service the service added, and it is never an abort. A store that is optional and may be away at start-up connects in the
background after `StartAsync` returns (and sets its `AddStartupCheck` flag when it has), so an outage restarts nothing (rule 10).

**Stop order.** On a stop the host runs, in this order: readiness `503`; the drain (`shutdown_drain_seconds`); the admin API's listener; the
service's listeners, which stop accepting and let the requests in flight finish for up to `shutdown_timeout_seconds` and then cut them off;
**then the hosted services the service added, in the reverse order they started** (a store added first stops last); then the container is
disposed. So a request that is being answered when the stop begins still has its store connection (`StopOrderTests` runs exactly that), and
the connection is released only after the last request has ended or been cut off. A hosted service that throws from `StopAsync` makes the exit
code `1`.

### The admin API hook (brief 10)

`builder.AdminApi(IEnumerable<AdminApiRouteGroup> groups)` does what the grid servers do (`OpenSim/Grid/UserServer/Main.cs`): the
`[AdminApi]` settings are read from the **environment only** (one installation sharing a file between processes must not start a
second listener on one address), it is off unless `HALCYON__ADMINAPI__ENABLED=true`, it starts with the host, reports `503` on
`/v1/health` while the host drains (`isUp = () => !health.IsShuttingDown`) and stops when the host does. The group names are the fixed list
of `AdminApiRouteGroup.Names`; a service with none passes none (the listener still serves `/v1/health` and `/v1/capabilities`). The offline
service hosts none: its operator route would need a group and scopes, which are brief 10's.

## Testing a service

`tests/Halcyon.ServiceHost.Tests/Contract/` is the contract-test scaffolding. A service's own test project compiles it in
(`<Compile Include="../Halcyon.ServiceHost.Tests/Contract/*.cs" Link="Contract/%(Filename)%(Extension)" />`, as the integration tests'
`ChildProcess` is compiled into the viewer tests), and a service's tests do not restate any of it:

- `HealthContract.Assert(baseUrl, beginShutdown, stillAnswersUrl, token)`: the three paths, GET and HEAD, status, content type and exact
  bodies; readiness 503 after the shutdown call while liveness and the latched start-up stay 200 and a service route still answers.
  `AssertServing(baseUrl)` alone is for a service you cannot shut down from the test (a container).
- `TokenContract.Assert(url, token)`: no header, wrong tokens of three lengths, another scheme, an empty value and the header twice (as two
  lines on the wire) give identical `401`s; the right token gets `200`.
- `GoldenJson.Assert(actual, "name")`: compares the **shape** of a reply (names, kinds, nesting; not values or the order of properties)
  with `Contract/name.json` beside the calling test file. Fails with "the wire format changed: if that is deliberate set
  `HALCYON_UPDATE_CONTRACT=1` and say so in the commit"; with the variable set it rewrites the file and the test is inconclusive. A service's
  wire format is a contract from its first release (ADR 0029 point 5).
- `LogCapture`: collects the log while it lives; `Text()` is every message and every exception, for tests that assert what is **not** there (a token,
  a path, SQL).

In process, `ServiceProgram.CreateApp(definition, settings)` builds the service with `settings.Port = 0` for a free port, `app.Start()`
listens, `app.Addresses` says where. The shutdown sequence and the exit codes in a real process are tested with
`ChildProcess` (`ServiceHostProcessTests`).

## A new service's checklist (ADR 0029 point 5, ADR 0032, AGENTS.md rules 10, 11 and 13)

A versioned wire format under `/<name>/v1/` with golden files; a contract test (`HealthContract`, `TokenContract`, `GoldenJson`); TOML
configuration with a sample in `bin/<name>.sample.toml` and a section in `docs/configuration.md`; a Compose service in the same change
(`deploy/compose/compose.yaml` and `compose.dev.yaml`, `halcyon-<name>` in the Dockerfile and the bake file, `.dockerignore`, the DevGrid
message, the container tests that list services, `docs/containers.md`, `docs/architecture.md`, `docs/scaling.md`, the layout table in
`AGENTS.md`); regions reach it with the shared token; no lock held across a network call; a timeout on every call a region makes; and
the scaling position in one line (`scaling: stateless`, `shared-state` or `per-instance with fan-out`): any copy answers any call, state
in MySQL or the shared store, a job that runs once says how, a cache has a bound that holds across copies, SIGTERM drains.
