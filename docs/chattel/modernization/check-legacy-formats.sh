#!/usr/bin/env bash
# Verify checked-in fixtures against archived legacy runtime source, without host DLLs.
# --capture writes candidate fixtures under the evidence directory; never into the repo.
# --all additionally runs both complete test assemblies (one known baseline failure).
set -euo pipefail
mode=${1:---verify}
case "$mode" in --verify|--capture|--all) ;; *) printf 'Usage: %s [--verify|--capture|--all]\n' "$0" >&2; exit 2 ;; esac
repo=$(cd "$(dirname "$0")/../.." && pwd)
evidence=$(mktemp -d "${TMPDIR:-/tmp}/chattel-characterization.XXXXXX")
printf 'Evidence directory: %s\n' "$evidence"
git -C "$repo" archive 40a9c999cc023d5e325ed09801d04dc69c18d0b1 | tar -x -C "$evidence"
cp "$repo/Source/ChattelTests/TestLegacyFormats.cs" "$evidence/Source/ChattelTests/"
# Overlay test-only project additions onto the archived project; never copy runtime edits.
python3 - "$evidence/Source/ChattelTests/ChattelTests.csproj" <<'PY'
import pathlib, sys
p = pathlib.Path(sys.argv[1])
b = p.read_bytes().replace(b'    <Compile Include="TestWriteCacheNode.cs" />', b'    <Compile Include="TestLegacyFormats.cs" />\r\n    <Compile Include="TestWriteCacheNode.cs" />')
b = b.replace(b'    <None Include="packages.config" />', b'    <EmbeddedResource Include="Fixtures\\LegacyFormats\\*.hex" />\r\n    <None Include="packages.config" />')
p.write_bytes(b)
PY
mkdir -p "$evidence/Source/ChattelTests/Fixtures/LegacyFormats"
cp "$repo/Source/ChattelTests/Fixtures/LegacyFormats/"*.hex "$evidence/Source/ChattelTests/Fixtures/LegacyFormats/"
cp "$repo/docs/modernization/capture-legacy-formats.cs" "$evidence/"
docker run --rm -i -e "CHARACTERIZATION_MODE=$mode" -v "$evidence:/work" -w /work \
  mono@sha256:34d816779b1248b5cfd095770b64ecbaf1798e2aca693a91c11a018dce9c7ad5 bash -s <<'CONTAINER'
set -euo pipefail
nuget restore Chattel.sln -NonInteractive > restore.log 2>&1
msbuild Chattel.sln /p:Configuration=Release /p:Platform=x64 /v:minimal > build.log 2>&1
if [ "$CHARACTERIZATION_MODE" = --capture ]; then
  mcs -out:bin/capture.exe -r:bin/ChattelTests.dll -r:bin/Chattel.dll -r:bin/protobuf-net.dll -r:bin/InWorldz.Whip.Client.dll capture-legacy-formats.cs
  mono bin/capture.exe candidate-fixtures
  sha256sum candidate-fixtures/*.hex > candidate-sha256.txt
  exit 0
fi
nuget install NUnit.ConsoleRunner -Version 3.10.0 -OutputDirectory tools -NonInteractive > runner-restore.log 2>&1
chmod -R a+rwX /work
su -s /bin/bash nobody -c 'mono tools/NUnit.ConsoleRunner.3.10.0/tools/nunit3-console.exe bin/ChattelTests.dll --where cat==Characterization --workers=1 --result=characterization-tests.xml > characterization-test.log 2>&1' || { tail -60 characterization-test.log; exit 1; }
tail -14 characterization-test.log
if [ "$CHARACTERIZATION_MODE" = --all ]; then
  set +e
  su -s /bin/bash nobody -c 'mono tools/NUnit.ConsoleRunner.3.10.0/tools/nunit3-console.exe bin/ChattelTests.dll bin/Chattel-AssetToolsTests.dll --workers=1 --result=all-tests.xml > all-test.log 2>&1'
  result=$?
  tail -35 all-test.log
  exit "$result"
fi
CONTAINER
