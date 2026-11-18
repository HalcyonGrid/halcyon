# Upgrading

What an operator does, and what they will notice, when they move a grid to a newer Halcyon. Each deliberate change to something an operator, or the tooling an
operator runs, can see adds an item here in the same commit as the change ([compatibility.md](compatibility.md) is the list of what that tooling depends on; the
release notes name each item). Items are newest first within their release. This page started with the notecard item below; changes made before it are in
[compatibility.md](compatibility.md) and [configuration-migration.md](configuration-migration.md) until they are moved here.

## Every upgrade

1. **Back up the databases** (the core database and each region database) and keep the previous binaries.
2. **Run the database upgrade before starting the new regions**, with an account that may `ALTER` tables (the administrative one, not the limited one that runs
   Halcyon):

   ```sh
   ./hc-database --upgrade --type core --host localhost --user root --password secret
   ./hc-database --upgrade --type rdb --schema halcyon_rdb --host localhost --user root --password secret   # every region database
   ```

   It applies the numbered scripts the database has not had, records each one, and is safe to repeat ([database.md](database.md#upgrading-a-database) has the list).
3. **Read the items below** for the release you are going to, then start the grid servers and the regions.

## Typed admin operations: regions, sessions, moderation and the grid's settings (handoff brief 43 stage 2)

[ADR 0037](adr/0037-typed-operations-in-the-admin-api.md), [admin-api.md](admin-api.md). No database upgrade: the new settings are rows of the `gridsettings` table of core upgrade 13.

**What you must do**

- **Re-apply `administrator`** (`POST /v1/users/{id}/scopes:apply`, or `hc-database --access-apply administrator --user "First Last"`) to the accounts that should use the new routes: `regions:control`, `sessions:write`,
  `moderation:write` and `grid:write` are new scopes and **no existing account gains one**. `observer` gains none. A service token's scopes are fixed when it is made: make new ones.
- A service token may now hold up to **32** scopes (it was 16).
- **`set_login_params` is gone** (the user server's XML-RPC method that an avatar's password and god level 200 opened). Use `PUT /v1/grid/login` with a token holding `grid:write`
  (`halcyon-admin grid set-login`). The grid server's `enable|disable registration` and the user server's `default regions|logins` now set shared data and need core upgrade 13.

**What you will notice**

- **The console's `remove-region` no longer deletes the region's objects**, and `delete-region` deletes the region file only: a region taken out of a process keeps everything in the database, so it can be
  loaded by another process. To delete content use `POST /v1/running-regions/{id}/nuke` (one owner, one region) or `blacklist:purge`, each with `confirm`.
- **`blacklist.txt` is under `HALCYON_DATA_DIR`** (it was in the process's working directory, which a container cannot write): copy an existing file over. The console's blacklist commands still delete matching
  objects when they add an entry; the typed `POST /v1/process/blacklist` does not.
- **Registration**: a `registration_enabled` row is `true` or `false` in any case; anything else is ignored with a warning every minute and the configured `allow_region_registration` applies. Off, the grid server
  refuses every simulator login request, a registered region that restarts included.
- `PUT /v1/process/logins` is the region process's memory: a restart turns logins on again.

## Items embedded in notecards (core upgrade 14)

Handoff brief 48, [ADR inventory/0004](inventory/adr/0004-notecard-embedded-items.md), [inventory/notecards.md](inventory/notecards.md).

**What you must do: run `hc-database --upgrade --type core` first.** The upgrade adds two tables, `notecard_checked` and `notecard_embedded`, to the inventory
database (the core database, unless `[Inventory] inventory_connection_string` names another). **A region whose database lacks core upgrade 14 refuses to save a
notecard and to copy an item out of one**, and logs the database's error; nothing else about the region changes. The upgrade adds tables only: it changes no
existing table, column or row, the website toolkit does not know the new tables, and it is safe to run twice.

**What residents will notice**

- **A copy out of a notecard has the permissions of a give**, not full permissions with export: the next owner's masks, never export (the one who saved the notecard
  keeps their own masks, still without export). Copies made before the upgrade are left as they are.
- **An item embedded in a notecard that its saver did not hold, or held without the right to copy, modify and transfer it, stays in the notecard's text but cannot be
  copied out.** A save is never refused for it.
- **A notecard saved before the upgrade** is checked once, on the first copy of one of its items, against the notecard item's creator (the library, for a library
  notecard). If the creator does not hold the item it is **refused**: the resident sees "That item is not available from this notecard." There is no exception for
  any item type. An item that passes is recorded and stays copyable even after its creator deletes the original; a refusal is remembered for five minutes per notecard, so a creator who comes
  to hold the item has it bridged within five minutes. Nothing is scanned or rewritten in advance.
- **A notecard too large to save is refused** with "That notecard is too large to save." The limits are yours to set (below).
- A viewer that uses the capabilities (the Linden viewer, and Firestorm when it chooses to) now saves a notecard in an object through
  `UpdateNotecardTaskInventory`, which the region offers from this release. Notecards in objects keep their text through a relog either way.

**Settings** (the `[Inventory]` section of the region's configuration; both are optional): `notecard_max_bytes` (default 262144, from 71680 to 16777216) and
`notecard_max_embedded_items` (default 256, from 0 to 4096). A value out of bounds is not used and the region logs one warning. See
[configuration.md](configuration.md).

**For the website toolkit's author** (to send on): nothing it reads changes; it may ignore the two new tables.
