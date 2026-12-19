using FluentAssertions;
using MediaMatch.Core.Configuration;

namespace MediaMatch.Core.Tests.Configuration;

public sealed class PresetSettingsMigrationTests
{
    [Fact]
    public void ShortcutOptions_AreCollisionFreeWithNavigationChords()
    {
        PresetShortcutPolicy.GetOptions().Should().Equal(
            "None",
            "Ctrl+Shift+1",
            "Ctrl+Shift+2",
            "Ctrl+Shift+3",
            "Ctrl+Shift+4",
            "Ctrl+Shift+5",
            "Ctrl+Shift+6",
            "Ctrl+Shift+7",
            "Ctrl+Shift+8",
            "Ctrl+Shift+9");
        PresetShortcutPolicy.IsReserved("Ctrl+1").Should().BeTrue();
        PresetShortcutPolicy.IsReserved("Ctrl+Shift+1").Should().BeFalse();
    }

    [Fact]
    public void Migrate_LegacyAndDuplicateShortcuts_SafelyAssignsOnlyOneChord()
    {
        var presets = new List<PresetDefinitionSettings>
        {
            new() { Name = "First", KeyboardShortcut = "Ctrl+1" },
            new() { Name = "Duplicate", KeyboardShortcut = "Ctrl+NumPad1" },
            new() { Name = "Unsupported", KeyboardShortcut = "Alt+2" }
        };

        PresetShortcutPolicy.Migrate(presets).Should().BeTrue();

        presets.Select(preset => preset.KeyboardShortcut).Should().Equal(
            "Ctrl+Shift+1",
            string.Empty,
            string.Empty);
        PresetShortcutPolicy.Migrate(presets).Should().BeFalse();
    }

    [Fact]
    public void Migrate_CanonicalOwnerPrecedesLegacyAndOldDuplicatesAreDeterministic()
    {
        var presets = new List<PresetDefinitionSettings>
        {
            new() { Name = "Legacy", KeyboardShortcut = "Ctrl+1" },
            new() { Name = "Canonical", KeyboardShortcut = "Ctrl+Shift+1" },
            new() { Name = "Legacy duplicate", KeyboardShortcut = "Ctrl+NumPad1" },
            new() { Name = "Canonical duplicate", KeyboardShortcut = "Ctrl+Shift+1" },
            new() { Name = "Legacy 2 first", KeyboardShortcut = "Ctrl+2" },
            new() { Name = "Legacy 2 second", KeyboardShortcut = "Ctrl+NumPad2" }
        };

        PresetShortcutPolicy.Migrate(presets).Should().BeTrue();

        presets.Select(preset => preset.KeyboardShortcut).Should().Equal(
            string.Empty,
            "Ctrl+Shift+1",
            string.Empty,
            string.Empty,
            "Ctrl+Shift+2",
            string.Empty);
    }

    [Fact]
    public void Apply_SeedsFourSafeStartersOnce()
    {
        var settings = new AppSettings();

        PresetSettingsMigration.Apply(settings).Should().BeTrue();
        PresetSettingsMigration.Apply(settings).Should().BeFalse();

        settings.PresetStarterSeedVersion.Should()
            .Be(PresetStarterCatalog.CurrentSeedVersion);
        settings.Presets.Select(preset => preset.Name).Should().Equal(
            "Plex TV Shows",
            "Plex Movies",
            "Jellyfin TV Shows",
            "Simple In-Place");
        settings.Presets.Should().OnlyContain(preset =>
            string.IsNullOrEmpty(preset.InputFolder) &&
            string.IsNullOrEmpty(preset.OutputFolder) &&
            preset.PostActions.Count == 0);
        var simple = settings.Presets.Single(
            preset => preset.Name == "Simple In-Place");
        simple.RenamePattern.Should().BeEmpty(
            "the starter must use the safe type-appropriate default");
        simple.InPlace.Should().BeTrue();
    }

    [Fact]
    public void PresetSummaryFormatter_UsesFriendlyLabelsAndFullValues()
    {
        var summary = PresetSummaryFormatter.Format(
            @"C:\Media\Very Long Input",
            string.Empty,
            "tmdb_tv",
            "Ctrl+Shift+7",
            MediaMatch.Core.Enums.RenameAction.Symlink);

        summary.Should().Be(
            @"Input: C:\Media\Very Long Input · Datasource: TMDB - TV · Output: Default output folders · Action: Symbolic link · Shortcut: Ctrl+Shift+7");

        PresetSummaryFormatter.Format(
                @"C:\Media\Very Long Input",
                string.Empty,
                "tmdb_tv",
                "Ctrl+Shift+7",
                MediaMatch.Core.Enums.RenameAction.Symlink,
                inPlace: true)
            .Should().Contain("Output: in place");
    }

    [Fact]
    public void Apply_DoesNotOverwriteUserPresetOrDuplicateStarterName()
    {
        var userPreset = new PresetDefinitionSettings
        {
            Name = "Plex TV Shows",
            RenamePattern = "user-pattern",
            KeyboardShortcut = "Ctrl+Shift+2"
        };
        var settings = new AppSettings { Presets = [userPreset] };

        PresetSettingsMigration.Apply(settings);

        settings.Presets.Should().ContainSingle(
            preset => preset.Name == "Plex TV Shows");
        settings.Presets.Single(preset => preset.Name == "Plex TV Shows")
            .RenamePattern.Should().Be("user-pattern");
        settings.Presets.Single(preset => preset.Name == "Plex Movies")
            .KeyboardShortcut.Should().BeEmpty(
                "the user's migrated shortcut owns Ctrl+Shift+2");
    }

    [Fact]
    public void Apply_AfterUserDeletesStarters_DoesNotReseed()
    {
        var settings = new AppSettings
        {
            PresetStarterSeedVersion = PresetStarterCatalog.CurrentSeedVersion
        };

        PresetSettingsMigration.Apply(settings).Should().BeFalse();
        settings.Presets.Should().BeEmpty();
    }

    [Fact]
    public void Apply_UserPresetNamedSimpleInPlace_PreservesExplicitDestinationPolicy()
    {
        var settings = new AppSettings
        {
            PresetStarterSeedVersion = 1,
            Presets =
            [
                new PresetDefinitionSettings
                {
                    Name = "Simple In-Place",
                    RenamePattern = string.Empty,
                    OutputFolder = string.Empty
                }
            ]
        };

        PresetSettingsMigration.Apply(settings);

        settings.Presets.Single(preset => preset.Name == "Simple In-Place")
            .InPlace.Should().BeFalse();
    }

    [Fact]
    public void PresetSummary_ExplicitOutputOverridesStaleInPlaceFlag()
    {
        PresetSummaryFormatter.Format(
                "input",
                @"C:\library\movies",
                "auto",
                string.Empty,
                MediaMatch.Core.Enums.RenameAction.Move,
                inPlace: true)
            .Should().Contain(@"Output: C:\library\movies");
    }
}
