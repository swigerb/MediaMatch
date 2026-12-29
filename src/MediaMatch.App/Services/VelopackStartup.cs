namespace MediaMatch.App;

internal static class VelopackStartup
{
    private static readonly HashSet<string> LifecycleHooks =
    [
        "--veloapp-install",
        "--veloapp-updated",
        "--veloapp-obsolete",
        "--veloapp-uninstall"
    ];

    /// <summary>Gets a value indicating whether this is the portable ZIP, which Velopack marks beside the app folder.</summary>
    public static bool IsPortable => File.Exists(Path.Combine(AppContext.BaseDirectory, "..", ".portable"));

    public static int ContinueAfterDispatch(string[] args, Func<int> runApplication)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(runApplication);

        return args.Any(LifecycleHooks.Contains) ? 0 : runApplication();
    }
}
