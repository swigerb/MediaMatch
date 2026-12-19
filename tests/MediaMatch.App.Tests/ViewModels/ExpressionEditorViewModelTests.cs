using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Expressions;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Persistence;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

/// <summary>
/// Tests for <see cref="ExpressionEditorViewModel"/>. The production ViewModel is linked
/// into this project (see csproj) so we exercise the real class — no inline replica.
/// </summary>
public sealed class ExpressionEditorViewModelTests
{
    private readonly Mock<IExpressionEngine> _engine = new();

    public ExpressionEditorViewModelTests()
    {
        // Default behavior: validate succeeds, evaluate echoes the expression.
        // Tests can override per-call.
        string? defaultError = null;
        _engine.Setup(e => e.Validate(
                It.IsAny<string>(),
                It.IsAny<IMediaBindings>(),
                out defaultError))
            .Returns(true);
        _engine.Setup(e => e.Validate(
                It.IsAny<string>(),
                out defaultError))
            .Returns(true);
        _engine.Setup(e => e.Evaluate(It.IsAny<string>(), It.IsAny<IMediaBindings>()))
               .Returns<string, IMediaBindings>((expr, _) => expr);
    }

    private ExpressionEditorViewModel CreateViewModel() => new(_engine.Object);

    private ExpressionEditorViewModel CreateViewModel(
        IRenamePreviewService previewService,
        string filePath) =>
        new(_engine.Object, renamePreviewService: previewService, invokingFilePath: filePath);

    [Fact]
    public void Expression_WhenValid_SetsIsValidTrue()
    {
        var vm = CreateViewModel();
        vm.Expression = "{n} ({y})";

        vm.IsValid.Should().BeTrue();
        vm.ValidationMessage.Should().Be("Valid expression");
    }

    [Fact]
    public void Expression_WhenInvalid_SetsValidationMessage()
    {
        string? outError = "Unexpected token '}'";
        _engine.Setup(e => e.Validate(
                It.IsAny<string>(),
                It.IsAny<IMediaBindings>(),
                out outError))
            .Returns(false);

        var vm = CreateViewModel();
        vm.Expression = "{n (invalid}}}";

        vm.IsValid.Should().BeFalse();
        vm.ValidationMessage.Should().Be("Unexpected token '}'");
    }

    [Fact]
    public void Expression_WhenValid_UpdatesPreview()
    {
        _engine.Setup(e => e.Evaluate("{n} ({y})", It.IsAny<IMediaBindings>()))
               .Returns("Firefly (2002)");

        var vm = CreateViewModel();
        vm.Expression = "{n} ({y})";

        vm.Preview.Should().Be("Firefly (2002)");
    }

    [Fact]
    public void Expression_WhenEmpty_SetsIsValidFalse()
    {
        var vm = CreateViewModel();
        vm.Expression = "";

        vm.IsValid.Should().BeFalse();
        vm.Preview.Should().BeEmpty();
    }

    [Fact]
    public void SelectedExample_LoadsExpression()
    {
        var vm = CreateViewModel();
        var example = vm.ExampleExpressions.First();

        vm.SelectedExample = example;

        vm.Expression.Should().Be(example.Expression);
    }

    [Fact]
    public void InsertToken_AppendsToExpression()
    {
        var vm = CreateViewModel();
        vm.Expression = "{n} ";
        vm.CursorPosition = 4;

        vm.InsertTokenCommand.Execute("{y}");

        vm.Expression.Should().Be("{n} {y}");
    }

    [Fact]
    public void InsertToken_InsertsAtCursorPosition()
    {
        var vm = CreateViewModel();
        vm.Expression = "{n}{ext}";
        vm.CursorPosition = 3;

        vm.InsertTokenCommand.Execute(" ({y}) ");

        vm.Expression.Should().Be("{n} ({y}) {ext}");
    }

    [Fact]
    public void InsertToken_ReplacesSelectionAndAdvancesCursor()
    {
        var vm = CreateViewModel();
        vm.Expression = "{n} old {t}";
        vm.CursorPosition = 4;
        vm.SelectionLength = 3;

        vm.InsertTokenCommand.Execute("({y})");

        vm.Expression.Should().Be("{n} ({y}) {t}");
        vm.CursorPosition.Should().Be(9);
        vm.SelectionLength.Should().Be(0);
    }

    [Fact]
    public void InsertToken_ExtensionToken_RemovesEarlierAliasAndKeepsOneExtension()
    {
        var vm = CreateViewModel();
        vm.Expression = "{n}{ext} suffix";
        vm.CursorPosition = vm.Expression.Length;

        vm.InsertTokenCommand.Execute("{extension}");

        vm.Expression.Should().Be("{n} suffix{extension}");
        vm.Expression.Split("{extension}").Length.Should().Be(2);
        vm.Expression.Should().NotContain("{ext}");
        vm.CursorPosition.Should().Be(vm.Expression.Length);
    }

    [Fact]
    public void AvailableTokens_ContainsExpectedCategories()
    {
        var vm = CreateViewModel();
        var categories = vm.AvailableTokens.Select(t => t.Category).Distinct().ToList();

        categories.Should().Contain("Common");
        categories.Should().Contain("Series");
        categories.Should().Contain("Movie");
        categories.Should().Contain("Technical");
        categories.Should().NotContain("Music");
    }

    [Fact]
    public void Categories_ContainsOnlySupportedVideoCategories()
    {
        var vm = CreateViewModel();
        vm.Categories.Should().BeEquivalentTo(["TV Episodes", "Movies", "Anime"]);
    }

    [Fact]
    public void DefaultCategory_IsTvEpisodes()
    {
        var vm = CreateViewModel();
        vm.SelectedCategory.Should().Be(ExpressionEditorViewModel.CategoryTv);
    }

    [Fact]
    public void ExampleExpressions_AreCategorySpecific()
    {
        var vm = CreateViewModel();
        var tvExamples = vm.ExampleExpressions.Select(e => e.Expression).ToList();
        tvExamples.Should().Contain(e => e.Contains("{s00e00}"));

        vm.SelectedCategory = ExpressionEditorViewModel.CategoryMovies;
        var movieExamples = vm.ExampleExpressions.Select(e => e.Expression).ToList();
        movieExamples.Should().NotEqual(tvExamples);
        movieExamples.Should().Contain(e => e.Contains("{y}"));
        movieExamples.Should().NotContain(e => e.Contains("{s00e00}"));

        vm.SelectedCategory = ExpressionEditorViewModel.CategoryAnime;
        var animeExamples = vm.ExampleExpressions.Select(e => e.Expression).ToList();
        animeExamples.Should().Contain(e => e.Contains("{absolute}"));
    }

    [Fact]
    public void ExampleExpressions_HavePrecomputedPreviews()
    {
        var vm = CreateViewModel();
        // Default mock returns the expression as the preview.
        vm.ExampleExpressions.Should().NotBeEmpty();
        vm.ExampleExpressions.Should().OnlyContain(e => !string.IsNullOrEmpty(e.Preview));
        foreach (var example in vm.ExampleExpressions)
            example.ToString().Should().Be($"{example.Expression} → {example.Preview}");
    }

    [Fact]
    public void ExampleExpressions_UseAtMostOneExtensionTokenAtTheEnd()
    {
        var vm = CreateViewModel();

        foreach (var category in vm.Categories)
        {
            vm.SelectedCategory = category;
            foreach (var expression in vm.ExampleExpressions.Select(
                         example => example.Expression))
            {
                var extensionTokens = CountOccurrences(expression, "{ext}") +
                    CountOccurrences(expression, "{extension}");
                extensionTokens.Should().BeLessThanOrEqualTo(1);
                if (extensionTokens == 1)
                {
                    expression.Should().MatchRegex(
                        @"\{(?:ext|extension)\}$");
                }
            }
        }
    }

    [Fact]
    public void ChangingCategory_UsesCategorySpecificBindings()
    {
        IMediaBindings? capturedBindings = null;
        _engine.Setup(e => e.Evaluate("expr", It.IsAny<IMediaBindings>()))
               .Returns<string, IMediaBindings>((_, b) =>
               {
                   capturedBindings = b;
                   return "ok";
               });

        var vm = CreateViewModel();
        vm.Expression = "expr";

        vm.SelectedCategory = ExpressionEditorViewModel.CategoryMovies;
        capturedBindings.Should().NotBeNull();
        capturedBindings!.GetValue("n").Should().Be("Inception");

        vm.SelectedCategory = ExpressionEditorViewModel.CategoryAnime;
        capturedBindings!.GetValue("n").Should().Be("Cowboy Bebop");
        capturedBindings!.HasBinding("group").Should().BeFalse();
        capturedBindings.GetValue("airdate").Should().NotBeNull();

        vm.SelectedCategory = ExpressionEditorViewModel.CategoryTv;
        capturedBindings!.GetValue("n").Should().Be("Breaking Bad");
        capturedBindings!.GetValue("t").Should().Be("Pilot");
    }

    [Fact]
    public void TokenFilter_All_ShowsCategoryRelevantPlusCommonAndTechnical()
    {
        var vm = CreateViewModel();
        // TV → Series group
        vm.FilteredTokens.Select(t => t.Category).Distinct()
            .Should().BeEquivalentTo(["Common", "Series", "Technical"]);

        vm.SelectedCategory = ExpressionEditorViewModel.CategoryMovies;
        vm.FilteredTokens.Select(t => t.Category).Distinct()
            .Should().BeEquivalentTo(["Common", "Movie", "Technical"]);

        vm.SelectedCategory = ExpressionEditorViewModel.CategoryAnime;
        vm.FilteredTokens.Select(t => t.Category).Distinct()
            .Should().BeEquivalentTo(["Common", "Series", "Technical"]);
    }

    [Fact]
    public void TokenFilter_Specific_OnlyShowsThatCategory()
    {
        var vm = CreateViewModel();
        vm.SelectedTokenFilter = "Movie";
        vm.FilteredTokens.Should().OnlyContain(t => t.Category == "Movie");

        vm.SelectedTokenFilter = "Technical";
        vm.FilteredTokens.Should().OnlyContain(t => t.Category == "Technical");
    }

    [Fact]
    public void TokenSearch_CombinesWithCategoryFilterAndCanBeCleared()
    {
        var vm = CreateViewModel();
        vm.SelectedTokenFilter = ExpressionEditorViewModel.TokenFilterAll;

        vm.TokenSearchText = "zero-padded";

        vm.FilteredTokens.Select(token => token.Name)
            .Should().BeEquivalentTo(["{s00}", "{e00}"]);

        vm.SelectedTokenFilter = "Technical";
        vm.FilteredTokens.Should().BeEmpty();
        vm.HasNoFilteredTokens.Should().BeTrue();

        vm.TokenSearchText = string.Empty;
        vm.FilteredTokens.Should().OnlyContain(token => token.Category == "Technical");
        vm.HasNoFilteredTokens.Should().BeFalse();
    }

    [Fact]
    public void ExamplesAndTokens_IncludePlexParityBinding()
    {
        var vm = CreateViewModel();

        vm.ExampleExpressions.Should().Contain(example =>
            example.Expression.Contains("{plex}", StringComparison.Ordinal));
        vm.AvailableTokens.Should().Contain(token =>
            token.Name == "{plex}" &&
            token.Description == "Plex-compatible name");
    }

    [Fact]
    public async Task LoadedFileTarget_UsesProductionRelativePreview()
    {
        var preview = new Mock<IRenamePreviewService>();
        using var input = new TemporaryFile();
        var filePath = input.Path;
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                "{n} {resolution}",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FileOrganizationResult(
                    filePath,
                    Path.Combine(Path.GetDirectoryName(filePath)!, "Movie 720p.mkv"),
                    0.95f,
                    MediaType.Movie,
                    [],
                    true)
            ]);
        var vm = CreateViewModel(preview.Object, filePath);

        vm.SelectedPreviewTarget.Should().Be(
            ExpressionEditorViewModel.PreviewTargetLoadedFile);
        vm.HasInvokingFile.Should().BeTrue();
        vm.InvokingFileDisplayName.Should().Be("Source.mkv");

        vm.Expression = "{n} {resolution}";
        await vm.RefreshPreviewAsync();

        vm.Preview.Should().Be("Movie 720p.mkv");
        vm.PreviewTargetStatus.Should().Contain("production preview");
        vm.IsPreviewLoading.Should().BeFalse();
        preview.Verify(service => service.PreviewAsync(
            It.Is<IReadOnlyList<string>>(paths =>
                paths.SequenceEqual(new[] { filePath })),
            "{n} {resolution}",
            It.IsAny<CancellationToken>()));
    }

    [Fact]
    public async Task LoadedFileTarget_SerialTypingAndClose_NeverFaultsAnInFlightRefresh()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var vm = CreateViewModel(preview.Object, input.Path);
        var tasks = new List<Task>();
        for (var i = 0; i < 2500; i++)
        {
            vm.Expression = $"edit {i}";
            tasks.Add(vm.RefreshPreviewAsync());
        }
        vm.CancelPendingPreview();
        await Task.WhenAll(tasks);
        vm.IsPreviewLoading.Should().BeFalse();
        vm.TryValidateForCommit().Should().BeFalse();
    }

    [Fact]
    public async Task LoadedFileTarget_ProviderTimeout_DoesNotStayOnPreviewing()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(p => p.PreviewAsync(It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("timeout"));
        var vm = new ExpressionEditorViewModel(
            _engine.Object,
            isEmbedded: true,
            renamePreviewService: preview.Object,
            invokingFilePath: input.Path);
        vm.Expression = "{n}";
        await vm.RefreshPreviewAsync();
        vm.IsPreviewLoading.Should().BeFalse();
        vm.IsValid.Should().BeFalse();
        vm.TryValidateForCommit().Should().BeFalse();
        vm.TryGetAppliedExpression(true, out var applied).Should().BeFalse();
        applied.Should().BeEmpty();
        Action save = () => vm.SaveToSettings(new RenameSettings());
        save.Should().Throw<InvalidOperationException>();
        vm.PreviewTargetStatus.Should()
            .Be("Loaded-file preview timed out. Check the file and try again.");
        vm.ValidationMessage.Should().NotStartWith("Previewing ");
    }

    [Fact]
    public async Task LoadedFileTarget_Typing_DebouncesAndOnlyProbesLatestExpression()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var vm = CreateViewModel(preview.Object, input.Path);

        vm.Expression = "first";
        vm.Expression = "latest";
        await vm.RefreshPreviewAsync();

        preview.Verify(service => service.PreviewAsync(
            It.IsAny<IReadOnlyList<string>>(),
            "first",
            It.IsAny<CancellationToken>()), Times.Never);
        preview.Verify(service => service.PreviewAsync(
            It.IsAny<IReadOnlyList<string>>(),
            "latest",
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task LoadedFileTarget_UnexpectedException_ShowsActionableMessage()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("private provider detail"));
        var vm = CreateViewModel(preview.Object, input.Path);

        vm.Expression = "{n}";
        await vm.RefreshPreviewAsync();

        vm.Preview.Should().BeEmpty();
        vm.PreviewTargetStatus.Should()
            .Be("Loaded-file preview failed. Check the file and try again.");
        vm.PreviewTargetStatus.Should().NotContain("private provider detail");
        vm.IsPreviewLoading.Should().BeFalse();
    }

    [Fact]
    public async Task LoadedFileTarget_MissingPreview_ShowsFailureWithoutFakeName()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                FileOrganizationResult.Failed(
                    input.Path,
                    "Could not read media information from this file.")
            ]);
        var vm = CreateViewModel(preview.Object, input.Path);

        vm.Expression = "{n}";
        await vm.RefreshPreviewAsync();

        vm.Preview.Should().BeEmpty();
        vm.PreviewTargetStatus.Should().Contain("Could not read");
        vm.IsValid.Should().BeFalse("the expression is invalid for the selected target");
    }

    [Fact]
    public async Task LoadedFileTarget_ChangingExpression_CancelsAndIgnoresStalePreview()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        var oldResult = new TaskCompletionSource<IReadOnlyList<FileOrganizationResult>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var oldStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken oldToken = default;
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                "old",
                It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<string> _, string _, CancellationToken token) =>
            {
                oldToken = token;
                oldStarted.TrySetResult();
                return oldResult.Task;
            });
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                "new",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FileOrganizationResult(
                    input.Path,
                    Path.Combine(input.DirectoryPath, "New preview.mkv"),
                    0.95f,
                    MediaType.Movie,
                    [],
                    true)
            ]);
        var vm = CreateViewModel(preview.Object, input.Path);

        vm.Expression = "old";
        await oldStarted.Task;
        vm.Expression = "new";
        vm.Preview.Should().BeEmpty();
        vm.IsValid.Should().BeFalse();
        Action save = () => vm.SaveToSettings(new RenameSettings());
        save.Should().Throw<InvalidOperationException>();
        await vm.RefreshPreviewAsync();
        oldResult.SetResult(
        [
            new FileOrganizationResult(
                input.Path,
                Path.Combine(input.DirectoryPath, "Old stale.mkv"),
                0.95f,
                MediaType.Movie,
                [],
                true)
        ]);

        oldToken.IsCancellationRequested.Should().BeTrue();
        vm.Preview.Should().Be("New preview.mkv");
        vm.IsPreviewLoading.Should().BeFalse();
    }

    [Fact]
    public async Task LoadedFileTarget_ChangingCategory_ClearsAndBlocksPreviousPreview()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                "{n}",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FileOrganizationResult(
                    input.Path,
                    Path.Combine(input.DirectoryPath, "Original preview.mkv"),
                    0.95f,
                    MediaType.Movie,
                    [],
                    true)
            ]);
        var vm = CreateViewModel(preview.Object, input.Path);
        vm.Expression = "{n}";
        await vm.RefreshPreviewAsync();
        vm.Preview.Should().Be("Original preview.mkv");

        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                "{n}",
                It.IsAny<CancellationToken>()))
            .Returns(async (
                IReadOnlyList<string> _,
                string _,
                CancellationToken token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return Array.Empty<FileOrganizationResult>();
            });
        vm.SelectedCategory = ExpressionEditorViewModel.CategoryMovies;

        vm.Preview.Should().BeEmpty();
        vm.IsValid.Should().BeFalse();
        vm.IsPreviewLoading.Should().BeTrue();
        vm.TryValidateForCommit().Should().BeFalse();
        vm.CancelPendingPreview();
        await vm.RefreshPreviewAsync();
    }

    [Fact]
    public async Task LoadedFileTarget_MissingFile_BlocksPreviewAndSaveWithoutCallingService()
    {
        using var input = new TemporaryFile();
        input.Delete();
        var preview = new Mock<IRenamePreviewService>(MockBehavior.Strict);
        var vm = CreateViewModel(preview.Object, input.Path);
        var settings = new RenameSettings();
        var original = settings.SeriesPattern;

        vm.Expression = "{n}";
        await vm.RefreshPreviewAsync();

        vm.Preview.Should().BeEmpty();
        vm.IsValid.Should().BeFalse();
        vm.PreviewTargetStatus.Should().Contain("unavailable");
        Action save = () => vm.SaveToSettings(settings);
        save.Should().Throw<InvalidOperationException>()
            .WithMessage("*selected preview target*");
        settings.SeriesPattern.Should().Be(original);
        preview.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task LoadedFileTarget_FileRemovedDuringPreview_DiscardsResult()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        var result = new TaskCompletionSource<IReadOnlyList<FileOrganizationResult>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<string> _, string _, CancellationToken _) =>
            {
                started.TrySetResult();
                return result.Task;
            });
        var vm = CreateViewModel(preview.Object, input.Path);
        vm.Expression = "{n}";
        await started.Task;

        input.Delete();
        result.SetResult(
        [
            new FileOrganizationResult(
                input.Path,
                Path.Combine(input.DirectoryPath, "Removed preview.mkv"),
                0.95f,
                MediaType.Movie,
                [],
                true)
        ]);
        await vm.RefreshPreviewAsync();

        vm.Preview.Should().BeEmpty();
        vm.IsValid.Should().BeFalse();
        vm.PreviewTargetStatus.Should().Contain("removed");
    }

    [Fact]
    public async Task LoadedFileTarget_RemovedAfterSuccess_BlocksApplyAndProductionSave()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new FileOrganizationResult(
                    input.Path,
                    Path.Combine(input.DirectoryPath, "Valid preview.mkv"),
                    0.95f,
                    MediaType.Movie,
                    [],
                    true)
            ]);
        var vm = new ExpressionEditorViewModel(
            _engine.Object,
            isEmbedded: true,
            renamePreviewService: preview.Object,
            invokingFilePath: input.Path);
        vm.Expression = "{n}";
        await vm.RefreshPreviewAsync();
        vm.IsValid.Should().BeTrue();
        input.Delete();

        vm.TryGetAppliedExpression(true, out var applied)
            .Should().BeFalse();
        applied.Should().BeEmpty();

        var settings = new RenameSettings();
        var original = settings.SeriesPattern;
        var directory = Directory.CreateTempSubdirectory("MediaMatch-expression-settings-");
        try
        {
            using var repository = new SettingsRepository(
                Mock.Of<ISettingsEncryption>(),
                directory.FullName,
                credentialStore: Mock.Of<ISecureCredentialStore>());
            var save = () => repository.UpdateAsync(
                appSettings => vm.SaveToSettings(appSettings.RenamePatterns));

            await save.Should().ThrowAsync<InvalidOperationException>();
            repository.SettingsFileExists().Should().BeFalse();
            settings.SeriesPattern.Should().Be(original);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task LoadedFileTarget_FailureCanRecoverExplicitlyWithSyntheticTarget()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                FileOrganizationResult.Failed(
                    input.Path,
                    "Required token is unavailable for this file.")
            ]);
        var vm = CreateViewModel(preview.Object, input.Path);
        vm.Expression = "{n} [{hdr}]";
        await vm.RefreshPreviewAsync();
        vm.IsValid.Should().BeFalse();

        vm.SelectedPreviewTarget =
            ExpressionEditorViewModel.PreviewTargetSynthetic;

        vm.Preview.Should().Be("{n} [{hdr}]");
        vm.PreviewTargetStatus.Should().Be("Showing synthetic sample data.");
        vm.IsValid.Should().BeTrue();
        vm.SaveToSettings(new RenameSettings());
    }

    [Fact]
    public async Task SwitchingToSynthetic_CancelsLoadedPreviewAndRestoresSample()
    {
        using var input = new TemporaryFile();
        var preview = new Mock<IRenamePreviewService>();
        var result = new TaskCompletionSource<IReadOnlyList<FileOrganizationResult>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken requestToken = default;
        preview.Setup(service => service.PreviewAsync(
                It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<string> _, string _, CancellationToken token) =>
            {
                requestToken = token;
                started.TrySetResult();
                return result.Task;
            });
        var vm = CreateViewModel(preview.Object, input.Path);
        vm.Expression = "{n}";
        await started.Task;

        vm.SelectedPreviewTarget = ExpressionEditorViewModel.PreviewTargetSynthetic;
        result.SetResult([]);

        requestToken.IsCancellationRequested.Should().BeTrue();
        vm.Preview.Should().Be("{n}");
        vm.PreviewTargetStatus.Should().Contain("synthetic");
        vm.IsPreviewLoading.Should().BeFalse();
    }

    [Fact]
    public void ValidationMessage_CompilerDiagnostic_UsesPlainLanguage()
    {
        string? outError =
            "<input>(1,9) : error : The variable or function `bogus_token` was not found";
        _engine.Setup(e => e.Validate(
                It.IsAny<string>(),
                It.IsAny<IMediaBindings>(),
                out outError))
            .Returns(false);

        var vm = CreateViewModel();
        vm.Expression = "{bogus_token}";

        vm.ValidationMessage.Should().Be(
            "Unknown token 'bogus_token'. Choose a token from the current category.");
        vm.ValidationMessage.Should().NotContain("<input>");
        vm.ValidationMessage.Should().NotContain(" : error : ");
    }

    [Fact]
    public void CopyExpression_RequiresValidExpression()
    {
        var vm = CreateViewModel();
        vm.Expression = "{n}";

        vm.TryGetCopyText(out var expression).Should().BeTrue();
        expression.Should().Be("{n}");

        string? error = "Invalid";
        _engine.Setup(e => e.Validate(
                It.IsAny<string>(),
                It.IsAny<IMediaBindings>(),
                out error))
            .Returns(false);
        vm.Expression = "{bad";

        vm.TryGetCopyText(out expression).Should().BeFalse();
        expression.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void AppliedExpression_RequiresEmbeddedValidApply(
        bool embedded,
        bool applyRequested,
        bool expected)
    {
        var vm = new ExpressionEditorViewModel(_engine.Object, embedded);
        vm.Expression = "{n}";

        vm.TryGetAppliedExpression(applyRequested, out var expression)
            .Should().Be(expected);
        if (expected)
            expression.Should().Be("{n}");
        else
            expression.Should().BeEmpty();
    }

    [Theory]
    [InlineData("TV Episodes", "Series pattern")]
    [InlineData("Movies", "Movie pattern")]
    [InlineData("Anime", "Anime pattern")]
    public void SaveToSettings_UsesExplicitCategoryDestination(
        string category,
        string destination)
    {
        var settings = new RenameSettings
        {
            MoviePattern = "movie-before",
            SeriesPattern = "series-before",
            AnimePattern = "anime-before",
        };
        var vm = CreateViewModel();
        vm.SelectedCategory = category;
        vm.Expression = "{n}{extension}";

        vm.SaveTarget.Should().Be(destination);
        vm.SaveDestinationHint.Should().Contain(destination);
        vm.SaveToSettings(settings);

        var patterns = new[]
        {
            settings.MoviePattern,
            settings.SeriesPattern,
            settings.AnimePattern
        };
        patterns.Should().ContainSingle(pattern => pattern == "{n}{extension}");
        patterns.Count(pattern => pattern == "{n}{extension}").Should().Be(1);
    }

    [Fact]
    public void SaveToSettings_InvalidExpression_Throws()
    {
        string? error = "Invalid";
        _engine.Setup(e => e.Validate(
                It.IsAny<string>(),
                It.IsAny<IMediaBindings>(),
                out error))
            .Returns(false);
        var vm = CreateViewModel();
        vm.Expression = "invalid";

        Action action = () => vm.SaveToSettings(new RenameSettings());

        action.Should().Throw<InvalidOperationException>()
            .WithMessage("*valid expression*");
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private sealed class TemporaryFile : IDisposable
    {
        private readonly DirectoryInfo _directory =
            Directory.CreateTempSubdirectory("MediaMatch-expression-");

        public TemporaryFile()
        {
            Path = System.IO.Path.Combine(_directory.FullName, "Source.mkv");
            File.WriteAllText(Path, "test");
        }

        public string Path { get; }

        public string DirectoryPath => _directory.FullName;

        public void Delete() => File.Delete(Path);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
