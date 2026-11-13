#!/usr/bin/env bash
# Build the original committed source, without local DLLs or working-tree edits.
set -euo pipefail
repo=$(git rev-parse --show-toplevel)
baseline_dir=$(mktemp -d "${TMPDIR:-/tmp}/chattel-baseline.XXXXXX")
printf 'Evidence directory: %s\n' "$baseline_dir"
git -C "$repo" archive 40a9c999cc023d5e325ed09801d04dc69c18d0b1 | tar -x -C "$baseline_dir"
docker run --rm -i -v "$baseline_dir:/work" -w /work \
  mono@sha256:34d816779b1248b5cfd095770b64ecbaf1798e2aca693a91c11a018dce9c7ad5 \
  bash -s <<'CONTAINER'
set -euo pipefail
nuget restore Chattel.sln -NonInteractive > restore.log 2>&1
msbuild Chattel.sln /p:Configuration=Release /p:Platform=x64 /v:minimal > build.log 2>&1
nuget install NUnit.ConsoleRunner -Version 3.10.0 -OutputDirectory tools -NonInteractive > runner-restore.log 2>&1
# Only the isolated archive is writable by the unprivileged test process.
chmod -R a+rwX /work
set +e
su -s /bin/bash nobody -c 'mono tools/NUnit.ConsoleRunner.3.10.0/tools/nunit3-console.exe bin/ChattelTests.dll bin/Chattel-AssetToolsTests.dll --workers=1 --result=baseline-tests.xml > test.log 2>&1'
result=$?
tail -35 test.log
exit "$result"
CONTAINER
