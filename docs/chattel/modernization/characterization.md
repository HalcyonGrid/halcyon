# Legacy format characterization

Recorded 2026-11-12. The characterization suite adds 49 tests and frozen hex
fixtures without changing runtime source, targets or package versions. All 49
pass on the original .NET Framework 4.6.1 implementation with protobuf-net
2.3.13 and InWorldz.Whip.Client 1.1.0.6, in the pinned Mono container.

## Reproduce

From a clean checkout, with Docker, Git, Python 3 and network access:

```sh
bash docs/modernization/check-legacy-formats.sh
bash docs/modernization/check-legacy-formats.sh --all
```

The first command checks the characterization category; the second additionally
runs both complete test assemblies. Each archives original runtime source commit
`40a9c999cc023d5e325ed09801d04dc69c18d0b1`, overlays only the new test source,
resources and project entries, restores pinned packages and builds all five
projects. Tests run as `nobody`. Normal verification never generates expectations.
The suite is also included in the existing ChattelTests project, so subsequent
normal builds exercise the *current* implementation against these same fixtures.
The archive script remains a legacy-reference check after modernization; it is
not a replacement for running the current project's tests.

Fresh verification: **49/49 characterization cases pass**; full suite:
**468 pass, 1 fail, 0 skipped (469 total)**. The sole failure remains the existing
`TestAssetStorageSimpleFolderTree_Purge_Unknown_AssetNotFoundException`.
No failure was suppressed and no production fix was included. Evidence directory
on this machine: `/tmp/chattel-characterization.irypgb` (temporary).
`characterization-results.json` preserves summary, package hashes and fixture
hashes. The prior baseline and its evidence remain unchanged.

## Fixture provenance

`capture-legacy-formats.cs` was compiled against the archived legacy assemblies
plus the new test assembly (only its deterministic Sample factory is used).
The 38 hex files under `Source/ChattelTests/Fixtures/LegacyFormats` were emitted
by that tool. Fixtures are embedded resources; they require no current directory
or installed server. Package archive SHA-256 values and per-file fixture hashes
are recorded in `characterization-results.json`.

For an explicit independent recapture, use:

```sh
bash docs/modernization/check-legacy-formats.sh --capture
```

This writes *candidate* files in the printed temporary evidence directory, never
updates repository fixtures, and does not claim tests passed. Compare candidates
with the checked-in files. Do not replace fixtures merely to make a migration pass.
WHIP request fixtures come from the old client's message encoder. Response
fixtures are **synthetic peer frames** emitted with the same legacy encoder's
37-byte envelope and response status values; they are not a real-server capture.
The capture tool accesses private request storage by reflection; production tests
instead verify bytes emitted through the public socket API.

## Covered contracts

- Protobuf: exact writes, reads of fixed old bytes, then reserialization; every
  field checked individually. Fixed asymmetric Guid; negative sbyte (-128/-1);
  high-bit and maximum uint flags; UTF-8 and embedded NUL; null vs empty strings
  and data; all-default and Id-only assets; UTC, unspecified and local DateTime
  kinds; fractional ticks, epoch, pre-epoch, minimum and maximum dates.
- Local storage: independently specified sixteen-component lowercase Guid path
  and `.pbasset` suffix, exact file contents, and reads from preinstalled old
  bytes. No serializer-generated test input at verification time.
- Write cache: magic header, free/pending 17-byte records, Guid byte order,
  file offsets, initialization, expansion, pending write, clear and reopen.
  Restart uses actual local disk storage plus a controlled upstream substitute,
  checking both record bytes and whether any upstream call occurred.
- WHIP asset bytes: both Chattel's encoder and the packaged client's encoder;
  frozen-frame reads, signed type, UTF-8 metadata byte limits, empty payload,
  fractional timestamps, negative epoch, signed 2038 boundary and wrap.
- WHIP envelopes: all eight request opcodes and nonempty PUT bytes sent over
  loopback; FOUND/NOT_FOUND/OK/ERROR and error text; chunked header/body input,
  disconnect during header/body, invalid status, negative and oversized length.
  Socket operations and sender completion are bounded.

## Observed behavior requiring separate fixes or decisions

- Protobuf defaults still include a MinValue DateTime representation. Explicit
  empty strings/data differ from null; old reads return DateTimeKind.Unspecified.
- WHIP does not carry StorageFlags. The Chattel decoder leaves zero-length data
  null and tolerates truncated payloads. Chattel's direct encoder rejects metadata
  over 255 UTF-8 bytes; the client Asset constructor truncates instead.
- WHIP uses signed 32-bit epoch seconds: fractional seconds truncate toward zero,
  and 2038-01-19 03:14:08 wraps to 1901-12-13 20:45:52. These observations are
  compatibility evidence, not recommendations to retain overflow indefinitely.
- Write-cache construction reserves its first slot in memory; the next write
  uses offset 25. Clearing leaves the Guid bytes in a free record. Expansion
  uses stale FileInfo.Length when immediately reading nodes, so the fixture
  scenario reopens the expanded file before writing.
- **Confirmed replay defect:** with a pending record and matching local asset,
  restart clears the pending record without upstream delivery because the writer
  reports local AssetExistsException. A named test freezes that current defect;
  replace it with a successful-delivery regression when implementing the separate
  fix, and retain these file-format fixtures. If the local asset is missing,
  restart retains the pending record and makes no upstream call.

Coverage does not prove power-loss durability, corruption recovery, all historical
asset compatibility, authentication/reconnect behavior, RemoteServer's full status
mapping, or interoperability with a real WHIP server. Chunked loopback writes do
not guarantee any particular TCP receive segmentation. Imaging is deferred to
its own migration tests; this page concerns persisted asset/cache and WHIP bytes.

No commit was made: the project rule requires a green full suite before each commit,
and the pre-existing purge failure remains. No push, tag or publication occurred.

## Independent review

An explicitly requested GPT-6 Astra subagent reviewed source, test oracles,
fixture layouts and capture/reproduction tooling. Its must-fix finding was that
request tests read only the expected length and could miss trailing bytes; the
final tests now half-close the sender and require EOF immediately after the
frame. Its additional UTC-kind assertion for WHIP decoding was also added.
All 38 hex fixtures were independently checked for valid encoding and envelope
lengths. The reviewer made no runtime changes.
