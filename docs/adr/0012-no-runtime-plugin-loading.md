# 0012. No run-time plugin loading; eight assemblies; an abstraction needs two implementations

- Status: Accepted; its example of a physics seam (PhysX, basic) is amended by physics/0003; its example of a communications seam (standalone, grid) is amended by 0040; its point that namespaces did not change is amended by 0039
- Date: 2026-11-11

## Context

Halcyon inherited from OpenSimulator a design in which nearly everything was a plugin. Two mechanisms did the loading: Mono.Addins (XML manifests embedded in assemblies, nine extension points) and `Assembly.LoadFrom` driven by configuration strings or by scanning directories (every DLL in the working directory was scanned for region modules). The solution had about sixty projects so that pieces could be found and loaded separately, and data providers lived in their own assemblies because their users were not allowed to reference them.

An audit found one implementation behind almost every seam: one client stack, one configuration format, one inventory store, one user store, one script engine. Several extension points resolved to nothing or to classes that no longer existed.

## Decision

The rule, from the project owner: keep clean, separable boundaries, but add an abstraction layer only where at least two real implementations compete.

- Nothing is discovered or loaded by name at run time. Mono.Addins is gone.
- The solution is eight projects: Halcyon.Framework, Halcyon.Region, Halcyon.Scripting, InWorldz.Phlox, the simulator, and the three grid servers. Namespaces did not change.
- The simulator executable is the composition root. `RegionModuleCatalog` lists every region module that runs; startup steps are an ordered list.
- Single implementations are constructed directly. Seams with two real implementations keep their interface and are selected by a setting: region storage (MySQL, null), physics (PhysX, basic), communications (standalone, grid).

## Consequences

- To learn what runs, read the catalog and follow constructors from `Main`.
- Adding a region module means adding a line to the catalog. Third-party modules dropped into the directory no longer load; that capability is deliberately given up.
- Configuration keys that named DLLs (`clientstack_plugin`, `inventory_plugin`, `userDatabase_plugin`, `database_provider`, and others) are ignored. `storage_plugin` still accepts the old DLL names as synonyms for `mysql` and `null`. The `modules load` console command is gone.
- The grid servers no longer pull in the region stack; they reference Halcyon.Framework only.
- Fifty-five modules still implement the legacy `IRegionModule` interface. Converting them is separate work.
- The directory tree still reflects the old project names. Moving it is cosmetic and has not been done.

## Evidence

- Commits 56864dfa, d10bedc7, f21253c5. `InWorldz/Halcyon/Startup/RegionModuleCatalog.cs`, `InWorldz/Halcyon/OpenSimBase.cs`.

## Note, 2026-11-17

ADR 0039 reverses the point "Namespaces did not change": namespaces, types, settings and directories are renamed to Halcyon's own, by `eng/rename-legacy-names`
(handoff brief 46, stages C and D). Everything else in this record stands.
