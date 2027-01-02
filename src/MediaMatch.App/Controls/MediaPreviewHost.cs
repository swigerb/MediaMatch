using MediaMatch.App.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using VirtualKey = Windows.System.VirtualKey;

namespace MediaMatch.App.Controls;

/// <summary>
/// Wraps a poster thumbnail and opens a <see cref="MediaPreviewCard"/> for it after a short
/// hover, on keyboard focus, or on a tap or long press. Esc, moving away, or scrolling closes it.
/// </summary>
/// <example>
/// <code>
/// &lt;controls:MediaPreviewHost Preview="{x:Bind PreviewInfo, Mode=OneWay}"&gt;
///     &lt;Image Source="..." /&gt;
/// &lt;/controls:MediaPreviewHost&gt;
/// </code>
/// </example>
public sealed partial class MediaPreviewHost : UserControl
{
    public static readonly DependencyProperty PreviewProperty = DependencyProperty.Register(
        nameof(Preview),
        typeof(MediaPreviewInfo),
        typeof(MediaPreviewHost),
        new PropertyMetadata(null, OnPreviewChanged));

    // Long enough that sweeping the pointer down the list opens nothing, short enough to feel direct.
    private static readonly TimeSpan OpenDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan CloseDelay = TimeSpan.FromMilliseconds(200);

    private DispatcherQueueTimer? _timer;
    private bool _opening;
    private Popup? _popup;
    private MediaPreviewCard? _card;
    private Point _openedAt;

    public MediaPreviewHost()
    {
        IsTabStop = false;
        UseSystemFocusVisuals = true;
        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerLeft;
        PointerCanceled += OnPointerLeft;
        PointerWheelChanged += (_, _) => Close();
        GotFocus += (_, _) => Schedule(open: true);
        LostFocus += (_, _) => Close();
        Tapped += OnTapped;
        Holding += OnHolding;
        KeyDown += OnKeyDown;
        EffectiveViewportChanged += OnEffectiveViewportChanged;
        ActualThemeChanged += (_, _) => Close();
        Unloaded += (_, _) => Close();
    }

    /// <summary>Gets or sets the match to preview; null turns the preview off.</summary>
    public MediaPreviewInfo? Preview
    {
        get => (MediaPreviewInfo?)GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    /// <summary>Gets whether the card is showing.</summary>
    public bool IsPreviewOpen => _popup?.IsOpen == true;

    protected override AutomationPeer OnCreateAutomationPeer() => new MediaPreviewHostAutomationPeer(this);

    private static void OnPreviewChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var host = (MediaPreviewHost)sender;
        var preview = args.NewValue as MediaPreviewInfo;
        host.IsTabStop = preview is not null;
        AutomationProperties.SetName(host, preview?.AutomationName ?? string.Empty);
        AutomationProperties.SetHelpText(host, preview is null ? string.Empty : UiText.Get("MediaPreviewHelpText"));
        if (preview is null)
            host.Close();
        else if (host._card is { } card && host.IsPreviewOpen)
            card.Preview = preview;
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        // A touch contact enters and leaves with every tap, so touch uses Tapped and Holding instead.
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch)
            Schedule(open: true);
    }

    private void OnPointerLeft(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch)
            Schedule(open: false);
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (Preview is null)
            return;
        e.Handled = true;
        if (IsPreviewOpen)
        {
            Close();
            return;
        }

        // Focus lets a tap anywhere else close the card again.
        Focus(FocusState.Pointer);
        Open();
    }

    private void OnHolding(object sender, HoldingRoutedEventArgs e)
    {
        if (Preview is null || e.HoldingState != HoldingState.Started)
            return;
        e.Handled = true;
        Focus(FocusState.Pointer);
        Open();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape when IsPreviewOpen:
                Close();
                e.Handled = true;
                break;
            case VirtualKey.Enter or VirtualKey.Space when Preview is not null:
                if (IsPreviewOpen)
                    Close();
                else
                    Open();
                e.Handled = true;
                break;
        }
    }

    // The card belongs beside the poster, so a scroll that moves the poster closes it.
    private void OnEffectiveViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        if (IsPreviewOpen && XamlRoot is not null)
        {
            var origin = TransformToVisual(null).TransformPoint(default);
            if (Math.Abs(origin.X - _openedAt.X) > 1 || Math.Abs(origin.Y - _openedAt.Y) > 1)
                Close();
        }
    }

    private void Schedule(bool open)
    {
        if (open && (Preview is null || IsPreviewOpen))
        {
            _timer?.Stop();
            return;
        }
        if (!open && !IsPreviewOpen)
        {
            _timer?.Stop();
            return;
        }

        if (_timer is null)
        {
            _timer = DispatcherQueue.CreateTimer();
            _timer.IsRepeating = false;
            _timer.Tick += (_, _) =>
            {
                if (_opening)
                    Open();
                else
                    Close();
            };
        }
        _timer.Stop();
        _opening = open;
        _timer.Interval = open ? OpenDelay : CloseDelay;
        _timer.Start();
    }

    private void Open()
    {
        _timer?.Stop();
        if (Preview is not { } preview || XamlRoot is not { } root || !IsLoaded || ActualWidth <= 0)
            return;

        _card ??= new MediaPreviewCard();
        _popup ??= new Popup { Child = _card, ShouldConstrainToRootBounds = true };
        _popup.XamlRoot = root;
        // An unparented popup does not inherit the page's theme, so match it here.
        _card.RequestedTheme = ActualTheme;
        _card.Preview = preview;
        var width = root.Size.Width;
        var height = root.Size.Height;
        _card.Width = Math.Max(0, Math.Min(MediaPreviewCard.PreferredWidth, width - (2 * MediaPreviewPlacement.WindowMargin)));
        _card.MaxHeight = Math.Max(0, height - (2 * MediaPreviewPlacement.WindowMargin));

        _popup.IsOpen = true;
        _card.UpdateLayout();
        var poster = BoundsOf(this);
        var position = MediaPreviewPlacement.Place(
            poster,
            FindRow() is { } row ? BoundsOf(row) : poster,
            _card.ActualWidth,
            _card.ActualHeight,
            width,
            height);
        _popup.HorizontalOffset = position.X;
        _popup.VerticalOffset = position.Y;
        _openedAt = new Point(poster.X, poster.Y);
    }

    private void Close()
    {
        _timer?.Stop();
        if (_popup is { IsOpen: true })
            _popup.IsOpen = false;
    }

    private static MediaPreviewBounds BoundsOf(FrameworkElement element)
    {
        var bounds = element.TransformToVisual(null).TransformBounds(
            new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        return new MediaPreviewBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }

    // The list item holding the poster, so the card can leave the whole row readable.
    private SelectorItem? FindRow()
    {
        for (var parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is SelectorItem item)
                return item;
        }
        return null;
    }

    private sealed partial class MediaPreviewHostAutomationPeer(MediaPreviewHost owner)
        : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override string GetClassNameCore() => nameof(MediaPreviewHost);

        protected override bool IsControlElementCore() => owner.Preview is not null;

        protected override bool IsContentElementCore() => owner.Preview is not null;
    }
}
