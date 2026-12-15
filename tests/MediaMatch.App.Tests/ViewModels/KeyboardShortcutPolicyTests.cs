using System.Runtime.InteropServices;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class KeyboardShortcutPolicyTests
{
    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void CanUseHomeSurface_RequiresClearFocusAndModalState(
        bool hasTextEntryFocus,
        bool isConsoleOpen,
        bool hasOpenDialog,
        bool expected)
    {
        KeyboardShortcutPolicy.CanUseHomeSurface(
                hasTextEntryFocus,
                isConsoleOpen,
                hasOpenDialog)
            .Should().Be(expected);
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void CanRunRenameCommand_RequiresActiveRenameModeAndEnabledCommand(
        bool isRenameMode,
        bool commandEnabled,
        bool expected)
    {
        KeyboardShortcutPolicy.CanRunRenameCommand(
                isRenameMode,
                commandEnabled,
                hasTextEntryFocus: false,
                isConsoleOpen: false,
                hasOpenDialog: false)
            .Should().Be(expected);
    }

    [Fact]
    public void CanRunRenameCommand_BlocksTextConsoleAndDialogs()
    {
        KeyboardShortcutPolicy.CanRunRenameCommand(
                true, true, hasTextEntryFocus: true, isConsoleOpen: false, hasOpenDialog: false)
            .Should().BeFalse();
        KeyboardShortcutPolicy.CanRunRenameCommand(
                true, true, hasTextEntryFocus: false, isConsoleOpen: true, hasOpenDialog: false)
            .Should().BeFalse();
        KeyboardShortcutPolicy.CanRunRenameCommand(
                true, true, hasTextEntryFocus: false, isConsoleOpen: false, hasOpenDialog: true)
            .Should().BeFalse();
    }

    [Fact]
    public void CanToggleConsole_AllowsCloseFromConsoleButNotModalDialog()
    {
        KeyboardShortcutPolicy.CanToggleConsole(hasOpenDialog: false).Should().BeTrue();
        KeyboardShortcutPolicy.CanToggleConsole(hasOpenDialog: true).Should().BeFalse();
    }

    [Theory]
    [InlineData(true, true, true, false, true)]
    [InlineData(false, true, true, false, false)]
    [InlineData(true, false, true, false, false)]
    [InlineData(true, true, false, false, false)]
    [InlineData(true, true, true, true, false)]
    public void IsConsoleToggleChord_RequiresExactModifiers(
        bool isCKey,
        bool isControlPressed,
        bool isShiftPressed,
        bool isAltPressed,
        bool expected)
    {
        KeyboardShortcutPolicy.IsConsoleToggleChord(
                isCKey,
                isControlPressed,
                isShiftPressed,
                isAltPressed)
            .Should().Be(expected);
    }

    [Fact]
    public void EnvironmentReport_ContainsOnlySuppliedNonSensitiveFacts()
    {
        var report = AppEnvironmentReport.Format(
            "v1.2.3",
            "Windows 11",
            Architecture.X64,
            Architecture.X64,
            ".NET 11.0.1");

        report.Should().Be(
            "Media Match v1.2.3" + Environment.NewLine +
            "OS: Windows 11 (X64)" + Environment.NewLine +
            "Process: X64" + Environment.NewLine +
            ".NET: .NET 11.0.1");
        report.Should().NotContain("C:\\")
            .And.NotContain("User")
            .And.NotContain("Token")
            .And.NotContain("Secret");
    }
}
