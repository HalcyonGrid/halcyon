# Metrics

Every Halcyon process can send its numbers (logins, region frame times and time dilation, script errors, asset reads, Aperture's traffic, and the runtime of each process) to a metrics server you run. This is how you watch a grid's health over time; there is no statistics page in the processes themselves. Part of [Setting up a new grid](README.md).

Metrics are **off unless you choose** one of the two ways below. A grid runs the same without them.

## Prometheus and Grafana in the Compose project (`--metrics compose`)

With [Docker Compose](compose.md), `grid init` adds Prometheus (which receives the numbers and keeps seven days of them) and Grafana (which draws them), with a ready-made dashboard of the grid's main numbers:

```sh
./halcyon-admin grid init ... --metrics compose --emit compose --output /srv/halcyon
```

The two run as a Compose profile, so they start only when you ask for it:

```sh
cd /srv/halcyon
docker compose --profile metrics up --detach --wait
```

Then open Grafana at `http://127.0.0.1:3000` on the grid's machine and log in as `admin`, with the password `GRAFANA_ADMIN_PASSWORD` from `secrets/secrets.env`. Both are published on `127.0.0.1` only; to reach them from another machine, use an SSH tunnel (`ssh -L 3000:127.0.0.1:3000 grid-machine`) rather than opening the ports. Their data is in the `prometheus-data` and `grafana-data` volumes.

The provisioned dashboard, "Halcyon overview", cannot be edited; save a copy to change it.

## Your own receiver (`--metrics <URL>`)

With any way of running the grid, give `grid init` the address of a receiver that speaks OTLP (the OpenTelemetry protocol): a Prometheus 3 started with `--web.enable-otlp-receiver`, an OpenTelemetry Collector, or a hosted service.

```sh
./halcyon-admin grid init ... --metrics http://prometheus.internal:9090/api/v1/otlp
```

The address may not carry a user name or password. A receiver that needs a token takes it from a header, which you set on each process as `HALCYON__METRICS__OTLP_HEADERS` in its secret file. [metrics.md](../../metrics.md#pointing-a-receiver-at-halcyon) shows the receiver's side for Prometheus and the Collector.

## Adding metrics later

Run `grid init` again with the same answers and the new `--metrics`, with `--force` so the configuration and (for Compose) `compose.yaml` are rewritten, then restart the grid.

## What you can measure

[metrics.md](../../metrics.md) lists every number by name, with what it means. The names are a promise: a dashboard or alert written against them keeps working across releases.
