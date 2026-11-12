# 0016. Configuration moves to TOML, read by a Halcyon-owned layer

- Status: Accepted, refined by 0017 (points 5 and 7 are amended there; where this record and 0017 differ, 0017 governs). Design decided and the conversion approach proven by a spike; implementation is brief 07
- Date: 2026-11-12

## Context

Halcyon reads its configuration through `nini-core` (last release 2022), a library for the INI dialect that came with OpenSimulator. The owner's rule is no dead libraries, so the library has to go. The owner also prefers TOML to INI and is willing to rework configuration from first principles because this branch is already a breaking change, provided existing configurations can be ported by a tool, automatically, or at least by documentation.

How configuration is used today (measured 2026-11-12):

- 153 source files use Nini. `IConfigSource` appears 157 times, `IniConfigSource` 19, `AddSwitch` 18, `XmlConfigSource` 15, `Merge` 7, `ArgvConfigSource` 4.
- Modules receive the whole source or one section and read keys through typed getters with defaults (`GetBoolean("x", false)`). Sections are also **changed at run time**: about 86 calls to `Set`, 15 to `AddConfig`. `OpenSimBase` can save the current configuration back to a file.
- `ConfigurationLoader` layers: built-in defaults, an optional master file (a path, or XML fetched over HTTP), every `*.ini` in a `config` directory, the main `Halcyon.ini`, a legacy `Halcyon.xml` fallback, then command-line switches on top.
- The shipped sample, `bin/Halcyon.sample.ini`, has 26 sections and 82 keys and a great deal of explanatory comment. It uses no includes and no `${section|key}` expansion.
- Configuration is not only `Halcyon.ini`. Region definitions are read and written as XML (`RegionInfo`, `RegionLoaderFileSystem`, `Util.cs`); `GridInfoService` and the user server re-read `Halcyon.ini`; the three grid servers have their own XML files; `MySQLLogData` reads `mysql_connection.ini` through a separate `IniFile` class. Several `XmlConfigSource` uses are reading data (asset set lists, the library folder), not configuration.
- There is no way to override a setting from the environment, which matters now that Halcyon is run in containers and tested with Testcontainers (ADR 0015), and which is the normal way to supply secrets (database passwords, JWT keys).

What operators need, thinking from the use cases rather than from the old format: a file they edit by hand with comments that survive, typed values so a typo in a number is an error rather than a silent default, a way to layer a shared base with per-host overrides, environment overrides for containers and secrets, and a clear message when a setting they have is obsolete or unknown.

## Decision

1. **TOML 1.0 is the configuration format.** The main file is `Halcyon.toml` (sample: `Halcyon.sample.toml`), the drop-in directory holds `*.toml`, region definitions are TOML. The library is **Tomlyn** (xoofx/Tomlyn: 2.11.1 released 2026-11-08, 7 million downloads, not archived). The implementer re-checks maintenance on the day, per the owner's rule on dead libraries.
2. **Section and key names do not change.** `[Startup]`, `gridmode`, `storage_connection_string` all keep their names, so documentation, the wiki, muscle memory and every `Configs["Startup"].GetString("gridmode")` carry over. Lookup stays case-insensitive, as it is today.
3. **Keep a Halcyon-owned `IConfigSource`/`IConfig` API shape** (namespace `Halcyon.Configuration`, in `OpenSim/Framework`) as the access layer, so the 153-file change is a namespace swap that the compiler checks. Typed getters accept both native TOML values and the strings the old format produced: `GetBoolean` takes a TOML boolean or the string `true`/`false`; `GetInt` a TOML integer or a numeric string; `GetString` on a non-string value returns its canonical text (a float always shows a decimal point, `1.0` not `1`). Runtime `Set`, `AddConfig`, `Merge` and enumeration keep working.
   *Rejected: Microsoft.Extensions.Configuration.* It is maintained, but it is read-mostly, hierarchical and case-quirky; Halcyon's run-time mutation and section hand-off do not fit it. *Rejected: typed options classes everywhere now.* That is the better end state and the layer does not prevent it, but doing it across 153 files at once is a rewrite with behaviour risk and no user-visible gain over the format change. Modules can move to typed binding one at a time later, each with its own change.
4. **Layers, lowest to highest precedence:** built-in defaults; master file (`config_master`, a path; the XML-over-HTTP option is removed); `config/*.toml` in name order; `Halcyon.toml`; **environment variables** `HALCYON__<SECTION>__<KEY>` (case-insensitive; this is the way to supply secrets and container settings); command-line switches. Every layer is logged by name at start-up, never by value for keys that look secret.
5. **Removed:** `Halcyon.xml` as a configuration file, configuration fetched from an HTTP URL, and Nini's include and `${}` expansion, which are unused. This is the breaking part, and it is documented in the migration guide. The `inifile`, `inimaster` and `inidirectory` settings and the `-inifile` switch are renamed (`config_file`, `config_master`, `config_directory`, `-config`); the old names are accepted with a warning during the transition.
6. **Porting existing configurations, three ways:**
   - **A tool**: `Halcyon --convert-config <file>...` (also `mise run config:convert`) converts ini to TOML. It works **line by line, not by parsing and re-writing**, so comments, blank lines, ordering and commented-out example settings are all kept: `;` comments become `#`, `[Section]` and `key = value` lines are rewritten, everything else passes through. Values become TOML booleans or integers or floats **only when the typed value's canonical text equals the original text**; everything else is a quoted string (so `0123`, `1.50` or `yes` are never changed). Section and key names that are not valid bare TOML keys (region names with spaces or dots) are quoted. Duplicate keys and duplicate sections, which TOML forbids, are reported and the later key wins, as in Nini. It never overwrites an existing output file and never edits the input.
   - **Automatically, for one release**: if there is no `Halcyon.toml` but a `Halcyon.ini` (and likewise for region files and `mysql_connection.ini`), Halcyon reads the old file with a legacy reader, logs a deprecation warning each start naming the command that converts it, and carries on. Nothing is written without the operator asking. The legacy reader is deleted in the release after.
   - **Documentation**: `docs/configuration-migration.md`: the command, what changes, the renamed settings, the removed features and the environment-variable scheme, with before and after examples taken from the real sample.
   The converter is proven by an equivalence test: for the sample and every ini fixture in the repository, the effective configuration read through the legacy reader equals the effective configuration read from the converted TOML, key by key.
7. **Scope.** In: the simulator's main configuration, the drop-in directory, region definitions, `mysql_connection.ini`, and the two places that re-read `Halcyon.ini`. The three grid servers' XML files move only if they turn out to use the same machinery; otherwise they are listed in the migration guide as unchanged for now. `XmlConfigSource` uses that read data, not configuration, become plain `System.Xml.Linq`.
8. **Saving.** The console's save-configuration command writes the current settings as generated TOML. Comments are not preserved on that path; the guide says so.

## Consequences

- Every existing deployment has to convert once. The tool and the one-release automatic fallback make that a single command, but it is a break and is called out in the release notes.
- Wrong types become visible. `maxplayers = "ten"` fails at the getter instead of silently becoming the default, unless the getter is given a default, in which case the layer logs a warning that the value could not be read as the requested type. (This is the one deliberate behaviour change. What Nini does with a malformed value, return the default or throw, has not been checked yet; the characterization tests in brief 07 record it, and this record is amended if the answer changes the decision.)
- The configuration layer is about a thousand lines of Halcyon code with a test suite, replacing a dormant dependency; Tomlyn is an actively maintained one.
- Environment overrides make containerised deployments and Testcontainers-based tests simpler, and keep secrets out of files.
- Region definitions and grid-server files are the long tail. The guide must be honest about which are converted.
- Typed options per module remain an open, incremental follow-up.

## Evidence

- Usage counts above come from `grep` over the repository on 2026-11-12; the loader is `InWorldz/Halcyon/ConfigurationLoader.cs` (layering at lines 70 to 129, defaults from 202).
- Spike, 2026-11-12: a thirty-line line-by-line converter run over `bin/Halcyon.sample.ini` produced valid TOML (checked with a TOML 1.0 parser): 26 sections, 82 keys, all comments preserved, 47 strings, 15 integers, 17 booleans and 3 floats (`strength = 1.0`, `density = 0.5`, `tree_density = 1000.0`), no duplicate keys or sections. It is a proof of approach, not the implementation; it did not yet treat quoting of section names, trailing comments or the canonical-text rule on a corpus.
- Tomlyn: nuget.org (version 2.11.1, 7.18 million downloads) and GitHub (`xoofx/Tomlyn`, pushed 2026-11-08, not archived), both checked 2026-11-12.
- Related: 0010 (dependencies from NuGet), 0015 (Testcontainers), and brief 07 in the handoff folder, which implements this.
