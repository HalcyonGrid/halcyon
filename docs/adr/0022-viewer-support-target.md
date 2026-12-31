# 0022. Viewer support: Firestorm's OpenSim build is the target; modern paths in, legacy paths out

- Status: Accepted (targets and policy decided; implementation is handoff briefs 14 to 20; voice decided by 0023: own WebRTC later)
- Date: 2026-11-12

## Context

Halcyon speaks the Second Life viewer protocol, frozen roughly where InWorldz left it. Viewers have moved on: environment settings moved from Windlight to EEP (2020), materials gained PBR (glTF, 2023 to 2024), avatars gained Bakes on Mesh (2019) and animated mesh (2018), inventory moved to the AISv3 REST API, assets moved to one HTTP capability (`ViewerAsset`), and Second Life's voice moved from Vivox to WebRTC (grid-wide on 2026-05-05). Linden Lab's own viewer has dropped the older paths entirely; Firestorm keeps several of them, but only in its OpenSim build and only, by its developers' own statements, for as long as they can.

The owner asked for this major release to review what modern viewers can do and need, plan to provide it, and remove what new viewers no longer need. `docs/viewer-support.md` holds the detailed comparison, made on 2026-11-12 from the viewers' source (the capability lists in `llviewerregion.cpp` and the `#ifdef OPENSIM` branches of the appearance, asset, inventory, environment and voice code).

Key facts from it:

- Firestorm's OpenSim build requests 118 capabilities, Halcyon registers 41. Halcyon also registers nine old capability names that neither viewer requests any more.
- Firestorm's OpenSim build still bakes avatars on the client, and still falls back to UDP for textures, other assets and inventory, and to legacy Windlight, when the modern capability is missing. It prefers the modern one whenever the region offers it.
- Linden Lab's viewer cannot render avatars on a grid without server-side baking and has no way to pick a third-party grid, so it cannot be a target, but its source is the best protocol reference.
- LibreMetaverse 3.3, Halcyon's protocol library, already has the newer messages and bake slots, so the work is in Halcyon.
- Cool VL Viewer and Kokua are maintained and support OpenSim-style grids; Alchemy and Singularity are not maintained.

## Decision

1. **Targets.** Firestorm's OpenSim build is the primary target: every viewer-facing change is tested against it. Cool VL Viewer is supported and checked before each release. Kokua is best effort. Other viewers are not targeted. Linden Lab's viewer is a protocol reference, not a target.
2. **Provide the modern paths**, in this order, one brief each: a headless viewer test harness plus capability clean-up, `ViewerAsset` and task-inventory capabilities (14); Bakes on Mesh and animated mesh (15); EEP environments (16); PBR materials (17); AISv3 inventory and thumbnails (18); then the remaining capabilities a target viewer uses (display names, profiles, friendship and group invitations, offline messages, estate access, region object lists, the script editor's syntax file) (20).
3. **Retire a legacy path once its modern replacement is in and every target viewer prefers the replacement**, verified in that viewer's source: the nine unused capability names (in 14), UDP texture and asset downloads, UDP inventory fetching and the legacy Windlight capability (19). Each retirement has a canary test that would show it, an entry in the upgrade notes, and a sentence in `docs/viewer-support.md`. Viewers outside the targets that still need a retired path stop working for that feature; that is accepted.
4. **Not planned in this release, on purpose:** server-side avatar baking (the target viewers bake on the client; a bake service is a rendering farm, not a protocol change); Second Life-only services (experiences, pathfinding and navmeshes, Lua scripting, puppetry, game controllers, the marketplace, `ViewerBenefits`); variable-size regions (physics, terrain, the map and crossings all assume 256 metres, so this is its own project).
5. **Voice is the owner's decision.** Vivox is ending for grids like this one; Firestorm's OpenSim build supports WebRTC voice when a region announces it, and a self-hosted, Janus-based WebRTC voice service is being built for OpenSimulator. The options are recorded in `docs/viewer-support.md` and in the handoff README; no brief is written until the owner chooses. *(Decided: [0023](0023-own-webrtc-voice-later.md), see the note at the end.)*
6. **Stored data changes are additive.** New per-object data (PBR material references and overrides, animation state), per-avatar data (the extra bake slots) and per-region or per-parcel data (EEP settings) add fields or tables; existing serialized formats (the Thoosa protobuf, object XML, inventory) keep reading and writing what they do today (ADR thoosa/0001 and the byte-compatibility tests). Existing Windlight settings are converted to EEP, not discarded.
7. **Verification.** A headless client built on LibreMetaverse logs in to a simulator in the integration tests and exercises each new capability (brief 14 builds it, every later brief extends it). Because no headless client renders, a human pass with Firestorm's OpenSim build and Cool VL Viewer follows a checklist before each release; each brief adds its items.

## Consequences

- The work is large and spread over seven briefs; each is useful on its own, and each leaves the grid working with the target viewers.
- Grids gain features their users have seen in Second Life for years (EEP skies, PBR, Bakes on Mesh, animesh) and lose fallbacks only obsolete viewers used.
- Halcyon's protocol surface follows the viewers', so `docs/viewer-support.md` has to be kept current; a stale row is a bug.
- Voice remains on Vivox, and therefore at risk, until the owner decides. *(Decided by 0023: see the note at the end.)*

## Evidence

- `docs/viewer-support.md` (method, sources, the full comparison), 2026-11-12.
- Viewer source read on 2026-11-12: `secondlife/viewer` `develop` and `FirestormViewer/phoenix-firestorm` `master`; in Firestorm, the `[Legacy Bake]`, `[UDP Assets]`, "Only OpenSim still might support old UDP fetch", "OpenSim legacy Windlight setting support" and "Keep Vivox only for OpenSim viewers" branches.
- Halcyon: `OpenSim/Framework/Communications/Capabilities/Caps.cs` and the modules that register capabilities; `OpenSim/Region/CoreModules/Capabilities/SimulatorFeaturesModule.cs`; `OpenSim/Framework/AvatarAppearance.cs` (`BAKE_INDICES`); `OpenSim/Region/CoreModules/World/Environment/EnvironmentModule.cs`.
- Related: thoosa/0001 (stored formats), 0011 (LibreMetaverse 3), 0015 (Testcontainers), 0018 (breaking changes allowed), briefs 14 to 20.

## Amendment (2026-11-15, the owner)

Point 6 says existing stored formats keep reading and writing what they do today. For one item the owner overruled it: scripts and notecards are now
stored with LF line endings only (HalcyonGrid/halcyon#3 and #5). `AssetStore.AddAsset` rewrites `\r\n` as `\n` in an asset of either type and a
notecard's `Text length` to match; the formats are otherwise the same, assets already stored are not converted, and everything that read the old
ones still does. Listed in `docs/compatibility.md`. Point 6 stands for everything else.

## Note (2026-11-21): Kokua's source does not match two of this record's statements

Kokua's `Kokua-NORLV` source (`876392bb98`, 2026-11-20) was read; the findings with files and lines are in [viewer-support.md](../viewer-support.md#kokua-as-read). Nothing decided here is changed; two statements that were not read are:

- **"Kokua [is] maintained and support[s] OpenSim-style grids" (Context) and "the target viewers bake on the client" (point 4).** Kokua is Linden Lab's viewer plus patches, merged from its release tip. Nothing in it sends `AgentSetAppearance`, its only bake request is the `UpdateAvatarAppearance` capability, sent only when the region's handshake says central baking is available, and Halcyon's does not. Its only OpenSim code is three imported files under `#ifdef OPENSIM`, with `isInOpenSim` defined nowhere in the tree. That is the reason this record gives for Linden Lab's viewer not being a target (it cannot bake without a service), and it applies to Kokua too.
- **Open for the owner.** Either Kokua is dropped as a "best-effort" target (it then joins Alchemy and the others as not targeted), or it stays as a viewer that can log in and use inventory, objects and PBR but shows no baked avatar, or the server-side baking of point 4 is reconsidered. This note does not choose; until the owner does, `viewer-support.md` and the validation preface say what the source shows.

## Note (2026-12-18): the checklist is the maintainer's own

Point 7's human pass still precedes each release, but from 2026-12-18 its checklist is the maintainer's own working material, kept outside the repository (the file named in point 7 was removed from it, and the one place the point named it was edited to say only "a checklist"). The repository's proof is the headless viewer tests: every new viewer-facing capability or message gets a test there, and what the harness cannot do (what a viewer draws) is a hand check that no repository file lists. The text of point 7 is otherwise as decided.

## Note (2026-11-18): voice was decided by ADR 0023

Point 5 and the last Consequence above were written when voice was open. [ADR 0023](0023-own-webrtc-voice-later.md) decided it on the same day as this record: Halcyon will build its own WebRTC voice, but not in this release. Until then voice stays on Vivox, which is ending for grids like this one; no brief is written for it, because no work is scheduled. The text above is left as it was.
