# 0009. mise manages the developer toolchain

- Status: Accepted
- Date: 2026-11-10

## Context

Building needed a specific Visual Studio or Mono plus msbuild and nuget on the path, a prebuild script, and Node for a version-bumping script. A devcontainer was started in 2023 to pin this down and was never finished.

## Decision

`mise.toml` at the repository root pins the .NET SDK and defines the tasks (`build`, `test`, `test:integration`, `format`, `clean`). `mise install` followed by `mise run build` is the whole setup. Docker is the one prerequisite mise does not manage; integration tests use it through Testcontainers.

The devcontainer and the `build.sh`/`build.ps1`/`runprebuild.*` scripts are deleted. Editor settings that mattered moved to `.editorconfig`.

## Consequences

- One tool to install, on Linux, macOS or Windows; no container needed to edit and build.
- Tasks are the documented interface. CI should call the same tasks so that local and CI builds cannot drift. (The GitHub workflows have not been rewritten yet and still describe the old build.)
- The npm tooling (`package.json`, eslint, `standard-version`, the TypeScript release scripts) is now unused by the build. It is still in the tree, to be removed with the workflow rewrite.

## Evidence

- Commit cb6c89f2. `mise.toml`.
