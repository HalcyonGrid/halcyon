# 0003. Allow applications to provide local asset storage

- Status: Accepted (retrospective)
- Date: 2018-01-08

## Context

The built-in disk cache is intentionally simple and may not suit every application. Local storage also has uses beyond caching upstream assets.

## Decision

Expose a local storage interface and allow readers and writers to receive an implementation. Provide `AssetStorageSimpleFolderTree` as the default when local storage is enabled. Local storage can also be used without an upstream; reads offer cache rules for controlling cache use with upstreams.

## Consequences

Applications can substitute storage behavior while retaining a ready-made filesystem implementation. Implementations must satisfy the interface's retrieval, storage, and purge operations. Local storage is enabled through configuration, and recovery of unfinished upstream writes additionally depends on the write cache and accessible local assets (ADR 0005).

## Evidence

- `391c5d8` introduces an injectable cache interface, explicitly to permit alternatives to the built-in cache.
- `8544ba0` makes caching independent of upstream existence; `9803295` adds per-read cache skipping; `0a6f8ca` renames the abstraction to reflect broader local storage use.
- `Source/Chattel/IChattelLocalStorage.cs`, `AssetStorageSimpleFolderTree.cs`, `ChattelReader.cs`, and `ChattelWriter.cs` show the resulting API.
