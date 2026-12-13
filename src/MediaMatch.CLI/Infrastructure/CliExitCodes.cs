namespace MediaMatch.CLI.Infrastructure;

/// <summary>Stable process exit codes for MediaMatch CLI commands.</summary>
internal static class CliExitCodes
{
    /// <summary>The command completed without failed items.</summary>
    internal const int Success = 0;

    /// <summary>The command completed with one or more operational failures.</summary>
    internal const int Failure = 1;

    /// <summary>The command line or persisted configuration is invalid.</summary>
    internal const int UsageOrConfiguration = 2;
}
