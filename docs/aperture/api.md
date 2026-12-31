# Aperture's HTTP interface

Aperture serves assets to viewers and is controlled by the simulator, over HTTP on one port (8000 by default). This
page is the contract. The simulator side is `src/Halcyon.Region/CoreModules/Capabilities/AssetCapsModule.cs`; the server is
`src/Halcyon.Aperture/ApertureEndpoints.cs`; the tests that pin every line below are in
`tests/Halcyon.Aperture.Tests/Api/`. The C++ server is the behaviour reference (ADR 0027).

All routes are GET. Every reply carries `Accept-Ranges: bytes`. Replies are never chunked: `Content-Length` is always set.
A *capability ID* (cap) is a UUID in either form (`01234567-89ab-cdef-0123-456789abcdef` or the 32 digits alone). The
simulator makes one per avatar and hands the viewer its URL, `http://{region host}:{port}/CAPS/HTT/{cap}`, for both
`GetTexture` and `GetMesh`: one capability, so one pause and one share of the send limit cover both.

## Paths

A path split at `/` has, counting the empty piece before the first `/` as piece 0:

| Piece | Control routes | Asset route |
| --- | --- | --- |
| 0 | empty | empty |
| 1 | `CAPS` | `CAPS` |
| 2 | `HTT` | `HTT` |
| 3 | the verb: `ADDCAP`, `REMCAP`, `PAUSE`, `RESUME`, `LIMIT` | the capability ID |
| 4 | the token | (the query string follows) |
| 5 | the capability ID | |
| 6 | a bandwidth in bytes per second, checked and ignored (`ADDCAP`: optional, `LIMIT`: required) | |

| Route | Used by |
| --- | --- |
| `/CAPS/HTT/TEST` | An operator checking that Aperture is up. Answers `200 OK` with the text `OK`. |
| `/CAPS/HTT/ADDCAP/{token}/{cap}/{bandwidth?}` | The simulator, when an avatar's capabilities are registered (with no bandwidth; a region of the previous minor may send one) |
| `/CAPS/HTT/REMCAP/{token}/{cap}` | The simulator, when they are deregistered (twice: for `GetTexture` and `GetMesh`) |
| `/CAPS/HTT/PAUSE/{token}/{cap}`, `/CAPS/HTT/RESUME/{token}/{cap}` | The simulator, around a region crossing |
| `/CAPS/HTT/LIMIT/{token}/{cap}/{bandwidth}` | A region of the previous minor, when the viewer's bandwidth setting changes; answered and ignored, removed in 11.0 |
| `/CAPS/HTT/{cap}/?texture_id={uuid}`, `?mesh_id={uuid}`, or `?{asset type name}_id={uuid}` (ViewerAsset, below) | The viewer |

## Control routes

The token is `AdminToken` in `aperture.toml` (`aperture_server_caps_token` in the simulator's `Halcyon.toml`), compared exactly,
case and all. A wrong token is `400` and changes nothing. A reply that succeeds is `200` with an empty body and
`Content-Length: 0`; every failure is `400` with a small HTML page.

| Route | What it does | Answers |
| --- | --- | --- |
| `ADDCAP` | Registers the capability. A bandwidth is checked and ignored (below). | `200`. Registering one that is registered is `200` too. `400`: a bandwidth that is not a whole number of 0 or more. |
| `REMCAP` | Removes the capability. Requests held for it (paused) are read and answered from the store as it goes; `REMCAP` answers without waiting for those reads. | `200`, also if it is not registered. |
| `PAUSE` | Holds every request for the capability from now on, up to 50; the 51st takes the oldest out with `503`. No thread is held: a held request waits on a task. | `200`, also twice, and also if the capability is not registered (nothing is remembered then). |
| `RESUME` | Lets every held request through, their reads starting in the order they came in, and new ones too. It answers at once, as the C++ server did; each held request is answered when its own read completes. | `200`, also if not paused or not registered. |
| `LIMIT` | Nothing: it is checked and ignored (below). | `200` for a registered capability. `400`: no bandwidth, one that is not a whole number of 0 or more, or a capability that is not registered. |

### Bandwidth: checked and ignored

Aperture limits no single capability ([ADR aperture/0001](adr/0001-downloads-share-one-limit-per-process-not-the-viewers-setting.md)). The viewer's bandwidth setting is for its UDP circuit, and the simulator sends Aperture nothing from it. `LIMIT`, and `ADDCAP`'s bandwidth, are checked (the token, the number, and for `LIMIT` that the capability is registered) and answered with the same `200` or `400`, and change nothing: a region of the previous minor sends them during a rolling upgrade ([ADR 0047](../adr/0047-rolling-upgrades-within-a-major.md)). **Both are removed in 11.0.**

### The send limit

What Aperture sends is limited only by `[Server] MaxSendBytesPerSecond` ([README.md](README.md#limiting-what-it-sends)), one limit for the whole process, off by default. With no limit a reply is written straight out. With one, the capabilities sending at that moment take turns round-robin, and a capability's turn goes to its oldest waiting reply (the one that began first), so a reply waits only for the bytes of its capability's replies that began before it; a capability that cannot use its share leaves it to the others. A reply is written in pieces of at most 16 KiB, each when its capability's turn comes and it is the capability's oldest waiting reply: a turn is one piece's worth of bytes, taken from a queue that a timer wakes when the limit allows the next piece. The allowance holds one piece and 50 ms of the limit, so a quiet server answers the first piece at once. A reply waiting for its turn holds no thread; a viewer that stops reading holds up only its own reply, and one that disconnects gives its turn back at once. Several instances each have their own limit.

## Asset route

`GET /CAPS/HTT/{cap}/?{parameter}={uuid}`, where the parameter is `texture_id`, `mesh_id`, or one of the ViewerAsset names
below. The query names are not case sensitive; the UUID is in either form. Exactly one parameter is expected; the slash before
the `?` is optional (Cool VL Viewer sends none).

| Request | Answer |
| --- | --- |
| No asset parameter; more than one; one that is not a UUID; or one that Aperture does not know (`mystery_id`) | `400` |
| A parameter for a type that is never served (`notecard_id`, `script_id`, ...; below), whatever the ID | `404`, the same page as for an unknown asset |
| A capability that is not registered | `404` |
| An asset the asset server does not have, including the zero UUID | `404` |
| An asset whose type is not served (a script, a notecard; anything not in `AllowedAssetTypes`), or that is not of the type the parameter names (a mesh asked for as `texture_id`, a sound as `clothing_id`) | `404` |
| An asset server that cannot be reached | `500` |
| A capability that is paused | Held until `RESUME`, then answered as below. `503` if the queue of 50 overflows. |
| Otherwise | `200`, or `206` for a range, below |

Types served by default (`AllowedAssetTypes`): `0` texture (`Content-Type: image/x-j2c`) for `texture_id`; `49` mesh
(`application/vnd.ll.mesh`) for `mesh_id`; and the ViewerAsset types below (`application/octet-stream`). Others can be listed
for `texture_id`: `12` and `18` (TGA images, `image/x-tga`) and `19` (JPEG, `image/jpeg`). The body is the asset's data
alone, none of the asset's header. Every `200` and `206` carries `ETag: "{asset id, 32 digits}"` and
`Cache-Control: public, max-age=86400` (an asset ID is one set of bytes for ever); a request whose `If-None-Match` has that
ETag gets `304` with no body.

A type that turns out not to be served is remembered for `NegativeCacheItemLifetimeSeconds` (default 120), so a viewer that
asks again does not make Aperture read it again.

### Range

A `Range` header is used if it starts with `bytes=`; any other unit is ignored (RFC 7233). Forms: `a-b`, `a-`, and `-n`
for the last `n` bytes. The end is clamped to the size of the asset; ranges that overlap are coalesced; a range that covers
everything is a plain `200`.

- One range: `206`, with `Content-Range: bytes a-b/size`, `Content-Length` of the bytes sent, and the asset's `Content-Type`.
- Several (at most 5), asked for in any order: `206 multipart/byteranges`, the parts in ascending order, each with its own `Content-Type` and `Content-Range`.
- A range that cannot be satisfied (it starts past the end, or ends before it starts, `bytes=10-5`), that is malformed, or that has more than 5 parts: `416`, with `Content-Range: bytes 0-{size-1}/{size}` (that header is the C++ server's form, not RFC 7233's `bytes */size`; the C++ server sent `200` for the first two cases, below). An unknown asset is still `404`: the asset is looked up before the range is judged.

### The JPEG 2000 layout a viewer reads

Aperture sends the stored bytes of a texture as they are (above): it decodes, re-encodes, converts and cuts by discard level nothing, so **a texture decodes in a viewer only if the file stored under its id is in the layout the viewer's decoder reads**. The facts, from the Firestorm 7.2.5 source (the tag `Firestorm_Release_7.2.5.81788`; the 7.3.0 base used as a reference has the same code in these places; lines are of the 7.2.5 tag, and a viewer log from a slightly different build of 7.2.5 can number the log lines a few lines off):

- **A bare codestream, not a JP2 file.** The decoder is OpenJPEG created as `opj_create_decompress(OPJ_CODEC_J2K)` for the header read (`llimagej2coj.cpp:311`) and for the decode (`:385`), and the encoder uses `OPJ_CODEC_J2K` as well (`:472`, `:535`). The J2K codec expects the file to start with the codestream marker `FF4F`; a JP2 file starts with box lengths and `jP`, so `opj_read_header` fails (`:349`, `:426`), `decode` returns false (`:426-429`), `decodeImpl` calls `decodeFailed` (`:864-876`) and the fetcher logs `DECODE FAILED: <id> Discard: -1` (`lltexturefetch.cpp:2628`), then `Fetch failure, setting as missing` (`llviewertexture.cpp:2108`), and the texture is never retried this session. The viewer shows its grey placeholder (the 1 by 1 image cleared to `0x77` grey, `llviewertexture.cpp:382`). The same holds for the metadata read of the first bytes (`getMetadata`, `llimagej2coj.cpp:958-980`, called by `LLImageJ2C::updateData`, `llimagej2c.cpp:119`).
- **No colour-space or box handling.** The wrapper reads no `colr` or `cdef` box (there are none to read): it takes the number of components from the codestream (`codestream_info->nbcomps`, `:368`; `image->numcomps`, `:434`), copies up to 4 and treats the fourth as alpha (`LLImageJ2C::decode` passes a maximum of 4 channels, `llimagej2c.cpp:151`; the encoder writes RGBA as four components and applies the colour transform to the first three only, `llimagej2coj.cpp:542`). So 4 components is the layout for a texture with alpha.
- **Truncated data is decoded.** `opj_decoder_set_strict_mode(decoder, OPJ_FALSE)` (`:346`, `:424`): a viewer decodes the first bytes of a file (a texture drawn small is requested as a prefix, `lltexturefetch.cpp:2832-2849`, `calcDataSizeJ2C`, `llimagej2c.cpp:269-381`, which assumes 64 by 64 blocks, `MAX_BLOCK_SIZE`, 5 discard levels, `MAX_DISCARD_LEVEL`, and a first packet of 600 bytes, `FIRST_PACKET_SIZE`: `llimage.h:43,52,77`). The decoder reads the progression order, the layers and the levels from the codestream, so none of them is a condition of decoding; **LRCP with about 5 layers, 5 levels and 64 by 64 blocks is the layout whose prefixes the size estimate was written for** and the one every texture that has always worked here has. The discard level is the reduce factor (`parameters.cp_reduce`, `:271`; `opj_set_decoded_resolution_factor`, `:421`), so a file with 5 decomposition levels can be decoded at every discard level 0 to 5.
- **The viewer's own encoder** (uploads) writes a bare codestream too, RLCP, reversible with one layer or irreversible with 2 to 6 (`:473-488`, `:231-261`); an upload is stored as sent, so those are decodable as well.

What Halcyon writes: `Halcyon.Framework.J2K.Encode` (and `EncodeLossy`), a bare codestream, LRCP, 5 decomposition levels (fewer for an image under 32 pixels), 64 by 64 code blocks, 5 layers, one tile, the alpha as the fourth component, reversible 5/3 for lossless and irreversible 9/7 otherwise, the same bytes for the same picture. `J2KLayout` reads those facts back from a file's header; `J2KViewerLayoutTests`, `SkyTexturesTests`, the starter outfit's `TextureTests` and `TextureLayoutGuardTests` pin them, and decode every shipped generated texture at every discard level 0 to 5. An asset that is a JP2 file (imported ones, or a script's texture stored before this layout) is served as stored and does not decode in a viewer.

## ViewerAsset

`ViewerAsset` is the one capability modern viewers fetch every asset by ID through (ADR 0022, ADR 0027 point 8). Aperture
serves it on the route above, under the same capability registration, pause queue and share of the send limit as `GetTexture` and
`GetMesh`: the simulator registers the same URL, `http://{host}:{port}/CAPS/HTT/{cap}`, as the viewer's `ViewerAsset`
capability; the simulator does nothing else for it.

**What the viewers send.** Read from Firestorm's OpenSim-capable source (`FirestormViewer/phoenix-firestorm`
`master` at `b1cff0c52b60`), Cool VL Viewer 1.32.5 (source archive `CoolVLViewer-src-132525`), and Linden Lab's viewer
(`secondlife/viewer` `develop` at `32bb23f34cc4`) as the protocol reference; file names are under `indra/`. The Cool VL Viewer column was checked again against the **stable 1.32.4.57**
source (`CoolVLViewer-src-132457`): the slash-less query is unchanged there (`newview/lltexturefetch.cpp:1108` `?texture_id=`, `newview/llmeshrepository.cpp:1577` `?mesh_id=`,
`newview/llviewerassetstorage.cpp:416` `?{type}_id=`); the line numbers in the table are the 1.32.5 archive's. Kokua (`Kokua-NORLV` at `876392bb98`) names no `GetTexture` or `GetMesh`: it fetches textures, meshes and every asset through `ViewerAsset`, with the slash (`newview/lltexturefetch.cpp:1290` `/?texture_id=`, `llmeshrepository.cpp:1448` `/?mesh_id=`, `llviewerassetstorage.cpp:643` `/?{type}_id=`).

| What | Firestorm | Cool VL Viewer | Linden Lab |
| --- | --- | --- | --- |
| Capability name | `newview/llviewerregion.cpp:3617` asks for `ViewerAsset`; `:3696-3709` keeps its URL (`getViewerAssetUrl`) | `newview/llviewerassetstorage.cpp:316-318` uses it for assets other than textures and meshes when the region has `ViewerAsset` (and the setting `UseViewerAssetCap` is on); else UDP. Textures use the `GetTexture` capability (`newview/llviewerregion.cpp:3383`), meshes `GetMesh`/`GetMesh2` | `newview/llviewerregion.cpp:3361` |
| Any asset by ID | `newview/llviewerassetstorage.cpp:691-696` `getAssetURL`: cap + `"/?"` + `LLAssetType::lookup(type)` + `"_id="` + UUID; requested at `:600` | `newview/llviewerassetstorage.cpp:408-410` builds `"?"` + type name + `"_id=" + UUID`; requested at `:523` as cap + query, **with no `/`** | `newview/llviewerassetstorage.cpp:640-645`, the same as Firestorm |
| Textures | `newview/lltexturefetch.cpp:1401-1414`: cap + `"/?texture_id="` + UUID, with `Range` requests (`:1676`) and `Accept: image/x-j2c` (`:2748`) | `newview/lltexturefetch.cpp:1102`: cap + `"?texture_id="` | `newview/lltexturefetch.cpp:1283-1290` |
| Meshes | `newview/llmeshrepository.cpp:1495-1496`: cap + `"/?mesh_id="`, `Accept: application/vnd.ll.mesh` (`:977`) | `newview/llmeshrepository.cpp:1560-1571`: its mesh capability + `"?mesh_id="` + UUID, no `/` | `newview/llmeshrepository.cpp:1443` |
| Reply | `getRawAndSuspend`: the body as raw bytes; the status decides success; `Content-Type` is not looked at | the same (`HTTP_RESULTS_RAW`) | the same |
| One capability for every type? | Yes: one URL, the parameter names the type | Not for the common ones: the capability URL differs by name, but nothing in the query depends on which. The simulator registers the one Aperture URL under `GetTexture`, `GetMesh` and `ViewerAsset`, so every viewer reaches the same route | Yes |

The parameter name is the viewer's asset type name (`newview`'s `LLAssetType::lookup`, `llcommon/llassettype.cpp:74-104`, the
type name column) plus `_id`. The viewers ask for an asset type through `ViewerAsset` only if its "can fetch by ID" flag is set
there: that is the list Aperture serves.

| Parameter | Asset type | Number | Served |
| --- | --- | --- | --- |
| `texture_id` | texture (JPEG 2000) | 0 | yes |
| `mesh_id` | mesh | 49 | yes |
| `sound_id` | sound | 1 | yes |
| `landmark_id` | landmark | 3 | yes |
| `clothing_id` | clothing | 5 | yes |
| `bodypart_id` | body part | 13 | yes |
| `animatn_id` | animation | 20 | yes |
| `gesture_id` | gesture | 21 | yes |
| `settings_id` | environment settings | 56 | yes |
| `material_id` | render material | 57 | yes |
| `gltf_id`, `glbin_id` | glTF document, glTF binary | 58, 59 | yes, but **no Halcyon path stores such an asset** (the asset store refuses types 58 and 59, [pbr-materials.md](../pbr-materials.md#every-path-that-stores-a-material)), so a request finds nothing |
| `callcard_id`, `script_id`, `object_id`, `notecard_id`, `category_id`, `lsltext_id`, `lslbyte_id`, `simstate_id`, `link_id`, `link_f_id`, `widget_id`, `person_id` | calling card, legacy script, object, notecard, folder, LSL source, LSL bytecode, simstate, links, widget, person | 2, 4, 6, 7, 8, 10, 11, 22, 24, 25, 40, 45 | **never**: `404`, the same as an unknown ID |

The never-served list is fixed in the code: listing one of those types in `AllowedAssetTypes` does nothing but log a warning.
Reading a script or a notecard needs an inventory permission check that Aperture, which only knows asset IDs, cannot make;
the simulator keeps serving them through its own transfer paths. Textures served as TGA or JPEG (types 12, 18, 19) are not
asked for through `ViewerAsset` by any viewer and stay off unless listed. `AllowedAssetTypes` narrows the served set: listing only
`0, 49` gives a texture-and-mesh-only Aperture.

Content type: viewers do not look at it for anything but textures and meshes, so every other type is
`application/octet-stream`.

# Differences from the C++ Aperture

Aperture follows the C++ server (`HalcyonGrid/aperture` at `fa9c7b1`, `request_handler.cpp`) wherever a viewer or the
simulator could notice (ADR 0027 point 3). Every difference that remains is here, with its reason.

| Difference | C++ Aperture | Here | Reason |
| --- | --- | --- | --- |
| Both `texture_id` and `mesh_id` (or any two asset parameters) in one request | Uses the texture | 400 | f-stop's choice, kept. Viewers never send both. |
| The `ViewerAsset` parameters (`sound_id`, `animatn_id`, ...) | Not known: 400 | Served (below); never-served types are 404 | ADR 0027 point 8. |
| Suffix range, `bytes=-N` | The first N+1 bytes | The last N bytes | RFC 7233. The C++ reading is a defect. |
| A range that starts past the end, or ends before it starts (`bytes=10-5`) | 200, with the whole asset | 416 | RFC 7233. Firestorm takes a 416 to a texture request as "I have all the data" (`indra/newview/lltexturefetch.cpp:1710-1714` at `f0d7598991`), which is what such a request means: it asked for bytes past the ones it holds. |
| Several ranges, `bytes=0-1,5-8` | 416 | `206 multipart/byteranges`, at most 5 ranges, more is 416 | RFC 7233, kept from f-stop. Viewers send one range. |
| A mesh asset asked for as `texture_id`, or a texture as `mesh_id` | Served, whichever the parameter | 404 | The parameter names the kind. Keeps the typed `ViewerAsset` parameters honest. |
| Image types other than 0 (12, 18, 19) | 404 | Served as `image/x-tga` (12, 18) or `image/jpeg` (19) when listed in `AllowedAssetTypes`; not listed by default | f-stop's option, kept off by default. |
| Unknown path, or a method other than GET | 400 for a path, any method served | 404 with no body, and 405 | ASP.NET Core routing. Nothing sends them. |
| `Accept-Ranges: bytes`, and `/CAPS/HTT/TEST` | Not sent, no such route | Sent on every reply; `TEST` answers `OK` | f-stop's additions, kept. They help operators check a server. |
| A capability ID that is not a UUID | Accepted as any string | The path does not match: 404 | The simulator always sends a UUID (either form). |
| `PAUSE` of a capability that is not registered | Remembers the pause, so a later `ADDCAP` of that ID starts paused | 200, and nothing is remembered | A defect nobody can rely on. |
| `REMCAP` while requests are held for the capability | They are never answered | They are answered from the store as the capability goes | A held connection that never completes is a defect. |
| `ADDCAP` with a bandwidth that is not a whole number | An uncaught exception for text; a negative number is accepted | 400 | A defect. |
| `LIMIT`, and `ADDCAP`'s bandwidth | A token bucket per capability; `LIMIT` of 319,000 or more raised to at least 625,000 | Checked and answered the same way, and ignored; one optional limit for the process: round-robin between capabilities, oldest reply first within one | The viewer's setting is for UDP, and a fixed limit per viewer starved large replies ([ADR aperture/0001](adr/0001-downloads-share-one-limit-per-process-not-the-viewers-setting.md)). |
| Unserved assets and the negative cache | None | An asset of a type that is not served is remembered for `NegativeCacheItemLifetimeSeconds` | f-stop's cache, kept. |
| `UseSSL` | None | None: Aperture terminates no TLS (Kestrel would need a certificate). A proxy in front does, and the simulator hands viewers `[Startup] aperture_server_url`, which is then `https://...` (ADR 0030) | |
| An asset server that is down when Aperture starts | Starts, answers 500 until connected | Waits, retrying every 5 seconds, and logs each failure | Chattel's WHIP client connects when it is created. |
| Asset cache | An in-memory LRU of `cache_size` bytes | Chattel's disk cache in `CachePath` | Chattel is how Halcyon caches assets (ADR 0026). |
| Cloud Files | Supported | Not supported | Chattel 3 dropped it; no known grid used it through Aperture. |

What is the same, and tested: the five control routes and the token (`400` for a wrong one, compared exactly), the
`200` for registering a capability twice and for removing, pausing or resuming one that is not registered, the `400` for
a `LIMIT` of an unregistered capability or without a limit, `404` for an unknown capability, asset or asset type,
`503` for the request dropped from a full pause queue of 50, `416` carrying `Content-Range: bytes 0-{size-1}/{size}`
when a range cannot be satisfied, `Content-Length` always set with no chunking, and the content types `image/x-j2c`
and `application/vnd.ll.mesh`.
