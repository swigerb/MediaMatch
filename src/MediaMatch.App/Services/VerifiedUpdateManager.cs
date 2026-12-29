using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace MediaMatch.App.Services;

/// <summary>
/// Compares a version built from small updates with the file list that its release publishes.
/// Velopack applies every small update it finds and copies files marked "unchanged" without a check, so a
/// release that is missing from the chain would otherwise give a mix of two versions.
/// </summary>
internal class VerifiedUpdateManager(IUpdateSource source, IVelopackLocator? locator = null)
    : UpdateManager(source, locator: locator)
{
    private const string PayloadPrefix = "lib/app/";

    /// <summary>
    /// Gets a value indicating whether this copy was installed or extracted by Velopack in a folder it can write to.
    /// </summary>
    public virtual bool CanUpdate =>
        IsInstalled &&
        Locator is { RootAppDir: { } root, PackagesDir: { } packages } &&
        string.Equals(Path.GetDirectoryName(packages), root, StringComparison.OrdinalIgnoreCase);

    /// <summary>A mismatch throws, and Velopack then downloads the full package instead.</summary>
    protected override async Task DownloadAndApplyDeltaUpdates(
        UpdateInfo updates, string targetFile, Action<int> progress, CancellationToken cancelToken)
    {
        await base.DownloadAndApplyDeltaUpdates(updates, targetFile, progress, cancelToken).ConfigureAwait(false);

        var target = updates.TargetFullRelease;
        var recordPath = targetFile + ".json";
        try
        {
            // The copy keeps the release that the asset came from.
            var record = target with { FileName = GetRecordName(Channel) };
            await Source.DownloadReleaseEntry(Log, record, recordPath, _ => { }, cancelToken).ConfigureAwait(false);
            var expected = ReadPayload(File.ReadAllBytes(recordPath), target.Version.ToString());
            VerifyPayload(targetFile, expected, cancelToken);
        }
        finally
        {
            File.Delete(recordPath);
        }
    }

    /// <summary>Keeps the installed package when a download fails, so that the next one can be small.</summary>
    protected override void CleanPackagesExcept(string? assetToKeep)
    {
        if (!File.Exists(assetToKeep) && Locator is { PackagesDir: { } packages } &&
            Locator.GetLatestLocalFullPackage() is { } installed)
            assetToKeep = Path.Combine(packages, installed.FileName);
        base.CleanPackagesExcept(assetToKeep);
    }

    // Written by scripts/release/pack-windows.ps1.
    internal static string GetRecordName(string channel) =>
        channel.StartsWith("win-arm64", StringComparison.Ordinal)
            ? "release-verification.win-arm64.json"
            : "release-verification.json";

    internal static Dictionary<string, string> ReadPayload(ReadOnlyMemory<byte> json, string version)
    {
        // PowerShell can write a byte order mark.
        if (json.Span.StartsWith("\uFEFF"u8))
            json = json[3..];
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.GetProperty("version").GetString() != version)
            throw new InvalidDataException("The release's file list describes another version.");
        return root.GetProperty("payloadFiles").EnumerateArray().ToDictionary(
            file => file.GetProperty("path").GetString()!,
            file => file.GetProperty("sha256").GetString()!,
            StringComparer.Ordinal);
    }

    internal static void VerifyPayload(
        string packagePath, IReadOnlyDictionary<string, string> expected, CancellationToken ct = default)
    {
        using var package = ZipFile.OpenRead(packagePath);
        var files = package.Entries
            .Where(entry => entry.FullName.StartsWith(PayloadPrefix, StringComparison.Ordinal) && entry.Name.Length > 0)
            .ToArray();
        if (expected.Count == 0 || files.Length != expected.Count)
            throw new InvalidDataException($"The update has {files.Length} files instead of {expected.Count}.");

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            using var content = file.Open();
            if (!expected.TryGetValue(file.FullName[PayloadPrefix.Length..], out var hash) ||
                !hash.Equals(Convert.ToHexString(SHA256.HashData(content)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{file.FullName} differs from the published version.");
        }
    }
}
