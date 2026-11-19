# 0033. Halcyon is a complete grid without the website toolkit

- Status: Accepted 2026-11-16 (the owner, with one change: one process per responsibility, see point 4 below)
- Date: 2026-11-16
- Direction from: the owner, 2026-11-16 (the goal in the Context); the decisions below are proposals
- Refines: 0018 (point 4's open question about which setup features Halcyon should own), 0020 (accounts, regions, bootstrap), 0029 (a new grid-side process), 0032 (every grid-side service scales)
- Reserved numbers: 0030 stays reserved for handoff brief 31. Brief 34 expected 0033 for its shared-store record; if this record is accepted as 0033, that one is 0034.

## Context

ADR 0017 recorded how the website toolkit most grids use is wired into Halcyon: it writes the grid database, serves region definitions
over HTTP, serves the pages and helper URLs viewers are pointed at, and stores offline messages. ADR 0018 turned the compatibility
contract into canary tests and left one question open: which of the features the toolkit supplies Halcyon should supply itself.

On 2026-11-16 the owner answered: Halcyon should have all the features an operating grid needs, without depending on the toolkit
for them, though the features need not be as powerful as the toolkit's. Two examples: basic group support, and offline messages
stored with a time to live and played back when the user next logs in. Email and SMS can be skipped in favour of an
instant-messaging bridge, which is being researched separately and is not decided here.

[docs/grid-features.md](../grid-features.md) is the audit that follows from it: 54 features a grid and its residents rely on, each
placed by what the code and the toolkit's sources show (19 complete in Halcyon, 18 partial, 12 provided only by the toolkit, 5 by
nobody). The findings that shape this record:

- The toolkit reaches Halcyon through a short list of URL settings and shared tables. Three of the settings the setup guide fills
  in are read by no Halcyon code (`MuteListURL`, `[Economy] CurrencyServer` and `LandServer`).
- What is missing is mostly HTTP-facing and grid-wide (offline messages, the economy helper URLs, the grid's pages, map tiles, abuse
  reports), plus operator actions that the admin API of ADR 0019 and 0020 already plans (accounts, regions, estates, events).
  The in-world features that must answer over the viewer's UDP circuit (groups, mute lists, profiles, search, land, estates, the
  ledger) are in the simulator and mostly complete.
- Offline messages show the cost of leaving a feature to the toolkit: the toolkit's page deletes an agent's whole queue after it
  writes the reply, caps a queue at 51, expires nothing, accepts any caller, and one bare `&` in one stored message loses the
  queue (grid-features.md, "Offline messages"; brief 33's review).

## Decision

1. **Halcyon is a complete grid without the toolkit.** A grid with no website must be able to do everything in point 2 with Halcyon's
   own processes, configuration and admin interface. The test is the one in point 2, not a promise of parity: a feature is as good
   as the owner's description ("basic"), and a grid that wants more hosts it elsewhere (point 3).

2. **The baseline: the minimum a grid has.** Each item is a row or rows of grid-features.md.
   1. *Accounts.* Created, disabled and re-enabled, and their passwords reset, by an operator through the admin API and its
      command line (rows 1, 3, 5); a start region, a home region, a default group and a starter folder applied to every new account
      (row 7); a terms page (row 9); optionally self-registration with an invite code and no email (row 2).
   2. *The login screen.* Message of the day kept in MySQL, the grid info, a splash, about, help and terms pages, a status page and a
      destination list, served by Halcyon (rows 43 to 46, 24).
   3. *Friends, instant messages and offline messages.* Friends and online messages as now (rows 10, 12). **Offline messages stored
      with a time to live per message and a cap per recipient, replayed in order at the next login, deleted only after delivery
      is confirmed, group invitations and notices and friend offers included** (rows 11, 13).
   4. *Groups.* Create, roles, membership, invitations, notices, group chat and group-owned land, working on a fresh grid with no
      extra database and no placeholder settings (rows 14 to 16). Group money is not in the baseline (row 17).
   5. *Mute lists, profiles, picks, classifieds, search.* As now (rows 18 to 22). Events: read as now, created and removed by an
      operator through the API, with the notification handlers present (row 23).
   6. *Land, estates, regions.* As now, plus an operator call that puts a region in an estate and the region definitions of brief 11
      (rows 27 to 34).
   7. *Economy.* The ledger as now (row 35), an operator grant and a stipend, and the two helper URLs the viewer calls so the buy-land
      dialog works (rows 36, 37); a history for the operator (row 38). No real-money purchase, no cash-out.
   8. *Maps.* Map blocks as now, and world map tiles (rows 25, 26).
   9. *Moderation.* Abuse reports recorded and listed (row 52); the account controls of 1; the existing kick, freeze, eject and ban tools.
   10. *Operations.* The admin API (brief 10 to 12), announcements to online agents (row 47), and a backup guide (row 51).

   Not in the baseline, on purpose: email and SMS (replaced by the instant-message bridge; rows 4, 48, 49 stay open until it exists),
   voice (ADR 0023), partners, group money, land auctions, the store-delivery web service, and anything that takes real money.

3. **The toolkit stays optional, and what it uses keeps working.** None of the above may require it, and none of it may refuse to run
   beside it.
   - Every URL setting that points at a toolkit page keeps being read and keeps its meaning (`OfflineMessageURL`, `[GridInfo]`
     keys, `MapImageServerURI`, `DestinationGuideURI`, `region_info_source = "webserver"`). Where Halcyon now has its own service the
     setting for it is a different key, and a grid that sets both is told which two conflict at start-up and the module does not run.
     A grid chooses per feature.
   - The database stays additive (ADR 0018 point 2): new columns have defaults, widened columns widen only, new tables are new. A
     table the toolkit writes changes only by a numbered `hc-database --upgrade` script, with the schema canary updated on purpose,
     a line in `docs/upgrading.md`, and the toolkit's own statements run against the new table in a test.
   - The protocol Halcyon speaks to the toolkit's page (for offline messages, the two POSTs and their XML) is added to the
     canaries. A change to it is a deliberate break with an ADR line and a release note.
   - Halcyon never reads the toolkit's own database or pages, and does not copy its behaviour where the toolkit's behaviour is a
     defect (an agent's queue deleted before delivery is confirmed, an unauthenticated store call). Where staying on the toolkit
     keeps a defect, the upgrade guide says so and offers an opt-in mitigation.

4. **How each baseline feature is provided.** Three homes, chosen by ADR 0029's two tests (the viewer reaches it by a capability or
   HTTP URL and not only by the UDP circuit; the data is grid or asset data, not the scene):
   - **In the simulator**, as a region module with its data in MySQL, for what a viewer asks over UDP or a region capability and the
     region must answer: groups, mute lists, profiles, picks, classifieds, search, land, estates, the ledger, the abuse report
     handler (a thin relay to the grid services process). These are regions, which ADR 0032 exempts; their shared state is already
     MySQL, and a module reads the core database and not a connection string the operator has to invent.
   - **In grid-side services, one process per responsibility** (owner's decision, 2026-11-16: the single-responsibility principle,
     for ease of maintenance). The HTTP-facing, grid-wide features each get a process of their own: offline messages; the economy
     helper URLs; the grid's pages and status; world map tiles; abuse report storage; and later the self-registration page. The
     names are the owner's (working names `Halcyon.OfflineMessages`, `Halcyon.GridPages` and so on; there is no `Halcyon.GridServices`
     umbrella). This follows what the grid already does (a process each for the user server, the grid server, the messaging
     server, the inventory service and Aperture) and ADR 0029 point 4 (a new grid-side service gets a process of its own), and it
     lets each one scale, deploy and fail on its own under ADR 0032. To keep a process cheap to add and to keep them alike, a small
     shared library (working name `Halcyon.ServiceHost`) carries what every one of them repeats: the ADR 0028 health endpoints and
     the SIGTERM drain, TOML and environment configuration, the shared store connection of ADR 0032 (brief 34), the region token,
     logging without secrets, and the contract-test scaffolding. The first brief writes that library with the first service. A small
     operator is not asked to run them one by one: the Compose files, `grid init` (brief 12) and the images start the usual set
     together, and a grid turns a feature off by not starting its process. Each service follows ADR 0029 point 5 (a versioned wire
     format that is a contract from its first release, a contract test, TOML configuration, a Compose entry in the same change,
     regions registering with a shared token, no lock held across a network call, a timeout on every call) and ADR 0032 (any copy
     answers any call, state in MySQL or the shared store, jobs that run once say how, caches carry a bound that holds across
     copies). One copy of each is enough for a small grid.
   - **In the admin API** (`/v1`, ADR 0019), for what an operator does: accounts, estates, regions, events, economy grants,
     announcements, abuse reports. The API's route groups are served by the process that owns the data, as ADR 0020 says. The command
     line (`halcyon-admin`) is its client.

   Every module states its scaling position (`stateless`, `shared-state`, or `per-instance with fan-out`). The expected position of
   the modules is `shared-state` with MySQL as the store; the shared store of ADR 0019 and brief 34 is used only where counters need
   it (throttles), and a module must work without it.

5. **Storage and limits.** A feature's data is MySQL tables created or changed by numbered upgrade scripts (the next free number when
   the brief runs). Anything that accumulates has a time to live set per row when it is written and a cap per owner, both settings
   with stated defaults; reads ignore an expired row, so correctness never depends on a purge, and a purge is idempotent so every
   copy may run it. Limits against abuse are enforced by counting rows, so they are the same across copies.

6. **Configuration.** A baseline feature works with no URL set. A URL setting is for hosting a feature elsewhere (the toolkit, or
   anything else). Defaults are real defaults, not placeholders (`SERVER`, `DATABASE`), and a setting that is needed and missing is
   reported once, at start-up, by name.

7. **Order of work.** Smallest dependency first, and the owner's examples first:
   1. The grid services process with the offline message service.
   2. Groups that work out of the box.
   3. The grid's pages, status and destinations.
   4. Account set-up defaults (after brief 11).
   5. The economy baseline.
   6. World map tiles.
   7. Abuse reports and a moderation queue.
   8. Events and announcements.
   9. Self-registration with invite codes.
   10. A backup guide.

   The briefs for these are proposed in grid-features.md ("Proposed briefs"); the first three are recommended. Briefs 10 to 12
   (the admin API, accounts and regions, `halcyon-admin`) are prerequisites of several and are not changed by this record.

## What this does not decide

- The name of the grid services process, and whether a grid that wants a module to scale on its own may run a second process with only
  that module on (it may; the modules are written so that it can).
- The design of the instant-message bridge, or of any other replacement for email.
- The money model beyond the baseline (group money, a real-money purchase), the map tile design, and the details of each module:
  each brief settles its own and an ADR of its own where someone will later ask "why".
- Whether the in-world features that read MySQL from every region (groups, search, the ledger) should one day move into the grid
  services process. They pass ADR 0029's tests only partly (the viewer asks over UDP), so they stay in the region until a goal
  says otherwise.

## Consequences

- A grid operator can run Halcyon with no website. The toolkit remains a front end some operators prefer, and every setting it
  uses keeps working. Its cost to Halcyon is the canary list, which grows by one protocol.
- Halcyon takes on the support burden for these features, and for their data (offline messages are private content stored by Halcyon).
  Time to live, caps and purge jobs are part of each feature, and so is documentation of what is kept and for how long.
- The grid has one more process in its smallest layout once the first brief lands. ADR 0028 keeps that cheap (an image, health
  endpoints, a Compose entry); the cost of two copies behind a balancer is the cost ADR 0032 already accepts.
- The offline message service ends the toolkit page's loss of a queue for grids that switch; for grids that stay, the defect is
  documented and has an opt-in mitigation, not a silent one.
- Rows 4, 48 and 49 (self-service password reset, `llEmail`, email of offline messages) stay open until the instant-message
  bridge exists; nothing in the baseline waits for it.
- Several baseline items depend on briefs 10 to 12 and 35, which are in progress or not started; the order in point 7 takes that into
  account and the first three do not wait for them.

## Evidence

- [docs/grid-features.md](../grid-features.md): the audit, its method, and what it could not verify.
- The toolkit, version 0.9.7, downloaded and read 2026-11-16: `offline.aspx.vb` (lines 201, 225, 445: the `<` replacement, the cap of
  51, the delete after the reply), `Register.aspx.vb`, `LandTool.aspx.vb`, `map.aspx.vb`, `Administration/` and `App_Code/MMWebService.vb`,
  the setup guide's `[Messaging]`, `[Economy]` and `[GridInfo]` sections, and the page list (no `mute.aspx`; nothing writes `events`).
- Code read: `RegionModuleCatalog.cs`; `OfflineMessageModule.cs`, `MessageTransferModule.cs`, `SynchronousRestObjectRequester.cs`;
  `AvatarCurrency.cs`; `FlexiGroupsModule.cs`, `NativeGroupDataProvider.cs`, `ProviderFactory.cs`; `AvatarSearchModule.cs`,
  `OpenProfile.cs`, `MuteListModule.cs`; `UserServerCommandModule.cs`, `UserProfileManager.AddUser`, `GridInfoService.cs`,
  `LoginResponse.cs`; `MySQLEstateData.cs`; `LLClientView.cs` (the commented-out `UserReport`); `database/halcyon-core-base.sql`
  (`offlines`: no key, `fromAgentName varchar(36)`, `utf8`); `tests/Halcyon.ViewerTests/capability-names.txt`.
- ADR 0017, 0018 (the toolkit and the canaries), 0019, 0020 (the admin API and first-party setup), 0021, 0023 (voice), 0028, 0029 (the
  two tests and the rules for a new service), 0031, 0032 (scaling); ADR 0007 (map tiles); [scaling.md](../scaling.md),
  [compatibility.md](../compatibility.md).
- Handoff briefs 09 (canaries), 10 to 12 (admin API, accounts, `halcyon-admin`), 20 (`ReadOfflineMsgs`), 33 (offline buckets and its
  review, which put the question of a built-in offline service to the owner), 34 and 35 (the shared store, the scalable user server).

## Note, 2026-11-16 (brief 42)

The lines above that describe `offlines` and the other text columns as `utf8` describe the dump as it was read. Core upgrade 5 (brief 42, ADR 0035) made `offlines.offlineMessage` and `fromAgentName`, and the other columns that hold a resident's text, `utf8mb4` with `utf8mb4_unicode_520_ci`; the offline service's script therefore only widens `fromAgentName`, restating the character set and collation.

## Note, 2026-11-18 (names final)

The owner declared the names final: `Halcyon.OfflineMessages` (and its `[OfflineMessages]` section and image) and `Halcyon.ServiceHost` are no longer working names, and neither is `Halcyon.GridPages`. The decision text above is left as written. (`Halcyon.ImBridge` stays a working name: the bridge is shelved and experimental.)
