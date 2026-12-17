# Viewer validation

The human checklist for a release (ADR 0022 point 7). The headless viewer tests
(`tests/Halcyon.ViewerTests`, `mise run test:integration`) exercise the protocol; they cannot
render, so what a person sees and does is checked here before each release, with the target
viewers: **Firestorm's OpenSim build** (every item) and **Cool VL Viewer** (every item that
the viewer has), and **Kokua** if there is time (best effort; its source shows it asks for no avatar bake on this grid, so expect an avatar that is not baked: [viewer-support.md](viewer-support.md#kokua-as-read)).

A feature adds its own items to the end of the matching section, and its headless test in
`tests/Halcyon.ViewerTests`. A line here that does not match what the viewers do is a bug in
this file: fix it.

## How to run it

1. `mise run images:build` and `mise run grid:up` start the Compose test grid and print the
   grid URI (the login URI to enter in the viewer's grid manager), or point the viewer at a
   grid you already run. See [containers.md](containers.md). **The grid comes with a world**: both
   regions are loaded with the same stations every time (a welcome sign at the landing point, a
   chair, a Hello box, a giver box, a border path, a shape gallery, a texture wall, teleporter pads,
   a no-copy cube, physical objects, a mesh ramp, and in Region B a flat walk field to walk into things), owned by the account below; the lines
   that a station serves name it ("the chair by the welcome sign"), and
   [the test world](../deploy/compose/README.md#the-test-world) lists where each one is. A grid you
   already run has no world unless you loaded one (`[Startup] seed_oar`, [configuration.md](configuration.md));
   `HALCYON_SEED=0 mise run grid:up` starts the Compose grid empty.
2. Log in as **Test User** (password `password`: the grid makes the account). The grid also makes
   **Test Friend** (the same password), so that chat, IM, give, friend and group items have someone on
   the other end: log in as Test Friend in a second viewer. The two are already friends with every right and
   both are in the group **Halcyon Testers** (Test User founded it; it has an extra role, Tester, with the
   Invite and Send Notices powers, which Test Friend holds). Each account's inventory has a **Test Kit**
   folder: a notecard, script, gesture, animation, texture, sound, shirt and shape, a no-copy, a no-modify and
   a no-transfer texture, a folder three deep (Level 1, 2 and 3) with a note at each level, and a folder of
   200 small items for the big-folder fetch. The kit holds no landmark, no object and no notecard with an
   embedded item: those need an asset made by a region, so they are still made by hand for the lines that need
   them. The second viewer can be a second copy of the same viewer on this machine: Firestorm starts a second
   instance when its setting `AllowMultipleViewers` is on (it is on by default; Preferences > Advanced, or the
   debug setting of that name), or the other target viewer, or another machine.
3. Use a fresh viewer cache (or a new viewer profile) for the first pass: a warm cache hides
   asset and inventory problems. The Library is cached too, by folder version: Halcyon gives a library
   folder a version made from what it holds, so a viewer fetches it again when it changes.
   Firestorm fetches the Library through the library capability (the
   library's owner is Second Life's library owner id, ADR inventory/0005), and the agent's own capability
   answers it read-only: open the Library, expect its folders to list their items; if one
   shows none, clear the viewer's cache once and log in again.
   An item copied out of it names the library's name ("Mr Halcyon") as its creator, in its properties.
   A viewer stores a grid's information (its name, its splash page, its pages) when the grid is added to the
   grid manager, so after the grid's pages or name change, or when the splash is missing or black, refresh the
   grid in the viewer's grid manager (Firestorm: Preferences > OpenSim, select the grid, Refresh) or remove it and
   add it again (Documented for Firestorm 7.3.0, `fsgridhandler.cpp`: a grid added before it published its pages
   keeps no splash address and falls back to a legacy login page address).
4. Record the viewer name and version, the Halcyon commit and the date at the top of the
   result, then tick each line below. A line that fails gets a GitHub issue before the release.

## Checklist

Each line is one thing to try and what "works" means.

### Login and movement

- [x] **Log in.** The avatar appears, the progress bar finishes, no error dialog, the viewer
      status bar shows the region name and the agent's position.
      - works great.
- [x] **Walk.** Arrow keys and click-to-walk move the avatar; the walk animation plays; the
      other viewer sees it move.
      - works fine.
      - Standing still on a ground slope causes me to slide down it. Nope, should not. Ditto for a prim slope - same problem, except weirder as my avatar crouches as it slides down.
- [x] **Fly.** Fly up and down, hover, land. Flying over the region edge is covered by
      "cross regions". Skimming the ground or a prim while flying level keeps you flying (flight ends only when you come down onto the ground with the down key, or the fly control is turned off), and turning flight off at speed carries your whole velocity into the fall.
      - Seems to work. Gonna need to test in SL but it sure seams like there should be momentum from flying at speed carried over into falling.
      - Flying while touching the ground or a prim changes animation away from flying to something vertical. In SL in the same viewer you stay in the flying pose.
- [x] **Sit.** Right-click a prim, Sit Here: the avatar sits, the sit animation plays; Stand Up.
      (On the test world: the chair south-west of the welcome sign, 120, 122.)
      - Worked though the sit position was weird.
      - Sitting on the ground worked too.
      - Sitting on a slop, even a shallow one, lets me slide down the slope which isn't right. Sitting should lock me such that even another avatar can't move me.
- [x] **Teleport.** World map double-click inside the region, a landmark, Home, and a
      teleport to another region on the test grid: arrival at the destination, nothing left behind.
      (On the test world: touch the teleporter pad at 156, 122: the world map opens at Region B's
      landing point, and its Teleport button takes you there; the pad in B at 32, 122 does the same
      back to A.)
- [x] **Cross regions.** Walk, then fly, over a region border: no fall through the ground, no
      disconnect, objects on both sides appear, the avatar can go back.
      (On the test world: walk the border path east from the welcome sign past the marker post at
      248, 146 into Region B, to the post at 8, 146 and on to the end of the path 96 m in. The path
      crosses the border on a bridge over a trench 5 m deep, 16 m along the path and 20 m across:
      staying on the path shows the crossing holds, and if you fall through at the crossing you land
      on the trench floor, where you can see it and walk out up the ramp at its west end. The
      physical ball at 250, 144 can be pushed over the border.)
      (A second bridge, the classic crossing technique, runs beside it at y = 122: two identical
      planks, one in each region, lying on top of each other across the border over the same trench,
      the one in B invisible, so that each region has a surface under you until the crossing
      completes. Walk it from A to B and from B to A, then fly over, then compare it with the
      path. The sign is at 244, 110.)
      - There's a jitter in my viewer's perception of avatar position as I cross the border. Like I am held back for a half second then i surge forward again. This should be smooth and seamless.
- [x] **Log out and in again.** Quit the viewer, log in again at once: no "already logged
      in" error, the avatar returns where it logged out.
      - Works!

### Inventory and appearance

- [~] **Open folders.** Expand every system folder (Animations, Body Parts, Clothing, Gestures,
      Landmarks, Notecards, Objects, Scripts, Sounds, Textures, Trash) and the Library: contents
      list, no endless "Fetching".
      - not all folders have content so hard to prove.
      - Was able to open and list the personal and library folder and the content, so far as they seem to exist.
- [!] **Create.** New Folder, New Script, New Notecard, New Clothing: each appears and stays after
      a relog.
      - Creating new script in personal inventory starts empty. No matter where a script is created, it should have starter script content so that it parses correctly. A simple llSay on start would be fine.
      - Attempting to save a script with only a comment shows an obscure error: "(0, 14)  required (...)+ loop did not match anything at input '<EOF>'"
      - Creating a new notecard worked fine.
      - Creating new clothing in the clothing folder didn't work, no message just nothing in the inventory. Tried in the Objects folder, no go. No new clothing can be made in inventory.
- [ ] **Worn attachments survive a log out (#62).** Rez three boxes, right-click each, Attach To (a different point
      each), log out at once and log in: all three are worn. Then Wear three items from the inventory, log out and in:
      all three again. Nothing is in Lost and Found.
- [ ] **A stopped script stays stopped (#69).** Stop a script in a prim (Running unchecked), Shift-drag the object to copy it:
      the copy's script is not running either. Restart the region (stopping a script and restarting at once is the
      case that failed): the script is still not running, and neither is the copy's. Start the copy's script: it runs its
      state_entry.
- [ ] **A mixed linkset keeps its physics shape types (#117).** In a linkset, set one prim to None and another to Convex Hull
      (Edit, Features, Physics shape type), restart the region: each prim has the type it had.
- [x] **Wear and take off.** Wear a clothing item or body part, take it off; the avatar's look
      changes and the other viewer sees the change.
      - Takes a couple seconds but it happens.
      - Sometimes even takes several seconds on my side.
      - Test of taking off pants via inventory window:
        - First time taking off took 5 or so seconds for my own viewer to see the change, about 15 or so total for the second viewer to see it. Wearing again took about 1 second to show on my viewer, about 5 total for the second viewer. This seems painfully slow.
- [x] **Attach and detach** an object (Wear on a body part): it appears on the avatar and for the other viewer.
      - Works, and nice and fast too.
- [x] **Give.** Drag an inventory item onto the other avatar: the other viewer gets the offer and
      accepts it into its inventory; decline also works. (On the test world: touch the giver box at
      146, 122: you are given the notecard "Test notecard" and the object "Test cube", both with every
      permission, into your Notecards and Objects folders.)
      - perfect.
- [~] **Rename, move, delete, empty the Trash.**
      - I created a Gesture in Objects. Renamed it. Deleted it, went to trash and restored it. Found it in the Gestures folder?!?!? Did the same for a script, it restored to the scritps folder. This MATCHES Second Life and is WRONG IMO. No, objects should be aware of from whence they were deleted and attempt to restore there following the same practice as files on any normal OS.
      - Otherwise it all behaved as expected.
- [x] **A prim with many items lists them all** (GitHub issue 71: the Contents list shows every item, past 26). Edit the box "Contents test: 100 items" and open its Content tab:
      count the items. All 100 should list, "Item 001 notecard" to "Item 100 notecard", in that order, with the scripts, textures, sounds, animations,
      gestures and objects among the notecards; the "no copy", "no mod" and "no transfer" ones show those permissions in their properties; the
      name of 63 characters and the one with accents are whole. If the list stops short, say after which item and in which viewer. (On the test world:
      the box is at 120, 136 in Region A, 8 m west of the welcome sign. The headless viewer tests ask the region for the same list on both paths; only
      Firestorm itself can show what it does with the answer.)
      - All 100 show, in order, showing perms.
      - "Item 040 notecard, a long name that fills the limit of 63 chara"
      - "Item 041 notecard, spaces + accents: caf   d  j     "
      - "Item 042 notecard:    many     spaces     here"
      - "Item 098 notecard (long name again, to the last of the 63 chara"

### Building and assets

- [x] **Rez and edit prims.** Build a box, a sphere, a cylinder; change size, rotation, position,
      shape, texture, colour, glow, transparency; link two prims; unlink; Take and Rez from inventory.
      (On the test world: build in the flat 80 m square at x 150 to 230, y 20 to 100, which is empty on purpose.
      The shape gallery at 92 to 120, y 150 and 156 has one of each primitive type and cut, hollow,
      twist and taper variants to compare with what you make: each piece's hover text names its shape.
      The chair is linked, so link and unlink can be tried on it.)
- [x] **Rez and edit mesh.** Rez a mesh from inventory or a mesh upload; it renders at all
      levels of detail, the physics shape works (an avatar can stand on it).
      (On the test world: the mesh ramp at 205, 150 is a mesh made for it, with a physics shape: walk up it and
      stand on top; zoom out and in to see its levels of detail.)
- [x] **Textures.** Textures on the avatar, on prims, in the inventory preview and the sky all
      load; none stay grey or blurry.
      (On the test world: the texture wall at 150 to 177, y 164: ten panels, each with a default texture and one
      thing set on the face, named by its hover text: repeats, offset, rotation, colour, glow, transparency, full bright, mirrored, shiny.)
      - The avatar default clothing is grey. Looks like it's a null texture - I thought we generated textures for the default clothing.
- [x] **Upload a texture.** File > Upload > Image: the upload completes, the texture appears
      - Uploaded a custom and applied it and both viewers saw it perfectly.
      in the Textures folder and can be applied to a prim.
- [x] **Upload a sound, an animation and a mesh** (the same menu): each appears in inventory.
      - I was able to upload a custom mesh and sound. I don't have an animation to test.

### Scripts

- [x] **Scripts run and chat.** Create a script that says "Hello" in chat on touch and a timer:
      it compiles, runs, and both viewers hear it. Edit and save it in the viewer's editor, and see
      the edit take effect. (On the test world: touch the Hello box at 136, 122: it says Hello, and again every
      minute; Region B has one at 40, 122. Open its Content to see the script, and edit it.)
- [x] **Script errors** show in the editor's error panel with the line number.

### Communication

- [x] **Local chat** is heard by the second viewer, at say, whisper and shout range.
- [x] **IM** both ways; an IM sent while the other is offline arrives at its next login (harness: `tests/Halcyon.ViewerTests/OfflineMessageTests.cs`: awkward text and order, a friendship offer, no lure stored, an expired row never delivered, a failed acknowledgement keeps the message).
      - Both ways and offline save and view tested.
- [!] **Groups** (the harness covers each of these without a viewer: `tests/Halcyon.ViewerTests/GroupTests.cs` with members in two simulator processes, `GroupLifecycleTests` and `GroupNoticeTests` for the checks, `AisTests` for an item's group; the checklist is for what only a real Firestorm shows). With the audio turned off if the viewer crashes in FMOD:
  - **Create** a group (floater, Groups, Create): it appears in your list with you as owner, in the Owners role.
  - **Invite** the second avatar (Roles tab, Invite): they get the invitation, accept it, and appear in your member list.
  - **Notice with an attachment:** Notices tab, New Notice, drag an item in, send: the second avatar gets the notice and can Open Attachment; the item lands in their inventory; the notice is in the list for members only.
  - **Group chat:** both open the group's chat, each sends a line, both see both; the second avatar closes the tab and stops hearing it; a member in another region (teleport them) still gets it.
  - **Role edit:** make a role with a power (Roles tab, Roles, New), assign it, change the power; the other avatar's floater updates within a few seconds while in the same region (a member in another region sees it at their next login or region crossing: [groups.md](groups.md)); a member without the power cannot use it.
  - **Share an item with a group:** in inventory, an item's properties, Share with group: it takes for a group you are in (Firestorm 7 through AISv3), and does not for one you left.
  - **Leave** the group.
    - The second agent was able to leave but the first cannot even when no-one else is in the group. As the owner I should be able to delete the group if im the only member, right? That make sense?
  - All group checks, other than owner leaving last, worked well.

### World

- [~] **Map and mini-map:** the world map shows the grid's regions and the avatar; clicking a
      region teleports; the mini-map shows other avatars.
      - Currently no map tile renderer so to map tiles. That's Anaximander's job.
- [x] **Search:** the Search floater opens (what it shows depends on the grid's search service).
- [x] **About Land:** open it on the parcel: name, owner, access, media, sound and objects tabs
      show data; change the parcel name and see it saved.
- [x] **Estate tools:** Region/Estate floater as an estate manager: terrain, access, covenant,
      banned list; change a setting and see it saved.
      - I tried blocking flying and it worked.
- [!] **Release gate:** nothing in the viewer log (Develop > Consoles) repeating an error for
      longer than the first minute after login.
      - Getting regular 502s from an HTTP call to CAPS/EQG/ url on the region shown in the debug console.

## Items by feature

Each feature has its lines below, under its own heading.

### A failed inventory write shows an alert

- [ ] **A failed write is told.** With the inventory database made to refuse writes (an operator test only: `docker pause` on
      the database container, or a trigger that signals an error on `inventoryfolders`), move a folder, then rename an item:
      the viewer shows "Your inventory could not be updated. Please try again later." once for each action, the item is back
      under its old name or folder after the next refresh, and the Halcyon log has one error line with the ids and no SQL.
      Take an object into inventory the same way: it stays in the region, visible, and no copy is in the inventory.

### Firestorm 7 login and inventory

- [x] **A new account shows the six system folders.** Make an account on the user server's console,
      log in: under My Inventory there are Favorites, Current Outfit, My Outfits, Received Items,
      Settings and Materials besides the original folders.
- [ ] **An older account shows them too.** Log in with an account created before the six folders
      existed (a copy of a production account, or one made by the website toolkit): the same
      six folders are there after the first login, and the Halcyon log has one warning line "Created
      the missing system folder" for each it lacked.
      -  unable to test with current setup.
- [x] **Log in twice.** The second login creates nothing (no new "Created the missing system folder"
      line) and the folders are the same as after the first.
- [x] **A folder survives.** Create a folder, rename it, move it into another folder, move it to the
      Trash and empty the Trash, then log out and in: each change is kept. (Firestorm 7 creates
      folders through AISv3, served by the inventory service: see "The inventory service" below.)
- [x] **System folders stay.** Try to drag the Trash, Clothing or Objects into another folder, and to
      delete one: the viewer refuses or the folder is back at the next login.
      - viewer refuses.

### The inventory service

- [x] **Inventory is served by the inventory service.** With `Halcyon.InventoryServer` running and `[InventoryService]` set in
      the region, log in and open every system folder and the Library: contents list as before. The viewer's log shows the
      inventory capabilities' URLs on the service's port (8004), not the region's.
- [ ] **On the Compose test grid.** `mise run grid:up`, log in from a viewer on the same machine: the inventory capabilities'
      URLs in the viewer log start `http://127.0.0.1:8004/CAPS/INV/` (the service's viewer port, published by the grid), and
      the inventory opens. (`mise run test:containers` checks the same with a script.)
- [ ] **Without the service.** Stop `Halcyon.InventoryServer`: folders already open stay; folders not yet fetched stay empty
      ("Fetching") until it is back, and within a minute of its return they fill (the region renews its registrations every
      60 seconds).
- [ ] **AISv3 is used.** With Firestorm 7 (or any viewer with AIS), log in: the viewer's log shows requests to
      `.../InventoryAPIv3/category/...` on the service's port, and a large inventory (thousands of items) opens and fills
      within a minute.
- [ ] **Create a folder.** Create a folder in Objects, rename it, create a folder inside it, then log out and in: both are
      there with their names. (Firestorm 6.6.16 and later create folders only through AISv3.)
- [ ] **Wear and take off.** Wear a shirt and an attachment, then take them off: the Current Outfit folder shows the links
      come and go, and after a relog the viewer wears what it wore at logout.
- [ ] **Save an outfit; the other outfits survive (#153).** Save two outfits under different names, change what you wear,
      save a third: My Outfits lists all three, each with its own items, and they are still there after a relog.
- [ ] **Edit and save a wearable.** Change a shirt's colour in the appearance editor and save: the change is kept after
      taking the shirt off and on, and after a relog (the save is an AISv3 update naming the region's upload).
- [ ] **Copy a library outfit.** Wear an outfit from the Library: a copy appears in Clothing and is worn.
- [ ] **A worn object's permissions.** Try to change the next-owner permissions of a worn attachment in inventory: the viewer
      is told to detach it first; detach it (wait a few seconds) and the change is allowed.

### Permissions of a given object

Two accounts. The creator makes a box (next owner may copy and transfer, not modify), takes it and gives it to the recipient.

- [ ] **The recipient's own object.** Before rezzing, the recipient unticks Copy under next owner in the item's Properties: the
      viewer allows it. Rezzed, the object's Edit window shows the recipient may copy and transfer (not modify, the creator's
      choice), and next owner may transfer only.
- [ ] **A copyable gift, edited twice.** Give a copyable object; the recipient rezzes it, changes next-owner permissions in
      inventory, rezzes again: each change is allowed, and the recipient's permissions on each object are what the item shows.
- [ ] **Contents.** Put a notecard that is no-copy for the next owner into a box, take it and give it: the recipient's rezzed
      box is no-copy, and stays no-copy after the notecard is deleted from it.
- [ ] **Everyone.** In an item's Properties tick "Anyone can copy", then untick it: after a relog it is still unticked.

### The test world

- [x] **The world is there.** Log in as Test User on a grid started with `mise run grid:up`: the welcome sign's hover text at 128, 136 names the stations, and each one named
      in the lines above is where [the README](../deploy/compose/README.md#the-test-world) says. A second login, and a grid restart, show the same objects (the seed is loaded once).
- [x] **A no-copy object.** Take the red no-copy cube at 110, 122: it leaves the world; its item in inventory has no Copy under its permissions; rez it from inventory: it
      appears and the item leaves your inventory.
- [x] **A teleporter pad.** Touch the pad at 156, 122 (Region B's, at 32, 122, in B): the world map opens at the other region and its Teleport button arrives at its landing point.
- [x] **The giver box's contents (task inventory).** Open the Content tab of the giver box (right-click, Edit, Content): the notecard, the cube and the script are listed; copy the cube
      from it into your inventory by dragging.
- [x] **Physical objects.** Push the physical ball at 250, 144 east over the border: it rolls across and keeps rolling in Region B (nothing returns it to inventory); knock down the stack of eight
      light boxes at 140, 106 (0.3 m, 16 kg each: a walk, a run or a flight into them topples it).
      - One issue: the stack of boxes wont budge. I'm wondering if the calc is wrong - perhaps we've weakened the agent too much - the agent should have a pushing strength, impact mass when flying/falling, etc and the objects should have mass and momentum too. The avatar is driven yes, but the interactions should feel real, with physical items and avatars moving per mass, impact, and friction.

### The flat walk field (avatars against objects)

For checks 16 to 19 of [physics-validation.md](physics-validation.md), where an avatar walks into things. The field is in Test Region B at x 104 to 204, y 104 to 156 (level land at 25 m, nothing else
on it), at the east end of the border path; the [README](../deploy/compose/README.md#the-test-world) lists every object and where it is. Teleport to B (the pad at 156, 122 in A, or walk the
border path east to its end and on to 104) and stand on the green START disc at 112, 130. Every object has hover text that begins `Walk into me:` and says what should happen: if you see
something else, that is the finding. Walk east along y = 128; walk each object from several sides and at walk and run speed.

- [x] **Walls, corners, small prims (check 17).** The wall (124, 140) and the corner (124 to 129, 114 to 120): stop at them, without jitter or sliding by yourself, also running into the inside corner and along a
      wall into it. The thin post, the 0.3 m post and the 0.2 m cube (142, y 122, 126, 130): stopped or slid round smoothly; the cube may be stepped onto.
- [x] **Doorways (check 17).** The doorway 1.2 m wide (136, 146) is walked through without catching an edge; at the one 0.6 m wide (136, 112), about as wide as the avatar, note whether you fit and
      whether you jitter at the edges, and compare with the previous engine or build if you can.
- [x] **Steps and the ramp (checks 16 and 17).** The curb 0.2 m and the step 0.4 m (148, y 112 and 117) are stepped up and down smoothly; the step 0.6 m (148, 122) stops you at its edge. The gentle
      ramp (173 to 183, 150, rising to the east) is walked up and down at full speed.
- [x] **Weaving (check 17).** Walk between the five round posts (152 to 164): no catching, no stuck at a post.
- [x] **Phantom and volume (checks 13, 14 and 17).** The phantom box (176, 134) lets you straight through. The volume box (176, 128) does too, and says in chat `<your name> went in` and `came out`.
- [~] **Pushing physical objects (check 17).** Through the gate (west side of the fence, 187, 130) walk into the balls and crates: the light ball (0.4 m) and the wooden ball (1 m) roll a few metres and
      stay inside the fence; the light crate moves and may tip; the heavy metal ball and crate (2 m) hardly move; the stack of four crates (199, 127) stands against a walk or a run and loses its top crates to a flying avatar (the crates are 307 kg each and the avatar pushes by momentum). Balls and crates spin when
      pushed (kept from PhysX, check 17). A hard shove that takes a ball out of the gate leaves it on the level field, where it stops: note how far it went.
      - As noted above the objects seem a bit too massy.
      - Crouching while walking might be a fun way to lower the walk-over height and allow pushing smaller objects.
      - The mid size ball rolled a long ways, but maybe expected? It stopped at <151.96738, 151.34682, 25.49916>.
- [x] **Avatars and avatars (check 18).** Two avatars on the avatar pair spot (112, 124): walk into each other and push one along (a standing avatar resists with its sliding grip, so one of equal weight is pushed about 2.8 m in 4 s at a walk and 5 m at a run, a heavier avatar moves a lighter one more easily, and a ground-sitter is not moved at all). Each is told once; the walker does not pass through.
      With one viewer: stand on the spot and touch the Bot partner box beside it (107, 124), or say `/7018 make`: a bot, Pair Partner, wearing your appearance, appears on the far side of the
      spot and faces you. `/7018 walk at me` and `/7018 walk through` make it walk into you; `/7018 stand` keeps it still so that you can push it; `/7018 follow me` and `/7018 remove` do what
      they say. It is removed on its own after 10 minutes without a command.
- [x] **Riding (check 19).** Step on the elevator (176, 118) and stand still: it lifts you 3 m, waits and brings you down (you ride from the first touch). Step on the slider (176, 110): it moves 6 m east and back; it does
      not carry you sideways, so you may be left behind. Both are non-physical and move by a script (`mover`, steps of `llSetPos`), as residents' elevators do. There is no moving physical platform
      in the field: a large physical platform of your own (more than 1.25 m across) is the other half of check 19.
      - The elevator works but there's jitter on the avatar we might be able to tune out. That said it works and using the same setup in SL dumps the avatar - +1 to halcyon.
      - Slider slides out from under me as expected.

### ViewerAsset and task inventory

- [ ] **Assets come through `ViewerAsset`.** Log in with Firestorm's OpenSim build (or Linden Lab's
      viewer): the viewer's log lists `ViewerAsset` among the region's capabilities with a URL on Aperture's port (8000
      by default), the same URL as `GetTexture`. Sounds, animations, gestures, landmarks and clothing you wear or play
      load (an animation plays, a gesture runs, a worn shirt shows); none of it logs a failed `ViewerAsset` request.
- [ ] **Textures and meshes keep loading.** Textures resolve from blurry to sharp (partial downloads by discard level)
      and a mesh object appears at full detail.
- [ ] **Cool VL Viewer.** The same: it takes textures and meshes from `GetTexture` and `GetMesh` and other assets
      from `ViewerAsset` (its setting `UseViewerAssetCap`).
- [ ] **Aperture down.** Stop Aperture, then try to log in: the region refuses the agent ("This grid's asset service is
      unavailable. Please try again later."; its log names the refusal: see "Retired viewer paths" below, "Aperture down at login");
      start Aperture and log in again: it works with no restart and all three capabilities (`ViewerAsset`, `GetTexture`,
      `GetMesh`) are offered. A region configured with no `aperture_server_caps_token` does not start and says so.
- [ ] **New Script in a prim.** Rez a box, open Edit > Content, press New Script: a script named "New Script" appears at
      once (no wait for the contents to load), the viewer's log shows a request to `CreateTaskInventoryItem` and none to
      `RezScript`, the script is running ("Script running" in local chat), and it is still there after reselecting the box.
- [ ] **New Notecard in a prim.** The same with New Notecard (a newer viewer; Firestorm 7 where the button exists): the notecard is
      there and opens empty.
- [ ] **Contents of someone else's object.** Select an object another avatar owns that has items in it and open Content: the
      items are listed (the viewer's log shows `RequestTaskInventory`), and their descriptions read "(not owner)".
- [ ] **Contents stay current.** With the Content tab open, add and remove items by dragging: the list follows with no
      "loading" left on it; reselecting the object does not refetch what has not changed.
- [ ] **A content item's "Anyone" permission survives an edit.** In a prim's Content, open Properties on a notecard or
      script, tick "Anyone can copy" (the item's everyone permission), close and reopen it: still ticked; rename the item:
      still ticked. (The contents report the item's everyone permission, so an edit does not clear it.)

### The grid's pages

The harness (`tests/Halcyon.ViewerTests/SimulatorFeaturesTests.cs`) checks that a region's `SimulatorFeatures` carries `destination-guide-url` = `<[GridPages] public_url>/destinations` when
`[SimulatorFeatures] DestinationGuideURI` is not set; and `GridPagesCoreTests`, `GridPagesTwoCopyTests` and the container test check the pages and `get_grid_info` themselves. **What a viewer does with each
address has not been seen by anyone**: these are the owner's checks, in Firestorm 7 against the Compose test grid (`mise run grid:up`; the pages are on port 8009). Each is a hypothesis until ticked, and the
note under it says what the reading of the viewer's behaviour was.

- [x] **The login screen shows the splash.** The viewer's login-screen panel (the "login page") shows the grid's splash page, the one `welcome` in `get_grid_info` names (`http://127.0.0.1:8009/splash`).
      *H1: that key is the panel's address; a missing key leaves it empty or on the viewer's own default.* Whatever it shows, note it (an empty panel, the viewer's default, or the splash).
- [x] **The Help menu has the grid's entries.** The viewer's Help menu opens the grid's `about` and `help` pages and the grid status (`gridstatus`) in the viewer's browser; a key the grid does not publish hides or
      greys the entry, or opens nothing. *H2.* Note which entries exist and what each opens; the Terms of service is `tos`.
- [x] **The Destination Guide opens the list and a link teleports.** The Destination Guide floater loads `destination-guide-url`; click "Test Region A" (a `secondlife://Test%20Region%20A/128/128/25` link) and
      the avatar teleports there. *H3: the floater loads that address; `secondlife://` links in the viewer's embedded browser teleport.* With none the floater shows its own default or an empty frame.
- [x] **The pages draw.** All of the above are plain HTML with an inline stylesheet and no script, no web font and no image: the text is readable in the viewer's embedded browser (an old Chromium build).
      *H4.* Note anything that does not draw.
- [x] **An unknown key is harmless.** `get_grid_info` carries `tos` and `gridstatus`, which an older viewer may not know: login and the splash work as with those keys absent. *H6.*
- Not checked here, and not built: a terms-of-service step at login (H5: a login reply `reason = "tos"` and the viewer asking again with `agree_to_tos`). Halcyon does none of it.

### Items embedded in notecards

The harness (`NotecardTaskCapabilityTests`, `NotecardRecordTests`, `NotecardEmbeddedItemTests`) saves and copies through a headless viewer's own requests, in the formats the
Linden viewer's source writes. What a real viewer does has not been seen by anyone: these are the owner's checks, with Firestorm 7 (and the Linden viewer if there is time), on
a grid that has run `hc-database --upgrade --type core` (core upgrade 14). Run the notecard-in-an-object lines twice if you can: once on a release that does not offer `UpdateNotecardTaskInventory` (every save is the UDP path) and once on one that does (the viewer's log shows a request to `UpdateNotecardTaskInventory` and none
to the UDP asset upload for the same save; if Firestorm still uses UDP, note it: the checks apply to both).

- [ ] **A notecard saved, the avatar logged out and in, opened.** Make a notecard in your inventory, type text, embed a landmark and another notecard (drag them onto it), save, relog, open
      it: the text and both embedded items are there.
- [ ] **A notecard given away.** Give it to a second avatar. They open it and click the landmark (it opens, with the viewer's landmark window) and click the notecard (it opens). The copies they
      get are in their inventory, owned by them, with the permissions the item had for a next owner (no Export on anything), and are still there after a relog.
- [ ] **The same in an object (open question 7 of the ADR).** Put the notecard in a box, open it from the box's Content, edit the text, save, relog, open it again from the box and from your
      inventory (the one you put in): the text of the edit is in the box's copy and your inventory's copy is as it was. Both with the capability offered and, where you can, without it.
- [ ] **A notecard made in an object.** Press New Notecard in the box's Content, type, save, relog, open it: the text is there.
- [ ] **An item that may not be embedded.** Drag an item whose next owner may not modify onto a notecard: the viewer refuses it.
- [ ] **Someone else's box.** A second avatar who does not own the box opens its Content and tries to open or edit the notecard: they cannot, and cannot copy an embedded item out of it.
- [ ] **The covenant.** Set a notecard as the estate covenant, relog, and read it from a second avatar (About Land > Covenant), also after a relog: the text is there.
- [ ] **A group-owned box.** Deed a box with a notecard in it to a group; a member edits and saves the notecard; the member's text is there after a relog; an avatar who is not in the group cannot.


### Environments (EEP)

The harness (`EnvironmentTests`) drives the capabilities with a headless viewer's own requests, in the shapes the viewers' source writes, with a god of the grid standing in for an estate manager. What a
real viewer draws has not been seen by anyone: these are the owner's checks, with Firestorm 7's OpenSim build (and Cool VL Viewer if there is time), on a grid that has run
`hc-database --upgrade --type rdb` (region upgrade 2). Two viewers in the same region, one an estate manager.

- [-] **The default sky.** Log in to a region that never had an environment set: a clear blue sky, a sun, clouds and calm water (the World > Environment menu has Sunrise, Midday, Sunset, Midnight, Use Shared Environment, My Environments and Personal Lighting; it has no "Environment Editor" entry).
      - Halcyon commit af9970c9
        - The clouds look wrong, tessellated with hard edges.
        - There is no "Environment Editor" in that menu: World > Environment > [Sunrise, Midday, Midday (Legacy), Sunset, Midnight, (checked) Use Shared Environment, |, My Environments, Personal Lighting, |, Pause Clouds, Bulk Import > [Days..., Skies..., Water...]]
          - Attempting to select any of the presets in the first part of the menu resulting in the message "Could not load the settings for <UUID> from the database." - where the UUID is different for each entry.
      - Halcyon commit 1293429f
        - Region looks good at default.
        - Setting the preset environments works and looks fine - though even though I ran the grid via `mise run grid:dev:reset` and then `mise run grid:dev`, I still only see a single moon. Viewer cache limitation? Indeed: cleared cache and only see a grey square where the moon should be. Should have been a double moon.
- [x] **A sky seen by others.** As the estate manager, World > Region/Estate > Environment: choose the sky or day cycle you made (or World > Environment > Environments Editor, edit, apply to the region):
      the second viewer's sky changes within a few seconds and stays after a relog.
- [x] **The day cycle runs.** Set the day length to 4 hours and an offset; watch the sun cross the sky and set, the stars come out, the sun rise again; the second viewer sees the same time of day.
- [x] **Altitude tracks.** Set three altitudes in the region's Environment tab, fly up through them: the sky changes at each.
- [ ] **A parcel's environment.** As the parcel's owner (not an estate manager), About Land > Environment: give the parcel its own sky; the second viewer standing on it sees it, one standing next door does
      not; reset it and both see the region's. (The estate's "Allow parcel environment" checkbox is in the block below.)
- [ ] **A parcel's owner may not change the region's** and a resident who owns no land may not change a parcel's: the viewer's apply fails with a message, nothing changes.
- [x] **New sky, new water, new day cycle** (Inventory > + > New Settings): each is made with the default and opens in its editor; edit one, save, close, reopen: the change is kept; relog: still kept.
- [-] **Settings in an object.** Drop a settings item into a box, edit it from the box's Content, save: the change is kept.
      - Settings cannot be edited from prim inventory. This appears to be a viewer limitation.
- [ ] **A region that had Windlight settings** (a region database with a saved `regionenvironment` row from before environments): after the upgrade and a restart the region shows the same skies
      as before, as an environment of the day cycle "Region (converted from Windlight)".

TESTED ON

- Halcyon commit af9970c9
- Firestorm 7.2.5 (81788) Oct 19 2026 14:34:24 (64bit / AVX2-LTO) (Firestorm-Releasex64) with OpenSimulator support

### Environments (EEP): parcel environment, Save As and the library

The harness (`EnvironmentTests`) covers the estate checkbox's messages, a real estate manager who is not a god, Save As, the uploaders' limits and the size bounds; what a viewer draws and shows is the owner's. Same setup as the block above
(Firestorm 7's OpenSim build, two viewers, one an estate manager who is not a god).

- [x] **The parcel Environment tab is enabled.** As a parcel's owner (not an estate manager), About Land > Environment is usable on a fresh region (it is greyed out for everyone unless the region announces bit 9).
- [x] **Allow parcel environment, off.** As the estate manager, World > Region/Estate > Environment: untick "Allow parcel environment" and confirm. The parcel owner's tab greys out, a parcel that had its own environment shows the
      region's (also in the second viewer), and an apply from the tab fails with the region's message. As a god, if you have one, the parcel can still be changed. Tick it again: the parcel's own environment is back.
- [x] **Save As and new settings from the editor.** In the sky, water and day cycle editors: Save As a new name, and "save" of a brand-new setting made from the editor: the new inventory item appears, holds what you edited
      after you reopen it, and survives a relog.
- [x] **The Settings library folder.** Library > Settings has "Halcyon Clear Day", "Halcyon Calm Water" and "Halcyon Day"; apply one to your parcel or the region from the library.
- [ ] **A Windlight viewer** (a viewer that only knows Windlight, if you have one): the region's sky is the ground-level sky track; an EEP viewer changes the region's day and the legacy viewer, after a relog, sees it.
- [x] **llGetEnvironment.** A script `llOwnerSay(llList2CSV(llGetEnvironment(<-1,-1,0>, [SKY_SUN, ENVIRONMENT_DAYINFO])))` in your region answers a rotation, a float, a vector, an integer, two vectors, and the day length, offset
      and time into the day; with the day shortened to four hours the time moves with the sun.
      - `<0, -0.589396, 0.067153, 0.805048>, 1, <1.5, 0, 0>, 0, <0.29620513, 0.10812277, 0.94898415>, <3.18512E-07, 0.890625, 0>, <1.5, 0, 0>, 14400, 57600, 5952.662`
      - `<0, -0.4450571, -0.7601252, 0.4734278>, 1, <1.2524723, 0.8458975, 0.59752774>, 1, <-0.5517323, -0.7197288, 0.4214048>, <0.6049086, 0.5573629, 0.63031167>, <1.2524723, 0.8458975, 0.59752774>, 14400, 57600, 6019.7783`
- [ ] **A region archive.** Save an OAR of a region whose environment you set, change the environment, load the archive: the environment you saved is back, in both viewers.

### Bakes on Mesh

The harness (`BakesOnMeshTests`) sends the packets a viewer sends (`AgentSetAppearance`, `AgentCachedTexture`, an `UploadBakedTexture` post) and reads what a second client is sent; it cannot draw. These are the owner's checks,
with Firestorm's OpenSim build (and Cool VL Viewer if there is time), **with a Bakes on Mesh body** (any mesh body made for it, with its Universal wearable and, if it has them, alpha layers), two viewers in one region
([bakes-on-mesh.md](bakes-on-mesh.md)).

- [ ] **The region is taken as Bakes on Mesh.** Log in: Firestorm's Develop > Consoles (or the Advanced menu's debug settings) show `CurrentlyUsingBakesOnMesh` true, and Inventory > + > New Clothes offers a Universal
      wearable (a region without the key does not).
- [ ] **One rebake after the switch.** The first login after the grid started announcing the key bakes the avatar again (a few seconds of grey or cloud at most) and not again at the next login.
- [ ] **Wearing a Bakes on Mesh body.** Wear the mesh body, a skin on its Universal wearable (or the viewer's own skin) and some clothing: the body shows the skin and the clothes on it (the mesh's faces are not
      grey, white or the default avatar texture), in your own view and in the second viewer's.
- [ ] **A tattoo or an alpha layer** on the Universal wearable shows on the mesh body (left arm, left leg and aux 1 to 3 are the slots the body's faces draw) and is the same for the second viewer.
- [ ] **A relog restores it.** Log out and in: the body is dressed at once for the second viewer (it is drawn from the stored appearance before your viewer says anything) and for you after your viewer's bake; no
      Universal wearable is missing from Inventory > Current Outfit.
- [ ] **A crossing keeps it.** Walk or teleport to a neighbouring region of the same grid: the second viewer still sees the avatar dressed, and so do you.
- [ ] **A viewer that is still baking does not blank the avatar.** Change an outfit and, while "Rezzing" or the cloud shows, look at yourself from the second viewer: it shows the old look until the new one is ready, and
      never the unbaked grey.
- [ ] **The classic avatar still works.** Without the mesh body (a system avatar with a shirt and trousers): both viewers see it dressed, as for any avatar.
- [ ] **The grid's cache.** Log in with a second account wearing the same outfit (copy it to them): its bake is found in the cache (the second viewer's rez is quicker; the region log has no upload for each slot).

### Animated mesh

The harness (`AnimatedMeshTests`) sends the packet the Animated Mesh checkbox sends (`ObjectExtraParams`, type `0x70`, four bytes) and reads what a second client is sent (the object update's extra parameters, the
`ObjectAnimation` messages, from a script's `llStartObjectAnimation`); it cannot draw, and it has no rigged mesh. These are the owner's checks, with Firestorm's OpenSim build (and Cool VL Viewer if there is time),
**with an animated mesh object**: any mesh rigged to the avatar skeleton (a free animesh pet will do), an animation or two in its contents, and two viewers in one region ([animated-mesh.md](animated-mesh.md)).

- [ ] **The region is taken as animesh-capable.** Edit the rigged mesh: Edit > Features shows an **Animated Mesh** checkbox, enabled for the root of an object you may edit. In a region of a grid without it (an older
      Halcyon) it is greyed out; here it is not.
- [ ] **Marking it.** Tick Animated Mesh: the object does not change visibly until it is animated, and nothing is said. Untick, tick again: the same. Relog: the box is still ticked.
- [ ] **An animesh pet walking.** Put a walk animation and a script in the object: `llStartObjectAnimation("walk")` (the animation's inventory name) on touch, `llStopObjectAnimation("walk")` on the next. Touch: the
      object animates, in your view **and in the second viewer's**; touch again: it stops. `llOwnerSay(llList2CSV(llGetObjectAnimationNames()))` says the name.
- [ ] **A viewer that arrives later.** With the pet animating, log the second viewer in next to it (or fly it into view from a distance): the pet is already animated when it appears, not after the next touch.
- [ ] **A built-in animation.** `llStartObjectAnimation("hello")` (or another built-in name): the pet plays it.
- [ ] **A script that cannot start what is not there.** `llStartObjectAnimation("no-such-animation")` prints an error on the debug channel and changes nothing; the same on an object whose box is not ticked prints
      nothing and the object does not animate.
- [ ] **Unticking while it runs.** Untick Animated Mesh while the pet animates: it stops animating, in both viewers; `llGetObjectAnimationNames()` is empty. Tick again and touch: it animates again.
- [ ] **A linkset.** Link a cube to the pet as a child: it still animates. A script in a child prim starts its own animation: both viewers show it joined with the root's.
- [ ] **Worn.** Wear the pet (attach it) with the script running: it animates on you, in both viewers. Attach a second and a third animated object: the checkbox of the one over the limit (2 by default, `[AnimatedObjects]
      MaxAgentAttachments`) is greyed out, and a worn object over the limit that starts an animation prints an error on the debug channel.
- [ ] **Someone else's pet.** The second avatar cannot tick or untick Animated Mesh on your object (it is greyed out for them, and if they edit it the box does not change for you).
- [ ] **A script that starts and stops in a loop** (`for (i = 0; i < 1000; ++i) { llStartObjectAnimation("walk"); llStopObjectAnimation("walk"); } llStartObjectAnimation("walk");`): the second viewer's frame rate and
      the region's time dilation are unaffected, and the pet ends up walking.
- [ ] **Take and rez.** Take the pet into inventory and rez it again: it is still marked animated (the box is ticked); its animation does **not** run until the script starts it again (animations are not stored).
- [ ] **A region archive.** Save an OAR of a region with an animated mesh object, load it into an empty region: the box is ticked on the loaded object.
- [ ] **A mesh over the triangle budget.** A mesh object with more triangles than the budget (100000 by default) has its checkbox greyed out; the viewer says why.
- [ ] **A plain prim.** Tick Animated Mesh on a plain cube you own (the viewer enables the box for one): the box unticks itself again, in your viewer only; nothing changes for the second viewer, and the region log says
      nothing at Info. (The region marks only a mesh; whether Second Life does the same is Recalled, not measured, so note what it does.)
- [ ] **Unlinking an animating part.** Link a second mesh to the pet and give it its own script and animation; with both animating, unlink the second: it stops animating in both viewers at once, and the pet goes on.
      Link it back under the pet: it animates again once its script starts the animation.
- [ ] **A big animated linkset.** A pet of many prims (tens, each with a script that starts an animation at once): the second viewer shows every part moving within a few seconds (the region sends 32 messages a
      viewer every 250 ms by default, `[AnimatedObjects] MaxMessagesPerViewerPerInterval`), and its frame rate holds.

### Display names and profiles

The harness (`DisplayNameTests`, `AgentProfileTests`) is a LibreMetaverse client that asks the capabilities as a viewer does and reads the event queue; it cannot show a dialog or draw a name tag. These are the owner's checks, with
Firestorm's OpenSim build (and Cool VL Viewer if there is time), two accounts in one region ([display-names.md](display-names.md), [profiles.md](profiles.md)).

- [ ] **Display names: the dialog.** Avatar > Preferences (or the profile's menu) > Set Display Name opens the dialog. Type a new name twice and save: a notice says the name is set (and that it takes a while to
      spread); the profile and your name tag show the new name with your user name in brackets within a few seconds.
- [ ] **The other viewer is told.** The second account, in the same region, sees "Old Name (user.name) is now known as New Name" and the name tag and the people list change without a relog.
- [ ] **The wait.** Open the dialog again at once: the fields are disabled and it says when the next change is allowed (about 7 days on). Reset (the dialog's reset button) works at once and shows the legacy name; the
      dialog is still locked afterwards.
- [ ] **Refusals.** Try a name with only punctuation (`!!!`): the viewer says it must contain letters. Paste a name with a right-to-left override or a zero-width space (a character-map tool): the viewer says it contains invalid
      characters. A name of 32 characters is refused by the dialog itself.
- [ ] **Blocked.** Block the account in the database ([display-names.md](display-names.md#moderation)): opening the dialog from the profile says the name cannot be changed, not that it must wait.
- [ ] **A grid without them.** In a region with `[DisplayNames] Enabled = false`, the dialog's save says the name could not be set and every name shows as the legacy name.
- [ ] **Another region.** The second account in a neighbouring region sees the new name after at most ten minutes (`CacheSeconds`), without any notice.
- [ ] **Chat and instant messages keep the legacy name.** The name in local chat, in an IM window title and in a group notice is still the legacy name (the viewer may draw the display name over it).

- [ ] **Profiles: reading.** Open the second account's profile from the first (right-click > Profile): the About, Second Life and First Life tabs fill in, the picture shows, the groups it lists show, the picks tab lists its
      picks, and your own private note about it (Notes tab) is there and empty for a stranger. It opens without a delay of seconds.
- [ ] **Profiles: writing.** Edit your own About text (Second Life tab) and save: it shows to the second account on its next open, and in the old floater of a viewer without the capability (a region with
      `[AgentProfile] Enabled = false`). Save the First Life text and a note about the second account the same way; the note is not visible to them.
- [ ] **A picture.** Click your profile picture (or Upload photo): choose a large image; it is scaled to 256 pixels, shows in your profile within a few seconds and in the second account's view of it. Remove the photo: the
      generic avatar picture returns. Pick a texture from your inventory as the picture: it shows.
- [ ] **A text over the limit** (paste more than 65000 bytes into About): the viewer stops at its own limit; nothing is half-saved. **A right-to-left override** pasted into About does not reorder the text for the other viewer.
- [ ] **Show in search and Hide age.** The "Show in search" box is there and ticked; unticking it changes nothing in the people search (known; the owner decides). There is no "Hide age" box.
- [ ] **A viewer without the capability.** In a region with `[AgentProfile] Enabled = false`, the profile opens through the older messages (the floater says so in its log) and an edit saves.

More profile checks (the harness covers the rules; these are what only a viewer shows):

- [ ] **A picture, decoded by the viewer.** After the photo upload above, close and reopen the profile and open it from the second account: the picture draws (the asset is the bare codestream the viewer's decoder reads, not the file it was uploaded as), and its size is what you chose.
- [ ] **A long note.** Paste more than 4096 characters into the Notes tab and save: Halcyon refuses it (`NotesMaxBytes`; the viewer's own field takes 65530), and the note you had before is still there on reopening. Then the viewer's own message for a refused save is the check: it should say the save failed, not seem to succeed.
- [ ] **A blank-looking display name.** Paste a name of a Hangul filler (U+3164, from a character-map tool) into the display name dialog: the viewer says the name contains invalid characters.

### LSL names

- [ ] **A script's names.** Rez a prim with a script that says `llGetDisplayName(llGetOwner())` and `llGetUsername(llGetOwner())` on touch, and `llRequestDisplayName` of a key of an avatar who is not in the region (a `dataserver` handler says the answer): after a display name change in the dialog it says the new name at once (the `llRequestDisplayName` one within 30 seconds if the change was made in another region), and the user name is lower case with a dot (`first.last`, the first name alone for the last name Resident).

### Friendship and group invitations, offline messages, group bans

The harness (`FriendshipCapabilityTests`, `GroupInvitationCapabilityTests`, `ReadOfflineMessagesCapabilityTests`, `GroupBanCapabilityTests`) is a LibreMetaverse client that calls the capabilities as a viewer does; it cannot
show a toast, a dialog or a tab. These are the owner's checks, with Firestorm's OpenSim build (and Cool VL Viewer if there is time), three accounts, one of them able to log out and in ([invitations.md](invitations.md),
[offline-messages/viewer-capability.md](offline-messages/viewer-capability.md), [groups.md](groups.md#the-ban-list)). Whether Firestorm uses the capability is its debug setting `FSUseReadOfflineMsgsCap` (Advanced > Show Debug
Settings), on by default; with the setting off it sends the old request.

- [ ] **A friendship offer to an absent friend.** A offers B friendship, then B is logged out (or logs in later). B logs in: the offer toast shows with A's name and message. Accept: the friends list shows A (online status
      visible both ways), a calling card is in the Calling Cards folder, and A sees "B accepted your offer of friendship". Decline instead: A sees "B declined", and a new offer from A is possible.
- [ ] **A friendship offer to a present friend.** The same with B logged in: the toast, accept and decline work (this is the UDP path, checked against the offer record).
- [ ] **An offer cannot be made twice into two friendships, and an old one is gone.** Accept an offer, have A offer again, accept again: still one friend, no error. Offers older than 30 days are gone (not testable by hand: skip).
- [ ] **A group invitation to an absent member.** A (a group officer) invites B while B is logged out. B logs in: the invitation toast shows with the group's name; Join: the group appears in B's group list and B's
      profile; the viewer asks for its data again and the group's roles tab shows B. Decline instead: nothing is added, and the invitation does not return at the next login.
- [ ] **A group invitation to a present member**, the same by the instant message path.
- [ ] **A stale invitation.** An invitation left unanswered past `InviteTtlDays` (set it to 1 in a test grid, wait a day, or edit `TMStamp` in `osgroupinvite`) says "This invitation has expired." and adds nothing.
- [ ] **Offline messages arrive once.** A sends B three instant messages while B is out. B logs in: all three show, in order, once. Log out and in again: they do not return.
- [ ] **Offline messages: the capability is used.** With the region's log at Debug, B's login shows no "Retrieving stored messages for B" line (that line is the old request's; the capability's reads are silent
      unless something fails); with `FSUseReadOfflineMsgsCap` off, the line is there and the messages still arrive.
- [ ] **A group notice and an inventory offer sent while away** arrive at login: the notice in the group's notice list and as an IM, the inventory offer as an offer with Accept and Decline.
- [ ] **The Banned Residents tab.** A (the group's owner) opens the group's Roles tab > Banned Residents: the list loads (empty). Ban B by name (the add button): B appears with today's date. B cannot be invited
      ("That resident cannot be invited to the group."), and an invitation B had before the ban cannot be accepted. Unban: B can be invited and join. The account asking is never offered as bannable, and a group owner cannot be banned.
- [ ] **A member without the ban power** sees no Banned Residents tab content (or an empty list) and cannot ban; give a role the "Ban members" ability and the tab works for that member.
- [ ] **A large group's member list.** In a group with more than 50 members the Members tab lists them (Firestorm's option "UseGroupMemberPagination" off: one answer, up to 5000). With the option **on**, the tab fills page by page (the first check of the next block).

### Banned residents and large groups: more checks

These lines continue the block above. The refusal of an invitation to a banned account reads "That resident cannot be invited to the group." (it does not say why), and a large group's
member list **with "UseGroupMemberPagination" on is not the first page only** (a repeat of the same request is the next page).

- [ ] **A large group, pagination on.** In a group of a few hundred members (a test grid can fill `osgroupmembership`), turn "UseGroupMemberPagination" on in Debug Settings and open the Members tab: the list fills page after page
      to the end (the viewer repeats its request and Halcyon answers the next page each time; an agent may make 30 requests a minute, so a group of more than about 1,500 members at 50 a page stops at a limit and the log says why), the
      owners and officers are the first rows to arrive, and the count the tab shows is the members it received. Close the panel and open it again after a minute: it starts at the top. Record anything that differs.
- [ ] **A large group, pagination off.** A group of more than 5000 members: the tab shows 5000 members and the owners and officers are among them (this is the cut, and the count shown is 5000: the answer has no field for the true count).
- [ ] **Offline messages that carry an odd character.** B is out. A sends B a message, then one with a character a keyboard cannot type (a script can: `llInstantMessage` with `llUnescapeURL("%EF%BF%BF")`), then another. B logs in: the first and
      the last show in order, none is lost, and the odd one shows without the character.
- [ ] **A friendship offer to an id that is no account** (a script or a test tool offering to a random key) shows nothing to anyone and leaves no row in `friend_offers`; **eleven offers in a minute** from one account: the
      eleventh is not delivered and the sender sees "You are offering friendship too quickly."
- [ ] **A ban of an id that is no account** (paste a random key into the ban-by-id field if the viewer allows it) is refused and nothing is banned, not even the other residents in the same request.

### Estate and region capabilities, the script editor, name search

- [ ] **The estate tools.** As an estate manager (Firestorm, About Land / Region/Estate, Estate tab): the Access tab fills with the allowed residents, groups, banned residents and managers; a banned resident shows "n/a"
      for the ban date and the banned-by (Halcyon does not record them). Tick and untick "Allow public access", "Allow voice chat" and "Fixed sun" and press Apply: the change holds after you close and reopen the floater, and
      the Region tab's "Block parcel search" check survives the same way. Record anything that differs.
- [ ] **A resident who is no manager** opens the same floater: no lists, and nothing they press changes the estate.
- [ ] **Script Limits.** On a parcel you own with a scripted object on it, About Land, "Scripts...": the floater lists the object with its owner and position; the memory and URL totals are blank and each size reads 0 KB
      (expected: Halcyon has no number). The "Highlight" and "Return" buttons act on the listed object. Do the same on someone else's parcel: nothing is listed (refused).
- [ ] **My Scripts and Wearing.** Wear an object with a script: Avatar > My Scripts lists it, and the Wearing panel's temporary attachments show its name.
- [ ] **The avatar picker finds display names.** B has set a display name (say "Zanzibar Quux"). A opens Add Friend (or Pay) and searches "Zanz": B is in the list, with the display name and the user name; searching B's
      legacy name finds B too; a single letter finds nothing; searching "Z%" finds nothing. Record anything that differs.
- [ ] **The script editor.** Open a script in a prim's contents on a Halcyon region: `iwGetLastOwner`, `botCreateBot` and `halGetLastOwner` are coloured as functions and show a tooltip with their signature (and no
      description); `llGodLikeRezObject` is in the god-mode colour; a Second Life function that Halcyon lacks is not coloured. Log in again and open a script: the editor does not fetch the file a second time (the viewer's
      cache has the id; a debug log with `SyntaxLSL` shows "SyntaxID has not changed").

- [ ] **Block Land Show in Search.** As an estate manager, tick "Block Land Show in Search" on the Region tab and Apply: the region's parcels (even ones with "Show in search" ticked) no longer appear in the Search
      floater's Places or Land tabs, and appear again once you untick it and Apply. Record anything that differs.
- [ ] **The picker with nothing to search for.** In Add Friend, type "!!" or "%%" (or a name with only accented letters): nothing is listed, never a page of residents. Type one letter and two letters: one finds nothing,
      two finds the residents whose names begin with them.

### PBR materials: applying a material

The harness (`PbrMaterialTests`, `PbrMaterialInventoryTests`) drives the capabilities as LibreMetaverse does and reads what a second client is sent (the object update's extra parameters); it cannot draw. These are the owner's checks, with
Firestorm's OpenSim build, two viewers in one region and a texture or two in the inventory ([pbr-materials.md](pbr-materials.md)). 
- [x] **The editor and the PBR tab are there.** Inventory > New > New Material: an item appears. Open it: the material editor opens, with base colour, metallic-roughness, emissive and normal slots; set a base colour and a
      metallic value, Save: the item keeps it (close and reopen). Edit a prim: the Texture tab has a PBR option (Materials / PBR radio buttons).
      - Halcyon commit af9970c9. Firestorm reported the following three times in the system error log: "That material cannot be saved: the wrapper is not the LLSD binary map of a material" The it opped a modal that said "Unable to upload <UUID> due to the following reason: Error in upload request."
      - Halcyon commit 1293429f. Saved without error. Open shows same data. Texture tab indeed has PBR options.
- [x] **Apply a material to a face.** With the PBR option on, drag the saved material from the inventory onto one face of a cube (or choose it in the PBR tab). The face draws the material in your view **and in the second viewer's**.
      Select the whole cube and apply: every face. Remove the material (the PBR tab's "Blank"/clear): the face draws its old texture again in both.
      - Halcyon commit 1293429f. All changes showed instantly in both viewers.
- [x] **An override.** In the PBR tab change the base colour or roughness of the face: it changes in your view. Relog: the face still has the change (the override is stored). The other viewer sees it too.
      - Halcyon commit 1293429f. Both viewer see the override as soon as the change is made. Relog keeps it.
- [x] **A material that is not free.** Make a material, then give it **no modify** and **no transfer** in its properties (or take a copy-only one from someone). Apply it to a cube you own: it applies, and the item is
      in the cube's Contents afterwards **if the viewer puts it there** (the viewer decides, by the permissions: a copy-only material applied to your own prim may leave no item in its Contents; record what you see). A **no-copy** material moves out of your inventory into the cube. Applying one to a worn attachment is refused by the viewer unless it is a library or a full-permission material.
      - Halcyon commit 1293429f. A Material I created I can only set the next owner perms on. Changing those to copy only and applying it to a prim I created didn't make a copy in the prim's inventory. However I sent a copy of that copy-only material to Friend and had them apply it to one of their own created prims and it copied into the inventory. I sent a copy of that trans-only material to Friend and had them apply it to one of their own created prims and it moved into the inventory with a viewer warning.
- [x] **Someone else's object.** The second viewer, not a friend, selects your cube and tries to apply a material: nothing changes, in either view, and the second viewer's selection shows the cube as it was. A friend who was given
      the edit right may apply; one who was not may not.
      - Halcyon commit 1293429f. Works as expected.
- [-] **A library material.** Apply a material from the Library's Materials folder (the stock Library has none: skip this line when the folder is empty): it applies without having to be in the cube's Contents. Record anything that differs.
      - Halcyon commit 1293429f. There are no materials in the Library.
- [ ] **A face drawn without the PBR renderer.** In Cool VL Viewer with its default renderer (`RenderUsePBR` off, [viewer-support.md](viewer-support.md#cool-vl-viewer-as-read)) a face you applied a material to shows its own texture and colour, or, when its own texture is blank, the material's base colour texture and colour (setting `RenderUseBasecolorAsDiffuse`, default 1). Its legacy texture, colour and Blinn-Phong fields are unchanged (check them in Firestorm's build tool). Record what you see against that.

TESTED ON

- Halcyon commit af9970c9
- Firestorm 7.2.5 (81788) Oct 19 2026 14:34:24 (64bit / AVX2-LTO) (Firestorm-Releasex64) with OpenSimulator support

### PBR materials

The whole feature as the owner checks it, with **Firestorm's OpenSim build** and **Cool VL Viewer**, two avatars in one region (two accounts, two viewers). The harness (`PbrMaterialTests`,
`PbrMaterialInventoryTests`, `PbrOverrideTests`) drives the capabilities and the message as LibreMetaverse does, and reads what a second client is sent; it cannot draw ([pbr-materials.md](pbr-materials.md)). Record anything that differs.

- [x] **Make a material and save it.** In Firestorm: Inventory > New > New Material, set a base colour, a metallic and a roughness value, Save. The item is in the inventory and keeps its values (close and reopen it).
- [x] **Apply it to a face and see it drawn.** Drag the material onto one face of a cube you own (or choose it in the PBR tab of the build tool). The face draws the material in your view. Select the whole cube and apply: every face.
- [x] **A second Firestorm sees it.** The second avatar, in view of the cube, sees the face drawn with the material, and sees it removed when you remove it.
- [x] **Override a colour and the second viewer sees it change.** In the PBR tab change the base colour (or the roughness) of the face: it changes in your view and, within a second, in the second viewer's. Change it again and
      watch: the second viewer follows to the last value. Clear the override (reset the face's change): the face goes back to the material's own colour in both.
- [x] **Relog and both still see it.** Both avatars log out and in. The cube, its material and its override are drawn as before, in both views, with the override showing from the first frame or soon after.
- [x] **A mixed object.** Make a cube with one face a PBR material and another face a legacy texture with a Blinn-Phong material (bump, shininess). Both faces look right in both viewers, and the legacy face is unchanged by the PBR face.
- [ ] **Cool VL Viewer, default renderer, shows the fallback.** Log in with Cool VL Viewer in the same region, with its PBR renderer off: the PBR face shows its legacy texture and colour, or the material's base colour when its own texture is blank (it does draw PBR in its PBR renderer, next item), the object is otherwise normal, and nothing
      is reported as an error.
- [ ] **Cool VL Viewer, PBR renderer, draws the material.** In Cool VL Viewer's graphics preferences tick the PBR renderer (OpenGL 3.1 or better; restart if it asks): the face is drawn with the material, an override made in Firestorm follows within a second, and its material editor opens, saves and applies a material. Record anything that differs; this is not run anywhere yet ([viewer-support.md](viewer-support.md#cool-vl-viewer-as-read)).
- [ ] **PBR terrain.** Every viewer is told the region's materials when it has a set (ADR 0043 point 5), Cool VL Viewer included: with its default renderer, does the terrain draw (it composites from the materials' base colour textures), and with its PBR renderer, does it draw as in Firestorm? Record a screenshot of each.
- [ ] **PBR terrain, Cool VL Viewer and transform-only changes** (ADR 0043's recorded limit: Cool VL Viewer reads a region's terrain overrides only when a handshake changed its terrain ids or heights). With two Cool VL Viewers in the region, change only a transform in Firestorm's Terrain tab and Apply: do both Cool VL Viewers follow? Record the result either way; if they do not, say so, and the owner decides whether the null-id handshake candidate is built.
- [ ] **PBR terrain, Cool VL Viewer logging in to a region that has a set.** Log in with Cool VL Viewer while a material set and a transform exist: is the transform there at arrival, or only after the next change? Record it (the order-of-arrival case: the viewer may be handshaken before it holds `ModifyRegion`, and reads the overrides only when its terrain changed).
- [ ] **A copy-only material from the inventory.** Take a material that is copy-only (no modify, no transfer) and apply it to your own object: it applies, and **the item is in the object's Contents** afterwards.
      - As noted previously, if I created the material that's not the case, if my active perms are that then it does.
- [x] **Someone else's object.** The second avatar, who may not edit your cube, tries to apply a material or an override to it: nothing changes in either view, and the second viewer's panel shows the cube as it was.
- [-] **Edit a material in an object's Contents.** Open a material that is in the cube's Contents, change a value, Save: the face drawing it changes, in both viewers.
      - No change to the instance on the prim. A relog shows the one in the Prim Inventory to still have the modified values. However I think this makes some sense: assets are immutable, so thus saving a material creates a new asset, while the surface still referenecs the older asset.
- [x] **Take it and rez it.** Take the cube into your inventory, rez it again: the materials and the overrides are on it, in both viewers.

### PBR from scripts

The functions and rules are tested through the compiler and the VM (`GltfMaterialFunctionTests`); what a viewer draws is the owner's check, with **Firestorm's OpenSim build**, two avatars in one region
([pbr-materials.md](pbr-materials.md#what-a-script-sees)). Record anything that differs.

- [x] **A script sets a base colour that both viewers see.** In a cube that has a material applied to a face (any saved material), put a script with
      `llSetLinkGLTFOverrides(LINK_THIS, 0, [OVERRIDE_GLTF_BASE_COLOR_FACTOR, <1.0, 0.0, 0.0>]);` in `state_entry`. The face turns red in your view and, within a second, in the second viewer's. Change it again from the script
      (a touch that picks another colour): both follow. Relog: the colour is still there.
- [x] **`llSetRenderMaterial` by the name of a material in the contents.** Put a saved material named `bark` in the cube's Contents with a script that calls `llSetRenderMaterial("bark", ALL_SIDES);` on touch: touching draws every
      face with the material in both viewers. `llSetRenderMaterial(NULL_KEY, ALL_SIDES)` takes it off again. A name that is not in the contents, or the name of a texture, prints an error on the debug channel and changes nothing.
- [!] **A key you were not given.** `llSetRenderMaterial("<the key of a material that is not in the cube's Contents>", 0)` **applies** (a key is taken as it is, as a texture key is in `llSetTexture`; the Second Life wiki says a UUID has no new asset-permission consequences). Only a **name** needs the material to be an item in the cube's Contents: a name that is not there, or the name of a texture, prints an error and changes nothing.
      - Halcyon commit af9970c9: A key is a direct bypass, does not require the asset to be in the prim or prim owner's inventory. This is expected is it not? This is how texture script commands work...

### Unicode text

The harness (`UnicodeCorpusViewerTests`) drives two LibreMetaverse viewers through chat, instant messages, object and folder names and a script, and reads the text back; it cannot type with a real keyboard or draw a glyph. These are the owner's checks with
**Firestorm's OpenSim build** (and Cool VL Viewer where it has the item), two avatars in one region, a font that has the characters (a Latin accent, Greek, Cyrillic, Arabic or Hebrew, a CJK character and an emoji). Record anything that differs ([unicode.md](unicode.md)).

- [ ] **Chat and IM.** A says in local chat, and then sends B an IM, a line of each: "Café Éric", "Привет", "你好", an Arabic or Hebrew line, an emoji "😀🐟", a family emoji (several people joined) and a mathematical letter "𝐀𝐁𝐂". B sees each exactly as written, in the chat window and the
      IM window, and in the chat log file. A line of about 600 CJK characters is cut at a whole character (no question mark or box at its end).
- [ ] **A prim with a name and a description in other scripts.** Rez a cube, rename it "Café 你好 😀" and give it a description in Greek; close the edit floater, select it again, and relog: both are as typed, in the build tool, in the object's hover tip and in B's view.
- [ ] **Inventory.** Rename an inventory item and make a new folder with an accent, a CJK character and an emoji in the name: each shows as typed after you close and reopen the inventory and after a relog.
- [ ] **A notecard and a script.** Make a notecard with a line in Cyrillic, one in Hebrew and an emoji; save, close, reopen: it is unchanged. In a script put `llSay(0, "Café 你好 😀");` as a string and Save: it compiles and says it, to B as well. A stray emoji outside a string is a compile error that **names the emoji**, not a .NET message about UTF-32.
- [ ] **The avatar picker finds an accented display name.** B sets a display name that begins with an accented letter ("Éric Zébre" plus a few random letters). A opens Add Friend (or Pay) and types "Éric": B is in the list with the display name and the user name. A name in a script with no Latin letter
      (a CJK display name) is found by its characters. Typing "!!" or two emoji finds nothing. Record anything that differs.
- [ ] **A single-name account.** The operator makes an account with a first name alone (`halcyon-admin user create --first Bob`). It logs in with "Bob" and no last name (Firestorm's username field, "Bob"): the name tag, the profile and the friends list show "Bob", never "Bob Resident"; `llGetUsername` says "bob".
- [ ] **A region and an operator's terminal.** With a region whose name has an accent or an emoji in it (the operator makes one through `halcyon-admin region create`): the map shows it, a teleport by its name works, the region's log lines name it in UTF-8, and `halcyon-admin region list` prints it (an emoji family prints with question marks: see unicode.md).
- [ ] **A saved region archive keeps its names.** The operator saves the region (`halcyon-admin archive save`) with the prim above in it and loads it into an empty region (`archive load`): the prim has its accented, CJK and emoji name again, and the archive's own entry name is not a row of question marks.
- [ ] **What Firestorm will not type.** In the login screen's username field an accented letter or an emoji cannot be typed (the field accepts ASCII only): that is the viewer's limit. Everywhere else in the viewer (chat, names, notecards, the picker) it can.

### Look-alike names

The harness (`LookalikeNamesViewerTests`) logs two LibreMetaverse viewers in with a Cyrillic and a CJK name, reads their names back through chat, instant messages and a script (`llKey2Name`, `llGetUsername`), logs in with a decomposed spelling and is refused for a look-alike spelling, makes the console refuse a look-alike account and a viewer's create-group request refused with one message. It cannot type into **Firestorm's login field** (ASCII only) or read a name tag.
**Firestorm's OpenSim build**, with a client or script that can send a non-ASCII name to `login_to_simulator` for the first item (the operator makes the accounts with `halcyon-admin user create`).

- [ ] **A Cyrillic account name.** The operator makes an account with a Cyrillic first and last name. It logs in (not through Firestorm's own login field, which cannot type it) and its name shows in a name tag, the people list and chat as typed. Record how the login was done.
- [ ] **The account name anchor.** With Preferences > User Interface > Name Tags > "Show usernames" on and display names on, a name tag reads "Display Name (username)" with the user name in lower case, `first.last`.
- [ ] **A look-alike group is refused.** One avatar creates a group "Pirates plus random letters"; another tries "P1rates" (digit one) with the same letters and "Рirates" (a Cyrillic capital Er): each shows the alert "That group name cannot be used." and nothing is charged. A group called "Halcyon Helpers" is refused the same way.
- [ ] **A look-alike account or region is refused by the operator tools.** `halcyon-admin user create --first B0b --last Smith` beside an existing "Bob Smith", and `halcyon-admin region create` with a name that looks like another region's, are each refused with "That name cannot be used.", and `--allow-reserved-name` for a reserved name needs `names:override`.
- [ ] **Display names are free.** An avatar sets the display name "Bоb" (a Cyrillic "о") and "ᴍɪᴋᴇ": both are accepted; `halcyon-admin names lookalikes --name Bob` finds the first.
- [ ] **A single-name account** (as in the Unicode text block) still logs in with its first name and no last name, and a "Resident" look-alike last name is refused.

### llSetEnvironment

The harness (`ScriptEnvironmentTests`) runs a script that sets the environment as a god's and as a stranger's, and reads what a second viewer is sent (`RegionInfo`, then `ExtEnvironment`), what the same viewer is
sent when a script loops, and what survives; it cannot draw. These are the owner's checks, in **Firestorm's OpenSim build**, as an estate manager (or the estate owner) on a region and the owner of a parcel in it that has
an environment of its own ([environment.md](environment.md#llsetenvironment)). Use World > Environment > "Use shared environment" first, so that what you see is the region's and not a personal setting.

- [ ] **A script changes the region's sky.** A cube with a script that calls `llSetEnvironment(<-1,-1,-1>, [SKY_GAMMA, 4.0, SKY_STAR_BRIGHTNESS, 400.0])` on touch (it returns `ENV_OK`, 1: say it). The sky changes in **both** viewers at once, without a relog;
      the floater World > Environment > Region shows the new values, and `llOwnerSay(llList2CSV(llGetEnvironment(<-1,-1,0>, [SKY_GAMMA])))` says 4.0.
- [ ] **The water too.** `llSetEnvironment(<-1,-1,-1>, [WATER_FOG, <0.1,0.4,0.3>, 3.0, 5.0, WATER_FRESNEL, 0.5, 0.5])`: the sea changes colour in both viewers.
- [ ] **A parcel.** The same, with `<128,128,20>` (a point of your parcel): your parcel's sky changes, a neighbouring parcel's and the region's do not; walking across the boundary changes the sky back and forth.
- [ ] **A texture by name.** Put a texture named "my-clouds" in the cube; `llSetEnvironment(<-1,-1,-1>, [SKY_CLOUD_TEXTURE, "my-clouds"])` shows the texture on the clouds in both viewers. A name that is not there returns -6 and prints a
      line on the debug channel that does not repeat the name.
- [ ] **The empty list.** `llSetEnvironment(<-1,-1,-1>, [])` puts the sky and water back as the region's day cycle has them, in both viewers.
- [ ] **The day cycle is not rewritten.** After a script's change, open World > Environment > Region > the day cycle in the editor: it shows the sky **with** the script's values (it is what the region shows); close it **without saving**,
      send the empty list, and open it again: the editor shows the original. Then change something in the editor and save it **while a script's change is in place**: the script's values stay in what you saved (you saw them),
      and a later empty list changes nothing (a person's change removes the layer).
- [ ] **Who may.** A second avatar who is not an estate manager touches a cube they own with the same script: the call returns -9 and nothing changes, and a parcel that is not theirs answers -9 too; with "Allow parcel environment"
      off, the parcel owner's script gets -9 and the estate manager's does too.
- [ ] **An attachment** with the script, worn by an estate manager, changes the region; worn by a stranger it returns -9.
- [ ] **A loop.** A script that calls `llSetEnvironment` 100 times in a row with different values returns `ENV_OK` about ten times and `ENV_THROTTLE` (-8) for the rest, goes on without a script error, and the second viewer's sky
      follows (it does not freeze); a second later it may call again.
- [ ] **A restart.** Restart the region (or take it offline and online): the script's sky is still there in both viewers.
- [ ] **A region archive.** Save an OAR while a script's change is in place and load it after sending the empty list: the archive's environment is the day cycle's, without the script's values.

### Retired viewer paths

The harness (`ViewerAssetTests`, `RetiredInventoryUdpTests`, `EnvironmentTests`, `PbrMaterialInventoryTests`) sends the retired messages and asks for the retired capability, and checks that the modern paths answer; it cannot show that a
real viewer does not need what went. These are the owner's checks, once in **Firestorm's OpenSim build** and once in **Cool VL Viewer** (Kokua too if you run it: it has none of these paths) on a fresh Compose grid with the inventory service
([legacy-viewer-paths.md](legacy-viewer-paths.md) says which source each rests on). Watch the viewer's log (Advanced > Show Log, or the log file) for the lines named below.

- [ ] **Assets over `ViewerAsset`, none over UDP.** Log in and walk around a busy region: sounds play, animations run on avatars, a landmark teleports, wearables load. The log has no "UDP" asset-transfer lines and no repeated "asset request fails".
      In Cool VL Viewer, leave the debug setting `UseViewerAssetCap` on (its default); with it off the viewer asks for assets over UDP and gets "missing from database".
- [ ] **Still over UDP: a script and a notecard in a prim.** Open a script and a notecard inside an object you own, in both viewers: both load. This is the item transfer, which stays. Open the estate's covenant (World > Region/Estate > Covenant): it loads.
- [ ] **Avatars still bake.** Wear and remove a shirt, change shape, and look at another avatar in the other viewer: the textures appear (avatar baked textures still use UDP `RequestImage`).
- [ ] **Inventory without UDP fetch.** Log in with an empty viewer cache (`--purge` or Preferences > Network & Cache > Clear Cache), open the inventory, open a folder with many items, the Library, Received Items: every folder fills. In Firestorm's Develop
      menu, the item "HTTP Inventory" stays checked; in Cool VL Viewer's debug settings `UseAISForInventory` stays 1. If either is switched off the viewer asks over UDP and gets no answer: that is expected.
- [ ] **Links through AISv3.** Wear an outfit from My Outfits (it links into Current Outfit), add a link to a favourite (Alt-drag an item to Favorites), delete the link: the folders update and the log has no "LinkInventoryItem" or timeout line.
- [ ] **Still over UDP: create, move, copy.** Make a new notecard and a new script in a folder, drag an item to another folder, copy an item to the Trash and back, create a new folder (Cool VL Viewer: right click > New Folder): all work.
- [ ] **No Windlight capability.** World > Environment shows the region's EEP sky and water in both viewers; the log has no "Using legacy Windlight caps" line. Change the region's sky as an estate manager: the other viewer follows.
- [ ] **A task inventory still lists.** Open an object's Contents tab in both viewers: Cool VL Viewer lists it over UDP and Firestorm over the `RequestTaskInventory` capability; both show the same items.

More owner checks (the UDP asset-by-id refusal, an agent refused when Aperture is down, the `[Environment] Enabled` key, the retired-message notices), same two viewers.

- [ ] **Cool VL Viewer, early assets.** Log in to a region with a fresh viewer cache: some early assets (terrain assets, the first wearables) may be missing on this first login, because the viewer asks for them over UDP before it has its capabilities and the region answers "unknown asset" (`Advanced > Show Log` may show "missing from database"). This is not worked around: it is a viewer-side matter ([legacy-viewer-paths.md](legacy-viewer-paths.md#2-udp-asset-transfers)); record what is missing and whether it appears on the next login.
- [ ] **Aperture down at login.** Stop Aperture, then try to log in with Firestorm: the login is refused with "This grid's asset service is unavailable. Please try again later." (a grid with another region the viewer can be placed in puts it there instead), and the region logs one error that Aperture could not be reached and a line that it refused the agent. Start Aperture again and log in anew: the login works, `ViewerAsset` is in the seed and assets come over HTTP.
- [ ] **A kept `[Environment] Enabled = false`.** On a region whose `Halcyon.toml` still has it, World > Environment still shows the EEP sky and water; the region logged one start-up warning that names the key.
- [ ] **A legacy inventory path gets one alert.** In Firestorm switch the debug setting `UseHTTPInventory` off and relog: one alert says to turn on HTTP inventory, and the region's log (at Info) has no "unhandled packet" line per fetch.

### Terrain PBR (ADR 0043)

Automated: `PbrTerrainTests` (a manager sends `texturedetail`, `textureheights`, `texturecommit` and POSTs overrides; a second viewer is sent the four material ids in its handshake and GETs the same overrides; a relog keeps both; a stranger's POST and
message change nothing; hostile bodies are refused; four textures clear the set; the announcement), `TerrainModifyRegionTests`, `TextureDetailTests`, `TerrainHandshakeTests` and `ArchiveTerrainMaterialsTests` in the region's unit tests. What a real viewer draws and
does is the owner's check, with **Firestorm's OpenSim build** (two accounts in one region, one of them an estate manager) and, where it says so, **Cool VL Viewer**; the region's database has had region upgrade 4.

- [x] **The Terrain tab offers materials.** As the estate manager open World > Region/Estate > Terrain in Firestorm: the **material** check box is there and, with it ticked, the transform panel (scale, rotation, offset for each slot). A region
      whose database has not had region upgrade 4 shows neither.
- [x] **Four materials, a transform, Apply.** Pick four material items from your inventory (they need copy, nothing else), set a scale or a rotation on one slot, press Apply. The terrain changes to the four materials by height.
- [x] **A second Firestorm sees it.** A second avatar's Firestorm in the same region draws the same terrain, with the transform, within a few seconds, without a relog.
- [ ] **Log in fresh.** A third avatar logs in to the region for the first time: the terrain is drawn with the materials **and the transform at arrival** (the order-of-arrival case: the viewer may be handshaken before it holds `ModifyRegion`; the region sends one more handshake when its `SimulatorFeatures` request comes).
- [x] **Relog and a restart.** Log out and in as the manager and as the others, then restart the region (or take it offline and online): the materials and the transform are still there, and the Terrain tab shows the same four materials.
- [-] **Back to textures.** The manager unticks the material check box, picks four textures and presses Apply: the PBR set is gone, the textures are drawn for everyone, and the manager was told the terrain materials were cleared.
      - Halcyon commit 1293429f. Clearing the checkbox the textures were blank. Setting new textures and hitting apply the dialog refreshed to show the checkbox active again and the PBR materials selected. Can't go from PBR to textures.
- [x] **Someone who is not a manager.** A third avatar who is no estate manager opens the Terrain tab: the controls are disabled, and nothing changes for anyone.
- [-] **A material the manager has no copy of.** Try to Apply with a material that is no-copy: it applies, as a texture does on the non-PBR terrain (Second Life could not be measured). A material the region cannot read, or a message that is not four materials, is still refused with "The terrain materials could not be set." and the terrain stays as it was.
      - Halcyon commit 1293429f. Applies no problem.
- [ ] **An archive.** Save an OAR from a region with PBR terrain and load it on an empty region (or after switching the first back to textures): the terrain, its materials and its transform come back.
- [ ] **Cool VL Viewer, a transform-only change.** With two Cool VL Viewers in the region, change **only** a transform (not a material): note whether the second Cool VL Viewer follows. It re-reads the overrides only when a handshake changed its terrain ids or heights (a recorded limit, [pbr-materials.md](pbr-materials.md#known-limits-of-terrain-pbr)): if it does not follow, say so, and the owner decides whether to build the null-id handshake. (The other Cool VL Viewer terrain lines, its default renderer and PBR renderer, and arriving with a set, are in "PBR materials" above.)
TESTED ON

- Firestorm 7.2.5 (81788) Oct 19 2026 14:34:24 (64bit / AVX2-LTO) (Firestorm-Releasex64) with OpenSimulator support

### Retired UDP inventory writers

Automated: `AisTests` in the inventory service's unit tests (the folder rules, the item rules and the failed-write answers the five handlers' tests pinned, each shown to fail when its rule is broken: [inventory/udp-writers-migration.md](inventory/udp-writers-migration.md)),
`TransferPermissionsTests` (every item update goes through the real `InventoryAPIv3` capability), `RetiredInventoryUdpTests` (the five messages change nothing, one alert, the same changes through AIS work) and `RetiredPacketNoticesTests`. What a real viewer
does with AIS on, and with it off, is the owner's check, in **Firestorm's OpenSim build** and in **Cool VL Viewer** on a fresh Compose grid, with the debug settings at their defaults (Firestorm `FSUseAis3Api` on, Cool VL Viewer `UseAISForInventory` on).

- [ ] **Rename.** Rename an item and a folder (F2, or right click > Rename), relog with an empty viewer cache: both keep the new name. The viewer's log has no "UpdateInventoryItem" or "UpdateInventoryFolder" line and no AIS error.
- [ ] **Move to the Trash and empty it.** Delete an item and a folder (they go to the Trash), open the Trash, then Empty Trash: the Trash empties, the Trash folder itself stays, and a relog shows it still empty.
- [ ] **Delete one thing from the Trash.** Delete a single item and a single folder from inside the Trash (right click > Delete, or Purge Item): they go and the others stay.
- [ ] **Delete a folder.** Delete a whole folder with items and a sub-folder in it from the Trash: everything in it goes. Delete a saved outfit in My Outfits (and, in Firestorm, a folder in Wearable Favorites): it goes without the region refusing it.
- [ ] **Purge.** Right click a folder in the Trash > Purge Item (Cool VL Viewer: Empty Trash from the menu, or the Lost And Found equivalent): the folder's contents go.
- [ ] **Permissions on an inventory item.** Take an object into inventory, open its Properties and untick Modify for the next owner, and tick Anyone > Copy; relog: the masks are kept. Untick Anyone > Copy again: it stays unticked. Give the object to a second avatar, who rezzes it: it has the next-owner permissions.
- [ ] **A worn item.** Wear an object, wait about five seconds (the service reads what is worn from the region's attachment list, which is written a few seconds after a wear or detach), change its next-owner permissions: the viewer is told "To change an attachment's permissions, you must first drop it or detach it." (the change is refused, the viewer shows the item as it was). Detach it, wait about five seconds again, change it: it takes.
- [ ] **Permissions on an object's contents.** Rez an object, open its Contents, change the permissions of an item inside (a notecard: Properties > next-owner Modify), and relog or re-edit: the change holds. (This is the task inventory, which stays over UDP: it shows the retirement did not touch it.)
- [ ] **The unhappy case: AIS off.** In Firestorm turn the debug setting `FSUseAis3Api` off (in Cool VL Viewer `UseAISForInventory`), relog, and rename an item: one alert says to turn on HTTP inventory (and AIS), the rename does not persist, and the region's log (at Debug) has one line per message type that names the agent and no per-packet
      "unhandled packet" line. Moving, copying and creating items and folders still work. Turn the setting back on and relog: everything is as it was before.

### Region crossings

Automated: the four `CrossingSmoothness...Tests` fixtures (a headless viewer crosses the border walking, running, flying, jumping and seated on a scripted vehicle, east and west, and the pop, dip, speed change and time to the first update of the new region are held to
a baseline: [crossings.md](crossings.md)), `CrossingBridgeTests` (no fall through the bridges) and `CrossingMetricsTests` and `CrossingAnalysisTests` in the region's unit tests. What the eye sees, which the harness cannot, is the owner's check, with
**Firestorm's OpenSim build** on the test world (the seed world's two regions, border path and crossing bridge).

- [ ] **Walk, run and fly over the border, both ways.** Along the border path (y = 128) and the crossing bridge (y = 122): the avatar does not stop, dip, step back or flicker at the border, and the legs keep walking. Note anything you see, and which of the three.
- [ ] **Fly fast.** Fly across the border with the fly boost held (and, with a second avatar standing in the neighbour, watch that avatar from the first one's side): the avatar keeps its speed and heading.
- [ ] **A vehicle with you on it.** Sit on a vehicle that goes over the border (the harness's `crossing-vehicle.lsl`, saved into a physical box, with SPEED set to 10, 20 and 40): the vehicle does not jump, stall or lurch at the border, and keeps its speed. **Record** the speed at which you first see a glitch, and what it is (a stop, a snap back, a jump ahead, the camera, the avatar falling off the seat).
- [ ] **The debug setting.** Repeat the vehicle at the speed that glitched with `FSExperimentalRegionCrossingMovementFix` set to 0 and then to 1, and say which is smoother (Firestorm's own mitigation, see [crossings.md](crossings.md#what-the-viewers-do-at-a-border)).

### What a region checks of another region

Automated: `ArrivalSessionCheckTests` and `ArrivalSessionGateTests`, `NeighbourRegistrationTests`, `RegisteredRegionsTests`, `ForgedCallbackTests`, `Object2DeleteGuardTests`, `PendingCrossingStoreTests`, `RemoteObjectTests` and `RemoteAgentDataTests` in the region's unit tests,
and the headless viewer's `LoginTests`, `GroupTests`, `NeighbourTests`, `CrossingBridgeTests` and the `CrossingSmoothness...Tests` fixtures (a login, a teleport-free crossing walk, run, fly, jump and a scripted vehicle, with the numbers held to the baseline in [crossings.md](crossings.md)).
What the eye sees, which the harness cannot, is the owner's check, with **Firestorm's OpenSim build** on the seed world's two regions.

- [ ] **Log in, then cross the border on foot and by vehicle, both ways.** Nothing stops, dips or steps back at the border, and no alert says "could not verify your session". A second avatar in the neighbour sees you arrive.
- [ ] **A teleport from one region to the other** (map or landmark): it arrives as before, and the same alert does not appear.
- [ ] **Wear attachments, then cross.** Wear a few attachments (one scripted: a HUD-less scripted prim is enough), cross the border: every one is still worn and a scripted one still works a moment after you arrive (it is compiled again on the new region the first time).
- [ ] **A scripted vehicle with a passenger,** the first time it enters a region the script has never run in: the vehicle arrives with you on it and its script starts within a second or two (note how long).
- [ ] **Your active group after a crossing.** Select an active group, cross the border: the group name above you and in the title is still yours, and group-only actions that need the active group (rezzing a group-shared object, for one) still work.
- [ ] **Restart the neighbour,** wait for it to come up, and walk to it: the border opens (the regions find each other in either order of start; if the map shows the neighbour but the border stays closed after a minute, say so).
- [ ] **Stop the user server for a minute and teleport.** The teleport is refused with the session alert and nothing breaks; start the user server and the next teleport works.

### Crossing: run state, flight speed, the fly boost

Automated: `AvatarPhysicsStateTests` (a new physics character runs when the avatar was told to), the flying and running tests in `JoltPrimTests.Characters.cs` (an avatar goes as far west as east) and the `CrossingSmoothness...Tests` fixtures (speed at the border, running and jumping speed change, flying 15.36 m/s both ways); [crossings.md](crossings.md).
The eye and the real viewer settle three things:

- [ ] **Run across the border.** Turn Always Run on, run across the border (both ways): the speed does not drop at the border. Note it if the avatar stutters or slows.
- [ ] **Fly east and west.** Fly level for the same distance east and then west (Firestorm's speed meter or a stopwatch over 100 m): the same speed, about 15 m/s.
- [ ] **The fly boost in Second Life, a question for the owner.** In Second Life itself (the target speed depends on it), fly level in a straight line over a long distance with Always Run **off**, then **on** (and with the Shift key or a double tap held), and time it: does the flying speed change with run on? Halcyon gives a flier 15.36 m/s with or without it
  (a walker 3.84, a runner 7.68). If SL gives a faster flight with run on, say the speed: it is a one-line change in `JoltCharacter.VTargetWithRunAndRamp` and `ScenePresence.AddNewMovement` and a guard.

### The grid's currency, prim limits and export

Automated: `SimulatorFeaturesTests` (the login response's `currency`, the region's `currency` and the three prim limits for the world's 256 and 10), `SimulatorFeaturesPerRegionTests` (each region of one process announces its own limits and its own money module's symbol), `SimulatorFeaturesModuleTests` (`ExportSupported` default true and the override), `GridPlanTests` (one answer to both processes) and `ResidentDefaultsTests` in the unit tests. What a real viewer shows is the owner's check, with **Firestorm's OpenSim build** and, where it says so, **Cool VL Viewer**; the grid is the Compose test grid or one made by `halcyon-admin grid init` (both say `hal$`).

- [ ] **The login screen and the balance say `hal$`.** Before logging in the balance shows `hal$`, and every price in world (a for-sale object, the upload fee, a classified) shows `hal$`, not `OS$` and not `I'z$`.
- [ ] **A grid with its own symbol.** Set `currency_symbol` in the user server's file and `[Economy] CurrencySymbol` in the region to the same text, restart, and the login screen, the prices and a payment's chat message all show it. Set only the region's: the login screen shows `OS$` until the user server's is set too.
- [ ] **The region info floater** (World > Region/Estate) shows the maximum prim sizes 256 and 10 (the physical maximum is displayed only there). Set `max_prim_size = "512"` in the region file, restart, and it shows 512 and the edit tool stops at 512 m; the number of prims the region holds is unaffected (About Land > Objects shows the parcel's capacity, 45000 times its share of the area for a region whose file sets no `prim_limit`; a region with `prim_limit = "15000"` shows 15000 times its share, and no more than 15000 in any floater, because the statistics message reports the region's own count limit).
- [ ] **The edit tool.** Drag a prim's size in Firestorm's edit tool: it stops at 256 m. It does **not** stop a physical prim at 10 m (the viewer reads `MaxPrimScale` only); note what the server then does (a whole-object resize is clamped to 10 m, a single part is not: [viewer-support.md](viewer-support.md#prim-limits-per-region)).
- [ ] **A second region of the same process.** If a second region in the same simulator process has a different definition, its region info floater shows its own limits.
- [ ] **The Export checkbox.** With the default, the permissions panel of an object you created and own shows an **Export** checkbox; ticking it makes the everyone mask show `E`. With `[SimulatorFeatures] ExportSupported = false` the checkbox is gone for every object and export works only for what you own and created.
- [ ] **Cool VL Viewer** reads the same keys or ignores them without an error in its log.

### The UDP texture path serves baked textures only

Automated: `UdpTextureBakesOnlyTests` (a viewer fetches another avatar's bake, its own new bake straight after `UploadBakedTexture` and a bake the cache named, over UDP; a texture that is in the store but is no one's bake gets `ImageNotInDatabase`
and is served through `ViewerAsset`; a cancel gets no answer), `ServableBakeTests`, `NonBakeImageNoticeTests`. What a real viewer draws is the owner's check, with **Firestorm's OpenSim build** and **Cool VL Viewer**, two accounts in one region
([legacy-viewer-paths.md](legacy-viewer-paths.md#1-udp-texture-download-kept-for-baked-textures-only) has the rule).

- [ ] **Bakes load.** In each viewer, look at the other account's avatar, and at your own: skin, clothes and hair are not grey. Wear and remove a shirt, change shape, change outfit and change back: the avatar re-textures each time, with no grey body.
- [ ] **Scene textures load over HTTP.** With the viewers' defaults, walk around a textured region: the scene's textures arrive. The region's log (at Debug) has no line "asked for a texture over UDP that is not a baked texture".
- [ ] **HTTP textures off: scene textures stay grey, bakes load.** In each viewer set the debug setting `ImagePipelineUseHTTP` to 0 (Firestorm's Develop menu has it too), relog and look around: scene textures **stay grey; this is expected**, avatars' bakes still load, and the region's log has one Debug line per circuit that names the agent. Switch it back on and relog: the scene loads.
- [ ] **A log-in with a cache hit.** Log in as the account you changed outfit on and changed back (so the bake cache names an older bake than your current appearance), with an empty viewer cache: your own avatar is not grey when you arrive.

### Click-to-walk (the viewer's "Go here")

Automated: `AutoWalkTests` and `AutoWalkPresenceTests` (the decoding of the `autopilot` message, the arrival, stuck and time rules, the cancelling by a movement key, the stop control, who may ask and how often) and `AutopilotTests` (a headless viewer's `AutoPilotLocal`: it ends within a metre of the target, in a straight line, in a plausible time, runs when Always Run is on, stops on a movement control, and stops in front of a wall). What a person sees is the owner's check, with **Firestorm's OpenSim build** and **Cool VL Viewer**, on ground with a wall or a building to walk round; the walk is a straight line and does not find a way.

- [ ] **Go here across a room.** Right-click the floor on the far side of a room (or open ground), choose Go Here (Firestorm: the land menu's Walk To / Go Here entry): the avatar walks there in a straight line with the walk animation, and stops about a metre short of the spot, standing, with no sliding. Turn Always Run on and do it again: the avatar runs.
- [ ] **Go here behind a wall.** Pick a spot on the other side of a wall (or a building) in line with the avatar: the avatar walks up to the wall and stops there, a few seconds after it touches it. It does not go round, and it does not go through. **This is how it is meant to be** (no wayfinding yet); say if it does anything else (jitters against the wall for longer than about five seconds, walks along it).
- [ ] **A key cancels it.** Start a Go Here to a spot twenty metres away and, while the avatar walks, tap an arrow key (or W): the avatar stops at once and does not resume; click again and it walks again. Clicking the ground with Go Here again while walking turns it to the new spot.
- [ ] **Sit and teleport cancel it.** Start a Go Here and sit on a prim (or teleport within the region): the avatar does not walk on after it sits, and does not run off after the teleport.
- [ ] **Double-click to walk is unchanged.** Double-click the ground (Firestorm: Preferences > Move & View > "Double-click to walk"/the Move menu): the viewer walks the avatar itself, as before; it stops at the spot or a wall as before.
- [ ] **Towards the border.** Pick a spot in the next region (the map, or a point past the border): the avatar walks to the border and crosses it as for a held key, then stands in the next region; it does not walk on to the spot there (not built). Note what you see.
- [ ] **Flying.** Fly, then Go Here at a spot above the ground: the avatar flies there in a straight line (note whether the viewer's own flight controls differ).

### Brief 63d: riding a platform across a border (stages A, C5 and C7)

Automated: `SeatedCrossingRefusalTests` and `CrossedFirstTests`, `StandingRiderCollectionTests` and `RideAlongDepartureTests` (a standing rider goes with its ride, every refusal), `RideAlongLateRiderTests` (a rider whose viewer is late goes with it) and `RideAlongCornerTests` (the corner of the region) in the region's unit tests, the seed world's tests for the platform (`SeedWorldTests.RidePlatform.cs`), and the `[Explicit]` characterisations and guards of `CrossingPlatformTests` and `CrossingSmoothnessStandingTests` (a headless viewer seated on, standing on, and beside the platform, the standing one at 2, 10 and 20 m/s; their messages are in `artifacts/crossing/`: [crossings.md](crossings.md#riding-a-platform-across-a-border-handoff-brief-63d-stage-a), [a standing rider crosses with its ride](crossings.md#a-standing-rider-crosses-with-its-ride-adr-0050-points-6-7-and-8-handoff-brief-63d-c-stage-c5), [a rider whose viewer is late](crossings.md#a-rider-whose-viewer-is-late-goes-with-its-ride-2026-12-11-handoff-brief-123-item-a5-stage-c7)).
What the eye sees is the owner's check, with **Firestorm** on the test world (the platform is in region A, 30 m west of the border, on the lane y = 104, with a sign beside it at 221, 107), the camera locked on the platform (Alt-click it). Do each twice, east and west of the border being the two halves of one trip. **Do the standing checks with the preference "Stop when error gets too large" (Preferences, Move & View, Movement) on and again off**, and say which, because the viewer's own correction of an avatar it thinks has strayed is part of what you see.

- [ ] **Sit on it.** Click the platform ("Ride"). It leaves 2 s later, runs 60 m east over the border and back at 2 m/s. *Good:* it keeps its speed through the border, with no stop and no catch-up, and you stay seated. **Record** a jerk (a stop, then a catch-up), and whether it was going east or west. (Seated riders are unchanged by stages C5 and C7; the seated jerk is the move target's, [crossings.md](crossings.md#the-seated-jerk-the-move-target-and-a-rider-that-arrives-outside-the-edge-2026-12-11-handoff-brief-123-item-a5-stage-c6).)
- [ ] **Stand on it, at 2, 10 and 20 m/s.** Right-click it, Touch (or say `/7062 go`), step onto its middle within 5 s and stand still; then change its description (Edit, General) to `<10.0, 60.0, 1.0>` and `<20.0, 60.0, 1.0>` and do it again. *Good:* you ride across with it at each speed, within half a metre of where you stood on it two seconds after the border, with no wall, no fall, no dip and no step back at the border. **Record** which you see: left standing on the boundary, fell to the ground, stopped at the line, came with it but a step behind (how far), or came with it, and the speed and the direction.
- [ ] **Two on it.** Two avatars stand on the platform (one on each side of its middle) and one more sits on it. *Good:* all three cross with it, the standers each where they stood on it. **Record** anyone who stayed behind or arrived off the platform.
- [ ] **A banned rider.** The owner of the land beyond the border bans one of two standing riders from that parcel (About Land, Access) before the trip. *Good:* the platform crosses with the other rider; the banned one is not taken and stays standing inside region A near the edge, **not** carried to the other side and put back. If the ban was added in the last 10 s, it may be refused at the gate instead: it is then left behind inside the edge, and for 10 s no platform takes it. **Record** where the banned avatar stood afterwards and whether it was moved.
- [ ] **Jump on deck at the line.** Standing on the platform as it crosses, jump as it passes the border. *Good:* you land on the deck, and are not left behind unless you were more than a second and a half in the air over something that is not the platform. **Record** whether you rode on.
- [ ] **Walk on it.** Standing on the platform as it crosses, walk, then run, along the deck, towards the edge behind you and back, and across the line. *Good:* you stay on the deck, at your own pace on it, with no step back at the border; if you step off the deck by more than a few metres you stay where you stepped off. **Record** a step back, a fall and a drift.
- [ ] **A late viewer.** Park the platform with its deck over the line (a start of its own within 4 m of the border, set in its description), cross the border on foot from the other region onto it, and have a second avatar start it (`/7062 go`) the moment you arrive, while your viewer is still loading the region (the first seconds after a crossing). *Good:* you cross with it, as a rider whose viewer arrived, and your viewer finds you on the deck, within half a metre of where you stood. **Record** a fall, being left on the boundary, or an arrival at the ground, and how many seconds after your arrival the platform left.
- [ ] **Alone.** Stand beside it and start it with `/7062 go`, watching it with the camera locked on it. *Good:* it crosses smoothly. A slowing of the platform at the border here would be its own, not the rider's.
- [ ] **Home.** After the trip it comes back to where it started, non-physical, and stops: you can walk up its 0.4 m step again. `/7062 home` sends it back early.
- [ ] **Speed and travel.** Change its description (Edit, General: `<speed m/s, travel m, round trips>`, for example `<10.0, 60.0, 2.0>`) and ride again: the speed, the travel and the number of round trips follow.

### Braking, camera pitch, the climb, the fall ladder, chat across borders

Automated: `JoltPrimTests.AvatarBrakes` (the braking rule, its exemptions, check 18), `CameraPitchMovementTests` and `AvatarJumpPhysicsTests` (heading-only movement, the jump is half the hip height whatever the shape and the region's gravity), `JoltPrimTests.Climb*` and `AvatarClimbTests` (the climb, every refusal, every abort), `JoltPrimTests.FallAfterIdle` and `AvatarFallAnimationLadderTests` (the first move after an idle stretch, Halcyon's animation sequence by fall height), and the chat relay tests. What the eye and the hand decide is the owner's check.

- [ ] **Braking.** Land from a run, from a jump and from full-speed flight turned off; take a shove from a prim and a bot. *Good:* each stops in a body length or two, the flight-off stagger is about 5 m, a held key still walks on, and a slippery floor still skids. **Record** any stop that feels too abrupt or still slidey (the factor is `JoltCharacter.BRAKING_FACTOR`, 2.5).
- [ ] **Two avatars (check 18, after braking).** Walk into the second avatar and keep walking: it is pushed along (about 2.75 m in 4 s at a walk); let go: it stops within a step.
- [ ] **Camera pitch.** Point the camera straight down, press jump: a straight-up hop of about half your hip height (about 0.46 m with the default shape). Pitch up and down while walking, running and flying: direction and speed follow the keys, not the camera; no hop or crouch from pitch. Flying in third person: up and down only from the keys; **flying in mouselook: forward goes where you look, pitch included**. **Record** the jump height you see and any crouch on a pitch down (that would be the viewer's own animation).
- [ ] **The climb.** Jump at a crate and at a ledge of about 1.2 m: the avatar climbs up in about a second, shows the jump pose and ends with the Landing animation (the stagger); a 1.5 m ledge and a wall are refused (a plain hop); a running jump stays a jump; no climb on a banned parcel's top or within half a metre of a region edge; the cooldown is one second. **Record** the heights where a climb stops and whether the ending looks acceptable.
- [ ] **The fall ladder (Second Life and Halcyon).** Run this on both grids and send the capture back: which animation plays after a fall of each height, and whether Standing Up appears. Halcyon plays Landing after a fall over about 4.9 m.
- [ ] **Chat across a border.** Say, shout and whisper from a few metres either side of the border: the neighbour hears them (listens too); nothing crosses at a range the speech would not reach; speech type 3 is a normal say.

### Brief 63c-3: no gap where nobody simulates the avatar (the provisional root, 2026-12-07)

Automated: `ProvisionalRootTests`, `CrossingSuspendedTimeTests` and `CrossingCancelAndQueryTests` in the region's unit tests, and the `[Explicit]` characterisations of `CrossingSmoothnessTests` and `CrossingTargetsTests` (the latency table and the stop at the border at 0, 50, 100 and 250 ms one way: [crossings.md](crossings.md#the-provisional-root-handoff-brief-63c-3)). A headless viewer cannot see what the eye sees at a border, and cannot be far from the grid. This is the owner's check, with **Firestorm** on the test world and **the grid as far away as it can be from the viewer** (a distant machine or a network with 100 ms or more each way: the longer the one-way time, the longer the old crossing's gap and the more there is to see). The map lab's two regions, one each side of the border path, are enough. Do each both ways (east and west).

- [ ] **Run over the border and stop on it.** Run (or fly) toward the border, and release the keys as the avatar reaches the line. *Good:* the avatar stops within a step or two of where it would have stopped on the same spot in the middle of a region, and does not carry on for several metres, or lurch forward and snap back. **Record** how far past where you released it stopped, in steps, on the distant grid, and whether it differs from a stop in open air.
- [ ] **Turn at the border.** Run along the border path and turn hard as the avatar crosses (A then D, or the arrow keys). *Good:* it turns when you do, not a moment later, and does not keep its old heading for a stride. **Record** any late turn and its direction.
- [ ] **Fly, stop and hover on it.** Fly across at full speed and let go at the border. *Good:* the avatar comes to a stop (the flight brakes) at about the same distance as in the middle of a region. **Record** a coast of more than a few metres.
- [ ] **A crossing that is turned back.** Run at the border and press the opposite key straight away, several times, at the border. *Good:* the avatar goes back and forth over the line without ever freezing, flying off or standing doubled (an avatar that shows twice, one standing still); the viewer is never logged out. **Record** anything else.
- [ ] **Nothing is shown twice.** Watch another avatar (a second account or a bot) standing in the neighbour region while you cross to it, from the neighbour's side. *Good:* the crossing avatar appears once, at the border, and walks on; it does not appear, vanish and appear again, and does not move before it is shown. **Record** what you see.

### Brief 63c-4: vehicles cross cleanly (a rider's controls at the acceptance, 2026-12-07)

Automated: `HeldRideTests` in the region's unit tests, `RiderControlsAtACrossingTests` (two regions and a real script), and the `[Explicit]` `ATurnAtTheBorderWithAVehicle` and `TheScenariosWithLatency` (vehicle scenarios) of the headless viewer tests ([crossings.md](crossings.md#a-rider-is-held-from-the-acceptance-handoff-brief-63c-4-then-adr-0048)). A headless viewer cannot feel a steering wheel; this is the owner's check, with a steerable vehicle script (one that takes the driver's controls) on the distant grid.

- [ ] **Turn at the border.** Drive a vehicle across a border at speed and steer (left or right) as the vehicle crosses. *Good:* it turns when you press the key, not a moment later, and its path after the border is the path of the same turn in the middle of a region. **Record** a late turn, and the speed.
- [ ] **Hold a key across.** Hold the forward or the turn key from before the border to after it. *Good:* the vehicle goes on being driven without a pause; the key does not need releasing and pressing again. **Record** any stop.
- [ ] **Two crossings in a row.** Drive across a border and straight on to the next one. *Good:* the vehicle crosses at the second edge as it did at the first, without waiting for a rider's viewer, and nobody is left behind. **Record** whether the vehicle waited at the second edge, and for how long (a held rider, one whose viewer has not taken it over, does not hold the vehicle, [crossings.md](crossings.md#a-vehicle-carries-its-held-riders-on-adr-0048-points-1-2-3-and-8)).
- [ ] **A rider on a passenger seat.** Sit a second avatar on the vehicle, drive across. *Good:* both arrive on their seats and the vehicle goes on; the passenger sees the same as before. **Record** anything else.
- [ ] **A rider seen from the other side (ADR 0048, the held avatar).** Stand a third avatar in the region the vehicle drives into, near the border, and watch the vehicle cross with its driver and passenger. *Good:* the riders appear on their seats as the vehicle arrives, not a moment later, never flash standing or vanish, and their attachments are on them; each rider's own viewer arrives on its seat with nothing jumping. **Record** a rider shown late, standing or without attachments, and an instant message sent to a rider during the crossing that did not reach it.
- [ ] **A rider carried on, seen from the second region.** Drive with a passenger across two borders in a row (three regions), with a third avatar standing in the second region near its far border. *Good:* the passenger is on its seat when the vehicle arrives in the second region and goes on with the vehicle across the second border, shown seated the whole way, with its attachments, and the vehicle does not stop at the second border. **Record** a vehicle that waits at the second border, a passenger that is shown standing or vanishes, and what the passenger's own viewer shows. Do it with the passenger's viewer arriving normally, and again with it held back (a network cut before the border, restored after the second): *good:* it shows a teleport progress screen and arrives on its seat in the third region with its keys driving, no `AgentMovementComplete` flash in the first region, and no second avatar anywhere. **Record** what the viewer shows at the redirect (in Firestorm, in Cool VL Viewer and in the Second Life viewer), how long it took, and whether it is logged out. Not measured by a viewer; the headless harness's three-region run is in [crossings.md](crossings.md#measured-with-the-pointers).
- [ ] **A passenger who stands up on the way.** Sit a passenger, and have it stand up (right-click, Stand Up) just before the second border, then again once in the second region. *Good:* a passenger who stood up before the border stays where it stood and the vehicle crosses without it; one who stands up in the second region stands there and the vehicle goes on. **Record** a vehicle held back, a passenger carried on after standing, or one that vanishes.
- [ ] **A viewer that drops out during a ride.** Drive across a border and cut the viewer's network (unplug it, or block the viewer in the firewall) just before the vehicle reaches the line; restore it after 40 seconds. *Good:* the third avatar sees the rider stay on its seat with the vehicle for up to 30 seconds and then stand up and leave as at a logout; if the viewer comes back inside the 30 seconds it is sent to the avatar and takes it over; if not, it is told why only when the region it came from says the rider is not there (then the message names the late viewer), and otherwise it shows its own disconnect with no message from the region (a kick could log out a resident who is live in the region left). **Record** any message the viewer shows, whether it could log in again at once, and whether a viewer that was in fact live in the region left was ever disconnected.

### A late walker carried through several regions (ADR 0048 point 12, 2026-12-08)

Automated: `HeldRideTests.OnFoot` and `HeldAvatarRouteTests` in the region's unit tests, and the `[Explicit]` `AFlyingAvatarWhoseViewerArrivesAfterItHasReachedTheSecondBorder` of the headless viewer tests ([crossings.md](crossings.md#an-avatar-on-foot-whose-viewer-is-late-crosses-on-alone-adr-0048-point-12-a8-stage-5)). A real viewer's late arrival is the owner's check, with three regions in a row (A, B, C) and a second avatar standing in B near its far border.

- [ ] **Thrown across two borders.** Enter A on foot, and have a script (a launcher, `llPushObject`) send you east fast enough to cross B before your viewer's `CompleteAgentMovement` reaches B (a viewer on a slow link does this, or hold the viewer's network for a few seconds as the crossing begins and restore it). *Good:* the second avatar in B sees you arrive from A and go on across B's far border without stopping at it; your viewer shows the teleport progress screen once and puts you in C, standing, with your attachments. **Record** where you ended, and any stop at B's border.
- [ ] **A walker, not thrown.** Walk or run across A's far border and straight on to B's with your viewer's network held back, as above. *Good:* the same; the avatar does not keep walking through regions once it has crossed alone (it stands where it was put), and you can move at once when the viewer arrives. **Record** an avatar that walks on, or one that stays at the border of B.
- [ ] **The 30 seconds.** As above, keep the network held for 40 seconds. *Good:* the second avatar sees yours stand in the last region for up to 30 seconds and then leave as at a logout; the account can log in again at once. **Record** an avatar that stays longer.
- [ ] **A neighbour of the previous minor.** Only with a mixed grid: carry a late avatar to a border with a 10.0.x region. *Good:* it is kept inside the region it entered, as in 10.0.x, and the viewer's arrival finds it. **Record** anything else.

### Brief 123 item B3: giving an object away needs its owner's consent (ADR scripting/0006, 10.1)

Automated: `LslTransferOwnershipTests`, `LslTransferOwnershipConsentTests` and `ScriptConsentRegistryTests` (no real viewer). What only a real viewer shows is the dialog itself, what its buttons send and what Firestorm's **Ignore** does. These are the owner's checks, in **Firestorm**, on a region running **10.1** (the Compose grid built from the release branch, "How to run it" above): log in as **Test User** in one viewer and as **Test Friend** in a second, standing near each other. The constants: `HAL_PERMISSION_TRANSFER_OWNERSHIP` is 1073741824 (`0x40000000`), `TRANSFER_OK` 0, `TRANSFER_NO_PERMS` -6.

As Test User, rez a cube (made by you, so it is transferable), name it **Consent test**, and put this script in it:

```lsl
integer gTake = FALSE;

default
{
    state_entry()
    {
        llListen(5, "", llGetOwner(), "");
        llOwnerSay("Owner: touch to be asked. Test Friend: touch to be given the object. Owner on /5: copy, take, me, perms, ask0.");
    }

    touch_start(integer n)
    {
        key who = llDetectedKey(0);
        if (who == llGetOwner())
            llRequestPermissions(who, HAL_PERMISSION_TRANSFER_OWNERSHIP);
        else
            llOwnerSay("give to " + llDetectedName(0) + " (" + llList2String(["copy", "take"], gTake) + "): "
                + (string)llTransferOwnership(who, llList2Integer([TRANSFER_FLAG_COPY, TRANSFER_FLAG_TAKE], gTake), []));
    }

    run_time_permissions(integer p)
    {
        llOwnerSay("run_time_permissions " + (string)p + ", held " + (string)llGetPermissions());
    }

    listen(integer c, string name, key id, string m)
    {
        if (m == "copy") gTake = FALSE;
        else if (m == "take") gTake = TRUE;
        else if (m == "me") llOwnerSay("give to me: " + (string)llTransferOwnership(llGetOwner(), TRANSFER_FLAG_COPY, []));
        else if (m == "ask0") llRequestPermissions(llGetOwner(), 0);
        llOwnerSay("mode " + llList2String(["copy", "take"], gTake) + ", held " + (string)llGetPermissions());
    }
}
```

- [ ] **Without the consent, a gift to someone else is refused.** Before touching it yourself, have Test Friend touch the cube. *Good:* you are told `give to Test Friend (copy): -6`, the debug channel (Firestorm's script error window) shows one line that names `HAL_PERMISSION_TRANSFER_OWNERSHIP`, and nothing arrives in Test Friend's inventory. A second touch gives -6 again without a second debug line.
- [ ] **A gift to the owner needs no consent.** Say `/5 me`. *Good:* `give to me: 0`, and a copy of **Consent test** is in your Objects folder.
- [ ] **The dialog.** Touch the cube as Test User. *Good:* Firestorm shows a script dialog (the blue box at the top right, the one `llDialog` makes) from **Consent test**, with your name as its owner and the text "This object wants to give itself, or copies of itself, to other residents, at any time and without asking again. Allow it only if you trust whoever made its scripts.", the buttons **Allow** and **Deny**, and Firestorm's own **Ignore**. Nothing appears in local chat, and Test Friend sees nothing. **Record** if the text is cut short or the buttons differ.
- [ ] **Allow grants it.** Press **Allow**. *Good:* `run_time_permissions 1073741824, held 1073741824`; nothing appears in local chat in either viewer (the region took the answer). Now Test Friend touches the cube: `give to Test Friend (copy): 0`, and a copy of **Consent test** is in Test Friend's Objects folder with Test Friend as its owner (open its properties). The cube stays in the world.
- [ ] **Take.** Say `/5 take`, and Test Friend touches the cube. *Good:* `give to Test Friend (take): 0`, the cube leaves the world in both viewers, and it is in Test Friend's Objects folder. (Rez your copy from the second check for the rest, and touch it to be asked again: the copy's script asks afresh.)
- [ ] **Deny refuses it.** Touch the cube, press **Deny**. *Good:* `run_time_permissions 0, held 0`; Test Friend's touch gives -6.
- [ ] **Ignore leaves the script waiting.** Touch the cube, press **Ignore** (or close the dialog). *Good:* no `run_time_permissions` line at all; `/5 perms` says `held 0`; Test Friend's touch gives -6. Touch again: a new dialog comes (one second after the touch), and **Allow** on it grants as above.
- [ ] **A look-alike dialog grants nothing.** Rez a second cube with `default { touch_start(integer n) { llDialog(llGetOwner(), "This object wants to give itself, or copies of itself, to other residents, at any time and without asking again. Allow it only if you trust whoever made its scripts.", ["Allow", "Deny"], -12345); } }`, touch it and press **Allow**. *Good:* `/5 perms` on **Consent test** still says what it said before (0 if you denied it last); only a script listening on -12345 would hear the click, as for any dialog.
- [ ] **Typing "Allow" grants nothing.** After a touch, instead of pressing a button, type `Allow` in local chat (and on `/5`). *Good:* `/5 perms` still says `held 0`; then press **Allow** on the dialog, which still works.
- [ ] **A reset clears it.** With the consent held, use Build > Scripts > Reset Scripts on the cube. *Good:* `held 0` on `/5 perms`, and Test Friend's touch gives -6.
- [ ] **Asking for nothing clears it.** With the consent held, say `/5 ask0`. *Good:* `run_time_permissions 0, held 0`, at once, with no dialog.

### Brief 123 item B9: animation overrides (10.1)

Automated: `LslAnimationOverrideTests`, `AnimationOverrideMovementTests` (a real avatar's walk, flight and landing with every state overridden: the same states, the same places), `AnimationOverrideCrossingTests` and `AnimationOverrideWireTests` (no real viewer). What only a real viewer shows is that Firestorm plays the animation the region names in place of its own, in your viewer and in another's, and that the attachment is given the permission without a dialog. Use **built-in animations by name**, so nothing has to be uploaded.

As Test User, make a cube, name it **Override test**, put this script in it and **wear it** (right-click > Wear, or drag it onto a body part), with Test Friend logged in beside you in the same region:

```lsl
default
{
    attach(key id)
    {
        if (id != NULL_KEY)
            llRequestPermissions(id, PERMISSION_OVERRIDE_ANIMATIONS);
    }

    run_time_permissions(integer p)
    {
        llOwnerSay("run_time_permissions " + (string)p);
        llListen(5, "", llGetOwner(), "");
        llOwnerSay("on /5: on, off, get, bad, nothing");
    }

    listen(integer c, string name, key id, string m)
    {
        if (m == "on")
        {
            llSetAnimationOverride("Walking", "dance1");
            llSetAnimationOverride("Standing", "express_laugh");
            llSetAnimationOverride("Flying", "dance2");
            llSetAnimationOverride("Sitting on Ground", "dance3");
        }
        else if (m == "off") llResetAnimationOverride("ALL");
        else if (m == "get") llOwnerSay(llGetAnimationOverride("Walking") + ", " + llGetAnimationOverride("Standing") + ", " + llGetAnimationOverride("Running"));
        else if (m == "bad") { llSetAnimationOverride("Moonwalking", "dance1"); llSetAnimationOverride("Walking", "no such animation"); }
        else if (m == "nothing") llRequestPermissions(llGetOwner(), 0);
    }
}
```

- [ ] **The attachment is given the permission without a dialog.** Wear the cube. *Good:* no permission dialog; `run_time_permissions 32768`.
- [ ] **A state with no override says its default.** Say `/5 get`. *Good:* `walk, stand, run`, the names of the built-in animations.
- [ ] **Standing and walking are replaced, in both viewers.** Say `/5 on`. *Good:* you stand laughing at once (no relog, no key pressed), and Test Friend sees your avatar laugh; walk with the arrow keys: the avatar dances while it walks, in both viewers, at the usual speed (the walk is no faster or slower than before: walk past a marked distance with and without `/5 off`); stop: the laugh again. `/5 get` says `dance1, express_laugh, run`.
- [ ] **Flying, and what is not changed.** Fly with the End key or Page Up: the avatar plays the second dance while it flies (and hovers in the flying state), in both viewers; run (Shift+arrow, or Always Run): the ordinary run, unchanged (no override). Land: back to the laugh.
- [ ] **Sitting on the ground plays both.** Sit on the ground (right-click yourself > Sit Here, or the Sit Ground command in Firestorm): *Good:* the avatar sits on the ground **and** plays the third dance together; standing up ends both.
- [ ] **It survives the object.** Take the cube off (Detach). *Good:* the avatar still laughs and dances; `/5` no longer works (the cube is not worn), but wearing it again and saying `/5 get` shows the same names. This is Second Life's documented behaviour, not a bug.
- [ ] **Reset.** Wear it again, say `/5 off`. *Good:* the ordinary stand and walk come back, in both viewers, at once.
- [ ] **A crossing and a teleport keep it.** With `/5 on` in place, walk across the border of the test world's regions, and teleport to the other region: *Good:* the avatar still dances while it walks in the region entered, in both viewers. (Between a 10.1 region and a 10.0.x region the overrides are lost: see the upgrade guide.)
- [ ] **Bad input is told, not fatal.** Say `/5 bad`. *Good:* two lines on the debug channel (Firestorm's script error display: "unknown animation state 'Moonwalking'", "could not find animation 'no such animation'"), the avatar keeps what it had.
- [ ] **Releasing the permission leaves the override.** Say `/5 nothing`: the script lets the permission go. *Good:* the avatar still dances (the wiki: losing the permission does not undo it), and `/5 off` now shouts that the script does not have `PERMISSION_OVERRIDE_ANIMATIONS` and changes nothing. Wear the cube again and say `/5 off` to clear it (the `attach` event asks again).
- [ ] **A relog clears it.** Log out and in: the ordinary animations.

### Brief 123 item B9b: Striding, Turning Left, Turning Right, Taking Off and "Stop Animating Me" (10.1)

Automated: `MovementStateAnimationTests` (a real avatar and character: each state's choice, its override and reset), `LslMovementStateTests`, `MovementStateCrossingTests` and `RevokePermissionsTests` (the message's agent and session, the scripts and objects it reaches, no real viewer). What only a real viewer shows is that the viewer sets its turn controls when you turn in place, what Firestorm plays for the four states, in your viewer and in another's, that an avatar standing on another avatar's head walks in place, and that the message the menu sends is the one the region reads. Run it as **Test User** with **Test Friend** beside you, on **Firestorm** (the viewer the item was built against), with its Animation Explorer at hand for the last checks.

Put this script in a cube named **State watch**, **wear it** (right-click > Wear), and keep it worn. It names the state each time `llGetAnimation` changes, and holds the animation permissions of an object that is **not** worn in the second check:

```lsl
string last;

default
{
    attach(key id)
    {
        if (id != NULL_KEY)
        {
            llRequestPermissions(id, PERMISSION_OVERRIDE_ANIMATIONS | PERMISSION_TRIGGER_ANIMATION);
            llSetTimerEvent(0.1);
        }
    }

    run_time_permissions(integer p)
    {
        llOwnerSay("run_time_permissions " + (string)p);
    }

    timer()
    {
        string now = llGetAnimation(llGetOwner());
        if (now != last)
        {
            llOwnerSay(now + "   (perms " + (string)llGetPermissions() + ")");
            last = now;
        }
    }
}
```

- [x] **Turning in place.** Stand still on the ground and turn with the Left and Right arrow keys (not the strafe keys), a few turns each way. *Good:* `Turning Left` and `Turning Right` appear in the chat while you turn, the avatar plays the turning animation in both viewers, and `Standing` returns when you stop. Then turn while you walk: *Good:* only `Walking`, no turning state. (The turn is the viewer's to start: it sets its turn control while the body is turning to follow the camera or the arrow keys, so a turn that the viewer does not call a turn shows no state. Note, in the report, which of your turns showed one.)
- [x] **A slow walk and a push against a wall are walks.** Walk into a wall or a tall object and keep the key held for several seconds. *Good:* `Walking` the whole time, never `Striding`, with the walk animation in both viewers; let go: `Standing`. Walk in the open, and tap a walk key for a step or two: *Good:* `Walking`, no `Striding`. A slow walk (the first half second of any walk, or a walk with the avatar's speed lowered) is `Walking` too.
- [ ] **Stuck on another avatar: Striding.** Have **Test Friend** stand still on open ground. With **Test User**, fly above them and land on their head (press Page Down when over them, or jump from a ledge onto them), then let go of every key. *Good:* once Test User rests on the head (a quarter of a second) the chat shows `Striding` and **the avatar walks in place** on the head, in both viewers, with **no key held**: this is the wiki's "on top of another avatar" and a reading of it that no one has checked against Second Life, so note what you see, including whether the avatar slides off at once, and whether it stays at all. Step off (any walk key): *Good:* `Walking` once on the ground, no `Striding` afterwards. Have Test Friend walk away while you stand on their head: *Good:* you fall to the ground and `Striding` ends with no key pressed.
  - Unable to stay on head, slides off immediately. However striding plays.
- [ ] **Stuck on the edge of an object: Striding.** Build a box 4 m by 4 m by 1 m on the ground. Climb onto it and walk along one edge with the avatar's centre just past the rim (walk with the camera turned so the avatar slides along the outside edge, or step off a corner slowly). *Good:* while the avatar rests on the rim and rolls round it (about a second: the avatar does not stay on an edge), the chat shows `Striding` and the stride animation, then the avatar drops off the edge and `Walking` or `Standing` returns on the ground. Standing squarely on the box, and walking across its top: `Standing` and `Walking`, never `Striding`; and the slope of a hill or a ramp prim: `Walking`, no `Striding`.
- [ ] **A take-off.** Stand on the ground and press **Fly** (the End key, or the Fly button), with no other key. *Good:* `Taking Off` appears at once and plays the hover-up animation, about half a second, then `Hovering`; the animation is the same one `Hovering Up` plays (hold Page Up in the air: `Hovering Up`). Switch flying off and on again on the ground: `Taking Off` again. Fly up into the air and switch flight off, then on (Fly button twice quickly): no `Taking Off` (it is for a flight that starts on the ground).
- [ ] **An override of each is played.** Put the second script in a cube named **Four overrides** and wear it; it overrides the four states with built-in dances, on `/5 on`, and resets on `/5 off`:

```lsl
default
{
    attach(key id)
    {
        if (id != NULL_KEY)
            llRequestPermissions(id, PERMISSION_OVERRIDE_ANIMATIONS);
    }

    run_time_permissions(integer p)
    {
        llListen(5, "", llGetOwner(), "");
        llOwnerSay("on /5: on, off");
    }

    listen(integer c, string name, key id, string m)
    {
        if (m == "on")
        {
            llSetAnimationOverride("Turning Left", "dance1");
            llSetAnimationOverride("Turning Right", "dance2");
            llSetAnimationOverride("Striding", "dance3");
            llSetAnimationOverride("Taking Off", "dance4");
        }
        else if (m == "off") llResetAnimationOverride("ALL");
    }
}
```

  Say `/5 on` and repeat the three checks above. *Good:* the avatar dances the state's own dance in both viewers (left and right turns two different ones), and the **State watch** chat shows the same state names as before: the name is the state's, whatever is played. `/5 off`: the stock animations come back at once.
- [ ] **"Stop Avatar Animations & Revoke Permissions" (Avatar > Avatar Health, or Alt+Shift+A for the plain stop).** Rez a cube named **Foreign** (not worn) with the script below, touch it and press **Yes** on the permission question, then say `/5 on` as above, so that the avatar plays the animation of the foreign object, walks in its `dance6` override of `Walking`, and has the worn object's overrides too:

```lsl
default
{
    touch_start(integer n)
    {
        llRequestPermissions(llDetectedKey(0), PERMISSION_TRIGGER_ANIMATION | PERMISSION_OVERRIDE_ANIMATIONS);
    }

    run_time_permissions(integer p)
    {
        llOwnerSay("foreign: run_time_permissions " + (string)p);
        if (p & PERMISSION_TRIGGER_ANIMATION) llStartAnimation("dance5");
        if (p & PERMISSION_OVERRIDE_ANIMATIONS) llSetAnimationOverride("Walking", "dance6");
        llSetTimerEvent(2.0);
    }

    timer()
    {
        llOwnerSay("foreign: perms " + (string)llGetPermissions());
    }
}
```

  Choose **Stop Avatar Animations & Revoke Permissions**. *Good:* the animations stop in both viewers (the dance of **Foreign** stops, and your walk is the stock one again: the viewer's stop resets the overrides of an object that is not worn); **Foreign** says `foreign: perms 0` within two seconds, and **no** `foreign: run_time_permissions` line appears at all (the region posts none: the wiki describes that event for a grant only); **the worn objects keep what they had**: `State watch` keeps its permissions (`perms 32784` stays in its lines), and **Four overrides** keeps its permission **and its overrides** (turn, and take off, still dance the state's own dance without a new `/5 on`; the wiki: an override of an object attached to the granter is not reset). Touch **Foreign** again and press **Yes**: it works again, a new dialog.
- [ ] **The plain stop keeps the permissions.** Choose **Stop Avatar Animations** (no revoke) while **Foreign** holds its permission and the overrides are on. *Good:* the animations stop, **Foreign**'s `Walking` override is reset (the stock walk), the worn **Four overrides**' overrides stay, and **Foreign** still says `foreign: perms 32784`.
- [ ] **An object, by itself.** In Firestorm's Animation Explorer, pick the animation of **Foreign** and use its stop-and-revoke button (it sends the object's id and all permission bits; the region takes the two animation bits). *Good:* only **Foreign** loses its animation permissions (`foreign: perms 0`); a second foreign cube you touched too keeps its permission.
- [ ] **Another avatar.** Have Test Friend do the same on their own viewer with a cube of their own that holds a permission from them, then choose **Stop Avatar Animations & Revoke Permissions** on **their** viewer. *Good:* **your** cubes keep their permissions (`foreign: perms 32784` on yours): a revoke never reaches another avatar's grants.
- [ ] **A worn AO keeps its overrides: Stop Animating Me, Pose Stand, "Reset Skeleton and Animations".** With **Four overrides** worn and `/5 on` said (and `State watch` worn), run each of these in turn and turn left or right in place after each: **Stop Avatar Animations** (Alt+Shift+A), **Stop Avatar Animations & Revoke Permissions**, open and close **Pose Stand** (Firestorm's Avatar > Pose Stand), and **Reset Skeleton and Animations** (Avatar > Avatar Health). *Good:* after every one the turn is still the dance of the state's override (no `/5 on` again), **Four overrides** still holds its permission, and nothing posts `run_time_permissions`. A **loose** object's override does not survive the same actions (the **Foreign** checks above). Firestorm's own client-side AO is a separate thing: reloading it also sends the stop, and the avatar keeps the worn script AO's overrides, as above.
- [ ] **What is still open for the beta-grid check (Second Life itself).** Settled, not open: a worn AO's overrides survive Stop Animating Me (the wiki; the region follows it), `run_time_permissions` is described for a grant only (the region posts none on a revoke, the owner's decision), and `AGENT_WALKING` is the viewer's shared table (turns set it, Striding does not; the region follows it). What remains unknown: on Second Life, with a scripted object that holds `PERMISSION_TRIGGER_ANIMATION` from you, what `llGetPermissions()` says after **Stop Avatar Animations & Revoke Permissions**; whether a worn overrider keeps its permission through it; whether Pose Stand, "Reset Skeleton and Animations" and the viewer's own AO reload leave a worn script AO's overrides alone as Stop Animating Me does; whether an avatar standing on another avatar's head strides in place with no key held; what `llGetAnimation` says for each of the four states in the moments above. The region's answers are in [lsl-coverage.md](lsl-coverage.md#brief-123-item-b9b-striding-turning-left-turning-right-and-taking-off-and-stop-animating-me).

### ADR 0049 stages 3 and 4: an avatar on a closed parcel vanishes and reappears at that moment (10.1)

Automated: `ParcelPrivacyTransitionTests`, `ParcelPrivacyHeldTests`, `ParcelPrivacyBorderTests`, `KillDropsQueuedUpdatesTests` and `AgentPositionPrivacyTests` (mock viewers and a recorded wire, no real viewer). What only a real viewer shows is that Firestorm draws and removes the avatar at the right moment, that nothing of it is left behind (a floating hat, a name tag, a shadow, a dot on the minimap), and that it comes back whole. Use two viewers, **Test User** and **Test Friend**, in the same region, and a parcel you can close: in About Land > Options, clear **Avatars on other parcels can see and chat with avatars on this parcel** (the parcel must be a part of the region, not all of it; subdivide a 64 m by 64 m piece if needed). Give Test Friend a worn attachment (a hat) and a worn animation overrider or gesture, so a missing piece is easy to see.

- [ ] **1. Walking in and out.** Close the parcel. Test Friend stands outside, 10 m from the parcel's edge, in view of Test User, who stands inside. Test User walks out across the edge. *Good:* in Test Friend's viewer the avatar of Test User **appears whole, at once, at the edge** (the body, the hat, the animation it was playing, the name tag), and in Test User's viewer Test Friend appears at the same moment. Walk back in: *Good:* **each vanishes from the other's view at the moment of crossing**, the hat with the body, with no ghost, no floating attachment, no name tag left. Repeat ten times in a row, fast: *Good:* the same each time, nothing doubled and nothing stuck.
- [ ] **2. The camera.** Test User stands inside the closed parcel, and Test Friend outside. Test Friend alt-zooms the camera (Alt and the mouse) to look into the parcel, and moves the camera over Test User. *Good:* Test Friend still does not see the avatar (the camera shows no closed parcel). Test User, inside, looks with the camera out past the edge to Test Friend: *Good:* not seen either.
- [ ] **3. Toggle the option.** Test User and Test Friend stand on one parcel, in view of each other, with the option on. The holder of the parcel (Test User, as its owner, in About Land) clears the option and presses Apply. *Good:* nothing happens between the two, which are on the same parcel. Now Test Friend walks out of the parcel: they vanish from each other. Test User sets the option on again and presses Apply: *Good:* **they appear to each other at that moment, with no one moving**. Now with Test Friend inside as well, clear and set the option again: still nothing between the two on the parcel.
- [ ] **4. A teleport.** Test Friend teleports from outside to inside the closed parcel (a landmark or the World Map). *Good:* Test Friend arrives and sees Test User, and Test User sees Test Friend, who is on the parcel with them. Test Friend teleports out again: they vanish from each other at the same moment, and nothing of the arrival is left in either viewer.
- [ ] **5. The 50 m line.** Test User flies straight up over the closed parcel, with Test Friend outside in view. *Good:* when Test User is **more than 50 m above the ground under it** it appears to Test Friend at that moment (and Test Friend to Test User, the region being open for them); fly back down: it vanishes again at 50 m. Hover above the line and walk Test Friend onto the parcel: *Good:* they stay visible to each other. (The line is the ground under the avatar, not the region's: over a hill the line is higher.)
- [ ] **6. A vehicle.** Test User drives or rides a vehicle (any rideable prim or the test world's boat) across the edge of the closed parcel with Test Friend outside. *Good:* the avatar vanishes from Test Friend's view when the **avatar** crosses the edge; the vehicle itself, which is an object, **stays visible**. Drive back out: the avatar appears at once, seated on the vehicle. Then ride the vehicle across a region border into a region that has a closed parcel at the edge, and **arrive seated on it** while Test Friend watches from outside: *Good:* Test User is not seen by Test Friend from the moment of the arrival (not drawn for a moment and then removed).
- [ ] **7. The border.** Two regions side by side; the closed parcel is the strip of the first region along the border, 20 m wide. Test User stands on it, and **Test Friend stands in the second region**, 20 m from the border, with the draw distance at 128 m or more. *Good:* Test Friend does not see Test User, and Test User, who looks over the border, **does not see Test Friend** (the neighbour's avatars are not drawn for a viewer on a closed parcel). Test User walks off the strip toward the second region: *Good:* they appear to each other **at the moment Test User leaves the strip**, without waiting for the next step. Walk back on to the strip and they vanish again. Between a 10.1 region and a 10.0.x region (a mixed window) Test User **still sees** Test Friend in the 10.0.x region while on the strip, and Test Friend does not see Test User: that is the one thing a mixed window cannot do (see the upgrade guide).

### ADR 0049 stage 5: the avatar sound options are obeyed (10.1)

Automated: `ParcelPrivacySoundTests` (mock viewers: every path, the rule for every speaker and listener of a world of seven avatars on four kinds of parcel, a child agent listener, a worn loop's update and its resending), `PrimSoundWithheldTests` (the object update the client writes with and without the sound) and `ParcelPrivacySenderGuardTests`. What only a real viewer shows is that Firestorm plays and stops the sounds at the right moment, that a gesture's sound is played with the sender's name and can be muted, and what About Land's Sound tab does. Use two viewers, **Test User** and **Test Friend**, in the same region, and a parcel you can set the options of: About Land > Sound > **Allow avatar sounds**, "Everyone" and "Group members" (the parcel's group set to a group Test User is in and Test Friend is not, for checks 2 and 3). Give Test Friend a worn prim with a script that loops a sound (`llLoopSound`) and another that plays one every few seconds (`llTriggerSound`), and a gesture with a sound. "Hears" means hears at a normal distance, with the viewer's sounds on (Preferences > Sound & Media: not muted, gesture sounds on) and Firestorm's "Allow gesture and object sounds" on; **do not use a parcel with "Restrict gesture and object sounds to this parcel" on**, which is the viewer's own filter.

- [ ] **1. Everyone, group and no one.** Test User and Test Friend on one parcel, in view of each other, **Everyone** on. *Good:* each hears the other's gesture, the other's triggered sound and the other's loop. Clear **Everyone** and leave **Group** on, with Test Friend not in the group: *Good:* **Test User no longer hears Test Friend's gesture, triggered sound or loop**, and Test Friend does not hear Test User's if Test User is not in the group either; the loop **stops at the moment** the option is applied and does not start again by itself. Put Test Friend in the group (invite it, accept): *Good:* the loop and the sounds come back within a second or two of the membership. Clear **Group** too: *Good:* nothing either way, and **Test Friend does not hear its own gesture** either (the owner of the parcel is muted like anyone).
- [ ] **2. Whose parcel counts.** Two parcels side by side, A (Everyone on) and B (Everyone off, Group on, group G, Test Friend not in G). Test Friend on A, Test User on B, in view. *Good:* Test User on B hears none of Test Friend's gesture or attachment sounds (the listener's parcel restricts), and Test Friend on A hears Test User's only if Test User is in G (the speaker's parcel restricts). Walk Test User from B onto A while Test Friend's loop plays: *Good:* the loop **starts for Test User as it crosses the edge**; walk back: it stops.
- [ ] **3. An object's sound is not an avatar's.** On the muted parcel, rez a prim that loops a sound and one that plays a sound every few seconds (not worn). *Good:* both are heard by everyone, on the muted parcel and off it. Sit on a prim that loops a sound: *Good:* still heard (an object sits there, not an attachment).
- [ ] **4. A HUD.** Test User wears a HUD that plays a click when touched, on a parcel with both options off. *Good (the region's choice, to confirm):* **no click** (the parcel mutes every avatar's sounds, a HUD's included); on a parcel with Everyone on: the click is heard by Test User alone. If Second Life plays a HUD's sounds on such a parcel, say so: the rule narrows to exempt a HUD.
- [ ] **5. A hidden avatar's sounds.** Close the parcel ("Avatars on other parcels can see and chat with avatars on this parcel" off), Everyone on. Test User on the parcel, Test Friend outside in range with ears open. Test User plays a gesture with a sound and a worn prim triggers one. *Good:* **Test Friend hears neither** (Second Life would play the gesture; Halcyon does not deliver the sound of an avatar the viewer may not see). Test Friend steps onto the parcel: both are heard. Test User walks off the parcel: Test Friend hears them again, and the loop starts when Test User appears.
- [ ] **6. A gesture's sound can be switched off and muted.** Test Friend plays a gesture with a sound. In Test User's viewer clear the gesture sounds switch (Preferences > Sound & Media; the setting is `EnableGestureSounds`). *Good:* Test User no longer hears Test Friend's gesture sound (the viewer recognises a gesture sound by an object id equal to the owner id, which the region now sets; before this change it saw null ids and played it). Set the switch on again and mute Test Friend (right-click the avatar > Block): *Good:* the next gesture sound of Test Friend is not heard by Test User either (the mute by owner needs the owner id, which the region now sets).
- [ ] **7. The border.** Two regions side by side, a parcel on the first at the border with Everyone off. Test User on that parcel, Test Friend in the second region within earshot (draw distance 128 m or more). *Good:* Test User **hears none of Test Friend's gesture or attachment sounds** (Test User's parcel is muted and the neighbour's avatars are not seen from it) and Test Friend does not hear Test User's. Between a 10.1 region and a 10.0.x region (a mixed window) Test User **still hears** the 10.0.x region's avatars' sounds, because that region does not filter (see the upgrade guide).

### ADR 0049 stages 6 and 7: scripts and listens follow the zone (10.1)

Automated: `ScriptPrivacyReadsTests` (every read of the ADR's table for a hidden, a visible and an exempt avatar, the relationships, the object's zone read at the call), `ScriptPrivacySensorTests` (sensors and bots), `ListenParcelPrivacyTests` and `ChatParcelPrivacyTests` (listens, relayed lines, dialogs) and `ScriptPrivacyGuardTests` (the census of every lookup of an avatar in `Halcyon.Scripting`). What only a real viewer shows is that a script that senses through a real viewer's avatar (its appearance, its animations, its attachments) answers as the tests say, that a dialog button reaches its script from a viewer, and that a worn HUD follows its wearer over the line. Use two viewers, **Test User** and **Test Friend**, and a prim with a script in a region with one closed parcel (About Land: "Avatars on other parcels can see and chat with avatars on this parcel" off). Scripts for the checks: a *radar* (`llSensorRepeat("", NULL_KEY, AGENT, 96.0, PI, 2.0)`, which says the names it detects in local chat or hover text), a *lister* (`llGetAgentList(AGENT_LIST_REGION, [])` and `llGetRegionAgentCount()` on touch, with `llKey2Name` on each key), and an *ear* (`llListen(0, "", NULL_KEY, "")` and then `llOwnerSay` of what it hears and from whom).

- [ ] **1. A radar outside.** The radar on open land beside the closed parcel, Test User on the parcel, Test Friend outside. *Good:* the radar names Test Friend and **not Test User**; it does not say "someone is there". Test User walks off the parcel: the radar names Test User from its next sweep; back on: gone from the next sweep.
- [ ] **2. A radar inside.** The radar on the closed parcel, Test User on it, Test Friend outside. *Good:* it names Test User and **not Test Friend**. Test Friend walks onto the parcel: named at the next sweep.
- [ ] **3. The lister and the count.** On touch by Test Friend (outside): *Good:* the list has Test Friend only, the count is 1 (the region has two avatars), `llKey2Name` of Test User's key answers an empty string; on touch by Test User's own object on the parcel the list has Test User only.
- [ ] **4. The 50 m line.** Test User flies straight up over the closed parcel, with the radar outside. *Good:* when Test User is **more than 50 m above the ground under the avatar** the radar names it at its next sweep, and loses it again below 50 m. The radar on the closed parcel, near the ground, does not name Test User up there (a script on the parcel is below the line).
- [ ] **5. An owner's pet.** A prim owned by Test User that follows its owner (`llSetPos` toward `llGetObjectDetails(owner, [OBJECT_POS])`, or `llSensorRepeat` for its owner and moving to it), starting outside, while Test User walks onto the closed parcel. *Good:* **the pet keeps following** (an owner is never hidden from their own objects) and does not detect Test Friend if that one is outside.
- [ ] **6. A vehicle.** Test User rides a vehicle whose script senses (it reads `llAvatarOnSitTarget` and `llGetAgentInfo` of the rider) across the edge of the closed parcel. *Good:* the vehicle goes on working, whichever side its root is on (a rider is visible to its vehicle's scripts).
- [ ] **7. A worn radar and a worn HUD.** Test Friend wears the radar. *Good:* it names what Test Friend sees: outside, not Test User; Test Friend steps onto the parcel: Test User and not those outside, **at the moment Test Friend crosses the edge**, and the same at a teleport and at the 50 m line.
- [ ] **8. The ear.** The ear on open land beside the parcel, Test User on the parcel says "hello" on channel 0 and then on `/7`. *Good:* **the ear hears neither**; Test Friend (outside) says "hello" and the ear hears it. Move the ear onto the parcel: it hears Test User and not Test Friend. An ear owned by Test User, outside, **hears Test User's `/7` commands** from the parcel.
- [ ] **9. A dialog.** A prim outside the parcel whose script sends `llDialog` to Test User (by key) while Test User is on the parcel and `llListen`s on the dialog's channel. *Good:* Test User presses a button and **the script hears it** (the answer to a dialog is exempt); a plain `/<channel> text` typed by Test User on that channel is **not heard**.
- [ ] **10. Object chat.** The ear on the parcel and another prim outside that says "object" with `llSay`. *Good:* the ear **hears it** (what an object says is not affected).
- [ ] **11. Across a border.** Two regions side by side, the closed parcel the strip of the first along the border. An ear in the second region, near the border; Test User on the strip says "hello". *Good:* the ear **does not hear it** (the sending region relays nothing from a closed parcel). Test Friend, outside the strip in the first region, says "hello": the ear hears it. In a **mixed window** (a region of 10.0.x next to a 10.1 region) say what a script on the 10.0.x side senses and hears.
- [ ] **12. The land holder's authority.** Test User on the closed parcel; the parcel's owner (Test Friend, with a script) uses `llEjectFromLand`, `llAddToLandBanList` or `llTeleportAgentHome` on Test User. *Good:* **each works as before** (a closed parcel does not shelter anyone from its own owner's ban).

### Brief 123 item B7: sit flags and scripted sitting (10.1)

Automated: `LslSitFlagsTests` (the three functions, the constants, the checks of `llSitOnLink` in their order, the permission), `SitFlagsRegionTests` (what the region does for each flag, with a real avatar), `SitFlagsCrossingTests`, `SitFlagsStorageTests` and `SitFlagsStoreTests` (no real viewer). What only a real viewer shows, **with the owner's daily viewer**: the words of the permission question for the bit `HAL_PERMISSION_FORCE_SIT` (0x20000), that a seat a script puts you on looks as any sit does (the camera, no walk to it), and that a refused stand and a refused sit leave the viewer in a sound state.

As Test User, make a cube, name it **Sit test**, put this script in it, and keep Test Friend logged in beside you:

```lsl
key gAvatar;

default
{
    state_entry()
    {
        llSitTarget(<0.0, 0.0, 0.5>, ZERO_ROTATION);
        llListen(5, "", llGetOwner(), "");
        llOwnerSay("touch: ask the toucher. on /5: sit, hold, free, only, anyone, unsit, flags");
    }

    touch_start(integer n)
    {
        gAvatar = llDetectedKey(0);
        llRequestPermissions(gAvatar, HAL_PERMISSION_FORCE_SIT);
    }

    run_time_permissions(integer p)
    {
        llOwnerSay("run_time_permissions " + (string)p);
    }

    listen(integer c, string name, key id, string m)
    {
        if (m == "sit") llOwnerSay("llSitOnLink: " + (string)llSitOnLink(gAvatar, LINK_THIS));
        else if (m == "hold") llSetLinkSitFlags(LINK_THIS, 0);
        else if (m == "free") llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT);
        else if (m == "only") llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT | SIT_FLAG_SCRIPTED_ONLY);
        else if (m == "anyone") llSetLinkSitFlags(LINK_THIS, SIT_FLAG_ALLOW_UNSIT);
        else if (m == "unsit") llUnSit(gAvatar);
        else if (m == "flags") llOwnerSay("flags " + (string)llGetLinkSitFlags(LINK_THIS));
    }
}
```

- [x] **The question.** Touch the cube as Test User. *Good:* Firestorm shows its own permission question from **Sit test**, and the line for the new bit reads "Force your avatar to sit" (write down the exact words if they differ); the script has not said anything yet. Press **Yes**: *Good:* `run_time_permissions 131072`.

    ```plaintext
    'Primitive', an object owned by 'Test User', would like to:


        Force your avatar to sit
    Is this OK?
    ```

- [x] **The script seats you, with no walk.** Say `/5 sit`. *Good:* `llSitOnLink: 1`, and your avatar is on the cube at once (no walk to it, no click needed), with the normal sit animation and camera, and Test Friend sees you sit.
- [x] **A stand that is allowed.** Press the stand key or Stand Up (with `/5 free` the default). *Good:* you stand. Say `/5 sit` again to sit.
- [x] **A stand that is refused.** Say `/5 hold`, then press the stand key or the Stand Up button. *Good:* you stay seated; the viewer shows one alert, "This seat holds you until its object lets you go. You can still teleport."; pressing again shows nothing more; the viewer shows no error and you can still turn the camera and chat. Rez any other cube and right-click it > Sit Here: you stay put (the same alert is not repeated).
- [x] **Freed by the script, a teleport and the flag.** Say `/5 free`: *Good:* the next stand key works at once without sitting again. Say `/5 hold`, `/5 sit`, then `/5 unsit`: you stand. `/5 sit` once more and teleport to the other region from the map: you are not held (teleport back to the cube's region before the next steps).
- [x] **Someone else's permission.** Say `/5 free` so that nobody is held. Have Test Friend touch the cube and press **Yes**, then say `/5 sit`. *Good:* Test Friend is seated and you are not moved. Have Test Friend stand, touch the cube again and press **No**, then say `/5 sit`. *Good:* `llSitOnLink: -2` and one debug line names `HAL_PERMISSION_FORCE_SIT` (the second answer replaced the first). Have Test Friend touch once more and press **Yes**: the next steps need the permission, and the script seats whoever touched last.
  - The buttons are **Yes** and **No** (and Firestorm's **Block**), not Allow and Deny: corrected in this list and in the other permission checks.
- [x] **A manual sit on a scripted-only seat.** Have everyone stand (Test Friend too), say `/5 only`, then right-click the cube > Sit Here as Test Friend. *Good:* Test Friend stays where they are and the viewer shows "Only a script can seat you on this object."; `/5 sit` seats Test Friend, who granted the permission and touched last. Have Test Friend stand, say `/5 anyone`, and Test Friend can sit by clicking.
- [x] **A crossing keeps the hold.** Have everyone stand. Link the cube to a vehicle that Test Friend drives from the vehicle's own seat, so that the cube's seat is the free one. Say `/5 hold`, then touch the cube as Test User and press **Yes** (the script seats whoever touched last, and Test Friend was the last to touch), and say `/5 sit`: Test User is seated on the cube. Have Test Friend drive across the border of the test world's regions. *Good:* Test User stays seated across the border and the stand key is refused in the region entered with the same alert, as before the border.
- [x] **A restart keeps the flags.** Bring the vehicle back, have everyone stand and unlink the cube (Edit > Unlink). Say `/5 only`, take a copy of the cube into your inventory and rez it again (or restart the region): `/5 flags` says `7` on the cube (the sit target bit, allow unsit and scripted only).

### Brief 123 item B8: game controllers (10.1)

Automated: `GameControlDecoderTests` (the message's bytes, with a hand-written golden datagram), `GameControlModuleTests` (when the event fires, to whom, late arrivals), `LslGameControlTests` (the names, the permission, the three functions, one pending event) and `GameControlSnapshotWireTests`; no real viewer. What only a real viewer shows, **with a Firestorm master build** (ADR scripting/0009 question 6: the proof is on a master build, not on the stock release): that the viewer sends to a 10.1 region at all, what its keyboard walk looks like to a script, and the viewer's own question for the new permission. **No controller is needed**: the viewer folds the keyboard movement into the same state it sends for a gamepad. The part that crosses a border is the last block of this section, below the list of the first session's steps.

As Test User, make a cube, name it **Pad test**, put this script in it, and wear it as an attachment later:

```lsl
default
{
    state_entry()
    {
        llOwnerSay("touch to ask for the game controller, then walk with the keyboard");
    }

    touch_start(integer n)
    {
        llRequestPermissions(llDetectedKey(0), PERMISSION_GAME_CONTROL);
    }

    run_time_permissions(integer p)
    {
        llOwnerSay("run_time_permissions " + (string)p);
    }

    game_control(key id, integer levels, list axes)
    {
        llOwnerSay("mode " + (string)llGetGameControlMode(id) + " levels " + (string)levels + " axes " + llList2CSV(axes)
            + " | modal buttons " + (string)llGetGameControlModeButtons(id) + " modal axes " + llList2CSV(llGetGameControlModeAxes(id)));
    }
}
```

- [ ] **The viewer sends.** Log in to the 10.1 test region and, with the cube rezzed on the ground, touch it as Test User. *Good:* the viewer shows its own permission question from **Pad test** (write down the words of the new line, as the viewer has no name for it that Halcyon knows), and after **Yes** the script says `run_time_permissions 1048576`.
- [ ] **A keyboard walk is an event.** Walk forward with W, then stop. *Good:* chat from the cube begins with `mode 0` (avatar), the first event reports the state the viewer holds at that moment, an axis in `axes` moves to near 1 (or -1) while you walk and back to 0 when you stop, `modal axes` has five values and the advance axis (index 1) follows the key; **nothing is said while you stand still and press nothing**, though the viewer goes on resending. Press and hold the sit or jump key: `modal buttons` shows the bit (`GAME_CONTROL_BUTTON_JUMP` is 1).
- [ ] **A mode change is an event.** Press Mouselook (M). *Good:* one line with `mode 1` even if you have not moved. Leave Mouselook: `mode 0`. Open the flycam (the viewer's flycam shortcut), `mode 2` and `modal axes` has seven values; leave it.
- [ ] **A refused permission.** Touch the cube and press **No**. *Good:* `run_time_permissions 0` and no more `game_control` lines, whatever you press.
- [ ] **A worn object is granted at once.** Add `attach(key id) { if (id != NULL_KEY) llRequestPermissions(id, PERMISSION_GAME_CONTROL); }` to the script, take the cube into your inventory and wear it on the right hand. *Good:* no question is asked and `run_time_permissions 1048576` is said at once; walk and the lines come.
- [ ] **A seat grants it too.** Put the unworn cube down, add `llSitTarget(<0.0, 0.0, 0.5>, ZERO_ROTATION);` to `state_entry` and a `changed(integer c)` handler that calls `llRequestPermissions(llAvatarOnSitTarget(), PERMISSION_GAME_CONTROL);` when `c & CHANGED_LINK` and someone sits, then sit on it. *Good:* no question is asked and `run_time_permissions 1048576` is said; the lines come as you press movement keys.
- [ ] **A friend by remote.** Have Test Friend touch the (unworn) cube and press **Yes**: *Good:* Test Friend's keyboard walk is said by the cube (the id in the event is theirs) and yours is not, because the script holds one granter at a time.
- [ ] **The first event after a reset.** Reset the script and ask again: *Good:* the first line after the grant repeats the state the viewer holds (that is the accepted repeat, ADR scripting/0009 question 7), and then only changes.
- [ ] **A crossing.** The border walks below.

**The crossing of the controller (session 2; ADR scripting/0009 point 7).** Automated: `GameControlCrossingTests`, `GameControlForwardingWindowTests`, `GameControlForwardWireTests` and `HeldRideTests.GameControl` in the region's unit tests (kept in transit and not posted, forwarded in the window with the keys, field 14, the relay to eight regions and its endings, the takeover, the load-time post), `GameControlAtACrossingTests` and `ScriptsAtACrossingReviewTests` in the script tests; no real viewer, and **a headless one cannot send the message** (LibreMetaverse has no `GameControlData`). This is the owner's check, with a **Firestorm `master` build** (the stock release cannot log in to Halcyon and Firestorm 7.2.5 sends no controller data), on the test world's two regions (the step **Two borders in a row** needs **three regions in a row**; with two, skip it), with the grid as far from the viewer as it can be if you can (the longer the one-way time, the longer the blackout the forwarding covers). **No gamepad is needed**: the keyboard walk is the controller state. The steps use two scripts: a **vehicle script** and a **HUD script**.

The vehicle script goes into a box named **Pad sled** (a physical sled: it sits the driver, asks `PERMISSION_GAME_CONTROL` from the seated avatar, drives from the advance and turn axes of the `game_control` mode, and says each event as the script above does). Rez it near the border with room to run, sit on it, and hold W.

```lsl
// A sled that the seated driver steers with the game controller (docs/viewer-validation.md, the crossing of the controller).
float SPEED = 15.0;       // metres a second at full advance
float TURN_RATE = 1.2;    // radians a second at full turn
key driver = NULL_KEY;

drive(key id)
{
    list axes = llGetGameControlModeAxes(id);
    float advance = llList2Float(axes, GAME_CONTROL_AXIS_ADVANCE);
    float turn = llList2Float(axes, GAME_CONTROL_AXIS_TURN);
    llSetVehicleVectorParam(VEHICLE_LINEAR_MOTOR_DIRECTION, <SPEED * advance, 0.0, 0.0>);
    llSetVehicleVectorParam(VEHICLE_ANGULAR_MOTOR_DIRECTION, <0.0, 0.0, TURN_RATE * turn>);
}

default
{
    state_entry()
    {
        llSitTarget(<0.0, 0.0, 0.6>, ZERO_ROTATION);
        llOwnerSay("ready: sit on me, then hold W");
    }

    changed(integer change)
    {
        if (change & CHANGED_LINK)
        {
            key sitter = llAvatarOnSitTarget();
            if (sitter != NULL_KEY && driver == NULL_KEY)
            {
                driver = sitter;
                llOwnerSay("seated");
                llRequestPermissions(driver, PERMISSION_GAME_CONTROL);
            }
            else if (sitter == NULL_KEY && driver != NULL_KEY)
            {
                driver = NULL_KEY;
                llSetStatus(STATUS_PHYSICS, FALSE);
                llOwnerSay("stopped");
            }
        }
    }

    run_time_permissions(integer perms)
    {
        if (perms & PERMISSION_GAME_CONTROL)
        {
            llSetStatus(STATUS_PHYSICS, TRUE);
            llSetVehicleType(VEHICLE_TYPE_SLED);
            llSetBuoyancy(1.0);
            llSetStatus(STATUS_ROTATE_X | STATUS_ROTATE_Y, FALSE);
            llSetStatus(STATUS_ROTATE_Z, TRUE);
            llSetVehicleFlags(VEHICLE_FLAG_HOVER_GLOBAL_HEIGHT);
            vector here = llGetPos();
            llSetVehicleFloatParam(VEHICLE_HOVER_HEIGHT, here.z);
            llSetVehicleFloatParam(VEHICLE_HOVER_EFFICIENCY, 1.0);
            llSetVehicleFloatParam(VEHICLE_HOVER_TIMESCALE, 0.3);
            llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_TIMESCALE, 0.3);
            llSetVehicleFloatParam(VEHICLE_LINEAR_MOTOR_DECAY_TIMESCALE, 1000.0);
            llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_TIMESCALE, 0.2);
            llSetVehicleFloatParam(VEHICLE_ANGULAR_MOTOR_DECAY_TIMESCALE, 1000.0);
            llSetVehicleVectorParam(VEHICLE_ANGULAR_FRICTION_TIMESCALE, <1000.0, 1000.0, 1000.0>);
            llOwnerSay("driving");
        }
    }

    game_control(key id, integer levels, list axes)
    {
        drive(id);
        llOwnerSay("mode " + (string)llGetGameControlMode(id) + " levels " + (string)levels + " axes " + llList2CSV(axes)
            + " | modal axes " + llList2CSV(llGetGameControlModeAxes(id)));
    }
}
```

The HUD script is the script above with this handler added, worn on a HUD point (the permission is granted at once, with no dialog):

```lsl
    attach(key id)
    {
        if (id != NULL_KEY)
            llRequestPermissions(id, PERMISSION_GAME_CONTROL);
    }
```

> [!NOTE]
> After a **teleport** the first line in the new region can take seconds: the viewer's controller state is not sent again until its next resend, and the resend backs off with no upper limit. A delay there is not a failure; press a key or change something to make the viewer send, and **Record** how long it took.

- [ ] **A vehicle across a border.** Sit on the vehicle, hold W (or push the controller stick) and drive across the border between Region A and Region B at speed. *Good:* the vehicle goes on being driven across the line without a pause, with no step in its speed; the script says events from the region it is in all the way (the chat shows lines on both sides of the border, none stops for a second at the line); release the key in Region B and it stops, not a second later. **Record** a stall at the border, a vehicle that carries on after the release, and whether the first line in Region B repeats the values of the last line in Region A (that repeat is accepted, ADR scripting/0009 question 7: at most one).
- [ ] **A turn at the border.** Steer left or right as the vehicle crosses. *Good:* it turns when you press, not a moment later, and the path after the border is the path of the same turn in the middle of a region. **Record** a late turn and the speed.
- [ ] **A HUD across a border.** Wear the HUD script, walk across the border on foot with W held and then with A and D alternating. *Good:* the HUD's chat shows the walk's lines on both sides of the border with no gap longer than a second at the line, and the first line in Region B is one line, not a burst. **Record** a gap, a burst and any line that comes twice.
- [ ] **Through a held ride (the slow viewer).** Drive across the border with a passenger or yourself as the driver and cut the viewer's network (or block it in the firewall) for 10 seconds just before the line, keeping W held when it comes back. *Good:* the vehicle goes on driven by what the region left was sent before the cut and stops being driven by it only when the viewer is back; the third avatar sees the rider on the seat all along; when the viewer is back and takes the avatar over, the next lines come from its own messages and nothing repeats more than once. **Record** a vehicle that stops being driven at the cut or keeps going after the viewer is back, and a rider that jumps. (A held rider takes no input of its own: what drives the vehicle during the hold is what the region the viewer is still attached to forwards.)
- [ ] **Two borders in a row (three regions).** Drive across two borders without stopping and with a key held. *Good:* the vehicle is still driven in the third region, with the lines from the third region's script, and the first line there is one. **Record** where it stopped being driven, if it did.
- [ ] **A teleport forwards nothing.** Teleport from Region A to Region B while holding a key, with the HUD worn. *Good:* the HUD says one line in Region B with the state at that moment (the first state of a region always counts as a change) and then only changes; no line comes twice. **The first line can take seconds** (the viewer's next resend), and that is not a failure. **Record** the time it took and a burst.
- [ ] **Turned back at the border.** Run at the border with the HUD worn and press the opposite key several times at the line. *Good:* the avatar goes back and forth without freezing and the HUD says each change once; after the last turn it says the state the keys are in. **Record** a HUD that goes quiet.

### Brief 123 item B6: damage and health (10.1)

Automated: `DamageTests` (`tests/Halcyon.ViewerTests`: a region starts with damage off and no `regioncombat` row; the estate manager's "Allow Damage" tells every agent the region flag in `RegionInfo` and `RegionHandshake`, a later agent too, and is stored; an agent who is no manager changes nothing), and in the region's unit tests the damage pipeline, health, death, collisions, the combat log and `llGetEnv` (`DamagePipelineTests`, `CollisionDamageTests`, `AvatarHealthTests`, `DeathTests`, `CombatLogTests`, `CombatSettingsEnvTests`). The headless viewer cannot render the damage icon or the health bar, play the sound, or bump into a cube, and nothing outside the process can post damage, so **what a person sees is only checked here**. Run **region upgrade 8** first. **Use the owner's daily viewer** (stock Firestorm OS) for the numbers below. The viewer draws the damage icon and the health in the top bar from the region's and the parcel's flags, so they show only where damage is on.

Set up on Region A (and Region B for the crossing): make three parcels or use one, and keep a second row of the ground where "Safe (no damage)" is ticked (About Land > Options). Have a cube named **Spike** with this script, which sets what it takes off a hit, and two more cubes, **Zap** and **Armour** (below). Log in as Test User, and as Test Friend in a second viewer where a step says so.

```lsl
// Spike: a prim with damage: delivers 25 when it is walked into, and is deleted by the touch.
default
{
    state_entry()
    {
        llSetDamage(25.0);
    }
}
```

```lsl
// Zap: touch it and it deals 200 to the toucher, who dies.
default
{
    touch_start(integer n)
    {
        llDamage(llDetectedKey(0), 200.0, DAMAGE_TYPE_GENERIC);
    }
}
```

```lsl
// Armour: worn, it halves what hits its wearer.
default
{
    on_damage(integer n)
    {
        integer i;
        for (i = 0; i < n; i++)
        {
            list d = llDetectedDamage(i);
            llAdjustDamage(i, llList2Float(d, 0) * 0.5);
        }
    }
}
```

- [ ] **No damage icon on ordinary land.** Stand on a parcel that has "Safe (no damage)" ticked, on a fresh region (the estate window's "Allow Damage" unticked). *Good:* the top bar shows no damage icon and no health. Walk onto a parcel with "Safe (no damage)" **unticked**: the icon and "100%" appear; walk back across the line and they go. **Record** where on the line the icon changes (it follows the parcel the avatar is on).
- [ ] **The estate checkbox.** Open World > Region/Estate > Region, with the estate manager's rights. *Good:* "Allow Damage" is **unticked** (it showed ticked in nearly every region before this release). Tick it and Apply: the icon and "100%" show everywhere in the region, safe parcels included, and `halcyon-admin running-region combat-show REGION_ID` shows `entireRegionDamage` true. Untick it: the icon goes again from the safe parcels and stays on the parcel with the flag. **Record** a box that is ticked at the start.
- [ ] **A damage prim.** On the damage parcel, rez **Spike** a few metres in front of you, on the ground (not phantom), and walk into it. *Good:* health goes to **75%**, the cube is **gone**, and the viewer plays its health sound. Repeat on the safe parcel: nothing happens to health, no sound, and the cube **stays**. **Record** a cube that stays on damage land or a health that moves on safe land.
- [ ] **Health comes back.** After the hit, stay on the damage parcel and watch the percentage. *Good:* it rises by one about every six seconds (75, 76, ... , 100) and the bar follows it. **Record** how long it takes from 75 to 100 (about 150 seconds) and a rise that is not steady.
- [ ] **Death.** Rez **Zap** on the damage parcel and touch it. *Good:* the alert "You died and have been teleported to your home location" shows, you arrive at your home with **100%**, and your worn objects stay worn. **Record** the exact alert text. Then set the region's death action to 3 (`halcyon-admin running-region combat REGION_ID --death-action 3`) and touch it again: *Good:* no alert, no teleport, you stay where you are at 100%.
- [ ] **`on_damage` changes a hit.** Attach **Armour** (a cube with that script, worn on the chest) and walk into **Spike** again on the damage parcel. *Good:* health drops by **12 or 13** (87 or 88%), not 25. Detach it and walk into another **Spike**: 25 again. **Record** the drop.
- [ ] **Health crosses a border.** On the damage parcel of Region A (Region B must have damage on too: its parcel flag or its estate checkbox), take a hit from **Spike** so that you are at about 60% (two hits), and walk across the border into Region B and back. *Good:* still about 60% on each side, plus what regenerated on the way (one point every six seconds), not 100%. Teleport to Region B and back and **Record** the value. **Record** a health that jumped to 100%.
- [ ] **A seated avatar takes no hit through its seat.** Sit on a cube (a plain one with a sit target is enough), and have Test Friend throw a second **Spike** at it (a physical **Spike**, pushed with `llApplyImpulse`, or one dropped from above). *Good:* the seated avatar's health **does not change** (the hit is on the cube, not on the person: Second Life would share it), and the cube that hit is gone. Stand up and walk into a **Spike**: 25 as before. **Record** a seated avatar that took damage.
- [ ] **The combat log.** Make a cube that says everything it hears on the combat channel, put it on the damage parcel, and take a hit from **Spike** and then touch **Zap**:

  ```lsl
  default
  {
      state_entry() { llListen(COMBAT_CHANNEL, "", NULL_KEY, ""); }
      listen(integer ch, string name, key id, string msg) { llOwnerSay((string)(id == COMBAT_LOG_ID) + " " + msg); }
  }
  ```

  *Good:* a line starting `1 [` with `"code":"DAMAGE"` and `"damage":25` after the first hit and a `"code":"DEATH"` line with your key as `target` after the second, each from `COMBAT_LOG_ID`, none over 1023 bytes. Wear **Armour** and take a hit again: the line has a `modifications` entry with its prim's key and the script's name. **Record** the lines and a missing death line.
- [ ] **A script cannot forge the log, and the region can close it.** From a prim that says `llRegionSay(COMBAT_CHANNEL, "x")`, check the listening cube hears it (the key is the prim's, so the first word is `0`). Then `halcyon-admin running-region combat REGION_ID --restrict-combat-log on`: *Good:* the same call is heard by nobody, the region's own lines still come, and `llGetEnv("restrict_combat_log")` says `1`. Turn it off again.
- [ ] **A hidden avatar is not announced.** Close the parcel as in the closed-parcel items above (About Land, the parcel's privacy options: avatars on it are seen only on it) and keep Test Friend on it, with the listening cube **outside** the parcel (on neighbouring land that has the damage flag). Have Test Friend take a hit. *Good:* the cube outside hears no line naming Test Friend, and the cube on the parcel hears it. **Record** a line that leaks.
- [ ] **The operator's settings.** `halcyon-admin running-region combat REGION_ID --damage-limit 10` and walk into **Spike**. *Good:* health drops by **10**, and `llGetEnv("damage_limit")` says `10.0`; `--damage-limit 0` puts it back. A value outside its range (`--invulnerability-time 61`) is refused by the command and nothing changes.

### Brief 123 item L1: scripted pass and ban lists (10.1)

Automated: `LslLandListsTests` (the six functions, `hours`, a repeat call, the group power each list asks, the land update, a viewer's edit), `ParcelAccessListTests`, `ParcelAccessListGuardTests` and `LandAccessListStoreTests` (MySQL). What no test can see is what the viewer's About Land shows for a timed entry: the region sends the moment the entry expires in seconds since 1970, the wiki does not say what the field holds; the reading (read from the viewer's source: the list shows the field minus the viewer's clock, and the ban-duration dialog sends an absolute time) is checked by the steps below.

Run **region upgrade 7** first (`hc-database --upgrade --type rdb`). As Test User, on a parcel you own, make a cube, name it **Lister**, put this script in it and say `/5 ban` and `/5 pass` as the owner, with Test Friend (a second account) in the region:

```lsl
default
{
    state_entry()
    {
        llListen(5, "", llGetOwner(), "");
        llOwnerSay("say /5 ban, /5 pass, /5 clear");
    }

    listen(integer channel, string name, key id, string message)
    {
        list names = llParseString2List(llGetSubString(message, 4, -1), [" "], []);
        if (llGetSubString(message, 0, 2) == "ban")
            llAddToLandBanList(llList2Key(names, 0), 0.05);   // three minutes
        else if (llGetSubString(message, 0, 3) == "pass")
            llAddToLandPassList(llList2Key(names, 0), 0.05);
        else if (message == "clear")
        {
            llResetLandBanList();
            llResetLandPassList();
        }
    }
}
```

Say `/5 ban <Test Friend's key>` (the key is in the viewer's Develop menu or a profile's copy-key). To use a different time, change `0.05`; 0 is for good.

- [ ] **A scripted ban, with a time.** Say the ban for Test Friend, then open About Land > Access on the parcel. *Good:* Test Friend is in the **banned** list with the time left shown beside the name ("(2 minutes remaining)" or similar, counting down when the list is opened again); Test Friend, standing outside, cannot walk onto the parcel (the red ban line) and a teleport onto it is refused. *Bad:* the name is listed with a very large number of years, or with no time at all (the field is read differently by the viewer: report what it shows), or Test Friend walks in.
- [ ] **The ban runs out.** Wait the time out (three minutes) and open the banned list again. *Good:* the entry is gone, and Test Friend can walk onto the parcel without a relog.
- [ ] **A scripted pass, with a time.** In About Land > Access set the parcel to "Only Allow Residents and Groups" (no one on the list), say the pass for Test Friend, and reopen the **allowed** list. *Good:* Test Friend is listed with the time left and can walk on; after the time passes the entry is gone and Test Friend is turned back at the boundary.
- [ ] **The viewer's own edit keeps the time.** Say the ban again, open the banned list and add another resident by hand, then press OK. *Good:* the scripted entry still shows its time left (it did not become permanent).
- [ ] **A timed ban set in the viewer's own dialog.** In About Land > Access, press the add button under the banned list, choose a resident, and in the ban-duration dialog choose a short time (for instance 0.1 hours, or the smallest the dialog offers), then OK. *Good:* the resident is listed with the remaining time ("6 minutes remaining" or similar, counting down when the list is reopened), cannot walk onto the parcel, and after the time the entry is gone and the resident can enter without a relog. Choosing no limit gives an entry with no time. *Bad:* the entry shows no time and stays after the time passes (the update's time is ignored), or it is listed already expired.
- [ ] **For good, and the reset.** Change the script to `0`, ban Test Friend, say `/5 clear`. *Good:* the list is empty and Test Friend can enter; nothing is reported as a script error.
- [ ] **A restart keeps the time.** Ban Test Friend for an hour (`1.0`), restart the region (or take it offline and online), open the banned list. *Good:* the entry is still there with about the same time left.

### Brief 123 item C2: the terms dialog (10.1)

Automated: `TermsLoginTests` (`tests/Halcyon.ViewerTests`, against a real user server and database with `[Terms] require` holding `login`: a right password with `agree_to_tos` false is answered `login` false with the reason `tos` and the address of the terms page, and nothing is recorded; the same login with the field true succeeds and records one row with `via` 2; the next login is not asked; the shared user server of the world, which asks nobody, still lets a login with the field false in). **LibreMetaverse's login does not send `agree_to_tos` and cannot send it false**, so the harness makes two raw `login_to_simulator` calls the way a viewer's Agree button would, to a second copy of the user server with the setting on: it checks the protocol, not the dialog. What only a real Firestorm shows is whether the dialog draws the terms page, so these are the owner's checks.

Set up: run **core upgrade 24** (`hc-database --upgrade --type core`), put a short `terms.html` in the grid pages content folder, set `[Terms] version = "2026-12-09"` and `[Terms] require = ["login"]` on the user server, and restart it. Make a new account with `halcyon-admin user create` (it has accepted nothing). Do it once on an `http` grid and once on an `https` one (the same checks; the address sent differs).

- [ ] **The dialog shows the page.** Log in as the new account with the right password. *Good:* before any region loads, the viewer's terms dialog opens and shows the grid's terms page (not a blank panel, not a line of text with a link in it) with **Agree** and **Cancel**. **Record** what the dialog shows on the `https` grid: on an `https` grid the message carries `#http://` after the address, and if the dialog is blank, that is the failure to report, with the viewer's version.
  - [x] http
  - [ ] https
- [ ] **Cancel ends the attempt.** Press **Cancel**. *Good:* the login ends and the login screen is back; `halcyon-admin user terms ID` shows nothing accepted, and the account is not logged in anywhere (`halcyon-admin` shows no session).
  - [x] http
  - [ ] https
- [ ] **Agree logs in.** Log in again and press **Agree**. *Good:* the login goes on at once with the same password and the avatar arrives. `halcyon-admin user terms ID` shows the version `2026-12-09`, `via` `login`, and `acceptedCurrent` true.
  - [x] http
  - [ ] https
- [ ] **The second login is not asked.** Log out and in again. *Good:* no dialog.
  - [x] http
  - [ ] https
- [ ] **A stranger to the terms cannot take a session away.** Log in as the account (accepted), and from a second viewer log in as the same account with the **wrong** password, then with the right password and **Cancel** at a new version's dialog (set one with `halcyon-admin grid set-terms --terms-version 2026-12-10` first). *Good:* the first viewer stays in; a login that stops at the dialog changes nothing.
  - [x] http
  - [ ] https
- [ ] **A new version asks again.** With `grid set-terms --terms-version 2026-12-10`, wait 5 seconds and log in with the accepted account. *Good:* the dialog opens again; after **Agree** `user terms ID` lists both versions.
  - [x] http
  - [ ] https
- [ ] **The grid's own text.** Set `[Terms] login_message` to a sentence with no `http://` in it and restart. *Good:* the dialog shows the sentence as plain text instead of the page.
  - [ ] http
  - [ ] https
- [ ] **The sign-up box.** With `[Terms] require = ["signup"]` and sign-up open, the form on `/signup` has an unticked box with a link to the terms page; leaving it unticked shows the form again with "To make an account you need to agree to the terms."; ticked, the account is made and `user terms ID` lists the version with `via` `sign-up`.
  - [ ] http
  - [ ] https
- [ ] **The name is one field.** With sign-up open, `/signup` asks for the password twice and the name in one "Name" field, with no first or last name field. Type `Test Person` (a first and a last name with a space between them). *Good:* the account is made as `Test Person`, and the page says to log in with that name. Then make another typing `Test.Other` with a dot. *Good:* it is the account `Test Other`.
  - [ ] http
  - [ ] https
- [ ] **A single word is a single-name account.** On `/signup`, type one word (`Solo`) as the name. *Good:* the account `Solo` is made, shown by its first name alone in the viewer, and logs in with the word `Solo` in Firestorm's username field. A name with an `@` or with three words shows "The name must be one word, or a first and a last name with a space or a dot between them, each of 1 to 32 letters, marks or digits.", and the form is shown again.
  - [ ] http
  - [ ] https

### Brief 123 item C3: the login screen's password link (10.1)

Automated: `PasswordResetPageTests` (the grid pages' `/password-reset` form against a stand-in account service), `PasswordResetRedeemTests`, `PasswordResetCodesTests`, `PasswordResetRouteTests` and `PasswordResetSettingsTests` (the user server, the admin route, and the `password` entry of `get_grid_info`), and `PasswordResetStoreTests` (integration). What only a real Firestorm shows is that its login screen's **Forgot password?** link opens the grid's page. Firestorm's OpenSim build opens the grid's `password` address in its built-in browser (`fspanellogin.cpp`).

Set up: on the user server, set `[PasswordReset] channels = ["operator_code"]`, `[GridPages] public_url`, and the account service for the pages (`[AccountService] token`, and on the grid pages `account_service_url` and `account_service_token`). Restart the user server, then refresh the grid in Firestorm's grid manager (Preferences > OpenSim, select the grid, Refresh): the viewer keeps the grid's information from when the grid was added.

- [x] **The link opens the grid's page.** On the login screen, click **Forgot password?**. *Good:* `<public_url>/password-reset` opens in the viewer's built-in browser, with a form for the name, the code and a new password.
- [ ] **A code sets a new password.** Run `halcyon-admin user reset-code "First Last"` for a test account (a name or an id; the code is printed once), and type the name in the page's one "Name" field (first and last name with a space between them), the code and a new password. *Good:* the page says the password is changed and to log in with the new one. The new password logs in, and the old one does not.
  - First run: two tries each got only "That form could not be checked. Open the page again and try once more.", which is unhelpful. Cause: the pages sent `Referrer-Policy: no-referrer`, under which a browser sends `Origin: null` with a form post, and the origin check refused it (every form of the pages, not only this one).
  - Fixed (row 359: `Referrer-Policy: same-origin`, and a refused post is logged with the check that failed); rerun: works.
- [ ] **The name can be typed as `First.Last` or as one word.** With a new code, type the name as `first.last`, then (another code, a single-name account) as its one word. *Good:* each sets the new password. A name with an `@` or three words shows "That name and code cannot be used."
- [x] **A used or wrong code tells nothing.** Enter the same code again, then a made-up one. *Good:* both times the page says "That name and code cannot be used.", the same sentence an unknown name gets.
- [ ] **Switched off.** Remove `channels`, restart the user server and refresh the grid. *Good:* `<public_url>/password-reset` shows only "Password reset is closed.", and the login screen's link no longer points at the grid: Firestorm falls back to its own default address.

### Brief 123 item C4 stage 2: the signed-in built-in browser (10.1)

Automated: `WebSessionViewerTests` (`tests/Halcyon.ViewerTests`). A second copy of the user server has `[WebSession] enabled` (and `allow_plain_http`, since the test's pages are on `http://localhost:<port>`: the grid's region is on `127.0.0.1`, so no region is on the pages' host) and the grid pages run as a process of their own. A real client logs in through that copy; **LibreMetaverse does not expose `openid_url` and `openid_token`**, so the test reads them from the raw login answer (`ViewerSession.RawLoginResponse`, as the other raw-answer tests do). It posts the token **as the viewer does** (the raw string as the whole body, `Content-Type: application/x-www-form-urlencoded`, no `Origin`, no cookie, from an HTTP stack that is not a browser), takes the `Set-Cookie` header and parses it **as the viewer's own parser does** (the name up to the first `=`, the value up to the first `;`, and no cookie at all when no `;` follows the value), and fetches `/account` with `Cookie: halcyon_session=<value>`: the page shows the account's first name. A second post of the same token gets `400` and no cookie and ends the session the first made. After the client logs out the same cookie gets the plain page. What the harness cannot do is draw the page in the viewer's browser, send the viewer's own cookie handling, or run the viewer's `SameSite` and `Secure` code, so the checks below are the owner's.

What was read of the viewer, and what the build did with it (read, not run): the viewer takes **one** `Set-Cookie` header from the answer to its post and ignores the body; it takes the name up to the first `=` and the value up to the first `;` and **drops the cookie when there is no `;` after the value** (so the pages' header always has attributes after the value); it then marks the cookie `Secure` and `HttpOnly` itself and uses the path `/`, and carries **no other attribute**, so `SameSite` never reaches its browser. The answer to a post that is not a success (any status that is an error) leaves the viewer with no cookie, which is what a refused token gets. The viewer sends the post from its own HTTP stack, so the request has no `Origin` and no `Sec-Fetch-` header (read from its source: `Accept`, `Content-Type` and the UDP port header from the application; `Range`, `User-Agent` and, after a redirect, `Referer` from libcurl; and a `Cookie` from an earlier sign-in, because libcurl's cookie engine is on and the handles are pooled): that is why `/session` refuses a request that carries `Origin` or `Sec-Fetch-` (a browser) and not one that carries `Cookie` or `Referer`, and why a token that is single use, short-lived and bound to the login session is what protects it.

Set up: a grid with `https` pages (the TLS overlay), `[WebSession] enabled = true` on every user server copy, the account service token set, `[GridPages] public_url` set to the pages' address, no web profile address, and no region under the pages' name. Log in with Firestorm (the owner's daily viewer). Then once on a plain-HTTP developer grid (`allow_plain_http`).

> [!WARNING]
> **Viewer limit (2026-12-15): a stock Firestorm does not sign its built-in browser in on a Halcyon grid** ([ADR 0051, the note of 2026-12-15](adr/0051-getting-in-the-login-service-decides-and-the-grid-pages-are-its-web-face.md)). The viewer posts the token and the pages make the session (seen on the developer grid: a browser session existed for the account after each login). But Firestorm gives the cookie to its browsers only when the grid has a web profile address, which this design forbids, or through a Destination Guide loaded before the post was answered. The owner decided not to work around it. A resident signs in on the sign-in page instead ([its checks are below](#brief-123-item-c6-a-sign-in-page-on-the-grid-pages-101)).
>
> The checks below were rewritten on 2026-12-16 for what a stock Firestorm does. The checks that expected a signed-in page from the viewer's own token are gone. The automated test above still covers that path, including the end of the session at logout.

- [x] **The built-in browser shows the plain page.** After the login, open the viewer's built-in browser at `<public_url>/account` (the address bar, or a web floater). Try it once at once, once after opening the Destination Guide, and once on a prim face. *Good:* each time the plain page ("This page is for residents who are signed in"), with no error. With `sign_in_page` on, the layout also has a "Sign in" link. **Record** the viewer's version. If a page ever shows signed in from the login alone, record how you got there: the viewer limit would then be gone for that viewer.
  - Firestorm 7.4.0, compiled locally, and the internal web browser (ctrl-shift-z) going to `http://localhost:8009/account` shows text like "this page is for residents who are signed in. ..."
  - Also after opening the Destination Guide first, and on a prim face: the plain page. The viewer limit above; not a grid fault.
- [x] **The system browser shows the plain page.** Open `<public_url>/account` in Firefox or Chrome, not signed in. *Good:* the plain page, no error, no form that asks for a password.
- [ ] **The viewer's post makes a session, and carries no `Origin`.** With a capture (`mise run wire`, or the viewer's own log with its media-auth debugging on), look at the viewer's `POST` to `<public_url>/session` after login. *Good:* the answer is a success with one `Set-Cookie: halcyon_session=...;` header that has attributes after the value, and the request has no `Origin` and no `Sec-Fetch-` header. **Record** every header the request carries, including a `Cookie` or `Referer` if one shows. The pages refuse only on `Origin` and `Sec-Fetch-`, so a viewer that ever sent either could no longer sign in, even after a viewer fix.
- [ ] **The viewer's own requests do not carry the cookie elsewhere.** With the same capture, use the viewer for a while: the web floaters, the Destination Guide, and the Marketplace Listings floater and its importer. The importer's address is built from the grid's id (`<grid id>.lindenlab.com`), not from the pages' host. *Good:* no request to a name other than the pages' host carries `halcyon_session`. **Record** which of the viewer's requests carry it at all. If a request to another name does, say which floater made it: whoever answers that name would get the cookie.
- [x] **A page signed in on the sign-in page, on a prim face, changes nothing but the session.** Sign in on `<public_url>/account/sign-in` in the built-in browser (the sign-in page's checks below). Then set the media of a prim face to `<public_url>/account`. **Record** whether the face shows the signed-in page, that is, whether the viewer's browsers share one cookie store. If it does, press **Sign out** on the face. *Good:* the page becomes the plain page, the viewer stays logged in, and nothing else about the account changed. The forms that change things ask for the password (stage 3, next), and the sign-in page's checks show its form itself refuses to be drawn on a face.
  - Signed in in the Destinations browser view, CTRL-shfit-Z window was not logged int and MoaP was not. Signing in on MoaP didn't sign in the internal browser, nor another MoaP surface.

### Brief 123 item C4 stage 3: the account page's forms (10.1)

Automated: `AccountChangePageTests` (`tests/Halcyon.GridPages.Tests`, the pages against a stand-in account service: every changing form, every way to get it wrong, and that the account service is never told an account), and `AccountCallerTests`, `AccountPasswordServiceTests`, `AccountInvitesTests` and `AccountTermsServiceTests` (`tests/Halcyon.UserServer.Tests`, the account service routes with a real throttle, a real browser session store and a recording password writer). No viewer test covers this stage: the harness has no browser, so the forms are drawn and pressed only by a real viewer. What follows is the owner's, with Firestorm, after the checks of the section above pass. **With a stock Firestorm it cannot be run**: its built-in browser is never signed in on a Halcyon grid (the viewer limit in the section above).

Set up: as for the section above, with `[SignUp] resident_invites = 2` and `resident_invite_min_account_days = 0` on the user server for the codes, and `[Terms] version` and `require` set for the terms form (the page's terms section shows only while a version is in force). Use an account whose password you know. **With a stock Firestorm the built-in browser is not signed in by the viewer (the warning above), so run these checks after signing in on the page** (`[WebSession] sign_in_page = true`, [the section below](#brief-123-item-c6-a-sign-in-page-on-the-grid-pages-101)): sign in at `<public_url>/account/sign-in` in the built-in browser or the system browser, then open `/account`.

- [x] **The forms are drawn.** Open `<public_url>/account` in the built-in browser. *Good:* the name; the terms with a box to accept; a password form (your password, new, new again); the codes section with a make form; the sign-out button. **Record** anything that is not drawn (a form that is blank, a field with no frame, the lifetime list not opening): the viewer's browser is old and the page uses no script.
- [x] **A click on any button changes nothing without the password.** Press **Accept the terms**, **Make a code** and **Change password** each with the password field left empty. *Good:* the page comes back with "Type your password to confirm the change." and `halcyon-admin user terms ID` and `sign-up invites` show nothing changed. Then type a **wrong** password: "That password is not right", still nothing changed.
- [x] **The terms are accepted with the password.** Type the right password and press **Accept the terms**. *Good:* the page comes back at `/account` with the box gone and the version listed as accepted on this page; `user terms ID` shows the version with `via` `account-page`.
- [x] **A code is made, shown once and never again.** Make a code with the default lifetime and a label. *Good:* the answer shows the whole code once, with the end date; reload the page (press the viewer's reload, which may ask to send the form again: decline, and open `/account` instead). *Good:* the list shows the label and `live`, and the code is nowhere. **Record** what the viewer does on reload of the post's answer. Revoke it with the password: it is listed as revoked, then **Remove from list** with the password removes it.
- [x] **The limit.** With `resident_invites = 2`, make a third code. *Good:* the page says you already hold the most codes you may have unused at once.
- [x] **A prim face cannot be made to do it.** Set a prim face to `<public_url>/account` and press the buttons there with the password empty. *Good:* as above, nothing changes. This is the clickjacking case: the page refuses to be framed and every change needs the password typed in the page itself.
- [x] **Changing the password ends the browser.** Change the password with the right old one. *Good:* the page says the password was changed and that every browser was signed out; reloading `/account` shows the plain page; **the viewer you are logged in with stays logged in**. Log out and in with the new password; the old one is refused. If the account had a web login key (an old website toolkit), it no longer opens anything.
- [x] **A second browser is signed out too.** Sign in the same account with a second viewer (the first one's session ends at the new login; log in the first again), change the password in one. *Good:* the other's `/account` is the plain page.
- [ ] **Too many wrong passwords.** Type a wrong password on a form more times than `[Security] throttle_viewer_logins` allows for one account. *Good:* even the right password is then answered "not right, or there have been too many tries" until the limit lapses, and a login in a viewer with the right password is delayed or refused by the same count.
- [ ] **A plain-HTTP developer grid.** With `allow_plain_http`: *Record* whether the built-in browser is signed in at all, and whether a form post from it carries the cookie and an `Origin` (it must carry an `Origin` of the pages' address, or the form is refused; **record** which).
- [ ] **With a capture** (`mise run wire`): *Record* the request each form sends (the cookie, the `Origin` and the `Sec-Fetch-Site` if the viewer sends one) and which of them a stock viewer's browser omits. A missing `Origin` is refused by design, so a viewer whose browser does not send one cannot use the forms; that is the finding to report with its version.
- [ ] **A script cannot read the cookie.** On a test region on the pages' host (only on a test grid, with `allow_plain_http`; the user server will not issue a token for it, so set the cookie by hand), an HTTP-in script that prints `llGetHTTPHeader(id, "cookie")` shows the other cookies but never `halcyon_session`.

### Brief 123 item C5 stage 2: the second-factor dialog (10.1)

Automated: `TwoFactorLoginTests` (`tests/Halcyon.ViewerTests`, against a real user server and database with `[TwoFactor] enabled` and a key, and an account whose second factor is on): a right password with no code is answered `login` false, `reason` `mfa_challenge` and `message_id` `LoginFailedAuthenticationMFARequired`, with no session made; a wrong code is the challenge again; the right code logs in and the answer carries `mfa_hash`; the same code again is refused (a step is used once); a second login that sends only that `mfa_hash` and the same `mac` logs in and carries no new value; the same value from another `mac` is a challenge; a recovery code logs in once and issues no value; an account without a second factor that sends `token` and `mfa_hash` logs in as before; and no code, recovery code or value is in the captured log. **LibreMetaverse's login does not send `token` or `mfa_hash`**, so the harness makes raw `login_to_simulator` calls the way the viewer's dialog does, to a second copy of the user server that has the setting: it checks the protocol, not the dialog (the same limit as the terms dialog above). The wire shapes are recorded as goldens in `tests/Halcyon.WireGoldens.Tests` (the three refusals and the success with `mfa_hash`). What only a real Firestorm shows is what its dialog does with the answer, so these are the owner's checks.

Set up: run **core upgrade 25**, set a key (`openssl rand -hex 32` as `HALCYON__TWOFACTOR__SECRET_KEY`) and `[TwoFactor] enabled = true` on the user server, and restart it. Turn the second factor on for a test account through the account service's `account/two-factor` calls (`begin`, then `confirm` with the first code from an authenticator app; keep the ten recovery codes). Use the viewer you use every day, and a second computer or a second viewer profile for the remembered-computer checks.

- [x] **The dialog asks for the code.** Log in as the test account with the right password. *Good:* before any region loads, the viewer's second-factor dialog opens, with a field for the code and a box to remember this computer. **Record** what the dialog says (it carries the server's `message_id`, so its own text may name Second Life's support: ADR 0051 decision 12.10 lists that as a known limit), and whether the box is there at all (it shows only when the viewer remembers the user name).
- [ ] **A wrong code asks again.** Type a wrong code. *Good:* the dialog comes back, no avatar arrives, and `halcyon-admin user two-factor ID` still shows the account `on`.
- [x] **The right code logs in.** Type the code from the app, with **Remember this computer** ticked. *Good:* the avatar arrives. **Record** whether a code with a space in the middle (as the app shows it) is accepted.
- [x] **The computer is remembered.** Log out and in again at once. *Good:* no dialog; the login goes straight in. `halcyon-admin user two-factor ID` shows one remembered computer, and **no `mfa_hash` or other secret is in the viewer's log or the user server's**.
- [x] **Not ticked, not remembered.** Make a login with the box **not** ticked, then log in again. *Good:* the dialog opens again. **Record** whether the viewer sends the `mfa_hash` back at all when the box was not ticked (the server issues one after every right code; the viewer decides whether to keep it).
- [ ] **Another computer is asked.** Log in from a second computer, or with a second viewer on the same machine that has a different machine value, as the same account. *Good:* the dialog opens (the remembered value is bound to the machine value the viewer sends).
- [ ] **A recovery code logs in once.** Type one of the ten recovery codes in the dialog. *Good:* the avatar arrives; the same recovery code again is refused; `user two-factor ID` shows nine left.
- [ ] **A password alone never gets in.** From a second viewer log in as the account with the right password and **cancel** the dialog. *Good:* the first viewer stays in (a login that stops at the dialog ends nobody's session), and the account has not logged in anywhere new.
- [ ] **The lock and what the viewer says.** From one address type six wrong codes in a row. *Good:* the sixth is refused with "Too many wrong codes. Please wait N minutes and try again." **Record** how the viewer shows that sentence (it has no `message_id`, so a viewer that only knows the ids may show the plain text, or a generic failure). Then, while locked, log in from a **remembered** computer. *Good:* it logs in. `user two-factor ID` shows the lock's end.
- [ ] **A key that cannot be read.** Stop the user server, set a different key (not the previous one), and start it. Log in as the account. *Good:* the viewer shows "The grid could not check your second factor just now. Please contact the grid's operator if this goes on." and no avatar arrives; put the key back afterwards.
- [ ] **The web login key.** If a website toolkit's account page is available: log in with `web_login_key` for the account. *Good:* refused, as a wrong login.

### Brief 123 item C5 stage 3: the account page's two-factor forms (10.1)

Automated: `TwoFactorPageTests` and `TwoFactorLinkTests` (`tests/Halcyon.GridPages.Tests`, against a stand-in account service): the password is asked before the key is shown, the key page is `no-store` and shows the key once (text in groups of four and the `otpauth://` link with both names escaped, no QR code, no script), a reload asks again and makes a new key, a wrong code leaves it off, the right one shows ten recovery codes once, turning it off and new recovery codes need the password and a code (a recovery code for a code), the computers list shows the viewer's name and days only, forgetting one or all needs the password, the password form carries a code box for an account that has it on, and a post with the session and the anti-forgery value but no password and no code changes nothing. None of it can say what a real viewer's built-in browser does with the pages. Run these with a stock viewer you use every day, a test account, an authenticator app on a phone, and a grid with `[WebSession] enabled` and `[TwoFactor] enabled` on `https`.

With a stock Firestorm the built-in browser is not signed in by the viewer, so open the account page after signing in on the page ([the section below](#brief-123-item-c6-a-sign-in-page-on-the-grid-pages-101)).

- [x] **The section is there.** Log in and open `/account` in the built-in browser. *Good:* a "Two-factor login" section with a password box and "Turn on two-factor login". With `[TwoFactor] enabled` off there is no such section.
- [x] **The key page.** Type the password and press the button. *Good:* the page shows the key in groups of four and a link; **no QR code is expected**. **Record** whether the viewer's browser shows the link usefully (a link with the `otpauth` scheme may do nothing in it) and whether the key can be selected and copied.
- [x] **The app takes the key.** Type the key into the phone's authenticator app (or open the link on the phone). *Good:* the app lists an account named with the grid's name and the resident's, and shows six digits.
- [ ] **A wrong code leaves it off.** On the key page type a wrong code. *Good:* the account page comes back with "not right", and says that turning it on is not finished; the next login asks for no code.
- [ ] **A reload asks again.** Go back to the account page and press "Start again with a new key" without a password; then with the password. *Good:* no key without the password; with it a new key, and the app's first entry no longer matches. **Record** what the browser does on a reload of the key page (it may offer to send the form again; that makes a new key).
- [x] **The right code turns it on.** Type the code the app shows. *Good:* ten recovery codes in groups of four, once; the account page afterwards says "on" and "10 recovery codes left" and shows no code. The next login asks for the code (the stage 2 checks above).
- [x] **A prim face cannot turn it off.** Put the account page on a prim face (media on a prim) in a region of a test grid and click "Turn off two-factor login" without typing a password and a code. *Good:* nothing changes (the browser may not even send the form: the boxes are required). With the password and a **wrong** code: still on. With both right: off.
- [ ] **New recovery codes.** With the password and a recovery code in the code box. *Good:* ten new codes once, the old ones refused at the next login, "recovery codes left" says 10.
- [ ] **The computers.** Log in once with "Remember this computer" ticked, open the account page. *Good:* the viewer's name and two days (remembered, last used), no time of day, no long value. "Forget" with the password removes it; the next login asks for the code. "Forget every computer" does the same for all.
- [ ] **The password form.** Change the password with the right code. *Good:* the page says it was changed and every browser was signed out. With no code or a wrong one: a sentence, and the old password still works.
- [ ] **The dialog, end to end, with the page's codes.** Log out and in. *Good:* the challenge dialog opens and takes a code **typed with spaces** (as the app shows it, `123 456`); the box "Remember this computer for 30 days" is there **only when the viewer remembers the user name**; ticked, the next login asks nothing; unticked, it asks again; **a recovery code from the page is accepted in the same field** (and is gone from "recovery codes left").
- [ ] **After the operator's reset the login asks nothing.** Run `halcyon-admin user reset-two-factor ID` for the account. *Good:* the next login needs the password alone, the account page offers to turn it on again, and the old key, recovery codes and remembered computers are gone.
- [ ] **A viewer without `Origin`.** If the viewer's browser sends no `Origin` the forms refuse (`400`, "could not be checked"): **record** that for these forms as for the C4 ones.

### Brief 123 item C6: a sign-in page on the grid pages (10.1)

Automated: `SignInPageTests`, `AccountServiceClientSignInTests` and `AccountBarTests` (`tests/Halcyon.GridPages.Tests`, the pages against a stand-in account service: both steps, every way to get a post wrong, the return path list, the layout line and its caching headers), `WebSignInServiceTests`, `WebSessionStoreTests` and `WebSessionRoutesTests` (`tests/Halcyon.UserServer.Tests`, the account service routes with a real throttle and second-factor check, the two session kinds in the memory store and in Valkey and Garnet, and every ending), and `UserServerWebSessionTests` (`tests/Halcyon.IntegrationTests`, two real user server copies and the shared store: a sign-in survives a viewer's login and log-off and is seen by the other copy, a password change ends it, the grid info key). **Not tested by anything automated: what a real viewer's browsers do with the form.**

Set up: as for the signed-in browser above, and `[WebSession] sign_in_page = true` on every user server copy. Use a test account whose password you know, and a second with two-factor login on (the stage 3 checks above). Check each in Firestorm's built-in browser (the web floater) and in a system browser.

- [x] **The layout shows it.** Open `<public_url>/splash`, `/about` and `/status` in the built-in browser. *Good:* each shows a "Sign in" link. **Record** how the viewer's browser draws it. With the switch off: no link, and the pages are what they were.
- [x] **A sign-in works in the built-in browser.** Press "Sign in", type the name into the one "Name" field (first and last name with a space between them, as in the viewer's login) and the password. *Good:* you land on the page you came from (try it from `/about`), now showing "Signed in as" and your name and a sign-out button; `/account` shows the signed-in page with its forms. **Record** whether the viewer's browser keeps the cookie across the redirect and across closing and opening the floater (on an `https` grid the cookie is named `__Host-halcyon_session`: record whether the browser takes it).
- [x] **A sign-in works in the system browser.** The same in Firefox or Chrome. *Good:* the same.
- [ ] **The name can be typed as `First.Last` or as one word.** Sign out, then sign in typing the name as `first.last` with a dot and no space (any case), then, with a single-name account, as its one word, and once more with extra spaces around and inside (`  First   Last  `). *Good:* each signs in. A name with an underscore between the parts, with an `@`, or with three words shows "That name, password or code cannot be used."
- [x] **A wrong password and a wrong name look the same.** Type a wrong password, then a name that does not exist. *Good:* both show "That name, password or code cannot be used." after about the same wait, and no cookie is set. **Record** whether the browser offers to keep the form's name (it should never show the password).
- [x] **Two-factor login.** Sign in with the second account. *Good:* after the right password a second form asks for a code; a wrong code asks again (three tries, then it starts over); a right code, or a recovery code, signs in. A wrong password for this account is the same sentence as any other. **Record** whether a box "remember this computer" is there (it should not be).
- [ ] **The return path.** Open `<public_url>/account/sign-in?next=/terms` and sign in. *Good:* you land on `/terms`. Then try `?next=https://example.org`, `?next=//example.org` and `?next=/nowhere`. *Good:* each lands on `/account`.
- [x] **Sign out.** Press the sign-out button of the layout. *Good:* you are back on the page with "Sign in" again, and the viewer (if you are logged in) stays logged in.
- [x] **The viewer's log-off does not end it.** Sign in on the page, log in with the viewer, log out of the viewer, reload a page. *Good:* still "Signed in as". (A session the viewer's own token made is ended by the log-off: that is the earlier checks.)
- [x] **A password change ends it.** With two browsers signed in as the same account, change the password in one. *Good:* the other shows "Sign in" at its next page.
- [ ] **An operator ends it.** Run `halcyon-admin user end-web-sessions ID`. *Good:* every browser shows "Sign in" at its next page and the command prints how many it ended (both kinds).
- [-] **A prim face cannot show the form.** In a region of a test grid put `<public_url>/account/sign-in` on a prim face as media. *Good:* the face shows no form (the page refuses to be framed). The resident's rule stays: type the password only where the address is the grid's own.
  - MoaP is just a browser, not a frame, thus it'll display anything a browser can. It's also NOT a shared experience: each user sees their own browser instance.
- [ ] **The limit.** Type wrong passwords for one account from one address more times than `[Security] throttle_viewer_name_failures` allows (20 by default, in a 15-minute window; `throttle_viewer_logins` is only the on-off switch), on the page and in the viewer together. To make it quick, lower that setting for the test. *Good:* the right password is then refused on the page and in the viewer until the limit lapses.
- [ ] **Grid info.** `get_grid_info` carries `account`. **Record** whether the viewer logs anything about the unknown key.

### Brief 123: telehub spawn points (10.1)

Automated: `TelehubTests` (the two conversions: no rotation, an all-zero one and a quarter turn), `TelehubSpawnTests` (a visitor lands at the telehub plus the offset, or at the telehub when it has no spawn points; the offsets the viewer is told for a rotated telehub; "spawnpoint add" stores the world-frame offset) and `DeathTests` (a rotated telehub); no real viewer. What only a real viewer shows is where Firestorm draws the spawn-point beacons, and where a routed visitor lands. Use **Test User** (the estate owner) and **Test Friend** (not an estate manager).

Set up, as Test User:

1. In World > Region/Estate > Estate, untick **Allow direct teleport**.
2. Rez a cube named **Hub** and turn it a quarter turn about Z (rotation Z 90).
3. In the Region/Estate window's telehub panel, select Hub and press **Connect Telehub**.
4. Rez two small cubes, one 5 m east of Hub and one 5 m north. Select each and press **Add Spawn Point**.

- [ ] **The beacons sit on the cubes.** *Good:* the telehub panel's spawn-point beacons are drawn on the two small cubes. Before 10.1 they were drawn a quarter turn away from them on a turned hub.
- [ ] **A visitor lands on a spawn point.** As Test Friend, teleport into the region several times by double-clicking a spot on the World Map far from Hub. *Good:* each arrival is on one of the two small cubes, and both are used. No arrival is at the spot clicked or near the region's corner.
- [ ] **With no spawn points, at the hub.** Remove both spawn points and teleport Test Friend in again. *Good:* the arrival is at Hub.
- [ ] **A manager is not routed.** Teleport Test User in by the map. *Good:* the arrival is at the spot clicked.

### Brief 31: TLS in front of the grid (ADR 0030)

Automated: `TlsViewerTests` (the pinned Caddy in `tls internal` mode in the layout of ADR 0030 decision 9, two host names and a route per region process; a headless viewer logs in over
https, and the login's seed, every capability of the seed response and every URL on the event queue (the neighbour's seed, a teleport's) are https on the proxy under their prefix; inventory,
a texture and a mesh load over https; a client that does not know the proxy's root refuses it), `NeighbourTests` and `TlsComposeTests` (the Compose grid with `compose.tls.yaml`). None of
them can say that a real viewer is content. LibreMetaverse 3.3.0 does not connect to a neighbour region it is told about (`EventQueueTap` does what a viewer does), so a viewer's behaviour
at a region border through the proxy is only as proved as that.

The event queue (`EventQueueGetModule`) keeps the last batch it sent until the viewer's next poll acknowledges it and sends it again when it does not; `EventQueueGetModuleTests`
and `EventQueueBatchesTests` prove that, and this checklist can only show that nothing is repeated at the viewer. **That replay is tested at HTTP level only**: polls sent by a test client
that discards a response, against the region's real listener. No test cuts a real connection (a proxy that resets one mid-response, a viewer that drops its socket) and then watches a viewer
or a headless client carry on, and the TLS viewer test does not exercise it; a viewer's own handling of a repeated batch id is part of the manual check below.

- [ ] **Firestorm against a public hostname.** Run the grid with `compose.tls.yaml` on a host that has two DNS names (the grid's and the regions') pointing at it, port 443 reachable and a real
      certificate from the ACME authority (not `HALCYON_TLS=internal`), or the same from `halcyon-admin grid init --tls caddy`. Enter the grid's login address, `https://GRIDNAME/login`
      (or just the grid's name: the viewer asks `/get_grid_info` there), and check: no certificate warning at login, at a teleport to the second region, or at a region border; the
      inventory opens; textures and meshes load, including the second time with a fresh cache; an upload works (a texture, a notecard save); the grid pages open from the splash screen;
      chat and instant messages arrive; a notification that comes while you are teleporting (an IM, a group notice) arrives once, not twice; the viewer's log shows no `http://`
      address handed by the grid. Watch the texture and mesh loading on a busy region: **this is the check of the viewer's per-host connection limits** (below).
      Then repeat with `HALCYON_TLS=internal`: Firestorm refuses the certificate until its `NoVerifySSLCert` debug setting is on (the setting is the viewer's, not the grid's).
- [ ] **Two hosts against a port per listener, in Firestorm.** If textures or meshes load visibly slower than on a grid without the proxy, or the inventory stalls while a region is rezzing,
      note it with the viewer version and the region's size: it is the case the measurement below could not reach. A port per listener is still valid configuration (`public_url` with a port and no
      prefix for each listener; the Compose files do not use it).

What was measured (`TlsLoadMeasurementTests`, an explicit test: `dotnet test tests/Halcyon.ViewerTests --filter FullyQualifiedName~TlsLoadMeasurementTests`; the numbers below are one run on a
developer machine with Caddy in a container and everything on loopback, and mean only that): a burst of 480 texture requests (1.3 KB each), 160 mesh requests (2 KB each) and 100 inventory
requests, every request started at once, by a .NET `HttpClient` that limits its connections per host and port, median of five runs, milliseconds:

| Connections per host and port | Layout | Whole burst | Mean inventory request | Mean texture request |
| --- | --- | --- | --- | --- |
| 2 | no proxy | 1192 | 44 | 601 |
| 2 | two hosts, one port, a prefix per listener | 1399 | 670 | 699 |
| 2 | a port per listener | 1240 | 48 | 612 |
| 8 | no proxy | 887 | 16 | 421 |
| 8 | two hosts | 914 | 400 | 422 |
| 8 | a port per listener | 916 | 23 | 423 |
| 32 | no proxy | 918 | 10 | 442 |
| 32 | two hosts | 912 | 392 | 440 |
| 32 | a port per listener | 909 | 25 | 440 |

What it shows, and no more: for this client, in a burst, **requests to the inventory service wait in the same per-host queue as the textures and meshes when both are on the grid's host** (an
inventory request took 400 to 670 ms against 10 to 48 ms with a port each), while the textures and meshes themselves took about the same in every layout once the client may open eight connections
or more (at two connections the two-host layout took 17% longer for the whole burst). It does not show what Firestorm's limits and HTTP stack do, what a wide-area connection does, or anything
about large assets: a first attempt with 100 to 200 KB textures and meshes took 30.0 seconds per burst at two connections in every run, with no proxy at all, which was not explained (an
agent-bandwidth throttle at Aperture is the guess, not a finding), so the test uses small assets and measures requests and connections, not bytes. HTTP/2 (which Caddy offers) was not
measured: the client spoke HTTP/1.1.
