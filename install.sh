#!/bin/sh
# Install a specific published CLI release. Never run the downloaded program here.
set -eu

fail() { printf 'mediamatch: %s\n' "$*" >&2; exit 1; }

[ "$#" -eq 1 ] || fail "usage: sh install.sh vMAJOR.MINOR.PATCH"
tag=$1
case "$tag" in
    *[!v0-9.]*) fail "invalid release tag" ;;
esac
printf '%s\n' "$tag" | grep -Eq '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' ||
    fail "expected a stable release tag, e.g. v1.1.0"

platform="$(uname -s)-$(uname -m)"
case "$platform" in
    Linux-x86_64) rid=linux-x64 ;;
    Darwin-arm64) rid=osx-arm64 ;;
    *) fail "no self-contained release for $platform" ;;
esac
prefix=${MEDIAMATCH_PREFIX:-"$HOME/.local"}
case "$prefix" in
    /*) ;;
    *) fail "MEDIAMATCH_PREFIX must be absolute" ;;
esac
bin=$prefix/bin
mkdir -p "$bin"
stage=$bin/.mediamatch-install.$$
(umask 077 && mkdir "$stage") || fail "cannot create private staging directory"
trap 'rm -rf "$stage"' EXIT
trap 'exit 1' HUP INT TERM

archive="MediaMatch-CLI-${tag#v}-$rid.tar.gz"
base="https://github.com/swigerb/MediaMatch/releases/download/$tag"
download() {
    curl --disable --proto '=https' --proto-redir '=https' --fail --silent --show-error --location \
        --retry 3 --output "$stage/$1" "$base/$1"
}
download SHA256SUMS
expected=$(awk -v file="$archive" '
    $2 == file { n++; if (NF == 2 && length($1) == 64 && $1 ~ /^[0-9a-f]+$/) hash=$1 }
    END { if (n != 1 || !hash) exit 1; print hash }
' "$stage/SHA256SUMS") || fail "missing, invalid or duplicate SHA256SUMS entry for $archive"
download "$archive"
if command -v sha256sum >/dev/null 2>&1; then
    digest=$(sha256sum < "$stage/$archive")
else
    digest=$(shasum -a 256 < "$stage/$archive")
fi
[ "${digest%% *}" = "$expected" ] || fail "SHA-256 mismatch for $archive"

tar -xzf "$stage/$archive" -C "$stage" mediamatch LICENSE.txt THIRD_PARTY_NOTICES.md THIRD_PARTY_LICENSES
[ -s "$stage/mediamatch" ] && [ ! -L "$stage/mediamatch" ] || fail "missing binary"
[ ! -d "$bin/mediamatch" ] || fail "destination is a directory"
chmod 755 "$stage/mediamatch"
notices=$prefix/share/mediamatch/$tag
mkdir -p "$notices"
cp -R "$stage/LICENSE.txt" "$stage/THIRD_PARTY_NOTICES.md" "$stage/THIRD_PARTY_LICENSES" "$notices/"
mv -f "$stage/mediamatch" "$bin/mediamatch"
printf 'Installed %s to %s/mediamatch\n' "$tag" "$bin"
case ":${PATH:-}:" in
    *":$bin:"*) ;;
    *) printf 'Add %s to your PATH before running mediamatch --version.\n' "$bin" ;;
esac
