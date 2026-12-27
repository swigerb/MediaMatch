using System.CommandLine;
using System.CommandLine.Parsing;
using MediaMatch.Core.Configuration;
using MediaMatch.Core.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MediaMatch.Commands;

/// <summary>The shared parser result needed before a command host composes services.</summary>
public sealed record CommandLineConfigurationParseResult(
    CommandConfigurationArguments Configuration,
    CommandOutputOptions Output,
    string Command,
    IReadOnlyList<string> Errors,
    CommandOptionPresence ExplicitOptions);

public sealed partial class MediaMatchCommandLine
{
    private readonly ICommandExecutor _executor;
    private readonly IDataSourceCatalog _dataSources;
    private readonly ILogger<MediaMatchCommandLine> _logger;
    private readonly bool _validateProviderRegistration;

    public MediaMatchCommandLine(
        ICommandExecutor executor,
        IDataSourceCatalog dataSources,
        ILogger<MediaMatchCommandLine>? logger = null) :
        this(executor, dataSources, logger, validateProviderRegistration: true)
    {
    }

    private MediaMatchCommandLine(
        ICommandExecutor executor,
        IDataSourceCatalog dataSources,
        ILogger<MediaMatchCommandLine>? logger,
        bool validateProviderRegistration)
    {
        _executor = executor;
        _dataSources = dataSources;
        _logger = logger ?? NullLogger<MediaMatchCommandLine>.Instance;
        _validateProviderRegistration = validateProviderRegistration;
    }

    public static IReadOnlyList<string> Split(string commandLine) =>
        CommandLineParser.SplitCommandLine(commandLine).ToArray();

    private static string FirstCommandToken(IReadOnlyList<string> arguments) =>
        arguments.FirstOrDefault(argument => !argument.StartsWith('-')) ?? "mediamatch";

    /// <summary>The product command name shown in usage and help on every host.</summary>
    public const string ProductCommandName = "mediamatch";

    /// <summary>
    /// Supplies process environment values such as <c>MEDIAMATCH_OUTPUT</c>. Hosts that should not
    /// read the process environment (for example the native console) leave this unset.
    /// </summary>
    public Func<string, string?>? EnvironmentVariables { get; init; }

    public IReadOnlyList<string> PresetNames { get; init; } = [];

    /// <summary>
    /// Optional host hook that fills request defaults (for example <c>media_dir</c>) before shared validation.
    /// </summary>
    public Func<CommandRequest, CommandRequest>? PrepareRequest { get; init; }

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
            interaction,
            out var common);
        arguments = ResolveHelpAlias(root, arguments, out var helpError);
        if (helpError is not null)
        {
            return await WriteParseErrorsAsync(
                    "help",
                    [helpError],
                    output,
                    operationId,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        ParseResult parseResult;
        try
        {
            parseResult = root.Parse(
                arguments,
                CreateParserConfiguration(invocationDirectory));
        }
        catch (InvalidOperationException ex)
        {
            return await WriteParseErrorsAsync(
                    FirstCommandToken(arguments),
                    [ex.Message],
                    output,
                    operationId,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        var unrecognizedOptionErrors = FindUnrecognizedOptions(arguments, parseResult);
        if (parseResult.Errors.Count > 0 || unrecognizedOptionErrors.Count > 0)
        {
            return await WriteParseErrorsAsync(
                GetCommandName(parseResult),
                parseResult.Errors
                    .Select(error => error.Message)
                    .Concat(unrecognizedOptionErrors)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray(),
                output,
                operationId,
                cancellationToken).ConfigureAwait(false);
        }
        var parsedFormat = common.GetFormat(parseResult);
        if (parsedFormat is not null &&
            !CommandOutputOptions.TryParseFormat(parsedFormat, out _, out _))
        {
            return await WriteParseErrorsAsync(
                GetCommandName(parseResult),
                [FormatError],
                output,
                operationId,
                cancellationToken).ConfigureAwait(false);
        }
        if (parsedFormat is null &&
            !parseResult.GetValue(common.Json) &&
            common.EnvironmentFormat is { } environmentFormat &&
            !CommandOutputOptions.TryParseFormat(environmentFormat, out _, out _))
        {
            return await WriteParseErrorsAsync(
                GetCommandName(parseResult),
                [EnvironmentFormatError],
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

    /// <summary>Parses a complete invocation before configuration-dependent service construction.</summary>
    public static CommandLineConfigurationParseResult ParseConfiguration(
        IReadOnlyList<string> arguments,
        string? workingDirectory = null,
        Func<string, string?>? environmentVariables = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var invocationDirectory = NormalizeWorkingDirectory(workingDirectory);
        var parser = new MediaMatchCommandLine(
            new BootstrapExecutor(),
            new RegisteredDataSourceCatalog([], []),
            logger: null,
            validateProviderRegistration: false)
        {
            EnvironmentVariables = environmentVariables
        };
        var output = new BootstrapConsoleOutput();
        var interaction = new BootstrapInteraction();
        var root = parser.CreateRootCommand(
            Guid.NewGuid(),
            invocationDirectory,
            output,
            interaction,
            out var common);
        arguments = ResolveHelpAlias(root, arguments, out var helpError);
        ParseResult parseResult;
        try
        {
            parseResult = root.Parse(
                arguments,
                CreateParserConfiguration(invocationDirectory));
        }
        catch (InvalidOperationException ex)
        {
            // A validator read a value whose argument is missing (for example "rename --action").
            var fallbackOutput = new CommandOutputOptions(
                CommandJsonEnvelope.IsRequested(arguments)
                    ? CommandOutputFormat.Json
                    : CommandOutputFormat.Table);
            return new(
                new(null, false),
                fallbackOutput,
                FirstCommandToken(arguments),
                [ex.Message],
                CommandOptionPresence.Exact([]));
        }
        var parsedOutput = CreateOutputOptions(parseResult, common);
        var command = helpError is null ? GetCommandName(parseResult) : "help";
        var errors = parseResult.Errors
            .Select(error => error.Message)
            .ToList();
        if (helpError is not null)
            errors.Add(helpError);
        errors.AddRange(FindUnrecognizedOptions(arguments, parseResult));
        if (common.GetFormat(parseResult) is null &&
            !parseResult.GetValue(common.Json) &&
            common.EnvironmentFormat is { } environmentFormat &&
            !CommandOutputOptions.TryParseFormat(environmentFormat, out _, out _))
        {
            errors.Add(EnvironmentFormatError);
        }
        var configurationError = CommandConfigurationResolver.Validate(
            parsedOutput.ConfigurationPath,
            parsedOutput.IgnoreConfiguration,
            command);
        if (configurationError is not null &&
            !errors.Contains(configurationError, StringComparer.Ordinal))
        {
            errors.Add(configurationError);
        }

        return new(
            new(
                parsedOutput.ConfigurationPath,
                parsedOutput.IgnoreConfiguration),
            parsedOutput,
            command,
            errors.Distinct(StringComparer.Ordinal).ToArray(),
            ExplicitOptions(parseResult, common));
    }

    /// <summary>Writes parser errors produced before command host construction.</summary>
    public static Task<int> WriteConfigurationParseErrorsAsync(
        CommandLineConfigurationParseResult parseResult,
        IConsoleOutput output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parseResult);
        ArgumentNullException.ThrowIfNull(output);
        return WriteParseErrorsAsync(
            parseResult.Command,
            parseResult.Errors,
            output,
            Guid.NewGuid(),
            cancellationToken);
    }

    internal RootCommand CreateRootCommand(
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction,
        out CommonOptions parsedCommon)
    {
        var root = new RootCommand(
            "Match, preview, and safely organize media files.")
        {
            HelpName = ProductCommandName
        };
        var common = CreateCommonOptions(
            root,
            EnvironmentVariables?.Invoke(CommandOutputOptions.EnvironmentVariable));

        root.Add(CreateScanCommand("scan", common, operationId, workingDirectory, output, interaction));
        root.Add(CreateMatchCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateUndoCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateRenameCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateConfigCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateSubtitleCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateCacheCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateIndexCommand(common, operationId, workingDirectory, output, interaction));
        root.Add(CreateProvidersCommand(common, operationId, workingDirectory, output, interaction));
        AddParityCommands(root, common, operationId, workingDirectory, output, interaction);
        var skill = AddDiscoveryCommands(root, common, operationId, output);

        root.SetAction(
            async (parseResult, cancellationToken) =>
            {
                if (parseResult.GetValue(skill))
                {
                    return await WriteSkillAsync(
                            parseResult,
                            common,
                            operationId,
                            output,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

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
                        "A command is required. Use 'help' or '--help' for available commands.",
                        CommandMessageSeverity.Error),
                    cancellationToken).ConfigureAwait(false);
                return MediaMatchExitCodes.UsageOrConfiguration;
            });
        parsedCommon = common;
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
                        CreateOutputOptions(parseResult, common))
                    {
                        ExplicitOptions = ExplicitOptions(
                            parseResult,
                            common,
                            recursive,
                            preset,
                            mask,
                            ignore,
                            media)
                    },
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
            "Look up media metadata; use --local-only to skip provider lookup.");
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
        var detectOnly = new Option<bool>("--local-only", "--legacy", "--detect-only")
        {
            Description = "Use filename-only detection without metadata lookup. --legacy and --detect-only are compatibility aliases."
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
                        CreateOutputOptions(parseResult, common))
                    {
                        ExplicitOptions = ExplicitOptions(
                            parseResult,
                            common,
                            recursive,
                            preset,
                            mask,
                            ignore,
                            media,
                            hits,
                            language)
                    },
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));
        return command;
    }

    private Command CreateUndoCommand(
        CommonOptions common,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        var command = new Command(
            "undo",
            "List, preview, or safely undo a recorded rename operation.");
        var sessionId = new Argument<Guid?>("session-id")
        {
            Description = "Undo session identifier.",
            Arity = ArgumentArity.ZeroOrOne
        };
        var list = new Option<bool>("--list")
        {
            Description = "List all available journal entries."
        };
        var last = new Option<bool>("--last")
        {
            Description = "Select the most recent undoable operation. In batch mode, requires --yes."
        };
        var yes = new Option<bool>("--yes", "-y", "--confirm")
        {
            Description = "Apply the selected undo operation."
        };
        command.Add(sessionId);
        command.Add(list);
        command.Add(last);
        command.Add(yes);
        command.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new UndoRequest(
                        parseResult.GetValue(sessionId),
                        parseResult.GetValue(last),
                        parseResult.GetValue(list),
                        parseResult.GetValue(yes),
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
        var outputRoot = StringOption(
            "--output-root",
            "Authorized output root. The --output spelling is deprecated.",
            "--output");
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
        action.CompletionSources.Add(RenameActionNames.ToArray());
        var apply = StringOption("--apply", "Comma-separated supported post-process actions.");
        var savePlan = StringOption("--save-plan", "Save an immutable reviewed-plan candidate after preview.");
        var plan = StringOption("--plan", "Load and validate an immutable reviewed plan.");
        var yes = new Option<bool>("--yes", "-y", "--confirm")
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
        var companions = new Option<bool?>("--companions")
        {
            Description = "Rename adjacent subtitles, metadata and artwork with their video (default: the shared setting)."
        };
        var removeEmptyFolders = new Option<bool?>("--remove-empty-folders")
        {
            Description = "After a move, remove folders it left empty below each --path folder (default: the shared setting)."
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
                     savePlan, plan, yes, noGuess, noOverwrite, lower, scene, companions, removeEmptyFolders,
                     language, replaceBefore, replaceAfter, hits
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
                !RenameActionNames.Contains(actionValue, StringComparer.OrdinalIgnoreCase))
            {
                result.AddError(
                    $"Invalid action: {actionValue}. Valid options: move, copy, hardlink, clone, test.");
            }

            ValidateReplacementOptions(result.GetValue(replaceBefore), "--replace-before", result);
            ValidateReplacementOptions(result.GetValue(replaceAfter), "--replace-after", result);
        });
        command.SetAction(
            async (parseResult, cancellationToken) =>
            {
                var actionValue = parseResult.GetValue(action);
                var parsedAction = actionValue is null
                    ? RenameAction.Move
                    : Enum.Parse<RenameAction>(actionValue, ignoreCase: true);
                var requestOutput = CreateOutputOptions(parseResult, common);
                if (requestOutput.Format == CommandOutputFormat.Table &&
                    parseResult.GetResult(outputRoot)?.IdentifierToken?.Value == "--output")
                {
                    await output.WriteAsync(
                        CommandOutputEvent.CreateMessage(
                            operationId,
                            0,
                            "Warning: 'rename --output' is deprecated; use '--output-root'.",
                            CommandMessageSeverity.Warning),
                        cancellationToken).ConfigureAwait(false);
                }
                return await ExecuteAsync(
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
                        ParseReplacementRules(parseResult.GetValue(replaceBefore)),
                        ParseReplacementRules(parseResult.GetValue(replaceAfter)),
                        selection.Create(parseResult),
                        parseResult.GetValue(hits) ?? 10,
                        parseResult.GetValue(hits).HasValue,
                        CreateOutputOptions(parseResult, common))
                    {
                        IncludeCompanions = parseResult.GetValue(companions),
                        RemoveEmptyFolders = parseResult.GetValue(removeEmptyFolders),
                        ExplicitOptions = ExplicitOptions(
                            parseResult,
                            common,
                            outputRoot,
                            movieRoot,
                            episodeRoot,
                            dryRun,
                            recursive,
                            preset,
                            mask,
                            ignore,
                            media,
                            action,
                            apply,
                            noGuess,
                            noOverwrite,
                            lower,
                            scene,
                            language,
                            replaceBefore,
                            replaceAfter,
                            hits)
                    },
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken).ConfigureAwait(false);
            });
        return command;
    }

    private static IReadOnlyList<ReplacementRule> ParseReplacementRules(
        IReadOnlyList<string>? values) =>
        values?.Select(ReplacementRule.Parse).ToArray() ??
        Array.Empty<ReplacementRule>();

    private static void ValidateReplacementOptions(
        IReadOnlyList<string>? values,
        string option,
        CommandResult result)
    {
        if (values is null)
            return;
        foreach (var value in values)
        {
            try
            {
                _ = ReplacementRule.Parse(value);
            }
            catch (ArgumentException ex)
            {
                result.AddError($"{option}: {ex.Message}");
            }
        }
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
        path.Recursive = true;
        language.Recursive = true;
        command.Add(path);
        command.Add(language);
        var download = new Command("download", "Save one OpenSubtitles search result without overwriting files.");
        var fileId = new Option<int>("--file-id") { Description = "File ID from subtitle search.", Required = true };
        var destination = StringOption("--to", "Existing destination folder.");
        destination.Required = true;
        var dryRun = new Option<bool>("--dry-run") { Description = "Check the request offline without using quota." };
        var yes = new Option<bool>("--yes", "-y", "--confirm") { Description = "Fetch and save the selected file." };
        download.Add(fileId);
        download.Add(destination);
        download.Add(dryRun);
        download.Add(yes);
        download.SetAction((parseResult, ct) => ExecuteAsync(
            new SubtitleDownloadCommandRequest(
                parseResult.GetValue(path) ?? string.Empty,
                parseResult.GetValue(language) ?? "en",
                parseResult.GetValue(fileId),
                parseResult.GetValue(destination)!,
                parseResult.GetValue(dryRun),
                parseResult.GetValue(yes),
                CreateOutputOptions(parseResult, common))
            {
                ExplicitOptions = ExplicitOptions(parseResult, common, language)
            },
            operationId, workingDirectory, output, interaction, ct));
        command.Add(download);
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
                        CreateOutputOptions(parseResult, common))
                    {
                        ExplicitOptions = ExplicitOptions(parseResult, common, language)
                    },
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
        var status = new Command("status", "Show persistent metadata cache statistics.");
        status.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new CacheStatusRequest(CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));
        command.Add(status);
        return command;
    }

    private Command CreateIndexCommand(
        CommonOptions common,
        Guid operationId,
        string workingDirectory,
        IConsoleOutput output,
        ICommandInteraction interaction)
    {
        var command = new Command("index", "Manage the local IMDb offline index.");
        var status = new Command("status", "Show local IMDb index status.");
        status.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new IndexStatusRequest(CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));
        command.Add(status);

        var includeTv = new Option<bool>("--include-tv")
        {
            Description = "Include TV series and miniseries titles."
        };
        var acceptTerms = new Option<bool>("--accept-terms")
        {
            Description = "Accept the IMDb non-commercial dataset terms."
        };
        var update = new Command(
            "update",
            "Download and atomically install the local IMDb index.");
        update.Add(includeTv);
        update.Add(acceptTerms);
        update.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new IndexUpdateRequest(
                        parseResult.GetValue(includeTv),
                        parseResult.GetValue(acceptTerms),
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));
        command.Add(update);

        var yes = new Option<bool>("--yes", "-y", "--confirm")
        {
            Description = "Remove the local IMDb index without confirmation."
        };
        var remove = new Command("remove", "Remove the local IMDb index.");
        remove.Add(yes);
        remove.SetAction(
            (parseResult, cancellationToken) =>
                ExecuteAsync(
                    new IndexRemoveRequest(
                        parseResult.GetValue(yes),
                        CreateOutputOptions(parseResult, common)),
                    operationId,
                    workingDirectory,
                    output,
                    interaction,
                    cancellationToken));
        command.Add(remove);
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
        if (PrepareRequest is not null)
            request = PrepareRequest(request);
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
            workingDirectory,
            deferProviderDefaults: true);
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

    private static CommonOptions CreateCommonOptions(
        RootCommand root,
        string? environmentFormat)
    {
        var format = new Option<string>("--output-format", "-o")
        {
            Description =
                $"Output format: table, json, or json-compact (default: table; env {CommandOutputOptions.EnvironmentVariable}).",
            HelpName = "table|json|json-compact",
            Recursive = true
        };
        format.CompletionSources.Add(CommandOutputOptions.FormatNames.ToArray());
        var legacyFormat = new Option<string>("--format") { Hidden = true, Recursive = true };
        var json = new Option<bool>("--json")
        {
            Hidden = true,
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
        var batch = new Option<bool>("--batch", "--non-interactive", "--no-input")
        {
            Description = "Never prompt for candidate choice or confirmation.",
            Recursive = true
        };
        var configIgnore = new Option<bool>("--config-ignore")
        {
            Description = "Ignore persisted and file configuration for this invocation.",
            Recursive = true
        };
        var configPath = new Option<string>("--config-path")
        {
            Description = "Use an explicit MediaMatch JSON configuration file.",
            Recursive = true
        };
        var configDump = new Option<bool>("--config-dump")
        {
            Description = "Dump effective non-secret configuration.",
            Recursive = true
        };
        root.Add(format);
        root.Add(legacyFormat);
        root.Add(json);
        root.Add(quiet);
        root.Add(verbose);
        root.Add(noStyle);
        root.Add(batch);
        root.Add(configIgnore);
        root.Add(configPath);
        root.Add(configDump);
        root.Validators.Add(result =>
        {
            var value = result.GetValue(format) ?? result.GetValue(legacyFormat);
            if (result.GetResult(format) is not null && result.GetResult(legacyFormat) is not null)
                result.AddError("Use only one of --output-format and --format.");
            if (value is not null &&
                !CommandOutputOptions.TryParseFormat(value, out _, out _))
            {
                result.AddError(FormatError);
            }

            var configurationError = CommandConfigurationResolver.Validate(
                result.GetValue(configPath),
                result.GetValue(configIgnore),
                commandName: null);
            if (configurationError is not null)
                result.AddError(configurationError);
        });
        return new CommonOptions(
            format,
            legacyFormat,
            json,
            quiet,
            verbose,
            noStyle,
            batch,
            configIgnore,
            configPath,
            configDump,
            string.IsNullOrWhiteSpace(environmentFormat) ? null : environmentFormat.Trim());
    }

    private const string FormatError =
        "--output-format must be table, json, or json-compact.";

    private const string EnvironmentFormatError =
        $"{CommandOutputOptions.EnvironmentVariable} must be table, json, or json-compact.";

    private static readonly string[] RenameActionNames =
        ["move", "copy", "hardlink", "clone", "test"];

    private static CommandOutputOptions CreateOutputOptions(
        ParseResult parseResult,
        CommonOptions common)
    {
        var explicitFormat = common.GetFormat(parseResult);
        var (format, compact) = parseResult.GetValue(common.Json)
            ? (CommandOutputFormat.Json, false)
            : CommandOutputOptions.TryParseFormat(
                explicitFormat ?? common.EnvironmentFormat,
                out var parsed,
                out var parsedCompact)
                ? (parsed, parsedCompact)
                : (CommandOutputFormat.Table, false);
        return new(
            format,
            parseResult.GetValue(common.Quiet),
            parseResult.GetValue(common.Verbose),
            parseResult.GetValue(common.NoStyle),
            parseResult.GetValue(common.Batch),
            parseResult.GetValue(common.ConfigIgnore),
            parseResult.GetValue(common.ConfigPath),
            compact);
    }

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

    private static CommandOptionPresence ExplicitOptions(
        ParseResult parseResult,
        CommonOptions common,
        params Option[] options) =>
        CommandOptionPresence.Exact(
            new Option[]
                {
                    common.Format,
                    common.LegacyFormat,
                    common.Json,
                    common.Quiet,
                    common.Verbose,
                    common.NoStyle,
                    common.Batch,
                    common.ConfigIgnore,
                    common.ConfigPath
                }
                .Concat(options)
                .Where(option =>
                    parseResult.GetResult(option) is { Implicit: false })
                .Select(option =>
                    CommandConfigurationKeys.Normalize(
                        option.Name.TrimStart('-')))
                .Concat(common.EnvironmentFormat is not null &&
                        CommandOutputOptions.TryParseFormat(common.EnvironmentFormat, out _, out _)
                    ? ["format"]
                    : []));

    private ProviderSelectionOptionSet CreateProviderSelectionOptions()
    {
        var provider = StringOption(
            "--provider",
            "Explicit registered provider for an exact identity. Valid IDs: " +
            string.Join(
                ", ",
                _dataSources.MovieProviders
                    .Concat(_dataSources.EpisodeProviders)
                    .Concat(_dataSources.AnimeProviders)
                    .Distinct(StringComparer.OrdinalIgnoreCase)));
        var movieProvider = StringOption(
            "--movie-api",
            $"Registered movie provider. Valid IDs: {string.Join(", ", _dataSources.MovieProviders)}.");
        var episodeProvider = StringOption(
            "--episode-api",
            $"Registered TV episode provider. Valid IDs: {string.Join(", ", _dataSources.EpisodeProviders)}.");
        var animeProvider = StringOption(
            "--anime-api",
            $"Registered anime provider. Valid IDs: {string.Join(", ", _dataSources.AnimeProviders)}.");
        var providerId = StringOption("--provider-id", "Provider-specific ID; bypasses search.");
        var imdbId = StringOption("--id-imdb", "IMDb identifier.");
        var tmdbId = new Option<int?>("--id-tmdb") { Description = "TMDB numeric identifier." };
        var tvdbId = new Option<int?>("--id-tvdb") { Description = "TVDB numeric identifier." };
        var tvmazeId = new Option<int?>("--id-tvmaze") { Description = "TVmaze numeric identifier." };
        var candidate = new Option<int?>("--candidate")
        {
            Description = "One-based provider search candidate; requires an explicit provider."
        };
        return new ProviderSelectionOptionSet(
            _dataSources,
            _validateProviderRegistration,
            provider,
            movieProvider,
            episodeProvider,
            animeProvider,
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
        CancellationToken cancellationToken) =>
        await WriteParseErrorsAsync(
            parseResult.CommandResult.Command.Name,
            parseResult.Errors
                .Select(error => error.Message)
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
            output,
            operationId,
            cancellationToken).ConfigureAwait(false);

    private static async Task<int> WriteParseErrorsAsync(
        string command,
        IReadOnlyList<string> messages,
        IConsoleOutput output,
        Guid operationId,
        CancellationToken cancellationToken)
    {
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

    private static ParserConfiguration CreateParserConfiguration(
        string workingDirectory)
    {
        return new ParserConfiguration
        {
            ResponseFileTokenReplacer =
                (token, out replacementTokens, out errorMessage) =>
                {
                    var tokens = new List<string>();
                    var activeFiles = new HashSet<string>(
                        OperatingSystem.IsWindows()
                            ? StringComparer.OrdinalIgnoreCase
                            : StringComparer.Ordinal);

                    void ReadResponseFile(string path)
                    {
                        var fullPath = Path.GetFullPath(path, workingDirectory);
                        if (activeFiles.Count >= 32)
                            throw new InvalidDataException("Response-file nesting exceeds 32 files.");
                        if (!activeFiles.Add(fullPath))
                            throw new InvalidDataException("Response files contain a recursive include.");

                        try
                        {
                            foreach (var line in File.ReadLines(fullPath))
                            {
                                var trimmed = line.Trim();
                                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                                    continue;

                                foreach (var value in Split(trimmed))
                                {
                                    if (value.StartsWith('@') && value.Length > 1)
                                        ReadResponseFile(value[1..]);
                                    else
                                        tokens.Add(value);
                                }
                            }
                        }
                        finally
                        {
                            activeFiles.Remove(fullPath);
                        }
                    }

                    try
                    {
                        ReadResponseFile(token);
                        replacementTokens = tokens;
                        errorMessage = null;
                        return true;
                    }
                    catch (InvalidDataException ex)
                    {
                        replacementTokens = [];
                        errorMessage = ex.Message;
                        return false;
                    }
                    catch (Exception ex) when (ex is
                        IOException or UnauthorizedAccessException or
                        ArgumentException or NotSupportedException)
                    {
                        replacementTokens = [];
                        errorMessage = "A response file could not be read or contains an invalid path.";
                        return false;
                    }
                }
        };
    }

    private static string GetCommandName(ParseResult parseResult)
    {
        var names = new List<string>();
        for (Command? command = parseResult.CommandResult.Command;
             command is not null and not RootCommand;
             command = command.Parents.OfType<Command>().FirstOrDefault())
        {
            names.Insert(0, command.Name);
        }

        return names.Count == 0
            ? ProductCommandName
            : string.Join(' ', names);
    }

    private static IReadOnlyList<string> ResolveHelpAlias(
        Command root,
        IReadOnlyList<string> arguments,
        out string? error)
    {
        error = null;
        if (arguments.Count == 0 ||
            !arguments[0].Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            return arguments;
        }

        if (arguments.Count == 1)
            return ["--help"];

        var command = root;
        var target = new List<string>();
        var index = 1;
        while (index < arguments.Count &&
               !arguments[index].StartsWith('-'))
        {
            var token = arguments[index];
            var child = command.Subcommands.FirstOrDefault(candidate =>
                candidate.Name.Equals(token, StringComparison.OrdinalIgnoreCase) ||
                candidate.Aliases.Contains(token, StringComparer.OrdinalIgnoreCase));
            if (child is null)
            {
                var requestedTarget = string.Join(
                    ' ',
                    arguments.Skip(1).TakeWhile(value => !value.StartsWith('-')));
                var validCommands = string.Join(", ", root.Subcommands.Select(item => item.Name));
                error =
                    $"Unknown help target '{requestedTarget}'. " +
                    $"Valid commands: {validCommands}. " +
                    "Use 'help <command>' or '<command> --help'.";
                var firstOptionIndex = Enumerable.Range(index + 1, arguments.Count - index - 1)
                    .FirstOrDefault(candidate => arguments[candidate].StartsWith('-'));
                return firstOptionIndex == 0
                    ? ["--help"]
                    : ["--help", .. arguments.Skip(firstOptionIndex)];
            }

            target.Add(child.Name);
            command = child;
            index++;
        }

        if (target.Count == 0)
            return [.. arguments.Skip(1), "--help"];

        var normalized = new List<string>(target);
        normalized.AddRange(arguments.Skip(index));
        normalized.Add("--help");
        return normalized;
    }

    private static IReadOnlyList<string> FindUnrecognizedOptions(
        IReadOnlyList<string> arguments,
        ParseResult parseResult)
    {
        var options = new Dictionary<string, Option>(StringComparer.Ordinal);
        for (Command? command = parseResult.CommandResult.Command;
             command is not null;
             command = command.Parents.OfType<Command>().FirstOrDefault())
        {
            foreach (var option in command.Options)
            {
                options.TryAdd(option.Name, option);
                foreach (var alias in option.Aliases)
                    options.TryAdd(alias, option);
            }
        }

        var builtIns = new HashSet<string>(StringComparer.Ordinal)
        {
            "--help",
            "-h",
            "-?",
            "/?",
            "--version"
        };
        var errors = new List<string>();
        for (var index = 0; index < arguments.Count; index++)
        {
            var token = arguments[index];
            if (token == "--")
                break;
            if (!token.StartsWith('-') || token == "-" || IsNegativeNumber(token))
                continue;

            var separator = token.IndexOfAny(['=', ':']);
            var optionName = separator >= 0 ? token[..separator] : token;
            if (builtIns.Contains(optionName))
                continue;
            if (!options.TryGetValue(optionName, out var option))
            {
                var suggestion = optionName.ToLowerInvariant() switch
                {
                    "--tmdb-id" => " Use '--id-tmdb' instead.",
                    "--tvdb-id" => " Use '--id-tvdb' instead.",
                    "--tvmaze-id" => " Use '--id-tvmaze' instead.",
                    "--imdb-id" => " Use '--id-imdb' instead.",
                    _ => string.Empty
                };
                errors.Add($"Unrecognized option '{optionName}'.{suggestion}");
                continue;
            }

            if (separator >= 0 || option.Arity.MinimumNumberOfValues == 0)
                continue;
            for (var valueIndex = 0;
                 valueIndex < option.Arity.MinimumNumberOfValues &&
                 index + 1 < arguments.Count;
                 valueIndex++)
            {
                var nextName = arguments[index + 1];
                var nextSeparator = nextName.IndexOfAny(['=', ':']);
                var normalizedNext = nextSeparator >= 0 ? nextName[..nextSeparator] : nextName;
                if (options.ContainsKey(normalizedNext) || builtIns.Contains(normalizedNext))
                    break;
                index++;
            }
        }

        return errors;
    }

    private static bool IsNegativeNumber(string token) =>
        token.Length > 1 &&
        token[0] == '-' &&
        double.TryParse(
            token,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out _);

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
            SubtitleRequest or SubtitleDownloadCommandRequest => 1,
            _ => 0
        };
        return string.Join(
            "; ",
            $"command={request.Command}",
            $"paths={pathCount}",
            $"workingDirectory={workingDirectory}",
            $"format={request.Output.Format.ToString().ToLowerInvariant()}",
            $"configuration={(request.Output.IgnoreConfiguration
                ? "defaults"
                : request.Output.ConfigurationPath is null
                    ? "persisted-or-discovered"
                    : "explicit-file")}",
            request.Output.ConfigurationPath is null
                ? "configurationPath=not-specified"
                : $"configurationPath={request.Output.ConfigurationPath}",
            $"batch={request.Output.Batch}",
            provider is null
                ? "explicitProvider=not-specified"
                : $"explicitProvider={provider}");
    }

    internal sealed record CommonOptions(
        Option<string> Format,
        Option<string> LegacyFormat,
        Option<bool> Json,
        Option<bool> Quiet,
        Option<bool> Verbose,
        Option<bool> NoStyle,
        Option<bool> Batch,
        Option<bool> ConfigIgnore,
        Option<string> ConfigPath,
        Option<bool> ConfigDump,
        string? EnvironmentFormat = null)
    {
        public string? GetFormat(ParseResult result) => result.GetValue(Format) ?? result.GetValue(LegacyFormat);
    }

    private sealed class ProviderSelectionOptionSet
    {
        private readonly IDataSourceCatalog _catalog;
        private readonly bool _validateProviderRegistration;
        private readonly Option<string> _provider;
        private readonly Option<string> _movieProvider;
        private readonly Option<string> _episodeProvider;
        private readonly Option<string> _animeProvider;
        private readonly Option<string> _providerId;
        private readonly Option<string> _imdbId;
        private readonly Option<int?> _tmdbId;
        private readonly Option<int?> _tvdbId;
        private readonly Option<int?> _tvmazeId;
        private readonly Option<int?> _candidate;

        public ProviderSelectionOptionSet(
            IDataSourceCatalog catalog,
            bool validateProviderRegistration,
            Option<string> provider,
            Option<string> movieProvider,
            Option<string> episodeProvider,
            Option<string> animeProvider,
            Option<string> providerId,
            Option<string> imdbId,
            Option<int?> tmdbId,
            Option<int?> tvdbId,
            Option<int?> tvmazeId,
            Option<int?> candidate)
        {
            _catalog = catalog;
            _validateProviderRegistration = validateProviderRegistration;
            _provider = provider;
            _movieProvider = movieProvider;
            _episodeProvider = episodeProvider;
            _animeProvider = animeProvider;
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
            command.Add(_animeProvider);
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
                parseResult.GetValue(_candidate),
                parseResult.GetValue(_animeProvider));
            return values is
            {
                Provider: null,
                MovieProvider: null,
                EpisodeProvider: null,
                AnimeProvider: null,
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
            var animeProvider = result.GetValue(_animeProvider);
            var providerId = result.GetValue(_providerId);
            var imdbId = result.GetValue(_imdbId);
            var tmdbId = result.GetValue(_tmdbId);
            var tvdbId = result.GetValue(_tvdbId);
            var tvmazeId = result.GetValue(_tvmazeId);
            var candidate = result.GetValue(_candidate);

            if (_validateProviderRegistration &&
                !string.IsNullOrWhiteSpace(provider) &&
                !_catalog.TryResolve(provider, out _))
                result.AddError($"Provider '{provider}' is not registered. Available: {Available(_catalog)}.");
            if (_validateProviderRegistration &&
                !string.IsNullOrWhiteSpace(movieProvider) &&
                !_catalog.TryResolveMovie(movieProvider, out _))
            {
                result.AddError(
                    $"Movie provider '{movieProvider}' is not registered. Available: " +
                    $"{string.Join(", ", _catalog.MovieProviders)}.");
            }
            if (_validateProviderRegistration &&
                !string.IsNullOrWhiteSpace(episodeProvider) &&
                !_catalog.TryResolveEpisode(episodeProvider, out _) &&
                !_catalog.TryResolveAnime(episodeProvider, out _))
            {
                result.AddError(
                    $"Episode provider '{episodeProvider}' is not registered. Available: " +
                    $"{string.Join(", ", _catalog.EpisodeProviders.Concat(_catalog.AnimeProviders).Distinct())}.");
            }
            if (_validateProviderRegistration &&
                !string.IsNullOrWhiteSpace(animeProvider) &&
                !_catalog.TryResolveAnime(animeProvider, out _))
            {
                result.AddError(
                    $"Anime provider '{animeProvider}' is not registered. Available: " +
                    $"{string.Join(", ", _catalog.AnimeProviders)}.");
            }

            var providerCount = new[] { provider, movieProvider, episodeProvider, animeProvider }
                .Count(value => !string.IsNullOrWhiteSpace(value));
            if (providerCount > 1)
                result.AddError(
                    "Use only one of --provider, --movie-api, --episode-api, or --anime-api.");

            var idCount = new[] { providerId, imdbId }
                .Count(value => !string.IsNullOrWhiteSpace(value)) +
                new[] { tmdbId.HasValue, tvdbId.HasValue, tvmazeId.HasValue }.Count(value => value);
            if (idCount > 1)
                result.AddError("Use only one provider or external ID option.");
            if (idCount > 0 &&
                providerCount == 0 &&
                !string.IsNullOrWhiteSpace(providerId))
            {
                result.AddError(
                    "An explicit ID requires --provider, --movie-api, --episode-api, or --anime-api.");
            }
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
                    .Concat(catalog.AnimeProviders)
                    .Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private sealed class BootstrapExecutor : ICommandExecutor
    {
        public Task<CommandExecutionResult> ExecuteAsync(
            CommandRequest request,
            CommandExecutionContext context,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException(
                "The bootstrap parser cannot execute commands.");
    }

    private sealed class BootstrapConsoleOutput : IConsoleOutput
    {
        public ValueTask WriteAsync(
            CommandOutputEvent outputEvent,
            CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private sealed class BootstrapInteraction : ICommandInteraction
    {
        public Task<bool> ConfirmAsync(
            string prompt,
            bool defaultValue = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(defaultValue);

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }
}
