# Metrics

Every Halcyon process can export metrics over OTLP, the OpenTelemetry protocol, to a receiver you run: Prometheus 3, the OpenTelemetry
Collector, or anything else that speaks it. This page is the contract with operators (ADR 0038): the settings, the resource attributes
every process carries, the built-in meters and the catalog of Halcyon's own instruments. A dashboard or an alert written against a name
here keeps working; renaming or removing one is a breaking change with a release note.

Export is **off by default**. With no endpoint set, nothing from the OpenTelemetry SDK is started and a process pays almost nothing for
the instruments in its code. Nothing is scraped and no process serves a metrics page: metrics are pushed, so no route is added to any
port (ADR 0038 point 2). A statistic is read from the metrics backend, which holds every instance's numbers over time.

## Settings

The same four keys in every process, in a `[Metrics]` section:

| Key | Default | Meaning |
| --- | --- | --- |
| `otlp_endpoint` | empty | The receiver's base URL, for example `http://collector:4318` or `http://prometheus:9090/api/v1/otlp`. Empty means no export. For `http/protobuf` the signal path `v1/metrics` is added (unless the URL already ends with it); for `grpc` the URL is used as given. It must be an absolute `http` or `https` URL with no user name or password in it |
| `otlp_protocol` | `http/protobuf` | `http/protobuf` or `grpc` |
| `export_interval_seconds` | `15` | How often the metrics are sent, 1 to 3600 |
| `otlp_headers` | empty | `key=value,key=value`, for a receiver that wants a token (`authorization=Bearer ...`). **A secret**: it is never logged, never put in a resource attribute and never in an error message, and **a settings file may not set it**, as it may not set a service's `token`: a process that finds a value in a file stops at start-up (exit code 1 for the services, the inventory service and Aperture; the simulator exits too) with a line that names the file and the key and never the value. Set it in the environment, `HALCYON__METRICS__OTLP_HEADERS`. An empty value in a file is not a secret and is not refused, so a sample may ship `otlp_headers = ""` |

Where each process reads them:

| Process | `service.name` | `[Metrics]` is read from |
| --- | --- | --- |
| Simulator | `halcyon-region` | `Halcyon.toml` (and the other configuration layers), then `HALCYON__METRICS__*` |
| User server | `halcyon-userserver` | the environment only (`HALCYON__METRICS__*`): the grid servers read no `Halcyon.toml`, as for `[AdminApi]` |
| Grid server | `halcyon-gridserver` | the environment only |
| Messaging server | `halcyon-messagingserver` | the environment only |
| Inventory service | `halcyon-inventory` | `inventoryserver.toml`, then the environment and the command line |
| Offline message service | `halcyon-offlinemessages` | `offlinemessages.toml`, then the environment and the command line; every service built on `Halcyon.ServiceHost` is `halcyon-` and its section in lower case unless its definition says otherwise |
| Grid pages | `halcyon-gridpages` | `gridpages.toml`, then the environment and the command line (the built-in request metrics only; the pages add no instrument and no route) |
| Aperture | `halcyon-aperture` | `aperture.toml`, then the environment |

The admin API listener runs inside the simulator, the user server and the grid server and shares their export: its HTTP metrics are in
theirs.

A mistake in `[Metrics]` (a malformed endpoint, an unknown protocol, an interval out of range, headers that are not `key=value`) is
named in the log without its value. The ServiceHost services, the inventory service and Aperture refuse to start (exit code 1), like any
other bad setting; the simulator and the grid servers log an error and run without export, because metrics never stop a grid. The
start-up line `[METRICS]: Exporting metrics as http/protobuf to http://host:port/path every 15 s, service halcyon-region` names the
endpoint and protocol and nothing else; a query string and the headers are never in it.

The OpenTelemetry SDK's own `OTEL_*` variables (`OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_EXPORTER_OTLP_HEADERS`, `OTEL_SERVICE_NAME`,
`OTEL_RESOURCE_ATTRIBUTES` and the rest) are **ignored**. Halcyon's settings are the only source, so that a variable set for another
program on the machine cannot redirect or rename a grid's metrics.

An unreachable receiver costs a failed export every interval and nothing else: no log line, no stopped process. Metrics are cumulative,
so a gap in delivery loses resolution, not counts.

## Resource attributes

Every metric a process sends carries these attributes of the process itself, set from the process and never from a setting:

| Attribute | Value |
| --- | --- |
| `service.name` | The process kind, from the table above |
| `service.version` | The version the process reports (`show version`, the start-up line) |
| `service.instance.id` | A GUID made when the process starts: two instances behind a balancer are two series |
| `host.name` | The machine name (the container ID in a container) |

## Built-in meters

The runtime and ASP.NET Core create these themselves. They are added by name; a process that is not an ASP.NET Core process simply has
none of the last two.

<!-- builtin-meters -->
| Meter | What it measures |
| --- | --- |
| `System.Runtime` | The .NET runtime: garbage collections, heap and memory, thread pool, CPU time, exceptions |
| `Microsoft.AspNetCore.Hosting` | HTTP server requests of the ASP.NET Core processes (Aperture, the inventory service, the ServiceHost services, the admin API listener): `http.server.request.duration` and `http.server.active_requests` |
| `Microsoft.AspNetCore.Server.Kestrel` | Kestrel's connections: active and queued connections, connection duration, TLS handshakes |
<!-- /builtin-meters -->

The simulator and the grid servers serve through the older HTTP server, which records the same `http.server.request.duration` under
`Halcyon.Http` (below), so one dashboard reads both.

## The catalog

Every instrument Halcyon's own code creates. A metric is recorded with `System.Diagnostics.Metrics` where it is measured, in the metrics
class of its area, and has a row here in the same commit; a test (`MetricsGuardTests`) fails when the code and this table differ in a
name, a kind or a unit, or when a recorded attribute key is not listed. The rules for an attribute (ADR 0038 point 5): its values come from a
short fixed list or from the regions of the process, and **never** an agent, user, object, script, asset, capability or session ID, a URL
path, or free text. The older HTTP server's `http.route` is the handler's name, never the request path.

Names follow the OpenTelemetry conventions: seconds are `s`, counts are in curly-brace units (`{packet}`), a cumulative total is a counter.
In Prometheus the unit and the type become suffixes (`halcyon.region.frame.duration` in seconds is
`halcyon_region_frame_duration_seconds_bucket`, `_count` and `_sum`; a counter gains `_total`) and the dots become underscores.

<!-- metrics-catalog -->
| Meter | Instrument | Kind | Unit | Attributes | Emitted by | Meaning |
| --- | --- | --- | --- | --- | --- | --- |
| `Halcyon.Region` | `halcyon.region.frame.duration` | histogram | `s` | `halcyon.region.id`: the region's ID; `halcyon.region.name`: the region's name | Simulator | How long one frame of the region's heartbeat took, recorded once per frame. Buckets from 5 ms to 0.5 s; a frame is 31 ms when the region keeps up |
| `Halcyon.Region` | `halcyon.region.frame.phase.duration` | histogram | `s` | `halcyon.region.id`; `halcyon.region.name`; `halcyon.frame.phase`: `other` | Simulator | How long one phase of a frame took. `other` is the periodic work (updates, targets, presences, events, backup, terrain, land). Physics runs on its own threads and is not a phase of the frame; agent time is measured in the agents' own update paths, not per frame, and is not recorded |
| `Halcyon.Region` | `halcyon.region.frames` | observable counter | `{frame}` | `halcyon.region.id`; `halcyon.region.name` | Simulator | Frames the region's heartbeat has run since the region started |
| `Halcyon.Region` | `halcyon.region.time_dilation` | observable gauge | `1` | `halcyon.region.id`; `halcyon.region.name` | Simulator | The last frame's time dilation: 1 when the region keeps up, less when frames run late |
| `Halcyon.Region` | `halcyon.region.agents` | observable gauge | `{agent}` | `halcyon.region.id`; `halcyon.region.name`; `halcyon.agent.presence`: `root`, `child` | Simulator | Agents in the region. Bots are counted as root agents, as the viewer's statistics bar counts them |
| `Halcyon.Region` | `halcyon.region.objects` | observable gauge | `{prim}` | `halcyon.region.id`; `halcyon.region.name`; `halcyon.object.state`: `all`, `active` | Simulator | Prims in the region, and those of them that are active (moving or scripted) |
| `Halcyon.Region` | `halcyon.region.scripts.active` | observable gauge | `{script}` | `halcyon.region.id`; `halcyon.region.name` | Simulator | Scripts running in the region |
| `Halcyon.Region` | `halcyon.region.udp.packets` | observable counter | `{packet}` | `halcyon.region.id`; `halcyon.region.name`; `network.io.direction`: `receive`, `transmit` | Simulator | UDP packets exchanged with viewers since the region started, resends included in `transmit`. Counted where the per-client counters already are, with one atomic add per packet on a total the region's network threads share (one cache line, no allocation): never one metric call per packet |
| `Halcyon.Region` | `halcyon.region.udp.unacked` | observable gauge | `By` | `halcyon.region.id`; `halcyon.region.name` | Simulator | Bytes of reliable packets sent to viewers and not yet acknowledged, summed over the region's viewers; a viewer that leaves takes its share out |
| `Halcyon.Region` | `halcyon.region.crossings` | counter | `{crossing}` | `halcyon.region.id`; `halcyon.region.name`; `halcyon.crossing.kind`: `avatar`, `avatar_seated`, `object`; `halcyon.outcome`: `completed`, `failed`, `rolled_back`, `returned_home`; `halcyon.crossing.reason`: `none`, `precheck`, `presence`, `denied`, `unavailable`, `update_failed`, `queue`, `timeout`, `object_failed`, `unreachable`, `error` | Simulator | Crossings that began in this region, counted once when they end, by kind (an avatar on foot or flying, an avatar seated on an object that crosses with it, an object), outcome and the class of the reason. `completed` has reason `none`; `failed` is a crossing refused before anything was changed (`precheck`: the avatar or its neighbour connections were not ready); `rolled_back` is one that began and went wrong, so the region took the avatar or object back (`presence`: no child presence could be made in the neighbour, `denied`: the neighbour refused entry, `unavailable`: the neighbour has no such call, `update_failed`: the child agent update failed, `queue`: the viewer could not be told, `timeout`: the neighbour did not say the viewer arrived within 10 s, `object_failed`: the object did not reach the neighbour, `unreachable`: the neighbour did not say the viewer arrived and could not be asked whether it had the avatar (or kept saying `provisional` for longer than it can), so this region gave up: the avatar is removed here and the viewer's circuit here is closed, it is not made a root again, `error`: anything else); `returned_home` is an object that failed to cross 100 times and was returned to its owner. See [docs/crossings.md](crossings.md) |
| `Halcyon.Region` | `halcyon.region.crossing.duration` | histogram | `s` | `halcyon.region.id`; `halcyon.region.name`; `halcyon.crossing.kind`: as `halcyon.region.crossings`; `halcyon.outcome`: as `halcyon.region.crossings` | Simulator | How long a crossing that began in this region took, from its start (the region saw the avatar or object past the edge) to its end, by kind and outcome. Buckets from 5 ms to 20 s. The viewer's own time to connect to the neighbour and answer is inside it for an avatar |
| `Halcyon.Region` | `halcyon.region.crossing.phase.duration` | histogram | `s` | `halcyon.region.id`; `halcyon.region.name`; `halcyon.crossing.kind`: as `halcyon.region.crossings`; `halcyon.crossing.phase`: `prepare`, `suspend`, `flush`, `child_presence`, `child_update`, `handoff`, `finish`, `receive`, `viewer_arrival`, `upgrade`, `attachments`, `complete_movement`, `provisional` | Simulator | How long one phase of a crossing took, in the region that does the work. The region a crossing leaves records `prepare` (checks, stop of traffic; for an avatar it is the sum of the next two, which are recorded as well, so adding up the phases of one avatar's crossing counts it twice), `suspend` (an avatar's `prepare` up to its physics being told to suspend and its capability traffic paused: the checks and, for a seated avatar, the wait for the object), `flush` (the rest of an avatar's `prepare`: the awaited flush of the viewer's circuit, which ends at its next queue-empty callback), `child_presence` (making the avatar's presence in the neighbour), `child_update` (the state and attachments serialized and sent, and the answer), `handoff` (from the viewer being told to cross to the neighbour saying the viewer arrived: the viewer's connection and answer are in it) and `finish` (clean-up after the release); the region it arrives in records `receive` (handling the child agent update), `viewer_arrival` (from accepting the child agent update, which lets the source release the avatar, to the viewer's CompleteAgentMovement reaching it), `upgrade` (the child presence becoming root), `attachments` (rezzing the avatar's attachments) `complete_movement` (its whole handling of the viewer's CompleteAgentMovement) and `provisional` (an avatar on foot or in flight only: from accepting the crossing's update, when the avatar's character starts to be simulated here, to the avatar becoming a root; the time the viewer's own connection takes, and the time the avatar is simulated before anyone is told of it. An avatar cancelled or timed out records nothing). Buckets as `halcyon.region.crossing.duration` |
| `Halcyon.Region` | `halcyon.region.crossing.controls` | observable counter | `{message}` | `halcyon.region.id`; `halcyon.region.name`; `halcyon.controls.direction`: `sent`, `received`; `halcyon.controls.outcome`: `delivered`, `dropped`, `over_cap`, `direct`, `window_closed`, `stale_epoch`, `stale_sequence`, `unknown_sender`, `not_authority`, `bad_key`, `too_large`, `malformed`, `not_there`, `no_answer`, `failed`, `coalesced` | Simulator | The viewer's controls (the keys, where the avatar faces, the camera) that the region an avatar crossed out of forwards to the region it entered for the first 5 s, since the region started: `sent` by the region left, `received` by the region entered (handoff brief 63c-2, ADR 0045 points 3 and 7). `delivered` is a message sent and taken; `dropped` is a message over 40 a second for the avatar: one replaced by a later update while the sender waited for a rate token, or one the region entered refused (`429`); `coalesced` is an update replaced by a later one because the 50 ms coalescing interval had not passed (nothing lost: the latest says everything it did, so a high `coalesced` is the design working and only `dropped` says the rate was reached); `over_cap` is a window not opened because 64 are open; `direct` is the region entered saying the viewer's own updates are there; `window_closed`, `stale_epoch`, `stale_sequence` are the region entered refusing a late message; `unknown_sender` and `not_authority` are a sender the grid has not registered or that is not the avatar's sender for that epoch; `bad_key` and `too_large` are refused from the headers with the body unread; `not_there` is a `404` from a neighbour (a region of the previous minor answers `400`, counted `no_answer`; either ends the window); `failed` is the region entered throwing in taking a message that read well (`500`, a bug of that region, logged with the exception's type at warning level; `malformed` is only a body that does not read, `400`). One atomic add per message on a total, published by the observable counter. Series appear with their first message |
| `Halcyon.Region` | `halcyon.region.crossing.controls.delay` | histogram | `s` | `halcyon.region.id`; `halcyon.region.name` | Simulator | How long a forwarded control took from the region left receiving the viewer's update to the region entered applying it: the sender's own time plus the receiver's, **not** the network between them (no clock is shared between regions). Recorded for the first message of a window and for every message that changed the keys, never for each one. Buckets from 1 ms to 1 s |
| `Halcyon.Region` | `halcyon.region.crossing.epoch_refused` | observable counter | `{crossing}` | `halcyon.region.id`; `halcyon.region.name` | Simulator | Crossings and teleports into this region refused (`403`) because their authority epoch was not higher than the one this region holds for the avatar: a late or repeated update, or a stale record after a mixed window (handoff brief 63c-2). Since the region started |
| `Halcyon.Region` | `halcyon.region.crossing.provisional` | observable counter | `{avatar}` | `halcyon.region.id`; `halcyon.region.name`; `halcyon.provisional.outcome`: `started`, `taken`, `cancelled`, `timed_out`, `over_cap`, `refused_after_cancel`, `arrival_refused`, `replaced`, `rollback_skipped`, `passed_on` | Simulator | Avatars this region simulated before their viewer arrived (handoff brief 63c-3, ADR 0045 point 2), since the region started: `started` (a crossing's update was taken and the avatar's character began to run here, invisible to every viewer), `taken` (the viewer's `CompleteAgentMovement` came and the avatar became a root with that character), `cancelled` (the region left cancelled the crossing and the character was removed), `timed_out` (no `CompleteAgentMovement` within 30 s of the acceptance, longer than the region left's whole decision window: removed, the child agent stays, and the crossing is remembered as timed out for 60 s; a crossing that ran no avatar here, a seated one or a bot, times out the same way, with nothing to remove), `over_cap` (64 were running already: the crossing was refused before anything changed and the region left bounces it), `refused_after_cancel` (a late update of a crossing already cancelled), `arrival_refused` (the viewer's `CompleteAgentMovement` of a crossing that was cancelled or timed out here: dropped, the avatar stays a child and the viewer stays with the region left), `replaced` (a retry of the crossing with a higher epoch replaced the earlier try's state: its character was removed and a new one made, so `started` counts both), `rollback_skipped` (the region left's rollback found the avatar already a root here, or come back here by a later crossing, and made it a root again, restarted the attachments' scripts or dropped the other region's presence for none of it: counted in the region left, once per undo skipped). `passed_on` (the avatar reached a border with a region beyond it, after its crossing was committed, and the region beyond took it on alone as a held avatar: the character was removed here, [ADR 0048](adr/0048-a-slow-rider-never-holds-a-vehicle.md) point 12). `started` minus `taken`, `cancelled`, `timed_out`, `replaced` and `passed_on` is the number running now. One atomic add per event on a total. Series appear with their first event |
| `Halcyon.Region` | `halcyon.region.crossing.authority_messages` | observable counter | `{message}` | `halcyon.region.id`; `halcyon.region.name`; `halcyon.crossing.message`: `cancel`, `query`; `halcyon.controls.direction`: `sent`, `received`; `halcyon.crossing.answer`: `removed`, `recorded`, `nothing`, `provisional`, `root`, `superseded`, `unknown`, `refused`, `unreachable` | Simulator | The cancels and the queries between the region an avatar left and the region it entered (handoff brief 63c-3, ADR 0045 points 6 and 7), since the region started. `received` cancels end `removed` (a provisional avatar was taken away), `recorded` (the cancel came before its update, which will be refused), `nothing` (no provisional avatar of that crossing: a root, another crossing, or none) or `refused` (not a registered neighbour, not the crossing's sender, or a bad key: nothing was recorded); `received` queries are answered `provisional`, `root`, `superseded` (this region took the crossing and the avatar has gone on from here: the region left treats it as `root`) or `unknown` (or `refused`). `sent` messages are counted by what the region entered answered (the words above, `refused` for its `403`) or `unreachable` (no answer: a crossing whose query is `unreachable` is counted `rolled_back` with reason `unreachable`: the region left gives up, removes the avatar and closes the viewer's circuit). Only sent to a region that acknowledged the crossing's authority epoch. Series appear with their first message |
| `Halcyon.Region` | `halcyon.region.chat.relayed_out` | observable counter | `{message}` | `halcyon.region.id`; `halcyon.region.name` | Simulator | Chat messages this region sent to a neighbouring region in another process and the neighbour accepted (`200`), since the region started: one for each neighbour a line reached, never a text, a name or an id. One atomic add per message on a total, published by the observable counter |
| `Halcyon.Region` | `halcyon.region.chat.relayed_in` | observable counter | `{message}` | `halcyon.region.id`; `halcyon.region.name` | Simulator | Chat messages this region took from a neighbouring region in another process and delivered to its avatars and listens, since the region started |
| `Halcyon.Region` | `halcyon.region.chat.dropped` | observable counter | `{message}` | `halcyon.region.id`; `halcyon.region.name` | Simulator | Chat messages that did not get where they were going, since the region started: sent by this region and dropped (its queue to a neighbour was full and the oldest went, the neighbour was not there or did not answer or refused, the neighbour was in its back-off), and refused by this region on arrival (a body that was not a message, a sender that is not a registered neighbour, over the rate, a position from inside this region). The reason is in the log at debug level, with handles and numbers; a rising count with no relayed messages is a neighbour of the previous minor, or one whose relay is switched off (`[Chat] relay_across_borders`) |
| `Halcyon.Region` | `halcyon.region.sound.dropped` | observable counter | `{sound}` | `halcyon.region.id`; `halcyon.region.name` | Simulator | Sound packets a script asked for that were dropped, not queued, because the object (the linkset) that sent them was over Second Life's documented 22 sounds a second (a burst of 22, refilling at 22 a second), since the region started: triggered and attached sounds, volume changes and collision sounds all count against the one budget. One atomic add per dropped sound on a total, published by the observable counter. A rising count is a script in a loop; the first drop of each spell is one debug line with the object's id. See [docs/lsl-coverage.md](lsl-coverage.md#link-sound-function-table-590-to-594) |
| `Halcyon.Http` | `http.server.request.duration` | histogram | `s` | `http.request.method`: `GET`, `POST`, `PUT`, `DELETE`, `HEAD`, `OPTIONS`, `PATCH`, `CONNECT`, `TRACE`, `_OTHER`; `http.response.status_code`: the status sent when it is a standard one (100 to 103, 200 to 208 and 226, 300 to 305, 307 and 308, 400 to 418 and 421 to 426, 428, 429, 431 and 451, 500 to 508, 510 and 511), otherwise its class, `1xx` to `5xx`, or `other` outside 100 to 599 (a script chooses its status with llHTTPResponse, so an arbitrary number would be a series of its own); `http.route`: the handler's name, the capability's name or the XML-RPC method's name, `_unmatched` for a request no handler took | Simulator, user server, grid server, messaging server | How long the older HTTP server took to answer a request, until it starts sending the reply (a slow client does not count; the event queue's long poll counts until it answers, so it sits in the top bucket). Buckets from 5 ms to 10 s. The ASP.NET Core processes record the same name under the built-in `Microsoft.AspNetCore.Hosting` meter. The route is never the path: a capability URL carries an agent's capability ID. A stream handler with no name of its own shares its type's name with every other (`RestStreamHandler`), so unnamed handlers are one label |
| `Halcyon.Login` | `halcyon.login.attempts` | counter | `{attempt}` | `halcyon.outcome`: `success`, `bad_request`, `ip_banned`, `viewer_blocked`, `busy`, `busy_address`, `throttled`, `bad_credentials`, `password_reset_required`, `blocked`, `terms_required`, `second_factor_required`, `second_factor_failed`, `second_factor_locked`, `already_logged_in`, `inventory_failed`, `region_unavailable`, `error` | User server (simulator standing alone) | Viewer login attempts, by outcome. `bad_credentials` is an unknown name or a wrong password, said alike on purpose; `blocked` is an account below the grid's minimum login level; `terms_required` is an account that has not accepted the current terms and sent no agreement, answered `tos` ([getting-in.md](getting-in.md#terms)); `second_factor_required` is a right password for an account with two-factor login and no code, answered `mfa_challenge`, `second_factor_failed` a wrong code (answered `mfa_challenge` again, and counted against the guess limits) and `second_factor_locked` a code the limits refused (`mfa_locked`; [getting-in.md](getting-in.md#two-factor-login)), while a key that cannot be opened or a database that cannot answer is `error` and an account without a second factor counts none of them; `busy` is `[Security] login_max_pending` reached; `busy_address` is the same answer to an address that already holds its share of those (`[Security] login_max_pending_per_address`), while another address would have been let in (the address is never a label); `throttled` is the login throttle; `already_logged_in` is a login of the same name being checked at once, or a session that could not be reset; `region_unavailable` is no region could take the agent; `error` is an exception |
| `Halcyon.Login` | `halcyon.login.duration` | histogram | `s` | `halcyon.outcome`: as `halcyon.login.attempts` | User server (simulator standing alone) | How long a login attempt took, by outcome, from the request to the answer. A refused password is slow on purpose. Buckets from 5 ms to 10 s |
| `Halcyon.Login` | `halcyon.logouts` | counter | `{logout}` | - | User server (simulator standing alone) | Agents logged off |
| `Halcyon.Login` | `halcyon.signup.attempts` | counter | `{attempt}` | `halcyon.outcome`: `created`, `closed`, `busy`, `name_unavailable`, `bad_name`, `bad_password`, `bad_code`, `terms_required`, `bad_request`, `error` | User server | Sign-up attempts (`signup/create` of the account service, [ADR 0051](adr/0051-getting-in-the-login-service-decides-and-the-grid-pages-are-its-web-face.md)), by outcome. `bad_code` is a code that cannot be used (wrong, ended, used up, revoked or for another name: said alike on purpose) while `invite` is a mode in force and `open` is not, and is counted against the address (`[SignUp] wrong_codes_per_address_hour`); `closed` is a call while no sign-up mode is in force, or `invite` alone with no code sent or no table to read (nothing was attempted, nothing is counted against an address); `busy` is a throttle of `[SignUp]` (`posts_per_address_hour`, `accounts_per_address_day`, `accounts_per_hour`), the login gate, or counters that could not answer; `name_unavailable` is a name in use, a look-alike or a reserved name, said alike on purpose; `bad_name` is a first or last name that breaks the rule; `terms_required` is a form that did not agree to the terms while sign-up asks for them (no code is used, no password hashed); `error` is a store that failed. Never an address, a name or an id |
| `Halcyon.Login` | `halcyon.signup.applications` | counter | `{call}` | `halcyon.outcome`: `applied`, `closed`, `busy`, `full`, `name_unavailable`, `bad_name`, `bad_request`, `error`, `waiting`, `approved`, `not_approved` | User server | Calls of the approval queue (`signup/apply` and `signup/status` of the account service, [ADR 0051](adr/0051-getting-in-the-login-service-decides-and-the-grid-pages-are-its-web-face.md) decision 6), by outcome. `applied`, `full` (the queue is at `[SignUp] applications_pending_max`), `name_unavailable`, `bad_name` and `busy` (a throttle of `[SignUp]`: `posts_per_address_hour`, `applications_per_address_day`, or counters that could not answer) are applications; `waiting`, `approved` and `not_approved` (a rejected, lapsed, withdrawn or unknown code, said alike on purpose, and counted against the address by `wrong_codes_per_address_hour`) are asking after one; `closed` is a call while `approval` is not a mode in force. Never an address, a name, a note or a code |
| `Halcyon.Login` | `halcyon.passwordreset.attempts` | counter | `{attempt}` | `halcyon.outcome`: `reset`, `refused`, `bad_new_password`, `busy`, `unavailable`, `bad_request`, `error` | User server | Redeems of a password reset code (`password-reset/redeem` of the account service, [ADR 0051](adr/0051-getting-in-the-login-service-decides-and-the-grid-pages-are-its-web-face.md) decision 9), by outcome. `reset` is a password set; `refused` is every other reason a resident is told apart from no one (an unknown name, a wrong, ended or missing code, a blocked account, an in-world god account, a try over `[PasswordReset] attempts_per_address_hour` or `attempts_per_account_hour`, a code another call used a moment before), said alike on purpose; `bad_new_password` is a new password that breaks the rule of a password (decided first, from the password alone: no try is counted); `busy` is the login gate being full or counters that could not answer (nothing was looked at); `unavailable` is an account lookup or the store of codes that could not answer (never read as "no such account"; nothing is counted against a limit); `bad_request` is a body that is not a call of this route; `error` is a password that could not be stored (the code is given back). Never an address, a name, an id or a code The page's own question (a call with no fields, [row 325](compatibility.md)) is not counted. |
| `Halcyon.Login` | `halcyon.websession.calls` | counter | `{call}` | `halcyon.outcome`: `issued`, `not_issued`, `exchanged`, `replayed`, `refused`, `checked`, `no_session`, `ended`, `error` | User server | Calls of the sign-in token and the browser session ([ADR 0051](adr/0051-getting-in-the-login-service-decides-and-the-grid-pages-are-its-web-face.md) decision 10), by outcome, only while `[WebSession] enabled` is set. `issued` is a login answered with `openid_url` and a token; `not_issued` is one answered without (a condition of the switch is unmet, which the log says once, or the store could not take the token); `exchanged` is a token traded for a session; `replayed` is a second exchange of a token, which ended the session the first made; `refused` is an exchange of an unknown, expired or malformed token or of a login session that is no longer the account's current one; `checked` is a session found good and `no_session` one that was not (unknown, ended, older than `max_hours`, a login session that is not the current one, or a store or an agents row that could not be read, which fails closed); `ended` is a sign-out or an account's sessions ended; `error` is an exception or a store that could not be reached. Never an account, an address, a token or a session |
| `Halcyon.Scripting` | `halcyon.script.compile.duration` | histogram | `s` | `halcyon.outcome`: `success`, `failure` | Simulator | How long compiling a script took, by whether it produced a script: when a script is loaded that has no compiled copy yet, and when a viewer saves a script to check it for errors. Buckets from 1 ms to 10 s |
| `Halcyon.Scripting` | `halcyon.script.runtime_errors` | counter | `{error}` | - | Simulator | Errors the engine and the LSL API report to script owners on the debug channel while scripts run: a script stopped by a fault, `LSL Runtime Error`, a function not implemented or deprecated, and the like. Nothing per script or per owner |
| `Halcyon.Scripting` | `halcyon.script.execution.time` | observable counter | `s` | `halcyon.region.id`: the region's ID; `halcyon.region.name`: the region's name | Simulator | Seconds the region's scripts have run, since the region started: the sum of their time slices. A script's time is the time of the region its object is in: when an object crosses, the script's slices count in the region entered from its first slice there and in the region left no longer, so the rate of this counter is how much of its scripts' time a region carries. Nothing per script, item or owner |
| `Halcyon.Physics` | `halcyon.physics.air.interval` | observable gauge | `{step}` | `halcyon.region.id`: the region's ID | Simulator | How often the air model's forces are applied to the region's objects: every 1, 2, 4 or 8 steps, as an impulse of that many steps. It doubles when the physics frame's mean over about a second is over its 15 ms budget and halves when it is under half of it, so 1 means the region has room and 8 that it is under load and the air is updated as little as it ever is |
| `Halcyon.Physics` | `halcyon.physics.avatar.climbs` | observable counter | `{climb}` | `halcyon.region.id`: the region's ID; `outcome`: `climbed`, `aborted`, `refused` | Simulator | Climbs of avatars onto ledges (a jump key pressed at a ledge the avatar may climb: ADR physics/0009) since the region started, by outcome: `climbed` (the avatar arrived on the top), `aborted` (it let go on the way: blocked, hit or pushed, flight, a sit, a teleport, a size change or a crossing begun) and `refused` (a ledge was found and the climb refused: too high, no room to stand, the way blocked, a moving or light top, another avatar in the way, or the cooldown; the key was then a plain jump). Three atomic totals per region, read by the callback; a high `aborted` share means climbers are being knocked off or walls are being tried, a `climbed` rate far above the region's avatars' means something is climbed in a loop. The same events are DEBUG lines (`[CLIMB]`, the avatar's local id, never a name) and a WARN line when one avatar completes more than 20 climbs in 60 s |
| `Chattel` | `chattel.asset.duration` | histogram | `s` | `chattel.operation`: `read`, `write`; `chattel.outcome`: `found`, `not_found`, `error` for a read, `stored`, `exists`, `error` for a write; `chattel.source`: `local`, `whip`, `upstream` | Simulator, Aperture | How long reading or writing an asset took, one sample per source consulted: a read that misses local storage and is answered by a WHIP server is two samples, one for `local` (`not_found`) and one for `whip` (`found`). `exists` is a write the source already had (assets are immutable, so that is a confirmed delivery); `upstream` is any other asset server a consumer plugs into Chattel. Buckets from 1 ms to 10 s. The package Chattel carries the meter and the instrument; no asset ID or server name is an attribute |
| `Halcyon.Aperture` | `halcyon.aperture.requests` | counter | `{request}` | `halcyon.aperture.kind`: `texture`, `mesh`, `other`; `halcyon.outcome`: `success`, `not_found`, `bad_request`, `unavailable`, `error`, `aborted` | Aperture | Asset requests from viewers, counted once when answered. `other` is anything else a viewer asks for through ViewerAsset (sounds, animations, gestures, ...) or a request that names no asset. `not_found` is an unknown asset, capability or type (including the types that are never served); `bad_request` a malformed request (no or several asset parameters, not a UUID, a bad range); `unavailable` a paused capability with a full queue; `error` an asset server that could not be read or a misconfiguration; `aborted` a viewer that went away first. Neither a capability ID nor an asset ID is an attribute |
| `Halcyon.Aperture` | `halcyon.aperture.sent` | counter | `By` | `halcyon.aperture.kind`: `texture`, `mesh`, `other` | Aperture | Bytes of assets sent to viewers, added once per reply that was written in full (a reply the viewer cut off is not counted) |
<!-- /metrics-catalog -->

Every region instrument carries `halcyon.region.id` and `halcyon.region.name`; the region is the one attribute that may hold an ID,
because a process hosts a handful of them. When a region closes, the series of its observable instruments (frames, time dilation, agents, objects, active scripts, script time, packets, unacked
bytes) stop: they do not stay at zero. Its histograms and the blocked-texture counter are recorded where the event happens, not read from a
registry, so they keep their last cumulative values until the process ends (bounded by the regions the process has hosted). A region
restarted in the same process continues under the same ID.

## Pointing a receiver at Halcyon

**Prometheus 3** receives OTLP itself. Start it with `--web.enable-otlp-receiver`, set `[Metrics] otlp_endpoint = "http://prometheus:9090/api/v1/otlp"`
(Prometheus serves `/api/v1/otlp/v1/metrics`, the path Halcyon adds), and keep the resource attributes that matter as labels. A
resource's `service.name` becomes the `job` label and its `service.instance.id` the `instance` label; attributes of a data point (the
region's `halcyon.region.id`) become labels (`halcyon_region_id`) on their own:

```yaml
otlp:
  promote_resource_attributes:
    - service.instance.id
    - service.version
    - host.name
```

**The OpenTelemetry Collector** receives OTLP on 4318 (HTTP) and 4317 (gRPC) and can expose, forward or store what it gets; to let an
existing Prometheus scrape the lot:

```yaml
receivers:
  otlp:
    protocols:
      http:
        endpoint: 0.0.0.0:4318
exporters:
  prometheus:
    endpoint: 0.0.0.0:8889
service:
  pipelines:
    metrics:
      receivers: [otlp]
      exporters: [prometheus]
```

with `otlp_endpoint = "http://collector:4318"` in Halcyon. A receiver that needs a token takes it from `otlp_headers`. A Prometheus scrape
endpoint on Halcyon itself is not built (ADR 0038 point 2): a collector turns OTLP into one.

## The Compose `metrics` profile

The Compose grids (`deploy/compose/`) have an opt-in profile that runs a receiver and a viewer for the numbers, so a developer or a small
grid has metrics with one flag:

```sh
mise run grid:up:metrics                    # the test grid with the profile; mise run grid:down stops both
COMPOSE_PROFILES=metrics mise run grid:dev  # the developer grid with it
docker compose -f deploy/compose/compose.yaml --profile metrics up --wait   # by hand
```

| Service | Image | Port (loopback unless `HALCYON_BIND`) | What |
| --- | --- | --- | --- |
| `prometheus` | `prom/prometheus:v3.16.0` (released 2026-11-05) | 9090 (`HALCYON_PROMETHEUS_PORT`) | Prometheus 3 with its OTLP receiver on; keeps 7 days; `config/prometheus/prometheus.yml` |
| `grafana` | `grafana/grafana:13.3.1` (released 2026-11-10) | 3000 (`HALCYON_GRAFANA_PORT`) | Grafana with Prometheus provisioned as its data source and the dashboard below; user `admin`, a throwaway password (`HALCYON_GRAFANA_PASSWORD`, default `halcyon-test-grafana`) |

Both images are pinned to a tag and a digest. The profile adds two volumes, `prometheus-data` and `grafana-data`.

Every Halcyon service in the Compose files has `HALCYON__METRICS__OTLP_ENDPOINT` set to this Prometheus whether or not the profile is on: with
the profile off the host does not exist and the export fails quietly every interval, which costs nothing. `HALCYON_METRICS_ENDPOINT=` (set,
and empty) turns the export off in the grid, and a URL in it sends the export to a receiver of your own.

The starter dashboard is `deploy/compose/config/grafana/dashboards/halcyon-overview.json`, in six parts: the runtime and the HTTP server
of every process (variable `Service`); a region's frame time, time dilation, agents, objects, active scripts, UDP packets and unacknowledged
bytes, one line per region (variable `Region`); script compile time and runtime errors; logins by outcome, their duration and logouts; asset
read and write time and operations by source and outcome; and Aperture's requests by kind and outcome and bytes sent. Every expression
reads a name in the catalog above. Edit it in a copy: the provisioned one is read-only.

## What replaces `show stats` and `Stats_URI`

The simulator has no `show stats` or `show assets` command, no hourly statistics log line and serves no statistics JSON at `[Startup] Stats_URI` (ADR 0038 point 8, with no replacement route or report in any process); the metrics in
the catalog above are the statistics, read from the metrics backend. `[Startup] Stats_URI` is ignored, with one warning at start-up. An operator whose tool read the JSON reads Prometheus (or whatever receives the export) instead: set `[Metrics] otlp_endpoint`.
The simulator's `/simstatus/` is a different thing, a plain `OK` that the grid server and the website toolkit poll. The viewer's statistics bar is sent by `SimStatsReporter`, and the metrics are taken from
the same numbers, with two precise differences. Stat 24 (unacknowledged bytes) counts a resend once and ignores a client that
is closing. The packets-in and packets-out stats are 0 in the bar: `AddPacketsStats` has no caller. The metric
`halcyon.region.udp.packets` is counted separately, in the UDP server, and is not 0.

## What a script reads: `llGetSimStats`

A script of the region can read nine of the numbers above through `llGetSimStats(stat)` (Second Life's `SIM_STAT_*`, a float): `SIM_STAT_AGENT_COUNT` and `SIM_STAT_CHILD_AGENT_COUNT` are `halcyon.region.agents` (`root`, `child`), `SIM_STAT_ACTIVE_SCRIPT_COUNT` is `halcyon.region.scripts.active`, `SIM_STAT_UNACKED_BYTES` is `halcyon.region.udp.unacked`, `SIM_STAT_PACKETS_IN` and `SIM_STAT_PACKETS_OUT` are the rates a second of `halcyon.region.udp.packets` (`receive`, `transmit`), `SIM_STAT_FRAME_MS` is `halcyon.region.frame.duration`, `SIM_STAT_OTHER_MS` is the `other` phase of `halcyon.region.frame.phase.duration` (both in milliseconds, smoothed over about a second of frames) and `SIM_STAT_SCRIPT_MS` is `halcyon.script.execution.time` a frame (`halcyon.region.frames`), in milliseconds. A rate is taken over a window of at least two seconds, the first one since the region started. The other 18 stats answer 0.0: Halcyon keeps no such figure. The call reads the fields these metrics publish and adds no instrument.

## Adding an instrument

1. Create it as a static field of the area's metrics class (`RegionMetrics`, `HttpMetrics`, ...), a class with `public const string MeterName`.
   There is no wrapper, interface or factory around `Meter` (AGENTS.md rule 2).
2. Put the class's meter name in `MetricsExport.HalcyonMeterNames` and the class in `MetricsGuardTests.MetricsClasses`.
3. Add its row to the catalog above: name, kind, unit, each attribute with its allowed values, which process emits it, what it means.
4. Never count per packet or per agent update (keep a cumulative total with `Interlocked` and publish it through an observable counter), and
   never read the scene graph, take a lock or call the database inside an observable callback: it runs on the exporter's thread (ADR 0038
   point 6). A gauge of state the grid owns (residents online, regions registered) is not reported by every instance (ADR 0038 point 7).
