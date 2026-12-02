# Releasing Chattel and the WHIP client

Chattel (with Chattel-AssetTools) and Halcyon.Whip.Client are published to NuGet from the
Halcyon repository (ADR 0026), each by its own tag. **Publish the WHIP client first**:
Chattel 3 depends on Halcyon.Whip.Client 2.1.

| Package | Project | Version (VersionPrefix) | Tag |
| --- | --- | --- | --- |
| Halcyon.Whip.Client | `src/Halcyon.Whip.Client` | 2.1.0 | `whip-client/v2.1.0` |
| Chattel, Chattel-AssetTools | `src/Chattel`, `src/Chattel-AssetTools` | 3.0.0 | `chattel/v3.0.0` |

Review the 3.0 breaking changes in `src/Chattel/CHANGELOG.md` and ADRs chattel/0008
to chattel/0011 before the first release. Halcyon.Whip.Client 2 is the 2018 rename of
InWorldz.Whip.Client (ADR whip-client/0007); consumers of 1.1.0.6 change their `using`
lines from `InWorldz.Whip.Client` to `Halcyon.Whip.Client`. Its first release is 2.1.0 (the
project's `VersionPrefix`): 2.1.0 adds `AssetNotFoundError`, which Chattel 3 needs to tell a missing asset
from an outage.

## Account setup (owner, once)

The workflow `.github/workflows/packages.yaml` runs only in `HalcyonGrid/halcyon` and uses
the GitHub environment `nuget`. Create that environment, limit it to the two tag patterns,
and configure:

- Secret `NUGET_USER`: the NuGet profile name, not an email address.
- A NuGet trusted-publishing policy: owner `HalcyonGrid`, repository `halcyon`, workflow
  file `packages.yaml` (file name only), environment `nuget`, for the packages
  `Halcyon.Whip.Client`, `Chattel` and `Chattel-AssetTools`.
- If the account cannot use OIDC, set the repository variable `NUGET_AUTH_MODE` to
  `api-key` and the environment secret `NUGET_API_KEY` to a scoped publish key.

See Microsoft's [trusted publishing setup](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing).
None of this has been created or tested yet; no package has been published.

## Validate and publish (owner)

From a clean, committed checkout of the branch to release:

```sh
mise install
mise run build:release
mise run test
mise run test:integration
mise run pack
mise exec -- dotnet run --project samples/Chattel.QuickStart
```

`artifacts/packages` should hold a `.nupkg` and `.snupkg` for each of the three packages,
each with net10.0 and net11.0 assemblies and the README. Then, for each package in order:

```sh
git tag -a whip-client/v2.1.0 -m 'Halcyon.Whip.Client 2.1.0'
git push HalcyonGrid HEAD whip-client/v2.1.0
# after it is on nuget.org:
git tag -a chattel/v3.0.0 -m 'Chattel 3.0.0'
git push HalcyonGrid chattel/v3.0.0
```

The workflow checks that the tag's version equals the project's `VersionPrefix`, then builds
and packs (it runs no tests: CI runs the suites on every push to master, so tag a commit whose CI run is
green), attaches the packages to a draft GitHub
release, and pushes them (with symbols) to NuGet. Inspect the draft release and the NuGet
pages, then publish the release. NuGet versions are immutable; a fix needs a new version
(change `VersionPrefix` in the project file, then tag it).

For a manual release instead of the workflow, with a scoped key in the environment:

```sh
mise run pack
mise exec -- dotnet nuget push 'artifacts/packages/Halcyon.Whip.Client.2.1.0.nupkg' --api-key "$NUGET_API_KEY" --source https://api.nuget.org/v3/index.json --skip-duplicate
mise exec -- dotnet nuget push 'artifacts/packages/Chattel*.3.0.0.nupkg' --api-key "$NUGET_API_KEY" --source https://api.nuget.org/v3/index.json --skip-duplicate
```

## Halcyon itself

Halcyon builds Chattel and the WHIP client from source through project references, so it
does not wait for a release. `src/Halcyon.Framework/AssetStore.cs` already runs on Chattel 3
through its callback API; moving it to the task API (`GetAssetAsync` returning a task,
`PutAssetAsync`) is a separate change (handoff brief 06's report lists what to handle:
null reads, cancellation without rollback, disposing `SKBitmap`).
