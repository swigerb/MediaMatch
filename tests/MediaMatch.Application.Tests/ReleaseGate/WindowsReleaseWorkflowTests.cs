using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;

namespace MediaMatch.Application.Tests.ReleaseGate;

public sealed class WindowsReleaseWorkflowTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private static readonly string WorkflowPath =
        Path.Combine(RepositoryRoot, ".github", "workflows", "release-windows.yml");
    private static readonly string ReleaseStatePath =
        Path.Combine(RepositoryRoot, "scripts", "release", "Get-GitHubReleaseState.ps1");
    private static readonly string ReleaseAbsentPath =
        Path.Combine(RepositoryRoot, "scripts", "release", "Assert-WindowsReleaseAbsent.ps1");
    private static readonly string ReleaseDraftPath =
        Path.Combine(RepositoryRoot, "scripts", "release", "Assert-GitHubReleaseState.ps1");
    private static readonly string ReferencesPath =
        Path.Combine(RepositoryRoot, "scripts", "release", "Assert-VelopackAssetReferences.ps1");
    private static readonly string VerifierPath =
        Path.Combine(RepositoryRoot, "scripts", "release", "Verify-WindowsRelease.ps1");
    private static readonly string PackerPath =
        Path.Combine(RepositoryRoot, "scripts", "release", "pack-windows.ps1");

    [Fact]
    public void Workflow_IsManualMasterOnlyAndUsesOneTrustedJob()
    {
        var workflow = File.ReadAllText(WorkflowPath);
        var beforeJobs = workflow[..workflow.IndexOf("\njobs:", StringComparison.Ordinal)];

        Regex.IsMatch(beforeJobs, @"(?m)^  workflow_dispatch:\s*$").Should().BeTrue();
        Regex.IsMatch(
                beforeJobs,
                @"(?m)^  (push|pull_request|release|schedule|repository_dispatch):\s*$")
            .Should()
            .BeFalse();
        GetJobNames(workflow).Should().Equal("release");
        GetJobBlock(workflow, "release").Should().Contain(
            "if: github.ref == 'refs/heads/master'");
        GetCriticalViolations(
                workflow,
                File.ReadAllText(ReleaseStatePath),
                File.ReadAllText(ReleaseAbsentPath),
                File.ReadAllText(ReleaseDraftPath),
                File.ReadAllText(VerifierPath),
                File.ReadAllText(PackerPath))
            .Should()
            .BeEmpty();
    }

    [Fact]
    public void Workflow_RestrictsWritePermissionAndKeepsDraftCreationPrivate()
    {
        var workflow = File.ReadAllText(WorkflowPath);
        Regex.Matches(
                workflow,
                @"(?m)^      contents: write\s*$",
                RegexOptions.CultureInvariant)
            .Count
            .Should()
            .Be(1);
        workflow.Should().NotContain("upload-artifact");
        workflow.Should().NotContain("download-artifact");
        workflow.Should().NotContain("gh release delete");
        workflow.Should().NotContain("gh release edit");
        workflow.Should().NotContain("--clobber");
        workflow.Should().NotContain("--draft=false");
        workflow.Should().Contain("ref: ${{ github.sha }}");
        workflow.Should().Contain("persist-credentials: false");
        workflow.Should().Contain("Verify local candidate round trip");
        workflow.Should().Contain("Download and verify private draft round trip");
        Regex.Matches(workflow, @"if: \$\{\{ inputs\.create_draft \}\}")
            .Count
            .Should()
            .Be(4);

        var runBlocks = Regex.Matches(
                workflow,
                @"(?m)^        run: \|[ \t]*$\n(?<run>(?:^[ \t]{10}.*(?:\n|$))*)",
                RegexOptions.CultureInvariant)
            .Select(match => match.Groups["run"].Value);
        runBlocks.Should().OnlyContain(block =>
            !block.Contains("${{ inputs.", StringComparison.Ordinal));
    }

    [Fact]
    public void Workflow_PinsEveryActionAndPreservesProvenanceChecks()
    {
        var workflow = File.ReadAllText(WorkflowPath);
        var uses = Regex.Matches(
            workflow,
            @"(?m)^\s+uses:\s+(?<action>[^@\s]+)@(?<pin>[^\s]+)",
            RegexOptions.CultureInvariant);
        uses.Should().HaveCount(2);
        uses.Should().OnlyContain(match =>
            match.Groups["pin"].Value.Length == 40 &&
            Regex.IsMatch(match.Groups["pin"].Value, "^[0-9a-f]{40}$"));
        workflow.Should().Contain(
            "actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9");
        workflow.Should().Contain("^[0-9a-fA-F]{40}$");
        workflow.Should().Contain(
            "source_sha must exactly equal the dispatched master SHA.");
        workflow.Should().Contain("--target $env:RELEASE_SOURCE_SHA");
        workflow.Should().Contain(
            "does not equal github.sha");
        workflow.Should().NotContain("refs: ${{ inputs.");
    }

    [Fact]
    public void Workflow_BoundsPostMutationVisibilityRetries()
    {
        var workflow = File.ReadAllText(WorkflowPath);

        Regex.Matches(workflow, @"-WaitSeconds 120").Count.Should().Be(5);
        Regex.Matches(workflow, @"-PollIntervalSeconds 5").Count.Should().Be(5);
        Regex.Matches(
                workflow,
                @"Invoke-GhReleaseWithVisibilityRetry -Arguments @")
            .Count
            .Should()
            .Be(2);
        Regex.IsMatch(
                workflow,
                @"Invoke-GhReleaseWithVisibilityRetry -Arguments @\(\s*'upload'")
            .Should()
            .BeTrue();
        Regex.IsMatch(
                workflow,
                @"Invoke-GhReleaseWithVisibilityRetry -Arguments @\(\s*'download'")
            .Should()
            .BeTrue();
        workflow.Contains(
                @"(?im)^\s*release not found\s*$",
                StringComparison.Ordinal)
            .Should()
            .BeTrue();
        workflow.Should().NotContain("--clobber");
    }

    [Theory]
    [InlineData("workflow", "--target $env:RELEASE_SOURCE_SHA", "")]
    [InlineData("workflow", "--draft `", "")]
    [InlineData("workflow", "--prerelease `", "")]
    [InlineData(
        "workflow",
        "if: ${{ inputs.create_draft }}",
        "if: true")]
    [InlineData("workflow", "{40}", "{7,40}")]
    [InlineData("workflow", "-ne $sourceSha", "-eq $sourceSha")]
    [InlineData(
        "workflow",
        "actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9",
        "actions/setup-dotnet@v4")]
    [InlineData(
        "state",
        "2> $errorPath",
        "2>$null")]
    [InlineData(
        "absent",
        "throw \"A $($state.state) release",
        "Write-Output \"A $($state.state) release")]
    [InlineData(
        "draft",
        "if ($state.state -ne 'draft')",
        "if ($state.state -eq 'draft')")]
    [InlineData(
        "verifier",
        "'NotSigned'",
        "'Valid'")]
    [InlineData(
        "packer",
        "GetVersionInfo($mainAssembly).ProductVersion",
        "GetVersionInfo($mainAssembly).FileVersion")]
    public void Workflow_RealSourceMutations_AreRejected(
        string source,
        string original,
        string replacement)
    {
        var paths = CreateMutatedSourceFiles(source, original, replacement);
        try
        {
            GetCriticalViolations(
                    ReadOrOriginal(paths.Workflow, WorkflowPath),
                    ReadOrOriginal(paths.State, ReleaseStatePath),
                    ReadOrOriginal(paths.Absent, ReleaseAbsentPath),
                    ReadOrOriginal(paths.Draft, ReleaseDraftPath),
                    ReadOrOriginal(paths.Verifier, VerifierPath),
                    ReadOrOriginal(paths.Packer, PackerPath))
                .Should()
                .NotBeEmpty($"the {source} mutant must violate a release safety contract");
        }
        finally
        {
            Directory.Delete(paths.Root, true);
        }
    }

    [Fact]
    public void ReleaseLookup_TreatsOnlySuccessfulEmptyListingAsAbsent()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var result = fixture.GetState("[]");
        GetJsonString(result, "state").Should().Be("absent");

        fixture.GetState("[[{\"tag_name\":\"v-other\"}]]");
        fixture.GetState("[[]]");
    }

    [Fact]
    public void ReleaseLookup_RejectsDraftPublishedDuplicateAndApiErrors()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        fixture.AssertAbsent("[[]]", expectSuccess: true);
        fixture.AssertAbsent(
                ReleaseJson(draft: true, id: 1),
                expectSuccess: false,
                expectedError: "existing drafts and published releases");
        fixture.AssertAbsent(
                ReleaseJson(draft: false, id: 2),
                expectSuccess: false,
                expectedError: "existing drafts and published releases");
        fixture.AssertAbsent(
            "[[]]",
            expectSuccess: false,
            expectedError: "Tag v1.0.0 already exists",
            gitStdout: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\trefs/tags/v1.0.0");

        var duplicate = "[[" +
            ReleaseObject(draft: true, id: 3) + "," +
            ReleaseObject(draft: true, id: 4) + "]]";
        fixture.GetState(duplicate, expectSuccess: false, expectedError: "Duplicate");
        fixture.GetState(
            "[]",
            exitCode: 1,
            stderr: "HTTP 403: forbidden",
            expectSuccess: false,
            expectedError: "release listing failed with exit code 1");
    }

    [Fact]
    public void ReleaseLookup_DefaultGhUsesFirstNativeApplicationOnPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new NativePathCommandFixture();
        var result = fixture.GetStateWithDefaultGh();
        GetJsonString(result, "state").Should().Be("absent");
    }

    [Fact]
    public void ReleaseLookup_DefaultGitUsesFirstNativeApplicationOnPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new NativePathCommandFixture();
        fixture.AssertAbsentWithDefaultTools();
    }

    [Fact]
    public void ReleaseLookup_MissingDefaultToolsFailClosed()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new NativePathCommandFixture();
        fixture.GetStateWithoutGh();
        fixture.AssertAbsentWithoutGit();
    }

    [Fact]
    public void DraftAssertion_VerifiesIdentityFlagsTargetAndExactAssets()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var sha = new string('a', 40);
        fixture.AssertDraft(
            ReleaseJson(draft: true, id: 9, sha: sha, prerelease: true,
                assetNames: ["a.zip", "b.nupkg"]),
            sha,
            9,
            ["b.nupkg", "a.zip"],
            expectSuccess: true);
        fixture.AssertDraft(
            ReleaseJson(draft: true, id: 9, sha: sha, prerelease: true,
                assetNames: ["a.zip"]),
            sha,
            9,
            ["a.zip", "b.nupkg"],
            expectSuccess: false,
            expectedError: "asset set differs");
        fixture.AssertDraft(
            ReleaseJson(draft: true, id: 9, sha: new string('b', 40),
                prerelease: true, assetNames: []),
            sha,
            9,
            [],
            expectSuccess: false,
            expectedError: "targets");
    }

    [Fact]
    public void DraftAssertion_DelayedDraftAppearancePasses()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var sha = new string('a', 40);
        var invocations = fixture.AssertDraft(
            ["[[]]", ReleaseJson(draft: true, id: 9, sha: sha)],
            sha,
            9,
            [],
            expectSuccess: true,
            waitSeconds: 3,
            pollIntervalSeconds: 0.01,
            requireNoAssets: true);

        invocations.Should().Be(2);
    }

    [Fact]
    public void DraftAssertion_DraftThatNeverAppearsTimesOut()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var invocations = fixture.AssertDraft(
            ["[[]]"],
            new string('a', 40),
            0,
            [],
            expectSuccess: false,
            expectedError: "Last observed state: absent",
            waitSeconds: 2,
            pollIntervalSeconds: 0.01,
            requireNoAssets: true);

        invocations.Should().BeGreaterThan(1);
    }

    [Fact]
    public void DraftAssertion_WrongTargetFailsImmediately()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var invocations = fixture.AssertDraft(
            [ReleaseJson(draft: true, id: 9, sha: new string('b', 40))],
            new string('a', 40),
            9,
            [],
            expectSuccess: false,
            expectedError: "targets",
            waitSeconds: 0.25,
            pollIntervalSeconds: 0.01);

        invocations.Should().Be(1);
    }

    [Fact]
    public void DraftAssertion_DuplicateFailsImmediately()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var duplicate = "[[" +
            ReleaseObject(draft: true, id: 9) + "," +
            ReleaseObject(draft: true, id: 10) + "]]";
        var invocations = fixture.AssertDraft(
            [duplicate],
            new string('a', 40),
            9,
            [],
            expectSuccess: false,
            expectedError: "Duplicate",
            waitSeconds: 0.25,
            pollIntervalSeconds: 0.01);

        invocations.Should().Be(1);
    }

    [Fact]
    public void DraftAssertion_PublishedFailsImmediately()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var invocations = fixture.AssertDraft(
            [ReleaseJson(draft: false, id: 9)],
            new string('a', 40),
            9,
            [],
            expectSuccess: false,
            expectedError: "published",
            waitSeconds: 0.25,
            pollIntervalSeconds: 0.01);

        invocations.Should().Be(1);
    }

    [Fact]
    public void DraftAssertion_DelayedAssetVisibilityPasses()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var sha = new string('a', 40);
        var invocations = fixture.AssertDraft(
            [
                ReleaseJson(draft: true, id: 9, sha: sha, assetNames: ["a.zip"]),
                ReleaseJson(draft: true, id: 9, sha: sha,
                    assetNames: ["a.zip", "b.nupkg"])
            ],
            sha,
            9,
            ["a.zip", "b.nupkg"],
            expectSuccess: true,
            waitSeconds: 3,
            pollIntervalSeconds: 0.01);

        invocations.Should().Be(2);
    }

    [Fact]
    public void DraftAssertion_UnexpectedExtraAssetFailsImmediately()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var sha = new string('a', 40);
        var invocations = fixture.AssertDraft(
            [ReleaseJson(draft: true, id: 9, sha: sha,
                assetNames: ["a.zip", "unexpected.txt"])],
            sha,
            9,
            ["a.zip"],
            expectSuccess: false,
            expectedError: "asset set differs",
            waitSeconds: 0.25,
            pollIntervalSeconds: 0.01);

        invocations.Should().Be(1);
    }

    [Fact]
    public void DraftAssertion_DefaultAbsentFailsImmediately()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var invocations = fixture.AssertDraft(
            ["[[]]"],
            new string('a', 40),
            0,
            [],
            expectSuccess: false,
            expectedError: "absent, expected a draft");

        invocations.Should().Be(1);
    }

    [Fact]
    public void DraftAssertion_WrongFlagsAndIdentityFailImmediately()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new ReleaseCommandFixture();
        var sha = new string('a', 40);
        fixture.AssertDraft(
                [ReleaseJson(draft: true, id: 9, sha: sha, prerelease: false)],
                sha,
                9,
                [],
                expectSuccess: false,
                expectedError: "draft and prerelease flags",
                waitSeconds: 0.25,
                pollIntervalSeconds: 0.01)
            .Should()
            .Be(1);
        fixture.AssertDraft(
                [ReleaseJson(draft: true, id: 10, sha: sha)],
                sha,
                9,
                [],
                expectSuccess: false,
                expectedError: "changed identity",
                waitSeconds: 0.25,
                pollIntervalSeconds: 0.01)
            .Should()
            .Be(1);
    }

    [Fact]
    public void VelopackReferenceGuard_RejectsDanglingInstallerAndPortableNames()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), $"mediamatch-references-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in new[]
                     {
                         "MediaMatch.Desktop-win-x64-preview-Setup.exe",
                         "MediaMatch.Desktop-win-x64-preview-Portable.zip",
                         "MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg",
                         "releases.win-x64-preview.json",
                         "RELEASES-win-x64-preview"
                     })
            {
                File.WriteAllText(Path.Combine(root, name), name);
            }
            File.WriteAllText(
                Path.Combine(root, "assets.win-x64-preview.json"),
                """
                [
                  {"RelativeFileName":"MediaMatch.Desktop-win-x64-preview-Setup.exe","Type":"Installer"},
                  {"RelativeFileName":"MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg","Type":"Full"},
                  {"RelativeFileName":"MediaMatch.Desktop-win-x64-preview-Portable.zip","Type":"Portable"}
                ]
                """);
            File.WriteAllText(
                Path.Combine(root, "releases.win-x64-preview.json"),
                """
                {"Assets":[{"FileName":"MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg"}]}
                """);
            File.WriteAllText(
                Path.Combine(root, "RELEASES-win-x64-preview"),
                new string('a', 40) +
                " MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg 1");

            RunPowerShell(
                $"& '{Quote(ReferencesPath)}' -ReleaseDirectory '{Quote(root)}'",
                new Dictionary<string, string?>(),
                expectedSuccess: true);

            var assetsPath = Path.Combine(root, "assets.win-x64-preview.json");
            File.WriteAllText(
                assetsPath,
                File.ReadAllText(assetsPath).Replace(
                    "MediaMatch.Desktop-win-x64-preview-Portable.zip",
                    "Portable.zip",
                    StringComparison.Ordinal));
            RunPowerShell(
                $"& '{Quote(ReferencesPath)}' -ReleaseDirectory '{Quote(root)}'",
                new Dictionary<string, string?>(),
                expectedSuccess: false,
                expectedError: "missing staged asset 'Portable.zip'");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed class NativePathCommandFixture : IDisposable
    {
        private readonly string _root =
            Path.Combine(Path.GetTempPath(), $"mediamatch-path-fixture-{Guid.NewGuid():N}");
        private readonly string _firstDirectory;
        private readonly string _secondDirectory;
        private readonly string _emptyDirectory;

        public NativePathCommandFixture()
        {
            _firstDirectory = Path.Combine(_root, "first");
            _secondDirectory = Path.Combine(_root, "second");
            _emptyDirectory = Path.Combine(_root, "empty");
            Directory.CreateDirectory(_firstDirectory);
            Directory.CreateDirectory(_secondDirectory);
            Directory.CreateDirectory(_emptyDirectory);

            WriteCommand(_firstDirectory, "gh.cmd", "echo []");
            WriteCommand(_secondDirectory, "gh.cmd",
                "echo wrong gh selected 1>&2" + Environment.NewLine + "exit /b 41");
            WriteCommand(_firstDirectory, "git.cmd", "rem Successfully selected first git.");
            WriteCommand(_secondDirectory, "git.cmd",
                "echo aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa" +
                "\trefs/tags/v1.0.0");
        }

        public JsonElement GetStateWithDefaultGh()
        {
            var command = $"$result = & '{Quote(ReleaseStatePath)}' " +
                "-Repository 'swigerb/MediaMatch' -Tag 'v1.0.0'; " +
                "$result | ConvertTo-Json -Compress -Depth 8";
            return RunPowerShell(
                command,
                PathEnvironment(_firstDirectory, _secondDirectory),
                expectedSuccess: true);
        }

        public void AssertAbsentWithDefaultTools()
        {
            var command = $"& '{Quote(ReleaseAbsentPath)}' " +
                "-Repository 'swigerb/MediaMatch' -Tag 'v1.0.0'";
            RunPowerShell(
                command,
                PathEnvironment(_firstDirectory, _secondDirectory),
                expectedSuccess: true);
        }

        public void GetStateWithoutGh()
        {
            var command = $"& '{Quote(ReleaseStatePath)}' " +
                "-Repository 'swigerb/MediaMatch' -Tag 'v1.0.0'";
            RunPowerShell(
                command,
                PathEnvironment(_emptyDirectory),
                expectedSuccess: false,
                expectedError: "gh");
        }

        public void AssertAbsentWithoutGit()
        {
            var ghOnlyDirectory = Path.Combine(_root, "gh-only");
            Directory.CreateDirectory(ghOnlyDirectory);
            WriteCommand(ghOnlyDirectory, "gh.cmd", "echo []");
            var command = $"& '{Quote(ReleaseAbsentPath)}' " +
                "-Repository 'swigerb/MediaMatch' -Tag 'v1.0.0'";
            RunPowerShell(
                command,
                PathEnvironment(ghOnlyDirectory),
                expectedSuccess: false,
                expectedError: "git");
        }

        public void Dispose() => Directory.Delete(_root, true);

        private static Dictionary<string, string?> PathEnvironment(params string[] directories) =>
            new()
            {
                ["PATH"] = string.Join(Path.PathSeparator, directories)
            };

        private static void WriteCommand(string directory, string name, string body) =>
            File.WriteAllText(
                Path.Combine(directory, name),
                "@echo off" + Environment.NewLine + body + Environment.NewLine);
    }

    private static MutatedPaths CreateMutatedSourceFiles(
        string source,
        string original,
        string replacement)
    {
        var root = Path.Combine(Path.GetTempPath(), $"mediamatch-source-mutant-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var target = source switch
        {
            "workflow" => WorkflowPath,
            "state" => ReleaseStatePath,
            "absent" => ReleaseAbsentPath,
            "draft" => ReleaseDraftPath,
            "verifier" => VerifierPath,
            "packer" => PackerPath,
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
        var text = File.ReadAllText(target);
        text.Replace(original, replacement, StringComparison.Ordinal).Should().NotBe(
            text,
            "the real-source mutant must alter its target");
        var destination = Path.Combine(root, Path.GetFileName(target));
        File.WriteAllText(destination, text.Replace(
            original, replacement, StringComparison.Ordinal));
        return new MutatedPaths(
            root,
            source == "workflow" ? destination : null,
            source == "state" ? destination : null,
            source == "absent" ? destination : null,
            source == "draft" ? destination : null,
            source == "verifier" ? destination : null,
            source == "packer" ? destination : null);
    }

    private static string ReadOrOriginal(string? mutated, string original) =>
        mutated is null ? File.ReadAllText(original) : File.ReadAllText(mutated);

    private static string[] GetCriticalViolations(
        string workflow,
        string state,
        string absent,
        string draft,
        string verifier,
        string packer)
    {
        var violations = new List<string>();

        void Require(bool condition, string message)
        {
            if (!condition)
            {
                violations.Add(message);
            }
        }

        Require(GetJobNames(workflow).SequenceEqual(["release"]), "single release job");
        Require(workflow.Contains(
            "ref: ${{ github.sha }}", StringComparison.Ordinal), "exact github.sha checkout");
        Require(workflow.Contains(
            "persist-credentials: false", StringComparison.Ordinal), "credential persistence");
        Require(workflow.Contains(
            "^[0-9a-fA-F]{40}$", StringComparison.Ordinal), "full source SHA regex");
        Require(workflow.Contains(
            "-ne $sourceSha", StringComparison.Ordinal), "HEAD/source comparison");
        Require(workflow.Contains(
            "does not equal github.sha", StringComparison.Ordinal), "HEAD failure");
        Require(workflow.Contains(
            "--target $env:RELEASE_SOURCE_SHA", StringComparison.Ordinal), "release target");
        Require(workflow.Contains(
            "gh release create $env:RELEASE_TAG", StringComparison.Ordinal) &&
            workflow.Contains("--draft `", StringComparison.Ordinal) &&
            workflow.Contains("--prerelease `", StringComparison.Ordinal) &&
            !workflow.Contains("gh release delete", StringComparison.Ordinal) &&
            !workflow.Contains("gh release edit", StringComparison.Ordinal) &&
            !workflow.Contains("--clobber", StringComparison.Ordinal),
            "private draft-only creation");
        Require(Regex.Matches(
                workflow, @"if: \$\{\{ inputs\.create_draft \}\}").Count == 4,
            "draft creation gates");
        Require(!workflow.Contains("upload-artifact", StringComparison.Ordinal) &&
                !workflow.Contains("download-artifact", StringComparison.Ordinal),
            "artifact transfer");
        Require(Regex.Matches(workflow, @"(?m)^      contents: write\s*$").Count == 1,
            "single write permission");
        Require(workflow.Contains(
            "actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9",
            StringComparison.Ordinal), "setup-dotnet pin");
        Require(Regex.Matches(
                workflow, @"(?m)^\s+uses:\s+[^@\s]+@[0-9a-f]{40}\s")
            .Count == Regex.Matches(workflow, @"(?m)^\s+uses:\s+").Count,
            "all action pins");
        Require(state.Contains("--paginate --slurp", StringComparison.Ordinal) &&
                state.Contains("$exitCode -ne 0", StringComparison.Ordinal) &&
                !state.Contains("2>$null", StringComparison.Ordinal),
            "release listing");
        Require(absent.Contains(
            "throw \"A $($state.state) release", StringComparison.Ordinal) &&
            absent.Contains("ls-remote --tags", StringComparison.Ordinal),
            "collision and tag guards");
        Require(draft.Contains(
            "if ($state.state -ne 'draft')", StringComparison.Ordinal) &&
            draft.Contains("-not $release.draft -or -not $release.prerelease",
                StringComparison.Ordinal) &&
            draft.Contains("$release.target_commitish -cne $ExpectedTargetSha",
                StringComparison.Ordinal),
            "draft identity");
        Require(verifier.Contains(
            "System.Management.Automation.SignatureStatus]::NotSigned",
            StringComparison.Ordinal) &&
            verifier.Contains(
                "$expectedVerification.authenticode.status -ne 'NotSigned'",
                StringComparison.Ordinal) &&
            verifier.Contains(
                "$downloadedVerification.authenticode.status -ne 'NotSigned'",
                StringComparison.Ordinal) &&
            verifier.Contains("Assert-VelopackAssetReferences.ps1",
                StringComparison.Ordinal),
            "verifier payload and signature");
        Require(packer.Contains(
            "GetVersionInfo($mainAssembly).ProductVersion", StringComparison.Ordinal) &&
            packer.Contains("Assert-VelopackAssetReferences.ps1",
                StringComparison.Ordinal),
            "pack product version and manifests");
        return violations.ToArray();
    }

    private static string[] GetJobNames(string workflow)
    {
        var jobs = workflow[workflow.IndexOf("\njobs:", StringComparison.Ordinal)..];
        return Regex.Matches(
                jobs,
                @"(?m)^  (?<name>[A-Za-z0-9_-]+):\s*$",
                RegexOptions.CultureInvariant)
            .Select(match => match.Groups["name"].Value)
            .ToArray();
    }

    private static string GetJobBlock(string workflow, string name)
    {
        var lines = workflow.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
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

    private static JsonElement RunPowerShell(
        string command,
        IReadOnlyDictionary<string, string?> environment,
        bool expectedSuccess,
        string? expectedError = null)
    {
        var start = new ProcessStartInfo
        {
            FileName = "pwsh",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("-NoLogo");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add(command);
        foreach (var name in new[]
                 {
                     "GITHUB_STEP_SUMMARY",
                     "GITHUB_OUTPUT",
                     "GITHUB_ENV",
                     "GITHUB_PATH",
                     "GH_TOKEN"
                 })
        {
            start.Environment.Remove(name);
        }
        foreach (var pair in environment)
        {
            start.Environment[pair.Key] = pair.Value;
        }

        using var process = Process.Start(start) ??
            throw new InvalidOperationException("Unable to start pwsh.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (expectedSuccess)
        {
            process.ExitCode.Should().Be(
                0,
                "stdout: {0}\nstderr: {1}",
                stdout,
                stderr);
        }
        else
        {
            process.ExitCode.Should().NotBe(0);
            (stdout + stderr).Should().Contain(
                expectedError ?? string.Empty,
                "stdout: {0}\nstderr: {1}",
                stdout,
                stderr);
        }

        if (string.IsNullOrWhiteSpace(stdout) ||
            (stdout.TrimStart()[0] != '{' && stdout.TrimStart()[0] != '['))
        {
            return default;
        }
        return JsonDocument.Parse(stdout.Trim()).RootElement.Clone();
    }

    private static string GetJsonString(JsonElement value, string property) =>
        value.GetProperty(property).GetString()!;

    private static string ReleaseJson(
        bool draft,
        long id,
        string? sha = null,
        bool prerelease = true,
        string[]? assetNames = null) =>
        "[[" + ReleaseObject(draft, id, sha, prerelease, assetNames) + "]]";

    private static string ReleaseObject(
        bool draft,
        long id,
        string? sha = null,
        bool prerelease = true,
        string[]? assetNames = null)
    {
        var assets = (assetNames ?? []).Select(name => $"{{\"name\":\"{name}\"}}");
        return JsonSerializer.Serialize(new
        {
            id,
            tag_name = "v1.0.0",
            draft,
            prerelease,
            target_commitish = sha ?? new string('a', 40),
            assets = assetNames is null
                ? Array.Empty<object>()
                : assets.Select(name => JsonSerializer.Deserialize<object>(name)!)
        });
    }

    private static string Quote(string value) => value.Replace("'", "''");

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

    private sealed class ReleaseCommandFixture : IDisposable
    {
        private readonly string _root =
            Path.Combine(Path.GetTempPath(), $"mediamatch-gh-fixture-{Guid.NewGuid():N}");
        private readonly string _ghPath;
        private readonly string _gitPath;

        public ReleaseCommandFixture()
        {
            Directory.CreateDirectory(_root);
            _ghPath = Path.Combine(_root, "gh.ps1");
            _gitPath = Path.Combine(_root, "git.ps1");
            File.WriteAllText(
                _ghPath,
                """
                param([Parameter(ValueFromRemainingArguments=$true)][string[]]$CliArguments)
                if ($CliArguments[0] -ne 'api') {
                    throw "Unexpected write command: $($CliArguments -join ' ')"
                }
                    $json = $env:FAKE_GH_JSON
                    if (-not [string]::IsNullOrWhiteSpace($env:FAKE_GH_RESPONSES_PATH)) {
                        $responses = @(Get-Content -LiteralPath $env:FAKE_GH_RESPONSES_PATH `
                            -Raw | ConvertFrom-Json)
                        $invocations = 0
                        if (Test-Path -LiteralPath $env:FAKE_GH_COUNTER_PATH) {
                            $invocations = [int](Get-Content `
                                -LiteralPath $env:FAKE_GH_COUNTER_PATH -Raw)
                        }
                        $json = $responses[[Math]::Min($invocations, $responses.Count - 1)]
                        Set-Content -LiteralPath $env:FAKE_GH_COUNTER_PATH `
                            -Value ($invocations + 1) -NoNewline
                    }
                    Write-Output $json
                if (-not [string]::IsNullOrWhiteSpace($env:FAKE_GH_STDERR)) {
                    [Console]::Error.Write($env:FAKE_GH_STDERR)
                }
                exit ([int]$env:FAKE_GH_EXIT)
                """);
            File.WriteAllText(
                _gitPath,
                """
                param([Parameter(ValueFromRemainingArguments=$true)][string[]]$CliArguments)
                Write-Output $env:FAKE_GIT_STDOUT
                exit ([int]$env:FAKE_GIT_EXIT)
                """);
        }

        public JsonElement GetState(
            string json,
            int exitCode = 0,
            string stderr = "",
            bool expectSuccess = true,
            string? expectedError = null)
        {
            var command = $"$result = & '{Quote(ReleaseStatePath)}' " +
                $"-Repository 'swigerb/MediaMatch' -Tag 'v1.0.0' -GhPath '{Quote(_ghPath)}'; " +
                "$result | ConvertTo-Json -Compress -Depth 8";
            return RunPowerShell(
                command,
                Environment(json, stderr, exitCode),
                expectSuccess,
                expectedError);
        }

        public void AssertAbsent(
            string json,
            bool expectSuccess,
            string? expectedError = null,
            string gitStdout = "")
        {
            var command = $"& '{Quote(ReleaseAbsentPath)}' " +
                $"-Repository 'swigerb/MediaMatch' -Tag 'v1.0.0' " +
                $"-GhPath '{Quote(_ghPath)}' -GitPath '{Quote(_gitPath)}'";
            RunPowerShell(
                command,
                Environment(json, string.Empty, 0, gitStdout),
                expectSuccess,
                expectedError);
        }

        public int AssertDraft(
            string json,
            string sourceSha,
            long releaseId,
            string[] assetNames,
            bool expectSuccess,
            string? expectedError = null,
            double? waitSeconds = null,
            double? pollIntervalSeconds = null,
            bool requireNoAssets = false) =>
            AssertDraft(
                [json],
                sourceSha,
                releaseId,
                assetNames,
                expectSuccess,
                expectedError,
                waitSeconds,
                pollIntervalSeconds,
                requireNoAssets);

        public int AssertDraft(
            string[] jsonResponses,
            string sourceSha,
            long releaseId,
            string[] assetNames,
            bool expectSuccess,
            string? expectedError = null,
            double? waitSeconds = null,
            double? pollIntervalSeconds = null,
            bool requireNoAssets = false)
        {
            var assets = " @(" + string.Join(
                ", ",
                assetNames.Select(name => $"'{Quote(name)}'")) + ")";
            var assetArguments = requireNoAssets
                ? "-RequireNoAssets"
                : "-ExpectedAssetNames" + assets;
            var waitArguments = waitSeconds is null
                ? string.Empty
                : $" -WaitSeconds {waitSeconds.Value.ToString(
                    System.Globalization.CultureInfo.InvariantCulture)}" +
                    $" -PollIntervalSeconds {(pollIntervalSeconds ?? 0.01).ToString(
                        System.Globalization.CultureInfo.InvariantCulture)}";
            var command = $"& '{Quote(ReleaseDraftPath)}' " +
                $"-Repository 'swigerb/MediaMatch' -Tag 'v1.0.0' " +
                $"-ExpectedTargetSha '{sourceSha}' -ExpectedReleaseId {releaseId} " +
                $"{assetArguments}{waitArguments} -GhPath '{Quote(_ghPath)}' " +
                "| ConvertTo-Json -Compress -Depth 8";
            var responsesPath = Path.Combine(_root, $"{Guid.NewGuid():N}-responses.json");
            var counterPath = Path.Combine(_root, $"{Guid.NewGuid():N}-counter.txt");
            File.WriteAllText(responsesPath, JsonSerializer.Serialize(jsonResponses));
            var environment = Environment(jsonResponses[0], string.Empty, 0);
            environment["FAKE_GH_RESPONSES_PATH"] = responsesPath;
            environment["FAKE_GH_COUNTER_PATH"] = counterPath;
            RunPowerShell(
                command,
                environment,
                expectSuccess,
                expectedError);
            return File.Exists(counterPath)
                ? int.Parse(
                    File.ReadAllText(counterPath),
                    System.Globalization.CultureInfo.InvariantCulture)
                : 0;
        }

        public void Dispose() => Directory.Delete(_root, true);

        private static Dictionary<string, string?> Environment(
            string json,
            string stderr,
            int exitCode,
            string gitStdout = "") => new()
        {
            ["FAKE_GH_JSON"] = json,
            ["FAKE_GH_STDERR"] = stderr,
            ["FAKE_GH_EXIT"] = exitCode.ToString(),
            ["FAKE_GIT_STDOUT"] = gitStdout,
            ["FAKE_GIT_EXIT"] = "0"
        };
    }

    private sealed record MutatedPaths(
        string Root,
        string? Workflow,
        string? State,
        string? Absent,
        string? Draft,
        string? Verifier,
        string? Packer);
}
