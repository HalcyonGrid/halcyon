# In-world messaging on a phone: design note

Status: **Proposed**, written 2026-11-16 from research. No product code exists or is planned by this note; the decision it supports is [ADR messaging/0001](messaging/adr/0001-instant-messages-through-an-xmpp-server-and-a-halcyon-bridge.md). Where this note says **read** it checked a file or a source on that date; **not verified** means it could not be checked and is a risk or a spike item (section 14).

**Revised 2026-11-16 after the component spike** (ADR messaging/0001, Amendment 1). Sections 1, 5.2, 5.5, 7, 9, 11, 12, 13, 14 and 16 now carry the spike's results, the owner's decisions that followed (active-active bridge instances, ejabberd as the default, phone-to-phone messages blocked, a scheduled offline-queue cleanup) and what is still unverified; section 12.1 is new (notes for whoever writes the component) and so is 14.1 (a checklist for real phones). **Nothing about the phone apps was run**: every statement about Conversations and Monal is from their documentation or source and is marked so.

**Revised 2026-11-17: the first part of the build exists** (handoff brief 41, session A): the bridge process (`OpenSim/Grid/ImBridge/`), its component stream, text IMs in both directions with links inserted by hand, the region's two offline URLs, `im_links` (core upgrade 9) and the Compose overlay with ejabberd. Section 12.2 says what was built and what it measured; offline delivery to an avatar, presence, push and the real-region round trip are later sessions, so everything in sections 7 to 11 that is not in 12.2 or 12.3 is still design.

**Revised 2026-11-17 (later): pairing and identity links exist** (handoff brief 41, session B): the commands to the service avatar, the link state machine, the invite for a name the bridge chose, activation by the first stanza from exactly that account, mute and block checked both ways and cached, rate limits in the grid's shared store (or in memory), the two sweeps and the `im` admin routes. Section 12.3 says how. **Where it differs from the flow of section 7 (there is no separate pairing code, and a link becomes active when the phone first writes to the bridge, not when the bridge notices that the invite was redeemed), section 12.3 wins** and says why.

The owner's direction (2026-11-16): instead of Halcyon implementing email or SMS, a grid should host an instant-messaging capability built on an open standard, with off-the-shelf server software and off-the-shelf phone apps, so that a resident installs an app, configures it once for each grid they use, and exchanges in-world IMs with their avatar from the phone, in both directions.

## 1. Summary

1. Build a small grid-side **bridge service** in .NET (working name `Halcyon.ImBridge`) and run an **off-the-shelf XMPP server** beside it (ejabberd as the documented default). The resident's phone account is an ordinary account on that server; every other avatar appears to the phone as a virtual contact the bridge speaks for (an XMPP external component, XEP-0114).
2. Halcyon writes **no messaging server and no phone app**. It writes the bridge, a pairing flow, and the Compose and Kubernetes definitions that run the stock server.
3. The bridge needs **no change to the region** for the first version. It sits on two seams that already exist: the offline-message HTTP contract (`OfflineMessageURL`, `/SaveMessage/`, `/RetrieveMessages/`) to receive IMs for an avatar that is not in-world, and the regions' `grid_instant_message` XML-RPC to deliver an IM to an avatar that is. The messaging server does not carry IMs today, so it is not the hook.
4. First version: text IMs between two avatars, both directions. An IM to an avatar who is **not logged in** goes to their phone; an IM from the phone goes to an avatar who **is** logged in. Everything else (friend and teleport offers, group IM, offline delivery from the phone, presence, mirroring while the avatar is also in-world) follows in stages.
5. Account linking is **proved in-world** (an IM to a service avatar returns a short one-time code and a link) and never through the grid password or the website toolkit. Account creation on the XMPP server goes through the server's own invite mechanism, so the password is set by the phone app or by the resident, and the grid never sees it.
6. Phone push is **not self-hostable end to end** on any standard. On iOS it always goes through Apple; on Android it goes through Google unless the resident uses an app build with a persistent connection or UnifiedPush. Section 10 says exactly what is and is not hosted.

The honest weak point of the recommendation is the XMPP-facing half of the bridge (section 12): an XMPP component is one long-lived connection. The spike found that ejabberd accepts several connections for one domain and spreads stanzas over them, so every bridge instance connects and nothing is lost when an instance exits or is killed; but a **silent network cut** of one instance loses about half of the phone-to-avatar stanzas, without an error to the sender, for up to about 78 s (about 13 s with a kernel setting on the server's container). The owner accepted that tail. The grid-facing half scales as ADR 0032 requires.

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

**Servers.** ejabberd is the default: it uses MySQL directly (the grid already runs MySQL), has built-in certificate handling, a push module, an HTTP API for its commands, clustering, and, since 26.01, `mod_invites` (invite links for account creation, implementing XEP-0379, XEP-0401 and XEP-0445) with API commands `generate_invite` and `generate_invite_with_username`. Its authentication methods are internal, external script, SQL, LDAP, PAM, anonymous and JWT. (Read from ejabberd's documentation this session: the authentication methods, `mod_invites`, `mod_mam`, `mod_http_api` as a JSON command interface. Known from its documentation but **not re-read**: the built-in ACME client, clustering, `mod_push` and MySQL support.) Prosody is smaller (about 12 MiB resident against ejabberd's 140 MiB, measured with each server's own storage and no MySQL), MIT-licensed, ships `mod_cloud_notify` (push) and invites (`mod_invites`, `mod_invites_register`) in 13.0 (2025-03-13), and can use SQL. Either runs on one machine with the rest of the grid.

What the spike (brief 40, 2026-11-16, run against ejabberd 26.09 and Prosody 13.0 in containers) settled, and why ejabberd is the default and Prosody is not:

- **Component connections.** ejabberd accepts several for one domain and gives each stanza to one of them at random; Prosody refuses the second with a `conflict` stream error (and with `component_conflict_resolve = "kick_old"` a new connection replaces the old one, so a standby that retries would evict the live holder).
- **Invites over HTTP.** ejabberd: `generate_invite_with_username` is called as `POST /api/generate_invite_with_username` with HTTP Basic for a dedicated account whose `api_permissions` entry lists only that command (that account cannot unregister or list accounts). Prosody has no maintained HTTP command that creates an invite for a chosen account name: `mod_invites_api` creates name-less invites, crashes on a request without a query string and has had no change since 2024-10; `mod_http_admin_api` can, but gives the caller the whole admin API and needs further community modules. A grid on Prosody would have the resident choose the account name, which breaks the random address of section 7.
- **Keeping phones apart.** ejabberd does it natively with one extra `access` line (section 9); Prosody needs the community module `mod_firewall` and a rule.
- **Maintenance.** Both are live (ejabberd 26.09 on 2026-09-30, GPL-2.0 with the OpenSSL exception; Prosody 13.0.7 on 2026-09-16, MIT). Prosody's Docker image has no per-version tags (a branch tag rebuilt daily), so only a digest pins it.
- **Cost.** Prosody is much lighter; on a grid that already runs a database host that does not outweigh the points above.

A server's own **offline-queue age limit does not exist** on either server (ejabberd limits a count per user); the 14-day default of section 8 is a scheduled command, `ejabberdctl delete_old_messages 14`, run daily from cron or a small sidecar container (the same command is available over the HTTP API with a suitable `api_permissions` entry, which the bridge's credential must not be given). Each component domain gets its own `ejabberd_service` listener: **a connection that authenticates for one host receives the traffic of every host on that listener** (measured).

**Clients and multiple grids.** Conversations (Android, GPLv3, F-Droid and Google Play) and Monal (iOS, iPadOS, macOS, BSD) are live. Monal's site says it handles "a single but also multiple accounts"; Conversations' site does not say, but supporting several accounts is long-standing (**not re-verified from a source**). An account is an address on a server, so one account per grid is exactly the owner's "configure the app for each grid". An invite link (XEP-0401, XEP-0445) configures server and account in one step in clients that understand it. **Read in the clients' sources on 2026-11-16, not run:** Conversations and Monal both parse `xmpp:<user>@<host>?register;preauth=<token>` and open a registration with the host, the preselected name and the token filled in. Monal asks for a password (and a repeat); **Conversations generates a random password** (`MagicCreateActivity`, shown to the resident in a toast) and does not let the resident choose one on this path. The server's web registration form, reached through the invite's landing page, does let the resident choose. Neither client's behaviour was run on a phone: section 14.1 is the checklist.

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
| XMPP with Prosody | **Not the default** (spike, 2026-11-16): refuses a second component connection, no maintained HTTP invite route that preselects the name; lighter, and not what the bridge's tests and guide target |
| Matrix with Tuwunel | Second choice (XMPP's component scaling passed its spike with a stated tail, so it is not needed now); Element X compatibility unverified |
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
2. The bridge checks the avatar's account state (`PasswordVerifier.IsBlocked`), the rate limits, and that the avatar has no link (the avatar's one row in `im_links` is the claim: see 12.3). *As built there is **no separate pairing code** (this step first described an eight-character code kept as a hash): the invite's token is the single-use secret and the XMPP server keeps it.*
3. The bridge asks the XMPP server for an **account invite** for a generated address (`generate_invite_with_username`, a local part such as `a-3k9m2xq7` that has no relation to the avatar's name; the bridge validates the name itself, because the server turns an empty one into a name-less invite and lowercases an upper-case one), and replies in-world with a short link to the invite, valid ten minutes. The call is `POST /api/generate_invite_with_username` with HTTP Basic for a **dedicated server account whose `api_permissions` entry lists only that command**; it is not an admin token, and the listener that serves `/api` is bound to the private network (it answers with `Access-Control-Allow-Origin: *`). Do **not** restrict it by an `ip` entry in `who`: the entries are ORed, and an `ip` entry alone lets every caller from that range in with no credential (measured). The server returns `{"invite_uri": "xmpp:<user>@<host>?register;preauth=<token>", "landing_page": "<url>"}`; the landing page is a template (`landing_page: "https://<phone host>/i/{{ invite.token }}"`), and the proxy in front of it forwards to `/invites/<token>` with the server's own `Host`. A second invite for a name that has an unredeemed one answers the JSON string `"reserved"` (status 200), a taken name `"Username already taken"`.
4. The resident opens the link on the phone (they have to carry the short link from the viewer to the phone; a QR code is not available in an IM, so the link is short and typed or copied). The invite landing page tells them which app to install; the app creates the account. **The password is set by the app or by the resident:** the landing page's web form and Monal let the resident choose, Conversations generates a random one (read in source, not run; section 5.2). The invite expires after ten minutes (`token_expire_seconds: 600`; observed dead long after, the exact boundary not tested) and is single use (a second redemption is refused, measured).
5. The link becomes active and the bridge sends an in-world IM "Your phone is linked. IM unlink to remove it." and a first message to the phone from the service contact. *As built, this happens at the **first stanza the bridge receives from exactly the invited account** (the resident sends any message from the app to the service contact, whose address the in-world reply gives); 12.3 says why the bridge does not try to detect the redemption itself.*
6. `unlink`, `status`, `help` and `phone` (a new invite if the old account is lost) are the commands. An administrator can list and revoke links through the admin API.

An attacker who watches the resident's UDP circuit (which no viewer encrypts) can read the short link and redeem it first, within ten minutes. The in-world notice in step 5 tells the real resident, who can `unlink` and start again; brief 31's HTTPS work does not cover the UDP circuit. This is the same exposure a viewer login has before TLS, narrower in time, and is recorded as a risk.

**Why not tokens from the admin API.** ADR 0019's tokens identify operators and services, carry operator scopes, and a login with an avatar name and password requires the scope `auth:login`, granted by an operator (ADR 0036); extending them to residents would put resident credentials into the operator trust model. The admin API is used for what it is for: the bridge holds a service token (`halcyon-admin token create` with chosen scopes) for operator-facing calls, and the operator's tools manage links through a route group the bridge serves (section 12).

**Why not one-time codes typed on the phone.** The reverse flow (the phone shows a code, the resident IMs it in-world) also works and was considered. The chosen direction lets the grid state who is asking before anything is created and keeps account creation tied to the avatar's own session. The reverse is phishable the other way round (an attacker's code typed in by a tricked resident); both are social-engineering exposures and the in-world confirmation text names the phone account either way.

**Naming.** The phone account is a random local part, not the avatar's name, for two reasons: nobody can guess an address to message directly (section 9), and the avatar's name is not leaked into the XMPP server. The virtual contact for avatar B is `first.last@avatars.<domain>`; its display name in the roster is the avatar's name. Avatar names do not change except by an administrator (`users` has a unique `username`, `lastname`), and a change would orphan the old contact; that is a known, rare cost.

## 8. Privacy and storage

- **What the bridge stores**: the link rows (avatar id, phone address, created, last used, state), and rate-limit counters (no pairing code and no hash of one: the invite's token is the XMPP server's). It does **not** store message bodies. An IM is held in memory for the length of one delivery attempt (seconds) and a bounded retry (at most 30 seconds); it is dropped after that and a notice is sent.
- **Logs** carry avatar ids and counts, never names or bodies, by default; a debug flag may add names. The access log of the `SaveMessage` endpoint must not print the secret in its path (section 12).
- **What the XMPP server stores** is the operator's configuration, and the guidance is explicit: offline queue and archive off or short (suggested default: archive off, offline queue 14 days), no file upload, no federation. The 14 days is **a scheduled command, not a server option** (`ejabberdctl delete_old_messages 14`, section 5.2), so the operator guide carries a cron line and a small sidecar or a Kubernetes CronJob for it; a grid that forgets it keeps offline messages until the per-user count (100) is reached. The server's database is meant to be the same MySQL, so a backup covers it (**the MySQL backend was not exercised** in the spike).
- **In transit.** Phone to server: TLS (the clients require it). Server to bridge: the component stream is plain TCP with a shared secret (XEP-0114 has no TLS), so it stays on loopback or a private network, and the documentation says so. Bridge to regions and grid services: today's private-network trust.
- **At rest.** Nothing in Halcyon encrypts IMs at rest (`offlines` stores them in clear); the bridge adds no weaker store, and the XMPP server's database encryption is the operator's disk.
- **End-to-end encryption**: not provided and not claimable. Bridged chats are readable by the grid operator, exactly as in-world IMs are. A phone client may show "not encrypted"; the invite's landing text and the first message say that IMs on the phone are as private as in the viewer, no more.
- **Metadata** visible to others: the XMPP server's operator is the grid operator. Push services see what section 10 lists.

## 9. Authentication and abuse

- **Registration**: closed. Accounts exist only through the bridge's invites. ejabberd's in-band registration is off.
- **Direct phone-to-phone messages** would bypass the grid's mute and ban logic: without a filter a message between two phone accounts is delivered on both servers (measured). The exposure is small, because federation is off, so only residents who hold a phone account on the same server can reach one, and the address is a random local part listed nowhere; it matters when two residents learn each other's address and chat around a mute (the operator can read both messages anyway). Defences: random local parts, and a **server filter**, which the owner chose to enable: ejabberd's `mod_block_strangers` with `allow_local_users: false`, `drop: true` (with `drop: false` it only logs) and an `access` option naming a rule that allows the component's domain:

  ```yaml
  acl:
    avatar_component: { server: [avatars.<grid domain>] }
  access_rules:
    avatar_senders: { allow: avatar_component }
  modules:
    mod_block_strangers: { allow_local_users: false, access: avatar_senders, drop: true, log: true }
  ```

  Measured with that configuration: phone to phone refused (the sender gets a `policy-violation` error stanza), avatar to phone delivered with an empty roster, phone to avatar delivered. **Without `access`, `allow_local_users: false` also refuses the bridge's own messages to the phone**, which is the mistake to avoid. A change to a module option needs a **restart** of the server (`reload_config` did not apply it). A roster entry for each virtual contact would also let the bridge through but needs something to create one per contact; the `access` rule needs nothing. Prosody would need the community module `mod_firewall` and one rule.
- **Rate limits** at the bridge: per linked account a token bucket (default 20 IMs a minute, 300 a day), first contact with a new avatar limited (default 5 new recipients an hour), `phone` commands three an hour per avatar, and a ceiling on invites per source address (there is no code to guess, so there are no wrong codes to count). The server's own shapers cap raw stanza rates.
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
| 0 | **Spike** (before any build): ejabberd and a throwaway client in a container. **Done 2026-11-16** for (a) a component connects and answers for a domain; (b) a second connection for the same domain is accepted and stanzas are shared at random; (c) `generate_invite_with_username` over the HTTP API with a dedicated credential; (d) refusing local-to-local messages. **Left for stage 1:** (e) push module configuration; (f) the SaveMessage XML round trip from a real region (`OfflineMessagesTests` already has the fixture); MySQL as the server's backend; TLS; the bridge's own stream over a silently dead connection. The ADR is amended (Amendment 1). | nothing | S to M (done) |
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

- *The XMPP-facing half is active-active.* **Every instance holds its own XEP-0114 stream to the server, as the same component, with no lock and no standby.** ejabberd accepts several simultaneous connections for one component domain and routes each stanza to one of them at random (measured: 94 and 106 of 200; none lost or doubled). Nothing is lost when an instance exits, is stopped, is killed or restarts (0 of 800 stanzas in each of four runs at 20 a second). The tail: a **silent network cut** of one instance (its network removed with no reset, so the server never sees a close) leaves the dead connection in the server's rotation, so about half of the stanzas the phone sends to avatars are lost, **with no error to the sender**, until the server's TCP stack gives up: 77.7 s and 76.6 s in two runs, 62.6 s with `send_timeout: 3 seconds` on the component listener, 13.1 s (130 of 2000 lost) with `net.ipv4.tcp_retries2=5` on the ejabberd container (one run each of the last two; Docker Desktop's VM, which may differ from a real host). The owner has accepted this. The mitigations are the kernel setting on the server's container (**whether a Kubernetes pod may set it is unverified**: it depends on the cluster's policy) and `send_timeout`; a lease would not help, because the dead connection stays in the server's rotation whatever the lease says. Not measured: what an instance's **own** sends do over a connection that died silently (the bridge writes into a socket that accepts bytes until the stack gives up); the first stage tests it and decides whether the bridge keeps an application-level check (a periodic round trip such as an XEP-0199 ping to the server's domain, which the spike did not try) and reconnects when it fails. The grid-facing half does not depend on this and answers `SaveMessage` whatever the stream's state; an instance whose stream is down returns `false`, so the region's existing offline behaviour applies. Prosody, for the record, refuses a second connection, and a standby retrying every second was refused for the whole 285 s after a silent cut unless `component_conflict_resolve = "kick_old"` is set; that is why it is not the default.
- *The stock server is not a Halcyon service.* ejabberd clusters (**not tried**: the spike ran one node); Prosody does not. The grid keeps working when the XMPP server is down; only the phone feature stops, and the bridge's health endpoints do not depend on it (rule 10).

**Failure behaviour.** A region that cannot be reached: the bridge tells the phone "not delivered" and drops the message (no queue; stage 2's offline store is the queue). The XMPP server down: `SaveMessage` returns `false`, so the region's existing offline behaviour applies (the sender sees "Message not saved" when no upstream stores it). A restarted instance is complete at once (no per-instance state).

**Settings sketch** (`[ImBridge]`, names provisional): `enabled`, `public_url`, `offline_secret_file`, `offline_upstream_url`, `service_avatar_id`, `xmpp_component_domain`, `xmpp_server_host`, `xmpp_component_secret_file`, `xmpp_admin_api_url`, `xmpp_admin_token_file`, `invite_ttl_seconds` (600), `rate_per_minute` (20), `rate_per_day` (300), `shutdown_drain_seconds`. Secrets only from files or the environment, never logged.

**Admin API.** A route group `im` on the bridge's own `[AdminApi]` listener: list links, revoke a link, read a link's state; scopes `im:read` and `im:write`, to be added to ADR 0019's list by that brief. `halcyon-admin` gains `im link list|revoke` in brief 12's style. The brief that builds it states its position as `scaling: shared-state`.

**Libraries.** None to add for Matrix (plain HTTP and JSON). For XMPP, the component stream (a TCP XML stream, the SHA-1 handshake, and routing of `message` and `presence` stanzas) is written by hand on `System.Xml`: it is on the order of a few hundred lines, and every .NET XMPP library found fails a rule (XmppDotNet is GPL-3.0-or-later, SharpXMPP has had no release since 2022, the others were not examined or have a custom licence). The ADR's cost estimate includes that.

### 12.1 Implementer's notes

Facts for whoever writes the component, each **measured** in the spike (a hand-written component in .NET 11 on `System.Xml` and in Python, against ejabberd 26.09 and Prosody 13.0, 2026-11-16) unless it says otherwise. The bridge targets ejabberd; where Prosody differs the note says so, because a stanza that works on one and not the other is a bug to avoid.

**Server side (operator configuration).** One `ejabberd_service` listener **per component domain**, each with `hosts: { avatars.<grid domain>: { password: <secret> } }`, bound to the private network, with `shaper: fast`; leave `check_from` at its default (the component may then send for any local part of its own domain and for no other domain, which is what the bridge needs; `check_from: false` was not tried); set `max_stanza_size` as wanted (a stanza over it is refused with `policy-violation` and the stream is closed; 262144 bytes were tested). The secret comes from a file or the environment and is never logged. With no component connected, a phone's message to an avatar bounces to the phone with a `forbidden` error stanza (ejabberd). `registration_timeout: infinity` (a global option) and `mod_register` with `access: all` and `allow_modules: [mod_invites]` give invite-only registration; a `mod_register` access rule that denies everyone also denies invite redemption. A server started with `REGISTER_ADMIN_PASSWORD` prints that password in its log: do not ship such logs. The component listener has no TLS (neither server offers it); that is why it stays on a private network.

**The handshake.** Open the stream with the default namespace `jabber:component:accept` and `to='<component domain>'` (an XML declaration before it is accepted). The server answers with its own header: `stream:stream` with `id` (a decimal number on ejabberd, a UUID on Prosody), `from`, `xml:lang`, the same default namespace; **no `stream:features`, no TLS, no `version` attribute**. Send `<handshake>` containing the **lowercase** hex SHA-1 of the UTF-8 bytes of `id + secret`; the server answers `<handshake/>`. **ejabberd rejects an upper-case digest** (`not-authorized`, stream closed); Prosody accepts either. A wrong secret gets a `not-authorized` stream error and a closed socket. A non-ASCII secret was not tried (the spec says UTF-8). A component that sends nothing at all stays connected: 65 minutes idle on both servers, no timeout; ejabberd sent not one byte, Prosody sent a space every 840 s. Whether a space or a ping from the component keeps a middlebox's idle timer alive (a balancer or a NAT between the bridge and the server) was not tested. Thirty connect, handshake and close cycles back to back were all accepted: there is no connection rate limit to design around.

**Lowercase everywhere.** The digest is lowercase hex. **ejabberd keeps the case of a local part as sent, Prosody lowercases it**, so an address the bridge builds is lowercase and every address it compares is lowercased first, or an avatar's contact will arrive as `3A1F...@avatars...` on one server and `3a1f...@avatars...` on the other. A UUID or a name-derived local part arrives unchanged.

**No explicit `xmlns` on a stanza.** Stanzas inherit `jabber:component:accept` from the stream header. A stanza written with `xmlns='jabber:client'` is delivered by ejabberd and **bounced by Prosody** (`service-unavailable`); a stanza in any other namespace is bounced (`bad-request`) on ejabberd and closes the stream on Prosody. The header, and nothing after it, carries the namespace.

**Reading in .NET.** Create the `XmlReader` with `ConformanceLevel.Fragment` (the root `stream:stream` never closes), `Async = true` and `DtdProcessing.Prohibit`. **Do not read a stanza with `XNode.ReadFromAsync(reader)` or `XElement.ReadFrom`**: they leave the reader on the node *after* the stanza, so they wait for more bytes before they return, and every stanza is delivered one node late (a complete stanza followed by silence is not delivered until the next stanza or keep-alive arrives). **Use `reader.ReadSubtree()` and `XElement.LoadAsync(subtree, LoadOptions.None, ct)`**: the stanza is delivered the moment its end tag is read and the reader is left on that end tag. The loop that worked:

```csharp
var reader = XmlReader.Create(net, new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Fragment, Async = true, DtdProcessing = DtdProcessing.Prohibit });
while (await reader.ReadAsync()) if (reader.NodeType == XmlNodeType.Element) break;      // skip <?xml ?>, land on stream:stream
var streamId = reader.GetAttribute("id");                                                  // the handshake salt
while (await reader.ReadAsync())
{
    if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 0) break;             // </stream:stream>
    if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1) continue;             // whitespace keep-alive, text
    XElement stanza;
    using (var sub = reader.ReadSubtree()) stanza = await XElement.LoadAsync(sub, LoadOptions.None, ct);
    Handle(stanza);                                                                         // the reader is ON the end tag; the next ReadAsync moves past it
}
```

Also measured: a partial stanza is not delivered early; two stanzas in one segment both arrive; a four-byte character split across two segments is decoded correctly; whitespace between stanzas is skipped; `&amp;` and `&lt;` come out unescaped. **`XmlReader.ReadAsync()` takes no `CancellationToken`**: to stop a read, dispose the socket, and the read then throws `XmlException`, `IOException` or `ObjectDisposedException`. An `XmlException` ("unexpected end of file") is also what a dropped connection looks like, so treat all three as "the stream ended" and reconnect.

**Writing in .NET.** `XmlWriter.Create(net, new XmlWriterSettings { Async = true, OmitXmlDeclaration = true, ConformanceLevel = ConformanceLevel.Fragment, Encoding = new UTF8Encoding(false), CloseOutput = false })`. `WriteStartElementAsync("stream", "stream", ns)` plus the attributes plus `FlushAsync` leaves the start tag **unfinished** (no closing `>`), so the server sees no header: call `WriteStringAsync("")` before the flush to close the tag. Elements written afterwards inherit the namespace with no redundant `xmlns` (what Prosody needs). **Flush after every stanza.** `&` and `<` are escaped. **`XmlWriter` throws `ArgumentException` on a character that is not valid in XML**, such as U+0007 in an in-world IM: remove or replace invalid characters from every body and name before writing, and never let that exception end the stream.

**What arrives unprompted.** `message type='chat'` from the phone with `from='<phone account>@<grid domain>/<resource>'` (a full address) and `xml:lang`, often with chat-state elements (`composing`, XEP-0085) and receipt requests (XEP-0184) inside; `presence type='subscribe'` with the **bare** phone address; directed `presence` with the full address; `iq type='get'` for service discovery (to the domain and to `<local part>@<domain>`), XEP-0199 ping and `vcard-temp`. The servers do not answer for a connected component, so **every `iq get` is answered with a result or `service-unavailable`**. A roster add made by the phone does not reach the component. A presence from a virtual contact reaches a phone that never subscribed (both servers). A message of `type='error'` that comes back for a virtual contact (for example "Messages from strangers are rejected") must not be answered, or two error stanzas will loop.

**The invite, as the server sees it (ejabberd).** `mod_invites` with `access_create_account: configure` (administrators only), `token_expire_seconds: 600`, `landing_page`, and `api_permissions` with one entry for the dedicated account listing only `generate_invite_with_username` (above and section 7). An invite is redeemed without a phone by two iq stanzas in one unauthenticated stream: `<iq type='set' to='<domain>'><preauth xmlns='urn:xmpp:pars:0' token='...'/></iq>`, then a plain XEP-0077 registration of the preselected name; this is what the container test of the first stage uses. A plain registration with no token is refused (`forbidden`). The server's own web registration form is the other path.

### 12.2 As built: stage 1, session A (2026-11-17)

**The process.** `Halcyon.ImBridge` (`OpenSim/Grid/ImBridge/`, "Halcyon.ImBridge" and `[ImBridge]` are working names), port **8011**, internal, never published; settings in [configuration.md](configuration.md);
the image `halcyon-imbridge`; the Compose overlay `deploy/compose/compose.phone.yaml` ([containers.md](containers.md)). Scaling position: `scaling: shared-state`. Every instance connects to the XMPP server as the same
component; the server accepts several connections for one domain and routes each stanza to one of them at random (verified in the spike); a stanza routed to a connection that died silently is lost until the server
notices (up to about 78 s measured, about 13 s with `net.ipv4.tcp_retries2=5` on the server's container); there is no lock and no standby. The grid-facing half is stateless apart from MySQL: any copy answers any `SaveMessage`
and any delivery. State: the `im_links` table, the rate counters (in the grid's shared store when `[SharedStore]` names one, so one bound holds for every copy; otherwise in memory **per copy**, and with several copies the bound is the limit times the number of copies: 12.3), and one
cache, the account state kept for `account_state_cache_seconds` (60), whose bound holds with several copies because it is a lifetime, not an invalidation. SIGTERM turns readiness to 503 first, the drain runs, the listeners stop, and
then the stream is closed cleanly with `</stream:stream>`. **The health endpoints never look at the XMPP server, the database or a region**: an XMPP outage restarts nothing; the stream's state is a log line and
`GET /im/v1/stream` behind the token.

**The region's two URLs.** The regions' `OfflineMessageURL` is `http://<bridge>:8011/offline-hook/<secret>`; the region appends `/SaveMessage/` and `/RetrieveMessages/` and cannot send a header. The host exempts the fixed
prefix `/offline-hook/` from its token for `POST` by a declaration in the bridge's code, and each route checks the secret itself with the host's constant-time comparison **before it reads the body**, marks the connection
authenticated only then, and refuses with the host's own `401` (the same bytes as an unknown path, counted). The secret is 32 or more characters of `A-Z a-z 0-9 - . _ ~`, from the environment or a file, never logged; it is in the
region's configuration and in the request line of any proxy in front of the bridge, so terminate TLS where the logs are yours, and rotate it by changing it in the bridge and in each region. **The wire** (what the region's offline client
writes, captured as test fixtures): `text/xml`, no `Authorization` header, a UTF-8 byte order mark, then the XML `XmlSerializer` writes: `GridInstantMessage` with `fromAgentID`, `fromAgentName`, `toAgentID`, `dialog` (a
number), `fromGroup`, `message`, `imSessionID`, `offline`, `binaryBucket` (base64), `ParentEstateID`, `RegionID`, `timestamp` and a `Position` with `X`, `Y` and `Z` children; `RetrieveMessages` carries `<UUID><Guid>agent id</Guid></UUID>`.
The module reads the answer with `XmlSerializer`: `<boolean>true</boolean>` for `SaveMessage` and an `ArrayOfGridInstantMessage` for `RetrieveMessages`. The bridge reads a body with a reader (no DTD, 64 KiB, strict UTF-8),
field by field, and refuses what is not exactly that with a `400`. `offline_upstream = "none"` answers `true` only for an IM it sent to a phone (so a stream that is down is `false` and the region's own behaviour, "Message not
saved", applies) and an empty list for a retrieval; `legacy` posts the same bytes on to the website toolkit's page and relays its answer (a page that does not answer leaves the bridge answering for itself: `true` only if the phone got
it). The bridge never stores a message body.

**An IM to a phone.** Only a plain text IM (dialog 0, not from a group) for an avatar with an **active** link whose account is not blocked: a chat message to the phone from `first.last@avatars.<domain>` (lowercase, only
`a-z 0-9 . _ -`, the avatar's id when nothing is left), preceded by a presence `available` from that contact the first time this copy sees it. Every other dialog (typing, offers, object IMs, group notices) is not relayed to the
phone and goes on to the upstream. **A phone's message to an avatar:** the sender is the link found by the account in the `from` address (bare, lowercase, on the phone domain; the resource and the case do not matter), nothing in the
stanza body; then the account state (60-second cache), the rate (20 a minute, 300 a day, 5 new recipients an hour, in memory per copy), the recipient, the recipient's `mutelist` (read the way the region reads it), and `get_agent_by_uuid`:
online, a `grid_instant_message` to the region (3 seconds, a second try only if the agent has moved), from the linked avatar with its own name; not online, the phone is told "<name> is not online." and nothing is stored. A message of
`type='error'` is never answered; every `iq get` and `set` is (a ping with a result, the rest `service-unavailable`); a presence is accepted without answer; text over 1,000 bytes is split at spaces into at most four IMs and the rest is dropped
with a notice; a file link or formatting gets one line saying only text crosses. **The recipient's name (H9):** the contact's local part is `first.last`; a name with a dot in a word makes the split ambiguous, so each split at a dot is tried
(at most three) with `get_user_by_name`, one match is used and two different accounts refuse with a notice; a local part that is an avatar's id is looked up by id. Whether any real name in a grid holds a dot was not checked.

**What it reads and writes in MySQL**, on a connection string of its own (never `ISimpleDB`), least privilege: `SELECT` on `mutelist`; `SELECT` on the **view `im_account_state`** (core upgrade 10: `UUID`, `username`, `lastname` and `blocked`, which the database computes exactly as `PasswordVerifier.IsBlocked` does); `SELECT`, `INSERT`, `UPDATE` and `DELETE` on `im_links` (the pairing commands, activation, the sweeps and the operator's revoke write it). **No grant on `users`**: the view runs as the account that ran the upgrade, so the bridge's account holds no grant on password hashes, salts or email addresses, and the bridge reads none of them. **The user server must trust the bridge's address**: its XML-RPC calls are checked against `trustednetworks.txt` in the user
server's configuration directory (defaults `127.0.0.1`, `192.168.`, `10.0.` and a few others, prefix matching; the Compose grid's processes share one network namespace, so the bridge is `127.0.0.1` to the user server); add the
bridge's address there when it is elsewhere (verified in the container test), and a balancer in front of the user server would show the balancer's address instead, which the user-server scaling work addresses. The grid server's region lookup has no check.

**The component stream** (`Xmpp/ComponentStream.cs`) follows section 12.1 to the letter and its traps are pinned by tests against a fake server that speaks what ejabberd speaks (`ComponentStreamTests`: the lowercase digest of a decimal
stream id, a stanza delivered at its end tag, one-byte segments, two stanzas in one segment, a split four-byte character, keep-alives, no explicit namespace, an invalid XML character in a body, a hostile stanza of too much size or depth or
with a DTD, backoff, a ping, `</stream:stream>` on a clean stop). A stanza that cannot be written fails that send, not the stream; an exception from a handler is logged by type and the stream goes on; a stanza over 256 KiB or nested more
than 16 deep ends that connection, never the process. **The application-level ping** (H4): every `ping_interval_seconds` (15) an `iq get` ping goes to the server's own domain and must be answered within `ping_timeout_seconds` (5), or the
connection is dropped and made again; the fake server shows it drops a connection that just stops, and the container test shows ejabberd answers a component's ping to its own domain. **Not measured:** how much of a silent network cut the ping
saves (the bridge's own sends into a socket that still accepts bytes, and the answer to `SaveMessage`, over a connection that has died without a reset): the `docker network disconnect` measurement with and without the ping belongs to
the two-instance test of a later session, and until then the 13 to 78 s figures above are the server's side only. No lock is held across a call to the grid, the database or the stream; a phone's messages are handled one after another per
account so they arrive in order.

**Logs.** Ids, counts and exception **types**; never a message body, a name, a phone handle, an address, a token, the offline secret, the component secret, a password or SQL (a test scans the log of a full flow and of the container run).

### 12.3 As built: stage 1, session B: pairing and identity links (2026-11-17)

**The commands.** An IM of dialog `MessageFromAgent` to the service avatar (`[ImBridge] service_avatar_id`, an ordinary account that never logs in) reaches the bridge as an offline `SaveMessage`; the region stamps the sender's id, so the avatar that asks is the avatar that is
logged in (a caller that holds the offline URL's secret can forge it, as it can forge any IM: the region's `grid_instant_message` is unauthenticated, section 2). The bridge answers `true` at once and handles the command in the background, behind that avatar's earlier commands on
the same copy; it never relays a command to the upstream (the service avatar never logs in, so nothing would read it) and never stores it. The whole message, trimmed and in any case, is the command: **`phone`**, **`unlink`**, **`status`**, **`help`**; anything else (a longer
sentence, an empty message, an IM of another dialog is not a command at all) gets the help text. Every reply is an IM from the service avatar to the sender, short, in English, and never holds a name or the phone account; the link is in the reply to `phone` and nowhere else.

**One row per avatar is the claim.** `im_links.avatarId` is the primary key and `account` is unique, so `phone` is one `INSERT` of a pending row: of two commands at once, from one copy or from two, one inserts and makes the invite and the other reads the row and says "a link was sent less
than ten minutes ago" (an unexpired pending row), "already linked; IM unlink first" (an active one) or that an operator turned phone messaging off for the avatar (a revoked one). A pending row whose invite has run out is replaced by one conditional `DELETE` and a new `INSERT`. The
order of a `phone` command: the invite API must be set up (otherwise "not set up on this grid", no row); the avatar's account must not be blocked (the 60-second cache of section 9, no row, no invite); three commands an hour per avatar; the row; the per-source-address ceiling on invites
(`pairing_flood_per_hour`, 60: counted only for a command that has its row and is about to make an invite, keyed by a hash of what the bridge sees of the caller of `SaveMessage`, which behind a proxy is the proxy); the invite; the reply. If the invite cannot be made, or the reply
cannot be delivered (the sender is no longer online), the row is deleted so the resident can ask again at once; the sweep (below) removes a row that survived a failure.

**The account name** is `a-` and eight characters of lower-case base32 from `RandomNumberGenerator`, chosen by the bridge and checked by it (lower-case letters, digits and hyphens, 64 characters at most, neither first nor last a hyphen) **before** a row is made or the API is called. The
server's answers `"reserved"` and `"Username already taken"` (JSON strings, status 200) mean "draw another" and the row's name is replaced; three tries in all, a malformed name from the generator counts as a try and never leaves the process. The one call is `POST /api/generate_invite_with_username`
with HTTP Basic for the dedicated account (`xmpp_admin_user`, `xmpp_admin_password`) and the body `{"username": ..., "host": ...}`; the answer must be an invite **for exactly that name** (`xmpp:<name>@...`, which refuses the name-less invite an empty name makes), is read to at most 16 KiB, and the
link given to the resident is its `landing_page` when that is an `http` or `https` address, otherwise the `invite_uri`. Nothing of the call is logged but the type of a failure: the token is in the answer and the credential in the request.

**Activation: the first stanza from exactly the invited account** (hypothesis H1, decided against). The brief's first choice was to detect that the invite was redeemed by trying to send the new account a message: ejabberd would store it for a registered account that has never connected and bounce it
for one that does not exist. The bridge does not do that, for a reason that does not depend on how ejabberd answers: a bounce comes back to the component's domain, and with several copies connected each stanza for that domain goes to **one of them at random** (section 12), so the copy that sent the probe
cannot read its answer, and agreeing on one needs state the table has no column for. (H1 itself, what a registered-but-never-connected account does with a message, was **not tested** on a real server.) The fallback the brief names is what is built: the link becomes active at the first **message
or presence** the XMPP server delivers to the component from that exact bare address (`<account>@<phone domain>`, whatever the resource and the case). The row is found by that account and by nothing in the stanza, so a stanza from any other account, an address on another domain, a full address
whose resource looks like another address, a bounce or an `unavailable` presence never reaches it; the server, not the phone, puts the `from` on a stanza. The in-world reply therefore tells the resident to **send any message from the app to the service contact** (`<service avatar id>@<component
domain>`) once the account exists; the activation tells the avatar in-world and the phone in its chat, and a message to any other contact that finishes the link is delivered as well. A pending link can be finished until its invite has run out and two more minutes have passed (`PendingGraceSeconds`);
after that the sweep deletes it and the resident asks again. Activation is one conditional `UPDATE`, so a link goes active once whichever copy sees the stanza, and an avatar whose account is blocked is not activated.

**What it protects, and what it does not.** The phone account was made by the one single-use invite for a name the bridge chose, and the row ties exactly that account to the avatar that asked, in-world, from a session only that avatar's owner has; no stanza, name or id a phone can send changes
which avatar a link belongs to. What it does not stop is the exposure of section 7: whoever reads the pairing IM on the viewer's circuit and redeems the invite first becomes the phone of that avatar, until the resident sees the activation notice (or never receives it) and sends `unlink`.

**`unlink`** deletes the avatar's pending or active row (a revoked row is the operator's and stays) and tells the phone, from the service contact, that the chat is no longer linked. The phone account stays on the XMPP server, can do nothing without a link, and is the operator's to remove
(`ejabberdctl unregister <account> <domain>`); a phone's messages to a contact are ignored once there is no active link, and a message to the service contact on an active link gets one line saying the chat is the link itself. **`status`** says in one line whether the avatar is not linked, has a link
waiting (and about how long it has), is linked (and since which day) or was turned off by an operator.

**Mute and block, both ways.** A phone's message is refused when the recipient muted the sender (the recipient's `mutelist` row for the sender's avatar id, read the way the region reads it; a muted sender is dropped silently, as the region drops one: the phone is told nothing), when the sender's own account is blocked (the view `im_account_state`, which gives the grid's
`PasswordVerifier.IsBlocked` for the account's row, cached for `account_state_cache_seconds`, 60: a block is seen within that bound whatever the number of copies, because it is a lifetime and not an invalidation), and when there is no active link. An IM for a linked avatar is not passed to the
phone when the avatar muted the sender (the region does not send one; the check is a second line) or when the avatar is blocked. The sender's own mute of the recipient is the region's existing behaviour and does not change. **The sweep** revokes the link of an avatar whose account is blocked or gone
(`im_links.state` 2, with the avatar's id in the log and nothing else), a bounded batch of links a pass; it is the ending of the link, not the bound on sending.

**Review fixes (2026-11-17, the fresh-context review of session B).**

- **The bridge's credentials are narrow.** In MySQL: `SELECT` on `im_account_state` and `mutelist`, `SELECT, INSERT, UPDATE, DELETE` on `im_links`, nothing on `users` (above; `ImAccountStateViewTests` proves the view agrees with `PasswordVerifier.IsBlocked` on a table of rows and that an account with only these grants reads the view and is refused the table). **In Valkey, the bridge must connect as a user of its own, never the default user.** The default user can read and write every key, the admin API's tokens (`halcyon:token*`) included, so a bridge that held its password could mint a token. The Compose overlay creates a user `imbridge` limited to the keys `halcyon:imrate:*` and the library's start-up probe keys `halcyon:probe:*` and to `GET SET SETEX PSETEX DEL UNLINK INCR EXPIRE PEXPIRE PEXPIREAT PTTL MGET MULTI EXEC DISCARD PING TIME HELLO ECHO INFO CLIENT ID|SETNAME|SETINFO`
  (`deploy/compose/compose.phone.yaml`; `ImBridgeValkeyAclTests` runs the shared-store library as that user against a real Valkey, and tries to read and write the other namespaces and to run other commands). The library's other start-up probes (`CONFIG GET`, `CLUSTER`, `SUBSCRIBE`, its tie-break key) are refused and show in the server's `ACL LOG`; none stops start-up. A real grid creates the user with its own password (a secret in a `connection_file`) and a connection string `valkey:6379,user=imbridge,password=...`.
- **A muted sender is dropped silently**, in both directions, as the region does: no "Not delivered." that would tell the phone user they were muted. An IM for a linked phone from an avatar the phone's avatar muted is answered as taken and sent nowhere.
- **Limits on what costs a reply or a message.** Every word to the service avatar (`status`, `unlink`, `help`, anything else, `phone` too) counts against `command_rate_per_minute` (20 an avatar); the ones over the limit get no reply (a reply would be the amplifier). An IM for a linked phone counts against `inbound_rate_per_pair_per_minute` (30, one sender to one phone) and `inbound_rate_per_recipient_per_minute` (120, all senders to one phone); the excess is dropped silently and answered as taken, and counted in **one log line a minute** with the number dropped and nothing else. The counters are the shared store's when it is configured, as for the others. Each avatar's commands and each phone's messages wait in a queue of at most **50** behind the one being handled; one more drops the oldest, with one log line for the burst that names the avatar by id (a phone's queue names no handle).
- **The rate-limit race.** A new recipient is counted first and remembered only after a count that was within the limit; nothing is rolled back. Two copies that both find a recipient new both count, so a race can refuse one message that would have fitted and can never let one through that should not.
- **The source-address limit is a coarse backstop.** `pairing_flood_per_hour` counts `phone` commands that reach the invite API per source address of the `SaveMessage` call, which is a region's address, or a proxy's when one stands in front (then it is **one limit for the whole grid**). The limit that bounds one resident is the three `phone` commands an hour **per avatar**; the address limit only keeps any set of avatars from making the XMPP server issue invites without end.
- **Contact addresses are unique and stable.** An ordinary name is `first.last`, lower case. A name with a character the address cannot hold (an e with a diaeresis in 'Zo Ley': the address would read `zo.ley`, the same as for a plain 'Zo Ley') is the avatar's id instead (`<uuid>@avatars...`): the dropped characters cannot be recovered, so only the id can be resolved back to the avatar, and a reply to it goes by id. A name whose address has no single dot (a word that holds a dot, so `a.b.c` has two readings) is `first.last` with `-` and four base32 characters of a hash of the avatar's id. A phone's reply to a contact is resolved by trying the splits of the name and accepting an avatar **only if the bridge would have given exactly that address for it**; an address typed without the hash (`mary.ann.smith`) is accepted when exactly one avatar's name reads that way, and two avatars never share an address.
- **The `im` admin routes need the shared token store on the bridge.** The bridge's admin API validates a token in its own token store: with the default memory store (no `[SharedStore]`), a token made on the user server is unknown here and **every call to `/v1/im` answers 401**. Set `[SharedStore]` for the bridge, the same store the user server uses, and leave `[AdminApi] token_store` at `auto`. The bridge logs a warning at start-up when the admin API is enabled and the store is not set (or `token_store` is `memory`). The same user-and-ACL rule applies to the admin API's use of the store on this process: give it a user that may touch the token keys only if you accept that this process holds them.

**Rate limits** (`rate_per_minute` 20, `rate_per_day` 300, `new_recipients_per_hour` 5, `phone_commands_per_hour` 3, `pairing_flood_per_hour` 60): fixed windows that start at their first count, so a burst across a window's edge can be up to twice the limit; a message refused for the minute is not
counted against the day; a recipient refused as new is not remembered as known. **They are in the grid's shared store when `[SharedStore]` names one** (`halcyon:imrate:<kind>-<id>`, a lifetime on every key, ids that are a phone account, an avatar id or a hash of an address, never an address or a
name), so **one bound holds for every copy**; with none they are in each copy's memory and **the bound is the limit times the number of copies** (two copies: 40 messages a minute for a limit of 20), which is stated here because a grid that runs several copies should have the store. **A counter
that cannot be read refuses** (a store that is down turns the requests that need it into "try again later" and one log line, with the exception's type, every 30 seconds at most): a bound that opens in an outage is no bound. A restart of the store forgets the counts, which can let one window of
requests through.

**The sweeps** run on every copy every `sweep_interval_seconds` (60), after a random first wait. They are idempotent, so that no copy needs to know about another (AGENTS.md rule 13): an expired pending row is removed by one `DELETE ... WHERE state = 0 AND inviteExpiresAt < now - 120`, a
blocked link is revoked by `UPDATE ... WHERE state IN (0, 1)` whose affected count says which copy changed it. A failed pass is one log line with the exception's type.

**The operator's routes** (`im` group, `docs/admin-api.md`): `GET /v1/im/links`, `GET /v1/im/links/{avatarId}` (`im:read`) and `DELETE /v1/im/links/{avatarId}` (`im:write`, revokes: the row stays so the account name is not reused, the phone account is left on the XMPP server, the phone is told nothing).
They are served on the bridge's own `[AdminApi]` listener, which the environment turns on for it (`HALCYON__ADMINAPI__ENABLED=true`). **No route creates a link.** `halcyon-admin im link list|revoke` is brief 12's style and is not built.

**What it did not test.** The activation was tested with scripted stanzas and a fake XMPP server and, for two copies, against real MySQL; **a real phone app was not used** (H12): that Conversations or Monal opens the invite, and that a resident can find the service contact in the app to send the finishing message, is the checklist of 14.1. The
real-region round trip of a pairing (an avatar's IM reaching `SaveMessage`, the reply reaching the viewer) is stage 2 item 4.

## 13. Operator cost

A grid that turns the feature on runs one more stock server and one more small service:

| | ejabberd (default) | Prosody | Synapse (for comparison) |
| --- | --- | --- | --- |
| Processes | 1 | 1 | 1 (plus PostgreSQL; plus MAS if Element X needs it) |
| Database | the grid's MySQL | SQL (MySQL) or its own files | PostgreSQL |
| Memory | **about 140 MiB** resident and 118 threads, the same idle or with 100 accounts and 20 connected; 3.7 s to a first login; 89 MB image (measured in the spike with Mnesia, **not MySQL**; TLS, push and the bridge not included) | **about 12 MiB**, 3 processes (same conditions); 176 MB image | the documentation asks for 1 GB for large rooms |
| Scheduled jobs | the offline-queue cleanup (`ejabberdctl delete_old_messages 14`, from cron or a small sidecar) | the core offline module has no age limit; a periodic job or a community module would be needed (unverified) | |
| Certificates | built-in ACME, or the proxy's | external tooling | external |
| Public ports | 5222 (clients), 443 or 5443 for the invite page and HTTP API behind a proxy | the same | 443 or 8448 |
| Halcyon adds | the bridge; Compose and chart entries | the same | the same |

A grid that does not enable the feature runs nothing new.

## 14. Risks and what could not be verified

Risks (items 1 to 3 were the spike's; their state after it is shown):

1. **Component scaling** (section 12): the spike retired the single-stream worry (ejabberd accepts several connections). What remains is the **silent network cut**: a cut-off instance's connection stays in the server's rotation and about half of the phone-to-avatar stanzas are lost, with no error to the sender, for up to about 78 s (about 13 s with `net.ipv4.tcp_retries2=5` on the server's container). The owner accepted it. Whether a Kubernetes pod may set that kernel setting is **unverified**; what the bridge's own sends do over a silently dead connection is **unmeasured**.
2. **Invite provisioning over HTTP**: retired for ejabberd (section 7: Basic credential, one permitted command, measured). It stands for Prosody, which has no maintained route. `mod_invites` is ten months old with bugfix releases in 26.02 to 26.07; the exact 600 s expiry boundary and the flow on MySQL were not tested. The invite's landing page depends on a proxy that forwards with the server's own `Host`.
3. **Refusing local-to-local messages** (section 9): retired; it needs the `access` rule and a server restart when the option changes. Without the filter the exposure is small (above).
4. **The offline module's contract as a seam.** The bridge relies on `GridInstantMessage` XML and the two paths. A change to the module would break the bridge; a canary test pins it (`OfflineMessagesTests` already does for the schema and the website toolkit).
5. **The `SaveMessage` secret in a URL** is weaker than a header. It appears in region logs if the module logs the URL on failure (not checked), and anyone who learns it can forge IMs to a phone. It is an internal path, and a region-side header is a small change if the owner wants it.
6. **The unauthenticated region endpoint** lets anything on the network forge an IM from any avatar; the bridge adds a second legitimate sender and no new hole, but it makes the hole more valuable (a forged IM can reach a phone). The fix is a grid-wide one and is not this feature's.
7. **UDP pairing exposure** (section 7).
8. **Push** is not self-hostable on iOS and, for the Play build, on Android (section 10); this is a statement to the residents, not a defect.
9. **XEP-0357's status** is Deferred on its page; the implementations are current. If a client drops it, the bridge is unaffected.
10. **Presence accuracy** depends on the messaging server's known issues.
11. **Renamed avatars** orphan a contact.
12. **Two tools' interplay**: a grid running the website toolkit's offline page keeps working through the relay; a grid with neither toolkit nor store has the bridge answering `true` only for phone deliveries.

13. **The password is not the resident's choice on every app** (Conversations generates one; section 5.2). A resident who wants a password they know uses the invite's web form or reads it from the app's account details.
14. **The offline-queue age limit depends on a scheduled job** the operator must run (section 8).

Not verified, after the spike: that Conversations, Monal and the others handle an invite link end to end (section 14.1); behaviour with the server on MySQL, with TLS and certificates, and in an ejabberd cluster; whether a Kubernetes pod may set `net.ipv4.tcp_retries2`; the bridge's own sends over a silently dead connection; `check_from: false`; a non-ASCII component secret; whether a component's space or ping keeps a middlebox's idle timer alive; that the Conversations push service sends no sender or body by default; the push module's configuration; whether Tuwunel works with Element X; whether Element X accepts password login without MAS; the licences of Continuwuity, Element X, ntfy, Sygnal, slidge and Ergo; any behaviour on a real viewer (the reads of this note's sections 2 to 4 are of source code, not of a run). **Verified by the spike (ran):** two simultaneous component connections on ejabberd (and their refusal on Prosody), HTTP invite creation on ejabberd, the local-to-local refusal, and the memory use of both servers without MySQL.

### 14.1 Checklist for real phones

**Nothing about Conversations or Monal was run:** no phone was available, and every statement above about them is from their documentation or source. A person with a phone should do these before the feature is announced, against a test grid with a public (ACME) certificate on the phone-facing listener, and write the result down.

1. Open the invite's landing page on the phone's browser and on a desktop; scan its barcode. Do the Conversations and Monal "Activate" buttons open the app?
2. Conversations: does tapping the `xmpp:<user>@<host>?register;preauth=<token>` link create the account `a-<random>@<host>` with the preselected name and no further prompt? Where does it show the generated password (account details), and can the resident change it?
3. Monal: does the same link open the registration view with host, name and token filled in, and does it create the account with the password the resident types?
4. Does a second invite (another grid, another host) add a second account in each app?
5. With a public certificate (ACME), does each app connect with no warning? With a private CA, what does each do?
6. Send a text from the phone to a virtual contact and receive an answer. Does the app show the unknown contact and its messages? Does a contact that sends `presence unavailable` (or nothing) appear offline without errors? What does the phone show when the bridge bounces (`remote-server-timeout`, `Access denied by service policy`, `forbidden` when no component is connected)?
7. With the app closed and no push gateway, how long until a message is shown on reopening (the offline queue)? What does a phone show for a message the server refused as a stranger's?
8. What happens when the invite is opened a second time, or after ten minutes?
9. Does the app send a roster add, receipt requests or chat states to the component, and does the bridge's handling of them (section 12.1) leave no error on the phone?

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
5. Server retention defaults: archive off and offline queue 14 days, no file upload. Agreed? *(Answered yes; the spike added that the 14 days is a scheduled `ejabberdctl delete_old_messages 14`, not a server option, section 8.)*
6. If the spike shows only one component connection per domain, is "shared-state, with one stream holder and standbys" an acceptable reading of ADR 0032? *(Moot: ejabberd accepts several connections, so every instance connects. The question became whether the silent-partition tail of section 12 is acceptable; the owner answered yes on 2026-11-16, with the kernel-setting mitigation.)*
7. Is group IM to the phone (a region change, stage 3) wanted at all, or are one-to-one IMs enough?
8. Does a grid you run have an age or other restriction that should stop a phone link? Nothing in the schema read here carries one.

## 17. Sources and how they were read

Repository, read at `9e8101e0`: `OpenSim/Region/CoreModules/Avatar/InstantMessage/` (`InstantMessageModule.cs`, `MessageTransferModule.cs`, `OfflineMessageModule.cs`, `MuteListModule.cs`), `OpenSim/Region/OptionalModules/Avatar/FlexiGroups/XmlRpcGroupsMessaging.cs`, `OpenSim/Grid/MessagingServer/`, `OpenSim/Framework/Security/PasswordVerifier.cs`, `database/halcyon-core-base.sql` (`agents`, `mutelist`, `offlines`, `userfriends`, `users`), ADRs 0019, 0020, 0029, 0031, 0032, `docs/scaling.md`, `docs/architecture.md`, `docs/configuration.md`, AGENTS.md.

Web, read 2026-11-16: the GitHub REST API for element-hq/synapse, dendrite, matrix-authentication-service, element-x-android and element-x-ios (issues and releases), matrix-construct/tuwunel, processone/ejabberd, monal-im/Monal, mautrix/go, binwiederhier/ntfy, element-hq/sygnal, ergochat/ergo; the Codeberg API for Conversations; the Forgejo API for Continuwuity; the NuGet registration API for XmppDotNet, SharpXMPP and Waher.Networking.XMPP; blog.prosody.im and prosody.im release pages; the `COPYING` files of ejabberd and Prosody; docs.ejabberd.im (authentication, `mod_invites`, `mod_mam`); the Matrix specification (application-service API and push gateway API, v1.19); XEP-0114 and XEP-0357 on xmpp.org; element-hq/dendrite and matrix-construct/tuwunel READMEs; Synapse's installation documentation; conversations.im, monal-im.org, unifiedpush.org (gateway page); web searches on Element X sign-in and multi-account, bridges to Second Life-compatible worlds, XMPP component connections, Prosody 13, ejabberd 26 releases and slidge.
