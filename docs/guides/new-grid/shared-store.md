# The shared store

The grid's services keep some short-lived state in one shared key-value server: a **Valkey** or **Garnet** server (Valkey 9.1 and Garnet 2.2.12 are the tested versions). Part of [Setting up a new grid](README.md).

## What it holds, and why every grid should have one

- **The admin API's tokens**, their revocations, and the counters that slow down repeated failed logins. Without the store each process keeps its own tokens in memory: a token made on the user server is unknown to a region, and every token is lost when the process restarts. [admin-api.md](../../admin-api.md#setting-up-the-token-store) says this is only for trying the API out, not for a grid.
- **The inventory service's registrations** and **the list of messaging servers**, which is what lets you later run more than one copy of a service ([scaling.md](../../scaling.md)).

`grid init` defaults to no store, so a first try works with nothing else installed. For a grid people will use, give it one from the start.

## In the Compose project (`--shared-store compose`)

With [Docker Compose](compose.md), this is the easy choice. `grid init` adds a Valkey service to the project with a generated password, persistence on, a policy that never throws keys away, and no published port: only the grid's own containers reach it. Its data is in the `valkey-data` volume.

## Your own server (`--shared-store HOST:PORT`)

With [systemd](systemd.md), [by hand](by-hand.md), or if you already run one. Install Valkey or Garnet from your distribution or their own releases, then configure it so that:

- **It asks for a password** (`requirepass` in Valkey). Anyone who can write to it can make themselves an administrator token.
- **It never evicts keys** (`maxmemory-policy noeviction`). A server that throws keys away to save memory forgets tokens and revocations.
- **It keeps its data across restarts** (`appendonly yes`), so that a restart of the store does not log everyone out.
- **Only the grid's machines can reach it.** Bind it to a private address and firewall the port.

A Valkey configured like the Compose project's:

```text
requirepass a-long-random-password
maxmemory-policy noeviction
appendonly yes
protected-mode yes
bind 127.0.0.1
```

Then give `grid init` its address and password:

```sh
export HALCYON_INIT_SHARED_STORE_PASSWORD='a-long-random-password'
./halcyon-admin grid init ... --shared-store 127.0.0.1:6379
```

`grid init` writes the connection, with the password, into the secret files of the processes that use it, and the processes read it from their environment: a connection that carries a password is refused if it is written in a configuration file.

## Adding it to a grid that has none

Run `grid init` again with the same answers and the new `--shared-store`. It adds the store's password to the secrets and the connection to the processes that use it, and changes nothing else; with Compose, add `--force` so `compose.yaml` gets the Valkey service. Then restart the grid. Tokens made before are gone; log in again.

## If the store is lost

No grid data is in it: accounts, inventory and regions are in MySQL. Everyone who was logged in to the admin API must log in again, and service tokens (a website's, a region's) must be made again. That is why persistence matters, and why it is worth backing up the store's data directory with the rest of the grid.
