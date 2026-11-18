# Grid features: what Halcyon provides, what the website toolkit provides, and what nobody provides

For the owner to review, with [ADR 0033](adr/0033-halcyon-is-a-complete-grid-without-the-website-toolkit.md) (Proposed).
Written 2026-11-16 against branch `modernize/dotnet11` (9e8101e0). No product code was changed.

The owner's direction (2026-11-16): Halcyon should have all the features an operating grid needs, without depending on
the website toolkit for them. The features need not be as powerful as the toolkit's. Examples: basic group support; offline
messages stored with a time to live and played back when the user next logs in. Email and SMS can be skipped in favour of an
instant-messaging bridge, which another session is researching and which this page does not cover beyond a pointer.

## How this was done

- **The simulator and the grid servers** were read, not run: the module catalog (`src/Halcyon/Startup/RegionModuleCatalog.cs`),
  the modules named in the tables below, the three grid servers, the inventory service, the schema dumps in `database/`, and
  the settings reference ([configuration.md](configuration.md)). No grid was started and no viewer was used for this page, so
  "Complete" means "the code is there, is on the path a viewer takes, and what the repository's tests and reports say agrees",
  not "walked in a viewer". Where a row says "not tried in a viewer" it depends on what a viewer does with a missing URL.
- **The toolkit** (version 0.9.7, the version ADR 0017 was written from) was downloaded again on 2026-11-16 into the
  scratchpad and read, not run: its 84 page and library files, its setup guide (`HalcyonGridSetup.txt`) and operations
  manual. What it does with each Halcyon seam is quoted below with the file it was read in. A newer version may differ.
- **Status vocabulary.** *Complete in Halcyon*: nothing needs the toolkit and nothing important is missing at the level the
  owner asked for. *Partial*: some of it is in Halcyon; the row says what is missing. *Toolkit only*: the toolkit supplies it
  (through a URL setting or by writing the shared tables), Halcyon does not. *Absent*: neither supplies it.
- **Sizes** are those of [scaling.md](scaling.md): **S** about a day, **M** two to four days, **L** a week or more, each with
  its tests. **Dependencies** use these names: *admin API* is brief 10's `/v1` API; *shared store* is brief 34's store; *scaling
  rule* is [ADR 0032](adr/0032-grid-services-scale-horizontally.md) (every grid-side service runs as several copies, and the
  brief states its "scaling position"); *grid services process* in the briefs below now means the process that owns that one feature: the owner decided
  (2026-11-16) on one process per responsibility, not one umbrella process, with a shared service host library written by
  the first brief (see ADR 0033). Names are provisional; where a brief says `Halcyon.GridServices`, read the feature's own process.

## What the toolkit supplies to a Halcyon grid today

A grid that runs the toolkit wires it in through URLs and shared tables. This is the whole seam, as read in its setup guide
and sources. The first column is the Halcyon setting or table; "read by Halcyon" says whether Halcyon code does anything with it.

| Seam | Toolkit side | Read by Halcyon |
| --- | --- | --- |
| `[Messaging] OfflineMessageURL` | `offline.aspx` stores and returns offline messages in the `offlines` table; also emails them when the resident asked (`userpreferences.recv_ims_via_email`, SMTP settings in the toolkit's own `control` table) | yes (`OfflineMessageModule`) |
| `[Messaging] MuteListURL` | the guide points it at `mute.aspx`, which the toolkit does not contain | **no**: read by no code; mute lists are in the `mutelist` table (`MuteListModule`) |
| `[GridInfo] economy` | the base URL for the viewer's economy calls; `LandTool.aspx` answers the land-purchase pre-flight (`preflightBuyLandPrep`) and needs a rewrite from the `landtool.php` name the viewer hard-codes | passed on to viewers as `currency-base-uri` (`SimulatorFeaturesModule`) |
| `[Economy] CurrencyServer`, `LandServer` | `currency.aspx`, `LandTool.aspx` | **no**: read by no code ([configuration.md](configuration.md), "The sample and the code") |
| `[GridInfo] welcome`, `about`, `register`, `help`, `password` | `Viewer.aspx`, `Default.aspx`, `Register.aspx`, `FAQ.aspx`, `ResetPass.aspx` | passed on to viewers (every `[GridInfo]` key is sent, `GridInfoService`) |
| `[SimulatorFeatures] MapImageServerURI`, UserServer `map_server_uri` | `map.aspx` serves `map-<zoom>-<x>-<y>-objects.jpg` files from a folder; it makes none (its header says the tiles come from a separate tile program) | passed on to viewers |
| `[SimulatorFeatures] SearchServerURI`, `DestinationGuideURI` | not set by the setup guide | passed on to viewers |
| `[Startup] region_info_source = "webserver"`, `regionload_webserver_url` | `RegXML.aspx` builds each region's definition from its `regionxml` table | yes (`RegionLoaderWebServer`, a canary) |
| The grid database, 22 tables ([compatibility.md](compatibility.md)) | writes `users`, `agents`, `osagent`, `userpreferences`, `inventoryfolders`, `inventoryitems`, `osgroupmembership`, `osgrouprolemembership`, `offlines`; reads many more | yes: the schema canary |
| The toolkit's own database (`mysite`: `control`, `pagemaster`, `pagedetail`, `usereconomy`, `accountbal`, `serverhosts`, `regionxml`) | accounts' money mirror, page content, server inventory, region definitions | **no**: Halcyon never reads it |
| `MMWebService.asmx` | a store-delivery web service (create a folder in a buyer's inventory, load items) for a separate marketplace | no |

What it does for residents and operators, by page (from the file names and headers): registration with an avatar pick
(`Register.aspx`), logon, password reset and account pages (`ResetPass`, `ConfirmReset`, `Account`), partner confirmation
(`ConfirmPartner`), buying and selling the grid currency through a payment provider (`Buy`, `IPN`, `Sell`, `Banking`,
`Gambling`, `TransHist`), estate and region management (`Estate`, `EstateForm`, `Administration/GridManager`), a places page,
the terms of service (`TOS`), the viewer splash (`Viewer`), and a large administration area (users, economy, accounting,
estates, regions, servers, page content, OAR clean-up).

## The features, and who provides each

54 features. Counts: **19 Complete in Halcyon, 18 Partial, 12 Toolkit only, 5 Absent.**
"Today" names the module or file, the setting, or the table. Evidence is by reading unless it says otherwise.

### Accounts and identity

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 1 | Account creation by an operator | Partial | User server console `create user` and `ensure user` (`UserServerCommandModule`) call `UserProfileManager.AddUser`: the `users` row (Argon2id, ADR 0021), the starting inventory folders (`InventorySkeleton`). The admin API creates an account the same way (`POST /v1/users`, [admin-api.md](admin-api.md#accounts-through-the-api)); no web |
| 2 | Self-registration (a web form, email confirmation) | Toolkit only | `Register.aspx`: name, password, email, avatar pick, terms pop-up, two preferences |
| 3 | Passwords: storage, login check, operator reset | Complete | `UserProfileManager.AuthenticatePassword`, `reset user password`; ADR 0021 |
| 4 | Password reset by the resident | Toolkit only | `ResetPass.aspx` and `ConfirmReset.aspx` (an emailed link) |
| 5 | Block, unblock and delete an account | Partial | The admin API blocks, unblocks and soft-deletes an account and revokes its tokens (`POST /v1/users/{id}/block`, `unblock`, `DELETE`; the same two markers the toolkit writes, [admin-api.md](admin-api.md#accounts-through-the-api)); no web page. Halcyon refuses a blocked account at login (`PasswordVerifier.IsBlocked`) |
| 6 | Avatar names and display names | Partial | First and last names complete; `GetDisplayNames`/`SetDisplayName` not offered (brief 20) |
| 7 | Starting avatar, home and start region, default group | Partial | Halcyon: a default appearance (`AvatarAppearance`), start region X and Y given at creation, home fixed at (128, 128, 100). Toolkit: copies a chosen avatar's items from a library account into the new inventory and sets the welcome region, home region and a default group (`Register.aspx`) |
| 8 | Login, sessions, login level | Complete | `LoginService`, `UserLoginService`; `login level`, `login enable/disable`, `logoff-user`. Per-account throttling is brief 30 |
| 9 | Terms of service | Partial | The grid pages process serves a terms page (a file, else a placeholder that says it is one) and `get_grid_info` carries `tos` ([grid-pages.md](grid-pages.md), brief 39); the toolkit's `TOS.aspx` still works. No acceptance is recorded anywhere, and no login waits for one |

### Friends, messages and groups

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 10 | Friends: list, rights, calling cards, online status | Complete | `FriendsModule`, `FriendPermissionsModule`, `UserServerFriendsModule`, `userfriends`; presence through the messaging server |
| 11 | Friend offers, answers and calling cards for an agent who is offline | Partial | An offer or answer is an instant message; when the target is offline it is stored only if row 13 works. The friendship itself is stored when it is accepted |
| 12 | Instant messages to an online agent | Complete | `InstantMessageModule`, `MessageTransferModule` (looks the agent up in the user server, then calls the region that has them) |
| 13 | Offline instant messages | Toolkit only | `OfflineMessageModule` posts to `[Messaging] OfflineMessageURL`; nothing in this repository serves it. See "Offline messages" below |
| 14 | Groups: create, roles, membership, invitations, notices, profile, search | Complete | `FlexiGroupsModule` with `NativeGroupDataProvider` (the `osgroup*` and `osrole` tables, written by every simulator directly). **No setting is needed since brief 38**: no `[Groups]` section means groups on, in the core database; an unreachable group database stops the region with one line, and after start-up is an Error line and an alert, not silence. Run with two simulator processes by `GroupTests` (create, invite and accept, notice with and without an item, roles and powers, eject); 26 handlers audited against the viewer's meaning of each power, the checks and their bounds in [groups.md](groups.md). Invitations expire (`InviteTtlDays`, 90); the notice list is for members; roles are pushed to the members in the process. Not done: group money (row 17), a default group for a new account (row 7) |
| 15 | Group chat | Partial | `XmlRpcGroupsMessaging`: sessions tracked in memory in each simulator process, each member reached through the message transfer module. **Run with members in two processes (brief 38)**: delivery both ways, a dropped session, a member without `JoinChat`, an offline member not tried; 3 to 8 ms a message; one instant message for each online member in another process. Not tested: the participant list across processes and a member who changes process being invited again. Chat is never stored ([groups.md](groups.md)) |
| 16 | Group-owned land, objects and inventory items | Complete | Parcel deeds to a group (`LandManagementModule`), object group, `IsGroupMember`; **the inventory service now reads `osgroupmembership`** (brief 38 stage 4: one primary key lookup, never cached, `503` when it cannot be made), so an item's group set through AISv3 takes for a member ([compatibility.md](compatibility.md), "A viewer sets an item's group") |
| 17 | Group money | Absent | `AvatarCurrency` moves money between two avatars only: `doMoneyTransfer` takes no group id, and buying group-owned land for a price above 0 is blocked (`LandManagementModule.handleLandValidationRequest`) |
| 18 | Mute lists | Complete | `MuteListModule`, `mutelist` table (connection string `MuteListConnString`, else `[Profile] ProfileConnString`) |

### Profiles, search and places

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 19 | Profiles, interests, picks, notes | Complete | `OpenProfile` (`src/Halcyon.Region/Profile/OpenProfile.cs`), `AvatarProfilesModule`; `userpicks`, `usernotes`, `users` |
| 20 | Partners | Toolkit only | `UserProfileData.Partner` is shown; it is set only by the toolkit's partner pages or SQL |
| 21 | Classifieds | Complete | `OpenProfile` classified handlers; the fee goes through `AvatarCurrency` (needs a balance, row 37) |
| 22 | Search: people, places, land for sale, classifieds, groups | Complete | `AvatarSearchModule` (core database plus each region's, through `RdbHosts`); `SearchServerURI` for a web search is unset |
| 23 | Events | Partial | `AvatarSearchModule` reads `events` (search, details). No code or toolkit page writes the table, and nothing handles `EventNotificationAddRequest` or `EventGodDelete` |
| 24 | Destination guide | Partial | The grid pages process serves `/destinations` (the registered regions, or a `destinations.json` the operator writes) and each region offers it as `destination-guide-url` when `[GridPages] public_url` is set; `[SimulatorFeatures] DestinationGuideURI` still wins. No "mark as a destination" flag; not tried in a viewer |

### Maps

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 25 | Map blocks, region names, name search, avatar dots | Complete | `WorldMapModule`, `MapSearchModule`, the grid server's `map_block` (ADR 0007). Region-services brief 05 may move it |
| 26 | World map tiles | Absent | Tile generation was removed in 2018 (ADR 0007). The toolkit only hosts files a separate program makes. Without them the world map has no images |

### Land, estates and regions

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 27 | Parcels: sales, access lists, ban lines, deeds to groups | Complete | `LandManagementModule`, region database `land`, `landaccesslist` |
| 28 | Land auctions | Absent | No code (the search reply has an `auction` flag fixed to false) |
| 29 | Estates: owner, managers, access, bans, covenant, terrain, telehub (viewer tools) | Complete | `EstateManagementModule`, `EstateOwnerMessage` handlers in `LLClientView`; `estate_*`, `estateban`, `telehubs` |
| 30 | Creating estates and assigning regions to them | Partial | A region with no estate gets a new one at its first start, owned by its master avatar (`MySQLEstateData.LoadEstateSettings`). Sharing one estate between regions means editing `estate_map`, which the toolkit's estate pages do |
| 31 | Region definitions | Partial | A TOML file per region, or XML served from a URL (`RegionLoaderWebServer`, which the toolkit's `RegXML.aspx` feeds). The `adminapi` source and `/v1/regions` are built (brief 11 stage 2, 2026-11-17): a definition is a row, a process reads the enabled ones for its HTTP port, `enabled` keeps a region offline across a restart, and the same route serves the toolkit's XML |
| 32 | Region restart, shutdown, messages | Complete | Viewer estate tools, region console (`restart`, `backup`, `kick user`, `login disable`), and the same commands through the admin API's console route. Starting a process is not Halcyon's job (ADR 0020 point 3) |
| 33 | God tools, kick, freeze, eject | Complete | `GodsModule`, `LandManagementModule`, `EstateManagementModule` |
| 34 | Teleport, region crossing, landmarks, home | Complete | `AvatarTransitController`, `LureModule`, `RESTInterregionComms`; the viewer tests cover teleport and logout |

### Economy

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 35 | Balances, payments, buying objects, fees | Complete | `AvatarCurrency` over `economy_transaction` and `economy_totals` (a trigger keeps the totals) |
| 36 | The buy-land dialog's pre-flight | Partial | The simulator completes a parcel purchase (`AvatarCurrency.processLandBuy`). The viewer's pre-flight call is answered by the toolkit's `LandTool.aspx` at `[GridInfo] economy`; `[Economy] LandServer` is read by nothing |
| 37 | Putting currency into the economy | Toolkit only | The toolkit: `Buy`, `IPN`, `Sell` and the economy administration pages. Halcyon: no way to create currency but SQL; `MinDebugMoney` fakes a floor for test grids |
| 38 | Transaction history and accounting | Toolkit only | `TransHist.aspx`, `Administration/Accounting.aspx` over `economy_transaction` |

### Inventory, appearance and assets

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 39 | Inventory, library, outfits | Complete | The inventory service (AISv3 and the fetch capabilities), the library (`bin/inventory`), `InventorySkeleton` |
| 40 | Appearance and baking | Complete | `AvatarFactoryModule`, `avatarappearance`, `UserServerAvatarAppearanceModule` |
| 41 | Assets | Complete | Chattel and WHIP, Aperture |
| 42 | Store delivery web service | Toolkit only | `MMWebService.asmx`; not Halcyon's concern |

### The login screen and grid content

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 43 | Message of the day | Partial | `default_startup_message` in `UserServer_Config.xml` is what there is while no row exists; `login text` and `PUT /v1/grid/login` store it in `gridsettings` (core upgrade 13), so every user server copy shows it within 5 seconds and a restart keeps it ([scaling.md](scaling.md)). Partial still for what it never had: it is one text for every viewer and language |
| 44 | Grid info for viewers | Complete | `GridInfoServiceModule` in the user server serves `[GridInfo]` as `get_grid_info` |
| 45 | Splash, welcome, about and help pages | Partial | The grid pages process serves them (a file in a content folder, else a built-in page) and `get_grid_info` carries `welcome`, `about` and `help` when `[GridPages] public_url` is set and the key is not set in `[GridInfo]` (brief 39); a `[GridInfo]` URL always wins, so the toolkit's pages keep working. Not tried in a viewer (the owner's checks are in [viewer-validation.md](viewer-validation.md)). Halcyon still serves an optional `http_loginform.html` to a browser that opens the login URL |
| 46 | Grid status | Partial | `GET /gridpages/v1/status` and a page, from the configured services' own health and, when a database is set, two approximate counts; `get_grid_info` carries `gridstatus` (brief 39). No feed |
| 47 | Announcements | Partial | A viewer's estate and region messages; no grid-wide path |

### Mail

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 48 | `llEmail` | Partial | `EmailModule` (SMTP out, `[SMTP]`) and `GetEmailModule` (`emailregistrations`, `emailmessages`); off by default |
| 49 | Offline messages and notifications as email | Toolkit only | `offline.aspx` and `SendEmail`; the preference is stored by Halcyon (`userpreferences`) and honoured only there |

### Operations

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 50 | Admin interface | Partial | A console in every process; the `/v1` API (login, tokens, and a passthrough to the console in the simulator, the user server and the grid server; [admin-api.md](admin-api.md)). The XML-RPC remote admin, the remote console and their JWTs are removed (brief 10 stage 5). Typed routes are brief 43 |
| 51 | Backups | Partial | OAR and IAR (`ArchiverModule`, `InventoryArchiverModule`), the `backup` command; database and WHIP backups are the operator's and are not documented |
| 52 | Moderation and abuse reports | Absent | `LLClientView` has the `UserReport` handler commented out (line 5026); no report capability is offered (`capability-names.txt`) |
| 53 | User directory and lookup | Partial | The avatar picker and name search work (`GenerateAgentPickerRequestResponse`); an operator cannot list accounts except by SQL or the toolkit |
| 54 | Voice | Partial | The two voice modules ([configuration.md](configuration.md)) exist, off, and need outside services. Out of scope here: ADR 0023 (own WebRTC voice, later) |

Not counted: the toolkit's web store of its own (gambling, banking policy pages), which no grid needs to match.

## What a grid without the toolkit experiences, and the minimum that closes each gap

Only the rows that are not Complete. "Experience" is what a grid with no website toolkit shows today; where it depends on what a viewer does
with a missing URL, the row says "not tried in a viewer". The minimum is the basic version the owner described, not the toolkit's.

| # | Experience today | Minimum viable | Size | Depends on |
| --- | --- | --- | --- | --- |
| 1 | Accounts are made at the user server console, one command each. No web, no API | `POST /v1/users` and `halcyon-admin user create` (briefs 11, 12); the account service everything else calls | M (briefed) | admin API |
| 2 | The login screen's register link has nothing behind it; residents cannot sign up | One form served by the grid services process: name, password and an invite code the operator issued, or an approval queue; no email; the account service creates the account; rate limited | M | grid services process, brief 11, row 7, brief 30 (throttle), shared store (counters) |
| 4 | A forgotten password cannot be recovered by the resident; the operator resets it (`reset user password`) | Operator reset stays; a one-time token page when the instant-message bridge can deliver the token (pointer below) | S after the bridge | the bridge, brief 11 |
| 5 | An operator blocks an account by editing `users` | `block` and `unblock` in the API and `halcyon-admin`, which also write the token not-valid-before marker and log the agent off (ADR 0020 point 1) | S, inside brief 11 | admin API |
| 6 | Names are first and last only; a viewer's display-name requests get no answer | Brief 20's display-name items | M (briefed) | none new |
| 7 | A new resident has a default appearance, an empty-ish inventory and no group; home is fixed | `[NewAccounts]` settings applied by the account service to every creation path: start region and home region by name, a default group by name, and a starter folder of the library account whose items are copied (through the inventory rules) and optionally worn | M | brief 11 (account service), row 14 |
| 9 | No terms page and no acceptance | A page from the grid pages module (row 45), linked from `[GridInfo]`; for self-registration a checked box and a stored acceptance time | S | grid services process |
| 11 | An offer, an acceptance or a decline sent to an offline agent is lost; the sender is told nothing | Stored and replayed by row 13's service, with the friendship dialogs in its allow-list | in row 13 | row 13 |
| 13 | The sample turns the module on with no URL: it logs "Module was enabled, but no URL is given, disabling" at start; an instant message to an offline agent answers the sender "Unable to send instant message. User is not logged in."; group invitations and notices to offline members are not delivered | The built-in offline message service (below) | L | grid services process, scaling rule |
| 14 | Groups fail until `[Groups] NativeProviderConnString` is set (the sample ships `SERVER`/`DATABASE` placeholders); a new resident is in no group | Default the provider's connection to the core database, say so at start-up and refuse nothing silently; the default group of row 7; offline invitations and notices through row 13; a viewer test with groups on | S to M | row 13, row 7 **done 2026-11-17 (brief 38): defaults to the core database, loud at start-up, an alert after; a new resident is still in no group (the default group of row 7 is brief 4)** |
| 15 | Not verified with members in two simulator processes: each process keeps its own session list in memory (`m_agentsInGroupSession`) | A viewer-harness test with two simulator processes and members in each; fix what it finds | M | the viewer test harness (brief 14), scaling rule (regions are exempt; the state is per simulator by nature) **done 2026-11-17 (brief 38): two simulator processes were run; nothing needed state shared between regions** |
| 16 | A group set on an item through the inventory service does not take | The inventory service reads `osgroupmembership` with a short, stated cache bound (ADR 0032 point 4) | S to M | scaling rule **done 2026-11-17 (brief 38 stage 4): the inventory service reads `osgroupmembership` with no cache (the bound is none)** |
| 17 | Group-owned objects and land cannot pay or be paid; contributions do nothing | Not in the baseline. Later, after row 37: a group ledger keyed by group id, payments by officers | L | row 37 |
| 20 | A profile shows no partner; the viewer's partner request goes to a web page that is not there | Optional: an instant-message proposal and acceptance that sets `users.partner`; not in the baseline | S | none |
| 23 | The Events tab lists nothing; "notify me" does nothing | Operator create, update and delete in the API; the two missing handlers (a stored reminder, a message when the event starts) | M | admin API |
| 24 | The destination guide button has nothing to open (not tried in a viewer) | The grid pages module serves a list built from the regions an operator marks, or a hand-written file | S | grid services process |
| 26 | The world map has region names and positions but no images (not tried in a viewer) | **Owner direction, 2026-11-16: map imagery comes from a map service supplied as a container image, not built here, and the brief waits for that package to be published.** Halcyon's part is the feed (what a region publishes about itself and when), the liveness signal, the `[SimulatorFeatures]` URL wiring, the Compose entry and the per-region and per-user opt-outs for any live view. The earlier idea (a tile module: each region renders a 256 by 256 top-down tile and sends it; the service stores it, builds the zoom levels on request and serves `map-<zoom>-<x>-<y>-objects.jpg`) stays as the fallback if no such package appears | L | grid services process, ADR 0007 and 0029, region-services brief 05, scaling rule (tile cache bound) |
| 28 | No auctions | Not planned | none | none |
| 30 | Every region gets its own estate; the viewer's Estate tab cannot move a region into another estate | `GET /v1/estates` and a call that assigns a region to an estate (writes `estate_map`, refuses while the region runs, or tells it) | S to M | brief 11 |
| 31 | A TOML file per region or a URL that serves XML | Brief 11's `region_info_source = "adminapi"` and `/v1/regions` | done (brief 11 stage 2) | admin API |
| 36 | A parcel can be bought in the simulator, but the viewer's pre-flight has no server; `[GridInfo] economy` unset sends none (what the dialog then shows is not tried) | The grid services process answers the two names the viewer hard-codes (`landtool.php`: `preflightBuyLandPrep`, `buyLandPrep`; `currency.php`: a currency quote of "not for sale") from the same ledger | M | grid services process, row 37 |
| 37 | Every balance is 0 for ever, so nothing that costs money can happen | `economy grant` (a ledger transaction from the bank account) in the API and CLI, and a stipend (an amount at registration and at an interval, claimed by an idempotent insert); no real-money purchase | M | admin API, scaling rule (ledger writes in one transaction) |
| 38 | A resident has no history; the operator has SQL | `GET /v1/economy/transactions` for the operator | S | admin API |
| 43 | The message is whatever the user server copy was told, and is gone after a restart | **Done (brief 35 stage 4)**: a row in MySQL read at each login through a 5-second cache, with the login level | done | scaling rule |
| 45 | The `[GridInfo]` links go nowhere; the login screen's web panel is empty (not tried in a viewer) | The grid pages module serves splash, about, help, terms from a content directory, with built-in defaults | M | grid services process |
| 46 | No status page or feed | A `/status` JSON (regions up, agents online) and a one-line page; `[GridInfo]` status keys | S | grid services process |
| 47 | Only estate-wide messages | `POST /v1/announce`: a system message to every online agent, through the messaging server's presence list | M | admin API, messaging server (scaling.md: presence is its weak point) |
| 48 | `llEmail` does nothing while `[SMTP] enabled` is false | Left as it is: the owner skips mail; the instant-message bridge is the replacement | none | the bridge |
| 49 | No email of offline messages | Skipped (the bridge) | none | the bridge |
| 50 | Console per process; `/v1` has login, tokens and the console passthrough, no typed routes yet | Briefs 11, 12, 43 | L (briefed) | admin API |
| 51 | OAR, IAR and `backup` exist; the rest is undocumented | `docs/backups.md`: what to dump (MySQL core and region databases, WHIP, configuration), restoring, and an OAR schedule | S | none |
| 52 | "Report Abuse" sends a message nobody handles; nothing is recorded and the resident is told nothing | Handle `UserReport` and offer the report capability; store reporter, subject, region, position, category, summary and a screenshot asset id in a new table; list and close in the API; `show abuse` at the console | M | grid services process, admin API |
| 53 | An operator cannot list accounts | `GET /v1/users?search=` (brief 11 stage 1) | in 11 | admin API |
| 54 | Voice modules are off | Out of scope; ADR 0023 | none | none |

## Offline messages

### How it works today

- **The region.** `OfflineMessageModule` (`src/Halcyon.Region/CoreModules/Avatar/InstantMessage/OfflineMessageModule.cs`) runs when
  `[Messaging] OfflineMessageModule = "OfflineMessageModule"` and `OfflineMessageURL` is not empty. With the module named and no
  URL it logs an error and turns itself off, which is what the sample configuration does (it names the module and comments the
  URL out). The same module is the only consumer of the URL.
- **What is stored.** `MessageTransferModule` raises `OnUndeliveredMessage` when the target is not in any local region, the user
  server's agent record says offline, or the lookup fails. The module stores every such message except typing, a teleport
  request, and any group chat message (a group invitation and a group notice are stored). So friend offers and their answers,
  inventory offers, lures and messages from objects are stored too. When the retries to a region that does have the agent are
  exhausted (`SendGridInstantMessageViaXMLRPCAsync`, after 5 tries) the message is dropped with a log line and no notice to
  the sender. A message from a sender the recipient has muted is dropped before any of this (`SendInstantMessage`).
- **Storing.** One synchronous POST of the `GridInstantMessage` as XML to `<url>/SaveMessage/`, expecting a boolean
  (`SynchronousRestObjectRequester.MakeRequest`). The request has no credentials and no timeout of its own (the framework
  default applies), a network error is not caught in the module, and a reply that is not valid XML is turned into `false`. For a
  plain message the sender is told "User is not logged in. Message saved." or "Message not saved"; for the other kinds nobody is told.
- **Delivering.** When the viewer sends `RetrieveInstantMessages` at login the module POSTs the agent id to
  `<url>/RetrieveMessages/`, waits two seconds, then polls up to ten times a second apart for a root scene, and raises
  `TriggerIncomingInstantMessage` for each message so modules such as groups see them. A reply that cannot be parsed is read as
  no messages. If no root scene is found in that time (about twelve seconds) the messages already fetched are dropped, and
  the page has already deleted them. Nothing tells the service which messages arrived.
- **The toolkit's page** (`offline.aspx.vb`, version 0.9.7):
  - **Cap.** On save it counts the agent's stored rows and inserts only if there are fewer than 51 (line 225). Over the cap it
    writes no reply at all, which the region reads as a failed save.
  - **No time to live.** Nothing expires a row. There is no id, no order: the select has no `ORDER BY` and the table has no key
    but an index on `toAgentId`.
  - **Delete after reply.** On retrieve it writes the whole XML reply, then runs `Delete From offlines Where toAgentId=...` for the
    agent (line 445), whether or not the region could parse or deliver any of it.
  - **The ampersand.** It replaces `<` with `&lt;` in the message (line 201) and writes the stored text back into the reply
    unescaped. A bare `&` in one stored message (any link with a query string) makes the reply not well-formed XML, the region
    reads no messages, and the page has already deleted every one of that agent's offline messages. Pinned by
    `OfflineBucketTransportTests.AnUnescapedAmpersandInOneMessageMakesTheWholeReplyUnreadable`.
  - **Names and characters.** `offlines.fromAgentName` is `varchar(36)` (a full name can be 63 characters) and the table is `utf8`,
    three bytes a character, so a message with an emoji is refused or cut. (Core upgrade 5, brief 42, made `offlines.offlineMessage` and `fromAgentName` `utf8mb4`: on a database that has had it an emoji is stored.)
  - **No sender check.** The page accepts any POST from anyone who can reach it.
  - **Email.** It sends the message by email when `userpreferences.recv_ims_via_email` is set (the part the owner skips).
- **A group notice stored offline carries only its notice id**; the notice is rebuilt from `osgroupnotice` when it is replayed
  (`GroupNoticeBuckets`, brief 33). Core upgrade 2 made `offlines.binaryBucket` `text` so the bucket fits.

### What a built-in service should do

The design below is the basic version. It keeps the shape that exists (a region module, a URL, the `offlines` table) and
changes what is wrong with it.

**Where it runs.** A module of the grid services process (ADR 0033), reached by the region's HTTP client. It passes ADR 0029's
two tests: it is grid data, not scene data, and the UDP side stays in the region as a thin relay (the module).

**Storage.** The `offlines` table, extended by a numbered core upgrade script that only adds and widens, so the toolkit's page
keeps working against the same table and a grid can switch either way without losing queued messages:

| Change | Why |
| --- | --- |
| `id` bigint unsigned, auto increment, primary key | delivery in the order stored; a handle for acknowledging one message |
| `expiresAt` int unsigned null, indexed | the time to live per message; a null (a row the toolkit wrote) is read as `messageTimestamp` plus the default |
| `claimId` char(36) null, `claimUntil` int unsigned null, `attempts` tinyint unsigned default 0 | the lease that makes delivery acknowledged (below) |
| `fromAgentName` to varchar(64); `offlineMessage` and `fromAgentName` to utf8mb4 | a full name fits; an emoji is stored |

The toolkit's insert names its columns and its select and delete do not need the new ones, so an extra column with a default does
not disturb it; `OfflineMessagesTests` is extended to run its statements against the upgraded table (the schema canary changes
on purpose, with the usual line in `docs/upgrading.md`).

**What is stored, per message.** A fixed allow-list of dialogs, each with its own time to live and its own class for the cap:

| Class | Dialogs | Time to live |
| --- | --- | --- |
| Person to person | plain message | `ttl_days` (30) |
| Offers and answers | friendship offered, accepted, declined; inventory offered; group invitation | `ttl_days_system` (90) |
| Group notice | group notice (stored as its notice id; the notice is rebuilt from `osgroupnotice`, brief 33) | `ttl_days_system` |
| Object to owner | a message from an object (`llInstantMessage`) | `ttl_days_object` (7) |
| Never stored | typing, teleport requests and lures, group chat | none (a lure to an agent who logs in a week later is wrong) |

**Limits against abuse.** All of them settings, all enforced by counting rows in MySQL, so they hold across copies:
`max_per_agent` (200 stored for one recipient); `max_per_sender_per_agent` (20: one sender cannot fill a mailbox); `max_per_sender_per_hour`
(60: counted from `messageTimestamp`); `max_message_bytes` (the viewer cannot send more than 1024 bytes anyway, so a bound
against other callers); a name and a dialog that are not valid are refused. At a limit the service answers `mailbox_full` or
`rate_limited`, and the region tells a sender of a plain message ("Message not saved: their mailbox is full"). At the cap an
ordinary message, a notice or a friend or inventory offer first makes room by dropping an unclaimed ordinary message (then one from an object), so a grid operator's
notice is not lost to a full mailbox of chat; the offers, invitations and notices together may hold only half of a mailbox, so a crowd of strangers cannot fill it with them. Calls from a region carry a shared token (`[GridServices] region_token`),
which the toolkit's page never asked for.

**Delivery on login, in order, confirmed.**
1. The region module claims on login (`POST claim`): one statement marks the agent's oldest rows (up to 100, not expired, not claimed or claim lapsed, fewer than `max_attempts` attempts) with a new `claimId` and `claimUntil = now + claim_lease_seconds` (120), and the service returns exactly those rows in `id` order. Two claims for the same agent at once get disjoint sets, because the marking is one atomic update.
2. The module waits for the agent to be a root agent (it hooks the root-agent event; it no longer sleeps two seconds and polls), raises `TriggerIncomingInstantMessage` for each message in order, and collects the ids it handed to the viewer's circuit.
3. It acknowledges those ids (`POST ack`, with the `claimId`): the service deletes exactly those rows. A message whose handler threw is not acknowledged and counts an attempt; after `max_attempts` (3) it is left to expire and logged with its id.
4. If the region dies, or the agent leaves, before the acknowledgement, the lease lapses and the next login claims the rows again. Nothing is deleted on a read. The honest bound: "delivered" means handed to the viewer's reliable circuit, which the region cannot see acknowledged; a viewer that drops in the next seconds can still lose a message that was acknowledged.
5. Close the login race: a message stored between the first claim and the agent's presence being recorded would wait for the next login, so the module claims once more 30 seconds after the first.
6. Brief 20's `ReadOfflineMsgs` capability (a viewer asking for its messages over HTTP) calls the same claim and acknowledgement, with the HTTP reply as the delivery.

**Escaping done right.** The service speaks JSON on its own protocol (below) and writes XML for the legacy protocol only through an XML
writer from the `GridInstantMessage` type, never by joining strings; text is stored as it was sent, and escaping is the writer's
job on the way out. Control characters the viewer cannot show are removed on the way in. A stored message that cannot be written
out is skipped and logged with its id, never allowed to fail the others.

**The wire format** is a contract from its first release (ADR 0029 point 5): versioned (`/offline/v1/...`), JSON, documented in
`docs/grid-services/api.md`, with a contract test. Calls: `store`, `claim`, `ack`, and a `status` count for the operator.

**Scaling position: `scaling: shared-state`** (ADR 0032). Any copy answers any call; the state is the `offlines` rows in MySQL;
a claim is one atomic update, so two copies never hand the same row to two regions; the purge of expired rows is idempotent
(`DELETE ... WHERE expiresAt < now LIMIT n`) and runs on every copy, and reads ignore expired rows so correctness never depends on
it; there is no cache and no in-memory per-agent state; the counters for the limits are counted from rows, so they are the same
across copies; the service is reached only by regions, through a configured base URL (a balancer is fine), so no viewer URL is
involved; SIGTERM turns readiness to 503 first (ADR 0028). The shared store (brief 34) is not needed; if it exists when this is
built, the per-hour counter may live there. The brief's tests include two copies behind one MySQL claiming for the same agent at once.

**Configuration.**

```toml
# Halcyon.toml, on each region server
[Messaging]
OfflineMessageModule = "OfflineMessageModule"
OfflineMessageService = "https://services.example.org"   # the grid services process, or its balancer
# OfflineMessageURL = "https://site.example.org/offline.aspx"   # the toolkit's page, as today; set one, not both
# The token comes from HALCYON__GRIDSERVICES__REGION_TOKEN (the same one the other region calls use)

# the grid services process
[OfflineMessages]
enabled = true
ttl_days = 30
ttl_days_system = 90
ttl_days_object = 7
max_per_agent = 200
max_per_sender_per_agent = 20
max_per_sender_per_hour = 60
claim_lease_seconds = 120
max_attempts = 3
purge_interval_seconds = 3600
```

With neither `OfflineMessageService` nor `OfflineMessageURL` set the module stays off and says so once at start-up (as now, but
as a warning that names both settings); with both set the region refuses to start the module and says which two keys conflict.

### A grid that keeps using the toolkit's page

Nothing is taken away from it. `OfflineMessageURL` is still read, and when it is the module speaks the toolkit's protocol:
`<url>/SaveMessage/` and `<url>/RetrieveMessages/` with `GridInstantMessage` XML, a boolean reply, the whole queue returned
and deleted by the page, as in the "today" section. That protocol is added to the canaries (ADR 0018): a test serves the
toolkit's replies and checks what the module sends and accepts. The table changes above are additive or widening, so the page
and the built-in service can read the same rows, which makes moving from one to the other a change of two settings.
The built-in guarantees (acknowledged delivery, order, limits, the ampersand) belong to the built-in service, not to the page.

Two mitigations for a grid that stays on the page, both in the brief and both opt-in:
`OfflineMessageURLCompat = "toolkit"` makes the region write `&` as `&amp;` in the message it posts to a legacy URL, which the page
then stores and returns in a form that reads back as `&` (it costs a service that stores text correctly a visible `&amp;`); and the
log line the module writes when a retrieval reply fails to parse says that the page may have deleted the agent's queue.

## Where the first steps lead, in order

1. The offline message service and the grid services process it needs (the first module, and the pattern the others copy).
2. Groups that work out of the box.
3. The grid's pages: splash, terms, about, status, destinations (small, and visible on first run).
4. Account set-up defaults (brief 11 first).
5. The economy baseline.
6. World map tiles.
7. Abuse reports.
8. Events and announcements.
9. Self-registration with invite codes.
10. A backup guide.

Not scheduled: the instant-message bridge that replaces email and SMS (another session is researching it; it would let rows 4
and 49 close), voice (ADR 0023), partners, group money, auctions and the store-delivery service.

## Proposed briefs

Each could be written from this page and the ADR. The first three are recommended: the first two are the owner's own examples,
and the third is small, reuses the process the first creates, and completes what a new resident sees. Models follow the
handoff's rule (Sonnet for a defined build, a fresh-context review where data or security is at stake, Opus where a design is
open). Every brief that adds or changes a grid-side service states its scaling position in one line.

**1. Built-in offline message service, and the grid services process (recommended)**
- Model: Sonnet, then a fresh-context review of the storage change and the protocol. Size: L (two stages: the process, then the module).
- Depends on: ADR 0033 accepted; brief 33 (done); ADR 0028 (health, images), 0029, 0032. Not alongside a session editing `OfflineMessageModule.cs`, `database/upgrades/` or `deploy/compose/`; brief 20 item 4 (`ReadOfflineMsgs`) runs after it and uses its claim and acknowledgement.
- Delivers: the process (`Halcyon.GridServices`, name the owner's; settings, health endpoints, image, Compose entry, the region token); the `[OfflineMessages]` module; the core upgrade script (next free core number is `0005` as of the merge of brief 10 stage 3 (pending revocations are 0004, bot outfits 0003); check); the region module's claim, acknowledgement and `OfflineMessageService` setting, with the legacy protocol kept and a canary; `docs/grid-services/api.md`; tests including two copies behind one MySQL.
- Scaling position: `scaling: shared-state`.

**2. Groups that work out of the box (done 2026-11-17, handoff brief 38; the text below is what was proposed)**
- Model: Sonnet. Size: M.
- Depends on: brief 14's viewer harness (two simulator processes); brief 1 for offline invitations and notices (a test, not a build dependency).
- Delivers: `[Groups]` defaulting to the core database and failing loudly, not silently, when the data cannot be reached; the sample without placeholders; a viewer test with groups on (create, invite, accept, notice, chat across two simulator processes) and whatever it finds fixed; the inventory service's group membership source (`osgroupmembership`, a cache with a stated bound); the group creation fee left sensible.
- Scaling position: `scaling: shared-state` (the inventory service reads MySQL, cache bound stated; the regions are unchanged).

**3. The grid's pages: splash, terms, about, status, destinations (recommended)**
- Model: Sonnet. Size: S to M.
- Depends on: brief 1 (the process); brief 35 stage 4 owns the message of the day in MySQL, so this brief only reads it.
- Delivers: a module serving a content directory (HTML or Markdown files with built-in defaults) at stable paths; `/status` and a one-line status page; a destinations list; the `[GridInfo]` keys wired to them by default; documentation.
- Scaling position: `scaling: stateless` (content from files or MySQL; no state).

**4. Account set-up defaults**
- Model: Sonnet. Size: M. Depends on: brief 11 (the account service), brief 2 (default group).
- Delivers: `[NewAccounts]` (start region, home region, default group, starter folder copied through the inventory rules); applied by the account service on every path; tests with the toolkit's registration canary unchanged.
- Scaling position: `scaling: shared-state` (runs where the account service runs; MySQL only).

**5. Economy baseline**
- Model: Opus for the design (the ledger rules), then Sonnet. Size: L.
- Depends on: brief 10 (admin API), brief 1 (the process hosts the two helper URLs).
- Delivers: `economy grant`, a stipend, `GET` of transactions, the buy-land pre-flight and currency quote answers at the names the viewer uses, a bank account setting that works without the toolkit; the ledger's two-row transfers stay as the canary says (ADR 0018).
- Scaling position: `scaling: shared-state` (every change is one MySQL transaction).

**6. World map tiles**
- **Held (owner, 2026-11-16):** the map service is expected to arrive as an external container image; do not build a renderer. The brief becomes an integration brief once the package publishes (the feed, liveness, the URL wiring, the Compose entry, opt-outs). The text below is the fallback design.
- Model: Opus for the design (what a region sends, how zoom levels are built), then Sonnet. Size: L.
- Depends on: brief 1; region-services brief 05 (map metadata: decide together); ADR 0007 and 0029.
- Delivers: a tile module; regions render and send a tile on start and when terrain changes; zoom levels built on request and cached with a stated bound; the tile URL wired into `[SimulatorFeatures]` by default.
- Scaling position: `scaling: shared-state` (tiles in MySQL; a per-copy cache with a bound that holds across copies).

**7. Abuse reports and a moderation queue**
- Model: Sonnet, then a review of what is stored. Size: M.
- Depends on: brief 1; brief 10 (admin API).
- Delivers: the `UserReport` handler and the report capability; a table; list, view and close in the API; `show abuse`; a retention setting.
- Scaling position: `scaling: shared-state`.

**8. Events and announcements**
- Model: Sonnet. Size: M. Depends on: brief 10; the messaging server for announcements.
- Delivers: `/v1/events`; the notification handlers; `POST /v1/announce`.
- Scaling position: `scaling: shared-state` (announce reads the messaging server's presence, which `docs/scaling.md` rates as its weak point: say so and do not make it worse).

**9. Self-registration with invite codes**
- Model: Sonnet, then a security review (it is the one unauthenticated write). Size: M.
- Depends on: briefs 1, 3, 4, 11, 30 (throttling) and the shared store for its counters.
- Delivers: a form page, invite codes and an approval queue, rate limits, the terms box; no email.
- Scaling position: `scaling: shared-state`.

**10. A backup guide**
- Model: Sonnet. Size: S. Depends on: none.
- Delivers: `docs/backups.md` and, if cheap, a `halcyon-admin backup` that prints the exact `mysqldump` lines and the WHIP note.
- Scaling position: not a service.

Waiting for another session: the instant-message bridge (replaces email and SMS; rows 4, 48 and 49). This page does not
design it.

## What could not be verified

- **A viewer's behaviour when a URL is missing.** What the buy-land dialog, the splash panel, the destination guide and the
  world map show with no economy, welcome, destination or tile URL was not tried: the rows say "not tried in a viewer". No grid
  was started for this page.
- **Group chat across two simulator processes** (row 15) was run in brief 38 (delivery, a dropped session, a member without the power); the participant list across processes and a member's re-invitation after a region change were not.
- **With no `[Economy]` section** `AvatarCurrency.Initialize` dereferences the section (line 108) and would throw; the test and
  Compose grids avoid it because the sample, which they load as the master file, has one. A grid that supplies its own full
  configuration without the section was not tried.
- **Whether the friend accept and decline paths give the offerer a calling card after an offline replay** was read, not run.
- **The toolkit** was read at version 0.9.7 only. Its cap of 51, delete after reply, `<` replacement, and the absence of
  `mute.aspx` and of any write to `events` were confirmed in that source on 2026-11-16 (`offline.aspx.vb` lines 201, 225 and
  445; the page list). A grid running another version may differ.
- **The default timeout** of the region's offline HTTP calls: the code sets none, and the value that then applies is the
  framework's, which was not checked.
- **The size estimates** are estimates in the sense of [scaling.md](scaling.md); none was prototyped.
