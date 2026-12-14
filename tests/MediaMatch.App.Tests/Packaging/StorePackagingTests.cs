using System.Diagnostics;
using System.IO.Compression;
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

    [Theory]
    [InlineData("Velopack.dll", "Direct updater content")]
    [InlineData("nested/Update.exe", "Direct updater content")]
    [InlineData("AppxSignature.p7x", "Expected an unsigned Store package")]
    public async Task ValidatePayload_UpdaterOrSignature_Rejects(string extraEntry, string error)
    {
        var package = CreatePayloadFixture(
            "MediaMatch.StoreIdentityPending", "CN=AppPublisher", "0.3.0.0", extraEntry);
        var result = await ValidateAsync(package, "-AllowUnreservedIdentity");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain(error);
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

    private string CreatePayloadFixture(
        string name, string publisher, string version, string? extraEntry = null)
    {
        var path = Path.Combine(_tempDirectory, "payload.msix");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry("AppxManifest.xml", $"""
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                     xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
                     xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities">
              <Identity Name="{name}" Publisher="{publisher}" Version="{version}" ProcessorArchitecture="x64" />
              <Properties><DisplayName>Media Match</DisplayName><PublisherDisplayName>MightyB</PublisherDisplayName></Properties>
              <Dependencies><TargetDeviceFamily Name="Windows.Desktop" /></Dependencies>
              <Applications><Application Id="App"><uap:VisualElements DisplayName="Media Match" /></Application></Applications>
              <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
            </Package>
            """);
        // These fixtures exercise the payload policy, not SDK package or binary validity.
        foreach (var entry in new[]
        {
            "resources.pri", "MediaMatch.App.exe", "MediaMatch.App.dll", "MediaMatch.App.deps.json",
            "MediaMatch.App.runtimeconfig.json", "LICENSE.txt", "THIRD_PARTY_NOTICES.md"
        })
        {
            WriteEntry(entry, "payload fixture");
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
