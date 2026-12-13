on findByIdentifier(owner, wanted)
    tell application "System Events"
        set directChildren to UI elements of owner
    end tell
    repeat with child in directChildren
        set candidate to contents of child
        try
            if identifier of candidate is wanted then return candidate
        end try
        try
            if description of candidate is wanted then return candidate
        end try
        try
            if title of candidate is wanted then return candidate
        end try
        try
            return my findByIdentifier(candidate, wanted)
        end try
    end repeat
    error "Could not find native UI element: " & wanted
end findByIdentifier

on findByText(owner, wanted)
    tell application "System Events"
        set directChildren to UI elements of owner
    end tell
    repeat with child in directChildren
        set candidate to contents of child
        try
            if name of candidate contains wanted then return candidate
        end try
        try
            if value of candidate contains wanted then return candidate
        end try
        try
            return my findByText(candidate, wanted)
        end try
    end repeat
    error "Could not find rendered text: " & wanted
end findByText

on run argv
    set filePath to item 1 of argv
    set fileName to do shell script "basename " & quoted form of filePath

    tell application "System Events"
        set appProcess to missing value
        repeat 60 times
            try
                set appProcess to first process whose name begins with "MediaMatch"
                exit repeat
            on error
                delay 0.5
            end try
        end repeat
        if appProcess is missing value then
            set processNames to name of every process whose background only is false
            error "MediaMatch GUI process did not register. Visible processes: " & (processNames as text)
        end if
        set frontmost of appProcess to true
        repeat 60 times
            if (count of windows of appProcess) > 0 then exit repeat
            delay 0.5
        end repeat
        if (count of windows of appProcess) is 0 then
            error "MediaMatch process registered but never exposed a native AX window."
        end if
        set appWindow to window 1 of appProcess
    end tell

    set homeItem to my findByIdentifier(appWindow, "HomeNavigationItem")
    tell application "System Events" to click homeItem

    set loadButton to my findByIdentifier(appWindow, "LoadFilesButton")
    tell application "System Events" to click loadButton

    delay 1
    tell application "System Events"
        set pickerWindow to window 1 of appProcess
    end tell

    tell application "System Events"
        keystroke "g" using {command down, shift down}
        delay 1
        keystroke filePath
        key code 36
        delay 2
    end tell

    tell application "System Events"
        try
            click button "Open" of pickerWindow
        on error
            click button "Choose" of pickerWindow
        end try
    end tell

    delay 2
    try
        my findByText(appWindow, fileName)
    on error
        error "Selected filename did not appear in the rendered original list."
    end try

    set previewButton to my findByIdentifier(appWindow, "PreviewButton")
    tell application "System Events" to click previewButton
    delay 2

    try
        my findByText(appWindow, "No match found from any provider")
    on error
        try
            my findByText(appWindow, "Preview failed:")
        on error
            error "Rendered preview result did not appear."
        end try
    end try

    return "macOS native picker-to-preview smoke passed for " & fileName
end run
