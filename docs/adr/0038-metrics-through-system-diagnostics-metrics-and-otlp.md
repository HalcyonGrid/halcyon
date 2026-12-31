# 0038. Metrics are recorded with System.Diagnostics.Metrics and exported over OTLP; the old statistics are removed

- Status: Accepted
- Date: 2026-11-16
- Decided by: the owner (OTLP only; `Stats_URI` dropped; no statistics route, because a statistic is read from the metrics backend), on the
  worker's proposal for the rest
- Refines: 0028 (the health endpoints stay the only probe contract; metrics are not a probe), 0029 (no new process), 0032 (what an instance may
  report about state it does not own)
- Numbering: 0036 and 0037 are planned for handoff briefs 44 and 43, and 0030 and 0034 are reserved for briefs 31 and 34; each is filled when its
  record lands, which is why this one is 0038.

## Context

Halcyon has no metrics an operator's tools can read. What it has came with the OpenSim code:

- `SimStatsReporter` (one per scene) adds up frame time by phase, time dilation, agents, prims, active scripts and packets, and every three seconds
  sends the viewer its `SimStatsPacket` (the statistics bar). That packet is a contract with the viewer.
- `StatsManager` holds three static collectors (`SimExtraStatsCollector`, `UserStatsCollector`, `AssetStatsCollector`), fed from a handful of call
  sites (the stats packet, asset read and write times, logins, logouts, blocked texture requests). They are read three ways: as text by the console's
  `show stats` and an hourly log line, and as JSON (JSONP with `?callback=`) at the path `[Startup] Stats_URI` names and at a second path made from a
  hash of the simulator's secret (`XSimStatusHandler`, `UXSimStatusHandler`).
- The processes built since (Aperture, the inventory service, the services on `Halcyon.ServiceHost`, the admin API listener) are ASP.NET Core, which
  emits HTTP and runtime metrics through `System.Diagnostics.Metrics`, but nothing in Halcyon listens.

None of this lets an operator graph a region's frame time over a week, alert on a login failure rate, or compare two instances of a service behind
a balancer (ADR 0032). The text and JSON reports are one process's snapshot, in a shape nothing else reads, and the JSON one is served on the
simulator's public port.

## Decision

1. **Every metric is recorded with `System.Diagnostics.Metrics`, directly.** One `Meter` per area, named for it (`Halcyon.Region`,
   `Halcyon.Scripting`, `Halcyon.Login`, `Halcyon.Http`, `Halcyon.Aperture`, `Chattel`, and more as areas gain metrics), with its instruments as
   static fields of one class per meter. It is part of the base class library: Chattel, Phlox and the WHIP client gain no package by recording, and
   a process with no exporter pays almost nothing. There is no Halcyon interface, wrapper or provider in front of it (AGENTS.md rule 2): `Meter` is
   the seam, and the export pipeline is the second implementation that the rule asks for.

2. **Metrics are exported over OTLP only, with the OpenTelemetry .NET SDK, and export is off by default.** `[Metrics] otlp_endpoint` names the
   receiver (empty: no export); the protocol and the interval have settings of their own. Every Halcyon process uses the same settings and the same
   resource attributes: `service.name` (the process kind: `halcyon-region`, `halcyon-userserver`, and so on), `service.version` and
   `service.instance.id` (unique per running process, so two instances behind a balancer are two series). OTLP is chosen because its exporter
   package is stable, because Prometheus 3, the OpenTelemetry Collector and Grafana's agents all receive it, and because push needs no new route on
   the region's HTTP server or on any public port. A Prometheus scrape endpoint (`/metrics`) is not built: its exporter packages are still beta
   (1.21.0-beta.1 on 2026-11-16), and an operator who wants to scrape runs a collector that receives OTLP and exposes it.

3. **The built-in meters are exported too.** The .NET runtime's (`System.Runtime`), and in the ASP.NET Core processes the hosting and Kestrel
   meters, so every Kestrel process has request duration by route for free. The region's and grid servers' older HTTP server records the same
   instrument name (`http.server.request.duration`) under `Halcyon.Http`, so one dashboard reads both.
   The meter of the requests a process sends (`System.Net.Http`) is not exported and is turned off at the start of every process: .NET 11 keeps two of its instruments for each HTTP
   client made, until the process ends.

4. **Names, units and attributes are a contract with operators**, as the health endpoints are (ADR 0028): dashboards and alerts are written against
   them. Names follow the OpenTelemetry conventions (`halcyon.region.frame.duration`, unit `s`; counts in curly-brace units such as `{packet}`).
   `docs/metrics.md` (written with the first instruments) is the catalog: every instrument with its kind, unit, attributes and meaning. A test fails when an instrument
   is not in the catalog, or the catalog names one that does not exist. Renaming or removing one is a breaking change with a release note.

5. **Attributes have bounded values.** A region's metrics carry `halcyon.region.id` and `halcyon.region.name`, because one simulator can host
   several regions. An attribute's values come from a short fixed list (an outcome, a direction, a phase) or from the regions of the process. **No
   attribute holds an agent, user, object, script, asset, capability or session ID, a URL path, or free text.** The older HTTP server's
   `http.route` is the handler's name, never the request path (capability paths hold UUIDs).

6. **Recording stays off the hot paths' costs.** What is already counted somewhere (the totals `SimStatsReporter` and the UDP server keep) is
   published as an observable instrument that reads that total. What is measured once per frame or per request is recorded where it is measured,
   with attribute lists built once and reused. **An observable instrument's callback runs on the exporter's thread**: it reads fields the owning
   code has already written, and never walks the scene graph, takes a scene lock or calls the database.

7. **An instance reports what it does, not the state of the grid** (ADR 0032). Counters and histograms per instance are correct, because the
   backend sums them across instances. A gauge of state that lives in the database or the shared store (residents online, regions registered) is
   not reported by every instance of a service, or the backend sees it N times. Such a number is either left out or reported by the one component
   that owns it, and the catalog says which.

8. **The old statistics are removed, with no route or report in their place.** `StatsManager` and its three collectors, both JSON handlers, the
   console's `show stats` and the hourly statistics log line go. `[Startup] Stats_URI` becomes an ignored key with one warning (the
   `ObsoleteSettings` pattern) for one release. The admin API has no statistics route: a statistic is read from the metrics backend, which already
   holds every instance's numbers over time, and a route that repeated one process's snapshot would be a second, weaker copy of it. Handoff brief
   43 therefore drops its `stats` route. Diagnostic routes that are not metrics (a region's agents and objects, a client's queues, the process's
   threads) are unaffected.

9. **The viewer's statistics bar is unchanged.** `SimStatsReporter` keeps sending `SimStatsPacket` as it does; metrics are taken from the same
   numbers, not instead of them.

10. **Traces and logs are not part of this decision.** The SDK can export both later; log4net stays as it is.

## Consequences

- One package family joins the dependencies (`OpenTelemetry`, `OpenTelemetry.Exporter.OpenTelemetryProtocol`, and in the ASP.NET Core processes
  `OpenTelemetry.Instrumentation.AspNetCore` where the built-in meters need it), all stable and released monthly. Tests use
  `Microsoft.Extensions.Diagnostics.Testing` (`MetricCollector<T>`) and the SDK's in-memory exporter.
- Operators who polled `Stats_URI` or scripted `show stats` lose them; the release note and `docs/upgrading.md` say what replaces them (a receiver,
  the catalog, the dashboard the repository ships).
- An operator without a metrics backend sees no statistics outside the viewer's bar. The Compose grids gain an opt-in profile that runs one
  (Prometheus receiving OTLP, and Grafana with a starter dashboard), so a developer or a small grid has one with a single flag.
- A new metric costs a catalog row and a test, and an attribute proposal is checked against point 5. In return a dashboard written today keeps
  working.
- Handoff brief 45 carries this out.

## Evidence

- The code read on 2026-11-16 at `d44fbaf3`: `OpenSim/Framework/Statistics/`, `OpenSim/Region/Framework/Scenes/SimStatsReporter.cs`,
  `OpenSim/Framework/Servers/BaseOpenSimServer.cs` (`show stats`, the hourly timer, `StatReport`), `InWorldz/Halcyon/OpenSimBase.cs` and
  `Startup/CommunicationsStartup.cs` (the two JSON handlers), `docs/configuration.md` (`Stats_URI`).
- NuGet on 2026-11-16: `OpenTelemetry.Exporter.OpenTelemetryProtocol` 1.21.0 (stable); `OpenTelemetry.Exporter.Prometheus.AspNetCore` and
  `.HttpListener` 1.21.0-beta.1, published 2026-11-11 (maintained, still beta).
- ADR 0028 (the probe contract), 0029, 0032 points 1 and 4; AGENTS.md rules 1, 2, 10 and 11.

Note, 2026-11-17 (brief 45 stage B review): point 9 says the statistics bar is unchanged. Precisely: stat 24 (UnAckedBytes) no longer counts resends, and the packets-in and packets-out stats are still 0 in the bar, because `AddPacketsStats` has no caller; the packet metric is counted separately in the UDP server. Nothing else in the packet changed.
