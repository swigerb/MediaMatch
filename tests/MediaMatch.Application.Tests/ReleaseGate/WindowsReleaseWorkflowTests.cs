using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    private static readonly string ChannelPath =
        Path.Combine(RepositoryRoot, "scripts", "release", "Get-WindowsVelopackChannel.ps1");
    private static readonly string NasWorkflowPath =
        Path.Combine(RepositoryRoot, ".github", "workflows", "nas-build.yml");
    private static readonly string WingetWorkflowPath =
        Path.Combine(RepositoryRoot, ".github", "workflows", "winget-publish.yml");

    [Fact]
    public void Workflow_IsManualMainOnlyAndUsesOneTrustedReleaseJob()
    {
        var workflow = File.ReadAllText(WorkflowPath);
        var beforeJobs = workflow[..workflow.IndexOf("\njobs:", StringComparison.Ordinal)];

        Regex.IsMatch(beforeJobs, @"(?m)^  workflow_dispatch:\s*$").Should().BeTrue();
        Regex.IsMatch(
                beforeJobs,
                @"(?m)^  (push|pull_request|release|schedule|repository_dispatch):\s*$")
            .Should()
            .BeFalse();
        GetJobNames(workflow).Should().Equal("cli", "release");
        GetJobBlock(workflow, "cli").Should().Contain(
            "if: github.ref == 'refs/heads/main'");
        GetJobBlock(workflow, "release").Should().Contain(
            "!cancelled() && github.ref == 'refs/heads/main' &&");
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
        Regex.Matches(workflow, "download-artifact").Count.Should().Be(
            1, "only the CLI files come from another job");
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
            .Be(5);

        var runBlocks = Regex.Matches(
                workflow,
                @"(?m)^        run: \|[ \t]*$\n(?<run>(?:^[ \t]{10}.*(?:\n|$))*)",
                RegexOptions.CultureInvariant)
            .Select(match => match.Groups["run"].Value);
        runBlocks.Should().OnlyContain(block =>
            !block.Contains("${{ inputs.", StringComparison.Ordinal));
    }

    [Fact]
    public void Workflow_RequiresVersionAndPrereleaseInputToAgree()
    {
        var workflow = File.ReadAllText(WorkflowPath);
        var beforeJobs = workflow[..workflow.IndexOf("\njobs:", StringComparison.Ordinal)];

        beforeJobs.Should().MatchRegex(
            @"(?m)^      prerelease:\s*$[\s\S]*?^        default: true\s*$");
        workflow.Should().Contain("$versionPattern = '^(0|[1-9][0-9]*)");
        workflow.Should().Contain(
            "$versionMatch = [regex]::Match($version, $versionPattern)");
        workflow.Should().Contain(
            "$versionHasPrereleaseLabel = $versionMatch.Groups['prerelease'].Success");
        workflow.Should().Contain(
            "Requested prerelease=$expectedPrerelease does not agree with version " +
            "'$version'.");
        workflow.Should().Contain("$prereleaseArguments = @()");
        workflow.Should().Contain("@prereleaseArguments");
        Regex.Matches(workflow, @"-ExpectedPrerelease \$expectedPrerelease")
            .Count
            .Should()
            .Be(5);
        File.ReadAllText(ReleaseDraftPath).Should().Contain(
            "[Parameter(Mandatory)]" + Environment.NewLine +
            "    [bool]$ExpectedPrerelease");
    }

    [Theory]
    [InlineData("pass", null)]
    [InlineData("moved-main", "current integrated main")]
    [InlineData("old-build", "exact release SHA")]
    [InlineData("other-workflow", "exact release SHA")]
    [InlineData("failed-run", "exact release SHA")]
    [InlineData("missing-arm", "qualification job")]
    [InlineData("skipped-wack", "qualification step")]
    [InlineData("wrong-upload", "qualification job")]
    [InlineData("api-error", "could not verify")]
    public void WindowsDraft_RequiresSuccessfulNativeWackForTheseBytes(string scenario, string? rejection)
    {
        RunPowerShell("""
            $ErrorActionPreference = 'Stop'
            $sha = 'a' * 40
            $hash = 'B' * 64
            function gh {
                $global:LASTEXITCODE = 0
                $path = $args[-1]
                switch ($path) {
                    'repos/example/test/git/ref/heads/main' {
                        $tip = if ($env:WACK_CASE -eq 'moved-main') { 'f' * 40 } else { $sha }
                        @{object=@{sha=$tip}} | ConvertTo-Json
                    }
                    'repos/example/test/actions/workflows/store-qualification.yml' { '{"id":11}' }
                    'repos/example/test/actions/runs/99' {
                        $repo=@{full_name='example/test'}
                        $run=@{id=99; workflow_id=11; path='.github/workflows/store-qualification.yml';
                          repository=$repo;head_repository=$repo; head_sha=$sha; run_attempt=2;
                          event='workflow_dispatch';head_branch='main';status='completed';conclusion='success'}
                        switch($env:WACK_CASE){
                            'old-build' {$run.head_sha='c' * 40}
                            'other-workflow' {$run.workflow_id=12}
                            'failed-run' {$run.conclusion='failure'}
                        }
                        $run | ConvertTo-Json -Depth 4
                    }
                    'repos/example/test/actions/runs/99/attempts/2/jobs?per_page=100' {
                        if ($env:WACK_CASE -eq 'api-error') { $global:LASTEXITCODE=1; return }
                        $jobs = @(foreach ($name in 'Build integrated Store upload','Installed WACK x64',
                            'Installed WACK arm64',"Qualify Store upload $hash") {
                            if($name -eq 'Installed WACK arm64' -and $env:WACK_CASE -eq 'missing-arm'){continue}
                            $step = if ($name.StartsWith('Build')) { 'Build once and pin upload and build evidence' }
                                elseif ($name.StartsWith('Qualify')) { 'Verify both native reports and promote the tested bytes' }
                                else { 'Install, launch and run WACK' }
                            $conclusion=if($name -eq 'Installed WACK x64' -and $env:WACK_CASE -eq 'skipped-wack'){'skipped'}else{'success'}
                            @{name=$name;status='completed';conclusion='success';steps=@(@{name=$step;status='completed';conclusion=$conclusion})}
                        })
                        @{total_count=$jobs.Count;jobs=$jobs} | ConvertTo-Json -Depth 6
                    }
                    default { throw "Unexpected API call: $path" }
                }
            }
            $requested=if($env:WACK_CASE -eq 'wrong-upload'){'D' * 64}else{$hash}
            & $env:WACK_GATE -Repository example/test -SourceSha $sha -RunId 99 -UploadSha256 $requested
            """, new Dictionary<string, string?>
            {
                ["WACK_CASE"] = scenario,
                ["WACK_GATE"] = Path.Combine(RepositoryRoot, "scripts", "release", "Assert-StoreWackRun.ps1")
            }, expectedSuccess: rejection is null, expectedError: rejection);
    }

    [Fact]
    public void WindowsDraft_VerifiesSuppliedStoreQualificationBeforeCreationAndNeverRequiresIt()
    {
        var workflow = File.ReadAllText(WorkflowPath);
        var beforeJobs = workflow[..workflow.IndexOf("\njobs:", StringComparison.Ordinal)];
        beforeJobs.Should().MatchRegex(@"(?m)^      store_wack_run_id:\s*$\s+description: Optional ");
        beforeJobs.Should().MatchRegex(@"(?m)^      store_upload_sha256:\s*$\s+description: Optional ");

        var draft = workflow[workflow.IndexOf("- name: Create private draft release", StringComparison.Ordinal)..];
        var guard = draft.IndexOf("if ($storeEvidenceSupplied)", StringComparison.Ordinal);
        var proof = draft.IndexOf("Assert-StoreWackRun.ps1", StringComparison.Ordinal);
        guard.Should().BeGreaterThanOrEqualTo(0);
        proof.Should().BeGreaterThan(guard);
        proof.Should().BeLessThan(draft.IndexOf("gh release create", StringComparison.Ordinal));
        // Either field alone triggers verification, which then rejects the missing half.
        foreach (var field in new[] { "STORE_WACK_RUN", "STORE_UPLOAD_SHA256" })
        {
            draft.Should().Contain($"-not [string]::IsNullOrWhiteSpace($env:{field})");
        }

        var absent = workflow[workflow.IndexOf("- name: Require absent release and tag", StringComparison.Ordinal)..];
        absent[..absent.IndexOf("- name: Validate explicit package versions", StringComparison.Ordinal)]
            .Should().Contain("if ($storeEvidenceSupplied)")
            .And.Contain("Assert-StoreWackRun.ps1")
            .And.Contain("Assert-WindowsReleaseAbsent.ps1");

        var store = File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "workflows", "store-qualification.yml"));
        GetJobBlock(store, "arm64").Should().Contain("needs: [package, x64]").And.Contain("-Stage arm64");
        GetJobBlock(store, "x64").Should().Contain("-Stage x64");
        GetJobBlock(store, "qualify").Should().Contain("needs: [package, x64, arm64]").And.Contain("-Stage Promote");
        store.Should().NotContain("continue-on-error").And.NotContain("upload-artifact");
    }

    [Theory]
    [InlineData("99", "", "UploadSha256")]
    [InlineData("", "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB", "RunId")]
    public void WindowsDraft_RejectsPartialStoreEvidence(
        string runId,
        string uploadSha256,
        string missingParameter)
    {
        RunPowerShell(
            "$ErrorActionPreference = 'Stop'; " +
            "& $env:WACK_GATE -Repository example/test -SourceSha ('a' * 40) " +
            "-RunId $env:WACK_RUN -UploadSha256 $env:WACK_UPLOAD",
            new Dictionary<string, string?>
            {
                ["WACK_GATE"] = Path.Combine(RepositoryRoot, "scripts", "release", "Assert-StoreWackRun.ps1"),
                ["WACK_RUN"] = runId,
                ["WACK_UPLOAD"] = uploadSha256
            },
            expectedSuccess: false,
            expectedError: missingParameter);
    }

    [Fact]
    public void Workflow_PinsEveryActionAndPreservesProvenanceChecks()
    {
        var workflow = File.ReadAllText(WorkflowPath);
        var uses = Regex.Matches(
            workflow,
            @"(?m)^\s+uses:\s+(?<action>[^@\s]+)@(?<pin>[^\s]+)",
            RegexOptions.CultureInvariant);
        uses.Should().HaveCount(4);
        uses.Should().OnlyContain(match =>
            match.Groups["pin"].Value.Length == 40 &&
            Regex.IsMatch(match.Groups["pin"].Value, "^[0-9a-f]{40}$"));
        workflow.Should().Contain(
            "actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9");
        workflow.Should().Contain("^[0-9a-fA-F]{40}$");
        workflow.Should().Contain(
            "source_sha must exactly equal the dispatched main SHA.");
        workflow.Should().Contain("--target $env:RELEASE_SOURCE_SHA");
        workflow.Should().Contain(
            "does not equal github.sha");
        workflow.Should().NotContain("refs: ${{ inputs.");
    }

    [Fact]
    public void Workflow_BoundsPostMutationVisibilityRetries()
    {
        var workflow = File.ReadAllText(WorkflowPath);

        // Five state polls plus upload and download visibility retries.
        Regex.Matches(workflow, @"-WaitSeconds 120").Count.Should().Be(7);
        Regex.Matches(workflow, @"-PollIntervalSeconds 5").Count.Should().Be(7);
        Regex.Matches(
                workflow,
                @"Invoke-GhReleaseWithVisibilityRetry\.ps1 -Arguments @")
            .Count
            .Should()
            .Be(2);
        Regex.IsMatch(
                workflow,
                @"Invoke-GhReleaseWithVisibilityRetry\.ps1 -Arguments @\(\s*'upload'")
            .Should()
            .BeTrue();
        Regex.IsMatch(
                workflow,
                @"Invoke-GhReleaseWithVisibilityRetry\.ps1 -Arguments @\(\s*'download'")
            .Should()
            .BeTrue();
        workflow.Should().NotContain("--clobber");
    }

    [Fact]
    public void Packer_UsesVersionDerivedVelopackChannel()
    {
        var packer = File.ReadAllText(PackerPath);
        var channelScript = File.ReadAllText(ChannelPath);

        packer.Should().Contain(
            "$channelScript = Join-Path $PSScriptRoot 'Get-WindowsVelopackChannel.ps1'");
        packer.Should().Contain(
            "$channel = & $channelScript `" +
            Environment.NewLine +
            "    -Version $projectVersion `" +
            Environment.NewLine +
            "    -RuntimeIdentifier $RuntimeIdentifier");
        packer.Should().Contain("'--channel'," + Environment.NewLine + "    $channel,");
        channelScript.Should().Contain("[ValidateSet('win-x64', 'win-arm64')]");
        channelScript.Should().Contain("'win-x64'");
        channelScript.Should().Contain("\"$RuntimeIdentifier-preview\"");
        channelScript.Should().Contain("$RuntimeIdentifier");
    }

    [Fact]
    public void Workflow_PacksVerifiesAndUploadsBothArchitectures()
    {
        var workflow = File.ReadAllText(WorkflowPath);

        Regex.Matches(
                workflow,
                @"(?m)^\s+\- name: Pack unsigned Windows release candidates\s*$")
            .Count
            .Should()
            .Be(1);
        workflow.Should().Contain("-RuntimeIdentifier 'win-x64'");
        workflow.Should().Contain("-RuntimeIdentifier 'win-arm64'");
        workflow.Should().Contain("windows-release\\x64");
        workflow.Should().Contain("windows-release\\arm64");
        workflow.Should().Contain("release-verification.win-arm64.json");
        workflow.Should().Contain("MediaMatch.Desktop-win-arm64-Setup.exe");
        workflow.Should().Contain("MediaMatch.Desktop-win-arm64-preview-Setup.exe");
        Regex.Matches(
                workflow,
                @"scripts\\release\\Verify-WindowsRelease\.ps1")
            .Count
            .Should()
            .BeGreaterThanOrEqualTo(2);
        workflow.Should().Contain("foreach ($architecture in @('x64', 'arm64'))");
    }

    [Fact]
    public void PackageManagerPublish_IsStableTagDispatchOnly()
    {
        var workflow = File.ReadAllText(WingetWorkflowPath);

        GetSideEffectWorkflowViolations(workflow).Should().BeEmpty();

        var automaticPublishMutation = workflow.Replace(
            "workflow_dispatch:",
            "release:\n    types: [published]\n  workflow_dispatch:",
            StringComparison.Ordinal);
        GetSideEffectWorkflowViolations(automaticPublishMutation)
            .Should()
            .NotBeEmpty("publishing must never restore automatic side effects");

        var branchCheckoutMutation = workflow.Replace(
            "ref: refs/tags/${{ inputs.release_tag }}",
            "ref: ${{ github.ref }}",
            StringComparison.Ordinal);
        GetSideEffectWorkflowViolations(branchCheckoutMutation)
            .Should()
            .NotBeEmpty("the dispatched branch must never replace the release tag");

        var releaseStateMutation = workflow.Replace(
            "--json isDraft,isPrerelease",
            "--json tagName",
            StringComparison.Ordinal);
        GetSideEffectWorkflowViolations(releaseStateMutation)
            .Should()
            .NotBeEmpty("builds must fail unless the published stable state is checked");
    }

    [Fact]
    public void Workflow_StagesCliFilesAndSignsEveryFileBeforeTheDraftExists()
    {
        var workflow = File.ReadAllText(WorkflowPath);
        GetJobBlock(workflow, "cli").Should()
            .Contain("uses: ./.github/workflows/cli-packages.yml")
            .And.Contain("commit: ${{ github.sha }}");

        var release = GetJobBlock(workflow, "release");
        release.Should().Contain("needs: cli")
            .And.Contain("needs.cli.result == 'success'")
            .And.Contain("id-token: write")
            .And.Contain("attestations: write")
            .And.Contain(@"subject-path: ${{ runner.temp }}\windows-release\release\*");
        var order = new[]
            {
                "Add-CliReleaseAssets.ps1",
                "uses: actions/attest@",
                "gh release create $env:RELEASE_TAG",
                "'download'",
                "Assert-BuildAttestation.ps1"
            }
            .Select(text => release.IndexOf(text, StringComparison.Ordinal))
            .ToArray();
        order.Should().OnlyContain(index => index >= 0).And.BeInAscendingOrder();
    }

    [Fact]
    public void ReleaseUploads_TargetOnlyUnpublishedDrafts()
    {
        var workflows = Directory.GetFiles(Path.GetDirectoryName(WorkflowPath)!, "*.yml");
        // A published release may be immutable, so nothing may add or replace its files.
        workflows.Where(path => Regex.IsMatch(
                File.ReadAllText(path), @"gh release upload|^\s*'upload'\s*$", RegexOptions.Multiline))
            .Select(Path.GetFileName)
            .Should()
            .BeEquivalentTo("nas-build.yml", "release-windows.yml", "store-package.yml");
        workflows.Select(File.ReadAllText).Should().OnlyContain(workflow =>
            !workflow.Contains("--clobber", StringComparison.Ordinal));

        var nas = File.ReadAllText(NasWorkflowPath);
        nas.Should().Contain("if: github.ref == 'refs/heads/main'")
            .And.Contain("ref: ${{ github.sha }}")
            .And.Contain("persist-credentials: false")
            .And.Contain("true,false,$GITHUB_SHA");
        nas.IndexOf("actions/attest@", StringComparison.Ordinal).Should().BePositive()
            .And.BeLessThan(nas.IndexOf("gh release upload", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("workflow", "--target $env:RELEASE_SOURCE_SHA", "")]
    [InlineData("workflow", "--draft `", "")]
    [InlineData(
        "workflow",
        "--draft `",
        "--draft `" + "\n" + "            --prerelease `")]
    [InlineData("workflow", "@prereleaseArguments", "@()")]
    [InlineData(
        "workflow",
        "$expectedPrerelease -ne $versionHasPrereleaseLabel",
        "$expectedPrerelease -eq $versionHasPrereleaseLabel")]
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
        "workflow",
        "-RuntimeIdentifier 'win-arm64'",
        "-RuntimeIdentifier 'win-x64'")]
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
        "draft",
        "if ([bool]$release.prerelease -ne $ExpectedPrerelease)",
        "if ([bool]$release.prerelease -eq $ExpectedPrerelease)")]
    [InlineData(
        "verifier",
        "'NotSigned'",
        "'Valid'")]
    [InlineData(
        "packer",
        "GetVersionInfo($mainAssembly).ProductVersion",
        "GetVersionInfo($mainAssembly).FileVersion")]
    [InlineData(
        "packer",
        "-RuntimeIdentifier $RuntimeIdentifier",
        "-RuntimeIdentifier 'win-x64'")]
    [InlineData(
        "packer",
        "Assert-WindowsPeArchitecture.ps1",
        "Removed-WindowsPeArchitecture.ps1")]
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
        fixture.AssertDraft(
            ReleaseJson(draft: true, id: 9, sha: sha, prerelease: false),
            sha,
            9,
            [],
            expectSuccess: true,
            expectedPrerelease: false);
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
                expectedError: "prerelease flag",
                waitSeconds: 0.25,
                pollIntervalSeconds: 0.01)
            .Should()
            .Be(1);
        fixture.AssertDraft(
                [ReleaseJson(draft: true, id: 9, sha: sha, prerelease: true)],
                sha,
                9,
                [],
                expectSuccess: false,
                expectedError: "prerelease flag",
                expectedPrerelease: false,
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

    [Theory]
    [InlineData("win-x64-preview")]
    [InlineData("win-x64")]
    public void VelopackReferenceGuard_AcceptsVersionSelectedArtifactNames(string channel)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = VelopackFixture.Create(channel);
        try
        {
            Directory.GetFiles(root)
                .Select(Path.GetFileName)
                .Should()
                .BeEquivalentTo(
                    $"MediaMatch.Desktop-{channel}-Setup.exe",
                    $"MediaMatch.Desktop-{channel}-Portable.zip",
                    $"MediaMatch.Desktop-1.0.0-{channel}-full.nupkg",
                    $"assets.{channel}.json",
                    $"releases.{channel}.json",
                    $"RELEASES-{channel}");

            RunPowerShell(
                $"& '{Quote(ReferencesPath)}' -ReleaseDirectory '{Quote(root)}'",
                new Dictionary<string, string?>(),
                expectedSuccess: true);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("releases")]
    [InlineData("RELEASES")]
    public void VelopackReferenceGuard_RejectsMissingReleaseFeedAsset(string feed)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var root = VelopackFixture.Create();
        try
        {
            RunPowerShell(
                $"& '{Quote(ReferencesPath)}' -ReleaseDirectory '{Quote(root)}'",
                new Dictionary<string, string?>(),
                expectedSuccess: true);

            if (feed == "releases")
            {
                VelopackFixture.MutateReleasesFeed(
                    root,
                    "MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg",
                    "Renamed-full.nupkg");
            }
            else
            {
                VelopackFixture.MutateReleasesIndex(
                    root,
                    "MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg",
                    "Renamed-full.nupkg");
            }

            RunPowerShell(
                $"& '{Quote(ReferencesPath)}' -ReleaseDirectory '{Quote(root)}'",
                new Dictionary<string, string?>(),
                expectedSuccess: false,
                expectedError: "missing staged asset");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void WindowsReleaseVerifier_HappyFixtureAndAssetSetTampering()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.Verify(expectedSuccess: true);

        fixture.MutateDownloadedSetupBytes();
        fixture.Verify(expectedSuccess: false, expectedError: "SHA-256 differs");

        fixture.Reset();
        fixture.RemoveDownloadedAsset("MediaMatch.Desktop-win-x64-preview-Setup.exe");
        fixture.Verify(expectedSuccess: false, expectedError: "Missing:");

        fixture.Reset();
        fixture.AddDownloadedAsset("Unexpected.exe");
        fixture.Verify(expectedSuccess: false, expectedError: "unexpected");
    }

    [Fact]
    public void WindowsReleaseVerifier_DoesNotWriteAmbientGitHubStepSummary()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var summaryPath = Path.Combine(
            Path.GetTempPath(),
            $"mediamatch-summary-{Guid.NewGuid():N}");
        File.WriteAllText(summaryPath, string.Empty);
        try
        {
            using var fixture = new WindowsReleaseFixture();
            fixture.Verify(expectedSuccess: true, githubStepSummary: summaryPath);

            File.ReadAllText(summaryPath).Should().BeEmpty();
        }
        finally
        {
            File.Delete(summaryPath);
        }
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsWrongChecksumHash()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateChecksum("wrong");
        fixture.Verify(expectedSuccess: false, expectedError: "does not match");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsMissingChecksumEntry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateChecksum("missing");
        fixture.Verify(expectedSuccess: false, expectedError: "does not cover");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsDuplicateChecksumEntry()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateChecksum("duplicate");
        fixture.Verify(expectedSuccess: false, expectedError: "duplicate entry");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsWrongSourceSha()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateVerificationIdentity("source");
        fixture.Verify(expectedSuccess: false, expectedError: "does not equal");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsWrongVersion()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateVerificationIdentity("version");
        fixture.Verify(expectedSuccess: false, expectedError: "does not equal");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsWrongAuthenticodeStatus()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateVerificationIdentity("authenticode");
        fixture.Verify(expectedSuccess: false, expectedError: "NotSigned");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsWrongInnerProductVersion()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateVerificationIdentity("inner-version");
        fixture.Verify(expectedSuccess: false, expectedError: "ProductVersion");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsLiveSignedSetup()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateSetupToSignedSystemBinary();
        fixture.Verify(expectedSuccess: false, expectedError: "Authenticode status");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsUnexpectedNupkgPayloadFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateNupkgPayload("unexpected-file");
        fixture.Verify(expectedSuccess: false, expectedError: "nupkg payload file list differs");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsNupkgPayloadHashMismatch()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateNupkgPayload("payload-hash");
        fixture.Verify(expectedSuccess: false, expectedError: "Nupkg payload");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsMissingSqVersionChannel()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.RemoveNupkgChannel();
        fixture.Verify(
            expectedSuccess: false,
            expectedError: "missing the required package/metadata/channel element");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsUnexpectedPackageOnlyFileSet()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutatePayloadManifest("package-only");
        fixture.Verify(expectedSuccess: false, expectedError: "unexpected Velopack-added file set");
    }

    [Fact]
    public void WindowsReleaseVerifier_RejectsWrongLiveInnerAssemblyProductVersion()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new WindowsReleaseFixture();
        fixture.MutateNupkgInnerAssembly();
        fixture.Verify(
            expectedSuccess: false,
            expectedError: "Nupkg MediaMatch.App.dll ProductVersion");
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

        Require(GetJobNames(workflow).SequenceEqual(["cli", "release"]), "single release job");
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
            workflow.Contains("@prereleaseArguments", StringComparison.Ordinal) &&
            !GetWorkflowReleaseCreateCommand(workflow).Contains(
                "--prerelease",
                StringComparison.Ordinal) &&
            workflow.Contains(
                "$prereleaseArguments += '--prerelease'",
                StringComparison.Ordinal) &&
            !workflow.Contains("gh release delete", StringComparison.Ordinal) &&
            !workflow.Contains("gh release edit", StringComparison.Ordinal) &&
            !workflow.Contains("--clobber", StringComparison.Ordinal),
            "private draft-only creation");
        Require(Regex.Matches(
                workflow, @"if: \$\{\{ inputs\.create_draft \}\}").Count == 5,
            "draft creation gates");
        Require(!workflow.Contains("upload-artifact", StringComparison.Ordinal) &&
                Regex.Matches(workflow, "download-artifact").Count == 1,
            "artifact transfer");
        Require(Regex.Matches(workflow, @"(?m)^      contents: write\s*$").Count == 1,
            "single write permission");
        Require(workflow.Contains(
            "actions/setup-dotnet@67a3573c9a986a3f9c594539f4ab511d57bb3ce9",
            StringComparison.Ordinal), "setup-dotnet pin");
        Require(workflow.Contains(
                "-RuntimeIdentifier 'win-x64'",
                StringComparison.Ordinal) &&
            workflow.Contains(
                "-RuntimeIdentifier 'win-arm64'",
                StringComparison.Ordinal) &&
            workflow.Contains(
                "MediaMatch.Desktop-win-arm64-Setup.exe",
                StringComparison.Ordinal) &&
            workflow.Contains(
                "MediaMatch.Desktop-win-arm64-preview-Setup.exe",
                StringComparison.Ordinal) &&
            workflow.Contains(
                "release-verification.win-arm64.json",
                StringComparison.Ordinal),
            "dual-architecture release assets");
        Require(Regex.Matches(
                workflow, @"(?m)^\s+uses:\s+[^@\s]+@[0-9a-f]{40}\s")
            .Count == Regex.Matches(workflow, @"(?m)^\s+uses:\s+(?!\./)").Count,
            "all action pins");
        Require(state.Contains("--paginate --slurp", StringComparison.Ordinal) &&
                state.Contains("$exitCode -ne 0", StringComparison.Ordinal) &&
                !state.Contains("2>$null", StringComparison.Ordinal),
            "release listing");
        Require(absent.Contains(
            "throw \"A $($state.state) release", StringComparison.Ordinal) &&
            absent.Contains("ls-remote --tags", StringComparison.Ordinal),
            "collision and tag guards");
        Require(workflow.Contains(
            "$versionPattern = '^(0|[1-9][0-9]*)",
            StringComparison.Ordinal) &&
            workflow.Contains(
                "$versionMatch = [regex]::Match($version, $versionPattern)",
                StringComparison.Ordinal) &&
            workflow.Contains(
                "$versionHasPrereleaseLabel = " +
                "$versionMatch.Groups['prerelease'].Success",
                StringComparison.Ordinal) &&
            workflow.Contains(
                "$expectedPrerelease -ne $versionHasPrereleaseLabel",
                StringComparison.Ordinal) &&
            Regex.Matches(
                workflow,
                @"-ExpectedPrerelease \$expectedPrerelease").Count == 5,
            "version and release prerelease state");
        Require(draft.Contains(
            "if ($state.state -ne 'draft')", StringComparison.Ordinal) &&
            draft.Contains("if ([bool]$release.prerelease -ne $ExpectedPrerelease)",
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
                StringComparison.Ordinal) &&
            verifier.Contains("Assert-WindowsPeArchitecture.ps1",
                StringComparison.Ordinal),
            "verifier payload and signature");
        Require(packer.Contains(
            "GetVersionInfo($mainAssembly).ProductVersion", StringComparison.Ordinal) &&
            packer.Contains("Assert-VelopackAssetReferences.ps1",
                StringComparison.Ordinal) &&
            packer.Contains(
                "-RuntimeIdentifier $RuntimeIdentifier",
                StringComparison.Ordinal) &&
            packer.Contains(
                "Assert-WindowsPeArchitecture.ps1",
                StringComparison.Ordinal),
            "pack product version, manifests, and architecture");
        return violations.ToArray();
    }

    private static string[] GetSideEffectWorkflowViolations(string workflow)
    {
        var violations = new List<string>();
        var beforeJobs = workflow[..workflow.IndexOf("\njobs:", StringComparison.Ordinal)];
        if (!beforeJobs.Contains("workflow_dispatch:", StringComparison.Ordinal) ||
            !beforeJobs.Contains("release_tag:", StringComparison.Ordinal))
        {
            violations.Add("manual release tag dispatch");
        }
        if (beforeJobs.Contains("release:", StringComparison.Ordinal) ||
            workflow.Contains("github.event.release", StringComparison.Ordinal))
        {
            violations.Add("automatic release event");
        }
        if (!workflow.Contains("RELEASE_TAG", StringComparison.Ordinal) ||
            !workflow.Contains(
                "^v(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)$",
                StringComparison.Ordinal))
        {
            violations.Add("label-less stable tag guard");
        }

        var validationIndex = workflow.IndexOf(
            "Validate stable release tag",
            StringComparison.Ordinal);
        var checkoutIndex = workflow.IndexOf(
            "ref: refs/tags/${{ inputs.release_tag }}",
            StringComparison.Ordinal);
        var releaseStateIndex = workflow.IndexOf(
            "gh release view",
            StringComparison.Ordinal);
        var buildIndex = workflow.IndexOf("Setup .NET", StringComparison.Ordinal);
        if (validationIndex < 0 ||
            checkoutIndex <= validationIndex ||
            releaseStateIndex <= checkoutIndex ||
            buildIndex <= releaseStateIndex)
        {
            violations.Add("validated tag checkout and release-state ordering");
        }
        if (!workflow.Contains(
                "ref: refs/tags/${{ inputs.release_tag }}",
                StringComparison.Ordinal) ||
            !workflow.Contains("persist-credentials: false", StringComparison.Ordinal) ||
            !workflow.Contains("--json isDraft,isPrerelease", StringComparison.Ordinal) ||
            !workflow.Contains("false,false", StringComparison.Ordinal))
        {
            violations.Add("release tag provenance and published stable state");
        }

        var runBlocks = Regex.Matches(
            workflow,
            @"(?m)^        run: \|[ \t]*$\n(?<run>(?:^[ \t]{10}.*(?:\n|$))*)",
            RegexOptions.CultureInvariant);
        if (runBlocks.Any(match =>
                match.Groups["run"].Value.Contains("${{ inputs.", StringComparison.Ordinal)))
        {
            violations.Add("input interpolation inside script text");
        }

        return violations.ToArray();
    }

    private static string GetWorkflowReleaseCreateCommand(string workflow)
    {
        var start = workflow.IndexOf(
            "gh release create $env:RELEASE_TAG",
            StringComparison.Ordinal);
        if (start < 0)
        {
            return string.Empty;
        }

        var end = workflow.IndexOf("--notes-file", start, StringComparison.Ordinal);
        return end < start ? workflow[start..] : workflow[start..end];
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
        var profileRoot = Path.Combine(
            Path.GetTempPath(),
            "MediaMatch-tests");
        var settingsDirectory = Path.Combine(profileRoot, "settings");
        var logDirectory = Path.Combine(profileRoot, "logs");
        Directory.CreateDirectory(settingsDirectory);
        Directory.CreateDirectory(logDirectory);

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
        start.Environment["MEDIAMATCH_SETTINGS_DIR"] = settingsDirectory;
        start.Environment["MEDIAMATCH_LOG_DIR"] = logDirectory;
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

    private static class VelopackFixture
    {
        public static string Create(string channel = "win-x64-preview")
        {
            var root = Path.Combine(
                Path.GetTempPath(),
                $"mediamatch-velopack-fixture-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            foreach (var name in new[]
                     {
                         $"MediaMatch.Desktop-{channel}-Setup.exe",
                         $"MediaMatch.Desktop-{channel}-Portable.zip",
                         $"MediaMatch.Desktop-1.0.0-{channel}-full.nupkg"
                     })
            {
                File.WriteAllText(Path.Combine(root, name), name);
            }
            File.WriteAllText(
                Path.Combine(root, $"assets.{channel}.json"),
                $$"""
                [
                  {"RelativeFileName":"MediaMatch.Desktop-{{channel}}-Setup.exe","Type":"Installer"},
                  {"RelativeFileName":"MediaMatch.Desktop-1.0.0-{{channel}}-full.nupkg","Type":"Full"},
                  {"RelativeFileName":"MediaMatch.Desktop-{{channel}}-Portable.zip","Type":"Portable"}
                ]
                """);
            File.WriteAllText(
                Path.Combine(root, $"releases.{channel}.json"),
                $$"""
                {"Assets":[{"FileName":"MediaMatch.Desktop-1.0.0-{{channel}}-full.nupkg"}]}
                """);
            File.WriteAllText(
                Path.Combine(root, $"RELEASES-{channel}"),
                new string('a', 40) +
                $" MediaMatch.Desktop-1.0.0-{channel}-full.nupkg 1");
            return root;
        }

        public static void MutateReleasesFeed(
            string root,
            string original,
            string replacement)
        {
            var path = Directory.EnumerateFiles(root, "releases.*.json").Single();
            File.WriteAllText(
                path,
                File.ReadAllText(path).Replace(original, replacement, StringComparison.Ordinal));
        }

        public static void MutateReleasesIndex(
            string root,
            string original,
            string replacement)
        {
            var path = Directory.EnumerateFiles(root, "RELEASES-*").Single();
            File.WriteAllText(
                path,
                File.ReadAllText(path).Replace(original, replacement, StringComparison.Ordinal));
        }
    }

    private sealed class WindowsReleaseFixture : IDisposable
    {
        private readonly string _root =
            Path.Combine(Path.GetTempPath(), $"mediamatch-release-fixture-{Guid.NewGuid():N}");
        private readonly string _expected;
        private readonly string _downloaded;
        private readonly string _version;
        private readonly string _sourceSha;

        public WindowsReleaseFixture()
        {
            _expected = Path.Combine(_root, "expected");
            _downloaded = Path.Combine(_root, "downloaded");
            var productVersion = FileVersionInfo
                .GetVersionInfo(typeof(WindowsReleaseWorkflowTests).Assembly.Location)
                .ProductVersion ?? string.Empty;
            var separator = productVersion.LastIndexOf('+');
            separator.Should().BeGreaterThan(0);
            _version = productVersion[..separator];
            _sourceSha = productVersion[(separator + 1)..];
            _sourceSha.Should().MatchRegex("^[0-9a-fA-F]{40}$");
            Directory.CreateDirectory(_expected);
            Directory.CreateDirectory(_downloaded);
            CreateFixture();
        }

        public void Verify(
            bool expectedSuccess,
            string? expectedError = null,
            string? githubStepSummary = null)
        {
            var command =
                $"& '{Quote(VerifierPath)}' " +
                $"-ExpectedDirectory '{Quote(_expected)}' " +
                $"-DownloadedDirectory '{Quote(_downloaded)}' " +
                $"-SourceSha '{_sourceSha}' -Version '{_version}' -SummaryPath ''";
            var environment = new Dictionary<string, string?>();
            if (githubStepSummary is not null)
            {
                environment["GITHUB_STEP_SUMMARY"] = githubStepSummary;
            }
            RunPowerShell(
                command,
                environment,
                expectedSuccess,
                expectedError);
        }

        public void Reset()
        {
            Directory.Delete(_downloaded, true);
            CopyDirectory(_expected, _downloaded);
        }

        public void MutateDownloadedSetupBytes()
        {
            var path = Path.Combine(
                _downloaded,
                "MediaMatch.Desktop-win-x64-preview-Setup.exe");
            File.WriteAllBytes(path, [0x00, 0x01, 0x02, 0x03]);
        }

        public void RemoveDownloadedAsset(string name) =>
            File.Delete(Path.Combine(_downloaded, name));

        public void AddDownloadedAsset(string name) =>
            File.WriteAllText(Path.Combine(_downloaded, name), "unexpected");

        public void MutateChecksum(string mutation)
        {
            foreach (var directory in new[] { _expected, _downloaded })
            {
                var path = Path.Combine(directory, "SHA256SUMS.txt");
                var setupName = "MediaMatch.Desktop-win-x64-preview-Setup.exe";
                var lines = File.ReadAllLines(path).ToList();
                if (mutation == "wrong")
                {
                    var index = lines.FindIndex(line =>
                        line.EndsWith($"  {setupName}", StringComparison.Ordinal));
                    lines[index] = new string('b', 64) + $"  {setupName}";
                }
                else if (mutation == "missing")
                {
                    lines.RemoveAll(line =>
                        line.EndsWith($"  {setupName}", StringComparison.Ordinal));
                }
                else
                {
                    var line = lines.First(item =>
                        item.EndsWith($"  {setupName}", StringComparison.Ordinal));
                    lines.Add(line);
                }
                File.WriteAllLines(path, lines);

                var checksumInfo = new FileInfo(path);
                var verificationPath = Path.Combine(directory, "release-verification.json");
                var verification = JsonNode.Parse(File.ReadAllText(verificationPath))!.AsObject();
                var files = verification["files"]!.AsArray();
                var checksumRecord = files
                    .Select(item => item!.AsObject())
                    .Single(item => (string?)item["name"] == "SHA256SUMS.txt");
                checksumRecord["sha256"] =
                    Sha256(File.ReadAllBytes(path));
                checksumRecord["size"] = checksumInfo.Length;
                File.WriteAllText(verificationPath, verification.ToJsonString());
            }
        }

        public void MutateVerificationIdentity(string mutation)
        {
            foreach (var directory in new[] { _expected, _downloaded })
            {
                var path = Path.Combine(directory, "release-verification.json");
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                if (mutation == "source")
                {
                    root["sourceSha"] = new string('b', 40);
                }
                else if (mutation == "version")
                {
                    root["version"] = "9.9.9";
                }
                else if (mutation == "authenticode")
                {
                    root["authenticode"]!.AsObject()["status"] = "Valid";
                }
                else
                {
                    root["innerAssembly"]!.AsObject()["productVersion"] =
                        "9.9.9+bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
                }
                File.WriteAllText(path, root.ToJsonString());
            }
        }

        public void MutateSetupToSignedSystemBinary()
        {
            var systemBinary = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "cmd.exe");
            File.Exists(systemBinary).Should().BeTrue(
                "Windows release tests require a signed system binary fixture");
            foreach (var directory in new[] { _expected, _downloaded })
            {
                var setupPath = Path.Combine(
                    directory,
                    "MediaMatch.Desktop-win-x64-preview-Setup.exe");
                File.Copy(systemBinary, setupPath, true);
            }
            var signature = ProcessSignatureStatus(
                Path.Combine(_expected, "MediaMatch.Desktop-win-x64-preview-Setup.exe"));
            signature.Should().Be(
                "Valid",
                "the live Authenticode fixture must not pass an unsigned or unknown status");
            RefreshReleaseMetadata();
        }

        private static string ProcessSignatureStatus(string path)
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
            start.ArgumentList.Add(
                "$signature = Get-AuthenticodeSignature -LiteralPath " +
                $"'{path.Replace("'", "''")}'; Write-Output $signature.Status");

            using var process = Process.Start(start) ??
                throw new InvalidOperationException("Unable to start pwsh.");
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit();
            process.ExitCode.Should().Be(
                0,
                "stdout: {0}\nstderr: {1}",
                stdout,
                stderr);
            return stdout.Trim();
        }

        public void MutateNupkgPayload(string mutation)
        {
            foreach (var directory in new[] { _expected, _downloaded })
            {
                var fullName = "MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg";
                var packagePath = Path.Combine(directory, fullName);
                using var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update);
                if (mutation == "unexpected-file")
                {
                    archive.CreateEntry("lib/app/UnexpectedPayload.dll");
                }
                else
                {
                    var entry = archive.GetEntry("lib/app/MediaMatch.Desktop.exe");
                    entry.Should().NotBeNull();
                    entry!.Delete();
                    var replacement = archive.CreateEntry("lib/app/MediaMatch.Desktop.exe");
                    using var stream = replacement.Open();
                    stream.Write([0xFF, 0xFE, 0xFD]);
                }
            }
            RefreshReleaseMetadata();
        }

        public void RemoveNupkgChannel()
        {
            foreach (var directory in new[] { _expected, _downloaded })
            {
                var fullName = "MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg";
                var packagePath = Path.Combine(directory, fullName);
                byte[] sqVersionBytes;
                using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update))
                {
                    var entry = archive.GetEntry("lib/app/sq.version");
                    entry.Should().NotBeNull();
                    entry!.Delete();
                    var replacement = archive.CreateEntry("lib/app/sq.version");
                    sqVersionBytes = System.Text.Encoding.UTF8.GetBytes(
                        "<package><metadata><version>1.0.0</version></metadata></package>");
                    using var stream = replacement.Open();
                    stream.Write(sqVersionBytes);
                }

                var verificationPath = Path.Combine(directory, "release-verification.json");
                var root = JsonNode.Parse(File.ReadAllText(verificationPath))!.AsObject();
                var record = root["payloadFiles"]!
                    .AsArray()
                    .Select(item => item!.AsObject())
                    .Single(item => (string?)item["path"] == "sq.version");
                record["sha256"] = Sha256(sqVersionBytes);
                record["size"] = sqVersionBytes.Length;
                File.WriteAllText(verificationPath, root.ToJsonString());
            }
            RefreshReleaseMetadata();
        }

        public void MutatePayloadManifest(string mutation)
        {
            foreach (var directory in new[] { _expected, _downloaded })
            {
                var path = Path.Combine(directory, "release-verification.json");
                var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
                if (mutation == "package-only")
                {
                    root["packaging"]!.AsObject()["packageOnlyFiles"] =
                        new JsonArray(
                            "Media Match_ExecutionStub.exe",
                            "sq.version",
                            "Squirrel.exe",
                            "UnexpectedVelopack.dll");
                }
                File.WriteAllText(path, root.ToJsonString());
            }
            RefreshReleaseMetadata();
        }

        public void MutateNupkgInnerAssembly()
        {
            var systemBinary = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "cmd.exe");
            File.Exists(systemBinary).Should().BeTrue(
                "Windows release tests require a signed system binary fixture");
            var systemBytes = File.ReadAllBytes(systemBinary);

            foreach (var directory in new[] { _expected, _downloaded })
            {
                var fullName = "MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg";
                var packagePath = Path.Combine(directory, fullName);
                using (var archive = ZipFile.Open(packagePath, ZipArchiveMode.Update))
                {
                    var entry = archive.GetEntry("lib/app/MediaMatch.App.dll");
                    entry.Should().NotBeNull();
                    entry!.Delete();
                    var replacement = archive.CreateEntry("lib/app/MediaMatch.App.dll");
                    using var stream = replacement.Open();
                    stream.Write(systemBytes);
                }

                var verificationPath = Path.Combine(directory, "release-verification.json");
                var root = JsonNode.Parse(File.ReadAllText(verificationPath))!.AsObject();
                foreach (var record in root["publishFiles"]!.AsArray())
                {
                    var item = record!.AsObject();
                    if ((string?)item["path"] == "MediaMatch.App.dll")
                    {
                        item["sha256"] = Sha256(systemBytes);
                        item["size"] = systemBytes.Length;
                    }
                }
                foreach (var record in root["payloadFiles"]!.AsArray())
                {
                    var item = record!.AsObject();
                    if ((string?)item["path"] == "MediaMatch.App.dll")
                    {
                        item["sha256"] = Sha256(systemBytes);
                        item["size"] = systemBytes.Length;
                    }
                }
                File.WriteAllText(verificationPath, root.ToJsonString());
            }
            RefreshReleaseMetadata();
        }

        public void Dispose() => Directory.Delete(_root, true);

        private void CreateFixture()
        {
            var setupName = "MediaMatch.Desktop-win-x64-preview-Setup.exe";
            var portableName = "MediaMatch.Desktop-win-x64-preview-Portable.zip";
            var fullName = "MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg";
            var assetsName = "assets.win-x64-preview.json";
            var releasesName = "releases.win-x64-preview.json";
            var releasesIndexName = "RELEASES-win-x64-preview";

            var appDllBytes = File.ReadAllBytes(
                typeof(WindowsReleaseWorkflowTests).Assembly.Location);
            File.WriteAllBytes(Path.Combine(_expected, setupName), appDllBytes);
            File.WriteAllText(Path.Combine(_expected, portableName), "fixture portable");

            var appExeBytes = new byte[] { 0x4D, 0x5A, 0x00 };
            var fullPackage = Path.Combine(_expected, fullName);
            using (var archive = ZipFile.Open(fullPackage, ZipArchiveMode.Create))
            {
                var appDll = archive.CreateEntry("lib/app/MediaMatch.App.dll");
                using (var appDllStream = appDll.Open())
                {
                    appDllStream.Write(appDllBytes);
                }

                var appExe = archive.CreateEntry("lib/app/MediaMatch.Desktop.exe");
                using (var appExeStream = appExe.Open())
                {
                    appExeStream.Write(appExeBytes);
                }

                foreach (var packageOnlyName in new[]
                         {
                             "Media Match_ExecutionStub.exe",
                             "sq.version",
                             "Squirrel.exe"
                         })
                {
                    var entry = archive.CreateEntry(
                        "lib/app/" + packageOnlyName);
                    using var stream = entry.Open();
                    if (packageOnlyName == "sq.version")
                    {
                        var channel = _version.Contains('-', StringComparison.Ordinal)
                            ? "win-x64-preview"
                            : "win-x64";
                        stream.Write(System.Text.Encoding.UTF8.GetBytes(
                            $"<package><metadata><version>{_version}</version>" +
                            $"<channel>{channel}</channel></metadata></package>"));
                    }
                    else
                    {
                        stream.WriteByte((byte)'x');
                    }
                }
            }

            File.WriteAllText(
                Path.Combine(_expected, assetsName),
                """
                [
                  {"RelativeFileName":"MediaMatch.Desktop-win-x64-preview-Setup.exe","Type":"Installer"},
                  {"RelativeFileName":"MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg","Type":"Full"},
                  {"RelativeFileName":"MediaMatch.Desktop-win-x64-preview-Portable.zip","Type":"Portable"}
                ]
                """);
            File.WriteAllText(
                Path.Combine(_expected, releasesName),
                """
                {"Assets":[{"FileName":"MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg"}]}
                """);
            File.WriteAllText(
                Path.Combine(_expected, releasesIndexName),
                new string('a', 40) +
                " MediaMatch.Desktop-1.0.0-win-x64-preview-full.nupkg 1");

            var publishFiles = new object[]
            {
                new
                {
                    path = "MediaMatch.App.dll",
                    sha256 = Sha256(appDllBytes),
                    size = appDllBytes.Length
                },
                new
                {
                    path = "MediaMatch.Desktop.exe",
                    sha256 = Sha256(appExeBytes),
                    size = appExeBytes.Length
                }
            };
            var payloadFiles = publishFiles.Concat(new object[]
            {
                new
                {
                    path = "Media Match_ExecutionStub.exe",
                    sha256 = Sha256("x"),
                    size = 1
                },
                new
                {
                    path = "sq.version",
                    sha256 = Sha256(
                        $"<package><metadata><version>{_version}</version>" +
                        $"<channel>{(_version.Contains('-', StringComparison.Ordinal)
                            ? "win-x64-preview"
                            : "win-x64")}</channel></metadata></package>"),
                    size = System.Text.Encoding.UTF8.GetByteCount(
                        $"<package><metadata><version>{_version}</version>" +
                        $"<channel>{(_version.Contains('-', StringComparison.Ordinal)
                            ? "win-x64-preview"
                            : "win-x64")}</channel></metadata></package>")
                },
                new
                {
                    path = "Squirrel.exe",
                    sha256 = Sha256("x"),
                    size = 1
                }
            }).ToArray();
            var assetNames = new[]
            {
                setupName,
                portableName,
                fullName,
                assetsName,
                releasesName,
                releasesIndexName,
                "SHA256SUMS.txt"
            };
            var checksumLines = assetNames
                .Where(name => name != "SHA256SUMS.txt")
                .Select(name =>
                    $"{Sha256(File.ReadAllBytes(Path.Combine(_expected, name)))}  {name}");
            File.WriteAllText(
                Path.Combine(_expected, "SHA256SUMS.txt"),
                string.Join(Environment.NewLine, checksumLines) + Environment.NewLine);

            var verificationFiles = assetNames
                .Select(name => new
                {
                    name,
                    sha256 = Sha256(File.ReadAllBytes(Path.Combine(_expected, name))),
                    size = new FileInfo(Path.Combine(_expected, name)).Length
                })
                .ToArray();
            var verification = new
            {
                schemaVersion = 1,
                sourceSha = _sourceSha,
                version = _version,
                authenticode = new
                {
                    status = "NotSigned",
                    file = setupName
                },
                innerAssembly = new
                {
                    productVersion = $"{_version}+{_sourceSha}"
                },
                packaging = new
                {
                    packageOnlyFiles = new[]
                    {
                        "Media Match_ExecutionStub.exe",
                        "sq.version",
                        "Squirrel.exe"
                    },
                    excludedPublishFiles = Array.Empty<string>()
                },
                publishFiles,
                payloadFiles,
                files = verificationFiles
            };
            File.WriteAllText(
                Path.Combine(_expected, "release-verification.json"),
                JsonSerializer.Serialize(verification));

            CopyDirectory(_expected, _downloaded);
        }

        private static string Sha256(string value) =>
            Sha256(System.Text.Encoding.UTF8.GetBytes(value));

        private static string Sha256(byte[] bytes)
        {
            var hash = System.Security.Cryptography.SHA256.HashData(bytes);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private void RefreshReleaseMetadata()
        {
            foreach (var directory in new[] { _expected, _downloaded })
            {
                var verificationPath = Path.Combine(directory, "release-verification.json");
                var checksumPath = Path.Combine(directory, "SHA256SUMS.txt");
                var checksumLines = Directory
                    .EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                    .Select(path => Path.GetFileName(path))
                    .Where(name => name != "release-verification.json" &&
                                   name != "SHA256SUMS.txt")
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .Select(name =>
                        $"{Sha256(File.ReadAllBytes(Path.Combine(directory, name)))}  {name}");
                File.WriteAllText(
                    checksumPath,
                    string.Join(Environment.NewLine, checksumLines) +
                        Environment.NewLine);

                var root = JsonNode.Parse(File.ReadAllText(verificationPath))!.AsObject();
                var fileRecords = new JsonArray();
                foreach (var name in Directory
                             .EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly)
                             .Select(path => Path.GetFileName(path))
                             .Where(name => name != "release-verification.json")
                             .OrderBy(name => name, StringComparer.Ordinal))
                {
                    var path = Path.Combine(directory, name);
                    fileRecords.Add(new JsonObject
                    {
                        ["name"] = name,
                        ["sha256"] = Sha256(File.ReadAllBytes(path)),
                        ["size"] = new FileInfo(path).Length
                    });
                }
                root["files"] = fileRecords;
                File.WriteAllText(verificationPath, root.ToJsonString());
            }
        }

        private static void CopyDirectory(string source, string destination)
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                var target = Path.Combine(destination, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, true);
            }
        }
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
            bool expectedPrerelease = true,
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
                expectedPrerelease,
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
            bool expectedPrerelease = true,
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
                $"-ExpectedPrerelease ${expectedPrerelease.ToString().ToLowerInvariant()} " +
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
