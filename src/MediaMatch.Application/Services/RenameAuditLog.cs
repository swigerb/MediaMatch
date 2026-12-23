using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaMatch.Application.Services;

/// <summary>Audit events recorded in <c>rename-audit.jsonl</c>.</summary>
public static class RenameAuditEvents
{
    public const string Plan = "plan";
    public const string Apply = "apply";
    public const string Undo = "undo";
}

/// <summary>Hosts that write audit records.</summary>
public static class RenameAuditHosts
{
    public const string Cli = "cli";
    public const string Console = "console";
    public const string Gui = "gui";
}

/// <summary>One file outcome inside an audit record.</summary>
public sealed record RenameAuditItem(
    string From,
    string? To,
    string Action,
    string Result);

/// <summary>One append-only line in <c>rename-audit.jsonl</c> (schema version 1).</summary>
public sealed record RenameAuditRecord(
    DateTimeOffset Ts,
    Guid BatchId,
    string Event,
    string Host,
    string CliVersion,
    IReadOnlyList<RenameAuditItem> Items,
    int ExitCode)
{
    public const int CurrentSchema = 1;

    public int Schema { get; init; } = CurrentSchema;
}

/// <summary>Appends redaction-free rename audit records (paths and outcomes only, never credentials).</summary>
public interface IRenameAuditLog
{
    /// <summary>Gets the active audit file path.</summary>
    string FilePath { get; }

    /// <summary>Appends exactly one line for <paramref name="record"/>.</summary>
    Task AppendAsync(RenameAuditRecord record, CancellationToken ct = default);
}

/// <summary>
/// Append-only JSON Lines audit log stored beside <c>undo.json</c>. When the active file would
/// exceed <see cref="MaxBytes"/> it is renamed to <c>rename-audit.1.jsonl</c> (older generations
/// shift up to <see cref="RetainedGenerations"/>) and a new file is started. Lines are never edited.
/// </summary>
public sealed class RenameAuditLog : IRenameAuditLog
{
    public const string FileName = "rename-audit.jsonl";
    public const long DefaultMaxBytes = 10 * 1024 * 1024;
    public const int DefaultRetainedGenerations = 5;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private static readonly SemaphoreSlim Gate = new(1, 1);

    public RenameAuditLog(
        string directory,
        long maxBytes = DefaultMaxBytes,
        int retainedGenerations = DefaultRetainedGenerations)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1024);
        ArgumentOutOfRangeException.ThrowIfLessThan(retainedGenerations, 1);
        FilePath = Path.Combine(Path.GetFullPath(directory), FileName);
        MaxBytes = maxBytes;
        RetainedGenerations = retainedGenerations;
    }

    public string FilePath { get; }

    public long MaxBytes { get; }

    public int RetainedGenerations { get; }

    /// <summary>Serializes a record as a single JSON line without a trailing newline.</summary>
    public static string Serialize(RenameAuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return JsonSerializer.Serialize(
            new
            {
                schema = record.Schema,
                ts = record.Ts.ToUniversalTime(),
                batchId = record.BatchId,
                @event = record.Event,
                host = record.Host,
                cliVersion = record.CliVersion,
                items = record.Items,
                exitCode = record.ExitCode
            },
            Options);
    }

    public async Task AppendAsync(RenameAuditRecord record, CancellationToken ct = default)
    {
        var line = Serialize(record) + "\n";
        var bytes = System.Text.Encoding.UTF8.GetBytes(line);
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    RotateIfNeeded(bytes.Length);
                    await using var stream = new FileStream(
                        FilePath,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.Read,
                        bufferSize: 4096,
                        FileOptions.WriteThrough);
                    await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                    return;
                }
                catch (IOException) when (attempt < 10)
                {
                    // Another process may be appending or rotating; retry briefly.
                    await Task.Delay(25 * (attempt + 1), ct).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private void RotateIfNeeded(int incomingBytes)
    {
        var current = new FileInfo(FilePath);
        if (!current.Exists || current.Length + incomingBytes <= MaxBytes)
            return;

        var oldest = Generation(RetainedGenerations);
        if (File.Exists(oldest))
            File.Delete(oldest);
        for (var generation = RetainedGenerations - 1; generation >= 1; generation--)
        {
            var source = Generation(generation);
            if (File.Exists(source))
                File.Move(source, Generation(generation + 1));
        }

        File.Move(FilePath, Generation(1));
    }

    private string Generation(int generation) =>
        Path.Combine(
            Path.GetDirectoryName(FilePath)!,
            $"{Path.GetFileNameWithoutExtension(FileName)}.{generation}.jsonl");
}
