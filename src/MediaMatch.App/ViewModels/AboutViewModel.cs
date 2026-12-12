using System.Reflection;
#if !MEDIAMATH_TESTS
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Windows.System;
#endif

namespace MediaMatch.App.ViewModels;

/// <summary>Formats the assembly informational version for user-visible surfaces.</summary>
public static class AppVersionFormatter
{
    public static string GetDisplayVersion(Assembly assembly)
    {
        var informationalVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        return FormatDisplayVersion(
            informationalVersion ?? assembly.GetName().Version?.ToString(3));
    }

    public static string FormatDisplayVersion(string? version)
    {
        var normalized = (version ?? string.Empty).Split('+', 2)[0].Trim();
        if (normalized.StartsWith('v'))
            normalized = normalized[1..];

        return $"v{(string.IsNullOrWhiteSpace(normalized) ? "0.0.0" : normalized)}";
    }
}

#if !MEDIAMATH_TESTS
/// <summary>
/// ViewModel for the About page — version info, links, and credits.
/// </summary>
public partial class AboutViewModel : ViewModelBase
{
    /// <summary>Gets the application name.</summary>
    public string AppName => "Media Match";

    /// <summary>Gets the formatted application version string.</summary>
    public string Version => AppVersionFormatter.GetDisplayVersion(GetType().Assembly);

    /// <summary>Gets the application description text.</summary>
    public string Description => "A modern, open-source media file organizer and renamer. " +
        "Media Match identifies TV episodes and movies, fetches metadata from online databases, " +
        "and renames your media files with a consistent, clean naming convention.";

    /// <summary>Gets the software license name.</summary>
    public string License => "MIT License";

    /// <summary>Gets the copyright notice.</summary>
    public string Copyright => $"© {DateTime.Now.Year} Media Match Contributors";

    /// <summary>Gets the GitHub repository URL.</summary>
    public string GitHubUrl => "https://github.com/swigerb/MediaMatch";

    [RelayCommand]
    private async Task OpenGitHubAsync()
    {
        await Launcher.LaunchUriAsync(new Uri(GitHubUrl));
    }
}
#endif
