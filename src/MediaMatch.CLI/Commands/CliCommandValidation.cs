namespace MediaMatch.CLI.Commands;

internal sealed record CliCommandValidation(
    bool Successful,
    string? Message = null)
{
    public static CliCommandValidation Success() => new(true);

    public static CliCommandValidation Error(string message) => new(false, message);
}
