# 0001. Arrange asset servers in serial groups of parallel servers

- Status: Accepted (retrospective)
- Date: 2017-05-29

## Context

Assets can reside on more than one WHIP or CloudFiles server. A migration may require preferring newer servers while retaining older servers as fallback; other deployments need to search independent servers together.

## Decision

Represent upstreams as an ordered sequence of groups, with servers within each group accessed in parallel. Reads search groups in order and use a non-null result from a group before considering later groups. Reads and writes use separate classes and can be configured with different upstream arrangements. In the later writer implementation, a group succeeds if at least one server stores the asset; later groups are fallback, not replication targets.

## Consequences

This supports prioritization and concurrent lookup, but a successful write to a group does not guarantee that every server in it has received the asset. The README's description of nesting differs from the current configuration documentation; the latter and the implementation establish the orientation recorded here. Individual read failures have had fixes over time, so this record does not assert that every failure is isolated in every version.

## Evidence

- `0d99ec7` documents the original series/parallel use cases; `3cfd8e2` adds writing.
- `Source/Chattel/ChattelConfiguration.cs`, `ChattelReader.cs`, and `ChattelWriter.cs` show the ordered groups and their current handling; `acac1cf` addresses a server-exception bug.
