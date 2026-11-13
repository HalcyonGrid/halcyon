# Working in Chattel

Read README.md for usage and docs/adr for architecture decisions. Use mise; there
is no system .NET requirement. SDK and package versions are pinned in mise.toml,
global.json and Directory.Packages.props. Outputs belong under artifacts/.

```sh
mise install
mise run build:release
mise run test
mise run test:integration   # Docker, network and Linux containers required
mise run format
mise run pack
```

Source/Chattel is the storage and upstream pipeline; Source/Chattel-AssetTools
provides image decoding. tests/Chattel.IntegrationTests owns real disk and WHIP
integration. samples/QuickStart is the compiled README example.

Stored protobuf bytes, local paths, write-cache records and WHIP framing are
contracts. Preserve the frozen fixtures; add a migration ADR for any deliberate
format change. Test cancellation, shared operations and recovery when changing
reader/writer behavior. Cancellation of an accepted write only cancels waiting.
The callback wrapper completes before returning, including joining reads; this
deliberate Chattel 3 timing change is recorded in ADR 0011 after consumer review.
Dispose returned SKBitmap instances.

Use central package versions and maintained dependencies. The legacy WHIP client
still produces NU1701 and requires its separate modernization before release.
The integration Dockerfile contains test-only compatibility adaptations; it is
not a production server image. Do not edit sibling repositories as a side effect.

Preserve existing BOMs and mixed line endings. Formatting checks cover tests/
and samples/; a bulk normalization of Source/ requires its own change and
.gitattributes first (ADR 0010). New code uses four spaces and LF.

Work on a topic branch. Preserve the existing pre-modernization stash. The
current migration spans pre-existing uncommitted edits: do not commit those on
behalf of another phase. Build and tests must pass before a commit. Do not push,
tag, publish, or run delivery workflows unless the owner requests it.
