using System.Text.RegularExpressions;
using FluentAssertions;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class WorkflowActionPinTests
{
    private static readonly string WorkflowsPath =
        Path.Combine(FindRepositoryRoot(), ".github", "workflows");

    [Fact]
    public void Workflows_UseOnlyLocalOrFullCommitActionReferences()
    {
        var references = Directory.EnumerateFiles(WorkflowsPath)
            .Where(path => Path.GetExtension(path) is ".yml" or ".yaml")
            .SelectMany(path => Regex
                .Matches(
                    File.ReadAllText(path),
                    @"(?m)^\s*(?:-\s+)?uses:\s*[""']?(?<ref>[^\s""'#]+)",
                    RegexOptions.CultureInvariant)
                .Select(match => $"{Path.GetFileName(path)}: {match.Groups["ref"].Value}"))
            .ToArray();

        references.Should().NotBeEmpty();
        references
            .Where(reference => !Regex.IsMatch(
                reference,
                @"^\S+: (?:\./\S+|[\w.-]+/[\w./-]+@[0-9a-f]{40})$",
                RegexOptions.CultureInvariant))
            .Should()
            .BeEmpty("a version tag can be moved to different code, a full commit can't");
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "MediaMatch.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Unable to find the MediaMatch repository root.");
    }
}
