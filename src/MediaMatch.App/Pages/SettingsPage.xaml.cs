using MediaMatch.App.Dialogs;
using MediaMatch.App.ViewModels;
using MediaMatch.App.Services;
using MediaMatch.Core.Expressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace MediaMatch.App.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }
    private readonly Button _retryLoadSettingsButton;

    public SettingsPage()
    {
        ViewModel = App.GetService<SettingsViewModel>();
        InitializeComponent();
        _retryLoadSettingsButton = new Button
        {
            Content = "Retry",
            Command = ViewModel.LoadSettingsCommand,
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetName(_retryLoadSettingsButton, "Retry loading settings");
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
        UpdateLoadState();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        // Load persisted settings when navigating to this page
        await ViewModel.LoadSettingsCommand.ExecuteAsync(null);

        // Show welcome banner if this is a first-run redirect
        if (e.Parameter is string param && param == "first-run")
        {
            ViewModel.ShowWelcomeBanner = true;
        }
        else if (e.Parameter is "opensubtitles")
        {
            FocusProviderControl(OpenSubtitlesKey);
        }
        else if (e.Parameter is "tmdb")
        {
            FocusProviderControl(TmdbApiKeyBox);
        }
        else if (e.Parameter is "omdb")
        {
            FocusProviderControl(OmdbApiKeyBox);
        }
        else if (e.Parameter is "tvdb")
        {
            FocusProviderControl(TvdbApiKeyBox);
        }
        else if (e.Parameter is "imdb-local")
        {
            FocusProviderControl(LocalImdbSettingsCard);
        }
    }

    protected override async void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        await ViewModel.WaitForPendingSettingsSavesAsync();
    }

    private void FocusProviderControl(FrameworkElement control)
    {
        ProvidersGroup.IsExpanded = true;
        if (control.IsLoaded)
            FocusSettingsControl(control);
        else
            control.Loaded += ProviderControl_Loaded;
    }

    private void ProviderControl_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement control)
            return;

        control.Loaded -= ProviderControl_Loaded;
        FocusSettingsControl(control);
    }

    private void FocusSettingsControl(FrameworkElement control)
    {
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

    private void GoToApiKeys_Click(object sender, RoutedEventArgs e)
    {
        FocusProviderControl(TmdbApiKeyBox);
    }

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
