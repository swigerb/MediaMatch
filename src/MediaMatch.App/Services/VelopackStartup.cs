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

    public static int ContinueAfterDispatch(string[] args, Func<int> runApplication)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(runApplication);

        return args.Any(LifecycleHooks.Contains) ? 0 : runApplication();
    }
}
