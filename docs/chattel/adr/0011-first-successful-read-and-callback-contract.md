# 0011. Return the first successful read and define callback completion

- Status: Accepted
- Date: 2026-11-12
- Supersedes: ADR 0009's read-group failure/selection policy; confirms its
  synchronous callback wrapper as an intentional 3.0 compatibility change.

## Context

Assets are immutable. Any successful replica supplies the requested asset, so
waiting for all replicas adds latency and lets a failed or stalled sibling hide
a healthy response. The independent review reproduced both cases.

The review also identified a callback timing change: legacy callers joining an
existing fetch returned after queuing their callback; the task adapter waits for
completion. A subsequent source audit of Halcyon, WHIP-LRU, Anaximander2 and
AssetTool found no concrete lock/signal dependency that requires joining
registration to return immediately. Halcyon and WHIP-LRU assume completion before
return and can report a false miss with the old joining behavior. Anaximander2
explicitly waits for its callback; AssetTool uses an older synchronous API.
See the [consumer audit](../modernization/consumer-read-audit.md).

The owner asked to prioritize a coherent library design, then consumer needs,
after reconsidering an initial request to restore joining behavior. Consistent
completion is preferable to making the callback contract depend on which caller
wins ownership. This expressly replaces the previous instruction to preserve
legacy joining-call timing for this 3.0 wrapper.

## Decision

Use the task API as the primary nonblocking API. Keep the callback overload as a
synchronous compatibility wrapper: it waits for the shared read, invokes its
handler exactly once on its calling thread, then returns. This applies to owners,
joiners, cache hits and missing assets. Read failures propagate without invoking
the handler; handler exceptions propagate to that caller. Handlers run outside
coordination and can reenter the reader. Document joining-call blocking as a
deliberate compatibility change. Consumers needing nonblocking registration use
the task API; the method's historical Async suffix is not a promise about this
callback overload.

Within each upstream group, start every replica independently and return the
first completed non-null result without waiting for siblings. A null response
does not win. Isolate synchronous connector throws and asynchronous failures;
observe and log faults even after selecting a winner or leaving the group.
Only the selected result can populate local storage. Late results cannot change
an earlier result or populate storage independently.

Search groups serially. Advance when every member has completed without a result,
or when the group's deadline expires. `ChattelConfiguration.ReadGroupTimeout`
defaults to 30 seconds, must be finite and positive within the .NET timer range,
and is captured when constructing the reader. Configure it before construction.
The deadline covers the whole upstream group, including connector entry/send,
and is not reset by individual misses or failures. Local storage I/O is outside
this deadline. A later group's success satisfies the read despite earlier errors.
If every group returns only misses, return null. If no group succeeds and any
group fails or times out, throw the sole exception or aggregate multiple errors.
A timeout is not evidence that an asset is missing.

Keep sharing by asset ID and cache rule. Canceling a caller's wait does not cancel
the shared read or affect other callers. Completion, failure and deadline expiry
remove the shared entry, allowing later retries. Read deadlines do not abort
transport operations; late faults remain observed. Write cancellation and
parallel-write completion rules from ADR 0009 remain in effect.

At each upstream write boundary, treat a direct `AssetExistsException` as
successful delivery of an immutable asset. This lets startup replay clear its
original pending record after confirmed duplication. Do not interpret generic
errors, message text or aggregates containing duplicate exceptions as confirmed
delivery. Local sequential duplicate writes still throw. The bundled WHIP adapter
does not translate duplicate errors into `AssetExistsException`; its generic
`AssetWriteException` remains a failure.

## Consequences and limits

Read latency follows a healthy responder; lost responses no longer retain the
shared reader entry indefinitely. A read through N entirely stalled groups takes
up to N group deadlines, plus scheduling and local storage time. Backend requests
can outlive the read because the legacy transport cannot abort them. Repeated
timeouts may accumulate transport work; fixing its lifecycle remains client work.
Applications must keep connectors alive for outstanding transport operations.

The callback wrapper retains a thread for each waiting caller. WHIP-LRU's four
request workers can all wait on slow reads. Awaiting the task API is the consumer
migration path for that capacity concern. No deadlock in the audited consumers
was established, and no consumer repository was changed.

Persisted bytes, local paths, pending-record layout and WHIP framing are unchanged.
Regression tests cover first-success selection, stalled and failed siblings,
fallback/deadlines, shared cancellation/retry, callback joining and replay.
