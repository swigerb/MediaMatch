using System.Text.RegularExpressions;
using FluentAssertions;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class WindowsReleaseWorkflowTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private static readonly string WorkflowPath =
        Path.Combine(RepositoryRoot, ".github", "workflows", "release-windows.yml");
    private static readonly string Workflow = File.ReadAllText(WorkflowPath);

    [Fact]
    public void Workflow_IsManualOnlyAndCreatesDraftPrereleases()
    {
        var beforeJobs = Workflow[..Workflow.IndexOf("\njobs:", StringComparison.Ordinal)];

        Regex.IsMatch(beforeJobs, @"(?m)^  workflow_dispatch:\s*$").Should().BeTrue();
        Regex.IsMatch(
                beforeJobs,
                @"(?m)^  (push|pull_request|release|schedule|repository_dispatch):\s*$")
            .Should()
            .BeFalse();

        var releaseJob = GetJobBlock("release");
        releaseJob.Should().Contain("gh release create $tag");
        releaseJob.Should().Contain("--draft");
        releaseJob.Should().Contain("--prerelease");
        releaseJob.Should().NotContain("--draft=false");
        releaseJob.Should().NotContain("--draft false");
        releaseJob.Should().NotContain("gh release edit");
    }

    [Fact]
    public void Workflow_RestrictsWritePermissionAndForbiddenDistributionSteps()
    {
        Regex.Matches(
                Workflow,
                @"(?m)^      contents: write\s*$",
                RegexOptions.CultureInvariant)
            .Count
            .Should()
            .Be(1);

        var releaseJob = GetJobBlock("release");
        releaseJob.Should().Contain("contents: write");
        GetJobBlock("build").Should().NotContain("contents: write");
        GetJobBlock("verify").Should().NotContain("contents: write");

        foreach (var job in new[] { "build", "release", "verify" })
        {
            var content = GetJobBlock(job);
            Regex.IsMatch(
                    content,
                    @"(?i)\b(signtool|smctl|cosign)\b|trusted\s+signing|partner\s+center|" +
                        @"microsoft\s+store|submit[^\n]*store|store[^\n]*submit|" +
                        @"winget\s+submit|gh\s+release\s+edit")
                .Should()
                .BeFalse();
        }
    }

    [Fact]
    public void Workflow_VerifiesDownloadedAssetsAgainstBuildManifest()
    {
        var verifyJob = GetJobBlock("verify");
        verifyJob.Should().Contain("needs: release");
        verifyJob.Should().Contain("gh release download");
        verifyJob.Should().Contain("Verify-WindowsRelease.ps1");

        var verifier = File.ReadAllText(
            Path.Combine(RepositoryRoot, "scripts", "release", "Verify-WindowsRelease.ps1"));
        verifier.Should().Contain("Get-FileHash");
        verifier.Should().Contain("SHA256SUMS.txt");
        verifier.Should().Contain("ZipFile");
        verifier.Should().Contain("payloadFiles");
        verifier.Should().Contain("Get-AuthenticodeSignature");
        verifier.Should().Contain("GITHUB_STEP_SUMMARY");
    }

    [Fact]
    public void Workflow_UsesEnvironmentForDispatchInputsAndPinnedArtifactActions()
    {
        var runBlocks = Regex.Matches(
                Workflow,
                @"(?m)^        run: \|[ \t]*$\n(?<run>(?:^[ \t]{10}.*(?:\n|$))*)",
                RegexOptions.CultureInvariant)
            .Select(match => match.Groups["run"].Value);
        runBlocks.Should().OnlyContain(block =>
            !block.Contains("${{ inputs.", StringComparison.Ordinal));

        var pinnedActions = Regex.Matches(
            Workflow,
            @"uses: (?<action>actions/(?:checkout|upload-artifact|download-artifact))@" +
            @"(?<sha>[0-9a-f]{40})\b",
            RegexOptions.CultureInvariant);
        var artifactActions = Regex.Matches(
            Workflow,
            @"uses: actions/(?:checkout|upload-artifact|download-artifact)@",
            RegexOptions.CultureInvariant);
        pinnedActions.Count.Should().Be(artifactActions.Count);
    }

    [Fact]
    public void PackWindows_KeepsInternalDefaultAndForwardsMatrixSource()
    {
        var packer = File.ReadAllText(
            Path.Combine(RepositoryRoot, "scripts", "release", "pack-windows.ps1"));
        packer.Should().Contain(
            "[string]$NuGetSource = " +
            "'https://packagefeedproxy.microsoft.io/nuget/v3/index.json'");
        packer.Should().Contain("'-p:IncludeSourceRevisionInInformationalVersion=true'");

        var matrix = File.ReadAllText(
            Path.Combine(
                RepositoryRoot,
                "scripts",
                "validation",
                "Validate-DependencyMatrix.ps1"));
        matrix.Should().Contain("-NuGetSource $NuGetSource");

        var ci = File.ReadAllText(
            Path.Combine(RepositoryRoot, ".github", "workflows", "ci.yml"));
        ci.Should().Contain("-NuGetSource 'https://api.nuget.org/v3/index.json'");
    }

    private static string GetJobBlock(string name)
    {
        var lines = Workflow.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var start = Array.FindIndex(lines, line =>
            string.Equals(line, $"  {name}:", StringComparison.Ordinal));
        start.Should().BeGreaterThanOrEqualTo(0);

        var end = Array.FindIndex(
            lines,
            start + 1,
            line => Regex.IsMatch(line, @"^  [A-Za-z0-9_-]+:\s*$"));
        if (end < 0)
        {
            end = lines.Length;
        }

        return string.Join('\n', lines[start..end]);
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
