# CI, verification, and releases

## Local verification

Install the pinned developer tools, then use the same mise tasks as CI:

```sh
mise install
mise run test
mise run integration
mise run grammar-check
mise run audit
```

`mise run test` builds and runs the unit/regression suite. Integration tests
run on Ubuntu with Docker available for Testcontainers. Grammar verification
regenerates or checks generated parser artifacts against `grammar/`. The
dependency audit fails when the package audit reports vulnerable dependencies.
The task implementations live in `mise.toml` and the referenced scripts.

## Continuous integration

The CI workflow runs on pushes, pull requests, and manual dispatch. Unit and
regression tests run on Ubuntu and Windows; integration tests, grammar
verification, and dependency auditing run on Ubuntu. Actions are pinned to
full commit SHAs, with the upstream release included in a comment. Workflow
permissions are read-only unless a release needs to publish assets.

## Releases

Push a tag in the form `vMAJOR.MINOR.PATCH`, with optional SemVer prerelease or
build metadata, to run the release workflow. The workflow validates the tag,
reuses the full CI verification workflow, and applies the tag's version to the
NuGet package and CLI build. It publishes the library package and
framework-dependent CLI archives for Linux, macOS, and Windows on x64 and
arm64, plus a `SHA256SUMS` file, to a GitHub Release.

The CLI archives require the .NET 11 runtime on the target machine and are
invoked with `dotnet CompilerRunner.dll`. The workflow does not publish to
NuGet.org; that would require separate publishing credentials and a deliberate
release policy.

