namespace MediaMatch.Core.Services;

/// <summary>One helper tool run.</summary>
/// <param name="ToolPath">The full path returned by <see cref="IHelperToolLocator.Find"/>.</param>
/// <param name="Arguments">The arguments, one item each and without any quoting.</param>
/// <param name="Timeout">How long the tool may run before it is stopped.</param>
public sealed record HelperToolRequest(
    string ToolPath,
    IReadOnlyList<string> Arguments,
    TimeSpan Timeout)
{
    /// <summary>Extra environment variables for the tool.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } =
        new Dictionary<string, string>();

    /// <summary>The number of characters kept from each output stream. The rest is read and dropped.</summary>
    public int MaxOutputLength { get; init; } = 16 * 1024 * 1024;
}

/// <summary>How a helper tool run ended.</summary>
public enum HelperToolOutcome
{
    /// <summary>The tool ran and exited by itself.</summary>
    Exited,

    /// <summary>The tool couldn't be started.</summary>
    NotStarted,

    /// <summary>The tool ran past its time limit and was stopped.</summary>
    TimedOut
}

/// <summary>The result of a helper tool run.</summary>
public sealed record HelperToolResult(
    HelperToolOutcome Outcome,
    int ExitCode = -1,
    string Output = "",
    string Error = "",
    bool OutputTruncated = false)
{
    /// <summary>Gets whether the tool exited with code 0 and all its output was kept.</summary>
    public bool Succeeded => Outcome is HelperToolOutcome.Exited && ExitCode == 0 && !OutputTruncated;
}

/// <summary>Starts helper tools with an argument list, a time limit and support for cancelling.</summary>
public interface IHelperToolRunner
{
    /// <summary>Runs a tool and collects its output.</summary>
    /// <exception cref="ArgumentException">The tool path isn't a full path.</exception>
    /// <exception cref="OperationCanceledException">The run was cancelled. The tool has been stopped.</exception>
    Task<HelperToolResult> RunAsync(HelperToolRequest request, CancellationToken ct = default);
}
