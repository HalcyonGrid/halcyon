# Consumer read audit (2026-11-12)

This follow-up checks the premise of the callback P1 in the independent review.
It inspected the local working copies of Halcyon (`f69d5d8d`), WHIP-LRU
(`d090577`), Anaximander2 (`13d6dd0`) and AssetTool (`17d75a0`). These identify
checkout HEADs; the audit reads working-tree source. It did not change, build or
run the consumer repositories, and does not claim runtime integration coverage.

The behavioral change is proven: Chattel's old joining callback read queued a
handler and returned, whereas the task wrapper blocks. A deadlock additionally
requires a lock or signal held until registration returns that the shared fetch
needs to complete. No such dependency was found in the named consumer paths.

| Consumer | Source path and behavior | Effect of joining-call blocking |
| --- | --- | --- |
| Halcyon | `OpenSim/Framework/AssetStore.cs:321-345`: `Fetch` assigns a local in the Chattel callback and reads it immediately after return. The callback-facing public API queues `Fetch` onto the pool (`195-224`). | Consistent completion satisfies its synchronous wrapper. Restoring early joining return can produce a false miss. No lock is held by `Fetch`; asynchronous consumer callbacks are invoked after it completes. Each pending public async read already occupies a pool worker. |
| WHIP-LRU | `Source/LibWhipLru/Cache/StorageManager.cs:92-149` delegates to Chattel after releasing its negative-cache locks. `Source/LibWhipLru/WhipLru.cs:199-226` assigns a local in the success callback and sends a response after return. | Consistent completion avoids a false `RC_NOTFOUND`. Four processing workers (`WhipLru.cs:119-124`) mean slow reads can reduce capacity. No post-registration unlock/signal needed by the shared fetch was found. |
| Anaximander2 | `Source/Anaximander/Texture/Texture.cs:79-123` registers a callback, decodes the texture and signals an `AutoResetEvent` inside it, then calls `WaitOne(60000)`. Rendering runs regions in parallel (`Program.cs:174`). | Overlapping texture reads can join, but the caller explicitly waits anyway. The signal is inside the callback, not withheld until registration returns. Blocking registration prevents the subsequent 60-second wait from bounding that registration; owner reads already had that limitation. Chattel now bounds upstream groups independently. |
| AssetTool | `AssetTool/Program.cs:168-177,189-194` uses `GetAssetSync`, including a PLINQ backup loop; it references Chattel 1.2.0.22. | No direct callback registration to be affected. Its historical API and configuration require separate migration before it can consume Chattel 3. |

These source paths establish overlapping-read opportunities and synchronous
expectations, not a production concurrency reproduction. They do not prove that
all other callers or future connectors are free of lock dependencies.

The [ADR 0011](../adr/0011-first-successful-read-and-callback-contract.md) decision
keeps the blocking callback wrapper intentionally, with task-based reads as the
nonblocking API. The callback P1 is resolved through that explicit decision and a
joining regression, rather than by asserting that the timing change never existed.
Halcyon and WHIP-LRU should migrate their synchronous wrappers to the task result
and their asynchronous paths to await it when separately modernized. There is no
required false-miss fix for the selected Chattel 3 callback contract.

The other P1, replay after `AssetExistsException`, is conditional on the connector.
`Source/Chattel/AssetServerWHIP.cs:96-112` wraps WHIP `AssetServerError` as
`AssetWriteException`; it does not emit Chattel's `AssetExistsException` for a
duplicate rejection. WHIP-LRU reports duplicate PUTs as generic `RC_ERROR`
(`WhipLru.cs:342-348`). Its local LMDB implementation can throw
`AssetExistsException`, but it implements local storage, not an upstream connector.
The replay regression remains valid for third-party upstreams that report a
confirmed duplicate through that exception. Generic WHIP errors must still retain
the pending record. Reliable typed duplicate handling on that transport needs a
separate client/server decision.
