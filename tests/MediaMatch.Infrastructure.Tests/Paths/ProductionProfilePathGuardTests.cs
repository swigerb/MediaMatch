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
                return source.Contains(
                        "SpecialFolder.LocalApplicationData",
                        StringComparison.Ordinal) ||
                    source.Contains(
                        "SpecialFolder.ApplicationData",
                        StringComparison.Ordinal) ||
                    source.Contains(
                        "GetEnvironmentVariable(\"LOCALAPPDATA\")",
                        StringComparison.Ordinal) ||
                    source.Contains(
                        "%LOCALAPPDATA%",
                        StringComparison.OrdinalIgnoreCase) ||
                    source.Contains(
                        "KnownFolder",
                        StringComparison.OrdinalIgnoreCase);
            })
            .Select(file => Path.GetRelativePath(repositoryRoot, file))
            .Order(StringComparer.Ordinal)
            .ToArray();

        matches.Should().Equal(ResolverSource);
    }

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
