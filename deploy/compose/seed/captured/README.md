# Captured from the developer grid

What was built by hand in the developer grid and is now part of the seed: objects, the scripts they hold, and edits to the ground. The seed builder (`tools/Halcyon.SeedBuilder`, `Captured.cs`) adds them to the archives it writes, so a grid seeded from scratch holds them too. Anaximander2 measures against these regions, so a reset must bring them back.

Everything here is first-party: made in-world in the developer grid with the grid's own tools and default textures, by the two test accounts. The owner went through the regions first and removed what was not to be kept; what is here is what was left.

## How it was taken

On 2026-12-17, from the developer grid's database (`halcyon_rdb`) in a read-only transaction, and from its asset server, both by reads only. Nothing in the grid was changed.

- **Objects:** every object of a region whose prims were not made by the seed (a creation date other than the seed's), plus copies of seeded objects that someone made in-world (they carry the seed's creation date and a name the seed already uses, so the seed would not otherwise know them). Each object was read the way the region reads it, and written as the object XML a region writes (`SceneObjectSerializer.ToOriginalXmlFormat`), one file each, `NNN-name.xml`, in the order of their position.
- **Assets:** an object's scripts, sculpt maps, meshes and textures, but only those that are not default assets of the grid (`bin/assets`). In this capture that is eight scripts and nothing else. Each file is `<id in the developer grid>_<extension>`, the extension being the one an archive uses for the type.
- **Ground:** `terrain.csv` holds every sample of the region's stored terrain that differs from the seed builder's own ground by more than 0.0001 m: `x,y,height`, x and y in metres from the region's south-west corner. A region with nothing changed has no file, or an empty one.

## Layout

| Folder | Region | Objects | Prims | Changed samples of the ground |
| --- | --- | --- | --- | --- |
| `region-a` | Test Region A | 12 | 13 | 269 |
| `region-b` | Test Region B | 13 | 13 | 0 |
| `lab-01` | Map Lab Terrain | 0 | 0 | 2379 |
| `lab-02` | Map Lab Shapes | 3 | 3 | 446 |
| `lab-03` | Map Lab Matériaux | 11 | 33 | 0 |
| `lab-06` | Map Lab Dusk | 1 | 1 | 0 |
| `lab-0b` | Map Lab Edge | 1 | 1 | 0 |
| `assets` | all of them | | | |

A folder is named for the archive it goes into (`region-a.oar`, `lab-NN.oar`). The `.gitattributes` entry `deploy/compose/seed/captured/** -text` keeps every file byte for byte: a carried asset's identifier is made from its bytes.

## What the builder does with it

- **The objects are the same objects.** Position, rotation, size, shape, every face, the material entries, the extra parameters, the flags (physical ones stay physical) and the inventory are as captured. Names are kept, so many are `Primitive`, and some share the name of a seeded object (the copies of `Physical box 1` and `Ride platform`).
- **The identifiers are the seed's own.** Every part's identifier is made from the folder, the file and the link number (`captured/<folder>/<file>/part/<n>`), every inventory item's from its part, its name and its order. Each carried asset's identifier is made from its bytes (`captured/asset<extension>`). An object's references to a carried asset are rewritten to the new identifier. The same files give the same identifiers on every build.
- **The dates are the seed's own:** every part and every item is dated like the rest of the seed (1700000000).
- **The owners stay as captured.** Every object is Test User's except one in Map Lab Edge, which is Test Friend's. Both accounts exist on every grid the seed is for (`config/userserver-startup-commands.txt`).
- **They are added last.** A region's own objects are built first, so nothing of the seed moves to make room. The ground patch is written over the builder's ground after every object stands.
- **The manifests list them.** In `manifest.json` they are each region's `captured` list. In `maplab-manifest.json` they are the feature `captured/hand-made`, with the file they came from, whether they are physical, and their owner and creator. The seeded objects keep their own entries, and a test checks that every one of them is still what the builder made.

## The objects

| Region | File | Name | Id in the archive | Position | Parts | Owner | Physical |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Test Region A | `region-a/objects/001-primitive.xml` | Primitive | `1f9b6319-c36e-55f1-97a7-43d4d5b7bb3b` | 46.357, 91.335, 26.32 | 1 | Test User | no |
| Test Region A | `region-a/objects/002-physical-box-1.xml` | Physical box 1 | `4cd56baf-bc7b-5df7-83c7-1f13731c124d` | 125.411, 115.195, 25.15 | 1 | Test User | yes |
| Test Region A | `region-a/objects/003-physical-box-1.xml` | Physical box 1 | `605bc450-e18f-52b3-b009-7b0c982ea2fc` | 140.168, 102.1, 25.15 | 1 | Test User | yes |
| Test Region A | `region-a/objects/004-physical-box-1.xml` | Physical box 1 | `79e9ddba-bafa-5466-8ec7-c354b40ddd15` | 140.309, 102.435, 25.15 | 1 | Test User | yes |
| Test Region A | `region-a/objects/005-physical-box-1.xml` | Physical box 1 | `1a876dc7-7a5f-5524-934b-0b18c76f4599` | 140.628, 101.96, 25.15 | 1 | Test User | yes |
| Test Region A | `region-a/objects/006-physical-box-1.xml` | Physical box 1 | `48d6b85a-fd30-5361-8f9e-a36b15417c6e` | 144.683, 100.661, 25.15 | 1 | Test User | yes |
| Test Region A | `region-a/objects/007-physical-box-1.xml` | Physical box 1 | `19de711e-e951-5f35-9b04-6bc39da2ac40` | 151.637, 120.585, 25.15 | 1 | Test User | yes |
| Test Region A | `region-a/objects/008-primitive.xml` | Primitive | `07e0e5fb-df5d-53f2-85af-984a5ba59694` | 203.922, 155.014, 28.058 | 1 | Test User | no |
| Test Region A | `region-a/objects/009-physical-box-1.xml` | Physical box 1 | `baa9085a-5374-5f97-aadc-68e7bc6281c3` | 224.557, 104.503, 25.15 | 1 | Test User | yes |
| Test Region A | `region-a/objects/010-ride-platform.xml` | Ride platform | `e1183911-4bdb-5771-9d10-a82e524df979` | 226.788, 96.859, 27.68 | 1 | Test User | no |
| Test Region A | `region-a/objects/011-lockable-passenger-vehicle.xml` | Lockable passenger vehicle | `225d8d60-c821-569d-b6b7-91f4e38a6b0f` | 231.716, 86.054, 25.333 | 2 | Test User | no |
| Test Region A | `region-a/objects/012-primitive.xml` | Primitive | `4be067b4-d45f-5578-be67-5532812e0175` | 241.522, 87.812, 25.568 | 1 | Test User | no |
| Test Region B | `region-b/objects/001-physical-box-1.xml` | Physical box 1 | `34f5b619-49b6-5522-9b63-84414c7c2ffe` | 0.283, 120.91, 20.15 | 1 | Test User | yes |
| Test Region B | `region-b/objects/002-primitive.xml` | Primitive | `a568b0b7-d720-53df-89ec-d8e0a262a7e4` | 56.131, 142.587, 24.955 | 1 | Test User | no |
| Test Region B | `region-b/objects/003-primitive.xml` | Primitive | `d9016338-9772-52f0-bcc8-c98a8b77b315` | 77.225, 142.587, 24.905 | 1 | Test User | no |
| Test Region B | `region-b/objects/004-primitive.xml` | Primitive | `89a17771-77b6-5a0f-9ea1-f986834526c6` | 91.502, 109.303, 25.263 | 1 | Test User | no |
| Test Region B | `region-b/objects/005-primitive.xml` | Primitive | `574fc620-794d-5a56-9440-15e43ff430b5` | 91.502, 110.766, 25.366 | 1 | Test User | no |
| Test Region B | `region-b/objects/006-primitive.xml` | Primitive | `d28ad2a1-68e6-5332-bec2-5b874808cb16` | 91.502, 112.322, 25.397 | 1 | Test User | no |
| Test Region B | `region-b/objects/007-primitive.xml` | Primitive | `c6b3166d-19b8-5f99-a0c5-373bbb5c173e` | 91.502, 113.842, 25.443 | 1 | Test User | no |
| Test Region B | `region-b/objects/008-primitive.xml` | Primitive | `70ea6854-ace1-5045-bc4b-ad3be23bad82` | 91.502, 115.436, 25.493 | 1 | Test User | no |
| Test Region B | `region-b/objects/009-primitive.xml` | Primitive | `86aff9dd-f7fc-5660-9961-e53cc943f441` | 91.502, 117.354, 25.609 | 1 | Test User | no |
| Test Region B | `region-b/objects/010-primitive.xml` | Primitive | `ee134f3a-7ecd-5dce-a908-d3db30baf42d` | 91.502, 119.408, 25.747 | 1 | Test User | no |
| Test Region B | `region-b/objects/011-primitive.xml` | Primitive | `22f4fb1a-8b79-5754-b627-a89824a18925` | 123.92, 161.462, 34.103 | 1 | Test User | no |
| Test Region B | `region-b/objects/012-primitive.xml` | Primitive | `24e6615b-6381-56ec-8b90-fd7371b1fbd3` | 148.267, 69.763, 19.725 | 1 | Test User | yes |
| Test Region B | `region-b/objects/013-primitive.xml` | Primitive | `d6c89f9e-db37-559f-8045-15b9ce0213da` | 155.391, 67.948, 19.977 | 1 | Test User | yes |
| Map Lab Shapes | `lab-02/objects/001-primitive.xml` | Primitive | `1b338f2b-9c8b-5348-be7c-18bf5324f992` | 70.677, 21.718, 33.31 | 1 | Test User | no |
| Map Lab Shapes | `lab-02/objects/002-primitive.xml` | Primitive | `31a04648-d5c6-5791-ac61-7f87c002ea95` | 70.677, 24.577, 33.31 | 1 | Test User | no |
| Map Lab Shapes | `lab-02/objects/003-primitive.xml` | Primitive | `0ce328b1-d624-562c-ab7f-45926847143a` | 71.525, 86.587, 19.968 | 1 | Test User | yes |
| Map Lab Matériaux | `lab-03/objects/001-primitive.xml` | Primitive | `e29a0e5e-eb9b-579b-b954-5b57ceda6df6` | 118.018, 176.003, 24.42 | 1 | Test User | yes |
| Map Lab Matériaux | `lab-03/objects/002-primitive.xml` | Primitive | `1aedbe5d-3fa5-5860-b82f-23e1ca94cbe7` | 124.679, 121.423, 38.88 | 4 | Test User | no |
| Map Lab Matériaux | `lab-03/objects/003-primitive.xml` | Primitive | `20434638-1e00-5aeb-9ac4-60bf6d961620` | 128, 128, 38.88 | 4 | Test User | no |
| Map Lab Matériaux | `lab-03/objects/004-primitive.xml` | Primitive | `926aca9f-9bcc-513a-9179-f6a840d4d2c0` | 128, 128, 41.865 | 6 | Test User | no |
| Map Lab Matériaux | `lab-03/objects/005-primitive.xml` | Primitive | `d5ff8b22-401c-5056-8156-f35a3cf1fda0` | 140.899, 141.948, 44.699 | 4 | Test User | no |
| Map Lab Matériaux | `lab-03/objects/006-primitive.xml` | Primitive | `714f8327-3ce4-50d7-958d-b206d34632eb` | 197.546, 81.768, 18.801 | 1 | Test User | yes |
| Map Lab Matériaux | `lab-03/objects/007-primitive.xml` | Primitive | `6de4e93f-2218-59ac-b676-282b77f5d18c` | 197.769, 67.9, 19.903 | 1 | Test User | yes |
| Map Lab Matériaux | `lab-03/objects/008-primitive.xml` | Primitive | `dbc8296b-639d-5043-9a60-6b54de3070cb` | 198.658, 67.384, 19.887 | 6 | Test User | yes |
| Map Lab Matériaux | `lab-03/objects/009-primitive.xml` | Primitive | `c4c47296-335a-5fd2-975e-da85084f63db` | 200.411, 78.296, 20.793 | 1 | Test User | yes |
| Map Lab Matériaux | `lab-03/objects/010-primitive.xml` | Primitive | `39c78616-9d04-505b-b17e-bdf7fe1ea487` | 200.975, 72.688, 20.013 | 1 | Test User | yes |
| Map Lab Matériaux | `lab-03/objects/011-primitive.xml` | Primitive | `f1fcd682-f12d-5ca7-914e-e021b491fff4` | 244.484, 29.249, 32.663 | 4 | Test User | yes |
| Map Lab Dusk | `lab-06/objects/001-primitive.xml` | Primitive | `619f346d-35a1-5066-9fc0-f1fadcc62662` | 252.889, 196.928, 32.347 | 1 | Test User | no |
| Map Lab Edge | `lab-0b/objects/001-primitive.xml` | Primitive | `ecd55c29-336b-56ed-bd13-17a241dd2dfe` | 4.591, 196.568, 32.306 | 1 | Test Friend | no |

Scripts are in the Ride platform copy (`ride-platform`) and the Lockable passenger vehicle (two) in Test Region A, two of the objects of Test Region B, objects 004 and 008 of Map Lab Matériaux, and the objects of Map Lab Dusk and Map Lab Edge (one `New Script` each).

## The ground

- **Test Region A:** 269 samples around x 199 to 215, y 152 to 173, the ground edited in-world (terrain revision 23).
- **Map Lab Terrain:** 2379 samples along the west edge, x 0 to 33, y 64 to 152, dug down as far as -36 m.
- **Map Lab Shapes:** 446 samples, a dig.

The tests check that every other sample is the builder's own ground: the regions' designed shapes are still tested on the designed ground.

## What was not captured

- **Seeded objects that moved.** Physical and scripted seeded objects drift as the grid runs; they are seeded where the builder puts them, not where they happen to be. This was the owner's choice.
- **Things the builder changed on purpose since the grid was seeded.** The grid was seeded by an older builder, and differences that the builder made on purpose stay as the builder makes them now: the border posts' phantom flag, five alpha texture identifiers in Map Lab Matériaux (the image library was updated, so the same pixels encode to other bytes), and the sun position the region settings load writes.
- **Trees removed by hand in Map Lab Parcels.** Twelve of its trees of code 255 (the ones viewers draw) were gone from the developer grid. A removal is not captured: the seed still plants them.
- **The pier posts' size.** The builder gives four pier posts a negative size (-4.421 m), which the region stores as 0.001 m. That is a fault of the builder and is not reproduced here.

## Taking it again

Do it the same way: read-only, with nothing in the grid changed, and with the owner's go-ahead on what may be kept. Replace a region's folder as a whole, because the files are numbered in the order of their position. Then run the seed builder's tests (`mise exec -- dotnet test tests/Halcyon.SeedBuilder.Tests`): `CapturedTests` checks the counts listed above, which change with a new capture.
