using System.ComponentModel;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Infrastructure.Caching;
using Spectre.Console;

namespace MediaMatch.CLI.Commands;

internal sealed class CacheClearSettings
{
    [Description("Output format: table or json")]
    [DefaultValue("table")]
    public string Format { get; set; } = "table";

    public CliCommandValidation Validate() =>
        Format.Equals("table", StringComparison.OrdinalIgnoreCase) ||
        Format.Equals("json", StringComparison.OrdinalIgnoreCase)
            ? CliCommandValidation.Success()
            : CliCommandValidation.Error("--format must be either table or json");
}

internal sealed class CacheClearCommand(MetadataCache cache)
{
    public async Task<int> ExecuteAsync(
        object? context,
        CacheClearSettings settings,
        CancellationToken cancellationToken)
    {
        var cleared = await cache.ClearAsync(cancellationToken).ConfigureAwait(false);
        var exitCode = cleared ? CliExitCodes.Success : CliExitCodes.Failure;
        var message = cleared
            ? "Metadata cache cleared."
            : "Metadata cache could not be completely cleared. See diagnostics and retry when it is accessible.";
        if (settings.Format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            CliJsonOutput.Write("cache clear", cleared ? "success" : "error", exitCode,
                items: new { Cleared = cleared }, errors: cleared ? [] : [message], message: message);
        }
        else
        {
            AnsiConsole.WriteLine(message);
        }
        return exitCode;
    }
}
