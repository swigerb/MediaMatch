using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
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

    [Theory]
    [InlineData("10.0.26100.0", "10.0.17763.0", "qualification floor")]
    [InlineData("Windows.FullTrustApplication", "Other.EntryPoint", "desktop entry point")]
    [InlineData("runFullTrust", "otherCapability", "restricted capability")]
    [InlineData("Assets\\StoreLogo.png", "Assets\\Missing.png", "asset references")]
    [InlineData("PublisherDisplayName>MightyB<", "PublisherDisplayName>Other<", "PublisherDisplayName")]
    public async Task ValidatePayload_SyntheticManifestDrift_RefusesPackage(string before, string after, string error)
    {
        var path = CreatePayloadFixture("MediaMatch.StoreIdentityPending", "CN=AppPublisher", "1.0.0.0");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var manifest = zip.GetEntry("AppxManifest.xml")!;
            string text;
            using (var reader = new StreamReader(manifest.Open()))
                text = reader.ReadToEnd();
            manifest.Delete();
            WriteText(zip, "AppxManifest.xml", text.Replace(before, after, StringComparison.Ordinal));
        }
        var result = await ValidateAsync(path, "-AllowUnreservedIdentity");
        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain(error);
    }

    [Theory]
    [InlineData("valid", null)]
    [InlineData("missing-arm", "member count")]
    [InlineData("extra", "member count")]
    [InlineData("extra-upload", "member count")]
    [InlineData("mixed-version", "version must be")]
    [InlineData("wrong-machine", "native architecture")]
    [InlineData("swapped-package", "Substituted archive member")]
    [InlineData("swapped-bundle", "Substituted archive member")]
    public async Task VerifyUpload_SyntheticArchive_RequiresExactPair(string scenario, string? error)
    {
        const string product = "Synthetic.MediaMatchFixture";
        const string version = "1.2.3.0";
        const string bundleName = "MediaMatch-unsigned.msixbundle";
        var x64 = CreatePayloadFixture(product, MightyBPublisher, version);
        var arm = CreatePayloadFixture(product, MightyBPublisher,
            scenario == "mixed-version" ? "1.2.2.0" : version, architecture: "arm64",
            wrongMachine: scenario == "wrong-machine");
        // Policy fixtures only: neither archive is deployable or named .msixupload.
        var bundle = Path.Combine(_tempDirectory, "synthetic-bundle.zip");
        using (var zip = ZipFile.Open(bundle, ZipArchiveMode.Create))
        {
            WriteText(zip, "AppxMetadata/AppxBundleManifest.xml", $"""
                <Bundle xmlns="http://schemas.microsoft.com/appx/2013/bundle">
                  <Identity Name="{product}" Publisher="{MightyBPublisher}" Version="{version}"/>
                  <Packages>
                    <Package Type="application" Architecture="x64" FileName="MediaMatch-x64.msix" Version="{version}"/>
                    <Package Type="application" Architecture="arm64" FileName="MediaMatch-arm64.msix" Version="{version}"/>
                  </Packages>
                </Bundle>
                """);
            WriteText(zip, "[Content_Types].xml", "fixture");
            WriteText(zip, "AppxBlockMap.xml", "fixture");
            zip.CreateEntryFromFile(x64, "MediaMatch-x64.msix");
            if (scenario != "missing-arm")
                zip.CreateEntryFromFile(scenario == "swapped-package" ? x64 : arm, "MediaMatch-arm64.msix");
            if (scenario == "extra")
                WriteText(zip, "unexpected.msix", "fixture");
        }
        var upload = Path.Combine(_tempDirectory, "synthetic-upload.zip");
        using (var zip = ZipFile.Open(upload, ZipArchiveMode.Create))
        {
            zip.CreateEntryFromFile(scenario == "swapped-bundle" ? x64 : bundle, bundleName);
            if (scenario == "extra-upload")
                WriteText(zip, "extra.msixbundle", "fixture");
        }
        var result = await RunScriptAsync("Test-StoreUpload.ps1", "-X64Package", x64, "-Arm64Package", arm,
            "-Bundle", bundle, "-Upload", upload, "-ExpectedPackageName", product,
            "-ExpectedPublisher", MightyBPublisher, "-ExpectedVersion", version,
            "-ExpectedDisplayName", "Media Match", "-ExpectedPublisherDisplayName", "MightyB");
        if (error is null)
            result.ExitCode.Should().Be(0, result.Output);
        else
        {
            result.ExitCode.Should().NotBe(0);
            result.Output.Should().Contain(error);
        }
    }

    [Theory]
    [InlineData("1.2.3.0", "1.2.2.0", "d0y5j9g26c5nc", null)]
    [InlineData("1.2.3.0", "1.2.2.0", "different", "family name")]
    [InlineData("1.2.3.0", "1.2.3.0", "d0y5j9g26c5nc", "increase")]
    [InlineData("1.2.65536.0", "1.2.2.0", "d0y5j9g26c5nc", "version range")]
    [InlineData(null, "0.0.0.0", "d0y5j9g26c5nc", "owner-approved")]
    public async Task ReadIdentity_SyntheticMetadata_ValidatesFamilyAndVersion(
        string? version, string previousVersion, string publisherId, string? error)
    {
        var path = Path.Combine(_tempDirectory, "synthetic-identity.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
        {
            displayName = "TEST ONLY", packageName = "TestOnly.Package", publisher = MightyBPublisher,
            publisherDisplayName = "TEST ONLY", packageFamilyName = $"TestOnly.Package_{publisherId}",
            storeId = "TESTONLY0000", version, previousVersion
        }));
        var result = await RunScriptAsync("Get-StoreIdentity.ps1", "-Path", path);
        if (error is null)
            result.ExitCode.Should().Be(0, result.Output);
        else
        {
            result.ExitCode.Should().NotBe(0);
            result.Output.Should().Contain(error);
        }
    }

    private string CreatePayloadFixture(
        string name, string publisher, string version, string? extraEntry = null,
        string architecture = "x64", bool wrongMachine = false)
    {
        var path = Path.Combine(_tempDirectory, $"synthetic-{architecture}.msix");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteText(archive, "AppxManifest.xml", $"""
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                     xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
                     xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities">
              <Identity Name="{name}" Publisher="{publisher}" Version="{version}" ProcessorArchitecture="{architecture}" />
              <Properties><DisplayName>Media Match</DisplayName><PublisherDisplayName>MightyB</PublisherDisplayName>
                <Logo>Assets\StoreLogo.png</Logo></Properties>
              <Dependencies><TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.26100.0" /></Dependencies>
              <Applications><Application Id="App" Executable="MediaMatch.App.exe" EntryPoint="Windows.FullTrustApplication">
                <uap:VisualElements DisplayName="Media Match" Square44x44Logo="Assets\Square44x44Logo.png"
                  Square150x150Logo="Assets\Square150x150Logo.png">
                  <uap:DefaultTile Wide310x150Logo="Assets\Wide310x150Logo.png"/>
                  <uap:SplashScreen Image="Assets\SplashScreen.png"/>
                </uap:VisualElements></Application></Applications>
              <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
            </Package>
            """);
        // These fixtures exercise the payload policy, not SDK package or binary validity.
        foreach (var entry in new[]
        {
            "resources.pri", "coreclr.dll", "Microsoft.ui.xaml.dll", "MediaMatch.App.dll",
            "Assets/StoreLogo.png", "Assets/Square150x150Logo.scale-200.png", "Assets/Square44x44Logo.scale-200.png",
            "Assets/Wide310x150Logo.scale-200.png", "Assets/SplashScreen.scale-200.png",
            "MediaMatch.App.runtimeconfig.json", "LICENSE.txt", "THIRD_PARTY_NOTICES.md"
        })
        {
            WriteText(archive, entry, "payload fixture");
        }
        WriteText(archive, "MediaMatch.App.deps.json",
            JsonSerializer.Serialize(new { runtimeTarget = new { name = $".NETCoreApp,Version=v11.0/win-{architecture}" } }));
        using (var writer = new BinaryWriter(archive.CreateEntry("MediaMatch.App.exe").Open()))
        {
            writer.Write((ushort)0x5a4d);
            writer.Write(new byte[58]);
            writer.Write(64);
            writer.Write(0x4550);
            writer.Write((ushort)(architecture == "arm64" && !wrongMachine ? 0xaa64 : 0x8664));
        }
        if (extraEntry is not null)
        {
            WriteText(archive, extraEntry, "unexpected content");
        }
        return path;
    }

    private static void WriteText(ZipArchive archive, string entry, string content)
    {
        using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
        writer.Write(content);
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
