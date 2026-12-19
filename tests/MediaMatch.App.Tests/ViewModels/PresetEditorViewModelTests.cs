using FluentAssertions;
using MediaMatch.Application.Expressions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class PresetEditorViewModelTests
{
    [Fact]
    public void DefaultValues_AreCorrect()
    {
        var vm = new PresetEditorViewModel();

        vm.Name.Should().BeEmpty();
        vm.InputFolder.Should().BeEmpty();
        vm.IncludeFilter.Should().BeEmpty();
        vm.ExcludeDirectories.Should().BeEmpty();
        vm.RenamePattern.Should().BeEmpty();
        vm.OutputFolder.Should().BeEmpty();
        vm.SelectedShortcutIndex.Should().Be(0); // "None"
        vm.SelectedDatasourceIndex.Should().Be(0);
        vm.SelectedLanguageIndex.Should().Be(0);
        vm.SelectedEpisodeOrderIndex.Should().Be(0);
        vm.SelectedMatchModeIndex.Should().Be(0);
        vm.SelectedRenameActionIndex.Should().Be(0);
        vm.CanSave.Should().BeFalse();
        vm.NameValidationMessage.Should().Be("Enter a preset name.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CanSave_BlankName_IsFalse(string name)
    {
        var vm = new PresetEditorViewModel { Name = name };

        vm.CanSave.Should().BeFalse();
        vm.HasNameValidationError.Should().BeTrue();
    }

    [Fact]
    public void CanSave_DuplicateName_IsFalseIgnoringCase()
    {
        var vm = new PresetEditorViewModel(["TV Shows"]) { Name = " tv shows " };

        vm.CanSave.Should().BeFalse();
        vm.NameValidationMessage.Should().Contain("already exists");
    }

    [Fact]
    public void CanSave_EditingOriginalName_IsTrue()
    {
        var vm = new PresetEditorViewModel(["TV Shows"], "TV Shows")
        {
            Name = "TV Shows"
        };

        vm.CanSave.Should().BeTrue();
    }

    [Theory]
    [InlineData("Movies", "Movies")]
    [InlineData("Movies", " movies ")]
    [InlineData(" movies ", "Movies")]
    [InlineData(" movies ", " movies ")]
    public void CanSave_OriginalNameWithWhitespace_IsAllowed(
        string existingName,
        string originalName)
    {
        var vm = new PresetEditorViewModel([existingName], originalName)
        {
            Name = originalName
        };

        vm.CanSave.Should().BeTrue();
    }

    [Fact]
    public void NameChanges_RaiseValidationPropertyNotifications()
    {
        var vm = new PresetEditorViewModel(["Movies"]);
        var changedProperties = new HashSet<string>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not null)
                changedProperties.Add(args.PropertyName);
        };

        vm.Name = " movies ";

        changedProperties.Should().Contain(nameof(PresetEditorViewModel.CanSave));
        changedProperties.Should().Contain(nameof(PresetEditorViewModel.HasNameValidationError));
        changedProperties.Should().Contain(nameof(PresetEditorViewModel.NameValidationMessage));
        vm.CanSave.Should().BeFalse();
        vm.NameValidationMessage.Should().Contain("already exists");
    }

    [Fact]
    public void DatasourceOptions_ContainOnlyAutomaticMatchingProviders()
    {
        var vm = new PresetEditorViewModel();

        vm.DatasourceOptions.Should().Equal(
            "Automatic (Smart)",
            "OMDb - TV (API Key)",
            "TheTVDB (PIN/Key)",
            "TMDB - TV (API Key)",
            "TVmaze (Free)",
            "Local IMDb Index (Offline)",
            "OMDb - Movies (API Key)",
            "TMDB - Movies (API Key)",
            "Wikidata (Free)",
            "AniList (Free)",
            "Jikan (Free)");
    }

    [Fact]
    public void LoadFromPreset_PopulatesAllProperties()
    {
        var preset = new PresetDefinitionSettings
        {
            Name = "TV Shows → Plex",
            InputFolder = @"C:\Downloads",
            IncludeFilter = "*.mkv",
            ExcludeDirectories = ["Samples", "Extras"],
            RenamePattern = "{SeriesName}/S{Season:D2}E{Episode:D2}",
            OutputFolder = @"D:\Media\TV",
            KeyboardShortcut = "Ctrl+1",
            Datasource = "tvdb",
            Language = "ja",
            EpisodeOrder = "absolute",
            MatchMode = "strict",
            RenameActionType = RenameAction.Symlink,
        };

        var vm = new PresetEditorViewModel();
        vm.LoadFromPreset(preset);

        vm.Name.Should().Be("TV Shows → Plex");
        vm.InputFolder.Should().Be(@"C:\Downloads");
        vm.IncludeFilter.Should().Be("*.mkv");
        vm.ExcludeDirectories.Should().Be("Samples, Extras");
        vm.RenamePattern.Should().Be("{SeriesName}/S{Season:D2}E{Episode:D2}");
        vm.OutputFolder.Should().Be(@"D:\Media\TV");
        vm.SelectedShortcutIndex.Should().Be(1); // "Ctrl+Shift+1"
        vm.ToPreset().KeyboardShortcut.Should().Be("Ctrl+Shift+1");
        vm.SelectedDatasourceIndex.Should().Be(2); // TVDb
        vm.SelectedLanguageIndex.Should().Be(8);   // Japanese
        vm.SelectedEpisodeOrderIndex.Should().Be(2); // Absolute
        vm.SelectedMatchModeIndex.Should().Be(1);    // Strict
        vm.SelectedRenameActionIndex.Should().Be(3); // Symlink
    }

    [Fact]
    public void ToPreset_ReturnsCorrectValues()
    {
        var vm = new PresetEditorViewModel
        {
            Name = "Anime",
            InputFolder = @"C:\Anime",
            IncludeFilter = "*.mp4",
            ExcludeDirectories = "Samples; Extras",
            RenamePattern = "{SeriesName} - {Episode}",
            OutputFolder = @"D:\Anime",
            SelectedShortcutIndex = 2, // Ctrl+Shift+2
            SelectedDatasourceIndex = 7,  // TMDB Movies
            SelectedLanguageIndex = 8,    // Japanese
            SelectedEpisodeOrderIndex = 2, // Absolute
            SelectedMatchModeIndex = 0,    // Opportunistic
            SelectedRenameActionIndex = 1, // Copy
        };

        var preset = vm.ToPreset();

        preset.Name.Should().Be("Anime");
        preset.InputFolder.Should().Be(@"C:\Anime");
        preset.IncludeFilter.Should().Be("*.mp4");
        preset.ExcludeDirectories.Should().Equal("Samples", "Extras");
        preset.RenamePattern.Should().Be("{SeriesName} - {Episode}");
        preset.OutputFolder.Should().Be(@"D:\Anime");
        preset.KeyboardShortcut.Should().Be("Ctrl+Shift+2");
        preset.Datasource.Should().Be("tmdb");
        preset.Language.Should().Be("ja");
        preset.EpisodeOrder.Should().Be("absolute");
        preset.MatchMode.Should().Be("opportunistic");
        preset.RenameActionType.Should().Be(RenameAction.Copy);
    }

    [Fact]
    public void ToPreset_PreservesExplicitInPlaceStarterUntilOutputIsChosen()
    {
        var vm = new PresetEditorViewModel();
        vm.LoadFromPreset(new PresetDefinitionSettings
        {
            Name = "Simple In-Place",
            InPlace = true
        });

        vm.ToPreset().InPlace.Should().BeTrue();

        vm.OutputFolder = @"D:\Library";
        vm.ToPreset().InPlace.Should().BeFalse();
    }

    [Fact]
    public void ToPreset_TrimsPresetName()
    {
        var vm = new PresetEditorViewModel { Name = "  TV Shows  " };

        vm.ToPreset().Name.Should().Be("TV Shows");
    }

    [Fact]
    public void RenamePattern_WithSupportedTokens_UsesRealEnginePreview()
    {
        var vm = new PresetEditorViewModel(new ScribanExpressionEngine())
        {
            Name = "TV",
            RenamePattern = "{n}/Season {s00}/{n} - {s00e00} - {t}{extension}"
        };

        vm.CanSave.Should().BeTrue();
        vm.IsRenamePatternValid.Should().BeTrue();
        vm.RenamePatternValidationMessage.Should().Be("Valid expression");
        vm.RenamePatternPreview.Should()
            .Be("Breaking Bad/Season 01/Breaking Bad - S01E01 - Pilot.mkv");
    }

    [Fact]
    public void RenamePattern_InvalidExpression_DisablesSave()
    {
        var vm = new PresetEditorViewModel(new ScribanExpressionEngine())
        {
            Name = "TV",
            RenamePattern = "{n}/{unknown}"
        };

        vm.IsRenamePatternValid.Should().BeFalse();
        vm.CanSave.Should().BeFalse();
        vm.RenamePatternValidationMessage.Should().NotBeEmpty();
        vm.RenamePatternPreview.Should().BeEmpty();
    }

    [Fact]
    public void RenamePattern_Empty_UsesDefaultWithoutBlockingSave()
    {
        var vm = new PresetEditorViewModel(new ScribanExpressionEngine())
        {
            Name = "TV"
        };

        vm.CanSave.Should().BeTrue();
        vm.RenamePatternValidationMessage.Should()
            .Be("The expression is optional for this preset.");
        vm.RenamePatternPreview.Should()
            .Be("The default rename pattern will be used.");
    }

    [Fact]
    public void LanguageOptions_UseFriendlyLocaleNamesAndCodes()
    {
        var vm = new PresetEditorViewModel();

        vm.LanguageOptions[0].Should().Be("English (en)");
        vm.LanguageOptions[5].Should().Be("Russian (ru)");
        vm.LanguageOptions.Should().OnlyContain(label =>
            label.Contains('(') && label.EndsWith(')'));
    }

    [Fact]
    public void SelectedDatasourceIndex_MapsToString()
    {
        var vm = new PresetEditorViewModel();

        for (var i = 0; i < vm.DatasourceOptions.Length; i++)
        {
            vm.SelectedDatasourceIndex = i;
            var preset = vm.ToPreset();
            preset.Datasource.Should().NotBeNullOrEmpty(
                $"index {i} ({vm.DatasourceOptions[i]}) should map to a datasource string");
        }
    }

    [Theory]
    [InlineData("tmdb", "tmdb")]
    [InlineData("themoviedb", "tmdb")]
    [InlineData("tmdb_tv", "tmdb_tv")]
    [InlineData("tvdb", "tvdb")]
    [InlineData("tvmaze", "tvmaze")]
    [InlineData("wikidata", "wikidata")]
    public void LoadFromPreset_LegacyDatasource_MapsToRegisteredProvider(
        string legacy,
        string expected)
    {
        var vm = new PresetEditorViewModel();

        vm.LoadFromPreset(new PresetDefinitionSettings
        {
            Name = "Legacy",
            Datasource = legacy
        });

        vm.HasDatasourceRecovery.Should().BeFalse();
        vm.ToPreset().Datasource.Should().Be(expected);
    }

    [Fact]
    public void LoadFromPreset_WithUnknownDatasource_DefaultsToAutoWithRecoveryWarning()
    {
        var preset = new PresetDefinitionSettings { Datasource = "unknown" };

        var vm = new PresetEditorViewModel();
        vm.LoadFromPreset(preset);

        vm.SelectedDatasourceIndex.Should().Be(0);
        vm.HasDatasourceRecovery.Should().BeTrue();
        vm.DatasourceRecoveryMessage.Should()
            .Contain("unknown")
            .And.Contain("no longer available")
            .And.Contain("Automatic");
        vm.ToPreset().Datasource.Should().Be("auto");
    }

    [Fact]
    public void RoundTrip_PreservesAllValues()
    {
        var original = new PresetDefinitionSettings
        {
            Name = "Movies",
            InputFolder = @"C:\Input",
            IncludeFilter = "*.mkv, *.avi",
            ExcludeDirectories = ["Samples", "Extras"],
            RenamePattern = "{Name} ({Year})",
            OutputFolder = @"D:\Output",
            KeyboardShortcut = "Ctrl+Shift+3",
            Datasource = "tmdb",
            Language = "de",
            EpisodeOrder = "dvd",
            MatchMode = "strict",
            RenameActionType = RenameAction.Hardlink,
        };

        var vm = new PresetEditorViewModel();
        vm.LoadFromPreset(original);
        var result = vm.ToPreset();

        result.Name.Should().Be(original.Name);
        result.InputFolder.Should().Be(original.InputFolder);
        result.IncludeFilter.Should().Be(original.IncludeFilter);
        result.ExcludeDirectories.Should().Equal(original.ExcludeDirectories);
        result.RenamePattern.Should().Be(original.RenamePattern);
        result.OutputFolder.Should().Be(original.OutputFolder);
        result.KeyboardShortcut.Should().Be(original.KeyboardShortcut);
        result.Datasource.Should().Be(original.Datasource);
        result.Language.Should().Be(original.Language);
        result.EpisodeOrder.Should().Be(original.EpisodeOrder);
        result.MatchMode.Should().Be(original.MatchMode);
        result.RenameActionType.Should().Be(original.RenameActionType);
    }

    [Fact]
    public void CanSave_DuplicateShortcut_IsFalseAndExplainsCollision()
    {
        var vm = new PresetEditorViewModel(
            existingPresetNames: ["Other"],
            originalName: null,
            expressionEngine: null,
            providerRegistry: null,
            existingPresetShortcuts: ["Ctrl+1"],
            originalShortcut: null)
        {
            Name = "New",
            SelectedShortcutIndex = 1
        };

        vm.HasKeyboardShortcutValidationError.Should().BeTrue();
        vm.KeyboardShortcutValidationMessage.Should()
            .Contain("Ctrl+Shift+1")
            .And.Contain("already assigned");
        vm.CanSave.Should().BeFalse();
    }

    [Fact]
    public void CanSave_EditingPreset_AllowsItsOwnShortcut()
    {
        var vm = new PresetEditorViewModel(
            existingPresetNames: ["Original"],
            originalName: "Original",
            expressionEngine: null,
            providerRegistry: null,
            existingPresetShortcuts: ["Ctrl+Shift+1"],
            originalShortcut: "Ctrl+Shift+1")
        {
            Name = "Original",
            SelectedShortcutIndex = 1
        };

        vm.HasKeyboardShortcutValidationError.Should().BeFalse();
        vm.CanSave.Should().BeTrue();
    }

    [Fact]
    public void CanSave_EditingLegacyDuplicateStillReportsOtherOwner()
    {
        var vm = new PresetEditorViewModel(
            existingPresetNames: ["Original", "Other"],
            originalName: "Original",
            expressionEngine: null,
            providerRegistry: null,
            existingPresetShortcuts: ["Ctrl+Shift+1", "Ctrl+Shift+1"],
            originalShortcut: "Ctrl+Shift+1")
        {
            Name = "Original",
            SelectedShortcutIndex = 1
        };

        vm.HasKeyboardShortcutValidationError.Should().BeTrue();
    }

    [Fact]
    public void StarterPresets_AllHaveValidRepresentativePreview()
    {
        foreach (var preset in PresetStarterCatalog.Create())
        {
            var vm = new PresetEditorViewModel(new ScribanExpressionEngine())
            {
                Name = preset.Name
            };
            vm.LoadFromPreset(preset);

            vm.IsRenamePatternValid.Should().BeTrue(preset.Name);
            vm.RenamePatternPreview.Should().NotBeNullOrWhiteSpace(preset.Name);
            vm.CanSave.Should().BeTrue(preset.Name);
        }
    }
}
