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
- **Limits the viewer holds itself to.** The about texts are limited to 65000 bytes, notes to 65530 (`max_length` in the XUI files: `panel_profile_secondlife.xml`, `panel_profile_firstlife.xml`, `panel_profile_notes.xml`). **Halcyon's note limit is lower (4096 by default, below):** that is Halcyon's choice, not the viewer's.
- **The picture's size and format.** The picker cuts the picture to at most 256 by 256 (`LLProfileImagePicker::notify`, `constexpr S32 MAX_DIM = 256`). The viewer's JPEG 2000 decoder reads a **bare codestream** and not a JP2 file: its wrapper opens the decoder with `opj_create_decompress(OPJ_CODEC_J2K)`
  (`llimagej2coj.cpp`, the decoder class's `readHeader` and `decode`), which is why Halcyon stores the bare codestream (below).

## What Halcyon does

`AgentProfileModule` (`src/Halcyon.Region/CoreModules/Avatar/Profiles/`), one per region, offered when `[AgentProfile] Enabled` (default `true`) and `[Startup] core_connection_string` is set. Off, a viewer uses the
UDP messages, as every viewer did.

| | |
| --- | --- |
| **Read** | The profile of **any** avatar (a profile is public, as it is by UDP), from the same user service the UDP reply reads. The fields above: `id`, both pictures, `partner_id`, both texts, `member_since` (UTC), the account type (**the same rule as the UDP reply: the custom type as `caption`, else the charter member number from the flags**), `groups` (the groups the member chose to list in their profile, and all of an agent's own: the rule of the UDP `AvatarGroupsReply`), `picks` (from `userpicks`), `notes` (the **asking** agent's note about that avatar, from `usernotes`, never anyone else's), `allow_publish` (always `true`: Halcyon's people search lists every account). **Not given**, so the viewer's own default stands: `online`, `hide_age` (no hide-age checkbox: not stored), `identified`, `transacted`, `customer_type`. Nothing that is not on a profile is in the answer: no email, flags, login time or home. `404` for an unknown avatar, `400` for no id, `429` over `ReadsPerMinute` (120). |
| **Write** | Every field is checked before any is applied. **Your own profile**: the two texts, the two pictures, and `notes` about yourself. **Another avatar's URL**: only `notes`, which is your own private note; **any other field there is `403` for the whole request and nothing changes** (a profile cannot be written through another agent's URL, and the agent in the capability is the capability's, never the request's). A text must be a string; it is **cleaned** (the C0 and C1 controls but the newline and tab, the carriage return, the bidirectional embedding, override and isolate characters, unpaired surrogates and the two non-characters go; emoji and a language's direction marks stay) and **bounded** at 65000 bytes of UTF-8 (notes `NotesMaxBytes`, 4096), and **refused with `400`, never cut**, when over. **A note** (`notes`, put to the other avatar's URL) is also checked against the grid before anything is written: the target must be **an account** (`404`, nothing written, otherwise) and a note that would be a **new row** past `MaxNotesPerAgent` (1000) is `409`; changing an existing note, or an empty note that deletes one, is never refused. The note is written **after** the profile fields of the same request, so a `404` for the profile leaves no note behind. The UDP `AvatarNotesUpdate` follows the same rules (it has no reply, so it drops what it refuses). An image is a UUID, or a string that is one (a string that is not an id is `400`, not the null id). A request with no field the region knows is `400`; a field it does not know is ignored. `allow_publish` and `hide_age` are **accepted and not stored**. `429` over `WritesPerMinute` (30); `413` over 1 MiB. |
| **Same as UDP** | The UDP `AvatarPropertiesUpdate` now cleans and bounds its texts with the same function (`AvatarProfileRules`), the UDP reply's account type is the same function, and the notes and picks of the generic messages (`OpenProfileModule`) and of the capability are one class (`ProfileStore`): a note, a text or a picture written by one is the one the other reads (`AgentProfileTests`). |
| **Picture upload** | `UploadAgentProfileImage` answers `{ uploader, state: "upload" }` with a **one-shot uploader** (`Caps.RegisterUploader`: 128 random bits, **no part of the capability's own path**, one post, ten minutes, 32 at once, all removed with the agent's capabilities, never logged). Only `sl_image_id` and `fl_image_id` are asked for (`400` otherwise); `ImageUploadsPerHour` (20) tickets, then `429`: every upload is an asset kept for ever. The bytes are checked (`ProfileImageRules`): at most `MaxImageBytes` (512 KiB; the uploader's body is bounded before it is read to the end), **a JPEG 2000 codestream, bare or in a JP2 file** (the start and size markers), each side at most `MaxImageDimension` (512 pixels; the viewer sends at most 256), one to four components, a **tile size of at least 64 on each side unless the picture is smaller than 64 that way, and at most 256 tiles** (offsets 24 to 39 of the size marker: a forged tile side of 5 on a 1024 pixel picture is 41,616 tiles, which a review of this code measured at 1 to 2.3 GB of allocation and about 1.5 s of decoding from a 263-byte upload; the figure is the review's, not one taken for this page), **all read from the header before anything is decoded**; then the markers are walked: the main header must end in a tile-part, **every tile the header declares must have a tile-part that is all there, and the end-of-codestream marker must follow the last** (a body that ends early is refused and never decoded). Only then does it decode, in a **decode slot**: the process runs at most `MaxConcurrentImageDecodes` (2) decodes at once, a decode that gets no slot within a second is answered **`503` with `state: error` and the ticket spent** (the viewer asks for a new one), CoreJ2K's own limits (pixels, working memory and tile-components of this upload's size, `DecoderLimits.Strict`) refuse before it allocates, it uses one thread, and **a decode that runs over three seconds is cancelled** (CoreJ2K observes a `CancellationToken` while it decodes: Documented in the package's README for 2.4.1.108) and refused as "took too long". The decoded picture must be the size the header said. |
| **Stored** | As a **new** texture asset: an id the region makes (`UUID.Random()`; the viewer names none), not local, not temporary, with **the bare codestream only**: whether the upload was a bare codestream or a JP2 file, what is stored runs from the codestream's start to its end marker, so a JP2 wrapper's other boxes and any bytes after the end marker are dropped and the stored asset decodes to the same size (the viewer's decoder reads a bare codestream, above), and a description that says which agent uploaded it (an asset has no creator field; one line at Info names the agent and the asset); **it cannot replace an asset**, and another agent's cannot be reached by any id in the request. The agent's own profile is then made to name it (the same user service call as the UDP update), and the answer is `{ state: "complete", new_asset }`. Any other outcome is `{ state: "error", message }` with nothing stored or changed past the point of failure, and the viewer's retry asks for a new ticket. The earlier picture's asset is kept (assets are never deleted; removing a picture does not remove its asset). |

### Settings

`[AgentProfile]`, all optional ([configuration.md](configuration.md#agentprofile)): `Enabled`, `MaxImageBytes`, `MaxImageDimension` (512), `MaxConcurrentImageDecodes` (2), `NotesMaxBytes` (4096), `MaxNotesPerAgent` (1000), `ReadsPerMinute`, `WritesPerMinute`, `ImageUploadsPerHour`.

### Storage

**None added.** The texts and pictures are the columns of `users` that the UDP path already writes (`profileAboutText`, `profileFirstText`, `profileImage`, `profileFirstImage`, already `utf8mb4` with the collation written out),
notes are `usernotes`, picks `userpicks`. `allow_publish` and `hide_age` are not stored: a profile **does not hide from search** (the owner's decision, below).

## Security

- **Who reads what.** A profile is public (names, pictures, about texts, groups the member lists, picks), as it is by UDP. The only private field is `notes`, which comes from `usernotes` by the **asking agent's** id and
  the avatar in the URL: another agent's note is unreachable. Enumeration by id walks public data at `ReadsPerMinute`.
- **Who writes what.** A profile only by its owner; a note only as its owner's. The capability is bound to the agent; the URL names a target, never an agent to act as.
- **Rate.** Reads, writes and picture tickets are counted per agent (`429`). The picture limit is the one that guards storage. The count is a **fixed window that starts at the agent's first request** (`AgentRateLimiter`), so an agent can make
  **twice the limit within a few seconds**, the last requests of one window and the first of the next: a sliding window would stop that at the cost of a list of times for each agent, and these limits guard the database and the asset
  store against floods, not against a burst of two. The table of counts is swept of old entries at most every ten seconds, not on every request.
- **Size.** `PUT` to 1 MiB, the ticket request to 4 KiB, the picture to `MaxImageBytes` (`RestStreamHandler.MaxRequestBytes`, the uploader's `maxRequestBytes`), and every text to its bound after cleaning.
- **Text.** The about texts and notes are what a resident writes and other residents read: no control or direction-override character is stored, by either path.
- **Pictures.** Checked on the header and the markers before decoding (tile size and count, a body that reaches its end); decodes are limited in number (`MaxConcurrentImageDecodes`), in memory and in time (a cancelled decode is an error); a decode failure or a mismatch is an error, never a stored asset.
- **Notes.** Bounded in size (`NotesMaxBytes`, 4096) and in rows per owner (`MaxNotesPerAgent`, 1000), only about an existing account: at the write rate a note of 65,530 bytes would be about 2.8 GB a day per account, and a note for any id would be a row nothing ever reads.
- **Logging.** The agent id and the exception's type; never a text, a note, a URL or the bytes.

## What is not done, and decisions that are the owner's

- **`allow_publish` and `hide_age`.** The viewer shows "Show in search" and "Hide age" checkboxes. The region returns `allow_publish: true`, **stores neither** and omits `hide_age`, so the second checkbox is hidden and the
  first does nothing: Halcyon's people search lists every account. Honouring them needs a column (or two) and a change to the people search; the owner decides whether profiles should be hideable.
- **Interests** (the "I can do / I want to" masks and texts) are not part of the capability's profile (the current viewer does not show them); the UDP messages still carry them (`OpenProfileModule`). There is **one
  thing that looks like a bug and is not**: `AvatarInterestsUpdate` in `OpenProfile.cs` writes `skillsMask=?wantToMask` (and the texts the same way round), but `LLClientView` passes the packet's WantTo values in the delegate positions
  named `skills*` and the packet's Skills values in the ones named `wantTo*`, so **the two swaps cancel and the stored data is right** (the column `skillsMask` holds the packet's `SkillsMask`). It is not a live bug and nobody should
  fix one side: a comment at both places says so, and `AgentProfileTests.InterestsRoundTripThroughTheUdpMessagesWithWantsStayingWantsAndSkillsStayingSkills` sends interests by UDP, reads them back by UDP and reads the columns.
- **`online`** is not reported (Halcyon has no cheap grid-wide presence for a stranger); the viewer shows friends' status from the friend list as before.
- **Picks and classifieds** are still written by the generic and UDP messages (`PickInfoUpdate`, `ClassifiedInfoUpdate`); the capability lists picks and does not write them. The viewer's pick panel does that over UDP when
  `AgentProfile` is offered (`llpanelprofilepicks.cpp`).

## Known limits

- **The limiters are per region instance.** The read, write and picture-ticket counts (and the display-name ones) live in the region process that served the request, so each region an agent visits gives it a fresh budget; the
  limit that guards storage for good is the number of notes an agent may keep (`MaxNotesPerAgent`) and, for pictures, the hourly ticket count per region, which a resident moving between regions can multiply. The decode slots are
  per process, shared by every region in it.
- **The notes limit can be passed by a race.** The count and the insert are one statement, but regions writing at the same instant can each pass it: the limit can be exceeded by the number of simultaneous writers.
- **The assets of a failed profile update are orphaned.** A picture is stored before the profile is made to name it; when the profile update fails (the account vanished, the database failed) the asset stays and nothing names it.
  Assets are never deleted, so it is kept; the hourly ticket limit bounds how many a resident can make.
- **Noise inside well-formed tiles.** The check requires every tile the header declares to have a tile-part and the markers to be in order; a picture whose tile data is nonsense still reaches the decoder, which accepts a
  good deal of noise: that is bounded by the decode limits, the slots and the time budget, and it is stored if it decodes to the size it says (a resident may upload a picture of static).
- **Case and accents in the display-name check.** The store compares `display_name = ?expected` under `utf8mb4_unicode_520_ci`, which ignores case, accents and more, so a request whose "old name" differs from the stored one only
  that way is taken as current. It can only be a request for the same account (the old name is the account's own), so it is harmless.

## Tests

`ProfileImageRulesTests` (`tests/Halcyon.Region.Tests/CoreModules/`: the tile size and count, truncated bodies, the decode slots and the time budget, the bare codestream that is stored), `ProfileNotesRulesTests`, `ProfileNotesStoreTests` (`tests/Halcyon.IntegrationTests/`, MySQL: the rows-per-owner limit), `AgentProfileCapsRemovalTests`, `AgentRateLimiterTests` (an injected clock), `AgentProfileRulesTests` (`tests/Halcyon.Region.Tests/CoreModules/`: the cleaning and the bound including multi-byte text, the account type, the picture check with a real JPEG 2000 and forged headers, the profile map,
the settings); `AgentProfileTests` (`tests/Halcyon.ViewerTests/`: a headless viewer on a real region with MySQL: the read, both ways agreeing, the cleaning and the bound, another avatar's profile refused and a note about
them kept privately, picks, the picture upload through the one-shot uploader with the stored asset checked in the grid's asset store, refused pictures, request floods, and a region with the setting off answering the UDP
messages).
