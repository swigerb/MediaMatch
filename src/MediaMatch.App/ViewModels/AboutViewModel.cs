using System.Reflection;
using System.Runtime.InteropServices;
using MediaMatch.Application.Metadata;
using MediaMatch.Core.Services;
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

    public static string GetFooterVersion(Assembly assembly, bool includeBuild = false)
    {
#if MEDIAMATCH_STORE
        var channel = UiText.Get("ShellStoreBuild");
#elif MEDIAMATCH_VELOPACK
        var channel = UiText.Get("ShellVelopackBuild");
#else
        var channel = UiText.Get("ShellDirectBuild");
#endif
        var version = includeBuild ? GetInformationalVersion(assembly) : GetDisplayVersion(assembly);
        return UiText.Format("ShellProductVersion", version, channel);
    }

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
            UiText.Format("ConfigOs", operatingSystem, operatingSystemArchitecture),
            UiText.Format("ConfigProcess", processArchitecture),
            UiText.Format("ConfigFramework", frameworkDescription));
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
        AttributionSources = attributions.Sources.Select(source => source with
        {
            DisplayName = LocalizeLinkText(source.DisplayName),
            AttributionText = LocalizeAttribution(source.AttributionText),
            PrimaryLink = LocalizeLink(source.PrimaryLink),
            SecondaryLink = source.SecondaryLink is null ? null : LocalizeLink(source.SecondaryLink)
        }).ToArray();
    }

    /// <summary>Gets registry-backed metadata attribution for the About page.</summary>
    public AboutAttributionModel Attributions { get; }

    public IReadOnlyList<ProviderAttribution> AttributionSources { get; }

    internal static string LocalizeAttribution(string text)
    {
        var localized = text switch
        {
            "TV data provided by TVmaze, licensed under CC BY-SA 4.0." => UiText.Get("ConfigTvMazeCredit"),
            "Movie data from Wikidata, available under CC0 1.0 (public domain)." => UiText.Get("ConfigWikidataCredit"),
            "Anime data provided by the AniList public API." => UiText.Get("ConfigAniListCredit"),
            "Anime episode data provided by Jikan, an unofficial MyAnimeList API." => UiText.Get("ConfigJikanCredit"),
            "Optional BYOK provider: OMDb API." => UiText.Get("ConfigOmdbCredit"),
            "Optional BYOK provider: TheTVDB. Metadata provided by TheTVDB." => UiText.Get("ConfigTvdbCredit"),
            "Local metadata read from NFO sidecar files." => UiText.Format("ConfigSidecarCredit", "NFO"),
            "Local metadata read from XML sidecar files." => UiText.Format("ConfigSidecarCredit", "XML"),
            "Songs identified by sound with AcoustID, licensed under CC BY-SA 3.0." => UiText.Get("ConfigAcoustIdCredit"),
            "Song details from MusicBrainz, available under CC0 1.0 (public domain)." => UiText.Get("ConfigMusicBrainzCredit"),
            "Metadata supplied by AniDB." => UiText.Get("ConfigAniDbCredit"),
            "This product uses the TMDB API but is not endorsed or certified by TMDB." => UiText.Get("ConfigTmdbCredit"),
            LocalImdbIndexTerms.Notice => UiText.Get("ConfigImdbCredit"),
            _ => text
        };

        // Retain the exact required notices alongside their translations.
        return localized != text && (text == LocalImdbIndexTerms.Notice ||
            text == "This product uses the TMDB API but is not endorsed or certified by TMDB.")
            ? string.Join(Environment.NewLine, localized, text)
            : localized;
    }

    private static AttributionLink LocalizeLink(AttributionLink link) => link with
    {
        Text = LocalizeLinkText(link.Text),
        AutomationName = link.AutomationName switch
        {
            "TVmaze source API" => UiText.Get("ConfigTvMazeApi"),
            "MediaMatch project for NFO metadata" => UiText.Format("ConfigMetadataProject", "NFO"),
            "MediaMatch project for XML metadata" => UiText.Format("ConfigMetadataProject", "XML"),
            var name when name.EndsWith(" website", StringComparison.Ordinal) =>
                UiText.Format("ConfigWebsite", LocalizeLinkText(name[..^" website".Length])),
            var name when name.EndsWith(" source", StringComparison.Ordinal) =>
                UiText.Format("ConfigSource", name[..^" source".Length]),
            _ => LocalizeLinkText(link.AutomationName)
        }
    };

    private static string LocalizeLinkText(string text) => text switch
    {
        "TVmaze license, CC BY-SA 4.0" => UiText.Format("ConfigProviderLicense", "TVmaze", "CC BY-SA 4.0"),
        "Wikidata license, CC0 1.0" => UiText.Format("ConfigProviderLicense", "Wikidata", "CC0 1.0"),
        "AcoustID license, CC BY-SA 3.0" => UiText.Format("ConfigProviderLicense", "AcoustID", "CC BY-SA 3.0"),
        "MediaMatch project" => UiText.Get("ConfigProject"),
        "IMDb Non-Commercial Datasets" => UiText.Get("ConfigImdbDatasets"),
        var api when api.EndsWith(" API", StringComparison.Ordinal) => UiText.Format("ConfigApi", api[..^4]),
        _ => text
    };

    /// <summary>Gets the application name.</summary>
    public string AppName => "Media Match";

    /// <summary>Gets the formatted application version string.</summary>
    public string Version => AppVersionFormatter.GetDisplayVersion(GetType().Assembly);

    /// <summary>Gets the application description text.</summary>
    public string Description => UiText.Get("ConfigDescription");

    /// <summary>Gets non-sensitive application and runtime facts for a bug report.</summary>
    public string EnvironmentSummary => AppEnvironmentReport.Format(
        AppVersionFormatter.GetInformationalVersion(GetType().Assembly),
        RuntimeInformation.OSDescription,
        RuntimeInformation.OSArchitecture,
        RuntimeInformation.ProcessArchitecture,
        RuntimeInformation.FrameworkDescription);

    /// <summary>Gets the software license name.</summary>
    public string License => UiText.Get("ConfigLicense");

    /// <summary>Gets the copyright notice.</summary>
    public string Copyright => UiText.Format("ConfigCopyright", DateTime.Now.Year);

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
            CopyStatus = UiText.Get("ConfigEnvironmentCopied");
        }
        catch (COMException)
        {
            CopyStatus = UiText.Get("ConfigEnvironmentCopyFailed");
        }
    }
#endif
}
