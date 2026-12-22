namespace MediaMatch.App.Services;

public static class KeyboardShortcutPolicy
{
    public static bool CanUseHomeSurface(
        bool hasTextEntryFocus,
        bool isConsoleOpen,
        bool hasOpenDialog) =>
        !hasTextEntryFocus && !isConsoleOpen && !hasOpenDialog;

    public static bool CanRunRenameCommand(
        bool isRenameMode,
        bool commandEnabled,
        bool hasTextEntryFocus,
        bool isConsoleOpen,
        bool hasOpenDialog) =>
        isRenameMode &&
        commandEnabled &&
        CanUseHomeSurface(hasTextEntryFocus, isConsoleOpen, hasOpenDialog);

    public static bool CanRunShellCommand(
        bool hasTextEntryFocus,
        bool isConsoleOpen,
        bool hasOpenDialog) =>
        CanUseHomeSurface(hasTextEntryFocus, isConsoleOpen, hasOpenDialog);

    public static bool IsConsoleToggleChord(
        bool isCKey,
        bool isControlPressed,
        bool isShiftPressed,
        bool isAltPressed) =>
        isCKey && isControlPressed && isShiftPressed && !isAltPressed;

    public static bool CanToggleConsole(bool hasOpenDialog) => !hasOpenDialog;
}
