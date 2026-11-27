# The starter outfit

The outfit a new account is dressed in ([inventory/new-accounts.md](inventory/new-accounts.md)) is **made by this repository, from one parameter file**: a shape, a skin, hair, eyes, a shirt and trousers, with
two textures drawn by code. Nothing in it is downloaded or taken from anyone else's assets. It is meant to look like an ordinary person rather than a cloud or the old default: about **1.72 m tall** with an
average build, **androgynous** (neither a male nor a female look), a neutral skin tone, short dark-brown hair, brown eyes, and a plain, actually textured blue shirt and slate trousers with cream collar and cuffs and
khaki stitching.

You change how it looks by editing [`deploy/starter-outfit/outfit.toml`](../deploy/starter-outfit/outfit.toml) and running one command; the generated files are checked in.

```sh
mise run starter-outfit:build   # rewrites the generated files and prints the shape's height
mise run starter-outfit:check   # writes nothing; exits 1 when the checked-in files differ from a regeneration
```

A unit test (`tests/Halcyon.StarterOutfit.Tests`, `TheCheckedInFilesAreWhatARegenerationWrites`) fails when you edit the parameter file and forget to commit the regenerated files, so the two cannot drift.

## What is written

| File | What it is |
| --- | --- |
| `bin/assets/StarterOutfitAssetSet/starter_shape.dat`, `starter_skin.dat`, `starter_hair.dat`, `starter_eyes.dat`, `starter_shirt.dat`, `starter_pants.dat` | The six wearables, in the viewer's text format (`LLWearable version 22`): name, permissions, type, every visual parameter's value, the texture ids |
| `bin/assets/StarterOutfitAssetSet/starter_shirt.jp2`, `starter_pants.jp2` | The two clothing textures, 512 x 512, JPEG 2000 as a bare codestream (the framework's one entry point, `Halcyon.Framework.J2K`) |
| `bin/assets/StarterOutfitAssetSet/StarterOutfitAssetSet.xml` | The asset set listing: id, name, type and file of each. `bin/assets/AssetSets.xml` names it, so the first region to start against an empty asset store loads it |
| `bin/inventory/InitialOutfitsLibrary/InitialOutfitsLibraryItems.xml` | The library items of `Initial Outfits/Default`: one per wearable, the wearable type in `flags`. The folders file next to it is written by hand and does not change |

The old starter assets (`BodyPartsAssetSet`, `ClothingAssetSet`, the stage 1 placeholder) stay in the tree for other uses and nothing wears them any more.

## The parameter file

Six sections hold the visual parameters of the six wearables, and three more hold what is not a parameter:

- **`[outfit]` `revision`** and **`[names]`**: the revision (below) and the six names the wearables have in an inventory.
- **`[shape]`, `[skin]`, `[hair]`, `[eyes]`, `[shirt]`, `[pants]`**: **every** visual parameter the standard avatar gives that wearable (169 in all), one line each, with a comment above it that
  gives its name, what its two ends look like, its range and its default. A key is the parameter's name from the avatar definition in lower case followed by its id (`height_33`, `torso_muscles_649`).
- **`[shirt_texture]`, `[pants_texture]`**: the colours (`#RRGGBB`) and the weave, trim and stitching numbers of the two textures.

The file is read strictly (`OutfitSettings`): a value outside its range, a key whose name does not belong to its id, a parameter of another wearable, a parameter that is missing, a setting that is not
one of the section's and a TOML syntax error are all refused with a message that names the section and the key, and nothing is written. The ranges are read from the avatar definition, not typed anywhere:
the definition files `avatar_lad.xml` and `avatar_skeleton.xml` that the LibreMetaverse package carries (`linden/character`, copied to the output directory of every project that references it). They are read
when the generator or its tests run and **nothing from them is copied into the outfit** (they are under a Creative Commons licence; the package ships its text). The tests check the ranges a second time against
the compiled `LibreMetaverse.VisualParams` table.

### Parameters to tweak first

| Key | What it does to the look |
| --- | --- |
| `height_33` | Overall height. One unit is about 120 mm. The tool prints the result |
| `male_80` | 0 is the female shape, 1 the male shape, 0.5 half way. Moves the skeleton (a full male is 85 mm taller than a full female) and the body and face morphs |
| `body_fat_637` | The build: 0 is slim, 1 heavy. 0.2 is an average adult |
| `breast_size_105`, `torso_muscles_649`/`_678`, `leg_muscles_652`, `butt_size_795` | The remaining gender signals: kept low and middle |
| `pigment_111` | Skin tone: 0 pale, 0.33 light tan, 0.67 brown, 1 dark |
| `rosy_complexion_116`, `lip_pinkness_117`, `red_skin_110` | How lively the skin is: cheeks, lips, ruddiness |
| `blonde_hair_114` | Hair colour: 0 black, 0.3 to 0.4 dark brown, 0.5 brown, 1 blonde |
| `eye_color_99`, `eye_lightness_98` | Iris colour (0 dark brown, 0.14 hazel, 0.29 green, 0.43 blue-grey) and how light it is |
| `hair_front_133`, `hair_sides_134`, `hair_back_135`, `front_fringe_130` | Length of the hair in front, at the sides, at the back and of the fringe |
| `sleeve_length_800`, `shirt_bottom_801`, `pants_length_815`, `waist_height_814` | Where the garments end; the cuff, hem and waistband trim follows them |
| `[shirt_texture] main`, `trim`; `[pants_texture] main`, `stitch` | The colours of the clothes |

## The shape and its height

The viewer shows an avatar's height in the shape editor; it computes it from the skeleton, not from a slider. The generator does the same sum, so that the height is a number you can read before you look at the avatar.

**The formula** (`AvatarModel.BodyHeight`). Each of the ten bones the sum uses (pelvis, hip, knee, ankle, foot, torso, chest, neck, head, skull) has a position and a scale in the skeleton file (`avatar_skeleton.xml`). Every visual parameter that touches a bone adds
`weight * delta` to its scale (and, for a few, to its position); the definition (`avatar_lad.xml`) lists those deltas, and a few parameters (male, head size, ...) are *drivers* that set other
parameters through a mapping that the definition also lists. The height is then the viewer's own sum (`LLAvatarAppearance::computeBodySize`):

```text
pelvisToFoot = hip.z * pelvis.scale.z - knee.z * hip.scale.z - ankle.z * knee.scale.z - foot.z * ankle.scale.z
height       = pelvisToFoot + sqrt(2) * skull.z * head.scale.z + head.z * neck.scale.z
             + neck.z * chest.scale.z + chest.z * torso.scale.z + torso.z * pelvis.scale.z
```

where `x.z` is the bone's height in its parent and `x.scale.z` its scale (the sqrt(2) is the viewer's correction to reach the top of the head). At the shipped values: pelvis to foot 0.993 m, the upper body and head
0.726 m, **1.719 m**.

**Where it comes from, and how far to trust it.** The skeleton numbers, the parameter ranges, the deltas and the drivers are read from the files above, and the tests pin them (the default avatar
comes out at 1.6885 m; one unit of height is 0.1202 m, which can be derived by hand from the skeleton: `0.491*0.1 + 0.468*0.1 + 0.076*0.02 + 0.251*0.05 + 0.205*0.05`). **The formula itself was
written from memory and has since been checked against the viewer's source: *Documented for Firestorm 7.2.5* (`LLAvatarAppearance::computeBodySize`, `llappearance/llavatarappearance.cpp`; the pelvis-to-foot
term, the sqrt(2) on the skull and the four scaled terms are as above), unchanged on master 26.4.0.** The structure is also confirmed by the pelvis-to-foot number coming out at about a metre, the default avatar
at about 1.7 m and a full male 85 mm above a full female, which are the right sizes. What the source does not tell is the skeleton and parameter data the sum is fed, which come from the files above; if the
viewer's shape editor shows a height that differs from this tool's by a few centimetres, trust the viewer and move `height_33` (120 mm a unit). The viewer's hover adjustment is added separately and is zero here. The design target is 1.70 to 1.75 m; the test bound is 1.65 to 1.80 m.

**Androgynous** is defined by the tests (`ShapeTests`), so that tuning cannot quietly leave it: the male parameter between 0.4 and 0.6; breast size at most 0.35 (range 0 to 1, default 0.5), breast
buoyancy and cleavage near zero; no male package or pectoral parameters; body fat 0.1 to 0.35; muscles 0.3 to 0.55; shoulders between -0.8 and 0 (the default is -0.5), hip width within 0.5 of
neutral. Proportions stay near the defaults (head size, leg, arm, neck and torso length). **The viewer calls an avatar male when the male parameter is above 0.5** (*Documented for Firestorm 7.2.5*: `getVisualParamWeight("male") > 0.5f` in `llvoavatar.cpp`, unchanged on master), so at 0.5 it uses the female-only
parameters (breast size and so on) at their set values, which is why they are set low; the male-only ones (pectorals, package) are inactive and kept at zero anyway.

The face is the definition's default face. The old placeholder skin painted "female body" textures over the body; this one paints nothing.

## The skin, hair and eyes

- **Skin.** The skin has no body paint: its three texture slots (0 head, 5 upper body, 6 lower body) all name the viewer's own invisible texture, `3a367d1c-bef1-6d43-7595-e88c1e3aadb3`, which is in the shipped
  texture asset set (a clear image), so nothing should be painted over the tone and the viewer should use its plain skin layers (check 5 below). The tone is the *Pigment* ramp: four colours at 0, 1/3, 2/3 and 1 (pale pink-white 252,215,200; light tan
  240,177,112; brown 90,40,16; very dark 29,9,6) blended linearly. The shipped 0.33 is the light tan, a little warmed by the small *Red Skin*, *Rosy Complexion* and *Lip Pinkness*; makeup is off.
- **Hair.** A short cut: the front, side, back and fringe lengths low (0.2 to 0.35), the volume middling. The colour is *Blonde Hair* at 0.35 on a ramp of eleven colours from black through
  browns to blonde (0.3 is 45,21,11, 0.4 is 78,39,11): a natural dark brown. The texture is the shipped default hair texture, `7ca39b4c-bd19-4699-aff7-f93fd03d3e7b`.
- **Eyes.** *Eye Color* at 0.11 on a ramp of fifteen colours (0 is 50,25,5, 0.07 is 109,55,15, 0.14 is 150,93,49), a natural hazel-brown. The texture is the shipped default iris, `6522e74d-1660-4e7f-b601-6f48c1659a77`.

The texture slot numbers are the viewer's: 0 head body paint, 1 shirt, 2 trousers, 3 iris, 4 hair, 5 upper body paint, 6 lower body paint.

## The clothes

Both textures are 512 x 512, fully opaque (a hole in a clothing layer would show the skin through; the tests check the alpha), and a pure function of the settings and the garment's parameters: no random
generator (value noise from an integer hash), no clock, so a regeneration writes the same bytes.

- **The shirt** is on the standard upper body layout: the torso's front on the left half and its back on the right, the neck openings at the top (centres at x 130 and 389), the arms as two strips along the
  bottom (rows 312 to 398 and 398 to 512, shoulder at the left end). Plain weave in the main colour (threads over and under in a checkerboard of rounded crowns, `weave_period` pixels a thread pair),
  a slow uneven shade (`slub`) and thread-to-thread variation; a knitted ribbed collar band round both necks and a cuff band on each arm in the trim colour; a double stitch line and a slightly darker fold at the hem
  and at each cuff seam.
- **The trousers** are on the lower body layout: the legs run from row 48 down, ending at column 440 (the feet are beyond). Twill (diagonal ribs) in the main colour, a waistband with topstitching along both
  edges, and a double topstitched hem in the stitch colour.
- **The trim follows the parameters.** The viewer cuts a garment where a length mask passes the parameter's setting, so the sleeve length (`sleeve_length_800`), shirt length (`shirt_bottom_801`),
  collars (`collar_front_802`, `collar_back_781`), trouser length (`pants_length_815`) and waist height (`waist_height_814`) decide where the cuffs, hem, collar and waistband are *in the texture*. The tables that map a parameter to
  a row or a column (`ClothingTextures`) were measured on the standard template's masks. **That is the part that only a viewer can confirm** (below). The tint parameters of both garments are 1, 1, 1, so the
  texture's colours are shown as they are; colour the clothes in `[shirt_texture]` and `[pants_texture]`, not with the tint.
- **Not done**: shoes and underwear (the dressing code takes them as further items; adding them is a pair of wearables, a pair of textures and two library entries, and changes the counts in the tests that count an outfit's items: 6
  wearables, 12 links, 22 folders, 18 items); vertical seams and pockets (their place on the layout needs a viewer to find); a shirt or trousers alpha.

The two textures are encoded lossy (the framework's one entry point at its default rate, a bare codestream in the layout a viewer decodes: LRCP, 5 levels, 64 by 64 blocks, 5 layers, [docs/aperture/api.md](aperture/api.md#the-jpeg-2000-layout-a-viewer-reads); 39 and 66 KB; they were JP2 files, which a viewer cannot decode, until revision 2) and the bytes can depend on the JPEG 2000 encoder (CoreJ2K, pinned in `Directory.Packages.props`) and on the
platform's floating-point library. So the "checked in equals a regeneration" checks (the unit test and `starter-outfit:check`) compare the textures by their **decoded pixels** (the same size, no channel more than
4 levels of 255 apart, mean difference at most 0.25: rounding noise of the coder passes, any change of a colour, a cut position or a weave number does not) and the text files byte for byte. A test that two
regenerations in one process write the same bytes keeps the generator deterministic. The text files must be checked out with LF line endings (a regeneration writes LF): `.gitattributes` pins the generated files
(`bin/assets/StarterOutfitAssetSet/`, `bin/inventory/InitialOutfitsLibrary/`, `deploy/starter-outfit/`) to `eol=lf` and the textures to binary, and a test fails with a message pointing there when a generated text file
holds a carriage return. If a clone made before that rule has CRLF files, run `git add --renormalize .` and check them out again.
The encoder prints a harmless `Specified bit-rate applies only on the codestream` warning.

## Identifiers, revision and existing grids

Every identifier is a name-based UUID (RFC 4122 version 5, SHA-1) of a name in the namespace `7a3c1b52-2d0e-4f6a-9b1c-5e8d0a4f3c21` (a random version 4 UUID chosen once for this tool), so a regeneration reproduces them:

- a **library item** id is `item:<slot>` (`item:shape`, ...), and never changes;
- an **asset** id is `asset:r<revision>:<slot>` (`asset:r1:shape`, `asset:r1:shirt_texture`, ...).

An asset store never replaces an asset it holds, so a grid that has stored revision 1 keeps revision 1's content whatever you change in the file afterwards. **If you change the content of a wearable or
a texture after a grid has loaded the outfit, raise `[outfit] revision`**: the asset ids change, the library items (whose ids do not) point at the new assets, and the library ids fixture
(`tests/Halcyon.Framework.Tests/Fixtures/library-and-asset-set-ids.txt`) needs the new asset lines (`HALCYON_UPDATE_LIBRARY_IDS=1 mise exec -- dotnet test tests/Halcyon.Framework.Tests --filter LibraryAndAssetSetIdsTests`).
Accounts already dressed keep the items (and the asset ids) they were given.

**The library owner change (ADR inventory/0005) changed the bytes of the six wearable `.dat` files without a revision bump**: their text names the library's new owner id as creator and owner, under the same asset ids. As above, an asset
store never replaces an asset it holds, so a grid that already loaded the outfit keeps the old text (the old id inside) and a fresh grid gets the new. This is harmless (nothing parses a wearable's text for an owner) and needs no action; a
bump would only have given the same wearables new asset ids.

The default asset sets are stored by the first region to start against an asset store, and a marker file (`AssetSets.xml.loaded`, in `HALCYON_DATA_DIR` when that is set) names the sets stored, one per line. A start stores
the sets in `AssetSets.xml` that the marker does not name, so **a grid that has run before loads this set by itself at its first region start** (the marker an older version wrote is empty: every set is tried once and the
assets already held are kept, never replaced or deleted); a set that could not be stored in full is tried again at the next start. A new grid, and the Compose grids, start with an empty store and need nothing.

**The old default ids are not the outfit.** `AvatarWearable.DEFAULT_*` (`src/Halcyon.Framework/AvatarWearable.cs`) still name the old starter. Their item ids are not items in any inventory or library: they are
markers the region and the inventory server recognise by id ("Ruth's assets": no link is made to them, no asset is looked up for them), and only an avatar with no stored appearance carries them (an account on a grid
with `default_outfit = ""`, or one the outfit does not reach). They were left alone: a stored appearance holds them and must keep being recognised, and an id that names a real library item would be refused as a link target by
the same checks.

## What the tests prove, and what needs a viewer

`tests/Halcyon.StarterOutfit.Tests` proves, with no viewer: every parameter in the file is in the legal range of the avatar definition (and of LibreMetaverse's table) and none is missing; the computed height is
within 1.65 to 1.80 m and the gender parameters are neutral; every wearable parses back with LibreMetaverse's wearable parser (the framework has none of its own: the region passes the assets through unread),
carries the file's values and the right texture slots, and survives a decode and encode; both textures decode as valid 512 x 512 JPEG 2000 images, opaque, with pattern variance, a weave, the main colour and the
trim where the parameters put it; the asset set and the library agree, obey the dressing code's rules and name existing files; the ids are deterministic and a second run writes the same bytes; and the checked-in files are what a
regeneration writes. `DefaultOutfitDatabaseTests` and the viewer harness's `DefaultOutfitLoginTests` show that a fresh account is dressed in it.

**Only a viewer can check**, and the first run of the grid should be looked at in one:

1. **How the shape looks**: that the height reads about 1.72 m in the shape editor, that the build and face are pleasant and neither male nor female.
2. **That the clothes sit on the layouts**: the cuffs at the wrists, the hem at the hip, the collar round the neck and the waistband at the waist, rather than somewhere else on the body. If a cut is wrong,
   the tables in `ClothingTextures.cs` (measured positions of the parameters' cuts) are what to correct.
3. **The colours**: that the skin tone, hair, eyes and the clothes' colours look as intended (colour is shown differently by every display, and the skin's tone is a blend of the pigment ramp, the baked skin layers and the viewer's lighting).
4. **That the bake works at all**: that a viewer, given the six wearables and the Current Outfit folder, builds the avatar and sends its appearance (stage 1 could not check this either). What the Firestorm 7.2.5 source does at login, and why the login's `cof_version` cannot make a cloud, is in [inventory/new-accounts.md](inventory/new-accounts.md#what-the-viewer-does-with-cof_version-documented-for-firestorm-725); what is left to see is that the run matches it.
5. **The body paint slots**: that naming the invisible texture in the skin really paints nothing. If a viewer shows a plain white or odd-coloured body, that is the first thing to look at.
6. **The weave**: whether the thread scale (`weave_period`) looks right at normal viewing distance, and whether the cloth looks too noisy or too flat (`weave_contrast`, `slub`).
