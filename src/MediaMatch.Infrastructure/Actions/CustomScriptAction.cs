using MediaMatch.Core.Models;
using MediaMatch.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Infrastructure.Actions;

/// <summary>
/// Post-process action that runs an arbitrary PowerShell/bash script with environment variables
/// providing context about the renamed file.
/// </summary>
public sealed class CustomScriptAction : IPostProcessAction
{
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromMinutes(30);

    private readonly string _scriptPath;
    private readonly IHelperToolLocator _tools;
    private readonly IHelperToolRunner _runner;
    private readonly ILogger<CustomScriptAction> _logger;

    /// <inheritdoc />
    public string Name => "custom-script";

    /// <inheritdoc />
    public bool IsAvailable => !string.IsNullOrWhiteSpace(_scriptPath) && File.Exists(_scriptPath);

    /// <summary>
    /// Initializes a new instance of the <see cref="CustomScriptAction"/> class.
    /// </summary>
    /// <param name="scriptPath">The absolute path to the script file to execute.</param>
    /// <param name="tools">Finds the script shell.</param>
    /// <param name="runner">Starts the script shell.</param>
    /// <param name="logger">Optional logger for diagnostics.</param>
    public CustomScriptAction(
        string scriptPath,
        IHelperToolLocator tools,
        IHelperToolRunner runner,
        ILogger<CustomScriptAction>? logger = null)
    {
        _tools = tools;
        _runner = runner;
        _scriptPath = scriptPath;
        _logger = logger ?? NullLogger<CustomScriptAction>.Instance;
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(FileOrganizationResult result, CancellationToken ct = default)
    {
        if (!IsAvailable)
        {
            _logger.LogWarning("Custom script skipped — script not found: {Path}", _scriptPath);
            return;
        }

        if (_tools.Find(HelperTool.ScriptShell) is not { } shell)
        {
            _logger.LogWarning("Custom script skipped — no script shell found");
            return;
        }

        var filePath = Path.GetFullPath(result.NewPath ?? result.OriginalPath);
        var scriptPath = Path.GetFullPath(_scriptPath);
        var run = await _runner.RunAsync(
            new HelperToolRequest(
                shell,
                OperatingSystem.IsWindows()
                    ? ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath]
                    : [scriptPath],
                ScriptTimeout)
            {
                Environment = new Dictionary<string, string>
                {
                    ["MEDIAMATCH_FILE"] = filePath,
                    ["MEDIAMATCH_TYPE"] = result.MediaType.ToString(),
                    ["MEDIAMATCH_TITLE"] = Path.GetFileNameWithoutExtension(filePath),
                    ["MEDIAMATCH_ORIGINAL"] = Path.GetFullPath(result.OriginalPath),
                    ["MEDIAMATCH_SUCCESS"] = result.Success.ToString()
                }
            },
            ct).ConfigureAwait(false);

        if (run.Outcome is HelperToolOutcome.Exited && run.ExitCode == 0)
        {
            _logger.LogInformation("Custom script completed for {File}", filePath);
            if (!string.IsNullOrWhiteSpace(run.Output))
                _logger.LogDebug("Script output: {Output}", run.Output.Trim());
        }
        else
        {
            _logger.LogWarning(
                "Custom script failed for {File} ({Outcome}, exit code {Code}): {Error}",
                filePath,
                run.Outcome,
                run.ExitCode,
                run.Error.Trim());
        }
    }
}
