using FluentAssertions;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Expressions;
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
        _engine.Setup(e => e.Evaluate(It.IsAny<string>(), It.IsAny<IMediaBindings>()))
               .Returns<string, IMediaBindings>((expr, _) => expr);
    }

    private ExpressionEditorViewModel CreateViewModel() => new(_engine.Object);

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
}
