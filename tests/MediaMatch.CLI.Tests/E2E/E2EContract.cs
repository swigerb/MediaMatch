using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;

namespace MediaMatch.CLI.Tests.E2E;

/// <summary>Committed schemas and snapshots plus the shared stdout contract assertions.</summary>
internal static class E2EContract
{
    public const string UpdateSnapshotsVariable = "MEDIAMATCH_E2E_UPDATE_SNAPSHOTS";

    private static readonly ConcurrentDictionary<string, JsonElement> Schemas = new(StringComparer.Ordinal);
    private static readonly object SnapshotGate = new();

    public static string AssetDirectory { get; } = FindAssetDirectory();

    public static JsonElement Schema(string name) =>
        Schemas.GetOrAdd(name, key =>
        {
            using var document = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(AssetDirectory, "Schemas", $"{key}.schema.json")));
            return document.RootElement.Clone();
        });

    public static void ShouldMatchSchema(JsonElement instance, string schemaName, string because)
    {
        var errors = JsonSchemaSubset.Validate(Schema(schemaName), instance);
        errors.Should().BeEmpty($"{because} must match {schemaName}.schema.json; instance: {instance.GetRawText()}");
    }

    /// <summary>
    /// Asserts stdout is exactly one ANSI-free JSON document matching the envelope schema and the
    /// process exit code, and returns it.
    /// </summary>
    public static JsonElement Envelope(CliRun run, string because)
    {
        run.StandardOutput.Should().NotContain("\u001b", $"{because}: JSON stdout carries no ANSI styling");
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(run.StandardOutput);
        }
        catch (JsonException ex)
        {
            throw new Xunit.Sdk.XunitException(
                $"{because}: stdout must be exactly one JSON document ({ex.Message}).{Environment.NewLine}{run}");
        }

        using (document)
        {
            var envelope = document.RootElement.Clone();
            ShouldMatchSchema(envelope, "envelope", because);
            envelope.GetProperty("exitCode").GetInt32().Should().Be(run.ExitCode, because);
            var expectedStatus = run.ExitCode switch
            {
                0 => "success",
                130 => "cancelled",
                _ => "error"
            };
            var errors = envelope.GetProperty("errors");
            var items = envelope.GetProperty("items");
            if (run.ExitCode != 0 && errors.GetArrayLength() == 0)
            {
                run.ExitCode.Should().Be(1, because);
                envelope.GetProperty("command").GetString().Should().Be("rename", because);
                if (items.ValueKind == JsonValueKind.Object)
                    items = items.GetProperty("items");
                var failed = items.EnumerateArray().Where(row => !row.GetProperty("success").GetBoolean()).ToArray();
                failed.Should().NotBeEmpty(because);
                foreach (var row in failed)
                    row.GetProperty("warnings").GetArrayLength().Should().BePositive(because);
                if (failed.Length < items.GetArrayLength())
                    expectedStatus = "partial";
            }
            else if (run.ExitCode is 1 or 2 && envelope.GetProperty("command").GetString() == "subtitle" &&
                     items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > 0)
            {
                expectedStatus = "partial";
            }
            envelope.GetProperty("status").GetString().Should().Be(expectedStatus, because);
            return envelope;
        }
    }

    /// <summary>Gets the keys recorded in the committed error-message snapshot.</summary>
    public static IReadOnlyCollection<string> SnapshotKeys()
    {
        var path = Path.Combine(AssetDirectory, "Snapshots", "error-messages.json");
        return File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!.Keys
            : [];
    }

    /// <summary>Compares a normalized failure message with the committed agent-facing snapshot.</summary>
    public static void ShouldMatchErrorSnapshot(string key, string actual)
    {
        var path = Path.Combine(AssetDirectory, "Snapshots", "error-messages.json");
        lock (SnapshotGate)
        {
            var snapshots = File.Exists(path)
                ? JsonSerializer.Deserialize<SortedDictionary<string, string>>(File.ReadAllText(path))!
                : new SortedDictionary<string, string>(StringComparer.Ordinal);
            if (Environment.GetEnvironmentVariable(UpdateSnapshotsVariable) == "1")
            {
                snapshots[key] = actual;
                File.WriteAllText(
                    path,
                    JsonSerializer.Serialize(
                        new SortedDictionary<string, string>(snapshots, StringComparer.Ordinal),
                        new JsonSerializerOptions
                        {
                            WriteIndented = true,
                            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                        }) + "\n");
                return;
            }

            snapshots.Should().ContainKey(
                key,
                $"every exit 1/2 message is snapshotted; run with {UpdateSnapshotsVariable}=1 to record it");
            actual.Should().Be(snapshots[key], $"the {key} failure message is an agent-facing contract");
        }
    }

    private static string FindAssetDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "tests", "MediaMatch.CLI.Tests", "E2E");
            if (Directory.Exists(Path.Combine(candidate, "Schemas")))
                return candidate;
        }

        throw new DirectoryNotFoundException("Could not locate tests/MediaMatch.CLI.Tests/E2E from the test output.");
    }
}
