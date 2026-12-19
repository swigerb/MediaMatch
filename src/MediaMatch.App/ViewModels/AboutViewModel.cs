using System.Reflection;
using System.Runtime.InteropServices;
using MediaMatch.Application.Metadata;
#if !MEDIAMATH_TESTS
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
#endif

namespace MediaMatch.App.ViewModels;

/// <summary>Formats the assembly informational version for user-visible surfaces.</summary>
public static class AppVersionFormatter
{
    public static string GetDisplayVersion(Assembly assembly)
        => FormatDisplayVersion(GetInformationalVersion(assembly));

    public static string GetInformationalVersion(Assembly assembly)
    {
        var version = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        return version ?? assembly.GetName().Version?.ToString() ?? "unknown";
    }

    public static string FormatDisplayVersion(string? version)
    {
        var normalized = (version ?? string.Empty).Split('+', 2)[0].Trim();
        if (normalized.StartsWith('v'))
            normalized = normalized[1..];

        return $"v{(string.IsNullOrWhiteSpace(normalized) ? "0.0.0" : normalized)}";
    }
}

/// <summary>Builds a privacy-safe environment report for bug reports.</summary>
public static class AppEnvironmentReport
{
    public static string Format(
        string version,
        string operatingSystem,
        Architecture operatingSystemArchitecture,
        Architecture processArchitecture,
        string frameworkDescription) =>
        string.Join(
            Environment.NewLine,
            $"Media Match {version}",
            $"OS: {operatingSystem} ({operatingSystemArchitecture})",
            $"Process: {processArchitecture}",
            $".NET: {frameworkDescription}");
}

/// <summary>
/// ViewModel for the About page — version info, links, and credits.
/// </summary>
public partial class AboutViewModel : ViewModelBase
{
    public AboutViewModel(AboutAttributionModel attributions)
    {
        ArgumentNullException.ThrowIfNull(attributions);
        Attributions = attributions;
    }

    /// <summary>Gets registry-backed metadata attribution for the About page.</summary>
    public AboutAttributionModel Attributions { get; }

    /// <summary>Gets the application name.</summary>
    public string AppName => "Media Match";

    /// <summary>Gets the formatted application version string.</summary>
    public string Version => AppVersionFormatter.GetDisplayVersion(GetType().Assembly);

    /// <summary>Gets the application description text.</summary>
    public string Description => "An open-source desktop tool for matching TV episodes, movies, " +
        "and music, reviewing proposed names, and organizing media files with Move, Copy, Hardlink, or Symlink. " +
        "Preview, validation, and undo keep every change explicit.";

    /// <summary>Gets non-sensitive application and runtime facts for a bug report.</summary>
    public string EnvironmentSummary => AppEnvironmentReport.Format(
        AppVersionFormatter.GetInformationalVersion(GetType().Assembly),
        RuntimeInformation.OSDescription,
        RuntimeInformation.OSArchitecture,
        RuntimeInformation.ProcessArchitecture,
        RuntimeInformation.FrameworkDescription);

    /// <summary>Gets the software license name.</summary>
    public string License => "MIT License";

    /// <summary>Gets the copyright notice.</summary>
    public string Copyright => $"© {DateTime.Now.Year} Media Match Contributors";

    /// <summary>Gets the GitHub repository URL.</summary>
    public string GitHubUrl => "https://github.com/swigerb/MediaMatch";

#if !MEDIAMATH_TESTS
    [RelayCommand]
    private async Task OpenGitHubAsync()
    {
        await Launcher.LaunchUriAsync(new Uri(GitHubUrl));
    }

    [ObservableProperty]
    public partial string CopyStatus { get; set; } = string.Empty;

    [RelayCommand]
    private void CopyVersionAndEnvironment()
    {
        var package = new DataPackage
        {
            RequestedOperation = DataPackageOperation.Copy
        };
        package.SetText(EnvironmentSummary);
        try
        {
            Clipboard.SetContent(package);
            CopyStatus = "Version and environment copied.";
        }
        catch (COMException)
        {
            CopyStatus = "Could not copy version and environment. Check the clipboard and try again.";
        }
    }
#endif
}
