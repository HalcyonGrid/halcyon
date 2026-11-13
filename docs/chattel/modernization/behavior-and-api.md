# Behavior and API (2026-11-12)

Phase 4 adds the task-based reader and writer APIs and the optional
IAsyncAssetServer transport capability. See ADR 0009 and its follow-up ADR 0011
for cancellation, concurrency, callback timing, transport limitations, first-success
replica reads and bounded fallback.

Four new regressions failed against the migrated baseline before runtime edits:
empty-ID callback called twice; no-cache writes included a NullReferenceException
in upstream errors; default-local-storage restart failed to replay pending assets;
explicit-local-storage restart silently cleared pending assets after upload failure.
They now require exactly one empty-ID callback without storage access, only real
upstream errors, actual replay delivery, and retained pending bytes on failure.
The previous replay-bug characterization now asserts actual delivery; frozen wire
and storage fixtures have not changed.

Additional behavior correction: a writer with neither local storage nor upstream
servers faults rather than reporting a successful write that was stored nowhere.
Concurrent duplicate writes now share failures as well as successful completion.
Callback handlers run on their caller and their exceptions propagate consistently.
This intentionally includes joining callers after the consumer audit documented
in ADR 0011; the callback overload finishes before returning. Use the task API for
nonblocking reads. The upstream group deadline defaults to 30 seconds; configure
`ReadGroupTimeout` before constructing the reader. Errors/timeouts throw if no
group succeeds; only-missing responses return null.

Examples (inside an async method, with configured reader/writer and an asset):

```csharp
await writer.PutAssetAsync(asset, cancellationToken);
var result = await reader.GetAssetAsync(asset.Id, cancellationToken);
var remote = await reader.GetAssetAsync(asset.Id,
    ChattelReader.CacheRule.SkipRead, cancellationToken);
reader.GetAssetAsync(asset.Id, result => { /* legacy callback; blocks caller */ });
```

A canceled write wait does not undo the accepted write. Keep the writer, backend,
and asset alive/stable until accepted operations complete. Failed uploads retain
pending recovery records. A cancellation token does not interrupt the legacy WHIP
transport. The client repository and Halcyon have not been edited in this phase.

The existing modernization work was uncommitted on modernize/dotnet-latest when
this phase started. It is preserved; phase-4 changes are left reviewable alongside
it rather than committing someone else's migration or making a commit dependent
on uncommitted project files. No push, tag or publication was performed.

## Validation

- Before runtime edits: migrated baseline 469 pass; all four new behavior regressions fail.
- `mise run build:release`: succeeds for both library targets and the solution.
- `mise run test`: 489 pass (308 Chattel, 181 AssetTools), no failures/skips.
- `mise exec -- dotnet test Source/ChattelTests --framework net10.0 -p:TargetFrameworks=net10.0 --artifacts-path /tmp/chattel-phase4-net10-artifacts`: 308 pass against net10.0, with isolated artifacts.
- The 20 added tests include four real loopback protocol-peer tests for the WHIP callback transport. No running external WHIP server is needed for these tests.
- `git diff --check`: passes. Existing nullable, legacy WHIP NU1701 and other repository warnings remain. Full-repository format checking retains the pre-existing whitespace limitation documented by phase 3; this phase preserves existing file BOMs and surrounding line endings.

Halcyon can migrate reads to `await reader.GetAssetAsync(id, cancellationToken)`
and writes to `await writer.PutAssetAsync(asset, cancellationToken)` after consuming
Chattel 3.0.0. It must account for null reads and cancellation of waits rather than
rollback. The separate WHIP modernization and real-server integration gate still
apply before release. No publication/version changes beyond the already proposed
3.0.0 are made here.
