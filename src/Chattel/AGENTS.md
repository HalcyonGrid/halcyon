# Working in Chattel

Chattel lives in the Halcyon repository (ADR 0026). Read the root `AGENTS.md` first;
this file adds what is particular to Chattel. Usage is in this directory's `README.md`,
decisions in `docs/chattel/adr` (cited as `ADR chattel/NNNN`), and release steps in
`docs/chattel/releasing.md`.

Use the repository's mise tasks from the repository root:

```sh
mise run build
mise run test               # includes ChattelTests and Chattel-AssetToolsTests
mise run test:integration   # includes tests/Chattel.IntegrationTests (Docker; builds a WHIP server)
mise run pack               # Chattel, Chattel-AssetTools and Halcyon.Whip.Client
```

Layout: `src/Chattel` is the storage and upstream pipeline,
`src/Chattel-AssetTools` image decoding, `src/Halcyon.Whip.Client` the WHIP
client Chattel uses. Tests are `tests/ChattelTests`, `tests/Chattel-AssetToolsTests` and
`tests/Chattel.IntegrationTests` (real disk and a real WHIP server).
`samples/Chattel.QuickStart` is the compiled README example; `tools/Chattel.SpeedTests`
is a benchmark.

Halcyon (`src/Halcyon.Framework/AssetStore.cs`) is Chattel's consumer in this repository and
uses project references. A change to Chattel's API changes Halcyon in the same commit.

Stored protobuf bytes, local paths, write-cache records and WHIP framing are contracts.
Preserve the frozen fixtures; add a migration record (`docs/chattel/adr`) for any
deliberate format change. Test cancellation, shared operations and recovery when changing
reader or writer behaviour. Cancelling an accepted write only cancels the wait. The
callback wrapper completes before returning, including joining reads (ADR chattel/0011).
Dispose returned SKBitmap instances.

Chattel and the WHIP client are separate NuGet packages with their own versions
(`VersionPrefix` in each project file) and licences (Chattel MIT, the WHIP client
Apache-2.0). They must not depend on Halcyon.

Two of Chattel's files are under other notices: `CloudFilesProvider/StratusAsset.cs` (BSD-3-Clause, InWorldz Halcyon Developers) and `LibLog.cs` (MIT, Damian Hickey). That is why the package's licence expression is `MIT AND BSD-3-Clause` and it carries `THIRD-PARTY-NOTICES.txt` (eng/Package.props). Code added under another notice goes in that file, in `ThirdPartyLicenses/Chattel.txt`, and in the expression, in the same commit.

Formatting: Chattel's source is indented with tabs, kept by the `.editorconfig` in each
Chattel project directory; the integration tests and the sample use four spaces. Preserve
existing BOMs and mixed line endings; a bulk normalization needs its own change
(ADR chattel/0010). Do not push, tag or publish unless the owner asks.
