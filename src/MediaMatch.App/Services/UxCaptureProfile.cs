#if MEDIAMATCH_UX_CAPTURE
using MediaMatch.Core.Paths;

namespace MediaMatch.App;

internal static class UxCaptureProfile
{
    public static bool Confirm()
    {
        // The launcher supplies a fresh working directory independently of the two overrides.
        var root = Environment.CurrentDirectory;
        var paths = new MediaMatchPaths();
        if (!Guid.TryParseExact(Path.GetFileName(root), "N", out _) ||
            paths.SettingsDirectory != Path.Combine(root, "settings") ||
            paths.LogDirectory != Path.Combine(root, "logs"))
            return false;

        using var confirmation = File.Create(Path.Combine(root, $"profile-ready-{Environment.ProcessId}"));
        return true;
    }
}
#endif
