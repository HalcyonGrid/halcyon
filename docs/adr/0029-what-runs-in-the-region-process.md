# 0029. What runs in the region process, and what may move out

- Status: Accepted; point 8 (a split of the client stack from the simulation is held for later) confirmed by the owner 2026-11-18
- Date: 2026-11-15
- Refines: 0007 (the lesson it recorded becomes a rule), 0012 (no run-time discovery applies to any service this record allows), 0027 (the pattern it generalizes), 0028 (the rules every new process follows)

## Context

The InWorldz developers held an ideal: the region code is too monolithic and should be broken into separate services, each responsible for one job (user connection, simulation, map data and so on). The clearest trace of it in the code is the commit that restored the map modules in 2021: "This really should be split into a microservice" (ADR 0007). That commit also holds the lesson that makes the question hard. The map tiles could be made outside the simulator, but the region still had to answer the viewer's map-metadata requests, and the removal had not checked that first.

A viewer reaches a region in two ways, and the difference decides everything here:

- **Capabilities.** The region hands the viewer an HTTP URL, and that URL can point anywhere: another port, another host. Aperture is the working example. The simulator registers a capability with Aperture over a small control protocol (`ADDCAP`, `REMCAP`, `PAUSE`, `RESUME`, `LIMIT`, each carrying a shared token) and Aperture serves textures and meshes (ADR 0027). The viewer never learns that the simulator is not the one answering.
- **The UDP circuit.** There is one circuit per viewer per region, and the region must answer it. Anything a viewer asks for over UDP arrives at the simulator, so moving that feature to another process only makes the simulator a relay for it.

Second Life went the same way and stopped at the same place. Assets moved to a content delivery network, inventory to the AIS web API, map tiles to static hosting and search to the web, all of them capabilities or plain HTTP. The simulator that runs the scene stayed one process.

Halcyon runs on grid mode only (standalone mode is going, issue #35), and ADR 0028 has made a process cheap to run: an image, three health endpoints and a Compose or Kubernetes definition. So the cost of an extra process is lower than it used to be. That makes the rule more important, not less, because the temptation to split grows as the cost of splitting falls.

## Decision

1. **The rule.** A job moves out of the region process only when both of these hold:
   - the viewer reaches it through a **capability URL** and not the UDP circuit (or the UDP part can stay in the region as a thin relay that holds no logic of its own), and
   - its data is **grid or asset data**, not the region's **scene** (objects, avatars, physics, scripts).

   A job that fails either test stays. A proposal for a new process names the capability it would serve and the data it would own, and says why each test passes.

2. **Where a moved job is hosted follows where its data lives.** Grid data (inventory, map metadata, and the later candidates below) goes in a grid-side process. Asset data goes in Aperture, which stays one process per region host (ADR 0027 point 7).

3. **What stays in the region, and why.**

   | Job | Why it stays |
   | --- | --- |
   | Scene graph, physics, scripts | They share object state inside one tick loop. A script's `llSetPos` is a function call, and a network hop in that loop changes timing that scripts depend on (AGENTS.md rule 6). |
   | The viewer's UDP circuit (`LLClientView`) and interest management (`SceneViewModule`) | The client interface has 216 events and 132 `Send*` methods. Interest management reads the scene every frame to choose what each viewer is sent. Moving it out needs either a stream of every scene change or a copy of the scene, and a small grid gets little back. |
   | Land, parcels, estate, object permissions | They are checked against the scene on every edit, rez and entry. |

4. **A grid-side service is a new stateless process of its own**, for example an inventory server, and not a set of new endpoints in the existing user or grid server. The owner chose this on 2026-11-15, accepting the recommendation. A separate process can be replicated and fails on its own; endpoints in an existing server would give a small grid one fewer process but would deepen the single point of failure those servers already are, since their state is in memory. ADR 0028 is what makes a process cheap enough to make this the default. The inventory service is the first: it is built as that separate process from the start, with the region only handing out its capability URLs, and not built inside the region and moved later.

5. **Rules for any new service.** These are terms of this decision; a service that breaks one needs a new record.
   - **Its wire format is a contract from its first release** (AGENTS.md rule 5). It is versioned, covered by a contract test, and documented the way `docs/aperture/api.md` documents Aperture's protocol.
   - **Health endpoints and image follow ADR 0028 and AGENTS.md rule 10**, and the service is added to the Compose grid and the Kubernetes chart in the same change that creates it.
   - **Configuration goes through `Halcyon.Configuration` in TOML** (ADR 0016). Service URLs and tokens are configuration and nothing is discovered at run time (AGENTS.md rule 1, ADR 0012).
   - **Capability registration follows Aperture's pattern.** The region tells the service "capability X belongs to agent Y", with a shared token, and removes it when the agent leaves. A second scheme is not designed.
   - **No lock is held across a network call, every call has a timeout, and a call to a peer that recently failed fails fast.** The boundaries Halcyon already has between processes are where this has been got wrong, and a new service must not add another.
   - **Stateless where it can be**, so a grid can run two copies behind a proxy. Where a service holds state, its record says how that state is rebuilt after a restart.
   - **One copy must be enough for a small grid**, which is most grids. No broker, service mesh or discovery service is part of the minimum setup. If push notification between services is ever needed, a message broker such as NATS is the proportionate step, and it is optional.
   - **No in-process path.** A new service is reached only the way a grid reaches it, because standalone mode is going.

6. **Candidates, in order.** These are the jobs that pass the rule, not a schedule:
   1. **Assets out of the simulator** (issue #103, ADR 0027 point 9): the simulator's own `GetTexture` and `GetMesh` handlers go, and Aperture serves `ViewerAsset`.
   2. **Inventory as a grid service**, serving the AISv3 capabilities. Today every simulator opens the inventory database itself, as does the user server (`[Inventory] inventory_connection_string`, falling back to `legacy_inventory_source`, then to `core_connection_string`; `ConfigurationLoader.cs`, `UserServer/Main.cs`). Inventory is user data, not scene data, and a viewer reaches AIS through capabilities, so it passes both tests most cleanly.
   3. **Map metadata.** Map blocks already come from the grid server and tiles are made outside the simulator (ADR 0007). What remains in the region is the avatar positions behind the green dots (`/MAP/MapItems/`, `WorldMapModule`), which are scene state the region would have to publish. It is a candidate only if a service can be fed that state cheaply; the design comes first.
   4. **Later, each judged against the rule when proposed:** search (`AvatarSearchModule` opens the core database and every region database through `rdb_connection_template`), groups, profiles and offline messages. A survey of what the region serves, capability by capability, is the input to that judgment.

7. **The cheaper goal is code, not processes.** If "monolithic" means the code, that is fixed without a network or a new contract: `LLClientView.cs` and `Scene.cs` are the two files that stand out. Splitting them in process is allowed and is not governed by this record.

8. **The client stack and the simulation are not split now; a split is held for later.** Confirmed by the owner on 2026-11-18. Splitting them stays a possible later step, not a rejected one, but nothing is planned or built for it, and no design is made for or against it in the meantime. What would reopen the question is a goal that a single region cannot meet. Two examples are thousands of avatars in one region and keeping viewer connections alive across a simulator restart. Neither is a goal today. Until one is, no change is made in anticipation of it, and a record that reopens it says which goal it serves and measures what one region cannot do.

## Consequences

- A proposal to add a process has a test to pass, and a reviewer has a record to cite. The question "why is this not a service?" is answered by the two tests, and "why is this a service?" by the same two.
- Three jobs are candidates now (assets, inventory, map metadata), and the later ones wait for a survey. None of them is built by this record.
- Operators get one more process per service. For a small grid that is one process for inventory, plus Aperture, which is already there. ADR 0028 keeps the cost low (an image, health endpoints, a Compose entry), but it is not zero, and the rule that one copy must be enough exists so that a small grid never has to run two of anything.
- Each new wire format is a contract from its first release. A mistake in the first version of a capability or control protocol is therefore expensive, and the contract test and the document are part of the first release, not follow-ups.
- Capability URLs make the region a registrar and no longer a server for those jobs. A region that crashes leaves registrations behind in the services it told; each service's record says how it recovers (a timeout on a registration, or the region registering again after a restart).
- The simulator's tick loop, the UDP circuit and the scene stay in one process, so nothing about script timing, interest management or permissions changes.
- ADR 0007's lesson becomes a rule here: before moving a job out, check what the protocol requires the region to answer, not only what the job generates.

## Evidence

Measured on branch `modernize/dotnet11` at da5aa517 on 2026-11-15.

- `OpenSim/Region/ClientStack/LindenUDP/LLClientView.cs`: 13,281 lines. `OpenSim/Region/Framework/Scenes/Scene.cs`: 6,008 lines, plus its three partial files (`Scene.Inventory.cs` 4,653, `Scene.Permissions.cs` 972, `Scene.PacketHandlers.cs` 811).
- `OpenSim/Framework/IClientAPI.cs`: 216 `event` declarations and 132 `Send*` methods.
- `OpenSim/Region/CoreModules/Agent/SceneView/SceneView.cs`: `SceneViewModule`, 1,173 lines, listed in `InWorldz/Halcyon/Startup/RegionModuleCatalog.cs`.
- `OpenSim/Region/CoreModules/Capabilities/AssetCapsModule.cs` (627 lines): the five Aperture control URLs (`/CAPS/HTT/ADDCAP/`, `REMCAP`, `PAUSE`, `RESUME`, `LIMIT`) and the `use_aperture_server` option; `InWorldz/Halcyon.Aperture/ApertureEndpoints.cs`: the routes that answer them; `docs/aperture/api.md`: the protocol (175 lines).
- `OpenSim/Region/CoreModules/World/WorldMap/WorldMapModule.cs` (773 lines) registers `/MAP/MapItems/<region handle>`; `MapSearchModule.cs` is 154 lines.
- `InWorldz/Halcyon/ConfigurationLoader.cs` (lines 318 and 319) and `OpenSim/Grid/UserServer/Main.cs` (lines 211 and 212): the inventory connection string, defaulting to `core_connection_string`; `OpenSim/Framework/Data/MySQL/Inventory/MySqlInventoryPlugin.cs` opens it. `docs/configuration.md` lists the keys.
- `OpenSim/Region/CoreModules/Avatar/Search/AvatarSearchModule.cs` (1,077 lines) and `World/Land/LandManagementModule.cs` read `rdb_connection_template`.
- ADR 0007 (the 2021 revert and its message, c48f459b), 0012 (no run-time loading), 0016 (TOML), 0027 (Aperture's protocol, and points 7 and 9), 0028 (health endpoints and images); AGENTS.md rules 1, 5, 6 and 10; `docs/issue-triage.md` (issue 103).
- Second Life, as precedent: the region no longer serves assets (the `ViewerAsset` capability points at a content delivery network), and inventory is served by the AIS capabilities over HTTP. Both are what the viewer protocol already expects, which is why they are the safe first moves.
