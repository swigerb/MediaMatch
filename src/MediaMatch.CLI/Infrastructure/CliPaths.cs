using MediaMatch.Core.Paths;

namespace MediaMatch.CLI.Infrastructure;

/// <summary>Resolves isolated paths used by the production CLI entry point.</summary>
internal sealed class CliPaths : MediaMatchPaths
{
    /// <summary>Initializes paths for this process.</summary>
    public CliPaths()
        : base()
    {
    }

    internal CliPaths(string settingsDirectory, string logDirectory)
        : base(settingsDirectory, logDirectory)
    {
    }
}
