# Map change notices

A region can tell a map tile service what changed in it, so that the service redraws only what is out of date. It is **off unless an address and a key are set**; a grid that sets neither is as it was. The region does not draw a map and does not wait for the service: it sends short notices from a background task, and a service that is away, slow or refuses a notice never touches the region.

This page is the contract between a region and such a service, as Halcyon states it: what is sent, when, what the service may ask of the region, and what the region does with each answer.

## Switching it on

The settings are in [`[MapNotices]`](configuration.md#mapnotices). Both `base_url` and a key are needed; with one of them the region logs one line that names the missing setting and sends nothing.

```toml
[MapNotices]
base_url = "https://maps.example.net"
key_file = "map-notices.key"
```

The key is a secret. Set it with `HALCYON__MAPNOTICES__KEY` in the environment, or put it alone in a file and name the file in `key_file` (relative to the configuration directory), as a mounted secret does. The command line sets no such key, and the key is never written to a log, a metric or an error message, not even when the service refuses it.

## What is sent

One request kind:

```
POST {base_url}/updateregion/{region uuid}
Authorization: {key}
Content-Type: application/json

{"changes":["Prim","TerrainElevation"]}
```

`Authorization` carries the key as it is, with no scheme in front of it (not `Bearer`). The region uuid is the region's id, in the form with hyphens. `changes` has 1 to 64 names, each at most once, from this list:

| Name | What happened |
| --- | --- |
| `RegionStart` | The region came online. |
| `RegionStop` | The region is going offline. |
| `TerrainElevation` | The heights were changed and are saved. |
| `TerrainTexture` | The terrain's textures or materials, or the heights at which they blend, were changed and are saved. |
| `Prim` | A prim the map draws was added, changed or removed and the change is stored. |
| `Environment` | The region's or a parcel's environment (sky, water, day cycle) was set or removed and is stored. |

A 2xx answer means the service took it. The region does not read the body.

The notice is sent **after** the change is stored, because the service reads what the region stored: a prim is told after the store has written it, terrain after it is saved, an environment after its row is written or removed. A notice sent before would send the service to read the old data.

## What the service may ask of the region

```
GET {base_url}/maprules/{region uuid}
```

The rules for this region. (A service also answers `GET {base_url}/maprules`, the list of every region's; the region does not ask for it.) It needs no key: the rules are public and the region sends none. It reads the rules when the region comes online and again every `rules_refresh_seconds`. Of the document it reads only `info`:

| Field | Meaning |
| --- | --- |
| `info.pushNotifyEvents` | The changes the service wants to be told of: `ValidatedPrimDBUpdate` (prims), `TerrainUpdate` (both terrain names), `EnvironmentUpdate` (the environment), `AnyDBUpdate` (prims and terrain). |
| `info.pCodesToIgnore` | The prim codes (the numbers of a primitive's `pcode`) that the service does not draw: a change to a prim with one of them is not sent. |

The rules decide:

- **`RegionStart` and `RegionStop` are always sent**, whatever the rules say.
- **`Prim`, `TerrainElevation` and `TerrainTexture` are sent when the rules name them.** A change that the rules do not name is not sent at all and does not wait for them to change.
- **`Environment` is sent only when `EnvironmentUpdate` is named**, and never before the region has read rules that name it. A service that does not know the name answers 400, and so this is the way to tell it apart. A region that has read no rules (the service did not answer, or the answer was not a rules document) sends the other changes, and no `Environment`.
- A prim whose code is in `pCodesToIgnore` is not noted.

A rules document that does not parse, is larger than 64 KiB, or is not answered in 15 seconds is not used: the rules known stay in force.

## When it is sent

Nothing is sent on the thread that made the change, and nothing is ever sent from the heartbeat. Each region has **one pending set** of the six names, a name once however many times it happened. The first change after a quiet time opens a window of `debounce_seconds` (30 by default), and when the window ends the pending set is sent in one request, so a flurry of edits is one notice. A change made while a request is out joins the next window. A region that changes nothing sends nothing, apart from its start and stop. Several regions in one process each keep a pending set of their own and send their own notices, over one shared connection pool.

Where each change comes from:

| Change | Noted when |
| --- | --- |
| `RegionStart` | The region is online: the one place a region is created, at start-up and when the admin API brings it online. What was loaded before that is covered by the start. |
| `RegionStop` | The region is removed: at shutdown and when the admin API takes it offline. |
| `Prim` | A prim the map draws (a prim over a metre in a direction, not physical, not temporary, not an attachment) changes in the scene; it is held until the region's next store has written it, then it joins the pending set. A store that fails sends nothing and holds the prim for the next store. A change made while a store runs waits for the following store. |
| `TerrainElevation` | The terrain has been saved after an edit (the terrain tick, which saves and then notes). |
| `TerrainTexture` | The region's terrain textures, materials or blend heights are saved, and after an archive load. |
| `Environment` | The environment state has stored (or removed) a region or a parcel row. |

A prim is stored on the region's own schedule (a region stores its changed objects at most once every five minutes, and leaves out an object changed in the last `MinimumTimeBeforePersistenceConsidered`, 60 seconds by default, unless it has waited longer than `MaximumTimeBeforePersistenceConsidered`, 600), so the map service is told of a prim change up to about six minutes after it was made, and later for an object that keeps changing. The wait of `debounce_seconds` comes after that. This is the price of telling the service only what it can read.

## The stop

When a region goes offline it sends what is pending together with `RegionStop` in one request and waits for the answer for at most `stop_timeout_seconds` (5 by default). It is the one wait of a shutdown, it never fails the shutdown, and it is cut short when a stop in the same process has already run out of time (a quarter of the time, so that a service that does not answer does not make every region's close wait). The service finishes the work of an update before it answers, and a region that hangs up cancels that work; a stop that runs out of time can therefore be one the service did not finish. It is logged at debug.

## When the service does not answer well

No answer ever reaches the region's code: it is all in the background task, and the changes that were not delivered are kept pending for the next send.

| Answer | What the region does |
| --- | --- |
| 2xx | Done. A cause logged before is news again if it comes back. |
| 429 | Waits the time of `Retry-After` (at least a second, at most a minute; 1 second when it names none), then sends the same notice again; each further 429 doubles the wait, at most a minute. |
| 500, 502, 503 (any 5xx) | Waits 2 seconds and sends again, doubling each time, at most 5 minutes. |
| Unreachable (refused, reset, no answer in `timeout_seconds`, a certificate the system does not trust) | The same back-off as a 5xx. A line at debug names the cause (a certificate that was refused is a warning, once). |
| 403 | The key was refused: the notice is dropped and one line at error says so, once for the process, without the key. The region goes on and tries again at its next change. |
| 400 | The service did not understand the notice: dropped, one warning, once. |
| 413 | A notice of several names is sent again one name at a time; a single name that is too large is dropped with one warning. |
| Another status | Dropped, one warning for each status. |

A notice is tried again at most 8 times in a row. After that the changes stay pending and the next change opens a window and sends them again with the new change (a debug line, or a warning for a service that answers, says so once). A cause is logged once for the process, not once for each region, until the service next answers well.

## The connection

A map service is a server outside the grid that the operator chose. The region calls it with one `HttpClient` of the module's own, built as the pooled client for calls between Halcyon processes is (a `SocketsHttpHandler` with connections reused and re-resolved every two minutes), with **no redirect followed** (the request carries the key, and an address the service redirects to is never sent it) and **the runtime's own certificate check with no callback of ours**: a certificate must chain to an authority the system trusts, name the host and be in date, and a self-signed certificate is refused, with no setting to allow one (the rule for every outside server, [security.md](security.md#outside-servers-a-fetch-that-verifies-accepts-only-what-the-system-trusts)). A service on a private network is called by `http`, as the grid's own services are. The system proxy is used when the environment names one, as for the other outside fetches.

The module adds no metric: a failure is a log line, and nothing in an operator's day needs a number from it.

## What a 10.0.x region does

Nothing: a region of 10.0.x sends no notice, whatever the settings say, so in a grid that is being upgraded the service hears of the regions that have been upgraded only. See [the 10.1.0 release notes](release-notes/10.1.0.md).
