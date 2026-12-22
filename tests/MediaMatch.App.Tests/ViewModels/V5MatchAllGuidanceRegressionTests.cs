using System.Xml.Linq;
using System.Runtime.InteropServices;
using FluentAssertions;
using MediaMatch.Application.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace MediaMatch.App.Tests.ViewModels;

public sealed class V5MatchAllGuidanceRegressionTests
{
    [Theory]
    [InlineData(1, "Choose Match to preview 1 file.")]
    [InlineData(2, "Choose Match to preview all 2 files.")]
    public async Task FreshExplicitSelection_ExplainsAndPreservesMatchAllScope(
        int fileCount,
        string expectedGuidance)
    {
        using var fixture = await Fixture.CreateAsync(fileCount);

        fixture.ViewModel.OriginalFiles.Should().OnlyContain(row => row.IsSelected);
        fixture.ViewModel.CanMatchFiles.Should().BeTrue();
        fixture.ViewModel.MatchCommand.CanExecute(null).Should().BeTrue();
        fixture.ViewModel.WorkflowStepTitle.Should().Be("Step 2 of 4: Match");
        fixture.ViewModel.WorkflowGuidance.Should().Be(expectedGuidance);

        await fixture.ViewModel.MatchCommand.ExecuteAsync(null);

        fixture.PreviewScopes.Should().ContainSingle()
            .Which.Should().Equal(fixture.SourcePaths);
    }

    [Fact]
    public async Task SourceSelectionTransitions_KeepMatchHelpAlignedWithPreviewScope()
    {
        using var fixture = await Fixture.CreateAsync(3, addFiles: false);
        var viewModel = fixture.ViewModel;
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        AssertMatchHelp(
            "Step 1 of 4: Add files",
            "Add files, then match, review, and apply.",
            canMatch: false,
            expectNotification: false);

        viewModel.AddFiles(fixture.SourcePaths);
        viewModel.OriginalFiles.Should().OnlyContain(row => row.IsSelected);
        AssertMatchHelp(
            "Step 2 of 4: Match",
            "Choose Match to preview all 3 files.",
            canMatch: true);

        viewModel.OriginalFiles[0].IsSelected = false;
        AssertMatchHelp(
            "Step 2 of 4: Match",
            "Choose Match to generate a rename preview.",
            canMatch: true);

        viewModel.SetOriginalFilesSelected(false);
        AssertMatchHelp(
            "Select source files",
            "Select at least one source file, then choose Match to generate a new preview.",
            canMatch: false);
        await viewModel.MatchCommand.ExecuteAsync(null);
        fixture.PreviewScopes.Should().BeEmpty();

        viewModel.OriginalFiles[0].IsSelected = true;
        viewModel.OriginalFiles[2].IsSelected = true;
        AssertMatchHelp(
            "Step 2 of 4: Match",
            "Choose Match to generate a rename preview.",
            canMatch: true);

        await viewModel.MatchCommand.ExecuteAsync(null);
        fixture.PreviewScopes.Should().ContainSingle()
            .Which.Should().Equal(fixture.SourcePaths[0], fixture.SourcePaths[2]);
        AssertMatchHelp(
            "Step 4 of 4: Apply",
            "2 reviewed rows selected. Apply will use the exact reviewed plan.",
            canMatch: true);

        viewModel.SetReviewedFilesSelected(false);
        AssertMatchHelp(
            "Step 3 of 4: Review",
            "Tick at least one reviewed row to enable Apply.",
            canMatch: true);

        // The Match button's tooltip and HelpText are one-way x:Bind targets of WorkflowGuidance.
        void AssertMatchHelp(
            string title,
            string guidance,
            bool canMatch,
            bool expectNotification = true)
        {
            viewModel.WorkflowStepTitle.Should().Be(title);
            viewModel.WorkflowGuidance.Should().Be(guidance);
            viewModel.CanMatchFiles.Should().Be(canMatch);
            viewModel.MatchCommand.CanExecute(null).Should().Be(canMatch);
            if (expectNotification)
                changes.Should().Contain(nameof(HomeViewModel.WorkflowGuidance));
            changes.Clear();
        }
    }

    [Fact]
    public void MatchAllText_IsLocalizedAndBoundToGuidanceHelpAndTooltip()
    {
        var resources = XDocument.Parse(Read(
            "src/MediaMatch.App/Strings/en-US/Resources.resw"));
        var values = resources.Descendants("data")
            .ToDictionary(
                element => (string)element.Attribute("name")!,
                element => (string?)element.Element("value"));
        var source = Read("src/MediaMatch.App/ViewModels/HomeViewModel.cs");
        var home = XDocument.Parse(Read(
            "src/MediaMatch.App/Pages/HomePage.xaml"));
        var matchButton = home.Descendants()
            .Single(element =>
                (string?)element.Attribute("AutomationProperties.AutomationId") ==
                "MatchPreviewButton");

        values["HomeMatchAllSingle"].Should()
            .Be("Choose Match to preview 1 file.");
        values["HomeMatchAllPlural"].Should()
            .Be("Choose Match to preview all {0} files.");
        source.Should()
            .Contain("Microsoft.Windows.ApplicationModel.Resources.ResourceManager")
            .And.Contain("#if MEDIAMATCH_STORE")
            .And.Contain("const string resourceFileName = \"resources.pri\";")
            .And.Contain("const string resourceFileName = \"MediaMatch.App.pri\";")
            .And.Contain("Path.Combine(AppContext.BaseDirectory, resourceFileName)")
            .And.Contain("File.Exists(resourceFilePath)")
            .And.Contain(".GetSubtree(\"Resources\")")
            .And.Contain("HomeMatchAllSingle")
            .And.Contain("HomeMatchAllPlural")
            .And.NotContain("GetForViewIndependentUse");
        var storeBranch = source.IndexOf("#if MEDIAMATCH_STORE", StringComparison.Ordinal);
        var directBranch = source.IndexOf("#else", storeBranch, StringComparison.Ordinal);
        var branchEnd = source.IndexOf("#endif", directBranch, StringComparison.Ordinal);
        source[storeBranch..directBranch].Should().Contain("\"resources.pri\"")
            .And.NotContain("\"MediaMatch.App.pri\"");
        source[directBranch..branchEnd].Should().Contain("\"MediaMatch.App.pri\"")
            .And.NotContain("\"resources.pri\"");
        ((string?)matchButton.Attribute("ToolTipService.ToolTip")).Should()
            .Be("{x:Bind ViewModel.WorkflowGuidance, Mode=OneWay}");
        ((string?)matchButton.Attribute("AutomationProperties.HelpText")).Should()
            .Be("{x:Bind ViewModel.WorkflowGuidance, Mode=OneWay}");
    }

    [Theory]
    [InlineData(1, "Choose Match to preview 1 file.")]
    [InlineData(2, "Choose Match to preview all 2 files.")]
    public void MatchAllText_UnavailableOrEmptyResources_FallBackToEnglish(
        int fileCount,
        string expected)
    {
        HomeWorkflowState.FormatMatchAllGuidance(
                fileCount,
                _ => throw new InvalidOperationException("resources.pri unavailable"))
            .Should().Be(expected);
        HomeWorkflowState.FormatMatchAllGuidance(
                fileCount,
                _ => throw new COMException(
                    "MRT resource unavailable.",
                    unchecked((int)0x80073B1F)))
            .Should().Be(expected);
        HomeWorkflowState.FormatMatchAllGuidance(
                fileCount,
                _ => string.Empty)
            .Should().Be(expected);
    }

    private static string Read(string relativePath) =>
        File.ReadAllText(Path.Combine(FindRepositoryRoot(), relativePath));

    private static string FindRepositoryRoot()
    {
        foreach (var start in new[]
                 {
                     Directory.GetCurrentDirectory(),
                     AppContext.BaseDirectory
                 })
        {
            for (var directory = new DirectoryInfo(start);
                 directory is not null;
                 directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
                    return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate the MediaMatch repository root.");
    }

    private sealed class Fixture : IDisposable
    {
        private Fixture(
            string root,
            HomeViewModel viewModel,
            List<string[]> previewScopes,
            string[] sourcePaths)
        {
            Root = root;
            ViewModel = viewModel;
            PreviewScopes = previewScopes;
            SourcePaths = sourcePaths;
        }

        public string Root { get; }
        public HomeViewModel ViewModel { get; }
        public List<string[]> PreviewScopes { get; }
        public string[] SourcePaths { get; }

        public static async Task<Fixture> CreateAsync(int fileCount, bool addFiles = true)
        {
            var root = Directory.CreateTempSubdirectory(
                "MediaMatch_v5_match_all_").FullName;
            try
            {
                var sourcePaths = Enumerable.Range(0, fileCount)
                    .Select(index => Path.Combine(root, $"source-{index}.mkv"))
                    .ToArray();
                foreach (var path in sourcePaths)
                    await File.WriteAllTextAsync(path, "source");
                var previewScopes = new List<string[]>();
                var preview = new Mock<IRenamePreviewService>();
                preview.Setup(service => service.PreviewPlanAsync(
                        It.IsAny<IReadOnlyList<string>>(),
                        It.IsAny<string>(),
                        root,
                        RenameAction.Move,
                        It.IsAny<CancellationToken>()))
                    .ReturnsAsync((
                        IReadOnlyList<string> paths,
                        string _,
                        string outputRoot,
                        RenameAction action,
                        CancellationToken _) =>
                    {
                        previewScopes.Add(paths.ToArray());
                        return CreatePlan(paths, outputRoot, action);
                    });
                var settings = new Mock<ISettingsRepository>();
                settings.Setup(repository => repository.LoadAsync())
                    .ReturnsAsync(new AppSettings
                    {
                        OutputFolders = new OutputFolderSettings
                        {
                            MoviesRoot = root,
                            SeriesRoot = root
                        }
                    });
                var viewModel = new HomeViewModel(
                    null,
                    null,
                    null,
                    NullLogger<HomeViewModel>.Instance,
                    settings.Object,
                    preview.Object);
                if (addFiles)
                    viewModel.AddFiles(sourcePaths);
                return new Fixture(root, viewModel, previewScopes, sourcePaths);
            }
            catch
            {
                Directory.Delete(root, recursive: true);
                throw;
            }
        }

        private static FileOrganizationPlan CreatePlan(
            IReadOnlyList<string> paths,
            string outputRoot,
            RenameAction action) =>
            new(
                Guid.NewGuid(),
                outputRoot,
                action,
                paths.Select((path, index) => new FileOrganizationResult(
                    path,
                    Path.Combine(outputRoot, $"renamed-{index}.mkv"),
                    0.99f,
                    MediaType.Movie,
                    [],
                    true,
                    new MatchIdentity(
                        MediaType.Movie,
                        Path.GetFileNameWithoutExtension(path),
                        2026,
                        null,
                        null,
                        null,
                        "TMDB",
                        (index + 1).ToString(
                            System.Globalization.CultureInfo.InvariantCulture),
                        Confidence: 0.99f))).ToList());

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
