using System.CommandLine;
using System.CommandLine.Parsing;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Commands;

public sealed class MediaMatchCommandLine
{
    private readonly ICommandExecutor _executor;
    private readonly IDataSourceCatalog _dataSources;
    private readonly ILogger<MediaMatchCommandLine> _logger;

    public MediaMatchCommandLine(
        ICommandExecutor executor,
        IDataSourceCatalog dataSources,
        ILogger<MediaMatchCommandLine>? logger = null)
    {
        _executor = executor;
        _dataSources = dataSources;
        _logger = logger ?? NullLogger<MediaMatchCommandLine>.Instance;
    }

    public static IReadOnlyList<string> Split(string commandLine) =>
        CommandLineParser.SplitCommandLine(commandLine).ToArray();

    public async Task<int> InvokeAsync(
        IReadOnlyList<string> arguments,
        IConsoleOutput output,
        ICommandInteraction interaction,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default)
    {
        var operationId = Guid.NewGuid();
        var invocationDirectory = NormalizeWorkingDirectory(workingDirectory);
        var root = CreateRootCommand(
            operationId,
            invocationDirectory,
            output,
            interaction);
        var parseResult = root.Parse(arguments);
        if (parseResult.Errors.Count > 0)
        {
            return await WriteParseErrorsAsync(
                parseResult,
                output,
                operationId,
                cancellationToken).ConfigureAwait(false);
        }

        using var standardOutput = new StringWriter();
        using var standardError = new StringWriter();
        var configuration = new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false,
            Output = standardOutput,
            Error = standardError
        };
        var exitCode = await parseResult
            .InvokeAsync(configuration, cancellationToken)
            .ConfigureAwait(false);
        var parserText = string.Concat(standardOutput.ToString(), standardError.ToString()).Trim();
        if (!string.IsNullOrEmpty(parserText))
        {
            await output.WriteAsync(
                CommandOutputEvent.CreateMessage(
                    operationId,
                    0,
                    parserText,
                    exitCode == 0
                        ? CommandMessageSeverity.Information
                        : CommandMessageSeverity.Error),
                cancellationToken).ConfigureAwait(false);
        }

        return exitCode;
    }

    public Task<int> InvokeAsync(
        string commandLine,
        IConsoleOutput output,
        ICommandInteraction interaction,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default) =>
        InvokeAsync(
            Split(commandLine),
            output,
            interaction,
            workingDirectory,
            cancellationToken);

    internal RootCommand CreateRootCommand(
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        var root = new RootCommand(
            "Match, preview, and safely organize media files.");
        var common = CreateCommonOptions(root);

        root.Add(CreateScanCommand("scan", common, operationId, workingDirectory, output, interaction));
        root.Add(CreateMatchCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateRenameCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateConfigCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateSubtitleCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateCacheCommand(common, operationId, workingDirectory, output, interaction));

        root.SetAction(
            async (parseResult, cancellationToken) =>
            {
                if (parseResult.GetValue(common.ConfigDump))
                {
                    return await ExecuteAsync(
                            new ConfigDumpRequest(
                                Reveal: false,
                                CreateOutputOptions(parseResult, common)),
                            operationId,
                            workingDirectory,
                            output,
                            interaction,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                await output.WriteAsync(
                    CommandOutputEvent.CreateMessage(
                        operationId,
                        1,
                        "A command is required. Use --help for available commands.",
                        CommandMessageSeverity.Error),
                    cancellationToken).ConfigureAwait(false);
                return MediaMatchExitCodes.UsageOrConfiguration;
            });
        return root;
    }

    private Command CreateScanCommand(
        string name,
        CommonOptions common,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        var command = new Command(name, "Scan files and detect their media type.");
        var pathsArgument = new Argument<string[]>("paths")
        {
            Description = "Files or directories to scan.",
            Arity = ArgumentArity.ZeroOrMore
        };
        var path = PathOption();
        var recursive = RecursiveOption();
        var noCache = NoCacheOption();
        var preset = StringOption("--preset", "Use a named input-filter preset.");
        var mask = StringOption("--mask", "Comma-separated glob mask used to filter files.");
        var ignore = RepeatableStringOption("--ignore", "Regular expression or path pattern to ignore.");
        var media = StringOption("--media", "Override detected media type: auto, movie, episode, or music.");
        var selection = CreateProviderSelectionOptions();
        command.Add(pathsArgument);
        command.Add(path);
        command.Add(recursive);
        command.Add(noCache);
        command.Add(preset);
        command.Add(mask);
        command.Add(ignore);
        command.Add(media);
        selection.AddTo(command);
        command.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new ScanRequest(
                        CombinePaths(parseResult.GetValue(pathsArgument), parseResult.GetValue(path)),
                        parseResult.GetValue(recursive),
                        parseResult.GetValue(noCache),
                        parseResult.GetValue(preset),
                        parseResult.GetValue(mask),
                        parseResult.GetValue(ignore) ?? [],
                        parseResult.GetValue(media),
                        selection.Create(parseResult),
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));
        return command;
    }

    private Command CreateMatchCommand(
        CommonOptions common,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        var command = new Command(
            "match",
            "Look up media metadata; use --detect-only to skip provider lookup.");
        var pathsArgument = new Argument<string[]>("paths")
        {
            Description = "Files or directories to analyze.",
            Arity = ArgumentArity.ZeroOrMore
        };
        var path = PathOption();
        var recursive = RecursiveOption();
        var noCache = NoCacheOption();
        var preset = StringOption("--preset", "Use a named input-filter preset.");
        var mask = StringOption("--mask", "Comma-separated glob mask used to filter files.");
        var ignore = RepeatableStringOption("--ignore", "Regular expression or path pattern to ignore.");
        var media = StringOption("--media", "Override detected media type: auto, movie, episode, or music.");
        var hits = new Option<int?>("--hits")
        {
            Description = "Maximum candidates to retain for each metadata search (default: 10)."
        };
        var detectOnly = new Option<bool>("--detect-only")
        {
            Description = "Compatibility mode: only detect media type without metadata lookup. The scan command is equivalent."
        };
        var language = StringOption("--language", "Metadata language code.", "--lang");
        var selection = CreateProviderSelectionOptions();
        command.Add(pathsArgument);
        command.Add(path);
        command.Add(recursive);
        command.Add(noCache);
        command.Add(preset);
        command.Add(mask);
        command.Add(ignore);
        command.Add(media);
        command.Add(hits);
        command.Add(detectOnly);
        command.Add(language);
        selection.AddTo(command);
        command.Validators.Add(result =>
        {
            var value = result.GetValue(hits);
            if (value < 1 && value.HasValue)
                result.AddError("--hits must be at least 1.");
        });
        command.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new MatchRequest(
                        CombinePaths(parseResult.GetValue(pathsArgument), parseResult.GetValue(path)),
                        parseResult.GetValue(recursive),
                        parseResult.GetValue(noCache),
                        parseResult.GetValue(preset),
                        parseResult.GetValue(mask),
                        parseResult.GetValue(ignore) ?? [],
                        parseResult.GetValue(media),
                        selection.Create(parseResult),
                        parseResult.GetValue(hits) ?? 10,
                        parseResult.GetValue(detectOnly),
                        parseResult.GetValue(language),
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));
        return command;
    }

    private Command CreateRenameCommand(
        CommonOptions common,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        var command = new Command("rename", "Preview or safely organize media files.");
        var pathsArgument = new Argument<string[]>("paths")
        {
            Description = "Files or directories to rename.",
            Arity = ArgumentArity.ZeroOrMore
        };
        var path = PathOption();
        var pattern = StringOption("--pattern", "Rename template for all selected media.");
        var movieFormat = StringOption("--movie-format", "Rename template for movies.");
        var episodeFormat = StringOption("--episode-format", "Rename template for episodes.");
        var outputRoot = StringOption("--output", "Authorized output root.", "--output-root");
        var movieRoot = StringOption("--movie-directory", "Authorized output root for movies.");
        var episodeRoot = StringOption("--episode-directory", "Authorized output root for episodes.");
        var dryRun = new Option<bool>("--dry-run", "--test")
        {
            Description = "Preview only; never rename or run post-actions."
        };
        var recursive = RecursiveOption();
        var noCache = NoCacheOption();
        var preset = StringOption("--preset", "Use a named workflow preset.");
        var mask = StringOption("--mask", "Comma-separated glob mask used to filter files.");
        var ignore = RepeatableStringOption("--ignore", "Regular expression or path pattern to ignore.");
        var media = StringOption("--media", "Override detected media type: auto, movie, episode, or music.");
        var action = StringOption("--action", "File action: move, copy, hardlink, clone, or test.");
        var apply = StringOption("--apply", "Comma-separated supported post-process actions.");
        var savePlan = StringOption("--save-plan", "Save an immutable reviewed-plan candidate after preview.");
        var plan = StringOption("--plan", "Load and validate an immutable reviewed plan.");
        var yes = new Option<bool>("--yes", "-y")
        {
            Description = "Authorize exact application of a validated reviewed plan."
        };
        var noGuess = new Option<bool>("--no-guess")
        {
            Description = "Reject guesses that are not explicitly selected or fully verified."
        };
        var noOverwrite = new Option<bool>("--no-overwrite")
        {
            Description = "Require no-clobber behavior (the default for every rename)."
        };
        var lower = new Option<bool>("--lower")
        {
            Description = "Lowercase generated path segments."
        };
        var scene = new Option<bool>("--scene")
        {
            Description = "Use scene-style generated names where supported."
        };
        var language = StringOption("--language", "Metadata language code.", "--lang");
        var replaceBefore = RepeatableStringOption(
            "--replace-before",
            "Replace matched text before template expansion (OLD=NEW).",
            "--replace_before");
        var replaceAfter = RepeatableStringOption(
            "--replace-after",
            "Replace matched text after template expansion (OLD=NEW).",
            "--replace_after");
        var hits = new Option<int?>("--hits")
        {
            Description = "Maximum candidates to retain for each metadata search (default: 10)."
        };
        var selection = CreateProviderSelectionOptions();

        foreach (var option in new Option[]
                 {
                     path, pattern, movieFormat, episodeFormat, outputRoot, movieRoot, episodeRoot,
                     dryRun, recursive, noCache, preset, mask, ignore, media, action, apply,
                     savePlan, plan, yes, noGuess, noOverwrite, lower, scene, language,
                     replaceBefore, replaceAfter, hits
                 })
        {
            command.Add(option);
        }
        command.Add(pathsArgument);
        selection.AddTo(command);
        command.Validators.Add(result =>
        {
            var hitValue = result.GetValue(hits);
            if (hitValue.HasValue && hitValue < 1)
                result.AddError("--hits must be at least 1.");

            var actionValue = result.GetValue(action);
            if (actionValue is not null &&
                !new[] { "move", "copy", "hardlink", "clone", "test" }
                    .Contains(actionValue, StringComparer.OrdinalIgnoreCase))
            {
                result.AddError(
                    $"Invalid action: {actionValue}. Valid options: move, copy, hardlink, clone, test.");
            }
        });
        command.SetAction(
            (parseResult, cancellationToken) =>
            {
                var actionValue = parseResult.GetValue(action);
                var parsedAction = actionValue is null
                    ? RenameAction.Move
                    : Enum.Parse<RenameAction>(actionValue, ignoreCase: true);
                return ExecuteAsync(
                    new RenameRequest(
                        CombinePaths(parseResult.GetValue(pathsArgument), parseResult.GetValue(path)),
                        parseResult.GetValue(pattern),
                        parseResult.GetValue(movieFormat),
                        parseResult.GetValue(episodeFormat),
                        parseResult.GetValue(outputRoot),
                        parseResult.GetValue(movieRoot),
                        parseResult.GetValue(episodeRoot),
                        parseResult.GetValue(dryRun),
                        parseResult.GetValue(recursive),
                        parseResult.GetValue(noCache),
                        parseResult.GetValue(preset),
                        parseResult.GetValue(mask),
                        parseResult.GetValue(ignore) ?? [],
                        parseResult.GetValue(media),
                        parsedAction,
                        parseResult.GetValue(apply),
                        parseResult.GetValue(savePlan),
                        parseResult.GetValue(plan),
                        parseResult.GetValue(yes),
                        parseResult.GetValue(noGuess),
                        parseResult.GetValue(noOverwrite),
                        parseResult.GetValue(lower),
                        parseResult.GetValue(scene),
                        parseResult.GetValue(language),
                        parseResult.GetValue(replaceBefore) ?? [],
                        parseResult.GetValue(replaceAfter) ?? [],
                        selection.Create(parseResult),
                        parseResult.GetValue(hits) ?? 10,
                        parseResult.GetValue(hits).HasValue,
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken);
            });
        return command;
    }

    private Command CreateConfigCommand(
        CommonOptions common,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        var config = new Command("config", "Manage shared MediaMatch configuration.");
        var set = new Command("set", "Set a typed configuration value.");
        var setKey = new Argument<string>("key");
        var setValue = new Argument<string>("value");
        set.Add(setKey);
        set.Add(setValue);
        set.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new ConfigSetRequest(
                        parseResult.GetValue(setKey)!,
                        parseResult.GetValue(setValue)!,
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));

        var get = new Command("get", "Read a configuration value, masking secrets.");
        var getKey = new Argument<string>("key");
        var reveal = new Option<bool>("--reveal") { Description = "Reveal a configured secret." };
        get.Add(getKey);
        get.Add(reveal);
        get.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new ConfigGetRequest(
                        parseResult.GetValue(getKey)!,
                        parseResult.GetValue(reveal),
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));

        var list = new Command("list", "List typed configuration values.");
        var listReveal = new Option<bool>("--reveal");
        list.Add(listReveal);
        list.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new ConfigListRequest(
                        parseResult.GetValue(listReveal),
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));

        var check = new Command("check", "Check effective provider configuration without network calls.");
        check.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new ConfigCheckRequest(CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));

        var dump = new Command("dump", "Export effective non-secret configuration.");
        var dumpReveal = new Option<bool>("--reveal")
        {
            Description = "Include explicitly revealed secrets; unsafe for automation output history."
        };
        dump.Add(dumpReveal);
        dump.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new ConfigDumpRequest(
                        parseResult.GetValue(dumpReveal),
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));

        var recovery = new Command("recovery", "Inspect retained encrypted legacy configuration.");
        var show = new Command("show", "Show retained values without restoring them.");
        var showReveal = new Option<bool>("--reveal");
        show.Add(showReveal);
        show.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new ConfigRecoveryShowRequest(
                        parseResult.GetValue(showReveal),
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));
        recovery.Add(show);

        config.Add(set);
        config.Add(get);
        config.Add(list);
        config.Add(check);
        config.Add(dump);
        config.Add(recovery);
        return config;
    }

    private Command CreateSubtitleCommand(
        CommonOptions common,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        var command = new Command("subtitle", "Search configured providers for subtitles.");
        var path = StringOption("--path", "Media file to search subtitles for.");
        var language = StringOption("--language", "Subtitle language code.", "--lang");
        command.Add(path);
        command.Add(language);
        command.Validators.Add(result =>
        {
            if (string.IsNullOrWhiteSpace(result.GetValue(path)))
                result.AddError("--path is required.");
        });
        command.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new SubtitleRequest(
                        parseResult.GetValue(path)!,
                        parseResult.GetValue(language) ?? "en",
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));
        return command;
    }

    private Command CreateCacheCommand(
        CommonOptions common,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        var command = new Command("cache", "Manage the shared metadata cache.");
        var clear = new Command("clear", "Clear memory and persistent metadata cache entries.");
        clear.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new CacheClearRequest(CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));
        command.Add(clear);
        return command;
    }

    private async Task<int> ExecuteAsync(
        CommandRequest request,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction,
        CancellationToken cancellationToken)
    {
        var context = new CommandExecutionContext(
            operationId,
            workingDirectory,
            request.Output,
            output,
            interaction);
        var writer = new CommandEventWriter(context);
        var errors = CommandRequestValidator.Validate(
            request,
            _dataSources,
            workingDirectory);
        if (errors.Count > 0)
        {
            var result = new CommandExecutionResult(
                request.Command,
                "error",
                MediaMatchExitCodes.UsageOrConfiguration,
                Errors: errors);
            await writer.CompleteAsync(result, cancellationToken).ConfigureAwait(false);
            return result.ExitCode;
        }

        if (request.Output.Verbose)
        {
            await writer
                .WriteDiagnosticAsync(
                    DescribeInvocation(request, workingDirectory),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        CommandExecutionResult executionResult;
        try
        {
            executionResult = await _executor
                .ExecuteAsync(request, context, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            executionResult = CommandExecutionResult.Failure(
                request.Command,
                "The command was cancelled.",
                MediaMatchExitCodes.Cancelled);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "Command {Command} failed with {ExceptionType} (HRESULT {HResult}, operation {OperationId}).",
                request.Command,
                ex.GetType().FullName,
                ex.HResult,
                operationId);
            executionResult = CommandExecutionResult.Failure(
                request.Command,
                "Command failed. See MediaMatch diagnostics.",
                ex is SettingsPersistenceException
                    ? MediaMatchExitCodes.UsageOrConfiguration
                    : MediaMatchExitCodes.OperationalFailure);
        }

        // Completion reports the actual outcome even if cancellation arrives after execution.
        await writer.CompleteAsync(executionResult, CancellationToken.None).ConfigureAwait(false);
        return executionResult.ExitCode;
    }

    private static CommonOptions CreateCommonOptions(RootCommand root)
    {
        var format = new Option<string>("--format")
        {
            Description = "Output format: table or json.",
            DefaultValueFactory = _ => "table",
            Recursive = true
        };
        var json = new Option<bool>("--json")
        {
            Description = "Emit the stable JSON envelope (equivalent to --format json).",
            Recursive = true
        };
        var quiet = new Option<bool>("--quiet", "-q")
        {
            Description = "Suppress routine progress and status output, but not failures.",
            Recursive = true
        };
        var verbose = new Option<bool>("--verbose")
        {
            Description = "Emit a redacted invocation summary (CLI: standard error).",
            Recursive = true
        };
        var noStyle = new Option<bool>("--no-style")
        {
            Description = "Disable terminal styling; native structured output is already unstyled.",
            Recursive = true
        };
        var batch = new Option<bool>("--batch", "--non-interactive")
        {
            Description = "Never prompt for candidate choice or confirmation.",
            Recursive = true
        };
        var configIgnore = new Option<bool>("--config-ignore")
        {
            Description = "Ignore persisted configuration for this invocation.",
            Recursive = true
        };
        var configDump = new Option<bool>("--config-dump")
        {
            Description = "Dump effective non-secret configuration.",
            Recursive = true
        };
        root.Add(format);
        root.Add(json);
        root.Add(quiet);
        root.Add(verbose);
        root.Add(noStyle);
        root.Add(batch);
        root.Add(configIgnore);
        root.Add(configDump);
        root.Validators.Add(result =>
        {
            var value = result.GetValue(format);
            if (value is not null &&
                !string.Equals(value, "table", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(value, "json", StringComparison.OrdinalIgnoreCase))
            {
                result.AddError("--format must be either table or json.");
            }
        });
        return new CommonOptions(
            format,
            json,
            quiet,
            verbose,
            noStyle,
            batch,
            configIgnore,
            configDump);
    }

    private static CommandOutputOptions CreateOutputOptions(
        ParseResult parseResult,
        CommonOptions common) =>
        new(
            parseResult.GetValue(common.Json) ||
            string.Equals(parseResult.GetValue(common.Format), "json", StringComparison.OrdinalIgnoreCase)
                ? CommandOutputFormat.Json
                : CommandOutputFormat.Table,
            parseResult.GetValue(common.Quiet),
            parseResult.GetValue(common.Verbose),
            parseResult.GetValue(common.NoStyle),
            parseResult.GetValue(common.Batch),
            parseResult.GetValue(common.ConfigIgnore));

    private static Option<string[]> PathOption() =>
        new("--path", "-p")
        {
            Description = "Directory or file; repeat for multiple paths.",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };

    private static Option<bool> RecursiveOption() =>
        new("--recursive", "--recurse")
        {
            Description = "Scan subdirectories recursively."
        };

    private static Option<bool> NoCacheOption() =>
        new("--no-cache")
        {
            Description = "Bypass metadata cache reads and writes for this operation."
        };

    private static Option<string> StringOption(
        string name,
        string description,
        params string[] aliases) =>
        new(name, aliases)
        {
            Description = description
        };

    private static Option<string[]> RepeatableStringOption(
        string name,
        string description,
        params string[] aliases) =>
        new(name, aliases)
        {
            Description = description,
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true
        };

    private ProviderSelectionOptionSet CreateProviderSelectionOptions()
    {
        var provider = StringOption("--provider", "Explicit registered provider for an exact identity.");
        var movieProvider = StringOption("--movie-api", "Registered movie provider.");
        var episodeProvider = StringOption("--episode-api", "Registered episode provider.");
        var providerId = StringOption("--provider-id", "Provider-specific ID; bypasses search.");
        var imdbId = StringOption("--id-imdb", "IMDb identifier.");
        var tmdbId = new Option<int?>("--id-tmdb") { Description = "TMDb numeric identifier." };
        var tvdbId = new Option<int?>("--id-tvdb") { Description = "TVDB numeric identifier." };
        var tvmazeId = new Option<int?>("--id-tvmaze") { Description = "TVMaze numeric identifier." };
        var candidate = new Option<int?>("--candidate")
        {
            Description = "One-based provider search candidate; requires an explicit provider."
        };
        return new ProviderSelectionOptionSet(
            _dataSources,
            provider,
            movieProvider,
            episodeProvider,
            providerId,
            imdbId,
            tmdbId,
            tvdbId,
            tvmazeId,
            candidate);
    }

    private static IReadOnlyList<string> CombinePaths(
        string[]? positional,
        string[]? options) =>
        (positional ?? [])
            .Concat(options ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static async Task<int> WriteParseErrorsAsync(
        ParseResult parseResult,
        IConsoleOutput output,
        Guid operationId,
        CancellationToken cancellationToken)
    {
        var messages = parseResult.Errors
            .Select(error => error.Message)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var command = parseResult.CommandResult.Command.Name;
        var result = new CommandExecutionResult(
            command,
            "error",
            MediaMatchExitCodes.UsageOrConfiguration,
            Errors: messages);
        await output.WriteAsync(
            new CommandResultEvent(
                operationId,
                1,
                DateTimeOffset.UtcNow,
                result),
            cancellationToken).ConfigureAwait(false);
        return result.ExitCode;
    }

    private static string NormalizeWorkingDirectory(string? workingDirectory)
    {
        var selected = string.IsNullOrWhiteSpace(workingDirectory)
            ? Directory.GetCurrentDirectory()
            : workingDirectory;
        return Path.GetFullPath(selected);
    }

    private static string DescribeInvocation(
        CommandRequest request,
        string workingDirectory)
    {
        var provider = request switch
        {
            ScanRequest { ProviderSelection: { } scan } =>
                ProviderSelectionConverter.Convert(scan)?.ProviderName,
            MatchRequest { ProviderSelection: { } match } =>
                ProviderSelectionConverter.Convert(match)?.ProviderName,
            RenameRequest { ProviderSelection: { } rename } =>
                ProviderSelectionConverter.Convert(rename)?.ProviderName,
            _ => null
        };
        var pathCount = request switch
        {
            ScanRequest scan => scan.Paths.Count,
            MatchRequest match => match.Paths.Count,
            RenameRequest rename => rename.Paths.Count,
            SubtitleRequest => 1,
            _ => 0
        };
        return string.Join(
            "; ",
            $"command={request.Command}",
            $"paths={pathCount}",
            $"workingDirectory={workingDirectory}",
            $"format={request.Output.Format.ToString().ToLowerInvariant()}",
            $"configuration={(request.Output.IgnoreConfiguration ? "defaults" : "persisted")}",
            $"batch={request.Output.Batch}",
            provider is null ? "provider=auto" : $"provider={provider}");
    }

    private sealed record CommonOptions(
        Option<string> Format,
        Option<bool> Json,
        Option<bool> Quiet,
        Option<bool> Verbose,
        Option<bool> NoStyle,
        Option<bool> Batch,
        Option<bool> ConfigIgnore,
        Option<bool> ConfigDump);

    private sealed class ProviderSelectionOptionSet
    {
        private readonly IDataSourceCatalog _catalog;
        private readonly Option<string> _provider;
        private readonly Option<string> _movieProvider;
        private readonly Option<string> _episodeProvider;
        private readonly Option<string> _providerId;
        private readonly Option<string> _imdbId;
        private readonly Option<int?> _tmdbId;
        private readonly Option<int?> _tvdbId;
        private readonly Option<int?> _tvmazeId;
        private readonly Option<int?> _candidate;

        public ProviderSelectionOptionSet(
            IDataSourceCatalog catalog,
            Option<string> provider,
            Option<string> movieProvider,
            Option<string> episodeProvider,
            Option<string> providerId,
            Option<string> imdbId,
            Option<int?> tmdbId,
            Option<int?> tvdbId,
            Option<int?> tvmazeId,
            Option<int?> candidate)
        {
            _catalog = catalog;
            _provider = provider;
            _movieProvider = movieProvider;
            _episodeProvider = episodeProvider;
            _providerId = providerId;
            _imdbId = imdbId;
            _tmdbId = tmdbId;
            _tvdbId = tvdbId;
            _tvmazeId = tvmazeId;
            _candidate = candidate;
        }

        public void AddTo(Command command)
        {
            command.Add(_provider);
            command.Add(_movieProvider);
            command.Add(_episodeProvider);
            command.Add(_providerId);
            command.Add(_imdbId);
            command.Add(_tmdbId);
            command.Add(_tvdbId);
            command.Add(_tvmazeId);
            command.Add(_candidate);
            command.Validators.Add(Validate);
        }

        public ProviderSelectionOptions? Create(ParseResult parseResult)
        {
            var values = new ProviderSelectionOptions(
                parseResult.GetValue(_provider),
                parseResult.GetValue(_movieProvider),
                parseResult.GetValue(_episodeProvider),
                parseResult.GetValue(_providerId),
                parseResult.GetValue(_imdbId),
                parseResult.GetValue(_tmdbId),
                parseResult.GetValue(_tvdbId),
                parseResult.GetValue(_tvmazeId),
                parseResult.GetValue(_candidate));
            return values is
            {
                Provider: null,
                MovieProvider: null,
                EpisodeProvider: null,
                ProviderId: null,
                ImdbId: null,
                TmdbId: null,
                TvdbId: null,
                TvmazeId: null,
                CandidateIndex: null
            }
                ? null
                : values;
        }

        private void Validate(CommandResult result)
        {
            var provider = result.GetValue(_provider);
            var movieProvider = result.GetValue(_movieProvider);
            var episodeProvider = result.GetValue(_episodeProvider);
            var providerId = result.GetValue(_providerId);
            var imdbId = result.GetValue(_imdbId);
            var tmdbId = result.GetValue(_tmdbId);
            var tvdbId = result.GetValue(_tvdbId);
            var tvmazeId = result.GetValue(_tvmazeId);
            var candidate = result.GetValue(_candidate);

            if (!string.IsNullOrWhiteSpace(provider) && !_catalog.TryResolve(provider, out _))
                result.AddError($"Provider '{provider}' is not registered. Available: {Available(_catalog)}.");
            if (!string.IsNullOrWhiteSpace(movieProvider) &&
                !_catalog.TryResolveMovie(movieProvider, out _))
            {
                result.AddError(
                    $"Movie provider '{movieProvider}' is not registered. Available: " +
                    $"{string.Join(", ", _catalog.MovieProviders)}.");
            }
            if (!string.IsNullOrWhiteSpace(episodeProvider) &&
                !_catalog.TryResolveEpisode(episodeProvider, out _))
            {
                result.AddError(
                    $"Episode provider '{episodeProvider}' is not registered. Available: " +
                    $"{string.Join(", ", _catalog.EpisodeProviders)}.");
            }

            var providerCount = new[] { provider, movieProvider, episodeProvider }
                .Count(value => !string.IsNullOrWhiteSpace(value));
            if (providerCount > 1)
                result.AddError("Use only one of --provider, --movie-api, or --episode-api.");

            var idCount = new[] { providerId, imdbId }
                .Count(value => !string.IsNullOrWhiteSpace(value)) +
                new[] { tmdbId.HasValue, tvdbId.HasValue, tvmazeId.HasValue }.Count(value => value);
            if (idCount > 1)
                result.AddError("Use only one provider or external ID option.");
            if (idCount > 0 &&
                providerCount == 0 &&
                !string.IsNullOrWhiteSpace(providerId))
            {
                result.AddError("An explicit ID requires --provider, --movie-api, or --episode-api.");
            }
            if (candidate.HasValue && providerCount == 0)
                result.AddError("--candidate requires an explicit provider option.");
            if (candidate < 1)
                result.AddError("--candidate must be at least 1.");
            if (candidate.HasValue && idCount > 0)
                result.AddError("--candidate cannot be combined with a provider ID.");
        }

        private static string Available(IDataSourceCatalog catalog) =>
            string.Join(
                ", ",
                catalog.MovieProviders
                    .Concat(catalog.EpisodeProviders)
                    .Distinct(StringComparer.OrdinalIgnoreCase));
    }
}
