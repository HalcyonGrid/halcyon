# Chattel 3.0 baseline and migration design

Recorded 2026-11-12. Scope: baseline and design only. No runtime code, package
references, public APIs, or sibling repositories were changed. Implementation
decisions below are proposals for the next phases, not claims of completed work.

## Reproducible starting point

- Source: `40a9c999cc023d5e325ed09801d04dc69c18d0b1`, matching the local
  `origin/master` tracking reference. New branch: `modernize/dotnet-latest`.
- Preserved all three tracked edits in stash
  `846084fdda5af0b5b70f32e8c0b072c39a8c4da0`, named
  `pre-modernization local edits`. Do not drop it. The csproj changes add duplicate
  references into `bin`; they are not needed for the clean build. The SpeedTests
  change disables local-read and parallel runs and repeats the serial mock test;
  retain in the stash as an experiment, not a general benchmark improvement.
- Five legacy projects target .NET Framework 4.6.1. Both .NET SDK 10.0.403 and
  11.0.100 are installed through mise; `mise exec dotnet@11.0.100 -- dotnet
  --version` succeeds. No host Mono/MSBuild/NuGet was on PATH. Docker works.
- **All five projects build from a clean source archive**, with NuGet restore,
  using Mono 6.12.0.182 / MSBuild 16.10.1, Release/x64. One MSB3245 warning:
  the unused `nunit.framework` reference in the production Chattel project has
  no HintPath. Remove that reference during conversion.
- **420 tests: 419 pass, 1 fails, 0 skipped.** NUnit.ConsoleRunner 3.10.0 loads
  the original NUnit 3.10.1 fixtures. Both test assemblies were run. The same
  outcome holds as root and as `nobody`; the failure reproduces individually.
- Failing test:
  `ChattelTests.TestAssetStorageSimpleFolderTree.TestAssetStorageSimpleFolderTree_Purge_Unknown_AssetNotFoundException`.
  `AssetStorageSimpleFolderTree.Purge` catches missing-file exceptions, but
  `File.Delete` can silently succeed for an absent target. The test expects
  `AssetNotFoundException`. Resolve deliberately with a focused regression fix
  before requiring a green migration commit; do not disable the test.
- No live WHIP server or Cloud Files account was exercised. Passing unit tests
  do not establish transport interoperability, recovery durability, or performance.

Run `bash docs/modernization/reproduce-baseline.sh` from this repository. It
archives the exact commit into a fresh temporary directory, restores the original
package versions, builds, and runs tests as an unprivileged container user. The
Mono image is pinned by digest. It preserves logs and NUnit XML in the printed
directory and returns the failing test exit code (currently 1). Network access
is needed for image/package downloads. It does not use the working copy's DLLs.
Machine-readable evidence is in `baseline-results.json`. Original full logs and
XML are under `/tmp/chattel-baseline-20261112` on this machine (temporary).

The brief's claim that `bin/` and `packages/` are tracked is incorrect:
`git ls-files bin packages` returns nothing. They are already ignored; leave the
owner's existing local artifacts alone. The visible history contains 158 commits
across local refs, not eight; all commit subjects were inspected.

The format compatibility policy is recorded in accepted
[ADR 0007](../adr/0007-preserve-persisted-formats.md). It formalizes the fixture
gate described below; fixture files themselves remain future work.

## References and alignment with Halcyon

Read Halcyon's AGENTS.md, README, mise.toml, Directory.Build.props,
Directory.Packages.props, CI/CD workflows, and ADRs 0000, 0020, 0021, 0022,
0027 and 0028. Follow their layout and tooling, but do not copy broad warning
suppression or application-specific versioning into this library. Halcyon's
AssetStore currently assumes Chattel's callback completes synchronously; changing
callback timing without migrating that consumer is a real compatibility break.

Target design: SDK 11.0.100 via mise and matching global.json; libraries
`net10.0;net11.0`; tests and SpeedTests `net11.0`; slnx; central PackageReference
versions; output under artifacts; nullable warnings enabled without broad
warnings-as-errors initially. Use explicit version 3.0.0 initially, avoiding a
new versioning dependency. Retain assembly identities and InternalsVisibleTo
when moving AssemblyInfo metadata. Add ADR 0000 before implementation ADRs.

The current release and LTS are .NET 11 and .NET 10 respectively:
https://dotnet.microsoft.com/en-us/platform/support/policy

## Package decisions and maintenance evidence

`package-audit.json` records direct NuGet flat-container/registration metadata,
package repository metadata, and GitHub archive/push status checked on this date.
It covers every packages.config entry plus proposed replacements and test tools.
A recent push alone is not proof of quality; restore/build/tests remain selection
gates. Versions are an audit snapshot and must be rechecked when implemented.

| Area | Candidate / disposition | Gate |
| --- | --- | --- |
| protobuf-net 2.3.13 | 3.4.40, released 2026-10-21; upstream active | Legacy golden bytes and old/new read compatibility |
| NUnit 3.10.1 | 5.0.0, released 2026-09-27; active | Assert API migration and identical discovery; brief's NUnit 4 is stale |
| NSubstitute 3.1.0 | 6.2.0, released 2026-08-11; active | Preserve mock behavior; no Moq migration is needed |
| Castle.Core 4.2/4.3 | Latest 5.2.1, active repository | Prefer NSubstitute's transitive dependency unless directly needed |
| log4net 2.0.8 | 3.6.0, released 2026-11-12; active | Test logging and LibLog compatibility; no new production logging dependency |
| Test runner | Microsoft.NET.Test.Sdk 18.12.0; NUnit3TestAdapter 6.3.1 | Verify together with NUnit 5 |
| Integration | Testcontainers 4.16.0 | Separate project/category and Docker availability |
| openstack.net; both signed Flurl packages; Marvin.JsonPatch.Signed | Remove with Cloud Files | Remove all exclusive provider code, not StratusAsset |
| Newtonsoft.Json 9.0.1 | Remove if Cloud Files removal eliminates the graph; fallback current 13.0.4 | No direct remaining JSON usage found; do not add System.Text.Json without a use |
| System.Globalization/Linq/Reflection.TypeExtensions/Unsafe/Tasks.Extensions | Remove obsolete explicit compatibility references | Modern runtime and resolved graph must satisfy remaining uses |
| CSJ2K 2.0.0.1 | Do not upgrade to dormant CSJ2K 3.0.0 (last release/push 2018) | Replace with maintained CoreJ2K 2.4.1.108 + CoreJ2K.Skia |
| InWorldz.Whip.Client 1.1.0.6 | No maintained published upgrade found; upstream archived | Modernize the owner's separate client repo; retain current package only for baseline |

Marvin's latest non-prerelease entry returns NuGet's 1900 unlisted sentinel date;
this is not a real release date or an acceptable upgrade candidate. It is removed.

Imaging proposal: CoreJ2K/SkiaSharp, matching Halcyon's direction, with an explicit
SKBitmap-returning API and caller ownership/disposal documented. Preserve format
support and null/unsupported-type behavior intentionally; record replacement of
generic System.Drawing image returns as a breaking change. Test known JPEG 2000
and JPEG fixtures for dimensions, pixels, alpha and malformed data on Linux.
SkiaSharp and its Linux native assets now have 4.156.0 releases (2026-11-11), while
Halcyon pins 3.119.4 for CoreJ2K compatibility. **Do not blindly upgrade to 4.x**:
first test CoreJ2K.Skia's dependency/API/native ABI compatibility and a Halcyon
consumer. If incompatible, document the supported 3.x pairing and defer 4.x.
Archive status for mono/SkiaSharp is false. System.Drawing's Linux limitation:
https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/7.0/system-drawing

## Data contracts to freeze before conversion

1. StratusAsset lives under CloudFilesProvider but is used by local storage and
   WHIP. Preserve it when deleting Cloud Files. Its ProtoMember tags 1–9 are
   Id, Type, Local, Temporary, CreateTime, Name, Description, Data, StorageFlags.
   Freeze protobuf-net 2.3.13 bytes for fully populated and default/optional-field
   cases, negative sbyte, fixed Guid, UTC/date boundaries, null versus empty data
   and strings. Preserve Guid/DateTime encoding; do not opt into a new protobuf
   compatibility level casually. Test both old-byte reads and byte-for-byte writes.
2. Local layout is lowercase Guid `N`, split into sixteen two-character path
   components; final component has `.pbasset` suffix. Content is protobuf, not
   WHIP framing. Preserve lookup and files across the upgrade.
3. Write-cache header is ASCII `WHIPLRU1`, followed by 17-byte records:
   one state byte (0 free, 1 pending) and Guid.ToByteArray's 16 bytes.
   Test offsets, initialized/expanded files, pending records and reopen recovery.
   Freeze the layout; distinguish reproducing bytes from proving crash safety.
4. WHIP has a distinct asset serialization and request/response framing:
   request header is 37 bytes (opcode, 32 ASCII UUID bytes, network-order length);
   asset header includes type/local/temporary and a 32-bit epoch timestamp.
   Preserve metadata length/UTF-8 behavior, byte order, signed type conversion,
   status/error mapping, and split/truncated reads. StorageFlags is not carried
   by the current WHIP conversion; do not silently invent a new protocol field.

Fixtures must be generated by the legacy code and pinned old packages, checked
in separately, and verified before upgrading dependencies. The baseline script
provides that environment. Characterization fixtures were not added in this phase.

## WHIP and async design

Client source found at
`/home/kf6kjg/develop/dev_halcyon/inworldz/whip-dotnet-client`, commit
`5fb1e6bb9bdae3f1a9a0b32cbca98f119594317d` (2017-11-15), clean working tree.
Origin is the owner's `kf6kjg/whip-dotnet-client`. The production client is only
12 C# files / 1,477 lines, no external package references in its project; legacy
stress/clone utilities are separate. Modernizing the library is tractable in its
own branch/repository. No edits there in this phase.

RemoteServer has callback GetAssetAsync, but sends synchronously under a lock;
GetAsset, PutAsset and status calls use ManualResetEvent.WaitOne; a dedicated
receive thread correlates queued replies. Start/reconnect/authentication and
shutdown also need cancellation/timeout review. A TaskCompletionSource adapter
can avoid blocking while awaiting a read response, but does not make sends,
startup or writes asynchronous. Do not label Task.Run wrappers as native async.

Proposed task API: `Task<StratusAsset?> GetAssetAsync(Guid, CancellationToken)`
and `Task PutAssetAsync(StratusAsset, CancellationToken)`, preserving cache-rule
support in an overload. Use async upstream operations and shared in-flight tasks
for read deduplication; cancel a caller's wait without aborting other callers'
shared request. Use asynchronous keyed write coordination rather than holding
ReaderWriterLockSlim across await. Retain serial fallback groups and parallel
servers' existing success semantics. Keep pending cache entries until upload
success is confirmed; cancellation after persistence must leave recoverable work.

Specify callback execution timing and exception behavior explicitly. Safest
transition: retain existing callback timing in a compatibility path while adding
the task API; migrate Halcyon to await it separately. A callback-to-task adapter
alone is insufficient because Chattel's current callback method itself performs
synchronous local and upstream I/O. Test reentrancy, duplicate IDs, missing IDs,
errors, cancellation, disposal, partial upstream success and recovery.

Source confirms the three brief defects: missing return after Guid.Empty callback;
writer passes the nullable constructor parameter instead of `_localStorage` to
WriteCache; optional `_writeCache` dereferenced whenever HasUpstream is true.
Additional high-priority hypothesis: recovery calls PutAssetSync on an asset
already present locally, catches AssetExistsException and then clears its pending
record. A regression must prove actual upstream delivery before treating replay
as safe. Do not fix these during characterization without separate tests/commits.

Real server source is the separate C++ `whip-server` repository. Its build uses
Conan-1-style generated conanbuildinfo.cmake and old named-channel Boost 1.66 /
SQLite 3.21 recipes. A working Docker build has not been established. This is an
integration prerequisite, not part of the small .NET client conversion. Start with
protocol fixture tests and a controlled loopback peer, then require real-server
round trips before claiming interoperability.

## Old branches, issue, and next steps

Local remote-tracking branches were reviewed without merging or deleting:
ExtensibleNiniConfig contains one explicitly noncompiling commit (bc40b2c) that
replaces IAssetServer and restores Nini coupling; leave it unported.
code_coverage contains one commit (c45638c) adding XR.Baboon configuration/scripts;
leave it unported and use maintained coverage tooling later if needed.

Live GitHub issue #5 requests per-server asset-upload filtering:
https://github.com/kf6kjg/chattel/issues/5 . Cloud Files removal makes its original
example obsolete, but the general WHIP policy request remains valid. Defer to a
separate feature with rejection/fallback semantics; do not silently close it or
introduce filtering during dependency conversion. No external comments were sent.

Execution order:

1. Resolve the existing purge test/contract discrepancy with a focused fix; keep
   the baseline evidence unchanged. Then add legacy format fixtures.
2. Convert project/tooling layout without changing persisted formats; remove
   Cloud Files in an explicit breaking-change commit and update dependencies one
   logical group at a time. Preserve StratusAsset namespace unless separately
   justified. Run unit tests for both library targets, even though the main test
   project targets the latest runtime (add a net10 consumer/compatibility harness).
3. Modernize the WHIP client separately, with transport tests and a local package
   feed for Chattel validation; no publication is needed to test the integration.
4. Fix the known defects and replay issue with regressions, implement async API,
   resolve imaging compatibility, then integration/CI/documentation/release files.
5. Review data compatibility and concurrency independently before release.

3.0.0 remains proposed; nothing was pushed, tagged, packed or published. Halcyon
will need a Chattel central-version update, an awaited task API integration in
AssetStore, and removal of obsolete compatibility suppressions when no remaining
dependencies require them. Do not edit Halcyon as part of this phase.

No commit is made while the baseline is red: the handoff explicitly requires
build and tests green before every commit. This document and evidence remain
reviewable working-tree additions. Baseline/design is complete; a green baseline,
format characterization and actual modernization are subsequent work.

## Characterization follow-up (2026-11-12)

The separate characterization phase is now complete; see
[the characterization report](characterization.md) for 38 frozen legacy fixtures,
49 passing format tests, reproducible capture/verification, and Astra review.
The full suite still has the original purge failure (468 pass / 1 fail). The
replay-without-delivery hypothesis above is now confirmed by a real-disk test.
No runtime fix or dependency update has been made.
