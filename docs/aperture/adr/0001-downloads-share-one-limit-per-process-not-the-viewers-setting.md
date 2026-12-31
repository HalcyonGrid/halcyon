# 0001. Downloads share one optional limit per Aperture process, not the viewer's bandwidth setting

- Status: Accepted
- Date: 2026-12-22
- Decided by: the owner (the fix belongs in 10.1; the server limit is off by default, as recommended)
- Replaces: ADR 0027 point 4
- Refines: ADR 0027's amendment on several instances (the reason for the routing rule), ADR 0047 (what a minor may change: the control routes keep answering)

## Context

Aperture sends every texture, mesh and `ViewerAsset` reply. One capability per avatar covers all three, so they shared one limit: ADR 0027 point 4 ported the C++ server's token bucket per capability, and its rule that a limit of 319,000 bytes per second or more is raised to at least 625,000.

The region set that limit from the viewer's bandwidth setting. Each `AgentThrottle` from the viewer, and each child throttle a neighbouring region passed on, went through `AvatarConnection` to `ApertureControl`, which sent `LIMIT` with `GetThrottleTotal()`, and the re-sync repeated it. Three things were wrong with that:

- **The setting is for UDP.** A viewer sends it to say how much live traffic its circuit can take. In Second Life it does not govern HTTP downloads, and the usual advice to users (1500 kbps or less, to avoid packet loss) is about the circuit.
- **The number was in the wrong unit.** `GetThrottleTotal()` is the sum of the circuit's rates in bits per second; `LIMIT` takes bytes per second. A viewer set to 1500 kbps was sent `LIMIT` 1,840,000, and a child throttle of 800 kbps 992,000: a limit about eight times looser than the setting, and still a limit.
- **The bucket starved large replies.** A reply was written in pieces of up to a full second's allowance, each only when the bucket held the whole piece; until then it waited 15 ms and asked again, with no queue. A large texture needed the bucket nearly full, while a stream of small meshes kept emptying it. A viewer gives a texture request about a minute (30 seconds, raised when its requests are pipelined, the default) and 5 retries (Firestorm), then marks the texture missing for the session; a relog clears the mark.

A script that downloads every texture and mesh of one heavy region from a running Aperture, about as a viewer with an empty cache does (198 textures, 18 of them over 200 KB, and 1,120 meshes, 48.5 MB; client and server on one machine), measured the starvation directly:

| Limit per capability | Everything arrived | First large textures arrived | Failed tries |
| --- | --- | --- | --- |
| None | 1 s | within 1 s | 0 |
| 625,000 bytes/s | 77 s | between 40 and 60 s | 14 |
| 187,500 bytes/s | 264 s | between 160 and 180 s | 101 |

Who needs a limit at all: one user or a fast network needs none; a visitor on a slow connection needs nothing from the server, since TCP slows down by itself; a busy event on a limited connection needs a fair share each, so that one arrival cannot take everything; and a grid hosted on a home connection needs room kept free for live UDP traffic, which downloads can crowd out. A fixed limit per viewer serves none of these. The two that need a limit need one for the whole server.

## Decision

1. **The viewer's bandwidth setting governs the UDP circuit only.** A viewer's throttles, from the viewer or from a neighbouring region, set the circuit's rates and send nothing to Aperture. The region's control verbs are `ADDCAP` (with no bandwidth), `REMCAP`, `PAUSE` and `RESUME`; the re-sync sends `ADDCAP` and the pause state. `OnSetThrottles`, `ICapsControl.SetMaxBandwidth`, the bandwidth handler of `Caps` and `ApertureControl.SetLimit` are gone.
2. **Aperture limits no single capability.** The bucket per capability and the 319,000 rule are gone. **`LIMIT` and `ADDCAP`'s bandwidth are checked and answered exactly as before** (the token, the number, `LIMIT`'s registered capability: the same `200` and `400`) **and change nothing**, because a region of the previous minor still sends them during a rolling upgrade (ADR 0047 point 1: services are upgraded before regions and rolled back after them, so the only mixed state is an older region with a newer Aperture). Both are removed in 11.0.
3. **One optional limit for the whole process**: `[Server] MaxSendBytesPerSecond`, in bytes per second, off by default (0 or absent). A value that is not a whole number of 0 or more is a configuration problem that stops Aperture at start-up.
4. **The limit is shared fairly and in full.** The capabilities sending at that moment take turns round-robin, so each viewer gets an equal share. **Within a capability, the oldest reply goes first**: a reply waits only for the bytes of its capability's replies that began before it. Shared evenly within a capability instead, a large reply shares with every small request the viewer opens after it and can outlast the viewer's timeout (measured below). A capability that cannot use its share leaves it to the others, so the whole limit is used whenever there is work. Replies are written in pieces of at most 16 KiB; a capability's turn is one piece's worth of bytes, possibly over several replies, and turns come from a queue that a timer wakes when the allowance allows the next piece, with no polling. The allowance holds one piece plus 50 ms of the rate. A reply waiting for its turn holds no thread. A viewer that stops reading holds up only its own reply: the turn is given before the piece is written, so the others go on. A viewer that disconnects gives its turn back at once.
5. **With no limit, a reply is written straight out**, as one write per part.
6. **The limit is per process.** Several instances behind a balancer each have their own, so a grid's total is the limit times the number of instances. The routing rule of ADR 0027's instances amendment stays: a capability's requests reach one instance, so the share each avatar gets is decided in one place.
7. **A sent asset's request is counted when its body has been written.** `halcyon.aperture.requests` records `success` when the body was written in full and `aborted` when the viewer went away first, while the reply waited for a turn or part way through its body. Each piece is flushed and the flush's result read, because Kestrel completes a write to a connection the client has closed without an error and without cancelling the request.

## Consequences

- A grid that upgrades sends downloads as fast as the network allows, whatever each viewer's bandwidth setting says. The measured region arrives in about a second with no limit.
- **A grid on a small connection has to set the limit itself**: below the upload speed, leaving room for the live traffic of the regions on the same connection. The upgrade guide and the release notes say so; nothing sets it for them.
- Sharing cannot shorten the total: a region's downloads still take its size divided by the limit. What changes is that a large file arrives in turn with the requests made before it, instead of after every small one made after it.
- With a limit, each piece is a write and a flush, which costs more calls than one write per reply. Without one, nothing changes.
- During a rolling upgrade a region of the previous minor still sends `LIMIT`, and the newer Aperture ignores it, so that region's viewers are not limited either. A rollback of Aperture restores the old limiting with the old region.
- `ThrottledBody` writes to the response's `PipeWriter`; `SendLimit` is owned by `CapAdministration` and uses the options' `TimeProvider`, so the fairness is tested on a manual clock.

## Evidence

- Code read, as it was before this decision: `AvatarConnection._udpCircuit_OnSetThrottles` and `SetRootBandwidth`, `ApertureControl.SetLimit` and its re-sync, `CapAdministration.LimitCap` (the 319,000 rule), `ThrottledBody.WriteAsync` (pieces of `MaxBurst`, a retry every 15 ms), `TokenBucket`; `UnpackedThrottles.GetThrottleTotal` (the sum of the circuit's rates).
- Firestorm's source (`Firestorm_Beta_7.4.0.83274`, `indra/llcorehttp/`): a request's default timeout of 30 seconds (`HTTP_REQUEST_TIMEOUT_DEFAULT`, `_httpinternal.h:142`), its transfer timeout raised when requests are pipelined (`_httpoprequest.cpp:730-745`), and 5 retries (`HTTP_RETRY_COUNT_DEFAULT`, `_httpinternal.h:130`); a texture that fails them is set as missing for the session (`indra/newview/lltexturefetch.cpp`).
- Tests: `ViewerThrottleApertureTests` (`tests/Halcyon.Region.Tests`: the viewer's and a neighbour's throttles set the circuit's rates and send nothing, the unit seen above), `ApertureControlTests.TheResyncSendsTheRegistrationAndThePauseAndNoBandwidth`; `TestSendLimit` (on a manual clock: a fair share between capabilities, the oldest reply first within one, 16 KiB pieces, a stalled reader, a viewer that hangs up, no limit), `LimitTests` (`LIMIT` and `ADDCAP`'s bandwidth accepted and ignored, the server limit applied), `TestApertureSettings` (the setting, its default and its bad values), `ApertureMetricsTests` (a reply cut off part way, and one waiting for its turn, are `aborted`), in `tests/Halcyon.Aperture.Tests`; `ApertureTests` (`tests/Halcyon.IntegrationTests`) sends `LIMIT` as an older region does.
- The same download script against an Aperture of this design, on a region of the same shape (198 textures, 18 of about 520 KB, and 1,120 meshes, 53.4 MB), one machine; the script keeps 40 texture and 32 mesh requests open, each allowed 60 s and 6 tries:

  | Server limit | Viewers at once | Everything arrived, each | Large textures arrived | Failed tries, each |
  | --- | --- | --- | --- | --- |
  | None (`LIMIT` 187,500 sent) | 1 | 1 s | within 1 s | 0 |
  | 625,000 bytes/s | 1 | 86 s | 7 by 20 s, all by 60 s | 0 |
  | 625,000 bytes/s | 2 | 171 s | 5 by 20 s, 11 by 60 s, all by 100 s | 0 |
  | 625,000 bytes/s, shared evenly within a capability | 2 | 221 s | none until 200 s | 40 |

  The last row is the design rejected in point 4: each large texture shared with about 70 other requests, took longer than 60 s, failed and started again.
- Related: ADR 0027, ADR 0032, ADR 0038, ADR 0047.
