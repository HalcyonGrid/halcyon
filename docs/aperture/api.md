# Aperture's HTTP interface

Aperture serves assets to viewers and is controlled by the simulator, over HTTP on one port (8000 by default). This
page is the contract. The simulator side is `OpenSim/Region/CoreModules/Capabilities/AssetCapsModule.cs`; the server is
`InWorldz/Halcyon.Aperture/ApertureEndpoints.cs`; the tests that pin every line below are in
`tests/Halcyon.Aperture.Tests/Api/`. It began as `apertureAPI.md` of f-stop, which described the C++ Aperture it
re-implemented; the C++ server is the behaviour reference (ADR 0027).

All routes are GET. Every reply carries `Accept-Ranges: bytes`. Replies are never chunked: `Content-Length` is always set.
A *capability ID* (cap) is a UUID in either form (`01234567-89ab-cdef-0123-456789abcdef` or the 32 digits alone). The
simulator makes one per avatar and hands the viewer its URL, `http://{region host}:{port}/CAPS/HTT/{cap}`, for both
`GetTexture` and `GetMesh`: one capability, so one bandwidth limit and one pause cover both.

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
| 6 | the bandwidth in bytes per second (`ADDCAP`: optional, `LIMIT`: required) | |

| Route | Used by |
| --- | --- |
| `/CAPS/HTT/TEST` | An operator checking that Aperture is up. Answers `200 OK` with the text `OK`. |
| `/CAPS/HTT/ADDCAP/{token}/{cap}/{bandwidth?}` | The simulator, when an avatar's capabilities are registered |
| `/CAPS/HTT/REMCAP/{token}/{cap}` | The simulator, when they are deregistered (twice: for `GetTexture` and `GetMesh`) |
| `/CAPS/HTT/PAUSE/{token}/{cap}`, `/CAPS/HTT/RESUME/{token}/{cap}` | The simulator, around a region crossing |
| `/CAPS/HTT/LIMIT/{token}/{cap}/{bandwidth}` | The simulator, when the viewer's bandwidth slider changes |
| `/CAPS/HTT/{cap}/?texture_id={uuid}` or `?mesh_id={uuid}` | The viewer |

## Control routes

The token is `AdminToken` in `aperture.ini` (`aperture_server_caps_token` in the simulator's `Halcyon.ini`), compared exactly,
case and all. A wrong token is `400` and changes nothing. A reply that succeeds is `200` with an empty body and
`Content-Length: 0`; every failure is `400` with a small HTML page.

| Route | What it does | Answers |
| --- | --- | --- |
| `ADDCAP` | Registers the capability. With a bandwidth, limits it to that many bytes per second; without, or with 0, it is not limited. | `200`. Registering one that is registered is `200` too, and a bandwidth replaces its limit. `400`: a bandwidth that is not a whole number of 0 or more. |
| `REMCAP` | Removes the capability. Requests held for it (paused) are answered from the store as it goes. | `200`, also if it is not registered. |
| `PAUSE` | Holds every request for the capability from now on, up to 50; the 51st takes the oldest out with `503`. No thread is held: a held request waits on a task. | `200`, also twice, and also if the capability is not registered (nothing is remembered then). |
| `RESUME` | Answers every held request, in the order they came in, and lets new ones through. | `200`, also if not paused or not registered. |
| `LIMIT` | Sets the capability's limit, in bytes per second, replacing the old one; 0 lifts it. A limit of 319,000 or more (the viewer slider's maximum) is raised to at least 625,000, so a viewer asking for the most gets about 5 Mbit. | `200`. `400`: no bandwidth, one that is not a whole number of 0 or more, or a capability that is not registered. |

### Bandwidth limits

A capability's limit is a token bucket, ported from the C++ server. The bucket holds one second's worth of bytes, starts
full and refills with time. A reply is written in pieces of at most that size, each when the bucket has the tokens for it;
otherwise the reply waits 15 ms and asks again. All the capability's requests share the bucket. A new limit starts a new
bucket, and it applies to a transfer already under way, from its next piece. `ADDCAP`'s limit is used as given; only `LIMIT`
raises 319,000 and more (the simulator sends no limit with `ADDCAP`).

## Asset route

`GET /CAPS/HTT/{cap}/?texture_id={uuid}` or `?mesh_id={uuid}`. The query names are not case sensitive; the UUID is in either
form. Exactly one of the two is expected.

| Request | Answer |
| --- | --- |
| Neither `texture_id` nor `mesh_id`; both; or one that is not a UUID | `400` |
| A capability that is not registered | `404` |
| An asset the asset server does not have, including the zero UUID | `404` |
| An asset of a type that is not served (a script, a notecard; anything not in `AllowedAssetTypes`), or a mesh asked for as a texture or a texture as a mesh | `404` |
| An asset server that cannot be reached | `500` |
| A capability that is paused | Held until `RESUME`, then answered as below. `503` if the queue of 50 overflows. |
| Otherwise | `200`, or `206` for a range, below |

Types served by default: `0` (texture, `Content-Type: image/x-j2c`) for `texture_id` and `49` (mesh,
`application/vnd.ll.mesh`) for `mesh_id`. Others can be listed in `AllowedAssetTypes` for `texture_id`: `12` and `18` (TGA
images, `image/x-tga`) and `19` (JPEG, `image/jpeg`). The body is the asset's data alone, none of the asset's header.

A type that turns out not to be served is remembered for `NegativeCacheItemLifetimeSeconds` (default 120), so a viewer that
asks again does not make Aperture read it again.

### Range

A `Range` header is used if it starts with `bytes=`; any other unit is ignored (RFC 7233). Forms: `a-b`, `a-`, and `-n`
for the last `n` bytes. The end is clamped to the size of the asset; ranges that overlap are coalesced; a range that covers
everything is a plain `200`.

- One range: `206`, with `Content-Range: bytes a-b/size`, `Content-Length` of the bytes sent, and the asset's `Content-Type`.
- Several (at most 5), asked for in any order: `206 multipart/byteranges`, the parts in ascending order, each with its own `Content-Type` and `Content-Range`.
- A range that cannot be satisfied, that is malformed, or that has more than 5 parts: `416`, with `Content-Range: bytes 0-{size-1}/{size}` (the C++ server's answer, not RFC 7233's `bytes */size`). An unknown asset is still `404`: the asset is looked up before the range is judged.

# Differences from the C++ Aperture

Aperture follows the C++ server (`HalcyonGrid/aperture` at `fa9c7b1`, `request_handler.cpp`) wherever a viewer or the
simulator could notice (ADR 0027 point 3). Every difference that remains is here, with its reason.

| Difference | C++ Aperture | Here | Reason |
| --- | --- | --- | --- |
| Both `texture_id` and `mesh_id` in one request | Uses the texture | 400 | f-stop's choice, kept. Viewers never send both. |
| Suffix range, `bytes=-N` | The first N+1 bytes | The last N bytes | RFC 7233. The C++ reading is a defect. |
| Several ranges, `bytes=0-1,5-8` | 416 | `206 multipart/byteranges`, at most 5 ranges, more is 416 | RFC 7233, kept from f-stop. Viewers send one range. |
| A mesh asset asked for as `texture_id`, or a texture as `mesh_id` | Served, whichever the parameter | 404 | The parameter names the kind. Keeps the typed `ViewerAsset` parameters of stage 3 honest. |
| Image types other than 0 (12, 18, 19) | 404 | Served as `image/x-tga` (12, 18) or `image/jpeg` (19) when listed in `AllowedAssetTypes`; not listed by default | f-stop's option, kept off by default. |
| Unknown path, or a method other than GET | 400 for a path, any method served | 404 with no body, and 405 | ASP.NET Core routing. Nothing sends them. |
| `Accept-Ranges: bytes`, and `/CAPS/HTT/TEST` | Not sent, no such route | Sent on every reply; `TEST` answers `OK` | f-stop's additions, kept. They help operators check a server. |
| A capability ID that is not a UUID | Accepted as any string | The path does not match: 404 | The simulator always sends a UUID (either form). |
| `PAUSE` of a capability that is not registered | Remembers the pause, so a later `ADDCAP` of that ID starts paused | 200, and nothing is remembered | A defect nobody can rely on. |
| `REMCAP` while requests are held for the capability | They are never answered | They are answered from the store as the capability goes | A held connection that never completes is a defect. |
| `ADDCAP` with a bandwidth that is not a whole number | An uncaught exception for text; a negative number is accepted | 400 | A defect. |
| Unserved assets and the negative cache | None | An asset of a type that is not served is remembered for `NegativeCacheItemLifetimeSeconds` | f-stop's cache, kept. |
| `UseSSL` | None | None: Kestrel would need a certificate, and the simulator hands viewers `http://` URLs | |
| An asset server that is down when Aperture starts | Starts, answers 500 until connected | Waits, retrying every 5 seconds, and logs each failure | Chattel's WHIP client connects when it is created. |
| Asset cache | An in-memory LRU of `cache_size` bytes | Chattel's disk cache in `CachePath` | Chattel is how Halcyon caches assets (ADR 0026). |
| Cloud Files | Supported | Not supported | Chattel 3 dropped it; no known grid used it through Aperture. |

What is the same, and tested: the five control routes and the token (`400` for a wrong one, compared exactly), the
`200` for registering a capability twice and for removing, pausing or resuming one that is not registered, the `400` for
a `LIMIT` of an unregistered capability or without a limit, `404` for an unknown capability, asset or asset type,
`503` for the request dropped from a full pause queue of 50, `416` carrying `Content-Range: bytes 0-{size-1}/{size}`
when a range cannot be satisfied, `Content-Length` always set with no chunking, and the content types `image/x-j2c`
and `application/vnd.ll.mesh`.
