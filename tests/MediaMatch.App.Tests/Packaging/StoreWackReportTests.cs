using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;

namespace MediaMatch.App.Tests.Packaging;

public sealed class StoreWackReportTests : IDisposable
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private const string PackageName = "MightyB.MediaMatchFixture";
    private const string DisplayName = "Media Match";
    private const string Publisher = "CN=12345678-1234-1234-1234-1234567890ab";
    private const string PublisherDisplayName = "MediaMatch Fixture Publisher";
    private const string Version = "1.2.3.0";

    // The results every Store build has had since 1.0.0.0, as scripts/release/store-wack-baseline.json accepts them.
    private static readonly WackTest[] KnownResults =
    [
        new("31", "App manifest", "FALSE", "PASS"),
        new("88", "Blocked executables", "TRUE", "FAIL"),
        new("92", "DPIAwarenessValidation", "FALSE", "WARNING")
    ];

    private readonly string _fixtureDirectory = Path.Combine(
        Path.GetTempPath(), $"MediaMatch WACK report tests {Guid.NewGuid():N}");

    public StoreWackReportTests() => Directory.CreateDirectory(_fixtureDirectory);

    public void Dispose() => Directory.Delete(_fixtureDirectory, recursive: true);

    [Fact]
    public async Task WackReportSummary_NotAWackReport_FailsClosed()
    {
        var report = await WriteReportAsync("<Report><Result>changed</Result></Report>");

        var result = await RunWackReportAsync(report, "x64", HashFile(report), createEvidence: true);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("WACK REPORT element");
    }

    [Fact]
    public async Task WackReportSummary_FailedXmlCannotBeOverriddenByPassingJson()
    {
        var report = await WriteReportAsync(CreateWackReport("x64", "FAIL"));

        var parsed = await RunWackReportAsync(report, "x64", HashFile(report), createEvidence: true);
        parsed.ExitCode.Should().Be(0, parsed.Output);
        parsed.Output.Should().Contain("\"Passing\":false");
        parsed.Output.Should().Contain("\"Result\":\"FAIL\"");

        var claimedPass = await RunWackReportAsync(
            report,
            "x64",
            HashFile(report),
            createEvidence: false,
            checksJson: JsonSerializer.Serialize(new[]
            {
                new CheckEvidence
                {
                    Index = "1",
                    Name = "Package scan",
                    Description = "Package scan",
                    Optional = "",
                    Result = "PASS",
                    ExecutionTime = "00h:00m:01s.00ms",
                    Messages = []
                }
            }),
            findingsJson: "[]");
        claimedPass.ExitCode.Should().NotBe(0);
        claimedPass.Output.Should().Contain("does not exactly match the checks");
    }

    [Fact]
    public async Task WackReportSummary_UnrelatedPackageArchitectureFailsClosed()
    {
        var report = await WriteReportAsync(CreateWackReport("x64", "PASS"));

        var result = await RunWackReportAsync(
            report, "arm64", HashFile(report), createEvidence: true, packageArchitecture: "x64");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("package manifest identity");
    }

    [Fact]
    public async Task WackReportSummary_UnrelatedDisplayNameFailsClosed()
    {
        var report = await WriteReportAsync(
            CreateWackReport("x64", "PASS").Replace(DisplayName, "Unrelated App", StringComparison.Ordinal));

        var result = await RunWackReportAsync(report, "x64", HashFile(report), createEvidence: true);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("package manifest identity");
    }

    [Fact]
    public async Task WackReportSummary_UsesPackageIdentityAndTreatsToolsetArchitectureAsMetadata()
    {
        var report = await WriteReportAsync(CreateWackReport("x64", "PASS", toolsetArchitecture: "arm64"));

        var result = await RunWackReportAsync(report, "x64", HashFile(report), createEvidence: true);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("\"ToolsetArchitecture\":\"arm64\"");
        result.Output.Should().Contain("\"ReportVersion\":\"WACK_FIXTURE_3\"");
        result.Output.Should().Contain($"\"PackageName\":\"{PackageName}\"");
        result.Output.Should().Contain($"\"PackageVersion\":\"{Version}\"");
    }

    [Fact]
    public async Task WackReportSummary_PartialRunFailsClosed()
    {
        var report = await WriteReportAsync(CreateWackReport("x64", "PASS", partialRun: "TRUE"));

        var result = await RunWackReportAsync(report, "x64", HashFile(report), createEvidence: true);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("partial");
    }

    [Fact]
    public async Task WackReportSummary_TamperedHashFailsClosed()
    {
        var report = await WriteReportAsync(CreateWackReport("x64", "PASS"));

        var result = await RunWackReportAsync(report, "x64", new string('0', 64), createEvidence: true);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("report hash does not match");
    }

    [Fact]
    public async Task Baseline_OnlyKnownResults_Passes()
    {
        var summary = await SummarizeAsync(CreateWackReport("arm64", "WARNING", tests: KnownResults), "arm64");

        var result = await RunBaselineAsync(summary);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("Known: [FAIL] 88 Blocked executables (optional: TRUE)")
            .And.Contain("Known: [WARNING] 92 DPIAwarenessValidation (optional: FALSE)")
            .And.Contain("Known: overall result WARNING")
            .And.Contain("only known findings");
    }

    [Theory]
    [InlineData("31", "App manifest", "FALSE", "FAIL", "FAIL")]
    [InlineData("88", "Blocked executables", "FALSE", "FAIL", "FAIL")]
    [InlineData("92", "DPIAwarenessValidation", "FALSE", "FAIL", "FAIL")]
    public async Task Baseline_ResultOutsideTheBaseline_Fails(
        string index,
        string name,
        string optional,
        string testResult,
        string overallResult)
    {
        var tests = KnownResults.Where(test => test.Index != index).Append(new WackTest(index, name, optional, testResult));
        var summary = await SummarizeAsync(CreateWackReport("x64", overallResult, tests: tests.ToArray()), "x64");

        var result = await RunBaselineAsync(summary);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain($"**New:** [{testResult}] {index} {name} (optional: {optional})")
            .And.Contain("**New:** overall result FAIL")
            .And.Contain("does not accept");
    }

    private async Task<string> WriteReportAsync(string xml)
    {
        var path = Path.Combine(_fixtureDirectory, $"report-{Guid.NewGuid():N}.xml");
        await File.WriteAllTextAsync(path, xml);
        return path;
    }

    private async Task<string> SummarizeAsync(string xml, string architecture)
    {
        var report = await WriteReportAsync(xml);
        var result = await RunWackReportAsync(report, architecture, HashFile(report), createEvidence: true);
        result.ExitCode.Should().Be(0, result.Output);
        var summary = Path.Combine(_fixtureDirectory, $"summary-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(summary, result.Output);
        return summary;
    }

    private static async Task<(int ExitCode, string Output)> RunBaselineAsync(string summary) =>
        await RunPowerShellFileAsync(
            Path.Combine(RepositoryRoot, "scripts", "release", "Assert-StoreWackBaseline.ps1"),
            "-Summary", summary,
            "-Baseline", Path.Combine(RepositoryRoot, "scripts", "release", "store-wack-baseline.json"));

    private static string CreateWackReport(
        string architecture,
        string result,
        string? toolsetArchitecture = null,
        string partialRun = "FALSE",
        WackTest[]? tests = null)
    {
        toolsetArchitecture ??= architecture;
        tests ??= [new WackTest("1", "Package scan", "", result == "PASS" ? "PASS" : "FAIL")];
        var testElements = string.Join(
            Environment.NewLine,
            tests.Select(test => $"""
                <TEST INDEX="{test.Index}" NAME="{test.Name}" DESCRIPTION="{test.Name}"
                      EXECUTIONTIME="00h:00m:01s.00ms"{(test.Optional.Length == 0 ? "" : $" OPTIONAL=\"{test.Optional}\"")}>
                  <MESSAGES />
                  <RESULT><![CDATA[{test.Result}]]></RESULT>
                </TEST>
                """));
        return $"""
        <REPORT OVERALL_RESULT="{result}" VERSION="WACK_FIXTURE_3"
                TOOLSET_ARCHITECTURE="{toolsetArchitecture}" OS="Fixture OS 11"
                OSVERSION="10.0.99999.0" APP_NAME="{PackageName}"
                APP_VERSION="{Version}" PARTIAL_RUN="{partialRun}"
                ReportGenerationTime="01/02/2026 3:04:05 PM">
          <REQUIREMENTS>
            <REQUIREMENT NUMBER="1" TITLE="Fixture requirement" RATIONALE="Fixture rationale.">
        {testElements}
            </REQUIREMENT>
          </REQUIREMENTS>
          <APPLICATIONS>
            <Installed_Programs>
              <Program Name="{PackageName}" Type="Application" Source="AppxPackage"
                       Publisher="{Publisher}" Version="{Version}">
                <Indicators>
                  <WindowsStoreAppManifestIndicators>
                    <PackageManifest PackageFullName="{PackageName}_{Version}_{architecture}__abcd0123abcd1">
                      <Package>
                        <Identity Name="{PackageName}" Publisher="{Publisher}" Version="{Version}"
                                  ProcessorArchitecture="{architecture}" />
                        <Properties>
                          <DisplayName>{DisplayName}</DisplayName>
                          <PublisherDisplayName>{PublisherDisplayName}</PublisherDisplayName>
                        </Properties>
                      </Package>
                    </PackageManifest>
                  </WindowsStoreAppManifestIndicators>
                </Indicators>
              </Program>
            </Installed_Programs>
          </APPLICATIONS>
        </REPORT>
        """;
    }

    private static string HashFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static async Task<(int ExitCode, string Output)> RunWackReportAsync(
        string reportPath,
        string architecture,
        string expectedHash,
        bool createEvidence,
        string? checksJson = null,
        string? findingsJson = null,
        string? packageArchitecture = null)
    {
        packageArchitecture ??= architecture;
        var arguments = new List<string>
        {
            "-Report", reportPath,
            "-ExpectedArchitecture", architecture,
            "-ExpectedPackageName", PackageName,
            "-ExpectedDisplayName", DisplayName,
            "-ExpectedPublisher", Publisher,
            "-ExpectedPublisherDisplayName", PublisherDisplayName,
            "-ExpectedPackageFullName", $"{PackageName}_{Version}_{packageArchitecture}__abcd0123abcd1",
            "-ExpectedVersion", Version,
            "-ExpectedSha256", expectedHash
        };
        if (createEvidence)
        {
            arguments.Add("-CreateEvidenceFromReport");
        }
        else
        {
            arguments.AddRange(["-EvidenceChecksJson", checksJson!, "-EvidenceFindingsJson", findingsJson!]);
        }
        return await RunPowerShellFileAsync(
            Path.Combine(RepositoryRoot, "scripts", "release", "Test-StoreWackReport.ps1"),
            arguments.ToArray());
    }

    private static async Task<(int ExitCode, string Output)> RunPowerShellFileAsync(
        string scriptPath,
        params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "-NoProfile", "-NonInteractive", "-File", scriptPath
                 }.Concat(arguments))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("pwsh did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        return (process.ExitCode, await stdout + await stderr);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")) &&
                Directory.Exists(Path.Combine(directory.FullName, "scripts", "release")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the MediaMatch repository root.");
    }

    private sealed record WackTest(string Index, string Name, string Optional, string Result);

    private sealed class CheckEvidence
    {
        public required string Index { get; init; }
        public required string Name { get; init; }
        public required string Description { get; init; }
        public required string Optional { get; init; }
        public required string Result { get; init; }
        public required string ExecutionTime { get; init; }
        public required string[] Messages { get; init; }
    }
}
