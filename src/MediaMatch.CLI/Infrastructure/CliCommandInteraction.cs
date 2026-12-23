using MediaMatch.Commands;
using Spectre.Console;

namespace MediaMatch.CLI.Infrastructure;

internal sealed class CliCommandInteraction : ICommandInteraction
{
    public static ICommandInteraction ForRequest(
        CommandOutputOptions output,
        ICommandInteraction interaction) =>
        output.Format == CommandOutputFormat.Json || output.Batch
            ? NonInteractiveCommandInteraction.Instance
            : interaction;

    public bool CanPrompt => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    public Task<bool> ConfirmAsync(
        string prompt,
        bool defaultValue = false,
        CancellationToken cancellationToken = default)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return Task.FromResult(false);
        return Task.FromResult(
            AnsiConsole.Confirm(
                Markup.Remove(prompt),
                defaultValue));
    }

    public Task<string?> SelectAsync(
        string prompt,
        IReadOnlyList<CommandSelectionOption> options,
        CancellationToken cancellationToken = default)
    {
        if (Console.IsInputRedirected ||
            Console.IsOutputRedirected ||
            options.Count == 0)
            return Task.FromResult<string?>(null);
        var selected = AnsiConsole.Prompt(
            new SelectionPrompt<CommandSelectionOption>()
                .Title(Markup.Escape(prompt))
                .UseConverter(CommandCandidatePresentation.Display)
                .AddChoices(options));
        return Task.FromResult<string?>(selected.Value);
    }

    private sealed class NonInteractiveCommandInteraction : ICommandInteraction
    {
        public static NonInteractiveCommandInteraction Instance { get; } = new();

        public bool CanPrompt => false;

        public Task<bool> ConfirmAsync(
            string prompt,
            bool defaultValue = false,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<string?> SelectAsync(
            string prompt,
            IReadOnlyList<CommandSelectionOption> options,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }
}
