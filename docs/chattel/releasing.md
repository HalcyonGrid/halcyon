# Releasing Chattel

3.0.0 is proposed. Before release, finish the separate WHIP client modernization
and replace the temporary .NET Framework-only InWorldz.Whip.Client 1.1.0.6 package.
The live-server test is an interoperability check, not evidence that this dependency
is maintained. Review all 3.0 breaking changes in CHANGELOG.md and ADRs 0008–0010.

## Account setup (owner)

The tag workflow runs only in kf6kjg/chattel and uses the GitHub environment `nuget`.
Create that environment, limit deployment tags as appropriate, and configure:

- Secret `NUGET_USER`: the NuGet profile name, not an email address.
- A NuGet trusted-publishing policy: owner `kf6kjg`, repository `chattel`, workflow
  file `cd.yaml` (file name only), environment `nuget`, scoped to `Chattel` and
  `Chattel-AssetTools` owned by the publishing account.
- If this account cannot use OIDC, set repository variable `NUGET_AUTH_MODE` to
  `api-key` and environment secret `NUGET_API_KEY` to a scoped publish credential.
  Otherwise leave the variable unset; NuGet/login exchanges the GitHub OIDC token.

See Microsoft's [trusted publishing setup](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing).
These settings have not been created or tested by this phase. No workflow has
been dispatched and no package has been published.

## Validate and publish (owner)

Review and commit the entire migration on its topic branch before tagging. Existing
phase changes were already uncommitted when delivery work began. Do not tag that
working tree: SourceLink and the release must refer to committed source.

```sh
mise install
mise run build:release
mise run test
mise run test:integration
mise run format
mise run pack
mise exec -- dotnet run --project samples/QuickStart
```

Check `artifacts/packages` contains Chattel and Chattel-AssetTools nupkg/snupkg
pairs, each version 3.0.0, with net10.0 and net11.0 assets. Confirm the independent
review and remaining client work are complete. Then the owner runs:

```sh
git tag -a v3.0.0 -m 'Chattel 3.0.0'
git push origin HEAD
git push origin v3.0.0
```

The tag workflow packs with the tag version, uploads workflow artifacts and attaches
them to a draft GitHub release, then publishes to NuGet. Dotnet nuget push uploads
the adjacent snupkg automatically. Inspect the draft release and NuGet results;
publish the GitHub release when satisfied. A retry uses --skip-duplicate. Existing
NuGet versions are immutable; changing source requires a new version.

For manual publication instead of the workflow, pack the committed release and run
with a scoped key in the environment (do not run both paths concurrently):

```sh
mise exec -- dotnet pack Chattel.slnx -c Release -p:Version=3.0.0 --output artifacts/packages
mise exec -- dotnet nuget push 'artifacts/packages/*.nupkg' --api-key "$NUGET_API_KEY" --source https://api.nuget.org/v3/index.json --skip-duplicate
```

## Halcyon consumer migration

After publication, update Halcyon's Directory.Packages.props to Chattel 3.0.0.
Remove AssetServerCF configuration; use WHIP or local storage. Await the new
reader/writer task overloads in AssetStore, account for null reads and cancellation
of waits without rollback, and retain the writer/backend until accepted work ends.
Change ToImage<T>() calls to ToImage() and dispose SKBitmap results. Remove legacy
compatibility suppressions once the replacement client graph permits it. Stored
asset and write-cache formats require no migration. This phase does not edit Halcyon.
