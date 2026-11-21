# Unicode everywhere humans communicate

Halcyon accepts, stores, shows and returns **any Unicode text** wherever a person reads or writes it, including characters outside the Basic Multilingual Plane (an emoji, many CJK and historic characters) and
right-to-left text, **unchanged, and never replaced by `?`**. Technical identifiers that are not names (URLs, capability paths, keys in configuration, UUIDs, hashes, an email address) may stay restricted, and the
page says where each is. This page is the audit of every path a person's text takes (handoff brief 62, part A), what was broken and is fixed, and what is deliberate.

This is **part A** of handoff brief 62 (the audit, the round-trip corpus test and the plain fixes) and, from [Look-alike names](#look-alike-names), **part B**: the rule for which characters an account name may use, and the check that keeps one name
from posing as another (look-alike letters from other scripts, a digit for a letter, a Unicode hyphen for a hyphen-minus). The audit table below is part A's; the rows part B changed say so.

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
| Group chat, notices, names, charters, role titles (`FlexiGroups`, `GroupText`) | any text (**part B: a group's name is also composed to NFC, unique by skeleton among groups and not a reserved pattern**); `GroupText` **refuses** control, bidirectional embedding and override, direction-mark, zero-width (except a joiner inside an emoji sequence), private-use, unassigned and unpaired-surrogate characters rather than mending them; stored `utf8mb4` | the refusals, so nobody ends up with text they did not type, and a name cannot reorder what a viewer shows | fine, refusals deliberate (a group name is not held to the filler and mark rules: [display-names.md](display-names.md#known-limits)) | `GroupTests`, `GroupTextTests`, `ResidentTextThroughTheCodeTests` (existing) |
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
| Region names | **part B: NFC, and unique by confusable skeleton among regions, and not a reserved pattern ([Look-alike names](#look-alike-names))**; any non-control, non-format character of any plane, 2 to 32 code points (`RegionDefinitionRules`); `regions.regionName` and the `simname` of classifieds, events and picks are `utf8mb4` | the column's width in characters; a control, format, private-use or unassigned character cannot be a name | **fixed**: non-BMP names were refused by the rule and could not be stored (three-byte columns); core upgrade 19 and `RegionDefinitionRules` now take them and count code points | `UnicodeCorpusTests` (region rules), `UnicodeNamesTests` (with `EmojiRoundTripTests` over the name columns and `TextColumnTests`: 34 red before upgrade 19), `RegionRoutesTests` |
| Estate names | `estate_settings.EstateName` is `utf8mb4`; **part B: an estate is named after its region the first time the region starts, and a look-alike of another estate's name is logged, never refused** | none | fine | `ResidentTextThroughTheCodeTests` (existing) |
| Profile text (about, first-life, interests, notes), picks, classifieds, events | `utf8mb4` since core upgrade 5; read by UDP and by capability | the viewer's own limits | fine (the region name each was made at: **fixed**, core upgrade 19) | `AgentProfileTests`, `EmojiRoundTripTests` (existing) |
| Display names | NFC; at most 31 code points; **refused, never mended**: control, bidirectional, zero-width, private-use, unassigned and unpaired characters, the Hangul fillers and similar, a stack of more than three marks, a name with no letter or digit | so nobody has a name they did not type, a name cannot be made of nothing or draw over its neighbours | fine, refusals deliberate ([display-names.md](display-names.md)) | `DisplayNameRulesTests`, `DisplayNameTests` (existing) |
| The avatar picker (`AvatarPickerSearch`, `AvatarPickerRequest`) | the display-name half searches the text **as typed** (periods and runs of white space one space, composed to NFC); the legacy half the letters, marks and digits of any script and the apostrophe and hyphen-minus of it (**part B**: account names are Unicode) | a text with fewer than two letters or digits of any script finds nothing and asks no store (`!!`, `%%`, `__` and a pair of emoji are nothing); at most four display-name scans at once | **fixed**: both halves were cleaned to ASCII, so a display name beginning with an accented letter was searched by the text after it (`Éric` as `ric`) and a name in a script with no ASCII letter could not be found | `AvatarPickerSearchTests` (4 red against the old `Find`), `PickerNameTextTests` |
| Search: people, places, land, events, groups | `LIKE` over `utf8mb4` columns (case, accent and width folded by the collation); people by the same legacy cleaning | the legacy half keeps what an account name may hold (**part B**) | fine, the ASCII half deliberate (read; places, land, events and groups are not driven with the corpus) | |
| The map and region search by name | `MySQLGridData.GetRegionsByName`, `GetProfileByString`: `LIKE` over `regions.regionName` | | **fixed**: they refused a text with an emoji before asking, because the column was three-byte; now only half of a pair, which is not a character | `UnicodeNamesTests.ARegionNamedWithAnyCorpusEntry...` |
| LSL strings and the text functions | see [LSL](#lsl) | | fixed (culture, cuts) and characterised (units); asks Second Life | `UnicodeLslTests` (7 red before the LSL fixes and 2 before the lexer fix; 123 pass), `UnicodeCorpusViewerTests.AScriptSays...` |
| The script editor and compile error text | the source is UTF-8 through `UpdateScriptTask`; a literal and a comment may hold any text; the `LSLSyntax` file is ASCII (names of functions) | LSL identifiers are ASCII | **fixed**: a character outside the BMP outside a string made the lexer's error the .NET exception text about a UTF-32 value (it passed half of a pair to `char.ConvertFromUtf32`); the message now names the character | `UnicodeLslTests.ACompileError...` (2 red before) |
| The XML-RPC login and the user server's replies (names in the login message, the MOTD) | `XmlRpcWire` writes and reads UTF-8 | none | fine | `XmlRpcWireTests`, `UnicodeCorpusTests.TheXmlRpcWireCarriesEveryCorpusEntry` |
| Capability bodies (LLSD XML, notation, binary) and Aperture | UTF-8 by the library | none | fine (every viewer test goes through them) | `DisplayNameTests`, `UnicodeCorpusViewerTests` |
| The admin API (JSON) | System.Text.Json: UTF-8 in and out, a non-ASCII character escaped on the way out (valid JSON) | a body is bounded | fine | `AdminApiAccountRoutesTests`, `RegionRoutesTests` (existing) |
| `halcyon-admin` | reads and writes UTF-8 whatever the terminal's locale says | every control character and every format character in what it prints is replaced by `?` (terminal escapes; the bidirectional overrides, embeddings and isolates that make a line read other than it is; the zero-width space, word joiner and other invisible characters), **except the zero-width joiner and non-joiner (U+200D, U+200C) and the left-to-right and right-to-left marks (U+200E, U+200F)**, which pass: an emoji family and an Arabic line with a number in it print as sent | terminal encoding **fixed** (`Console.OutputEncoding` and `InputEncoding`); the cleaner **fixed** to let the four harmless format characters through, the rest **deliberate** | `UnicodeTerminalAndLogTests`, `TextCleanTests` (`Halcyon.Admin.Tests`) |
| The local console of the simulator, the grid servers and the tools | UTF-8 in and out (`ConsoleText.UseUtf8`) | | **fixed**: a process took the code page of the Windows console or the charset of `LANG`, so a name with an accent in a console line was `?` when that was not UTF-8 | `UnicodeTerminalAndLogTests` |
| Log files | BOM-less UTF-8, which is what a log4net file appender writes on .NET with no `<encoding>` element (**none of the process configurations sets one: with `<encoding value="utf-8" />` log4net writes a byte order mark at the start of every new and rolled file, which breaks a line-anchored filter on line 1**); a lone surrogate is a replacement character, not an exception that loses the line | | fine (the first version of this brief added the element, measured to do harm with log4net 3.6.0, and was reverted) | `UnicodeTerminalAndLogTests` (each process's own `app.config` configured through `XmlConfigurator`, written until it rolls: no file starts with EF BB BF, `é` is C3 A9) |
| Database columns | `TextColumns.tsv` classifies every character column of both schemas: 39 + 10 text columns and 10 name columns (core upgrade 19) are `utf8mb4` / `utf8mb4_unicode_520_ci`; the rest are identifiers | UUIDs, hashes, keys, URLs, enum words and the **email address** stay three-byte: **deliberate**. `estateban.bannedNameMask` is an identifier column nothing writes | fine; account and region names **fixed** (core upgrade 19) | `TextColumnTests`, `EmojiRoundTripTests` (one case per column, loose and strict `sql_mode`), `UnicodeNamesTests` |
| Region archives (OAR) | the tar entry name and the object, settings and environment XML | an entry name of at most 4096 UTF-8 bytes (what the reader takes; the writer refuses a longer one with an error that says so) | **fixed**: the tar writer and reader used ASCII for every entry name and for every text it wrote, so **an OAR saved from a region with a prim named with any non-ASCII character had a question mark for each in the file name and in the object's XML**; `RegionSettingsSerializer.Deserialize(byte[])` and the unused `UserInventoryItemSerializer` read ASCII too. A name over 100 bytes (not characters) goes in a GNU long-name entry. Archives already written have lost the text (a `?` stays a `?` and the archive loads). An entry is an object only when its name starts with `objects/` by code unit: a zero-width character inside the folder name no longer passes for it | `ArchiverTests.AnOarKeepsTheNonAscii...` (red by mutant), `AnEntryWithAZeroWidthCharacterInside...`, `AnOarWrittenBeforeNamesWereUtf8...`, `UnicodeCorpusTests` (16 red before; the hostile name, the 4096-byte limit and the old `?` archive) |
| Inventory archives (a user's inventory saved to a file) | there is no such code in Halcyon | | not applicable | |
| The grid pages | `text/html; charset=utf-8`, UTF-8 files | | fine (read) | `GridPagesCoreTests` (existing) |
| Region definition files and settings | XML and TOML read as UTF-8 | | fine (read) | |
| Account names (first, last) | `users.username`, `lastname` are `utf8mb4` since core upgrade 19; **part B: a new name is NFC, 1 to 32 code points from the UTS 39 identifier profile, unique by skeleton** | see [Account names](#account-names) and [Look-alike names](#look-alike-names) | storage **fixed** (part A); the rule **built** (part B) | `UnicodeNamesTests`, `AccountNameRulesTests`, `LookalikeNamesApiTests`, `LookalikeNamesViewerTests` |
| Passwords | 8 to 128 UTF-16 units, no control character; hashed with Argon2id | not a name | fine (not changed here) | `PasswordVerifierTests` (existing) |

**The headline.** 37 rows (36 paths and one that does not exist: there is no inventory archive code). **17 rows had something broken, now fixed: 11 distinct defects** (a viewer's UDP string fields read as a hex dump; OAR files written as ASCII; the LLUDP
packers cutting inside a character and never adding the null; cuts that split a surrogate pair at twelve sites; non-BMP region names and the account and region name columns; the avatar picker's ASCII cleaning; LSL searches and
case folding that depended on the server's culture; the Phlox lexer's error text; the region settings and inventory-item readers; the console's encoding; the log files' encoding). **8 rows hold a deliberate restriction** (account
names are ASCII until part B; the identifier columns; the group sanitiser's refusals; the display-name refusals; `halcyon-admin` replacing format characters; the legacy half of the people search; XML 1.0's dropped control characters in the
IM bridge; parcel URLs). The rest were already right and are held by a test, except **five rows that were read and not run** (parcel text, the capability inventory, the people search's other tabs, the grid pages, region definition files).

## Account names

The account's first and last name are the account's identity: **unique and immutable**. `users.username` and `users.lastname` are `utf8mb4` with `utf8mb4_unicode_520_ci` since core upgrade 19, so the database holds and
finds any character in them (the unique key `usernames` is 256 bytes at four bytes a character, well inside the limit). **Part B (the rule):** `AccountRules.IsValidName` takes a name that is NFC, 1 to 32 code points, every character
in the UTS 39 identifier profile, with the server's own format rules and nothing else ([the rule](#the-account-name-rule)); uniqueness is by skeleton ([Look-alike names](#look-alike-names)).

**What today's viewers can type.** Firestorm's login panel (`panel_login.xml`, `username_combo`) and the stock one use the `ascii` prevalidator on the username field (`LLTextValidate`, `validateASCII`): **Documented**
(read, 2026-11-20). A viewer cannot type a non-ASCII account name at login today. That is the viewer's limit, not the server's: the server's rule is not shaped by it ("the server can be more permissive than the
client"). **How a resident or an operator logs in with such a name** (the protocol is not the limit): the field's prevalidator is **Documented** and a paste goes through it as well (**Recalled**, not read), so Firestorm and the stock viewer cannot be given the name
there; a viewer or a login page whose field does not filter (a viewer made for a grid with Unicode names, a grid manager's saved entry, a script or tool that calls `login_to_simulator`) can. The login protocol itself carries any name:
`login_to_simulator` is XML-RPC over UTF-8 (`XmlRpcWire`), the user server matches it by the column's collation, and the headless harness logs in with a Cyrillic first name and a CJK last name, with the decomposed spelling of a name
stored composed, and is refused for a look-alike spelling (`LookalikeNamesViewerTests`). The viewer that has typed the name once (a saved login, a grid manager's entry) keeps it.

**What the collation does** (`utf8mb4_unicode_520_ci`, the collation of all resident text since core upgrade 5). It ignores case, accents and trailing spaces, and treats canonically equal spellings (composed and decomposed) as one:
`Jose` and `José` cannot both exist with the same last name, and a login that sends the decomposed spelling finds the account stored composed. That is stricter than the confusable-skeleton check, and acceptable. It also
folds width and kana and a few more characters ([database.md](database.md#character-sets)). **A login is matched by the collation, never by skeleton**: `UserProfileManager.GetUserProfile` composes the two names to NFC and the
database compares them; a look-alike spelling (a Cyrillic "а" for "a", a digit for a letter) reaches no account, although it may have the password.

**Single-name accounts.** `POST /v1/users`, `halcyon-admin user create` and the console's `create user` accept a first name alone, **and an absent or empty last name means `Resident`** (the owner's decision: it is stored as the last name `Resident`), which the viewer, `DisplayNameRules.LegacyName` and
`UserName` and the LSL name functions already hide ("bob", not "bob Resident"). A last name that **looks like** `Resident` without being exactly `Resident` (`resident`, `RESIDENT`, a Cyrillic "е") is refused with a message that names neither (`AccountRules.IsResidentLookalike`: the skeleton). The canonical user name of an account,
the string uniqueness and the reserved patterns are decided on, is `first.last`, or `first` for a single-name account.

## LSL

What Halcyon does today, and what is known of Second Life. Levels: **Halcyon** is the code and a test (`UnicodeLslTests`); the Second Life column is **Recalled** unless it says otherwise, and the check request
`62-unicode-lsl` asks every row that matters. No behaviour was changed to match a claim that is not **Documented**; what changed is what no reading of Second Life could justify: a dependence on the server's culture, and a cut in the middle of a character.

| Function | Halcyon now | Second Life | Changed here |
| --- | --- | --- | --- |
| `llStringLength` | UTF-16 code units: an emoji is 2, a composed accented letter 1, `e` and a combining accent 2 | not known: code units, code points or bytes | no; characterised |
| `llGetSubString`, `llDeleteSubString`, `llInsertString` | in the same units; a cut can leave half of a surrogate pair (written out as U+FFFD or `?`) | not known | no; characterised |
| `llSubStringIndex`, `iwSubStringIndex`, `iwMatchString` (include, head, tail), `iwParseString2List` (delimiters) | **ordinal** (by code unit): an index into the string `llStringLength` measures | Recalled: a plain search | **yes**: they were culture-sensitive, so under ICU a zero-width character was skipped (`llSubStringIndex("abc", zero-width space)` was 0, not -1) and a composed letter equalled its decomposed spelling |
| `llToUpper`, `llToLower`, `iwParseString2List`'s `capitalize` | **invariant** simple case mapping (accents, Greek, Cyrillic change case; the sharp s stays; no case, no change) | Recalled: possibly ASCII only | **yes**: they used the server's culture (an `I` became a dotless `i` under `tr-TR`; `iwParseString2List` lower-cased its option names the same way, so `CAPITALIZE` was ignored) |
| `llJsonGetValue` and the other JSON functions, a leading byte order mark | a leading `ÿþ` (U+00FF U+00FE), `þÿ`, `ï»¿` or the four-character UTF-32 forms is stripped **by its characters** | not known | **yes**: the test was culture-sensitive, and a NUL is nothing to ICU, so a string beginning with just `ÿþ` lost four characters instead of two |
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

## Keeping culture-sensitive comparison out

A culture-sensitive `StartsWith`, `EndsWith`, `IndexOf` or `Compare` with a string argument is wrong for text a person wrote: under ICU it skips zero-width characters (`llSubStringIndex("abc", zero-width space)` was 0), counts a composed letter and its decomposed spelling as one, and can match a string of another length (so a `Substring` after it throws), and a NUL is nothing to it. `ToUpper()` and `ToLower()` follow the server's culture (a Turkish `I`). The first review of this brief found the class in `llSubStringIndex` and the reviewer found it again in `iwMatchString`, `iwParseString2List`, the byte order mark strip, the archive reader and the tar writer.

**The rule is a compiler error in `src/` and `tools/`**: `CA1310` (specify a `StringComparison` for correctness) and `CA1311` (specify a culture, or use `ToUpperInvariant`/`ToLowerInvariant`) are errors in `.editorconfig` for `src` and `tools`, not for the tests. This was chosen over a guard test with an allow-list because it needs no list (`RandomnessGuardTests` and `LogSecretGuardTests` exist because their rules are about what a line means; this one is about a method overload the compiler can see), cannot be missed by a new file, and shows in the editor. Pass `StringComparison.Ordinal` (or `OrdinalIgnoreCase`; or an invariant-culture comparison where a linguistic order is meant on purpose: one site, the merged name sort of the land search over several databases, `AvatarSearchModule`). About 110 sites were changed when the rule went in; each was a fixed ASCII keyword (a URL prefix, a header name, a command word) or text of the kind above, and none is a behaviour change for ASCII.

What the analyzers do not see, and was left: sorting strings with the default comparer (`List<string>.Sort()`, `OrderBy(s => s)`) and `string.Equals(a, b, StringComparison.CurrentCulture)` written out. `Contains(string)` and `==` are ordinal already.

## Look-alike names

Handoff brief 62, part B. **Is it still a concern? Yes, for both kinds of name.** Even ASCII names allow look-alikes ("B0b" beside "Bob", "BilI" beside "Bill": the legacy name keeps capitals, and I and l are identical in a sans-serif
face), and Unicode account names widen that (a Cyrillic "а" for a Latin "a", the Unicode hyphen for the hyphen-minus, fullwidth and mathematical letters, invisible and direction characters). **Impersonation is blocked by the confusable skeleton,
not by limiting names to ASCII.** The layers, none replacing the others:

1. **An unambiguous anchor always exists**: the account name, unique by skeleton and immutable. The server sends it (`username` in `GetDisplayNames`); which viewer setting shows it is in [display-names.md](display-names.md#the-account-name-anchor).
2. **Normalise and refuse the invisible**: account names are NFC and refuse every invisible and direction character (the identifier profile); region and group names are composed to NFC and keep the rules they already had (`GroupText`, `RegionDefinitionRules`); display names keep the rules built for them.
3. **The skeleton** (`ConfusableSkeleton`): two names whose skeletons are equal look alike.
4. **Policy where a name is chosen** (`NameGuard`), set by `[NamePolicy] Confusables`.
5. **Operator tools**: the reserved patterns, a report of the names that conflict, the backfill, and the search for display names that look like a name.

### The generated data

The data is **generated, not hand-written and not a dependency**: `tools/Halcyon.UnicodeData` reads three files the Unicode Consortium publishes, as text (nothing in them is run, nothing is downloaded at build time), and writes
`src/Halcyon.Framework/Names/UnicodeNameData.g.cs` (committed; it holds sorted tables of numbers and one string of escapes, no invisible character, and a header that names the version and the files' dates):

| File | Used for | This build |
| --- | --- | --- |
| `confusables.txt` (UTS 39, the "MA" table) | the prototype every confusable character is replaced by: 6712 entries | Unicode **18.0.0**, dated 2026-08-06 |
| `IdentifierStatus.txt` (UTS 39) | the characters an account name may use (`Identifier_Status=Allowed`): 1650 ranges | Unicode 18.0.0, dated 2026-04-13 |
| `DerivedCoreProperties.txt` (UCD) | `Default_Ignorable_Code_Point`, which the skeleton drops: 27 ranges | Unicode 18.0.0, dated 2026-08-07 |

The three must be of one release (the generator refuses a mix) and the generator stops at a line it cannot read, with its number. **The files are copyright Unicode, Inc. and are published under the Unicode Terms of Use, which allow
them to be copied and redistributed, with the copyright and permission notice, in data and software; the generated file carries the data and says so in its header.** To regenerate when Unicode releases a new version: download the three
files of that release into an empty directory by hand (`https://www.unicode.org/Public/security/latest/` for the two UTS 39 files and `https://www.unicode.org/Public/UCD/latest/ucd/` for `DerivedCoreProperties.txt`), then
`mise run unicode-data:build -- --confusables FILE --identifier-status FILE --derived-core-properties FILE`, and commit the result with the new version in the commit message. A test pins the version, the dates and the entry count of what
is committed, so a regeneration is a deliberate change. No package was added: a native spoof-checker binding (ICU) was not wanted, and the data is small (about 200 KB of source, searched in place as static spans).

### The skeleton

`ConfusableSkeleton.Of(text)` is UTS 39 section 4: the text decomposed (NFD), the default-ignorable characters dropped (zero width and direction characters, variation selectors, the soft hyphen), every character that has a prototype replaced
by it, decomposed again and case folded. **A name has two keys**, because the table is for any case and a name's case does not matter: the table maps the capital I to l (so "BilI" looks like "Bill") but the small m to "rn" and
the Cyrillic small "н" to a small-capital h where the capital "Н" is H. Lowering last (`Of`) keeps the first; lowering first (`OfFolded`) joins the second ("Admin" is "adrnin" and "ADMIN" is "admln" until the text is lowered first).
Two names look alike when they share either key (`AreAlike`). The table is applied once, as UTS 39 says (it is not closed: U+0376 is U+0438 and U+0438 is U+1D0E), so the keys are not idempotent, which does not matter for equality.
Test vectors are entries of the file itself, then the pairs of the brief ("B0b"/"Bob", "BilI"/"Bill", "rn"/"m", a hyphen and its Unicode look-alikes, an apostrophe and U+2019 and U+02BC), the invisible characters, canonically equal
spellings and 34 legitimate names in many scripts that must not look alike. **A name that is only marks, or that holds only invisible characters, has the empty skeleton and is refused by the account rule first.**

### The account name rule

`AccountRules.IsValidName` (a part) and `IsValidFirstName` (the first name): **NFC** (`NormalizeName` composes what a client sends; a name that is not NFC is not valid), **1 to 32 code points**, every character `Allowed` by the identifier profile, and the
server's own format rules and only those: **no whitespace** in either part (the legacy name "First Last" is split on a space by `UserProfileManager`, `MySQLUserData.GetAgentByName`, `UserManager`'s search and the LSL name functions),
**no `.` in the first name** (the user name `first.last` is split at its first dot), **no colon** (see below) and **at least one character that is not a combining mark** (a name of marks alone shows as nothing). There is **no mixed-script rule** (owner,
question 6): Latin with Cyrillic in one word is a legitimate spelling, and the skeleton and the reserved patterns are the defence. The profile (Unicode 18.0.0, **Measured** by the generator against the files) keeps the letters, marks and digits of the
living scripts, the apostrophe, the hyphen-minus, the full stop, the low line, the middle dot, U+2010 and U+2019; it refuses whitespace of every kind, controls, format and invisible characters (U+200B to U+200F, U+FEFF, bidi marks), symbols and emoji. "Mary-Jane" and "O'Brien" work;
**"Mary‐Jane" with U+2010 and "O’Brien" with U+2019 are valid characters and are refused beside them by the skeleton** (confusables.txt maps U+2010, U+2011 and U+2212 to the hyphen-minus and U+2019 and U+02BC to the apostrophe), and a test pins that.

Two differences from the brief's text, both found by measuring: **the colon is listed `Allowed` by `IdentifierStatus.txt`** (the file's range `0030..003A` is "DIGIT ZERO..COLON"; the brief expected it refused), and the server refuses it anyway as a format rule (`first:last` and `name:port` forms
are common, and an account name must never read as one); and **only a few characters outside the Basic Multilingual Plane are `Allowed`** (66 ranges, mostly rare Han: U+20000 is not; U+2070E is), so a rare ideograph in a personal name that UTS 39 does not recommend is refused: that is the profile, which the owner chose, and a deliberate list of extra
characters would be a later decision. Existing accounts are never re-checked.

### The policy, set by set

Names that are unique are **unique by skeleton, each within its own set**: a group may share a skeleton with a region, an estate with an account. Part A's audit found no other set a resident relies on as unique, and none was added.

| Set | Where a name is chosen | How it is checked | Refusal |
| --- | --- | --- | --- |
| **Accounts** (the user name, `first.last` or `first`) | `POST /v1/users`, `halcyon-admin user create`, the local console's `create user` and `ensure user` | `NameGuard.Check` before the Argon2id hash is paid for, then `UserProfileManager.AddUser` claims the key in `name_skeletons` in one statement (the primary key settles a race) and releases it if the account could not be stored | `409 name_unavailable`, "That name cannot be used."; an exact duplicate keeps `409 name_taken` |
| **Groups** | the viewer's create-group request (`FlexiGroupsModule.CreateGroup`; there is no group rename) | `NativeGroupDataProvider.CreateGroup` claims the key in the same table before the group is made and releases it if the group is not made | the viewer is told "That group name cannot be used."; the old exact check keeps "A group with the same name already exists." and nothing is charged for a refusal |
| **Regions** | `POST /v1/regions` and `PUT /v1/regions/{id}` | compared in memory with the region definitions and the grid server's registered regions (at most 20,000 names) | `409 name_unavailable` |
| **Estates** | no viewer or route chooses one: an estate is named after its region the first time the region starts | `NameGuard.WarnAboutSet` in `MySQLEstateStore` | **warn only** |

**A region definition file read at start-up, and a region registering with the grid server, warn and keep the region running** (`GridDBService.AddUpdateRegion`, `NameGuard.Shared`): refusing to start a region over its name would be worse than the look-alike. The XML-RPC groups provider
(a group service of someone else's) is not checked: its service owns its groups. The explicit check is `NameGuard.Check` (a read of `name_skeletons`); the unique key is the backstop for a race and never the only check, because it also refuses nothing that is not the same key.

**What the key already refused:** the `usernames` unique key refuses a name equal under the collation (case, accents, width, kana, canonical equivalence), which includes the look-alikes that differ only that way; it never refuses a Cyrillic "а", a digit for a letter or a Unicode hyphen, which is what the skeleton adds.

### The reserved name patterns

An operator-editable list in the database (`reserved_name_patterns`, core upgrade 20), so every process sees the same list without a restart (each process keeps the list it read for five seconds). A pattern is plain text with `*` for any run of characters, **not a regular
expression** (no backtracking, nothing for an operator to get wrong; matching is leftmost, linear in the name and the list). Both the pattern and the candidate are case folded, skeletonised (both keys) and then **stripped of combining marks**, a step wider
than uniqueness on purpose: `confusables.txt` maps Ø to O plus U+0338, so without it `*halcyon*` would let "HALCYØN" and "Hälcyon" through. `*halcyon*` stops "Halcyon Help", "HALCYØN", "Hälcyon", "Ηalcyon" (Greek Eta) and "Ha1cyon"; `admin` stops "Admin" and "Аdmin" but not
"Admiral". Applied to the canonical user name of an account (so `admin` stops the single-name "Admin", and `admin.*` would stop "Admin" with any last name), group, region and estate names; **not to display names** (owner, question 3). The default list, seeded by core upgrade 20:
`*halcyon*`, `*linden*`, `admin`, `administrator`, `staff`, `operator`, `moderator`, `system`, `support`; **the grid's own name (`[GridInfo] gridname`) is reserved as `*<name>*` from the configuration, not as a row** (the upgrade cannot know it, and it is the same on every
process that reads that setting; the list route says so with `gridNameReserved`). A pattern is at most 64 characters, the list at most 200; a lone `*` is refused (it would reserve every name). The list is not public and a refusal does not quote it.

**The override.** `POST /v1/users` and `POST /v1/regions` take `"allowReservedName": true` (`--allow-reserved-name` in `halcyon-admin`), which makes the grid's real staff accounts and regions possible: it needs the scope `names:override` (a request that asks for it without the scope is refused with `403` whatever the name, so the answer says
nothing about whether the name matched) and writes its own audit line (`user.create.override-reserved-name`, `region.create.override-reserved-name`, naming the account or region by id). It never lets a look-alike of an existing name through. **The local console's `create user` allows a reserved name**: it is the operator's own terminal (no
scope exists there); a look-alike is still refused. Groups and estates have no operator route, so no override.

### The setting

`[NamePolicy] Confusables = off | warn | refuse` (default **refuse**; documented in [configuration.md](configuration.md#namepolicy)). It is read by the user server, the simulator (groups, and the warn-only estate path) and, from the environment (`HALCYON__NAMEPOLICY__CONFUSABLES`), the grid server (the warn-only
registration path). `off` checks nothing and records nothing (and costs nothing: no read); `warn` allows the name, records what it can and logs a line that says which set and which id; `refuse` refuses. A value that is not one of the three is read as `refuse` with one warning: a typo does not turn the check off.

### Operator tools

Typed operations with a scope (ADR 0037), served by the user server: [admin-api.md](admin-api.md#look-alike-names) and [admin-cli.md](admin-cli.md#look-alike-names). `halcyon-admin names reserved-list`, `reserved-add`, `reserved-remove` (scope `names:read`, `names:write`); `names conflicts --set accounts|groups|regions|estates` (the existing
names that look like another of their set or match a pattern; paged and bounded: at most 200 names a page and a cursor); `names backfill --set accounts|groups` (records the skeleton keys of the names that exist; the same bounded pages); `names lookalikes --name NAME` (the display names whose skeleton equals a name:
a read, audited by its operation and never its text; display names are not restricted, so this is how an operator finds who is posing as a name). **Resetting a display name is still SQL**: brief 20 session A said a typed route is a follow-up, and it is not small (a running region caches display names and a viewer has to be told), so it
is listed for the owner and not built.

### Existing names (the migration)

Existing names are never re-checked and never changed (stored data stays). Core upgrade 20 creates the tables and seeds the patterns. **The user server records the keys of the accounts and the groups that exist, once, in the background, at its first start with the new tables** (only when no key of the set is recorded yet: a restart does not rescan),
and `halcyon-admin names backfill` records those the website toolkit made since (accounts the toolkit creates bypass the check). An existing conflict (two accounts or two groups whose skeletons are equal, or a name that matches a pattern) is reported, never changed: **the first holder of a key keeps it** (`INSERT IGNORE`), the other is what
`names conflicts` lists, with the id of the holder. A regions or estates conflict has no recorded holder, so every member is listed with the others' ids. A page that says some names are `unrecorded` needs the backfill first.

### Security and cost

- **Bounded cost.** A skeleton is a few small strings for a name of at most 256 UTF-16 units (a longer text is refused, never worked on), the tables are static spans searched in place (13 comparisons a character, no allocation of the table; a test pins under 16 KB a call), a check is one indexed read and the pattern list from memory (one read per
  five seconds per process), and a region or estate check compares at most 20,000 names in memory. Every scan an operator runs is one page of at most 200 names and a cursor, so at most 200 indexed lookups a call.
- **No probing.** The refusal of a look-alike and of a reserved name is one code and one message; the existing exact check keeps its own (it is the old behaviour, and the avatar picker lists names anyway). The log names the set and the id, never a name or a pattern.
- **Exposure.** A skeleton refusal tells the creator less than the exact check does, creation is operator-scoped, and the picker already lists names. A public self-registration route, if one is ever added, needs a rate limit (that is true for the exact check already).
- **The key is a hash.** `name_skeletons` holds the SHA-256 of a skeleton, so no name is in it and its key is a fixed width.
- **A database without the tables.** With the policy on, account and group creation fail (and say so in the log) until `hc-database --upgrade --type core` has been run, rather than create a name the policy could not check; set `[NamePolicy] Confusables = off` to go on without.

### Decisions for the owner, and limits

- **The colon** is refused as a server format rule though the profile allows it (above). **Rare ideographs outside the Basic Multilingual Plane** are refused because the profile does not recommend them.
- **Names of marks alone** are refused. Stacked marks are not limited in an account name (display names limit them to three): the owner said restrict only by the server's needs.
- **The grid's own name is reserved from the configuration, not seeded as a row**, so an operator cannot delete it by mistake and the upgrade does not have to know it.
- **The local console may make a reserved name**; the admin API needs `names:override`.
- **Orphaned group keys.** Groups are never deleted today (only a creation that failed is undone, and that releases the key). A deleted group would leave its key until the backfill is changed to prune: there is no such code path.
- **A race between two creations of look-alike regions** is possible for the few milliseconds between the check and the insert (regions and estates are compared in memory and have no table of keys); it is operator-only and the report finds it.
- **Resetting a display name** by a typed route is not built (above).

## For the owner

- **The `halcyon-admin` text cleaner** replaces every control and format character by `?` except the zero-width joiner and non-joiner and the two direction marks (done on the owner's recommendation): an emoji family and an Arabic line with a number print as sent, and the bidirectional overrides, embeddings and isolates and the invisible fillers are still `?`.
- **The object-name limit** (63 UTF-8 bytes, as Recalled for Second Life, or 63 characters as it is today) is not decided here; it waits for the check request.
- **LSL units and limits**: when the check request is answered, whether `llStringLength` and the cut functions should count code points or bytes, whether the object name limit is in bytes, and what `llToUpper` does to non-ASCII are one-line changes in `LSLSystemAPI.cs`, each with its `UnicodeLslTests` row.
- **The people search's legacy half** keeps what an account name may hold (part B), so a name in another script is found by the legacy half too.
