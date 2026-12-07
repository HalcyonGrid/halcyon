# Legacy viewer paths: which are retired, which are kept, and why

[ADR 0022](adr/0022-viewer-support-target.md) point 3 retires a legacy path once its modern replacement is in **and every target viewer prefers the replacement**, verified in
that viewer's source. This page is that verification, one row per path and viewer, and the decision that follows from it. It is the evidence behind the changes listed in
[upgrading.md](upgrading.md) ("Legacy viewer paths retired") and the rows of [viewer-support.md](viewer-support.md).

**The rule, as applied.** A path is retired only when each target viewer's verdict is **prefers replacement** or **only falls back when the replacement is absent**
(or the viewer has no such path at all). One viewer that **uses the legacy path whatever is offered** keeps the path. A verdict that could not be read is **not verified**, and
the path is kept. Targets are Firestorm's OpenSim build and Cool VL Viewer; Kokua is best effort (ADR 0022 point 1, and its note of 2026-11-21: Kokua cannot bake an avatar
on this grid). Where Kokua has no code for a legacy path, that is recorded as "none" and counts for retiring; where Kokua uses a legacy path that a target viewer does not, the
path is kept (none was found).

**Levels.** **Documented**: the function was read in the source named. Nothing here is **Recalled**. Nothing here was run: whether a viewer then behaves as read is the
owner's pass in [viewer-validation.md](viewer-validation.md) ("Legacy viewer paths retired").

**Sources read, 2026-11-21** (all read-only, nothing copied; names are files and functions only):

| Viewer | Source |
| --- | --- |
| Firestorm | `master` at `8d70b2aadf` (2026-11-18, the 7.3.0 beta line), the `#ifdef OPENSIM` branches (the OpenSim build) |
| Cool VL Viewer | stable 1.32.4.57 (`CoolVLViewer-src-132457`) |
| Kokua | `Kokua-NORLV` at `876392bb98` (2026-11-20) |

File names are under `indra/newview/` unless they say otherwise.

**What a viewer's settings change.** Each viewer has debug settings that switch a modern path off (Firestorm: `FSUseAis3Api`, `UseHTTPInventory`, `ImagePipelineUseHTTP`, all
default on, the last two also in its Develop menu; Cool VL Viewer: `UseAISForInventory`, `UseAISForFetching`, `UseViewerAssetCap`, all default on). "Prefers the replacement"
means with the defaults. A resident who switches one off gets the legacy path from a viewer and, after a retirement below, none from the region.

## The decision

| # | Path | Decision | Why, in one line |
| --- | --- | --- | --- |
| 1 | UDP texture download (`RequestImage`, `ImageData`/`ImagePacket`, the texture send queue) | **KEPT, for baked textures only** (owner decision, 2026-11-22) | Firestorm and Cool VL Viewer fetch every avatar's baked texture over UDP from the avatar's region, whatever the region offers; every other texture they fetch over HTTP from `ViewerAsset` (Aperture), and the region now answers any other `RequestImage` with `ImageNotInDatabase` at once |
| 2a | `TransferRequest` for an asset by ID (source type 2) | **RETIRED** | Firestorm and Cool VL Viewer use it only when `ViewerAsset` is absent (Cool VL Viewer also when it is not yet received: below); Kokua has no UDP asset code. Halcyon offers `ViewerAsset` to every agent it admits (Aperture is mandatory, and a login whose Aperture does not answer is refused), so the region **always** answers it with the missing-asset error (`TransferInfo` status -2) |
| 2b | `TransferRequest` for an item in an object or in the agent's inventory (source 3) and for the estate covenant (source 4) | **KEPT** | all three viewers use it for scripts and notecards in objects and for the covenant, with no HTTP alternative |
| 3 | `FetchInventoryDescendents`, `FetchInventory` | **RETIRED** | Firestorm only when no fetch capability and no AIS; Cool VL Viewer and Kokua have no such message |
| 3 | `LinkInventoryItem`, `RemoveInventoryObjects` | **RETIRED** | Firestorm and Cool VL Viewer send the link only when AIS is not available, Kokua never; no target viewer has `RemoveInventoryObjects` (its only reader was the retired current-outfit sync, with `[AvatarFactory] EnableCOFSync`) |
| 3 | `UpdateInventoryItem`, `UpdateInventoryFolder`, `RemoveInventoryItem`, `RemoveInventoryFolder`, `PurgeInventoryDescendents` | **RETIRED** (owner decision, 2026-11-22) | Firestorm and Cool VL Viewer send them only when AIS is not available; Kokua never sends them. The tests that were reachable only through their handlers (the folder rules, the write-failure handling, the item-permission rules) were moved onto AISv3 and the checked storage first, each shown to fail when its rule is broken ([the migration](inventory/udp-writers-migration.md)); the handlers went after |
| 3 | `CreateInventoryFolder` | **KEPT** for all of 10.x (owner decision, 2026-11-22) | Cool VL Viewer's `createCategoryUDP` is called directly in mainstream places: `LLInventoryModel::findCategoryUUIDForType` creates any missing system folder over UDP with no AIS attempt, and its RLV code does too; its Lua automation function and its marketplace code call it as well |
| 3 | `CreateInventoryItem` | **KEPT** | all three viewers send it for every new item: the AIS branch is compiled out (`USE_AIS_FOR_NC` is defined nowhere) |
| 3 | `MoveInventoryItem`, `MoveInventoryFolder`, `CopyInventoryItem` | **KEPT** | all three viewers send them over UDP with no AIS branch |
| 3 | every server-to-viewer inventory message | **KEPT** | they tell a viewer about changes it did not make |
| 4 | the `EnvironmentSettings` capability (legacy Windlight) | **RETIRED**; the conversion and the stored row are kept; `[Environment] Enabled` is ignored (the extended environment is always on) | all three viewers ask it only when `ExtEnvironment` is absent |
| 5 | the `RequestTaskInventory` message, its reply and the Xfer file | **KEPT**; the `RequestTaskInventory` **capability** stays beside it (owner decision, 2026-11-22) | Cool VL Viewer never uses the `RequestTaskInventory` capability; Firestorm and Kokua use the capability first |

**The owner's rule for what stays (2026-11-22):** where an HTTP path and a UDP path both exist, HTTP is the one Halcyon prefers and invests in, and the UDP path stays only where a target viewer leaves no choice. Everything marked KEPT above stays for all of 10.x (a narrowing after 10.0 is a removal, which costs a major version).

A retirement of item 3 rests on the region offering AIS, which needs the inventory service: ADR inventory/0002 question 6 (the owner's decision: the service is required) says
a grid runs it. A region with no `[InventoryService]` now has no way to give a viewer its inventory at all, and says so at start-up as an error.

## 1. UDP texture download: kept, for baked textures only

| Viewer | Where it decides | Condition and fallback | Verdict |
| --- | --- | --- | --- |
| Firestorm | `LLTextureFetchWorker::doWork` (states `LOAD_FROM_NETWORK` and `LOAD_FROM_SIMULATOR`); the constructor sets `mCanUseNET = !isInSecondLife() && mUrl.empty()`; `use_http_textures()` in `llviewermenu.cpp`; `LLViewerFetchedTexture`'s constructor | HTTP first, from `ViewerAsset` and else `GetTexture` (`getViewerAssetUrl`, then `getHttpUrl`; the "[UDP Assets]" comment). UDP when `mCanUseHTTP` is false. **`mCanUseHTTP` is set false for a texture of fetch type `FTT_HOST_BAKE`**, which is every avatar's baked texture (`LLVOAvatar::getBakedTextureImage` takes the host when `getImageURL` is empty, `isUsingServerBakes()` being false; `LLVOAvatarSelf::setNewBakedTexture` for the viewer's own). Also **after a 404 from HTTP, when `mCanUseNET`, the worker "rolls back to try UDP"** | **Uses legacy whatever is offered**, for baked textures; falls back to UDP on a 404 |
| Cool VL Viewer | `LLTextureFetchWorker::doWork`; the constructor sets `mCanUseNET = !gIsInSecondLife && mUrl.empty()`; `LLViewerFetchedTexture`'s constructor with a host; `LLVOAvatar::getBakedTextureImage` | HTTP from `region->getTextureUrl()` (`ViewerAsset` when `UseViewerAssetCap`, else `GetTexture`). **A texture made with a host is `mCanUseHTTP = false`** ("we must request the image from the provided host sim"), and `getBakedTextureImage` makes one for every baked texture when there is no server-bake URL. Falls back to UDP ("Falling back to UDP sim fetch") on a 404 (except terrain), on a failed request and on other HTTP errors | **Uses legacy whatever is offered**, for baked textures; falls back to UDP on failure |
| Kokua | `lltexturefetch.cpp`: the header comment still says UDP; the code has no `LOAD_FROM_SIMULATOR`, no `mCanUseNET`, no `RequestImage` | HTTP through `ViewerAsset` only | **none** (HTTP only) |

Result: Firestorm and Cool VL Viewer, the two targets, both fetch what Halcyon's clients (legacy baking) need over UDP, so **the UDP texture path stays, for baked textures only (owner decision, 2026-11-22)**.
Aperture serves every other texture, and both viewers ask it for them first, so a `RequestImage` for anything else gains nothing from the region: a 404 from Aperture means the store lacks the texture, and the region reads the same store.

**The rule.** A `RequestImage` block is served (queued in the image send queue, as before) only when its image ID is a **servable bake** of the scene. Any other ID is answered with `ImageNotInDatabase` at once, with **no
store lookup** and nothing queued. A cancel (discard -1, priority 0) of an ID that is not queued is dropped silently, as before. The block's `Type` field is the viewer's to set and is ignored. A servable bake is any of:

1. an ID in one of the eleven bake slots (`AvatarAppearance.BAKE_INDICES`, bakes on mesh included) of the **current appearance of any presence in the scene**, root or child, bots included. This covers every bake a viewer learns from an
   `AvatarAppearance` message, because the region sends those from the same appearance. It is read when the request arrives: there is no cache to invalidate (`Scene.IsServableBake`);
2. an ID that an agent now in the scene **uploaded** through `UploadBakedTexture` (`BakeUploads`): Firestorm asks for its own new bake as soon as the upload answers (`LLVOAvatarSelf::setNewBakedTexture`), possibly before the
   `AgentSetAppearance` that puts the ID in its appearance reaches the region. The last 22 per agent (two per slot), first in first out, dropped when the agent's presence leaves the scene; no timer;
3. an ID that the **bake cache** named to an agent now in the scene (`AgentCachedTextureResponse`; the last 22 per agent, dropped with the presence). This third rule is not in the owner's decision text; it was added while building it,
   and the owner is asked to confirm it. The viewer acts on a cache answer at once (`LLAgent::processAgentCachedTextureResponse`, `LLVOAvatarSelf::setCachedBakedTexture`), and the cache is by hash for the whole grid, so the ID can be an
   older bake of the viewer's own, or another agent's, that is in no appearance yet; a refusal would leave that bake missing for the rest of the session (below).

The region logs at Debug, once per circuit, the first time it refuses a request (`NonBakeImageNotice`); it does not log or count per request. The metric that counted blocked requests (`halcyon.region.texture.blocked_requests`) is gone:
only the dead texture-download module ever recorded it, so it always read zero (that module is deleted too: `RequestImage` never raised the event it listened to).

**What the viewers do with an `ImageNotInDatabase`** (read 2026-11-22, same sources as above): it is final for the texture, not retried. Firestorm: `LLViewerTextureList::processImageNotInDatabase` calls
`LLViewerFetchedTexture::setIsMissingAsset`, which deletes the fetch request, and `LLViewerFetchedTexture::updateFetch` makes no request while the flag is set (the flag is cleared only by the viewer's own texture refresh,
`clearFetchedResults`, and for server bakes). Cool VL Viewer: the same handler and `setIsMissingAsset`; `LLViewerFetchedTexture::updateFetch` and `calcDecodePriority` skip a missing asset, and only `forceRefetch`, which its menus and
preview floaters call on a user's action, clears it. So a refusal costs one packet and a viewer does not loop on it. It also means the rule must not refuse a bake in the lag between a viewer learning an ID and the region knowing it: hence rules 2 and 3.

**Does any target viewer ask over UDP for something that is not a bake while HTTP works? No** (read 2026-11-22). A texture is fetched over UDP only when `mCanUseHTTP` is false or HTTP failed. Firestorm sets it false only for
`FTT_HOST_BAKE` (the `LLViewerFetchedTexture` constructor that takes a host; the only callers of the host form are `LLVOAvatar::getBakedTextureImage` and `LLVOAvatarSelf::setNewBakedTexture`); Cool VL Viewer sets it false
for a texture made with a host (the same two avatar functions are the callers that pass one). Terrain and the sculpt map are ordinary default-type fetches through `ViewerAsset`; a map tile is fetched by URL from the map server
(`FTT_MAP_TILE`; `mCanUseNET` is false when the worker has a URL); the agent's profile picture is an ordinary texture. They come back to UDP only after an HTTP failure (Firestorm on a 404, Cool VL Viewer on a 404 other than terrain's, on a failed
request or on another HTTP error), which now ends in `ImageNotInDatabase`, as a missing asset would have.

**What a resident sees.** With the viewers' defaults, nothing changes: bakes arrive over UDP and everything else over `ViewerAsset`. A resident who switches off `ImagePipelineUseHTTP` (the setting has that name in both Firestorm and Cool VL Viewer: `LLTextureFetchWorker::doWork` reads it) gets **no scene textures**: the viewer asks for them over UDP and is told "not in database", so surfaces stay grey until HTTP textures are on again. Avatars' bakes still load. A viewer that is told a bake is missing
(a gap in the rule) shows that avatar's body as the default grey until the texture is refreshed.

Kokua never asks over UDP: it has no code for it.

## 2. UDP asset transfers

| Viewer | Where it decides | Condition and fallback | Verdict |
| --- | --- | --- | --- |
| Firestorm | `LLViewerAssetStorage::_queueDataRequest` always queues HTTP; `assetRequestCoro` waits for the agent region's capabilities (`capsRecvForRegion`; a 5-minute timeout fails the request) and **then** starts a UDP transfer ("[UDP Assets]") only if `mViewerAssetUrl` is empty and the grid is not Second Life, so its check is not made before the capabilities are known; a failed HTTP request is not retried over UDP | `ViewerAsset` from the agent region's capabilities | **Only falls back when absent** (after the wait) |
| Cool VL Viewer | `LLViewerAssetStorage::queueDataRequest`: `queueHttpRequest` when `gIsInSecondLife` or (`UseViewerAssetCap` and `LLAgent::hasRegionCapability("ViewerAsset")`), else `queueUdpRequest` ("Legacy, UDP fetch, for OpenSim"). **The test runs when the request is queued**, and the capability string is empty until the agent region's capabilities have been received (`LLAgent::hasRegionCapability` reads the region's capability map; `LLViewerAssetStorage::checkForTimeouts` waits for `capabilitiesReceived()` for the requests it holds, and says why: "terrain assets" of the agent region on login), so **a request queued before the capabilities arrive goes over UDP**; a failed HTTP request has "*TODO: implement UDP fallback path*", so none | `ViewerAsset`, with a setting that is on by default | **Only falls back when absent or not yet received** (or the setting is switched off) |
| Kokua | `LLViewerAssetStorage::assetRequestCoro`: no `ViewerAsset` URL fails the request; no UDP code | `ViewerAsset` only | **none** |

**Decision: the transfer of an asset by ID (source type 2) is retired, with no exception (owner decision, 2026-11-22: Aperture is mandatory).** Every agent the region admits has `ViewerAsset`: a region whose Aperture does not answer at login refuses the agent with the fixed reason "This grid's asset service is unavailable. Please try again later." (`AssetCapsModule` sets `Caps.RefusalReason`; `CapabilitiesModule.CreateCaps` throws `CapsRefusedException`; `Scene.NewUserConnection` and `NewUserLogin` refuse the agent like a full region), so there is no session in which a viewer would have to fall back to UDP for want of the capability. A source type 2 request is therefore always answered with the transfer error a missing asset gets (`TransferInfo` status -2), so a viewer that asks is told no and does not wait. An earlier version of this page kept a narrow exception for an agent whose capabilities lacked `ViewerAsset` (`UdpAssetFallback`, with a rate limit); it, and the class, are deleted.

**A viewer that decides UDP before it has its capabilities is not worked around (owner decision, 2026-11-22).** Cool VL Viewer, on a grid that looks like OpenSim, is such a viewer: `LLViewerAssetStorage::queueDataRequest` routes by whether `ViewerAsset` is known at the moment the request is queued, so a request queued before the capabilities arrive (the terrain assets of the agent region, wearables, at login) goes over UDP, and a failed request is not retried over HTTP (`LLViewerAssetStorage::checkForTimeouts` holds the requests it can, for the capabilities). Halcyon answers it "unknown asset" like every other request for an asset by ID, and does not serve it: the region does not carry a workaround for another viewer's behaviour, and the viewer is the place to handle a request it sent before it knew how to send it. What a resident may see is some early assets (terrain assets, wearables) missing on a first login in Cool VL Viewer, with a fresh cache, until they are requested again. An earlier change (the review of brief 19) served an agent that had not yet fetched its seed capability, for up to 60 seconds; it is removed.

**Kept, with the same three viewers as the evidence.** `LLAssetStorage::getInvItemAsset` (`llmessage/llassetstorage.cpp`) sends `TransferRequest` with source type 3, and
`getEstateAsset` with source type 4; neither has an HTTP form. Their callers: script editor and compile queue (`llpreviewscript.cpp`, `llcompilequeue.cpp`/`llfloaterscriptqueue.cpp`),
notecard preview (`llpreviewnotecard.cpp`), the covenant (`process_covenant_reply` in `llviewermessage.cpp`; the estate tab, `llfloaterregioninfo.cpp`), Firestorm's exporter and
animation overrider (`fsfloaterexport.cpp`, `aoengine.cpp`). Present in Firestorm, Cool VL Viewer and Kokua alike. The region still checks each one (`LLClientView.HandleTransferRequest`).

## 3. UDP inventory requests

The AIS test of each viewer: Firestorm `AISAPI::isAvailable()` (`llaisapi.cpp`: setting `FSUseAis3Api` or Second Life, and the region has `InventoryAPIv3`); Cool VL Viewer
`AISAPI::isAvailable()` (setting `UseAISForInventory` and the region has `InventoryAPIv3`; for links `AISAPI::isAvailable(gIsInSecondLife && use_ais)`, which on a third-party
grid is the same test); Kokua `AISAPI::isAvailable()` (the region has `InventoryAPIv3`).

| Message | Firestorm | Cool VL Viewer | Kokua | Decision |
| --- | --- | --- | --- | --- |
| `FetchInventoryDescendents` | `LLViewerInventoryCategory::fetch`: HTTP or AIS when either is present, UDP only in the `else`; the deprecated UDP loop of `LLInventoryModelBackgroundFetch::backgroundFetch` runs only `#ifdef OPENSIM` and when `use_http_inventory()` is false (setting `UseHTTPInventory`). **Only falls back when absent** | no message in the source. **none** | no message in the source. **none** | RETIRED |
| `FetchInventory` | `fetch_items_from_llsd` (`llinventoryobserver.cpp`) and `LLViewerInventoryItem::fetchFromServer`: the `FetchInventory2` URL first, the UDP message only when it is empty. **Only falls back when absent** | **none** | **none** | RETIRED |
| `UpdateInventoryItem` | `LLViewerInventoryItem::updateServer` and both `update_inventory_item`: `if (AISAPI::isAvailable())` AIS, `else` UDP ("[UDP-Msg]"). **Only falls back when absent** | the same three functions' counterparts, `AISAPI::isAvailable()` then UDP. **Only falls back when absent** | **none** | RETIRED |
| `UpdateInventoryFolder` | `LLViewerInventoryCategory::updateServer`, `changeType`, `update_inventory_category`: AIS, else UDP. **Only falls back when absent** | `LLViewerInventoryCategory::updateServer`, `update_inventory_category`: AIS, else UDP. **Only falls back when absent** | **none** | RETIRED |
| `RemoveInventoryItem` | `remove_inventory_item`: AIS, else (`#ifdef OPENSIM`, no cap) UDP. **Only falls back when absent** | `remove_inventory_item`: AIS, else UDP. **Only falls back when absent** | **none** | RETIRED |
| `RemoveInventoryFolder` | `remove_inventory_category`: AIS, else UDP (purging the children first). **Only falls back when absent** | `remove_inventory_category`: AIS, else UDP. **Only falls back when absent** | **none** | RETIRED |
| `PurgeInventoryDescendents` | `purge_descendents_of`: AIS, else (`#ifdef OPENSIM`) UDP. **Only falls back when absent** | `purge_descendents_of`: AIS, else UDP. **Only falls back when absent** | **none** | RETIRED |
| `LinkInventoryItem` | `link_inventory_array`: `if (AISAPI::isAvailable())` `AISAPI::CreateInventory`, `else` one UDP message per link. **Only falls back when absent** | `do_link_objects`: AIS, else UDP. **Only falls back when absent** | `link_inventory_item` exists and **nothing calls it** (links go through `link_inventory_array`, AIS only). **none** | RETIRED |
| `RemoveInventoryObjects` | no message | no message | no message | RETIRED (nothing sends it) |
| `CreateInventoryFolder` | no message (current Firestorm never sends it) | `LLInventoryModel::createNewCategory` prefers the capability and falls back to `createCategoryUDP`, **but `createCategoryUDP` is also called directly**, in mainstream places: **`LLInventoryModel::findCategoryUUIDForType` (`llinventorymodel.cpp`) creates any missing system folder (Settings, Materials, Outfits and so on) over UDP with no AIS attempt** (it logs "Using legacy UDP messaging to create missing category"), **RLV calls it at two sites in `mkrlinterface.cpp`** (`RLInterface::moveToSharedSubFolder` and `RLInterface::addAttachmentPointName`), and the Lua automation function that creates a folder (`hbviewerautomation.cpp`) and the marketplace code (`llmarketplacefunctions.cpp`) call it too. **Uses legacy whatever is offered**, in those places | no message | **KEPT for all of 10.x** (owner decision, 2026-11-22). An earlier version of this page named only the Lua and marketplace callers and offered the message to the owner to drop; that was incomplete, and dropping it would stop Cool VL Viewer creating a system folder the account lacks |
| `CreateInventoryItem` | `create_inventory_item`: the AIS branch is inside `#ifdef USE_AIS_FOR_NC` ("not yet implemented within AIS3"), which is defined nowhere in the tree, so **always UDP** | `create_inventory_item`: always UDP, no AIS branch | `create_inventory_item`: the same `#ifdef USE_AIS_FOR_NC`, always UDP | **KEPT** |
| `MoveInventoryItem`, `MoveInventoryFolder` | `LLViewerInventoryItem::updateParentOnServer`, `LLViewerInventoryCategory::updateParentOnServer`, `move_inventory_item`, `LLInventoryModel::buildParentChildMap`, `LLInvFVBridge::removeBatchNoCheck` (the move to the Trash, `llinventorybridge.cpp`): no AIS reference in any. **Uses legacy whatever is offered** | the same functions: no AIS reference. **Uses legacy** | the same: no AIS reference. **Uses legacy** | **KEPT** |
| `CopyInventoryItem` | `copy_inventory_item`: no AIS branch. **Uses legacy** | `copy_inventory_item`: no AIS branch. **Uses legacy** | `copy_inventory_item`: no AIS branch. **Uses legacy** | **KEPT** |
| `BulkUpdateInventory`, `UpdateCreateInventoryItem`, `RemoveInventoryItem`/`Folder` notifications to a viewer, inventory offers in instant messages | server to viewer | | | **KEPT** |

A resident who switches Firestorm's `FSUseAis3Api` (or Cool VL Viewer's `UseAISForInventory`) off gets the UDP link and so loses outfit and current-outfit changes (they are dropped and do not persist), and with the five writers retired also loses every rename, removal, purge and permission change of an inventory item or folder: an accepted trade-off of the retirements, recorded in [upgrading.md](upgrading.md). A viewer that sends any of the nine retired messages anyway (the four above and the five writers below) gets one Debug line per type and, for a fetch or a write, one alert per circuit instead of the unhandled-packet warning (`RetiredPacketNotices`).

`LinkInventoryItem` is retired with its handler, so the handler's link-only rule (a recent security fix, [upgrading.md](upgrading.md)) has no UDP path left to apply to; the inventory
service's link request, which makes only links, is the one writer and keeps the same rule. The current-outfit sync of `AvatarFactoryModule` (`[AvatarFactory] EnableCOFSync`, off by default) was fed by
the retired link and remove messages, so it is removed with them.

**The five writers, retired in a second change (owner decision, 2026-11-22).** `UpdateInventoryItem`, `UpdateInventoryFolder`, `RemoveInventoryItem`, `RemoveInventoryFolder` and `PurgeInventoryDescendents` were held back from the first change for one reason: their handlers were the only entry points of the tests of the folder rules (`InventoryFolderRulesTests`), the write-failure handling (`InventoryWriteFailureHandlerTests`, `InventoryWriteFailureTests`) and the item-permission rules (`TransferPermissionsTests`, whose 14 updates went over UDP). The tests were moved first: what each pinned, whether it still exists through the service, the new test, and the mutant that proved it, are in [inventory/udp-writers-migration.md](inventory/udp-writers-migration.md). The result:

| What the handlers did | Where it is now |
| --- | --- |
| folder update (name, type, parent) through the folder rules | `PATCH /category/{id}` of the inventory service, the same `InventoryFolderRules` through `CheckedInventoryStorage.ModifyFolder` |
| folder removal and the purge of a folder's contents | `DELETE /category/{id}` and `DELETE /category/{id}/children`, the same remove and purge checks |
| item removal | `DELETE /item/{id}` |
| item update, with and without a transaction | `PATCH /item/{id}`, `InventoryItemRules.CheckUpdate`, and `hash_id` for the asset a UDP upload stored |
| the alert after a write the store did not complete, and the stored item sent back | the `503` with the fixed body, and the answer's item; the viewer refetches |
| a purge only of the trash, lost and found and what is under them | **not carried**: it was a limit of the legacy path, and viewers with AIS delete folders and items outside the trash on purpose (decision 1 of the migration page) |

Their handlers, events (`IClientAPI`, `LLClientView`, `MockClientAPI`, `BotClient`), the scene methods only they called (`Scene.HandleUpdateInventoryFolder`, `HandlePurgeInventoryDescendents`, `HandlePurgeInventoryFolder`, `UpdateInventoryItemAsset`) and the asset-transaction update that served the UDP item update (`AgentAssetTransactions.RequestUpdateInventoryItem`) are removed. `Scene.RemoveInventoryItem` stays: a no-copy item a prim took is removed through it.

Each message retired is one fewer path by which the region writes inventory beside the service ([security.md](security.md#legacy-viewer-paths-retired)).

## 4. Legacy Windlight: the `EnvironmentSettings` capability

| Viewer | Where it decides | Condition and fallback | Verdict |
| --- | --- | --- | --- |
| Firestorm | `LLEnvironment::requestParcel` (`llenvironment.cpp`): `if (!isExtendedEnvironmentEnabled())` then `LLEnvironmentRequest::initiate` (`llwlhandlers.cpp`), which reads the `EnvironmentSettings` capability; `isExtendedEnvironmentEnabled()` is "the region has `ExtEnvironment`"; the Windlight presets of `loadLegacyPresets` are the viewer's own files | legacy only without `ExtEnvironment` | **Only falls back when absent** |
| Cool VL Viewer | the same `LLEnvironment::requestParcel` and `LLEnvironmentRequest::doRequest`; its capability list has `EnvironmentSettings` compiled out ("deprecated, not used by this viewer"), so the request finds no URL and sets the default day | legacy only without `ExtEnvironment`, and then not even that | **Only falls back when absent** |
| Kokua | the same `LLEnvironment::requestParcel`; requests `EnvironmentSettings` | legacy only without `ExtEnvironment` | **Only falls back when absent** |

**Decision: the capability is retired**, the GET and POST handlers and their registration. **Kept on purpose:** the conversion of a region's old Windlight row to EEP
(`WindlightConverter`, run once at a region's first start, region database upgrade 2) and the old stored row, which the conversion reads; "a restored old backup still converts".
The cap's absence leaves a viewer with `ExtEnvironment`, which every target viewer uses.

## 5. The task inventory listing (`RequestTaskInventory` message, Xfer): kept, and so is the capability

| Viewer | Where it decides | Verdict |
| --- | --- | --- |
| Firestorm | `LLViewerObject::fetchInventoryFromServer`: the `RequestTaskInventory` capability when offered (`fetchInventoryFromCapCoro`), else the UDP message ("Using old task inventory path!") | **Only falls back when absent** |
| Cool VL Viewer | `LLViewerObject::fetchInventoryFromServer`: sends the UDP `RequestTaskInventory` message with **no test of the capability**; `processTaskInv` and the Xfer then read the file. It names neither `RequestTaskInventory` nor `CreateTaskInventoryItem` as a capability | **Uses legacy whatever is offered** |
| Kokua | `LLViewerObject::fetchInventoryFromServer`: the capability when offered, else UDP | **Only falls back when absent** |

Cool VL Viewer is a target and has no other path, so the `RequestTaskInventory` message, `ReplyTaskInventory`, the Xfer file and the messages that go with them
(`UpdateTaskInventory`, `RemoveTaskInventory`, `MoveTaskInventory`, `RezScript`; none has a capability replacement) **stay**. **The `RequestTaskInventory` capability stays beside the UDP listing** (owner decision, 2026-11-22): Firestorm and Kokua
use it when it is offered, and the owner's rule is that where an HTTP path and a UDP path both exist, HTTP is the one Halcyon prefers and invests in, and the UDP path stays only where a target viewer leaves no choice. Both stay for all of 10.x.

## What was kept, in one list

`RequestImage` and the image send queue, for baked textures only (item 1); `TransferRequest` for items in objects and agent inventory and for the covenant (2b), and for an asset by ID as the narrow fallback above (2a); `CreateInventoryFolder`, `CreateInventoryItem`,
`MoveInventoryItem`, `MoveInventoryFolder`, `CopyInventoryItem` and every server-to-viewer inventory message (item 3); the legacy Windlight conversion and the old stored row (4); the task
inventory listing, Xfer and the task inventory messages, with the `RequestTaskInventory` capability beside them (5). Whether a kept path can go later is a question about a viewer, not about Halcyon: it needs Cool VL Viewer (items 1, 3 `CreateInventoryFolder`, 5)
and Firestorm (items 1, 2b, 3) to change what they send, and each of those answers is above with the function that decides it.
