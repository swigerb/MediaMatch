#!/usr/bin/env bash

set -euo pipefail

project="${1:?MediaMatch Linux project is required}"
fixture_file="${2:?Fixture file is required}"
fixture_folder="${3:?Fixture folder is required}"
app_log="$(mktemp)"
app_pid=""

cleanup() {
    status=$?
    if [[ -n "$app_pid" ]] && kill -0 "$app_pid" 2>/dev/null; then
        kill "$app_pid"
        wait "$app_pid" 2>/dev/null || true
    fi
    cat "$app_log"
    rm -f "$app_log"
    exit "$status"
}
trap cleanup EXIT

wait_for_picker_window() {
    local previous="${1:-}"
    local deadline=$((SECONDS + 45))
    local window
    local owner_pid
    local owner_exe
    local -a matches

    while (( SECONDS < deadline )); do
        matches=()
        while read -r window; do
            [[ -n "$window" ]] || continue
            [[ "$window" == "$previous" ]] && continue
            owner_pid="$(xdotool getwindowpid "$window" 2>/dev/null)" || continue
            [[ "$owner_pid" =~ ^[0-9]+$ ]] || continue
            owner_exe="$(readlink -f "/proc/$owner_pid/exe" 2>/dev/null)" || continue
            if [[ "${owner_exe##*/}" == "xdg-desktop-portal-gtk" ]]; then
                matches+=("$window")
            fi
        done < <(xdotool search --onlyvisible --name '.*' 2>/dev/null || true)
        if (( ${#matches[@]} == 1 )); then
            window="${matches[0]}"
            echo "Verified unique GTK desktop-portal picker window $window." >&2
            printf '%s\n' "$window"
            return
        fi
        sleep 0.2
    done

    echo "Timed out waiting for exactly one visible GTK desktop-portal picker window." >&2
    while read -r window; do
        echo "Visible window $window: $(xdotool getwindowname "$window" 2>/dev/null || true); PID $(xdotool getwindowpid "$window" 2>/dev/null || true)" >&2
    done < <(xdotool search --onlyvisible --name '.*' 2>/dev/null || true)
    return 1
}

select_path() {
    local window="$1"
    local path="$2"

    xdotool windowfocus --sync "$window"
    xdotool key ctrl+l
    xdotool type --clearmodifiers --delay 1 "$path"
    xdotool key --clearmodifiers Return
    for _ in {1..10}; do
        sleep 1
        if ! xdotool search --onlyvisible --name '.*' 2>/dev/null | grep -qx "$window"; then
            return
        fi
        xdotool windowfocus --sync "$window" || continue
        xdotool key --clearmodifiers Return
    done

    echo "Timed out driving desktop-portal picker window $window with path '$path'." >&2
    return 1
}

export XDG_CURRENT_DESKTOP=GNOME
export XDG_CONFIG_HOME="${XDG_CONFIG_HOME:-$RUNNER_TEMP/mediamatch-xdg}"
mkdir -p "$XDG_CONFIG_HOME/xdg-desktop-portal"
cat >"$XDG_CONFIG_HOME/xdg-desktop-portal/portals.conf" <<'EOF'
[preferred]
default=gtk
org.freedesktop.impl.portal.FileChooser=gtk
EOF

export GTK_USE_PORTAL=1
export MEDIAMATCH_NATIVE_PICKER_SMOKE=1
export MEDIAMATCH_NATIVE_PICKER_SMOKE_FILE="$(realpath "$fixture_file")"
export MEDIAMATCH_NATIVE_PICKER_SMOKE_FOLDER="$(realpath "$fixture_folder")"

# Portal services are activated by D-Bus, not children of this script.
dbus-update-activation-environment \
    DISPLAY XAUTHORITY XDG_CURRENT_DESKTOP XDG_CONFIG_HOME

dotnet run --project "$project" -c Debug --no-build >"$app_log" 2>&1 &
app_pid=$!

file_window="$(wait_for_picker_window)"
echo "Driving native file picker window $file_window."
gdbus introspect \
    --session \
    --dest org.freedesktop.portal.Desktop \
    --object-path /org/freedesktop/portal/desktop \
    | grep -F 'org.freedesktop.portal.FileChooser'
select_path "$file_window" "$MEDIAMATCH_NATIVE_PICKER_SMOKE_FILE"

folder_window="$(wait_for_picker_window "$file_window")"
echo "Driving native folder picker window $folder_window."
select_path "$folder_window" "$MEDIAMATCH_NATIVE_PICKER_SMOKE_FOLDER"

if ! timeout 60s tail --pid="$app_pid" -f /dev/null; then
    echo "MediaMatch did not exit cleanly after the native picker smoke." >&2
    exit 1
fi

wait "$app_pid"
grep -F 'MediaMatch native file picker preview passed:' "$app_log"
grep -F 'MediaMatch native file/folder picker smoke passed.' "$app_log"
