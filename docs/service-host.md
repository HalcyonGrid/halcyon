# Building a grid-side service on Halcyon.ServiceHost

`src/Halcyon.ServiceHost/` (`Halcyon.ServiceHost`, a library, not a process) carries what every grid-side service built after ADR 0033
repeats, so that a new service is its routes, its settings and its data and nothing else. It is the template for every one of them. The
first service built on it is `Halcyon.OfflineMessages` (`src/Halcyon.OfflineMessages/`; its pages are in [offline-messages/](offline-messages/api.md));
read its `Program.cs` and `OfflineService.cs` beside this page. The grid pages (`Halcyon.GridPages`) and the instant-message bridge (`Halcyon.ImBridge`) are built on it too.

"Halcyon.ServiceHost" is the library's final name; it is concrete code with no interface (AGENTS.md rule 2: it has one
implementation, and the second user is the next service). It references `Halcyon.Framework` (configuration, the health classes) and
`Halcyon.AdminApi` (the hook below), and nothing else. **It opens no database**: a service opens its own MySQL connection from its own
connection-string setting (and, for the same reason as the offline service, not through `ISimpleDB`: a service has its own connection string and its own store; MySqlConnector always connects as `utf8mb4`, so no `CharSet` is set, and `ISimpleDB` itself says `utf8mb4` too).

The inventory service (`Halcyon.InventoryServer`) predates the library and has its own copy of most of this. It is **not** built on the library, and moving it onto it is not done.

## What the host does for every service

| | |
| --- | --- |
| `Main` | `ServiceProgram.Run(args, definition)`: `--health-check` first (the executable is its own container probe, ADR 0028), log4net, the configuration layers, the settings, `Problems()`, the routes, listen, wait for SIGTERM, drain, stop. |
| Exit codes | `0` after a clean stop. `1` for a configuration file that cannot be read, any `Problems()` sentence (each logged as `Fatal`), **an exception from the service's own `ReadFrom` or `Problems()` or from loading the configuration** (`new Uri(...)`, a connection-string builder and `Enum.Parse` all throw with the bad value in the message: one `Fatal` line that names the **type only** and says a value is not valid, never the message, never a runtime abort with a dump; `ServiceStartupContractTests` checks every service for it), an admin API that is enabled and cannot start, **a database that is older than the service's build needs, has no `schema_version` table or was made by a newer major** (the schema gate, `ServiceDefinition.SchemaTargets`, ADR 0047 point 8: one `Fatal` line with the series, the levels and the `hc-database --upgrade` command, before anything listens; an unreachable database is one warning and the start goes on), and a **stop that fails** (a hosted service throws from `StopAsync`: ADR 0028 point 5). `2` when it cannot listen: the port is taken or not allowed, the `listen_address` is a name that does not resolve, or the admin API cannot listen where it was told to. `3` for any other failure while starting: a hosted service added through `ConfigureServices` throws from `StartAsync` (whatever the exception type: the shared store that will not connect, a probe of the database), or the container cannot be built. `4` when a thread that is not serving a request (a timer, a reconnect loop, a hosted service's own thread) throws and nothing catches it, **and when a `BackgroundService` added through `ConfigureServices` faults after start-up** (its `ExecuteAsync` throws: the store's reconnect loop that died). The host watches that task itself, because the wrapper it puts round each hosted service is not a `BackgroundService` and the generic host would not: the fault is one `Fatal` line with the service's name, the exception's type and where it came from, never its message, and the process exits 4 so a supervisor restarts it and readiness never stays `200` with nothing behind it. A fault that comes while the process is already stopping is logged as an `Error` and does not turn the stop into a crash. Only a `BackgroundService` can be watched this way; a plain `IHostedService` that starts its own `Task` must catch and report its own failures. Every one is a `Fatal` line with the exception's **type** and where it came from and never its message, because a database or connection error carries SQL, values and host names; nothing is ever a runtime abort (`134`) with a dump. **What restarts it:** the Compose grid puts `restart: unless-stopped` on every Halcyon service (the shared anchor in `deploy/compose/compose.yaml`), which restarts a container after **any** exit, 0 included, and not after `docker stop` or `docker compose stop`; so a start-up failure (1, 2 or 3) is a restart loop with Docker's back-off, seen as a restart count that rises and a last `Fatal` line in `docker logs`, and a clean exit 0 that nobody asked for (a SIGTERM from outside that is not a `stop`) also comes back. Kubernetes (`restartPolicy: Always`, the default) behaves the same; only a supervisor set to `on-failure` (a systemd unit with `Restart=on-failure`) leaves exit 0 alone and restarts on every non-zero code. The code is for the operator reading `docker ps`, not what decides the restart. |
| Configuration | `-config=PATH`, else `<Util.configDir()>/<definition.ConfigFileName>`; then `HALCYON__SECTION__KEY` variables over it; then the command line over that (`-port=`, `-listen_address=`, `-shutdown_drain_seconds=`, plus the keys the definition lists; **never the token**, which a process listing would show). The settings file may not hold a secret ("Secrets" below). No file is one warning and the environment alone is used. The log names each environment variable that took part, never its value. A TOML syntax error (an unquoted `token = abc-def`, a connection string without its quotes) is one `Fatal` line with the file, the line and, for a `key = value` line whose key looks like a setting's name (lower case with digits and underscores, 40 characters or fewer, and an underscore in it or 16 characters or fewer), the key, and a fixed hint that text goes in quotes: never the text of the line, which may be the secret. **A line that is not `key = value` says "line N is not key = value" and nothing of itself**: a secret pasted on a line of its own is parsed as a key (a base64 token's `==` padding makes the rest a bad value), so the text before the first `=` is never echoed unless it passes that test, and the same holds for a key outside any `[section]` (the sentence gives the line number and the key only when it looks like a name; `ServiceStartupContractTests` pins the base64 case for every service) (the message of the parser, which quotes the tokens it did not understand, is dropped). |
| Common settings | `[Section] listen_address` (`"*"`), `port` (the service's default), `token` (required), `token_file`, `token_previous`, `token_previous_file`, `shutdown_drain_seconds` (0), `behind_tls_proxy` (false). Every key but the token has a default; `Problems()` names the setting and never repeats a secret. **A number is read strictly** (ADR 0016 point 3): `port = abc`, `shutdown_drain_seconds = 1.5` or a value too large is a start-up problem (`Fatal`, exit 1) that names the key, not a warning with the default used (which would listen where nobody asked, or drain for no time); an empty value is "not set". A service reads its own numbers with `ReadInt(config, key, default)` in `ReadFrom`, not `GetInt`. |
| Token quality | A token is **24 to 512 characters, with no space, tab, newline or other control character, and not one character repeated** (`aaaa...`); `Problems()` names the key and what is wrong and never repeats the value. The trailing newline of a `token_file` is stripped first (an editor, `echo`, a `\r\n` file); a newline in an environment variable is not, and is refused, because the token would never match: Kestrel trims a header, so a token with a trailing space or newline would start the service and then refuse every region with no reason given. `token_previous` is held to the same bar. **The test grid's throwaway token** (`halcyon-test-offline-token` in the Compose files, which is published in the repository) passes the bar, and is recognised without the library knowing it: the Compose files read `allow_test_token` from `HALCYON_ALLOW_TEST_TOKENS`, **default `false` (strict)**: the Compose token passes the bar without it, so an operator who sets a weak token of their own and says nothing else is refused, not waved through (`ServiceListsTests` parses the default token out of the Compose files and checks it against the strict bar); `true` is the opt-in for a throwaway that does not pass, and it logs **one warning at every start** that the token may be a published test token and waives the length and repetition checks (never the whitespace one), so a short or repeated token is accepted for a test and nowhere else. No secret is written into the library; a real grid leaves the setting off, and a service started on a weak token then refuses to start. |
| Secrets | **A secret is accepted from the environment or from a file a `<key>_file` key names, and never from the settings file.** `HALCYON__<SECTION>__TOKEN` is the container way; `token_file = "/run/secrets/..."` is a mounted Kubernetes or Compose secret: a file that holds only the token, read **once** at start-up, its trailing newline (`echo`, an editor, `\r\n`) stripped, a relative path relative to the configuration directory (AGENTS.md rule 11), the same pattern as the admin API's `resp_connection_file`. A `token` or `token_previous` written in the TOML file stops start-up (exit 1) with one `Fatal` line that names the key and the file and says where the secret belongs, never the value; an empty `token = ""` is not a secret and is not refused. Setting both `token` and `token_file` is a problem ("set one"); a file that cannot be read is a problem naming the file and the exception type. **A `_file` key that names an empty file** (or one with only a newline) **is a problem** ("is empty"), for the optional `token_previous_file` as much as for `token_file`: it is not "no previous token", because the operator who names a file expects a rotation to be open and the regions still on the old token would be refused with nothing to say why. **A secret file is read at most 4096 bytes** (`ServiceSettings.MaximumSecretFileBytes`): a longer one (a certificate, a log, a device such as `/dev/zero`) is a problem that names the key, the file and the bound, and is never read into memory whole. (A named pipe that never gets a writer would still wait: the process is not yet handling signals at that point and SIGTERM ends it.) The command line never takes the token (a process listing shows it). A service that has another secret (a connection string with its password) lists its key in `ServiceDefinition.SecretKeys` to have it refused in the file the same way. |
| Health | `/health/live`, `/health/startup`, `/health/ready`, GET and HEAD, the contract of ADR 0028 and AGENTS.md rule 10. Start-up completes when the host listens and every `AddStartupCheck` flag the service added is set; readiness is 503 from the moment SIGTERM arrives. No check looks at MySQL or another service. |
| Shutdown | SIGTERM or SIGINT: readiness 503 first, then the service keeps answering for `shutdown_drain_seconds` (the time a balancer needs to notice, ADR 0032 point 6; 0 to 300, default 0), then the listeners stop and wait up to `shutdown_timeout_seconds` (1 to 120, default 10) for requests in flight, which are cut off when it ends, then each hosted service the service added is stopped with **a budget of its own**, `hosted_service_stop_timeout_seconds` (1 to 120, default 10, per hook), and the exit code is 0. The two budgets are separate on purpose: when a request never ends Kestrel uses all of `shutdown_timeout_seconds`, and a store stopped after it would be handed a token that was **already cancelled**, exactly when it needs to flush; so the token a hosted service's `StoppingAsync`, `StopAsync` and `StoppedAsync` get is its own and is cancelled only when its own budget is spent. A hook that ignores the token is abandoned a moment after the budget ends, so a store that hangs cannot hold the process until SIGKILL; either way the stop is reported as **"did not stop within N s"** (a timeout, not an exception type) and the exit code is 1. **A SIGTERM during start-up stops the start**: the hosted services' `StartAsync` are called with a token the signal cancels, so a store that is waiting for a server that is not there ends its wait; nothing was listening, so **there is no drain**, and the exit code is 0 (whatever the start threw once it was told to stop is that stop, not a failure). A `StartAsync` that ignores its token is given `shutdown_timeout_seconds` and then left behind (a warning says so, the host does not release what that start is still using, and the process ends with it), so the process is never held to SIGKILL by a start that hangs: a rolling update of a grid whose store is down ends in seconds, not in exit 137 after the whole grace period. **A second SIGTERM or SIGINT is ignored**: it is logged as "already stopping: ignored" and does not start the stop again, abort the drain or shorten it (cutting the drain short would send traffic to a stopped copy, and a supervisor that signals twice would otherwise defeat it); `SIGKILL` ends a stop at once. **The worst case of a stop** is `shutdown_drain_seconds + shutdown_timeout_seconds + hosted_service_stop_timeout_seconds` (per hosted service, in the worst case that each uses its whole budget: add one more for each further store) plus a second or two to log and exit (the log says the sum, plus a margin of 5 s, when a drain starts), and the container's `stop_grace_period` (Compose) or `terminationGracePeriodSeconds` (Kubernetes) must be **longer** than that or the runtime sends SIGKILL (exit 137) in the middle of it. The Compose file's 30 s covers the defaults (0 + 10 + 10) and a drain up to about 4 s; a service whose copies sit behind a balancer with a longer poll raises both, and a test (`ServiceListsTests`) keeps the Compose grace above the worst case of the defaults. The hosted services a service added stop in the reverse order of their start, **after** the listeners have stopped and the requests in flight have ended or been cut off, so a store connection added through `ConfigureServices` is still open while a request in flight uses it and is released after it (the host's own disposal follows `Stop()`). |
| Limits | Settable per service, with defaults that suit an internal service behind a token (none is Kestrel's "unlimited"): `max_request_header_bytes` (32768, from 1024 to 1048576; over it Kestrel answers `431` itself), `request_header_timeout_seconds` (30, from 1 to 3600: how long a client has to send the headers, so a half-sent request holds a connection no longer), `request_timeout_seconds` (60, from 0 to 3600, 0 is off: after this long `HttpContext.RequestAborted` is cancelled and a `504` is written if nothing was; **a route must pass `RequestAborted` to what it awaits** for this to end it, a synchronous call is not interrupted; **a route that legitimately takes longer opts out or sets its own clock per route**, not by switching the timeout off for the service: `app.MapPost("/x/v1/bulk", handler).DisableRequestTimeout()` (or `[DisableRequestTimeout]` on a handler method), or `.WithRequestTimeout(TimeSpan.FromMinutes(5))` (`LimitsTests.ARouteCanOptOutOfTheRequestTimeoutOrSetItsOwn` runs both); the default stays for every other route; the clock starts after the token guard, so a stranger's request is refused at once and never has one), `keep_alive_timeout_seconds` (120, from 1 to 3600: an idle connection is closed after this; keep it under the balancer's idle timeout, or the balancer reuses a connection the service has closed), `max_concurrent_connections` (1000, from 0 to 100000, 0 is no limit; size it for the regions and balancers that call, not for the internet). **Routes that need no token (a public page, a self-authenticating route) do not change this**: a connection is proven only by the token (or a self-authenticated route's own check), so anonymous traffic to a public route cannot starve a token holder or a probe ("Routes that need no token"). **The health probes are not shut out by it.** Kestrel's own cap refuses whoever arrives over it, and anyone who can reach the port can open that many sockets and say nothing: `/health/live` and the container's `--health-check` are refused like everyone else, the supervisor restarts a healthy process and the outage-by-restart of ADR 0028 point 2 is a ten-line script. So the cap is the host's own (`ConnectionLimiter`, in front of Kestrel's HTTP server, on the service's main address and port as ADR 0028 has it): a connection is **unproven** until a request on it has shown the token, and when the connections open would exceed the cap the **oldest unproven one is closed** to make room (the newcomer's own when it is the only one). A stranger's sockets therefore only take the places a stranger's sockets held; a probe, a new connection with one request, is served; a connection that has shown the token is never closed to make room, and a caller whose connection is not yet proven (the moment between connecting and its first request) can in principle be the one closed under a flood and simply reconnects. Only when **every** place is held by a connection that has shown the token (a real overload by the regions, not an attack) is anyone refused, the probes included: raise the cap, and give the liveness probe room (`failureThreshold`, `retries`). **What bounds the sockets an attacker can keep** is the timeouts, not the cap: a connection that has not sent a complete request header in `request_header_timeout_seconds` (30 s) is closed by Kestrel, an idle keep-alive one after `keep_alive_timeout_seconds` (120 s), a slow body below Kestrel's 240 bytes a second after its 5 second grace; and every one is closed the moment a newer one needs its place. The memory and descriptors a flood can hold are therefore at most the cap, and with a cap of 0 (none) only the timeouts and the operating system's descriptor limit bound it: leave a cap on. The body limit is the builder's `MaxRequestBodyBytes` (1 MiB). The slow-body rate limit is Kestrel's default (240 bytes a second after a 5 second grace). |
| Region token | Every path except the three health paths needs `Authorization: Bearer <token>`, **including paths that do not exist** (an unauthenticated caller cannot tell which routes there are), unless the service declares that a path that matches no endpoint is a `404` (`AnswerUnknownPaths`, "Unknown paths" below: the grid pages do, no other service does). Compared by SHA-256 digest with `CryptographicOperations.FixedTimeEquals`, so the comparison does not short-circuit on length. No header, a wrong token, another scheme, an empty value and the header twice all get the same `401`, headers and bytes, and so does every path that is not exactly one of the three health paths as routing decodes it: `/health/live%3Fx` is the path `/health/live?x` (no query string, a `?` in the path) and is refused, not a `404`; `//`, a trailing `.`, `;`, `%2F` and the rest likewise, for every method (`PathContract`); a path that routing sends to a token-protected endpoint stays refused in every spelling routing accepts (another case, a trailing `/`) (`ServiceResponses.Unauthorized`, `WWW-Authenticate: Bearer`). A service may **declare exempt routes in its code** (public pages, a route that authenticates itself): see "Routes that need no token"; a service that declares none is exactly this. One token per service: a leak of one opens one. The token is never in a URL (a proxy's access log would hold it) and never in the log. Refusals are logged as one warning a minute with a count, the route template and the remote address, so an operator learns that a region has the wrong token. |
| Plain HTTP | The host speaks plain HTTP and has **no TLS option**: Halcyon terminates no TLS itself, a proxy in front does (ADR 0030). So the token and every message cross the network in the clear unless the network under them is private. When `listen_address` is not loopback (`"*"`, the default, included) the host logs **one warning at start-up** saying so, in the words of the admin API's (`docs/configuration.md`), and names the three remedies: a private network that only the regions and the grid can reach (a Compose network the port is not published from, a Kubernetes cluster network a `NetworkPolicy` closes, a firewall), a TLS-terminating proxy in front (a load balancer, an ingress; it holds the certificate and speaks plain HTTP to the copies behind it, which is also how several copies are balanced, ADR 0032), or `listen_address = "127.0.0.1"` for a service on the same machine as its callers. An operator who is already one of those says so with `behind_tls_proxy = true` (`[Section] behind_tls_proxy`, or `HALCYON__<SECTION>__BEHIND_TLS_PROXY`, a strict boolean, **default false**): the warning is then not logged and one information line records that the setting was the reason, so a log reader can tell a decision from an oversight. The setting changes nothing else, and the warning's text names it. The Compose test grid sets it `true` for the services it runs, with a comment: the Compose network is private and the port is not published. It is said once per start, not once per request. Never publish a service's port to the internet. |
| No leaks | Kestrel with no logging providers but log4net. An unhandled exception becomes a fixed `500` (`{"error":"internal_error"}`) and one `Error` line with the exception's **type**, the top stack frame's method, the HTTP method, the **route template** and the remote address. Never a path, header, query string, body or exception message (a `MySqlException` carries SQL and the values being stored). A body over `MaxRequestBodyBytes` (1 MiB unless the service sets it) is `413` before the route runs. |
| Admin API | Optional: `builder.AdminApi(groups)`, below. |
| Metrics | `[Metrics]` (`otlp_endpoint`, `otlp_protocol`, `export_interval_seconds`, `otlp_headers`: [docs/metrics.md](metrics.md), ADR 0038) is read from the service's own configuration layers and a mistake in it is a `Problems` sentence, exit code 1. `ServiceProgram.Run` starts the OTLP export after the settings are valid and stops it after the drain and the stop, so the last values are sent; the service name is `definition.MetricsServiceName` (default `halcyon-` and the section in lower case). The built-in ASP.NET Core meters (request duration by route, Kestrel connections) are exported with no code in the service. A service's own instruments are a metrics class and catalog rows (docs/metrics.md, "Adding an instrument"). The host adds **no route** for metrics: export is push only |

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

## Routes that need no token

**By default nothing is exempt**, and a service that declares nothing behaves exactly as the "Region token" row says: every path but the three health
paths needs `Authorization: Bearer`, and every other request gets the one `401`. Three kinds of service need an exception, and only these three:

- a **public page** that a viewer's embedded browser fetches with no token (the grid pages' splash, terms of service, about, help and status);
- a **public form** that a stranger's browser posts to with no token (the grid pages' sign-up page, `/signup`, and the status page of the approval queue, `/signup/status`);
- a route that **authenticates itself** because its caller cannot send a header: the region's offline module appends `/SaveMessage/` to the
  configured `OfflineMessageURL` and sends nothing else, so a service that is that URL carries a shared secret in the path and checks it itself.

A service declares its exemptions **in its own code, in `configure`, with `builder.ExemptFromToken(...)`**: never from configuration (an operator's
typo must not open a route), never from a request, and never by the host guessing. The declaration is a fixed list:

```csharp
builder.ExemptFromToken(
    TokenExemptRoute.Prefix("/pages/", TokenExemptionMode.Public, "GET", "HEAD"),       // the endpoints under /pages/ (/pages/{name}); not /pages, not /pagesX
    TokenExemptRoute.Exact("/terms", TokenExemptionMode.Public, "GET", "HEAD"),         // the /terms endpoint, as /Terms/ too
    TokenExemptRoute.Prefix("/offline/", TokenExemptionMode.SelfAuthenticated, "POST")); // /offline/<secret>/SaveMessage/
builder.MapRoutes(app =>
{
    app.MapMethods("/pages/{name}", new[] { "GET", "HEAD" }, ...);                       // map HEAD too: routing's 405 is not let through
    app.MapPost("/offline/{secret}/SaveMessage/", async (HttpContext context, string secret) =>
    {
        if (!TokenGuard.SecretMatches(secret, expectedSecret))                           // the host's constant-time comparison, before anything else
        {
            await ServiceResponses.WriteUnauthorizedAsync(context);                     // the host's 401, byte for byte
            return Results.Empty;
        }
        context.MarkConnectionAuthenticated();                                          // optional: see "Limits" below
        ...
    });
});
```

| | |
| --- | --- |
| A route is | an **exact path** or a **fixed prefix** (ends in `/`, at least one segment; `/` alone is refused), the **methods** it takes, and a **mode**. |
| Methods | `Public` takes `GET` and `HEAD` only; `SelfAuthenticated`, `PublicForm` and `Session` take `GET`, `HEAD` and `POST`. Upper case, each once; nothing else can be named. |
| `Public` | Nothing to check: the page is the same for everyone. |
| `PublicForm` | A form a stranger posts to (ADR 0051 decision 1.4). The page is public like a `Public` one; the `POST` is **bounded by the host before the route reads a byte**: one content type, `application/x-www-form-urlencoded` (any case, any parameters such as a charset; any other, or none, is `415` with `{"error":"unsupported_media_type"}`), and a body of at most `TokenExemptRoute.MaximumFormBytes` (16 KiB; a declared length over it is `413` at once with `{"error":"too_large"}`, and a chunked body that runs over it is cut off at the bound and answered `413` when the route reads it). What the host cannot know is whether the post proves that its form was fetched from here: that is the route's own **form token** (the grid pages derive it from a cookie and a key), and a route that takes a `POST` must refuse one with no proof with a status that is not the host's `401`, **setting no cookie, echoing nothing it was sent, and changing nothing**. The contract proves it: a `PublicForm` route that takes `POST` must have an `ExemptProbe` with a `NoTokenFormBody` (and a `NoTokenFormStatus`, `400` by default), and `ExemptContract` posts that body with the form content type and requires the status, no `Set-Cookie`, no echo, the `413` for a body over the bound and the `415` for each other content type. A connection is not proven by it (as for `Public`): a stranger's form post never earns a connection a place against the connection cap. |
| `Session` | A page for a visitor who holds a session cookie (ADR 0051 decision 10.7, brief 123 item C4 stage 2). The host takes and checks **no credential**: the cookie is the route's. What the host promises is that a visitor with **no cookie, an unknown one or a malformed one is never refused with the host's `401` and never gets an error from the host**: the route answers its own plain page (`200`), and the contract proves that it answers the same bytes whichever of the three it was (a page that said which would tell a guesser something). A `POST` is bounded exactly as a `PublicForm`'s is (one content type, 16 KiB, `415` and `413` before the route reads a byte), and a route that takes one must refuse a post that carries no proof of its own (a cookie and an anti-forgery value, or a sign-in token that is no good) with a status that is not the host's `401`, setting no cookie, echoing nothing and changing nothing: the same `NoTokenFormBody` probe proves it. `ExemptContract` also sends every `GET` and `HEAD` probe with each of thirteen cookie headers (an unknown value, an empty one, none at all, `;;;`, `=`, a 4,000-character value, two `Cookie` headers) and requires the probe's own status and the no-cookie body each time. A connection is not proven by it. The grid pages' `/session`, `/account`, `/account/sign-out` and the five forms of the account page that change something (`/account/password`, `/account/terms`, `/account/invites`, `/account/invites/revoke` and `/account/invites/clear`) are of this kind ([grid-pages.md](grid-pages.md#the-signed-in-built-in-browser-session-account-and-accountsign-out)). |
| `SelfAuthenticated` | The service's own endpoint checks a credential (a secret in the path, compared with `TokenGuard.SecretMatches`, which is constant time over SHA-256 of both values as the token is, at least 32 URL-safe random characters, from the environment or a `_file` key, never logged) and refuses a missing or wrong one with `ServiceResponses.WriteUnauthorizedAsync`, so a stranger cannot tell its refusal from the host's. The secret sits in the path, so it appears in the request line of any proxy's access log in front of the service: terminate it where logs are yours, or rotate it as the token is rotated. The host logs the route **template**, never the path, so the host's log never holds it. |
| Declared in code | The list is part of the service; the start-up log says what is public, by template (`GET,HEAD /pages/* (public)`, `GET,HEAD,POST /signup (public form)`, `GET,HEAD,POST /session (session)`), once, and the declaration is in the pull request that adds it. At most 32. |
| Start-up validation | A declaration that **overlaps a reserved name** stops the service (`Fatal`, the templates, exit code 3): the health namespace (`/health`, `/health/...`), the admin API's `/v1`, and `/admin`, compared without regard to case because routing is case-insensitive. Two exempt routes that could match one path (the same path, a path under a prefix, a prefix inside another) are refused too. A path that is not plain (below) is refused when the route is declared. |

**How a request is matched: an exemption follows what the router decided** (the owner's rule of 2026-12-16). ASP.NET Core routing ignores case and accepts a trailing `/`, so `/Terms` and `/terms/` reach the `/terms` endpoint; the guard asks which endpoint routing matched and whether a declared route describes it, never whether the typed path is the declared string, so an exemption can be neither looser nor stricter than routing. All of these must hold, or the request goes on to the token check and gets the one `401`:

1. The method is exactly one of the route's (case matters; `get` is not `GET`).
2. **Routing matched one of the service's own route endpoints to the request, and the route describes it** (`TokenExemptRoute.Describes`, on the endpoint's route pattern as the service mapped it, `RoutePattern.RawText`). An **exact** route describes the endpoint whose pattern is its path, compared without regard to case and to one trailing `/`. A **prefix** route describes every endpoint whose pattern **begins with** the prefix (without regard to case), so `/pages/` describes `/pages/{name}` and `/pages/{**rest}` and does not describe `/pages`, `/pagesX/{name}`, `/{name}` or `/{**rest}`: the prefix is a statement about the endpoints the service mapped under it, and the typed path decides nothing. A request that routing sent to any other endpoint (a token-protected one, a wildcard, a sibling) is **never** exempt, whatever it looks like, and in every spelling.
3. The decoded path is **clean** (`TokenExemptRoute.IsCleanPath`), as before: at most 1024 characters, starting with `/`, only `A-Z a-z 0-9 - . _ ~ /`, no empty segment (`//`), no segment made of dots (`.`, `..`). No `%` (Kestrel leaves `%2F` encoded in the path, and a handler that decodes again turns it into a separator), no `;`, `?`, `\`, control character or non-ASCII letter. So a prefix route cannot be walked out of with `..%2f` and a name cannot smuggle a separator; a page name that needs a space or an accent does not fit and is not served without a token. (Kestrel removes `.` and `..` segments before routing: `/pages/../x` is the path `/x` and is judged as that.)
4. A request that routing matched to **no endpoint** (a clean path under a prefix that nothing serves) and one whose method the endpoint does not take (routing's `405`, which is not a route endpoint) get the `401`, not a `404` or a `405`, so the answer does not say what is there, unless the service declared that unknown paths are `404` ("Unknown paths", below). (A service that maps a catch-all under a prefix answers whatever is under it: keep token-protected routes outside every exempt prefix, and prefer exact paths.)

**A self-authenticated route and a spelling.** A hook whose secret is in the path is reached as `/Offline-Hook/<secret>/SaveMessage` too, because routing says so; the endpoint still compares the secret (case matters there) and answers a wrong one with the host's `401` bytes, so the other spelling is no way round the check, and `ExemptContract` sends every `WrongCredentialTarget` in the other spellings to prove it.

**Unknown paths.** The rule that every path needs the token, "so an unauthenticated caller cannot tell which routes there are", suits the private services. The grid pages are the grid's public web face, where a browser asks for `/favicon.ico`, `/robots.txt` or a mistyped address, and a token refusal plus the region-token warning for each would be wrong. A service may declare, **in code**, `builder.AnswerUnknownPaths(answer)` (nothing by default; the grid pages declare it, no other service does): a request that matches **no endpoint** is answered by the service's own `answer`, with the status already `404`, **with no token asked, no refusal counted and no line logged** (the start-up log says once that the service does it). It never applies to a path that matches an endpoint: a token-protected route, written in any spelling routing accepts, is still the `401`, and so is a known path with a method it does not take. The answer says nothing of the request (no path, no query, no header, nothing a visitor typed), and no service writes a line per `404`.

**Writing a self-authenticated route.** Four rules, each with a test:

1. **Check the credential first, with the host's helper.** `TokenGuard.SecretMatches(supplied, expected)` compares the SHA-256 digests of both values with
   `CryptographicOperations.FixedTimeEquals`, as the token guard does, and an empty or missing expected secret matches nothing. Do not write your own comparison.
2. **The endpoint takes `HttpContext` and reads the body itself, after the check.** A handler that binds a typed body parameter (`(Save body) => ...`,
   `[FromBody]`, a `JsonElement`) has the framework read and parse the body (up to `MaxRequestBodyBytes`, 1 MiB) **before** the handler runs: every anonymous
   request costs a parse, and a malformed body is a `400` to a stranger who has no secret while a well-formed one is a `401`, which tells the stranger that the
   path is a live hook and what it takes. Take `HttpContext`, call `SecretMatches`, refuse, and only then read and parse. The contract enforces it: for a
   self-authenticated route that takes `POST`, `ExemptProbes()` must include an `ExemptProbe` with a `WrongCredentialTarget` (the probe's target with the secret
   altered), and `ExemptContract` sends it a malformed body, an empty one, a valid one and a large one: each must be the host's byte-identical `401`.
   (`ContentType` on the probe is the body's type, `application/json` unless the route takes another.)
3. **Refuse with `ServiceResponses.WriteUnauthorizedAsync(context)`.** It writes the host's `401` bytes and also **counts the refusal in the host's own counter**, the one
   the token guard uses: one warning a minute with the number of refusals, the method, the route **template** and the remote address, so an operator sees a
   caller with the wrong secret or someone guessing. It never logs the path or the secret (`SelfAuthenticationTests`). A route that answers its own 401 some other
   way is neither counted nor byte-identical.
4. **The secret is a route parameter under a fixed first segment, never a literal in a template.** Map `/offline-hook/{secret}/SaveMessage/` and declare the
   prefix `/offline-hook/`; do not declare `TokenExemptRoute.Exact("/offline-hook/<the secret>/SaveMessage/", ...)`, and do not build a route template or a prefix
   from the configured secret. Templates are what the host writes to the start-up log (`GET,HEAD ... (public)`), to the `Fatal` line of a refused declaration and to every
   `Error` and `Warn` line about a request: a secret in a template is a secret in the log. The host cannot tell a secret from a name, so this is a rule for the
   author and for the review, not a check.

**What the host still does for an exempt route.** Everything else: the request limits (body size `413`, header size, header and keep-alive
timeouts), the request timeout (its clock starts after the guard, so an exempt route has one), the connection limiter, the catch-all (an exception is
the fixed `500` and one `Error` line with the exception's type, where it came from, the method, the route **template** and the remote address: never a
path, a query string, a header, a cookie, a body or a message), the no-logging-providers rule, `Server` header off. The host writes no access log; a
service that adds one for its public pages must log the template, not the path or the query string. The host never echoes a token or any header
into a response, and a token sent to an exempt route is not read.

**Limits and the connection limiter** (the rule, which `ExemptConnectionLimiterTests` pins). A connection is **proven** only by a request that carried the
token to a route that checks it, or by a self-authenticated route that compared its credential, found it good and called `context.MarkConnectionAuthenticated()`
(**only after** the comparison: before it, every anonymous socket would get the protection). A request to a public route proves nothing, however often it is
sent; neither does a health request, a refused request or a wrong secret. When the connections would pass `max_concurrent_connections`, the **oldest
unproven connection is closed** to make room, the newcomer's own when it is the only one. So (1) anonymous traffic to a public route is made of unproven
connections and can only close other unproven ones: it cannot starve a token holder or a region that proved itself, and one that did prove itself keeps
its connection; (2) a health probe is a new connection, the newest unproven one, and is served exactly as when the cap is full of idle sockets; (3) a reader
of public pages can be closed to make room under a flood and reconnects. What the rule cannot do is keep one anonymous reader from crowding out another:
that is the route's own rate limit, or the proxy's. A route that is exposed to the internet goes behind a proxy that limits it (the host's cap is on
connections, not on requests).

**What a public route must still do for itself.** The host stops nothing a public route does wrong with the request it is let through:

- **Its own rate limiting**, and an answer that is cheap: a public page is reachable by anyone who can reach the port. Serve fixed content from memory
  or a file the service reads at start-up, not a database query per request. Put a proxy or a CDN in front when the port is reachable from the internet.
- **No secret in a response**, ever: no token, no connection string, no stack trace, no path of a file, no other user's data, no setting that an
  operator might have put a credential in. A page is built from an allow-list of fields, not from a settings object.
- **Names come from an allow-list.** A request never names a file: look the name up in a fixed set and answer `404` for the rest (the host's guard is not
  a substitute for this; a catch-all under a prefix would otherwise serve what the name points at).
- **Caching headers**: a page is `Cache-Control: public, max-age=N` with an `N` the operator can live with, a status page a few seconds, and nothing
  that varies by caller is cached publicly. `X-Content-Type-Options: nosniff`, and a `Content-Security-Policy` suited to the page. The host adds none of
  these, because they depend on the page.
- **Only `GET` and `HEAD`** (map `HEAD` as well as `GET`, or the host answers `401` to it), no state changed by a `GET`, and a body in a `POST` only on a
  self-authenticated route that has checked its credential first.
- **No query string trusted**: a public route reads none, or validates each parameter; the host does not log it, and neither does the route.
- **A self-authenticated route** (the four rules in "Writing a self-authenticated route") compares its credential before it reads the body or touches a store, refuses with the host's `401` bytes whatever is
  wrong (a missing secret, a wrong one, a secret of the wrong length, a name that does not exist), and rate-limits failures itself if the secret is
  short enough to guess.

## Building a service

**A service is an executable project with three files of its own besides its routes**, and without the third it has no log:

```xml
<!-- Halcyon.MyService.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <AssemblyName>Halcyon.MyService</AssemblyName>
  </PropertyGroup>
  <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /></ItemGroup>
  <ItemGroup><ProjectReference Include="../ServiceHost/Halcyon.ServiceHost.csproj" /></ItemGroup>
</Project>
```

- `Program.cs` (below), the settings and definition (below), and **`app.config` with a `<log4net>` section**: copy `src/Halcyon.OfflineMessages/app.config`
  (a console appender, INFO). The SDK copies it beside the executable as `Halcyon.MyService.dll.config`, and that is the only place log4net looks. **A
  service shipped without it has no log at all**: log4net finds nothing to configure and drops every message, so the process runs (or fails) with an exit
  code and nothing to say why. The host cannot log that, so when the repository has no appender after configuring it writes **one line to standard
  error** at start-up ("no log4net configuration was found for this executable, so the service has no log ...", `ServiceLogging`, `LoggingSetupTests`);
  seeing it means the `app.config` is missing from the project or has no `<log4net>` section. The container images replace the file with the container
  configuration (one console appender to stdout, `docs/containers.md`), so an image has a log whatever the project ships; a bare-metal install does not.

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
            CoreConnectionString = ReadSecret(section, "core_connection_string", CoreConnectionString); // a secret: environment or core_connection_string_file
    }

    public override IEnumerable<string> Problems()
    {
        foreach (string problem in base.Problems())
            yield return problem;
        if (string.IsNullOrWhiteSpace(CoreConnectionString))
            yield return "[MyService] core_connection_string is not set (set " + EnvironmentName("core_connection_string") + ", or core_connection_string_file).";
    }
}

// The definition: names, the file, how settings are read, what the service adds.
public static readonly ServiceDefinition<MySettings> Definition = new ServiceDefinition<MySettings>(
    section: "MyService", logTag: "MY SERVICE", configFileName: "myservice.toml",
    readSettings: MySettings.FromConfig,
    configure: (builder, settings) =>
    {
        builder.MapRoutes(app => app.MapGet("/my/v1/status", () => Results.Json(new { service = "my-service", contract = 1 })));
    })
{
    // A service's own secret (a connection string with its password) is refused in the settings file like the token.
    SecretKeys = new[] { "core_connection_string" },
};
```

`builder` (a `ServiceAppBuilder`) offers:

- `MapRoutes(Action<IEndpointRouteBuilder>)`: the service's routes; they are behind the token already. Use typed `System.Text.Json`
  results; build no XML or JSON by joining strings.
- `AddStartupCheck(name)`: a `HealthFlag` that holds `/health/startup` and readiness back until the service has done its own in-process
  set-up. Not a check of the database (rule 10: an outage restarts nothing).
- `MaxRequestBodyBytes`: the body limit.
- `ExemptFromToken(params TokenExemptRoute[])`: the routes that need no token, declared in code and nothing by default: "Routes that need no token", below.
- `AnswerUnknownPaths(Func<HttpContext, Task>)`: a request that matches no endpoint is answered `404` by the service, with no token asked and nothing logged; nothing by default (every unknown path is the `401`): "Unknown paths", below.
- `ConfigureServices(Action<IServiceCollection>)`: **the seam**. The host does not provide what a service needs beyond the above; the
  service adds it here. The settings object is registered under its own type and `HealthState` as itself, so a route can take either as
  a parameter.
- `AdminApi(groups)`: below.

### The shared store

`Halcyon.SharedStore` (`src/Halcyon.SharedStore/`, a Valkey or Garnet connection, ADR 0032 and 0034) exists, and the host does not reference it: a service that wants it references the library and
opens the connection itself at its composition root, as the instant-message bridge does (`SharedStoreConnection.Open(settings.SharedStore, SharedStoreFeatures.Counters, ...)` when its own `[SharedStore]` section is
configured, otherwise nothing). There is no `AddSharedStore` extension and the host adds none; anything a service registers goes through the same seam, `builder.ConfigureServices(...)`.

A service that works without it (the offline message service does: its state is MySQL, and it does not reference the library) never opens a connection, and a grid with no store configured starts it as it
does with none. Anything the store needs at start-up that is not a probe (see rule 10) goes in an `AddStartupCheck` flag the service sets
itself.

**The store connects in a hosted service, and the host maps its failure.** What the store opens when the process starts is an
`IHostedService` added in that same seam (`services.AddHostedService<...>()`), not a second start-up path. If its `StartAsync` throws, **whatever
the type** (a `RedisConnectionException`, a `SocketException`, an `IOException`), the host logs one `Fatal` line with the hosted service's name and
the exception's type and where it came from, never its message, and exits with **3**; it is never mistaken for "cannot listen" (2) because the host
wraps each hosted service the service added, and it is never an abort. **A service written to `IHostedLifecycleService` is supported**: the wrapper forwards `StartingAsync`, `StartAsync`,
`StartedAsync`, `StoppingAsync`, `StopAsync` and `StoppedAsync` to it (a failure of `StartingAsync` or `StartedAsync` is the same exit 3, type and place only), so a
store library that connects in `StartingAsync` initialises. Only plain registrations are wrapped: a keyed hosted service (`AddKeyedSingleton<IHostedService>`) is
left as it is and gets none of this. A store that is optional and may be away at start-up connects in the
background after `StartAsync` returns (and sets its `AddStartupCheck` flag when it has), so an outage restarts nothing (rule 10).

**Stop order.** On a stop the host runs, in this order: readiness `503`; the drain (`shutdown_drain_seconds`); the admin API's listener; the
service's listeners, which stop accepting and let the requests in flight finish for up to `shutdown_timeout_seconds` and then cut them off;
**then the hosted services the service added, in the reverse order they started** (a store added first stops last), each with its own `hosted_service_stop_timeout_seconds` and not what is left of the listeners' (the two are separate budgets, so a request that never ends cannot spend the store's); then the container is
disposed. So a request that is being answered when the stop begins still has its store connection (`StopOrderTests` runs exactly that), and
the connection is released only after the last request has ended or been cut off. A hosted service that throws from `StopAsync` makes the exit
code `1`.

### The admin API hook

`builder.AdminApi(IEnumerable<AdminApiRouteGroup> groups)` does what the grid servers do (`src/Halcyon.UserServer/Main.cs`): the
`[AdminApi]` settings are read from the **environment only** (one installation sharing a file between processes must not start a
second listener on one address), it is off unless `HALCYON__ADMINAPI__ENABLED=true`, it starts with the host, reports `503` on
`/v1/health` while the host drains (`isUp = () => !health.IsShuttingDown`) and stops when the host does. The group names are the fixed list
of `AdminApiRouteGroup.Names`; a service with none passes none (the listener still serves `/v1/health` and `/v1/capabilities`). The offline
service hosts none: its operator route would need a group and scopes it does not have. The instant-message bridge hosts one, `im` (`builder.AdminApi(new[] { ImRoutes.Group(store) })`, with `im:read` and `im:write`: [admin-api.md](admin-api.md)); its route group lives in the bridge, not in the shared `AdminApiHosting` access groups.

## Testing a service

`tests/Halcyon.ServiceHost.Tests/Contract/` is the contract-test scaffolding. A service's own test project compiles it in
(`<Compile Include="../Halcyon.ServiceHost.Tests/Contract/*.cs" Link="Contract/%(Filename)%(Extension)" />`, and
`<Compile Include="../Halcyon.IntegrationTests/ChildProcess.cs" Link="Shared/ChildProcess.cs" />` for the real-process half, as the
integration tests' `ChildProcess` is compiled into the viewer tests), and a service's tests do not restate any of it. **A second service's
tests are its golden file, its own routes, and three short derived classes**, one for each base class below, so that a new service gets every
contract by deriving and calls none of the static helpers by hand; `Halcyon.OfflineMessages.Tests` is the example (`OfflineContractTests`, which derives
`ServiceContractTests<OfflineSettings>` and adds the status route's golden file, and `OfflineHostContractTests`, which holds the other two).

**The static helpers** behind `ServiceContractTests` (it calls them for you; call them directly only from a test that has started a service in some
other way, with `ServiceProgram.CreateApp(definition, settings)`, `settings.Port = 0`, `app.Start()`, `app.Addresses`, or has one you cannot shut down from the test):

- `HealthContract.Assert(baseUrl, beginShutdown, stillAnswersUrl, token)`: the three paths, GET and HEAD, status, content type and exact
  bodies; readiness 503 after the shutdown call while liveness and the latched start-up stay 200 and a service route still answers.
  `AssertServing(baseUrl)` alone is for a service you cannot shut down from the test (a container).
- `TokenContract.Assert(url, token, previousToken: ...)`: no header, wrong tokens of three lengths, another scheme, an empty value and the header
  twice (as two lines on the wire) give identical `401`s; the right token gets `200`; with a previous token (a rotation) it passes too and a third
  token, of any length, gets the same `401`.
- `PathContract.AssertEverythingButTheHealthPathsIsRefusedIdentically(baseUrl, route)`: written on the wire by hand (a client would normalise the
  target), the unknown path, `HEAD`, `OPTIONS` and every other method, 25 ways of writing a path that is not a health path (`%3F`, `//`, a
  trailing `/`, case, `;`, `%2F`...), a token in the query string, a cookie and forwarding headers: all the byte-identical `401` (or, for a service that
  declared `AnswerUnknownPaths`, its `404` where no endpoint matches, the `401` where one does), the service's own route in another case and with a
  trailing `/` (still the `401`, never a `404`), while the real health paths stay open with a query string.
- `GoldenJson.Assert(actual, "name")`: compares the **shape** of a reply (names, kinds, nesting; not values or the order of properties)
  with `Contract/name.json` beside the calling test file. An array is shaped by its **first element** (the others are not checked), and a golden file with an **empty array** matches only an empty reply and
  pins nothing about what an element looks like, so pin a reply that has at least one element. Fails with "the wire format changed: if that is deliberate set
  `HALCYON_UPDATE_CONTRACT=1` and say so in the commit"; with the variable set it rewrites the file and the test is inconclusive. A service's
  wire format is a contract from its first release (ADR 0029 point 5).
- `LogCapture`: collects the log while it lives; `Text()` is every message and every exception, for tests that assert what is **not** there (a token,
  a path, SQL). It sees what is logged in the test's own flow of execution (it marks the flow with a log4net `LogicalThreadContext` property that
  follows tasks and threads), so captures in tests running side by side do not fill each other. Lines from threads that inherit no mark (Kestrel's
  request threads) go to the capture only when it is the **only** one alive and to none when several are, so a test that asserts on what a service
  logged while answering a request must not run in parallel with another capture, and **must create the capture before it starts the service**.

**Deriving from a base class** (the service inherits every test by saying how it starts). There are three, and a service derives from all three:

- `ServiceContractTests<TSettings>`, **the HTTP contract, in process on a free port**: give it the `ServiceDefinition`, a `ValidSettings()` (everything
  the service needs to start, with a token that passes the host's checks; the host sets the address and a free port) and a `ServiceRoute` that needs the
  token and answers `GET` with 200, and it runs `HealthContract` (the three paths, GET and HEAD, exact bodies, readiness 503 on shutdown while the route
  still answers), `TokenContract` (every wrong token, the right one) and **the rotation case** (either token passes, a third gets the identical `401`) and
  `PathContract` (25 ways of writing a path, every method) against the running service, with no call from the service's own tests. The running service
  is `App`, `BaseUrl` and `ServiceToken` for the derived class's own tests (its golden file, its other routes). A service that opens a store in a
  hosted service gives `ValidSettings()` one that starts without a server. Mutating the token guard so that a path is let through fails the inherited
  `PathContract` test in `Halcyon.OfflineMessages.Tests`, which is how it was checked.

  **The exemptions** (`ExemptContract`, inherited through `ServiceContractTests`): a service that declares none (the default; the offline service) is shown to
  refuse every path it might leave open (`/`, `/splash`, `/terms`, `/pages/x`, `/hook/secret/save/`...) with the one `401`, whatever the method. A service that
  declares some overrides `ExemptProbes()` with one `ExemptProbe(method, target, expectedStatus, body)` for each declared route (a status that is **not** 401: a
  probe that got the guard's own answer would prove nothing; a declared route without a probe fails the test), and the contract then shows that the probe
  is let through with no token, that the token sent to it is not echoed, that the probe is let through in every spelling routing accepts (upper case, a trailing `/` added or taken away), and that every other method and every near-miss of the declared path or prefix gets
  the byte-identical `401` of an unknown path (a trailing `.`, `//`, `;`, an encoded `?`, `%2e`, `%2F`, `%C3%A9`, a prefix without its slash, `/pagesX`,
  `/pages/../health`, `..%2f`, a name of 1000 characters, a lower-case method). The requests are written on the wire by hand (`RawHttp`).

- `ServiceStartupContractTests<TSettings>`, **in process** and quick: give it the `ServiceDefinition`, a token and a valid environment, and it runs
  `ServiceProgram.Run` for each way a start-up fails: a listen address that does not resolve (exit 2), a port that is taken (2), a hosted service
  that throws from `StartAsync`, of five exception types, `SocketException` and `IOException` included (3, the message never logged), a bad setting
  (1), a mistyped number (1), a token written in the settings file (1), a TOML syntax error that must not print a fragment of the value (1), **a secret
  pasted on a line of its own** (a base64 token with its `==` padding: the parser reads it as a key, and the message must say only "line N is not key = value"),
  and **a `ReadSettings` that throws** (four exception types, the message quoting a password: exit 1, one `Fatal` line with the type only, never a runtime abort).
- `ServiceProcessContractTests`, **the real executable in a child process** started the way a container starts it (a `ServiceProcessSpec`: the
  project, the section, a token, a route, the other required settings in the environment): SIGTERM turns readiness `503` while the route still
  answers for the drain and then the exit code is 0; **a second SIGTERM is ignored** and the drain runs once, to its end; no drain stops at once;
  the environment alone configures a process and the command line wins; no token is exit 1; an unresolvable address is exit 2 and not an abort;
  a mistyped number is exit 1; a token in the settings file is refused; a mounted token file works; and the token is never in the output.
  The drain tests **cannot pass falsely under load**: they wait for the log line that says the drain began, they check state during it, and they
  assert that the time since the signal is *at least* the drain (10 s), which a slow machine can only make larger; a slow machine can fail a check
  that a fast one passes, never pass a drain that did not happen. Linux and macOS (the signal is `kill(2)`).
- `ServiceProcessHarness` is the pattern on its own, for a service's own process tests: `new ServiceProcessHarness(spec)`, `Start(port, extraEnvironment,
  arguments)` (the settings in `HALCYON__SECTION__KEY` variables, the token in a file, no settings file, `-config=` at a file that is not there),
  `StartWithFile(toml, environment)`, `Get(url, withToken)`, `Variable(key)`; then `process.Signal(ChildProcess.SigTerm)`, `process.Output()`,
  `process.WaitForExit`, `process.ExitCode`. Disposing it kills what it started and removes its directory.

`tests/Halcyon.ServiceHost.TestService/` is a trivial service as an executable that can be told to fail in each way a service can
(`HALCYON_TESTSERVICE_FAULT`: a hosted service that throws when it starts or stops, a thread that crashes, a `BackgroundService` that faults after
start-up, a `StartAsync` that never returns (with and without looking at its token), a service written to `IHostedLifecycleService`, a store whose
`StopAsync` is slow or never ends, a `ReadSettings` that throws, a request that never ends). The host's own process tests (`ServiceHostProcessTests`)
use it for the exit codes 1, 3 and 4, the failed stop, the SIGTERM during start-up, the stop budgets and the request cut off by the stop timeout; a
service does not copy it, but a service whose own hosted service can fail in one of those ways (the shared store) writes the same process test with
`ServiceProcessHarness` against its own executable. `ChildProcess.FreeTcpPort()` never hands the same port out twice in a process and `FreeTcpPorts(n)` chooses several
together (another test process can still take a port between the probe and the use: the cause of an "address already in use" once in a long while).

## A new service's checklist (ADR 0029 point 5, ADR 0032, AGENTS.md rules 10, 11 and 13)

An `app.config` with a `<log4net>` section (copy the offline service's: **without it the service has no log**, and the host can only say so on standard error); a versioned wire format under `/<name>/v1/` with golden files; a contract test (`HealthContract`, `TokenContract`, `GoldenJson`); TOML
configuration with a sample in `bin/<name>.sample.toml` and a section in `docs/configuration.md`; a Compose service in the same change
(`deploy/compose/compose.yaml` and `compose.dev.yaml`, `halcyon-<name>` in the Dockerfile and the bake file, `.dockerignore`, the DevGrid
message, the container tests that list services, `docs/containers.md`, `docs/architecture.md`, `docs/scaling.md`, the layout table in
`AGENTS.md`); regions reach it with the shared token; no lock held across a network call; a timeout on every call a region makes; and
the scaling position in one line (`scaling: stateless`, `shared-state` or `per-instance with fan-out`): any copy answers any call, state
in MySQL or the shared store, a job that runs once says how, a cache has a bound that holds across copies, SIGTERM drains.

**Exempting a route from the token** (only a public page or a route that cannot send a header; "Routes that need no token"): say so in the
pull request, because it is the one change that opens a path; declare it in code with `ExemptFromToken`, as an exact path where you can; give each route an
`ExemptProbe` in the derived `ServiceContractTests` (the contract then proves every near-miss is refused); a public route does its own rate limiting, serves
from an allow-list, puts no secret in a response and sets its caching headers; a self-authenticated route compares its credential in constant time, refuses
with `ServiceResponses.WriteUnauthorizedAsync` and calls `MarkConnectionAuthenticated` only after the comparison; the container's port stays unpublished
unless a proxy in front limits the public routes. A service that exempts nothing says nothing: the inherited contract proves every path needs the token.
