# Unicode everywhere humans communicate

Halcyon accepts, stores, shows and returns **any Unicode text** wherever a person reads or writes it, including characters outside the Basic Multilingual Plane (an emoji, many CJK and historic characters) and
right-to-left text, **unchanged, and never replaced by `?`**. Technical identifiers that are not names (URLs, capability paths, keys in configuration, UUIDs, hashes, an email address) may stay restricted, and the
page says where each is. This page is the audit of every path a person's text takes (handoff brief 62, part A), what was broken and is fixed, and what is deliberate.

This is **part A** of the brief: the audit, the round-trip corpus test and the plain fixes. The rule for which characters an *account name* may use, and the check that keeps one name from posing as another (look-alike
letters from other scripts), is **part B and is not built**: until it is, an account's first and last name are still 2 to 32 ASCII letters or digits ([AccountRules](#account-names)).

Every claim about Second Life or a viewer carries a level: **Documented** (read, with the file and function), **Recalled** (believed, not read) or **Measured** (run in Second Life). **Nothing here is Measured**: the
check request `62-unicode-lsl` (a procedure with a script) is written for what the LSL section cannot Document.

## The corpus

`tests/Halcyon.Testing/UnicodeCorpus.cs` is the one list of strings every path is tested with: accented Latin in its composed and its decomposed spelling, Greek, Cyrillic, Arabic and Hebrew with direction marks,
Devanagari, Thai, CJK, emoji and zero-width-joiner sequences, mathematical letters, a historic script (Gothic) and a CJK extension (all outside the BMP), a stack of combining marks and a mixed string, 16 entries. It
also builds the largest string a path allows (`RepeatedToUtf8Bytes`, `RepeatedToCodePoints`, `RepeatedToUtf16Length`). A path must return each entry unchanged (or, where its design says so, in NFC); the failures were the
work list. The tests that use it: `UnicodeCorpusTests`, `UnicodeTerminalAndLogTests` (`Halcyon.Framework.Tests`), `UnicodeLslTests` (`Halcyon.Scripting.Tests`), `ArchiverTests.AnOarKeepsTheNonAscii...`
(`Halcyon.Region.Tests`), `UnicodeNamesTests` and `EmojiRoundTripTests` over every text column (`Halcyon.IntegrationTests`, MySQL) and `UnicodeCorpusViewerTests` (`Halcyon.ViewerTests`: two real viewers in one region).

## The audit

Verdicts: **fine** (the path was right; the test holds it), **fixed** (it was wrong; this brief fixed it; the test fails on the old code), **deliberate** (restricted on purpose; the reason is in the row). A path
that no test drives says so.

| Path | What it accepts and stores | Limit, and why | Verdict | Held by |
| --- | --- | --- | --- | --- |
| Local chat from a viewer (`ChatFromViewer`) | UTF-8 bytes read with `Utils.BytesToString`; any character | none beyond the viewer's own | fine | `UnicodeCorpusViewerTests` (all 16 entries heard by a second viewer as said) |
| Local chat to a viewer (`SendChatMessage`, `Util.StringToBytes1024`) | UTF-8, at most 1023 bytes and a null | the packet's field is 1024 bytes | **fixed**: a long line was cut by *characters* and then by *bytes*, so the cut fell inside a three- or four-byte character and the viewer got half of one; and the null it meant to add was never added (`EndsWith("\0")` is culture-sensitive and true for every string under ICU). Now cut at the last whole character that fits, and always ended with one null | `UnicodeCorpusTests.ALongLluduStringIsCutBetweenCharactersNeverInsideOne` (10 of 16 red before), `ALongChatLineIsCutBetweenCharactersAndNeverInsideOne` |
| Chat from a script (`llSay`, `llWhisper`, `llShout`, `llRegionSay`, a dialog's text, `llFormatString`) | any string | cut at 1023 UTF-16 units | **fixed**: the cut could leave half of a surrogate pair (an emoji), which is `?` or U+FFFD on the wire and refused by a database; now `TextLimits.TruncateUtf16`. (Second Life's limit is in bytes: [LSL](#lsl)) | `UnicodeLslTests.SaidTextCutAtTheChatLimit...` |
| Instant messages (`ImprovedInstantMessage`, both ways) | UTF-8 | the packet's field | fine | `UnicodeCorpusViewerTests` (all 16 entries) |
| Group chat, notices, names, charters, role titles (`FlexiGroups`, `GroupText`) | any text; `GroupText` **refuses** control, bidirectional embedding and override, direction-mark, zero-width (except a joiner inside an emoji sequence), private-use, unassigned and unpaired-surrogate characters rather than mending them; stored `utf8mb4` | the refusals, so nobody ends up with text they did not type, and a name cannot reorder what a viewer shows | fine, refusals deliberate (a group name is not held to the filler and mark rules: [display-names.md](display-names.md#known-limits)) | `GroupTests`, `GroupTextTests`, `ResidentTextThroughTheCodeTests` (existing) |
| Offline messages and their service | JSON as UTF-8 (`OfflineJson`); `offlines.offlineMessage` and `fromAgentName` are `utf8mb4`; the sender's name is cut at the column's width in code points, never inside a pair | the column | fine | `OfflineMessageTests`, `OfflineRulesTests`, `OfflineJsonTests`, `OfflineServiceTests` (existing) |
| The IM bridge (XMPP) | XML 1.0 over a hand-written stream: UTF-8; a character XML cannot carry (a control character) is dropped from a body; a phone's part is cut on a character boundary at its byte limit | what XML 1.0 can hold, and a phone's message size | fine, the dropped characters deliberate | `BridgeMessengerTests`, `ComponentStreamTests`, `GridImXmlTests` (existing) |
| Notecards (agent and task), embedded items | the asset's bytes are stored as the viewer sent them; `Text length` is the byte count of the text; mending line endings (`TextAssetLineEndings`) rewrites it as bytes and never decodes the text; an embedded item's name and description come from the stored item, never from the block | none | fine | `UnicodeCorpusTests.ANotecardWhoseLineEndingsAreMended...` (characterisation), `NotecardEmbeddedItemsTests` (existing) |
| Inventory item and folder names and descriptions over UDP (`CreateInventoryItem`, `CreateInventoryFolder`, `UpdateInventoryItem`, `MoveInventoryItem`, links, copies) | `utf8mb4` columns (core upgrade 5) | name 64 characters | **fixed**: `Util.FieldToString`, which reads these fields, took every byte above 0x7E for binary and answered **a hex dump of the field**: an item or folder named with an accent or an emoji from Firestorm was named by its bytes. A field is now text when it is valid UTF-8 with no control character other than tab, line break and null. And the 64-character cut (`InventoryNodeBase.Name`) could split a pair, now `TruncateUtf16` | `UnicodeCorpusTests.AStringFieldAViewerSendsIsReadAsTheTextItHolds` (16 of 16 red by mutant), `UnicodeCorpusViewerTests.AnInventoryFolderKeepsTheNameAViewerGaveIt` (red by mutant), `AnInventoryNameCutAtItsLimit...` |
| Inventory by capability (AISv3, the fetch capabilities) | JSON and LLSD, UTF-8 by the libraries; the same `utf8mb4` columns | none | fine (read; not driven with the corpus) | `AisTests` (existing, ASCII) |
| Task inventory names and descriptions (`UpdateTaskInventory`, `RezScript`, `MoveTaskInventory`) | as inventory | as inventory | **fixed** (the same `FieldToString`) | as above |
| Object names and descriptions (`ObjectName`, `ObjectDescription`, `llSetObjectName`, `llSetObjectDesc`, `llSetPrimitiveParams`) | `utf8mb4` columns (core upgrade 5, region upgrade 1) | 63 and 127 characters in LSL | **fixed**: UDP names were hex dumps (above); the LSL limit could split a pair (now `TruncateUtf16`). Second Life limits these in bytes: [LSL](#lsl) | `UnicodeCorpusViewerTests.AnObjectKeepsTheNameAndTheDescriptionAViewerGaveIt` (red by mutant), `UnicodeLslTests` |
| Hover text (`llSetText`, the build tool) | `utf8mb4` | 254 characters | **fixed**: the cut could split a pair (`TruncateUtf16`) | `UnicodeCorpusTests.CuttingToALimitInUtf16Units...` |
| Parcel names, descriptions | UTF-8 from the viewer (`Utils.BytesToString`); `land.name` and `description` are `utf8mb4` | none found | fine (read; the columns are held by `EmojiRoundTripTests`; no viewer test) | `EmojiRoundTripTests` |
| Parcel music and media URLs | ASCII identifiers (`land.MusicURL`, `MediaURL`, three-byte) | a URL is not a name | deliberate | `TextColumns.tsv` |
| Region names | any non-control, non-format character of any plane, 2 to 32 code points (`RegionDefinitionRules`); `regions.regionName` and the `simname` of classifieds, events and picks are `utf8mb4` | the column's width in characters; a control, format, private-use or unassigned character cannot be a name | **fixed**: non-BMP names were refused by the rule and could not be stored (three-byte columns); core upgrade 19 and `RegionDefinitionRules` now take them and count code points | `UnicodeCorpusTests` (region rules), `UnicodeNamesTests` (with `EmojiRoundTripTests` over the name columns and `TextColumnTests`: 34 red before upgrade 19), `RegionRoutesTests` |
| Estate names | `estate_settings.EstateName` is `utf8mb4` | none | fine | `ResidentTextThroughTheCodeTests` (existing) |
| Profile text (about, first-life, interests, notes), picks, classifieds, events | `utf8mb4` since core upgrade 5; read by UDP and by capability | the viewer's own limits | fine (the region name each was made at: **fixed**, core upgrade 19) | `AgentProfileTests`, `EmojiRoundTripTests` (existing) |
| Display names | NFC; at most 31 code points; **refused, never mended**: control, bidirectional, zero-width, private-use, unassigned and unpaired characters, the Hangul fillers and similar, a stack of more than three marks, a name with no letter or digit | so nobody has a name they did not type, a name cannot be made of nothing or draw over its neighbours | fine, refusals deliberate ([display-names.md](display-names.md)) | `DisplayNameRulesTests`, `DisplayNameTests` (existing) |
| The avatar picker (`AvatarPickerSearch`, `AvatarPickerRequest`) | the display-name half searches the text **as typed** (periods and runs of white space one space, composed to NFC); the legacy half the ASCII letters and digits of it, because account names are ASCII | a text with fewer than two letters or digits of any script finds nothing and asks no store (`!!`, `%%`, `__` and a pair of emoji are nothing); at most four display-name scans at once | **fixed**: both halves were cleaned to ASCII, so a display name beginning with an accented letter was searched by the text after it (`Éric` as `ric`) and a name in a script with no ASCII letter could not be found | `AvatarPickerSearchTests` (4 red against the old `Find`), `PickerNameTextTests` |
| Search: people, places, land, events, groups | `LIKE` over `utf8mb4` columns (case, accent and width folded by the collation); people by the same legacy cleaning | the legacy half is ASCII until part B | fine, the ASCII half deliberate (read; places, land, events and groups are not driven with the corpus) | |
| The map and region search by name | `MySQLGridData.GetRegionsByName`, `GetProfileByString`: `LIKE` over `regions.regionName` | | **fixed**: they refused a text with an emoji before asking, because the column was three-byte; now only half of a pair, which is not a character | `UnicodeNamesTests.ARegionNamedWithAnyCorpusEntry...` |
| LSL strings and the text functions | see [LSL](#lsl) | | fixed (culture, cuts) and characterised (units); asks Second Life | `UnicodeLslTests` (7 red before the LSL fixes and 2 before the lexer fix; 123 pass), `UnicodeCorpusViewerTests.AScriptSays...` |
| The script editor and compile error text | the source is UTF-8 through `UpdateScriptTask`; a literal and a comment may hold any text; the `LSLSyntax` file is ASCII (names of functions) | LSL identifiers are ASCII | **fixed**: a character outside the BMP outside a string made the lexer's error the .NET exception text about a UTF-32 value (it passed half of a pair to `char.ConvertFromUtf32`); the message now names the character | `UnicodeLslTests.ACompileError...` (2 red before) |
| The XML-RPC login and the user server's replies (names in the login message, the MOTD) | `XmlRpcWire` writes and reads UTF-8 | none | fine | `XmlRpcWireTests`, `UnicodeCorpusTests.TheXmlRpcWireCarriesEveryCorpusEntry` |
| Capability bodies (LLSD XML, notation, binary) and Aperture | UTF-8 by the library | none | fine (every viewer test goes through them) | `DisplayNameTests`, `UnicodeCorpusViewerTests` |
| The admin API (JSON) | System.Text.Json: UTF-8 in and out, a non-ASCII character escaped on the way out (valid JSON) | a body is bounded | fine | `AdminApiAccountRoutesTests`, `RegionRoutesTests` (existing) |
| `halcyon-admin` | reads and writes UTF-8 whatever the terminal's locale says | **every control and format character in what it prints is replaced by `?`** (terminal escapes, and the bidirectional overrides that make a line read other than it is): this also turns a zero-width joiner and a direction mark into `?` | terminal encoding **fixed** (`Console.OutputEncoding` and `InputEncoding`); the replacement **deliberate**, a security choice for the owner to relax if wanted (ZWJ, ZWNJ and the two direction marks are the harmless ones) | `UnicodeTerminalAndLogTests` |
| The local console of the simulator, the grid servers and the tools | UTF-8 in and out (`ConsoleText.UseUtf8`) | | **fixed**: a process took the code page of the Windows console or the charset of `LANG`, so a name with an accent in a console line was `?` when that was not UTF-8 | `UnicodeTerminalAndLogTests` |
| Log files | BOM-less UTF-8, which is what a log4net file appender writes on .NET with no `<encoding>` element (**none of the process configurations sets one: with `<encoding value="utf-8" />` log4net writes a byte order mark at the start of every new and rolled file, which breaks a line-anchored filter on line 1**); a lone surrogate is a replacement character, not an exception that loses the line | | fine (the first version of this brief added the element, measured to do harm with log4net 3.6.0, and was reverted) | `UnicodeTerminalAndLogTests` (each process's own `app.config` configured through `XmlConfigurator`, written until it rolls: no file starts with EF BB BF, `é` is C3 A9) |
| Database columns | `TextColumns.tsv` classifies every character column of both schemas: 39 + 10 text columns and 10 name columns (core upgrade 19) are `utf8mb4` / `utf8mb4_unicode_520_ci`; the rest are identifiers | UUIDs, hashes, keys, URLs, enum words and the **email address** stay three-byte: **deliberate**. `estateban.bannedNameMask` is an identifier column nothing writes | fine; account and region names **fixed** (core upgrade 19) | `TextColumnTests`, `EmojiRoundTripTests` (one case per column, loose and strict `sql_mode`), `UnicodeNamesTests` |
| Region archives (OAR) | the tar entry name and the object, settings and environment XML | | **fixed**: the tar writer and reader used ASCII for every entry name and for every text it wrote, so **an OAR saved from a region with a prim named with any non-ASCII character had a question mark for each in the file name and in the object's XML**; `RegionSettingsSerializer.Deserialize(byte[])` and the unused `UserInventoryItemSerializer` read ASCII too. A name over 100 bytes (not characters) goes in a GNU long-name entry. Archives already written have lost the text | `ArchiverTests.AnOarKeepsTheNonAscii...` (red by mutant), `UnicodeCorpusTests` (16 red before) |
| Inventory archives (a user's inventory saved to a file) | there is no such code in Halcyon | | not applicable | |
| The grid pages | `text/html; charset=utf-8`, UTF-8 files | | fine (read) | `GridPagesCoreTests` (existing) |
| Region definition files and settings | XML and TOML read as UTF-8 | | fine (read) | |
| Account names (first, last) | `users.username`, `lastname` are `utf8mb4` since core upgrade 19; **the rule for a new name is still 2 to 32 ASCII letters or digits** | see [Account names](#account-names) | storage **fixed**; the rule **deliberate until part B** | `UnicodeNamesTests` |
| Passwords | 8 to 128 UTF-16 units, no control character; hashed with Argon2id | not a name | fine (not changed here) | `PasswordVerifierTests` (existing) |

**The headline.** 37 rows (36 paths and one that does not exist: there is no inventory archive code). **17 rows had something broken, now fixed: 11 distinct defects** (a viewer's UDP string fields read as a hex dump; OAR files written as ASCII; the LLUDP
packers cutting inside a character and never adding the null; cuts that split a surrogate pair at twelve sites; non-BMP region names and the account and region name columns; the avatar picker's ASCII cleaning; LSL searches and
case folding that depended on the server's culture; the Phlox lexer's error text; the region settings and inventory-item readers; the console's encoding; the log files' encoding). **8 rows hold a deliberate restriction** (account
names are ASCII until part B; the identifier columns; the group sanitiser's refusals; the display-name refusals; `halcyon-admin` replacing format characters; the legacy half of the people search; XML 1.0's dropped control characters in the
IM bridge; parcel URLs). The rest were already right and are held by a test, except **five rows that were read and not run** (parcel text, the capability inventory, the people search's other tabs, the grid pages, region definition files).

## Account names

The account's first and last name are the account's identity: **unique and immutable**. `users.username` and `users.lastname` are `utf8mb4` with `utf8mb4_unicode_520_ci` since core upgrade 19, so the database holds and
finds any character in them (the unique key `usernames` is 256 bytes at four bytes a character, well inside the limit). **`AccountRules.IsValidName` is unchanged by part A: 2 to 32 ASCII letters or digits.** The owner
has decided that the rule becomes the server's own needs only (no whitespace, no `.` in a first name, Unicode letters, marks and digits), with the look-alike check (part B) in place of an ASCII limit; that rule needs
the confusable-skeleton data and is part B.

**What today's viewers can type.** Firestorm's login panel (`panel_login.xml`, `username_combo`) and the stock one use the `ascii` prevalidator on the username field (`LLTextValidate`, `validateASCII`): **Documented**
(read, 2026-11-20). A viewer cannot type a non-ASCII account name at login today. That is the viewer's limit, not the server's: the server's rule is not shaped by it ("the server can be more permissive than the
client").

**What the collation does** (`utf8mb4_unicode_520_ci`, the collation of all resident text since core upgrade 5). It ignores case, accents and trailing spaces, and treats canonically equal spellings (composed and decomposed) as one:
`Jose` and `José` cannot both exist with the same last name, and a login that sends the decomposed spelling finds the account stored composed. That is stricter than the confusable-skeleton check will be, and acceptable. It also
folds width and kana and a few more characters ([database.md](database.md#character-sets)).

**Single-name accounts.** `POST /v1/users`, `halcyon-admin user create` and the console's `create user` accept a first name alone and store the last name `Resident`, which the viewer, `DisplayNameRules.LegacyName` and
`UserName` and the LSL name functions already hide ("bob", not "bob Resident"). A last name that is `Resident` in other letters (`resident`, `RESIDENT`) is refused with a message that names neither; part B compares by
skeleton as well, which will also stop a look-alike letter from another script (account names are ASCII until then, so those are already refused by the name rule). The console path is covered by the shared rule's tests, not by a test of
its own.

## LSL

What Halcyon does today, and what is known of Second Life. Levels: **Halcyon** is the code and a test (`UnicodeLslTests`); the Second Life column is **Recalled** unless it says otherwise, and the check request
`62-unicode-lsl` asks every row that matters. No behaviour was changed to match a claim that is not **Documented**; what changed is what no reading of Second Life could justify: a dependence on the server's culture, and a cut in the middle of a character.

| Function | Halcyon now | Second Life | Changed here |
| --- | --- | --- | --- |
| `llStringLength` | UTF-16 code units: an emoji is 2, a composed accented letter 1, `e` and a combining accent 2 | not known: code units, code points or bytes | no; characterised |
| `llGetSubString`, `llDeleteSubString`, `llInsertString` | in the same units; a cut can leave half of a surrogate pair (written out as U+FFFD or `?`) | not known | no; characterised |
| `llSubStringIndex`, `iwSubStringIndex` | **ordinal** (by code unit): an index into the string `llStringLength` measures | Recalled: a plain search | **yes**: they were culture-sensitive, so under ICU a zero-width character was skipped (`llSubStringIndex("abc", zero-width space)` was 0, not -1) and a composed letter equalled its decomposed spelling |
| `llToUpper`, `llToLower` | **invariant** simple case mapping (accents, Greek, Cyrillic change case; the sharp s stays; no case, no change) | Recalled: possibly ASCII only | **yes**: they used the server's culture (an `I` became a dotless `i` under `tr-TR`) |
| `llStringTrim` | removes the Unicode white space .NET knows (no-break and ideographic spaces; not the zero-width space) | not known | no |
| `llStringToBase64`, `llEscapeURL` | UTF-8 (an emoji is `%F0%9F%98%80`) | Recalled: UTF-8 | no; round trips tested |
| `llBase64ToString`, `llUnescapeURL` | UTF-8 in; bytes that are not UTF-8 become `?` (base64) or are left escaped (URL) | Recalled for the `?` | no |
| JSON functions | any string in and out, written raw (not `\uXXXX`) | the output form is not known | no; round trip tested |
| `llListSort` of strings | by code unit (`String.CompareOrdinal`) | Recalled | no; tested |
| `llSetObjectName`, `llSetObjectDesc` | 63 and 127 UTF-16 units; never cuts a pair | Recalled: **63 and 127 bytes of UTF-8** | **yes**: the cut no longer leaves half of a pair; the unit (characters, not bytes) is the open question |
| `llSay` and the other chat functions | 1023 UTF-16 units; never cuts a pair; to a viewer, at most 1023 bytes cut between characters | Recalled: 1023 bytes | **yes**, as above |

## Where text is cut

A limit is counted in the unit its field uses. `Halcyon.Framework.TextLimits` has the three cuts: `TruncateUtf16` (a limit in UTF-16 units, never between the two halves of a pair: the inventory name, hover
text, the bot and Plus messages, the currency description, the LSL limits), `TruncateUtf8` (a limit in bytes, never inside a character: the LLUDP string packers and the tar header) and `CodePointCount` (what a column's
length and a person's count mean: region names).

## For the owner

- **The `halcyon-admin` text cleaner** replaces every format character by `?`, which includes a zero-width joiner (so an emoji family prints as its members with `?` between) and the two direction marks. Security is the reason. Relaxing it for ZWJ, ZWNJ and the direction marks (not the overrides and isolates) is a small change.
- **LSL units and limits**: when the check request is answered, whether `llStringLength` and the cut functions should count code points or bytes, whether the object name limit is in bytes, and what `llToUpper` does to non-ASCII are one-line changes in `LSLSystemAPI.cs`, each with its `UnicodeLslTests` row.
- **Names that look like each other** (part B), and the account-name rule, are not built. The columns are ready.
- **The people search's legacy half** is ASCII because account names are; part B widens it with them.
