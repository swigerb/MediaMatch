using MediaMatch.App.Dialogs;
using MediaMatch.App.ViewModels;
using MediaMatch.App.Services;
using MediaMatch.Core.Expressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;

namespace MediaMatch.App.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }

    // The page binds to these directly: they are never null, so the bindings need no fallback values.
    public MediaServerConnectionViewModel Plex => ViewModel.Plex;
    public MediaServerConnectionViewModel Jellyfin => ViewModel.Jellyfin;
    public AiServiceViewModel AiService => ViewModel.AiService;
    public FolderWatchViewModel FolderWatch => ViewModel.FolderWatch;

    private readonly Button _retryLoadSettingsButton;
    private readonly PageFocusReturn _providerFocus;

    public SettingsPage()
    {
        ViewModel = App.GetService<SettingsViewModel>();
        InitializeComponent();
        // Settings cards look up the toolkit's own sizes before the application resources.
        TypeRampResources.AttachTo(this);
        // This panel merges the toolkit's settings dictionary, whose sizes would win over the type scale.
        TypeRampResources.AttachTo(ProviderCardsFooter);
        _providerFocus = new PageFocusReturn(this);
        Loaded += (_, _) =>
        {
            ViewModel.StartProviderHealthUpdates(update => DispatcherQueue.TryEnqueue(() => update()));
            FolderWatch.Follow(update => DispatcherQueue.TryEnqueue(() => update()));
            ViewModel.StartAppUpdateProgress(update => DispatcherQueue.TryEnqueue(() => update()));
        };
        Unloaded += (_, _) =>
        {
            _providerFocus.Cancel();
            ViewModel.StopProviderHealthUpdates();
            FolderWatch.StopFollowing();
            ViewModel.StopAppUpdateProgress();
        };
        _retryLoadSettingsButton = new Button
        {
            Content = UiText.Get("ConfigRetry"),
            Command = ViewModel.LoadSettingsCommand,
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetName(_retryLoadSettingsButton, UiText.Get("ConfigRetryLoad"));
        AutomationProperties.SetAutomationId(
            _retryLoadSettingsButton,
            "RetryLoadSettingsButton");
        SettingsNotification.ActionButton = _retryLoadSettingsButton;

        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.StatusMessage) &&
                string.IsNullOrEmpty(ViewModel.StatusMessage))
            {
                SettingsNotification.IsOpen = false;
            }
            else if (e.PropertyName == nameof(SettingsViewModel.StatusMessage))
            {
                ShowNotification(ViewModel.StatusMessage, ViewModel.StatusSeverity);
            }

            if (e.PropertyName is
                nameof(SettingsViewModel.HasLoadedSettings) or
                nameof(SettingsViewModel.NeedsSettingsLoadRetry))
            {
                UpdateLoadState();
            }

            AnnounceProviderTestResult(e.PropertyName);
        };
        AnnounceServerTestResult(Plex, PlexServerTestResult);
        AnnounceServerTestResult(Jellyfin, JellyfinServerTestResult);
        UpdateLoadState();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        FrameworkElement? target = e.Parameter switch
        {
            "opensubtitles" => OpenSubtitlesKey,
            "tmdb" => TmdbApiKeyBox,
            "omdb" => OmdbApiKeyBox,
            "tvdb" => TvdbApiKeyBox,
            "imdb-local" => LocalImdbSettingsCard,
            _ => null
        };

        var load = ViewModel.LoadSettingsCommand.ExecuteAsync(null);
        if (target is not null)
            await FocusProviderControlAsync(target, load);
        else
            await load;
    }

    protected override async void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _providerFocus.Cancel();
        await ViewModel.WaitForPendingSettingsSavesAsync();
    }

    private Task FocusProviderControlAsync(FrameworkElement control, Task load)
    {
        ProvidersGroup.IsExpanded = true;
        if (control.IsLoaded)
            return FocusSettingsControlAsync(control, load);

        control.Loaded += ProviderLoaded;
        return load;

        async void ProviderLoaded(object sender, RoutedEventArgs e)
        {
            control.Loaded -= ProviderLoaded;
            await FocusSettingsControlAsync(control, load);
        }
    }

    private async Task FocusSettingsControlAsync(FrameworkElement control, Task load)
    {
        // Start observing on realization, after the old page has given up focus.
        if (!ReferenceEquals(Frame?.Content, this) || XamlRoot is null)
            return;

        var request = _providerFocus.Capture();
        await load;

        if (!_providerFocus.TryRelease(request) || !ViewModel.HasLoadedSettings ||
            !control.IsLoaded || !ReferenceEquals(Frame?.Content, this) ||
            XamlRoot is not { } root || !ReferenceEquals(root.Content, request.Root) ||
            !request.Policy.ShouldFocusHandoff(
                request.InitialFocus, FocusManager.GetFocusedElement(root),
                App.MainWindow.IsCommandConsoleOpen, App.MainWindow.HasOpenModalDialog()))
            return;

        var position = control.TransformToVisual(SettingsScrollViewer).TransformPoint(default);
        var offset = SettingsScrollViewer.VerticalOffset + position.Y - SettingsScrollViewer.ViewportHeight / 2;
        SettingsScrollViewer.ChangeView(null, Math.Max(0, offset), null, disableAnimation: true);
        control.Focus(FocusState.Programmatic);
    }

    private void ShowNotification(string message, SettingsStatusSeverity severity)
    {
        SettingsNotification.Message = message;
        SettingsNotification.Severity = severity switch
        {
            SettingsStatusSeverity.Success => InfoBarSeverity.Success,
            SettingsStatusSeverity.Warning => InfoBarSeverity.Warning,
            SettingsStatusSeverity.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational
        };
        SettingsNotification.IsOpen = true;
    }

    private void UpdateLoadState()
    {
        SettingsNotification.IsClosable = ViewModel.HasLoadedSettings;
        _retryLoadSettingsButton.Visibility = ViewModel.NeedsSettingsLoadRetry
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void GoToApiKeys_Click(object sender, RoutedEventArgs e) =>
        await FocusProviderControlAsync(TmdbApiKeyBox, ViewModel.LoadSettingsCommand.ExecutionTask ?? Task.CompletedTask);

    private void AnnounceProviderTestResult(string? propertyName)
    {
        var region = propertyName switch
        {
            nameof(SettingsViewModel.TmdbTestStatus) => TmdbKeyTestResult,
            nameof(SettingsViewModel.OmdbTestStatus) => OmdbKeyTestResult,
            nameof(SettingsViewModel.TvdbTestStatus) => TvdbKeyTestResult,
            nameof(SettingsViewModel.OpenSubtitlesTestStatus) =>
                OpenSubtitlesKeyTestResult,
            _ => null
        };
        if (region is null)
            return;

        var text = propertyName switch
        {
            nameof(SettingsViewModel.TmdbTestStatus) => ViewModel.TmdbTestStatus,
            nameof(SettingsViewModel.OmdbTestStatus) => ViewModel.OmdbTestStatus,
            nameof(SettingsViewModel.TvdbTestStatus) => ViewModel.TvdbTestStatus,
            nameof(SettingsViewModel.OpenSubtitlesTestStatus) =>
                ViewModel.OpenSubtitlesTestStatus,
            _ => string.Empty
        };
        LiveRegionAnnouncer.Raise(region, text);
    }

    private static void AnnounceServerTestResult(
        MediaServerConnectionViewModel server,
        TextBlock region) =>
        server.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MediaServerConnectionViewModel.TestStatus))
                LiveRegionAnnouncer.Raise(region, server.TestStatus);
        };

    private async void EditMoviePattern_Click(object sender, RoutedEventArgs e) =>
        await EditPatternAsync(
            ExpressionEditorViewModel.CategoryMovies,
            ViewModel.MovieRenamePattern,
            expression => ViewModel.MovieRenamePattern = expression);

    private async void EditSeriesPattern_Click(object sender, RoutedEventArgs e) =>
        await EditPatternAsync(
            ExpressionEditorViewModel.CategoryTv,
            ViewModel.SeriesRenamePattern,
            expression => ViewModel.SeriesRenamePattern = expression);

    private async void EditAnimePattern_Click(object sender, RoutedEventArgs e) =>
        await EditPatternAsync(
            ExpressionEditorViewModel.CategoryAnime,
            ViewModel.AnimeRenamePattern,
            expression => ViewModel.AnimeRenamePattern = expression);

    private static async Task EditPatternAsync(
        string category,
        string expression,
        Action<string> applyExpression)
    {
        var dialog = new ExpressionEditorDialog(
            App.GetService<IExpressionEngine>(),
            expression,
            applyMode: true,
            category);
        var result = await App.GetService<IDialogService>().ShowAsync(dialog);
        if (dialog.ViewModel.TryGetAppliedExpression(
                result == ContentDialogResult.Primary,
                out var appliedExpression))
        {
            applyExpression(appliedExpression);
        }
    }
}
