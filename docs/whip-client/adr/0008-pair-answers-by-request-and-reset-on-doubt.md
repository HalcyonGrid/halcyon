# 0008. Accept an answer only for the request it answers, and reset the connection on any doubt

- Status: Accepted
- Date: 2026-11-15
- Recorded: 2026-11-15
- Implementation: written, built and tested 2026-11-15 on Linux x64 (`InWorldz/Halcyon.Whip.Client/RemoteServer.cs`; `tests/Halcyon.Whip.Client.Tests/`, 43 tests, and Chattel's 322 unit tests). Reviewed once by a separate fresh-context reviewer session, whose findings are addressed below; not reviewed by the owner. Not run against the C++ WHIP server: the rule that its answers echo the request's asset ID is taken from the WHIP-LRU project's differential tests against it (its ADR 0031 and 0010)
- Supplements: [0002](0002-serialize-requests-and-share-pending-gets.md). The order of requests and the sharing of pending GETs stay; what 0002 left as "hazards, defects" (callbacks under a lock, indefinite waits) is fixed here
- Superseded by: None

## Context

The wire has no request numbers. The client paired each answer with the oldest request still waiting, by order only, and
kept its connection after a failure that left the connection's state unknown. Read from the code at `7e2d065e` and reproduced by
the tests here (each failed on the code before this change):

- The socket had a fixed 10 s receive timeout that ran while nothing was asked. On a timeout the waiting requests failed but the
  connection stayed in use (it reconnected only while `Socket.Connected` was false, which a timeout, or a clean close by the server,
  leaves true). An answer that arrived after the timeout was then taken as the answer to the next request: a PUT succeeded on
  another PUT's `RC_OK` or on a GET's `RC_FOUND`, and the synchronous GET returned another asset's bytes. The callback GET
  dispatched by the answer's ID, but every later answer still completed the request after its own.
- The timeout also counted from the last read, not from the request, so a request made late in an idle period failed early.
- An answer that arrived while nothing was waiting threw `InvalidOperationException` ("Queue empty") on the receive thread, as did
  a callback that threw, and a body that was not an asset or an authentication failure while reconnecting threw other exceptions
  the loop did not catch. An unhandled exception on that thread ends the process; before that, requests made after it waited forever.
- `Stop` could wait out a reconnect sleep (up to 5 s), and a clean close by the server was never reconnected.

The consumer that found this is WHIP-LRU, which replaced the client with its own for this reason (its ADR 0031) and has tests that
pin the defect and are to be deleted when it is fixed here. Halcyon's own simulator uses this client through Chattel.

## Decision

1. **Check every answer against its request.** The answer's code must be one that answers the request type (GET: `RC_FOUND`,
   `RC_NOTFOUND`, `RC_ERROR`; PUT: `RC_OK`, `RC_ERROR`; STATUS_GET, STORED_ASSET_IDS_GET and MAINT_PURGELOCALS: `RC_OK`,
   `RC_ERROR`), and for GET and PUT the answer's ID field must equal the request's (compared without regard to case). The
   administrative requests answer with the zero ID, so for them it must be the zero ID or the request's own field. A found body must
   decode and be the requested asset; if it does not, the answer has still been paired with its request for certain, so that request
   (and the callers sharing it) fail and the connection is kept.
2. **Any doubt about the pairing closes the connection.** An answer that fails a check of its header, an answer nobody asked for, a request unanswered for
   `ResponseTimeout`, a stall in the middle of an answer, a clean close, any I/O or protocol error, or anything unexpected on the
   receive thread: the connection is closed, every request waiting on it fails with `AssetServerError`, and a new connection is
   made. A connection that may still carry an answer is never used again.
3. **`ResponseTimeout` (default 10 s, as the old fixed timeout) is per request.** It counts from the later of the end of sending the
   request and the end of the answer before it (the server answers in order); an answer being received is not cut off while bytes
   arrive, and a stall inside one is bounded by the same time. Nothing times out while nothing is asked. A send is bounded by the
   socket's 10 s send timeout per write (a stall), not by this: a large body over a slow link is not failed for being slow. Closing
   the socket, which a reset and `Stop` do before they take the send lock, ends a send that is blocked.
4. **Reconnecting.** The first attempt is at once, unless the lost connection was made less than `ReconnectDelay` (default 5 s)
   ago, so that a server that sends the client away at once is not asked in a loop; failed attempts repeat every
   `ReconnectDelay`, including when the password is refused. A request made while an attempt is in progress waits for its outcome
   (up to `ResponseTimeout`); one made while the client waits to try again fails at once with the reason. Starting is unchanged:
   `Start` connects and throws if it cannot.
5. **The receive thread survives, and nothing a caller does can stop it enforcing deadlines.** Callbacks are called on thread-pool
   threads with no lock held (so concurrently with each other and in no fixed order), and an exception from one is ignored. A
   callback may block, call the client, or stop it. The receive thread is a background thread.
6. **`Stop`** wakes a reconnect wait at once, closes a connection that is being made or sent on, fails the waiting requests, and
   joins the receive thread. A request made after `Stop` fails. `Start` while the receive thread still runs throws
   `InvalidOperationException`.

`ResponseTimeout` (at least 1 ms) and `ReconnectDelay` (not negative) are new public properties. Nothing else in the public surface changes; the exceptions are
the ones already thrown (`AssetServerError`, `AssetNotFoundError`, `AuthException`), and a request that could not be sent now fails
with `AssetServerError` where a `SocketException` or `ObjectDisposedException` could escape.

## Consequences

An acknowledged PUT is the server's own answer to that PUT. A PUT that fails at the timeout may still have been stored (the
connection was closed before the answer came); a retry gets "asset already exists", which Chattel counts as stored.

A server that answers a GET or PUT under an ID other than the request's now fails the requests and is reconnected, in a loop. The
C++ server and WHIP-LRU echo the ID; a third implementation that does not would need this check relaxed.

A slow server costs one connection per timeout, not a wrong answer. The idle connection is no longer ended by the client at any
time (the server may still close it, which is noticed at once and reconnected).

Callbacks no longer run on the receive thread: one that relied on running in the order of the answers, or on one at a time, must
not. `GetAssetAsync` still both calls its callback with the error and throws when the request cannot be sent, as before.

Known limits: a server that reads a large body just fast enough never to stall the send is not cut off until its answer is late
after the send; a connection attempt to a host that drops packets takes the operating system's time to fail, and requests made
meanwhile wait for it up to `ResponseTimeout`.

Not changed: one connection and a pipeline of requests (WHIP-LRU's client uses a pool; this one keeps the shape Chattel relies on),
coalescing of pending GETs, the 48 MiB limit, the hand-built authentication (including its SHA-1 and its single read of the
2-byte status).

Consumers that pin the old behavior (WHIP-LRU's `TestHalcyonWhipClientPairing`) start failing with a package that has this change,
as intended.

## Evidence

- `tests/Halcyon.Whip.Client.Tests/TestRemoteServer.cs` against `ScriptedWhipPeer` (a TCP server whose answers each test scripts,
  reading requests ahead of its answers so that a held answer is released once a later request has arrived; it can also delay its
  handshake or its reading of a body, send an unasked or partial answer, and close or go away). All 43 pass, repeatedly.
- Red before the fix, for the first 23 tests: the fixture needs `ResponseTimeout` and `ReconnectDelay`, which did not exist, so
  they were first added to the old client doing what the old client did (`ResponseTimeout` as the socket's receive timeout,
  `ReconnectDelay` as the reconnect field) and the tests were run against that. 10 failed (a late `RC_OK` taken for PUT B; a late
  `RC_FOUND` returned for GET Y; PUT P acknowledged by GET Y's answer; an answer under another ID; a found body of another asset; a
  PUT answered like a GET, and the reverse; a request made on an idle connection failing early; the connection not replaced after a
  timeout; no reconnect after a clean close), and two crashed the test host (an unasked answer; a throwing callback). Tests added
  after that (the review's findings) were not run on the old code; for the slow send, the blocked send, `Stop` during a connect and
  the deadline after a send, each was shown to fail with its part of the fix removed.
- Guards that pass before and after: ordinary GET, PUT, miss and refusal, status, two callers of one asset sending one request, a
  large answer arriving slowly, a server going away, idle across several timeouts.
- `tests/ChattelTests`: 322 unit tests pass over the changed client.
