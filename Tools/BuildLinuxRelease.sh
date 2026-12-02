#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 || ! -f $1 || ! -x $1 ]]; then
    printf 'Usage: bash %s /path/to/Unity\n' "$0" >&2
    exit 2
fi

unity=$(realpath -- "$1")
repo=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd -- "$repo"
builds="$repo/Builds"
mkdir -p -- "$builds"
stage=$(mktemp -d -- "$builds/.linux-release.XXXXXXXX")
trap 'rm -rf -- "$stage"' EXIT

MAPWORKS_LINUX_RELEASE_DIR="$stage" "$unity" \
    -batchmode -nographics -quit -projectPath "$repo" -buildTarget Linux64 \
    -executeMethod OmsiMapEditor.Editor.LinuxPlayerBuild.BuildRelease -logFile -

if [[ ! -s $stage/version ]]; then
    printf '%s\n' 'Unity did not complete the Linux release build.' >&2
    exit 1
fi
version=$(<"$stage/version")
if [[ ! $version =~ ^[0-9]+(\.[0-9]+)+([+-][A-Za-z0-9.+-]+)?$ ]]; then
    printf 'Invalid release version: %s\n' "$version" >&2
    exit 1
fi

player="$stage/OMSI MapWorks"
if [[ ! -f $player/OMSIMapWorks.x86_64 || ! -f $player/UnityPlayer.so || \
    ! -f $player/OMSIMapWorks_Data/StreamingAssets/locales/languages.json ]]; then
    printf '%s\n' 'The Unity player, runtime library, or language manifest is missing.' >&2
    exit 1
fi
chmod +x -- "$player/OMSIMapWorks.x86_64"

archive="$builds/OMSI-MapWorks-$version-linux-x64.tar.gz"
tar --exclude='*_DoNotShip' --exclude='*_ButDontShipItWithYourGame' \
    -czf "$stage/release.tar.gz" -C "$stage" -- 'OMSI MapWorks'
mv -fT -- "$stage/release.tar.gz" "$archive"
sha256sum -- "$archive"
