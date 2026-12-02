# 0002. Order requests and share pending GETs

- Status: Historical, implemented
- Decision date: Before or on 2015-08-07; exact date unknown
- Recorded: 2026-11-12

## Context

A RemoteServer owns a TCP connection and a receive thread. The wire header has
an asset identifier but no unique request sequence number. Multiple callers can
request the same asset concurrently.

## Decision reconstructed from implementation

Serialize writes under a send lock and queue response waiters in send order.
The receive loop removes the oldest waiter for each response. Coalesce pending
GET requests by UUID so one wire request can notify several callers. Synchronous
methods wait on ManualResetEvent; the callback GET method uses the same pending
request machinery.

The code documents sharing the asset instance between requesters. Reduced
duplicate network requests is a direct consequence; any broader performance
rationale is inferred rather than recorded.

## Consequences

The implementation relies on server response ordering and correct request
bookkeeping. Coalescing is only for requests in flight; it does not justify a
positive or negative asset cache. A transport redesign must test ordering,
same-ID callers, errors, cancellation and completion exactly once.

Callbacks currently execute while the GET waiter dictionary is locked. A callback
can reenter, throw or call Stop; these hazards are defects, not an obligation for
new implementations. Do not preserve indefinite waits or deadlocks for compatibility.

## Evidence

- [Import c043b48](https://github.com/HalcyonGrid/whip-dotnet-client/commit/c043b487b7633235e859b8e22582db5d45a115fc), imported `client/RemoteServer.cs`.
- Current `Source/whip-dotnet-client/RemoteServer.cs`: SendRequest,
  QueueGetWaiter, ReceiveLoop, CallGetWaiters and FreeAllWaitersWithError.
