namespace MediaMatch.Core.Services;

/// <summary>Checks that a file can be used as a helper tool.</summary>
public static class HelperToolCheck
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>Gets the tool's program name without an extension.</summary>
    public static string GetName(HelperTool tool) => tool switch
    {
        HelperTool.Ffprobe => "ffprobe",
        HelperTool.Ffmpeg => "ffmpeg",
        HelperTool.Fpcalc => "fpcalc",
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    /// <summary>Returns whether the path is a full path to an existing program.</summary>
    public static bool IsProgram(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
            return false;
        if (OperatingSystem.IsWindows())
            return Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase);

        try
        {
            const UnixFileMode execute =
                UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(path) & execute) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Starts the program and returns whether it reports itself as the expected tool.</summary>
    public static async Task<bool> WorksAsync(
        IHelperToolRunner runner,
        HelperTool tool,
        string? path,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(runner);
        if (!IsProgram(path))
            return false;

        var result = await runner
            .RunAsync(new HelperToolRequest(path!, ["-version"], Timeout), ct)
            .ConfigureAwait(false);
        return result.Succeeded &&
            result.Output.StartsWith($"{GetName(tool)} version", StringComparison.OrdinalIgnoreCase);
    }
}
