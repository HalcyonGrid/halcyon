# Triage of HalcyonGrid/halcyon's open issues and pull requests

Every open issue (81) and pull request (4) on GitHub, read on 2026-11-12 and judged against
branch `modernize/dotnet11`. Descriptions were read for all; comments were read for #71, #74
and #103 on that day and for every other issue and pull request that has comments on
2026-11-13. "Brief NN" is a handoff brief in `../halcyon-modernization/handoff/`. Nothing
was posted to GitHub.

Outcomes: **fixed** (the branch fixes it), **obsolete** (about something the modernization
removed or replaced), **covered** (a brief will do it), **quick** (a real defect, small: brief
24 fixes these), **bug** (real, needs work), **feature** (worth keeping), **won't do**, **owner**
(needs a decision).

## Pull requests

| # | Title | Outcome |
| --- | --- | --- |
| 31 | Sit target config | **fixed**: merged on the branch (plan 08) |
| 90 | Whitelisted items | **fixed**: its two fixes cherry-picked (plan 08); the InWorldz-specific rest not taken |
| 150 | Bump word-wrap (npm) | **obsolete**: the npm release tooling was retired |
| 162 | Update README.md | **fixed**: the archive.org link taken (plan 08) |

## Issues

| # | Title (short) | Outcome | Reason, evidence |
| --- | --- | --- | --- |
| 1 | Ubuntu install package | **feature** | Owner (2026-11-13): deliver a container image per service and spin grids up with Docker Compose or Kubernetes, instead of a .deb/PPA. Brief 12's `grid init` would emit Compose and Kubernetes definitions beside the systemd units. Needs a brief. |
| 2 | PhysX on Linux | **obsolete** | Jolt replaces PhysX (ADR physics/0002, brief 01) |
| 3 | CRLF in scripts on Windows only | **bug** | Scripts and notecards should hold LF only, as in SL; find where the server writes CRLF, normalize on save |
| 4 | `"\r"` fails to compile | **fixed** | 1859b328 (ADR phlox/0009). Comments: the failure covered every escape, not just `\r`; ADR phlox/0009 accepts any character after a backslash. |
| 5 | Scripts/notecards saved with CRLF | **bug** | Same root as #3 |
| 6 | Grid services read Halcyon.ini from the local folder | **covered** | Brief 07 (TOML layering and the readers of Halcyon.ini) |
| 7 | .NET Core | **fixed** | .NET 11 (ADR 0008) |
| 8 | Default wearables/Library items blocked by owner check | **bug** | Library items are shared; the owner check must allow them. Comment: a grid works around it with a Grid Library user account whose inventory is copied into new accounts. |
| 9 | Display names | **covered** | Brief 20 item 1 |
| 10 | Animation state wrong when logging in while falling | **bug** | Re-test after brief 01 (Jolt). Comment: the login-time animation start seems to be triggered by the first AgentUpdate, so something in the initial send is missing; walking one step fixes it. |
| 11 | `save oar` store-assets flag | **owner** | Owner (2026-11-13): disinclined to keep OARs, because of ownership problems, if there is a better way. Hold until that is decided. Comment: Halcyon writes and reads OAR 0.2 only; 0.6 to 0.8 differ little for reading. |
| 12 | `save oar` errors | **owner** | Owner (2026-11-13): same as #11; hold. If OARs stay: re-test against current serializers; see #74. Comments: the reporter promised logs from a Halcyon OAR and an OpenSim OAR (2018); none came. |
| 14 | Bots wear items from prim inventory | **covered** | Brief 23 item 6 (same as phlox#9) |
| 16 | Rename and alias `iw*` to `hal*` | **covered** | Brief 23 item 5 |
| 17 | Load script functions from a DLL | **owner** | Intent: a grid adds script functions without changing core code, loaded once at startup (not while running). Difficulties: (1) ADR 0012 bans loading by name, startup included, so it needs a narrow amendment (an explicit config list, no directory scanning). (2) Phlox has no extension seam: function ids are positions in a static table in `SyscallShim`, signatures are in `Types/Defaults.cs`, and the call surface is the fixed `ISystemAPI`. (3) Compiled scripts store the numeric function id, so ids from load order would break bytecode when a grid's plugin set changes; ids would need a reserved range derived from the function name, with a startup failure on collision. Owner has no strong opinion on the idea |
| 18 | Unit tests in CI | **fixed** | `.github/workflows/ci.yaml` runs unit and integration tests |
| 23 | Function to get the avatar's seat | **won't do** | Comments read. The use case is an attachment that detects what its wearer sits on (to ignore dance pads). `llGetObjectDetails(agent, [OBJECT_ROOT])` returns the seat object's root prim, which `OBJECT_NAME`/`OBJECT_DESC` lookups can then identify; it already accepts any avatar id in the region with no permission check (`LSLSystemAPI.cs` near line 14172), as SL does. The owner's objection in the thread, that a new function would let any script look up an arbitrary agent's seat, therefore applies equally to the existing `OBJECT_ROOT`; the same call already exposes any avatar's position and velocity. Restricting it to the owner or to granted permissions would be a Halcyon-only privacy change to an SL-compatible call, which is its own decision. Only the exact prim within a linkset is unavailable, and the use case does not need it |
| 35 | Remove standalone mode | **feature** | Owner (2026-11-13): remove standalone mode, so the code is only how the system runs in practice. The integration tests and `grid init`'s first run use standalone today and have to move to grid mode (the tests already boot the user, grid and messaging servers with a grid-mode simulator, 354d0d83). ADR 0012 keeps the communications seam because it has two implementations; with one left, the seam goes too. Needs a brief. Comments: an earlier discussion in the old chat room concluded standalone stays because it is the easy way to test; the reporter doubted it works. |
| 36 | World Library implementation | **owner** | Discussion; ties to #128 |
| 37 | Remove multiple regions per simulator | **owner** | Operational choice; the common website toolkit runs one region per process. Comments: the limit came from PhysX being single-instance (and local SQLite); Jolt may remove it. Benefits listed: cheaper ocean regions, multi-region standalone, simpler code. |
| 38 | Database migrations | **covered** | Brief 13 item 3 (versioned upgrade scripts), used by 11 |
| 39 | `STATUS_ROTATE_X/Y/Z` ignored | **covered** | Physics: brief 01 (rotation locks in Jolt) |
| 40 | Away status slow to clear | **bug** | Needs reproduction with Firestorm. Comment: seems to happen when going AFK and then acting immediately (moving the mouse over the window). |
| 42 | Lag spike on avatar login | **bug** | Measure after brief 01; probably appearance and inventory work on the heartbeat |
| 43 | Animesh | **covered** | Brief 15. Comment: upstream OpenSim has Animesh; not trivial here because agent and `ScenePresence` differ; new CAPS and login changes are needed. |
| 53 | `halGetTransaction()` | **owner** | Owner (2026-11-13) leans away: it would need a full risk analysis, which is not planned now. Deferred. |
| 56 | Object metadata sent late | **bug** | ObjectProperties timing; check with brief 14's harness |
| 59 | Profiles fail in Alchemy viewers | **covered** | Brief 20 item 2 (`AgentProfile`); Alchemy is not a target (ADR 0022). Comments: the race may be in the viewer, the server or the protocol, and the old profile system is deprecated. One comment reports `hop://` landings underwater at 128,128,0 (off-topic; see #60). |
| 60 | Login location ignored in Alchemy viewers | **bug** | Check the `start` login parameter with Firestorm; Alchemy itself is not a target. Comment: also seen by a maintainer, thought to be an Alchemy bug; a separate report in #59 (hop landing at the wrong position) may be related. |
| 62 | Worn attachments end up in Lost & Found | **bug** | Teleport and child-agent path. Comment: a maintainer asked for reproduction steps (2019); none given. |
| 63 | Terraforming CPU | **bug** | Profile after brief 01 |
| 64 | Hex floats `(float)"0x1p20"` | **quick** | SL parses C hex floats in string casts; Phlox's cast does not. Part of the SL parity work (#75). |
| 67 | `llGetNotecardLine` by UUID | **quick** | SL accepts a notecard key; Halcyon takes the name only. Part of the SL parity work (#75). |
| 69 | Script running flag not persisted | **bug** | Shift-copy and restart re-enable stopped scripts; related to brief 23 item 1 |
| 70 | Landing-point routing default | **quick** | Owner (2026-11-13): SL behaviour is the default stance, but a better experience is welcome and this is one. When a parcel's landing point is set, switch its routing from Anywhere to Landing Point; the owner can change it back. The issue also mentions viewer tweaks, which are out of scope. |
| 71 | Prim contents stop at 26 items in Firestorm | **covered** | Maintainers traced it (2023) to the old LibreMetaverse message definitions; the branch is on LibreMetaverse 3.3 (ADR 0011) and brief 14 adds `RequestTaskInventory`. Verify with Firestorm (validation checklist) |
| 72 | Messaging service stops on Linux/Mono | **covered** | Mono is gone; brief 04 starts the grid servers in tests. Comments: stale `PRESENCE` rows for offline users were reported in the same thread (see #100); the Mono diagnosis was a Windows-compiled messaging server on Mono. |
| 74 | Asynchronous OAR saves produce incomplete archives | **bug** | Completion is reported before the archive is written; serious for backups. Matters while OARs exist; if #11 and #12 end with OARs replaced, this goes with them. |
| 75 | `llTeleportAgent` missing | **feature** | `iwTeleportAgent` exists; add the SL name with SL's permission rules. Comments: maintainers agreed `llTeleportAgent` must keep SL's meaning, not be an alias of `iwTeleportAgent` (a parcel owner could trap or orbit strangers). Start with: script owner is the agent; later same-region cases (parcels of the script owner, or estate owner or manager) and Experiences. Owner (2026-11-13): sync with the commands SL supports. That is an audit of every SL function, constant and event against Phlox, listing what is missing or different (#64, #67, #75 and #113 are instances); no brief yet. |
| 77 | Group message attachment database error | **bug** | Same family as #107, #108. Comments: `offlines.binary_bucket` was 45 characters; widening it to 128 removes the database error but the attachment still fails ("item not found"). A 2022 report shows `getUserRootFolder` throwing a `NullReferenceException`; the 2025 comment says `FlexiGroupsModule` edits `binaryBucket` at fixed offsets before LLSD parsing, and a maintainer suspects the code looks the inventory owner up as a user although groups own inventory. |
| 89 | Terrain bumps after loading a raw terrain | **bug** | Heightmap not resent to physics or viewers; re-test after brief 01. Comments: restarting the region after loading the terrain is the workaround; the reporter wants no restart. |
| 91 | `llCastRay` parameters ignored | **covered** | Ray casts are the physics engine's: brief 01 |
| 92 | OAR from OpenSim loads wrong | **bug** | OpenSim OAR compatibility. Comments: Halcyon-exported OARs reload fine; OpenSim OARs often do not, and a delete-region, reload, restart sequence sometimes fixes them. See #111 for why they are not interchangeable. See #11: OARs may be replaced. |
| 93 | Vehicles lose collisions after crossing | **covered** | Brief 01 |
| 97 | Stable URL for object HTTP | **won't do** | SL has none either; workaround exists (label: has workaround). Comments: maintainers declined it as a core feature (security, resource limits); an object-name directory is better done as an external service or an optional module. A 2025 comment suggests keeping a stable URL in linkset data (#141). |
| 98 | Chat across region borders | **won't do** | Not SL behaviour; scripts can relay |
| 100 | Online status wrong | **bug** | Presence; brief 04 exercises grid mode. Comment, root cause: the `agents` row is cleared on logoff, not on disconnect, so a viewer crash leaves the grid thinking the user is online; IM delivery (offline IMs, inventory offers, friend requests) then waits until the second login. Fix: clear on disconnect and time out stale rows. |
| 101 | Animation state lost on teleport | **bug** | Same family as #10. Comment: also lost on a teleport within a region; the animation tracking needs an overhaul. |
| 103 | Random textures missing | **feature** | Owner (2026-11-13): Aperture is the way textures and meshes are served. SL no longer serves assets from its regions, and the region's own asset serving may be removed. A maintainer's 2023 diagnosis was a race between the asset server, the region and Aperture; if the region stops serving, the race goes. Consequences: brief 14 item 6 says to serve `ViewerAsset` from the simulator if Aperture cannot, and that fallback is now the wrong way round; extend Aperture instead (a separate repository) and have the region only hand out the capability URLs. Brief 05 item 6 (`docs/aperture.md`) should say Aperture is required. Needs a check of every capability that serves assets. |
| 105 | Insecure AES in `iwStringCodec` | **bug** | `LSLSystemAPI.AesEncrypt`/`AesDecrypt` (around line 16422): CBC with a caller-supplied vector string; replace with authenticated encryption while still decrypting old data, or deprecate. Security: do it with tests and review |
| 107 | IM attachments fail (`offlines.binaryBitbucket` too small) | **bug** | Widen the column through the upgrade mechanism of brief 13, then fix the encoding. Comments in #77 show widening the column is not enough; do the encoding fix with it. |
| 108 | Group notice attachments fail | **bug** | Same as #107 for `osgroupnotice.BinaryBitbucket`. Comments agree with #77. |
| 110 | Embedded notecard "missing from the database" | **bug** | See #163: a candidate fix exists. Comments: a nested inventory item inside a notecard still points at the sender's inventory, which is blocked, so transfers need to copy embedded items. A covenant test showed new notecards "missing" after a relog while copies of existing ones stuck, unless the name was completely different. |
| 111 | Mesh corrupted after OAR load and restart | **bug** | Re-test against the serialization tests. Comments: Halcyon OARs hold protobuf-serialized assets, which OpenSim cannot read, and materials are lost; OpenSim to Halcyon loses physics shapes. OARs were only made portable between Halcyon grids. |
| 113 | `llList2ListStrided` with one element | **quick** | Differs from SL for lists of length 0 or 1 (issue has SL's results). Part of the SL parity work (#75). |
| 117 | Physics shape type corrupted in mixed objects | **bug** | Brief 01. Comments point at persistence, not the engine: the shape type shows correctly in the editor but is lost on every region restart, mostly for objects with 50 or more mesh prims from an OAR; a comment suspects it is not saved with the object. Re-test after brief 01, and check the serializer. |
| 120 | Centralized configuration | **covered** | Comments (27, read 2026-11-13): no consensus in the thread. Positions: a minimal local file with the rest in a database table; uniform path options for the grid services; regions that only know the grid server's URL; Consul or etcd; the website supplying `region.xml` (the common website toolkit does). Agreed: write an RFC first, and keep configuration simple for world owners. ADR 0016 and 0020 cover the layering and first run; central fetch or push of region settings is not covered. |
| 123 | Camera jitter: send linkset positions in one packet | **feature** | Object update batching. Comment: a packet has a size limit, but updates for several objects can share packets, as SL does. |
| 126 | Phlox scheduler exception | **quick** | The 2021 comments traced it to `SceneObjectPartInventory`: `_ReplaceItem` (line 704 on) and `HandleChangedScripts` (line 758) read and enumerate `m_items` without the lock the other methods take, so a script unloading while the inventory changes throws "collection was modified". Take `lock (m_items)` in both. |
| 128 | Library's "OpenSim Specific Scripts" folder | **quick** | `bin/inventory/ScriptsLibrary/ScriptsLibraryFolders.xml` and `...Items.xml`: remove the three scripts |
| 129 | UserServer `InvalidCastException` (DBNull) | **quick** | `MySQLUserData.readUserRow` casts nullable columns (`userInventoryURI`, `userAssetURI`, line 218 on) to `string` without a null check |
| 130 | Prim number of another prim by name | **won't do** | Ambiguous with duplicate names; a loop over `llGetLinkName` does it |
| 131 | Vivox 5, Mumble | **covered** | ADR 0023: own WebRTC voice later. Comments: Firestorm speaks the Vivox 4 protocol and the SLVoice program cannot be changed by viewer developers (licence), so Vivox 5 or Mumble needs a viewer change as well; FreeSWITCH voice already works with SLVoice; a built-in voice service was the suggested long-term answer. |
| 137 | Jump when an object becomes physical | **covered** | Brief 01 |
| 138 | Physics shape ignores slice | **covered** | Brief 01 (mesher) |
| 139 | Old InWorldz URL in decline messages | **quick** | Correction: it is in C#. `Util.LocationURLPrefix` defaults to `http://places.inworldz.com/` (`OpenSim/Framework/Util.cs:2107`), replaced only by the `slurl_base` setting read in `GridInfoService.cs:103`; `bin/Halcyon.sample.ini:484` shows the same default. Comments report it in toasts and nearby chat for given items. Fix: drop the default or build it from the grid URL. |
| 141 | Linkset data | **feature** | SL today: a store of 128 KiB per linkset (name and value measured in UTF-8; protected pairs cost 32 bytes more), with no limit on a single value besides the total. Functions: `llLinksetDataWrite`, `WriteProtected`, `Read`, `ReadProtected`, `Delete`, `DeleteProtected`, `Reset`, `ListKeys`, `FindKeys`, `CountKeys` and `Available`, and a `linkset_data` event. A password protects a pair; there are no reserved characters (#160). The store belongs to the root prim and stays with the object; SL's wiki leaves open which pairs survive when linking overflows it. It is additive, so a brief of its own. Comments: `llLinksetDataListKeys` answers the lost-keys worry; storage and format suggestions (database, JSON) are implementation notes. Source: SL wiki, `LlLinksetDataWrite` and Limits pages. |
| 143 | Group notices show no message | **bug** | Same family as #108. Comments: reporters link it to the embedded-notecard bug (#163); the message text is replaced by the grid name. |
| 152 | Cannot connect with Firestorm 6.6 | **covered** | Brief 14's harness and checklist; ask the reporter to retry on the new release. The stop at "Connecting to region" is not explained by anything in brief 27's research: it still waits for the owner's Firestorm 7 run on the Compose grid (brief 18 stage C wrote the instructions; the viewer log and the grid logs of that run are what the next session needs) (the login response was checked against the viewer's stricter XML-RPC reader and passes). Comments: the reporter got in with Firestorm 6.6.3 and another user found 6.6.14 better than 6.6.17; the console logged repeated "Cannot POST" to the event queue CAP. |
| 153 | Saving an outfit loses other outfits (Firestorm) | **fixed** | The lost skeleton ("Error retrieving inventory skeleton") is fixed by brief 27: every folder change is checked (`InventoryFolderRules`), the login repairs a root that was lost, and it creates the six system folders the viewer can no longer create. The folder creation and outfit halves are fixed by brief 18 (AISv3 served by the inventory service: create folders, replace the Current Outfit links, keep every folder's version honest); `tests/Halcyon.ViewerTests/AisTests.cs` saves three outfits and checks all keep their links, and the line "Save an outfit; the other outfits survive (#153)" in `docs/viewer-validation.md` is for the owner's Firestorm 7 run. Comments: Firestorm 6.6.16 and later fail with "Error retrieving inventory skeleton"; calling `CreateInventorySkel` at that point let login succeed. Viewers refuse inventory with duplicate system folders. Beq Janus suspects missing `FetchInventory2`, `FetchInventoryDescendents2`, `FetchLib2` and `FetchLibDescendents2` CAPS. Check that brief 14 or 18 covers them and the skeleton recreation. |
| 154 | Fails on Windows Server 2008 R2 after cipher changes | **obsolete** | .NET 11 uses the operating system's current TLS; Windows Server 2008 R2 is not supported by current .NET, so such hosts must be upgraded. Note it in the upgrade guide (brief 09 part 2). Comments: the real causes were a commented-out `supportedRuntime` line in `Halcyon.exe.config`, MySQL 8 authentication against an old connector (this branch uses MySqlConnector 2.6.2), and the asset cache stalling on a WHIP folder. |
| 155 | Land impact wrong when editing worn objects | **bug** | Cost calculation for attachments |
| 156 | `llSetPhysicsMaterial` values revert | **covered** | Brief 01 |
| 157 | Child-prim collisions reach root script after 7 minutes | **covered** | Brief 01 (collision events) |
| 158 | `llPassTouches`, `llPassCollisions` inconsistent | **bug** | Event routing between child and root. Comment: it may only affect mesh child prims; a mesh cannot take the Prim physics shape (as in SL), which falls back to Hull. |
| 159 | `llDetectedDescription` | **won't do** | Not an SL function; `llGetObjectDetails(llDetectedKey(n), [OBJECT_DESC])` |
| 160 | Linkset data reserved characters | **won't do** | Part of #141's design, not a separate change. Comment: suggests JSON for the whole store. |
| 161 | Year-2038 Unix time | **owner** | LSL integers are 32-bit in SL too; no change without SL doing the same |
| 163 | Two inventory and notecard bugs, candidate fixes | **bug** | A fork (branch `verge-base-fixes`, commit 30b01b1a and one more) separates task-notecard uploads, and fixes inventory loss with newer Firestorm. Evaluate against briefs 14 and 18, which add those capabilities |
| 164 | Restore IAR (inventory archives) | **won't do** | Owner (2026-11-13): no. The skeletal IAR code was never fully implemented, per a comment in #150. |
| 165 | Physics toggle glitch | **covered** | Brief 01 |

## Findings without an issue

Defects found while working that have no GitHub issue, so no row above. Nothing was filed.

| Found | Finding | Outcome |
| --- | --- | --- |
| 2026-11-15 | The UDP `CopyInventoryItem` packet names the agent to copy from, and `Scene.CopyInventoryItem` honoured it: a modified viewer could copy another agent's copy/no-transfer items (a worn attachment's item ID goes to every viewer that sees it), with no Transfer check | **fixed**: 1e4217f4 refuses any source outside the library and the caller's own inventory |
| 2026-11-15 | `Scene.RezScript` stored the owner and creator named in the packet on a new script in a prim | **fixed**: 3b13cb0c, found in the same sweep |
| 2026-11-15 | `CheckedInventoryStorage.CreateItem` checks that the item's owner is the caller but not that the destination folder is too, so a viewer that knows another agent's folder ID can put an item of its own in it | **owner**: not fixed here; belongs with the folder rules of brief 18 stage B |

## Counts

85 in all: fixed 7 (3 of them pull requests), obsolete 3, covered by a brief 20, quick 8, bug 27, feature 6, won't do 7, owner 7.
