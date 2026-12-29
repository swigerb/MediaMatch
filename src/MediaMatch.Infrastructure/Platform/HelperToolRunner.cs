using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Platform;

/// <summary>Starts helper tools by full path and stops them on a timeout or when cancelled.</summary>
public sealed class HelperToolRunner : IHelperToolRunner
{
    private readonly ILogger<HelperToolRunner> _logger;

    /// <summary>Initializes the runner.</summary>
    public HelperToolRunner(ILogger<HelperToolRunner>? logger = null)
    {
        _logger = logger ?? NullLogger<HelperToolRunner>.Instance;
    }

    /// <inheritdoc />
    public async Task<HelperToolResult> RunAsync(HelperToolRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Path.IsPathFullyQualified(request.ToolPath))
            throw new ArgumentException("A helper tool must be started by its full path.", nameof(request));
        ct.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo(request.ToolPath)
        {
            WorkingDirectory = Path.GetDirectoryName(request.ToolPath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in request.Arguments)
            startInfo.ArgumentList.Add(argument);
        foreach (var (name, value) in request.Environment)
            startInfo.Environment[name] = value;

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Helper tool {Tool} could not be started", request.ToolPath);
            return new HelperToolResult(HelperToolOutcome.NotStarted);
        }

        // The limit covers the output too, because a child process can keep it open after the tool exits.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(request.Timeout);
        var output = ReadAsync(process.StandardOutput, request.MaxOutputLength);
        var error = ReadAsync(process.StandardError, request.MaxOutputLength);
        var finished = Task.WhenAll(output, error, process.WaitForExitAsync(limit.Token));
        try
        {
            CloseInput(process);
            await finished.WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            Stop(process);
            _ = finished.ContinueWith(
                static task => task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            ct.ThrowIfCancellationRequested();
            if (ex is IOException)
            {
                _logger.LogWarning(ex, "Output of helper tool {Tool} could not be read", request.ToolPath);
                return new HelperToolResult(HelperToolOutcome.Exited);
            }

            _logger.LogWarning(
                "Helper tool {Tool} was stopped after {Seconds} seconds",
                request.ToolPath,
                request.Timeout.TotalSeconds);
            return new HelperToolResult(HelperToolOutcome.TimedOut);
        }

        var (outputText, truncated) = await output.ConfigureAwait(false);
        var (errorText, _) = await error.ConfigureAwait(false);
        return new HelperToolResult(
            HelperToolOutcome.Exited, process.ExitCode, outputText, errorText, truncated);
    }

    private static async Task<(string Text, bool Truncated)> ReadAsync(StreamReader reader, int maxLength)
    {
        var text = new StringBuilder();
        var buffer = new char[8192];
        var truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            var kept = Math.Min(read, maxLength - text.Length);
            text.Append(buffer, 0, kept);
            truncated |= kept < read;
        }

        return (text.ToString(), truncated);
    }

    private static void CloseInput(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The tool has already exited.
        }
    }

    private void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is
            InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            _logger.LogDebug(ex, "Helper tool had already exited or could not be stopped completely");
        }
    }
}
