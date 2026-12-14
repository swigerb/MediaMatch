using System.ComponentModel;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Core.Configuration;
using Spectre.Console;

namespace MediaMatch.CLI.Commands;

internal sealed class ConfigRecoveryShowSettings : ConfigOutputSettings
{
    [Description("Reveal supported secret values explicitly; unsupported keys remain masked")]
    public bool Reveal { get; set; }

    public CliCommandValidation Validate() => ValidateFormat();
}

internal sealed class ConfigRecoveryShowCommand
{
    private readonly ISettingsEncryption _encryption;
    private readonly CliPaths _paths;

    public ConfigRecoveryShowCommand(
        ISettingsEncryption encryption,
        CliPaths paths)
    {
        _encryption = encryption;
        _paths = paths;
    }

    public async Task<int> ExecuteAsync(
        object? context,
        ConfigRecoveryShowSettings settings,
        CancellationToken cancellationToken)
    {
        try
        {
            var entries = await LegacyCliConfigurationRecovery
                .ReadAsync(_encryption, _paths, cancellationToken)
                .ConfigureAwait(false);
            var items = entries.Select(entry => new
            {
                recoveryFile = entry.RecoveryFile,
                key = entry.Key,
                normalizedKey = entry.Supported ? entry.NormalizedKey : null,
                status = entry.Supported ? "conflict-or-invalid" : "unsupported",
                value = DisplayValue(entry, settings.Reveal),
                secret = entry.Secret
            }).ToArray();

            if (ConfigCommandSupport.IsJson(settings.Format))
            {
                CliJsonOutput.Write(
                    "config recovery show",
                    "success",
                    CliExitCodes.Success,
                    items,
                    message: items.Length == 0
                        ? "No encrypted legacy recovery files are present."
                        : "Values are inspection-only and are never restored automatically.");
            }
            else
            {
                if (items.Length == 0)
                {
                    AnsiConsole.MarkupLine("[grey]No encrypted legacy recovery files are present.[/]");
                }
                else
                {
                    var table = new Table()
                        .Border(TableBorder.Rounded)
                        .AddColumn("[bold]Recovery[/]")
                        .AddColumn("[bold]Key[/]")
                        .AddColumn("[bold]Status[/]")
                        .AddColumn("[bold]Value[/]");
                    foreach (var item in items)
                    {
                        table.AddRow(
                            Markup.Escape(item.recoveryFile),
                            Markup.Escape(item.key),
                            Markup.Escape(item.status),
                            Markup.Escape(item.value));
                    }

                    AnsiConsole.Write(table);
                    AnsiConsole.MarkupLine(
                        "[grey]Inspection only: unsupported or invalid values are not restored automatically.[/]");
                }
            }

            return CliExitCodes.Success;
        }
        catch (SettingsPersistenceException ex)
        {
            return ConfigCommandSupport.WriteError(
                settings.Format,
                "config recovery show",
                ex.Message);
        }
    }

    private static string DisplayValue(
        LegacyCliConfigurationRecoveryEntry entry,
        bool reveal) =>
        entry.Secret && (!reveal || !entry.Supported)
            ? "****"
            : entry.Value;
}
