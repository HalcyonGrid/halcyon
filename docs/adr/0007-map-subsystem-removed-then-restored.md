# 0007. Map subsystem removed ("killmap"), then partly restored

- Status: Reversed (2021-06-09), in part. The tile-image generation stayed removed.
- Date: 2018-08-18 (removal); 2021-06-09 (reversal)
- Recorded: 2026-11-11, retrospectively from git history

## Context

A region in OpenSimulator-derived code does two map jobs. It renders its own map tile image (terrain shading or textured rendering, `MapImageModule` and two tile renderers) and uploads it, with a record of the last upload kept in the region's configuration (`lastmap_uuid` and `lastmap_refresh` entries in `RegionInfo`). It also answers viewers' map requests (`WorldMapModule`: neighbouring map blocks, avatar "green dot" map items, and `MapSearchModule` for region name search).

## Decision

### Removal (2018)

On 2018-08-18 Ricky Curtice (kf6kjg) wrote three commits on a branch named `killmap`:

- e9e71164, "cleanup!: Byebye now useless map subsystem!": deletes `MapImageModule`, `MapSearchModule`, `WorldMapModule`, both tile renderers and `IMapTileTerrainRenderer` (11 files, 2,925 lines), and the calls from `Scene.cs`. Message: "Service is now handled by external tooling, such as the Anaximander project." It is marked `BREAKING CHANGE`.
- c2259601: drops the `lastmap` entries from `RegionInfo`: "region-based map generation is now a footnote in history", with the hope of removing the need to rewrite the region config as XML.
- 7869757c: "Dead code removal. Nothing left using these now that the map generation is gone."

The intent was that map tiles are made outside the simulator, by separate tooling.

### Reversal (2021)

On 2021-06-09 c48f459b reverted part of it, with the message: "Overly zealous map system removal. Turns out that the region is responsible for providing the region map meta information: region names, avatar counts, etc. This really should be split into a microservice." It restored `WorldMapModule`, `MapSearchModule` and `IWorldMapModule` (947 lines added; the file returned is 782 lines against 1,290 before). It did not restore `MapImageModule`, the tile renderers or the `lastmap` config entries.

### What reached the main branch

The 2018 commits were not merged then. The branch was updated onto the main line on 2021-06-08 (its base, 0b29d82a, is dated that day) and, with the revert on its tip, was merged as pull request #19 on 2023-03-05 (3125cc15, "Removal of map tile generating code and settings"). That is also the last commit before the 2026 modernization. So on the main branch the net result is: tile image generation and the `lastmap` settings are gone; the metadata modules, in their reduced form, remain. The research notes that said "removed in 2018, reverted in 2021" described the branch, not the main line. Between those dates main had the full map subsystem.

The reason the pull request waited from 2018 until 2023 is not recorded.

## Consequences

- A Halcyon region no longer generates or uploads its own map tile. Map tile images must come from external tooling. The commit names Anaximander, a separate project; it is not part of this repository and its capabilities are not described here.
- A region is still the source of map metadata: region names, avatar counts and search. Moving that into a service is suggested in the revert's message, not done.
- Region configuration files no longer need the `lastmap` keys; old files that still contain them are harmless as far as the git history shows (nothing reads them).
- The `IWorldMapModule` interface is smaller than it was before 2018 (it lost 7 lines in the merge). Code written against the older interface may need changes.
- Lesson recorded by the revert itself: before removing a subsystem, check what the protocol requires the region to answer, not only what it generates.

## Evidence

- e9e71164, c2259601, 7869757c (2018-08-18); c48f459b (2021-06-09); 0b29d82a (2021-06-08); merge 3125cc15 (2023-03-05, second parent c48f459b).
- `git diff 59c447b0 3125cc15 --stat` shows the net change of the merge (11 files, 2,027 deletions): the tile files are deleted and `WorldMapModule.cs` is smaller by 508 lines.
- `OpenSim/Region/CoreModules/World/WorldMap/` at 3125cc15.
