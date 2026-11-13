# 0010. Exercise real storage and WHIP before packing and publishing

- Status: Accepted
- Date: 2026-11-12

## Context

Unit and protocol-peer tests cannot establish interoperability with the C++ WHIP
server or on-disk replay through the public pipeline. Legacy Travis/AppVeyor
workflows build .NET Framework artifacts and do not validate the modern solution.
Halcyon's Testcontainers decision is now root ADR 0015 (formerly referenced as
0028 in the modernization brief).

## Decision

Use a separate tests/Chattel.IntegrationTests project, entirely Category=Integration.
Test local-disk reopen, failed-upload replay with a mock upstream, and a real WHIP
server round trip, missing asset, and persistence through container restart.
Testcontainers builds the pinned upstream C++ source in a test-only Ubuntu 20.04
image. Distribution Boost/SQLite replace the retired Conan dependency recipe.
No sibling checkout or existing server is required. Docker/build/startup failures
are failures, not silent skips. This image is not supported for production use.

CI on every push and PR uses mise for Release build, unit tests, integration,
formatting and packing. Only libraries pack; README and symbol packages accompany
the two framework targets. A version tag in the owner's repository repeats checks,
packs that version, attaches artifacts to a draft GitHub release and publishes to
NuGet. Trusted publishing is the default; an explicit repository variable selects
API-key authentication when the account cannot use it. No release runs in forks.

Check whitespace with dotnet format --verify-no-changes for tests/ and samples/.
Do not normalize legacy Source/ files with mixed BOMs/endings in this phase.
Expanding formatting coverage needs a dedicated normalization change with
.gitattributes first; this limited check is not full-repository format compliance.

## Consequences

Integration requires Docker/Linux containers and network access. First-run C++
compilation adds minutes; Docker layers cache subsequent builds. Upstream source
is pinned, while Ubuntu archive package versions can receive updates. The legacy
WHIP client remains a separate modernization/release blocker even after the server
test passes: interoperability does not establish maintained dependencies or native
async I/O. NuGet account policy and environment setup remain owner operations.

The previous solution, nuspecs and Travis/AppVeyor files are removed to avoid
building or releasing from stale paths. CI workflow execution is checked locally
through its commands; GitHub permissions/OIDC require an actual authorized release.
