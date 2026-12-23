using MediaMatch.Core.Configuration;

namespace MediaMatch.Commands;

/// <summary>Executes <c>context get|set|unset|clear|key list</c> through the shared settings repository.</summary>
public sealed class ContextCommandHandler
{
    private readonly ISettingsRepository _repository;
    private readonly AppSettings _effective;
    private readonly IDataSourceCatalog _dataSources;
    private readonly Func<string, string?> _environment;
    private readonly Func<CancellationToken, Task>? _afterSave;

    public string? DiscoveredFileMutationWarning { get; init; }

    /// <param name="repository">The persisted settings store; the only place context writes go.</param>
    /// <param name="effective">This invocation's effective settings (saved, file, and environment layers).</param>
    /// <param name="dataSources">Registered providers used to validate provider keys.</param>
    /// <param name="environment">Reads <c>MEDIAMATCH_&lt;KEY&gt;</c> overrides, or null to ignore them.</param>
    /// <param name="afterSave">Optional callback after a successful write.</param>
    public ContextCommandHandler(
        ISettingsRepository repository,
        AppSettings effective,
        IDataSourceCatalog dataSources,
        Func<string, string?>? environment = null,
        Func<CancellationToken, Task>? afterSave = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(effective);
        ArgumentNullException.ThrowIfNull(dataSources);
        _repository = repository;
        _effective = effective;
        _dataSources = dataSources;
        _environment = environment ?? (_ => null);
        _afterSave = afterSave;
    }

    public Task<CommandExecutionResult> ExecuteAsync(
        CommandRequest request,
        CommandExecutionContext context,
        CancellationToken ct = default) =>
        request switch
        {
            ContextGetRequest get => GetAsync(get, context, ct),
            ContextSetRequest set => SetAsync(set, context, ct),
            ContextUnsetRequest unset => UnsetAsync(unset, context, ct),
            ContextKeyListRequest list => ListKeysAsync(list, context, ct),
            _ => throw new ArgumentException($"Unsupported context request {request.GetType().Name}.", nameof(request))
        };

    private async Task<CommandExecutionResult> GetAsync(
        ContextGetRequest request,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        IReadOnlyList<CommandContextKey> keys;
        if (request.Key is null)
        {
            keys = CommandContextKeys.All;
        }
        else if (CommandContextKeys.Find(request.Key) is { } key)
        {
            keys = [key];
        }
        else
        {
            return UsageError(request.Command, CommandContextKeys.UnknownKeyMessage(request.Key));
        }

        var defaults = new AppSettings();
        var items = keys
            .Select(key =>
            {
                var value = CommandConfigurationKeys.Get(_effective, key.ConfigurationKey);
                var source = !string.IsNullOrWhiteSpace(_environment(key.EnvironmentVariable))
                    ? "environment"
                    : string.Equals(
                        value,
                        CommandConfigurationKeys.Get(defaults, key.ConfigurationKey),
                        StringComparison.Ordinal)
                        ? "default"
                        : "context";
                return new
                {
                    key = key.Name,
                    value = string.IsNullOrEmpty(value) ? null : value,
                    source,
                    environmentVariable = key.EnvironmentVariable
                };
            })
            .ToArray();
        if (IsTable(context))
        {
            var writer = new CommandEventWriter(context);
            foreach (var item in items)
            {
                await writer.WriteMessageAsync(
                    $"{item.key} = {item.value ?? "<not set>"}\t({item.source})",
                    cancellationToken: ct).ConfigureAwait(false);
            }
        }

        return request.Key is null
            ? CommandExecutionResult.SuccessWithItems(request.Command, items)
            : CommandExecutionResult.SuccessWithItems(request.Command, items[0]);
    }

    private async Task<CommandExecutionResult> SetAsync(
        ContextSetRequest request,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        if (CommandContextKeys.Find(request.Key) is not { } key)
            return UsageError(request.Command, CommandContextKeys.UnknownKeyMessage(request.Key));

        var value = request.Value.Trim();
        switch (key.ConfigurationKey)
        {
            case "movie_api":
                if (!_dataSources.TryResolveMovie(value, out var movie))
                {
                    return UsageError(
                        request.Command,
                        $"Invalid provider '{request.Value}' for {key.Name}. Valid IDs: {string.Join(", ", _dataSources.MovieProviders)}.");
                }

                value = movie;
                break;
            case "episode_api":
                if (!_dataSources.TryResolveEpisode(value, out var episode))
                {
                    return UsageError(
                        request.Command,
                        $"Invalid provider '{request.Value}' for {key.Name}. Valid IDs: {string.Join(", ", _dataSources.EpisodeProviders)}.");
                }

                value = episode;
                break;
            case "media_dir" or "movies_root" or "series_root" when value.Length > 0:
                try
                {
                    value = Path.GetFullPath(value, context.WorkingDirectory);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return UsageError(request.Command, $"'{key.Name}' is not a valid path.");
                }

                if (key.ConfigurationKey == "media_dir" && !Directory.Exists(value))
                    return UsageError(request.Command, $"media_dir must be an existing directory: {value}");
                break;
        }

        try
        {
            CommandConfigurationKeys.Set(new AppSettings(), key.ConfigurationKey, value);
        }
        catch (ArgumentException ex)
        {
            return UsageError(request.Command, $"{key.Name}: {StripKey(ex.Message, key)}");
        }

        await _repository
            .UpdateAsync(settings => CommandConfigurationKeys.Set(settings, key.ConfigurationKey, value), ct)
            .ConfigureAwait(false);
        if (_afterSave is not null)
            await _afterSave(ct).ConfigureAwait(false);
        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            new { key = key.Name, value, source = "context" },
            WithOverrideNote([key], $"Saved {key.Name} = {value}."));
    }

    private async Task<CommandExecutionResult> UnsetAsync(
        ContextUnsetRequest request,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        _ = context;
        var keys = new List<CommandContextKey>();
        if (request.All)
        {
            keys.AddRange(CommandContextKeys.All);
        }
        else
        {
            foreach (var name in request.Keys)
            {
                if (CommandContextKeys.Find(name) is not { } key)
                    return UsageError(request.Command, CommandContextKeys.UnknownKeyMessage(name));
                if (!keys.Contains(key))
                    keys.Add(key);
            }
        }

        var defaults = new AppSettings();
        await _repository
            .UpdateAsync(
                settings =>
                {
                    foreach (var key in keys)
                    {
                        CommandConfigurationKeys.Set(
                            settings,
                            key.ConfigurationKey,
                            CommandConfigurationKeys.Get(defaults, key.ConfigurationKey));
                    }
                },
                ct)
            .ConfigureAwait(false);
        if (_afterSave is not null)
            await _afterSave(ct).ConfigureAwait(false);
        return CommandExecutionResult.SuccessWithItems(
            request.Command,
            keys.Select(key => new { key = key.Name, source = "default" }).ToArray(),
            WithOverrideNote(keys, $"Reset {keys.Count} context key(s) to built-in defaults."));
    }

    private static async Task<CommandExecutionResult> ListKeysAsync(
        ContextKeyListRequest request,
        CommandExecutionContext context,
        CancellationToken ct)
    {
        var items = CommandContextKeys.All
            .Select(key => new
            {
                key = key.Name,
                description = key.Description,
                environmentVariable = key.EnvironmentVariable
            })
            .ToArray();
        if (IsTable(context))
        {
            var writer = new CommandEventWriter(context);
            foreach (var item in items)
            {
                await writer.WriteMessageAsync(
                    $"{item.key}\t{item.environmentVariable}\t{item.description}",
                    cancellationToken: ct).ConfigureAwait(false);
            }
        }

        return CommandExecutionResult.SuccessWithItems(request.Command, items);
    }

    private string WithOverrideNote(IEnumerable<CommandContextKey> keys, string message)
    {
        if (DiscoveredFileMutationWarning is not null)
            message += $" {DiscoveredFileMutationWarning}";
        foreach (var key in keys)
        {
            if (!string.IsNullOrWhiteSpace(_environment(key.EnvironmentVariable)))
                message += $" {key.EnvironmentVariable} is set and overrides it for invocations with that environment.";
        }
        return message;
    }

    private static string StripKey(string message, CommandContextKey key) =>
        message.Replace($"'{key.ConfigurationKey}'", $"'{key.Name}'", StringComparison.Ordinal);

    private static CommandExecutionResult UsageError(string command, string message) =>
        CommandExecutionResult.Failure(command, message, MediaMatchExitCodes.UsageOrConfiguration);

    private static bool IsTable(CommandExecutionContext context) =>
        context.OutputOptions.Format == CommandOutputFormat.Table && !context.OutputOptions.Quiet;
}
