#!/bin/sh
# Test with the actual native release when available, otherwise a small local fixture.
set -eu
root=$1
case "$root" in
    /*) ;;
    *) root=$PWD/$root ;;
esac
tag=$2
os=$3
case "$os" in
    Linux) rid=linux-x64; arch=x86_64 ;;
    Darwin) rid=osx-arm64; arch=arm64 ;;
    *) exit 2 ;;
esac
archive=MediaMatch-CLI-${tag#v}-$rid.tar.gz
mkdir "$root"
trap 'rm -rf "$root"' EXIT
export MEDIAMATCH_PREFIX="$root/path with spaces" FIXTURES="$root" TEST_OS="$os" TEST_ARCH="$arch"
export EXPECTED_URL="https://github.com/swigerb/MediaMatch/releases/download/$tag"
mkdir "$root/tools" "$root/source"
cat > "$root/tools/uname" <<'SH'
#!/bin/sh
case "$1" in
    -s) echo "$TEST_OS" ;;
    -m) echo "$TEST_ARCH" ;;
    *) exit 1 ;;
esac
SH
cat > "$root/tools/curl" <<'SH'
#!/bin/sh
set -eu
while [ "$1" != --output ]; do shift; done
file=${3##*/}
[ "$3" = "$EXPECTED_URL/$file" ]
cp "$FIXTURES/$file" "$2"
SH
chmod +x "$root/tools/"*
export PATH="$root/tools:$PATH"
if [ "$#" -eq 4 ]; then
    cp "$4/$archive" "$root/$archive"
    cp "$4/SHA256SUMS" "$root/SHA256SUMS"
    installer="$4/install.sh"
else
    mkdir "$root/source/THIRD_PARTY_LICENSES"
    printf '#!/bin/sh\necho CLI\n' > "$root/source/mediamatch"
    echo "MIT" > "$root/source/LICENSE.txt"
    echo "Notices" > "$root/source/THIRD_PARTY_NOTICES.md"
    echo "vendor" > "$root/source/THIRD_PARTY_LICENSES/license.txt"
    tar -czf "$root/$archive" -C "$root/source" mediamatch LICENSE.txt THIRD_PARTY_NOTICES.md THIRD_PARTY_LICENSES
    digest=$(sha256sum < "$root/$archive")
    printf '%s  %s\n' "${digest%% *}" "$archive" > "$root/SHA256SUMS"
    installer=install.sh
fi
sh "$installer" "$tag" > "$root/installed.log"
grep -q 'PATH' "$root/installed.log"
entry=$MEDIAMATCH_PREFIX/bin/mediamatch
[ -x "$entry" ]
tar -xOzf "$root/$archive" mediamatch | cmp - "$entry"
[ -s "$MEDIAMATCH_PREFIX/share/mediamatch/$tag/LICENSE.txt" ]
if [ "$#" -eq 4 ]; then
    export MEDIAMATCH_SETTINGS_DIR="$root/settings" MEDIAMATCH_LOG_DIR="$root/logs"
    export DOTNET_BUNDLE_EXTRACT_BASE_DIR="$root/bundle"
    "$entry" --version | grep -F "${tag#v}+"
fi
printf 'previous installation\n' > "$entry"
reject() {
    if sh "$installer" "$tag" > "$root/failed.log" 2>&1; then
        echo "Unexpected installer success: $1" >&2
        exit 1
    fi
    grep -q "$1" "$root/failed.log"
    grep -qx 'previous installation' "$entry"
}
printf 'tampered\n' >> "$root/$archive"
reject 'SHA-256 mismatch'
cp "$root/SHA256SUMS" "$root/original"
cat "$root/original" >> "$root/SHA256SUMS"
reject 'duplicate SHA256SUMS'
printf 'bad-hash  %s\n' "$archive" > "$root/SHA256SUMS"
reject 'missing, invalid'
: > "$root/SHA256SUMS"
reject 'missing, invalid'
TEST_ARCH=unsupported
reject 'no self-contained release'
tag=v1.1.0-preview.1
reject 'invalid release tag'
