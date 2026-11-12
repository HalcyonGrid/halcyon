# 0003. Release as open source under the name Halcyon, and keep one codebase for many grids

- Status: Accepted
- Date: 2015-09-07 (repository created); 2018-08-18 (canonical repository moves); the compatibility policy is undated
- Recorded: 2026-11-11, retrospectively from git history

## Context

Until September 2015 the code was InWorldz's private SVN repository (ADR 0001). The code derives from OpenSimulator, which is BSD-licensed and requires its copyright notice and disclaimer to be kept. The InWorldz grid was the only consumer. The project wiki's `Grid-support` page says the matter of "differences of goals between InWorldz and Halcyon" arose in InWorldz/halcyon issue #57, when more grids began to use the code.

## Decision

### Release (2015)

- 707eac87 (2015-09-07, David Daeschler, "Initial commit") created the GitHub repository under the InWorldz organisation, with a three-clause BSD licence, "Copyright (c) 2015, InWorldz Inc." The licence file has not changed since.
- 65b5afe4 (2015-09-11) imported the SVN tree: 4,279 files, history dropped. The reason the history was dropped is not recorded.
- Source headers in the import had already been rewritten. Files derived from OpenSimulator carry "Copyright (c) InWorldz Halcyon Developers" above "Copyright (c) Contributors, http://opensimulator.org/", and the OpenSimulator BSD text stays; files written by InWorldz carry "Copyright (c) 2015, InWorldz Halcyon Developers". A follow-up, 21731d09, only repaired a file broken by this header processing. (The fork-point research summarised this as a header rewrite in 21731d09; the rewrite is already in the import.)
- The product was named "Halcyon". 37bcad13 (2015-10-16) centralised the product and version strings in `VersionInfo` and removed the remaining user-visible references to OpenSim and InWorldz. It notes that this changed `llGetEnv` results in a possibly breaking way, referring to issue #51.
- Releases are tagged from v0.9.18.5771 (2015-10-20) to v0.9.45 (2021-06-14), 31 tags.

### Canonical repository (2018)

The repository moved from `InWorldz/halcyon` to `HalcyonGrid/halcyon`. The move itself is not in git; the date is bracketed. Merge commits up to 2018-08-13 are pull requests numbered in the hundreds (#462, #465 to #467, from contributor forks). Then a48bcb8f (2018-08-18) rewrote the README's links from `InWorldz/halcyon` to `HalcyonGrid/halcyon` ("Now everything on this page is about this copy of Halcyon and the new AppVeyor build location") and dropped the InWorldz website link, and the first merges from `HalcyonGrid/...` branches are #26 and #27 on 2018-10-16 (numbering restarted). The README now says the project was "originally ... for the InWorldz grid - and now your grid too!".

### Multi-grid stance

The wiki `Grid-support` page sets the policy. It is not dated in git (the wiki is a separate repository, and its page was read as it stands in 2026):

- Backward compatibility: every change is reviewed for breakage of existing content; unavoidable breakage goes in release notes and counts as a reason for a major release; versioning of content is an available but so far unused mitigation; network protocols and storage definitions gain fields only in backwards-compatible ways, "migrating to ProtoBuf formats" (see record thoosa/0001).
- Grid-specific features: "an aversion to incorporating grid-specific code"; grids with special features should maintain a fork. A "legacy of InWorldz-specific code ... will stay in place to support backwards compatibility".

Commit a43dfb0f (2019-02-13) is an example of the policy in use: "Removed IW opt-in code, replace `load iwoar` with `load filtered`" made the OAR load and scan paths generic.

## Consequences

- The licence and the copyright lines must be preserved on any further release or file move, in particular the OpenSimulator contributors' notice.
- InWorldz-specific behaviours stay in the codebase where existing content depends on them (for example the `InWorldz/` directory and `iw*` LSL functions). New grid-specific features are not accepted by default.
- Changing a persisted or wire format needs a compatible reading path. This is the reason records inventory/0001 and thoosa/0001 keep old formats readable.
- Contributors should expect cross-repository changes (Phlox, WHIP, Chattel; see records 0002 and assets/0001) to be handled by the same maintainers.

## Evidence

- 707eac87, 65b5afe4, 21731d09, 37bcad13, a48bcb8f, 4b7e5ed4 and fdda74d0 (first `HalcyonGrid` merges), a43dfb0f; `LICENSE`; `README.md` at 65b5afe4 and 3125cc15; a source header from `OpenSim/Region/Framework/Scenes/Scene.cs` at 65b5afe4.
- Tags `v0.9.18.5771` and `v0.9.45` (`git tag -l`).
- `/home/kf6kjg/develop/dev_halcyon/halcyon.wiki/Grid-support.md`.
