# 0003. Shut down and close sockets on Mono

- Status: Historical, implemented
- Decided: 2016-10-14
- Recorded: 2026-11-12

## Context

The client also ran on Mono. Commit c27243d explicitly describes a Mono socket
shutdown fix; no corresponding test or issue discussion is present.

## Decision

Replace `Socket.Disconnect(false)` in the ordinary Disconnect path with
`Shutdown(SocketShutdown.Both)` followed by `Close()`.

## Consequences

Stop closes the connection to interrupt receiving before joining its thread.
The commit does not establish that Stop is safe before Start, after failed auth,
during reconnection, or when called by a callback. The protocol-error path still
uses Disconnect(false). Modern lifecycle work must cover those cases and dispose
failed sockets without treating this historical patch as a complete solution.

## Evidence

- [c27243d: Change disconnect to fix mono socket shutdown](https://github.com/HalcyonGrid/whip-dotnet-client/commit/c27243de6e764c5be1b514de20eaaec63156448e).
- `Source/whip-dotnet-client/RemoteServer.cs`: Stop, Disconnect and ReceiveLoop.
