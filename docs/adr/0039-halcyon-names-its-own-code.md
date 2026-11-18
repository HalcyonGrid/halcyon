# 0039. Halcyon names its own code

- Status: Accepted
- Date: 2026-11-17
- Decided by: the owner (asked for the rename on 2026-11-17 and accepted every decision below the same day: D1 to D6 of handoff brief 46)
- Amends: 0012 (its point "Namespaces did not change"; ADR 0012 gains a dated note and nothing else)
- Numbering: 0030 is still reserved for brief 31 and 0040 for brief 47's record; this one is 0039.

## Context

The modernization merged the old projects into `Halcyon.*` assemblies (ADR 0012) and kept the namespaces. Today the source lives under `OpenSim/` and
`InWorldz/`, the namespaces still start `OpenSim.` and `InWorldz.`, a new grid welcomes its residents to "InWorldz", the library is the "OpenSim Library",
script HTTP requests announce themselves as "InWorldz LSL" and the script engine is configured in a section called `["InWorldz.Phlox"]`. InWorldz the
company is gone and Halcyon is not OpenSimulator; the names make a reader look for something that is not there.

Measured at the tip of `modernize/dotnet11` on 2026-11-17 (stage A of brief 46; `git grep -i`, so every case): 3,614 tracked files; the two names
appear on 6,577 lines in 1,451 files and in 1,427 tracked paths. Of those lines about 2,245 are licence and copyright lines (kept), 1,803 are `using`
lines, 954 namespace declarations and 631 qualified names or identifiers in code (all renamed mechanically), 260 mention a directory, and about 1,500
need a decision or a rewrite: 350 are kept on purpose (below) and the rest are text, defaults, settings and comments. No stored data names a CLR
namespace as far as a search shows (no `TypeNameHandling`, `BinaryFormatter`, `NetDataContractSerializer` or assembly-qualified type name outside
tests); stage C proves it before any namespace changes.

## Decision

1. **One rule, enforced by a test.** "InWorldz" and "OpenSim", in any case (including `OpenSimulator`, `opensim`, `inworldz`), survive in a tracked file
   only on a line that `eng/legacy-names.allow` covers; new text, code and settings say "Halcyon". `LegacyNamesGuardTests` (in
   `tests/Halcyon.Repository.Tests`, run by `mise run test`) reads that file and the tracked files (`git ls-files`, so build output and scratch files are never read), and
   fails on any other line and on any tracked path that names them. It is in **report mode** (prints the count and passes) from brief 46 stage A, and
   **strict** from the end of stage D.
2. **What survives (the allow-list's categories).** **K1** licence and copyright: headers, `LICENSE`, `ThirdPartyLicenses/`, copyright holders' names, the BSD
   clause naming the OpenSimulator Project; never edited. **K2** history and attribution: prose that says where Halcyon came from or compares its
   behaviour with the old projects' (the README's history paragraph, a comment that explains a quirk by what the old project did, the SQL dump headers), the
   ADR directories (accepted records are not rewritten) and the imported projects' own records. **K3** other people's names and protocols: `OpenSimExtras`
   and anything else a viewer or a third-party tool reads, a viewer's own name for its build ("Firestorm's OpenSim build"), a package's published name in
   an audit record. **K4** stored identifiers a rename would orphan (the library's folder and item UUIDs, a database's own name on an existing grid). **K5**
   third-party code kept verbatim (none today). There is no compatibility-alias category: no old setting, type or module name is kept so that an old file keeps working.
3. **Namespaces.** The first part becomes `Halcyon`: `OpenSim.Framework.*` to `Halcyon.Framework.*`, `OpenSim.Region.*` to `Halcyon.Region.*`,
   `OpenSim.Data.*` to `Halcyon.Data.*`, `OpenSim.Grid.*` to `Halcyon.Grid.*`, `InWorldz.Region.*` to `Halcyon.Region.*`, `InWorldz.Testing` to
   `Halcyon.Testing`, the executable's `OpenSim` to `Halcyon`, and `OpenSim.Client`, `OpenSim.Services`, `OpenSim.Servers`, `OpenSim.ApplicationPlugins`,
   `InWorldz.ApplicationPlugins` and `InWorldz.VivoxVoice` the same way. Where the plain rule collides, **the assembly's name wins**:
   `InWorldz.Phlox.Engine.*` and `OpenSim.Region.ScriptEngine.*` to `Halcyon.Scripting.*` (`Halcyon.Phlox` is the compiler, a separate project that depends on
   nothing in Halcyon, and the engine must not sit inside its namespace); `OpenSim.Region.Physics.*` to `Halcyon.Physics.*` (the Jolt project already
   declares `Halcyon.Physics.*`); `OpenSim.Region.FrameworkTests.*` to `Halcyon.Region.Tests.*` (the test project's own namespace);
   `OpenSimProfile.Modules.OpenProfile` to `Halcyon.Region.CoreModules.Avatar.Profiles`, where its sibling `AvatarProfilesModule` is; Chattel's
   `InWorldz.Data.Assets.Stratus` to `Chattel.Stratus` (Chattel 3 is not yet published, so it joins that version's other breaking changes, with no extra bump).
   The full table is `eng/legacy-names.map`. (The services written after ADR 0033 already say `Halcyon.GridPages`, `Halcyon.ImBridge` and so on; the three
   older grid servers become `Halcyon.Grid.UserServer`, `.GridServer` and `.MessagingServer` as accepted. Choosing `Halcyon.UserServer` and the like instead
   is one line of the map each.)
4. **Types, files and directories.** `OpenSimBase` to `HalcyonBase`, `BaseOpenSimServer` to `BaseHalcyonServer`, `OpenSimBackground` to
   `HalcyonBackground`, `OpenSimConfigSource` to `HalcyonConfigSource`, `OpenSimUDPBase` to `UdpServerBase`, `OpenSimAppender` to `AnsiConsoleAppender` (not
   `ConsoleAppender`: log4net has one and a file that uses both would be ambiguous), `InWorldzChatLogModule` to `ChatLogModule`, with their files. Every project
   moves to `src/<project name>/` (`OpenSim/Framework` to `src/Halcyon.Framework`, `InWorldz/InWorldz.Phlox.Engine` to `src/Halcyon.Scripting`,
   `InWorldz/Chattel` to `src/Chattel`, and so on), the two in-tree test projects to `tests/Halcyon.Framework.Tests` and `tests/Halcyon.Region.Tests`;
   `OpenSim/Region/InWorldzModules` becomes `ApplicationPlugins`, `bin/assets/OpenSimAssetSet` and `bin/inventory/OpenSimLibrary` become `HalcyonAssetSet` and
   `HalcyonLibrary`; `tests/`, `tools/`, `bin/`, `deploy/` and `database/` stay.
5. **Names operators have written are renamed outright, with no alias.** This branch is already a major version, so each is a line in the upgrade notes
   and in `ObsoleteSettings` where a removed key already gets its one warning: the script engine's section `["InWorldz.Phlox"]` becomes `[Phlox]` and the
   Thoosa section `["InWorldz.Thoosa"]` becomes `[Thoosa]`; the `[InWorldz.PhysxPhysics]` fallback for `[Jolt]` is removed (the physics records are not
   rewritten); `storage_plugin`'s `"OpenSim.Data.MySQL.dll"` and `"OpenSim.Data.Null.dll"` go (`"mysql"` and `"null"` stay); the provider names
   (`database_provider`, `region_comms_provider`, the configuration plug-in file name) are removed where nothing reads them; the log4net appender type
   becomes `Halcyon.Framework.Console.AnsiConsoleAppender` with no subclass under the old name; region module names drop the prefix (`PhloxEngine`,
   `Thoosa`, `VivoxVoice`, `ChatLogModule`; the others follow the namespace map); `DefaultScriptEngine`'s default `InWorldz.Phlox` becomes `Phlox`. Logger
   names follow the namespaces, so a log4net `<logger name="OpenSim.Region...">` filter stops matching: an upgrade note (stage C writes the old-prefix to
   new-prefix list).
6. **Defaults residents and scripts see say Halcyon.** `DefaultGrid = "Halcyon"`, one "Welcome to Halcyon" for every login path, the login page title, the
   library's name ("Halcyon Library"), the asset set and library folders and files; an operator's setting still wins everywhere it did, the library's UUIDs do not change
   (K4). `llHTTPRequest`'s default user agent becomes `Halcyon LSL/<version> (Mozilla Compatible)` (`[Network] user_agent` still overrides it);
   the inter-object email host becomes `lsl.halcyon.local` and the old host is not accepted (a script with the old host written into its text stops
   receiving object-to-object mail until it is edited). `llSetContentType`'s "InWorldz" arm goes only after Firestorm's and Cool VL Viewer's sources show that their
   embedded browsers send "SecondLife"; otherwise it stays, allow-listed with that reason. The `MaxWearables` test for the dead InWorldz viewer goes
   (Imprudence stays).
7. **Dead things are removed, not renamed.** The hard-coded refusal of bot names that contain "inworldz" goes (a grid-configurable block list is a separate, later brief); the three
   `IsPlusUser` account types "inworldz co-founder", "inworldz grid monkey" and "inworldz employee" go; `WEBSITE_ABANDON` (a dead domain), `%APPDATA%\OpenSim`
   and `OpenSim.db` go if no live path reaches them; commented-out code naming the old products goes; a dead tracker or website link goes (a comment keeps its explanation).
8. **The rename is a committed, re-runnable script.** `eng/rename-legacy-names` (perl; a dry run unless `--apply`) reads `eng/legacy-names.map`, skips every line the
   allow-list covers, and running it twice changes nothing. Stage C runs its `namespaces`, `identifiers` and `files` stages, stage D its `directories` stage
   (`git mv`, then every reference). A branch made before stage C is brought across by running the same script on it. The script and the map stay until the
   close-out (brief 99 removes them); the allow-list and the guard stay.
9. **Order.** A (inventory, guard in report mode, map, script, this record), B (text, behaviour, settings, data files; no namespace, type or directory renames;
   after brief 47 removes standalone mode, which deletes code B would otherwise rename), a fresh-context review, C, D (each on a quiet tree, or with every open branch brought across).

## Consequences

- A contributor who adds a line that names the old products fails the guard (once strict) unless it belongs to K1 to K5 and is listed with a reason.
- Every operator who wrote a section, provider or appender name, or a log4net logger filter, edits it; the upgrade notes list each. A script with the old
  inter-object mail host or a web service that matched the old user agent needs a change on its own side.
- Stages C and D touch almost every `.cs` file and move every project, so they conflict with any branch that is open; each is run when none is, or each open
  branch is brought across with the script first.
- `git log --follow` still tracks a moved file (the moves are `git mv`); `git blame` across the rename needs `--follow` or the commit named in the report.
- A branch that adds a `using OpenSim.*` line after stage C fails the build, which is the intended reminder.

## Evidence

- Stage A of handoff brief 46, 2026-11-17: the inventory above; `eng/legacy-names.allow`, `eng/legacy-names.map`, `eng/rename-legacy-names` and
  `tests/Halcyon.Repository.Tests`. The script was run on a scratch copy of the tree: stages C and D left `mise run build` with 0 errors (one new
  warning, a duplicate `using` where two namespaces merged), and a second run changed nothing.
- ADR 0012 for the decision this amends; ADR 0033 for the services that already say Halcyon.

## Correction, 2026-11-17 (the owner, after the stage B review)

The body above stands except for these points, which changed when stage B was reviewed. (1) `[Startup] storage_plugin` is not kept as a setting that takes `mysql` or `null` (point 5): it is removed, ignored with one warning, and the region always stores in MySQL; the null store stays in the code for tests only (ADR 0012's two-implementation seam for region storage). A region with no `storage_connection_string` stops at start-up and says so. (2) `[SMTP] internal_object_host` (point 6) is removed and ignored with one warning: nothing ever read it, so the mail host rename had nothing to rename. (3) The user server's default library name stays `Library`, not `Halcyon Library` (point 6): a viewer translates that exact name. (4) `llGetEnv("inworldz")` keeps answering `1` wherever it did on a grid that set nothing, so a script that gates on it keeps working. (5) The unused XMPP stanza classes, `AssetConfig` and `InventoryConfig` were deleted before stage C. (6) `--convert-config` translates no names; it adds a note for each old name it carries across.

## Stage C, 2026-11-17 (namespaces, type names and file names renamed)

Done by `perl eng/rename-legacy-names --stage namespaces,identifiers,files --apply` (1,206 files; a second run changes nothing), as the map says. Three things the body did not settle: (1) the twelve region module ids that were full class names (`Setup_OpenSim.Region.CoreModules...`) follow the namespace, and the old keys are warned about by `ObsoleteSettings` like the other renamed keys, because a `disabled` under an old key would otherwise stop disabling the module without a word; the short ids (`TerrainModule`, `FlexiGroups`, ...) did not change. (2) The proof that no stored form names a namespace (point 8 of the brief) is `StoredFormsAreNamespaceFreeTests`, which reads bytes and XML written by the code before the rename, and Chattel's `TestLegacyFormats`. (3) The upgrade notes for the log4net appender type, the logger prefixes and those module keys are in `docs/configuration-migration.md`, and compatibility row 16 is their record.

## Removal of the guard and the script, 2026-11-17 (the owner)

The guard test (`tests/Halcyon.Repository.Tests`), the allow-list, the rename map and `eng/rename-legacy-names` are removed once the last branch was brought across: the old names are not coming back, and the work is sequenced so no branch needs the script again. The rule in point 1 stands as a convention, kept by review, with the same exemptions (K1 to K5); it is no longer enforced by a test. The inventory above and the stage notes record what the script did.
