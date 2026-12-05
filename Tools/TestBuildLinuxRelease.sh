#!/usr/bin/env bash
set -euo pipefail

repo=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
fixture=$(mktemp -d)
trap 'rm -rf -- "$fixture"' EXIT
mkdir -p "$fixture/Tools"
cp "$repo/Tools/BuildLinuxRelease.sh" "$fixture/Tools/"

fake="$fixture/Fake Unity"
install -m 755 /dev/stdin "$fake" <<'UNITY'
#!/usr/bin/env bash
set -euo pipefail
[[ $PWD == "$(dirname -- "$0")" ]]
[[ "$*" == *'-buildTarget Linux64'* ]]
[[ "$*" == *'-executeMethod OmsiMapEditor.Editor.LinuxPlayerBuild.BuildRelease'* ]]
stage=${MAPWORKS_LINUX_RELEASE_DIR:?}
player="$stage/OMSI MapWorks"
mkdir -p "$player/OMSIMapWorks_Data/StreamingAssets/locales" "$player/OMSIMapWorks_BurstDebugInformation_DoNotShip" \
    "$player/OMSIMapWorks_BackUpThisFolder_ButDontShipItWithYourGame"
touch "$player/OMSIMapWorks.x86_64" "$player/UnityPlayer.so" \
    "$player/OMSIMapWorks_Data/StreamingAssets/locales/languages.json"
printf '%s\n' 1.2.3 > "$stage/version"
exit "${FAKE_UNITY_STATUS:-0}"
UNITY

archive="$fixture/Builds/OMSI-MapWorks-1.2.3-linux-x64.tar.gz"
if FAKE_UNITY_STATUS=42 bash "$fixture/Tools/BuildLinuxRelease.sh" "$fake"; then
    printf '%s\n' 'A failed Unity build must fail the release.' >&2
    exit 1
fi
test ! -e "$archive"
bash "$fixture/Tools/BuildLinuxRelease.sh" "$fake"
mkdir "$fixture/extracted"
tar -xzf "$archive" -C "$fixture/extracted"
player="$fixture/extracted/OMSI MapWorks"
test -x "$player/OMSIMapWorks.x86_64"
test -f "$player/UnityPlayer.so"
test -f "$player/OMSIMapWorks_Data/StreamingAssets/locales/languages.json"
test ! -e "$player/OMSIMapWorks_BurstDebugInformation_DoNotShip"
test ! -e "$player/OMSIMapWorks_BackUpThisFolder_ButDontShipItWithYourGame"
if compgen -G "$fixture/Builds/.linux-release.*" > /dev/null; then
    printf '%s\n' 'The staging directory was not removed.' >&2
    exit 1
fi
printf '%s\n' 'Linux release packaging checks passed.'
