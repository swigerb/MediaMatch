using System.Text.RegularExpressions;
using FluentAssertions;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class StorePackageWorkflowTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private static readonly string WorkflowPath =
        Path.Combine(RepositoryRoot, ".github", "workflows", "store-package.yml");

    [Fact]
    public void Workflow_RunsOnlyManuallyOrForStorePullRequests()
    {
        var workflow = ReadWorkflow();
        var triggers = workflow[..workflow.IndexOf("\npermissions:", StringComparison.Ordinal)];

        Regex.Matches(triggers, @"(?m)^  (?<event>[a-z_]+):\s*$")
            .Select(match => match.Groups["event"].Value)
            .Should()
            .Equal("workflow_dispatch", "pull_request");
        triggers.Should().MatchRegex(@"(?m)^  pull_request:\s*\n    paths:\s*\n");
        workflow.Should().NotContain("pull_request_target");
        workflow.Should().NotContain("secrets.");
        GetJobBlock(workflow, "package").Should().Contain(
            "if: github.event_name == 'pull_request' || github.ref == 'refs/heads/master'");
    }

    [Fact]
    public void Workflow_KeepsWriteAccessToTheAttachJobAndPinsEveryAction()
    {
        var workflow = ReadWorkflow();

        workflow.Should().MatchRegex(@"(?m)^permissions:\s*\n  contents: read\s*$");
        Regex.Matches(workflow, @"(?m)^\s+contents: write\s*$").Count.Should().Be(1);
        GetJobBlock(workflow, "attach").Should().Contain("contents: write");
        GetJobBlock(workflow, "package").Should().NotContain("contents: write");

        var references = Regex.Matches(workflow, @"(?m)^\s+(?:- )?uses: (?<ref>\S+)")
            .Select(match => match.Groups["ref"].Value)
            .ToArray();
        references.Should().NotBeEmpty();
        references.Should().OnlyContain(reference =>
            Regex.IsMatch(reference, @"^[\w.-]+/[\w.-]+@[0-9a-f]{40}$"));
        workflow.Should().NotContain("gh release create");
        workflow.Should().NotContain("gh release edit");
        workflow.Should().NotContain("gh release delete");
    }

    [Fact]
    public void Workflow_PassesInputsAndIdentityThroughEnvironmentNeverRunText()
    {
        var workflow = ReadWorkflow();
        var runBlocks = Regex.Matches(
                workflow,
                @"(?ms)^        run: \|[ \t]*\n(?<run>.*?)(?=^ {0,9}\S|\z)",
                RegexOptions.CultureInvariant)
            .Select(match => match.Groups["run"].Value)
            .ToArray();

        runBlocks.Should().HaveCount(5, "the packaged Explorer smoke is a separate run step");
        runBlocks.Should().OnlyContain(block =>
            !block.Contains("${{", StringComparison.Ordinal));
        GetJobBlock(workflow, "attach").Should().Contain(
            "$env:RELEASE_TAG -cnotmatch '^v(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)$'");
    }

    [Fact]
    public void Workflow_BuildsTheUploadOnlyFromMasterWithTheReservedStoreIdentity()
    {
        var workflow = ReadWorkflow();

        workflow.Should().Contain("$reserved = $env:EVENT_NAME -eq 'workflow_dispatch'");
        workflow.Should().Contain("source_sha must exactly equal the dispatched master SHA.");
        workflow.Should().Contain(".\\scripts\\release\\pack-store-bundle.ps1 @arguments");
        workflow.Should().Contain("$arguments.LocalValidation = $true");
        foreach (var name in new[]
                 {
                     "MEDIAMATCH_STORE_PACKAGE_NAME",
                     "MEDIAMATCH_STORE_PUBLISHER",
                     "MEDIAMATCH_STORE_DISPLAY_NAME",
                     "MEDIAMATCH_STORE_PUBLISHER_DISPLAY_NAME",
                     "MEDIAMATCH_STORE_PACKAGE_FAMILY_NAME",
                     "MEDIAMATCH_STORE_ID"
                 })
        {
            Regex.Matches(workflow, $@"vars\.{name}\b").Count.Should().Be(
                2,
                "{0} is read once to validate it and once to build with it",
                name);
        }
        workflow.Should().Contain("Set these repository variables from Partner Center");
        workflow.Should().Contain("Test-StoreListingFolder.ps1 -Folder $listing");
    }

    private static string ReadWorkflow() =>
        File.ReadAllText(WorkflowPath).ReplaceLineEndings("\n");

    private static string GetJobBlock(string workflow, string jobName)
    {
        var jobs = workflow[workflow.IndexOf("\njobs:", StringComparison.Ordinal)..];
        var match = Regex.Match(
            jobs,
            $@"(?ms)^  {Regex.Escape(jobName)}:\s*\n(?<body>.*?)(?=^  [A-Za-z0-9_-]+:\s*$|\z)");
        match.Success.Should().BeTrue($"job '{jobName}' should exist");
        return match.Groups["body"].Value;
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
