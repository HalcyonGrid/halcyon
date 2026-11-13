# 0004. Include GET_DONTCACHE in the request codes

- Status: Historical, implemented
- Decided: 2017-09-17; merged 2017-11-16 (commit's recorded offset)
- Recorded: 2026-11-12

## Context

The client's request enumeration did not include every server request type.

## Decision

Add `GET_DONTCACHE = 17` after `STORED_ASSET_IDS_GET = 16`, preserving the
existing numerical codes. The commit explicitly says this matches the server.

## Consequences

The enumeration represents the no-cache GET request code. The commit does not
add a public no-cache GET method, parsing support in TryConstructAsset, or
coalescing rules for mixing GET and GET_DONTCACHE. Those are separate work.
A modern API must distinguish request policy when coalescing calls.

## Evidence

- [0732498: Add GET_DONTCACHE to allowed client RequestTypes](https://github.com/HalcyonGrid/whip-dotnet-client/commit/0732498).
- Merge `ff508ef`; `Source/whip-dotnet-client/ClientRequestMsg.cs`.
