# The script editor's syntax file: `LSLSyntax` and `ScriptDefinitions`

The viewer's script editor colours keywords, shows a tooltip for each function, constant and event, and flags the
functions only a god may use, from a keyword file. Halcyon **generates that file from Phlox's own tables**, so the editor knows exactly what Halcyon compiles: every function (the `ll*` functions and Halcyon's own
`iw*` and `bot*` families), every constant, every event, and the `hal*` and `HAL_*` spellings of the Halcyon names ([ADR phlox/0010](phlox/adr/)), and nothing the compiler would reject. The viewer target is [ADR 0022](adr/0022-viewer-support-target.md).

Levels as elsewhere: **Documented** (the viewer's source, file and function), **Recalled**, **Measured**. The viewer read is Firestorm's `master`, 2026-11-20. Nothing here is Recalled or Measured.

## What the viewer does

**Documented** (Firestorm `llsyntaxid.cpp`, `LLSyntaxDefCache::updateSyntaxId`, `fetchKeywords`, `fetchKeywordsFileCoro`, `fetchKeywordsDefsCoro`, `checkCacheAndLoad`, `buildCacheDirectoryName`,
`isSupportedVersion`; `llui/llkeywords.cpp`, `LLKeywords::processTokensGroup`, `getArguments`):

- **When it asks.** Only when the region's simulator features carry **`LSLSyntaxId`** (a UUID). The capability is then `ScriptDefinitions` if the region offers it, else `LSLSyntax`. A region without the feature
  leaves the viewer on its own bundled file, which is Second Life's (so it colours and describes Second Life's functions and knows nothing of `iw*`, `bot*` or `hal*`).
- **What forces a fetch.** The id. The viewer keeps one cache directory per id (`syntax_<id>` in its cache) and fetches only for an id it has no directory for; **it never asks again for an id it holds**. So the id must change
  when the file changes, and only then. Halcyon's id is the **first 16 bytes of the SHA-256 of the file**, as a UUID: a change to Phlox's tables is a new file and a new id, and nothing else is.
- **The schema version.** The file's `llsd-lsl-syntax-version` must be the integer `2` (`LLSD_SYNTAX_LSL_VERSION_EXPECTED`; the comment in the source says it changes with the schema and "should not be changed if the
  keywords and hints content changes"). A file of another version is refused with a log line.
- **`LSLSyntax`**: `GET`, the file itself (an LLSD map). **`ScriptDefinitions`**: `GET`, `{ files: { "lsl_keywords.xml": the file, "lua_keywords.xml": ... } }`; a region may leave out a language it has none of and the
  viewer keeps its own: Halcyon has no Lua, so it sends the LSL file only.
- **The file's shape** (`processTokensGroup`): the groups `functions`, `constants`, `events`, `controls` and `types`, each a map from a name to a map of fields. A function has `arguments` (an array of one-key maps,
  `name: { type, tooltip }`), `return` (a type name), `energy` and `sleep` (numbers), `tooltip`, `deprecated` and `god-mode` (booleans); the viewer builds the tooltip "return name(arguments);" itself, adds
  "Energy: n" when `energy` is absent or not negative, ", Sleep: n" when `sleep` is there, and then the `tooltip` text; a `deprecated` function is drawn in the deprecated colour and a `god-mode` one in the god colour.
  A constant has `type`, `value` and `tooltip`; an event has `arguments` (the tooltip is "name(arguments)"). The viewer's `energy` is read with `std::stod`: it must be a number.

## What Halcyon does

`LslSyntaxModule` (`src/Halcyon.Scripting/LslSyntax/`), one per region, offered to every agent, announces `LSLSyntaxId` through the simulator features module and registers the two capabilities; **`LslSyntaxDocument`**
makes the file.

| | |
| --- | --- |
| Source | `Defaults.SystemMethods` (590 functions: name, return type, argument types, and the argument names the file uses where Second Life has none for them), `DefaultConstants.Constants` (name, type, value) and `SupportedEventList` (36 events: name and argument types), in `src/Halcyon.Phlox`. **The file is made from them every time, nothing is copied by hand**, so a function added to the tables is in the file the next build. |
| Aliases | Every `iwName` also as `halName` and every `IW_NAME` as `HAL_NAME` (the compiler accepts both and makes the same bytecode); the alias's tooltip says "Another name for iwName: the same function." |
| Event arguments | The event table has types only. The names (`num_detected`, `tnum`, ...) are Second Life's for an event it defines with the same argument types, and otherwise those in `LslSyntaxDocument.EventArgumentNames`. **A new event needs its names there**: `LslSyntaxDocumentTests` fails until it has them (an unnamed event is still offered, with `arg1`, `arg2`...). |
| Tooltips | **A name Second Life defines carries Second Life's tooltip**: the function, constant and event text, and each argument's name and tooltip, come from `lsl_definitions.yaml` of Linden Research's [secondlife/lsl-definitions](https://github.com/secondlife/lsl-definitions) (MIT; the copy and its commit are in `tools/Halcyon.LslDefinitions/upstream/`, the licence text in [ThirdPartyLicenses/lsl-definitions.txt](../ThirdPartyLicenses/lsl-definitions.txt)). `mise run lsl-definitions:build` writes the text into `src/Halcyon.Scripting/LslSyntax/SecondLifeLslText.g.cs` (generated, never edited by hand; a test regenerates it and compares every byte). **Arguments**: Second Life's argument names and tooltips are used where the argument count and every argument type are Phlox's, and Phlox's own names with no argument tooltip where they are not (the parity guard holds the signatures, so today that is every shared function). `Defaults.ParamNames` is not touched. **Halcyon's own words**: `SecondLifeTextOverrides` (hand-written, one line per name with the reason beside it) replaces the text of a name where Second Life's is untrue of Halcyon (a currency, a limit, a value that is always 0, a function that does nothing here, an experience, a clock, a mail address); text that is only worded differently is left as Second Life has it. **A name only Halcyon has** (`iw*`, `bot*`, `hal*`, the constants Second Life lacks) has no tooltip, except an alias, which says what it is the alias of. The control words and the types have a line of our own. |
| `energy`, `sleep`, `deprecated` | Halcyon has no energy and no per-function sleep time in its tables: `energy` is `-1` (the viewer then leaves the line out of the tooltip), `sleep` is absent, nothing is marked deprecated (not even the `iw` names, which are deprecated in [lsl-coverage.md](lsl-coverage.md#the-iw-names-are-deprecated-new-names-are-hal--hal_) and not in world: the viewer would draw them in the deprecated colour in the editor, which is a notice). **Not made up.** If the tables learn a sleep time, the generator is the one place to add it. |
| God functions | `llGodLikeRezObject`, `llSetInventoryPermMask`, `llSetObjectPermMask`: the three the engine gates (`LSLSystemAPI.GodFunctionsAllowed`: the engine setting `AllowGodFunctions` and the owner's god level), marked `god-mode`. `LslSyntaxDocument.GodModeFunctions` is the list; a test holds it to the three. |
| Format | LLSD XML written by hand in one fixed order: groups, names and fields sorted ordinally; reals and integers in the invariant culture; markup characters escaped. **The same tables always give the same bytes** (tested), and the file is independent of any dictionary's order. |
| The id | The first 16 bytes of the SHA-256 of the file, as a UUID. A test fetches the file through a real region and checks that the hash of what arrived is the id the features carry. |
| Cost | Built once (the first time it is asked for, which is the region's start: the id is needed for the features), kept as text and bytes; **a request does no work** but send the kept text. The file is about 670 KB (the largest allowed is 1 MiB, enforced when it is built); an agent may fetch 10 times a minute (the viewer fetches once for each new id). |
| Offered | Always. There is no setting: a grid with no use for it is one whose viewers are on Second Life's file, which they are also on when it is not offered. |

## Changing Phlox's tables

Nothing in the generator needs an edit for a **new function or constant**: it is in the file, with a new id, the next time the tables are built. A **new event** needs its argument names in `EventArgumentNames`. A **new god
function** needs adding to `GodModeFunctions` (the gate in `LSLSystemAPI` is the other place). `LslSyntaxDocumentTests` reads the generated file back as the viewer does and holds every function, alias, constant and
event of the tables to it, so a function that did not reach the file would fail, and a test with one more function in the tables shows that the file follows them.

## Security

The file is public data derived from code; it holds no setting, name or secret. Requests are rate limited per agent and cost nothing but sending the kept text. The module logs nothing per request.

## Tests

`LslSyntaxDocumentTests` (`tests/Halcyon.Scripting.Tests/`: the format and version, the controls and types, every function with its return and argument names and types, every `iw`, `bot` and `hal` name, nothing in the file
that the tables do not hold, every constant with type and value, every event with named arguments, Second Life's tooltip and argument help for each name it defines, an argument that is not Phlox's keeping Phlox's names, every override held to a name Second Life defines and the editor shows, no tooltip for a name only Halcyon has, the god functions, no energy or sleep made up, aliases, determinism and the id, a function, constant and event added to the
tables reaching the file, the size bound, `ScriptDefinitions`, the rate limit) and `LslSyntaxTests` (`tests/Halcyon.ViewerTests/`: a headless viewer on a real region reads `LSLSyntaxId` from the features, fetches both
capabilities, checks the version and some known names, and that the id is the hash of what arrived; a flood is cut at 429). The capability names are in `capability-names.txt`.

## Known limits

- **The tooltip text is Second Life's** wherever Halcyon has not worded a name itself, and it is as current as the commit recorded in `tools/Halcyon.LslDefinitions/upstream/SOURCE.txt`. Every text the editor shows was read against Halcyon's code, and a statement found untrue here is replaced in `SecondLifeTextOverrides`: a currency, a range or limit, a value that is always 0, a function or flag that does nothing here, a feature Halcyon lacks (experiences, pathfinding). Where the code does not settle a claim (a range Halcyon does not clamp, for example), Second Life's text stays.
- **A function has no `energy` and no `sleep`** in the file: Halcyon keeps neither per function, and some delays differ from Second Life's on purpose.
- **Second Life's functions Halcyon lacks are not in the file** (the editor shows them as unknown words, which is the truth: a script that calls one does not compile here).
- **A viewer that does not read `LSLSyntaxId`** (an older one) keeps its own file.
