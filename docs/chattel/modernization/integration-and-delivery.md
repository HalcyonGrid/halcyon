# Integration and delivery (2026-11-12)

The work is complete locally on modernize/dotnet-latest and uncommitted. No commits, pushes, tags, workflow dispatches
or NuGet publication were performed. The pre-modernization stash remains untouched.

## Delivered

- A separate net11.0 integration project, Category=Integration, covering local
  storage reopen and callback reads; failed upload, persistent pending record,
  restart replay and local read without upstream access; and a real WHIP server
  write/read, missing read and persistence through container restart.
- A Testcontainers Dockerfile fetches HalcyonGrid/whip-server source at
  2b80d01b0029d93a4bfcc2fc2c0900002bedbfb3. Ubuntu 20.04 Boost/SQLite replace
  the old Conan build recipe; server/protocol source is unchanged. This is a
  test-only image. Build/startup failures fail the test rather than skip it.
  The first uncached test run took about five minutes; the final cached run took
  31 seconds. Docker removes its test containers and images on teardown.
- mise-driven CI builds Release, runs unit/integration tests and formatting, and
  packs/upload artifacts on every push and PR. CD repeats validation for version
  tags in kf6kjg/chattel, packs that version, creates/updates a draft GitHub release
  and publishes via NuGet OIDC, with explicit API-key fallback configuration.
- Dependabot checks NuGet and GitHub Actions weekly. Removed obsolete Travis,
  AppVeyor, .sln and nuspec files; slnx/SDK packaging is the active path.
- Both packages include README, descriptions, repository/license metadata and
  separate symbols. Outputs are under artifacts/packages.
- README describes architecture, async/callback usage, image ownership and tooling.
  Its complete example is compiled in samples/QuickStart and was run successfully.
  AGENTS.md, CLAUDE.md, ADR 0010 and docs/releasing.md cover maintenance and release.

## Verification

- mise run build:release: passes; both library target frameworks compile.
- mise run test: 489 pass (308 Chattel, 181 AssetTools), no failures/skips.
- mise run test:integration: 3 pass, no failures/skips, including the real server.
- mise run format: passes for tests/ and samples/. Legacy Source/ whitespace/BOM
  normalization remains deferred; this is explicitly not full-repository compliance.
- mise run pack: creates Chattel and Chattel-AssetTools 3.0.0 nupkg/snupkg pairs.
  Archive inspection confirms README, both net10.0/net11.0 DLLs and matching PDBs.
- mise exec -- dotnet run --project samples/QuickStart: prints Read 3 bytes/example.
- Workflow YAML parses; actionlint 1.7.7 reports no workflow findings.
- git diff --check: passes. Existing NU1701, nullable and analyzer warnings remain.

## Release and consumer follow-up

The legacy InWorldz.Whip.Client 1.1.0.6 still requires separate modernization and
replacement before 3.0.0 release, as recorded in [project and package migration](project-package-migration.md)
and [behavior and API](behavior-and-api.md). Live interoperability
passes, but does not make this dependency maintained or fully asynchronous.
NuGet/GitHub environment and trusted-publisher settings must be configured by the
owner; account permissions and OIDC exchange have not been exercised. Exact
validation, tagging, packing and manual-publication commands are in docs/releasing.md.
Independent compatibility/concurrency review is recorded in
[independent review](independent-review.md). This work did not
review old remote branches or GitHub issues, or edit Halcyon or the WHIP repository.
Halcyon migration steps are in the release runbook.
