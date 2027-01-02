using MediaMatch.Core.Configuration;
using MediaMatch.Core.Paths;

namespace MediaMatch.App.Services;

internal static class WalkthroughStartup
{
    internal static bool ShouldStart(bool settingsExist, bool? hasSeen, Func<string, string?> environment,
        bool captureBuild) =>
        (hasSeen == false || (!settingsExist && hasSeen is null)) &&
        !captureBuild &&
        string.IsNullOrWhiteSpace(environment(MediaMatchPaths.SettingsDirectoryVariable)) &&
        string.IsNullOrWhiteSpace(environment(MediaMatchPaths.LogDirectoryVariable)) &&
        string.IsNullOrWhiteSpace(environment("CI")) &&
        string.IsNullOrWhiteSpace(environment("GITHUB_ACTIONS")) &&
        string.IsNullOrWhiteSpace(environment("WINAPP_UI_WORKFLOW_ID"));

    // Claim under the repository lock before displaying step one. Closing the app, Esc,
    // Skip and Finish all consume the same one-time offer, even across two app windows.
    internal static async Task<bool> TryClaimAsync(ISettingsRepository repository)
    {
        var claimed = false;
        await repository.UpdateAsync(settings =>
        {
            if (settings.HasSeenWalkthrough != true)
            {
                settings.HasSeenWalkthrough = true;
                claimed = true;
            }
        });
        return claimed;
    }
}
