# Guides for grid operators

Step-by-step instructions, in the order you do the work. The other pages of [docs/](../README.md) are reference: they describe everything, setting by setting and change by change. Start here, and follow the guides' links into the reference when you need the detail.

## Upgrading from 0.9.45

| Guide | What it covers |
| --- | --- |
| [Upgrading a grid from 0.9.45 to 10.0](upgrade-from-0.9.45.md) | The whole upgrade, from taking stock and backing up to checking the result and rolling back |
| [Moving a grid's database from MySQL 5.6 to MySQL 8.4](mysql-5.6-to-8.4.md) | The database move that most 0.9.45 grids need first |

## Setting up a new grid

| Guide | What it covers |
| --- | --- |
| [Setting up a new grid](new-grid/README.md) | Start here: what a grid is made of, the choices, and the order of the work |
| [Preparing MySQL 8.4](new-grid/mysql.md) | The database server |
| [Setting up the WHIP asset server](new-grid/whip.md) | Where every asset is stored |
| [Running with Docker Compose](new-grid/compose.md) | The whole grid in containers on one machine |
| [Running with systemd](new-grid/systemd.md) | The whole grid from the release archive, as systemd services |
| [Running by hand, or across several machines](new-grid/by-hand.md) | Your own supervisor, every step by hand, or more than one machine |
| [Public address and TLS](new-grid/public-address-and-tls.md) | How viewers reach the grid, and `https` with Caddy or your own proxy |
| [The shared store](new-grid/shared-store.md) | Valkey or Garnet for the admin API's tokens |
| [Metrics](new-grid/metrics.md) | Prometheus and Grafana, or your own receiver |
| [Running with the website toolkit](new-grid/website-toolkit.md) | What changes when a website toolkit runs beside the grid |
| [After the first start](new-grid/after-the-first-start.md) | Logging in, checking, accounts, your own pages, backups |
