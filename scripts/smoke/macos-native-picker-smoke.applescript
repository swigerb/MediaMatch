on findByIdentifier(owner, wanted)
    tell application "System Events"
        repeat with candidate in UI elements of entire contents of owner
            try
                if identifier of candidate is wanted then return candidate
            end try
            try
                if description of candidate is wanted then return candidate
            end try
            try
                if title of candidate is wanted then return candidate
            end try
        end repeat
    end tell
    error "Could not find native UI element: " & wanted
end findByIdentifier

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
    tell application "System Events"
        set renderedNames to name of every UI element of entire contents of appWindow
    end tell
    if renderedNames as text does not contain fileName then
        error "Selected filename did not appear in the rendered original list."
    end if

    set previewButton to my findByIdentifier(appWindow, "PreviewButton")
    tell application "System Events" to click previewButton
    delay 2

    tell application "System Events"
        set renderedNames to name of every UI element of entire contents of appWindow
    end tell
    if renderedNames as text does not contain "No match found from any provider" and renderedNames as text does not contain "Preview failed:" then
        error "Rendered preview result did not appear."
    end if

    return "macOS native picker-to-preview smoke passed for " & fileName
end run
