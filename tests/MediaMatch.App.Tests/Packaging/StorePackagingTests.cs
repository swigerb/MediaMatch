using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using FluentAssertions;

namespace MediaMatch.App.Tests.Packaging;

public sealed class StorePackagingTests : IDisposable
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();
    private const string MightyBPublisher = "CN=6B570D4D-EF69-4FE4-A790-CF092F7A9166";
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(), $"MediaMatch Store tests {Guid.NewGuid():N}");

    public StorePackagingTests() => Directory.CreateDirectory(_tempDirectory);

    public void Dispose() => Directory.Delete(_tempDirectory, recursive: true);

    [Fact]
    public void Manifest_UsesMightyBPublisherDisplayNameAndOnlyFullTrustCapability()
    {
        var manifest = XDocument.Load(
            Path.Combine(RepositoryRoot, "src", "MediaMatch.App", "Package.appxmanifest"));
        var identity = manifest.Descendants()
            .Single(element => element.Name.LocalName == "Identity");
        var properties = manifest.Descendants()
            .Single(element => element.Name.LocalName == "Properties");
        var capabilities = manifest.Descendants()
            .Where(element => element.Parent?.Name.LocalName == "Capabilities")
            .ToArray();

        identity.Attribute("Name")!.Value.Should().Be("MediaMatch.StoreIdentityPending");
        identity.Attribute("Publisher")!.Value.Should().Be("CN=AppPublisher");
        properties.Element(properties.Name.Namespace + "PublisherDisplayName")!.Value.Should().Be("MightyB");
        capabilities.Should().ContainSingle();
        capabilities[0].Attribute("Name")!.Value.Should().Be("runFullTrust");
        manifest.ToString().Should().NotContain("systemAIModels");
    }

    [Fact]
    public void StoreProjectConfiguration_IsUnsignedAndCannotEnableVelopackTogether()
    {
        var projectText = File.ReadAllText(
            Path.Combine(RepositoryRoot, "src", "MediaMatch.App", "MediaMatch.App.csproj"));

        projectText.Should().Contain("'$(MediaMatchStore)' == 'true'");
        projectText.Should().Contain("<WindowsPackageType>MSIX</WindowsPackageType>");
        projectText.Should().Contain("<AppxPackageSigningEnabled>false</AppxPackageSigningEnabled>");
        projectText.Should().Contain("<DefineConstants>$(DefineConstants);MEDIAMATCH_STORE</DefineConstants>");
        projectText.Should().Contain("<Compile Remove=\"Services\\VelopackStartup.cs\" />");
        projectText.Should().Contain("MediaMatchStore and MediaMatchVelopack cannot be enabled together.");
        projectText.Should().Contain(
            "Condition=\"'$(MediaMatchStore)' != 'true'\"");
    }

    [Theory]
    [InlineData("MediaMatch.StoreIdentityPending", MightyBPublisher, "placeholder package name")]
    [InlineData("MightyB.MediaMatchFixture", "CN=AppPublisher", "CN=<GUID>")]
    [InlineData("MightyB.MediaMatchFixture", "CN=NotAReservation", "CN=<GUID>")]
    [InlineData("MightyB.PodWin", MightyBPublisher, "PodWin product identity")]
    public async Task ValidatePayload_UnreservedOrPodWinIdentity_RejectsEvenMatchingExpectedValues(
        string name, string publisher, string error)
    {
        var package = CreatePayloadFixture(name, publisher, "1.2.3.0");
        var result = await ValidateAsync(package, "-ExpectedPackageName", name, "-ExpectedPublisher", publisher);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain(error);
    }

    [Fact]
    public async Task ValidatePayload_DistinctProductWithSameMightyBPublisher_Accepts()
    {
        var package = CreatePayloadFixture("MightyB.MediaMatchFixture", MightyBPublisher, "1.2.3.0");
        var result = await ValidateAsync(package,
            "-ExpectedPackageName", "MightyB.MediaMatchFixture", "-ExpectedPublisher", MightyBPublisher);

        result.ExitCode.Should().Be(0, result.Output);
        result.Output.Should().Contain("Unsigned Store payload passed x64 validation");
    }

    [Fact]
    public async Task ValidatePayload_UnsignedPlaceholderInLocalValidation_Accepts()
    {
        var package = CreatePayloadFixture("MediaMatch.StoreIdentityPending", "CN=AppPublisher", "0.3.0.0");
        var result = await ValidateAsync(package, "-AllowUnreservedIdentity");

        result.ExitCode.Should().Be(0, result.Output);
    }

    [Fact]
    public async Task ValidatePayload_UnlocalizedManifest_RejectsBeforeCheckingTheResourceIndex()
    {
        var package = CreatePayloadFixture("MediaMatch.StoreIdentityPending", "CN=AppPublisher", "1.1.1.0");
        var result = await ValidateAsync(package, "-AllowUnreservedIdentity", "-VerifyResources");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("Unexpected Store manifest languages or description");
    }

    [Fact]
    public async Task ValidatePayload_ChangedNotice_RejectsWhenComparingWithSource()
    {
        var package = CreatePayloadFixture("MediaMatch.StoreIdentityPending", "CN=AppPublisher", "1.0.0.0");
        var result = await ValidateAsync(package, "-AllowUnreservedIdentity", "-VerifyNotices");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("notice differs from source: LICENSE.txt");
    }

    [Theory]
    [InlineData("10.0.17763.0", "Windows.FullTrustApplication", "Windows 11")]
    [InlineData("10.0.22000.0", "Other.EntryPoint", "entry point")]
    public async Task ValidatePayload_UnsupportedPlatformOrEntrypoint_Rejects(
        string minVersion, string entryPoint, string error)
    {
        var package = CreatePayloadFixture("MediaMatch.StoreIdentityPending", "CN=AppPublisher", "1.0.0.0",
            minVersion: minVersion, entryPoint: entryPoint);
        var result = await ValidateAsync(package, "-AllowUnreservedIdentity");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain(error);
    }

    [Fact]
    public async Task PackStore_MissingOwnerVersion_RejectsBeforeCreatingOutput()
    {
        var output = Path.Combine(_tempDirectory, "untouched");
        var result = await RunScriptAsync("pack-store.ps1",
            "-ExpectedPackageName", "MightyB.MediaMatchFixture", "-ExpectedPublisher", MightyBPublisher,
            "-ArtifactRoot", output, "-DotNetPath", Path.Combine(_tempDirectory, "absent-dotnet"));

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("owner-confirmed Store version");
        Directory.Exists(output).Should().BeFalse();
    }

    [Fact]
    public async Task PackStoreBundle_MismatchedPackageFamily_RejectsBeforeCreatingOutput()
    {
        var git = new ProcessStartInfo("git")
        {
            WorkingDirectory = RepositoryRoot,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        git.ArgumentList.Add("rev-parse");
        git.ArgumentList.Add("HEAD");
        using var process = Process.Start(git) ?? throw new InvalidOperationException("git did not start.");
        var sha = (await process.StandardOutput.ReadToEndAsync()).Trim();
        await process.WaitForExitAsync();
        process.ExitCode.Should().Be(0);
        var output = Path.Combine(_tempDirectory, "bad-family");
        var result = await RunScriptAsync("pack-store-bundle.ps1",
            "-ExpectedPackageName", "Contoso.MediaMatchTestFixture",
            "-ExpectedPublisher", "CN=00000000-0000-0000-0000-000000000001",
            "-ExpectedVersion", "1.0.2.0", "-ExpectedDisplayName", "Media Match Fixture",
            "-ExpectedPublisherDisplayName", "Fixture Publisher",
            "-ExpectedPackageFamilyName", "Contoso.MediaMatchTestFixture_0000000000000",
            "-StoreId", "TEST00000000", "-SourceSha", sha, "-ArtifactRoot", output);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("Package family name does not match");
        Directory.Exists(output).Should().BeFalse();
    }

    [Theory]
    [InlineData("remove", "missing required entry: MediaMatch.ExplorerCommand.dll")]
    [InlineData("arm64", "native x64 DLL")]
    [InlineData("verb", "Explorer verb for 'Directory'")]
    [InlineData("server", "Explorer COM surrogate")]
    public async Task ValidatePayload_BrokenExplorerCommand_Rejects(string change, string error)
    {
        var package = CreatePayloadFixture("MediaMatch.StoreIdentityPending", "CN=AppPublisher", "1.0.0.0");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            if (change is "remove" or "arm64")
            {
                archive.GetEntry("MediaMatch.ExplorerCommand.dll")!.Delete();
                if (change == "arm64")
                    ExplorerPackageFixture.WriteDll(archive, "arm64");
            }
            else
            {
                using var stream = archive.GetEntry("AppxManifest.xml")!.Open();
                var manifest = XDocument.Load(stream);
                if (change == "verb")
                    manifest.Descendants().Single(e => (string?)e.Attribute("Type") == "Directory")
                        .Elements().Single().SetAttributeValue("Clsid", Guid.Empty);
                else
                    manifest.Descendants().Single(e => e.Name.LocalName == "Class" && e.Attribute("Path") is not null)
                        .SetAttributeValue("Path", "MediaMatch.App.dll");
                stream.SetLength(0);
                manifest.Save(stream);
            }
        }

        var result = await ValidateAsync(package, "-AllowUnreservedIdentity");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain(error);
    }

    [Theory]
    [InlineData("Microsoft.WindowsAppRuntime.2", "2.7.0.0", 1, MicrosoftPublisher)]
    [InlineData("ThirdParty.Framework", "2.7.2.0", 1, MicrosoftPublisher)]
    [InlineData("Microsoft.WindowsAppRuntime.2", "2.7.2.0", 0, MicrosoftPublisher)]
    [InlineData("Microsoft.WindowsAppRuntime.2", "2.7.2.0", 2, MicrosoftPublisher)]
    [InlineData("Microsoft.WindowsAppRuntime.2", "2.7.2.0", 1, "CN=AppPublisher")]
    public async Task ValidatePayload_UnapprovedFramework_Rejects(string framework, string version, int count, string publisher)
    {
        var package = CreatePayloadFixture("MediaMatch.StoreIdentityPending", "CN=AppPublisher", "1.0.0.0",
            framework: framework, frameworkVersion: version, frameworkCount: count, frameworkPublisher: publisher);
        var result = await ValidateAsync(package, "-AllowUnreservedIdentity");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("pinned Microsoft Windows App Runtime");
    }

    [Theory]
    [InlineData("Microsoft.UI.Xaml.winmd", "App-local Windows App Runtime")]
    [InlineData("Dependencies/x64/Microsoft.WindowsAppRuntime.2.msix", "App-local Windows App Runtime")]
    [InlineData("Velopack.dll", "Direct updater content")]
    [InlineData("nested/Update.exe", "Direct updater content")]
    [InlineData("AppxSignature.p7x", "Expected an unsigned Store package")]
    public async Task ValidatePayload_BundledFrameworkUpdaterOrSignature_Rejects(string extraEntry, string error)
    {
        var package = CreatePayloadFixture(
            "MediaMatch.StoreIdentityPending", "CN=AppPublisher", "0.3.0.0", extraEntry);
        var result = await ValidateAsync(package, "-AllowUnreservedIdentity");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain(error);
    }

    [Theory]
    [InlineData("MediaMatch.App.dll", "UpdateCheckService")]
    [InlineData("MediaMatch.App.dll", "DownloadAndApplyAsync")]
    [InlineData("MediaMatch.App.dll", "UpdateViewModel")]
    [InlineData("MediaMatch.App.dll", "Velopack not yet integrated", true)]
    [InlineData("MediaMatch.App.deps.json", """{"libraries":{"Velopack/1.2.161":{}}}""")]
    public async Task ValidatePayload_DirectUpdaterWithoutSeparateDll_Rejects(
        string entry, string content, bool utf16Literal = false)
    {
        var package = CreatePayloadFixture("MightyB.MediaMatchFixture", MightyBPublisher, "1.0.0.0");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            using var stream = archive.GetEntry(entry)!.Open();
            stream.SetLength(0);
            if (utf16Literal)
                stream.WriteByte(0x01);
            stream.Write((utf16Literal ? Encoding.Unicode : Encoding.UTF8).GetBytes(content));
        }

        var result = await ValidateAsync(package,
            "-ExpectedPackageName", "MightyB.MediaMatchFixture", "-ExpectedPublisher", MightyBPublisher);

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("Direct updater content");
    }

    [Theory]
    [InlineData("MediaMatch.StoreIdentityPending", MightyBPublisher, "non-placeholder")]
    [InlineData("MightyB.MediaMatchFixture", "CN=AppPublisher", "CN=<GUID>")]
    [InlineData("MightyB.PodWin", MightyBPublisher, "non-placeholder")]
    public async Task PackStore_UnreservedIdentity_RejectsBeforeBuildOrOutputChanges(
        string name, string publisher, string error)
    {
        var output = Directory.CreateDirectory(Path.Combine(_tempDirectory, "win-x64")).FullName;
        var sentinel = Path.Combine(output, "prior-artifact.txt");
        await File.WriteAllTextAsync(sentinel, "preserve");

        var result = await RunScriptAsync("pack-store.ps1",
            "-ExpectedPackageName", name, "-ExpectedPublisher", publisher,
            "-ArtifactRoot", _tempDirectory, "-DotNetPath", Path.Combine(_tempDirectory, "absent-dotnet"));

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain(error);
        File.ReadAllText(sentinel).Should().Be("preserve");
    }

    private const string MicrosoftPublisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";

    private string CreatePayloadFixture(
        string name, string publisher, string version, string? extraEntry = null,
        string minVersion = "10.0.22000.0", string entryPoint = "Windows.FullTrustApplication",
        string framework = "Microsoft.WindowsAppRuntime.2", string frameworkVersion = "2.7.2.0",
        int frameworkCount = 1, string frameworkPublisher = MicrosoftPublisher)
    {
        var dependency = $"""<PackageDependency Name="{framework}" MinVersion="{frameworkVersion}" Publisher="{frameworkPublisher}" />""";
        var path = Path.Combine(_tempDirectory, "payload.msix");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry("AppxManifest.xml", $"""
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                     xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
                     xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities">
              <Identity Name="{name}" Publisher="{publisher}" Version="{version}" ProcessorArchitecture="x64" />
              <Properties><DisplayName>Media Match</DisplayName><PublisherDisplayName>MightyB</PublisherDisplayName></Properties>
              <Resources><Resource Language="en-US" /></Resources>
              <Dependencies>
                <TargetDeviceFamily Name="Windows.Desktop" MinVersion="{minVersion}" />
                {string.Concat(Enumerable.Repeat(dependency, frameworkCount))}
              </Dependencies>
              <Applications><Application Id="App" Executable="MediaMatch.App.exe" EntryPoint="{entryPoint}">
                <uap:VisualElements DisplayName="Media Match" />
                {ExplorerPackageFixture.Extensions(RepositoryRoot)}
              </Application></Applications>
              <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
            </Package>
            """);
        ExplorerPackageFixture.WriteDll(archive, "x64");
        foreach (var entry in new[]
        {
            "resources.pri", "MediaMatch.App.exe", "MediaMatch.App.dll", "MediaMatch.App.deps.json",
            "MediaMatch.App.runtimeconfig.json", "LICENSE.txt", "THIRD_PARTY_NOTICES.md",
            "Assets/AppIcon.ico", "Assets/StoreLogo.png", "Assets/Square150x150Logo.scale-200.png",
            "Assets/Square44x44Logo.scale-200.png", "Assets/Wide310x150Logo.scale-200.png",
            "Assets/SplashScreen.scale-200.png"
        })
        {
            WriteEntry(entry, entry == "MediaMatch.App.dll" ? "IUpdateCheckService" : "payload fixture");
        }
        if (extraEntry is not null)
        {
            WriteEntry(extraEntry, "unexpected content");
        }
        return path;

        void WriteEntry(string entry, string content)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
            writer.Write(content);
        }
    }

    private static Task<(int ExitCode, string Output)> ValidateAsync(string package, params string[] arguments) =>
        RunScriptAsync("Test-StorePayload.ps1", ["-Package", package, "-Architecture", "x64", .. arguments]);

    private static async Task<(int ExitCode, string Output)> RunScriptAsync(string script, params string[] arguments)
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
            "-NoProfile", "-NonInteractive", "-File",
            Path.Combine(RepositoryRoot, "scripts", "release", script)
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
}
