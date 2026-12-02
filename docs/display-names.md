# Display names

Halcyon offers Second Life's display names to the target viewers ([ADR 0022](adr/0022-viewer-support-target.md), handoff brief 20 item 1): a resident may give their avatar a name of their own choosing that every
viewer draws beside the account's name ("Captain Nemo (ada.lovelace)"), change it now and then, and reset it. **The legacy name stays the account's identity everywhere on the wire** (below).

Every claim about Second Life or a viewer carries a level: **Documented** (read in the viewer's source, with the file and function, or on the wiki), **Recalled** (believed, not read; nothing here rests on a
Recalled claim for a behaviour that matters without saying so) or **Measured** (run in Second Life). **None is Measured yet**: the check request `20-display-names` (a procedure, for the owner's next visit to Second Life)
is written. The viewer read is Firestorm's `master` (the OpenSim build), on 2026-11-20.

## What a viewer does

**Documented** (Firestorm: `llavatarnamecache.cpp`, `requestNamesViaCapability`, `handleAvNameCacheSuccess`, `nameExpirationFromHeaders`; `llavatarname.cpp`, `LLAvatarName::fromLLSD`, `fromString`;
`llappviewer.cpp`, `LLAppViewer::updateNameLookupUrl`; `llviewerdisplayname.cpp`, `LLViewerDisplayName::set`, `LLSetDisplayNameReply`, `LLDisplayNameUpdate`; `llfloaterdisplayname.cpp`, `onSave`, `onReset`,
`onCacheSetName`; `llpanelprofile.cpp`, `LLPanelProfileSecondLife::onAvatarNameCacheSetName`; `llviewerregion.cpp`, the capability names; `skins/default/xui/en/notifications.xml`):

- **`GetDisplayNames`.** The viewer asks `GET {capability}/?ids={uuid}&ids={uuid}...`, as many ids as fit in about 3500 characters of URL (about 88), 0.1 second apart at the fastest. The answer is
  `{ agents: [ { id, username, display_name, legacy_first_name, legacy_last_name, is_display_name_default, display_name_expires, display_name_next_update } ], bad_ids: [ id ] }`. A `bad_ids` entry (or a failed request) makes
  the viewer fall back to the legacy name for a minute. It keeps a name for the time in the answer's `Cache-Control: max-age`, an hour when there is none. A blank `display_name` is read as the user name.
- **No capability, no display names.** The viewer's name cache has a lookup address only while the region offers `GetDisplayNames`; without it every name is the legacy name, and the name-change dialog's save and reset
  say "could not set your display name" (`hasNameLookupURL`). That is how a grid tells viewers it has none.
- **`SetDisplayName`.** The viewer `POST`s `{ display_name: [ old name, new name ] }` (new name empty to reset; the user name also resets). The HTTP answer is not the outcome: **the outcome comes on the event queue** as
  `SetDisplayNameReply`, a body of `{ status, reason, content }` where `status` 200 is success and `content.display_name` the name; on failure `content.error_tag` names one of the viewer's own notifications
  (`AgentDisplayNameUpdateThresholdExceeded`, `SetDisplayNameBlocked`, `AgentDisplayNameSetInvalidUnicode`, `AgentDisplayNameSetOnlyPunctuation`, `AgentDisplayNameSetBlocked`, `SetDisplayNameFailedLength`,
  `SetDisplayNameFailedGeneric`) and `content.error_description` may carry a text by language. A **409** makes the viewer drop its cached name and ask again: the old name it sent was not the current one.
- **`DisplayNameUpdate`**, also on the event queue: `{ agent_id, old_display_name, agent: { the same record } }`. The viewer puts the record in its cache whatever the recipient's relation to the agent, shows a
  "X is now known as Y" notice (an option in Firestorm) and refreshes the name tag.
- **The wait.** The viewer disables the change dialog while `display_name_next_update` is in the future and shows the date; a date **more than a year ahead** makes it say "you cannot change your display name"
  (`onAvatarNameCacheSetName`): that is how a block is told.
- **The length.** The dialog refuses a name of more than **31 characters** (code points, not bytes) before it asks (`onSave`).

## What Halcyon does

The module is `DisplayNamesModule` (`src/Halcyon.Region/CoreModules/Avatar/DisplayNames/`), one per region, reading and writing the grid's core database so that every region answers alike.

| | |
| --- | --- |
| Offered when | `[DisplayNames] Enabled` (default `true`) and `[Startup] core_connection_string` is set. Off, **neither capability is offered** and every viewer shows legacy names. |
| A name's record | `id`, `username` (the lower case `first.last`, or `first` for the placeholder last name "Resident", as `LLAvatarName::fromString` makes it), `display_name`, the legacy first and last names, `is_display_name_default`, `display_name_expires` (now plus `CacheSeconds`), `display_name_next_update` (when the next change is allowed). **An account with no display name shows its legacy name** ("First Last", or "First") with `is_display_name_default` true. |
| The batch | At most `MaxIdsPerLookup` (100) distinct ids; **more is refused whole** with `400` (not trimmed: a partial answer would be a way to walk the accounts), more than twice that many even before duplicates are removed. An id that is not an account, or the null id, is in `bad_ids`. An agent may ask `LookupsPerMinute` (120) times a minute, then `429`. |
| Cache | `Cache-Control: max-age=` `CacheSeconds` (600): the longest a viewer in another region holds a name that has changed (see "Who is told"). |
| A change | `POST` as above; the answer is `200` (or `413` over 4 KiB, `400` for a malformed body, `429` over `ChangeRequestsPerMinute` (6) a minute, good or bad), the outcome is the event. |
| The old name | Must be the name the account shows now; else status **409**, nothing changes. |
| The new name | Trimmed; every run of space-like characters inside is one space; at most `MaxLength` (31) characters; **refused, never mended**, when it has a control, bidirectional embedding, override or isolate, direction mark, zero-width, private-use, unassigned or unpaired-surrogate character (the sanitiser the group names use, `GroupText`, which the environment names' rule also follows: [environment.md](environment.md)), so nobody ends up with a name they did not type; a zero-width joiner that holds an emoji sequence together is kept. **The name is normalised to NFC** (not the compatibility forms) before it is checked and stored, so a precomposed and a decomposed spelling are one name, and the length is counted after it. **The characters that draw nothing but pass for letters are refused wherever they are**: the Hangul fillers U+115F, U+1160, U+3164 and U+FFA0, the braille blank U+2800, the Khmer inherent vowels U+17B4 and U+17B5 and the Mongolian vowel separator U+180E, so a name cannot be made of nothing or padded with it; **a run of more than three combining marks (Mn, Mc, Me, counted in the decomposed form) is refused**, so a name cannot be a stack of marks that draws over its neighbours. **It must have a letter or a digit** (an emoji alone or punctuation alone is refused, as Second Life's notification says). **No banned-word list.** Not unique: two residents may have the same display name, and a display name may equal someone else's legacy name; every viewer shows the user name beside it. |
| Reset | An empty name, the account's legacy name or its user name. It **does not wait and does not start a wait**: the row stays, so a resident cannot change, reset and change again to get round the wait. |
| The wait | `ChangeIntervalDays` (default **7**, 0 to 364; 0 is no wait) from a change, counted on the database's clock, so that regions whose clocks differ agree. Inside it: status 403, `AgentDisplayNameUpdateThresholdExceeded`. A change to the name the account already has is a success that changes nothing and starts no wait. |
| A block | An operator's block (below) makes `display_name_next_update` the largest date, so the viewer says "cannot change"; every change and reset is refused with `SetDisplayNameBlocked`. |
| The reply | `SetDisplayNameReply` to the agent who asked. A too-long name has no notification of the viewer's that carries the length, so its reply has `error_description.en` and the viewer shows its generic failure in other languages. |
| Who is told | On a change, `DisplayNameUpdate` goes to **every viewer in the region** (the root agents, and the child agents that see across the border; the changing agent's own among them). It is not sent to a friend in another region, or to anyone who is not in the region: **their viewer asks again when the name it holds expires**, so a name is at most `CacheSeconds` (10 minutes) out of date there. No event is sent for a request that changed nothing. |

### Settings

`[DisplayNames]`, all optional ([configuration.md](configuration.md#displaynames)): `Enabled`, `ChangeIntervalDays`, `MaxLength`, `CacheSeconds`, `MaxIdsPerLookup`, `LookupsPerMinute`, `ChangeRequestsPerMinute`.
The sample is `bin/Halcyon.sample.toml`.

### Storage

Core upgrade 16 adds one table, `display_names` ([database.md](database.md)): `agent_id` (primary key), `display_name` (`varchar(64)`, `utf8mb4` with `utf8mb4_unicode_520_ci` written out, empty for none),
`changed_at` and `next_change_at` (seconds, the database's clock; 0 for never; `4294967295` for blocked). **The `users` table is not changed.** No row means no display name and no wait; the first change makes the row.
Every write is one conditional statement (the wait and the old name are in its `WHERE`), so regions may race and exactly one wins. A grid whose database has not had the upgrade has no display names: **a region looks for the table when it loads, logs one warning and does not offer the capabilities** (viewers show legacy names), instead of answering `500` to every lookup;
run `hc-database --upgrade --type core` before the regions start, or restart a region after it. A database that cannot be asked at that moment is not taken for one without the table: the capabilities are offered, and a lookup fails as a database failure does.

### Moderation

A grid operator resets a name, or blocks an account's changes, in the table; there is no web page for it and no console command (there is no remote console). **A typed administration route
(`PUT`/`DELETE /v1/users/{id}/display-name`, a scope of its own, a `halcyon-admin` command and an audit line, as ADR 0037 does for the other operator tasks) is not built; it is the owner's to schedule**, and a
brief for it would name the table and the two statements below.

```sql
UPDATE display_names SET display_name = '', next_change_at = 0 WHERE agent_id = '<uuid>';          -- reset the name, allow a change again
UPDATE display_names SET next_change_at = 4294967295 WHERE agent_id = '<uuid>';                     -- block this account's changes (the row exists after the first change; INSERT one for an account that has none)
```

A region reads the table at every request, so either takes effect at once (a viewer that holds the old name asks again within `CacheSeconds`).

### Searching by name: `AvatarPickerSearch`

Handoff brief 20 session C item 8. The viewer's avatar picker (Firestorm `llfloateravatarpicker.cpp`, `LLFloaterAvatarPicker::find`, `findByNameCoro`, `processResponse`; **Documented**, `master`, 2026-11-20) asks
`GET {AvatarPickerSearch}/?page_size=100&names=<text>` (the text escaped, each period turned into a space) when the region offers the capability, and sends the `AvatarPickerRequest` message otherwise. The answer is
`{ agents: [ the records GetDisplayNames gives ] }`; a `400` is shown as an error text, and a search by UUID goes to `GetDisplayNames`. **It is offered with the other two capabilities** (`[DisplayNames] Enabled`): without them a
viewer is on the message, which finds legacy names only.

| | |
| --- | --- |
| What is searched | **Legacy names: the user service's own search, the one the `AvatarPickerRequest` message uses** (`GenerateAgentPickerRequestResponse`: a first and last name prefix, or one prefix against either name; at most 100), so the two ways agree. **Display names: a prefix match** on the stored names (`display_names`, case and accent blind as the column compares; an account with no display name is found by its legacy name). **The two halves get different text** (`PickerNameText`, in the framework, which the region's user-data plugin and the user data layer use too, so they cannot disagree; changed by brief 62, [unicode.md](unicode.md)). **The legacy half** gets the text cleaned as the legacy search cleans it: periods become spaces, then **only ASCII letters and digits and the one space between a first and a last name are kept** (a run of spaces is one, none at either end; every other character is dropped without separating words, so "jo-hn" is "john"), so a `%` or `_` a resident types never reaches it as a pattern; and it is asked only when at least two of those are left. **The display half** gets the text **as typed** (`PickerNameText.Typed`: periods and runs of white space one space, composed to NFC, every other character kept); the store escapes `%` and `_` as before (`DisplayNameStoreSearchTests`), so none is a pattern there either. Each account is listed once, legacy matches first, at most `page_size` (1 to 100; anything else is 100). The display half is asked only when the legacy half left room (fewer than `page_size`). |
| What is answered | **Only the public record `GetDisplayNames` gives anyone**: id, user name, display name, legacy names, `is_display_name_default` and the two dates. No email, flags, home or login time. Whether an account is listed in the directory (the UDP path ignores that preference as well) is not consulted. |
| Bounds | **A text with fewer than 2 letters or digits of any script finds nothing** (an empty answer, not an error, and no store is asked: "!!", "%%", "__" and two emoji have none, "a!" has one; "éé" has two and searches the display names, not the legacy side; one letter would list a slice of the grid, and the legacy side used to turn a text with nothing left into the pattern `LIKE '%'` and list the first hundred accounts: see "The user data layer" below); of more than 64 characters, or with a control character, is `400`; an agent may search **20 times a minute**, then `429` (per region instance, as the limiters above). **At most 4 display-name queries run at once in the whole process** (a `SemaphoreSlim` shared by every region of the process, no waiting): a search that would be the fifth is refused with `429` and a `Retry-After`, so a flood cannot take the shared MySQL even through many regions' separate rate budgets (a child agent has a budget in each region it sees). A display-name store that fails is `500` and logged with the exception's type, never an empty answer, and never the text searched for. **The legacy half's failure is not seen:** see "What a failure looks like" below. |
| Cost | The legacy half is the user service's search (a prefix match on `users`, as the message always did); the display half is one `SELECT ... LIKE 'prefix%'` on `display_names`, **whose `display_name` column is not indexed, so it reads the table** (a row for each account that ever changed its name). It is made only when the legacy half did not fill the page, and at most 4 at once per process. **Estimated, not measured here: roughly 10 to 30 ms for a scan of 100,000 rows**, so a grid with a few thousand changed names will not feel it and a grid with a million will (a quarter to a third of a second a search, 4 at once at most). **The next step when a grid has many names is an index on `display_names.display_name` (a core upgrade, a prefix index that the `LIKE 'prefix%'` can use)**; it is not built, because no grid has the numbers that need it. The accounts found are read in **one** batch of two statements. No schema change. |
| What a failure looks like | **The display half's database failing is a `500`.** **The legacy half is the region's call to the user server (`get_avatar_picker_avatar`, 3 seconds), and the region's user-data plugin (`OGS1UserDataPlugin`) turns a failed call (a `WebException`) into an empty answer with one Warn line, as the `AvatarPickerRequest` message always did**; the capability cannot tell that from a name nobody has. So **a user server that is down gives the display-name matches only, and the region log says why**; it is not a `500`. (The interface carries a list and no error, so telling would change `IUserDataPlugin`, `IUserService`, `CommunicationsManager` and the scene's service for one call; the documentation says what it does instead.) |
| Tests | `AvatarPickerSearchTests` (`tests/Halcyon.Region.Tests/CoreModules/`: the rules over fake stores: both halves, once each, the period form, the bounds, one batch, the cleaned text both halves get, "!!", "%%", "__", "éé" and the others finding nothing without a store being asked, the display half skipped when the legacy half fills the page, the cap of concurrent queries and its refusal without waiting, the place given back when a store throws, the UDP path's plugin asking the user server nothing for a text with nothing in it, the record), `PickerNameTextTests` (`tests/Halcyon.Framework.Tests/`: the cleaning, and the statement the user data layer builds: no statement for a text with nothing in it, an empty word never a wildcard), `AvatarPickerUserDataTests` (`tests/Halcyon.IntegrationTests/`, MySQL: the data layer finding nothing for "", "%", "!!", "__" and "éé", where it found the first hundred accounts), `DisplayNameStoreSearchTests` (MySQL: the pipe (the escape character), a backslash, a percent sign and an underscore in a stored name are characters of the prefix, not patterns or escapes) and `AvatarPickerSearchCapabilityTests` (`tests/Halcyon.ViewerTests/`: a real region and MySQL: a legacy prefix with the record's fields and nothing more, the UDP search finding the same account, a display name prefix, "Z%" and "Ze_ra" finding nothing, a text with nothing to search for finding nothing by the capability and by the message, the page size and text bounds, a flood). |

**The user data layer (the legacy half's root).** `MySQLUserData.GeneratePickerResults`, which the user server runs for the capability's legacy half and for the `AvatarPickerRequest` message and the people search alike, stripped each word to ASCII letters and digits and
then built `username LIKE 'word%'`: **a word with nothing left was `LIKE '%'`, which matches every account**, so "!!", "%%", "__", "éé" or an empty text listed the first 100 accounts, and a text such as "!! a" listed every account whose last name starts with "a". It now
builds **no statement, and finds nothing**, for a text with no word left, and **drops an empty word** (so "!! a" is the one word "a"). **This changes the UDP message too** (the picker, and "Search > People" with a text of no letters or digits, which used to list accounts, now finds nothing, and a text with a leading
junk word searches the rest as one word): see [upgrading.md](upgrading.md) and [compatibility.md](compatibility.md). **Changed by brief 62 (2026-11-20, [unicode.md](unicode.md)): the display half is no longer cleaned to ASCII.** It is searched with the text as typed (`PickerNameText.Typed`: periods and runs of white space one space, composed to NFC, every other character kept; the store escapes `%` and `_` itself), so a display name that begins with a letter outside ASCII is found by it ("Éric" is found by "Éric", and a name in a script with no ASCII letter is found at all). The legacy half still gets the ASCII letters and digits of the text (account names are ASCII), and is asked only when at least two of those are left. **The two-character minimum now counts letters and digits of any script** (`PickerNameText.SearchableCharacters`: "éé" and two CJK characters are searches, "!!", "%%", "__" and two emoji have none and find nothing without a store being asked).

### The account name anchor

**An unambiguous anchor always exists**: the account name is unique (by confusable skeleton since handoff brief 62 part B, [unicode.md](unicode.md#look-alike-names)) and immutable, and the server sends it with every display name (`username` in the `GetDisplayNames` record, lower case `first.last`, or `first` for a
single-name account). The viewer decides whether to show it. **Documented** (Firestorm: `FSCommon::getAvatarNameByDisplaySettings`, `fscommon.cpp`): with **`UseDisplayNames`** on, the setting **`NameTagShowUsernames`** ("Show usernames in name tags" in Preferences, User Interface, Name Tags) makes name tags, the chat history,
the radar and the people lists show "Display Name (username)" (`LLAvatarName::getCompleteName`) instead of the display name alone. A resident who wants to know who a name tag really is turns it on, and an operator who finds a decorated display name too convincing asks the resident to.

**Display names are not held to the look-alike rule** (owner, 2026-11-20): many people decorate theirs with characters from other scripts, so mixed scripts, a display name that looks like an account's user name and one that matches a reserved name pattern are all allowed, and they keep the rules built here (NFC, refusals of
invisible and blank-looking characters, stacked marks). `halcyon-admin names lookalikes --name NAME` lists the display names whose skeleton equals a name, so an operator who gets a report can find them; a read restricts nothing, and resetting a display name is still SQL (not built as a typed route: [unicode.md](unicode.md#operator-tools)).

### What does not change: legacy names stay the wire identity

A display name is a label. **Chat, instant messages, group notices, the friends list, calling cards, offers, the avatar picker's own list (the `AvatarPickerSearch` capability above also finds a display name, and answers the record the viewer draws it from), search and every `from` name the region sends carry the legacy name as before**; the
viewer draws the display name itself, from its own cache, over the legacy name it was sent. So a display name never reaches a log, a mute list, a ban list or an object's chat, and a resident cannot impersonate
another in any text the region writes; the hostile-input rules above protect the viewer's own drawing. **The one place a script sees a display name is the four name functions below**, which return it only when a
script asks for it by name; `llKey2Name`, `llDetectedName` and `llGetObjectDetails` still carry the legacy name.

### What a script sees

Owner decision (2026-11-20): `llGetDisplayName` and `llRequestDisplayName` answer the display name, as Second Life does, and `llGetUsername` and `llRequestUsername` its user name (lower case, `first.last`).
They were the legacy name before ([upgrading.md](upgrading.md#lsl-names-llgetdisplayname-and-llgetusername-answer-what-second-life-answers-script-visible-nothing-to-run)). Levels as above: the wiki is **Documented** (the LSL wiki pages
`llGetDisplayName`, `llRequestDisplayName`, `llGetUsername` and `llRequestUsername`, read 2026-11-20); nothing here is **Measured** yet (the check request `20-lsl-names` is written).

| Function | What it answers | Level |
| --- | --- | --- |
| `llGetDisplayName(key)` | The display name of an avatar **in the region** (a root or a child agent); **an empty string** for a key that is not such an avatar: a bad key, the null key, an object, an avatar elsewhere. An account with no display name gets its legacy name, with the placeholder last name "Resident" left out (`DisplayNameRules.LegacyName`): the same string `GetDisplayNames` gives as `display_name`, because both read the one record (`AgentNames.EffectiveDisplayName`). | The wiki: "an empty string" for a key not present in or known to the region (Documented); the same record as the capability (Halcyon's design, tested). Second Life also answers for a child agent and "for a short period after the avatar leaves" (Documented): Halcyon answers for child agents too and not after. |
| `llRequestDisplayName(key)` | By `dataserver`, the same name for **any avatar on the grid**, in the region or not, online or not; the legacy-derived name when none is stored. A key that is not an account, a bad key or the null key is answered with an **empty string**. | The wiki: the avatar need not be in the region or online (Documented); "if the request fails for any reason, there will be no error notice or dataserver event" (Documented): **Halcyon answers empty instead of staying silent**, so a script that waits is not left hanging; the owner's instruction, and the check request asks what Second Life does. |
| `llGetUsername(key)` | The user name of an avatar in the region: lower case, `first.last`, and **the first name alone when the last name is "Resident"** (`DisplayNameRules.UserName`, which is also the capability's `username`). Empty for a key that is not such an avatar. It was "First Last". | The wiki: "If the avatar's lastname is "Resident", only the firstname will be returned" with the example "joe" not "joe.resident" (Documented); lower case and a dot between the names: Documented in the viewer (`LLAvatarName::fromString`, the same rule the capability's `username` follows; the wiki page for the function gives no general format). |
| `llRequestUsername(key)` | By `dataserver`, the user name of any avatar on the grid; empty for a key that is not an account or not a key. | The wiki: the event is not raised if the id is not an avatar (Documented): Halcyon answers empty, as above. |

**The delay is 0.1 s in the two requests, a deliberate difference.** The wiki gives a forced delay of 0.0 seconds for all four (Documented), and the old code slept 0.1 s in the two requests. Halcyon keeps the 0.1 s: a script that asks for names of random ids in a loop costs one database read each and could evict the hot entries of the lookup's memory below, and the sleep is the cheapest bound. The memory below still bounds repeats of one id. **The check request asks what Second Life does**; if it is 0, the cost to reconsider is one constant (`NameFunctionDelay` in `LSLSystemAPI.cs`) weighed against that flood.

**Where the names come from.** The region's `DisplayNameDirectory` (`src/Halcyon.Region/CoreModules/Avatar/DisplayNames/`), registered by the module that offers the capabilities, so there is one lookup and one rule.
It reads `DisplayNameStore` (two `SELECT`s, as the capability does) and **keeps what it read for 30 seconds in a memory of at most 2048 names** (two generations of 1024: when the newer is full the older is dropped), misses
included, so `llGetDisplayName` in a loop is one read, and a made-up key asked for again is not another. A change made through **this region's** capability drops the name at once; a change made in another region is seen by
this region's scripts within 30 seconds (the viewer's own cache is `CacheSeconds`, 10 minutes). The capability itself does not use the memory: it reads the table at every request, as before. A script never sees a database
error: a name that cannot be read is answered with the legacy name (the get) or an empty string (the request), and the log gets one Debug line with the exception's type.

**With display names off** (`[DisplayNames] Enabled = false`, no core connection or no table), there is no lookup: `llGetDisplayName` answers the legacy name (as the viewers show), and `llRequestDisplayName` the legacy name
from the user service. `llGetUsername` and `llRequestUsername` do not depend on display names and answer the user name either way.

**Getting the legacy name.** `llKey2Name(key)` still answers "First Last" for an avatar in the region (and an object's name for an object). There is no function for the legacy name of an avatar elsewhere.
A script that compared `llGetDisplayName` or `llGetUsername` with a stored "First Last" must use `llKey2Name`, or compare against the new form.

## Security

- **Who writes what.** A capability belongs to one agent and can only change that agent's name; the agent id is the capability's, never the request's. There is no way to name another account.
- **Rate.** The wait bounds accepted changes (one per interval); `ChangeRequestsPerMinute` bounds the attempts. A flood of changes is bounded by the number of accounts (one event to a region per account per interval).
- **Enumeration.** `GetDisplayNames` answers any account's names, as Second Life's does (a display name is public, and the legacy names are what every viewer already learns from the `UUIDNameRequest` message), bounded
  by the batch size and the rate above. It returns names and dates only: no email, flags, home region or login time.
- **Request size.** The change request is read to at most 4 KiB (`RestStreamHandler.MaxRequestBytes`); a name longer than 512 characters is not scanned.
- **Logging.** The region logs the agent id and the exception's type for a failed request; never a name, an id list or a capability URL.

## Second Life: what is Recalled

**Recalled** (the check request `20-display-names` asks): the interval in Second Life is 7 days (the wiki page "Setting your display name"); a reset to the user name in Second Life counts as a change
for the wait (Halcyon's does not: the original viewer code, commented out in Firestorm's `onReset`, says a reset should be allowed even while the dialog is locked, which is **Documented**, and what the server does is Recalled);
Second Life sends `DisplayNameUpdate` to friends and to the avatars near; its server refuses banned words. Halcyon chose each as above because it is the simpler rule, not because it was measured.

## Known limits

- **The limiters are per region instance.** The lookup and change counts live in the region process that served the request, so each region an agent visits gives it a fresh budget. What bounds the changes themselves is the wait,
  which is in the database and so shared by every region.
- **A fixed window.** A count is a window that starts at the agent's first request, so an agent can make twice the limit within a few seconds across a boundary (`AgentRateLimiter`): the limits guard the database, not a burst of two.
- **Case and accents in the old-name check.** `display_name = ?expected` is compared under `utf8mb4_unicode_520_ci`, which ignores case, accents and more; a request whose old name differs from the stored one only that way is taken
  as current. It is a request for the same account's name, so it is harmless.
- **Group names are not held to the filler and mark rules.** The sanitiser that group names use (`GroupText`) is shared and was not changed: a group name can still be a Hangul filler or a stack of marks. Whether it should is a
  separate decision.

## Tests

`DisplayNameRulesTests` (every case of the filler, mark-stack and NFC rules) and `DisplayNameEventsTests` (`tests/Halcyon.Region.Tests/CoreModules/`: the name rules with hostile and international input, the settings' bounds, the rate limiter, the event bodies and error tags);
`DisplayNameTests` (`tests/Halcyon.ViewerTests/`: a headless viewer on a real region: the batch and its bound, the cache header, a change with its reply and the other viewer being told, the conflict, the wait,
reset, an operator's block and reset, hostile names, two simultaneous changes from one agent with exactly one winner, a request flood, the setting off); `DisplayNameStoreRaceTests` and `DisplayNamesSchemaTests` (`tests/Halcyon.IntegrationTests/`, MySQL: sixteen simultaneous writes with one winner; a database without the table offers nothing); `AgentRateLimiterTests`; `DisplayNameDirectoryTests` (`tests/Halcyon.Region.Tests/CoreModules/`: the lookup's memory, its bound, its time and the forgetting) and `NameFunctionTests` (`tests/Halcyon.Scripting.Tests/`: the four functions on a scene with a present avatar, bad keys, the delay and the agreement with the capability's record, one through the compiler and the VM). The SQL is run by those tests against MySQL; `SchemaUpgraderTests` and `HalcyonDatabaseToolTests` hold the upgrade.
