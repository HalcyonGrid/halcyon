# ADR 0009: Share task-based asset operations and cancel individual waits

Date: 2026-11-12
Status: Accepted for Chattel 3.0

Read-group selection, failure and deadline policy is superseded by
[ADR 0011](0011-first-successful-read-and-callback-contract.md). That record also
confirms the blocking callback wrapper as an intentional joining-timing change
after auditing consumers, and clarifies confirmed-duplicate recovery. The text
below records the original decision.

## Context

The callback reader performs blocking I/O, queues callbacks under a monitor, and
can leave requests stuck after a backend exception. The writer coordinates
threads with ReaderWriterLockSlim and duplicate callers can miss the original
write's failure. Halcyon needs an awaitable interface without blocking its caller.
The current WHIP package and local-storage interface still contain blocking I/O.

## Decision

Add `Task<StratusAsset?> GetAssetAsync(Guid, CancellationToken)` and an overload
accepting CacheRule; add `Task PutAssetAsync(StratusAsset, CancellationToken)`.
Keep existing method signatures. The task implementation is primary. The callback
method blocks until the shared read completes, then invokes its handler on the
calling thread before returning. Handler exceptions propagate to that caller;
handlers run outside coordination and can reenter the reader. Callers needing
nonblocking execution must use the task overload, rather than the callback name.

Share concurrent reads by (asset ID, cache policy) and writes by asset ID through
Lazy tasks in concurrent dictionaries. Remove entries on success and failure.
Distinct cache policies cannot silently override each other. Same-ID concurrent
writes use the first accepted asset, as before; all waiters now see its outcome.
Sequential writes to a locally existing asset still throw AssetExistsException.
Read parallel groups await all outcomes, return the first configured non-null
result, and only fall back serially when the group returns no asset. Backend read
exceptions fault the operation. Writes await the entire parallel group and accept
any member's success, falling back only when the whole group fails.

Pre-canceled calls do no work. After acceptance, cancellation stops only that
caller's wait, for reads and writes alike. It does not cancel other callers or
abort an accepted upload. A canceled write may still succeed. Local persistence
and pending-record creation precede upload; the pending record remains until
upstream success, including when all callers cancel. Background failures are
observed and logged. This deliberately favors durability over interrupting writes.
Canceling a wait is not rollback. Assets passed for writing must not be mutated
until the operation completes, including after cancellation of its wait.

Add optional `IAsyncAssetServer : IAssetServer` so new transports can provide real
asynchronous operations without breaking synchronous third-party connectors.
The WHIP connector uses its existing callback API and a TaskCompletionSource with
asynchronous continuations for reads. The blocking send is offloaded; waiting for
the reply occupies no worker thread. WHIP writes and synchronous-only connectors
use Task.Run; this is a compatibility bridge, not native asynchronous transport.
The synchronous local-storage interface also runs on workers. No thread-affine
locks are held across awaits in Chattel's task pipeline.

Recovery uploads directly, bypassing the local duplicate check and avoiding a new
pending record. Clear the original pending record only after confirmed upload.
Use the writer's resolved local-storage instance during constructor recovery.

## Consequences and limits

Consumers can await without blocking their calling thread. Existing callback
consumers should migrate to tasks. Callback completion timing and handler
exception propagation are now consistent rather than depending on cache hits or
whether the caller owned an in-flight request; this is documented as a 3.0 change.

WHIP construction/status, sends, writes, reconnects, shutdown, and synchronous
local storage still block workers. The legacy client has no per-request timeout
or transport cancellation; a lost response can retain an in-flight operation.
Individual callers can cancel their waits, but fixing transport lifecycle and
fully asynchronous socket/file I/O requires the separate client/storage work.
The connector must stay alive while its operations run. Loopback protocol-peer
tests exercise the published WHIP callback path; a real-server integration test
remains a delivery-phase gate. No wire or persisted format changes are introduced.
