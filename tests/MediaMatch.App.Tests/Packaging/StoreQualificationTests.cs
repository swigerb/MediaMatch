using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using FluentAssertions;

namespace MediaMatch.App.Tests.Packaging;

public sealed class StoreQualificationTests : IDisposable
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private const string PackageName = "MightyB.MediaMatchFixture";
    private const string DisplayName = "Media Match";
    private const string Publisher = "CN=12345678-1234-1234-1234-1234567890ab";
    private const string PublisherDisplayName = "MediaMatch Fixture Publisher";
    private const string FamilyName = PackageName + "_abcd0123abcd1";
    private const string Version = "1.2.3.0";
    private const string SourceCommit = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string BuildRun = "fixture-build-run-42";
    private const string StoreId = "1234567890AB";
    private readonly string _fixtureDirectory = Path.Combine(
        Path.GetTempPath(), $"MediaMatch qualification tests {Guid.NewGuid():N}");

    public StoreQualificationTests() => Directory.CreateDirectory(_fixtureDirectory);

    public void Dispose() => Directory.Delete(_fixtureDirectory, recursive: true);

    [Fact]
    public async Task Qualification_AllowedSignatureOverrideStillRequiresTrustedSignature()
    {
        var fixture = CreateFixture();
        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("signature verification failed");
    }

    [Fact]
    public async Task Qualification_BuildOutputsWithoutNativeTests_DoNotQualify()
    {
        var fixture = CreateFixture();
        var evidence = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(fixture.EvidencePath))!;
        evidence["Targets"] = new System.Text.Json.Nodes.JsonArray();
        await File.WriteAllTextAsync(fixture.EvidencePath, evidence.ToJsonString());

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("exactly one target record for x64 and ARM64");
    }

    [Fact]
    public async Task Qualification_SignedContentTypesOtherChange_FailsClosed()
    {
        var fixture = CreateFixture();
        var x64Target = fixture.Evidence.Targets[0];
        var signedPath = Path.Combine(_fixtureDirectory, x64Target.WackInputPackage);
        CreateSignedCopy(fixture.ExpectedX64Package, signedPath, tamperContentTypes: true);
        x64Target.WackInputPackageSha256 = HashFile(signedPath);
        x64Target.InstalledPackageSha256 = HashFile(signedPath);
        await WriteEvidenceAsync(fixture);

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("contains changes beyond the signature Override");
    }

    [Fact]
    public async Task Qualification_InnerPackageMismatch_FailsClosed()
    {
        var fixture = CreateFixture();
        await File.WriteAllBytesAsync(fixture.ExpectedX64Package, CreatePackage("x64", "different payload"));
        fixture.BuildEvidence.Files.Single(file => file.Name == Path.GetFileName(fixture.ExpectedX64Package))
            .Sha256 = HashFile(fixture.ExpectedX64Package);
        await WriteBuildEvidenceAsync(fixture);

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("not byte-for-byte identical");
    }

    [Fact]
    public async Task Qualification_SignedOuterBundle_RejectsEvenWithUnsignedPackages()
    {
        var fixture = CreateFixture(bundle => WriteEntry(bundle, "AppxSignature.p7x", "signature fixture"));

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("Store bundle must be unsigned");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Qualification_ExtraOrMissingBundlePackage_RejectsWithMatchingLedger(bool extra)
    {
        var fixture = CreateFixture(bundle =>
        {
            if (extra)
                WriteEntry(bundle, "extra.msix", CreatePackage("x64", "extra"));
            else
                bundle.GetEntry("arm64.msix")!.Delete();
        });

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("unlisted or missing app package");
    }

    [Theory]
    [InlineData("Version", "1.2.4.0", "filename or version is invalid for arm64")]
    [InlineData("Type", "resource", "arm64 must be an application package")]
    public async Task Qualification_InconsistentBundleManifest_RejectsBeforeNativeChecks(
        string attribute, string value, string error)
    {
        var fixture = CreateFixture(bundle =>
        {
            using var stream = bundle.GetEntry("AppxMetadata/AppxBundleManifest.xml")!.Open();
            var manifest = XDocument.Load(stream);
            manifest.Descendants().Single(node => (string?)node.Attribute("Architecture") == "arm64")
                .SetAttributeValue(attribute, value);
            stream.SetLength(0);
            manifest.Save(stream);
        });

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain(error);
    }

    [Fact]
    public async Task Qualification_StaticArm64Evidence_FailsClosed()
    {
        var fixture = CreateFixture();
        fixture.Evidence.Targets[0].HostArchitecture = "arm64";
        await WriteEvidenceAsync(fixture);

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("does not prove native execution");
    }

    [Fact]
    public async Task Qualification_WindowOnlyReportsPerMonitorV1_FailsEvenWithPassingWack()
    {
        var fixture = CreateFixture();
        fixture.Evidence.Targets[0].WindowDpiAwareness = "PerMonitor";
        await WriteEvidenceAsync(fixture);

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("does not prove PerMonitorV2");
    }

    [Fact]
    public async Task Qualification_TamperedWackReport_FailsClosed()
    {
        var fixture = CreateFixture();
        await File.WriteAllTextAsync(fixture.X64Report, "<Report><Result>changed</Result></Report>");

        var result = await RunWackReportAsync(
            fixture.X64Report,
            "x64",
            HashFile(fixture.X64Report),
            createEvidence: true);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("WACK REPORT element");
    }

    [Fact]
    public async Task WackReportSummary_FailedXmlCannotBeOverriddenByPassingJson()
    {
        var fixture = CreateFixture();
        await File.WriteAllTextAsync(fixture.X64Report, CreateWackReport("x64", "FAIL"));

        var parsed = await RunWackReportAsync(
            fixture.X64Report,
            "x64",
            HashFile(fixture.X64Report),
            createEvidence: true);
        parsed.ExitCode.Should().Be(0, parsed.Output);
        parsed.Output.Should().Contain("\"Passing\":false");
        parsed.Output.Should().Contain("\"Result\":\"FAIL\"");

        var claimedPass = await RunWackReportAsync(
            fixture.X64Report,
            "x64",
            HashFile(fixture.X64Report),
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
        var fixture = CreateFixture();
        var result = await RunWackReportAsync(
            fixture.X64Report,
            "arm64",
            HashFile(fixture.X64Report),
            createEvidence: true,
            packageArchitecture: "x64");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("package manifest identity");
    }

    [Fact]
    public async Task WackReportSummary_UnrelatedDisplayNameFailsClosed()
    {
        var fixture = CreateFixture();
        await File.WriteAllTextAsync(
            fixture.X64Report,
            CreateWackReport("x64", "PASS").Replace(DisplayName, "Unrelated App", StringComparison.Ordinal));
        var result = await RunWackReportAsync(
            fixture.X64Report,
            "x64",
            HashFile(fixture.X64Report),
            createEvidence: true);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("package manifest identity");
    }

    [Fact]
    public async Task WackReportSummary_UsesPackageIdentityAndTreatsToolsetArchitectureAsMetadata()
    {
        var fixture = CreateFixture();
        await File.WriteAllTextAsync(
            fixture.X64Report,
            CreateWackReport("x64", "PASS", toolsetArchitecture: "arm64"));
        var result = await RunWackReportAsync(
            fixture.X64Report,
            "x64",
            HashFile(fixture.X64Report),
            createEvidence: true);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("\"ToolsetArchitecture\":\"arm64\"");
        result.Output.Should().Contain("\"ReportVersion\":\"WACK_FIXTURE_3\"");
        result.Output.Should().Contain($"\"PackageName\":\"{PackageName}\"");
        result.Output.Should().Contain($"\"PackageVersion\":\"{Version}\"");
    }

    [Fact]
    public async Task WackReportSummary_PartialRunFailsClosed()
    {
        var fixture = CreateFixture();
        await File.WriteAllTextAsync(
            fixture.X64Report,
            CreateWackReport("x64", "PASS", partialRun: "TRUE"));
        var result = await RunWackReportAsync(
            fixture.X64Report,
            "x64",
            HashFile(fixture.X64Report),
            createEvidence: true);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("partial");
    }

    [Fact]
    public async Task WackReportSummary_TamperedHashFailsClosed()
    {
        var fixture = CreateFixture();
        var result = await RunWackReportAsync(
            fixture.X64Report,
            "x64",
            new string('0', 64),
            createEvidence: true);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("report hash does not match");
    }

    [Fact]
    public async Task Qualification_ExpectedDisplayNameMustMatchBuildEvidence()
    {
        var fixture = CreateFixture();
        var arguments = GetArguments(fixture).ToList();
        var displayNameArgument = arguments.IndexOf("-ExpectedDisplayName");
        arguments[displayNameArgument + 1] = "Other Product";

        var result = await RunScriptAsync(arguments.ToArray());

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("does not match the reserved identity");
    }

    [Fact]
    public async Task Qualification_PublisherDisplayNameDiffersOnlyInBuildLedger_RejectsBeforeNativeChecks()
    {
        var fixture = CreateFixture();
        fixture.BuildEvidence.PublisherDisplayName = "Other Publisher";
        await WriteBuildEvidenceAsync(fixture);

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("does not match the reserved identity");
    }

    [Fact]
    public async Task TargetRunner_RequiresExplicitDisposableTargetAuthorization()
    {
        var result = await RunPowerShellFileAsync(
            Path.Combine(RepositoryRoot, "scripts", "release", "Invoke-StoreTargetQualification.ps1"),
            "-UnsignedPackage", "unused.msix",
            "-SignedPackage", "unused-signed.msix",
            "-EvidenceDirectory", "unused",
            "-QualificationEvidence", "unused.json",
            "-Architecture", "x64",
            "-ExpectedPackageName", PackageName,
            "-ExpectedDisplayName", DisplayName,
            "-ExpectedPublisher", Publisher,
            "-ExpectedPublisherDisplayName", PublisherDisplayName,
            "-ExpectedVersion", Version,
            "-ExpectedPackageFamilyName", FamilyName,
            "-ExpectedUploadPackageSha256", new string('0', 64),
            "-ExpectedUploadSha256", new string('0', 64),
            "-SourceCommit", SourceCommit,
            "-BuildRun", BuildRun,
            "-StoreId", StoreId,
            "-SignToolPath", "unused",
            "-AppCertPath", "unused",
            "-DisposableTargetAttestation", "unused.json",
            "-TargetId", "unused",
            "-Confirmation", "not-authorized",
            "-AuthorizeDisposableTarget");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("Installation/WACK is blocked");
    }

    [Fact]
    public async Task TargetRunner_RequiresPublisherDisplayNameBeforeExecution()
    {
        var result = await RunPowerShellFileAsync(
            Path.Combine(RepositoryRoot, "scripts", "release", "Invoke-StoreTargetQualification.ps1"),
            "-UnsignedPackage", "unused.msix",
            "-SignedPackage", "unused-signed.msix",
            "-EvidenceDirectory", "unused",
            "-QualificationEvidence", "unused.json",
            "-Architecture", "x64",
            "-ExpectedPackageName", PackageName,
            "-ExpectedDisplayName", DisplayName,
            "-ExpectedPublisher", Publisher,
            "-ExpectedVersion", Version,
            "-ExpectedPackageFamilyName", FamilyName,
            "-ExpectedUploadPackageSha256", new string('0', 64),
            "-ExpectedUploadSha256", new string('0', 64),
            "-SourceCommit", SourceCommit,
            "-BuildRun", BuildRun,
            "-StoreId", StoreId,
            "-SignToolPath", "unused",
            "-AppCertPath", "unused",
            "-DisposableTargetAttestation", "unused.json",
            "-TargetId", "unused",
            "-Confirmation", "INSTALL-AND-RUN-WACK ON DISPOSABLE TARGET",
            "-AuthorizeDisposableTarget");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("ExpectedPublisherDisplayName");
    }

    [Fact]
    public void TargetRunner_UsesExplicitLeafChecksBeforeResolvePath()
    {
        var scriptPath = Path.Combine(RepositoryRoot, "scripts", "release", "Invoke-StoreTargetQualification.ps1");
        var script = File.ReadAllText(scriptPath);

        script.Should().Contain("Test-Path -LiteralPath $UnsignedPackage -PathType Leaf");
        script.Should().Contain("Test-Path -LiteralPath $SignedPackage -PathType Leaf");
        script.Should().Contain("(Resolve-Path -LiteralPath $UnsignedPackage).Path");
        script.Should().Contain("(Resolve-Path -LiteralPath $SignedPackage).Path");
        script.Should().NotContain("Resolve-Path -LiteralPath $UnsignedPackage -PathType Leaf");
        script.Should().NotContain("Resolve-Path -LiteralPath $SignedPackage -PathType Leaf");
        script.Should().Contain("-ExpectedPublisherDisplayName $ExpectedPublisherDisplayName");
    }

    [Fact]
    public async Task Qualification_MissingBuildRunEvidence_FailsClosed()
    {
        var fixture = CreateFixture();
        fixture.BuildEvidence.RunId = null!;
        await WriteBuildEvidenceAsync(fixture);

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("missing required field: RunId");
    }

    [Fact]
    public async Task Qualification_WackInputPayloadChanged_FailsClosed()
    {
        var fixture = CreateFixture();
        var changedUnsignedPackage = Path.Combine(_fixtureDirectory, "changed.msix");
        var changedSignedPackage = Path.Combine(_fixtureDirectory, "x64-wack-input.msix");
        await File.WriteAllBytesAsync(changedUnsignedPackage, CreatePackage("x64", "modified payload"));
        CreateSignedCopy(changedUnsignedPackage, changedSignedPackage);
        var x64Target = fixture.Evidence.Targets[0];
        x64Target.WackInputPackageSha256 = HashFile(changedSignedPackage);
        x64Target.InstalledPackageSha256 = HashFile(changedSignedPackage);
        await WriteEvidenceAsync(fixture);

        var result = await RunQualificationAsync(fixture);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("signed package changed entry");
    }

    [Fact]
    public async Task Qualification_MissingEvidenceFile_FailsClosed()
    {
        var fixture = CreateFixture();
        var arguments = GetArguments(fixture).ToList();
        var evidenceArgument = arguments.IndexOf("-Evidence");
        arguments[evidenceArgument + 1] = fixture.EvidencePath + ".missing";

        var result = await RunScriptAsync(arguments.ToArray());

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("Qualification evidence is missing or is not a file");
    }

    [Fact]
    public async Task Qualification_MissingReservationIdentity_FailsClosed()
    {
        var fixture = CreateFixture();
        var arguments = GetArguments(fixture).ToList();
        var packageNameArgument = arguments.IndexOf("-ExpectedPackageName");
        arguments[packageNameArgument + 1] = "MediaMatch.StoreIdentityPending";

        var result = await RunScriptAsync(arguments.ToArray());

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("not a placeholder");
    }

    private Fixture CreateFixture(Action<ZipArchive>? changeBundle = null)
    {
        var x64Package = Path.Combine(_fixtureDirectory, "x64.msix");
        var arm64Package = Path.Combine(_fixtureDirectory, "arm64.msix");
        File.WriteAllBytes(x64Package, CreatePackage("x64", "payload"));
        File.WriteAllBytes(arm64Package, CreatePackage("arm64", "payload"));

        var bundlePath = Path.Combine(_fixtureDirectory, "MediaMatch.msixbundle");
        File.WriteAllBytes(bundlePath, CreateBundle(x64Package, arm64Package));
        if (changeBundle is not null)
        {
            using var bundle = ZipFile.Open(bundlePath, ZipArchiveMode.Update);
            changeBundle(bundle);
        }
        var x64Symbols = Path.Combine(_fixtureDirectory, "x64.appxsym");
        var arm64Symbols = Path.Combine(_fixtureDirectory, "arm64.appxsym");
        File.WriteAllText(x64Symbols, "x64 symbol fixture");
        File.WriteAllText(arm64Symbols, "arm64 symbol fixture");
        var upload = Path.Combine(_fixtureDirectory, "MediaMatch.msixupload");
        using (var stream = File.Create(upload))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteEntry(archive, "MediaMatch.msixbundle", File.ReadAllBytes(bundlePath));
            WriteEntry(archive, Path.GetFileName(x64Symbols), File.ReadAllBytes(x64Symbols));
            WriteEntry(archive, Path.GetFileName(arm64Symbols), File.ReadAllBytes(arm64Symbols));
        }

        var x64Report = Path.Combine(_fixtureDirectory, "x64-report.xml");
        var arm64Report = Path.Combine(_fixtureDirectory, "arm64-report.xml");
        var x64WackPackage = Path.Combine(_fixtureDirectory, "x64-wack-input.msix");
        var arm64WackPackage = Path.Combine(_fixtureDirectory, "arm64-wack-input.msix");
        CreateSignedCopy(x64Package, x64WackPackage);
        CreateSignedCopy(arm64Package, arm64WackPackage);
        File.WriteAllText(x64Report, CreateWackReport("x64", "PASS"));
        File.WriteAllText(arm64Report, CreateWackReport("arm64", "PASS"));

        var buildEvidence = new BuildEvidence
        {
            SourceSha = SourceCommit,
            RunId = BuildRun,
            SourceDirty = false,
            LocalValidation = false,
            PackageName = PackageName,
            DisplayName = DisplayName,
            Publisher = Publisher,
            PublisherDisplayName = PublisherDisplayName,
            Version = Version,
            PackageFamilyNameOwnerSupplied = FamilyName,
            StoreIdOwnerSupplied = StoreId,
            Files =
            [
                new BuildFile { Name = Path.GetFileName(x64Package), Sha256 = HashFile(x64Package) },
                new BuildFile { Name = Path.GetFileName(arm64Package), Sha256 = HashFile(arm64Package) },
                new BuildFile { Name = Path.GetFileName(bundlePath), Sha256 = HashFile(bundlePath) },
                new BuildFile { Name = Path.GetFileName(x64Symbols), Sha256 = HashFile(x64Symbols) },
                new BuildFile { Name = Path.GetFileName(arm64Symbols), Sha256 = HashFile(arm64Symbols) },
                new BuildFile { Name = Path.GetFileName(upload), Sha256 = HashFile(upload) }
            ]
        };
        var fixture = new Fixture
        {
            Upload = upload,
            EvidencePath = Path.Combine(_fixtureDirectory, "qualification.json"),
            BuildEvidencePath = Path.Combine(_fixtureDirectory, "store-build-evidence.json"),
            ExpectedBundle = bundlePath,
            ExpectedX64Package = x64Package,
            ExpectedArm64Package = arm64Package,
            ExpectedX64Symbols = x64Symbols,
            ExpectedArm64Symbols = arm64Symbols,
            X64Report = x64Report,
            BuildEvidence = buildEvidence,
            Evidence = new QualificationEvidence
            {
                SourceCommit = SourceCommit,
                BuildRun = BuildRun,
                StoreId = StoreId,
                PackageFamilyName = FamilyName,
                PackageVersion = Version,
                UploadSha256 = HashFile(upload),
                Targets =
                [
                    CreateTarget("x64", x64Package, x64WackPackage, "x64-report.xml", HashFile(x64Report)),
                    CreateTarget("arm64", arm64Package, arm64WackPackage, "arm64-report.xml", HashFile(arm64Report))
                ]
            }
        };
        WriteEvidenceAsync(fixture).GetAwaiter().GetResult();
        WriteBuildEvidenceAsync(fixture).GetAwaiter().GetResult();
        return fixture;
    }

    private static TargetEvidence CreateTarget(
        string architecture,
        string packagePath,
        string wackPackagePath,
        string reportPath,
        string reportHash) => new()
    {
        Architecture = architecture,
        HostArchitecture = architecture,
        ProcessArchitecture = architecture,
        PackageFamilyName = FamilyName,
        PackageFullName = $"{PackageName}_{Version}_{architecture}__abcd0123abcd1",
        PackageVersion = Version,
        UploadPackageSha256 = HashFile(packagePath),
        WackInputPackage = Path.GetFileName(wackPackagePath),
        WackInputPackageSha256 = HashFile(wackPackagePath),
        InstalledPackageSha256 = HashFile(wackPackagePath),
        InstallVerified = true,
        FirstLaunchPassed = true,
        WindowDpiAwareness = "PerMonitorV2",
        WackVersion = "1.0 fixture",
        WackExitCode = 0,
        WackReport = reportPath,
        WackReportSha256 = reportHash,
        Checks =
        [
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
        ],
        Findings = [],
        WackOverallResult = "PASS",
        WackReportVersion = "WACK_FIXTURE_3",
        WackPackageName = PackageName,
        WackPackageVersion = Version,
        WackDisplayName = DisplayName,
        WackPublisherDisplayName = PublisherDisplayName,
        WackPartialRun = "FALSE",
        WackToolsetArchitecture = architecture,
        WackOperatingSystem = "Fixture OS 11",
        WackOperatingSystemVersion = "10.0.99999.0",
        WackReportGenerated = "01/02/2026 3:04:05 PM"
    };

    private static string CreateWackReport(
        string architecture,
        string result,
        string? toolsetArchitecture = null,
        string partialRun = "FALSE")
    {
        var reportResult = result == "PASS" ? "PASS" : "FAIL";
        toolsetArchitecture ??= architecture;
        return $"""
        <REPORT OVERALL_RESULT="{reportResult}" VERSION="WACK_FIXTURE_3"
                TOOLSET_ARCHITECTURE="{toolsetArchitecture}" OS="Fixture OS 11"
                OSVERSION="10.0.99999.0" APP_NAME="{PackageName}"
                APP_VERSION="{Version}" PARTIAL_RUN="{partialRun}"
                ReportGenerationTime="01/02/2026 3:04:05 PM">
          <REQUIREMENTS>
            <REQUIREMENT NUMBER="1" TITLE="Fixture requirement" RATIONALE="Fixture rationale.">
              <TEST INDEX="1" NAME="Package scan" DESCRIPTION="Package scan"
                    EXECUTIONTIME="00h:00m:01s.00ms">
                <MESSAGES />
                <RESULT><![CDATA[{reportResult}]]></RESULT>
              </TEST>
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

    private static byte[] CreatePackage(string architecture, string payload)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="xml" ContentType="application/vnd.ms-appx.manifest+xml" />
                </Types>
                """);
            WriteEntry(archive, "AppxManifest.xml", $"""
                <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                         xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
                         xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities">
                  <Identity Name="{PackageName}" Publisher="{Publisher}" Version="{Version}" ProcessorArchitecture="{architecture}" />
                  <Properties><DisplayName>Media Match</DisplayName><PublisherDisplayName>{PublisherDisplayName}</PublisherDisplayName></Properties>
                  <Dependencies>
                    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.22000.0" />
                    <PackageDependency Name="Microsoft.WindowsAppRuntime.2" MinVersion="2.7.2.0" Publisher="CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US" />
                  </Dependencies>
                  <Applications>
                    <Application Id="App" Executable="MediaMatch.App.exe" EntryPoint="Windows.FullTrustApplication">
                      <uap:VisualElements DisplayName="Media Match" />
                      {ExplorerPackageFixture.Extensions(RepositoryRoot)}
                    </Application>
                  </Applications>
                  <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
                </Package>
                """);
            ExplorerPackageFixture.WriteDll(archive, architecture);
            foreach (var name in new[]
            {
                "resources.pri", "MediaMatch.App.exe", "MediaMatch.App.dll", "MediaMatch.App.deps.json",
                "MediaMatch.App.runtimeconfig.json", "Assets/AppIcon.ico", "Assets/StoreLogo.png",
                "Assets/Square150x150Logo.scale-200.png", "Assets/Square44x44Logo.scale-200.png",
                "Assets/Wide310x150Logo.scale-200.png", "Assets/SplashScreen.scale-200.png",
                "LICENSE.txt", "THIRD_PARTY_NOTICES.md"
            })
            {
                WriteEntry(archive, name, name.EndsWith(".dll", StringComparison.Ordinal) ? payload : "payload");
            }
        }
        return stream.ToArray();
    }

    private static byte[] CreateBundle(string x64PackagePath, string arm64PackagePath)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "AppxMetadata/AppxBundleManifest.xml", $"""
                <Bundle xmlns="http://schemas.microsoft.com/appx/2013/bundle">
                  <Identity Name="{PackageName}" Publisher="{Publisher}" Version="{Version}" ResourceId="" />
                  <Packages>
                    <Package Type="application" Version="{Version}" Architecture="x64" FileName="x64.msix" />
                    <Package Type="application" Version="{Version}" Architecture="arm64" FileName="arm64.msix" />
                  </Packages>
                </Bundle>
                """);
            WriteEntry(archive, "x64.msix", File.ReadAllBytes(x64PackagePath));
            WriteEntry(archive, "arm64.msix", File.ReadAllBytes(arm64PackagePath));
        }
        return stream.ToArray();
    }

    private static void CreateSignedCopy(string sourcePath, string signedPath, bool tamperContentTypes = false)
    {
        using var sourceStream = File.OpenRead(sourcePath);
        using var sourceArchive = new ZipArchive(sourceStream, ZipArchiveMode.Read);
        using var signedStream = File.Create(signedPath);
        using var signedArchive = new ZipArchive(signedStream, ZipArchiveMode.Create);
        foreach (var sourceEntry in sourceArchive.Entries)
        {
            if (sourceEntry.FullName == "[Content_Types].xml")
            {
                using var contentStream = sourceEntry.Open();
                using var reader = new StreamReader(contentStream);
                var contentTypes = reader.ReadToEnd();
                if (tamperContentTypes)
                {
                    contentTypes = contentTypes.Replace(
                        "application/vnd.ms-appx.manifest+xml",
                        "application/vnd.ms-appx.unexpected",
                        StringComparison.Ordinal);
                }
                contentTypes = contentTypes.Replace(
                    "</Types>",
                    "<Override PartName=\"/AppxSignature.p7x\" ContentType=\"application/vnd.ms-appx.signature\" /></Types>",
                    StringComparison.Ordinal);
                WriteEntry(signedArchive, sourceEntry.FullName, contentTypes);
                continue;
            }
            using var sourceEntryStream = sourceEntry.Open();
            using var targetEntryStream = signedArchive.CreateEntry(sourceEntry.FullName).Open();
            sourceEntryStream.CopyTo(targetEntryStream);
        }
        WriteEntry(signedArchive, "AppxSignature.p7x", "test signature fixture");
    }

    private static void WriteEntry(ZipArchive archive, string name, string content) =>
        WriteEntry(archive, name, Encoding.UTF8.GetBytes(content));

    private static void WriteEntry(ZipArchive archive, string name, byte[] content)
    {
        using var entry = archive.CreateEntry(name).Open();
        entry.Write(content);
    }

    private static string HashFile(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private async Task WriteEvidenceAsync(Fixture fixture) =>
        await File.WriteAllTextAsync(
            fixture.EvidencePath,
            JsonSerializer.Serialize(fixture.Evidence));

    private async Task WriteBuildEvidenceAsync(Fixture fixture) =>
        await File.WriteAllTextAsync(
            fixture.BuildEvidencePath,
            JsonSerializer.Serialize(fixture.BuildEvidence));

    private static async Task<(int ExitCode, string Output)> RunQualificationAsync(Fixture fixture) =>
        await RunScriptAsync(GetArguments(fixture).ToArray());

    private static IEnumerable<string> GetArguments(Fixture fixture)
    {
        yield return "-Upload";
        yield return fixture.Upload;
        yield return "-Evidence";
        yield return fixture.EvidencePath;
        yield return "-BuildEvidence";
        yield return fixture.BuildEvidencePath;
        yield return "-ExpectedBundle";
        yield return fixture.ExpectedBundle;
        yield return "-ExpectedPackageName";
        yield return PackageName;
        yield return "-ExpectedDisplayName";
        yield return DisplayName;
        yield return "-ExpectedPublisher";
        yield return Publisher;
        yield return "-ExpectedPublisherDisplayName";
        yield return PublisherDisplayName;
        yield return "-ExpectedPackageFamilyName";
        yield return FamilyName;
        yield return "-ExpectedVersion";
        yield return Version;
        yield return "-ExpectedSourceCommit";
        yield return SourceCommit;
        yield return "-ExpectedBuildRun";
        yield return BuildRun;
        yield return "-ExpectedStoreId";
        yield return StoreId;
        yield return "-ExpectedX64Package";
        yield return fixture.ExpectedX64Package;
        yield return "-ExpectedArm64Package";
        yield return fixture.ExpectedArm64Package;
        yield return "-ExpectedX64Symbols";
        yield return fixture.ExpectedX64Symbols;
        yield return "-ExpectedArm64Symbols";
        yield return fixture.ExpectedArm64Symbols;
        yield return "-SignToolPath";
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "where.exe");
    }

    private static async Task<(int ExitCode, string Output)> RunScriptAsync(params string[] arguments)
        => await RunPowerShellFileAsync(
            Path.Combine(RepositoryRoot, "scripts", "release", "Test-StoreQualification.ps1"),
            arguments);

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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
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

    private sealed class Fixture
    {
        public required string Upload { get; init; }
        public required string EvidencePath { get; init; }
        public required string BuildEvidencePath { get; init; }
        public required string ExpectedBundle { get; init; }
        public required string ExpectedX64Package { get; set; }
        public required string ExpectedArm64Package { get; init; }
        public required string ExpectedX64Symbols { get; init; }
        public required string ExpectedArm64Symbols { get; init; }
        public required string X64Report { get; init; }
        public required QualificationEvidence Evidence { get; init; }
        public required BuildEvidence BuildEvidence { get; init; }
    }

    private sealed class QualificationEvidence
    {
        public required string SourceCommit { get; init; }
        public required string BuildRun { get; init; }
        public required string StoreId { get; init; }
        public required string PackageFamilyName { get; init; }
        public required string PackageVersion { get; init; }
        public required string UploadSha256 { get; init; }
        public required TargetEvidence[] Targets { get; init; }
    }

    private sealed class TargetEvidence
    {
        public required string Architecture { get; init; }
        public required string HostArchitecture { get; set; }
        public required string ProcessArchitecture { get; init; }
        public required string PackageFamilyName { get; init; }
        public required string PackageFullName { get; init; }
        public required string PackageVersion { get; init; }
        public required string UploadPackageSha256 { get; init; }
        public required string WackInputPackage { get; init; }
        public required string WackInputPackageSha256 { get; set; }
        public required string InstalledPackageSha256 { get; set; }
        public required bool InstallVerified { get; init; }
        public required bool FirstLaunchPassed { get; init; }
        public required string WindowDpiAwareness { get; set; }
        public required string WackVersion { get; init; }
        public required int WackExitCode { get; init; }
        public required string WackReport { get; init; }
        public required string WackReportSha256 { get; init; }
        public required string WackOverallResult { get; init; }
        public required string WackReportVersion { get; init; }
        public required string WackPackageName { get; init; }
        public required string WackPackageVersion { get; init; }
        public required string WackDisplayName { get; init; }
        public required string WackPublisherDisplayName { get; init; }
        public required string WackPartialRun { get; init; }
        public required string WackToolsetArchitecture { get; init; }
        public required string WackOperatingSystem { get; init; }
        public required string WackOperatingSystemVersion { get; init; }
        public required string WackReportGenerated { get; init; }
        public required CheckEvidence[] Checks { get; init; }
        public required WackFinding[] Findings { get; init; }
    }

    private sealed class BuildEvidence
    {
        public required string SourceSha { get; init; }
        public required string RunId { get; set; }
        public required bool SourceDirty { get; init; }
        public required bool LocalValidation { get; init; }
        public required string PackageName { get; init; }
        public required string DisplayName { get; init; }
        public required string Publisher { get; init; }
        public required string PublisherDisplayName { get; set; }
        public required string Version { get; init; }
        public required string PackageFamilyNameOwnerSupplied { get; init; }
        public required string StoreIdOwnerSupplied { get; init; }
        public required BuildFile[] Files { get; init; }
    }

    private sealed class BuildFile
    {
        public required string Name { get; init; }
        public required string Sha256 { get; set; }
    }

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

    private sealed class WackFinding
    {
        public required string Kind { get; init; }
        public required string Index { get; init; }
        public required string Name { get; init; }
        public required string Description { get; init; }
        public required string Result { get; init; }
        public required string[] Messages { get; init; }
    }
}
