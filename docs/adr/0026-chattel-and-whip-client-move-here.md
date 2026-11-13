# 0026. Chattel and the WHIP client move into this repository; they stay published packages

- Status: Implemented (merge commits d391040a for the WHIP client and 765e7086 for Chattel, 2026-11-12)
- Date: 2026-11-12

## Context

Halcyon reads and writes every asset through Chattel (ADR assets/0002), and Chattel reaches WHIP asset servers through the WHIP .NET client. All three are maintained by the same owner, in three repositories. That had become the main cost of changing any of them:

- Halcyon consumed **Chattel 2.1.1.104**, a 2018 package built for .NET Framework 4.6.1, which brought openstack.net and a vulnerable Newtonsoft.Json with it; the warnings for those were suppressed here (NU1701, NU1608).
- Chattel's 3.0 modernization (handoff brief 06) had been done on branch `modernize/dotnet-latest` of `kf6kjg/chattel` (commit fa1b7d5, not pushed) and could not be released, because it still depended on **InWorldz.Whip.Client 1.1.0.6**, the last published WHIP client, also .NET Framework (2017).
- The WHIP client's source (`HalcyonGrid/whip-dotnet-client`, `master` at 7286647 with one unpushed commit, the ADR backfill) had renamed itself to `Halcyon.Whip.Client` in 2018 (ADR whip-client/0007) but was never released under that name, and was never converted to a current .NET project.
- So a change that crosses the boundary, such as an asset API Halcyon needs, meant three repositories, two unpublished packages and a release order, with no build that tried all three together.

Phlox was brought into this repository with its history for the same reason (ADR 0024, 0025). The owner asked for the same here, for easier cross-package maintenance.

## Decision

1. **Both repositories come into this one with their history**, paths rewritten with `git filter-repo` so that `git log --follow` works, merged with `--allow-unrelated-histories`: the WHIP client from `master` (22 commits), Chattel from `modernize/dotnet-latest` (160 commits). Tags are not imported (they would collide with this repository's). Layout:
   - `InWorldz/Halcyon.Whip.Client/`; `InWorldz/Chattel/` and `InWorldz/Chattel-AssetTools/`;
   - `tests/ChattelTests/`, `tests/Chattel-AssetToolsTests/`, `tests/Chattel.IntegrationTests/` (Testcontainers, including a real WHIP server built from source);
   - `tools/Chattel.SpeedTests/`, `samples/Chattel.QuickStart/` (the compiled README example);
   - their decision records stay their own series: `docs/chattel/adr` (`ADR chattel/NNNN`) and `docs/whip-client/adr` (`ADR whip-client/NNNN`), with Chattel's other documents in `docs/chattel/`.
2. **Halcyon and Chattel use project references**, so one build compiles and one test run checks all three: Halcyon.Framework references `InWorldz/Chattel`, Chattel references `InWorldz/Halcyon.Whip.Client`. Halcyon therefore moves to Chattel 3.0 now; its `AssetStore` compiled against it unchanged, because Chattel 3 kept the callback API.
3. **They stay separate assemblies and separate NuGet packages**, each with its own version and licence: Chattel and Chattel-AssetTools 3.0.0 (MIT), Halcyon.Whip.Client 2.0.0 (Apache-2.0; the major version marks the 2018 identity change from InWorldz.Whip.Client). Other programs can use them without Halcyon, and none of them depends on Halcyon, which is the boundary rule of ADR 0012 applied. `eng/Package.props` holds what the packages share; `mise run pack` builds all three. They are published from this repository by a tag per package (`whip-client/v2.0.0`, `chattel/v3.0.0`), the WHIP client first because Chattel depends on it.
4. **What is not carried over:** the WHIP client's .NET Framework utilities (`whipclone`, `whipstress`) and `analyzer.py`, which nothing uses and which do not build on current .NET; the two projects' solutions, build props, mise files and workflows, replaced by this repository's. All of them remain in the import commits. Chattel's tab indentation is kept by a nested `.editorconfig` per project, and its projects keep nullable annotations on.
5. **The original repositories are left as they were**, except for one new branch in each (`moved-to-halcyon`, off its primary branch) whose commit says where the code went and what was not imported. Archiving them on GitHub is the owner's step. The same is done for the Phlox repository.

## Consequences

- One build, one test run and one CI cover Halcyon, Chattel and the WHIP client: on 2026-11-12, 1179 unit tests (Chattel's 502 among them) and 12 integration tests (Chattel's real-WHIP round trip among them) passed.
- A change across the boundary is one commit. Chattel's API is now changed together with its only known consumer.
- Halcyon stops depending on a .NET Framework package, and the NU1701 and NU1608 suppressions that existed for Chattel 2 can go (NU1608 is gone; NU1701 stays while other packages still need it).
- Releasing a package is a tag in this repository, not in the package's old one; `docs/chattel/releasing.md` describes it. The NuGet account settings (trusted publishing) have to point at this repository.
- Chattel's own records keep their numbers and their old paths in evidence (`Source/Chattel/...`); those paths are history, the files are now under `InWorldz/`.

## Evidence

- The two merge commits and their messages (path mappings, source commits); the build commits that follow them.
- Handoff STATUS entries for brief 06 (Chattel phases 1 to 5) and for this move, 2026-11-12.
- `git diff -M v1.1.0 master` in the WHIP client repository: apart from the rename and formatting, the only behaviour change since the published 1.1.0 is a 10-second socket send and receive timeout.
- Related: 0012, 0024, 0025, assets/0002, chattel/0007 to chattel/0011, whip-client/0007.
