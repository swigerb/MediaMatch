using System.CommandLine;
using System.CommandLine.Parsing;
using MediaMatch.Application.MissingEpisodes;

namespace MediaMatch.Commands;

public sealed partial class MediaMatchCommandLine
{
    private void AddParityCommands(
        RootCommand root,
        CommonOptions common,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        Task<int> Run(CommandRequest request, CancellationToken cancellationToken) =>
            ExecuteAsync(request, operationId, workingDirectory, output, interaction, cancellationToken);

        root.Add(CreateHistoryCommand(common, Run));
        root.Add(CreateContextCommand(common, Run));
        root.Add(CreateTemplateCommand(common, Run));
        root.Add(CreatePresetCommand(common, Run));
        root.Add(CreateLookupCommand(common, Run));
        root.Add(CreateMissingCommand(common, Run));

        var info = new Command("info", "Show version, runtime, install method and data paths (no secrets).");
        info.SetAction((parseResult, cancellationToken) =>
            Run(new InfoRequest(CreateOutputOptions(parseResult, common)), cancellationToken));
        root.Add(info);

        var check = new Option<bool>("--check")
        {
            Description = "Only report whether a newer release is available."
        };
        var upgrade = new Command(
            "upgrade",
            "Check GitHub Releases and print the upgrade command for this install method. Never runs elevated or silently.");
        upgrade.Add(check);
        upgrade.SetAction((parseResult, cancellationToken) =>
            Run(
                new UpgradeRequest(parseResult.GetValue(check), CreateOutputOptions(parseResult, common)),
                cancellationToken));
        root.Add(upgrade);
    }

    private static Command CreateHistoryCommand(
        CommonOptions common,
        Func<CommandRequest, CancellationToken, Task<int>> run)
    {
        var history = new Command("history", "Browse, export, or clear grouped rename history.");

        var limit = new Option<int?>("--limit") { Description = "Maximum number of batches to list." };
        var list = new Command("list", "List rename batches, newest first.");
        list.Add(limit);
        list.Validators.Add(result =>
        {
            if (result.GetValue(limit) is < 1)
                result.AddError("--limit must be at least 1.");
        });
        list.SetAction((parseResult, cancellationToken) =>
            run(
                new HistoryListRequest(parseResult.GetValue(limit), CreateOutputOptions(parseResult, common)),
                cancellationToken));

        var batchId = new Argument<Guid>("batch-id") { Description = "Batch (undo session) identifier." };
        var show = new Command("show", "Show the files in one rename batch.");
        show.Add(batchId);
        show.SetAction((parseResult, cancellationToken) =>
            run(
                new HistoryShowRequest(parseResult.GetValue(batchId), CreateOutputOptions(parseResult, common)),
                cancellationToken));

        var destination = new Option<string>("--to")
        {
            Description = "Write the export to this file instead of standard output (never overwrites)."
        };
        var exportFormat = new Option<string>("--export-format")
        {
            Description = "Export format: json or csv (default: from --to extension, otherwise json).",
            HelpName = "json|csv"
        };
        exportFormat.CompletionSources.Add("json", "csv");
        var export = new Command("export", "Export the complete rename history as JSON or CSV.");
        export.Add(destination);
        export.Add(exportFormat);
        export.Validators.Add(result =>
        {
            var value = result.GetValue(exportFormat);
            if (value is not null && value is not ("json" or "csv"))
                result.AddError("--export-format must be json or csv.");
            if (result.GetValue(destination) is { } path && string.IsNullOrWhiteSpace(path))
                result.AddError("--to requires a non-empty file path.");
        });
        export.SetAction((parseResult, cancellationToken) =>
        {
            var path = parseResult.GetValue(destination);
            var format = parseResult.GetValue(exportFormat) ??
                (path?.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) == true ? "csv" : "json");
            return run(
                new HistoryExportRequest(path, format, CreateOutputOptions(parseResult, common)),
                cancellationToken);
        });

        var yes = new Option<bool>("--yes", "-y", "--confirm")
        {
            Description = "Clear history without prompting. Cleared batches can no longer be undone."
        };
        var clear = new Command("clear", "Clear all rename history (removes undo ability).");
        clear.Add(yes);
        clear.SetAction((parseResult, cancellationToken) =>
            run(
                new HistoryClearRequest(parseResult.GetValue(yes), CreateOutputOptions(parseResult, common)),
                cancellationToken));

        history.Add(list);
        history.Add(show);
        history.Add(export);
        history.Add(clear);
        return history;
    }

    private static Command CreateContextCommand(
        CommonOptions common,
        Func<CommandRequest, CancellationToken, Task<int>> run)
    {
        var context = new Command(
            "context",
            "View or change saved defaults (precedence: flag > MEDIAMATCH_<KEY> environment > context > built-in).");

        Argument<string> KeyArgument(ArgumentArity arity)
        {
            var argument = new Argument<string>("key")
            {
                Description = $"Context key: {string.Join(", ", CommandContextKeys.Names)}.",
                Arity = arity
            };
            argument.CompletionSources.Add(CommandContextKeys.Names.ToArray());
            return argument;
        }

        var getKey = KeyArgument(ArgumentArity.ZeroOrOne);
        var get = new Command("get", "Show effective context values and their source.");
        get.Add(getKey);
        get.SetAction((parseResult, cancellationToken) =>
            run(
                new ContextGetRequest(parseResult.GetValue(getKey), CreateOutputOptions(parseResult, common)),
                cancellationToken));

        var setKey = KeyArgument(ArgumentArity.ExactlyOne);
        var setValue = new Argument<string>("value") { Description = "Value to save." };
        var set = new Command("set", "Save a context value.");
        set.Add(setKey);
        set.Add(setValue);
        set.SetAction((parseResult, cancellationToken) =>
            run(
                new ContextSetRequest(
                    parseResult.GetValue(setKey)!,
                    parseResult.GetValue(setValue)!,
                    CreateOutputOptions(parseResult, common)),
                cancellationToken));

        var unsetKeys = new Argument<string[]>("keys")
        {
            Description = "Context keys to reset.",
            Arity = ArgumentArity.ZeroOrMore
        };
        unsetKeys.CompletionSources.Add(CommandContextKeys.Names.ToArray());
        var all = new Option<bool>("--all") { Description = "Reset every context key." };
        var unset = new Command("unset", "Reset context keys to their built-in defaults.");
        unset.Add(unsetKeys);
        unset.Add(all);
        unset.Validators.Add(result =>
        {
            var keys = result.GetValue(unsetKeys) ?? [];
            var allKeys = result.GetValue(all);
            if (keys.Length == 0 && !allKeys)
                result.AddError("Specify at least one key or --all.");
            if (keys.Length > 0 && allKeys)
                result.AddError("--all cannot be combined with explicit keys.");
        });
        unset.SetAction((parseResult, cancellationToken) =>
            run(
                new ContextUnsetRequest(
                    parseResult.GetValue(unsetKeys) ?? [],
                    parseResult.GetValue(all),
                    CreateOutputOptions(parseResult, common)),
                cancellationToken));

        var clear = new Command("clear", "Reset every context key (alias of 'context unset --all').");
        clear.SetAction((parseResult, cancellationToken) =>
            run(
                new ContextUnsetRequest([], All: true, CreateOutputOptions(parseResult, common))
                {
                    Command = "context clear"
                },
                cancellationToken));

        var keyList = new Command("list", "List supported context keys.");
        keyList.SetAction((parseResult, cancellationToken) =>
            run(new ContextKeyListRequest(CreateOutputOptions(parseResult, common)), cancellationToken));
        var key = new Command("key", "Discover context keys.");
        key.Add(keyList);

        context.Add(get);
        context.Add(set);
        context.Add(unset);
        context.Add(clear);
        context.Add(key);
        return context;
    }

    private static Command CreateTemplateCommand(
        CommonOptions common,
        Func<CommandRequest, CancellationToken, Task<int>> run)
    {
        var template = new Command("template", "Validate rename templates offline.");
        var expression = new Argument<string>("expression") { Description = "Rename template to evaluate." };
        var sample = new Option<string>("--sample")
        {
            Description = "Sample metadata: movie, episode, music, or a media file name to parse (default: movie).",
            DefaultValueFactory = _ => "movie"
        };
        sample.CompletionSources.Add("movie", "episode", "music");
        var test = new Command("test", "Render a template against sample metadata without network or file changes.");
        test.Add(expression);
        test.Add(sample);
        test.Validators.Add(result =>
        {
            if (string.IsNullOrWhiteSpace(result.GetValue(expression)))
                result.AddError("The template expression cannot be empty.");
        });
        test.SetAction((parseResult, cancellationToken) =>
            run(
                new TemplateTestRequest(
                    parseResult.GetValue(expression)!,
                    parseResult.GetValue(sample) ?? "movie",
                    CreateOutputOptions(parseResult, common)),
                cancellationToken));
        template.Add(test);
        return template;
    }

    private Command CreatePresetCommand(
        CommonOptions common,
        Func<CommandRequest, CancellationToken, Task<int>> run)
    {
        var preset = new Command("preset", "Inspect saved rename presets.");
        var list = new Command("list", "List saved presets.");
        list.SetAction((parseResult, cancellationToken) =>
            run(new PresetListRequest(CreateOutputOptions(parseResult, common)), cancellationToken));
        var name = new Argument<string>("name") { Description = "Preset name." };
        name.CompletionSources.Add(PresetNames.ToArray());
        var show = new Command("show", "Show one saved preset.");
        show.Add(name);
        show.SetAction((parseResult, cancellationToken) =>
            run(
                new PresetShowRequest(parseResult.GetValue(name)!, CreateOutputOptions(parseResult, common)),
                cancellationToken));
        preset.Add(list);
        preset.Add(show);
        return preset;
    }

    private static Command CreateMissingCommand(
        CommonOptions common,
        Func<CommandRequest, CancellationToken, Task<int>> run)
    {
        var missing = new Command(
            "missing",
            "List the episodes that a TV library lacks, including subfolders. Never changes files.");
        var paths = new Argument<string[]>("paths")
        {
            Description = "Library, show or season folders to check.",
            Arity = ArgumentArity.ZeroOrMore
        };
        var path = PathOption();
        var provider = new Option<string>("--provider")
        {
            Description = $"Service with the episode lists: {string.Join(", ", MissingEpisodesSupport.ProviderIds)} (default: the first configured one)."
        };
        provider.CompletionSources.Add(MissingEpisodesSupport.ProviderIds.ToArray());
        var seriesId = StringOption(
            "--series-id",
            "The service's series identifier, when every file belongs to that show.");
        var order = new Option<string>("--order")
        {
            Description = "Episode order that the file names follow: airdate, dvd (TheTVDB only), or absolute (default: airdate).",
            HelpName = string.Join('|', MissingEpisodesCommandHandler.OrderNames)
        };
        order.CompletionSources.Add(MissingEpisodesCommandHandler.OrderNames.ToArray());
        var specials = new Option<bool>("--specials")
        {
            Description = "Also list missing specials."
        };
        var destination = StringOption(
            "--to",
            "Write the list to this new file as JSON or CSV (never overwrites).");
        var exportFormat = new Option<string>("--export-format")
        {
            Description = "Format for --to: json or csv (default: from the file extension, otherwise json).",
            HelpName = "json|csv"
        };
        exportFormat.CompletionSources.Add("json", "csv");
        missing.Add(paths);
        missing.Add(path);
        missing.Add(provider);
        missing.Add(seriesId);
        missing.Add(order);
        missing.Add(specials);
        missing.Add(destination);
        missing.Add(exportFormat);
        missing.SetAction((parseResult, cancellationToken) =>
        {
            var file = parseResult.GetValue(destination);
            return run(
                new MissingEpisodesCommandRequest(
                    CombinePaths(parseResult.GetValue(paths), parseResult.GetValue(path)),
                    parseResult.GetValue(provider),
                    parseResult.GetValue(seriesId),
                    parseResult.GetValue(order) ?? "airdate",
                    parseResult.GetValue(specials),
                    file,
                    parseResult.GetValue(exportFormat) ??
                        (file?.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) == true ? "csv" : "json"),
                    CreateOutputOptions(parseResult, common)),
                cancellationToken);
        });
        return missing;
    }

    private Command CreateLookupCommand(
        CommonOptions common,
        Func<CommandRequest, CancellationToken, Task<int>> run)
    {
        var lookup = new Command(
            "lookup",
            "Read-only provider search to choose --candidate or --id-* values. Never changes files.");

        Option<string> ProviderOption(IReadOnlyList<string> providers)
        {
            var option = new Option<string>("--provider")
            {
                Description = $"Registered provider. Valid IDs: {string.Join(", ", providers)}."
            };
            option.CompletionSources.Add(providers.ToArray());
            return option;
        }

        Option<int?> HitsOption() => new("--hits")
        {
            Description = "Maximum results to return (default: 10)."
        };

        void ValidateHits(CommandResult result, Option<int?> hits)
        {
            if (result.GetValue(hits) is < 1)
                result.AddError("--hits must be at least 1.");
        }

        var movieQuery = new Argument<string>("query") { Description = "Movie title to search." };
        var year = new Option<int?>("--year") { Description = "Release year filter." };
        var movieProvider = ProviderOption(_dataSources.MovieProviders);
        var movieHits = HitsOption();
        var movie = new Command("movie", "Search movie candidates.");
        movie.Add(movieQuery);
        movie.Add(year);
        movie.Add(movieProvider);
        movie.Add(movieHits);
        movie.Validators.Add(result => ValidateHits(result, movieHits));
        movie.SetAction((parseResult, cancellationToken) =>
            run(
                new LookupRequest(
                    LookupKind.Movie,
                    parseResult.GetValue(movieQuery)!,
                    parseResult.GetValue(movieProvider),
                    parseResult.GetValue(year),
                    Season: null,
                    parseResult.GetValue(movieHits) ?? 10,
                    CreateOutputOptions(parseResult, common)),
                cancellationToken));

        var seriesQuery = new Argument<string>("query") { Description = "Series title to search." };
        var seriesProvider = ProviderOption(_dataSources.EpisodeProviders);
        var seriesHits = HitsOption();
        var series = new Command("series", "Search TV series candidates.");
        series.Add(seriesQuery);
        series.Add(seriesProvider);
        series.Add(seriesHits);
        series.Validators.Add(result => ValidateHits(result, seriesHits));
        series.SetAction((parseResult, cancellationToken) =>
            run(
                new LookupRequest(
                    LookupKind.Series,
                    parseResult.GetValue(seriesQuery)!,
                    parseResult.GetValue(seriesProvider),
                    Year: null,
                    Season: null,
                    parseResult.GetValue(seriesHits) ?? 10,
                    CreateOutputOptions(parseResult, common)),
                cancellationToken));

        var seriesId = new Argument<string>("series-id") { Description = "Provider series identifier from 'lookup series'." };
        var season = new Option<int?>("--season") { Description = "Only list episodes in this season." };
        var episodesProvider = ProviderOption(_dataSources.EpisodeProviders);
        var episodes = new Command("episodes", "List episodes for a provider series identifier.");
        episodes.Add(seriesId);
        episodes.Add(season);
        episodes.Add(episodesProvider);
        episodes.Validators.Add(result =>
        {
            if (string.IsNullOrWhiteSpace(result.GetValue(episodesProvider)))
                result.AddError("--provider is required with a provider series identifier.");
            if (result.GetValue(season) is < 0)
                result.AddError("--season cannot be negative.");
        });
        episodes.SetAction((parseResult, cancellationToken) =>
            run(
                new LookupRequest(
                    LookupKind.Episodes,
                    parseResult.GetValue(seriesId)!,
                    parseResult.GetValue(episodesProvider),
                    Year: null,
                    parseResult.GetValue(season),
                    Hits: int.MaxValue,
                    CreateOutputOptions(parseResult, common)),
                cancellationToken));

        lookup.Add(movie);
        lookup.Add(series);
        lookup.Add(episodes);
        return lookup;
    }
}
