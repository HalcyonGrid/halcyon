# 0044. Names that are unique are unique by confusable skeleton, each within its own set

- Status: Accepted (2026-11-22, the owner, with one condition: a name that exists is never affected by this record; it governs only the choosing of a new name, see "Acceptance"; proposed 2026-11-20). The owner decided the policy (account names are Unicode and unique by confusable skeleton, mixed-script and look-alike display names stay allowed, groups, regions and estates are unique within their own sets, the server need not follow today's viewers' ASCII login field); the mechanism below is the worker's
- Date: 2026-11-20
- Decided by: the owner for the policy (handoff brief 62, part B: the questions 2 to 6 and the account-name rule); the mechanism below is the worker's, for the owner's acceptance
- Refines: 0035 (a resident's text is utf8mb4; the amendment made account and region names utf8mb4)

## Context

Halcyon takes Unicode wherever a person communicates, **account names included** (the owner: the server restricts only what it needs; today's viewers' ASCII login field is the viewer's limit). A Unicode name can pose as another by look-alike characters (a Cyrillic "а", a Unicode hyphen, a digit for a letter,
invisible and direction characters); the ASCII names already allowed "B0b" beside "Bob". Display names are free by the owner's decision and are not unique.

## Decision

1. **Account names are Unicode, restricted by what the server needs**: NFC, 1 to 32 code points, from the UTS 39 identifier profile (generated from `IdentifierStatus.txt`), no whitespace (the legacy name is split on a space), no dot in a first name (the user name on its first dot), no colon, at least one non-mark. **No mixed-script rule.**
2. **The confusable skeleton** (UTS 39 section 4) is generated as data by `tools/Halcyon.UnicodeData` from the Consortium's files, as text, with the Unicode version and dates in the generated file's header; no package, no native spoof checker. **A name has two keys** (case folded last and first), because the table is for any case.
3. **Unique by skeleton within each set** (accounts by the user name `first.last`, groups, regions, estates), a set on its own; a **Halcyon-owned table** `name_skeletons` for accounts and groups (the website toolkit's schema canaries guard `users`; the key is the SHA-256 of a skeleton, the primary key the race backstop, the explicit check
   `NameGuard.Check` the rule), regions and estates compared in memory. The policy is `[NamePolicy] Confusables = off | warn | refuse` (default refuse).
4. **A reserved name pattern list** in the database (`reserved_name_patterns`, `*` the only wildcard, compared after case folding, skeletonising and stripping combining marks), edited through typed admin API routes and CLI commands; an override for an account or a region needs the scope `names:override` and its own audit line. The grid's own name is reserved from the configuration.
5. **Login is matched by the collation after NFC, never by skeleton.** A look-alike must not reach someone's account.
6. **Existing names are never changed**, only reported: a backfill records the keys of the names that exist (the first holder keeps a key), and a paged, bounded report lists the conflicts.

## Consequences

- A refusal is one code and one message for a look-alike and a reserved name, naming neither the rule nor the pattern nor the other name (no probing).
- A region definition read at start-up, a region registering with the grid server and an estate named after its region only warn: refusing a region to start over its name would be worse than the look-alike.
- The generated data is regenerated when Unicode releases a new version; the file's licence allows redistribution with the notice.
- A database that has not had core upgrade 20 cannot create an account or a group while the policy is on.

## Alternatives not taken

- **ASCII account names** (the first recommendation): the owner rejected it.
- **A mixed-script rule** for accounts: refused by the owner; many legitimate names mix scripts and the skeleton is the defence.
- **A skeleton column on `users`**: changes a table the toolkit's canaries guard.
- **Relying on the unique key alone**: it refuses nothing the collation does not already fold, and an existing conflict cannot be recorded in a unique key.
- **A dependency** (an ICU spoof checker binding): a native dependency; the generated data is small and searched in place.

## Notes after the review of part B (factual; the status and the decisions above are unchanged)

- Decision 1 reads "at least one non-mark". As built, each part needs **at least one letter or decimal digit** (a part of punctuation alone is refused), and a character whose confusable skeleton is a full stop, white space or a separator (the Arabic-Indic digit zero) is refused, so the user name `first.last` cannot be spoofed ([unicode.md](../unicode.md#the-account-name-rule)).
- Decision 2 says a name has two keys; two names are look-alikes **when the sets of their keys intersect**, at whatever position, which is also what the table applies (an earlier in-memory comparison for regions and estates compared the keys position by position).
- Decision 4: patterns are matched against the user name `first.last`, so the seeds of core upgrade 20 stop the single name "Admin" and not "Admin Smith"; **core upgrade 21** seeds the same words followed by `.*`. `*linden*` and a short `[GridInfo] gridname` refuse real names by design (a warning at start-up for a grid name under 5 characters).
- Decision 6: the backfill is **resumed at every start** for the names that hold no key of their own (it first ran only while no key of the set existed), and an operator can see the unrecorded and the keys that have no owner (`names status`, `names orphans`) and free one (`names release`).

## Acceptance (2026-11-22)

The owner accepted this record with one condition: **a name that already exists is never affected by it; only the creation of a new name is.** Decision 6 and the start-up and registration paths (warn only) already hold to that, and login never checks an existing account name against the character rule. One path does not: `PUT /v1/regions/{id}` (`RegionRoutes.Update`) checks the name whenever the body carries one, so a request that sends a look-alike region's **unchanged** name back is refused with `409 name_unavailable`. To hold the condition, an update whose name equals the stored one (after `RegionDefinitionRules.NormalizeName`) is not checked; a rename is. This is to be fixed before the release.

**Fixed (2026-11-22).** `RegionRoutes.Update` reads the stored name and, when the request's name equals it after `RegionDefinitionRules.NormalizeName`, checks nothing (neither the look-alike rule nor the reserved patterns); the request for the override (`allowReservedName`) is still judged first, whatever the name. A rename is checked as a new name is. Every other path was checked against the condition: no other route, console command or viewer tool renames an account, a group or an estate, so those sets are checked at creation only; the paths that read an existing name (login, every read, a region definition read at start-up, a region registering with the grid server, an estate named after its region) never refuse; the backfill and the conflict report change nothing. Tests: `LookalikeNamesApiTests` (an unchanged look-alike or reserved region name sent back on `PUT` succeeds beside the first holder; a real rename to a look-alike or another reserved name is still refused and changes nothing). **Extended (2026-11-22, owner's decision):** a name that differs from the stored one only by case (Marlow to MARLOW) is the same name too, so a pre-existing look-alike pair can be re-cased, the new stored name being the casing asked for; "only by case" is `RegionDefinitionRules.IsSameName`, the simple case folding of the invariant culture on the NFC forms (not a full folding: "Straße" to "STRASSE" and the Turkish dotless and dotted i are different names and are checked), tests `RegionNameCaseTests` and `LookalikeNamesApiTests`.

## Amendment to decision 1 (2026-11-22): every Unified_Ideograph and the small and historic kana

The owner decided on 2026-11-22, all at once and not in steps, that the identifier profile of decision 1 is widened: **an account name may hold every `Unified_Ideograph` and the letters of the small and historic kana blocks, though UTS 39 does not list them `Allowed`.** The reason is that the profile is a recommendation for identifiers, not a statement about what a person's name can hold: it lists the common characters of Han (the main block and 92 and 62 characters of Extensions A and B), so a resident whose name uses a rarer character (the Yoshida surname written with U+20BB7, the Sakai and Kanzaki "saki", U+FA11) would be told their own name has an invalid letter. The font is the viewer's limit, and the server may be more permissive than the client.

What changed (Unicode 18.0.0, measured by the generator over the files and by an independent script):

| | Characters allowed |
| --- | --- |
| Before: UTS 39 `Identifier_Status=Allowed` | 33,792 (19,842 of them Han ideographs) |
| Added: Unified_Ideograph (PropList.txt) | 101,997, of which 82,155 were not allowed |
| Added: the small and historic kana (Katakana Phonetic Extensions, Kana Supplement, Kana Extended-A, Small Kana Extension, the letters of each) | 323, none of them allowed before |
| After | **116,270** |

How: `tools/Halcyon.UnicodeData` reads a version-controlled list, `tools/Halcyon.UnicodeData/identifier-additions.txt` (a rule a line, with its reason), with `PropList.txt` of the same Unicode release as a fourth input, and writes the result as a table of its own in `UnicodeNameData.g.cs` (`ProfileAdditionRanges`); the UTS 39 table is unchanged. The kana are the characters of those four blocks that `DerivedCoreProperties.txt` lists as `ID_Start`, so nothing unassigned comes in whatever the release. Kana Extended-B (the Minnan tone letters) and the halfwidth katakana are not added. The pin test changed on purpose (U+3400, U+20000 and U+20BB7 were pinned "not allowed").

**The skeleton (decision 2) is unchanged**, so what can be typed grew and what is the same name did not. `confusables.txt` maps U+20BB7 to U+5409, so 𠮷田 and 吉田 are one name to the grid: whichever registers second is refused as a look-alike, as it would be had the rare form been allowed from the start. Of the 82,478 characters added, 180 have a prototype (169 map onto another Unified_Ideograph, 11 onto a character of another script, for example U+6729 onto the katakana HO); the kana have none. An operator is told so ([unicode.md](../unicode.md#what-the-identifier-profile-allowed-and-the-widening-of-2026-11-22), [admin-api.md](../admin-api.md#look-alike-names)). The condition of the Acceptance holds: no name that exists is affected, and nothing is re-checked; a name that was refused at 0.9.x can now be chosen.
