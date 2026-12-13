using MediaMatch.Commands;
using Spectre.Console;

namespace MediaMatch.CLI.Infrastructure;

internal sealed class CliCommandInteraction : ICommandInteraction
{
    public Task<bool> ConfirmAsync(
        string prompt,
        bool defaultValue = false,
        CancellationToken cancellationToken = default)
    {
        if (Console.IsInputRedirected)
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
        if (Console.IsInputRedirected || options.Count == 0)
            return Task.FromResult<string?>(null);
        var selected = AnsiConsole.Prompt(
            new SelectionPrompt<CommandSelectionOption>()
                .Title(Markup.Escape(prompt))
                .UseConverter(option => option.Label)
                .AddChoices(options));
        return Task.FromResult<string?>(selected.Value);
    }
}
