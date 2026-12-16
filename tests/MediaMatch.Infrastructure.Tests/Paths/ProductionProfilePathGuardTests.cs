using System.Text.RegularExpressions;
using FluentAssertions;

namespace MediaMatch.Infrastructure.Tests.Paths;

public sealed class ProductionProfilePathGuardTests
{
    private static readonly string ResolverSource = Path.Combine(
        "src",
        "MediaMatch.Core",
        "Paths",
        "MediaMatchPaths.cs");

    [Fact]
    public void ProductionSources_OnlyResolverReadsApplicationDataEnvironmentAndKnownFolders()
    {
        var repositoryRoot = FindRepositoryRoot();
        var matches = Directory
            .EnumerateFiles(Path.Combine(repositoryRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file =>
            {
                var source = File.ReadAllText(file);
                return ReadsApplicationDataPath(source);
            })
            .Select(file => Path.GetRelativePath(repositoryRoot, file))
            .Order(StringComparer.Ordinal)
            .ToArray();

        matches.Should().Equal(ResolverSource);
    }

    [Theory]
    [InlineData("""Environment.GetEnvironmentVariable("LOCALAPPDATA")""")]
    [InlineData("""Environment.GetEnvironmentVariable( "LOCALAPPDATA" )""")]
    [InlineData("""Environment.GetEnvironmentVariable("localappdata")""")]
    [InlineData("""Environment.GetEnvironmentVariables()["LOCALAPPDATA"]""")]
    [InlineData("""Environment.ExpandEnvironmentVariables("%localappdata%")""")]
    [InlineData("""Environment.SpecialFolder.LocalApplicationData""")]
    [InlineData("""GetFolderPath(LocalApplicationData)""")]
    [InlineData("""SHGetKnownFolderPath(FOLDERID_LocalAppData)""")]
    public void ReadsApplicationDataPath_ForbiddenReadVariant_ReturnsTrue(string source) =>
        ReadsApplicationDataPath(source).Should().BeTrue();

    [Fact]
    public void ReadsApplicationDataPath_UnrelatedApplicationDataText_ReturnsFalse() =>
        ReadsApplicationDataPath(
            """var category = "ApplicationDataProvider";""")
            .Should()
            .BeFalse();

    private static bool ReadsApplicationDataPath(string source) =>
        Regex.IsMatch(
            source,
            "\"\\s*LOCALAPPDATA\\s*\"",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
        Regex.IsMatch(
            source,
            @"\b(?:LocalApplicationData|ApplicationData)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
        source.Contains(
            "%LOCALAPPDATA%",
            StringComparison.OrdinalIgnoreCase) ||
        source.Contains(
            "KnownFolder",
            StringComparison.OrdinalIgnoreCase);

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
