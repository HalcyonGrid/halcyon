# Independent review (2026-11-12)

Reviewer: GPT-6 Astra. Scope: the working-tree migration on
`modernize/dotnet-latest`, including untracked source, tests, configuration and
documentation, against HEAD `be76f87`. No production source, existing tests,
fixtures, sibling repositories or prior phase edits were changed during review.
The pre-modernization stash is preserved. No commit, push or publication occurred.

Original disposition: changes requested before release. The passing existing tests
did not cover the three scenarios below. The findings preserve the review-time
observations; the follow-up below records implementation and design responses.

## Follow-up disposition

- Callback timing: the registration change is real, but the deadlock premise was
  not established in the named consumers. The [consumer audit](consumer-read-audit.md)
  found that Halcyon and WHIP-LRU depend on completion before return; Anaximander2
  explicitly waits for the callback; AssetTool uses the old synchronous API.
  The owner chose library design first and consumer fit second after reconsidering
  restoring legacy joining behavior. [ADR 0011](../adr/0011-first-successful-read-and-callback-contract.md)
  retains the synchronous wrapper as an explicit 3.0 timing change and replaces
  the conflicting repository instruction. A controlled joining regression checks
  completion before return and execution on the calling thread. No concrete
  consumer deadlock is claimed. Blocking-worker capacity remains a migration
  concern, especially for WHIP-LRU's four request workers.
- Replay: direct per-server `AssetExistsException` now confirms successful
  delivery, allowing the original pending record to clear. An aggregate containing
  a duplicate and unrelated failures still fails recovery and retains the record.
  The bundled WHIP adapter produces `AssetWriteException` for generic server
  errors, so the exception-specific P1 applies to connectors reporting confirmed
  duplicates, not to a demonstrated duplicate-replay failure in this adapter.
- Replica reads: return a successful asset without waiting for siblings. Observe
  late faults; only the winner can populate local storage. Failures allow serial
  fallback, and a configurable 30-second default deadline per group bounds stalls.
  No-success reads throw on errors/timeouts, or return null for pure misses.
  Shared operations leave the reader dictionary after success, failure or deadline,
  allowing retry. Deadlines do not abort underlying transport requests.

Validation of these changes is recorded below separately from the original run.

## Findings

### P1: Joining callback reads now block their caller

Location: `Source/Chattel/ChattelReader.cs:117-120`.

The old callback path enqueued a handler and returned when another call already
owned the fetch. The new wrapper unconditionally calls `GetAwaiter().GetResult()`.
A joining caller therefore blocks until the shared fetch finishes. Consumers
that release a lock or signal needed by the operation after registering their
handler can deadlock. This also retains a caller thread for every duplicate read.

A controlled backend probe starts a task read, registers a callback for the same
ID on another thread, and withholds the backend response. The registration does
not return until the response is released. The existing callback test checks
thread identity and reentrancy only after completion; it misses joining behavior.

ADR 0009 and the changelog explicitly describe the new behavior, but it conflicts
with the current AGENTS.md requirement to keep legacy callback timing compatible.
Restore the joining-call return behavior and add a controlled concurrency test;
reconcile the documentation with the required contract. This finding does not
claim that the old owner call or local-cache-hit callback was nonblocking.

### P1: A pending replay cannot recover from upstream AssetExistsException

Locations: `Source/Chattel/ChattelWriter.cs:157-182` and
`Source/Chattel/WriteCache.cs:106-116`.

Recovery now calls `ReplayAsset`, which calls `StoreUpstreamAsync`. That method
wraps backend errors in AggregateException. WriteCache's existing catch for
AssetExistsException consequently cannot handle an upstream duplicate response.
After a successful upload whose acknowledgement or pending-record clear was lost,
a backend reporting that the asset already exists causes writer construction to
fail on every restart, leaving the pending record in place.

Reproduced with real local storage and a pending cache: first fail an upload,
then have the backend return AssetExistsException on replay. Reconstruction throws
AggregateException containing AssetExistsException. Handle confirmed duplicate
assets as successful recovery at the per-server boundary, without treating
unrelated aggregate errors as successful uploads. Add a restart regression that
asserts construction succeeds and the original pending record clears. This
applies to connectors that signal duplicates this way; it is not a claim that
the bundled WHIP client emits this particular exception.

### P2: A healthy read is withheld until every parallel replica completes

Location: `Source/Chattel/ChattelReader.cs:154-162`.

Task.WhenAll prevents returning a valid asset while any sibling read remains
unfinished. With the documented lack of a WHIP per-request timeout, one lost
response retains the shared operation indefinitely even when another server has
already supplied the requested asset. Canceling individual waits does not clear
that shared operation; later readers with the same ID and cache policy join it.

Reproduced with one immediately successful backend and one controlled unfinished
task. The read remains incomplete until the second task is released. A faulted
sibling also makes WhenAll throw instead of returning the successful result.

ADR 0009 deliberately chose all-outcome waiting, so this is a design finding,
not an undocumented implementation deviation or a claim that every legacy PLINQ
failure case worked. Revisit that choice: return a successful result promptly,
observe remaining failures independently, and define bounded failure/fallback
behavior. Add healthy-plus-stalled and healthy-plus-failed replica tests.

## Validation and limits (original review)

- `mise install` succeeds; no system SDK is needed.
- Release build passes for both library targets (17 warnings on this run).
- Unit tests: 489 pass, zero failures/skips (308 storage/API, 181 AssetTools).
- All 38 frozen fixture file hashes match characterization-results.json.
  The current suite passes against those fixtures; this review did not recapture
  or regenerate them or repeat the legacy Mono baseline.
- The compiled QuickStart prints `Read 3 bytes` and `example`.
- `git diff --check` passes.
- Integration: 3 pass, zero failures/skips, including real WHIP round trip,
  missing read and restart persistence. This run took 5 minutes 34 seconds,
  including building the test server image.
- Formatting passes for its configured tests/ and samples/ scope, with a
  workspace-loading warning.
- Packaging passes. Both 3.0.0 packages contain README and net10.0/net11.0 DLLs;
  both symbol packages contain the corresponding PDBs. Nothing was published.

The temporary reproduction program is `/tmp/chattel-independent-review/Program.cs`;
its output is `/tmp/chattel-review-repro.log`. Standard command logs use
`/tmp/chattel-review-{build,test,integration,format,pack,sample}.log`.

The known Framework-only WHIP dependency and NU1701 remain release blockers as
documented in ADR 0008 and the release runbook. This review does not establish
NuGet account permissions or exercise delivery/OIDC. Tests currently execute on
net11.0 in Debug; compiling net10.0 and Release is not runtime test coverage for
those configurations. Add coverage for the shipped targets/configuration before
claiming both are equally validated. Formatting intentionally excludes Source/.


## Follow-up validation

- `mise run build:release` passes for both library targets and the solution.
- Unit tests pass in net11.0 Debug and Release, and in net10.0 Release: 321
  storage/API tests and 181 AssetTools tests per run, zero failures/skips.
  The 13 new cases are in `Source/ChattelTests/TestIndependentReview.cs`.
- The net10.0 Release run uses `--framework net10.0 -p:TargetFrameworks=net10.0`
  with isolated output under `artifacts/review/net10`; net11.0 uses the project
  defaults. This adds actual runtime coverage for both shipped targets, without
  claiming the consumer applications were migrated or tested against Chattel 3.
- All 38 frozen fixture hashes still match `characterization-results.json`.
  Existing BOMs and CRLF counts in the four touched runtime files are preserved.
- `mise run test:integration`: three pass, zero failures/skips, including real
  WHIP round trip, missing read, restart persistence and disk recovery. The run
  took 4 minutes 48 seconds including the test-server build/startup.
- `mise run format`, `mise run pack` and the compiled QuickStart pass. Formatting
  retains its existing workspace-loading warning and tests/samples scope.
- `git diff --check` passes. The pre-modernization stash remains in place; no
  commit, push, tag or publication occurred, and no sibling repository was edited.

Logs and the four pre-change runtime file snapshots are under `artifacts/review/`.
The known NU1701 and other existing build warnings remain. The changes do not
modernize the WHIP dependency or change the release gates.
