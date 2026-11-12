# 0005. Track unfinished upstream writes for recovery

- Status: Accepted (retrospective)
- Date: 2018-01-19

## Context

An application can terminate after an asset is stored locally but before it reaches an upstream server. The commit importing this mechanism describes reliability and recoverability as its purpose.

## Decision

When configured with local storage and upstream servers, use a bounded, file-backed write cache to track assets awaiting upstream storage. On startup, recover recorded assets from local storage and attempt to send them upstream; clear a record after the applicable success path. Separate the tracking logic into `WriteCache`.

## Consequences

Recovery requires both the tracking file and the corresponding locally stored assets, as well as a usable writer and upstream configuration. A full write cache is bounded by its configured record capacity; the writer still attempts upstream servers if allocating a record fails. Without a configured write cache, configuration documentation warns that automatic crash recovery is compromised. This mechanism is an attempt at recovery, not a guarantee against every failure or loss of local data.

## Evidence

- `48be735` imports recovery logic from WHIP-LRU and identifies reliability and recoverability as goals; `e3686e7` extracts `WriteCache`.
- `48a5d4a` changes behavior so a full local write cache still leads to an upstream attempt.
- `Source/Chattel/WriteCache.cs`, `ChattelWriter.cs`, and `ChattelConfiguration.cs` show recovery, capacity, and configuration behavior.
