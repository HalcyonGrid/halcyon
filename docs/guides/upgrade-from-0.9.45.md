# Upgrading a grid from Halcyon 0.9.45 to 10.0

This guide takes a running Halcyon 0.9.45 grid to the latest 10.x release, step by step, in the order you do the work. It is written for the person who runs the grid. Every step says what to do, and links the reference page that holds the detail; what it brings is in the [10.0.0 release notes](../release-notes/10.0.0.md) and in those of each minor release after it ([10.1.0](../release-notes/10.1.0.md)). Where this page says 10.0 it means the major release: it holds for every 10.x.

> [!IMPORTANT]
> 10.0 is a major release. **Nothing from 0.9.x runs beside it**: a 0.9.45 region and a 10.0 grid server refuse each other, and so do a 0.9.45 user server and a 10.0 region. You stop the whole grid, upgrade every program and every database, and start it again. Plan for an evening, not a few minutes, and read this whole page before you stop anything.

## Before you begin

### What will need your attention

Most of the upgrade is mechanical. These are the changes that need a decision or an action from you, and the step that deals with each:

- **MySQL 8.4 is required.** MySQL 5.6 or 5.7 has to be moved first, and MariaDB is refused (step 4).
- **The database upgrade changes the character set of text columns** so residents can use emoji and any script. On a large grid that copies the biggest tables once, so it needs time and disk space (step 5).
- **Every process needs the same grid key**, a long random secret. A process with no key, or the key `null`, will not start (step 7).
- **Aperture is required** on every machine that runs regions, and each region needs Aperture's token in its configuration (steps 7 and 8).
- **The remote console and the XML-RPC remote admin are gone.** The admin API and its command-line client, `halcyon-admin`, replace them. They need a Valkey or Garnet server to keep their tokens (step 8). A website toolkit's grid manager page has to change (step 9).
- **Some settings were renamed with no fallback**: the script engine's section is `[Phlox]`, the serializer's `[Thoosa]`, the physics `[Jolt]`. Under its old name a section is not read at all (step 7).
- **Some defaults changed** that residents will notice, such as group notices now expiring after 14 days. Decide whether to keep the old behaviour before the regions start (step 7).
- **Keep every region's script cache.** If you lose it, scripts restart instead of carrying on where they were (steps 1 and 2).

### Where will 10.0 run?

| Today | Recommendation |
| --- | --- |
| Linux machines | Upgrade in place: replace the programs with the Linux release archive, or move to the container images. |
| Windows machines | Plan a move to Linux. The Windows archive is built and unit-tested, but a 10.0 grid has not yet been run on Windows. If you stay on Windows anyway, a region needs to run as an administrator or have a URL reservation for its port (`netsh http add urlacl url=http://+:9000/ user=DOMAIN\user`), because it listens on every address. |

Moving to new machines is a good time to do it: the old machines stay as they are, which makes rolling back simple. The database moves with the MySQL upgrade (step 4); the WHIP asset server does not need to move or change at all, because 10.0 uses it exactly as 0.9.45 did.

If you would rather run 10.0 in containers, the images and how they are laid out are in [containers.md](../containers.md). The configuration you convert in step 7 works there too: each process reads its files from `/config` and writes to `/data`.

### What you need

- The **newest 10.x release** for your platform from the [releases page](https://github.com/HalcyonGrid/halcyon/releases) (`halcyon-<version>-linux-x64.tar.gz` or `-win-x64.zip`, checked against `SHA256SUMS`), or the container images `ghcr.io/halcyongrid/halcyon-*` at that version. One archive holds every program: the simulator, the user, grid and messaging servers, Aperture, the inventory service, the offline message service, the grid pages, `halcyon-admin` and `hc-database`.
- A **MySQL 8.4** server for the grid's data, and an administrative account on it (`root`).
- A **Valkey or Garnet** server for the admin API's tokens (Valkey 9.1 and Garnet 2.2.12 are the tested versions). A small one is enough.
- **Disk space** on the database server for a second copy of your largest table, usually `inventoryitems` or `prims`.
- `openssl` (or any other source of random text) to make the grid key and tokens.

## 1. Take stock

Write these down before you change anything. You will need them later, and some of them are your checks that nothing was lost.

1. **Every process and where it runs**: the user, grid and messaging servers, every Aperture, every region process, and the WHIP server. Note each one's ports.
2. **Every database**: the core database and each region database, with their names. Some grids, including those set up by the website toolkit, keep the core and region tables in one schema; note that too.
3. **Every configuration file**: `Halcyon.ini` (or the master file the toolkit passes with `--inimaster`), each `Region.ini`, `Regions/*.xml`, `aperture.cfg`, and the three servers' `UserServer_Config.xml`, `GridServer_Config.xml` and `MessagingServer_Config.xml`.
4. **Your MySQL server's version** (`SELECT VERSION();`), and whether it runs on Windows or Linux.
5. **Who your administrators are.** Run `SELECT COUNT(*) FROM users WHERE godLevel >= 250;` and keep the number. The database upgrade gives every one of those accounts full access to the new admin API.
6. **A few counts to compare afterwards**: `SELECT COUNT(*)` of `users`, `inventoryitems` and `inventoryfolders` in the core database, and of `prims` and `primitems` in each region database. These also tell you how long step 5 will take.
7. **Whether you run the website toolkit**, and which of its pages you use: registration, password reset, the grid manager, the offline message page, region XML.

## 2. Back up

1. **Keep every region's script folder**: `ScriptEngines/Phlox/` in the region's working directory. It holds the compiled programs and saved states of the region's scripts. A script saved by 0.9.45 carries on from where it was only if the program it was saved on is still there; without it the script restarts as if it had just been reset. Never clear this folder, before or after the upgrade. If 10.0 will run on another machine or in a container, copy the whole folder into the new region's data directory (`/data/ScriptEngines/Phlox/` in a container).
2. **Keep the old programs and every configuration file** where they are. Nothing in this upgrade edits or overwrites them; they are your way back.
3. The database dump is taken in step 4, once the grid is stopped.

## 3. Stop the whole grid

Stop every region, then the messaging, grid and user servers, every Aperture, and anything else that writes to the grid's databases, such as the website toolkit's scheduled jobs. Close registrations on the website for the duration. The WHIP server can keep running.

## 4. Move the database to MySQL 8.4

**Take the dump now**, with the grid stopped: the core database, every region database and the website toolkit's database if you have one, with `mysqldump --single-transaction --routines --triggers --hex-blob`. This dump is the only way back for the databases, because the upgrade in step 5 cannot be undone from inside MySQL.

Then:

- **On MySQL 5.5, 5.6 or 5.7:** follow [Moving a grid's database from MySQL 5.6 to MySQL 8.4](mysql-5.6-to-8.4.md). Recommended route: load the dump into a new MySQL 8.4 server and leave the old server untouched.
- **On MariaDB:** move the data to MySQL 8.4 the same way. Halcyon 10 refuses to upgrade or run on MariaDB.
- **Already on MySQL 8.4:** nothing to move.

On the 8.4 server, run the grid with an empty `sql_mode` (`sql_mode = ""` in the server's configuration): that is how Halcyon is tested.

## 5. Upgrade the databases

The databases are upgraded by `hc-database`, which is in the release archive (`hc-database` on Linux, `hc-database.exe` on Windows; no .NET install needed) and in the `halcyon-tools` image. It takes the same command line as the old tool, plus `--upgrade`. Run it with the administrative account, never the limited account the grid runs as, **on the core database first, then on every region database**:

```sh
./hc-database --upgrade --type core --host db.example.org --user root --password 'admin-password'
./hc-database --upgrade --type rdb --schema halcyon_rdb --host db.example.org --user root --password 'admin-password'   # once for every region database
```

If your core and region tables share one schema, run it once with `--type both` and that schema's name.

It applies every upgrade the database has not had, records each one, and is safe to run again; when it stops on a problem it says what the problem is and changes nothing more. How long it takes depends on your largest tables: about 70 seconds for two million inventory items on a fast machine, and under 15 seconds for each of several real grids of tens of thousands of prims.

When it finishes it prints an `Economy check:` line, and the names of any accounts whose stored balance does not match the sum of their transactions. It changes none of them; decide for yourself which number is right.

### If it stops

| What it says | What to do |
| --- | --- |
| It names **tables whose names differ only in letter case** (`loginhistory` for `LoginHistory`) | Your dump came from a Windows MySQL. Run the `RENAME TABLE` statement it prints, then run it again. |
| **`Table ... doesn't exist`** or **`Unknown column`** at core upgrade 3 | The database is from a release before 0.9.45 and is missing tables that 0.9.45 added. Add them from 0.9.45's `bin/halcyon-core-base.sql` and `bin/halcyon-rdb-base.sql`, then run it again. |
| **`Duplicate entry`** | Two stored names became equal under the new character rules, usually two bot outfits of one owner. It prints the queries that find them and the statements that rename one of each pair. |
| **`Specified key was too long; max key length is 767 bytes`** | A table kept an old row format from MySQL 5.5 or 5.6. Run `ALTER TABLE <that table> ROW_FORMAT=DYNAMIC;` and run it again. |
| **`You do not have the SUPER privilege and binary logging is enabled`** | Run it as `root`. On a managed database, set `log_bin_trust_function_creators = 1` with your provider. |
| It refuses the server because it is **MariaDB**, or a database **made by a newer major** | Move to MySQL 8.4 (step 4), or use the right release. |
| A **lock** it could not take within 10 seconds | Something still has the database open. Stop it and run again. |

The full list of what each numbered upgrade changes is in [database.md](../database.md#upgrading-a-database).

## 6. Install Halcyon 10.0

Unpack the release archive into a new directory beside the old programs (or pull the images). Do not unpack it over 0.9.45. Every program in the archive is self-contained.

The archive also carries what a 0.9.45 install kept beside its programs: `assets/`, `inventory/`, `data/` and the sample configuration `Halcyon.sample.toml`. If you changed any of the library or asset-set files under `assets/` or `inventory/`, carry your changes over by hand.

## 7. Update the configuration

Your existing files keep working in the 10.0 programs: 10.0 still reads `.ini` files (with a warning at every start until you convert them), the grid servers' `*_Config.xml` files have the same shape, `aperture.cfg` is still read, and the toolkit's launch line `--inimaster=..\Halcyon.ini --inifile=Region.ini` still works. What you do have to change is the list below. Copy the files to the new install first, and edit the copies.

### Required

1. **The grid key.** Make one long random secret and give it to every process:

   ```sh
   openssl rand -hex 32
   ```

   - In each region's configuration, set `[Network] grid_send_key` and `grid_recv_key` to it.
   - In `UserServer_Config.xml`, `GridServer_Config.xml` and `MessagingServer_Config.xml`, set every key attribute they have (`grid_send_key`, `grid_recv_key`, and the `user_*`, `asset_*` and `sim_*` send and receive keys) to it.

   Using one value everywhere is simplest. If you keep different keys, the grid server's `sim_recv_key` must equal the regions' `grid_send_key`, and its `sim_send_key` the regions' `grid_recv_key`. A value in a configuration file that starts with `$` is not expanded and is refused; to keep the key out of the file, set it in the environment as `HALCYON__NETWORK__GRID_SEND_KEY` and `HALCYON__NETWORK__GRID_RECV_KEY` instead.
2. **Aperture's token.** Every region needs `[Startup] aperture_server_caps_token`, and it must equal the token in its Aperture's configuration (`caps_token` in `aperture.cfg`, or `[Server] AdminToken` in `aperture.toml`). If Aperture is not on port 8000, also set `aperture_server_port`. Delete `use_aperture_server`: Aperture is always used now.
3. **Renamed sections.** Rename these in your own files, because a section under its old name is not read at all (for example, `AllowGodFunctions` silently turns off):

   | Old name | New name |
   | --- | --- |
   | `[InWorldz.Phlox]` | `[Phlox]` |
   | `[InWorldz.Thoosa]` | `[Thoosa]` |
   | `[InWorldz.PhysxPhysics]` | `[Jolt]` |
   | `[Modules] Setup_InWorldzChatLogModule`, `Setup_InWorldzPhloxEngine`, `Setup_InWorldzThoosa`, `Setup_InWorldzVivoxVoice` | `Setup_ChatLogModule`, `Setup_PhloxEngine`, `Setup_Thoosa`, `Setup_VivoxVoice` |

   The complete list, including the names that only changed in log lines, is in [configuration-migration.md](../configuration-migration.md#upgrading-to-the-halcyon-names).
4. **Each region's storage.** A region must have `storage_connection_string`; there is no built-in fallback any more. If that string names a region-only schema, set `estate_connection_string` to the core database. Remove `[Startup] gridmode = false` if you have it: standalone mode is gone and a region with it does not start.
5. **The database host and account** in every connection string, if the database moved in step 4.
6. **Your own log4net file**, if you have one, must name the appender `Halcyon.Framework.Console.AnsiConsoleAppender, Halcyon.Framework`, and `<logger name>` filters must use the `Halcyon.` namespaces.

### Decide before the regions start

These defaults changed. Each one is fine for most grids, but some change what your residents see:

| What changed | 0.9.45 | 10.0 default | To keep the old behaviour, or to choose |
| --- | --- | --- | --- |
| **Group notices** expire | kept for ever | deleted after 14 days, at the first purge | `[Groups] NoticeTtlDays = 0` (or a number of days) **before the regions start**, or the old notices are deleted |
| **Fees** (upload, group creation, classifieds) go to an account | a failed fee was ignored, so the upload went free | the fee account must exist, or every priced upload is refused | Create the account named by `[Economy] CurrencyAccount`, or set it to your existing economy account's UUID or name |
| **The currency symbol** | `I'z$` and similar | `hal$` | `[Economy] CurrencySymbol` in the regions and `currency_symbol` in the user server |
| **The grid's name**, where `[GridInfo]` does not set it | `InWorldz` | `Halcyon` | `[GridInfo] gridname`, `gridnick` and `gridmanagement` |
| **Object permissions are checked on the server** | `serverside_object_permissions = false` | `true` | Leave it on unless you know why you turned it off |
| **Mesh upload**, where `[Mesh]` does not set it | off | on | `[Mesh] AllowMeshUpload = false` |
| **Wind** (`ConfigurableWind`) | 0 to about 12 m/s | 1 to 2 m/s, which now moves light objects | `[Wind] avg_strength = 5` and `var_strength = 5` for the old strength |

### Optional now, required by 11.0

- **Convert to TOML** when you are ready. The command writes a `.toml` file beside each `.ini` file and never edits or overwrites anything:

  ```sh
  ./Halcyon --convert-config Halcyon.ini config/*.ini Region.ini Regions/*.xml   # Halcyon.exe on Windows
  ```

  Details: [configuration-migration.md](../configuration-migration.md).
- **Delete removed settings** as the log warns about them. Each is ignored with one warning until 11.0, among them the remote console's settings, `Stats_URI`, the region's six HTTPS listener settings, `[StandAlone]` and `object_capacity` (now `prim_limit`). [configuration.md](../configuration.md#settings-that-are-read-and-ignored) lists them all.
- **Secrets in the environment.** Any setting can be given as `HALCYON__SECTION__KEY` in the environment instead of a file, which is how to keep passwords and keys out of configuration files.

## 8. Add the new services

| Service | Needed? | What to do |
| --- | --- | --- |
| **Aperture** | **Required**, on every machine that runs regions | You may already run it. It sends every texture and mesh to viewers; the simulator no longer does. [aperture/README.md](../aperture/README.md) |
| **Valkey or Garnet** (the shared store) | **Required** for the admin API | Run one, with a password, `--maxmemory-policy noeviction` and persistence on, reachable only from the grid's machines. Give its address to every process that serves the admin API as `HALCYON__SHAREDSTORE__CONNECTION` (`host:6379,password=...`); the API then keeps its tokens there, and the log says so at start-up. Without it, tokens live in one process's memory and vanish when it restarts. [admin-api.md](../admin-api.md#setting-up-the-token-store) |
| **The admin API** | **Required** to manage the grid | Turn it on in the user server with `HALCYON__ADMINAPI__ENABLED=true` (the user and grid servers read this section only from the environment); it listens on `127.0.0.1:9701`. A region process serves its own region's operations (alerts, restart, archives, terrain) when it has `[AdminApi] enabled = true` and a `listen` address of its own; the website toolkit's grid manager needs that. [admin-api.md](../admin-api.md) |
| **The inventory service** | Optional | Serves the viewer's inventory capabilities. [inventory/api.md](../inventory/api.md) |
| **The offline message service** | Optional | Stores instant messages for residents who are offline, with an expiry. Run it, **or** keep the website toolkit's offline page: not both. [offline-messages/api.md](../offline-messages/api.md) |
| **The grid pages** | Optional | The splash, terms, about, help and destination pages, and the grid status. [grid-pages.md](../grid-pages.md) |

**Offline messages.** The 10.0 sample configuration points the regions at the built-in offline message service. If you keep the website toolkit's offline page instead, add `OfflineMessageService = ""` under `[Messaging]` in your own configuration. If you switch from the page to the service, let the messages waiting in the page's queue be delivered or expire first, or move them as [offline-messages/toolkit-coexistence.md](../offline-messages/toolkit-coexistence.md) describes.

## 9. Website toolkit changes

Skip this step if you do not run the community website toolkit. If you do, most of it keeps working unchanged: the tables it reads and writes, accounts it registers, resets and blocks, the region XML it serves, the `/simstatus/` poll, the launch line, and the offline page. What has to change:

1. **The grid manager page** (it logged in to `/xmlrpc/RemoteAdmin` and sent console commands) no longer works. Give it a service token instead and have it call `POST /v1/process/alerts`, `/v1/process/restart` and `/v1/process/shutdown` on **each region's admin API address**, which is a different port from the region's HTTP port. Make the token with:

   ```sh
   halcyon-admin token create --label website --scope announce:write --scope process:control --scope diagnostics:read --expires-at 2027-12-31 --token-out website.token
   ```

2. **A page that checks a password itself** with the old `md5(md5(password) + ":" + salt)` formula stops working for every account that has logged in to 10.0, because its password is moved to a stronger hash at its first login. Registration, password reset and blocking still work.
3. **The economy tables' `economy_transaction.id` and `timeOccurred` columns are now 64-bit.** A toolkit that declares them itself, or casts them to a 32-bit integer, must change. Its single-row credits and balance reads keep working.
4. **An owner account the toolkit creates after the upgrade** has no admin API access until you give it a role: `hc-database --access-apply administrator --account "First Last"` (with the same database options as in step 5).

The full list is in the [10.0.0 release notes](../release-notes/10.0.0.md#for-a-website-toolkit).

## 10. Start the grid

Start the processes in this order, waiting for each to be ready before starting the next:

1. The Valkey or Garnet server.
2. The user server, then the grid server, then the messaging server.
3. Every Aperture, then the inventory service, the offline message service and the grid pages, if you run them.
4. The regions, last.

Every process answers `GET /health/ready` on its own HTTP port with `{"status":"Healthy"}` when it is ready.

A process that cannot start says why in **one line at the top of its log** and exits, so a supervisor that restarts it shows a loop. The usual reasons are a missing grid key, a missing `aperture_server_caps_token`, a database that was not upgraded (the line says which command to run), `gridmode = false`, or a region with no `storage_connection_string`. Fix what the line names and start it again.

## 11. Check that it works

1. **No process is restarting** and no log has a fatal line.
2. **Every process answers `/health/ready`**, and the user server's `/simstatus/` answers `OK`.
3. **The start-up log names the version you installed** and lists each configuration file it read (`[CONFIG] Layer: ...`).
4. **You can manage the grid.** Log in to the admin API as one of the administrators you counted in step 1, and look at who has access:

   ```sh
   halcyon-admin --url http://127.0.0.1:9701 login --name "First Last" --token-out ~/.halcyon-token
   halcyon-admin --token-file ~/.halcyon-token token whoami
   halcyon-admin --token-file ~/.halcyon-token access holders users:write
   ```

5. **A viewer logs in**, sees the region, can rez an object, and its inventory opens. An account registered through the website logs in too.
6. **Scripts carried on.** A scripted object keeps its state after the region restarts, and `llGetEnv("sim_version")` says the version you installed. A script that restarted instead is logged with one Info line naming it and why; many such lines mean the script folder of step 2 is missing.
7. **Offline messages arrive.** Send one to an account that is logged out; it should arrive at that account's next login.
8. **The counts match.** Repeat the counts of step 1 and compare.
9. **The website's tools work**, if you use them: registration, a password reset, region XML, and the grid manager's three actions.

## 12. Finish up

- **Old sky and water textures.** If your grid stored 0.9.45's `TexturesAssetSet` in WHIP, delete these five assets from WHIP with its own tools (Halcyon cannot delete an asset), restart a region so it stores the new ones, and ask residents to clear their viewers' texture caches: `3c59f7fe-9dc8-47f9-8aaf-a9dd1fbc3bef`, `822ded49-9a6c-f61c-cb89-6df54f42cdf4`, `dc4b9f0b-d008-45c6-96a4-01dd947ac621`, `ec4b9f0b-d008-45c6-96a4-01dd947ac621` and `1578a2b1-5179-4b53-b618-fe00ca5a5594`. Two of them are ids that viewers have built in, which a grid must not serve; the other three are ids under which Halcyon stores different pictures, and a stored asset is never replaced.
- **If you override `AssetSets.xml`**, add the new set `EnvironmentPresetsAssetSet` to it, or the default sky, water and day cycle are missing.
- **Work through the warnings** in each process's start-up log: removed settings, old file formats, and old names.
- **Add an administrator** who was not among the accounts of god level 250 or more with `hc-database --access-apply administrator --account "First Last"`, or once you are logged in, `halcyon-admin access apply <account id> --template administrator`.
- **Keep the old programs, the old configuration and the dump** until you are sure you will not go back.

## If something goes wrong

**Before the new grid has started on the upgraded databases**, going back is complete: restore the dump (or point the old programs back at the untouched old MySQL server) and start the old programs.

**After the grid has run on 10.0**, going back costs something:

- The databases cannot be turned back from inside MySQL. Restoring the dump loses everything written since.
- An account that has logged in to 10.0 cannot log in to 0.9.45 until its password is reset through the website.
- A script that was recompiled by 10.0 restarts on 0.9.45, and a script that uses a function new in 10.0 does not compile there.
- A 0.9.45 region drops what it does not understand when it saves an object, such as PBR materials.

So check the grid thoroughly in step 11, before you open it to residents.

## Tell your residents and scripters

Residents will notice better viewer support (PBR materials, Bakes on Mesh, animated mesh, extended environments), full Unicode and emoji in names and text, display names, chat that crosses region borders, and physics with real masses and materials. Scripters will notice that many functions now answer as they do in Second Life, that strings count characters instead of bytes, and that objects and avatars have realistic mass. A script that pushes with a fixed number instead of one scaled by `llGetMass()` will behave differently, and prim stairs with tall steps can no longer be walked up.

Point scripters at the LSL and physics sections of the [10.0.0 release notes](../release-notes/10.0.0.md#lsl), and at [lsl-coverage.md](../lsl-coverage.md) for the state of every function.

## Reference

- [upgrading.md](../upgrading.md): what each kind of release promises, and the steps between releases.
- [database.md](../database.md): `hc-database`, each database upgrade, character sets.
- [configuration.md](../configuration.md) and [configuration-migration.md](../configuration-migration.md): every setting, and the move from INI to TOML.
- [compatibility.md](../compatibility.md): what a website toolkit and other tools depend on.
- [release-notes/10.0.0.md](../release-notes/10.0.0.md): what is new, what broke, and what is known not to work.
