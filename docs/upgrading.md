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
