# 0001. Speak the existing WHIP wire protocol

- Status: Historical, implemented
- Decision date: Before or on the SVN import, 2015-08-07; exact date unknown
- Recorded: 2026-11-12

## Context

The imported library accesses an existing WHIP asset server over TCP.
The pre-import design discussion and server protocol diagram are not present.

## Decision reconstructed from implementation

Authenticate with an eight-byte challenge (one identifier and seven challenge
bytes), a 41-byte response (identifier plus lower-case ASCII SHA-1 hex of the
ASCII password followed by the challenge), and a two-byte status.

Request and response headers are 37 bytes: one code, 32 ASCII UUID-field bytes,
and a four-byte network-order payload size. Asset bodies include type, flags,
creation time, UTF-8 name and description with one-byte lengths, and a length
prefixed byte payload. The response reader caps payloads at 48 MiB.

These are observed contracts, not a claim that the original authors chose them
for a documented reason. The imported utilities also use the UUID field for
administrative prefixes, so asset-ID validation cannot blindly govern all commands.

## Consequences

A new runtime or async transport must preserve bytes accepted by existing
servers. Replacing SHA-1 or UUID representation silently would break authentication
or framing; a different protocol requires a separate migration. Malformed input,
partial I/O and invalid nested lengths are bugs to fix, not compatibility promises.

## Evidence

- [SVN import c043b48](https://github.com/HalcyonGrid/whip-dotnet-client/commit/c043b487b7633235e859b8e22582db5d45a115fc).
- `Source/whip-dotnet-client/{AuthChallenge,AuthResponse,AuthStatus,ClientRequestMsg,ServerResponseMsg,Asset,Util}.cs`.
