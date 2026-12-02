# What a new account's inventory holds

A new account (made by `POST /v1/users`, the console's `create user` and `ensure user` (the Compose test account), or `halcyon-admin grid init`'s first
administrator) is given, once, its starting inventory and a default outfit. Without the outfit a viewer shows a cloud until the resident wears something, and a
grid that does not run a website toolkit has nothing else that dresses a new account.

## The inventory

The 21 folders of `InventorySkeleton`: the root, `My Inventory`, and under it the 14 original folders (Animations, Body Parts, Calling Cards, Clothing, Gestures,
Landmarks, Lost And Found, Notecards, Objects, Photo Album, Scripts, Sounds, Textures, Trash) and the six the viewer asks for by type (Favorites, Current Outfit,
My Outfits, Received Items, Settings, Materials). They are made by `UserProfileManager.AddUser`, the one place every way of making an account arrives at
(`grid init` has its own copy of the account's row and calls the same outfit code).

## The default outfit

Right after the folders exist, `DefaultOutfit.Apply` (`src/Halcyon.Framework/Data/DefaultOutfit.cs`) dresses the account:

1. **The items.** Each wearable of the outfit's library folder is copied into the account's **Body Parts** (asset type 13) or **Clothing** (asset type 5) folder: a new
   item id, the library item's asset, the library item's creator (kept), the account as owner, and permissions of copy, modify and transfer (and move) for the owner
   **at most as much as the library item allows**; nothing for group or everyone. The item's flags carry its wearable type, as an inventory wearable's flags do.
2. **The links.** A link (asset type 24, whose asset id is the worn item's id) to each item in **Current Outfit**, and a folder named like the library folder (type
   Outfit) in **My Outfits** with its own links to the same items: what a current viewer reads to know what the avatar wears.
3. **The appearance.** The stored appearance (`avatarappearance`) with those wearables (item id and asset id each), serial 1. The login hands it to the region, which sends the
   viewer its wearables; the viewer bakes the avatar as it does for any account whose appearance it did not make yet.

Nothing is written to any other table, and there is no schema change.

### Which outfit

`[Library] default_outfit` in the user server's `Halcyon.toml` ([configuration.md](../configuration.md#library)) is the path of a library folder below the library root:

| Setting | Meaning |
| --- | --- |
| not set | `Initial Outfits/Default`, the folder the shipped library has |
| `default_outfit = ""` | no outfit: new accounts start with the empty appearance, as accounts did before |
| `default_outfit = "Initial Outfits/Something"` | that folder (1 to 4 folder names separated by `/`; anything else stops start-up naming the key) |

`grid init` reads the same setting from `HALCYON__LIBRARY__DEFAULT_OUTFIT` (and the library from `HALCYON__LIBRARY__LIBRARIESXMLFILE`, by default `./inventory/Libraries.xml` or the
one beside the tool).

### The shipped outfit, and how to tune it

`Initial Outfits/Default` holds **six wearables made by this repository**: a shape (about 1.72 m tall, an average build, androgynous), a skin (a neutral light-tan tone, no body paint), short dark-brown hair,
brown eyes, and a plain blue shirt and slate trousers whose two 512 x 512 textures (cloth weave, ribbed collar and cuffs, topstitched hem and waistband) are drawn by code. Nothing in it is downloaded or taken from anyone else.
It is **generated from one parameter file**, `deploy/starter-outfit/outfit.toml`, which names every visual parameter with its range and chosen value and holds the clothes' colours: edit it, run

```sh
mise run starter-outfit:build
```

and commit what it rewrites (`bin/assets/StarterOutfitAssetSet`, the library items file; a unit test fails when they do not match the parameter file). [../starter-outfit.md](../starter-outfit.md) says how each part was
chosen, how the height is computed (and how far to trust that), which parameters to try first, and what only a viewer can check. The older basic starter assets in `BodyPartsAssetSet` and `ClothingAssetSet` are
no longer worn by anyone; they stay in the tree.

### What makes a folder an outfit

The library is data (`bin/inventory/Libraries.xml` names the files; [bin/inventory/README.txt](../../bin/inventory/README.txt)); an outfit is a folder of it and the assets its items
name, so adding another outfit, or replacing the shipped one, is dropping files in place and changing no code:

- **The folders** are in a folders file (the shipped ones: `bin/inventory/InitialOutfitsLibrary/InitialOutfitsLibraryFolders.xml`): `Initial Outfits` under the library root, and
  `Default` under it. The outfit folder and its **direct subfolders** are read (two levels; deeper folders are not).
- **Each item** is in the library's items file (`InitialOutfitsLibraryItems.xml`) with `inventoryType` 18 (wearable), `assetType` 13 (a body part) or 5 (clothing), an `assetID`, and
  **`flags`: the wearable type**: 0 shape, 1 skin, 2 hair, 3 eyes, 4 shirt, 5 pants, 6 shoes, 7 socks, 8 jacket, 9 gloves, 10 undershirt, 11 underpants, 12 skirt, 13 alpha, 14 tattoo,
  15 physics. Optional `basePermissions`, `currentPermissions` and `nextPermissions` (numbers) say less than copy, modify and transfer.
- **The assets** are wearable assets (the viewer's text wearable format, `LLWearable version 22`, as in `bin/assets/BodyPartsAssetSet/base_skin.dat`) listed in an asset set
  (`bin/assets/<Set>/<Set>.xml`, named in `AssetSets.xml`): the first region to start against an empty asset store loads them.
- **The rules**: at most **32 items** (a folder with more is refused with a message); one item of each wearable type; a **shape, skin, hair and eyes are required**; every item names an asset.
  A library id never changes once a grid stored it (the library ids test pins them), so a new outfit gets new ids.

### When it cannot be applied

Always soft: the account is created, with its inventory and an empty appearance as before, and **one warning in the log names `[Library] default_outfit`** (and, for `grid init`, the first
administrator's step says the same). The cases: the library folder is not there or the library files could not be read; the folder is empty, has too many items, holds an item that is not a
wearable or names no asset, holds two wearables of one type or lacks a required one; the inventory store refused a write (what was written stays: **nothing is ever deleted**, and the
appearance is not written); the appearance could not be stored.

A write that fails midway leaves a half-dressed account, because every item and folder is written on its own. The one warning says exactly what state was left, in counts and never
names: "the account was created; 3 of 6 items copied, 0 COF links written, no appearance row". **A half-dressed account stays as it is: nothing is deleted and a retry is not attempted.**
(A retry would be stopped anyway: any item in Current Outfit counts as dressed, see below.) The account's owner can wear and save an outfit as for any account, and an operator can
remove the stray items with any inventory tool.

The user server holds no asset connection, so it **does not check that an asset exists** in the asset store: an item whose asset is in no asset set shows the viewer a wearable it cannot
fetch. Keep the outfit's assets in an asset set.

### Accounts the outfit does not reach

The outfit is applied by `UserProfileManager.AddUser` and nowhere else, so an account made another way is not dressed:

- an account whose row is written straight into the `users` table by something other than Halcyon (a website toolkit's sign-up, a SQL script) has no inventory and no appearance until its first login builds
  the inventory, and then it is undressed;
- an account whose inventory skeleton failed when it was made, and which the first login rebuilds (`InventoryAccountMaintenance.RepairRoot`), is rebuilt without the outfit.

Such an account starts with the empty appearance, as accounts did before; its owner wears something, or an operator moves the items in with an inventory tool.

### Once, and never to an existing account

An account that already has an appearance or any item in its Current Outfit folder is left as it is, so a second apply adds nothing; and nothing runs for accounts that exist: there is
no retroactive dressing (an account made before this keeps the empty appearance until its owner wears something).

## What the viewer does with `cof_version` (Documented for Firestorm 7.2.5)

The login response carries `cof_version` (the avatar's appearance serial: 1 for a dressed new account) while the Current Outfit folder has a version of its own (7 as shipped, after the default outfit's links are
written). The question is whether a viewer compares the two and whether a mismatch could leave a new account a cloud or empty. **Documented for Firestorm 7.2.5** (tag `Firestorm_Release_7.2.5.81788`, the release the
owner runs), read in the source and **unchanged on master 26.4.0**; nothing was run, and only Firestorm was read (no other viewer).

**Verdict: no. Firestorm 7.2.5 never reads the login response's `cof_version`, so no value of it can cause a cloud, and our 1 against 7 is compared with nothing.** No file in the viewer reads that key from the login
response (`process_login_success_response` in `llstartup.cpp` reads `inventory-root`, `login-flags`, `inventory-skeleton` and the rest, not this one). The name `cof_version` appears in the viewer only as a field of the
request that asks a **server-side baking** service to rebuild the avatar (`LLAppearanceMgr::serverAppearanceUpdateCoro`), which returns at once for a region whose `RegionProtocols` lacks the central-bake bit
(`getCentralBakeVersion() == 0`; Halcyon sends `RegionProtocols.None`), and in the stale-appearance check of `LLVOAvatar::processAvatarAppearance`, which runs only for an `AppearanceVersion` above 0 (Halcyon sends 0).

**What the viewer does instead, in order** (an OpenSim-capable build on a grid that is not Second Life; `#ifdef OPENSIM` branches in `llagentwearables.cpp` and `llstartup.cpp`):

1. **The login flags.** `ever_logged_in` sets `gAgent.setFirstLogin(flag == "N")`. Halcyon always sends `"Y"` (`LoginResponse`), so a new account takes the same "not the first login" path as an old one, and the
   first-login route that wears an `initial-outfit` from the library (`LLStartUp::loadInitialOutfit`) is never used (Halcyon sends no `initial-outfit`).
2. **The version comparison that does exist is in the inventory cache, and it is per folder, from the skeleton, not from `cof_version`.** `LLInventoryModel::loadSkeleton` takes each folder's `version` from the
   login's `inventory-skeleton`; where the viewer has a cache file, a folder whose cached version equals the skeleton's keeps its cached contents, and any other folder (the Current Outfit folder included) has its
   version set to unknown so it is fetched again. **A new account has no cache file: every folder starts unknown.** A later login keeps the cached Current Outfit folder only if the version the viewer last saw equals
   the skeleton's, which it does when the server has told the truth about every change.
3. **Fetching the Current Outfit folder.** After the skeleton, `LLAppearanceMgr::initCOFID` finds the folder, and in the "precache" step (`idle_startup`, `STATE_PRECACHE`) the viewer marks the outfit chosen and
   calls `callAfterCOFFetch(set_flags_and_update_appearance)`. **With the inventory capability (AISv3, which Halcyon offers when its inventory service runs) the folder is always fetched from the server**
   (`LLInventoryModelBackgroundFetch::fetchCOF`, `AISAPI::FetchCOF`, `GET /category/current/links`; the viewer's comment: "for reliability assume that we have no relevant cache"), so a cached copy is never
   trusted for the outfit. Without AIS it fetches by `FetchInventoryDescendents2` only when the folder is not complete (`LLInventoryFetchDescendentsObserver::isCategoryComplete`: version unknown, or the viewer's
   count of descendents differs from the folder's `descendents`).
4. **The wearables message, in parallel.** When the avatar object exists, `LLAgentWearables::setAvatarObject` sends `AgentWearablesRequest`; the region answers `AgentWearablesUpdate` (the account's stored
   wearables) and `processAgentInitialWearablesUpdate` starts `LLInitialWearablesFetch` on the Current Outfit folder: **if the folder holds wearable links, the viewer wears from it; if it holds none, the viewer
   builds the links from the message's wearables** (`processContents`, `processWearablesMessage`). The message needs the four body parts (it is ignored with fewer).
5. **Wearing.** `LLAppearanceMgr::updateAppearanceFromCOF(true, true)` gathers the links in the folder, resolves each to its item, fetches the wearable assets and wears them (`LLWearableHoldingPattern`). It may
   write to the folder first (the ordering text in the descriptions of the clothing links, `updateClothingOrderingInfo`), so the folder's version can move at the first login; that is normal, and every write must
   raise the version the server reports.
6. **What the version is used for afterwards.** `LLAppearanceMgr::getCOFVersion` is the folder's version in the viewer's inventory. It is read by the server-side-bake request (above), by the attachment manager
   (it waits until the version is known, that is, until the folder has loaded), and by a statistics notifier; none compares it with the login. The AIS update code adopts a version from a response only when it is
   higher than the viewer's own (FIRE-33455), so **a folder's version must never go down**.
7. **AgentSetAppearance does not use it.** On a region without central baking `LLAgent::sendAgentSetAppearance` sends the appearance after the wearables load and the cached-texture query has answered, with
   `SerialNum` from the viewer's own counter, **incremented before each send, so the first is 1** (the viewer's comment: "always start by sending 1. This resets the server's count"), whatever the login said. The
   region stores the serial it is given and does not reject an equal or lower one (`ScenePresence.SetAppearance`). For its own avatar the viewer ignores the region's `AvatarAppearance` once its first texture-entry
   message has come, when `AppearanceVersion` is 0.

**Answer for the shipped values (login `cof_version` 1, Current Outfit folder version 7):** a 7.2.5 viewer ignores the 1. A new account has no cache, so it fetches the folder (and with AIS fetches it every
login). A later login keeps a cached copy only when its version equals the skeleton's 7 (or whatever the folder has become), and wears from the fetched copy anyway. **A new dressed account shows an avatar, not a
cloud, so far as the code goes**, if: the folder's links resolve to items the account owns, the shape, skin, hair and eyes assets can be fetched (a missing one of those four leaves the avatar a cloud, by the
viewer's own comment in `LLWearableHoldingPattern::checkMissingWearables` and `LLVOAvatarSelf::getHasMissingParts`; only a missing shirt, pants or skirt is replaced with a default), and, if the folder were empty, the
region's wearables message carries all four body parts. None of this has been seen in a running viewer: the checks that need one are listed in [../starter-outfit.md](../starter-outfit.md#what-the-tests-prove-and-what-needs-a-viewer).

**Recommendation (not implemented): change nothing on the server for this.** The field affects no behaviour of Firestorm 7.2.5. If the owner wants `cof_version` to mean what its name says, for viewers this record did
not read, the value would be the Current Outfit folder's version (the number the skeleton carries for that folder) rather than the appearance serial; that is a cosmetic change with no known effect, and the
appearance serial then goes only in `AgentWearablesUpdate`, where it already is.
