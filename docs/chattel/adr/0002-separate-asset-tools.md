# 0002. Keep asset utilities separate from the communications library

- Status: Accepted (retrospective)
- Date: 2017-12-05

## Context

The communications library had acquired asset-property and image-related methods and a dependency on LibreMetaverse. Consumers that only transfer assets need not require all of those capabilities.

## Decision

Remove the core library's LibreMetaverse requirement and move optional `StratusAsset` convenience extensions into a separate `Chattel-AssetTools` library. Keep the main library focused on asset communications; consumers opt into the additional utilities when needed.

## Consequences

Core users avoid that optional dependency and utility surface. Users of the extensions must reference the additional library, and removal of the former texture conversion changes the available API.

## Evidence

- `661124d` and `c5c8d52` reduce and remove the LibreMetaverse requirement; the latter explains that texture conversion belongs outside a communications library.
- `8f1a10b` explicitly describes the optional library and its separation of responsibilities; `9f974db` adds its package definition.
