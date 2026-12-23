# Grid features: what Halcyon provides, what the website toolkit provides, and what nobody provides

[ADR 0033](adr/0033-halcyon-is-a-complete-grid-without-the-website-toolkit.md) says Halcyon has all the features an operating grid needs, without depending on
the website toolkit for them. The features need not be as powerful as the toolkit's. Examples: basic group support; offline
messages stored with a time to live and played back when the user next logs in. Email and SMS are skipped in favour of an
instant-messaging bridge, which this page does not cover beyond a pointer. This page is the audit of that: each feature a grid and its residents rely on,
who provides it, and what is missing.

## How this was done

- **The simulator and the grid servers** were read, not run: the module catalog (`src/Halcyon/Startup/RegionModuleCatalog.cs`),
  the modules named in the tables below, the three grid servers, the inventory service, the schema dumps in `database/`, and
  the settings reference ([configuration.md](configuration.md)). No grid was started and no viewer was used for this page, so
  "Complete" means "the code is there, is on the path a viewer takes, and what the repository's tests and reports say agrees",
  not "walked in a viewer". Where a row says "not tried in a viewer" it depends on what a viewer does with a missing URL.
- **The toolkit** (version 0.9.7, the version ADR 0017 was written from) was read, not run: its 84 page and library files, its setup guide
  (`HalcyonGridSetup.txt`) and operations manual. What it does with each Halcyon seam is quoted below with the file it was read in.
  A newer version may differ.
- **Status vocabulary.** *Complete in Halcyon*: nothing needs the toolkit and nothing important is missing at the level
  ADR 0033 asks for. *Partial*: some of it is in Halcyon; the row says what is missing. *Toolkit only*: the toolkit supplies it
  (through a URL setting or by writing the shared tables), Halcyon does not. *Absent*: neither supplies it.
- **Sizes** are those of [scaling.md](scaling.md): **S** about a day, **M** two to four days, **L** a week or more, each with
  its tests. **Dependencies** use these names: *admin API* is the `/v1` API ([admin-api.md](admin-api.md)); *shared store* is the grid's shared store
  (ADR 0034); *scaling rule* is [ADR 0032](adr/0032-grid-services-scale-horizontally.md) (every grid-side service runs as several copies, and a
  service states its "scaling position"); *grid services process* means the process that owns that one feature: ADR 0033 chose one process per
  responsibility, not one umbrella process, on a shared service host library. There is no umbrella process; where a row says
  *grid services process*, read the feature's own process.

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
| A toolkit's own database (its page content, money mirror, server inventory and region table) | accounts' money mirror, page content, server inventory, region definitions | **no**: Halcyon never reads it |
| `MMWebService.asmx` | a store-delivery web service (create a folder in a buyer's inventory, load items) for a separate marketplace | no |

What it does for residents and operators, by page (from the file names and headers): registration with an avatar pick
(`Register.aspx`), logon, password reset and account pages (`ResetPass`, `ConfirmReset`, `Account`), partner confirmation
(`ConfirmPartner`), buying and selling the grid currency through a payment provider (`Buy`, `IPN`, `Sell`, `Banking`,
`Gambling`, `TransHist`), estate and region management (`Estate`, `EstateForm`, `Administration/GridManager`), a places page,
the terms of service (`TOS`), the viewer splash (`Viewer`), and a large administration area (users, economy, accounting,
estates, regions, servers, page content, OAR clean-up).

## The features, and who provides each

54 features. Counts: **20 Complete in Halcyon, 19 Partial, 10 Toolkit only, 5 Absent.**
"Today" names the module or file, the setting, or the table. Evidence is by reading unless it says otherwise.

### Accounts and identity

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 1 | Account creation by an operator | Partial | User server console `create user` and `ensure user` (`UserServerCommandModule`) call `UserProfileManager.AddUser`: the `users` row (Argon2id, ADR 0021), the starting inventory folders (`InventorySkeleton`) and the default outfit ([inventory/new-accounts.md](inventory/new-accounts.md)). The admin API creates an account the same way (`POST /v1/users`, [admin-api.md](admin-api.md#accounts-through-the-api)); no web |
| 2 | Self-registration (a web form, email confirmation) | Toolkit only | `Register.aspx`: name, password, email, avatar pick, terms pop-up, two preferences |
| 3 | Passwords: storage, login check, operator reset | Complete | `UserProfileManager.AuthenticatePassword`, `reset user password`; ADR 0021 |
| 4 | Password reset by the resident | Partial | Halcyon: an operator's one-time code (`halcyon-admin user reset-code`, `POST /v1/users/{id}/password-reset-code`, guarded as setting a password is) and the grid pages' `/password-reset` form where the resident enters it with a new password the operator never sees (`password-reset/redeem` of the account service, [getting-in.md](getting-in.md#password-reset), ADR 0051 decision 9); off until `[PasswordReset] channels` holds `operator_code`; `get_grid_info` carries `password` while it is on. Missing: the emailed link (no email channel in 10.1). Toolkit: `ResetPass.aspx` and `ConfirmReset.aspx` (an emailed link) |
| 5 | Block, unblock and delete an account | Partial | The admin API blocks, unblocks and soft-deletes an account and revokes its tokens (`POST /v1/users/{id}/block`, `unblock`, `DELETE`; the same two markers the toolkit writes, [admin-api.md](admin-api.md#accounts-through-the-api)); no web page. Halcyon refuses a blocked account at login (`PasswordVerifier.IsBlocked`) |
| 6 | Avatar names and display names | Complete | First and last names; display names ([display-names.md](display-names.md)): `GetDisplayNames` and `SetDisplayName` over the core table `display_names` (core upgrade 16), a wait of `ChangeIntervalDays` (7) between changes, reset, an operator's block by SQL (no admin route yet), `[DisplayNames] Enabled = false` for a grid without. Legacy names remain what chat, IMs and LSL carry |
| 7 | Starting avatar, home and start region, default group | Partial | Halcyon: a default appearance (`AvatarAppearance`), start region X and Y given at creation, home fixed at (128, 128, 100). Toolkit: copies a chosen avatar's items from a library account into the new inventory and sets the welcome region, home region and a default group (`Register.aspx`) |
| 8 | Login, sessions, login level | Complete | `LoginService`, `UserLoginService`; `login level`, `login enable/disable`, `logoff-user`. Per-account throttling is brief 30 |
| 9 | Terms of service | Complete | The grid pages process serves a terms page (a file, else a placeholder that says it is one) and `get_grid_info` carries `tos` ([grid-pages.md](grid-pages.md)); the toolkit's `TOS.aspx` still works. With `[Terms] require` set (off by default) the user server records which version of the terms each account accepted (`account_terms`, core upgrade 24) and asks at sign-up (a box on the form) and at login (the viewer's terms dialog, the reason `tos`); `grid set-terms` sets the version, `user terms` shows an account's history ([getting-in.md](getting-in.md#terms)). The account page that shows the history is the signed-in browser stage |

### Friends, messages and groups

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 10 | Friends: list, rights, calling cards, online status | Complete | `FriendsModule`, `FriendPermissionsModule`, `UserServerFriendsModule`, `userfriends`; presence through the messaging server. A friendship needs an offer on record (`friend_offers`, core upgrade 17), answered once by the account it was made to, by UDP or by the capabilities `AcceptFriendship` and `DeclineFriendship` ([invitations.md](invitations.md)). |
| 11 | Friend offers, answers and calling cards for an agent who is offline | Complete | An offer or answer is an instant message; when the target is offline the built-in offline message service (row 13) stores it (the friendship dialogs are on its allow-list, 90 days) and replays it at the next login. The friendship itself is stored when it is accepted. Whether the accept and decline paths give the offerer a calling card after a replay was read, not run |
| 12 | Instant messages to an online agent | Complete | `InstantMessageModule`, `MessageTransferModule` (looks the agent up in the user server, then calls the region that has them) |
| 13 | Offline instant messages | Complete | The built-in offline message service (`Halcyon.OfflineMessages`, port 8008, `shared-state`): the region's `OfflineMessageModule` stores through `[Messaging] OfflineMessageService` and, at login, claims, delivers in order and acknowledges; the sample sets the address, so the packaged grid has it with no URL typed. `OfflineMessageURL` still speaks the toolkit's page. See "Offline messages" below, [offline-messages/api.md](offline-messages/api.md) and [offline-messages/toolkit-coexistence.md](offline-messages/toolkit-coexistence.md). `ReadOfflineMsgs` works with the built-in service ([offline-messages/viewer-capability.md](offline-messages/viewer-capability.md)). |
| 14 | Groups: create, roles, membership, invitations, notices, profile, search | Complete | `FlexiGroupsModule` with `NativeGroupDataProvider` (the `osgroup*` and `osrole` tables, written by every simulator directly). **No setting is needed**: no `[Groups]` section means groups on, in the core database; an unreachable group database stops the region with one line, and after start-up is an Error line and an alert, not silence. Run with two simulator processes by `GroupTests` (create, invite and accept, notice with and without an item, roles and powers, eject); 26 handlers audited against the viewer's meaning of each power, the checks and their bounds in [groups.md](groups.md). Invitations expire (`InviteTtlDays`, 90); the notice list is for members; roles are pushed to the members in the process. Not done: group money (row 17), a default group for a new account (row 7). Also served: `AcceptGroupInvite` and `DeclineGroupInvite` ([invitations.md](invitations.md)), `GroupAPIv1` (the ban list, `group_bans`, core upgrade 18) and a bounded `GroupMemberData` ([groups.md](groups.md#the-ban-list)). |
| 15 | Group chat | Partial | `XmlRpcGroupsMessaging`: sessions tracked in memory in each simulator process, each member reached through the message transfer module. **Run with members in two processes**: delivery both ways, a dropped session, a member without `JoinChat`, an offline member not tried; 3 to 8 ms a message; one instant message for each online member in another process. Not tested: the participant list across processes and a member who changes process being invited again. Chat is never stored ([groups.md](groups.md)) |
| 16 | Group-owned land, objects and inventory items | Complete | Parcel deeds to a group (`LandManagementModule`), object group, `IsGroupMember`; **the inventory service reads `osgroupmembership`** (one primary key lookup, never cached, `503` when it cannot be made), so an item's group set through AISv3 takes for a member ([compatibility.md](compatibility.md), "A viewer sets an item's group") |
| 17 | Group money | Absent | `AvatarCurrency` moves money between two avatars only: `doMoneyTransfer` takes no group id, and buying group-owned land for a price above 0 is blocked (`LandManagementModule.handleLandValidationRequest`) |
| 18 | Mute lists | Complete | `MuteListModule`, `mutelist` table (connection string `MuteListConnString`, else `[Profile] ProfileConnString`) |

### Profiles, search and places

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 19 | Profiles, interests, picks, notes | Complete | `OpenProfile` (`src/Halcyon.Region/Profile/OpenProfile.cs`), `AvatarProfilesModule`; `userpicks`, `usernotes`, `users`; and the `AgentProfile` and `UploadAgentProfileImage` capabilities the current viewers use (`AgentProfileModule`, [profiles.md](profiles.md), brief 20): the same data, the same rules. A profile does not hide from search (`allow_publish` is not stored) |
| 20 | Partners | Partial | `UserProfileData.Partner` is shown, and partner rez, a parcel's partner access and the estate owner's partner read it. Halcyon records and ends a partnership through the admin API (`PUT` and `DELETE /v1/users/{id}/partner`, `halcyon-admin user partner` and `partner-end`, [admin-api.md](admin-api.md#partners), ADR 0052): a website says both residents agreed, and the grid sets or clears both accounts' `users.partner` in one transaction and records who did. Missing: a proposal and an acceptance inside the grid (the viewer's partner request goes to a web page that is not there) |
| 21 | Classifieds | Complete | `OpenProfile` classified handlers; the fee goes through `AvatarCurrency` (needs a balance, row 37) |
| 22 | Search: people, places, land for sale, classifieds, groups | Complete | `AvatarSearchModule` (core database plus each region's, through `RdbHosts`); `SearchServerURI` for a web search is unset |
| 23 | Events | Partial | `AvatarSearchModule` reads `events` (search, details). No code or toolkit page writes the table, and nothing handles `EventNotificationAddRequest` or `EventGodDelete` |
| 24 | Destination guide | Partial | The grid pages process serves `/destinations` (the registered regions, or a `destinations.json` the operator writes) and each region offers it as `destination-guide-url` when `[GridPages] public_url` is set; `[SimulatorFeatures] DestinationGuideURI` still wins. A `destinations.json` is how an operator curates the list; there is no "mark as a destination" flag; not tried in a viewer |

### Maps

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 25 | Map blocks, region names, name search, avatar dots | Complete | `WorldMapModule`, `MapSearchModule`, the grid server's `map_block` (ADR 0007). |
| 26 | World map tiles | Absent | Halcyon generates no tiles (ADR 0007). The toolkit only hosts files a separate program makes. Without them the world map has no images |

### Land, estates and regions

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 27 | Parcels: sales, access lists, ban lines, deeds to groups | Complete | `LandManagementModule`, region database `land`, `landaccesslist` |
| 28 | Land auctions | Absent | No code (the search reply has an `auction` flag fixed to false) |
| 29 | Estates: owner, managers, access, bans, covenant, terrain, telehub (viewer tools) | Complete | `EstateManagementModule`, `EstateOwnerMessage` handlers in `LLClientView`; `estate_*`, `estateban`, `telehubs` |
| 30 | Creating estates and assigning regions to them | Partial | A region with no estate gets a new one at its first start, owned by its master avatar (`MySQLEstateData.LoadEstateSettings`). Sharing one estate between regions means editing `estate_map`, which the toolkit's estate pages do |
| 31 | Region definitions | Partial | A TOML file per region, or XML served from a URL (`RegionLoaderWebServer`, which the toolkit's `RegXML.aspx` feeds). The `adminapi` source and `/v1/regions` are built: a definition is a row, a process reads the enabled ones for its HTTP port, `enabled` keeps a region offline across a restart, and the same route serves the toolkit's XML |
| 32 | Region restart, shutdown, messages | Complete | Viewer estate tools, the simulator's local console (`restart`, `shutdown`, `backup`, `kick user`), and the admin API's typed routes for the same tasks (`POST /v1/process/restart` and `/shutdown`, `POST /v1/process/alerts`, `POST /v1/running-regions/{id}/backup`, `.../agents/{agentId}/kick`; the login level through `PUT /v1/grid/login`). Starting a process is not Halcyon's job (ADR 0020 point 3) |
| 33 | God tools, kick, freeze, eject | Complete | `GodsModule`, `LandManagementModule`, `EstateManagementModule` |
| 34 | Teleport, region crossing, landmarks, home | Complete | `AvatarTransitController`, `LureModule`, `RESTInterregionComms`; the viewer tests cover teleport and logout |

### Economy

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 35 | Balances, payments, buying objects, fees | Complete | `AvatarCurrency` over `economy_transaction` and `economy_totals` (a trigger keeps the totals): every payment is one checked transfer that locks both balances, a sale is charged before it is delivered and refunded when delivery fails, and an object owned by a group cannot be bought or paid at a price until group money exists |
| 36 | The buy-land dialog's pre-flight | Partial | The simulator completes a parcel purchase (`AvatarCurrency.processLandBuy`). The viewer's pre-flight call is answered by the toolkit's `LandTool.aspx` at `[GridInfo] economy`; `[Economy] LandServer` is read by nothing |
| 37 | Putting currency into the economy | Toolkit only | The toolkit: `Buy`, `IPN`, `Sell` and the economy administration pages. Halcyon: no way to create currency but SQL; `MinDebugMoney` fakes a floor for test grids. A grid whose money the toolkit already runs names its bank or system account in `[Economy] CurrencyAccount` (UUID or name) to receive fees and pay refunds |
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
| 43 | Message of the day | Partial | `default_startup_message` in `UserServer_Config.xml` is what there is while no row exists; `login text` and `PUT /v1/grid/login` store it in `gridsettings` (core upgrade 13), so every user server copy shows it within 5 seconds and a restart keeps it ([scaling.md](scaling.md)). Partial for what it does not have: it is one text for every viewer and language |
| 44 | Grid info for viewers | Complete | `GridInfoServiceModule` in the user server serves `[GridInfo]` as `get_grid_info` |
| 45 | Splash, welcome, about and help pages | Partial | The grid pages process serves them (a file in a content folder, else a built-in page) and `get_grid_info` carries `welcome`, `about` and `help` when `[GridPages] public_url` is set and the key is not set in `[GridInfo]`; a `[GridInfo]` URL always wins, so the toolkit's pages keep working. Not tried in a viewer (a hand check for the owner). Halcyon still serves an optional `http_loginform.html` to a browser that opens the login URL |
| 46 | Grid status | Partial | `GET /status`, a page that names each configured service up or down and, when a database is set, prints two approximate counts, from the services' own health; `get_grid_info` carries `gridstatus`. The admin API answers the grid's figures to a website (`GET /v1/grid/counts`, scope `grid:read`: the agents online, the accounts and the viewer logins of the last day, week and month, [admin-api.md](admin-api.md#the-grids-counts), ADR 0052). No feed |
| 47 | Announcements | Partial | A viewer's estate and region messages; no grid-wide path |

### Mail

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 48 | `llEmail` | Partial | `EmailModule` (SMTP out, `[SMTP]`) and `GetEmailModule` (`emailregistrations`, `emailmessages`); off by default |
| 49 | Offline messages and notifications as email | Toolkit only | `offline.aspx` and `SendEmail`; the preference is stored by Halcyon (`userpreferences`) and honoured only there |

### Operations

| # | Feature | Status | Today |
| --- | --- | --- | --- |
| 50 | Admin interface | Partial | A console at the terminal of every process (local only); the `/v1` API (login, tokens and the typed operations: process control, regions, sessions, content, grid settings, estates, accounts, access and diagnostics; [admin-api.md](admin-api.md)). Halcyon has no XML-RPC remote admin, no remote console and no JWTs for them |
| 51 | Backups | Partial | OAR (`ArchiverModule`, and the `archives:save` and `archives:load` routes; there are no inventory archives), the `backup` command and route; database and WHIP backups are the operator's and are not documented |
| 52 | Moderation and abuse reports | Absent | `LLClientView` has the `UserReport` handler commented out (line 5026); no report capability is offered (`capability-names.txt`) |
| 53 | User directory and lookup | Partial | The avatar picker and name search work (`GenerateAgentPickerRequestResponse`); an operator cannot list accounts except by SQL or the toolkit |
| 54 | Voice | Partial | The two voice modules ([configuration.md](configuration.md)) exist, off, and need outside services. Out of scope here: ADR 0023 (own WebRTC voice, later) |

Not counted: the toolkit's web store of its own (gambling, banking policy pages), which no grid needs to match.

## What a grid without the toolkit experiences, and the minimum that closes each gap

Only the rows that are not Complete. "Experience" is what a grid with no website toolkit shows today; where it depends on what a viewer does
with a missing URL, the row says "not tried in a viewer". The minimum is the basic version ADR 0033 describes, not the toolkit's.

| # | Experience today | Minimum viable | Size | Depends on |
| --- | --- | --- | --- | --- |
| 1 | Accounts are made at the user server console, one command each. No web, no API | `POST /v1/users` and `halcyon-admin user create` (briefs 11, 12); the account service everything else calls | M (briefed) | admin API |
| 2 | The login screen's register link has nothing behind it; residents cannot sign up | One form served by the grid services process: name, password and an invite code the operator issued, or an approval queue (built: a name and a note, an operator approves, the applicant comes back for the password); no email; the account service creates the account; rate limited | M | grid services process, brief 11, row 7, brief 30 (throttle), shared store (counters) |
| 4 | A forgotten password cannot be recovered by the resident; the operator resets it (`reset user password`) | Operator reset stays; a one-time token page when the instant-message bridge can deliver the token (pointer below) | S after the bridge | the bridge, brief 11 |
| 5 | An operator blocks an account by editing `users` | `block` and `unblock` in the API and `halcyon-admin`, which also write the token not-valid-before marker and log the agent off (ADR 0020 point 1) | S, inside brief 11 | admin API |
| 7 | A new resident has a default appearance, an empty-ish inventory and no group; home is fixed | `[NewAccounts]` settings applied by the account service to every creation path: start region and home region by name, a default group by name, and a starter folder of the library account whose items are copied (through the inventory rules) and optionally worn | M | brief 11 (account service), row 14 |
| 9 | No terms page and no acceptance | A page from the grid pages module (row 45), linked from `[GridInfo]`; for self-registration a checked box and a stored acceptance time | S | grid services process (built: the acceptance is stored per account and version, asked at login with the viewer's own dialog and at sign-up with a box) |
| 11 | An offer, an acceptance or a decline sent to an offline agent is lost; the sender is told nothing | Stored and replayed by row 13's service, with the friendship dialogs in its allow-list **done 2026-11-17 (brief 37)** | in row 13 | row 13 |
| 13 | (Before brief 37.) The sample turned the module on with no URL: it logged "Module was enabled, but no URL is given, disabling" at start; an instant message to an offline agent answers the sender "Unable to send instant message. User is not logged in."; group invitations and notices to offline members are not delivered | The built-in offline message service (below) **done 2026-11-17 (brief 37): the process, the claim and acknowledge protocol, the region module and the end-to-end viewer tests; the sample turns it on, so a new grid has it** | L | grid services process, scaling rule |
| 14 | Groups fail until `[Groups] NativeProviderConnString` is set (the sample ships `SERVER`/`DATABASE` placeholders); a new resident is in no group | Default the provider's connection to the core database, say so at start-up and refuse nothing silently; the default group of row 7; offline invitations and notices through row 13; a viewer test with groups on | S to M | row 13, row 7 **done 2026-11-17 (brief 38): defaults to the core database, loud at start-up, an alert after; a new resident is still in no group (the default group of row 7 is brief 4)** |
| 15 | Not verified with members in two simulator processes: each process keeps its own session list in memory (`m_agentsInGroupSession`) | A viewer-harness test with two simulator processes and members in each; fix what it finds | M | the viewer test harness (brief 14), scaling rule (regions are exempt; the state is per simulator by nature) **done 2026-11-17 (brief 38): two simulator processes were run; nothing needed state shared between regions** |
| 16 | A group set on an item through the inventory service does not take | The inventory service reads `osgroupmembership` with a short, stated cache bound (ADR 0032 point 4) | S to M | scaling rule **done 2026-11-17 (brief 38 stage 4): the inventory service reads `osgroupmembership` with no cache (the bound is none)** |
| 17 | Group-owned objects and land cannot pay or be paid; contributions do nothing | Not in the baseline. Later, after row 37: a group ledger keyed by group id, payments by officers | L | row 37 |
| 20 | A profile shows no partner; the viewer's partner request goes to a web page that is not there | Optional: an instant-message proposal and acceptance that sets `users.partner`; not in the baseline | S | none |
| 23 | The Events tab lists nothing; "notify me" does nothing | Operator create, update and delete in the API; the two missing handlers (a stored reminder, a message when the event starts) | M | admin API |
| 26 | The world map has region names and positions but no images (not tried in a viewer) | **Map imagery comes from a map service supplied as a container image, not built here.** Halcyon's part is the feed (what a region publishes about itself and when), the liveness signal, the `[SimulatorFeatures]` URL wiring, the Compose entry and the per-region and per-user opt-outs for any live view. A tile module (each region renders a 256 by 256 top-down tile and sends it; the service stores it, builds the zoom levels on request and serves `map-<zoom>-<x>-<y>-objects.jpg`) is the fallback if no such package appears | L | grid services process, ADR 0007 and 0029, scaling rule (tile cache bound) |
| 28 | No auctions | Not planned | none | none |
| 36 | A parcel can be bought in the simulator, but the viewer's pre-flight has no server; `[GridInfo] economy` unset sends none (what the dialog then shows is not tried) | The grid services process answers the two names the viewer hard-codes (`landtool.php`: `preflightBuyLandPrep`, `buyLandPrep`; `currency.php`: a currency quote of "not for sale") from the same ledger | M | grid services process, row 37 |
| 37 | Every balance is 0 for ever, so nothing that costs money can happen | `economy grant` (a ledger transaction from the bank account) in the API and CLI, and a stipend (an amount at registration and at an interval, claimed by an idempotent insert); no real-money purchase | M | admin API, scaling rule (ledger writes in one transaction) |
| 38 | A resident has no history; the operator has SQL | `GET /v1/economy/transactions` for the operator | S | admin API |
| 47 | Only estate-wide messages | `POST /v1/announce`: a system message to every online agent, through the messaging server's presence list | M | admin API, messaging server (scaling.md: presence is its weak point) |
| 48 | `llEmail` does nothing while `[SMTP] enabled` is false | Left as it is: mail is skipped; the instant-message bridge is the replacement | none | the bridge |
| 49 | No email of offline messages | Skipped (the bridge) | none | the bridge |
| 51 | OAR and `backup` exist; the rest is undocumented | `docs/backups.md`: what to dump (MySQL core and region databases, WHIP, configuration), restoring, and an OAR schedule | S | none |
| 52 | "Report Abuse" sends a message nobody handles; nothing is recorded and the resident is told nothing | Handle `UserReport` and offer the report capability; store reporter, subject, region, position, category, summary and a screenshot asset id in a new table; list and close in the API; `show abuse` at the console | M | grid services process, admin API |
| 54 | Voice modules are off | Out of scope; ADR 0023 | none | none |

## Offline messages

### The toolkit's page and `OfflineMessageURL`

This is the module and the toolkit's page as read at toolkit version 0.9.7, for a grid on `OfflineMessageURL`, which still runs the page. On the wire the module speaks the toolkit's protocol unchanged. The module also speaks the built-in service's protocol, the legacy calls have a 15-second timeout, nothing is fetched from the page until the avatar is a root agent, and a reply the module cannot read is logged with the warning that the page may have deleted the queue.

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
- **Storing.** One POST of the `GridInstantMessage` as XML to `<url>/SaveMessage/` (`LegacyOfflineClient`), expecting a boolean. The request has no credentials and a 15-second timeout, and a reply that is not valid XML is turned into `false`. For a
  plain message the sender is told "User is not logged in. Message saved." or "Message not saved"; for the other kinds nobody is told.
- **Delivering.** When the viewer sends `RetrieveInstantMessages` at login the module waits for the avatar to be a root agent, POSTs the agent id to
  `<url>/RetrieveMessages/`, and raises `TriggerIncomingInstantMessage` for each message so modules such as groups see them. A reply that cannot be parsed is read as
  no messages, and logged with the warning that the page may have deleted the queue. Nothing tells the service which messages arrived.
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
    three bytes a character, so a message with an emoji is refused or cut. (Core upgrade 5 made `offlines.offlineMessage` and `fromAgentName` `utf8mb4`: on a database that has had it an emoji is stored.)
  - **No sender check.** The page accepts any POST from anyone who can reach it.
  - **Email.** It sends the message by email when `userpreferences.recv_ims_via_email` is set (the part that is skipped).
- **A group notice stored offline carries only its notice id**; the notice is rebuilt from `osgroupnotice` when it is replayed
  (`GroupNoticeBuckets`). Core upgrade 2 made `offlines.binaryBucket` `text` so the bucket fits.

### The built-in service

The service is the `offlines` table extended by a numbered core upgrade, a region
module that claims and acknowledges, a token, per-message expiry and caps. The protocol is [offline-messages/api.md](offline-messages/api.md); the
decisions are [ADR offline-messages/0001](offline-messages/adr/0001-offline-messages-service-and-storage.md); moving between the toolkit's page and the service is
[offline-messages/toolkit-coexistence.md](offline-messages/toolkit-coexistence.md).

- **A process of its own**, `Halcyon.OfflineMessages` (`src/Halcyon.OfflineMessages/`, image `halcyon-offlinemessages`, port 8008, internal, never published), on the shared library `Halcyon.ServiceHost`
  ([service-host.md](service-host.md): health endpoints, the shutdown drain, TOML and environment configuration, the region token). `scaling: shared-state` (MySQL), tested with two real copies over one database. `[OfflineMessages]` in
  `offlinemessages.toml` ([configuration.md](configuration.md)); there is no `enabled` key (a grid that does not want it does not start the process).
- **Storage**: core upgrade 6 (`offline-messages`) adds `id` (the primary key), `expiresAt`, `claimId`, `claimUntil` and `attempts` to `offlines`, widens `fromAgentName` to 64 characters and adds the `offlinesenderrate` table. The page's
  four statements run unchanged against it (a canary).
- **The wire**: JSON under `/offline/v1/` (`store`, `claim`, `ack`, `stats`, `status`), `Authorization: Bearer`, golden files for every reply.
- **Delivery**: at login the region waits for the avatar to be a root agent (nothing is claimed before), claims, hands each message to the scene in order, and acknowledges what it handed over; only then is a row deleted. A region that dies
  loses nothing (the lease lapses and the next login claims again); the honest bound is at-least-once ([api.md](offline-messages/api.md), "Delivery, in plain words"). Claimed again once after 30 seconds, for a message stored while the first pass ran.
- **What is stored**: ordinary messages (30 days), friend and inventory offers and answers, group invitations and notices (90 days; a notice carries its notice id and is rebuilt from `osgroupnotice`), messages from objects (7 days).
  **Never**: typing, teleport requests and lures, group chat.
- **Limits**: 200 messages a mailbox, 20 from one sender to one recipient, 60 stores an hour from one sender, 2,048 bytes of text and of bucket, an allow-list of dialogs, a token. At the cap an ordinary message or an offer or notice makes room
  by removing an unclaimed ordinary message; the offers, invitations and notices together may hold half of a mailbox.
- **The region**: `[Messaging] OfflineMessageService` and `OfflineMessageToken` for the service, `OfflineMessageURL` for the toolkit's page (its XML protocol kept, with a 15-second timeout, the same root-agent wait and, opt-in,
  `OfflineMessageURLCompat = "toolkit"` for the bare-ampersand loss); both set is a conflict and the module does not run; neither set is off with one warning naming both. **The sample sets the service's address**, so the packaged grid has offline
  messages with no URL typed (ADR 0033 point 6; this is how a baseline feature "works with no URL set").
- **Metrics**: like every service on the host it exports OTLP when `[Metrics] otlp_endpoint` is set, as `halcyon-offlinemessages` ([metrics.md](metrics.md)); it records the runtime and HTTP server meters only and adds no instrument of its own.

**In detail.**

1. **The token** is `[OfflineMessages] token` (and `OfflineMessageToken` in the region); the API page is `docs/offline-messages/api.md`.
2. **The region waits for the root agent first, then claims**: it holds no lease while waiting and no claim is made for an avatar who never arrives.
3. **Every claim counts one attempt.** A message handed out `max_attempts` (3) times and not acknowledged is no longer claimed and stays until it expires; a message that fails in the region costs one attempt a login,
   however many rounds the login makes.
4. **The hourly limit is a table**, `offlinesenderrate`, in fixed one-hour windows, not a count from `messageTimestamp` (a count of rows forgets a sender who sends, is delivered and sends again). A burst at the edge of an hour can double.
5. **The caps are a bound, not a lock.** A cap can be exceeded by at most the number of stores for one recipient in flight at the moment (measured: a cap of 10 under 100 stores in waves of ten left 10 to 19 rows). The strict single statement deadlocks under InnoDB's locks, so it
   is not used.
6. **Making room**: a mailbox at the cap makes room for an ordinary message or an offer or notice, never for a message from an object; room is made by removing a plain message first, then an object message, never one a region holds and never an offer, invitation or notice.
7. **The allow-list is by dialog name and the claim enforces it too**, so a row the toolkit wrote of a dialog the service never stores (a lure) is never handed out. `TaskInventoryOffered` is stored (an object giving an item).
8. **A recipient check**: a message for an id that is not an account is refused `unknown_recipient`, so a flood of junk rows for ids that never log in is not stored.
9. **Order**: ids are the order stored; one sender's messages stay in order because the region stores them one at a time for a pair (the message transfer module's grid send chains per pair as well). Two senders' messages have no defined order between them.
10. **The page's rows**: `expiresAt IS NULL` expires at its own timestamp plus `ttl_days_system`; the service turns the page's `&lt;` back into `<` for those rows only.
11. **A neither-set grid**: neither set means off for a hand-written configuration; the packaged grid is not that case because the sample sets the service.
12. **`stats`, not a status count**: `GET /offline/v1/stats` (`stored`, `claimed`, `expired`, `exhausted`) is for an operator; `status` says only which service and contract answer.

**Not built.** **Email of offline messages** (skipped; the instant-message bridge is the replacement). **A per-region token** (one token opens every
mailbox, ADR 0033's accepted position; [api.md](offline-messages/api.md), "Trust model"). **The service speaking the page's XML protocol** (no region needs it; the bridge is its own legacy-protocol endpoint; the bridge and the built-in service are exclusive on a grid, and the bridge has no mode that calls the service, ADR messaging/0001 Amendment 5).
**The shared store** (not needed). **Instruments of its own** (counts of stores, refusals and claims would be the first; none exists).

### A grid that keeps using the toolkit's page

`OfflineMessageURL` is read, and when it is set the module speaks the toolkit's protocol (`POST text/xml` to `<url>/SaveMessage/` and `<url>/RetrieveMessages/`, the `<UUID><Guid>` body, a boolean
reply, the whole queue returned and deleted by the page) with the bytes unchanged; `OfflineBucketTransportTests` and the module's tests serve the page's replies and check what the module sends and accepts (ADR 0018). The table changes are additive or widening, so the
page and the service can read the same rows, which makes moving from one to the other a change of settings plus one upgrade, and **back** needs a drain first (the service's rows are not safe for the page's reply): all of it, and the guarantees that belong to
the service and not to the page, is in [offline-messages/toolkit-coexistence.md](offline-messages/toolkit-coexistence.md).

## What could not be verified

- **A viewer's behaviour when a URL is missing.** What the buy-land dialog, the splash panel, the destination guide and the
  world map show with no economy, welcome, destination or tile URL was not tried: the rows say "not tried in a viewer". No grid
  was started for this page.
- **Group chat across two simulator processes** (row 15) was run (delivery, a dropped session, a member without the power); the participant list across processes and a member's re-invitation after a region change were not.
- **With no `[Economy]` section** `AvatarCurrency.Initialize` dereferences the section (line 108) and would throw; the test and
  Compose grids avoid it because the sample, which they load as the master file, has one. A grid that supplies its own full
  configuration without the section was not tried.
- **Whether the friend accept and decline paths give the offerer a calling card after an offline replay** was read, not run.
- **The toolkit** was read at version 0.9.7 only. Its cap of 51, delete after reply, `<` replacement, and the absence of
  `mute.aspx` and of any write to `events` were confirmed in that source (`offline.aspx.vb` lines 201, 225 and
  445; the page list). A grid running another version may differ.
- **The size estimates** are estimates in the sense of [scaling.md](scaling.md); none was prototyped.
