# 0030. Viewer-facing URLs are configured, and TLS terminates at a proxy

- Status: Accepted (2026-11-18, the owner, as revised that day). Stage 1 is built; stage 2 is not (see "Status of the work")
- Date: 2026-11-17; revised 2026-11-18 on the owner's review (a path prefix in `public_url`, one proxy tier on port 443 with regions on a host of their own, no single point of failure in the proxy: decisions 2, 7, 9 and 10, and stage 2)
- Decided by: the owner (the requirement: secured transport for viewers by default, with certificates from an ACME authority and none committed; the single proxy tier, its redundancy and the separate host for regions; acceptance of the whole design)
- Refines: 0021 ("TLS on the login URL is the mitigation and is documented": this record makes the mitigation something the grid can be run with), 0027 (`aperture_server_url` is the Aperture half of the public-URL rule), 0032 (point 5, "a `public_url`-style setting", which this record makes uniform), 0034 (a proxy in front of several copies needs no shared state of its own)
- Related: 0018 (breaking changes are allowed), 0028 (the container images and Compose), 0029 (a capability URL is how a viewer reaches a service), 0040 (every simulator is a grid region), handoff brief 35 stage 2 (the client address behind a proxy)

## Context

Two things are exposed on the wire to anyone who can read it.

- **The login secret.** A viewer sends `md5(password)` to `login_to_simulator`; whoever reads it can log in as that person (ADR 0021). Until now the mitigation was advice only.
- **Capability URLs are bearer secrets.** A capability URL carries its secret in the path, and anyone who reads one can use it: inventory (AISv3), uploads, the event queue, textures. Every capability a region or the inventory service hands out is plain `http://` today.

Not in reach of this record, and it says so: the viewer's **UDP circuit** (chat, instant messages, movement, object updates) has no encryption in any viewer, and the **server-to-server traffic** (a region to the grid servers, a region to a region, a region to WHIP and MySQL) is a private-network matter, not a public-certificate one.

### What a spike found (2026-11-15)

A small program built against `Halcyon.Framework` on .NET 11.0.0, Ubuntu 26.04, set up the region's secure listener exactly as `RegionApplicationBase` did: `BaseHttpServer.SetSecureParams` with a PFX file, and, separately, a raw `HttpListener` with an `https://+:9443/` prefix.

- Both **start without error**, and `BaseHttpServer` then reports `Secure=True` and `ServerURI=https://localhost:9444`.
- **Every TLS handshake fails** (curl: "Send failure: Broken pipe"; `openssl s_client`: "no peer certificate available"), and nothing is logged. `SetSecureParams` loaded the certificate into a field that nothing read; the managed `HttpListener` on Linux has no way to be given one.
- Separately, the setting for the certificate's common name defaults to `"localhost"`, never to null, so the region always took the certificate-store path and the certificate-file setting was never used, even on Windows.

So `http_listener_ssl` cannot work on Linux, and where it is turned on it fails silently, which is worse than not offering it. In-process TLS would mean moving the region's viewer HTTP from `HttpListener` to Kestrel first, which ADR 0019 deliberately left alone; that is a separate, unscheduled decision, not this one.

## Decision

1. **Halcyon does not do ACME and does not terminate TLS.** A reverse proxy in front of each viewer-facing port does both: Caddy in the Compose grid (automatic certificates), an ingress with cert-manager on Kubernetes, or whatever the operator already runs. No ACME library is added (the .NET options are thin; the proxies are maintained and handle renewal, rate limits and DNS-01). Halcyon's job is to **hand viewers the proxy's URLs**.
2. **One `public_url` per viewer-facing listener**, written `scheme://host[:port][/prefix]`, and validated at start-up: an absolute `http` or `https` URL with a host, no credentials, no query or fragment, and an optional path prefix (a single trailing slash is dropped); a bad value is a fatal configuration error that names the key. The prefix is one or more segments of letters, digits, `-`, `.`, `_` and `~`, with no empty segment, no `.` or `..` segment and no percent-encoding, inside the existing 255-character limit. **The proxy strips the prefix** before it forwards (Caddy's `handle_path`, an ingress rewrite), so a Halcyon listener sees exactly the paths it sees today and knows nothing of the prefix; Halcyon only puts it in front of every path it hands a viewer, which it already does by joining strings (nothing parses a public URL into a host and a port). The prefix lets every viewer-facing listener share one host on port 443 (decision 9); `[Startup] aperture_server_url`, `[InventoryService] public_url` and `[GridPages] public_url` already accept one, so this makes `[Network] public_url` the same as the others. A URL may name a different port from the one the process listens on (in Compose the proxy and the process share a network namespace, so the proxy cannot take the same port). **Unset means exactly today's behaviour:** `http://<hostname or ExternalHostName>:<listen port>`. The settings are:

   | Process | Key | Covers |
   | --- | --- | --- |
   | Region server | `[Network] public_url` (new) | the seed capability and every capability the region serves itself, the upload URLs, the seed capability in teleport and crossing messages, and the LSL secure URL of decision 6 |
   | Region server | `[Startup] aperture_server_url` (exists since ADR 0027's amendment; **no new key**) | the `GetTexture`, `GetMesh` and `ViewerAsset` URLs it hands out for Aperture |
   | Region server | `[InventoryService] public_url` (exists; unchanged) | the inventory capabilities |
   | User server | none | the login URI is whatever the operator gives viewers (`https://...`) and the proxy forwards it; the login response builds no URL from the user server's own address (the seed capability comes from the region's own public URL, decision 4) |

   Each of these may name a load balancer (ADR 0032 point 5): a `public_url` is plain configuration of one process, so every process hands viewers the proxy's address and any number of copies of a grid-side service can sit behind it.
3. **Server-to-server URLs do not change.** Everything one Halcyon process calls on another stays on `http://<ExternalHostName>:<HttpPort>` (`RegionInfo.InsecurePublicHTTPServerURI`, the region-to-region client, the grid services, the stored `RegionProfileData.httpServerURI` when the user server calls a region, friends, instant messages, the health probes). The operator keeps those reachable on a private network. This is said here, in one line, so that nobody "fixes" it.
4. **A region's public URL travels through the grid, additively.** A region sends `public_uri` in `simulator_login` when `[Network] public_url` is set. The grid server stores it in the `regions.serverURI` column, which is in the schema already (`database/halcyon-core-base.sql`, pinned by the schema canary) and which no code reads or writes today, so **no schema change** is needed. The grid server returns it as `public_uri` wherever it returns `sim_ip` and `http_port`. `RegionProfileData` and `SimpleRegionInfo` gain a viewer-facing URI that is the stored value when present and the old `http://host:port` form when not. The same optional field is added to the protobuf snapshot of a remote presence (`SimpleRegionInfoSnapshot`), which a region sends a neighbour with a child agent and which the neighbour reads to hand the viewer the first region's seed capability. **A missing field means the old behaviour in both directions**: an old region on a new grid server and a new region on an old one both still work over plain HTTP. This is an XML-RPC and protobuf contract change (AGENTS.md rule 5): additive and optional, pinned by wire tests with the field present and absent.
5. **`http_listener_ssl` and its companion keys are removed**, with the secure `BaseHttpServer` that only they set up: `http_listener_ssl`, `http_listener_sslport`, `http_listener_cn`, `http_listener_ssl_cert`, `http_listener_ssl_passwd` and `https_ssl_protocol`. Each joins the obsolete settings (one warning per key, naming `public_url` and a proxy as the replacement) and goes from the sample, the configuration reference and the converter's output. Breaking changes are allowed (ADR 0018). On Windows an operator who bound a certificate with `netsh http add sslcert` may have had a working HTTPS port; the upgrade note says to replace it with a proxy and `public_url`. No compatibility alias is kept.
6. **LSL URLs.** `llRequestURL` is unchanged: it returns `http://` on the region's own insecure address, as today, because scripts and the web services they talk to depend on it (AGENTS.md rule 6). `llRequestSecureURL` always answered `URL_REQUEST_DENIED` in practice, because its server was the broken secure listener. It now works when `[Network] public_url` is `https`: it registers under `/lslhttps/` on the region's one listener and returns the URL on `public_url`. When `public_url` is unset or `http` it answers `URL_REQUEST_DENIED`, as before. This is a deliberate LSL change from "always denied" to "works", with a test both ways and a line in the release notes.
7. **"By default" means TLS whenever a public hostname is given.** In Compose, setting the grid's and the regions' host names (`HALCYON_PUBLIC_HOST` and a second variable for the regions, both required, neither derived from the other) switches the grid to Caddy on port 443 with automatic certificates, in the layout of decision 9, and the processes get `https` `public_url`s. Without it the grid stays plain HTTP on 127.0.0.1 as today, because no authority will issue a certificate for that and Firestorm rejects self-signed ones. The test grid also gets a TLS mode on Caddy's internal CA for automated tests only; Firestorm will not trust that CA unless the user turns on its `NoVerifySSLCert` debug setting. A proxy port per listener without a prefix stays valid configuration for an operator who wants it; the Compose files do not use it.
8. **No new abstraction.** A URL is a string built in one place per process; there is no `IPublicUrlProvider` (AGENTS.md rule 2). The seam is the region's `BaseHttpServer` (it holds the public base that capability code reads) and `SimpleRegionInfo` (it holds a neighbour's).
9. **The recommended layout: one proxy tier on port 443, two host names, a route per region process.** Every viewer-facing HTTP listener sits behind the same proxy tier on 443, routed by host and path prefix:

   | Host | Prefix | Listener |
   | --- | --- | --- |
   | the grid's (`grid.example.org`) | `/login` (or none: the operator's login URI) | the user server |
   | the grid's | `/aperture` | Aperture, any number of copies |
   | the grid's | `/inventory` | the inventory service's viewer port, any number of copies |
   | the grid's | none | the grid pages |
   | the regions' (`sim.example.org`) | `/<process name>` | one region process: every region it hosts, their capabilities and their LSL URLs |

   One name for the grid and one for the regions means two DNS records and two certificates, issued by HTTP-01 or TLS-ALPN-01 on 443 (no wildcard, so no DNS-01 requirement), and it fits a Kubernetes ingress and a cloud balancer, which route by host and path on one port. The prefixes are examples, not contracts: the operator writes them into the `public_url`s and the proxy alike. Two rules are not examples.
   - **A route names a process, never a region.** A region moved to another process (the move that balances load) registers again and the grid server's `public_uri` for it changes (decision 4); the proxy's table does not. A route per region would have to be rewritten on every move, by something with the right to rewrite the proxy.
   - **Regions are on a host of their own.** `llSetContentType` lets a script serve any content type, HTML and JavaScript included, from `llRequestSecureURL`'s address on the region's `public_url`. That is a resident's content, and it must not share a host with anything that keeps a cookie or a login (the grid pages, the website toolkit, any page an operator adds). Cookies are scoped by host and ignore the port, so a separate port is not a separate host; only a separate name is. Region capabilities on the same host as scripts are harmless: they are bearer URLs and use no cookie. The simulator warns at start-up, once, when `[Network] public_url` and `[GridPages] public_url` have the same host, naming both keys and quoting neither value; it is a warning and not an error, because a private or test grid may not care. The website toolkit's address is not known to the simulator, so `docs/security.md` says the same of it.

   The UDP circuit does not go through the proxy: a viewer still sends UDP to each region's own `sim_ip` and port (decision 3's "not covered"), so the grid has one HTTP address per kind of listener, not one address for everything.
10. **The proxy tier is not a single point of failure.** A grid that needs it redundant runs two or more proxy instances behind something that is not one machine. Which thing is the operator's choice and outside Halcyon; `docs/scaling.md` lists the known shapes:

    | Deployment | In front of the proxies |
    | --- | --- |
    | Compose (one host) | nothing: one Caddy. The host is the single point of failure already, and a second proxy on it adds nothing |
    | Kubernetes | the ingress controller with two or more replicas behind a `LoadBalancer` Service (the cloud's balancer, or MetalLB on bare metal); cert-manager keeps the certificates in a Secret every replica reads |
    | Several hosts, no cloud | two or more proxy hosts sharing a floating address (keepalived and VRRP, active and passive), or anycast for a larger grid |
    | A cloud | the provider's balancer, which is redundant itself; where it terminates TLS the proxies hold no certificate at all |

    DNS round robin is not one of them: a viewer's cached answer outlives a dead proxy. What Halcyon guarantees, so that any proxy instance is as good as any other:
    - **No affinity.** No viewer-facing request may need to reach the same proxy instance, or the same copy of a grid-side service, as an earlier one. A region's routes reach the one process that owns the region whichever proxy carries them; a grid-side copy answers any capability (ADR 0032 point 5); an event-queue poll cut by a dying proxy is polled again by the viewer through another one, which reaches the same region process. A route that would need sticky sessions is a defect against this record, not a proxy setting to ask for.
    - **A known gap: the event queue does not keep what it sent.** `EventQueueGetModule` takes events off the queue as it writes a response, and it never reads the `ack` the viewer sends with each poll (the id of the last batch it received). A batch in flight when a connection is cut, by a dying proxy or by anything else, is lost; that is so today, without any proxy, and this record does not make it worse, but redundancy is only as good as the failover, and this is where a failover drops data. Stage 2 fixes it: the region keeps the last batch until a poll's `ack` names its id, and sends it again under the same id when the `ack` is older, with tests for both.
    - **One routing table, generated.** Every proxy instance carries the same table, and it changes only when a process is added or removed (decision 9's first rule). Halcyon's own generators of it (the Compose overlay, `halcyon-admin grid init`) write it, so that copies are not edited by hand.
    - **Health to route on.** The proxy or the balancer probes each backend's `/health/ready` (ADR 0028), so a process that is draining stops receiving viewers before it stops answering.

    Certificates on several instances stay as the consequences say: a shared store, DNS-01, or a balancer that terminates TLS itself.

## Consequences

- **A mixed grid is a warning, not an error.** `public_url` set to `https` while `aperture_server_url` is unset or `http` hands a viewer an `https` seed and `http` textures; the region says so at start-up, once, naming both keys, and starts. Likewise for `[InventoryService] public_url`.
- **Header trust stays with the user server.** This record reads no `X-Forwarded-For` anywhere. Behind a proxy the user server's client address comes from `[UserServer] trusted_proxies` and the rightmost-address rule of handoff brief 35 stage 2 (`docs/security.md`); the two meet at the proxy, which terminates TLS here and appends the header there.
- **The proxy's state is its certificates.** Caddy keeps its certificate store in a named volume (AGENTS.md rule 11), never in the repository or a configuration mount, and several proxy instances need a shared store or DNS-01, which is the operator's choice. A certificate, a private key or an ACME account key is never committed, generated into the repository, logged or put on a command line.
- **Not covered, stated plainly.** The UDP circuit and every server-to-server call stay unencrypted; a grid that needs them protected runs them on a private network or a VPN.
- **The admin API's own listener** (`docs/admin-api.md`) is not a viewer-facing URL and stays out of the table; a proxy in front of it follows the same rule.
- **Release notes and the upgrade note** say: the six `http_listener_*` keys are ignored with a warning; `llRequestSecureURL` now works behind an `https` `public_url`; and the Windows `netsh` note of decision 5.
- **The whole grid's viewer HTTP goes through one proxy tier.** It carries every texture and mesh, which is most of the bytes; the tier scales by adding instances (decision 10), and an operator who would rather not pay that can point `aperture_server_url` at a balancer of its own on another host. Nothing in Halcyon assumes one or the other.
- **Fewer hosts for a viewer, to be measured.** A viewer limits its HTTP connections per host within some kinds of request (textures, mesh). With two hosts in place of a host and port per listener, those limits fall on fewer hosts. How Firestorm's limits meet that is not known; stage 2's viewer test measures texture and mesh loading with two hosts and with a port per listener, and this record makes no claim until it has.

## Status of the work

Two stages. **Stage 1** (this record, `[Network] public_url`, every viewer-facing site in the region, the consistency warnings, `llRequestSecureURL`, the removals, the docs) is done, built before the 2026-11-18 revision, so its `public_url` refuses a path. **Stage 2** follows it:

- the path prefix in `[Network] public_url` (decision 2: `PublicUrlSetting` and its tests, with capability, upload, seed, teleport, crossing and LSL URLs built under a prefix);
- `public_uri` through the grid server, prefix included (decision 4);
- the same-host warning and `docs/security.md` on the regions' own host (decision 9);
- the Compose Caddy service on 443 with the grid's and the regions' host names and a generated route per region process (decisions 7 and 9);
- the redundancy shapes and the no-affinity rule in `docs/scaling.md` and `docs/containers.md`, and the event queue keeping its last batch until the viewer's `ack` (decision 10);
- `halcyon-admin grid init` asking for both names;
- the TLS viewer test, measuring texture and mesh loading as the consequences say.

Until stage 2 lands, a neighbour's seed capability and the login's seed capability are only as public as the grid server's record of the region, which is still the plain `http://host:port`.
