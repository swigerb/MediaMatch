on logContains(logPath, markerText)
    if (size of (info for (POSIX file logPath))) = 0 then
        return false
    end if
    return (read POSIX file logPath) contains markerText
end logContains

on waitForMarker(logPath, markerText)
    repeat 100 times
        if my logContains(logPath, markerText) then
            return
        end if
        delay 0.2
    end repeat
    error "Native picker did not reach: " & markerText
end waitForMarker

on selectPath(targetProcess, fixturePath, logPath, completionMarker)
    tell application "System Events"
        tell targetProcess
            set frontmost to true
            delay 0.5
            keystroke "g" using {command down, shift down}
            delay 0.5
            keystroke "a" using {command down}
            keystroke fixturePath
            key code 36
            delay 0.5
            if not (my logContains(logPath, completionMarker)) then
                if (count of windows) > 1 or ((count of windows) > 0 and (exists sheet 1 of window 1)) then
                    key code 36
                end if
            end if
        end tell
    end tell
end selectPath

on run argv
    set fixtureFile to item 1 of argv
    set fixtureFolder to item 2 of argv
    set appLog to item 3 of argv

    my waitForMarker(appLog, "MediaMatch native picker smoke requesting file.")

    tell application "System Events"
        set targetProcess to missing value
        repeat 100 times
            set mediaMatchProcesses to every application process whose name contains "MediaMatch"
            if (count of mediaMatchProcesses) > 0 then
                set targetProcess to item 1 of mediaMatchProcesses
                set frontmost of targetProcess to true
                exit repeat
            end if
            delay 0.2
        end repeat

        if targetProcess is missing value then
            error "MediaMatch native process was not found."
        end if

        set pickerVisible to false
        tell targetProcess
            repeat 100 times
                if (count of windows) > 1 or ((count of windows) > 0 and (exists sheet 1 of window 1)) then
                    set pickerVisible to true
                    exit repeat
                end if
                delay 0.2
            end repeat
        end tell
        if not pickerVisible then
            error "The native file picker did not become visible."
        end if

        my selectPath(targetProcess, fixtureFile, appLog, "MediaMatch native file picker preview passed:")
        my waitForMarker(appLog, "MediaMatch native file picker preview passed:")
        my waitForMarker(appLog, "MediaMatch native picker smoke requesting folder.")

        tell targetProcess
            set pickerVisible to false
            repeat 100 times
                if (count of windows) > 1 or ((count of windows) > 0 and (exists sheet 1 of window 1)) then
                    set pickerVisible to true
                    exit repeat
                end if
                delay 0.2
            end repeat
        end tell
        if not pickerVisible then
            error "The native folder picker did not become visible."
        end if

        my selectPath(targetProcess, fixtureFolder, appLog, "MediaMatch native file/folder picker smoke passed.")
        my waitForMarker(appLog, "MediaMatch native file/folder picker smoke passed.")
    end tell
end run
