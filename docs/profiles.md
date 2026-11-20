# Profiles: the `AgentProfile` and `UploadAgentProfileImage` capabilities

Halcyon serves the profile capabilities the current viewers use ([ADR 0022](adr/0022-viewer-support-target.md), handoff brief 20 item 2): the profile floater reads an avatar's profile with one `GET`, saves
each field with a `PUT`, and sets a picture with a two-step upload. The UDP messages (`AvatarPropertiesRequest` and `Update`, the generic messages for picks, notes, interests and classifieds) **stay**, for the viewers
that still send them and for a viewer in a region where the capability is off; the two ways stand on the same code and tables and agree.

Levels: **Documented** (read in the viewer's source, with the file and function), **Recalled**, **Measured**. **None is Measured**; nothing here rests on a Recalled claim for a behaviour except where it says so.
The viewer read is Firestorm's `master` (the OpenSim build), 2026-11-20.

## What a viewer does

**Documented** (Firestorm: `llavatarpropertiesprocessor.cpp`, `sendRequest`, `requestAvatarPropertiesCoro`; `llpanelavatar.cpp`, `put_avatar_properties_coro`, `LLPanelProfileTab::saveAgentUserInfoCoro`;
`llpanelprofile.cpp`, `post_profile_image`, `post_profile_image_coro`, `LLPanelProfileSecondLife::updateData`, `onCommitProfileImage`, `onSaveDescriptionChanges`, `LLPanelProfileNotes`,
`LLProfileImagePicker` and its 256-pixel limit; `llviewerregion.cpp`, the capability names; `skins/default/xui/en/panel_profile_*.xml`, the `max_length` of the text editors):

- **Read.** `GET {AgentProfile}/{avatar id}`. The answer must carry `id` equal to the avatar asked for. It reads `sl_image_id`, `fl_image_id`, `partner_id`, `sl_about_text`, `fl_about_text`, `member_since` (a date),
  `hide_age` (**only if the field is present** does the viewer show the checkbox), `customer_type`, `notes`, `allow_publish`, `online` (**undefined** is shown as "unknown", Firestorm), `identified`, `transacted`, the
  account type (`charter_member`, a number, or `caption`, a text, which replaces it), `groups` (`id`, `name`, `image_id`) and `picks` (`id`, `name`). The viewer sends no UDP profile request for a region that offers
  the capability (`sendRequest`), and **in the OpenSim build ignores a UDP profile reply while the capability is offered**, to avoid the old length limits.
- **Write.** `PUT {AgentProfile}/{avatar id}` with a map of **one field at a time**: `sl_about_text`, `fl_about_text`, `sl_image_id`, `fl_image_id` (the null id removes a picture), `allow_publish`, `hide_age`, and
  `notes`. **`notes` is put to the other avatar's URL**: the note is the viewer's own private note about that avatar. Only the status is read.
- **Pictures.** The picture is cut to 256 by 256 at most and converted to JPEG 2000. The viewer `POST`s `{ "profile-image-asset": "sl_image_id" | "fl_image_id" }` to `UploadAgentProfileImage`, reads
  `{ uploader: URL }`, `POST`s the bytes to it with `Content-Type: application/jp2` and reads `{ state: "complete", new_asset: id }`; on any other state it asks for a new uploader, up to three times. **The viewer does not
  then `PUT` the id: the server is expected to have set the profile's picture** (`setProfileImageUploaded` only shows it). A picture picked from the inventory is a `PUT` of the id (`onCommitProfileImage`).
- **Limits the viewer holds itself to.** The about texts are limited to 65000 bytes, notes to 65530 (`max_length` in the XUI files).

## What Halcyon does

`AgentProfileModule` (`src/Halcyon.Region/CoreModules/Avatar/Profiles/`), one per region, offered when `[AgentProfile] Enabled` (default `true`) and `[Startup] core_connection_string` is set. Off, a viewer uses the
UDP messages, as every viewer did.

| | |
| --- | --- |
| **Read** | The profile of **any** avatar (a profile is public, as it is by UDP), from the same user service the UDP reply reads. The fields above: `id`, both pictures, `partner_id`, both texts, `member_since` (UTC), the account type (**the same rule as the UDP reply: the custom type as `caption`, else the charter member number from the flags**), `groups` (the groups the member chose to list in their profile, and all of an agent's own: the rule of the UDP `AvatarGroupsReply`), `picks` (from `userpicks`), `notes` (the **asking** agent's note about that avatar, from `usernotes`, never anyone else's), `allow_publish` (always `true`: Halcyon's people search lists every account). **Not given**, so the viewer's own default stands: `online`, `hide_age` (no hide-age checkbox: not stored), `identified`, `transacted`, `customer_type`. Nothing that is not on a profile is in the answer: no email, flags, login time or home. `404` for an unknown avatar, `400` for no id, `429` over `ReadsPerMinute` (120). |
| **Write** | Every field is checked before any is applied. **Your own profile**: the two texts, the two pictures, and `notes` about yourself. **Another avatar's URL**: only `notes`, which is your own private note; **any other field there is `403` for the whole request and nothing changes** (a profile cannot be written through another agent's URL, and the agent in the capability is the capability's, never the request's). A text must be a string; it is **cleaned** (the C0 and C1 controls but the newline and tab, the carriage return, the bidirectional embedding, override and isolate characters, unpaired surrogates and the two non-characters go; emoji and a language's direction marks stay) and **bounded** at 65000 bytes of UTF-8 (notes 65530), and **refused with `400`, never cut**, when over. An image is a UUID, or a string that is one (a string that is not an id is `400`, not the null id). A request with no field the region knows is `400`; a field it does not know is ignored. `allow_publish` and `hide_age` are **accepted and not stored**. `429` over `WritesPerMinute` (30); `413` over 1 MiB. |
| **Same as UDP** | The UDP `AvatarPropertiesUpdate` now cleans and bounds its texts with the same function (`AvatarProfileRules`), the UDP reply's account type is the same function, and the notes and picks of the generic messages (`OpenProfileModule`) and of the capability are one class (`ProfileStore`): a note, a text or a picture written by one is the one the other reads (`AgentProfileTests`). |
| **Picture upload** | `UploadAgentProfileImage` answers `{ uploader, state: "upload" }` with a **one-shot uploader** (`Caps.RegisterUploader`: 128 random bits, **no part of the capability's own path**, one post, ten minutes, 32 at once, all removed with the agent's capabilities, never logged). Only `sl_image_id` and `fl_image_id` are asked for (`400` otherwise); `ImageUploadsPerHour` (20) tickets, then `429`: every upload is an asset kept for ever. The bytes are checked (`ProfileImageRules`): at most `MaxImageBytes` (512 KiB; the uploader's body is bounded before it is read to the end), **a bare JPEG 2000 codestream** (the start and size markers), each side at most `MaxImageDimension` (1024 pixels; the viewer sends 256) and one to four components **read from the header before anything is decoded**, so a small file that claims a huge picture costs nothing; then it must decode and be the size it says. |
| **Stored** | As a **new** texture asset: an id the region makes (`UUID.Random()`; the viewer names none), not local, not temporary, with the bytes as sent and a description that says which agent uploaded it (an asset has no creator field; one line at Info names the agent and the asset); **it cannot replace an asset**, and another agent's cannot be reached by any id in the request. The agent's own profile is then made to name it (the same user service call as the UDP update), and the answer is `{ state: "complete", new_asset }`. Any other outcome is `{ state: "error", message }` with nothing stored or changed past the point of failure, and the viewer's retry asks for a new ticket. The earlier picture's asset is kept (assets are never deleted; removing a picture does not remove its asset). |

### Settings

`[AgentProfile]`, all optional ([configuration.md](configuration.md#agentprofile)): `Enabled`, `MaxImageBytes`, `MaxImageDimension`, `ReadsPerMinute`, `WritesPerMinute`, `ImageUploadsPerHour`.

### Storage

**None added.** The texts and pictures are the columns of `users` that the UDP path already writes (`profileAboutText`, `profileFirstText`, `profileImage`, `profileFirstImage`, already `utf8mb4` with the collation written out),
notes are `usernotes`, picks `userpicks`. `allow_publish` and `hide_age` are not stored: a profile **does not hide from search** (the owner's decision, below).

## Security

- **Who reads what.** A profile is public (names, pictures, about texts, groups the member lists, picks), as it is by UDP. The only private field is `notes`, which comes from `usernotes` by the **asking agent's** id and
  the avatar in the URL: another agent's note is unreachable. Enumeration by id walks public data at `ReadsPerMinute`.
- **Who writes what.** A profile only by its owner; a note only as its owner's. The capability is bound to the agent; the URL names a target, never an agent to act as.
- **Rate.** Reads, writes and picture tickets are counted per agent (`429`). The picture limit is the one that guards storage.
- **Size.** `PUT` to 1 MiB, the ticket request to 4 KiB, the picture to `MaxImageBytes` (`RestStreamHandler.MaxRequestBytes`, the uploader's `maxRequestBytes`), and every text to its bound after cleaning.
- **Text.** The about texts and notes are what a resident writes and other residents read: no control or direction-override character is stored, by either path.
- **Pictures.** Checked on the header before decoding; a decode failure or a mismatch is an error, never a stored asset.
- **Logging.** The agent id and the exception's type; never a text, a note, a URL or the bytes.

## What is not done, and decisions that are the owner's

- **`allow_publish` and `hide_age`.** The viewer shows "Show in search" and "Hide age" checkboxes. The region returns `allow_publish: true`, **stores neither** and omits `hide_age`, so the second checkbox is hidden and the
  first does nothing: Halcyon's people search lists every account. Honouring them needs a column (or two) and a change to the people search; the owner decides whether profiles should be hideable.
- **Interests** (the "I can do / I want to" masks and texts) are not part of the capability's profile (the current viewer does not show them); the UDP messages still carry them (`OpenProfileModule`). One known quirk is
  left as it is: the interests update writes the "wants" fields into the "skills" columns and the other way round (`AvatarInterestsUpdate` in `OpenProfile.cs`), which the viewer and the read both undo.
- **`online`** is not reported (Halcyon has no cheap grid-wide presence for a stranger); the viewer shows friends' status from the friend list as before.
- **Picks and classifieds** are still written by the generic and UDP messages (`PickInfoUpdate`, `ClassifiedInfoUpdate`); the capability lists picks and does not write them. The viewer's pick panel does that over UDP when
  `AgentProfile` is offered (`llpanelprofilepicks.cpp`).

## Tests

`AgentProfileRulesTests` (`tests/Halcyon.Region.Tests/CoreModules/`: the cleaning and the bound including multi-byte text, the account type, the picture check with a real JPEG 2000 and forged headers, the profile map,
the settings); `AgentProfileTests` (`tests/Halcyon.ViewerTests/`: a headless viewer on a real region with MySQL: the read, both ways agreeing, the cleaning and the bound, another avatar's profile refused and a note about
them kept privately, picks, the picture upload through the one-shot uploader with the stored asset checked in the grid's asset store, refused pictures, request floods, and a region with the setting off answering the UDP
messages).
