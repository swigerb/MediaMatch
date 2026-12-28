using System.CommandLine;
using System.CommandLine.Completions;
using System.CommandLine.Parsing;
using System.Reflection;

namespace MediaMatch.Commands;

public sealed partial class MediaMatchCommandLine
{
    /// <summary>The hidden command used by generated shell completion scripts.</summary>
    public const string CompletionRequestCommand = "__complete";

    /// <summary>The shells supported by <c>completion</c>.</summary>
    public static IReadOnlyList<string> CompletionShells { get; } = ["bash", "zsh", "fish", "powershell"];

    private static readonly string[] MediaTypeNames = ["auto", "movie", "episode", "music"];

    /// <summary>Returns the embedded agent skill document (also published as docs/cli-for-agents.md).</summary>
    public static string ReadSkill()
    {
        using var stream = typeof(MediaMatchCommandLine).Assembly
            .GetManifestResourceStream("MediaMatch.Commands.SKILL.md")
            ?? throw new InvalidOperationException("The embedded SKILL.md resource is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Returns the completion script for a supported shell.</summary>
    public static string GetCompletionScript(string shell) =>
        shell.ToLowerInvariant() switch
        {
            "bash" => BashCompletion,
            "zsh" => ZshCompletion,
            "fish" => FishCompletion,
            "powershell" or "pwsh" => PowerShellCompletion,
            _ => throw new ArgumentException(
                $"Unsupported shell '{shell}'. Valid shells: {string.Join(", ", CompletionShells)}.",
                nameof(shell))
        };

    /// <summary>
    /// Returns every visible command path that runs an action (for example <c>history list</c>),
    /// in tree order. Used to generate documentation and end-to-end coverage.
    /// </summary>
    public static IReadOnlyList<string> GetCommandPaths()
    {
        var parser = new MediaMatchCommandLine(
            new BootstrapExecutor(),
            new RegisteredDataSourceCatalog([], []),
            logger: null,
            validateProviderRegistration: false);
        var root = parser.CreateRootCommand(
            Guid.NewGuid(),
            NormalizeWorkingDirectory(null),
            new BootstrapConsoleOutput(),
            new BootstrapInteraction(),
            out _);
        var paths = new List<string>();

        void Visit(Command command, string prefix)
        {
            foreach (var child in command.Subcommands.Where(child => !child.Hidden))
            {
                var path = prefix.Length == 0 ? child.Name : $"{prefix} {child.Name}";
                if (child.Action is not null)
                    paths.Add(path);
                Visit(child, path);
            }
        }

        Visit(root, string.Empty);
        return paths;
    }

    private Option<bool> AddDiscoveryCommands(
        RootCommand root,
        CommonOptions common,
        Guid operationId,
        IConsoleOutput output)
    {
        var skill = new Option<bool>("--skill")
        {
            Description = "Print the agent skill guide (safe workflow, JSON envelope, exit codes) and exit."
        };
        root.Add(skill);

        var shell = new Argument<string>("shell")
        {
            Description = $"Shell: {string.Join(", ", CompletionShells)}."
        };
        shell.CompletionSources.Add(CompletionShells.ToArray());
        var completion = new Command(
            "completion",
            "Print a shell completion script. See docs/cli-for-agents.md for install snippets.");
        completion.Add(shell);
        completion.Validators.Add(result =>
        {
            var value = result.GetValue(shell);
            if (value is null ||
                !CompletionShells.Contains(value, StringComparer.OrdinalIgnoreCase) &&
                !value.Equals("pwsh", StringComparison.OrdinalIgnoreCase))
            {
                result.AddError(
                    $"Unsupported shell '{value}'. Valid shells: {string.Join(", ", CompletionShells)}.");
            }
        });
        completion.SetAction(async (parseResult, cancellationToken) =>
        {
            await output.WriteAsync(
                CommandOutputEvent.CreateMessage(
                    operationId,
                    1,
                    GetCompletionScript(parseResult.GetValue(shell)!)),
                cancellationToken).ConfigureAwait(false);
            return MediaMatchExitCodes.Success;
        });
        root.Add(completion);

        var position = new Option<int?>("--position")
        {
            Description = "Cursor offset in the command line."
        };
        var line = new Argument<string>("line")
        {
            Description = "The full command line, including the program name.",
            Arity = ArgumentArity.ZeroOrOne
        };
        var complete = new Command(CompletionRequestCommand, "Return completion candidates.")
        {
            Hidden = true
        };
        complete.Add(position);
        complete.Add(line);
        complete.SetAction(async (parseResult, cancellationToken) =>
        {
            var candidates = Complete(
                root,
                parseResult.GetValue(line) ?? string.Empty,
                parseResult.GetValue(position));
            if (candidates.Count > 0)
            {
                await output.WriteAsync(
                    CommandOutputEvent.CreateMessage(
                        operationId,
                        1,
                        string.Join('\n', candidates)),
                    cancellationToken).ConfigureAwait(false);
            }
            return MediaMatchExitCodes.Success;
        });
        root.Add(complete);

        AddValueCompletions(root);
        return skill;
    }

    private static async Task<int> WriteSkillAsync(
        System.CommandLine.ParseResult parseResult,
        CommonOptions common,
        Guid operationId,
        IConsoleOutput output,
        CancellationToken cancellationToken)
    {
        _ = parseResult;
        _ = common;
        await output.WriteAsync(
            CommandOutputEvent.CreateMessage(operationId, 1, ReadSkill().TrimEnd('\n')),
            cancellationToken).ConfigureAwait(false);
        return MediaMatchExitCodes.Success;
    }

    /// <summary>Computes completion candidates for a full command line at a cursor offset.</summary>
    internal static IReadOnlyList<string> Complete(
        Command root,
        string commandLine,
        int? cursor)
    {
        var position = Math.Clamp(cursor ?? commandLine.Length, 0, commandLine.Length);
        var consumed = ProgramTokenLength(commandLine);
        var arguments = commandLine[consumed..];
        var relative = Math.Clamp(position - consumed, 0, arguments.Length);
        IReadOnlyList<string> candidates;
        try
        {
            candidates = root.Parse(arguments)
                .GetCompletions(relative)
                .Select(item => item.Label)
                .Where(label => !label.StartsWith("__", StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
        catch (InvalidOperationException)
        {
            // A validator read an option whose value is not typed yet; offer that option's values.
            candidates = CompleteOptionValue(root, arguments[..relative]);
        }

        // Like most shells, offer options only once the current word starts with '-'.
        var wordStart = relative == 0 ? 0 : arguments.LastIndexOfAny([' ', '\t'], relative - 1) + 1;
        var word = arguments[wordStart..relative];
        if (word.StartsWith('-'))
            return candidates;
        var values = candidates.Where(label => !IsOptionToken(label)).ToArray();
        return values.Length > 0 ? values : candidates;
    }

    private static bool IsOptionToken(string label) =>
        label.StartsWith('-') || label.StartsWith('/');

    private static IReadOnlyList<string> CompleteOptionValue(Command root, string arguments)
    {
        var tokens = CommandLineParser.SplitCommandLine(arguments).ToArray();
        var endsWithSpace = arguments.Length > 0 && char.IsWhiteSpace(arguments[^1]);
        var optionIndex = endsWithSpace ? tokens.Length - 1 : tokens.Length - 2;
        if (optionIndex < 0)
            return [];
        var prefix = endsWithSpace ? string.Empty : tokens[^1];
        Command command = root;
        foreach (var token in tokens.Take(optionIndex))
        {
            if (command.Subcommands.FirstOrDefault(child => child.Name == token) is { } child)
                command = child;
        }

        var option = command.Options
            .Concat(root.Options.Where(candidate => candidate.Recursive))
            .FirstOrDefault(candidate =>
                candidate.Name == tokens[optionIndex] ||
                candidate.Aliases.Contains(tokens[optionIndex]));
        if (option is null)
            return [];
        return option
            .GetCompletions(CompletionContext.Empty)
            .Select(item => item.Label)
            .Where(label => label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static int ProgramTokenLength(string commandLine)
    {
        var index = 0;
        while (index < commandLine.Length && char.IsWhiteSpace(commandLine[index]))
            index++;
        if (index < commandLine.Length && commandLine[index] is '"' or '\'')
        {
            var quote = commandLine[index];
            var close = commandLine.IndexOf(quote, index + 1);
            index = close < 0 ? commandLine.Length : close + 1;
        }
        else
        {
            while (index < commandLine.Length && !char.IsWhiteSpace(commandLine[index]))
                index++;
        }

        while (index < commandLine.Length && char.IsWhiteSpace(commandLine[index]))
            index++;
        return index;
    }

    private void AddValueCompletions(Command command)
    {
        if (command.Name is "lookup" or "missing")
            return;

        foreach (var option in command.Options)
        {
            switch (option.Name)
            {
                case "--preset":
                    option.CompletionSources.Add(PresetNames.ToArray());
                    break;
                case "--media":
                    option.CompletionSources.Add(MediaTypeNames);
                    break;
                case "--provider":
                    option.CompletionSources.Add(
                        _dataSources.MovieProviders
                            .Concat(_dataSources.EpisodeProviders)
                            .Concat(_dataSources.AnimeProviders)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToArray());
                    break;
                case "--movie-api":
                    option.CompletionSources.Add(_dataSources.MovieProviders.ToArray());
                    break;
                case "--episode-api":
                    option.CompletionSources.Add(_dataSources.EpisodeProviders.ToArray());
                    break;
                case "--anime-api":
                    option.CompletionSources.Add(_dataSources.AnimeProviders.ToArray());
                    break;
            }
        }

        foreach (var child in command.Subcommands)
            AddValueCompletions(child);
    }

    private const string BashCompletion =
        """
        # bash completion for mediamatch. Install: mediamatch completion bash > ~/.local/share/bash-completion/completions/mediamatch
        _mediamatch_complete()
        {
            local candidates
            candidates="$("${COMP_WORDS[0]}" __complete --output-format table --position "${COMP_POINT}" -- "${COMP_LINE}" 2>/dev/null)" || return 0
            local IFS=$'\n'
            COMPREPLY=($(compgen -W "${candidates}" -- "${COMP_WORDS[COMP_CWORD]}"))
        }
        complete -o default -F _mediamatch_complete mediamatch MediaMatch.CLI
        """;

    private const string ZshCompletion =
        """
        #compdef mediamatch MediaMatch.CLI
        # zsh completion for mediamatch. Install: mediamatch completion zsh > "${fpath[1]}/_mediamatch"
        _mediamatch() {
            local -a candidates
            candidates=("${(@f)$(${words[1]} __complete --output-format table --position ${CURSOR} -- "${BUFFER}" 2>/dev/null)}")
            compadd -a candidates
        }
        if (( $+functions[compdef] )); then
            compdef _mediamatch mediamatch MediaMatch.CLI
        fi
        """;

    private const string FishCompletion =
        """
        # fish completion for mediamatch. Install: mediamatch completion fish > ~/.config/fish/completions/mediamatch.fish
        function __mediamatch_complete
            set -l line (commandline -cp)
            set -l program (commandline -opc)[1]
            $program __complete --output-format table --position (string length -- "$line") -- "$line" 2>/dev/null
        end
        complete -c mediamatch -f -a '(__mediamatch_complete)'
        complete -c MediaMatch.CLI -f -a '(__mediamatch_complete)'
        """;

    private const string PowerShellCompletion =
        """
        # PowerShell completion for mediamatch. Install: mediamatch completion powershell | Out-String | Invoke-Expression (add to $PROFILE)
        Register-ArgumentCompleter -Native -CommandName 'mediamatch', 'mediamatch.exe', 'MediaMatch.CLI', 'MediaMatch.CLI.exe' -ScriptBlock {
            param($wordToComplete, $commandAst, $cursorPosition)
            $line = $commandAst.Extent.Text
            $position = $cursorPosition - $commandAst.Extent.StartOffset
            $program = $commandAst.CommandElements[0].Extent.Text
            & $program __complete --output-format table --position $position -- $line 2>$null |
                Where-Object { $_ -like "$wordToComplete*" } |
                ForEach-Object { [System.Management.Automation.CompletionResult]::new($_, $_, 'ParameterValue', $_) }
        }
        """;
}
