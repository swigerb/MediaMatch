using MediaMatch.App.Pages;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using MediaMatch.Core.Configuration;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using Windows.Foundation;

namespace MediaMatch.App;

public sealed partial class MainWindow
{
    private bool _windowClosed;
    private bool _offerWalkthrough;
    private bool _navigatingTour;
    private bool _returnToHelp;
    private bool _restoreWelcome;
    private int _tourIndex = -1;
    private FrameworkElement? _tourTarget;
    internal bool IsWalking => _tourIndex >= 0;

    public string SkipText => UiText.Get("HelpSkip");
    public string SkipHint => UiText.Get("HelpSkipHint");
    public string BackText => UiText.Get("HelpBack");

    internal void OfferWalkthroughAfterSplash() => _offerWalkthrough = true;

    private async void OfferWalkthrough()
    {
        if (_windowClosed || NavFrame.Content is not HomePage || _currentHomeMode != "rename" ||
            HasOpenModalDialog() || IsCommandConsoleOpen)
            return;

        try
        {
            if (await WalkthroughStartup.TryClaimAsync(App.GetService<ISettingsRepository>()) &&
                !_windowClosed && NavFrame.Content is HomePage && _currentHomeMode == "rename" &&
                !IsCommandConsoleOpen)
                StartWalkthrough();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CredentialStorageException)
        {
            Log.Warning(ex, "Unable to record the first-run walkthrough; it remains available from Help");
        }
    }

    internal void StartWalkthrough()
    {
        if (_windowClosed || HasOpenModalDialog())
            return;

        _returnToHelp = NavFrame.Content is HelpPage;
        _restoreWelcome = NavFrame.Content is HomePage home && home.SuspendGuidanceForWalkthrough();
        if (NavView.DisplayMode != NavigationViewDisplayMode.Expanded)
            NavView.IsPaneOpen = false;

        // A tour is a temporary preview, not a chain of destinations for the Back button.
        NavFrame.IsNavigationStackEnabled = false;
        TourOverlay.Visibility = Visibility.Visible;
        TourOverlay.LayoutUpdated += PositionSpotlight;
        ShowStep(0);
    }

    private void TourBack_Click(object sender, RoutedEventArgs args) => ShowStep(_tourIndex - 1);

    private void TourSkip_Click(object sender, RoutedEventArgs args) => StopWalkthrough();

    private void TourNext_Click(object sender, RoutedEventArgs args)
    {
        if (_tourIndex + 1 == HelpTopic.Steps.Count)
            StopWalkthrough();
        else
            ShowStep(_tourIndex + 1);
    }

    private async void ShowStep(int index)
    {
        var step = HelpTopic.Steps[index];
        _tourIndex = index;
        TrackTarget(null);
        TourBack.IsEnabled = index > 0;
        TourProgress.Text = UiText.Format("HelpStep", index + 1, HelpTopic.Steps.Count);
        TourHeading.Text = step.Title;
        TourDescription.Text = step.Body;
        TourNextLabel.Text = UiText.Get(index + 1 == HelpTopic.Steps.Count ? "HelpFinish" : "HelpNext");
        var announcement = $"{TourProgress.Text}. {step.Title}. {step.Body}";
        AutomationProperties.SetName(TourHeading, announcement);
        AutomationProperties.SetHelpText(TourNext, announcement);
        TourScroll.ChangeView(null, 0, null, disableAnimation: true);

        try
        {
            _navigatingTour = true;
            if (step.Page == "settings")
                NavigateToSettings();
            else if (step.Page == "history")
                NavigateToPage(typeof(HistoryPage));
            else
                NavigateToHome(step.Page);
            _navigatingTour = false;

            var page = NavFrame.Content as FrameworkElement;
            await WhenCurrentPageLoadedAsync();
            if (_tourIndex != index || !ReferenceEquals(page, NavFrame.Content))
                return;
            if (page is not { IsLoaded: true })
                throw new InvalidOperationException("Walkthrough destination did not load.");

            page.UpdateLayout();
            PositionSpotlight(null, null);
            if (_tourTarget is { } target)
            {
                target.StartBringIntoView(new BringIntoViewOptions
                {
                    AnimationDesired = false,
                    VerticalAlignmentRatio = 0,
                    TargetRect = new Rect(0, 0, target.ActualWidth, Math.Min(target.ActualHeight, 64))
                });
            }
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_tourIndex != index || !ReferenceEquals(page, NavFrame.Content))
                    return;
                TourNext.Focus(FocusState.Keyboard);
                LiveRegionAnnouncer.Raise(TourHeading, announcement);
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Warning(ex, "Walkthrough could not show {Target}", step.TargetId);
            StopWalkthrough(restorePage: false);
        }
        finally
        {
            _navigatingTour = false;
        }
    }

    // Scrolling a target into view can change its screen position without a layout pass.
    private void TrackTarget(FrameworkElement? target)
    {
        if (ReferenceEquals(target, _tourTarget))
            return;
        if (_tourTarget is not null)
            _tourTarget.EffectiveViewportChanged -= PositionSpotlight;
        _tourTarget = target;
        if (target is not null)
            target.EffectiveViewportChanged += PositionSpotlight;
    }

    private static FrameworkElement? FindTarget(DependencyObject root, string id)
    {
        if (root is FrameworkElement element)
        {
            if (element.Visibility == Visibility.Collapsed)
                return null;
            if (AutomationProperties.GetAutomationId(element) == id)
                return element;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindTarget(VisualTreeHelper.GetChild(root, i), id) is { } match)
                return match;
        }
        return null;
    }

    private void PositionSpotlight(object? sender, object? args)
    {
        if (!IsWalking || _navigatingTour || NavFrame.Content is not FrameworkElement page || !page.IsLoaded)
            return;

        var width = TourOverlay.ActualWidth;
        var height = TourOverlay.ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        var backdrop = new Rect(0, 0, width, height);
        var resized = TourBackdrop.Rect != backdrop;
        if (resized)
            TourBackdrop.Rect = backdrop;

        // Dynamic overflow removes commands from the visual tree. In that case point
        // to their command bar (including More), not an invisible flyout item.
        var target = _tourTarget;
        if (resized || target is not { IsLoaded: true, Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 })
        {
            var step = HelpTopic.Steps[_tourIndex];
            target = FindTarget(page, step.TargetId!);
            if (target is not { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 })
                target = step.Page == "rename" ? FindTarget(page, "FileMatchingCommandBar") : null;
            TrackTarget(target);
        }
        if (target is null)
        {
            if (TourCutout.Rect != default)
                TourCutout.Rect = TourOutline.Rect = default;
            return;
        }

        var point = target.TransformToVisual(TourOverlay).TransformPoint(default);
        var left = Math.Clamp(point.X - 4, 2, Math.Max(2, width - 2));
        var top = Math.Clamp(point.Y - 4, 2, Math.Max(2, height - 2));
        var right = Math.Min(width - 2, point.X + target.ActualWidth + 4);
        var bottom = Math.Min(height - 2, point.Y + target.ActualHeight + 4);
        // Only the review grid spans the workspace. Keep its header visible above the guide.
        if (AutomationProperties.GetAutomationId(target) == "PairedReviewDropArea")
            bottom = Math.Min(bottom, top + height / 3);
        var cutout = new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        if (TourCutout.Rect == cutout)
            return;

        TourCutout.Rect = TourOutline.Rect = cutout;
        var cardAbove = top + bottom > height;
        Grid.SetRow(TourCard, cardAbove ? 0 : 1);
        TourCard.VerticalAlignment = cardAbove ? VerticalAlignment.Top : VerticalAlignment.Bottom;
    }

    private void TourOverlay_LosingFocus(UIElement sender, LosingFocusEventArgs args)
    {
        if (!IsWalking || args.NewFocusedElement is not DependencyObject next)
            return;
        for (var element = next; element is not null; element = VisualTreeHelper.GetParent(element))
            if (ReferenceEquals(element, TourOverlay))
                return;
        args.TrySetNewFocusedElement(TourNext);
    }

    private void StopWalkthrough(bool restorePage = true)
    {
        if (!IsWalking)
            return;

        _tourIndex = -1;
        TrackTarget(null);
        TourOverlay.LayoutUpdated -= PositionSpotlight;
        TourOverlay.Visibility = Visibility.Collapsed;
        try
        {
            if (!restorePage)
                return;
            if (_returnToHelp)
                NavigateToPage(typeof(HelpPage));
            else
                NavigateToHome(firstRun: _restoreWelcome);
            FocusShortcutDestination();
        }
        finally
        {
            NavFrame.IsNavigationStackEnabled = true;
            if (!_windowClosed && NavFrame.Content is HomePage home)
                home.UpdateRenameNotification();
        }
    }
}
