# Moving your configuration from INI to TOML

Halcyon reads its configuration from **TOML** files now (ADR 0016), not INI. The setting names are the same, so what
you know about `Halcyon.ini` still holds. The format around them changed, and one command converts your files.

This page is about the files. The upgrade as a whole, for a grid set up with the website toolkit, is in
`docs/upgrading.md` when it is written (brief 09, part 2). Nothing the toolkit does with the region XML, the launch
line or the database changes (ADRs 0017 and 0018).

## The command

```sh
Halcyon --convert-config Halcyon.ini                         # writes Halcyon.toml beside it
Halcyon --convert-config Halcyon.ini config/*.ini Region.ini # as many files as you like
mise run config:convert -- Halcyon.ini                       # the same, from a source checkout
```

It writes `<name>.toml` next to each file you name. It **never edits the original and never overwrites** a `.toml` that
is already there (it says so and moves on). It prints, for each file, how many sections and settings it converted and
anything it noticed. The conversion is read back and compared, key by key, with how the old reader understood the
original; if they do not agree, nothing is written for that file.

What it converts:

| File | Result |
| --- | --- |
| `Halcyon.ini`, `Region.ini`, `config/*.ini`, `aperture.ini` | `<name>.toml`, same sections and keys |
| `Regions/*.xml` (a region definition: `<Root><Config .../></Root>`) | `Regions/<name>.toml`, a `[Region]` section with the same settings |
| `mysql_connection.ini` | `mysql_connection.toml`, with the settings in a `[MySql]` section |

What it does not touch: the grid servers' `UserServer_Config.xml`, `GridServer_Config.xml` and
`MessagingServer_Config.xml`, and `estate_settings.xml`, which stay as they are in this release.

### What the tool does to a file

It works line by line, not by reading the file and writing it out again, so **comments, blank lines, order, spacing,
commented-out example settings, line endings and a byte-order mark are all kept**.

- `; comment` becomes `# comment`, also after a value.
- `[Section]` and `key = value` lines are rewritten. A name that is not a plain word (`[My Region.1]`) is quoted:
  `["My Region.1"]`.
- A value becomes a TOML **number or `true`/`false` only when it reads back as exactly the same text**. `9000` and `true`
  stay what they are; `0123`, `1.50`, `yes`, `True`, `+5` and `192.168.0.1` become quoted strings, so nothing changes
  meaning on the way. Placeholders such as `%RegIntIP%` and `[Port]` become strings too; after your script puts a number
  in (`http_listener_port = "9500"`), the number is still read as a number.
- Settings the simulator **removed** are not carried across: the line is commented out as `# (not converted: ...)` (without its value) and the tool's
  output says so with the line number. Today that is the six settings of the region's HTTPS listener (`http_listener_ssl` and the rest,
  [configuration.md](configuration.md#settings-that-are-read-and-ignored)): a proxy and `[Network] public_url` replace them.
- TOML does not allow what INI did quietly, so: a **repeated key** keeps the first value (what the old reader did) and the
  later ones are commented out with a note; a **repeated section** keeps only the last one and the earlier ones are
  commented out; a **setting before the first `[section]`** (the old reader ignored it) is commented out. Each is listed
  in the tool's output with its line number.
- A line the old reader could not read (no `=`, an unclosed quote, a `#` comment, which was never valid in the old
  format) stops the conversion of that file with the line number.

### Before and after, from the shipped sample

`bin/Halcyon.sample.ini` (before):

```ini
    http_listener_port = 9000
    hostname = 192.168.147.100
```

after the tool:

```toml
    http_listener_port = 9000
    hostname = "192.168.147.100"
```

The sample that ships is now `bin/Halcyon.sample.toml`. It was made by the tool and then edited by hand (a new header,
`yes` is `true`); every setting of the old sample is in it with the same value.

## Standalone mode is removed (ADR 0040)

The simulator now runs only as a region of a grid, so a few settings changed place or went. `[Startup] gridmode = false` (file,
`HALCYON__STARTUP__GRIDMODE`, or `-gridmode`) and any `gridmode` value that is not `true` or `false` **stop start-up** with exit code 1 and a
message that says why; `gridmode = true` is ignored with one warning, and a file with no `gridmode` (as every standalone file was) starts a grid
region, with one error-level line if it has a `[StandAlone]` section. Move `[StandAlone] LibraryName`, `LibrariesXMLFile` and `AssetSetsXMLFile` to
`[Library]` (the old place is still read, with one warning per key). The rest of `[StandAlone]`, `[Network] default_location_x` and `_y`, and
`[Modules] UserServices` are ignored with one warning each: the user server holds the accounts, so make them there. The
setting-by-setting list is in [configuration.md](configuration.md#settings-that-are-read-and-ignored); the compatibility row is
[compatibility.md](compatibility.md) row 14.

## Upgrading to the Halcyon names

ADR 0039 (handoff brief 46) makes Halcyon's own code, settings and defaults say Halcyon where they said InWorldz or OpenSim. This branch is already
a major version, so **no old spelling is kept as an alias**: a setting under its old name is not read. Where a warning can say so, the simulator or the grid
server logs one line per stale name (section, key or attribute) and tells you the new one. This is the whole list; the first column of each
table is the old name.

### Settings you wrote in your files

| Old | New | If you leave it |
| --- | --- | --- |
| `["InWorldz.Phlox"]` section of `Halcyon.toml` (the script engine: `AllowGodFunctions` and the rest) | `[Phlox]`, same keys (no dot, so no quotes) | One warning; nothing in the old section is read, so `AllowGodFunctions` is off and the other keys take their defaults |
| `["InWorldz.Thoosa"]` section (`enable_serialization_engine`) | `[Thoosa]`, same keys | One warning; the serialization engine runs even if the old section turned it off |
| `[InWorldz.PhysxPhysics]` section (it was an accepted old name for `[Jolt]`) | `[Jolt]` | One warning; its keys are not read, so gravity and the limits take their defaults |
| `[Startup] storage_plugin` (`"mysql"`, `"null"`, or an old DLL name such as the two it used to take) | removed: delete it; the region always stores in MySQL | One warning; the setting is ignored. A region with no `storage_connection_string` stops at start-up and says so (the built-in SQLite default is gone) |
| `[Modules] Setup_InWorldzChatLogModule`, `Setup_InWorldzPhloxEngine`, `Setup_InWorldzThoosa`, `Setup_InWorldzVivoxVoice` | `Setup_ChatLogModule`, `Setup_PhloxEngine`, `Setup_Thoosa`, `Setup_VivoxVoice` | One warning each; the module loads as if the key were not there (a `disabled` in the old key no longer disables it) |
| `database_provider` and `region_comms_provider` in `UserServer_Config.xml`, `GridServer_Config.xml`, `MessagingServer_Config.xml` (they named plug-in DLLs; nothing has loaded one since ADR 0012) | removed: delete them | One warning per attribute, naming the file; nothing was reading them |
| `[Startup] DefaultScriptEngine = "InWorldz.Phlox"` (the default) | `Phlox` | Nothing: the value never chose an engine; delete the line |

### Defaults a grid that set nothing now shows its residents

A grid that set one of these keeps what it set.

| Old | New | Where an operator sets their own |
| --- | --- | --- |
| The grid is called `InWorldz` where `[GridInfo]` does not say (`llGetEnv` `grid_management`, `grid_nick`, `grid_name` and `shard`) | `Halcyon` | `[GridInfo] gridmanagement`, `gridnick`, `gridname`; `[Network] shard` |
| The login message `Welcome to InWorldz`, `Welcome to InWorldz!` and `Welcome to an InWorldz compatible grid` | one text, `Welcome to Halcyon`, on every login path | `default_startup_message` in `UserServer_Config.xml`, or the login message in the `gridsettings` table |
| The login page's title `InWorldz Login` | `Halcyon Login` | `http_loginform.html` in the configuration directory |
| The user server's library name `InWorldz Library` | `Library`, the name the simulator, the inventory server and the Compose file already use | `library_name` in `UserServer_Config.xml`. A viewer translates the name `Library`, so it is not `Halcyon Library` as ADR 0039 first said |

### What scripts and viewers see

| Old | New | Note |
| --- | --- | --- |
| `llHTTPRequest` announces itself as `InWorldz LSL/<version> (Mozilla Compatible)` | `Halcyon LSL/<version> (Mozilla Compatible)` | `[Network] user_agent` still overrides it. A web service that matched the old string: set the old value there, or match the new one |
| `[SMTP] internal_object_host` (default `lsl.inworldz.local`) | removed: delete it | One warning; nothing ever read it (every `llEmail` goes through the SMTP server), so no script's mail changes |
| `llSetContentType` served a request whose agent contained `SecondLife` or `InWorldz` | only `SecondLife` (Firestorm's and the Cool VL Viewer's embedded browsers both send it) | The dead InWorldz viewer's agent is no longer special |
| `llGetEnv("inworldz")` | unchanged: `1` where `[GridInfo] gridmanagement` is unset, `Halcyon` (the default grid) or `InWorldz`, otherwise empty (it no longer throws with no `[GridInfo]` section) | A script that gates on it keeps working on a grid that set nothing. `llGetEnv("halcyon")` is `1` and is the key for this product |
| A bot whose first or last name contained `inworldz` was refused | no longer refused for that | A grid-configurable list of reserved names is a later brief |
| A 1.x viewer called `InWorldz Release 1.` was sent 15 wearables | sent all 16 | Imprudence still gets 15 |
| The account types `inworldz co-founder`, `inworldz grid monkey` and `inworldz employee` counted as Plus users | they do not | `plus`, `cornerstone`, `cornerstone plus`, `founding member` and `retired founding member` still do |

### Log lines, names and texts

| Old | New | Where you might notice |
| --- | --- | --- |
| The log tags `[MySQLUserData.InWorldz]` and `[MySQLGridData.InWorldz]` | `[MySQLUserData]` and `[MySQLGridData]` | A log search or alert that matches the tag |
| The log tags `[InWorldz.Phlox]`, `[InWorldz.Thoosa]` and `[InWorldz.PhysxPhysics]` | `[Phlox]`, `[Thoosa]` and `[Halcyon.Physics]` | The same |
| The log line `[CURRENCY] InWorldz Currency Module is activated` | `[CURRENCY] Currency module is activated` | The same |
| The grid server's logger name `OpenSim.Grid.GridServer` | `Halcyon.Grid.GridServer` | A log4net `<logger name="...">` filter (the other loggers follow their namespaces in stage C) |
| The currency module's name `InWorldzCurrencyModule` | `AvatarCurrency` | A module list; nothing looks it up |
| The Plus-parcel abandon alert "...please do so from the website at http://inworldz.com/plus/abandon" | "...please do so from the grid's website." | A viewer's alert; the web address was a dead domain |
| The welcome notecard's text `Hello and thank you for using OpenSim. For more infomation visit ...` (`bin/assets/NotecardsAssetSet/welcomeNote.txt`) | `Hello and thank you for using Halcyon.` | **The asset id is unchanged.** A grid that already loaded the asset set keeps its stored copy (the `AssetSets.xml.loaded` marker says it was loaded); only a new grid, or one that removes the marker, gets the new text |

**The library and asset set folders** are renamed (`HalcyonLibrary` and `HalcyonAssetSet`, with the files in them, and the section name
in `Libraries.xml`); the folder and item ids are unchanged, so nothing stored changes. A configuration that names the old files
(`LibrariesXMLFile`, `AssetSetsXMLFile`) is edited to the new paths. The shipped `bin/inventory/Libraries.xml` and `bin/assets/AssetSets.xml` are
already.

### The log4net appender, the logger names and the module keys (the namespace rename)

The code's namespaces and a few type names changed too (stage C of the same brief). Three things you may have written into a file name them.

**1. The console appender type.** If your own log4net file (an `app.config`, a `log4net.*.config` or the file named by `--logconfig`) uses the
simulator's coloured console appender, rename its type; the old one no longer exists, and a log4net file that names it starts the process with no
console output (log4net reports the missing type only on its own internal channel).

| Old appender type | New | Where you might notice |
| --- | --- | --- |
| `<appender type="OpenSim.Framework.Console.OpenSimAppender, Halcyon.Framework">` | `<appender type="Halcyon.Framework.Console.AnsiConsoleAppender, Halcyon.Framework">` | A console that stays empty. The shipped `app.config` files and `deploy/docker/log4net.halcyon.config` already say the new name; `log4net`'s own appenders (`log4net.Appender.ConsoleAppender`, `RollingFileAppender`) are unchanged |

**2. Logger names.** Almost every class logs through a logger named after its own full class name, so a `<logger name="...">` filter or level in
your log4net file stops matching when the namespace changes. Rename the prefix; the rest of the name is the class and is unchanged, except for the five types
renamed in the last rows. A line that says `[Tag]` in the log text did not change in this step (the tags that did are in the table above).

| Old logger prefix (a namespace, so it covers everything below it) | New prefix |
| --- | --- |
| `OpenSim.Framework` | `Halcyon.Framework` |
| `OpenSim.Data` | `Halcyon.Data` |
| `OpenSim.Grid` (the grid servers and the grid services) | `Halcyon.Grid` |
| `OpenSim.Region` (the region: scene graph, client stack, modules, communications) | `Halcyon.Region` |
| `OpenSim.Region.Physics` | `Halcyon.Physics` (the Jolt engine's own loggers were already there) |
| `OpenSim.Region.ScriptEngine` and `InWorldz.Phlox.Engine` | `Halcyon.Scripting` (the one script engine's assembly) |
| `InWorldz.Region` (for example the serialization engine `InWorldz.Region.Data.Thoosa`) | `Halcyon.Region` (`Halcyon.Region.Data.Thoosa`) |
| `InWorldz.ApplicationPlugins` and `InWorldz.VivoxVoice` | `Halcyon.ApplicationPlugins` and `Halcyon.VivoxVoice` |
| `OpenSimProfile.Modules.OpenProfile` | `Halcyon.Region.CoreModules.Avatar.Profiles` (beside the other profile module) |
| `OpenSim.Services`, `OpenSim.Servers`, `OpenSim.Client`, `OpenSim.ApplicationPlugins` | the same names under `Halcyon` |
| `OpenSim` (the simulator's start-up classes: `OpenSim.Application`, `OpenSim.ConfigurationLoader`, `OpenSim.HalcyonSimulator`, ...) | `Halcyon` (`Halcyon.Application`, ...) |
| `InWorldz.Data.Assets.Stratus` (Chattel's asset type) | `Chattel.Stratus` |
| `OpenSim.OpenSimBase`, `OpenSim.OpenSimBackground`, `OpenSim.Framework.Servers.BaseOpenSimServer`, `OpenSim.Region.ClientStack.LindenUDP.OpenSimUDPBase`, `OpenSim.Framework.Console.OpenSimAppender` | `Halcyon.HalcyonBase`, `Halcyon.HalcyonBackground`, `Halcyon.Framework.Servers.BaseHalcyonServer`, `Halcyon.Region.ClientStack.LindenUDP.UdpServerBase`, `Halcyon.Framework.Console.AnsiConsoleAppender` |

So a level for the scene classes is now set with `<logger name="Halcyon.Region.Framework.Scenes">`, and one for everything the simulator's start-up classes
log with `<logger name="Halcyon">`. The grid server's logger `Halcyon.Grid.GridServer` was renamed in the table above and is already in the new form.

**3. Region module keys that are full class names.** A region module's key in `[Modules] Setup_<Id>` is its id in the module catalog. Twelve ids
were full class names, and follow the namespace: write the key in quotes, since it holds dots. The old key is ignored with one warning that names the new
key, so a `disabled` written under the old name no longer disables the module (it loads), until the key is renamed. The other ids are short names
and did not change (`FlexiGroups`, `TerrainModule`, `PlusParcelModule`, `UrlModule`, ...); the four that carried the old product's name were
renamed in the settings table above.

| Old key | New key |
| --- | --- |
| `"Setup_OpenSim.Region.CoreModules.Agent.SceneView.SceneViewModule"` | `"Setup_Halcyon.Region.CoreModules.Agent.SceneView.SceneViewModule"` |
| `"Setup_OpenSim.Region.CoreModules.Capabilities.<Module>"` for `AgentPreferencesModule`, `AssetCapsModule`, `AssortedCapsModule`, `CapabilitiesModule`, `EventQueueGetModule`, `InventoryCapsModule`, `InventoryServiceModule`, `MeshUploadFlagModule`, `SeedCapModule`, `SimulatorFeaturesModule`, `TaskInventoryCapsModule` | `"Setup_Halcyon.Region.CoreModules.Capabilities.<Module>"` |

Other module names a log or the module list may show also follow the namespace (the serialization engine reports `Halcyon.Region.Data.Thoosa`).
Nothing stored carries a namespace: the databases, the region XML, the asset and script state formats and the wire formats are unchanged (brief 46's proof is
`StoredFormsAreNamespaceFreeTests`).

## The offline message service and the sample

`bin/Halcyon.sample.toml` now sets `[Messaging] OfflineMessageService = "http://127.0.0.1:8008"`, the built-in offline message service ([offline-messages/api.md](offline-messages/api.md)), so a grid built from the sample has offline messages with no URL typed. What that means for a
configuration you already have:

| You have | What happens | What to do |
| --- | --- | --- |
| a `Halcyon.toml` of your own over the sample, with no `OfflineMessageURL` | the module is on and calls the service; with no `OfflineMessageToken` it is off and logs one error naming that key | run the service ([containers.md](containers.md)) and set `OfflineMessageToken` (from the environment: `HALCYON__MESSAGING__OFFLINEMESSAGETOKEN`), or set `OfflineMessageModule = "None"` |
| `OfflineMessageURL` pointing at the website toolkit's page, layered over the sample | both keys are set: the module does not run and one error names the two keys | add `OfflineMessageService = ""` to your own file; consider `OfflineMessageURLCompat = "toolkit"` |
| `OfflineMessageURL` pointing at the instant-message bridge | the same | the same `OfflineMessageService = ""`, and do not run the built-in offline message service beside the bridge (the two are exclusive); the bridge's own `offline_upstream` (`none` or `legacy`) chooses what stores behind it |
| neither key, in a file that does not layer over the sample | the module stays off and logs one warning naming both keys | nothing, or choose one |

New optional keys: `OfflineMessageToken`, `OfflineMessageTimeoutSeconds` (5), `OfflineMessageRootWaitSeconds` (60), `OfflineMessageURLCompat` (all in [configuration.md](configuration.md), `[Messaging]`).
Moving a grid's queue between the page and the service is [offline-messages/toolkit-coexistence.md](offline-messages/toolkit-coexistence.md).

## If you do nothing, until 11.0

If there is no `Halcyon.toml` but there is a `Halcyon.ini`, Halcyon reads the old file and carries on, and it logs a
warning on every start that names the command above. The same holds for the region and drop-in files and for
`mysql_connection.ini`. The old reader stays through all of 10.x and is removed in 11.0 (ADR 0047 point 7). A file named on the launch line with
`.ini` in its name (`--inifile=Region.ini`) is read as the old format.

## What changed

**Names stay, case does not matter.** `[Startup] gridmode` is still `gridmode`. Section and setting names are now
looked up without regard to case (`GridMode` finds `gridmode`), where they used to have to match exactly.

**Typos in numbers are caught.** A setting that cannot be read as the type the code wants (`maxplayers = "ten"`)
used to stop start-up when it was read; where the code has a default it now uses the default and **logs a warning**.
Before, an unreadable value with a default also stopped start-up.

**Lists.** A semicolon-separated list is still a string. A TOML array also works where code reads a list: it is read as
its elements joined with commas.

**Renamed settings and switches.** The old names still work.

| Old | New | Notes |
| --- | --- | --- |
| `inifile`, `-inifile` | `config_file`, `-config` | default `Halcyon.toml` (then `Halcyon.ini`) |
| `inimaster`, `-inimaster` | `config_master` | a path; see below |
| `inidirectory`, `-inidirectory` | `config_directory` | default `config`; reads `*.toml`, and `*.ini` that have no `.toml` beside them |

Using an old name logs one information line. The launch line the website toolkit gives each region,
`Halcyon.bat --inimaster=..\Halcyon.ini --inifile=Region.ini`, keeps working: master read first, the region file
overriding it. (Aperture takes `-config` too; `-inifile` still works there.)

**Removed.**
- `Halcyon.xml` as a configuration file.
- Configuration fetched from an HTTP URL (`inimaster` or `inifile` as `http://...`). Save the file and name it. This is
  about the main configuration only: **a region definition fetched from the website
  (`region_info_source = "webserver"`, `regionload_webserver_url`) works as it always has**, and so do region XML
  files on disk.
- Nini's `Include` and `${section|key}` expansion. Nothing shipped used them.
- `[Startup] use_aperture_server`. Aperture is always used and the simulator no longer serves textures and meshes (ADR 0027,
  2026-11-16). The converter carries the key over like any other, and the simulator ignores it with one warning until 11.0
  (through all of 10.x); delete it, and set `[Startup] aperture_server_caps_token` (the simulator does not start without it) and, if
  Aperture is not on port 8000, `aperture_server_port`. A grid that ran with `use_aperture_server = no` has to run Aperture
  on every region server host.
- The remote console, the XML-RPC remote admin and the JWT code (ADR 0019, breaking, no compatibility shim), and with them
  `[Startup] console = "rest"`, `[Network] console_port`, `[Network] ConsoleAllowedOrigin` and the user server's
  `[JWT] enabled`, and `ssl_public_certificate` and `ssl_private_certificate` in the grid servers' `*_Config.xml` files. The
  converter carries them over like any other key; the processes ignore each with one warning until 11.0 (through all of 10.x); delete them.
  `"rest"` gets the local console. The [admin API](admin-api.md) is the replacement (`[AdminApi]`, with
  `allowed_origins` in place of `ConsoleAllowedOrigin`). `[Network] SSLCertFile` is ignored with one warning too (until 11.0) (see
  [configuration.md](configuration.md#settings-that-are-read-and-ignored)); nothing reads it now.
- `[Startup] Stats_URI` and the statistics JSON it named, the console's `show stats` and `show assets`, and the hourly statistics log
  line (ADR 0038, 2026-11-17). `Stats_URI` is ignored with one warning until 11.0. Statistics are metrics now: set
  `[Metrics] otlp_endpoint` (see [metrics.md](metrics.md)).

**Region definitions on disk.** `Regions/*.toml` is the form now, one region per file, in a `[Region]` section with the
same settings the XML file had as attributes. `Regions/*.xml` is still read (there is no date for removing it); if a `.toml`
and an `.xml` have the same name, the `.toml` is used. A first start with no region files writes `Regions/default.toml`.
The console's `create region <name> <file.toml>` writes TOML.

**Saving.** The console's `config save` writes the current settings as generated TOML. **Comments are not kept** on that
path; keep your own file for what you want to annotate.

## Layers

Each layer overrides the ones before it:

1. built-in defaults
2. the master file (`config_master`, a path to a file; given as `-config_master=` or `-inimaster=`)
3. `config/*.toml`, in name order (or the folder `config_directory` names)
4. `Halcyon.toml` (or the file `-config` names)
5. environment variables
6. the command line

At start-up the log names every layer that was used (`[CONFIG] Layer: main file /path/Halcyon.toml`), and for the
environment the variable names, never the values. To find which layer set a value, read those lines in order: the last
layer that names the setting won. Settings that look like secrets (a name with `password`, `key`, `secret`, `token`,
`connection_string`) are never logged with their values.

## Environment variables

`HALCYON__<SECTION>__<KEY>` sets `[Section] key`. The prefix is `HALCYON` and the separator is **two** underscores;
names ignore case; a section or key whose own name contains two underscores cannot be set this way. Values are text and
read through the same typed getters, so `HALCYON__NETWORK__HTTP_LISTENER_PORT=9500` is a number. This is the way to keep
a password out of a file and to configure a container:

```yaml
# docker-compose.yaml (a sketch; docs for the container images come with brief 26)
services:
  halcyon:
    image: halcyon
    volumes:
      - ./Halcyon.toml:/halcyon/Halcyon.toml:ro      # everything that is not secret
    environment:
      HALCYON__STARTUP__CORE_CONNECTION_STRING: "Data Source=db;Database=halcyon;User ID=halcyon;password=${DB_PASSWORD}"
      HALCYON__STARTUP__STORAGE_CONNECTION_STRING: "Data Source=db;Database=halcyon_rdb;User ID=halcyon;password=${DB_PASSWORD}"
      HALCYON__NETWORK__HTTP_LISTENER_PORT: "9000"
```

## Unchanged

The grid servers' `*_Config.xml` files, `estate_settings.xml`, the library and asset-set lists under `bin/inventory` and
`bin/assets`, the region XML the website serves, the database, and the command-line switches that are not about files.
