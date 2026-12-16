#if MEDIAMATCH_UNO_LINUX
namespace MediaMatch.App.Linux.ViewModels;
#elif MEDIAMATCH_UNO_MACOS
namespace MediaMatch.App.macOS.ViewModels;
#else
namespace MediaMatch.App.ViewModels;
#endif

public static class ConsolePaneLayoutPolicy
{
    public const double WideEntryMinWidth = 700;

    public static string EntryLayoutState(double paneWidth) =>
        paneWidth < WideEntryMinWidth
            ? "NarrowEntryLayout"
            : "WideEntryLayout";
}
