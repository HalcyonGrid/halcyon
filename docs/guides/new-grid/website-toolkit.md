# Running a new grid with the website toolkit

Many grids of the 0.9 line ran a community **website toolkit** beside Halcyon: a website that registers accounts, resets passwords, serves region definitions and launches regions, reading and writing the grid's database directly. Halcyon 10 still works with it. This page says what changes on the Halcyon side when you set up a new grid with one. Part of [Setting up a new grid](README.md).

## You may not need it

Halcyon 10 is a complete grid on its own:

| A toolkit was used for | Halcyon 10 has |
| --- | --- |
| Registering and managing accounts | `halcyon-admin user create`, `user passwd`, `user block` and the admin API ([admin-cli.md](../../admin-cli.md)) |
| Defining regions and launching them | Region files written by `grid init`, or definitions held by the admin API ([admin-api.md](../../admin-api.md#region-definitions-through-the-api)) |
| Restarting regions and sending alerts | The admin API ([admin-operations.md](../../admin-operations.md)) |
| Storing offline messages | The offline message service ([offline-messages/api.md](../../offline-messages/api.md)) |
| A splash page, terms, help and grid status | The grid pages ([grid-pages.md](../../grid-pages.md)) |

What it does not have is a website for residents (sign-up forms, account pages, an economy front end). If you need that, a toolkit is still the way.

## Setting it up beside a new grid

1. **Grant the grid's database account access to the toolkit's own database**, if it has one, with `--website-schema`. The limited account then gets `SELECT`, `INSERT`, `UPDATE` and `DELETE` on that schema too:

   ```sh
   ./halcyon-admin grid init ... --website-schema website
   ```

2. **Check what database layout the toolkit expects.** `grid init` always creates two schemas, `halcyon` and `halcyon_rdb`. A toolkit whose queries join the core and region tables needs them in **one** schema; `grid init` cannot make that layout, so set the databases up by hand with `hc-database --init --type both` ([by hand, Way 2](by-hand.md#way-2-every-step-by-hand)), and give every region's connection strings that one schema.
3. **Give the toolkit its own database account** with only the rights it needs. Do not give it the grid's limited account, and never `root`.
4. **Region definitions from the website** keep working: set `region_info_source = "webserver"` and `regionload_webserver_url` in the region's configuration, as before. The region's own files, or the admin API, are the alternatives.
5. **Restarting regions and sending alerts** go through the admin API now, not the old remote console. Give the toolkit a service token with only the scopes it needs, and point it at **each region's admin API address**:

   ```sh
   halcyon-admin token create --label website --scope announce:write --scope process:control --scope diagnostics:read --expires-at 2027-12-31 --token-out website.token
   ```

   Each region needs its admin API turned on for this (`[AdminApi] enabled = true` and a `listen` address of its own), and the grid needs a [shared store](shared-store.md) so that a token made on the user server works on every region.
6. **Choose who stores offline messages: the built-in service, or the toolkit's page.** A grid runs one or the other. To use the toolkit's page, set `OfflineMessageService = ""` under `[Messaging]` in the regions' configuration, and its address in `OfflineMessageURL`. [configuration-migration.md](../../configuration-migration.md#the-offline-message-service-and-the-sample) has the details.
7. **Give the owner account the administrator role** if the toolkit, rather than `grid init`, created it: `hc-database --access-apply administrator --account "First Last"`.

## What the toolkit can rely on

The tables and columns it reads and writes, the account format it registers, resets and blocks, the region definition document, the `/simstatus/` poll and the offline page's statements are each held in place by a test in Halcyon's own suite. [compatibility.md](../../compatibility.md) lists every one, and the [10.0.0 release notes](../../release-notes/10.0.0.md#for-a-website-toolkit) list what changed from 0.9.45, such as the two economy columns that became 64-bit.
