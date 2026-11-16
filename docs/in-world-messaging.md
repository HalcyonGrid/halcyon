# In-world messaging on a phone: design note

Status: **Proposed**, written 2026-11-16 from research. No product code exists or is planned by this note; the decision it supports is [ADR messaging/0001](messaging/adr/0001-instant-messages-through-an-xmpp-server-and-a-halcyon-bridge.md). Where this note says **read** it checked a file or a source on that date; **not verified** means it could not be checked and is a risk or a spike item (section 14).

The owner's direction (2026-11-16): instead of Halcyon implementing email or SMS, a grid should host an instant-messaging capability built on an open standard, with off-the-shelf server software and off-the-shelf phone apps, so that a resident installs an app, configures it once for each grid they use, and exchanges in-world IMs with their avatar from the phone, in both directions.

## 1. Summary

1. Build a small grid-side **bridge service** in .NET (working name `Halcyon.ImBridge`) and run an **off-the-shelf XMPP server** beside it (ejabberd as the documented default). The resident's phone account is an ordinary account on that server; every other avatar appears to the phone as a virtual contact the bridge speaks for (an XMPP external component, XEP-0114).
2. Halcyon writes **no messaging server and no phone app**. It writes the bridge, a pairing flow, and the Compose and Kubernetes definitions that run the stock server.
3. The bridge needs **no change to the region** for the first version. It sits on two seams that already exist: the offline-message HTTP contract (`OfflineMessageURL`, `/SaveMessage/`, `/RetrieveMessages/`) to receive IMs for an avatar that is not in-world, and the regions' `grid_instant_message` XML-RPC to deliver an IM to an avatar that is. The messaging server does not carry IMs today, so it is not the hook.
4. First version: text IMs between two avatars, both directions. An IM to an avatar who is **not logged in** goes to their phone; an IM from the phone goes to an avatar who **is** logged in. Everything else (friend and teleport offers, group IM, offline delivery from the phone, presence, mirroring while the avatar is also in-world) follows in stages.
5. Account linking is **proved in-world** (an IM to a service avatar returns a short one-time code and a link) and never through the grid password or the website toolkit. Account creation on the XMPP server goes through the server's own invite mechanism, so the resident chooses a password the grid never sees.
6. Phone push is **not self-hostable end to end** on any standard. On iOS it always goes through Apple; on Android it goes through Google unless the resident uses an app build with a persistent connection or UnifiedPush. Section 10 says exactly what is and is not hosted.

The honest weak point of the recommendation is horizontal scaling of the XMPP-facing half of the bridge (section 12): an XMPP component is one long-lived connection, and whether a stock server accepts several for one domain was not verified. The grid-facing half scales as ADR 0032 requires.

## 2. What an IM is in Halcyon today

Read at `9e8101e0`. The question was how IMs move between regions, and the answer is not the one `docs/architecture.md` gives ("routing of instant messages between region servers" for the messaging server).

**The messaging server carries no IMs.** `OpenSim/Grid/MessagingServer/Main.cs` registers `login_to_simulator`, `logout_of_simulator`, `get_presence_info_bulk`, `process_region_shutdown`, `agent_location`, `agent_leaving`, `region_startup` and `region_shutdown`. It is a presence service (`docs/scaling.md` says the same). Nothing in it receives, stores or forwards a message. (`docs/architecture.md` line 15 should be corrected; this note does not edit it.)

**An IM is routed by the region of the sender**, in `OpenSim/Region/CoreModules/Avatar/InstantMessage/`:

| Step | Code | What happens |
| --- | --- | --- |
| Accept | `InstantMessageModule.OnInstantMessage` | Takes dialogs `MessageFromAgent`, `BusyAutoResponse`, `RequestLure`, `StartTyping`, `StopTyping`, `MessageFromObject` from the viewer. On failure the sender gets "Unable to send instant message. User is not logged in." |
| Veto and mute | `MessageTransferModule.SendInstantMessage` (108) | Raises `OnBeforeSendInstantMessage` (a module may block). For `MessageFromAgent` and `MessageFromObject` it asks `IMuteListModule.IsMuted(from, to)`, which reads `mutelist` (`AgentID = recipient`, `MuteID = sender`) from MySQL on every call, and drops the IM silently if the recipient has muted the sender. Only avatar-id mutes count here; a mute by name does not. |
| Local | same | If the recipient is a presence in a region this process runs, deliver to the client. |
| Grid | `SendGridInstantMessageViaXMLRPCAsync` (473), `doIMSending` (634) | Ask the user server where the agent is (`UserService.GetUserAgent(id, true)`: a non-cached `agents` row), look up the region in the grid server, POST XML-RPC `grid_instant_message` to `http://<region external host>:<HttpPort>` (3 s timeout, up to 5 tries, a per-process agent-to-region map). |
| Receive | `processXMLRPCGridInstantMessage` (216) | Rebuilds a `GridInstantMessage` and raises `OnIncomingInstantMessage` if the agent is a presence in that region; otherwise raises the unhandled-IM event (the group module's hook). **The handler has no authentication**: any caller that can reach a region's HTTP port can send an IM claiming any sender. That is today's trust model (a private network) and the bridge inherits it. |
| Undelivered | `HandleUndeliveredMessage` (187), `OnUndeliveredMessage` | If the agent is offline or unknown, the event fires; a subscriber that exists makes the IM count as delivered. |
| Offline store | `OfflineMessageModule` | Subscribes to the event. For `MessageFromAgent` and the other direct dialogs it POSTs the IM as XML (`GridInstantMessage`) to `<OfflineMessageURL>/SaveMessage/` (line 317), expects a boolean, and tells the sender "User is not logged in. Message saved." or "Message not saved". It skips typing and teleport requests, and group IMs except invitations and notices. At login (`OnRetrieveInstantMessages`, line 215) it POSTs the agent id to `<OfflineMessageURL>/RetrieveMessages/`, waits two seconds, and replays each message through `TriggerIncomingInstantMessage`. `docs/configuration.md` notes that nothing in this repository serves that URL; the website toolkit's offline page does, and the grid feature baseline proposes a built-in store. This note does not depend on that. |

**Group IM** (`OpenSim/Region/OptionalModules/Avatar/FlexiGroups/XmlRpcGroupsMessaging.cs`): the sender's region fans out. `SendMessageToGroup` (605) walks the group's members and sends each one an individual grid IM (`SessionSend`), skipping members who are offline (`OnlineStatus == false`), who dropped the session, who lack the `JoinChat` power, or who muted the sender. Session membership (`m_agentsInGroupSession`) is in each region process's memory. So a group message is never stored and never reaches an avatar who is not in-world; this matters for the stages in section 11.

**Presence**: `agents.agentOnline`, the messaging server's `m_presences` and `PresenceInformer`. Known weaknesses are in `docs/scaling.md` and issue 100 (a crashed viewer leaves the row online until the next login).

**What an IM is not here**: friendship offers, teleport offers and requests, inventory offers and group invitations and notices all travel as IMs with other dialog codes, through the same path, and the offline module stores most of them. The bridge sees them in the same stream and has to decide what to do (section 3).

## 3. Scope

| Kind | First version | Later |
| --- | --- | --- |
| Text IM, avatar to avatar (`MessageFromAgent`) | yes, both directions | |
| Typing indicators | no | stage 2 |
| Object IMs (`MessageFromObject`, `llInstantMessage`) | no | stage 2, one way, to the phone only (vendor and alarm scripts are what residents will want most) |
| Friendship offers and answers, teleport offers and requests, inventory offers, group invitations | not forwarded | stage 3 as read-only notices ("Bob offered friendship; accept it in the viewer"); the phone cannot act on them, and the bridge says so |
| Group IM (session chat) | no | stage 3, needs a region change (section 11) |
| Group notices | no | stage 3, read-only |
| Images, files, voice, location, formatting | refused with a one-line notice to the sender | not planned |
| IMs from the phone to an avatar who is offline | refused with a notice ("not online") | stage 2, through the same offline store the regions use |

A bridged IM is a text of at most 1,000 bytes of UTF-8 (the viewer limit is 1,023); longer phone messages are split at word boundaries into at most four parts, the rest dropped with a notice.

## 4. Where the bridge sits: three architectures compared

The question the owner asked: is a bridge that **puppets each avatar as a user on the messaging side** better than a **Halcyon-hosted server**?

| | Halcyon-hosted server | Bridge to a stock server (recommended) | Stock server authenticates avatars directly |
| --- | --- | --- | --- |
| What Halcyon writes | a protocol server: accounts, sessions, roster, offline queue, push, TLS, abuse handling | a bridge: translate IMs, identity links, pairing | an auth callout; and still a bridge for in-world delivery |
| Standard apps | only if the server speaks the protocol completely | yes | yes |
| Operator burden | one more big component to keep correct | a stock server (mature) plus a small bridge | same |
| Scaling (ADR 0032) | Halcyon must make a stateful server scale | the stock server's concern; the bridge is small and shared-state | same |
| Verdict | **No.** It re-implements what the owner asked to buy off the shelf, and protocol servers are where years of security fixes live | **Yes** | Worse: it makes every avatar a server account whether or not they use a phone, ties the server's accounts to the grid password, and still needs the bridge to reach an avatar who has no phone |

"Puppeting" in the third column's sense (every avatar a real account on the server) was rejected; "puppeting" in the second column's sense (the bridge speaks for the avatars a phone user talks to, as virtual contacts it answers for) is the recommendation. Phone accounts exist only for residents who asked for one; every other avatar is a virtual contact that costs the server nothing, because on XMPP a component answers for a whole domain of addresses without registering them.

No existing bridge to a Second Life-compatible world was found: a web search on 2026-11-16 found only a 2009 OpenSim module that bridged IMs between two worlds (not to a phone network), and general-purpose chat bridges. So the bridge is Halcyon's to write whichever standard is chosen.

## 5. The standards and software compared

### 5.1 How the candidates were checked

The owner's rule is no dead software: nothing archived, nothing without a release in the last twelve months unless it is a stable standard implementation that is clearly feature-complete. Checked on 2026-11-16 with unauthenticated calls to the GitHub REST API (`archived`, `pushed_at`, licence, latest release), the Codeberg and Forgejo APIs for projects that moved there, the NuGet registration API for .NET packages, and each project's own release page. A project's own README is quoted where it states its status.

| Software | Version and date | Licence | Status found | Verdict |
| --- | --- | --- | --- | --- |
| ejabberd (XMPP server) | 26.09, 2026-09-30; four releases in 2026 | GPL-2.0 with an OpenSSL linking exception (read from `COPYING`) | live | **Candidate, recommended default** |
| Prosody (XMPP server) | 13.0.7, 2026-09-23; 0.12.6, 2026-05-01 | MIT (read from `COPYING`) | live | Candidate, the lighter alternative |
| Synapse (Matrix homeserver) | v1.165.0, 2026-11-10 | AGPL-3.0 | live | Candidate, heavy |
| Tuwunel (Matrix homeserver, Rust) | v1.9.4, 2026-10-10; a v2.0.0 tag 2026-11-10 | Apache-2.0 | live; README: successor to conduwuit, "used by many companies", state of Switzerland the main sponsor (README claim, not checked) | Candidate, young |
| Continuwuity (Matrix homeserver, Rust) | v26.9.4, 2026-11-14 | not checked | live; a community continuation of conduwuit | Not examined further; same family as Tuwunel |
| Dendrite (Matrix homeserver, Go) | pushed 2026-09-17 | AGPL-3.0 | README: "maintenance mode, meaning only security fixes", beta, no clustering | **Rejected**: maintenance mode only |
| Matrix Authentication Service | pushed 2026-11-16 | AGPL-3.0 | live | An extra service Element X may require (5.3) |
| Conversations (Android XMPP client) | 2.21.3, 2026-11-16 (Codeberg) | GPLv3 | live; F-Droid and Play | Client |
| Monal (iOS and macOS XMPP client) | iOS build 1102, 2026-10-26 | BSD (its own site) | live | Client |
| Element X (Matrix client) | Android v26.11.0, 2026-11-06; multi-account from v26.10.0 | not checked | live | Client |
| ntfy (UnifiedPush server) | v2.38.1, 2026-11-16 | not checked | live | Optional push distributor |
| Sygnal (Matrix push gateway) | v0.17.0, 2025-11-05 | not checked | just over 12 months; only needed by an operator who builds their own Matrix app | Not part of the design |
| mautrix-go (Matrix bridge framework, Go) | v0.33.0, 2026-11-16 | MPL-2.0 | live | Not usable: Go, not .NET |
| slidge (XMPP gateway framework, Python) | 0.4.x in 2026 (newsletters) | not checked | live | Not used: Python, per-instance state |
| Ergo (IRC server) | v2.19.1, 2026-08-05 | not checked | live | IRC option, rejected (5.4) |
| XmppDotNet (.NET XMPP library) | 3.3.0, 2026-04-13 | **GPL-3.0-or-later** | live | **Rejected**: GPL in a BSD-3-Clause project (README: Licence) |
| SharpXMPP (.NET XMPP library) | 0.5.1, **2022-07-26** | LGPL-3.0 | no release in four years | **Rejected**: fails the 12-month rule |
| Waher.Networking.XMPP (.NET) | newest on NuGet 4.4.0 (date not read) | custom ("IoTGateway#license") | not checked | Not examined; a custom licence |
| A .NET Matrix SDK | a NuGet search found none | | | The Matrix application-service API is plain HTTP and JSON; no SDK is needed |
| XEP-0114, component protocol | v1.6, 2012, type Historical | | "not a standards-track specification", and every XMPP server implements it | Stable and feature-complete; acceptable under the rule's exception |
| XEP-0357, push notifications | v0.4.1, 2020; the page lists status Deferred and says production use is "not recommended" | | In production use by the servers and clients above | Widely deployed despite the status; see risks |
| Matrix specification | v1.19; application-service API in it | | live | |

### 5.2 XMPP

**Model.** A closed XMPP domain (server-to-server federation off). Residents who ask for one get an account on it. The bridge connects to the server as an **external component** (XEP-0114: a TCP stream, a SHA-1 handshake over the stream id and a shared secret) that owns a second domain, for example `avatars.grid.example`. Any address under that domain (`first.last@avatars.grid.example`) is answered by the bridge, so there is nothing to create per avatar. The phone sees each other avatar as an ordinary contact; its roster carries the ones the resident has talked to, and later their friends.

**Servers.** ejabberd is the default: it uses MySQL directly (the grid already runs MySQL), has built-in certificate handling, a push module, an HTTP API for its commands, clustering, and, since 26.01, `mod_invites` (invite links for account creation, implementing XEP-0379, XEP-0401 and XEP-0445) with API commands `generate_invite` and `generate_invite_with_username`. Its authentication methods are internal, external script, SQL, LDAP, PAM, anonymous and JWT. (Read from ejabberd's documentation this session: the authentication methods, `mod_invites`, `mod_mam`, `mod_http_api` as a JSON command interface. Known from its documentation but **not re-read**: the built-in ACME client, clustering, `mod_push` and MySQL support.) Prosody is smaller (a few tens of megabytes in practice, **not measured here**), MIT-licensed, ships `mod_cloud_notify` (push) and invites (`mod_invites`, `mod_invites_register`) in 13.0 (2025-03-13), and can use SQL; whether it has an HTTP command for creating an invite was **not verified**. Either runs on one machine with the rest of the grid.

**Clients and multiple grids.** Conversations (Android, GPLv3, F-Droid and Google Play) and Monal (iOS, iPadOS, macOS, BSD) are live. Monal's site says it handles "a single but also multiple accounts"; Conversations' site does not say, but supporting several accounts is long-standing (**not re-verified from a source**). An account is an address on a server, so one account per grid is exactly the owner's "configure the app for each grid". An invite link (XEP-0401, XEP-0445) configures server and account in one step in clients that understand it; whether each client does was **not verified**.

**Offline queue and history** are the server's: the phone side gets store-and-forward for free (ejabberd `mod_offline`, `mod_mam`; the MAM page recommends an SQL backend over Mnesia). That is why the first version can leave the grid-side offline store alone.

**End-to-end encryption.** Conversations offers OMEMO and OpenPGP. A virtual contact that publishes no OMEMO keys cannot be encrypted to, so a client falls back to plain text unless the resident forces encryption, in which case the send fails visibly. Bridged chats are therefore not end to end encrypted, which section 8 states plainly.

**Cost.** Two processes beside what a grid already runs: the stock server and the bridge. No second database.

### 5.3 Matrix

**Model.** The bridge is an **application service** (spec v1.19): a registration file, an `as_token` and `hs_token`, user and alias namespaces; the homeserver pushes events to `PUT /_matrix/app/v1/transactions/{txnId}` (idempotent, with retry and backoff); the bridge calls the client API with its token, can register users in its namespace and act as them (`user_id` query parameter). A resident is a normal account; each other avatar is a **ghost user** registered in the homeserver's database; each pair is a **room**, created and invited by the bridge. The traffic is HTTP and JSON in both directions, which is what makes the bridge simple to scale (section 12).

**Servers.** Synapse needs PostgreSQL for production (its documentation: SQLite "only acceptable for testing") and at least 1 GB of RAM for large public rooms; MySQL is not supported, so a grid adds a second database engine. Tuwunel is one binary with an embedded RocksDB, supports application services (registered through the admin room or the configuration file), is young, and runs as a single node. Dendrite is in maintenance mode (rejected). Whether Element X works against Tuwunel was **not verified**.

**Clients.** Element X is the main phone client. **Multi-account** shipped on Android in v26.10.0 (2026-10-16) and is still being built on iOS (open tasks dated 2026-10-28), so "the same app, one account per grid" works on Android now and on iOS not yet. Element X appears to need either the Matrix Authentication Service or native OIDC for sign-in on most servers; the sources found were mixed and a 2026 pull request in its repository still concerns a password login flow, so whether Element X accepts a plain password login against Synapse or Tuwunel was **not verified**. If it does not, MAS (AGPL, Rust, its own database) is a third service to run.

**Provisioning.** There is no standard way to create an account. Synapse has a homeserver-specific admin API (registration tokens, user creation); Tuwunel exposes admin commands through its admin room. Linking the bridge to account creation would be per server.

**End-to-end encryption.** A direct chat created in Element X is encrypted by default. The bridge cannot read an encrypted room unless it implements end-to-bridge encryption, which depends on MSC3202 and MSC4190 (experimental, not uniformly implemented by Synapse, Tuwunel or Continuwuity as far as the sources show). The workable design is rooms the bridge creates unencrypted with the encryption state event locked by power level, and a visible "not end-to-end encrypted" in every client. That is a worse fit than on XMPP, where an unencrypted conversation is the normal fallback.

**Ghosts and rooms.** Every avatar a resident has ever talked to becomes a registered user and a room; invites need accepting (or a server-side auto-accept setting, which was not verified for Tuwunel). That is state the homeserver keeps for Halcyon's benefit and the bridge must reconcile.

### 5.4 IRC and others

- **IRC** (Ergo server, Goguma and similar clients): no account model in the protocol, history and background notifications need a bouncer (soju) in addition to the server, push goes through a relay (Goguma's App Store reply names APNs), and the mobile client choice is thin. Three components to get what XMPP gives in one. Rejected; fair enough to build, not worth it.
- **Telegram, Signal, WhatsApp bots**: proprietary servers a grid cannot host, no per-grid account in the owner's sense, outside "open standard with off-the-shelf server software". Rejected.
- **Mattermost, Rocket.Chat, Zulip**: team-chat products with their own APIs, not open protocols. Rejected.
- **SIP/SIMPLE**: instant messaging exists in the protocol, but phone clients and push are far weaker than XMPP's. Rejected.
- **A push-only service (ntfy, web push)**: one-way; cannot answer. It is useful as a push distributor (section 10), not as the messaging standard.

### 5.5 Verdict

| Option | Verdict |
| --- | --- |
| XMPP with ejabberd and a Halcyon component | **Recommended** |
| XMPP with Prosody | Acceptable alternative; provisioning unverified |
| Matrix with Tuwunel | Second choice if XMPP's component scaling fails its spike; Element X compatibility unverified |
| Matrix with Synapse | Works; heavier (PostgreSQL, possibly MAS), account creation per server, E2EE mismatch |
| Matrix with Dendrite | Rejected (maintenance mode) |
| IRC and others | Rejected |
| A Halcyon-hosted protocol server | Rejected |

Why XMPP over Matrix, in the order that decided it: (1) a component answers for every avatar without registering anything, where Matrix needs a ghost user and a room per pair; (2) presence and roster are native, which is what a friends list and "online in-world" want; (3) the server is cheaper to run and reuses the grid's MySQL; (4) account onboarding by invite link is standardised, where Matrix has none; (5) bridged conversations being unencrypted is the normal fallback, not a warning in every room. Matrix wins on the bridge's own scaling (stateless HTTP), on Element X multi-account on Android, and on a self-hostable Android push path through UnifiedPush; those are real and the second choice stays open.

## 6. How an IM maps

Using XMPP. `A` is a resident with a phone account `a-xxxx@grid.example`, linked to avatar A; `B` and `C` are avatars.

| Event | Stanza and path |
| --- | --- |
| B IMs A while A is **not logged in** (A linked) | B's region finds A offline, fires `OnUndeliveredMessage`; the offline module POSTs `SaveMessage` to the bridge's URL; the bridge answers `true` and sends `<message from='b.name@avatars.grid.example' to='a-xxxx@grid.example' type='chat'>` with the text. |
| B IMs A while A **is** logged in | Unchanged: the viewer receives it. The phone sees nothing in the first version (section 11 stage 2 adds a mirror). |
| A answers from the phone | `<message to='b.name@avatars.grid.example'>` reaches the bridge over the component stream. The bridge checks the link, the rate limit, A's account state and B's mute list, finds B (`get_agent_by_uuid`, grid server, region), and POSTs `grid_instant_message` with `from_agent_id` = A and `from_agent_name` = A's name. B's viewer shows an IM from A. |
| B replies | B's region sees A offline: `SaveMessage` again, and the loop continues. |
| A messages B who is offline | First version: the bridge replies to the phone "B is not online". Stage 2: it POSTs `SaveMessage` to the same offline store the regions use, so B gets it at login. |
| A mutes B in the viewer | B's region drops B's IMs to A before they reach the bridge (the existing check). |
| B has muted A | The bridge applies the same `mutelist` query before sending, and tells A nothing beyond "not delivered". |
| Group IM, offers | Section 3. |

The bridge is both the offline endpoint for linked avatars and, when configured with an upstream URL, a **transparent relay** to whatever else serves `OfflineMessageURL`: it forwards `SaveMessage` and `RetrieveMessages` unchanged to the upstream (the website toolkit's page, or the grid feature baseline's store), and in addition sends a copy to the phone when the avatar is linked and the IM is a plain text IM. With no upstream configured it answers `true` for IMs it delivered to a phone and `false` otherwise.

## 7. Identity and linking

**Principle.** A resident proves they control the avatar by something only the logged-in avatar can do: sending an IM. The grid stamps the sender's id on an IM; no other path produces one. The grid password never goes to the phone or the XMPP server, and nothing here depends on the website toolkit.

**Service avatar.** An ordinary account that never logs in (created with the same account tooling as any account, name configurable, for example "Phone Relay"). An IM to it is undelivered, so the offline module POSTs it to the bridge's `SaveMessage`, and the bridge reads it as a command. The bridge answers by `grid_instant_message` from the service avatar's id to the sender's region. A cosmetic quirk: the viewer also prints the offline module's own "User is not logged in. Message saved." for that IM. A one-line region change could suppress it; the design does not need it (owner question 3).

**Flow.**

1. In the viewer, the resident IMs the service avatar `phone`.
2. The bridge checks the avatar's account state (`PasswordVerifier.IsBlocked`), the rate limit, and that no link exists, then creates a **pairing code**: eight characters of Crockford base32 (40 bits), valid ten minutes, single use, stored only as a hash (shared store with a time to live; memory when the grid has none), with an attempt counter.
3. The bridge asks the XMPP server for an **account invite** for a generated address (`generate_invite_with_username`, a local part such as `a-3k9m2xq7` that has no relation to the avatar's name), and replies in-world with a short link to the invite, valid ten minutes.
4. The resident opens the link on the phone (they have to carry the short link from the viewer to the phone; a QR code is not available in an IM, so the link is short and typed or copied). The invite landing page tells them which app to install; the app creates the account and the resident chooses their own password.
5. The bridge sees the account come online (or the invite redeemed) and writes the link `avatar id <-> address`. It sends an in-world IM "Linked to your phone. IM `unlink` to remove it." and a first message to the phone from the service contact.
6. `unlink`, `status`, `help` and `phone` (a new invite if the old account is lost) are the commands. An administrator can list and revoke links through the admin API.

An attacker who watches the resident's UDP circuit (which no viewer encrypts) can read the short link and redeem it first, within ten minutes. The in-world notice in step 5 tells the real resident, who can `unlink` and start again; brief 31's HTTPS work does not cover the UDP circuit. This is the same exposure a viewer login has before TLS, narrower in time, and is recorded as a risk.

**Why not tokens from the admin API.** ADR 0019's tokens identify operators and services, carry operator scopes, and a login with an avatar name and password requires a god level for those scopes; extending them to residents would put resident credentials into the operator trust model. The admin API is used for what it is for: the bridge holds a service token (`halcyon-admin token create` with chosen scopes) for operator-facing calls, and the operator's tools manage links through a route group the bridge serves (section 12).

**Why not one-time codes typed on the phone.** The reverse flow (the phone shows a code, the resident IMs it in-world) also works and was considered. The chosen direction lets the grid state who is asking before anything is created and keeps account creation tied to the avatar's own session. The reverse is phishable the other way round (an attacker's code typed in by a tricked resident); both are social-engineering exposures and the in-world confirmation text names the phone account either way.

**Naming.** The phone account is a random local part, not the avatar's name, for two reasons: nobody can guess an address to message directly (section 9), and the avatar's name is not leaked into the XMPP server. The virtual contact for avatar B is `first.last@avatars.<domain>`; its display name in the roster is the avatar's name. Avatar names do not change except by an administrator (`users` has a unique `username`, `lastname`), and a change would orphan the old contact; that is a known, rare cost.

## 8. Privacy and storage

- **What the bridge stores**: the link rows (avatar id, phone address, created, last used, state), the hashes of pairing codes with their expiry, and rate-limit counters. It does **not** store message bodies. An IM is held in memory for the length of one delivery attempt (seconds) and a bounded retry (at most 30 seconds); it is dropped after that and a notice is sent.
- **Logs** carry avatar ids and counts, never names or bodies, by default; a debug flag may add names. The access log of the `SaveMessage` endpoint must not print the secret in its path (section 12).
- **What the XMPP server stores** is the operator's configuration, and the guidance is explicit: offline queue and archive off or short (suggested default: archive off, offline queue 14 days), no file upload, no federation. The server's database is the same MySQL, so a backup covers it.
- **In transit.** Phone to server: TLS (the clients require it). Server to bridge: the component stream is plain TCP with a shared secret (XEP-0114 has no TLS), so it stays on loopback or a private network, and the documentation says so. Bridge to regions and grid services: today's private-network trust.
- **At rest.** Nothing in Halcyon encrypts IMs at rest (`offlines` stores them in clear); the bridge adds no weaker store, and the XMPP server's database encryption is the operator's disk.
- **End-to-end encryption**: not provided and not claimable. Bridged chats are readable by the grid operator, exactly as in-world IMs are. A phone client may show "not encrypted"; the invite's landing text and the first message say that IMs on the phone are as private as in the viewer, no more.
- **Metadata** visible to others: the XMPP server's operator is the grid operator. Push services see what section 10 lists.

## 9. Authentication and abuse

- **Registration**: closed. Accounts exist only through the bridge's invites. ejabberd's in-band registration is off.
- **Direct phone-to-phone messages** would bypass the grid's mute and ban logic. Defences in depth: random local parts; server policy that refuses messages between local accounts (ejabberd `mod_block_strangers` has an option for local users, read about, **not tested**); and no roster entries other than the bridge's contacts. A spike item.
- **Rate limits** at the bridge: per linked account a token bucket (default 20 IMs a minute, 300 a day), first contact with a new avatar limited (default 5 new recipients an hour), pairing attempts three wrong codes then a 15-minute lock per avatar and per source address. The server's own shapers cap raw stanza rates.
- **Mutes honoured both ways**: inbound by the sender's region (existing); outbound by the bridge reading the same `mutelist` row. By-name mutes are not honoured today anywhere; this does not change it. A phone-side block of a contact writing back to the viewer mute list is stage 3, because the region caches mute lists per process.
- **Account state**: the bridge refuses to send for an account that `PasswordVerifier.IsBlocked` reports as blocked (the website toolkit's two markers), caches that for at most 60 seconds, and a sweep removes the phone account of a blocked avatar (the invite and delete go through the server's API). A block through the admin API (ADR 0020) therefore cuts the phone off within a minute. There is no age field in the schema read here; if a grid restricts by age, that restriction is a role of the account-state check and needs the owner to say what it means (owner question 8).
- **Content**: text only; no files, links previews or formatting cross the bridge.

## 10. Presence, offline delivery and push

**Presence.** First version: none. A virtual contact is shown as it is, offline, and the bridge says "not online" when it refuses. Stage 2 sends presence for a resident's in-world friends: the bridge reads `userfriends` and the presence the messaging server holds (`get_presence_info_bulk`), and the contacts appear online when the friend is in-world. This depends on the messaging server's presence being right, which `docs/scaling.md` and issue 100 say it is not yet; stage 2 follows that work or lives with its limits.

**Offline.** There are two directions. To the phone, the XMPP server is the queue, and push wakes the phone. To the avatar, the first version has none; stage 2 writes to the same offline store the regions use through `SaveMessage`. The grid feature baseline is proposing how that store expires messages; the bridge only speaks its HTTP contract, so it neither needs nor assumes the proposal.

**Push: what is and is not self-hosted.** An XMPP phone notification works as XEP-0357 describes: the server publishes to a push service run by the client app's maker, which relays through Google or Apple. The XEP warns that message bodies could reach third parties and says servers should let users limit what is sent.

| Phone | Path | Hosted by |
| --- | --- | --- |
| Android, Conversations from Google Play | server (`mod_push` in ejabberd, `mod_cloud_notify` in Prosody) to the Conversations push service, then Google FCM | the app's maker and Google; **not self-hostable**, because the keys belong to the app's id (the project's own page says push needs the Play build) |
| Android, Conversations from F-Droid | no FCM; the app keeps its own connection, at a battery cost | nothing external |
| Android, UnifiedPush | a UnifiedPush distributor (ntfy is self-hostable) through a rewrite proxy that the Conversations project runs and that can be self-hosted | self-hostable, with work; not verified here end to end |
| iOS, Monal | server to Monal's push service, then Apple APNs | the app's maker and Apple; **not self-hostable**; APNs is the only way on iOS |

Whatever the path, the grid operator's configuration decides what the server puts in the push (no sender, no body is the default to set). Matrix would be equal on iOS and slightly better on Android (UnifiedPush is native in Element X; its pushes use the event-id-only format, so the gateway sees an event id and a room id, not the text). That is in the second-choice column, not a reason to switch.

## 11. A staged path

Sizes use the briefs' scale (S under a session, M a session, L two or three, one session being a Sonnet run).

| Stage | Content | Needs | Size |
| --- | --- | --- | --- |
| 0 | **Spike** (before any build): ejabberd and a throwaway client in a container; prove (a) a component connects and answers for a domain; (b) whether a second connection for the same domain is accepted and how stanzas are shared; (c) `generate_invite_with_username` over the HTTP API with a token; (d) refusing local-to-local messages; (e) push module configuration; (f) the SaveMessage XML round trip from a real region (`OfflineMessagesTests` already has the fixture). A small report that confirms or changes the ADR. | nothing | S to M |
| 1 | **Minimum viable version**: text IMs, both directions, online only (section 3). The bridge service, the tee and relay endpoints, the service avatar and its commands, pairing, provisioning, rate limits, mute and block checks, link table (an additive `database/upgrades/core/` script and base dump change), the admin route group, health endpoints, TOML settings, an image, a Compose service and the chart's, tests with two bridge instances over one database and a real server container, `docs/in-world-messaging.md` as the operator guide. **No region change.** | brief 34 (the shared store, for codes and counters; memory when there is a single copy), brief 10 stage 4 (the admin API's token store) for the route group; brief 35 (real client addresses) before a balancer fronts the user server | L (two to three sessions and a fresh-context review of the identity code) |
| 2 | Presence for friends; phone-to-offline-avatar through the offline store; typing; object IMs to the phone; a **mirror while in-world** (a small region module, a second subscriber on the same events, sends a copy to the bridge when a linked avatar is online, with the user's opt-in setting); delivery results from the region's `success` reply | stage 1; ideally the messaging-server presence fixes | M to L |
| 3 | **Group IM**: phone members of a group, as a multi-user chat room that the bridge relays to; needs a region change, because group chat is fanned out by the sender's region only to online members and held in each region's memory (`SendMessageToGroup`). Read-only notices for friend, teleport and group offers. Phone-side block writes to the mute list. | stage 2; a change in `XmlRpcGroupsMessaging` | L |

A resident-visible fallback at every stage: the viewer is untouched; a grid that turns the bridge off loses the phone and nothing else.

## 12. The Halcyon-side component

**Name and place.** `Halcyon.ImBridge`, a grid-side service, an ASP.NET Core process like the inventory service (ADR inventory/0002) and Aperture (ADR 0027): its own image, health endpoints (ADR 0028), TOML settings (ADR 0016), a Compose service and a chart entry in the change that creates it. Depends on `Halcyon.Framework` only (and `Halcyon.AdminApi` to host its route group, ADR 0031).

**ADR 0029's test.** The job is new, not moved out of the region. The viewer never reaches it (no capability, no UDP), and its data is grid data (an account link, and an IM in transit), not scene data. It reads IMs through the two existing seams and writes none of the region's state.

**How it reads and injects IMs.**

- *In:* the `OfflineMessageURL` contract. An operator sets `[Messaging] OfflineMessageModule = "OfflineMessageModule"` and `OfflineMessageURL` to `https://<bridge public url>/<secret>/` (the URL is a path prefix; the secret in it is how the bridge tells a region from anyone else, since the module cannot send a header). The bridge serves `POST /<secret>/SaveMessage/` and `/<secret>/RetrieveMessages/` with the XML bodies the module sends and expects (`GridInstantMessage` and a boolean, a list of `GridInstantMessage`).
- *Out:* the delivery the sender's region does for any IM: user server `get_agent_by_uuid`, grid server region lookup, `grid_instant_message` to the region's HTTP port, with a three-second timeout and a fast failure for a region that just failed. This needs the bridge's address to be in the user server's trusted networks until brief 35 stage 2 lands. A region's handler is unauthenticated, as today.
- *A hook in the region* is the alternative to the first seam (a module subscribed to `OnUndeliveredMessage` or `OnBeforeSendInstantMessage`, which a second subscriber can do without touching the offline module). The first version avoids it so that the bridge ships without region code, and stage 2 adds it for mirroring.

**State.** The link table in MySQL (`im_links`: avatar id primary key, phone address unique, state, created, last used). Pairing-code hashes and rate counters in the shared store with time-to-live keys (memory when no store is configured, which is only correct for one instance). A message body is never persisted.

**Scaling position.** `scaling: shared-state`. The grid-facing half (the two HTTP endpoints, the in-world commands, the injection) is stateless apart from the table and the store, so any number of instances sit behind a balancer with no affinity (ADR 0032 points 1 and 2). Two limits, stated plainly:

- *The XMPP-facing half is a single stream per component domain.* Whether ejabberd or Prosody accept several simultaneous connections for one component domain was **not verified** (a 2011 report says ejabberd then picks one of the connected components at random per stanza, which would make it active-active; another server documents a conflict error and an option to replace the old connection). The design has two branches: if several connections are accepted, every instance connects and the grid scales as ADR 0032 wants; if not, one instance holds the stream by claiming an expiring lock in the database (ADR 0032 point 3, "shared by claiming"), the others stand by and take over within the lease, and an instance that receives a `SaveMessage` for a phone relays it to the lock holder through the shared store. The second branch makes the bridge `shared-state` with an active holder; the ADR's three labels do not say so, and owner question 6 asks whether that reading is acceptable.
- *The stock server is not a Halcyon service.* ejabberd clusters; Prosody does not. The grid keeps working when the XMPP server is down; only the phone feature stops, and the bridge's health endpoints do not depend on it (rule 10).

**Failure behaviour.** A region that cannot be reached: the bridge tells the phone "not delivered" and drops the message (no queue; stage 2's offline store is the queue). The XMPP server down: `SaveMessage` returns `false`, so the region's existing offline behaviour applies (the sender sees "Message not saved" when no upstream stores it). A restarted instance is complete at once (no per-instance state).

**Settings sketch** (`[ImBridge]`, names provisional): `enabled`, `public_url`, `offline_secret_file`, `offline_upstream_url`, `service_avatar_id`, `xmpp_component_domain`, `xmpp_server_host`, `xmpp_component_secret_file`, `xmpp_admin_api_url`, `xmpp_admin_token_file`, `invite_ttl_seconds` (600), `rate_per_minute` (20), `rate_per_day` (300), `shutdown_drain_seconds`. Secrets only from files or the environment, never logged.

**Admin API.** A route group `im` on the bridge's own `[AdminApi]` listener: list links, revoke a link, read a link's state; scopes `im:read` and `im:write`, to be added to ADR 0019's list by that brief. `halcyon-admin` gains `im link list|revoke` in brief 12's style. The brief that builds it states its position as `scaling: shared-state`.

**Libraries.** None to add for Matrix (plain HTTP and JSON). For XMPP, the component stream (a TCP XML stream, the SHA-1 handshake, and routing of `message` and `presence` stanzas) is written by hand on `System.Xml`: it is on the order of a few hundred lines, and every .NET XMPP library found fails a rule (XmppDotNet is GPL-3.0-or-later, SharpXMPP has had no release since 2022, the others were not examined or have a custom licence). The ADR's cost estimate includes that.

## 13. Operator cost

A grid that turns the feature on runs one more stock server and one more small service:

| | ejabberd (default) | Prosody | Synapse (for comparison) |
| --- | --- | --- | --- |
| Processes | 1 | 1 | 1 (plus PostgreSQL; plus MAS if Element X needs it) |
| Database | the grid's MySQL | SQL (MySQL) or its own files | PostgreSQL |
| Memory | **not measured**; an Erlang VM, order of a hundred megabytes | **not measured**; far smaller | the documentation asks for 1 GB for large rooms |
| Certificates | built-in ACME, or the proxy's | external tooling | external |
| Public ports | 5222 (clients), 443 or 5443 for the invite page and HTTP API behind a proxy | the same | 443 or 8448 |
| Halcyon adds | the bridge; Compose and chart entries | the same | the same |

A grid that does not enable the feature runs nothing new.

## 14. Risks and what could not be verified

Risks, in the order the spike should retire them:

1. **Component scaling** (section 12). Unverified, with a stated fallback.
2. **Invite provisioning over HTTP.** `generate_invite_with_username` is in ejabberd's documentation as an API command; that mod_http_api calls it, and the token it needs, were not verified. `mod_invites` is ten months old with bugfix releases in 26.02 to 26.07.
3. **Refusing local-to-local messages** (section 9), not tested.
4. **The offline module's contract as a seam.** The bridge relies on `GridInstantMessage` XML and the two paths. A change to the module would break the bridge; a canary test pins it (`OfflineMessagesTests` already does for the schema and the website toolkit).
5. **The `SaveMessage` secret in a URL** is weaker than a header. It appears in region logs if the module logs the URL on failure (not checked), and anyone who learns it can forge IMs to a phone. It is an internal path, and a region-side header is a small change if the owner wants it.
6. **The unauthenticated region endpoint** lets anything on the network forge an IM from any avatar; the bridge adds a second legitimate sender and no new hole, but it makes the hole more valuable (a forged IM can reach a phone). The fix is a grid-wide one and is not this feature's.
7. **UDP pairing exposure** (section 7).
8. **Push** is not self-hostable on iOS and, for the Play build, on Android (section 10); this is a statement to the residents, not a defect.
9. **XEP-0357's status** is Deferred on its page; the implementations are current. If a client drops it, the bridge is unaffected.
10. **Presence accuracy** depends on the messaging server's known issues.
11. **Renamed avatars** orphan a contact.
12. **Two tools' interplay**: a grid running the website toolkit's offline page keeps working through the relay; a grid with neither toolkit nor store has the bridge answering `true` only for phone deliveries.

Not verified in this research: that Conversations, Monal and the others handle an invite link end to end; the memory use of any server; that Prosody offers an HTTP way to create invites; whether Tuwunel works with Element X; whether Element X accepts password login without MAS; that two simultaneous component connections work on either XMPP server; the licences of Continuwuity, Element X, ntfy, Sygnal, slidge and Ergo; that the Conversations push service sends no sender or body by default; any behaviour on a real viewer (this note's reads are of source code, not of a run).

## 15. What not to build

- **A messaging server** of any protocol, or a fork or patch of ejabberd, Prosody, Synapse or Tuwunel.
- **A phone app, a web chat client, or a push service.** Residents use stock apps; the operator's server provides the push hook.
- **Email or SMS gateways**; the owner replaced them with this.
- **Federation.** The XMPP server's server-to-server is off, so two grids' IM servers do not talk, which matches Halcyon having no Hypergrid.
- **End-to-end encryption through the bridge** (OMEMO or Matrix room encryption for bridged chats).
- **Files, images, voice, video, location, formatting** across the bridge.
- **A second offline-message store** or a history store in the bridge. The XMPP server holds the phone side; the grid feature baseline owns the grid side.
- **Use of the grid password** by the phone or the XMPP server, or login with an avatar name and password to the XMPP server.
- **Resident logins to the admin API.**
- **A new IM protocol or a change to the `OfflineMessageURL` contract.**
- **A per-avatar account on the XMPP server for everyone.**
- **Matrix as well as XMPP in the first release.** The ADR picks one; the second is a different project.

## 16. Questions for the owner

1. XMPP with ejabberd and a Halcyon component as the standard and the default server (Prosody supported later), with Matrix kept as the second choice, as the ADR proposes?
2. The routing rule "the viewer wins": an IM goes to the phone only when the avatar is not logged in, with an optional mirror in stage 2. Right, or do you want the phone always to receive a copy from the start (which needs the region module in stage 1)?
3. The service avatar makes the viewer also print "User is not logged in. Message saved." Accept the quirk in the first version, or authorise the one-line region change?
4. Pairing in-world with an invite link and no website: acceptable? The cost is that the link has to travel from the viewer to the phone by hand.
5. Server retention defaults: archive off and offline queue 14 days, no file upload. Agreed?
6. If the spike shows only one component connection per domain, is "shared-state, with one stream holder and standbys" an acceptable reading of ADR 0032?
7. Is group IM to the phone (a region change, stage 3) wanted at all, or are one-to-one IMs enough?
8. Does a grid you run have an age or other restriction that should stop a phone link? Nothing in the schema read here carries one.

## 17. Sources and how they were read

Repository, read at `9e8101e0`: `OpenSim/Region/CoreModules/Avatar/InstantMessage/` (`InstantMessageModule.cs`, `MessageTransferModule.cs`, `OfflineMessageModule.cs`, `MuteListModule.cs`), `OpenSim/Region/OptionalModules/Avatar/FlexiGroups/XmlRpcGroupsMessaging.cs`, `OpenSim/Grid/MessagingServer/`, `OpenSim/Framework/Security/PasswordVerifier.cs`, `database/halcyon-core-base.sql` (`agents`, `mutelist`, `offlines`, `userfriends`, `users`), ADRs 0019, 0020, 0029, 0031, 0032, `docs/scaling.md`, `docs/architecture.md`, `docs/configuration.md`, AGENTS.md.

Web, read 2026-11-16: the GitHub REST API for element-hq/synapse, dendrite, matrix-authentication-service, element-x-android and element-x-ios (issues and releases), matrix-construct/tuwunel, processone/ejabberd, monal-im/Monal, mautrix/go, binwiederhier/ntfy, element-hq/sygnal, ergochat/ergo; the Codeberg API for Conversations; the Forgejo API for Continuwuity; the NuGet registration API for XmppDotNet, SharpXMPP and Waher.Networking.XMPP; blog.prosody.im and prosody.im release pages; the `COPYING` files of ejabberd and Prosody; docs.ejabberd.im (authentication, `mod_invites`, `mod_mam`); the Matrix specification (application-service API and push gateway API, v1.19); XEP-0114 and XEP-0357 on xmpp.org; element-hq/dendrite and matrix-construct/tuwunel READMEs; Synapse's installation documentation; conversations.im, monal-im.org, unifiedpush.org (gateway page); web searches on Element X sign-in and multi-account, bridges to Second Life-compatible worlds, XMPP component connections, Prosody 13, ejabberd 26 releases and slidge.
