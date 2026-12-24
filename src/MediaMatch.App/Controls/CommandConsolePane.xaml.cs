using System.Collections.Specialized;
using System.ComponentModel;
using MediaMatch.App.Services;
using MediaMatch.App.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using UiDispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;

namespace MediaMatch.App.Controls;

public sealed partial class CommandConsolePane : UserControl
{
    private readonly NotifyCollectionChangedEventHandler _entriesChangedHandler;
    private readonly PropertyChangedEventHandler _viewModelPropertyChangedHandler;
    private readonly ConsoleOutputFollowState _outputFollow = new();
    private readonly LiveRegionAnnouncementObserver _liveRegionObserver;
    private ScrollViewer? _outputScroller;
    private bool _isObservingOutputLayout;
    private int _trimmedOutputEntries;
    private bool _isDisposed;

    public event EventHandler? ExpandRequested;
    public event EventHandler? ToggleRequested;

    public CommandConsolePane()
    {
        ViewModel = new ConsoleViewModel(
            dispatcher: new DispatcherQueueConsoleUiDispatcher(
                UiDispatcherQueue.GetForCurrentThread()
                    ?? throw new InvalidOperationException("The console requires a UI dispatcher.")),
            clipboard: new NativeConsoleClipboard(),
            logger: App.GetService<ILogger<ConsoleViewModel>>());

        InitializeComponent();
        CommandInput.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler(CommandInput_KeyDown),
            handledEventsToo: true);

        _entriesChangedHandler = OutputEntries_CollectionChanged;
        _viewModelPropertyChangedHandler = ViewModel_PropertyChanged;
        _liveRegionObserver = new(
            ViewModel,
            nameof(ConsoleViewModel.LiveRegionText),
            () => ViewModel.LiveRegionText,
            text => LiveRegionAnnouncer.Raise(
                CommandConsoleLiveRegion,
                text));

        Loaded += CommandConsolePane_Loaded;
        Unloaded += CommandConsolePane_Unloaded;
        OutputList.Loaded += OutputList_Loaded;
        OutputList.ContainerContentChanging += OutputList_ContainerContentChanging;
        OutputList.AddHandler(
            UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(OutputList_PointerWheelChanged),
            handledEventsToo: true);
        OutputList.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler(OutputList_PointerPressed),
            handledEventsToo: true);
        OutputList.AddHandler(
            UIElement.KeyDownEvent,
            new KeyEventHandler(OutputList_KeyDown),
            handledEventsToo: true);
    }

    public ConsoleViewModel ViewModel { get; }

    public void SetExecutor(IConsoleCommandExecutor executor) =>
        ViewModel.SetExecutor(executor);

    public void SetHeightExpansionState(bool isExpanded)
    {
        ConsoleExpandButton.Label = UiText.Get(isExpanded ? "ConsoleRestore" : "ConsoleExpand");
        ConsoleExpandGlyph.Glyph = isExpanded ? "\uE73F" : "\uE740";
        var name = UiText.Get(isExpanded ? "ConsoleRestoreHeight" : "ConsoleExpandHeight");
        ToolTipService.SetToolTip(ConsoleExpandButton, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ConsoleExpandButton, name);
    }

    public void FocusInput()
    {
        if (_isDisposed || !ViewModel.IsExpanded || Visibility != Visibility.Visible)
            return;

        CommandInput.Focus(FocusState.Programmatic);
        AttachOutputScroller();
    }

    private void CommandConsolePane_Loaded(object sender, RoutedEventArgs e)
    {
        ViewModel.Entries.CollectionChanged -= _entriesChangedHandler;
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        ViewModel.Entries.CollectionChanged += _entriesChangedHandler;
        ViewModel.PropertyChanged += _viewModelPropertyChangedHandler;
        _liveRegionObserver.Attach();
        _isDisposed = false;
        AttachOutputScroller();
        UpdateConsoleEntryLayouts();
    }

    private void CommandConsolePane_Unloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.Entries.CollectionChanged -= _entriesChangedHandler;
        ViewModel.PropertyChanged -= _viewModelPropertyChangedHandler;
        _liveRegionObserver.Detach();
        DetachOutputScroller();
        ViewModel.Dispose();
        _isDisposed = true;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConsoleViewModel.IsBusy))
        {
            // IsBusy turns true on the UI thread when a new command is submitted; always resume following.
            if (ViewModel.IsBusy && _outputFollow.OnCommandSubmitted())
                ObserveOutputLayout();
            return;
        }

        if (e.PropertyName != nameof(ConsoleViewModel.IsExpanded))
            return;

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_isDisposed)
                return;

            if (ViewModel.IsExpanded)
            {
                FocusInput();
                if (_outputFollow.RequestFollow())
                    ObserveOutputLayout();
            }
            else
            {
                ToggleRequested?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private async void CommandInput_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Up)
        {
            args.Handled = ViewModel.NavigateHistoryPrevious();
            if (args.Handled)
                MoveCaretToEnd();
            return;
        }

        if (args.Key == VirtualKey.Down)
        {
            args.Handled = ViewModel.NavigateHistoryNext();
            if (args.Handled)
                MoveCaretToEnd();
            return;
        }

        if (args.Key == VirtualKey.Escape && ViewModel.CancelCommand.CanExecute(null))
        {
            ViewModel.CancelCommand.Execute(null);
            args.Handled = true;
            return;
        }

        // This handler also receives events handled by the shell's preview route.
        if (args.Key != VirtualKey.Enter || MainWindow.IsKeyDown(VirtualKey.Control) ||
            !ViewModel.ExecuteCommand.CanExecute(null))
            return;

        args.Handled = true;
        await ViewModel.ExecuteCommand.ExecuteAsync(null);
    }

    private void MoveCaretToEnd() =>
        CommandInput.Select(CommandInput.Text.Length, 0);

    private void OutputList_Loaded(object sender, RoutedEventArgs e) =>
        AttachOutputScroller();

    private void CommandConsolePane_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateConsoleEntryLayouts();

    private void ConsoleExpandButton_Click(object sender, RoutedEventArgs e) =>
        ExpandRequested?.Invoke(this, EventArgs.Empty);

    private void OutputList_ContainerContentChanging(
        ListViewBase sender,
        ContainerContentChangingEventArgs args) =>
        ApplyConsoleEntryLayout(args.ItemContainer);

    private void UpdateConsoleEntryLayouts()
    {
        foreach (var item in OutputList.Items)
        {
            if (OutputList.ContainerFromItem(item) is SelectorItem container)
                ApplyConsoleEntryLayout(container);
        }
    }

    private void ApplyConsoleEntryLayout(SelectorItem container)
    {
        if (container.ContentTemplateRoot is Control entryRoot)
        {
            VisualStateManager.GoToState(
                entryRoot,
                ConsolePaneLayoutPolicy.EntryLayoutState(ActualWidth),
                useTransitions: false);
        }
    }

    private void AttachOutputScroller()
    {
        if (OutputList is null)
            return;

        var scroller = FindDescendant<ScrollViewer>(OutputList);
        if (ReferenceEquals(scroller, _outputScroller))
            return;

        DetachOutputScroller();
        _outputScroller = scroller;
        if (_outputScroller is null)
            return;

        _outputScroller.ViewChanged += OutputScroller_ViewChanged;
        if (_outputFollow.IsSettlePending)
            ObserveOutputLayout();
    }

    private void DetachOutputScroller()
    {
        StopObservingOutputLayout();
        if (_outputScroller is not null)
            _outputScroller.ViewChanged -= OutputScroller_ViewChanged;
        _outputScroller = null;
    }

    private void OutputEntries_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (args.Action == NotifyCollectionChangedAction.Reset)
        {
            _trimmedOutputEntries = 0;
            _outputFollow.OnOutputCleared();
            StopObservingOutputLayout();
            return;
        }

        // Trimming removes the oldest entries; counting them keeps the viewport's top-entry index absolute.
        if (args.Action == NotifyCollectionChangedAction.Remove && args.OldStartingIndex == 0)
        {
            _trimmedOutputEntries += args.OldItems?.Count ?? 1;
            _outputFollow.OnEntriesTrimmed();
        }

        // These offsets are pre-layout; the scroll itself waits for LayoutUpdated so ScrollableHeight is current.
        if (_outputFollow.OnEntriesChanged(
                _outputScroller?.VerticalOffset ?? 0,
                _outputScroller?.ScrollableHeight ?? 0))
        {
            ObserveOutputLayout();
        }
    }

    private void OutputList_PointerWheelChanged(object sender, PointerRoutedEventArgs e) =>
        _outputFollow.OnUserScrollInput();

    private void OutputList_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // Mouse clicks on entries are not scrolls; scrollbar presses and touch/pen pans are.
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse ||
            IsWithinScrollBar(e.OriginalSource as DependencyObject))
        {
            _outputFollow.OnUserScrollInput();
        }
    }

    private void OutputList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown
            or VirtualKey.Home or VirtualKey.End)
        {
            _outputFollow.OnUserScrollInput();
        }
    }

    private void OutputScroller_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs args)
    {
        if (sender is not ScrollViewer scroller)
            return;

        var topEntry = GetTopEntryPosition();
        if (_outputFollow.OnViewChanged(
                scroller.VerticalOffset,
                scroller.ScrollableHeight,
                args.IsIntermediate,
                topEntry.Index,
                topEntry.Inset))
        {
            ObserveOutputLayout();
        }
    }

    private void ObserveOutputLayout()
    {
        if (_isDisposed || _isObservingOutputLayout)
            return;

        AttachOutputScroller();
        if (_outputScroller is null || _isObservingOutputLayout)
            return;

        _isObservingOutputLayout = true;
        _outputScroller.LayoutUpdated += OutputScroller_LayoutUpdated;
    }

    private void StopObservingOutputLayout()
    {
        if (!_isObservingOutputLayout)
            return;

        _isObservingOutputLayout = false;
        if (_outputScroller is not null)
            _outputScroller.LayoutUpdated -= OutputScroller_LayoutUpdated;
    }

    private void OutputScroller_LayoutUpdated(object? sender, object e)
    {
        var scroller = _outputScroller;
        if (_isDisposed || scroller is null)
        {
            StopObservingOutputLayout();
            return;
        }

        var topEntry = GetTopEntryPosition();
        switch (_outputFollow.OnLayoutUpdated(
            scroller.VerticalOffset,
            scroller.ScrollableHeight,
            topEntry.Index,
            topEntry.Inset))
        {
            case ConsoleOutputSettleAction.RevealLastEntry when ViewModel.Entries.Count > 0:
                // Realizes the last virtualized entry so the next pass measures the real extent.
                _outputFollow.MarkFollowOwnedScroll();
                OutputList.ScrollIntoView(ViewModel.Entries[^1]);
                break;
            case ConsoleOutputSettleAction.RevealLastEntry:
            case ConsoleOutputSettleAction.ScrollToBottom:
                _outputFollow.MarkFollowOwnedScroll();
                scroller.ChangeView(null, scroller.ScrollableHeight, null, disableAnimation: true);
                break;
            case ConsoleOutputSettleAction.Wait:
                break;
            default:
                StopObservingOutputLayout();
                break;
        }
    }

    private (int Index, double Inset) GetTopEntryPosition()
    {
        var scroller = _outputScroller;
        var list = OutputList;
        var panel = list?.ItemsPanelRoot;
        if (scroller is null || list is null || panel is null)
            return (ConsoleOutputFollowState.UnknownTopEntryIndex, 0);

        // The earliest realized entry intersecting the viewport, and how far it is scrolled above the viewport top.
        // Visible content stays put through trims, appends and virtualized extent re-estimates.
        var topIndex = -1;
        var topInset = 0d;
        foreach (var child in panel.Children)
        {
            if (child is not FrameworkElement container ||
                container.Visibility != Visibility.Visible ||
                container.ActualHeight <= 0)
            {
                continue;
            }

            var index = list.IndexFromContainer(container);
            if (index < 0 || (topIndex >= 0 && index >= topIndex))
                continue;

            var top = container.TransformToVisual(scroller).TransformPoint(new Point(0, 0)).Y;
            if (top + container.ActualHeight <= 0 || top >= scroller.ViewportHeight)
                continue;

            topIndex = index;
            topInset = -top;
        }

        return topIndex < 0
            ? (ConsoleOutputFollowState.UnknownTopEntryIndex, 0)
            : (_trimmedOutputEntries + topIndex, topInset);
    }

    private bool IsWithinScrollBar(DependencyObject? element)
    {
        for (var current = element;
             current is not null && !ReferenceEquals(current, OutputList);
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is Microsoft.UI.Xaml.Controls.Primitives.ScrollBar)
                return true;
        }

        return false;
    }

    private static T? FindDescendant<T>(DependencyObject parent)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
                return match;

            var descendant = FindDescendant<T>(child);
            if (descendant is not null)
                return descendant;
        }

        return null;
    }

    private sealed class DispatcherQueueConsoleUiDispatcher : IConsoleUiDispatcher
    {
        private readonly UiDispatcherQueue _dispatcher;

        public DispatcherQueueConsoleUiDispatcher(UiDispatcherQueue dispatcher) =>
            _dispatcher = dispatcher;

        public Task InvokeAsync(Action action, CancellationToken cancellationToken = default)
        {
            if (_dispatcher.HasThreadAccess)
            {
                cancellationToken.ThrowIfCancellationRequested();
                action();
                return Task.CompletedTask;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var completion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_dispatcher.TryEnqueue(() =>
                {
                    try
                    {
                        action();
                        completion.SetResult();
                    }
                    catch (Exception ex)
                    {
                        completion.SetException(ex);
                    }
                }))
            {
                completion.SetException(
                    new InvalidOperationException("The console UI dispatcher is unavailable."));
            }

            return completion.Task;
        }
    }

    private sealed class NativeConsoleClipboard : IConsoleClipboard
    {
        public Task SetTextAsync(string text)
        {
            var package = new DataPackage
            {
                RequestedOperation = DataPackageOperation.Copy
            };
            package.SetText(text);
            Clipboard.SetContent(package);
            return Task.CompletedTask;
        }
    }
}
