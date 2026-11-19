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
