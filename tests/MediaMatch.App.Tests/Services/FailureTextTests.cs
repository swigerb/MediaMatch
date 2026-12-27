using System.Net;
using System.Net.Http;
using System.Xml.Linq;
using FluentAssertions;
using MediaMatch.App.Services;
using MediaMatch.Application.Detection;
using MediaMatch.Application.Services;
using MediaMatch.Core.Configuration;

namespace MediaMatch.App.Tests.Services;

public sealed class FailureTextTests
{
    [Fact]
    public void Describe_OutputRootIsAFile_NamesTheFolderAndSettingsWithoutCommandLineOptions()
    {
        var file = Path.GetTempFileName();
        try
        {
            var settings = new AppSettings();
            settings.OutputFolders.MoviesRoot = file;
            settings.OutputFolders.SeriesRoot = file;
            var plan = () => new ProductionWorkflowSettings(new MediaDetector())
                .Plan(settings, [Path.Combine(Path.GetTempPath(), "Movie.2020.mkv")], new());

            var failure = plan.Should().Throw<InvalidOperationException>()
                .WithMessage($"Output path is a file: {file}", "the command line keeps its own wording").Which;

            FailureText.Describe(failure, isTranslated: true).Should()
                .Contain(file).And.Contain("Choose a folder in Settings").And.NotContain("--");
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Describe_DifferentVolumes_OffersTheAppsOwnChoices() =>
        FailureText.Describe(
                new RenameTargetException(RenameTargetProblem.DifferentVolumes, "Use --output-root."),
                isTranslated: false)
            .Should().Contain("Choose an output folder in Settings").And.NotContain("--");

    [Theory]
    [InlineData("--hits must be at least 1.", false)]
    [InlineData("Use '--output' to choose a folder.", false)]
    [InlineData("The reviewed unit is no longer in the plan.", true)]
    public void Describe_CommandLineOrUntranslatedMessage_UsesTheAppsOwnText(string message, bool isTranslated) =>
        FailureText.Describe(new InvalidOperationException(message), isTranslated)
            .Should().Be("Something unexpected went wrong. The log has the details.");

    [Fact]
    public void Describe_EnglishDiagnostic_KeepsItsDetailInEnglish() =>
        FailureText.Describe(new InvalidOperationException("The reviewed unit is no longer in the plan."), false)
            .Should().Be("The reviewed unit is no longer in the plan.");

    [Fact]
    public void Describe_LocalizedException_KeepsItsMessage() =>
        FailureText.Describe(new IOException("Schon übersetzt.").Localized(), isTranslated: true)
            .Should().Be("Schon übersetzt.");

    public static TheoryData<Exception, string> KnownFailures => new()
    {
        { new HttpRequestException("x", null, HttpStatusCode.BadGateway), "(HTTP 502)" },
        { new HttpRequestException("x"), "could not be reached" },
        { new TimeoutException("x"), "could not be reached" },
        { new UnauthorizedAccessException("x"), "denied access" },
        { new FileNotFoundException("x"), "no longer exists" },
        { new IOException("x", unchecked((int)0x80070020)), "in use by another app" },
        { new IOException("x", unchecked((int)0x80070070)), "disk is full" }
    };

    [Theory]
    [MemberData(nameof(KnownFailures))]
    public void Describe_KnownFailure_ExplainsItInEveryLanguage(Exception failure, string expected)
    {
        FailureText.Describe(failure, isTranslated: false).Should().Contain(expected);
        FailureText.Describe(failure, isTranslated: true).Should().Contain(expected);
    }

    [Fact]
    public void ToggleSwitches_StateTextIsLocalizedInEveryLanguage()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var app = Path.Combine(FindRepositoryRoot(), "src", "MediaMatch.App");
        var toggles = Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(path => XDocument.Load(path).Descendants())
            .Where(element => element.Name.LocalName == "ToggleSwitch")
            .Select(element => (string)element.Attribute(x + "Uid")!)
            .ToArray();
        toggles.Should().NotBeEmpty();

        var states = new Dictionary<string, (string On, string Off)>
        {
            ["en-US"] = ("On", "Off"),
            ["de-DE"] = ("Ein", "Aus"),
            ["es-ES"] = ("Activado", "Desactivado"),
            ["fr-FR"] = ("Activé", "Désactivé"),
            ["ja-JP"] = ("オン", "オフ")
        };
        foreach (var (language, (on, off)) in states)
        {
            var strings = XDocument.Load(Path.Combine(app, "Strings", language, "Resources.resw"))
                .Root!.Elements("data")
                .ToDictionary(data => (string)data.Attribute("name")!, data => (string)data.Element("value")!);
            foreach (var toggle in toggles)
            {
                strings[toggle + ".OnContent"].Should().Be(on);
                strings[toggle + ".OffContent"].Should().Be(off);
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")) &&
               !File.Exists(Path.Combine(directory.FullName, "MediaMatch.sln")))
        {
            directory = directory.Parent;
        }
        return directory!.FullName;
    }
}
