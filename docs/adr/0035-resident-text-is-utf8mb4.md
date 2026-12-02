# 0035. A resident's text is stored as utf8mb4

- Status: Accepted (2026-11-18, the owner)
- Date: 2026-11-16
- Decided by: the owner (stored-data changes accepted on this branch; the choices below were the worker's and the owner accepted them on 2026-11-18)
- Refines: 0017, 0018 (the compatibility contract and the schema canary: a deliberate schema change is allowed, with its upgrade path)
- Numbering: the root series has planned numbers 0030 (handoff brief 31) and 0034 (handoff brief 34, the shared-store record) that are not written yet; they are filled when those records land, which is why this one is 0035.

## Context

Every table in both schema dumps was MySQL's three-byte `utf8` (`utf8mb3`), and the data layer's `ISimpleDB` ran `SET NAMES utf8`. An emoji or any
character outside the Basic Multilingual Plane needs four bytes. Verified by running (MySQL 8.4): with a session that says `utf8` a loose `sql_mode`
cut the value at the first such character (`x<emoji>y` became `x`), with one that says `utf8mb4` it stored `?`, and a strict one refused the write
(error 1366). So a group notice, a group name or charter, a role title, an inventory item name, profile text, an offline message, a prim's name or hover text
was cut at the first emoji. Found by the first run of the headless viewer tests (brief 38) and refused in one place as a workaround (brief 23).

## Decision

1. **Only resident text moves; identifiers stay; and it is done per column.** 49 columns (39 in 20 core tables, 10 in 4 region tables) become `utf8mb4`; every other character
   column keeps `utf8mb3` and its collation, and no table default changes. Account and region names (`users.username`, `lastname`, `regions.regionName`) stay three-byte on purpose: the login lookup,
   the unique key on the name columns and the rule that trailing spaces do not count depend on their collation (an emoji in such a name is still not stored; a lookup for one finds nothing, without asking the server).
   The website toolkit reads and writes both kinds and joins core to region tables on identifier columns, so identifier columns do not move. `ALTER TABLE ... CONVERT TO CHARACTER SET` is not used (it also converts identifiers and may promote `text`).
   `TextColumns.tsv` classifies every character column of both schemas and `TextColumnTests` fails by name for one that is unclassified or wrong.
2. **The collation is `utf8mb4_unicode_520_ci`**, written out. Rejected: `utf8mb4_general_ci` (every four-byte character equals every other: two bot outfits named with different emoji would be one key), `utf8mb4_0900_ai_ci` (MySQL 8's default; it does not ignore trailing spaces,
   which the login lookup and the throttle rely on), `utf8mb4_bin` (case-sensitive). It keeps case and accent insensitivity and PAD SPACE; it makes some more characters equal (kana of either type, full-width forms, `ø`/`o`, `ł`/`l`, `ß`/`ss`) and `ı`/`i` and `ß`/`s` distinct (docs/database.md).
3. **Types are preserved by construction.** Two idempotent scripts (core 5 and region 1), one `ALTER TABLE` per table, read each column's own type, nullability, default and comment from `information_schema` and change only the character set and collation. A missing table or listed column fails the upgrade and is not recorded;
   a duplicate under the new collation fails it with MySQL's own message and leaves that table unchanged (the tool prints the queries that find the rows). **MySQL 8.4 only: the scripts and `hc-database --upgrade` refuse MariaDB**, whose `information_schema` returns defaults as SQL text.
4. **The connection.** `MySQLSimpleDB` runs `SET NAMES utf8mb4 COLLATE utf8mb4_unicode_520_ci` in one place. MySqlConnector always connects as `utf8mb4` (its `CharSet` setting is ignored), so no connection string changes. `hc-database --init` creates a new database as `utf8mb4` with that collation.
5. **Convert the database first, with the grid stopped, then start the new software; run no older region afterwards.** A new region against an unconverted database stores `?` for each emoji in a loose `sql_mode` and is refused with error 1366 in a strict one (the user server and a region each log one warning at start-up or first use when they see an unconverted database); an old process (a region, or the user, inventory, messaging or grid server: all share the data layer) against a converted database reads an emoji as `?`, writes the `?` back over it
    if it saves that row, and stores an emoji it is sent as four question marks (loose) or fails (strict). The cost is a table copy for the columns whose storage changes (a `varchar` of 64 to 85 characters, an indexed column, and every column of a database that is `latin1`, as the website toolkit's own schema makes most of them, whose text is re-encoded).

## Consequences

- AGENTS.md rule 5 gains a sentence; a table another brief adds is created `utf8mb4`/`utf8mb4_unicode_520_ci`, both written out, with a row in `TextColumns.tsv` for each character column; an `ALTER` of a converted column restates both.
- `docs/database.md` ("Character sets") and `docs/compatibility.md` carry the release note and the steps; `SchemaContract.tsv` has no changed line.
- Brief 23's refusal of emoji in bot outfit names is removed; the limit counts characters as MySQL does.
- The offline message service (brief 37) finds `offlines.offlineMessage` and `fromAgentName` already `utf8mb4`; its script only widens `fromAgentName`, restating the character set.

## Alternatives not taken

- Converting whole tables (`CONVERT TO`): copies tables that hold only identifiers and changes the toolkit-visible identifier columns.
- Leaving the data three-byte and refusing emoji at the edge: every refusal point is a new workaround (brief 23's was the first), and the toolkit and viewer text would still be cut.
- `utf8mb4` for the account and region names: changes the login lookup's collation and the unique key; the owner can revisit it.

## Amendment (2026-11-20, the owner): account and region names are utf8mb4 too

The owner revisited the last point above, as the record allowed: "Halcyon shouldn't be limited to ASCII anywhere humans communicate"; the account's first and last name are Unicode, restricted only by what the **server** needs and not by what
today's viewers accept (Firestorm's login field uses an `ascii` prevalidator, which is the viewer's limit). Decision 1's exception no longer holds for the names a person reads: **core upgrade 19** (handoff brief 62, [unicode.md](../unicode.md))
moves `users.username` and `users.lastname`, `regions.regionName` and the region name a classified, an event and a pick were made at (`simname`) to `utf8mb4` with `utf8mb4_unicode_520_ci`, written out, in the same per-column way. Why it is safe where
it was thought not to be: the login lookup and the unique key (`usernames`, 256 bytes at four bytes a character) need case-insensitivity and the trailing-space rule, which that collation has (it is the collation of the rest of a resident's
text, chosen above for those reasons); it also treats canonically equal spellings as one, so a decomposed login finds the account stored composed, and `Jose` and `José` cannot share a last name. The website toolkit's schema canaries list
a column's type (`varchar(32)`), which does not change; the toolkit writes ASCII names into the wider-charset columns and goes on working. The columns are class `name-mb4` in `TextColumns.tsv`. `IdentifierText` now refuses a lookup only for
half of a surrogate pair (not a character) in a name, and for any four-byte text in the columns that stayed three-byte (the email address). **Which characters a new account name may use, and the check that keeps one name from posing
as another, are not part of this amendment**: the rule stays ASCII until the confusable-skeleton work (brief 62, part B) lands.
