using System.ComponentModel;
using MediaMatch.CLI.Infrastructure;
using MediaMatch.Commands;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Providers;
using MediaMatch.Core.Services;
using MediaMatch.Infrastructure.Providers;
using Spectre.Console;

namespace MediaMatch.CLI.Commands;

/// <summary>Command settings for a configuration operation with machine-readable output.</summary>
internal abstract class ConfigOutputSettings
{
    /// <summary>Gets or sets the output format.</summary>
    [Description("Output format: table or json")]
    [DefaultValue("table")]
    public string Format { get; set; } = "table";

    /// <summary>Validates common output settings.</summary>
    protected CliCommandValidation ValidateFormat() =>
        ConfigCommandSupport.IsSupportedFormat(Format)
            ? CliCommandValidation.Success()
            : CliCommandValidation.Error("--format must be either table or json");
}

/// <summary>Command settings for <c>config set</c>.</summary>
internal sealed class ConfigSetSettings : ConfigOutputSettings
{
    /// <summary>Gets or sets the configuration key.</summary>
    [Description("Typed configuration key")]
    public required string Key { get; set; }

    /// <summary>Gets or sets the configuration value.</summary>
    [Description("Value to persist using encrypted storage when sensitive")]
    public required string Value { get; set; }

    /// <inheritdoc />
    public CliCommandValidation Validate()
    {
        var format = ValidateFormat();
        if (!format.Successful)
            return format;

        if (string.IsNullOrWhiteSpace(Key))
            return CliCommandValidation.Error("Configuration key is required");

        try
        {
            var normalized = CliConfigurationKeys.Normalize(Key);
            _ = CliConfigurationKeys.All.Contains(normalized, StringComparer.OrdinalIgnoreCase);
            if (!CliConfigurationKeys.All.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException();
            return CliCommandValidation.Success();
        }
        catch (ArgumentException)
        {
            return CliCommandValidation.Error($"Unsupported configuration key '{Key}'.");
        }
    }
}

/// <summary>Command settings for <c>config get</c>.</summary>
internal sealed class ConfigGetSettings : ConfigOutputSettings
{
    /// <summary>Gets or sets the configuration key.</summary>
    [Description("Typed configuration key")]
    public required string Key { get; set; }

    /// <summary>Gets or sets whether a secret may be shown explicitly.</summary>
    [Description("Reveal a configured secret; disabled by default")]
    public bool Reveal { get; set; }

    internal bool IgnoreConfiguration { get; set; }

    /// <inheritdoc />
    public CliCommandValidation Validate() => ValidateFormat();
}

/// <summary>Command settings for <c>config list</c>.</summary>
internal sealed class ConfigListSettings : ConfigOutputSettings
{
    /// <summary>Gets or sets whether secrets may be shown explicitly.</summary>
    [Description("Reveal configured secrets; disabled by default")]
    public bool Reveal { get; set; }

    internal bool IgnoreConfiguration { get; set; }

    internal bool IsDump { get; set; }

    /// <inheritdoc />
    public CliCommandValidation Validate() => ValidateFormat();
}

/// <summary>Command settings for <c>config check</c>.</summary>
internal sealed class ConfigCheckSettings : ConfigOutputSettings
{
    /// <inheritdoc />
    public CliCommandValidation Validate() => ValidateFormat();
}

/// <summary>Sets a typed shared application setting.</summary>
internal sealed class ConfigSetCommand
{
    private readonly ISettingsRepository _repository;
    private readonly ILiveSettingsService _liveSettings;
    private readonly CommandConfigurationSnapshot _configuration;
    private readonly IHelperToolRunner _helperTools;

    /// <summary>Initializes the command with the production settings services.</summary>
    public ConfigSetCommand(
        ISettingsRepository repository,
        ILiveSettingsService liveSettings,
        CommandConfigurationSnapshot configuration,
        IHelperToolRunner helperTools)
    {
        _repository = repository;
        _liveSettings = liveSettings;
        _configuration = configuration;
        _helperTools = helperTools;
    }

    public async Task<int> ExecuteAsync(
        object? context,
        ConfigSetSettings settings,
        CancellationToken cancellationToken)
    {
        try
        {
            var normalized = CliConfigurationKeys.Normalize(settings.Key);
            await CommandConfigurationKeys
                .CheckHelperToolAsync(normalized, settings.Value, _helperTools, cancellationToken)
                .ConfigureAwait(false);
            await _repository.UpdateAsync(
                current => CliConfigurationKeys.Set(current, normalized, settings.Value),
                cancellationToken).ConfigureAwait(false);
            await _liveSettings.ApplySavedAsync(cancellationToken).ConfigureAwait(false);
            var warning = _configuration.DiscoveredFileMutationWarning;

            if (ConfigCommandSupport.IsJson(settings.Format))
            {
                CliJsonOutput.Write(
                    "config set",
                    "success",
                    CliExitCodes.Success,
                    new { key = normalized, updated = true },
                    message: warning is null
                        ? "Setting saved."
                        : $"Setting saved. {warning}");
            }
            else
            {
                AnsiConsole.MarkupLine(
                    $"[green]Set[/] [blue]{Markup.Escape(normalized)}[/]. " +
                    "[grey]The value is stored in the shared encrypted settings store.[/]");
                if (warning is not null)
                    AnsiConsole.MarkupLine($"[yellow]Warning:[/] {Markup.Escape(warning)}");
            }

            return CliExitCodes.Success;
        }
        catch (ArgumentException ex)
        {
            return ConfigCommandSupport.WriteError(settings.Format, "config set", ex.Message);
        }
    }
}

/// <summary>Reads a typed shared application setting.</summary>
internal sealed class ConfigGetCommand
{
    private readonly AppSettings _appSettings;

    /// <summary>Initializes the command with the production settings repository.</summary>
    public ConfigGetCommand(AppSettings appSettings)
    {
        _appSettings = appSettings;
    }

    public Task<int> ExecuteAsync(
        object? context,
        ConfigGetSettings settings,
        CancellationToken cancellationToken)
    {
        try
        {
            var normalized = CliConfigurationKeys.Normalize(settings.Key);
            var value = CliConfigurationKeys.Get(_appSettings, normalized);
            var display = ConfigCommandSupport.DisplayValue(normalized, value, settings.Reveal);

            if (ConfigCommandSupport.IsJson(settings.Format))
            {
                CliJsonOutput.Write(
                    "config get",
                    "success",
                    CliExitCodes.Success,
                    new { key = normalized, value = display, secret = CliConfigurationKeys.IsSecret(normalized) });
            }
            else
            {
                AnsiConsole.MarkupLine(
                    $"[blue]{Markup.Escape(normalized)}[/] = [yellow]{Markup.Escape(display)}[/]");
            }

            return Task.FromResult(CliExitCodes.Success);
        }
        catch (ArgumentException ex)
        {
            return Task.FromResult(
                ConfigCommandSupport.WriteError(
                    settings.Format,
                    "config get",
                    ex.Message));
        }
    }
}

/// <summary>Lists supported typed application settings.</summary>
internal sealed class ConfigListCommand
{
    private readonly CliPaths _paths;
    private readonly AppSettings _appSettings;

    /// <summary>Initializes the command with the production settings services.</summary>
    public ConfigListCommand(
        CliPaths paths,
        AppSettings appSettings)
    {
        _paths = paths;
        _appSettings = appSettings;
    }

    public Task<int> ExecuteAsync(
        object? context,
        ConfigListSettings settings,
        CancellationToken cancellationToken)
    {
        var reveal = settings.Reveal && !settings.IsDump;
        var values = CliConfigurationKeys.All
            .Select(key => new
            {
                Key = key,
                Value = ConfigCommandSupport.DisplayValue(
                    key,
                    CliConfigurationKeys.Get(_appSettings, key),
                    reveal),
                Secret = CliConfigurationKeys.IsSecret(key)
            })
            .ToArray();

        if (ConfigCommandSupport.IsJson(settings.Format))
        {
            CliJsonOutput.Write(
                settings.IsDump ? "config dump" : "config list",
                "success",
                CliExitCodes.Success,
                values,
                message: settings.IsDump
                    ? $"Configuration dump includes {values.Length} key(s)."
                    : null);
        }
        else
        {
            var table = new Table()
                .Border(TableBorder.Rounded)
                .AddColumn("[bold]Key[/]")
                .AddColumn("[bold]Value[/]");

            foreach (var value in values)
                table.AddRow(Markup.Escape(value.Key), Markup.Escape(value.Value));

            AnsiConsole.Write(table);
            AnsiConsole.MarkupLine(
                $"\n[grey]Settings file: {Markup.Escape(_paths.SettingsFilePath)}[/]");
        }

        return Task.FromResult(CliExitCodes.Success);
    }
}

/// <summary>Reports whether production provider instances received effective credentials.</summary>
internal sealed class ConfigCheckCommand
{
    private readonly IReadOnlyList<IMovieProvider> _movieProviders;
    private readonly IReadOnlyList<IEpisodeProvider> _episodeProviders;
    private readonly IReadOnlyList<ISubtitleProvider> _subtitleProviders;

    /// <summary>Initializes the command from the production provider graph.</summary>
    public ConfigCheckCommand(
        IEnumerable<IMovieProvider> movieProviders,
        IEnumerable<IEpisodeProvider> episodeProviders,
        IEnumerable<ISubtitleProvider> subtitleProviders)
    {
        _movieProviders = movieProviders.ToList();
        _episodeProviders = episodeProviders.ToList();
        _subtitleProviders = subtitleProviders.ToList();
    }

    public int Execute(
        object? context,
        ConfigCheckSettings settings,
        CancellationToken cancellationToken)
    {
        var providers = new[]
        {
            new
            {
                name = "tmdb",
                configured = _movieProviders.OfType<TmdbMovieProvider>().Any(provider => provider.IsConfigured)
            },
            new
            {
                name = "omdb",
                configured = _movieProviders.OfType<OmdbMovieProvider>().Any(provider => provider.IsConfigured)
            },
            new
            {
                name = "tvdb",
                configured = _episodeProviders.OfType<TvdbEpisodeProvider>().Any(provider => provider.IsConfigured)
            },
            new
            {
                name = "tvmaze",
                configured = _episodeProviders.OfType<TvMazeEpisodeProvider>().Any(provider => provider.IsConfigured)
            },
            new
            {
                name = "wikidata",
                configured = _movieProviders.OfType<WikidataMovieProvider>().Any(provider => provider.IsConfigured)
            },
            new
            {
                name = "opensubtitles",
                configured = _subtitleProviders.OfType<OpenSubtitlesProvider>().Any(provider => provider.IsConfigured)
            }
        };

        if (ConfigCommandSupport.IsJson(settings.Format))
        {
            CliJsonOutput.Write(
                "config check",
                "success",
                CliExitCodes.Success,
                providers);
        }
        else
        {
            var table = new Table()
                .AddColumn("Provider")
                .AddColumn("Configured");
            foreach (var provider in providers)
                table.AddRow(
                    provider.name,
                    provider.configured ? "[green]yes[/]" : "[yellow]no[/]");
            AnsiConsole.Write(table);
        }

        return CliExitCodes.Success;
    }
}

internal static class ConfigCommandSupport
{
    internal static bool IsJson(string format) =>
        format.Equals("json", StringComparison.OrdinalIgnoreCase);

    internal static bool IsSupportedFormat(string format) =>
        IsJson(format) || format.Equals("table", StringComparison.OrdinalIgnoreCase);

    internal static string DisplayValue(string key, string value, bool reveal)
    {
        if (string.IsNullOrEmpty(value))
            return "<not set>";
        if (!CliConfigurationKeys.IsSecret(key) || reveal)
            return value;
        return "****";
    }

    internal static int WriteError(string format, string command, string message)
    {
        if (IsJson(format))
            CliJsonOutput.WriteError(command, message);
        else
            Console.Error.WriteLine($"Error: {message}");
        return CliExitCodes.UsageOrConfiguration;
    }
}
