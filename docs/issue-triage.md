# Triage of HalcyonGrid/halcyon's open issues and pull requests

Every open issue (81) and pull request (4) on GitHub, read on 2026-11-12 and judged against
branch `modernize/dotnet11`. Descriptions were read for all; comments only for #71, #74
and #103 (the public API allows 60 requests an hour without a login). "Brief NN" is a
handoff brief in `../halcyon-modernization/handoff/`. Nothing was posted to GitHub.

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
| 1 | Ubuntu install package | **feature** | Brief 12's `grid init` emits systemd units; a .deb/PPA would be its own work |
| 2 | PhysX on Linux | **obsolete** | Jolt replaces PhysX (ADR physics/0002, brief 01) |
| 3 | CRLF in scripts on Windows only | **bug** | Scripts and notecards should hold LF only, as in SL; find where the server writes CRLF, normalize on save |
| 4 | `"\r"` fails to compile | **fixed** | c9ccaf55 (ADR phlox/0009) |
| 5 | Scripts/notecards saved with CRLF | **bug** | Same root as #3 |
| 6 | Grid services read Halcyon.ini from the local folder | **covered** | Brief 07 (TOML layering and the readers of Halcyon.ini) |
| 7 | .NET Core | **fixed** | .NET 11 (ADR 0008) |
| 8 | Default wearables/Library items blocked by owner check | **bug** | Library items are shared; the owner check must allow them |
| 9 | Display names | **covered** | Brief 20 item 1 |
| 10 | Animation state wrong when logging in while falling | **bug** | Re-test after brief 01 (Jolt) |
| 11 | `save oar` store-assets flag | **feature** | Small console change |
| 12 | `save oar` errors | **bug** | Re-test against current serializers; see #74 |
| 14 | Bots wear items from prim inventory | **covered** | Brief 23 item 6 (same as phlox#9) |
| 16 | Rename and alias `iw*` to `hal*` | **covered** | Brief 23 item 5 |
| 17 | Load script functions from a DLL | **won't do** | No run-time plugin loading (ADR 0012) |
| 18 | Unit tests in CI | **fixed** | `.github/workflows/ci.yaml` runs unit and integration tests |
| 23 | Function to get the avatar's seat | **feature** | `llGetObjectDetails(agent, [OBJECT_ROOT])` covers most uses; check comments before adding |
| 35 | Remove standalone mode | **owner** | The integration tests and `grid init`'s first run use standalone; recommend keeping it |
| 36 | World Library implementation | **owner** | Discussion; ties to #128 |
| 37 | Remove multiple regions per simulator | **owner** | Operational choice; the website toolkit runs one region per process |
| 38 | Database migrations | **covered** | Brief 13 item 3 (versioned upgrade scripts), used by 11 |
| 39 | `STATUS_ROTATE_X/Y/Z` ignored | **covered** | Physics: brief 01 (rotation locks in Jolt) |
| 40 | Away status slow to clear | **bug** | Needs reproduction with Firestorm |
| 42 | Lag spike on avatar login | **bug** | Measure after brief 01; probably appearance and inventory work on the heartbeat |
| 43 | Animesh | **covered** | Brief 15 |
| 53 | `halGetTransaction()` | **owner** | Economy data to scripts: privacy decision |
| 56 | Object metadata sent late | **bug** | ObjectProperties timing; check with brief 14's harness |
| 59 | Profiles fail in Alchemy viewers | **covered** | Brief 20 item 2 (`AgentProfile`); Alchemy is not a target (ADR 0022) |
| 60 | Login location ignored in Alchemy viewers | **bug** | Check the `start` login parameter with Firestorm; Alchemy itself is not a target |
| 62 | Worn attachments end up in Lost & Found | **bug** | Teleport and child-agent path |
| 63 | Terraforming CPU | **bug** | Profile after brief 01 |
| 64 | Hex floats `(float)"0x1p20"` | **quick** | SL parses C hex floats in string casts; Phlox's cast does not |
| 67 | `llGetNotecardLine` by UUID | **quick** | SL accepts a notecard key; Halcyon takes the name only |
| 69 | Script running flag not persisted | **bug** | Shift-copy and restart re-enable stopped scripts; related to brief 23 item 1 |
| 70 | Landing-point routing default | **owner** | Behaviour choice for new parcels |
| 71 | Prim contents stop at 26 items in Firestorm | **covered** | Maintainers traced it (2023) to the old LibreMetaverse message definitions; the branch is on LibreMetaverse 3.3 (ADR 0011) and brief 14 adds `RequestTaskInventory`. Verify with Firestorm (validation checklist) |
| 72 | Messaging service stops on Linux/Mono | **covered** | Mono is gone; brief 04 starts the grid servers in tests |
| 74 | Asynchronous OAR saves produce incomplete archives | **bug** | Completion is reported before the archive is written; serious for backups |
| 75 | `llTeleportAgent` missing | **feature** | `iwTeleportAgent` exists; add the SL name with SL's permission rules |
| 77 | Group message attachment database error | **bug** | Same family as #107, #108 |
| 89 | Terrain bumps after loading a raw terrain | **bug** | Heightmap not resent to physics or viewers; re-test after brief 01 |
| 91 | `llCastRay` parameters ignored | **covered** | Ray casts are the physics engine's: brief 01 |
| 92 | OAR from OpenSim loads wrong | **bug** | OpenSim OAR compatibility |
| 93 | Vehicles lose collisions after crossing | **covered** | Brief 01 |
| 97 | Stable URL for object HTTP | **won't do** | SL has none either; workaround exists (label: has workaround) |
| 98 | Chat across region borders | **won't do** | Not SL behaviour; scripts can relay |
| 100 | Online status wrong | **bug** | Presence; brief 04 exercises grid mode |
| 101 | Animation state lost on teleport | **bug** | Same family as #10 |
| 103 | Random textures missing | **owner** | A maintainer diagnosed (2023-10-01) a race between the asset server, the region and aperture, fixed by not running aperture and letting the region serve textures. Brief 14 adds `ViewerAsset` from the simulator. Decide whether to recommend against aperture in the docs (brief 05 item 6 writes `docs/aperture.md`); the website toolkit grids run it |
| 105 | Insecure AES in `iwStringCodec` | **bug** | `LSLSystemAPI.AesEncrypt`/`AesDecrypt` (around line 16422): CBC with a caller-supplied vector string; replace with authenticated encryption while still decrypting old data, or deprecate. Security: do it with tests and review |
| 107 | IM attachments fail (`offlines.binaryBitbucket` too small) | **bug** | Widen the column through the upgrade mechanism of brief 13, then fix the encoding |
| 108 | Group notice attachments fail | **bug** | Same as #107 for `osgroupnotice.BinaryBitbucket` |
| 110 | Embedded notecard "missing from the database" | **bug** | See #163: a candidate fix exists |
| 111 | Mesh corrupted after OAR load and restart | **bug** | Re-test against the serialization tests |
| 113 | `llList2ListStrided` with one element | **quick** | Differs from SL for lists of length 0 or 1 (issue has SL's results) |
| 117 | Physics shape type corrupted in mixed objects | **covered** | Brief 01 |
| 120 | Centralized configuration | **covered** | ADR 0016 (TOML layering, master file, environment) and ADR 0020 (`grid init`); 27 comments not read |
| 123 | Camera jitter: send linkset positions in one packet | **feature** | Object update batching |
| 126 | Phlox scheduler exception | **bug** | Needs its stack trace (7 comments not read) |
| 128 | Library's "OpenSim Specific Scripts" folder | **quick** | `bin/inventory/ScriptsLibrary/ScriptsLibraryFolders.xml` and `...Items.xml`: remove the three scripts |
| 129 | UserServer `InvalidCastException` (DBNull) | **quick** | `MySQLUserData.readUserRow` casts nullable columns (`userInventoryURI`, `userAssetURI`, line 218 on) to `string` without a null check |
| 130 | Prim number of another prim by name | **won't do** | Ambiguous with duplicate names; a loop over `llGetLinkName` does it |
| 131 | Vivox 5, Mumble | **covered** | ADR 0023: own WebRTC voice later |
| 137 | Jump when an object becomes physical | **covered** | Brief 01 |
| 138 | Physics shape ignores slice | **covered** | Brief 01 (mesher) |
| 139 | Old InWorldz URL in decline messages | **quick** | No `inworldz.com` left in C#; find it in configuration or assets (`places.inworldz.com`) |
| 141 | Linkset data | **feature** | SL's `llLinksetData*` (2022): additive storage per object; a brief of its own |
| 143 | Group notices show no message | **bug** | Same family as #108 |
| 152 | Cannot connect with Firestorm 6.6 | **covered** | Brief 14's harness and checklist; ask the reporter to retry on the new release |
| 153 | Saving an outfit loses other outfits (Firestorm) | **covered** | Current-outfit and link handling: brief 18 (AISv3) |
| 154 | Fails on Windows Server 2008 R2 after cipher changes | **obsolete** | .NET 11 uses the operating system's current TLS; Windows Server 2008 R2 is not supported by current .NET, so such hosts must be upgraded. Note it in the upgrade guide (brief 09 part 2) |
| 155 | Land impact wrong when editing worn objects | **bug** | Cost calculation for attachments |
| 156 | `llSetPhysicsMaterial` values revert | **covered** | Brief 01 |
| 157 | Child-prim collisions reach root script after 7 minutes | **covered** | Brief 01 (collision events) |
| 158 | `llPassTouches`, `llPassCollisions` inconsistent | **bug** | Event routing between child and root |
| 159 | `llDetectedDescription` | **won't do** | Not an SL function; `llGetObjectDetails(llDetectedKey(n), [OBJECT_DESC])` |
| 160 | Linkset data reserved characters | **won't do** | Part of #141's design, not a separate change |
| 161 | Year-2038 Unix time | **owner** | LSL integers are 32-bit in SL too; no change without SL doing the same |
| 163 | Two inventory and notecard bugs, candidate fixes | **bug** | A fork (branch `verge-base-fixes`, commit 30b01b1a and one more) separates task-notecard uploads, and fixes inventory loss with newer Firestorm. Evaluate against briefs 14 and 18, which add those capabilities |
| 164 | Restore IAR (inventory archives) | **owner** | Removed for intellectual-property reasons; the proposal argues console-only access makes it safe. Decide |
| 165 | Physics toggle glitch | **covered** | Brief 01 |

## Counts

85 in all: fixed 6 (3 of them pull requests), obsolete 3, covered by a brief 22, quick 6, bug 28, feature 6, won't do 6, owner 8.
