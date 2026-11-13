# Features

- WHIP
- CF
- Pausable (requests are queued for later processing, else sync call.)
- 500 error if upstreams not available. "[HTTP] Connection to WHIP server is not established. Sending HTTP 500"
- 

# URL

domain/path?query

			// /CAPS/HTT/ADDCAP/{TOKEN}/{CAP_UUID}/{BANDWIDTH}
			// /CAPS/HTT/REMCAP/{TOKEN}/{CAP_UUID}
			// /CAPS/HTT/PAUSE/{TOKEN}/{CAP_UUID}
			// /CAPS/HTT/RESUME/{TOKEN}/{CAP_UUID}
			// /CAPS/HTT/LIMIT/{TOKEN}/{CAP_UUID}/{BANDWIDTH}
			// /CAPS/HTT/{CAP_UUID}/?texture_id={TEXTUREUUID}
			// /CAPS/HTT/{CAP_UUID}/?mesh_id={TEXTUREUUID}



## Asset request

path == 
			// /CAPS/HTT/{CAP_UUID}/?texture_id={TEXTUREUUID}
			// /CAPS/HTT/{CAP_UUID}/?mesh_id={TEXTUREUUID}

query is standard keypairs.

Query keys, one required. If both, texture_id is used:
- texture_id = guid
- mesh_id = guid

### Request Headers

- `Range`
	- value is `bytes=a-b` where `a` and `b` are nullable integers specifying the byte range to return.  IE: `-123` is from start to byte 123 inclusive, whereas `123-` is from byte 123 inclusive to end.

### Responses

If the asset requested is NOT a texture or mesh, reply with 404.

Texture MIME: `image/x-j2c`
Mesh MIME: `application/vnd.ll.mesh`
TODO: add support for the other three image types.

If there's a range error/exception sending the data to the client, send a `RANGE_ERROR` with at Content-Range header of `bytes 0-{max}/{max}`, other errors are `BAD_REQUEST`

If a `Range` header was sent, only send the bytes in that range.  If the range exceeds bounardies of data, clamp to the the data boundaries.  If the range is backwards, just return all the data.

The data sent is just the internal asset data: if a JPEG, just the JPEG, none of the asset headers.

Response headers

- `Content-Length` with integer value of the full asset size in bytes.
- `Content-Type` with string of MIME type.
- `Content-Range`
	- Only if `Range` header was sent.
	- `bytes a-b/c` where `a` is the start of the range being sent, `b` is the end of the range being sent, and `c` is the total number of bytes of the full asset data - the same number of bytes that would have been sent if the range had not been specified.

## Add cap

path == 0/1/2/3/4/5/6
			// /CAPS/HTT/ADDCAP/{TOKEN}/{CAP_UUID}/{BANDWIDTH}

0. ?
1. ?
2. ?
3. ?
4. cap token, should match token set in config.
5. CAP ID
6. bandwidth in bytes/sec to use for the cap. if it is missing there is no limit

## Remove cap

path == 0/1/2/3/4/5
			// /CAPS/HTT/REMCAP/{TOKEN}/{CAP_UUID}

0. ?
1. ?
2. ?
3. ?
4. cap token, should match token set in config.
5. CAP ID

## Pause cap

path == 0/1/2/3/4/5
			// /CAPS/HTT/PAUSE/{TOKEN}/{CAP_UUID}

0. ?
1. ?
2. ?
3. ?
4. cap token, should match token set in config.
5. CAP ID

## Resume cap

path == 0/1/2/3/4/5
			// /CAPS/HTT/RESUME/{TOKEN}/{CAP_UUID}

0. ?
1. ?
2. ?
3. ?
4. cap token, should match token set in config.
5. CAP ID

Immediately and synchronously dequeues all pending requests in this cap.

## Limit cap

path == 0/1/2/3/4/5/6
			// /CAPS/HTT/LIMIT/{TOKEN}/{CAP_UUID}/{BANDWIDTH}

0. ?
1. ?
2. ?
3. ?
4. cap token, should match token set in config.
5. CAP ID
6. bandwidth in bytes/sec to use for the cap. if it is missing there is no limit

            //maximum bandwidth the viewer provides to us with the slider
            const int VIEWER_BW_MAX = 319000;
            if (bwLimit >= VIEWER_BW_MAX)
            {
                const int REPLACEMENT_BW = 625000;

                //if the user is asking for the max bandwidth, set the
                //texture bandwidth to at least 5 mbit instead of 2.5
                bwLimit = std::max(REPLACEMENT_BW, bwLimit);
            }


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
